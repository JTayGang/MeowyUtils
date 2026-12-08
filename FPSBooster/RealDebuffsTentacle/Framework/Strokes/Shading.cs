// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Strokes/Shading.cs. Everything below the closing marker is byte-identical to the source. ----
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

/// Immutable lighting snapshot used when baking a material's view-space shading table.
public readonly record struct StudioLightRig(
    Vector3 Key, Vector3 Fill, Vector3 Rim,
    Vector3 KeyColor, Vector3 FillColor, Vector3 RimColor,
    Vector2 ShadowDirection, float ShadowStrength = 1f);

/// Shared environment light. Native changes become targets; the displayed rig eases toward them.
public static class StudioLighting
{
    const float TransitionSeconds = 0.20f;

    static readonly StudioLightRig Fallback = new(
        Vector3.Normalize(new(-0.52f, -0.70f, 0.50f)),
        Vector3.Normalize(new( 0.70f,  0.45f, 0.55f)),
        Vector3.Normalize(new( 0.80f, -0.30f, -0.52f)),
        new(1.00f, 0.90f, 0.76f), new(0.34f, 0.40f, 0.52f), new(0.62f, 0.78f, 1.00f),
        Vector2.Normalize(new(0.52f, 0.70f)), 1f);

    static StudioLightRig _from = Fallback, _target = Fallback;
    static readonly List<Action<float, StudioLightRig>> Rebakers = new(24);
    static float _transition = 1f, _transitionStart, _lastTime;
    static int _version;

    public static StudioLightRig Default => Fallback;
    public static StudioLightRig Target => _target;
    public static StudioLightRig Current => Interpolate(_from, _target, _transition);
    public static float Transition => _transition;
    public static int Version => _version;
    public static Vector3 Key => Current.Key;
    public static Vector3 Fill => Current.Fill;
    public static Vector3 Rim => Current.Rim;
    public static Vector3 KeyColor => Current.KeyColor;
    public static Vector3 FillColor => Current.FillColor;
    public static Vector3 RimColor => Current.RimColor;
    public static Vector2 ShadowDirection => Current.ShadowDirection;
    public static float ShadowStrength => Current.ShadowStrength;

    /// Advances the visual blend once per rendered frame: tables cross-fade at sample time, dynamic shading reads the same interpolated rig.
    internal static void Tick(float time)
    {
        if (!float.IsFinite(time)) return;
        _lastTime = time;
        if (_transition >= 1f) return;

        float t = Math.Clamp((time - _transitionStart) / TransitionSeconds, 0f, 1f);
        float eased = t * t * (3f - 2f * t);
        if (MathF.Abs(eased - _transition) > 0.0005f)
        {
            _transition = eased;
            _version++;
        }
        if (t >= 1f) _transition = 1f;
    }

    /// Begins a transition to a new environment snapshot; a running transition's current value becomes the start (no discontinuity).
    internal static void Apply(in StudioLightRig rig, float time)
    {
        if (_target == rig) return;
        float previousTransition = _transition;
        _from = Current;
        _target = rig;
        _transition = 0f;
        _transitionStart = float.IsFinite(time) ? time : _lastTime;
        _lastTime = _transitionStart;
        _version++;

        for (int i = 0; i < Rebakers.Count; i++)
            Rebakers[i](previousTransition, rig);
    }

    /// Material lookup tables are long-lived; register once and rebuild only on a lighting change.
    internal static void Register(Action<float, StudioLightRig> rebake)
    {
        Rebakers.Add(rebake);
        // A newly-created material should appear with the current visual light, not fade in from black.
        rebake(1f, Current);
    }

    /// Shadow projection comes from the real environment light, not the blended studio key, so cast shadows fade as the light turns into or out of the camera.
    internal static void ComputeProjectedShadow(
        Vector3 viewLight, Vector2 fallbackDirection, float fallbackStrength, float daylight,
        out Vector2 direction, out float strength)
    {
        Vector2 projected = new(-viewLight.X, -viewLight.Y);
        float projectedLength = projected.Length();
        float alignment = SmoothStep(0.025f, 0.30f, projectedLength);
        Vector2 physicalDirection = projectedLength > 1e-5f
            ? projected / projectedLength
            : fallbackDirection;

        float day = Math.Clamp(daylight, 0f, 1f);
        Vector2 blended = Vector2.Lerp(fallbackDirection * fallbackStrength, physicalDirection * alignment, day);
        float blendedLength = blended.Length();
        direction = blendedLength > 1e-5f ? blended / blendedLength : fallbackDirection;
        strength = Math.Clamp(blendedLength, 0f, 1f);
    }

