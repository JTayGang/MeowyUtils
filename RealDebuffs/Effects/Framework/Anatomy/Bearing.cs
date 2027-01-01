namespace RealDebuffs.Effects.Framework.Anatomy;

/// How someone on their feet bears up under what hauls on their limbs. It is laid over the animation, which goes on underneath: they walk, stand and breathe
/// as the game has them, and lean against the pull, sink in the hips, give at the shoulder, and drag the foot that is held. Nothing is simulated but a few
/// springs, on how far things are moved and never on where they are, so it cannot trail behind someone who walks, and with nothing pulling it is nothing.
public sealed class Bearing
{
    const int Limbs = TentacleHoldController.Limbs;
    readonly Vector3[] _pull = new Vector3[Limbs], _pullSpeed = new Vector3[Limbs];
    Vector3 _lean, _leanSpeed, _hips, _hipsSpeed;
    readonly float[] _drag = new float[2];
    float _yaw, _load, _strain, _walk, _time;

    /// Something still shows.
    public bool Active { get; private set; }
    public void Reset()
    {
        Array.Clear(_pull); Array.Clear(_pullSpeed); Array.Clear(_drag);
        _lean = _leanSpeed = _hips = _hipsSpeed = Vector3.Zero; _yaw = _load = _strain = _walk = 0f; Active = false;
    }

    /// pull: how far each limb is hauled (world, yalms; wrists, then ankles). pace: how fast they go, yalms a second. balance: how far free arms go out, 0..1.
    /// Fills into with the animation as they bear it.
    public void Step(float dt, TentacleModelPose animated, TentacleModelPose into, BodyRig rig, ReadOnlySpan<Vector3> pull, Quaternion rotation, Vector3 scale, float pace, float balance)
    {
        into.CopyTransformsFrom(animated);
        dt = Math.Clamp(dt, 0f, 0.05f); _time += dt;
        float leg = Vector3.Distance(animated.Position[rig[BodyJoint.HipL]], animated.Position[rig[BodyJoint.KneeL]]) + Vector3.Distance(animated.Position[rig[BodyJoint.KneeL]], animated.Position[rig[BodyJoint.AnkleL]]);
        float size = leg / 0.86f, tall = Max(1e-3f, size * scale.Y);     // 1 for someone of 1.75 yalms, in the model's units and the world's
        _walk += (Saturate(pace / 1.4f) - _walk) * (1f - Exp(-dt * 7f));

        float most = 0f;
        for (int i = 0; i < Limbs; i++)
        {
            Vector3 to = Limit(pull[i], (i < 2 ? 0.34f : Lerp(0.34f, 0.24f, _walk)) * tall);
            Spring(ref _pull[i], ref _pullSpeed[i], to, 13f, 0.80f, dt);
            most = Max(most, _pull[i].Length());
        }
        Vector3 arms = _pull[0] + _pull[1], legs = _pull[2] + _pull[3];
        float hang = Saturate(-arms.Y / (0.22f * tall)); arms.Y = legs.Y = 0f;
        float strain = Saturate((arms.Length() + legs.Length()) / (0.36f * tall));
        _strain += (strain - _strain) * (1f - Exp(-dt * 6f)); _load += (hang - _load) * (1f - Exp(-dt * 4f));

        // away from what pulls: a good deal forward, less to the side, little back
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, rotation), left = Vector3.Transform(Vector3.UnitX, rotation);
        Vector3 away = -(arms * 0.62f + legs * 1.25f) / tall;
        away = ahead * Math.Clamp(Vector3.Dot(away, ahead) + 0.10f * _load, -0.13f, 0.27f) + left * Math.Clamp(Vector3.Dot(away, left), -0.15f, 0.15f);
        Spring(ref _lean, ref _leanSpeed, away, 6.5f, 0.72f, dt);
        // the hips go a little way with it, and sink
        Vector3 give = Limit(arms * 0.10f + legs * 0.22f, 0.07f * tall) * Lerp(1f, 0.45f, _walk); give.Y = -(0.020f * strain + 0.010f * _load) * Lerp(1f, 0.6f, _walk) * tall;
        Spring(ref _hips, ref _hipsSpeed, give, 7.5f, 0.70f, dt);

