namespace RealDebuffs.Effects.Framework;

/// One slab of volumetric fog (Amnesia, Charm, Frost): what an effect sets each frame; the GPU ray-marches it in world space against the game's depth. Reused every frame, never reallocated.
public sealed class FogVolumeParams
{
    /// 0 pearl (Amnesia, Frost: stratified), 1 rose (Charm: rising curls, marbled light through dark).
    public int Style;
    /// Where along the view ray the slab lies, in yalms from the eye, and the march's step count.
    public float Near = 0.6f, Far = 14f;
    public int Steps = 14;
    /// Overall opacity 0..1 (effect alpha, arrival, leave), extinction per yalm, how much of the noise is cloud (0 clear .. 1 solid).
    public float Intensity = 1f, Sigma = 0.30f, Cover = 0.50f;
    /// How far the fog has been carried, in the world (yalms). Add to it each frame: a distance times the view's direction would swing the whole journey round whenever the camera turns.
    public Vector3 Travel;
    /// The rise (yalms/s) and the wind (world, yalms/s); the seed shifts the noise.
    public float Rise;
    public Vector3 Wind;
    public float Seed;
    /// Screen envelope in half-heights from the middle: clear inside In, full by Out.
    public float EnvIn = 0.5f, EnvOut = 1.25f;
    /// A spiral carved into the fog about the middle of the view (Amnesia): strength 0..1, arms (the sign is the hand), how tightly it winds, how far it has turned (radians).
    public float Spiral, SpiralArms = 2f, SpiralWind = 4f, SpiralTurn;
    /// How far the clearing in the middle closes with distance, 0..1 (Charm): near things stay clear, far ones sink into the fog.
    public float Depth;
    /// A swell on the beat (Charm), 0..1.
    public float Beat;
    /// Four palette stops, shadow to peak (the style's own ramp), and the colour override (hue, sat, valuePower, valueScale; valueScale 0 = none).
    public Vector3 Shadow, Mid, Lit, Peak;
    public Vector4 Recolour;
}

/// The camera the volume is marched with: the inverse view-projection in the game's row-vector convention (clip = p * VP), the eye and the view axes, and the depth image's rendered size.
public struct FogCamera
{
    public bool Valid, HasDepth;
    public Matrix4x4 InverseViewProjection;
    public Vector3 Eye, Right, Up, Forward;
    public Vector2 DepthSize;

    /// The camera from the game's view-projection alone (row-vector convention, so p = clip * inverse): the eye is where x, y and w of the clip vanish, the axes come from rays through the screen's edges. No render-camera reads, nothing that can disagree with the depth.
    public static bool TryFromViewProjection(in Matrix4x4 vp, out FogCamera cam)
    {
        cam = default;
        if (!Matrix4x4.Invert(vp, out Matrix4x4 inv)) return false;
        Vector3 Un(float x, float y)
        {
            var h = new Vector4(x, y, 0.5f, 1f); var p = new Vector4(h.X * inv.M11 + h.Y * inv.M21 + h.Z * inv.M31 + h.W * inv.M41, h.X * inv.M12 + h.Y * inv.M22 + h.Z * inv.M32 + h.W * inv.M42,
                                                                      h.X * inv.M13 + h.Y * inv.M23 + h.Z * inv.M33 + h.W * inv.M43, h.X * inv.M14 + h.Y * inv.M24 + h.Z * inv.M34 + h.W * inv.M44);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        if (MathF.Abs(inv.M34) < 1e-12f) return false;
        Vector3 eye = new Vector3(inv.M31, inv.M32, inv.M33) / inv.M34;
        Vector3 fwd = Vector3.Normalize(Un(0f, 0f) - eye), right = Vector3.Normalize(Un(1f, 0f) - Un(-1f, 0f)), up = Vector3.Normalize(Un(0f, 1f) - Un(0f, -1f));
        if (!float.IsFinite(eye.X + eye.Y + eye.Z + fwd.X + right.X + up.X)) return false;
        cam = new() { Valid = true, HasDepth = true, InverseViewProjection = inv, Eye = eye, Right = right, Up = up, Forward = fwd };
        return true;
    }

    /// A camera at the world origin-ish looking down +Z, for when the game's is unavailable: the volume then tracks the screen, with no depth.
    public static FogCamera Screen(float aspect, float fovY = 0.80f)
    {
        float f = 1f / MathF.Tan(fovY * 0.5f);
        var proj = new Matrix4x4(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, 1.0001f, 1, 0, 0, -0.1f, 0);
        Matrix4x4.Invert(proj, out var inv);
        return new() { Valid = true, InverseViewProjection = inv, Eye = Vector3.Zero, Right = Vector3.UnitX, Up = Vector3.UnitY, Forward = Vector3.UnitZ };
    }
}

/// The 3D noise the volume is built from, baked once (RGBA8, `Size` cubed, tiling): R billow fBm, G inverted Worley fBm, B fine Worley, A a second gradient field (the warp and the curl).
public static class FogNoise
{
    public const int Size = 48;

