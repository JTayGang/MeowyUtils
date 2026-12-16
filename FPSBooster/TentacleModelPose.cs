using System;
using System.Collections.Generic;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Dalamud-free copy of a skeleton's model-space bone transforms. The Havok layer reads the live pose into one
/// of these, the pure solver/retargeter edits it with rigid subtree operations, and only bones flagged
/// <see cref="Dirty"/> are written back. Rotation convention matches the Havok code: a bone's model rotation
/// is <c>turn * rotation</c> after a world-space turn, and positions rotate about the pivot.
/// </summary>
public sealed class TentacleModelPose
{
    public readonly int Count;
    public readonly int[] Parent;
    public readonly Vector3[] Position;
    public readonly Quaternion[] Rotation;
    public readonly bool[] Dirty;

    private readonly List<int>[] _children;
    private readonly int[]?[] _subtreeCache;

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

    /// <summary>The bone and every descendant, parents before children.</summary>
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

    /// <summary>Lowest bone that is an ancestor of (or equal to) every listed bone; -1 when they share no root.</summary>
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

    /// <summary>Rigidly rotates the bone and its descendants about a model-space pivot.</summary>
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
        => MathF.Abs(q.W) > 0.9999995f && new Vector3(q.X, q.Y, q.Z).LengthSquared() < 1e-12f;
}

/// <summary>Small rotation helpers shared by the retargeter and its tests.</summary>
public static class TentaclePoseMath
{
    public static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public static bool IsFinite(Quaternion q)
        => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    public static Vector3 NormalizeOr(Vector3 v, Vector3 fallback)
        => v.LengthSquared() > 1e-12f && IsFinite(v) ? Vector3.Normalize(v) : fallback;

    public static Vector3 ProjectOnPlane(Vector3 v, Vector3 unitNormal) => v - unitNormal * Vector3.Dot(v, unitNormal);

    /// <summary>Shortest rotation taking <paramref name="from"/> onto <paramref name="to"/>; a 180° turn uses <paramref name="oppositeAxis"/>.</summary>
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
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }

    /// <summary>Signed angle from <paramref name="a"/> to <paramref name="b"/> about a unit axis, after projecting both onto its plane.</summary>
    public static bool TrySignedAngle(Vector3 a, Vector3 b, Vector3 unitAxis, out float radians)
    {
        radians = 0f;
        a = ProjectOnPlane(a, unitAxis);
        b = ProjectOnPlane(b, unitAxis);
        if (a.LengthSquared() < 1e-10f || b.LengthSquared() < 1e-10f) return false;
        a = Vector3.Normalize(a);
        b = Vector3.Normalize(b);
        radians = MathF.Atan2(Vector3.Dot(unitAxis, Vector3.Cross(a, b)), Math.Clamp(Vector3.Dot(a, b), -1f, 1f));
        return float.IsFinite(radians);
    }

    public static float AngleBetween(Quaternion a, Quaternion b)
    {
        float d = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2f * MathF.Acos(Math.Clamp(d, 0f, 1f));
    }

    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-6f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Orthonormal frame from an origin axis and a side hint (Gram–Schmidt): X = side, Y = axis, Z = X×Y.</summary>
    public static Quaternion FrameRotation(Vector3 axis, Vector3 sideHint)
    {
        Vector3 y = NormalizeOr(axis, Vector3.UnitY);
        Vector3 x = ProjectOnPlane(sideHint, y);
        if (x.LengthSquared() < 1e-10f)
            x = ProjectOnPlane(MathF.Abs(y.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ, y);
        x = Vector3.Normalize(x);
        Vector3 z = Vector3.Cross(x, y);
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
