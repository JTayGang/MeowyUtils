namespace RealDebuffs.Effects.Framework.Anatomy;

/// Someone turning to stone from the feet up and the hands in. What is still flesh fights: they heave to get loose of it, stare at a stiffening hand, throw an arm up. Whatever the
/// stone has reached keeps the shape it was caught in, so the last thing they did is the statue. Laid over whatever pose the body has otherwise; nothing asked for, it is nothing.
/// Plain math, like HauledBody, which runs it.
public sealed class Statue
{
    /// One thing they try. Degrees: Lean forward, Side to their right, Turn to their left; Down, Look (left) and Tip are the head's own. Hands: from between the shoulders, for someone of 1.75 yalms (left, up, ahead).
    readonly record struct Try(float Lean, float Side, float Turn, float Down, float Look, float Tip, Vector3 Left, Vector3 Right, Vector3 Hips);

    static readonly Try[] Tries =
    [
        new(27f, 0f, 9f, 26f, 0f, 0f, new(0.17f, -0.47f, 0.27f), new(-0.15f, -0.49f, 0.25f), new(0f, -0.02f, -0.03f)),        // hauling at a leg
        new(-3f, 3f, -6f, 13f, 12f, 5f, new(0.09f, 0.00f, 0.40f), new(-0.06f, -0.13f, 0.30f), new(0f, 0f, -0.01f)),           // staring at a hand, the other on its wrist
        new(-9f, 9f, 8f, -27f, 9f, 0f, new(0.17f, 0.47f, 0.16f), new(-0.42f, -0.26f, 0.06f), new(0.02f, 0.01f, 0.01f)),       // reaching up
        new(-11f, -4f, 21f, 9f, 24f, -7f, new(0.09f, 0.09f, 0.33f), new(-0.10f, 0.16f, 0.29f), new(0f, -0.01f, -0.02f)),      // arms before the face
        new(9f, -8f, 31f, 2f, 26f, 4f, new(0.45f, -0.06f, -0.08f), new(-0.26f, 0.08f, 0.38f), new(0.02f, 0f, 0f)),            // twisting out of it
        new(16f, 0f, -11f, -13f, -5f, 3f, new(0.09f, 0.06f, 0.50f), new(-0.05f, -0.13f, 0.18f), new(0f, 0f, 0.02f)),          // begging, a hand held out
        new(-12f, 0f, -5f, -20f, 0f, 6f, new(0.39f, 0.29f, 0.08f), new(-0.37f, 0.24f, 0.16f), new(0f, 0.015f, 0.01f)),        // heaving upward, arms thrown wide
    ];
    /// What makes a statue worth looking at; the rest are for on the way there.
    static readonly int[] Last = [1, 2, 3, 5, 6];

    /// Once the stone is this high (of their height) they go on with what they are at.
    const float Settles = 0.58f;
    const int Springs = 21;

    TentacleModelPose? _from, _aim;
    Quaternion[] _keptTurn = []; Vector3[] _keptAt = [], _last = [];
    float[] _seized = [], _along = [];
    int[] _order = [];
    readonly Vector3[] _foot = new Vector3[2]; readonly Quaternion[] _sole = new Quaternion[2];
    readonly float[] _x = new float[Springs], _v = new float[Springs], _w = new float[Springs], _goal = new float[Springs], _due = new float[4], _bend = new float[2];         // _bend: which way round each elbow is going, so that it never changes its mind
    readonly Dictionary<int, (float Seized, Vector3 At, Quaternion Turn)> _hung = new();
    float _on, _age, _pace, _fights, _dt, _front, _tall, _ground;
    Vector3 _root, _scale; Quaternion _rotation;
    Vector3 _was; bool _met, _moving, _mirror;
    int _try, _count;
    readonly Writhe _writhe = new(); bool _heaving;

    public bool Active => _on > 0f;
    /// How far a bone has turned, 0..1.
    public float SeizedAt(int bone) => _on > 0f && (uint)bone < (uint)_seized.Length ? _seized[bone] : 0f;

