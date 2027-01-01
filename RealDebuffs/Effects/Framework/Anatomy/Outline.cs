namespace RealDebuffs.Effects.Framework.Anatomy;

/// A tapered capsule that rides on a bone, in the bone's own frame as it was modelled.
public readonly record struct OutlinePart(string Bone, Vector3 A, Vector3 B, float Ra, float Rb);

/// Where a character's models reach beyond the capsules of a bare body: hair, a tail, ears, shoes, wide clothes. Measured from the vertices they are made of, a mod's as
/// well as the game's, so it is as big as they are. Plain math; LimbReader reads the files on a worker and BodySampler carries the result along with the bones.
public static class Outline
{
    public const int Most = 72;

    /// loose: this model swings by itself, so all of it counts; otherwise only what the body's capsules (two float4 each, in the same reference pose) leave out.
    /// find: a bone's place in that pose, or null when the character has no such bone. k: their size, 1 for 1.7 yalms.
    public static List<OutlinePart> Measure(IEnumerable<(IReadOnlyList<ModelVertex> Skin, bool Loose)> models, Func<string, (Vector3 At, Quaternion Turn)?> find, ReadOnlySpan<Vector4> body, float margin, float k)
    {
        var bones = new Dictionary<string, (Vector3 At, Quaternion Turn)?>(StringComparer.Ordinal);
        (Vector3 At, Quaternion Turn)? Bone(string name) { if (!bones.TryGetValue(name, out var b)) bones[name] = b = find(name); return b; }
        var groups = new Dictionary<string, List<Vector3>>(StringComparer.Ordinal);
        foreach (var (skin, loose) in models)
            foreach (var v in skin)
            {
                string name = v.Bone; var bone = Bone(name);
                if (bone == null)
                {
                    float most = 0f;
                    foreach (var (other, weight) in v.Weights) if (weight > most && Bone(other) is { } found) { most = weight; name = other; bone = found; }
                    if (bone == null) continue;
                }
                if (!loose && LooseParts.Girth(name) <= 0f && Within(v.Position, body, margin)) continue;
                if (!groups.TryGetValue(name, out var list)) groups[name] = list = new();
                list.Add(Vector3.Transform(v.Position - bone.Value.At, Quaternion.Conjugate(bone.Value.Turn)));
            }
        var parts = new List<OutlinePart>();
        // the bones that carry most first, should there be more than there is room for
        foreach (var (name, points) in groups.OrderByDescending(g => g.Value.Count).ThenBy(g => g.Key, StringComparer.Ordinal)) if (points.Count >= 3) Fit(name, points, parts, k);
        if (parts.Count > Most) parts.RemoveRange(Most, parts.Count - Most);
        return parts;
    }

    public static bool Within(Vector3 p, ReadOnlySpan<Vector4> capsules, float margin)
    {
        for (int i = 0; i + 1 < capsules.Length; i += 2)
        {
            Vector3 a = new(capsules[i].X, capsules[i].Y, capsules[i].Z), d = new Vector3(capsules[i + 1].X, capsules[i + 1].Y, capsules[i + 1].Z) - a;
            float h = Saturate(Vector3.Dot(p - a, d) / Max(d.LengthSquared(), 1e-8f));
            if (Vector3.Distance(p, a + d * h) <= Lerp(capsules[i].W, capsules[i + 1].W, h) + margin) return true;
        }
        return false;
    }

    /// A chain of tapered capsules along the way the points are longest, through the middle of each stretch of them, and as thick there as they are.
    static void Fit(string bone, List<Vector3> points, List<OutlinePart> into, float k)
    {
        Vector3 mid = Vector3.Zero; foreach (var p in points) mid += p; mid /= points.Count;
        Vector3 x = default, y = default, z = default;
        foreach (var p in points) { Vector3 d = p - mid; x += d * d.X; y += d * d.Y; z += d * d.Z; }
        Vector3 axis = x.LengthSquared() > y.LengthSquared() ? x.LengthSquared() > z.LengthSquared() ? x : z : y.LengthSquared() > z.LengthSquared() ? y : z;
        axis = TentaclePoseMath.NormalizeOr(axis, Vector3.UnitY);
        for (int i = 0; i < 12; i++) axis = TentaclePoseMath.NormalizeOr(x * axis.X + y * axis.Y + z * axis.Z, axis);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var p in points) { float t = Vector3.Dot(p - mid, axis); lo = Min(lo, t); hi = Max(hi, t); }
        int n = Math.Clamp((int)Ceiling((hi - lo) / (0.13f * k)), hi - lo > 0.05f * k ? 2 : 1, 5);
        var sum = new Vector3[n]; var count = new int[n];
        foreach (var p in points) { int s = Math.Clamp((int)((Vector3.Dot(p - mid, axis) - lo) / Max(hi - lo, 1e-5f) * n), 0, n - 1); sum[s] += p; count[s]++; }
        var node = new List<Vector3>(); for (int s = 0; s < n; s++) if (count[s] > 0) node.Add(sum[s] / count[s]);
        // how far out from that line they stand, at whichever of its nodes is nearer
        var far = new List<float>[node.Count]; for (int i = 0; i < far.Length; i++) far[i] = new();
        foreach (var p in points)
        {
            float best = float.MaxValue; int at = 0;
            if (node.Count == 1) best = Vector3.Distance(p, node[0]);
            for (int i = 0; i + 1 < node.Count; i++)
            {
                Vector3 d = node[i + 1] - node[i]; float h = Saturate(Vector3.Dot(p - node[i], d) / Max(d.LengthSquared(), 1e-8f)), r = Vector3.Distance(p, node[i] + d * h);
                if (r < best) { best = r; at = h < 0.5f ? i : i + 1; }
            }
            far[at].Add(best);
        }
        // all but the last few strays; bending between bones moves the skin a little, hence the rest
        float Radius(int i) { var f = far[i]; if (f.Count == 0) return 0.02f * k; f.Sort(); return Min(f[Math.Min(f.Count - 1, (int)(f.Count * 0.995f))] + 0.014f * k, 0.50f * k); }
        if (node.Count == 1) { float r = Radius(0); into.Add(new(bone, node[0], node[0], r, r)); return; }
        var radius = new float[node.Count]; for (int i = 0; i < radius.Length; i++) radius[i] = Radius(i);
        for (int i = 0; i + 1 < node.Count; i++) into.Add(new(bone, node[i], node[i + 1], radius[i], radius[i + 1]));
    }

    /// One part where its bone is now, in the world: two float4, end and radius.
    public static void Place(in OutlinePart part, Vector3 at, Quaternion turn, Vector3 stretch, Vector3 root, Quaternion rotation, Vector3 scale, out Vector4 a, out Vector4 b)
    {
        Vector3 World(Vector3 p) => root + Vector3.Transform((at + Vector3.Transform(p * stretch, turn)) * scale, rotation);
        float wide = Max(stretch.X, Max(stretch.Y, stretch.Z)) * Max(scale.X, Max(scale.Y, scale.Z));
        a = new(World(part.A), part.Ra * wide); b = new(World(part.B), part.Rb * wide);
    }
}
