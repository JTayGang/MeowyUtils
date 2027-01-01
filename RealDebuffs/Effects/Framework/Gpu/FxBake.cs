namespace RealDebuffs.Effects.Framework;

/// The Fx layer's tiling noise: R and G two independent fBm fields, B cellular (distance to the nearest point), A fine grain.
public static class FxNoise
{
    public const int Size = 256;

    public static byte[] Bake()
    {
        var px = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            float u = x / (float)Size, v = y / (float)Size;
            int i = (y * Size + x) * 4;
            px[i]     = B(Fbm(u, v, 4, 4, 1));
            px[i + 1] = B(Fbm(u, v, 4, 4, 2));
            px[i + 2] = B(Cell(u, v, 12, 3));
            px[i + 3] = B(Fbm(u, v, 32, 2, 4));
        }
        return px;
    }

    static byte B(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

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
        float At(int i, int j) => Hash01((i % period) * 73856093 ^ (j % period) * 19349663 ^ salt * 83492791);
    }

    static float Cell(float u, float v, int cells, int salt)
    {
        float x = u * cells, y = v * cells, best = 4f;
        int xi = (int)x, yi = (int)y;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int cx = (xi + i + cells) % cells, cy = (yi + j + cells) % cells, h = cx * 92821 ^ cy * 68917 ^ salt * 4099;
            float dx = xi + i + Hash01(h) - x, dy = yi + j + Hash01(h + 1) - y;
            best = Math.Min(best, dx * dx + dy * dy);
        }
        return Math.Min(1f, Sqrt(best));
    }
}

/// Window frost, grown the way it grows on glass: ferns nucleate at the frame, run inward, throw side branches at the ice angle (60 degrees)
/// and the gaps fill with fine grain afterwards. R = ice thickness, G = when it froze (0 first .. 1 last), B = crystal facet tone.
public sealed class FrostBake
{
    public readonly int Width, Height, Seed;
    public readonly byte[] Pixels;
    readonly float[] _thick, _born, _tone;

    public FrostBake(int screenW, int screenH, int seed)
    {
        Width = Math.Clamp(screenW / 2, 640, 1600);
        Height = Math.Max(64, (int)((long)Width * screenH / Math.Max(1, screenW)));
        Seed = seed;
        _thick = new float[Width * Height]; _born = new float[Width * Height]; _tone = new float[Width * Height];
        Array.Fill(_born, 1f);
        Grow();
        Pixels = new byte[Width * Height * 4];
        for (int i = 0; i < _thick.Length; i++)
        {
            Pixels[i * 4] = (byte)(Math.Clamp(_thick[i], 0f, 1f) * 255f);
            Pixels[i * 4 + 1] = (byte)(Math.Clamp(_born[i], 0f, 1f) * 255f);
            Pixels[i * 4 + 2] = (byte)(Math.Clamp(_tone[i], 0f, 1f) * 255f);
            Pixels[i * 4 + 3] = 255;
        }
    }

    void Grow()
    {
        float unit = Height / 540f;
        float perimeter = 2f * (Width + Height);
        int ferns = (int)(perimeter / (34f * unit));
        for (int i = 0; i < ferns; i++)
        {
            int s = unchecked(Seed + i * 7919);
            float t = (i + HashRange(s, 0.1f, 0.9f)) / ferns * perimeter;
            Vector2 p; float inward;
            if (t < Width) { p = new(t, -2f); inward = PI / 2f; }
            else if (t < Width + Height) { p = new(Width + 2f, t - Width); inward = PI; }
            else if (t < 2 * Width + Height) { p = new(2 * Width + Height - t, Height + 2f); inward = -PI / 2f; }
            else { p = new(-2f, perimeter - t); inward = 0f; }
            // ferns from the corners and the sill run longest
            float cornerness = Math.Max(0f, 1f - Math.Min(Math.Min(p.X, Width - p.X), Width * 0.3f) / (Width * 0.3f));
            float bottom = p.Y > Height - 3 || p.Y < 3 ? 0.80f : 1f;   // the long edges hold more ferns, so theirs are a little shorter
            float len = Height * HashRange(s + 1, 0.07f, 0.25f) * bottom * (1f + 0.65f * cornerness);
            Branch(p, inward + HashRange(s + 2, -0.75f, 0.75f), len, 3.4f * unit, HashRange(s + 3, 0f, 0.18f), 0, s + 4, unit);
        }
        Fill(unit);
    }

