// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Systems/Liquid/Liquid.cs. Everything below the closing marker is byte-identical to the source. ----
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

/// How a liquid moves, from one thickness axis (0 water, BloodAt blood, 1 slime); each value is calibrated at the three liquids and blended.
public readonly struct LiquidPhysics
{
    public const float BloodAt = 0.45f;

    // Piecewise-linear through the three calibrated liquids; exact at each one.
    internal static float At(float v, float water, float blood, float slime)
    {
        if (v <= 0f) return water;
        if (v < BloodAt) return Lerp(water, blood, (v / BloodAt));
        if (v == BloodAt) return blood;
        float t = (v - BloodAt) / (1f - BloodAt);
        return t >= 1f ? slime : Lerp(blood, slime, t);
    }

    public readonly float Viscosity;

    // drops and drips (px at 1080p, seconds)
    public readonly float Gravity, Drag, Stringiness, Satellites, MinSlope, Spacing;
    public readonly float CycleMin, CycleMax, ReleaseMin, ReleaseMax, LifeMin, LifeMax, SizeMin, SizeMax;

    // jets and pools
    public readonly float Breakup;  // 1/s: how fast a falling stream's ripples grow, at an 8 px radius
    public readonly float Ripple;  // size of the ripples a stream starts with
    public readonly float Wave, Damping, Smooth;  // pool surface: long-wave speed px/s at 140 px deep, drag 1/s, extra viscosity px^2/s
    public readonly float Splash, Foam, FoamLife;  // droplets thrown, foam laid down, seconds it lasts
    public readonly float Bubbles, Rise;  // bubbles dragged under, and how fast they climb (px/s)
    public readonly float Cling;  // how fast a bead runs down glass, px/s
    public readonly float Churn;  // how much a falling stream writhes and aerates

    // a film on a strand (Coat): px² per second per 100 px of strand, px of thickness, px/s, 1/s, seconds
    public readonly float Supply;  // matter arriving
    public readonly float DropArea;  // area a hanging drop holds before it necks (surface tension vs weight)
    public readonly float Hold;  // film thinner than this clings and does not run
    public readonly float MaxThick;  // most a film piles up before it bulges
    public readonly float Run;  // how fast a film at twice Hold runs down a vertical strand
    public readonly float Feed;  // how fast the underside hands matter to a hanging drop
    public readonly float Thread;  // how long a neck takes to thin to nothing under a full load
    public readonly float Stretch;  // how fast it lengthens meanwhile
    public readonly float Level;  // how fast a lump spreads out along a strand (1/s, per cell)
    public readonly float Index;  // power-law index n: 1 flows like water; below 1 it thins under strain (runs only on steep slopes, strings out long)
    public readonly float Absorb;  // how fast light is lost through a film (1/px of thickness): thick blood goes dark
    public readonly float WetMin;  // the film thickness, in holds, below which it will not wet a surface and leaves it bare: water beads off, slime clings
    public readonly float Bridge;  // chance a lengthening drop that touches another wet host sticks to it instead of falling

    public LiquidPhysics(float v)
    {
        v = Saturate(v);
        Viscosity = v;
        Gravity = At(v, 3000f, 1800f, 1500f);
        Drag = At(v, 1.1f, 1.6f, 1.6f);
        Stringiness = At(v, 0.04f, 0.50f, 0.85f);
        Satellites = At(v, 0.35f, 0.30f, 0.55f);
        MinSlope = At(v, 0.34f, 0.38f, 0.42f);
        Spacing = At(v, 90f, 110f, 150f);
        CycleMin = At(v, 1.2f, 2.2f, 3.0f); CycleMax = At(v, 2.6f, 4.2f, 5.4f);
        ReleaseMin = At(v, 40f, 70f, 60f); ReleaseMax = At(v, 90f, 150f, 130f);
        LifeMin = At(v, 1.6f, 2.0f, 2.4f); LifeMax = At(v, 2.2f, 2.8f, 3.2f);
        SizeMin = At(v, 2.4f, 2.8f, 3.4f); SizeMax = At(v, 4.0f, 4.6f, 5.6f);

        Breakup = At(v, 5.5f, 2.2f, 0f);
        Ripple = At(v, 0.045f, 0.035f, 0.010f);
        Wave = At(v, 650f, 424f, 78f);
        Damping = At(v, 2.4f, 4.2f, 11f);
        Smooth = At(v, 0f, 500f, 7000f);
        Splash = At(v, 1f, 0.55f, 0.10f);
        Foam = At(v, 1f, 0.45f, 0f);
        FoamLife = At(v, 2.4f, 1.5f, 0.8f);
        Bubbles = At(v, 1f, 0.5f, 0.2f);
        Rise = At(v, 150f, 85f, 22f);
        Cling = At(v, 70f, 28f, 5f);
        Churn = At(v, 1f, 0.6f, 0.15f);

        Supply = At(v, 26f, 46f, 70f);
        DropArea = At(v, 40f, 80f, 170f);
        Hold = At(v, 1.1f, 2.2f, 4.5f);
        MaxThick = At(v, 3.0f, 6.0f, 14.0f);
        Run = At(v, 150f, 60f, 16f);
        Feed = At(v, 1.6f, 1.0f, 0.6f);
        Thread = At(v, 0.10f, 0.55f, 1.9f);
        Stretch = At(v, 90f, 55f, 34f);
        Bridge = At(v, 0f, 0.1f, 0.4f);
        Level = At(v, 3f, 1.5f, 0.6f);
        Index = At(v, 1f, 0.7f, 0.25f);
        Absorb = At(v, 0f, 0.20f, 0.07f);
        WetMin = At(v, 0.34f, 0.24f, 0.14f);
    }

}