        Quaternion back = Quaternion.Conjugate(rotation);
        Vector3 Local(Vector3 v) => Vector3.Transform(v, back) / scale;
        Vector3 pl = Local(_pull[0]), pr = Local(_pull[1]);
        float turn = Math.Clamp((pr.Z - pl.Z) * 0.85f / size, -0.26f, 0.26f);
        _yaw += (turn - _yaw) * (1f - Exp(-dt * 7f));

        Active = most > 5e-4f * tall || _lean.Length() > 1e-3f || _hips.Length() > 5e-4f * tall || Abs(_yaw) > 1e-3f;
        if (!Active) return;

        // where the feet are to be, before anything above them moves
        Span<Vector3> foot = stackalloc Vector3[2]; Span<Quaternion> sole = stackalloc Quaternion[2];
        float floor = Min(animated.Position[rig[BodyJoint.AnkleL]].Y, animated.Position[rig[BodyJoint.AnkleR]].Y);
        for (int s = 0; s < 2; s++)
        {
            int ankle = rig[BodyJoint.AnkleL + s];
            Vector3 at = animated.Position[ankle], p = Local(_pull[2 + s]);
            float up = (at.Y - floor) / size, held = Saturate(p.Length() / (0.08f * size));
            // the foot they stand on does not slide; the one in the air is held back, and hardly gets off the ground
            _drag[s] += (Lerp(1f, Lerp(0.42f, 0.74f, Smooth(Saturate(up / 0.16f))), _walk) - _drag[s]) * (1f - Exp(-dt * 7f));
            p *= _drag[s];
            at += p; at.Y = Max(floor, at.Y - up * size * 0.40f * held * _walk);
            foot[s] = at; sole[s] = animated.Rotation[ankle];
        }

        // tired and pulled about they sway and catch themselves; walking, the walk does that
        float still = 1f - 0.75f * _walk;
        float sway = _strain * still * (0.028f * Sin(_time * 2.7f) + 0.020f * Sin(_time * 4.3f + 1.3f)), heave = 0.020f * _load * Sin(_time * 2.1f);
        Vector3 lean = Local(_lean) * scale; lean.Y = 0f; lean.Z += heave; lean.X += sway * 0.7f;
        float yaw = _yaw + sway;