    internal static StudioLightRig Interpolate(in StudioLightRig a, in StudioLightRig b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        Vector3 key = LerpDirection(a.Key, b.Key, t);
        Vector3 fill = LerpDirection(a.Fill, b.Fill, t);
        Vector3 rim = LerpDirection(a.Rim, b.Rim, t);

        // Blend weighted directions, not unit vectors: opposing directions fade through zero strength instead of snapping through a 180-degree reversal.
        Vector2 shadowVector = Vector2.Lerp(
            a.ShadowDirection * a.ShadowStrength,
            b.ShadowDirection * b.ShadowStrength, t);
        float shadowStrength = Math.Clamp(shadowVector.Length(), 0f, 1f);
        Vector2 shadowDirection = shadowStrength > 1e-5f
            ? shadowVector / shadowStrength
            : (t < 0.5f ? a.ShadowDirection : b.ShadowDirection);

        return new StudioLightRig(key, fill, rim,
            Vector3.Lerp(a.KeyColor, b.KeyColor, t),
            Vector3.Lerp(a.FillColor, b.FillColor, t),
            Vector3.Lerp(a.RimColor, b.RimColor, t),
            shadowDirection, shadowStrength);
    }

    static Vector3 LerpDirection(Vector3 a, Vector3 b, float t)
    {
        Vector3 v = Vector3.Lerp(a, b, t);
        float length = v.LengthSquared();
        if (!float.IsFinite(length) || length < 1e-6f) return t < 0.5f ? a : b;
        return v / MathF.Sqrt(length);
    }

    static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

/// How a surface answers light. Authored in linear space; the matcap converts to display space.
public readonly record struct SurfaceSpec(
    Vector3 Albedo,  // diffuse colour of the non-metallic part
    Vector3 F0,  // reflectance at normal incidence: the tint of the metal
    float   Metalness,  // 0 = pure diffuse (rust, stone), 1 = pure metal
    float   Roughness,  // 0 = mirror, 1 = chalk
    float   EnvStrength,  // how much of the surrounding scene shows in the reflection
    float   Ambient,  // flat fill so no normal is ever pure black
    float   Wrap = 0f,  // diffuse wrap: 0 = Lambert; ~0.4 bleeds light past the terminator (skin)
    Vector3 Scatter = default);  // colour of that bleed (cheap subsurface glow); zero = none

public static class SurfacePresets
{
    /// Blackened forged iron: dark, cool, with a tight hard highlight and a bluish edge.
    public static readonly SurfaceSpec BlackIron = new(
        Albedo: new(0.030f, 0.030f, 0.034f), F0: new(0.25f, 0.255f, 0.275f),
        Metalness: 0.94f, Roughness: 0.44f, EnvStrength: 0.80f, Ambient: 0.006f);

    /// Worn steel: lighter, with a broader, brighter sheen where it has been polished by friction.
    public static readonly SurfaceSpec WornSteel = new(
        Albedo: new(0.050f, 0.050f, 0.054f), F0: new(0.40f, 0.41f, 0.43f),
        Metalness: 0.96f, Roughness: 0.38f, EnvStrength: 0.90f, Ambient: 0.008f);

    /// Iron gone warm and dull: a brown cast, rougher, less mirror.
    public static readonly SurfaceSpec AgedIron = new(
        Albedo: new(0.060f, 0.042f, 0.030f), F0: new(0.30f, 0.255f, 0.215f),
        Metalness: 0.82f, Roughness: 0.56f, EnvStrength: 0.62f, Ambient: 0.010f);

    /// Hemp: warm tan plant fibre; fully diffuse, rough as felt, with only a faint broad sheen at grazing light.
    public static readonly SurfaceSpec Hemp = new(
        Albedo: new(0.40f, 0.27f, 0.13f), F0: new(0.05f, 0.045f, 0.04f),
        Metalness: 0.0f, Roughness: 0.93f, EnvStrength: 0.05f, Ambient: 0.014f);

