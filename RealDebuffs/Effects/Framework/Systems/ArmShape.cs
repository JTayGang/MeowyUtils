namespace RealDebuffs.Effects.Framework;

/// Cuts a tentacle's centreline into the rows FxBatch.Tentacle draws: from the tip down, spaced by its own thickness, so that knuckles
/// and cups are spaced alike on a finger-thin tip and a root as thick as a thigh.
internal static class ArmShape
{
    public const int Rows = FxBatch.ArmRows;
    const float TipFrac = 0.085f;
    const int MaxFine = 256;
    [ThreadStatic] static float[]? _k, _s;

    /// How it narrows: slack, and with its muscles bunched up to hold on.
    public const float Slim = 0.82f, Bunched = 0.52f;

    /// Radius at a distance from the tip, for an arm `length` long and `root` thick there.
    public static float Radius(float fromTip, float root, float length, float taper = Slim) => root * Lerp(TipFrac, 1f, Pow(Saturate(fromTip / Max(length, 1e-4f)), taper));

    /// line runs from the tip to the root. Fills at (as many rows as it has room for), radius and along (which place on the line each row is, 0..n-1) and returns the rows made.
    public static int Cut(ReadOnlySpan<Vector3> line, float root, float length, Span<Vector3> at, Span<float> radius, Span<float> along, float taper = Slim)
    {
        int n = Math.Min(line.Length, MaxFine);
        int rows = Math.Min(at.Length, Rows);
        if (n < 3 || rows < 4) return 0;
        float[] k = _k ??= new float[MaxFine], s = _s ??= new float[MaxFine];
        k[0] = s[0] = 0f;
        for (int i = 1; i < n; i++)
        {
            float step = Vector3.Distance(line[i], line[i - 1]);
            s[i] = s[i - 1] + step;
            k[i] = k[i - 1] + step / Max(Radius(s[i] - 0.5f * step, root, length, taper), 1e-4f);
        }
        if (k[n - 1] < 1f) return 0;
        int j = 0;
        for (int r = 0; r < rows; r++)
        {
            float want = k[n - 1] * r / (rows - 1f);
            while (j < n - 2 && k[j + 1] < want) j++;
            float f = Saturate((want - k[j]) / Max(k[j + 1] - k[j], 1e-5f));
            at[r] = Vector3.Lerp(line[j], line[j + 1], f);
            radius[r] = Radius(Lerp(s[j], s[j + 1], f), root, length, taper);
            along[r] = j + f;
        }
        return rows;
    }

    /// Turns the belly at each row toward `want` (which it is given, and which it overwrites) as far as the arm can twist without wringing itself.
    public static void Face(ReadOnlySpan<Vector3> at, Span<Vector3> want)
    {
        int n = at.Length;
        Vector3 held = default;
        for (int pass = 0; pass < 2; pass++)
            for (int m = 0; m < n; m++)
            {
                int i = pass == 0 ? n - 1 - m : m;    // up from the root, then back down
                Vector3 t = at[Math.Min(n - 1, i + 1)] - at[Math.Max(0, i - 1)];
                t = t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) : Vector3.UnitY;
                Vector3 d = want[i] - t * Vector3.Dot(want[i], t);
                if (m > 0) d = d * 0.34f + (held - t * Vector3.Dot(held, t)) * 0.66f;
                float l = d.Length();
                if (l < 1e-4f) { d = Vector3.Cross(t, Abs(t.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX); l = d.Length(); }
                want[i] = held = d / l;
            }
    }
}