/// A liquid: look, physics, and the shading table baked from the look.
public sealed class Liquid
{
    public static readonly Liquid Water = new(LiquidPresets.Water);

    public readonly LiquidSpec Look;
    public readonly LiquidPhysics Phys;
    public readonly LiquidMatcap Matcap;

    public Liquid(in LiquidSpec look)
    {
        Look = look;
        Phys = new(look.Viscosity);
        Matcap = new(in look);
    }

    /// The liquid a particle slot resolves to after overrides; water if it isn't one.
    public static Liquid Resolve(EffectScene scene, DebuffKind owner, PrimitiveRole role) =>
        scene.Materials.Particle(owner, role) is ParticleGoop g ? g.Liquid : Water;
}

/// Falling drops, each optionally trailing the thread it let go of; shared by Coat and LiquidField.
internal sealed class DropPool
{
    public struct Drop
    {
        public DebuffKind Owner;
        public Vector2 Pos, Vel, Gravity;
        public Vector2 Anchor, Pinch;  // where the string was fixed, and where it broke
        public float Born, Life, Size, Brightness;
        public float Amount;  // the liquid it carries (px²); 0 for drops that don't track it
        public float Tether;  // thickness of the string at the moment of release, fraction of Size
        public float RecoilTime;  // how long the string takes to snap back; 0 = no string
        public float Drag;
        public int   Seed;
        public int   HostSeed;  // the strand it came from, so it is drawn with that strand
        public int   Variant;  // GoopDraw.Speck for a droplet too small to mesh, GoopDraw.Free for one that wobbles as it falls
        public float Released;  // when it came loose (Free drops animate their shape from it)
        public string? Material;
        public Vector4? ColorOverride;
    }

    /// Asked of each drop after it moves; true removes it.
    public interface IHook { bool Hit(ref Drop d); }
    public struct NoHook : IHook { public bool Hit(ref Drop d) => false; }

    public readonly Drop[] Items;
    public int Count;

    public DropPool(int capacity) => Items = new Drop[capacity];

    public bool Full => Count >= Items.Length;

    /// What expired or fell past the floor, by amount: a sink the owner can book.
    public double Left;

    /// False when the pool is full; the caller keeps the liquid.
    public bool Add(in Drop d)
    {
        if (Count >= Items.Length) return false;
        Items[Count++] = d;
        return true;
    }

    /// Retires expired drops, then moves the rest.
    public void Advance<T>(float time, float dt, float floor, ref T hook) where T : struct, IHook
    {
        int w = 0;
        for (int i = 0; i < Count; i++)
        {
            ref Drop d = ref Items[i];
            if (time - d.Born >= d.Life) { Left += d.Amount; continue; }
            d.Vel += d.Gravity * dt;
            d.Vel *= Exp(-d.Drag * dt);
            d.Pos += d.Vel * dt;
            if (d.Pos.Y > floor) { Left += d.Amount; continue; }
            if (hook.Hit(ref d)) continue;
            Items[w++] = d;
        }
        Count = w;
    }