    public void Reset()
    {
        _writhe.Reset(); _heaving = false; _on = _age = _fights = 0f; _count = 0; _try = -1; _hung.Clear();
        Array.Clear(_x); Array.Clear(_v); Array.Clear(_w); Array.Clear(_goal); Array.Clear(_seized);
    }

    public void Forget() { Reset(); _from = null; _met = false; _pace = 0f; _moving = false; }

    /// from: the pose they have otherwise; into: what to draw (may be the same one). standing: on their own feet, free to fight and with feet to keep planted. False: nothing to do, into is untouched.
    public bool Step(float dt, TentacleModelPose from, TentacleModelPose into, BodyRig rig, BodyHold hold, bool standing, Vector3 root, Quaternion rotation, Vector3 scale, float groundY)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        // someone who is moved about all the same (the controls are left alone in combat) must not slide along as a statue
        float speed = _met && dt > 1e-4f ? Vector3.Distance(root, _was) / dt : 0f; _was = root; _met = true;
        _pace += ((speed < 25f ? speed : 0f) - _pace) * (1f - Exp(-dt * 9f)); _moving = _pace > (_moving ? 0.35f : 1.1f);
        bool want = hold.Stone > 0f && !_moving;
        if (!want && _on <= 0f) return false;
        if (_from == null || _from.Count != from.Count) Learn(from, rig);
        _from!.CopyTransformsFrom(from);
        if (_on <= 0f) Begin(rig, hold.StoneSeed, scale);
        _on = Math.Clamp(_on + (want ? dt / 0.25f : -dt / (_moving ? 0.28f : 1.05f)), 0f, 1f);
        if (_on <= 0f) { Reset(); return false; }
        _age += dt; _dt = dt; _root = root; _rotation = rotation; _scale = scale; _ground = groundY;
        if (want) _front = hold.Stone;

        float D(BodyJoint a, BodyJoint b) => Vector3.Distance(_from.Position[rig[a]], _from.Position[rig[b]]);
        float size = (D(BodyJoint.HipL, BodyJoint.KneeL) + D(BodyJoint.KneeL, BodyJoint.AnkleL)) / 0.86f;
        // the height the drawing goes by (BodySampler)
        _tall = Max(0.2f, 1.16f * scale.Y * (D(BodyJoint.Head, BodyJoint.Neck) + D(BodyJoint.Neck, BodyJoint.Chest) + D(BodyJoint.Chest, BodyJoint.Pelvis) + D(BodyJoint.Pelvis, BodyJoint.KneeL) + D(BodyJoint.KneeL, BodyJoint.AnkleL)));

        _aim!.CopyTransformsFrom(_from);
        // from nothing when the first try begins, not before
        _fights = standing && want && _try < 0 ? 1e-4f : Math.Clamp(_fights + (standing && want ? dt / 0.9f : -dt / 0.5f), 0f, 1f);
        if (_fights > 0f) Fight(_aim, rig, size, hold.StoneSeed, dt);