    static uint H(int x, int y, int z, int period, uint seed)
    {
        x = ((x % period) + period) % period; y = ((y % period) + period) % period; z = ((z % period) + period) % period;
        uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u ^ seed * 2654435761u;
        h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
        return h;
    }

    static float F(uint h) => (h & 0xFFFFFFu) * (1f / 16777216f);

    static readonly Vector3[] Grad =
    {
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0), new(1, 0, 1), new(-1, 0, 1),
        new(1, 0, -1), new(-1, 0, -1), new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
    };

    static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

    /// Tiling gradient noise, -1..1 (about).
    static float Perlin(Vector3 p, int period, uint seed)
    {
        int x0 = (int)MathF.Floor(p.X), y0 = (int)MathF.Floor(p.Y), z0 = (int)MathF.Floor(p.Z);
        float fx = p.X - x0, fy = p.Y - y0, fz = p.Z - z0, u = Fade(fx), v = Fade(fy), w = Fade(fz);
        float Corner(int i, int j, int k) => Vector3.Dot(Grad[H(x0 + i, y0 + j, z0 + k, period, seed) % 12], new(fx - i, fy - j, fz - k));
        float x00 = Lerp(Corner(0, 0, 0), Corner(1, 0, 0), u), x10 = Lerp(Corner(0, 1, 0), Corner(1, 1, 0), u);
        float x01 = Lerp(Corner(0, 0, 1), Corner(1, 0, 1), u), x11 = Lerp(Corner(0, 1, 1), Corner(1, 1, 1), u);
        return Lerp(Lerp(x00, x10, v), Lerp(x01, x11, v), w) * 1.15f;
    }

    /// Tiling Worley distance to the nearest feature point, 0..~1 (cells per axis = period).
    static float Worley(Vector3 p, int period, uint seed)
    {
        int x0 = (int)MathF.Floor(p.X), y0 = (int)MathF.Floor(p.Y), z0 = (int)MathF.Floor(p.Z);
        float best = 9f;
        for (int k = -1; k <= 1; k++)
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            uint h = H(x0 + i, y0 + j, z0 + k, period, seed);
            var o = new Vector3(i + F(h), j + F(h * 2246822519u + 1u), k + F(h * 3266489917u + 7u)) - new Vector3(p.X - x0, p.Y - y0, p.Z - z0);
            best = MathF.Min(best, o.LengthSquared());
        }
        return MathF.Sqrt(best);
    }

    /// Bakes the texture: Size * Size * Size * 4 bytes, x fastest, then y, then z.
    public static byte[] Bake()
    {
        int n = Size;
        var data = new byte[n * n * n * 4];
        for (int z = 0; z < n; z++)
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            var q = new Vector3(x, y, z) / n;
            float r = 0f, amp = 0.5f, norm = 0f;
            for (int o = 0; o < 4; o++) { int per = 3 << o; r += amp * (0.5f + 0.5f * Perlin(q * per, per, 11u + (uint)o)); norm += amp; amp *= 0.5f; }
            r /= norm;
            float g = 0.60f * (1f - Worley(q * 4f, 4, 31u)) + 0.40f * (1f - Worley(q * 8f, 8, 37u));
            float b = 0.65f * (1f - Worley(q * 8f, 8, 43u)) + 0.35f * (1f - Worley(q * 16f, 16, 47u));
            float a = 0.5f + 0.5f * Perlin(q * 4f, 4, 59u);
            int i = ((z * n + y) * n + x) * 4;
            data[i] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
            data[i + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
            data[i + 2] = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
            data[i + 3] = (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255);
        }
        return data;
    }
}
