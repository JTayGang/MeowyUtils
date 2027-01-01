namespace RealDebuffs.Effects.Framework.Anatomy;

/// What hangs off a body beyond its limbs: hair, tail, ears, skirts. A guess for as long as the models have not been measured (Outline): told by the bones' names, and given as tapered capsules (two float4 each: end and radius) like BodyPose.Rig's.
public static class LooseParts
{
    /// How thick what hangs on a bone is, yalms for someone of 1.7; 0 for a bone of the body itself.
    public static float Girth(string? name) => name == null ? 0f
        : name.StartsWith("n_sippo", StringComparison.Ordinal) ? 0.150f
        : name.StartsWith("j_kami", StringComparison.Ordinal) || name.StartsWith("j_ex_h", StringComparison.Ordinal) ? 0.120f
        : name.StartsWith("j_ex_", StringComparison.Ordinal) ? 0.075f                                                            // on hats and clothes
        : name.StartsWith("j_mimi", StringComparison.Ordinal) || name.StartsWith("n_ear", StringComparison.Ordinal) || name.StartsWith("j_zer", StringComparison.Ordinal) ? 0.070f
        : name.StartsWith("j_asi_e", StringComparison.Ordinal) ? 0.070f                                                          // toes, and what is under them
        : name.StartsWith("j_sk_", StringComparison.Ordinal) ? 0.110f : 0f;

    public const int Most = Outline.Most;

    /// Adds one skeleton's: girth and parent a bone each, at in the world. A chain's last bone is given an end of its own, since the model goes on past it.
    public static void Add(List<Vector4> into, ReadOnlySpan<float> girth, ReadOnlySpan<int> parent, ReadOnlySpan<Vector3> at, float k)
    {
        for (int i = 0; i < girth.Length && into.Count < Most * 2; i++)
        {
            if (girth[i] <= 0f || !TentaclePoseMath.IsFinite(at[i])) continue;
            bool chained = false; for (int c = 0; c < girth.Length && !chained; c++) chained = parent[c] == i && girth[c] > 0f && Vector3.DistanceSquared(at[c], at[i]) > 1e-6f;
            int p = parent[i]; bool rooted = p < 0 || girth[p] <= 0f; float r = girth[i] * k;
            if (!rooted) into.Add(new(at[p], girth[p] * k));
            if (!rooted) into.Add(new(at[i], r * 0.95f));
            if (chained || into.Count >= Most * 2) continue;
            Vector3 way = rooted ? -Vector3.UnitY : at[i] - at[p]; float far = way.Length();
            way = far > 1e-4f ? way / far : -Vector3.UnitY;
            into.Add(new(at[i], r * 0.95f)); into.Add(new(at[i] + way * (Math.Clamp(far, 0.09f * k, 0.20f * k)), r * 0.70f));
        }
    }
}