    /// Manila: paler and yellower than hemp, a little silkier.
    public static readonly SurfaceSpec Manila = new(
        Albedo: new(0.52f, 0.40f, 0.21f), F0: new(0.06f, 0.055f, 0.045f),
        Metalness: 0.0f, Roughness: 0.88f, EnvStrength: 0.06f, Ambient: 0.016f);

    /// Tarred rope: near-black brown with a dull wet sheen. Reads as a dark rope against a dark scene.
    public static readonly SurfaceSpec Tarred = new(
        Albedo: new(0.085f, 0.060f, 0.040f), F0: new(0.07f, 0.065f, 0.060f),
        Metalness: 0.0f, Roughness: 0.62f, EnvStrength: 0.20f, Ambient: 0.008f);

    /// Parasite flesh: sickly olive-green satin (the gloss is a separate WetCoat, since slime comes and goes)
    public static readonly SurfaceSpec ParasiteFlesh = new(
        Albedo: new(0.215f, 0.245f, 0.125f), F0: new(0.04f, 0.04f, 0.035f),
        Metalness: 0.0f, Roughness: 0.50f, EnvStrength: 0.22f, Ambient: 0.020f,
        Wrap: 0.42f, Scatter: new(0.060f, 0.082f, 0.020f));

    /// A clear liquid film over something else: no colour, only a hard highlight and a reflection of the surroundings.
    public static readonly SurfaceSpec WetCoat = new(
        Albedo: new(0f, 0f, 0f), F0: new(0.34f, 0.34f, 0.34f),
        Metalness: 0.0f, Roughness: 0.16f, EnvStrength: 0.95f, Ambient: 0f);

    /// Rust scale: pure diffuse, orange-brown, nearly matte. Blended over any of the above as patina.
    public static readonly SurfaceSpec Rust = new(
        Albedo: new(0.110f, 0.044f, 0.020f), F0: new(0.05f, 0.03f, 0.02f),
        Metalness: 0.04f, Roughness: 0.92f, EnvStrength: 0.04f, Ambient: 0.012f);

    /// Horn: near-black keratin with a smooth satin skin
    public static readonly SurfaceSpec Horn = new(
        Albedo: new(0.012f, 0.009f, 0.008f), F0: new(0.050f, 0.046f, 0.042f),
        Metalness: 0.0f, Roughness: 0.42f, EnvStrength: 0.20f, Ambient: 0.003f,
        Wrap: 0.28f, Scatter: new(0.050f, 0.010f, 0.004f));

    /// Candle tallow: ivory, soft and waxy; wrapped diffuse and a warm amber bleed at the terminator
    public static readonly SurfaceSpec Tallow = new(
        Albedo: new(0.62f, 0.54f, 0.38f), F0: new(0.050f, 0.046f, 0.040f),
        Metalness: 0.0f, Roughness: 0.58f, EnvStrength: 0.10f, Ambient: 0.020f,
        Wrap: 0.55f, Scatter: new(0.150f, 0.075f, 0.022f));
}

/// Lit colour baked by a unit view-space normal's X and Y (Z implied); two tables cross-fade so a lighting change doesn't pop.
public abstract class NormalLut
{
    readonly int _n;
    readonly Vector4[] _from, _to;
    bool _ready;

    protected NormalLut(int n) { _n = n; _from = new Vector4[n * n]; _to = new Vector4[n * n]; }

    /// Shading for one normal under a rig.
    protected abstract Vector4 Bake(Vector3 n, in StudioLightRig lights);

    /// Bakes the first table and follows lighting changes; call last in the derived constructor.
    protected void Register() => StudioLighting.Register(Rebake);

    void Rebake(float previousTransition, StudioLightRig lights)
    {
        if (_ready)
            for (int i = 0; i < _to.Length; i++) _from[i] = Vector4.Lerp(_from[i], _to[i], previousTransition);

        int N = _n;
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            float nx = x / (N - 1f) * 2f - 1f, ny = y / (N - 1f) * 2f - 1f;
            float r2 = nx * nx + ny * ny;
            if (r2 > 1f) { float k = 1f / Sqrt(r2); nx *= k; ny *= k; r2 = 1f; }
            _to[y * N + x] = Bake(new Vector3(nx, ny, Sqrt(Max(0f, 1f - r2))), in lights);
        }
        if (!_ready) { Array.Copy(_to, _from, _to.Length); _ready = true; }
    }

