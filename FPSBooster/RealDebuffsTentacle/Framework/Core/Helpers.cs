// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Core/Helpers.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
namespace RealDebuffs.Effects.Framework;

/// Colour packing, the per-primitive colour override, easing, hashing and the shared vignette.
internal static class DrawHelpers
{
    /// Opaque packed colour. Ignores the colour override; WithAlpha is where that applies.
    public static uint Pack(float r, float g, float b)
        => 0xFF000000u | (Q(b) << 16) | (Q(g) << 8) | Q(r);

    /// Opaque packed colour from an RGB vector.
    public static uint Pack(Vector3 c) => Pack(c.X, c.Y, c.Z);

    // Signed conversion: float -> uint is several times slower on x64. NaN lands on 0.
    static uint Q(float v) => (uint)(int)((v > 0f ? (v < 1f ? v : 1f) : 0f) * 255f + 0.5f);

    // colour override

    readonly struct HueOverride
    {
        public readonly float Hue, Saturation, ValuePower, ValueScale;

        public HueOverride(float hue, float saturation, float valuePower = 1f, float valueScale = 1f)
        {
            Hue = hue; Saturation = saturation; ValuePower = valuePower; ValueScale = valueScale;
        }

        public bool SameAs(in HueOverride o) =>
            Hue == o.Hue && Saturation == o.Saturation && ValuePower == o.ValuePower && ValueScale == o.ValueScale;
    }

    static readonly Stack<HueOverride?> ColorOverrideStack = new();
    static HueOverride? _colorOverride;

    // Memo for ApplyColorOverride (HSV round trip + Pow per vertex): direct-mapped, keyed on the override's id
    const int OverrideCacheBits = 11;
    static readonly uint[] OverrideIn  = new uint[1 << OverrideCacheBits];
    static readonly uint[] OverrideOut = new uint[1 << OverrideCacheBits];
    static readonly int[]  OverrideTag = new int[1 << OverrideCacheBits];
    static readonly HueOverride[] KnownOverrides = new HueOverride[15];
    static int _knownCount, _overrideId;

    static void SetOverride(HueOverride? next)
    {
        _colorOverride = next;
        if (next is not { } ov) { _overrideId = 0; return; }

        for (int i = 0; i < _knownCount; i++)
        {
            if (KnownOverrides[i].SameAs(ov)) { _overrideId = i + 1; return; }
        }

        if (_knownCount == KnownOverrides.Length)
        {
            _knownCount = 0;
            Array.Clear(OverrideTag);
        }
        KnownOverrides[_knownCount] = ov;
        _overrideId = ++_knownCount;
    }

    /// Until Pop, WithAlpha re-hues toward rgb (chromatic: hue replaced, saturation kept; achromatic: hue stripped).
    public static void PushColorOverride(Vector4? rgb)
    {
        ColorOverrideStack.Push(_colorOverride);

        if (rgb is not { } c)
        {
            SetOverride(null);
            return;
        }

        var (h, s, v) = RgbToHsv(c.X, c.Y, c.Z);

        if (s >= 0.05f)
            SetOverride(new HueOverride(h, s));
        else if (v >= 0.72f)
            SetOverride(new HueOverride(h, s, valuePower: 0.35f));  // white / silver
        else if (v <= 0.20f)
            SetOverride(new HueOverride(h, s, valuePower: 4.0f, valueScale: 0.55f));  // black
        else
            SetOverride(new HueOverride(h, s));  // grey
    }

    public static void PopColorOverride() =>
        SetOverride(ColorOverrideStack.Count > 0 ? ColorOverrideStack.Pop() : null);

    static uint ApplyColorOverride(uint color)
    {
        if (_colorOverride is not { } ov) return color;

        int id = _overrideId;
        int slot = (int)(unchecked((color ^ (uint)(id * 0x9E3779B1)) * 2654435761u) >> (32 - OverrideCacheBits));
        if (OverrideTag[slot] == id && OverrideIn[slot] == color) return OverrideOut[slot];

        uint result = ComputeColorOverride(color, ov);
        OverrideIn[slot] = color;
        OverrideOut[slot] = result;
        OverrideTag[slot] = id;
        return result;
    }

