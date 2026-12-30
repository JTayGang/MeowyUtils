namespace RealDebuffs.Effects.Framework.Anatomy;

/// Lays a hand flat on the ground with the fingers spread, weighted by how close to the ground the wrist is. The wrist is
/// turned to bring the palm level (the forearm takes half the twist), then each finger is straightened and fanned.
public sealed class HandPose
{
    // Index, middle, ring, little, thumb: how far each points away from the hand's line, toward the thumb's side (radians).
    static readonly string[] Names = { "j_hito", "j_naka", "j_kusu", "j_ko", "j_oya" };
    static readonly float[] Fan = { 0.20f, 0.02f, -0.17f, -0.37f, 0.80f };

    readonly TentacleModelPose _bind;
    readonly int[] _elbow = new int[2], _hand = new int[2];
    readonly int[,] _a = new int[2, 5], _b = new int[2, 5];

    public HandPose(TentacleModelPose bind, Func<string, int> find)
    {
        _bind = bind;
        for (int i = 0; i < 2; i++)
        {
            string s = i == 0 ? "_l" : "_r";
            _elbow[i] = find("j_ude_b" + s);
            _hand[i] = find("j_te" + s);
            for (int f = 0; f < 5; f++)
            {
                _a[i, f] = find(Names[f] + "_a" + s);
                _b[i, f] = find(Names[f] + "_b" + s);
            }
        }
    }

    public bool Ready => _hand[0] >= 0 && _hand[1] >= 0 && _a[0, 0] >= 0 && _a[0, 1] >= 0 && _a[0, 3] >= 0
        && _a[1, 0] >= 0 && _a[1, 1] >= 0 && _a[1, 3] >= 0;

    // Fastest a hand is turned on its own account. Whatever the choice of palm, heading or weight does from one frame to
    // the next, the hand gets there at this pace instead of jumping.
    const float TurnRate = 4.5f;      // rad/s
    const float ForearmRate = 3f;     // rad/s
    const float WeightRate = 3.5f;    // of the whole way, per second

    struct State
    {
        public bool Live, PalmUp;
        public float Weight, Twist, Applied;
        public Vector3 Heading;
        public Quaternion Hand;
    }

    readonly State[] _state = new State[2];

    public void Reset() => Array.Clear(_state);

    /// floor: the ground's height in model space. palmsDown: the hands bear weight or the body faces the ground; otherwise a
    /// hand keeps whichever side is already nearer the floor (a body on its back rests them palm up). dt: the frame time,
    /// by which changes are paced; 0 applies the whole thing at once.
    public void Apply(TentacleModelPose pose, float floor, float weight, bool palmsDown, float scale = 1f, float dt = 0f)
    {
        if (!Ready) return;
        if (weight <= 0f) { Reset(); return; }
        for (int i = 0; i < 2; i++)
        {
            ref State state = ref _state[i];
            float height = (pose.Position[_hand[i]].Y - floor) / Max(0.2f, scale);
            float wanted = Saturate(weight) * (1f - TentaclePoseMath.SmoothStep(0.11f, 0.24f, height));
            if (!state.Live)
            {
                if (wanted <= 0.001f) continue;
                state = new State { Live = true, Hand = pose.Rotation[_hand[i]] };
                Frame(pose, i, out _, out Vector3 palm);
                state.PalmUp = !palmsDown && palm.Y >= 0.35f;
            }

            state.Weight = dt > 0f ? MoveToward(state.Weight, wanted, WeightRate * dt) : wanted;
            Flatten(pose, i, ref state, palmsDown, dt);
        }
    }

    static float MoveToward(float from, float to, float step) => from + Math.Clamp(to - from, -step, step);