    protected Vector4 Sample4(float nx, float ny)
    {
        Locate(nx, ny, out int i, out float tx, out float ty);
        return Blend(i, tx, ty, StudioLighting.Transition);
    }

    /// Samples two same-size tables at one normal, sharing the coordinate setup.
    protected static void Sample4Pair(NormalLut a, NormalLut b, float nx, float ny, out Vector4 ca, out Vector4 cb)
    {
        a.Locate(nx, ny, out int i, out float tx, out float ty);
        float blend = StudioLighting.Transition;
        ca = a.Blend(i, tx, ty, blend);
        cb = b.Blend(i, tx, ty, blend);
    }

    void Locate(float nx, float ny, out int i, out float tx, out float ty)
    {
        int N = _n;
        float fx = Math.Clamp((nx * 0.5f + 0.5f) * (N - 1), 0f, N - 1.001f);
        float fy = Math.Clamp((ny * 0.5f + 0.5f) * (N - 1), 0f, N - 1.001f);
        int x0 = (int)fx, y0 = (int)fy;
        i = y0 * N + x0; tx = fx - x0; ty = fy - y0;
    }

    Vector4 Blend(int i, float tx, float ty, float blend)
    {
        if (blend <= 0f) return Bilinear(_from, i, tx, ty);
        if (blend >= 1f) return Bilinear(_to, i, tx, ty);
        int N = _n;
        float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty), w01 = (1f - tx) * ty, w11 = tx * ty;
        Vector4 c00 = Vector4.Lerp(_from[i], _to[i], blend);
        Vector4 c10 = Vector4.Lerp(_from[i + 1], _to[i + 1], blend);
        Vector4 c01 = Vector4.Lerp(_from[i + N], _to[i + N], blend);
        Vector4 c11 = Vector4.Lerp(_from[i + N + 1], _to[i + N + 1], blend);
        return c00 * w00 + c10 * w10 + c01 * w01 + c11 * w11;
    }

    Vector4 Bilinear(Vector4[] table, int i, float tx, float ty)
    {
        float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty), w01 = (1f - tx) * ty, w11 = tx * ty;
        return table[i] * w00 + table[i + 1] * w10 + table[i + _n] * w01 + table[i + _n + 1] * w11;
    }
}

/// A "material capture": a SurfaceSpec's display colour by facing direction.
public sealed class Matcap : NormalLut
{
    readonly SurfaceSpec _spec;

    public Matcap(in SurfaceSpec spec) : base(48)
    {
        _spec = spec;
        Register();
    }

    protected override Vector4 Bake(Vector3 n, in StudioLightRig lights) => new(Shade(n, in _spec, in lights), 0f);

    public Vector3 Sample(float nx, float ny)
    {
        Vector4 c = Sample4(nx, ny);
        return new(c.X, c.Y, c.Z);
    }

    public static void SamplePair(Matcap a, Matcap b, float nx, float ny, out Vector3 ca, out Vector3 cb)
    {
        Sample4Pair(a, b, nx, ny, out Vector4 va, out Vector4 vb);
        ca = new(va.X, va.Y, va.Z);
        cb = new(vb.X, vb.Y, vb.Z);
    }