    /// Hands every drop to the scene as a Goop particle; a broken string snaps back to its anchor.
    public void Emit(EffectScene scene, float time, bool hosted, float brightness = 1f)
    {
        for (int i = 0; i < Count; i++)
        {
            ref readonly Drop d = ref Items[i];
            float age = time - d.Born;
            float t01 = Saturate(age / d.Life);

            var p = new ParticlePrimitive
            {
                Owner = d.Owner,
                Position = d.Pos,
                Velocity = d.Vel,
                Size = d.Size,
                AgeRatio = t01,
                Brightness = d.Brightness * brightness * ParticleSystem.FadeFor(t01),
                Seed = d.Seed,
                HasHost = hosted, HostSeed = d.HostSeed,
                Role = PrimitiveRole.Goop,
                Variant = d.Variant,
                Age = time - d.Released,
                MaterialName = d.Material,
                ColorOverride = d.ColorOverride,
            };

            if (d.RecoilTime > 0f && age < d.RecoilTime)
            {
                float k = age / d.RecoilTime;
                float eased = 1f - (1f - k) * (1f - k);
                p.Anchor = d.Anchor;
                p.ThreadEnd = Vector2.Lerp(d.Pinch, d.Anchor, eased);
                p.Tether = d.Tether * (1f - 0.65f * k);
            }
            scene.AddParticleForOwner(p, d.Owner);
        }
    }
}

/// How a liquid answers light (water, blood, slime, venom), authored in linear space; Viscosity is its thickness for LiquidPhysics
public readonly record struct LiquidSpec(
    Vector3 Thin,
    Vector3 Deep,
    float Opacity,
    float EdgeOpacity,
    float Gloss,
    float Caustic,
    float Env,
    float Sheen = 0.20f,
    float Window = 0.30f,
    float Viscosity = 1f);

public static class LiquidPresets
{
    /// Sickly yellow-green mucus: translucent, glossy, with a bright caustic.
    public static readonly LiquidSpec Slime = new(
        Thin: new(0.62f, 0.72f, 0.16f), Deep: new(0.045f, 0.105f, 0.012f),
        Opacity: 0.90f, EdgeOpacity: 0.55f, Gloss: 0.88f, Caustic: 1.15f, Env: 1.0f, Viscosity: 1f);

    /// Blood: arterial red where thin, nearly black where deep, almost opaque, with a hard wet highlight.
    public static readonly LiquidSpec Blood = new(
        Thin: new(0.55f, 0.008f, 0.012f), Deep: new(0.17f, 0.000f, 0.004f),
        Opacity: 0.97f, EdgeOpacity: 0.80f, Gloss: 0.92f, Caustic: 0.30f, Env: 0.12f, Sheen: 0.02f, Window: 0.12f, Viscosity: LiquidPhysics.BloodAt);

    /// Clear water: mostly see-through, so it reads by its hard highlights, bright refracted lower edge and dark rim.
    public static readonly LiquidSpec Water = new(
        Thin: new(0.36f, 0.66f, 0.82f), Deep: new(0.010f, 0.075f, 0.118f),
        Opacity: 0.32f, EdgeOpacity: 0.70f, Gloss: 0.98f, Caustic: 1.5f, Env: 1.5f, Sheen: 0.30f, Window: 0.55f, Viscosity: 0f);
}

/// A LiquidSpec baked by view-space normal: display colour (xyz) and opacity (w).
public sealed class LiquidMatcap : NormalLut
{
    readonly LiquidSpec _spec;

    public LiquidMatcap(in LiquidSpec spec) : base(64)
    {
        _spec = spec;
        Register();
    }

    protected override Vector4 Bake(Vector3 n, in StudioLightRig lights) => Shade(n, in _spec, in lights);

    public Vector4 Sample(float nx, float ny) => Sample4(nx, ny);

