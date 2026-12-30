namespace RealDebuffs.Effects.Framework.Anatomy;

/// Measures how thick the forearms and shins are, clothing and all, from the models that are worn: once, and nine radii a limb are all that is kept.
/// It needs no skeleton. A joint is where the skin is shared between the bones on either side of it.
public static class LimbGauge
{
    public const int Limbs = 4;     // left forearm, right forearm, left shin, right shin
    static readonly string[][] Above = [["j_ude_a_", "n_hkata_"], ["j_asi_a_", "j_asi_b_"]], Along = [["j_ude_b_", "n_hhiji_", "n_hte_"], ["j_asi_c_"]], Below = [["j_te_"], ["j_asi_d_"]];
    static readonly LimbSkinProfile[] Usual = [LimbSkinProfile.Forearm(), LimbSkinProfile.Shin()];
    const int LeastPoints = 14;

    /// One profile a limb; null where the models do not say, or say something no limb could be. bones: how long each limb really is between its
    /// joints, where that is known; one that comes out another length was measured wrongly.
    public static LimbSkinProfile?[] Measure(List<ModelVertex> skin, ReadOnlySpan<float> bones = default)
    {
        var found = new LimbSkinProfile?[Limbs];
        for (int i = 0; i < Limbs; i++) { found[i] = Limb(skin, i); if (found[i] is { } p && bones.Length > i && p.CanonicalLength / bones[i] is not (> 0.70f and < 1.40f)) found[i] = null; else if (bones.Length > i) found[i] = found[i]?.Over(bones[i]); }
        // the two sides are alike far more often than a model is odd on one of them
        for (int i = 0; i < Limbs; i++) found[i] ??= found[i ^ 1];
        return found;
    }

    static float Share(in ModelVertex v, string[] names, string side)
    {
        float sum = 0f;
        foreach (var (bone, weight) in v.Weights)
            if (bone.EndsWith(side, StringComparison.Ordinal))
                foreach (string n in names) if (bone.Length == n.Length + 1 && bone.StartsWith(n, StringComparison.Ordinal)) { sum += weight; break; }
        return sum;
    }

    /// The limb's two joints in the models' own space; false when nothing is worn there that bends.
    public static bool Joints(List<ModelVertex> skin, int limb, out Vector3 from, out Vector3 to)
    {
        int kind = limb / 2; string side = (limb & 1) == 0 ? "l" : "r";
        Vector3 a = default, b = default; float na = 0f, nb = 0f;
        foreach (var v in skin)
        {
            float along = Share(in v, Along[kind], side);
            if (along <= 0f) continue;
            float up = Min(along, Share(in v, Above[kind], side)), down = Min(along, Share(in v, Below[kind], side));
            a += v.Position * up; na += up; b += v.Position * down; nb += down;
        }
        from = na > 0.5f ? a / na : default; to = nb > 0.5f ? b / nb : default;
        return na > 0.5f && nb > 0.5f && Vector3.Distance(from, to) is > 0.06f and < 0.9f;
    }

    static LimbSkinProfile? Limb(List<ModelVertex> skin, int limb)
    {
        if (!Joints(skin, limb, out Vector3 from, out Vector3 to)) return null;
        int kind = limb / 2; string side = (limb & 1) == 0 ? "l" : "r";
        float length = Vector3.Distance(from, to);
        Vector3 axis = (to - from) / length;
        var points = new List<(float T, float R)>();
        foreach (var v in skin)
        {
            if (Share(in v, Along[kind], side) + Share(in v, Below[kind], side) < 0.5f) continue;
            float t = Vector3.Dot(v.Position - from, axis) / length;
            if (t is < -0.1f or > 1.1f) continue;
            points.Add((t, Vector3.Distance(v.Position, from + axis * (t * length))));
        }
        if (points.Count < LeastPoints) return null;

        var usual = Usual[kind];
        float scale = usual.ScaleFor(length, 1f);
        var radius = new float[LimbSkinProfile.Samples];
        var near = new List<(float R, float W)>();
        points.Sort((p, q) => p.R.CompareTo(q.R));
        int last = -1;
        for (int i = 0; i < radius.Length; i++)
        {
            float t = i / (radius.Length - 1f), all = 0f, sum = 0f;
            near.Clear();
            foreach (var (at, r) in points) { float w = Exp(-(at - t) * (at - t) / (2f * 0.07f * 0.07f)); if (w > 0.02f) { near.Add((r, w)); all += w; } }
            if (all < 1.2f) continue;       // nothing much here: filled in from its neighbours below
            // about the middle of what is there: outside the lining, inside the odd strap or buckle
            float mid = near[^1].R;
            foreach (var (r, w) in near) { sum += w; if (sum >= 0.55f * all) { mid = r; break; } }
            float typical = 0.5f * (usual.Wide(t, scale) + usual.Deep(t, scale));
            radius[i] = Math.Clamp(mid, 0.45f * typical, 1.6f * typical);
            for (int k = last + 1; k < i; k++) radius[k] = last < 0 ? radius[i] : Lerp(radius[last], radius[i], (k - last) / (float)(i - last));
            last = i;
        }
        if (last < 0) return null;
        for (int k = last + 1; k < radius.Length; k++) radius[k] = radius[last];
        return LimbSkinProfile.Round(length, radius);
    }
}