    static uint ComputeColorOverride(uint color, in HueOverride ov)
    {
        float r = (color & 0xFF) / 255f;
        float g = ((color >> 8) & 0xFF) / 255f;
        float b = ((color >> 16) & 0xFF) / 255f;
        uint a = (color >> 24) & 0xFF;

        var (_, origS, origV) = RgbToHsv(r, g, b);

        float s, hue;
        if (ov.Saturation < 0.05f)      { hue = 0f;     s = 0f; }
        else if (origS < 0.05f)         { hue = ov.Hue; s = ov.Saturation; }
        else                            { hue = ov.Hue; s = origS; }

        float v = Pow(origV, ov.ValuePower) * ov.ValueScale;

        var (nr, ng, nb) = HsvToRgb(hue, s, v);

        uint R = (uint)Math.Clamp((int)Round(nr * 255f), 0, 255);
        uint G = (uint)Math.Clamp((int)Round(ng * 255f), 0, 255);
        uint B = (uint)Math.Clamp((int)Round(nb * 255f), 0, 255);
        return R | (G << 8) | (B << 16) | (a << 24);
    }

    static (float H, float S, float V) RgbToHsv(float r, float g, float b)
    {
        float max = Max(r, Max(g, b));
        float min = Min(r, Min(g, b));
        float delta = max - min;

        float h = 0f;
        if (delta > 1e-6f)
        {
            if (max == r) h = ((g - b) / delta) % 6f;
            else if (max == g) h = (b - r) / delta + 2f;
            else h = (r - g) / delta + 4f;
            h *= 60f;
            if (h < 0f) h += 360f;
        }

        float s = max <= 1e-6f ? 0f : delta / max;
        return (h, s, max);
    }