        if (_hips != Vector3.Zero) into.TranslateSubtree(rig.Root, Local(_hips));
        float bend = lean.Length();
        Vector3 axis = bend > 1e-5f ? Vector3.Cross(Vector3.UnitY, lean / bend) : Vector3.UnitX;
        void Bow(BodyJoint joint, float share, float round)
        {
            int bone = rig[joint];
            into.RotateSubtree(bone, into.Position[bone], Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, bend * share) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * round)));
        }
        Bow(BodyJoint.Spine1, 0.36f, 0.25f); Bow(BodyJoint.Spine2, 0.34f, 0.35f); Bow(BodyJoint.Chest, 0.30f, 0.40f);
        // they go on looking where they are going, if not quite so high
        Bow(BodyJoint.Neck, -0.28f, -0.40f); Bow(BodyJoint.Head, -0.36f, -0.45f);

        for (int s = 0; s < 2; s++)
        {
            int shoulder = rig[BodyJoint.ShoulderL + s], elbow = rig[BodyJoint.ElbowL + s], wrist = rig[BodyJoint.WristL + s];
            // an arm hangs from a chest that leans; it does not lean with it
            into.RotateSubtree(shoulder, into.Position[shoulder], Quaternion.CreateFromAxisAngle(axis, -0.75f * bend));
            Vector3 p = s == 0 ? pl : pr, to = into.Position[wrist] + p;
            float held = Saturate(p.Length() / (0.05f * size));
            // a free one is held off a little
            to += new Vector3(s == 0 ? 0.070f : -0.070f, 0.030f, 0.015f) * (size * balance * _strain * (1f - held) * still);
            Reach(into, shoulder, elbow, wrist, to, -Vector3.UnitZ, false);
        }
        for (int s = 0; s < 2; s++)
        {
            int ankle = rig[BodyJoint.AnkleL + s];
            Reach(into, rig[BodyJoint.HipL + s], rig[BodyJoint.KneeL + s], ankle, foot[s], Vector3.UnitZ, true, Saturate(_pull[2 + s].Length() / (0.06f * tall)));
            into.RotateSubtree(ankle, into.Position[ankle], Quaternion.Normalize(sole[s] * Quaternion.Conjugate(into.Rotation[ankle])));
        }
    }

    /// Bends a limb at its middle joint, the way it is bent already, until its end is at `to`, or as near as its length allows. bulge: which way that joint points when it is straight; only: and it never points the other way. soft: how gently it comes to its full length, 0..1.
    internal static void Reach(TentacleModelPose pose, int a, int b, int c, Vector3 to, Vector3 bulge, bool only, float soft = 0f)
    {
        Vector3 pa = pose.Position[a], pb = pose.Position[b], pc = pose.Position[c];
        float l1 = Vector3.Distance(pa, pb), l2 = Vector3.Distance(pb, pc), was = Vector3.Distance(pa, pc);
        if (l1 < 1e-4f || l2 < 1e-4f || was < 1e-4f || Vector3.DistanceSquared(to, pc) < 1e-12f) return;
        Vector3 way = to - pa; float far = way.Length();
        if (far < 1e-4f) return;
        way /= far;
        // never straighter than it could be, unless the animation has it so
        far = Math.Clamp(far, Abs(l1 - l2) + 0.25f * Min(l1, l2), Max(was, (l1 + l2) * 0.992f));
        // a leg pulled out straight all at once snaps at the knee: the last of it goes slower and slower
        float all = (l1 + l2) * 0.992f, last = 0.07f * soft * all, eased = all - last;
        if (last > 1e-5f && far > eased) far = eased + last * (1f - Exp(-(far - eased) / last));
        Vector3 before = (pc - pa) / was;
        Quaternion swing = TentaclePoseMath.Swing(before, way);
        Vector3 off = TentaclePoseMath.ProjectOnPlane(pb - pa, before), hint = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(bulge, before), Vector3.Zero);
        // nearly straight, where it points is noise: then it is the way such a joint goes
        float that = Vector3.Dot(off, hint);
        off += hint * (only ? Max(that, 0.05f * l1) - that : 0.02f * l1);
        off = TentaclePoseMath.NormalizeOr(off, hint);
        Vector3 side = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(Vector3.Transform(off, swing), way), TentaclePoseMath.SafePerpendicular(way));
        float along = (l1 * l1 - l2 * l2 + far * far) / (2f * far), high = Sqrt(Max(0f, l1 * l1 - along * along));
        Vector3 nb = pa + way * along + side * high, nc = pa + way * far;
        pose.RotateSubtree(a, pa, TentaclePoseMath.Swing(pb - pa, nb - pa));
        pose.RotateSubtree(b, pose.Position[b], TentaclePoseMath.Swing(pose.Position[c] - pose.Position[b], nc - pose.Position[b]));
    }

    static Vector3 Limit(Vector3 v, float most) { float l = v.Length(); return l > most ? v * (most / l) : v; }

    static void Spring(ref Vector3 x, ref Vector3 v, Vector3 to, float omega, float damp, float dt)
    {
        v += ((to - x) * (omega * omega) - v * (2f * damp * omega)) * dt;
        x += v * dt;
    }
}