    static Vector4 Shade(Vector3 n, in LiquidSpec s, in StudioLightRig lights)
    {
        float nz = n.Z;
        float rimness = 1f - nz;  // 0 at the middle of a bead, 1 at its silhouette
        float thick = Pow(nz, 0.75f);  // how much liquid the view ray crosses

        // body: light that enters, is tinted by the liquid, and leaves toward the viewer
        Vector3 body = Vector3.Lerp(s.Thin, s.Deep, thick);
        float keyWrap = Max(0f, (Vector3.Dot(n, lights.Key) + 0.55f) / 1.55f);
        Vector3 light = lights.KeyColor * (0.28f + 0.85f * keyWrap) + lights.FillColor * 0.42f;
        body *= light;
        // A thin dark line at the silhouette: the liquid refracts the edge of the scene
        body *= 1f - 0.34f * Smooth(0.80f, 1.0f, rimness);

        float opacity = Lerp(s.EdgeOpacity, s.Opacity, thick);

        // light added on top of the body
        Vector3 add = Vector3.Zero;

        // Hard key highlight and a broader, dimmer sheen under it.
        Vector3 h = Vector3.Normalize(lights.Key + Vector3.UnitZ);
        float nh = Max(0f, Vector3.Dot(n, h));
        // Per-vertex shading can't carry a lobe narrower than the vertex spacing
        float sharp = 30f + 240f * s.Gloss * s.Gloss;
        add += lights.KeyColor * (Pow(nh, sharp) * 1.5f + Pow(nh, 14f) * s.Sheen);

        // A smaller, cooler window reflected from the fill side: the second highlight makes a drop read as wet, not shiny.
        Vector3 hf = Vector3.Normalize(lights.Fill + Vector3.UnitZ);
        float nhf = Max(0f, Vector3.Dot(n, hf));
        add += new Vector3(0.80f, 0.92f, 1.0f) * (Pow(nhf, sharp * 0.5f) * s.Window);

        // The surround, reflected at grazing angles (Schlick, dielectric).
        float fres = 0.04f + 0.96f * Pow(rimness, 4.5f);
        Vector3 r = n * (2f * nz) - Vector3.UnitZ;
        add += Matcap.Environment(r, in lights) * (s.Env * fres * 1.7f);

        // Caustic: the key light bent by the bead lands in a crescent on the side facing away from it, tinted by the body.
        float rl = Sqrt(n.X * n.X + n.Y * n.Y);
        if (rl > 1e-4f)
        {
            Vector2 away = new(-lights.Key.X, -lights.Key.Y);
            away /= away.Length();
            float facing = Max(0f, (n.X * away.X + n.Y * away.Y) / rl);
            float crescent = Pow(facing, 2.6f) * Smooth(0.28f, 0.92f, rimness) * (1f - 0.35f * Smooth(0.92f, 1f, rimness));
            add += (s.Thin * 1.9f + new Vector3(0.10f)) * (crescent * s.Caustic);
        }

        // composite: overlay light also raises opacity, so highlights stay solid over a dark scene
        float lum = add.X * 0.30f + add.Y * 0.59f + add.Z * 0.11f;
        float alpha = Lerp(opacity, 1f, Saturate(lum * 1.5f));
        Vector3 premult = body * opacity + add;
        Vector3 straight = premult / Max(alpha, 1e-3f);
        Vector3 display = Matcap.ToDisplay(straight);
        return new(display, Saturate(alpha));
    }

}

/// A pool surface held as standing-wave modes: gravity-wave dispersion, damping that grows with k^2, reflecting screen walls (zero slope at either end), fixed volume.
internal sealed class PoolSurface
{
    const float RootTau = 2.5066283f;  // sqrt(2 pi)

    public float[] H = [];  // surface height per column, px, up is positive

    int _n, _stride, _modes;
    float _len;
    float[] _k = [], _cos = [], _a = [], _v = [], _t = [], _acc = [];

    // per-mode step terms, rebuilt only when depth, dt or the liquid change
    float[] _blow = [], _w2 = [], _damp = [], _decay = [], _cosw = [], _sinw = [];
    float _cDepth = -1f, _cDt, _cG, _cNu, _cDrag;

    /// Sizes the surface to n columns across len px, all at rest. Modes run down to a 4-column wavelength.
    public void Begin(int n, float len)
    {
        if (n != _n || Abs(len - _len) > 0.5f)
        {
            _n = n; _len = len;
            _modes = Math.Max(1, (n - 1) / 2);
            _stride = (n + 15) & ~15;
            H = new float[n];
            _acc = new float[_stride];
            int m1 = _modes + 1;
            _a = new float[m1]; _v = new float[m1]; _t = new float[m1]; _k = new float[m1];
            _blow = new float[m1]; _w2 = new float[m1]; _damp = new float[m1]; _decay = new float[m1]; _cosw = new float[m1]; _sinw = new float[m1];
            _cos = new float[m1 * _stride];
            float dx = len / (n - 1);
            for (int m = 1; m <= _modes; m++)
            {
                _k[m] = PI * m / len;
                for (int i = 0; i < n; i++) _cos[m * _stride + i] = Cos(_k[m] * i * dx);
            }
        }
        Array.Clear(_a); Array.Clear(_v); Array.Clear(_t); Array.Clear(H);
        _cDepth = -1f;
    }