        float stone = Smooth(_on);
        int pelvis = rig[BodyJoint.Pelvis];
        foreach (int i in _order)
        {
            float high = Height(_last[i]);
            // hips cannot go anywhere on legs of stone
            float now = _along[i] >= 0f ? Smooth(Saturate((hold.Hands - _along[i] * scale.Y + 0.09f) / 0.11f)) : Reached(i == pelvis || i == rig.Root ? high - 0.12f : high);
            if (want) _seized[i] = Max(_seized[i], now);
            float give = Follows(_seized[i]);
            int p = _from.Parent[i];
            Vector3 at, aim; Quaternion turn, aimTurn;
            if (p < 0) { at = _from.Position[i]; turn = _from.Rotation[i]; aim = _aim.Position[i]; aimTurn = _aim.Rotation[i]; }
            else { Local(_from, i, p, out at, out turn); Local(_aim, i, p, out aim, out aimTurn); }
            _keptAt[i] = Vector3.Lerp(_keptAt[i], aim, give); _keptTurn[i] = Quaternion.Normalize(Quaternion.Slerp(_keptTurn[i], aimTurn, give));
            at = Vector3.Lerp(at, _keptAt[i], stone); turn = Quaternion.Normalize(Quaternion.Slerp(turn, _keptTurn[i], stone));
            if (p >= 0) { at = into.Position[p] + Vector3.Transform(at, into.Rotation[p]); turn = Quaternion.Normalize(into.Rotation[p] * turn); }
            into.Position[i] = at; into.Rotation[i] = turn; into.Dirty[i] = true;
        }
        for (int s = 0; s < 2; s++)
        {
            int ankle = rig[BodyJoint.AnkleL + s]; float give = Follows(_seized[ankle]);
            _foot[s] = Vector3.Lerp(_foot[s], _from.Position[ankle], give); _sole[s] = Quaternion.Normalize(Quaternion.Slerp(_sole[s], _from.Rotation[ankle], give));
        }
        // the hips go no farther than legs whose feet are fast can follow
        if (standing)
            for (int n = 0; n < 6; n++)
            {
                int s = n & 1, hip = rig[BodyJoint.HipL + s], knee = rig[BodyJoint.KneeL + s], ankle = rig[BodyJoint.AnkleL + s];
                Vector3 to = Vector3.Lerp(_from.Position[ankle], _foot[s], stone) - into.Position[hip]; float far = to.Length();
                float most = Max((Vector3.Distance(_from.Position[hip], _from.Position[knee]) + Vector3.Distance(_from.Position[knee], _from.Position[ankle])) * 0.991f, Vector3.Distance(_from.Position[hip], _from.Position[ankle]));
                if (far > most) into.TranslateSubtree(rig.Root, to * ((far - most) / far));
            }
        for (int s = 0; s < 2; s++)
        {
            int hip = rig[BodyJoint.HipL + s], knee = rig[BodyJoint.KneeL + s], ankle = rig[BodyJoint.AnkleL + s];
            if (!standing) continue;
            Bearing.Reach(into, hip, knee, ankle, Vector3.Lerp(_from.Position[ankle], _foot[s], stone), Vector3.UnitZ, true);
            into.RotateSubtree(ankle, into.Position[ankle], Quaternion.Normalize(Quaternion.Slerp(_from.Rotation[ankle], _sole[s], stone) * Quaternion.Conjugate(into.Rotation[ankle])));
        }
        Array.Copy(into.Position, _last, _last.Length);
        return true;
    }

    /// The same for a bone of a skeleton hung on this one (hair, face, ears): it stiffens where it is on the bone that carries it. Call after Step, each frame, for every such bone.
    public void Seize(int key, Vector3 on, Quaternion onTurn, ref Vector3 at, ref Quaternion turn)
    {
        if (_on <= 0f) return;
        Quaternion back = Quaternion.Conjugate(onTurn);
        Vector3 here = Vector3.Transform(at - on, back); Quaternion so = Quaternion.Normalize(back * turn);
        if (!_hung.TryGetValue(key, out var k)) k = (0f, here, so);
        k.Seized = Max(k.Seized, Reached(Height(on + Vector3.Transform(k.At, onTurn))));
        float give = Follows(k.Seized);
        k.At = Vector3.Lerp(k.At, here, give); k.Turn = Quaternion.Normalize(Quaternion.Slerp(k.Turn, so, give));
        _hung[key] = k;
        float stone = Smooth(_on);
        at = on + Vector3.Transform(Vector3.Lerp(here, k.At, stone), onTurn); turn = Quaternion.Normalize(onTurn * Quaternion.Slerp(so, k.Turn, stone));
    }

    float Height(Vector3 p) => (_root.Y + Vector3.Transform(p * _scale, _rotation).Y - _ground) / _tall;
    /// It grows heavy well before the stone is seen to arrive, and is fast once it has.
    float Reached(float high) => Smooth(Saturate((_front - high + 0.12f) / 0.135f));
    /// How much of the way to where it is wanted something so far gone still gets in this frame.
    float Follows(float seized)
    {
        float m = 1f - seized;
        return m > 0.999f ? 1f : m < 0.005f ? 0f : 1f - Exp(-_dt * 60f * m * m / (1.02f - m * m));
    }

    /// An arm bent so that its hand is at `to`. The elbow points where `pole` says rather than the way it happened to be bent, so it glides as the hand goes round and never flicks over;
    /// and the arm is neither folded shut nor pulled out straight, but comes up against either softly. g: how much of the pole counts, 0..1.
    static void Arm(TentacleModelPose pose, int a, int b, int c, Vector3 to, Vector3 pole, float g, ref float turned)
    {
        Vector3 pa = pose.Position[a], pb = pose.Position[b], pc = pose.Position[c];
        float l1 = Vector3.Distance(pa, pb), l2 = Vector3.Distance(pb, pc), all = l1 + l2;
        if (l1 < 1e-4f || l2 < 1e-4f || g <= 0f) return;
        Vector3 way = to - pa; float far = way.Length();
        if (far < 1e-4f) return;
        way /= far;
        float was = Vector3.Distance(pa, pc);
        float Over(float x, float least, float soft) => 0.5f * (x + least + Sqrt((x - least) * (x - least) + soft * soft));
        float eased = Over(far, 0.42f * all, 0.10f * all); eased = -Over(-eased, -0.975f * all, 0.05f * all);
        // by how far it is bent, not by how far it reaches: out of nearly straight, the elbow would leap for the least of a reach
        float Bent(float d) => Acos(Math.Clamp((l1 * l1 + l2 * l2 - d * d) / (2f * l1 * l2), -1f, 1f));
        far = Sqrt(Max(1e-6f, l1 * l1 + l2 * l2 - 2f * l1 * l2 * Cos(Lerp(Bent(was), Bent(eased), g))));
        Vector3 before = TentaclePoseMath.NormalizeOr(pc - pa, way), bent = Vector3.Transform(TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(pb - pa, before), Vector3.Zero), TentaclePoseMath.Swing(before, way)), aim = TentaclePoseMath.ProjectOnPlane(pole, way);
        aim = TentaclePoseMath.NormalizeOr(aim, TentaclePoseMath.SafePerpendicular(way));
        // from the way it was bent round to that, at an even pace
        Vector3 side = bent != Vector3.Zero && TentaclePoseMath.TrySignedAngle(bent, aim, way, out float round) ? Vector3.Transform(bent, Quaternion.CreateFromAxisAngle(way, (turned = g < 0.002f ? round : round + Tau * Round((turned - round) / Tau)) * g)) : aim;
        float along = (l1 * l1 - l2 * l2 + far * far) / (2f * far), high = Sqrt(Max(0f, l1 * l1 - along * along));
        Vector3 nb = pa + way * along + side * high, nc = pa + way * far;
        pose.RotateSubtree(a, pa, TentaclePoseMath.Swing(pb - pa, nb - pa));
        pose.RotateSubtree(b, pose.Position[b], TentaclePoseMath.Swing(pose.Position[c] - pose.Position[b], nc - pose.Position[b]));
    }

    static void Local(TentacleModelPose pose, int i, int p, out Vector3 at, out Quaternion turn)
    {
        Quaternion back = Quaternion.Conjugate(pose.Rotation[p]);
        at = Vector3.Transform(pose.Position[i] - pose.Position[p], back); turn = Quaternion.Normalize(back * pose.Rotation[i]);
    }

    void Learn(TentacleModelPose pose, BodyRig rig)
    {
        _from = pose.Clone(); _aim = pose.Clone(); int n = pose.Count;
        _keptAt = new Vector3[n]; _keptTurn = new Quaternion[n]; _last = new Vector3[n]; _seized = new float[n]; _along = new float[n];
        var order = new List<int>(n);
        for (int i = 0; i < n; i++) if (pose.Parent[i] < 0) order.AddRange(pose.Subtree(i));
        _order = order.ToArray();
    }

    void Begin(BodyRig rig, int seed, Vector3 scale)
    {
        Reset(); var pose = _from!;
        Array.Copy(pose.Position, _last, _last.Length);
        foreach (int i in _order) if (pose.Parent[i] is var p and >= 0) Local(pose, i, p, out _keptAt[i], out _keptTurn[i]); else { _keptAt[i] = pose.Position[i]; _keptTurn[i] = pose.Rotation[i]; }
        // how far up its arm from the wrist each bone is: the hands go first, and it climbs from there
        Array.Fill(_along, -1f);
        for (int s = 0; s < 2; s++)
        {
            int shoulder = rig[BodyJoint.ShoulderL + s], elbow = rig[BodyJoint.ElbowL + s], wrist = rig[BodyJoint.WristL + s];
            float fore = Vector3.Distance(pose.Position[elbow], pose.Position[wrist]), upper = Vector3.Distance(pose.Position[shoulder], pose.Position[elbow]);
            foreach (int i in pose.Subtree(shoulder)) _along[i] = fore + Min(upper, Vector3.Distance(pose.Position[i], pose.Position[elbow]));
            foreach (int i in pose.Subtree(elbow)) _along[i] = Min(fore, Vector3.Distance(pose.Position[i], pose.Position[wrist]));
            foreach (int i in pose.Subtree(wrist)) _along[i] = 0f;
            int ankle = rig[BodyJoint.AnkleL + s]; _foot[s] = pose.Position[ankle]; _sole[s] = pose.Rotation[ankle];
        }
        // the hands start from where they are
        Vector3 mid = (pose.Position[rig[BodyJoint.ShoulderL]] + pose.Position[rig[BodyJoint.ShoulderR]]) * 0.5f;
        Vector3 l = pose.Position[rig[BodyJoint.WristL]] - mid, r = pose.Position[rig[BodyJoint.WristR]] - mid;
        (_x[6], _x[7], _x[8], _x[9], _x[10], _x[11]) = (l.X, l.Y, l.Z, r.X, r.Y, r.Z);
        _x.CopyTo(_w, 0); _x.CopyTo(_goal, 0);
    }

    /// What they try with the next heave; never the same twice running.
    void Choose(int seed)
    {
        int s = seed + _count * 7919, was = _try;
        if (_count == 0) _try = 0;
        else
        {
            bool last = _front > Settles - 0.16f;
            int n = last ? Last.Length : Tries.Length, pick = (int)(Hash01(s + 11) * n) % n;
            _try = last ? Last[pick] : pick;
            if (_try == was) _try = last ? Last[(pick + 1) % n] : (pick + 1) % n;
        }
        _mirror = Hash01(s + 23) > 0.5f; _count++;
        _due[1] = _age; _due[0] = _age + HashRange(s + 41, 0.05f, 0.30f); _due[2] = _age + HashRange(s + 43, 0f, 0.45f); _due[3] = _age + HashRange(s + 47, 0f, 0.45f);
    }

    /// They fight it as someone stuck in slime does (Writhe, mired): one long heave up out of it with all of the body, rocking and trembling, until it draws them back down; with every heave the hands and
    /// the head try something else, and in between they sag. Arms, neck and back strain as a suspended body's do (TentacleRagdoll.Strain).
    void Fight(TentacleModelPose pose, BodyRig rig, float size, int seed, float dt)
    {
        const float Pace = 1.15f;
        _writhe.Step(dt * Pace, seed & 1023, 1f, 0.25f, mired: true);
        bool heaves = _writhe.Straining; if (heaves && !_heaving && (_front < Settles || _count == 0)) Choose(seed); _heaving = heaves;
        for (int i = 0; i < 4 && _count > 1 && _front >= Settles; i++) if (_due[i] > _age + 0.1f) _due[i] = _age + 0.1f;
        Try t = _try < 0 ? default : Tries[_try];
        float side = _mirror ? -1f : 1f, effort = _writhe.Effort;
        Vector3 l = _mirror ? t.Right * new Vector3(-1f, 1f, 1f) : t.Left, r = _mirror ? t.Left * new Vector3(-1f, 1f, 1f) : t.Right;
        // how much of what they try is left when they sag; the last of it they do not give up
        float push = Lerp(Lerp(0.40f, 0.85f, Smooth(Saturate((_front - Settles + 0.12f) / 0.12f))), 1f, effort), fight = 0.35f + 0.65f * effort, clock = _age * Pace;
        if (_try >= 0)
        {
            Span<float> to = [t.Lean * 0.75f, t.Side * side, t.Turn * side * 0.8f, t.Down, t.Look * side, t.Tip * side, l.X * size, l.Y * size, l.Z * size, r.X * size, r.Y * size, r.Z * size,
                              t.Hips.X * side * size, t.Hips.Y * size, t.Hips.Z * size];
            ReadOnlySpan<float> sag = [11f, 0f, 0f, 17f, 0f, 0f, 0.23f * size, -0.37f * size, 0.21f * size, -0.23f * size, -0.37f * size, 0.21f * size, 0f, -0.02f * size, 0f];
            Vector3 back = TentacleRagdoll.Strain(2, clock) * (fight * 57.3f * 1.6f), neck = TentacleRagdoll.Strain(4, clock) * (fight * 57.3f);
            for (int i = 0; i < Springs; i++)
            {
                // the head leads, the trunk goes after it, and the hands each in their own time
                int part = i < 3 || i is >= 12 and < 15 ? 0 : i < 6 ? 1 : i < 9 ? 2 : 3;
                if (i < 15 && _age >= _due[part]) _goal[i] = to[i];
                float goal = i switch
                {
                    0 => Lerp(sag[0], _goal[0], push) - 9f * effort + back.X, 1 => Lerp(sag[1], _goal[1], push) + back.Z, 2 => Lerp(sag[2], _goal[2], push) + back.Y,
                    3 => Lerp(sag[3], _goal[3], push) + neck.X, 4 => Lerp(sag[4], _goal[4], push) + neck.Y, 5 => Lerp(sag[5], _goal[5], push) + neck.Z,
                    < 15 => Lerp(sag[i], _goal[i], push),
                    // the arms at the shoulder and the elbow, by turns
                    15 or 18 => TentacleRagdoll.Strain(i == 15 ? 6 : 7, clock).X * fight * 1.3f, 16 or 19 => TentacleRagdoll.Strain(i == 16 ? 6 : 7, clock).Z * fight * 1.3f, _ => TentacleRagdoll.Strain(i == 17 ? 8 : 9, clock).X * fight,
                };
                // wanted, then set out for, then reached: three steps, so nothing starts or stops with a jerk
                float omega = i >= 15 ? 9f : part switch { 0 => 4.2f, 1 => 5.2f, _ => 5.6f };
                _w[i] += (goal - _w[i]) * (1f - Exp(-dt / (i >= 15 ? 0.09f : 0.20f)));
                _v[i] += ((_w[i] - _x[i]) * omega * omega - 2f * 0.92f * omega * _v[i]) * dt; _x[i] += _v[i] * dt;
            }
        }
        float g = _try < 0 ? 0f : Smooth(_fights); const float Deg = PI / 180f;
        Vector3 At(BodyJoint j) => pose.Position[rig[j]];
        // the heave itself: the hips work loose from a crouch until the stone has them, and then the back does it alone
        float fast = SeizedAt(rig[BodyJoint.Pelvis]); Vector3 swung = _writhe.Hips, thrown = _writhe.Chest;
        Vector3 hips = (new Vector3(_x[12], _x[13] - 0.055f * size, _x[14]) + new Vector3(swung.X, Max(0f, swung.Y) * 0.6f, swung.Z) * size) * g;
        pose.TranslateSubtree(rig.Root, hips);
        float turn = (_x[2] * Deg - _writhe.Twist * 0.8f) * g; Quaternion round = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn);
        pose.RotateSubtree(rig.Root, At(BodyJoint.Pelvis), Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn * 0.16f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, _x[0] * Deg * g * 0.12f));
        void Bend(BodyJoint j, float down, float tip, float about, Quaternion frame)
        {
            Quaternion q = frame * (Quaternion.CreateFromAxisAngle(Vector3.UnitY, about) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, down) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, tip)) * Quaternion.Conjugate(frame);
            pose.RotateSubtree(rig[j], At(j), Quaternion.Normalize(q));
        }
        float lean = (_x[0] * Deg + (thrown.Z - swung.Z) / 0.42f) * g, over = (_x[1] * Deg - Atan2(thrown.X - swung.X * Lerp(0.6f, -0.9f, fast), 0.42f)) * g;
        Bend(BodyJoint.Spine1, lean * 0.30f, over * 0.34f, turn * 0.22f, Quaternion.Identity);
        Bend(BodyJoint.Spine2, lean * 0.30f, over * 0.33f, turn * 0.28f, Quaternion.Identity);
        Bend(BodyJoint.Chest, lean * 0.28f, over * 0.33f, turn * 0.34f, Quaternion.Identity);
        Bend(BodyJoint.Neck, _x[3] * Deg * g * 0.42f, _x[5] * Deg * g * 0.4f, _x[4] * Deg * g * 0.42f, round);
        Bend(BodyJoint.Head, _x[3] * Deg * g * 0.58f, _x[5] * Deg * g * 0.6f, _x[4] * Deg * g * 0.58f, round);

        for (int s = 0; s < 2; s++)
        {
            Vector3 mid = (At(BodyJoint.ShoulderL) + At(BodyJoint.ShoulderR)) * 0.5f, hand = new(_x[6 + s * 3], _x[7 + s * 3], _x[8 + s * 3]);
            // round the trunk, not through it
            float near = Sqrt(hand.X * hand.X / (0.21f * 0.21f) + hand.Z * hand.Z / (0.18f * 0.18f)) / size;
            // always out in front: pushed out whichever way is nearest, it would leap across as it passed the middle
            if (near < 1f) { float wide = hand.X / (0.21f * size); hand.Z = Lerp(hand.Z, 0.18f * size * Sqrt(Max(0f, 1f - wide * wide)), Smooth(Saturate((1f - near) / 0.6f)) * Smooth(Saturate((0.12f - hand.Y / size) / 0.30f))); }
            BodyJoint shoulder = BodyJoint.ShoulderL + s, elbow = BodyJoint.ElbowL + s, wrist = BodyJoint.WristL + s;
            // and past its own shoulder in a wider bow, or the folded arm would whip round
            Vector3 off = (hand - Vector3.Transform(At(shoulder) - mid, Quaternion.Conjugate(round))) / size;
            hand.Z += 0.20f * size * Exp(-off.LengthSquared() / (0.24f * 0.24f));
            Vector3 to = Vector3.Lerp(At(wrist), mid + Vector3.Transform(hand, round), g);
            // the collarbone goes with a raised arm
            int collar = s == 0 ? rig.ClavicleL : rig.ClavicleR;
            if (collar >= 0)
            {
                Vector3 way = Vector3.Transform(TentaclePoseMath.NormalizeOr(to - At(shoulder), -Vector3.UnitY), Quaternion.Conjugate(round));
                Quaternion lift = Quaternion.Slerp(Quaternion.Identity, TentacleShoulderGirdle.Rotation(TentacleShoulderGirdle.PoseFor(way), s == 0 ? 1f : -1f), g);
                pose.RotateSubtree(collar, pose.Position[collar], Quaternion.Normalize(round * lift * Quaternion.Conjugate(round)));
            }
            Arm(pose, rig[shoulder], rig[elbow], rig[wrist], to, Vector3.Normalize(Vector3.Transform(new Vector3(s == 0 ? 0.55f : -0.55f, -0.65f, -0.45f), round)), g, ref _bend[s]);
            // and strains: swung at the shoulder, drawn in at the elbow
            pose.RotateSubtree(rig[shoulder], At(shoulder), Quaternion.Normalize(round * Quaternion.CreateFromAxisAngle(Vector3.UnitX, _x[15 + s * 3] * g) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, _x[16 + s * 3] * g) * Quaternion.Conjugate(round)));
            Vector3 hinge = Vector3.Cross(At(elbow) - At(shoulder), At(wrist) - At(elbow));
            if (hinge.LengthSquared() > 1e-8f) pose.RotateSubtree(rig[elbow], At(elbow), Quaternion.CreateFromAxisAngle(Vector3.Normalize(hinge), _x[17 + s * 3] * g));
        }
    }
}