    void Branch(Vector2 p, float angle, float length, float width, float born, int depth, int seed, float unit)
    {
        float step = 4.0f * unit, curl = HashRange(seed + 1, -0.022f, 0.022f), travelled = 0f, side = 1f, nextSide = step * HashRange(seed + 2, 1f, 2.4f);
        float facet = HashRange(seed + 3, 0.25f, 1f);
        int k = 0;
        while (travelled < length)
        {
            float u = travelled / length;
            angle += curl + HashRange(seed + 50 + k, -0.035f, 0.035f);
            Vector2 q = p + Dir(angle) * step;
            float w = width * (1f - 0.75f * u);
            float time = Math.Min(0.82f, born + travelled / (Height * 0.62f));
            Stamp(p, q, w, (0.95f - 0.30f * u) * (depth == 0 ? 1f : depth == 1 ? 0.85f : 0.65f), time, facet);
            p = q; travelled += step; k++;
            if (depth < 2 && travelled >= nextSide)
            {
                float child = (length - travelled) * (depth == 0 ? 0.46f : 0.40f) * HashRange(seed + 90 + k, 0.6f, 1.15f);
                if (child > 6f * unit)
                    Branch(p, angle + side * (PI / 3f) * HashRange(seed + 120 + k, 0.92f, 1.08f), child, w * 0.72f, time + 0.03f, depth + 1, seed * 31 + k, unit);
                if (Hash01(seed + 200 + k) < 0.6f && child > 6f * unit)
                    Branch(p, angle - side * (PI / 3f) * HashRange(seed + 140 + k, 0.92f, 1.08f), child * 0.8f, w * 0.65f, time + 0.05f, depth + 1, seed * 37 + k, unit);
                side = -side;
                nextSide = travelled + step * (depth == 0 ? HashRange(seed + 300 + k, 1.6f, 3f) : HashRange(seed + 300 + k, 1.1f, 2f));
            }
            if (q.X < -20 || q.Y < -20 || q.X > Width + 20 || q.Y > Height + 20) break;
        }
    }

    // A tapered blade of ice: thickest on its spine, with a ridge either side of it.
    void Stamp(Vector2 a, Vector2 b, float halfWidth, float thick, float born, float facet)
    {
        float r = halfWidth * 2.2f + 1f;
        int x0 = Math.Max(0, (int)(Math.Min(a.X, b.X) - r)), x1 = Math.Min(Width - 1, (int)(Math.Max(a.X, b.X) + r) + 1);
        int y0 = Math.Max(0, (int)(Math.Min(a.Y, b.Y) - r)), y1 = Math.Min(Height - 1, (int)(Math.Max(a.Y, b.Y) + r) + 1);
        Vector2 d = b - a; float inv = 1f / Math.Max(1e-4f, d.LengthSquared());
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            float t = Math.Clamp(((x - a.X) * d.X + (y - a.Y) * d.Y) * inv, 0f, 1f);
            float ex = x - a.X - d.X * t, ey = y - a.Y - d.Y * t, dist = Sqrt(ex * ex + ey * ey);
            float q = dist / (halfWidth * 1.15f);
            if (q >= 1.6f) continue;
            float v = thick * (q < 1f ? 1f - 0.45f * q * q : 0.55f * (1f - (q - 1f) / 0.6f));
            int i = y * Width + x;
            if (v > _thick[i]) { _thick[i] = v; _tone[i] = facet; }
            if (born < _born[i] && v > 0.04f) _born[i] = born;
        }
    }

    // The grain between the ferns: thickest at the frame, freezing later the further in it lies; the middle stays clear.
    void Fill(float unit)
    {
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int i = y * Width + x;
            float ex = Math.Min(x, Width - 1 - x) / (Width * 0.5f), ey = Math.Min(y, Height - 1 - y) / (Height * 0.5f);
            // a soft rounded frame: 0 at the border, 1 at the middle
            float inner = 1f - Sqrt((1f - ex) * (1f - ex) * 0.55f + (1f - ey) * (1f - ey) * 0.75f);
            float n = Noise.Value(x / (38f * unit), y / (38f * unit)) * 0.5f + Noise.Value(x / (11f * unit) + 31f, y / (11f * unit)) * 0.3f;
            float cover = Saturate(1f - (inner - 0.02f + 0.09f * n) / 0.38f);
            if (cover <= 0f) continue;
            float grain = 0.52f * cover * Sqrt(cover) * (0.78f + 0.34f * Noise.Value(x / (3.5f * unit), y / (3.5f * unit)) + 0.30f * Noise.Value(x / (13f * unit), y / (13f * unit) + 5f));
            if (grain > _thick[i]) { _thick[i] = grain; if (_tone[i] == 0f) _tone[i] = 0.5f + 0.5f * Noise.Value(x / (7f * unit) + 9f, y / (7f * unit)); }
            float froze = Saturate(0.12f + 0.95f * (inner + 0.06f * n) / 0.45f);
            if (froze < _born[i]) _born[i] = froze;
        }
    }
}

