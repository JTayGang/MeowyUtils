namespace RealDebuffs.Effects.Framework.Anatomy;

/// Dalamud-free copy of a skeleton's model-space bone transforms: the Havok layer reads the live pose into one, the pure solver and retargeter edit it with rigid subtree operations, and only bones flagged Dirty are written back. A bone's model rotation is turn * rotation after a world-space turn, and positions rotate about the pivot (as in the Havok code).
public sealed class TentacleModelPose
{
    public readonly int Count;
    public readonly int[] Parent;
    public readonly Vector3[] Position;
    public readonly Quaternion[] Rotation;
    public readonly bool[] Dirty;

    readonly List<int>[] _children;
    readonly int[]?[] _subtreeCache;

    public TentacleModelPose(int count, ReadOnlySpan<int> parents)
    {
        if (count <= 0 || parents.Length < count) throw new ArgumentException("pose needs one parent index per bone");
        Count = count;
        Parent = new int[count];
        Position = new Vector3[count];
        Rotation = new Quaternion[count];
        Dirty = new bool[count];
        _children = new List<int>[count];
        _subtreeCache = new int[]?[count];
        for (int i = 0; i < count; i++)
        {
            Rotation[i] = Quaternion.Identity;
            _children[i] = new List<int>(2);
        }
        for (int i = 0; i < count; i++)
        {
            int p = parents[i];
            Parent[i] = p >= 0 && p < count && p != i ? p : -1;
            if (Parent[i] >= 0) _children[Parent[i]].Add(i);
        }
    }

    public TentacleModelPose Clone()
    {
        var copy = new TentacleModelPose(Count, Parent);
        Array.Copy(Position, copy.Position, Count);
        Array.Copy(Rotation, copy.Rotation, Count);
        return copy;
    }

    public void CopyTransformsFrom(TentacleModelPose other)
    {
        if (other.Count != Count) throw new ArgumentException("pose size mismatch");
        Array.Copy(other.Position, Position, Count);
        Array.Copy(other.Rotation, Rotation, Count);
        Array.Clear(Dirty, 0, Count);
    }

    public void ClearDirty() => Array.Clear(Dirty, 0, Count);

    /// The bone and every descendant, parents before children.
    public int[] Subtree(int root)
    {
        if ((uint)root >= (uint)Count) return Array.Empty<int>();
        if (_subtreeCache[root] is { } cached) return cached;
        var order = new List<int> { root };
        for (int i = 0; i < order.Count; i++)
            foreach (int child in _children[order[i]])
                if (order.Count < Count) order.Add(child);
        return _subtreeCache[root] = order.ToArray();
    }

    public bool IsDescendant(int ancestor, int candidate)
    {
        if ((uint)ancestor >= (uint)Count || (uint)candidate >= (uint)Count) return false;
        int current = candidate;
        for (int guard = 0; guard < Count && current >= 0; guard++)
        {
            if (current == ancestor) return true;
            current = Parent[current];
        }
        return false;
    }

    /// Lowest bone that is an ancestor of (or equal to) every listed bone; -1 when they share no root.
    public int CommonAncestor(ReadOnlySpan<int> bones)
    {
        if (bones.Length == 0) return -1;
        // Walk the first bone's ancestor chain upward and keep the first one that contains all the others.
        int candidate = bones[0];
        for (int guard = 0; guard <= Count && candidate >= 0; guard++)
        {
            bool all = true;
            for (int i = 1; i < bones.Length && all; i++) all = IsDescendant(candidate, bones[i]);
            if (all) return candidate;
            candidate = Parent[candidate];
        }
        return -1;
    }

    /// Rigidly rotates the bone and its descendants about a model-space pivot.
    public void RotateSubtree(int root, Vector3 pivot, Quaternion turn)
    {
        if (IsIdentity(turn)) return;
        foreach (int i in Subtree(root))
        {
            Position[i] = pivot + Vector3.Transform(Position[i] - pivot, turn);
            Rotation[i] = Quaternion.Normalize(turn * Rotation[i]);
            Dirty[i] = true;
        }
    }

    public void TranslateSubtree(int root, Vector3 delta)
    {
        if (delta.LengthSquared() < 1e-14f) return;
        foreach (int i in Subtree(root))
        {
            Position[i] += delta;
            Dirty[i] = true;
        }
    }

    public static bool IsIdentity(Quaternion q)
        => Abs(q.W) > 0.9999995f && new Vector3(q.X, q.Y, q.Z).LengthSquared() < 1e-12f;
}

/// Pure math helpers shared by tentacle simulation, rigging and tests.
public static class TentaclePoseMath
{
    public static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public static bool IsFinite(Quaternion q)
        => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    public static Vector3 NormalizeOr(Vector3 v, Vector3 fallback)
        => v.LengthSquared() > 1e-12f && IsFinite(v) ? Vector3.Normalize(v) : fallback;

    public static Vector3 ProjectOnPlane(Vector3 v, Vector3 unitNormal) => v - unitNormal * Vector3.Dot(v, unitNormal);

