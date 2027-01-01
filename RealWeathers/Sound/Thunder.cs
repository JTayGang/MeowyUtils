namespace RealWeathers.Sound;

/// Thunder worked out from the lightning (after Few, 1969): every piece of the crooked channel sends out one sharp wave, and because the channel is kilometres long
/// its pieces are heard one after another. That alone makes a near stroke crack and a far one roll; the air takes the high notes on the way, hills send back echoes.
public static class Thunder
{
    public const float Speed = 340f;
    const int Rate = Synth.Rate;

    public static (float[] Left, float[] Right) Make(Strike s)
    {
        var dice = new Random(s.Seed);
        float Unit() => (float)dice.NextDouble();
        float White() => Unit() * 2f - 1f;
        float near = Math.Clamp(s.Distance, 150f, 12000f);

        // ---- the channel: up from the ground in a crooked line, then off through the cloud
        const int Pieces = 620; const float Long = 11f;
        var at = new Vector3(near, s.InCloud ? 1800f + 900f * Unit() : 0f, 0f);
        float heading = Unit() * Tau, climb = s.InCloud ? 0.05f : 1f;
        Span<float> far = stackalloc float[Pieces], loud = stackalloc float[Pieces], aside = stackalloc float[Pieces];
        float first = float.MaxValue, bent = 0f, lean = 0f;
        for (int i = 0; i < Pieces; i++)
        {
            if (!s.InCloud && at.Y > 2600f) climb = 0.06f;
            bent = bent * 0.86f + White() * 0.55f; lean = lean * 0.86f + White() * 0.55f;
            var way = Vector3.Normalize(new Vector3(Cos(heading + bent) * (1.1f - climb) + lean * 0.5f, climb + bent * 0.35f, Sin(heading + bent) * (1.1f - climb) + bent * 0.5f));
            at += way * Long;
            float r = Max(at.Length(), 60f);
            // it sends its wave out sideways: pieces that point at the listener are hardly heard
            far[i] = r; loud[i] = Sqrt(1f - Pow(Vector3.Dot(way, at / r), 2f) + 0.02f) * (0.35f + 0.65f * Unit()) * (near / r); aside[i] = at.Z / r; first = Min(first, r);
        }

        // ---- every piece is heard when its sound arrives
        float last = 0f; foreach (float r in far) last = Max(last, r);
        int length = (int)(Math.Clamp((last - first) / Speed + 4.5f, 5f, 17f) * Rate);
        float[] left = new float[length], right = new float[length];
        for (int i = 0; i < Pieces; i++)
        {
            int start = (int)((far[i] - first) / Speed * Rate), wide = (int)(Rate * (0.0028f + 0.0042f * Min(far[i] / 5000f, 1.5f)) * (0.7f + 0.6f * Unit()));
            float pan = (Math.Clamp(s.Pan * 0.7f + aside[i] * 0.5f, -0.9f, 0.9f) + 1f) * (PI / 4f), l = Cos(pan) * loud[i], r = Sin(pan) * loud[i];
            for (int j = 0; j < wide && start + j < length; j++) { float n = 1f - 2f * j / wide; left[start + j] += n * l; right[start + j] += n * r; }
        }

        Finish(left, near, s.InCloud, 0); Finish(right, near, s.InCloud, 1);

        // ---- as loud as its distance makes it, and never a shock
        float peak = 1e-6f; for (int i = 0; i < length; i++) peak = Max(peak, Max(Abs(left[i]), Abs(right[i])));
        float gain = (s.InCloud ? 0.34f : 0.50f) * Pow(900f / (near + 500f), 0.55f) / peak; gain = Min(gain, 0.55f / peak);
        int soft = (int)(Rate * (0.006f + 0.05f * Min(near / 4000f, 1f))), end = Rate * 2;
        for (int i = 0; i < length; i++) { float g = gain * Min(1f, i / (float)soft) * Min(1f, (length - 1 - i) / (float)end); left[i] *= g; right[i] *= g; }
        return (left, right);
    }

    /// The air and the land: high notes lost by the distance each part has come, then echoes from further and further off.
    static void Finish(float[] x, float near, bool inCloud, int side)
    {
        float a = 0f, b = 0f, drift = 0f;
        for (int i = 0; i < x.Length; i++)
        {
            float gone = near + i / (float)Rate * Speed;
            float k = 1f - Exp(-Tau * (110f + (inCloud ? 1500f : 5200f) * Exp(-gone / 1100f)) / Rate);
            a += (x[i] - a) * k; b += (a - b) * k; x[i] = b;
        }
        ReadOnlySpan<int> gaps = side == 0 ? [5923, 9341, 14653, 21817] : [6301, 8887, 15401, 20693];
        var echo = new float[x.Length];
        foreach (int gap in gaps)
        {
            float low = 0f; var line = new float[x.Length];
            for (int i = gap; i < x.Length; i++) { low += (x[i - gap] + line[i - gap] * 0.62f - low) * 0.035f; line[i] = low; echo[i] += low * 0.34f; }
        }
        // what lies below hearing only shakes the speaker
        for (int i = 0; i < x.Length; i++) { float v = x[i] + echo[i]; drift += (v - drift) * (Tau * 28f / Rate); x[i] = v - drift; }
    }
}
