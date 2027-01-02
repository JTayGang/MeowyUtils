namespace RealWeathers.Weathers;

/// The one noise texture the shader reads, tiling both ways: fBm, another fBm, distance to scattered points, fine grain.
internal static class Noise
{
    public const int Size = 256;
    /// Made once, on another thread, for the graphics card and for whoever asks what the shader will draw somewhere.
    public static readonly Lazy<Task<byte[]>> Made = new(() => Task.Run(Bake));

    /// What the shader reads there: between the four nearest points, and round again past the edge.
    public static Vector2 At(byte[] px, Vector2 uv)
    {
        float x = uv.X * Size - 0.5f, y = uv.Y * Size - 0.5f; int i = (int)Floor(x), j = (int)Floor(y); float fx = x - i, fy = y - j;
        Vector2 P(int a, int b) { int o = ((b & (Size - 1)) * Size + (a & (Size - 1))) * 4; return new(px[o] / 255f, px[o + 1] / 255f); }
        return Vector2.Lerp(Vector2.Lerp(P(i, j), P(i + 1, j), fx), Vector2.Lerp(P(i, j + 1), P(i + 1, j + 1), fx), fy);
    }

    public static byte[] Bake()
    {
        var px = new byte[Size * Size * 4];
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                float u = x / (float)Size, v = y / (float)Size;
                int i = (y * Size + x) * 4;
                px[i] = B(Fbm(u, v, 4, 5, 1)); px[i + 1] = B(Fbm(u, v, 4, 5, 2)); px[i + 2] = B(Cell(u, v, 12, 3)); px[i + 3] = B(Fbm(u, v, 32, 2, 4));
            }
        });
        return px;
    }

    static byte B(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
    static float Hash(int a, int b, int salt) => Forecast.Unit(a, b, salt);

    static float Fbm(float u, float v, int freq, int octaves, int salt)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        for (int o = 0; o < octaves; o++, freq *= 2, amp *= 0.5f) { sum += amp * Value(u * freq, v * freq, freq, salt * 101 + o); norm += amp; }
        return Math.Clamp((sum / norm - 0.5f) * 1.5f + 0.5f, 0f, 1f);
    }

    static float Value(float x, float y, int period, int salt)
    {
        int xi = (int)x, yi = (int)y;
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
        float a = At(xi, yi), b = At(xi + 1, yi), c = At(xi, yi + 1), d = At(xi + 1, yi + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
        float At(int i, int j) => Hash(i % period, j % period, salt);
    }

    static float Cell(float u, float v, int cells, int salt)
    {
        float x = u * cells, y = v * cells, best = 4f;
        int xi = (int)x, yi = (int)y;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                int cx = (xi + i + cells) % cells, cy = (yi + j + cells) % cells;
                float dx = xi + i + Hash(cx, cy, salt) - x, dy = yi + j + Hash(cx, cy, salt + 50) - y;
                best = Math.Min(best, dx * dx + dy * dy);
            }
        return Math.Min(1f, Sqrt(best));
    }
}