    static Vector3 Shade(Vector3 n, in SurfaceSpec s, in StudioLightRig lights)
    {
        Vector3 v = Vector3.UnitZ;

        float ndlKey  = Max(0f, Vector3.Dot(n, lights.Key));
        float ndlFill = Max(0f, Vector3.Dot(n, lights.Fill));
        float ndlRim  = Max(0f, Vector3.Dot(n, lights.Rim));

        // diffuse: wrapped lighting spills past the terminator; specular keeps the unwrapped dots.
        float dKey = ndlKey, dFill = ndlFill;
        if (s.Wrap > 0f)
        {
            float inv = 1f / (1f + s.Wrap);
            dKey  = Max(0f, (Vector3.Dot(n, lights.Key)  + s.Wrap) * inv);
            dFill = Max(0f, (Vector3.Dot(n, lights.Fill) + s.Wrap) * inv);
        }
        Vector3 irradiance = lights.KeyColor * (1.30f * dKey)
                           + lights.FillColor * (0.22f * dFill)
                           + new Vector3(s.Ambient);
        Vector3 diffuse = s.Albedo * irradiance * (1f - s.Metalness);

        // Subsurface bleed: a glow peaking where the key light just stops reaching, strongest toward the silhouette.
        if (s.Scatter != Vector3.Zero)
        {
            float terminator = Exp(-Pow(Vector3.Dot(n, lights.Key) / 0.42f, 2f));
            diffuse += s.Scatter * (terminator * (0.35f + 0.65f * (1f - n.Z)) * (1f - s.Metalness));
        }

        // key highlight: tight lobe plus a broad sheen, Fresnel-weighted
        Vector3 h = Vector3.Normalize(lights.Key + v);
        float nh = Max(0f, Vector3.Dot(n, h));
        float vh = Max(0f, Vector3.Dot(v, h));
        float pTight = 12f + 520f * (1f - s.Roughness) * (1f - s.Roughness);
        float lobe = Pow(nh, pTight) * 1.7f + Pow(nh, Max(3f, pTight * 0.11f)) * 0.16f;
        float fres = Pow(1f - vh, 5f);
        Vector3 fSchlick = s.F0 + (Vector3.One - s.F0) * fres;
        Vector3 spec = fSchlick * lights.KeyColor * (lobe * ndlKey);

        // environment reflection
        Vector3 r = 2f * n.Z * n - v;  // view vector reflected about n
        // Rough metal reflects a blurred surround: blend the sharp environment toward its own average.
        float blur = s.Roughness * s.Roughness * 1.6f;
        blur = blur > 0.85f ? 0.85f : blur;
        Vector3 reflected = Vector3.Lerp(Environment(r, in lights), EnvAverage, blur) * s.EnvStrength;
        float grazing = Pow(1f - n.Z, 3f);  // reflections strengthen toward the silhouette
        Vector3 envF = s.F0 + (Vector3.One - s.F0) * (grazing * 0.55f);
        Vector3 refl = reflected * envF * (0.55f + 0.45f * s.Metalness);

        // cold rim from behind: only where the surface turns away from the viewer
        float rim = Pow(1f - n.Z, 2.4f) * ndlRim;
        Vector3 rimLight = lights.RimColor * (0.30f * rim) * (0.25f + 0.75f * s.Metalness);

        Vector3 lin = diffuse + spec + refl + rimLight;
        return ToDisplay(lin);
    }

    internal static readonly Vector3 EnvAverage = new(0.050f, 0.055f, 0.068f);

    /// A mostly dark surround (black ground, cool sky, cold backlight) so iron reads as mirror-like.
    internal static Vector3 Environment(Vector3 r) => Environment(r, StudioLighting.Current);

    internal static Vector3 Environment(Vector3 r, in StudioLightRig lights)
    {
        float up = -r.Y;  // screen up is -Y
        float sky = Smooth(-0.35f, 0.85f, up);

        Vector3 ground = new(0.006f, 0.006f, 0.008f);
        Vector3 zenith = new(0.085f, 0.100f, 0.135f);
        Vector3 env = Vector3.Lerp(ground, zenith, sky);

        float band = Exp(-Pow((up + 0.02f) / 0.20f, 2f));
        env += new Vector3(0.38f, 0.25f, 0.15f) * (band * 0.30f * Smooth(-0.6f, 0.4f, r.Z));

        float back = Max(0f, Vector3.Dot(r, lights.Rim));
        env += lights.RimColor * (Pow(back, 7f) * 0.85f);

        float key = Max(0f, Vector3.Dot(r, lights.Key));
        env += lights.KeyColor * (Pow(key, 12f) * 0.55f);  // softbox glow in the reflection
        return env;
    }