    bool Frame(TentacleModelPose pose, int side, out Vector3 along, out Vector3 palm)
    {
        Vector3 wrist = pose.Position[_hand[side]];
        along = pose.Position[_a[side, 1]] - wrist;
        Vector3 across = pose.Position[_a[side, 0]] - pose.Position[_a[side, 3]];   // little finger to index
        // Mirrored hands: the same order of fingers gives opposite normals, so the right hand's is taken the other way.
        palm = side == 0 ? Vector3.Cross(along, across) : Vector3.Cross(across, along);
        if (along.LengthSquared() < 1e-8f || palm.LengthSquared() < 1e-10f) return false;
        along = Vector3.Normalize(along);
        palm = Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(Vector3.Normalize(palm), along));
        return true;
    }

    /// The turn taking one (line, normal) pair of directions onto another.
    static Quaternion Between(Vector3 fromAlong, Vector3 fromNormal, Vector3 toAlong, Vector3 toNormal)
    {
        Quaternion first = TentaclePoseMath.Swing(fromNormal, toNormal, fromAlong);
        Vector3 carried = Vector3.Transform(fromAlong, first);
        TentaclePoseMath.TrySignedAngle(carried, toAlong, toNormal, out float angle);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(toNormal, angle) * first);
    }

    void Flatten(TentacleModelPose pose, int side, ref State state, bool palmsDown, float dt)
    {
        float w = state.Weight;
        Quaternion animated = pose.Rotation[_hand[side]];
        if (!Frame(pose, side, out Vector3 along, out Vector3 palm)) return;
        // Which side goes down changes only when the hand is clearly turned the other way, not at a single boundary.
        state.PalmUp = !palmsDown && (state.PalmUp ? palm.Y > 0.05f : palm.Y > 0.65f);
        Vector3 normal = state.PalmUp ? Vector3.UnitY : -Vector3.UnitY;

        Vector3 forearm = _elbow[side] >= 0 ? pose.Position[_hand[side]] - pose.Position[_elbow[side]] : along;
        // Fingers lie the way they already point; a hand pointing straight down or up takes the forearm's heading, and one
        // with neither to go by keeps the heading it had.
        Vector3 level = new Vector3(along.X, 0f, along.Z) + new Vector3(forearm.X, 0f, forearm.Z) / Max(0.05f, forearm.Length()) * 0.6f;
        bool had = state.Heading.LengthSquared() > 0.5f;
        if (level.LengthSquared() > 0.06f || !had)
        {
            Vector3 aim = TentaclePoseMath.NormalizeOr(level, Vector3.UnitZ);
            if (had && dt > 0f && TentaclePoseMath.TrySignedAngle(state.Heading, aim, Vector3.UnitY, out float off))
                aim = Vector3.Transform(state.Heading, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Math.Clamp(off, -TurnRate * dt, TurnRate * dt)));
            state.Heading = aim;
        }
        Vector3 heading = state.Heading;

        // The forearm takes half of the twist about its own length.
        if (_elbow[side] >= 0 && forearm.LengthSquared() > 1e-8f)
        {
            Vector3 axis = Vector3.Normalize(forearm);
            Quaternion whole = Between(along, palm, heading, normal);
            if (whole.W < 0f) whole = Quaternion.Negate(whole);
            float twist = 2f * Atan2(Vector3.Dot(new Vector3(whole.X, whole.Y, whole.Z), axis), whole.W);
            // Near half a turn the two ways round look equally short; stay with the one already taken.
            twist += 2f * PI * MathF.Round((state.Twist - twist) / (2f * PI));
            if (Abs(twist) > 1.2f * PI) twist -= 2f * PI * Math.Sign(twist);
            state.Twist = twist;
            state.Applied = dt > 0f ? MoveToward(state.Applied, twist * 0.5f * w, ForearmRate * dt) : twist * 0.5f * w;
            pose.RotateSubtree(_elbow[side], pose.Position[_elbow[side]], Quaternion.CreateFromAxisAngle(axis, state.Applied));
            if (!Frame(pose, side, out along, out palm)) return;
        }

        Quaternion full = Quaternion.Normalize(Between(along, palm, heading, normal) * pose.Rotation[_hand[side]]);
        Quaternion target = Quaternion.Slerp(pose.Rotation[_hand[side]], full, w);
        if (dt > 0f)
        {
            float away = TentaclePoseMath.AngleBetween(state.Hand, target);
            if (away > TurnRate * dt) target = Quaternion.Slerp(state.Hand, target, TurnRate * dt / away);
        }
        state.Hand = Quaternion.Normalize(target);
        pose.RotateSubtree(_hand[side], pose.Position[_hand[side]], Quaternion.Normalize(state.Hand * Quaternion.Conjugate(pose.Rotation[_hand[side]])));
        // Done once the hold on the hand has faded out and the hand has caught up with the animation again.
        if (w <= 0.001f && TentaclePoseMath.AngleBetween(state.Hand, animated) < 0.02f) state.Live = false;
        if (!Frame(pose, side, out along, out palm)) return;

        // Fan the fingers in the plane of the palm, toward and away from the thumb.
        Vector3 across = pose.Position[_a[side, 0]] - pose.Position[_a[side, 3]];
        Vector3 thumbward = TentaclePoseMath.NormalizeOr(
            TentaclePoseMath.ProjectOnPlane(TentaclePoseMath.ProjectOnPlane(across, palm), along), Vector3.UnitX);
        for (int f = 0; f < 5; f++)
        {
            int a = _a[side, f], b = _b[side, f];
            if (a < 0 || b < 0) continue;
            Vector3 current = pose.Position[b] - pose.Position[a];
            Vector3 wanted = along * Cos(Fan[f]) + thumbward * Sin(Fan[f]);
            Quaternion swing = Quaternion.Slerp(Quaternion.Identity, TentaclePoseMath.Swing(current, wanted, palm), w);
            pose.RotateSubtree(a, pose.Position[a], Quaternion.Normalize(swing));

            // The outer joint straightens to how it sits on the inner one in the reference pose.
            Quaternion straight = pose.Rotation[a] * Quaternion.Conjugate(_bind.Rotation[a]) * _bind.Rotation[b];
            Quaternion uncurl = Quaternion.Normalize(straight * Quaternion.Conjugate(pose.Rotation[b]));
            if (uncurl.W < 0f) uncurl = Quaternion.Negate(uncurl);
            pose.RotateSubtree(b, pose.Position[b], Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, uncurl, w)));
        }
    }
}