    /// Strikes the surface under a Gaussian of width reach at x (push px/s, positive up); a pressure impulse, so long swells barely feel it.
    public void Kick(float x, float reach, float push) => Spread(_v, x, reach, push, reach);

    /// Presses the surface under a Gaussian of width reach at x for this step only (negative lifts); it settles to depth px.
    public void Press(float x, float reach, float depth) => Spread(_t, x, reach, -depth, 0f);

    // adds amount * Gaussian to the per-mode cosine coefficients; a nonzero blow weights mode m by blow * k tanh(k depth)
    void Spread(float[] into, float x, float reach, float amount, float blow)
    {
        if (_modes == 0 || reach <= 0f || amount == 0f) return;
        float c1 = Cos(PI * x / _len), q = PI * reach / _len;
        float r = Exp(-0.5f * q * q), r2 = r * r;
        float amp = 2f * amount * reach * RootTau / _len;
        float prev = 1f, cur = c1, g = r, t = r;  // cos(m theta) by recurrence; g is the Gaussian's share of mode m
        for (int m = 1; m <= _modes && g > 1e-4f; m++)
        {
            into[m] += amp * g * cur * (blow > 0f ? blow * _blow[m] : 1f);
            (prev, cur) = (cur, 2f * c1 * cur - prev);
            t *= r2; g *= t;
        }
    }

    /// Advances every awake mode exactly, then rebuilds H. g in px/s^2, depth in px, nu in px^2/s, drag in 1/s.
    public void Step(float dt, float depth, float g, float nu, float drag)
    {
        if (Abs(depth - _cDepth) > 0.4f || Abs(dt - _cDt) > 0.01f * dt || g != _cG || nu != _cNu || drag != _cDrag)
            Rebuild(dt, depth, g, nu, drag);

        Array.Clear(_acc);
        for (int m = 1; m <= _modes; m++)
        {
            float a = _a[m], v = _v[m], eq = _t[m];
            if (a == 0f && v == 0f && eq == 0f) continue;
            _t[m] = 0f;
            a -= eq;  // the mode swings about where the load wants it

            float w2 = _w2[m], d = _damp[m], e = _decay[m], c = _cosw[m], s = _sinw[m];
            float an = e * (a * c + (v + d * a) * s), vn = e * (v * c - (w2 * a + d * v) * s);
            if (an * an * w2 + vn * vn < 1e-9f && eq == 0f) { _a[m] = _v[m] = 0f; continue; }
            an += eq;
            _a[m] = an; _v[m] = vn;

            var amp = new Vector<float>(an);
            int row = m * _stride;
            for (int i = 0; i < _stride; i += Vector<float>.Count)
                (new Vector<float>(_acc, i) + amp * new Vector<float>(_cos, row + i)).CopyTo(_acc, i);
        }
        Array.Copy(_acc, H, _n);
    }

    // each mode is a damped oscillator (w^2 = g k tanh(k depth)), advanced exactly over dt: e * (cos, sin / wd), cosh/sinh if overdamped
    void Rebuild(float dt, float depth, float g, float nu, float drag)
    {
        (_cDepth, _cDt, _cG, _cNu, _cDrag) = (depth, dt, g, nu, drag);
        for (int m = 1; m <= _modes; m++)
        {
            float k = _k[m], th = Tanh(k * depth), w2 = g * k * th, d = drag + nu * k * k, disc = w2 - d * d, c, s;
            if (disc > 1e-6f)
            {
                float wd = Sqrt(disc);
                (s, c) = SinCos(wd * dt);
                s /= wd;
            }
            else if (disc < -1e-6f)
            {
                float wd = Sqrt(-disc), x = Min(wd * dt, 60f);
                c = Cosh(x); s = Sinh(x) / wd;
            }
            else { c = 1f; s = dt; }
            (_blow[m], _w2[m], _damp[m], _decay[m], _cosw[m], _sinw[m]) = (k * th, w2, d, Exp(-d * dt), c, s);
        }
    }
}

/// The pool, streams, foam and bubbles of a LiquidField, drawn in the liquid the field was given.
public sealed class RegionLiquid : RegionMaterial<LiquidField>
{
    public override string Name => "region.liquid";

    protected override void Draw(ImDrawListPtr dl, LiquidField f, in RegionPrimitive r, in MaterialContext ctx) =>
        LiquidDraw.Draw(dl, f, r.Alpha * ctx.Alpha, in ctx);
}