    static (float R, float G, float B) HsvToRgb(float h, float s, float v)
    {
        h = ((h % 360f) + 360f) % 360f;
        float c = v * s;
        float x = c * (1f - Abs((h / 60f) % 2f - 1f));
        float m = v - c;

        (float r1, float g1, float b1) = h switch
        {
            < 60f => (c, x, 0f),
            < 120f => (x, c, 0f),
            < 180f => (0f, c, x),
            < 240f => (0f, x, c),
            < 300f => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return (r1 + m, g1 + m, b1 + m);
    }

    /// True while an override is pushed; lets a mesh material skip WithAlpha's per-vertex remap.
    public static bool ColorOverrideActive => _colorOverride.HasValue;

    /// Saturation of the active override if chromatic, else 0; muted palettes use it so "red" comes out as red.
    public static float ColorOverrideChroma =>
        _colorOverride is { } ov && ov.Saturation >= 0.05f ? ov.Saturation : 0f;

    /// The colour with HSV saturation set to s; hue and value unchanged.
    public static Vector3 WithSaturation(Vector3 c, float s)
    {
        float mx = Max(c.X, Max(c.Y, c.Z));
        float mn = Min(c.X, Min(c.Y, c.Z));
        float have = mx > 1e-4f ? (mx - mn) / mx : 0f;
        if (have < 1e-3f) return c;  // grey has no hue to saturate

        float k = Saturate(s) / have;
        return new(mx - (mx - c.X) * k, mx - (mx - c.Y) * k, mx - (mx - c.Z) * k);
    }

    /// How far a recolour pulls a material's own saturation toward the picked colour's
    public const float SoftDye = 0.4f;

    /// Moves c's saturation amount of the way toward target.
    public static Vector3 BoostSaturation(Vector3 c, float target, float amount)
    {
        float mx = Max(c.X, Max(c.Y, c.Z));
        float mn = Min(c.X, Min(c.Y, c.Z));
        float have = mx > 1e-4f ? (mx - mn) / mx : 0f;
        if (have < 1e-3f || target <= have) return c;
        return WithSaturation(c, Lerp(have, target, amount));
    }

    /// Applies the colour override, then scales alpha by mul (0..1).
    public static uint WithAlpha(uint color, float mul)
    {
        color = ApplyColorOverride(color);
        mul = mul > 0f ? (mul < 1f ? mul : 1f) : 0f;
        uint a = (color >> 24) & 0xFF;
        a = (uint)(int)(a * mul);
        return (color & 0x00FFFFFF) | (a << 24);
    }

    /// Opaque-RGB vertex colour from a lit colour: override-aware WithAlpha, or a plain pack with no override.
    public static uint VertexColor(Vector3 c, float alpha, uint alphaBits, bool overridden)
    {
        uint rgb = Pack(c);
        return overridden ? WithAlpha(rgb, alpha) : (rgb & 0x00FFFFFFu) | alphaBits;
    }

    /// Packed RGB with alpha: override-aware when overridden, else a plain alpha byte.
    public static uint Tint(uint rgb, float alpha, bool overridden) =>
        overridden ? WithAlpha(rgb, alpha) : (rgb & 0x00FFFFFFu) | AlphaBits(alpha);

    /// The alpha byte of alpha (0..1), shifted into place for VertexColor.
    public static uint AlphaBits(float alpha) =>
        (uint)(int)(255f * (alpha > 0f ? (alpha < 1f ? alpha : 1f) : 0f)) << 24;

    // maths

    public static uint LerpColor(uint a, uint b, float t)
    {
        t = Saturate(t);
        byte Channel(int shift) => (byte)(((a >> shift) & 0xFF) + (((b >> shift) & 0xFF) - (int)((a >> shift) & 0xFF)) * t);
        return Channel(0) | ((uint)Channel(8) << 8) | ((uint)Channel(16) << 16) | ((uint)Channel(24) << 24);
    }

    public static float Saturate(float x) => Math.Clamp(x, 0f, 1f);

    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public static float Smooth(float t)
    {
        t = Saturate(t);
        return t * t * (3f - 2f * t);
    }

    /// Smoothstep of x between two edges (edges may be reversed).
    public static float Smooth(float edge0, float edge1, float x) => Smooth((x - edge0) / (edge1 - edge0));

    public static float EaseOutCubic(float t)
    {
        float inv = 1f - Saturate(t);
        return 1f - inv * inv * inv;
    }

    /// Particle size over its life: riseFrom to 1 by riseEnd, hold until fallStart, then shrink to at least floor.
    public static float LifeSize(float age, float riseEnd, float riseFrom, float fallStart, float floor) =>
        age < riseEnd ? Lerp(riseFrom, 1f, (age / riseEnd))
        : age < fallStart ? 1f
        : Max(floor, 1f - (age - fallStart) / (1f - fallStart));

    public static float Hash01(int seed)
    {
        unchecked
        {
            uint h = (uint)seed;
            h ^= h >> 16; h *= 0x7feb352d;
            h ^= h >> 15; h *= 0x846ca68b;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x0100_0000;
        }
    }

    public static float HashRange(int seed, float min, float max) => Lerp(min, max, Hash01(seed));

    /// -1 or 1, stable per seed.
    public static float Sign(int seed) => Hash01(seed) < 0.5f ? -1f : 1f;

    /// v wrapped into [0, len).
    public static float Wrap(float v, float len)
    {
        v %= len;
        return v < 0f ? v + len : v;
    }

    public static Vector2 Rotate(Vector2 v, float angle)
    {
        float c = Cos(angle), s = Sin(angle);
        return new(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    public static float Pulse(float time, float periodSeconds, float phase = 0f) =>
        (Sin((time / periodSeconds + phase) * PI * 2f) + 1f) * 0.5f;

    public static Vector2 Dir(float angle) => new(Cos(angle), Sin(angle));

    /// The one pixel scale: 1 at a 1080px short side. Effects and materials both use it.
    public static float PixelScale(Vector2 size) =>
        size.X > 0f ? Min(size.X, size.Y) / 1080f : 1f;

    public static void DrawVignette(ImDrawListPtr dl, Vector2 size, uint color, float thicknessFrac, float alpha)
    {
        if (alpha <= 0f) return;
        float t = Min(size.X, size.Y) * thicknessFrac;
        if (t <= 0f) return;
        uint edge = WithAlpha(color, alpha);
        const uint clear = 0u;

        dl.AddRectFilledMultiColor(new(0, 0), new(size.X, t), edge, edge, clear, clear);
        dl.AddRectFilledMultiColor(new(0, size.Y - t), new(size.X, size.Y), clear, clear, edge, edge);
        dl.AddRectFilledMultiColor(new(0, 0), new(t, size.Y), edge, clear, clear, edge);
        dl.AddRectFilledMultiColor(new(size.X - t, 0), new(size.X, size.Y), clear, edge, edge, clear);
    }
}

/// Cheap stateless 2D noise, ~[-1, 1]: Value for per-vertex hot paths, Perlin for slow, low-count uses.
internal static class Noise
{
    public static float Perlin(float x, float y)
    {
        float fx = Floor(x), fy = Floor(y);
        int xi = (int)fx, yi = (int)fy;
        float xf = x - fx, yf = y - fy;

        float u = xf * xf * xf * (xf * (xf * 6f - 15f) + 10f);
        float v = yf * yf * yf * (yf * (yf * 6f - 15f) + 10f);

        float n00 = Grad(xi,     yi,     xf,      yf);
        float n10 = Grad(xi + 1, yi,     xf - 1f, yf);
        float n01 = Grad(xi,     yi + 1, xf,      yf - 1f);
        float n11 = Grad(xi + 1, yi + 1, xf - 1f, yf - 1f);

        float nx0 = Lerp(n00, n10, u);
        float nx1 = Lerp(n01, n11, u);
        return (Lerp(nx0, nx1, v)) * 1.4f;
    }

    // 256x256 random lattice in [-1, 1]: four reads and a few multiplies per sample; wraps every 256 units.
    const int TableSize = 256;
    static readonly float[] Table = BuildTable();

    static float[] BuildTable()
    {
        var t = new float[TableSize * TableSize];
        for (int i = 0; i < t.Length; i++)
            t[i] = Hash01(i * 7 + 12345) * 2f - 1f;
        return t;
    }

    public static float Value(float x, float y)
    {
        float fx = Floor(x), fy = Floor(y);
        int xi = (int)fx & (TableSize - 1), yi = (int)fy & (TableSize - 1);
        float xf = x - fx, yf = y - fy;
        float u = xf * xf * xf * (xf * (xf * 6f - 15f) + 10f);
        float v = yf * yf * yf * (yf * (yf * 6f - 15f) + 10f);

        int x1 = (xi + 1) & (TableSize - 1), y1 = (yi + 1) & (TableSize - 1);
        float a = Table[(yi << 8) | xi], b = Table[(yi << 8) | x1];
        float c = Table[(y1 << 8) | xi], d = Table[(y1 << 8) | x1];
        float top = Lerp(a, b, u), bot = Lerp(c, d, u);
        return (Lerp(top, bot, v)) * 1.25f;
    }

    static float Grad(int ix, int iy, float dx, float dy)
    {
        uint h = unchecked((uint)ix * 0x27d4eb2du ^ (uint)iy * 0x165667b1u);
        h ^= h >> 15; h = unchecked(h * 0x85ebca6bu); h ^= h >> 13;
        switch (h & 7u)
        {
            case 0:  return  dx + dy;
            case 1:  return -dx + dy;
            case 2:  return  dx - dy;
            case 3:  return -dx - dy;
            case 4:  return  dx;
            case 5:  return -dx;
            case 6:  return  dy;
            default: return -dy;
        }
    }

    /// Fractal sum of value noise, ~[-1, 1]; each octave's domain is rotated so lattice creases don't stack.
    public static float Fbm(float x, float y, int octaves)
    {
        float sum = 0f, amp = 1f, norm = 0f;
        for (int i = 0; i < octaves; i++)
        {
            float rx = 0.8f * x - 0.6f * y;
            float ry = 0.6f * x + 0.8f * y;
            sum += amp * Value(rx, ry);
            norm += amp;
            x = rx * 2.03f + 11.7f;
            y = ry * 2.03f - 7.3f;
            amp *= 0.5f;
        }
        return sum / norm;
    }

    /// Value along a strand, sampled at arc length arc: noise that comes back to where it started.
    public static float Along(float arc, float freq, float offset, float y, float total, bool closed)
    {
        float v = Value(arc * freq + offset, y);
        if (!closed || total < 1f) return v;
        float t = Smooth(0.86f, 1f, arc / total);
        return t <= 0f ? v : v * (1f - t) + Value((arc - total) * freq + offset, y) * t;
    }
}

/// A colour ramp baked to a 256-entry opaque table; index with 0..1 (WithAlpha applies the override).
internal sealed class Palette
{
    const int N = 256;
    readonly uint[] _lut = new uint[N];
    readonly uint[] _lutTint = new uint[N];  // the same ramp, lifted off grey (see IceColor.Tintable)

    public Palette(params (float T, float R, float G, float B)[] stops)
    {
        for (int i = 0; i < N; i++)
        {
            float t = i / (float)(N - 1);
            int s = 0;
            while (s < stops.Length - 2 && t > stops[s + 1].T) s++;
            var a = stops[s];
            var b = stops[s + 1];
            float k = Saturate((t - a.T) / (b.T - a.T));
            _lut[i] = DrawHelpers.Pack(Lerp(a.R, b.R, k), Lerp(a.G, b.G, k), Lerp(a.B, b.B, k));
            _lutTint[i] = IceColor.Tintable(_lut[i]);
        }
    }

    /// Opaque colour at a 0..1 position (NaN = 0); lifted off grey under a colour override so it recolours smoothly.
    public uint Sample(float t)
    {
        t = t > 0f ? (t < 1f ? t : 1f) : 0f;
        int i = (int)(t * (N - 1) + 0.5f);
        return ColorOverrideActive ? _lutTint[i] : _lut[i];
    }

    /// Sample without the override lift, for a colour baked at construction (the override is whatever happens to be pushed then).
    public uint SampleBase(float t)
    {
        t = t > 0f ? (t < 1f ? t : 1f) : 0f;
        return _lut[(int)(t * (N - 1) + 0.5f)];
    }
}

/// Black-body fire ramp: 0 = dull ember red, 1 = near-white.
internal static class FireColor
{
    public static readonly Palette Flame = new(
        (0.00f, 0.30f, 0.040f, 0.010f),  // dull ember
        (0.16f, 0.70f, 0.110f, 0.020f),  // deep red
        (0.36f, 0.96f, 0.290f, 0.040f),  // red-orange
        (0.56f, 1.00f, 0.520f, 0.090f),  // orange
        (0.76f, 1.00f, 0.760f, 0.260f),  // yellow-orange
        (0.91f, 1.00f, 0.920f, 0.620f),  // pale yellow
        (1.00f, 1.00f, 0.985f, 0.880f));  // near-white
}

/// Cold palettes and colour helpers: the ice counterpart of FireColor.
internal static class IceColor
{
    /// A colour override saturates near-grey colours (&lt; ~0.05), which would split pale ramps into steps.
    public static uint Tintable(uint c)
    {
        uint r = c & 255, g = (c >> 8) & 255, b = (c >> 16) & 255;
        uint max = Math.Max(r, Math.Max(g, b));
        uint cap = (uint)(max * 0.84f);
        // Pull down the smallest channel (red for frost, whose tint is blue) if it is above the cap.
        if (r <= g && r <= b) { if (r > cap) r = cap; }
        else if (g <= b)      { if (g > cap) g = cap; }
        else                  { if (b > cap) b = cap; }
        return (c & 0xFF000000u) | r | (g << 8) | (b << 16);
    }

    /// Override pulled toward white for white-by-nature things: keeps hue but stays pastel.
    public static Vector4? Pastel(Vector4? c, float keep = 0.45f)
    {
        if (c is not { } v) return null;
        var rgb = Vector4.Lerp(Vector4.One, v, keep);
        return new Vector4(rgb.X, rgb.Y, rgb.Z, v.W);
    }

    /// DrawHelpers.Pack for a colour that may be near-white: lifted off grey while a colour override is active.
    public static uint Pack(float r, float g, float b)
    {
        uint c = DrawHelpers.Pack(r, g, b);
        return ColorOverrideActive ? Tintable(c) : c;
    }

    public static readonly uint Cold  = DrawHelpers.Pack(0.68f, 0.84f, 1.00f);  // pale blue glow
    public static readonly uint Core  = DrawHelpers.Pack(0.98f, 1.00f, 1.00f);  // near-white (greyscale under a colour override)
    public const uint White = 0xFFFFFFFFu;

    /// Frost body: 0 = thin bluish film, 1 = dense milky white.
    public static readonly Palette Frost = new(
        (0.00f, 0.42f, 0.60f, 0.82f),
        (0.35f, 0.66f, 0.80f, 0.94f),
        (0.70f, 0.86f, 0.93f, 1.00f),
        (1.00f, 0.97f, 0.99f, 1.00f));

    /// Crystal edges and glints: pale blue to pure white.
    public static readonly Palette Crystal = new(
        (0.00f, 0.60f, 0.78f, 0.96f),
        (0.55f, 0.84f, 0.93f, 1.00f),
        (1.00f, 1.00f, 1.00f, 1.00f));
}

/// Curse magic: plum shadow through violet and orchid to hot pink and a pale pink-white core.
internal static class CurseColor
{
    /// Light, dim to hot: 0 = deep violet, 0.55 = orchid, 0.8 = hot pink, 1 = pale pink-white.
    public static readonly Palette Glow = new(
        (0.00f, 0.20f, 0.030f, 0.38f),
        (0.30f, 0.50f, 0.100f, 0.78f),
        (0.55f, 0.82f, 0.240f, 0.92f),
        (0.78f, 1.00f, 0.480f, 0.86f),
        (1.00f, 1.00f, 0.880f, 0.97f));

    /// Edge tint for the screen's vignette: very dark plum.
    public static readonly uint Vignette = DrawHelpers.Pack(0.030f, 0.008f, 0.052f);

    /// The white-hot flash a curse lands with (pink-tinged, so it stays chromatic under a colour override).
    public static readonly uint Flash = DrawHelpers.Pack(0.95f, 0.62f, 1.00f);
}

/// Timing for apparitions: when one is due (FlashSchedule), how it stutters (Flicker), an uneven pulse (Heartbeat).
internal static class Flicker
{
    /// Stutter frame rate, independent of the game's: it should read as a bad signal, not a smooth fade.
    const float Rate = 24f;

    /// Brightness of a dropped frame: the thing is still faintly there.
    const float Dropped = 0.10f;

    /// How strongly an apparition of a given life shows t seconds in (0 outside it); it cuts, never fades.
    public static float Level(float t, float life, int seed)
    {
        if (t < 0f || t >= life) return 0f;

        float attack = Min(0.30f * life, 0.22f);
        float tail = Min(0.22f * life, 0.14f);
        float on = t < attack ? Lerp(0.25f, 0.90f, t / attack)
                 : t > life - tail ? Lerp(0.85f, 0.15f, (t - (life - tail)) / tail)
                 : 0.93f;

        int frame = (int)(t * Rate);
        return Hash01(seed * 31 + frame * 7919) < on ? 1f : Dropped;
    }

    /// A gutter: 1 most of the time with a dip now and then (chance is per frame).
    public static float Gutter(float time, int seed, float chance)
        => Hash01(seed * 17 + (int)(time * Rate) * 104729) < chance ? 0.35f : 1f;

    /// A value that jumps to a new random one in -1..1 at rate Hz: a tic, a tremor.
    public static float Tic(float time, int seed, float hz = 14f)
        => Hash01(seed * 13 + (int)(time * hz) * 15485863) * 2f - 1f;
}

/// When the next apparition is due: TryStart begins one, Finish sets the quiet before the next.
internal struct FlashSchedule
{
    float _next;
    int _seed, _count;

    /// Begins a cast: the first apparition comes at age firstAt seconds.
    public void Begin(int seed, float firstAt)
    {
        _seed = seed; _count = 0; _next = firstAt;
    }

    /// True once when one is due, with a seed for it. Nothing else starts until Finish.
    public bool TryStart(float age, out int eventSeed)
    {
        eventSeed = 0;
        if (age < _next) return false;
        _count++;
        eventSeed = _seed + _count * 7919;
        _next = float.MaxValue;
        return true;
    }

    /// The apparition is over at age: the next is a random gap away.
    public void Finish(float age, float gapMin, float gapMax)
        => _next = age + HashRange(_seed + _count * 104729, gapMin, gapMax);
}

/// A pulse that doesn't keep time: lub-dub at uneven intervals, with the odd doubled or half-hearted beat.
internal sealed class Heartbeat
{
    float _next, _lub = -10f, _dub = -10f;
    int _seed, _count;

    public void Begin(int seed, float firstAt)
    {
        _seed = seed; _count = 0; _next = firstAt; _lub = _dub = -10f;
    }

    /// The pulse at age, 0..1, peaking at each beat; stress (0..1) quickens it.
    public float Level(float age, float stress)
    {
        while (age >= _next)
        {
            _count++;
            float roll = Hash01(_seed + _count * 31);
            _lub = _next;
            _dub = roll < 0.12f ? -10f : _next + 0.24f + 0.05f * Hash01(_seed + _count * 37);   // the odd missing dub
            float gap = HashRange(_seed + _count * 41, 0.62f, 1.15f) * (1f - 0.40f * stress);
            _next += roll > 0.90f ? 0.30f : gap;                                                          // and the odd extra beat
        }

        return Max(Thump(age - _lub, 1f), Thump(age - _dub, 0.55f));
    }

    static float Thump(float t, float gain)
        => t < 0f ? 0f : gain * Exp(-t / 0.11f) * Smooth(t / 0.02f);
}

/// Screen edges numbered clockwise from the top; values are pinned (effects pick edges by number).
public enum ScreenEdge : byte
{
    Top = 0,
    Right = 1,
    Bottom = 2,
    Left = 3,
}

/// Geometry for strands anchored to screen edges, so every effect agrees on "anchor" and "inward".
public static class ScreenEdges
{
    /// Point `along` (0..1) an edge, `overhang` px outside the screen (Top/Bottom run left to right).
    public static Vector2 Anchor(Vector2 size, ScreenEdge edge, float along, float overhang) => edge switch
    {
        ScreenEdge.Top    => new Vector2(along * size.X, -overhang),
        ScreenEdge.Right  => new Vector2(size.X + overhang, along * size.Y),
        ScreenEdge.Bottom => new Vector2(along * size.X, size.Y + overhang),
        _                 => new Vector2(-overhang, along * size.Y),
    };

    /// Unit vector pointing from the edge into the screen.
    public static Vector2 Inward(ScreenEdge edge) => edge switch
    {
        ScreenEdge.Top    => new Vector2(0f, 1f),
        ScreenEdge.Right  => new Vector2(-1f, 0f),
        ScreenEdge.Bottom => new Vector2(0f, -1f),
        _                 => new Vector2(1f, 0f),
    };

    /// Maps a perimeter position (0..4, clockwise from top-left, one unit per edge) to an anchor.
    public static Vector2 FromPerimeter(Vector2 size, float p, float overhang, out ScreenEdge edge)
    {
        p %= 4f;
        if (p < 0f) p += 4f;

        edge = (ScreenEdge)Math.Min(3, (int)p);
        float along = p - (int)p;

        // Bottom and Left run against the clockwise direction of travel.
        if (edge == ScreenEdge.Bottom || edge == ScreenEdge.Left) along = 1f - along;
        return Anchor(size, edge, along, overhang);
    }

    /// The edge nearest a point, by plain distance. Works for points outside the screen too.
    public static ScreenEdge Nearest(Vector2 size, Vector2 p)
    {
        float top = p.Y, bottom = size.Y - p.Y, left = p.X, right = size.X - p.X;
        float best = top; var edge = ScreenEdge.Top;
        if (right  < best) { best = right;  edge = ScreenEdge.Right; }
        if (bottom < best) { best = bottom; edge = ScreenEdge.Bottom; }
        if (left   < best) {                edge = ScreenEdge.Left; }
        return edge;
    }

    /// Where a strand last leaves the screen (scanned from the far end); false if it never does.
    public static bool TryFindExit(StrandPath path, Vector2 size, out Vector2 point, out Vector2 outward)
    {
        point = default;
        outward = default;

        for (int i = path.Count - 1; i >= 1; i--)
        {
            Vector2 outside = path.Points[i], inside = path.Points[i - 1];
            if (Inside(outside, size) || !Inside(inside, size)) continue;

            // Walk from the inside point toward the outside one and stop at the first violated slab.
            Vector2 d = outside - inside;
            float t = 1f;
            if (outside.X < 0f)       t = Min(t, (0f - inside.X) / d.X);
            if (outside.X > size.X)   t = Min(t, (size.X - inside.X) / d.X);
            if (outside.Y < 0f)       t = Min(t, (0f - inside.Y) / d.Y);
            if (outside.Y > size.Y)   t = Min(t, (size.Y - inside.Y) / d.Y);

            point = inside + d * Saturate(t);
            float len = d.Length();
            outward = len > 1e-4f ? d / len : Inward(Nearest(size, point)) * -1f;
            return true;
        }
        return false;
    }

    /// Mirror of TryFindExit: where a strand first comes on screen, scanning from its start.
    public static bool TryFindEntry(StrandPath path, Vector2 size, out Vector2 point, out Vector2 inward)
    {
        point = default;
        inward = default;

        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector2 outside = path.Points[i], inside = path.Points[i + 1];
            if (Inside(outside, size) || !Inside(inside, size)) continue;

            Vector2 d = inside - outside;
            float t = 0f;
            if (outside.X < 0f && d.X > 0f)       t = Max(t, (0f - outside.X) / d.X);
            if (outside.X > size.X && d.X < 0f)   t = Max(t, (size.X - outside.X) / d.X);
            if (outside.Y < 0f && d.Y > 0f)       t = Max(t, (0f - outside.Y) / d.Y);
            if (outside.Y > size.Y && d.Y < 0f)   t = Max(t, (size.Y - outside.Y) / d.Y);

            point = outside + d * Saturate(t);
            float len = d.Length();
            inward = len > 1e-4f ? d / len : Inward(Nearest(size, point));
            return true;
        }
        return false;
    }

    static bool Inside(Vector2 p, Vector2 size) => p.X >= 0f && p.X <= size.X && p.Y >= 0f && p.Y <= size.Y;
}

/// Precomputed arrival times of a spreading front over a coarse screen grid; coverage at progress p is p - Arrival.
internal sealed class ScreenGrowth
{
    /// Depth (reach, fraction of short side), SpreadRate (higher = slower), DepthWeight (inward share), Warp, Sites.
    public readonly record struct Settings(float Depth, float SpreadRate, float DepthWeight, float Warp, int Sites);

    /// A nucleation point on the screen border.
    public readonly record struct Site(Vector2 Pos, Vector2 Inward, float Delay, float Strength);

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public Vector2 Size { get; private set; }
    public float CellW { get; private set; }
    public float CellH { get; private set; }

    /// Row-major vertex positions, (Cols+1) x (Rows+1).
    public Vector2[] Positions { get; private set; } = [];

    /// Arrival time per vertex, same layout as Positions.
    public float[] Arrival { get; private set; } = [];

    public Site[] Sites { get; private set; } = [];

    public void Build(int seed, Vector2 size, in Settings s)
    {
        Size = size;
        float ss = Max(1f, Min(size.X, size.Y));
        float cell = ss / 52f;  // ~20 px at 1080p: fine enough that contours don't show the grid
        Cols = Math.Clamp((int)Round(size.X / cell), 16, 192);
        Rows = Math.Clamp((int)Round(size.Y / cell), 16, 128);
        CellW = size.X / Cols;
        CellH = size.Y / Rows;

        int nv = (Cols + 1) * (Rows + 1);
        if (Positions.Length != nv)
        {
            Positions = new Vector2[nv];
            Arrival = new float[nv];
        }

        BuildSites(seed, size, s.Sites);

        // Each border gets its own thickness: frost never covers a screen evenly.
        float wL = 0.80f + 0.50f * Hash01(seed + 101);
        float wR = 0.80f + 0.50f * Hash01(seed + 102);
        float wT = 0.80f + 0.50f * Hash01(seed + 103);
        float wB = 0.80f + 0.50f * Hash01(seed + 104);

        float nOff = (seed & 255) * 1.7f;
        float invSs = 1f / ss;
        float invDepth = 1f / Max(0.01f, s.Depth);

        for (int r = 0; r <= Rows; r++)
        {
            float py = r * size.Y / Rows;
            for (int c = 0; c <= Cols; c++)
            {
                float px = c * size.X / Cols;
                int i = r * (Cols + 1) + c;
                Positions[i] = new(px, py);

                float dEdge = Max(0f, Min(Min(px * wL, (size.X - px) * wR), Min(py * wT, (size.Y - py) * wB))) * invSs;
                float depth = Pow(dEdge * invDepth, 1.25f) * s.DepthWeight;

                float spread = float.MaxValue;
                for (int k = 0; k < Sites.Length; k++)
                {
                    ref readonly var site = ref Sites[k];
                    float dx = px - site.Pos.X, dy = py - site.Pos.Y;
                    float d = Sqrt(dx * dx + dy * dy) * invSs;
                    spread = Min(spread, site.Delay + d * s.SpreadRate / site.Strength);
                }

                float a = spread + depth;
                float lobes = Noise.Fbm(px * invSs * 3.1f + nOff, py * invSs * 3.1f, 4);
                float crinkle = Noise.Fbm(px * invSs * 11f + 5.5f + nOff, py * invSs * 11f, 3);
                a = a * (1f + s.Warp * lobes) + 0.08f * crinkle;
                Arrival[i] = Max(0f, a);
            }
        }
    }

    /// Bilinear arrival time at an arbitrary screen position (clamped to the screen).
    public float ArrivalAt(float x, float y)
    {
        float fx = Math.Clamp(x / CellW, 0f, Cols - 0.001f);
        float fy = Math.Clamp(y / CellH, 0f, Rows - 0.001f);
        int c = (int)fx, r = (int)fy;
        float u = fx - c, v = fy - r;
        int i = r * (Cols + 1) + c, st = Cols + 1;
        float top = Lerp(Arrival[i], Arrival[i + 1], u);
        float bot = Lerp(Arrival[i + st], Arrival[i + st + 1], u);
        return Lerp(top, bot, v);
    }

    void BuildSites(int seed, Vector2 size, int count)
    {
        count = Math.Clamp(count, 1, 16);
        if (Sites.Length != count) Sites = new Site[count];

        for (int k = 0; k < count; k++)
        {
            var edge = (ScreenEdge)((int)(Hash01(seed + 200 + k * 7) * 4f) & 3);
            float t = Hash01(seed + 300 + k * 11);
            // Push positions toward the corners: frost nucleates where two cold borders meet.
            t = t < 0.5f ? 0.5f * Pow(2f * t, 1.8f) : 1f - 0.5f * Pow(2f * (1f - t), 1.8f);

            Vector2 pos = ScreenEdges.Anchor(size, edge, t, 0f);
            Vector2 inward = ScreenEdges.Inward(edge);

            float delay = k == 0 ? 0f : 0.42f * Hash01(seed + 400 + k * 13);
            float strength = 0.70f + 0.30f * Hash01(seed + 500 + k * 17);
            Sites[k] = new(pos, inward, delay, strength);
        }
    }
}
