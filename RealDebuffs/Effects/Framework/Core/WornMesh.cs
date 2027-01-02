namespace RealDebuffs.Effects.Framework.Anatomy;

/// What a character wears and the skin it shows, as triangles in the pose they were modelled in, with the bones that carry them. Never changes once made: whoever draws it keeps it on the GPU.
public sealed class WornMesh
{
    /// Texels (float4) a vertex: where it is, the bones that carry it (two of four), how much each does (two of four).
    public const int Texels = 5;
    public readonly string[] Bones; public readonly Matrix4x4[] Unpose; public readonly Vector4[] Vertices; public readonly int[] Triangles;
    /// The body in that pose, and its capsules (BodyPose.Rig).
    public readonly BodyPose Stand; public readonly Vector4[] Rig = new Vector4[BodyPose.Capsules * 2];

    public WornMesh(string[] bones, Matrix4x4[] unpose, Vector4[] vertices, int[] triangles, BodyPose stand) { Bones = bones; Unpose = unpose; Vertices = vertices; Triangles = triangles; Stand = stand; stand.Rig(Rig); }

    /// find: a bone in the pose the body was modelled in. Null when nothing is left that a known bone carries.
    public static WornMesh? Make(IReadOnlyList<ModelVertex> skin, IReadOnlyList<int> triangles, Func<string, (Vector3 At, Quaternion Turn)?> find, BodyPose stand)
    {
        var at = new Dictionary<string, int>(StringComparer.Ordinal); var names = new List<string>(); var unpose = new List<Matrix4x4>();
        int Bone(string name)
        {
            if (at.TryGetValue(name, out int i)) return i;
            i = -1;
            if (find(name) is { } b && Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(b.Turn) * Matrix4x4.CreateTranslation(b.At), out var back)) { i = names.Count; names.Add(name); unpose.Add(back); }
            return at[name] = i;
        }
        var v = new Vector4[skin.Count * Texels]; var held = new bool[skin.Count]; Span<float> bone = stackalloc float[8], share = stackalloc float[8];
        for (int i = 0; i < skin.Count; i++)
        {
            bone.Clear(); share.Clear(); int n = 0; float sum = 0f;
            foreach (var (name, weight) in skin[i].Weights) if (n < 8 && Bone(name) is >= 0 and var b) { bone[n] = b; share[n++] = weight; sum += weight; }
            if (sum < 1e-3f) continue;
            held[i] = true; for (int k = 0; k < n; k++) share[k] /= sum;
            var d = v.AsSpan(i * Texels); d[0] = new(skin[i].Position, 1f); d[1] = new(bone[..4]); d[2] = new(bone[4..]); d[3] = new(share[..4]); d[4] = new(share[4..]);
        }
        var t = new List<int>(triangles.Count);
        for (int i = 0; i + 2 < triangles.Count; i += 3) if (held[triangles[i]] && held[triangles[i + 1]] && held[triangles[i + 2]]) { t.Add(triangles[i]); t.Add(triangles[i + 1]); t.Add(triangles[i + 2]); }
        return t.Count == 0 ? null : new(names.ToArray(), unpose.ToArray(), v, t.ToArray(), stand);
    }

    /// Where a vertex is when the bones are so: what the GPU works out, for the tests.
    public Vector3 Posed(int vertex, ReadOnlySpan<Matrix4x4> bones)
    {
        var d = Vertices.AsSpan(vertex * Texels); Vector3 p = new(d[0].X, d[0].Y, d[0].Z), sum = default;
        for (int k = 0; k < 8; k++) if (d[3 + k / 4][k % 4] is > 0f and var w) sum += w * Vector3.Transform(p, bones[(int)d[1 + k / 4][k % 4]]);
        return sum;
    }
}

/// That at one moment: from where each bone had its skin when it was modelled to where it has it in the world.
public sealed class WornPose(WornMesh mesh) { public readonly WornMesh Mesh = mesh; public readonly Matrix4x4[] Bones = new Matrix4x4[mesh.Bones.Length]; }