    internal static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f ? Vector3.UnitY : Vector3.UnitX;
        return NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }

    internal static Vector3 CubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    /// Shortest rotation taking from onto to; a 180° turn uses oppositeAxis.
    public static Quaternion Swing(Vector3 from, Vector3 to, Vector3 oppositeAxis = default)
    {
        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f) return Quaternion.Identity;
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 axis = Vector3.Cross(from, oppositeAxis);
            if (axis.LengthSquared() < 1e-8f) axis = Vector3.Cross(from, Vector3.UnitY);
            if (axis.LengthSquared() < 1e-8f) axis = Vector3.Cross(from, Vector3.UnitX);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), PI);
        }
        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }

    /// Signed angle from a to b about a unit axis, after projecting both onto its plane.
    public static bool TrySignedAngle(Vector3 a, Vector3 b, Vector3 unitAxis, out float radians)
    {
        radians = 0f;
        a = ProjectOnPlane(a, unitAxis);
        b = ProjectOnPlane(b, unitAxis);
        if (a.LengthSquared() < 1e-10f || b.LengthSquared() < 1e-10f) return false;
        a = Vector3.Normalize(a);
        b = Vector3.Normalize(b);
        radians = Atan2(Vector3.Dot(unitAxis, Vector3.Cross(a, b)), Math.Clamp(Vector3.Dot(a, b), -1f, 1f));
        return float.IsFinite(radians);
    }

    public static float AngleBetween(Quaternion a, Quaternion b)
    {
        float d = Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2f * Acos(Saturate(d));
    }

    /// True when a snapshot was taken no longer ago than maxAgeSeconds and not in the future.
    public static bool IsSnapshotFresh(long nowTicks, long sampleTicks, long frequency, double maxAgeSeconds)
    {
        if (frequency <= 0 || sampleTicks <= 0 || nowTicks < sampleTicks
            || !double.IsFinite(maxAgeSeconds) || maxAgeSeconds <= 0d)
            return false;

        return (nowTicks - sampleTicks) / (double)frequency <= maxAgeSeconds;
    }

    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Saturate((x - edge0) / Max(1e-6f, edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    /// Orthonormal frame from an origin axis and a side hint (Gram–Schmidt): X = side, Y = axis, Z = X×Y.
    public static Quaternion FrameRotation(Vector3 axis, Vector3 sideHint)
    {
        Vector3 y = NormalizeOr(axis, Vector3.UnitY);
        Vector3 x = ProjectOnPlane(sideHint, y);
        if (x.LengthSquared() < 1e-10f)
            x = ProjectOnPlane(Abs(y.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ, y);
        x = Vector3.Normalize(x);
        Vector3 z = Vector3.Cross(x, y);
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}

/// How the clavicle and scapula move with the upper arm (scapulohumeral rhythm). A real arm does not reach overhead from the ball joint alone: past about 30° of elevation roughly one degree in four or five comes from the clavicle lifting, and it also rolls backward; reaching forward protracts the girdle and reaching back retracts it. Directions are in the thorax frame: +X left, +Y up the spine, +Z front.
public static class TentacleShoulderGirdle
{
    const float Deg = PI / 180f;
    const float SetPhase = 30f * Deg;          // the girdle barely moves below this
    const float Rhythm = 0.24f;                // clavicle radians per radian of arm elevation above the setting phase
    public const float MaxElevation = 30f * Deg;
    const float MaxProtraction = 15f * Deg, MaxRetraction = 20f * Deg;
    /// Backward roll of the clavicle about its own length, per radian of its elevation.
    public const float AxialRoll = 0.5f;
    /// Clavicle length as a fraction of the half shoulder width, for code that only has the shoulder joints.
    public const float LengthOfShoulderHalf = 0.74f;

    /// Girdle pose (X = elevation, Y = protraction, radians) that goes with an upper arm pointing along upperArm.
    public static Vector2 PoseFor(Vector3 upperArm)
    {
        Vector3 d = TentaclePoseMath.NormalizeOr(upperArm, -Vector3.UnitY);
        float arm = Acos(Math.Clamp(-d.Y, -1f, 1f)); // 0 hanging, PI straight up
        float elevation = Min(MaxElevation, Max(0f, arm - SetPhase) * Rhythm);
        float protraction = d.Z >= 0f ? MaxProtraction * d.Z * (1f - d.Y * d.Y) : MaxRetraction * d.Z;
        return new Vector2(elevation, protraction);
    }

    /// Rotation of one clavicle, about its inner end, in the thorax frame. side is +1 for the left, -1 for the right.
    public static Quaternion Rotation(Vector2 pose, float side)
        => Quaternion.CreateFromAxisAngle(Vector3.UnitY, -side * pose.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * pose.X);

    // Anchors assume only half the rise: the girdle arrives after the arm does, and elbows left a little soft look better than
    // ones yanked straight.
    const float AnchorShare = 0.5f;

    /// Where to assume the shoulder joint is for an arm raised to armElevation (0 hanging, PI straight up), relative to its resting place, when laying out hold anchors.
    public static Vector3 ShoulderShift(float armElevation, float shoulderHalf, float side)
    {
        float elevation = Min(MaxElevation, Max(0f, armElevation - SetPhase) * Rhythm);
        float length = shoulderHalf * LengthOfShoulderHalf;
        return new Vector3(-side * length * (1f - Cos(elevation)), length * Sin(elevation), 0f) * AnchorShare;
    }
}