    /// Soft-shoulder tone map, then linear to display (sRGB-ish).
    internal static Vector3 ToDisplay(Vector3 lin)
    {
        static float F(float x)
        {
            x = Max(0f, x);
            x = 1f - Exp(-1.55f * x);  // shoulders highlights instead of clipping them
            return Pow(x, 1f / 2.2f);
        }
        return new(F(lin.X), F(lin.Y), F(lin.Z));
    }
}

/// Shared by lit strand materials: far-strand haze, soft cast shadow, growing-tip glint (scale = strand size in px).
internal static class StrandShading
{
    /// Colour a strand hazes toward as its Depth approaches 1.
    public static readonly Vector3 DepthFog = new(0.105f, 0.125f, 0.165f);

    public static readonly uint ShadowTint = Pack(0.015f, 0.016f, 0.022f);
    public static readonly uint FlareWarm  = Pack(1.00f, 0.80f, 0.52f);

    /// Soft cast band under the strand, displaced away from the key light.
    public static void DrawShadow(ImDrawListPtr dl, StrandPath path, float scale, float depth, float alpha,
                                  in MaterialContext ctx, bool closed, float visibleLen)
    {
        float a = alpha * 0.40f * (1f - 0.45f * depth) * StudioLighting.ShadowStrength;
        if (a <= 0.004f) return;

        float total = path.Length;
        bool full = closed || visibleLen >= total;
        float s0 = closed ? 0f : (full ? -scale * 0.5f : 0f);
        float s1 = closed ? total : (full ? total + scale * 0.5f : visibleLen);
        int rows = Math.Clamp((int)((s1 - s0) / (scale * 0.5f)), 3, 40);
        float reach = scale * 0.60f * (1f - 0.55f * depth) * StudioLighting.ShadowStrength;
        Vector2 offset = StudioLighting.ShadowDirection * reach;
        float hw = scale * 0.34f;
        float soft = hw * (0.9f + 1.1f * depth);

        ReadOnlySpan<float> across = stackalloc float[5] { -1f, -0.55f, 0f, 0.55f, 1f };
        ReadOnlySpan<float> prof = stackalloc float[5] { 0f, 0.62f, 1f, 0.62f, 0f };

        int v = 0;
        for (int r = 0; r <= rows; r++)
        {
            float sArc = s0 + (s1 - s0) * r / rows;
            Vector2 p, t;
            if (closed) SampleLoop(path, sArc, total, (s1 - s0) / rows * 0.5f, out p, out t);
            else        path.SampleAtArc(sArc, out p, out t);
            Vector2 nrm = new(-t.Y, t.X);
            float edgeFade = closed ? 1f : Min(1f, Min(r, rows - r) / 1.5f);

            for (int c = 0; c < 5; c++)
            {
                float w = across[c];
                MeshDraw.P[v] = p + offset + nrm * (w * (hw + soft * 0.5f * Abs(w)));
                MeshDraw.C[v] = WithAlpha(ShadowTint, a * prof[c] * edgeFade);
                v++;
            }
        }
        MeshDraw.Grid(dl, 4, rows, MeshDraw.WhiteUv(ctx.Time));
    }

    /// Position and tangent at arc length s on a closed loop; the wrapping central difference hides the seam.
    static void SampleLoop(StrandPath path, float s, float total, float h, out Vector2 p, out Vector2 t)
    {
        path.SampleAtArc(DrawHelpers.Wrap(s, total), out p, out _);
        path.SampleAtArc(DrawHelpers.Wrap(s + h, total), out Vector2 ahead, out _);
        path.SampleAtArc(DrawHelpers.Wrap(s - h, total), out Vector2 behind, out _);
        Vector2 d = ahead - behind;
        float len = d.Length();
        t = len > 1e-4f ? d / len : new Vector2(1f, 0f);
    }

    /// A bright pip with a warm halo, for the tip of a strand that is still growing or flying.
    public static void DrawFlare(ImDrawListPtr dl, Vector2 tip, float bar, float k, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { bar * 1.1f, bar * 3.0f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(FlareWarm, 0.30f * k),
            WithAlpha(FlareWarm, 0f),
        };
        MeshDraw.Radial(dl, tip, MeshDraw.WhiteUv(ctx.Time), WithAlpha(0xFFFFFFFFu, 0.85f * k),
                        10, rr, cc, 0f, 1f, 0, 0f);
    }
}
