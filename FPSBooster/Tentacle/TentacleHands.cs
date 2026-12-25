namespace FPSBooster;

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

    /// floor: the ground's height in model space. palmsDown: the hands bear weight or the body faces the ground; otherwise a
    /// hand keeps whichever side is already nearer the floor (a body on its back rests them palm up).
    public void Apply(TentacleModelPose pose, float floor, float weight, bool palmsDown, float scale = 1f)
    {
        if (!Ready || weight <= 0f) return;
        for (int i = 0; i < 2; i++)
        {
            float height = (pose.Position[_hand[i]].Y - floor) / Max(0.2f, scale);
            float w = Saturate(weight) * (1f - TentaclePoseMath.SmoothStep(0.11f, 0.22f, height));
            if (w > 0.001f) Flatten(pose, i, w, palmsDown);
        }
    }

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

    void Flatten(TentacleModelPose pose, int side, float w, bool palmsDown)
    {
        if (!Frame(pose, side, out Vector3 along, out Vector3 palm)) return;
        // Palm up only for a hand already clearly turned that way.
        Vector3 normal = palmsDown || palm.Y < 0.35f ? -Vector3.UnitY : Vector3.UnitY;

        Vector3 forearm = _elbow[side] >= 0 ? pose.Position[_hand[side]] - pose.Position[_elbow[side]] : along;
        // Fingers lie the way they already point; a hand pointing straight down or up takes the forearm's heading.
        Vector3 level = new Vector3(along.X, 0f, along.Z) + new Vector3(forearm.X, 0f, forearm.Z) * 0.6f;
        if (level.LengthSquared() < 1e-5f) level = Vector3.UnitZ;
        Vector3 heading = Vector3.Normalize(level);

        // The forearm takes half of the twist about its own length.
        if (_elbow[side] >= 0 && forearm.LengthSquared() > 1e-8f)
        {
            Vector3 axis = Vector3.Normalize(forearm);
            Quaternion whole = Between(along, palm, heading, normal);
            if (whole.W < 0f) whole = Quaternion.Negate(whole);
            float twist = 2f * Atan2(Vector3.Dot(new Vector3(whole.X, whole.Y, whole.Z), axis), whole.W);
            pose.RotateSubtree(_elbow[side], pose.Position[_elbow[side]], Quaternion.CreateFromAxisAngle(axis, twist * 0.5f * w));
            if (!Frame(pose, side, out along, out palm)) return;
        }

        Quaternion turn = Quaternion.Slerp(Quaternion.Identity, Between(along, palm, heading, normal), w);
        pose.RotateSubtree(_hand[side], pose.Position[_hand[side]], Quaternion.Normalize(turn));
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
