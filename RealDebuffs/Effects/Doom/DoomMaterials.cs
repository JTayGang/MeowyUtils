namespace RealDebuffs.Effects.Framework.Materials;

/// Blood painted along a path as lit, wet geometry: a thick ribbon whose cross-section is a flattened tube; the GPU lights it (Draw packs the width, lean, thickness and glow)
public sealed class StrokeBlood : IStrokeMaterial
{
    public string Name => "stroke.blood";
    public string[] NaturalLanguageWords { get; } = { "bloodpaint", "smear", "smears", "smeared", "daub", "daubed" };

    static readonly LightStrand Strand = new();

    // thickness: Shared by the drawing and by RadiusAt, so a drip finds the real edge of the paint.
    const float EdgeNoiseAmp = 0.11f;  // fraction of the half-width the edge wanders
    const float EdgeNoiseScale = 0.0105f;  // noise cycles per px of arc

    static float WidthScale(float arc, int seed, float total, bool closed)
    {
        float s = seed * 0.0137f;
        return 1f + EdgeNoiseAmp * Noise.Along(arc, EdgeNoiseScale, s, 1.7f, total, closed)
                  + 0.5f * EdgeNoiseAmp * Noise.Along(arc, EdgeNoiseScale * 3.1f, s * 1.9f, 5.3f, total, closed);
    }

    static float Lean(float arc, int seed, float total, bool closed) =>
        0.16f * Noise.Along(arc, 0.017f, seed * 0.0071f, 9.1f, total, closed);

    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide) =>
        Max(1f, 0.5f * Max(3f, s.WidthHint) * (1f - 0.12f * Saturate(s.Depth)) * WidthScale(arc, s.Seed, s.Path.Length, s.Closed));

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        if (gpu is not { Ready: true } || !s.Visible(in ctx, out float alpha, out float reveal)) return;
        var path = s.Path;

        float total = path.Length;
        if (total < 4f) return;

        float px = ctx.ScreenScale;
        float depth = Saturate(s.Depth);
        float width = Max(4f * px, s.WidthHint) * (1f - 0.12f * depth);
        float visibleLen = total * reveal;
        float agit = Saturate(s.Agitation);

        float step = Math.Clamp(width * 0.42f, 7f * px, 14f * px);
        var st = Strand;
        st.Resample(path, visibleLen, step);
        st.Light(in s, ctx.Time, total, width, px, 0f);  // Lum: a shimmer and pulses of energy running along the line
        int n = st.Count;
        if (n < 2) return;

        bool closedFull = s.Closed && reveal >= 0.999f;
        var spec = new GpuBatch.TubeSpec
        {
            Z = gpu.TubeCount * GpuBatch.LayerPx, Alpha = Min(1f, 0.99f * alpha * (1f - 0.40f * depth)),  // far paint is dimmer
            Diameter = width, Fog = 0.50f * depth, Agit = agit, Seed = s.Seed & 0xFFFF, Px = px, Recolour = ColorOverrideParams, Kind = GpuBatch.KindPaint,  // and hazier
        };
        if (!gpu.BeginTube(in spec)) return;
        gpu.PlaceOnce();

        var pts = st.Pts; var nrm = st.Nrm; var arc = st.Arc; var lum = st.Lum;
        float half0 = width * 0.5f;
        bool capStart = !s.FlushStart && !closedFull;
        bool capEnd = !closedFull;
        float capLen = half0 * 0.95f;

        for (int i = 0; i < n; i++)
        {
            Vector2 nm = nrm[i];
            float nl = nm.Length();
            Vector2 nu = nl > 1e-4f ? nm / nl : new Vector2(0f, -1f);  // the unit normal: which way the paint's surface leans

            float a = arc[i];
            float hw = half0 * WidthScale(a, s.Seed, total, s.Closed);
            if (capStart) hw *= Cap(a, capLen);
            if (capEnd) hw *= Cap(visibleLen - a, capLen);
            hw = Max(0.01f, hw);

            // Local unevenness: a slow lean in the surface (paint is never flat), and thin or thick patches.
            float lean = Lean(a, s.Seed, total, s.Closed);
            float thickness = 0.5f + 0.5f * Noise.Along(a, 0.006f, s.Seed * 0.0029f, 2.3f, total, s.Closed);  // 0 = thin smear, 1 = pooled

            // A pulse of energy running through the sigil lights the paint from inside.
            float pulse = Max(0f, lum[i] - 0.82f);
            float glow = (0.07f + 0.55f * pulse) * (0.30f + 0.70f * agit) + 0.30f * agit * agit;

            gpu.AddRow(pts[i], hw, a, new Vector2(nu.Y, -nu.X), 0f, 1f, lean, 0f, thickness, glow, 0f, 0f, 0f, 0f);
        }
        gpu.EndTube(Max(4f * px, 0.3f * step), Max(2.5f * px, 0.25f * half0), half0 * 1.2f);

        // The pen: a bead of fresh blood on a hot point, where the line is still being laid.
        if (reveal < 0.999f && s.TipFlare > 0.001f)
            DrawTip(pts[n - 1], width, Saturate(s.TipFlare) * alpha, in ctx);
    }

    /// Round end: the half-width falls away like a circle's over the last capLen px.
    static float Cap(float distanceToEnd, float capLen)
    {
        if (distanceToEnd >= capLen) return 1f;
        float k = 1f - Max(0f, distanceToEnd) / capLen;
        return Sqrt(Max(0f, 1f - k * k));
    }

    /// A bright pip in a pool of ember light: the hot point of the pen that lays the paint down.
    static void DrawTip(Vector2 tip, float width, float k, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { width * 0.55f, width * 1.9f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(DoomColor.Glow.Sample(0.62f), 0.38f * k),
            WithAlpha(DoomColor.Glow.Sample(0.30f), 0f),
        };
        var mb = MeshBuilder.Scratch;
        mb.Radial(tip, WithAlpha(DoomColor.Glow.Sample(1f), 0.95f * k), 12, rr, cc, 0f, 1f, 0, 0f);
        mb.Disc(tip, Max(1.2f, width * 0.30f), WithAlpha(DoomColor.Glow.Sample(0.55f), 0.95f * k));
        mb.Disc(tip, Max(0.8f, width * 0.12f), WithAlpha(DoomColor.Glow.Sample(1f), 0.95f * k));
        mb.Flush(ctx.Gpu);
    }

    // what it sheds, and what happens when it is hit

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Blood that runs and pools along the paint and hangs off the underside; its matter is whatever the Goop slot holds.
    static readonly StrokeEmission[] Shed =
    {
        StrokeEmission.Coated(PrimitiveRole.Goop, supply: 1.0f, clump: 0.5f, skin: 0.3f),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// A splatter flung off the point of impact.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Goop, CountMin: 5, CountMax: 9,
            SpeedMin: 180f, SpeedMax: 520f, LifespanMin: 1.1f, LifespanMax: 1.8f,
            SizeMin: 2.2f, SizeMax: 5.0f, ConeRadians: 1.25f, Gravity: new Vector2(0f, 1800f)),
    };
}

/// A candle: an ivory pillar with its runs of wax, the melt glowing on top and its flame, all one sprite (Fx.hlsl CandlePixel).
public sealed class ParticleCandle : IParticleMaterial
{
    public string Name => "particle.candle";
    public string[] NaturalLanguageWords { get; } = { "candle", "candles", "taper", "tapers", "wax" };

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = Saturate(p.Brightness * ctx.Alpha), r = p.Size;
        if (ctx.Gpu?.Fx is not { } fx || k <= 0.004f || r <= 1.5f) return;

        Burning(in p, ctx.Time, out float burn, out float flick, out float height, out float push);
        bool tinted = ColorOverrideActive;
        Vector2 up = new(Sin(p.Rotation), -Cos(p.Rotation));

        Light(fx, in p, k, burn, flick, height, up);
        fx.Candle(p.Position, r, height, p.Rotation, WithAlpha(DoomColor.Flame.Sample(0.70f), k), burn, push, flick, tinted, p.Seed);
    }

    /// How a candle burns now: burn 0..1 and over, flicker 0..1, its height and how far its flame is blown, both in its radii.
    internal static void Burning(in ParticlePrimitive p, float time, out float burn, out float flick, out float height, out float push)
    {
        float lit = Saturate(p.AgeRatio), vigor = p.Variant == 0 ? 1f : Saturate((p.Variant & 0xFF) / 255f);
        burn = Smooth(lit) * vigor * (1f + 1.6f * lit * (1f - lit) * (1f - lit));   // it flares a little as it takes
        float ph = Hash01(p.Seed + 2) * 40f, slow = Noise.Value(time * 1.9f + ph, 4.1f);
        flick = 0.5f + 0.5f * Noise.Value(time * 7.3f + ph, 1.3f);
        height = 4.6f + 2.8f * Hash01(p.Seed + 1); push = Math.Clamp(p.Sway / p.Size + 0.35f * slow, -2.4f, 2.4f);
    }

    /// The light it throws on the air round it.
    internal static void Light(FxBatch fx, in ParticlePrimitive p, float k, float burn, float flick, float height, Vector2 up)
    {
        if (burn > 0.01f)
            fx.Sprite(FxSprite.Orb, p.Position + up * (p.Size * (height + 2f)), new(p.Size * 11f, p.Size * 11f), WithAlpha(DoomColor.Glow.Sample(0.78f), 0.40f * k * burn * (0.85f + 0.15f * flick)), p.Seed, p0: 0.01f);
    }

    // as a stroke emitter: candles that light as they drift up

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Candle,
            DensityPer100px: 0.06f,
            SpeedMin: 6f, SpeedMax: 16f,
            LifespanMin: 3.4f, LifespanMax: 5.6f,
            SizeMin: 7f, SizeMax: 11f,
            SpreadRadians: 0.8f,
            BiasVelocity: new Vector2(0f, -10f),
            PrimaryDirection: new Vector2(0f, -1f)),
    };
}

/// A horn: a tapering tube of near-black keratin, ringed with growth ridges that crowd toward the tip; the GPU lights it (Draw packs the taper and ridge phase)
public sealed class StrokeHorn : IStrokeMaterial
{
    public string Name => "stroke.horn";
    public string[] NaturalLanguageWords { get; } = { "horn", "horns", "antler", "antlers", "tusk", "tusks" };

    static readonly LightStrand Strand = new();

    /// Half-width at fraction s of the horn's length: thick at the root, an even taper, a fine point.
    static float Radius(float s, float r0) => r0 * Pow(Max(0f, 1f - s), 0.80f);

    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
    {
        float total = Max(1f, s.Path.Length);
        return Max(0.6f, Radius(arc / total, 0.5f * Max(6f, s.WidthHint)));
    }

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        if (gpu is not { Ready: true } || !s.Visible(in ctx, out float alpha, out float reveal)) return;
        var path = s.Path;

        float total = path.Length;
        if (total < 8f) return;

        float px = ctx.ScreenScale;
        float r0 = 0.5f * Max(6f * px, s.WidthHint);
        float depth = Saturate(s.Depth);
        float visibleLen = total * reveal;

        var st = Strand;
        st.Resample(path, visibleLen, Math.Clamp(r0 * 0.5f, 8f * px, 22f * px));
        int n = st.Count;
        if (n < 2) return;

        var spec = new GpuBatch.TubeSpec
        {
            Z = gpu.TubeCount * GpuBatch.LayerPx, Alpha = alpha * (1f - 0.35f * depth), Diameter = 2f * r0, Fog = 0.5f * depth, Agit = Saturate(s.Agitation),
            Seed = s.Seed & 0xFFFF, Px = px, Recolour = ColorOverrideParams, Material = GpuMaterials.Horn, Kind = GpuBatch.KindHorn,
        };
        if (!gpu.BeginTube(in spec)) return;
        gpu.PlaceOnce();

        var pts = st.Pts; var nrm = st.Nrm; var arc = st.Arc;
        for (int i = 0; i < n; i++)
        {
            float a = arc[i];
            float f = a / total;  // 0 at the base, 1 at the tip
            float r = Max(0.2f, Radius(f, r0));

            Vector2 nm = nrm[i];
            float nl = nm.Length();
            Vector2 nu = nl > 1e-4f ? nm / nl : new Vector2(0f, -1f);
            Vector2 tan = new(nu.Y, -nu.X);  // along the horn, base to tip

            // Growth ridges: close-set bands crowding toward the tip; the shader reads their phase for the crests and the tilt along the horn.
            float phase = a / (0.62f * r0) * (1f + 0.9f * f);
            float ridgeAmp = Smooth(0.03f, 0.18f, f) * (1f - 0.55f * f) * (0.62f + 0.38f * (1f + Sin(f * 23f + s.Seed * 0.37f) * Sin(f * 9.1f + 1.7f)));  // uneven: some rings deep, some worn flat
            float emerge = Smooth(0.0f, 0.22f, f);  // the base fades into the dark it rises from; the tip stays crisp

            gpu.AddRow(pts[i], r, a, tan, 0f, 1f, phase * Tau, emerge, ridgeAmp, 0f, f, 0f, 0f, 0f);
        }
        gpu.EndTube(Max(1.6f * px, 0.07f * r0), Max(1.5f * px, 0.12f * r0), r0 * 1.05f);  // fine along the horn: the growth rings are geometry, a few segments per ring
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Smoke curling off a horn, and nothing else: it is stone-dead.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Smoke,
            DensityPer100px: 0.18f,
            SpeedMin: 6f, SpeedMax: 16f,
            LifespanMin: 2.2f, LifespanMax: 3.8f,
            SizeMin: 14f, SizeMax: 26f,
            SpreadRadians: 1.1f,
            BiasVelocity: new Vector2(0f, -12f),
            PrimaryDirection: new Vector2(0f, -1f)),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => default;
}

/// A bar of molten metal laid along a path.
public sealed class StrokeMagma : IStrokeMaterial
{
    readonly string _name;
    readonly Palette _palette;

    public StrokeMagma() : this("stroke.magma", DoomColor.Glow, "magma", "lava", "molten") { }

    /// The same molten bar in another palette: register one per theme.
    internal StrokeMagma(string name, Palette palette, params string[] words)
    {
        _name = name;
        _palette = palette;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    // Across the bar: a zero-alpha fringe either side, then rim, shoulder, core, shoulder, rim.
    static readonly float[] Across = { -1.55f, -1.00f, -0.55f, 0f, 0.55f, 1.00f, 1.55f };
    const int Cols = 7;

    static readonly LightStrand Strand = new();
    static readonly MeshBuilder Mb = new();

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        if (!s.Visible(in ctx, out float alpha, out float reveal)) return;

        float total = path.Length;
        if (total < 4f) return;

        float px = ctx.ScreenScale;
        float width = Max(3f * px, s.WidthHint);
        float depth = Saturate(s.Depth);
        float visibleLen = total * reveal;
        float time = ctx.Time;
        bool overridden = ColorOverrideActive;
        float agit = Saturate(s.Agitation);

        float step = Math.Clamp(width * 1.4f, 14f * px, 22f * px);  // the heat varies over tens of px, so it needs no finer
        var st = Strand;
        st.Resample(path, visibleLen, step);
        st.Light(in s, time, total, width, px, 0f);
        int n = st.Count;
        if (n < 2) return;

        float near = 1f - 0.55f * depth;
        float soften = 1f + 0.9f * depth;
        float cool = 0.16f * depth;  // far metal has lost its top end to the haze

        var pts = st.Pts;
        var nrm = st.Nrm;
        var arc = st.Arc;
        var lum = st.Lum;

        // The heat of each sample, once: it drives the width, the bloom and every column's colour.
        Span<float> heat = stackalloc float[Math.Min(n, 1200)];
        float phase = s.Seed * 0.0173f;
        for (int i = 0; i < heat.Length; i++)
        {
            float a = arc[i];
            float n1 = Noise.Along(a, 0.0105f, phase, time * 0.30f, total, s.Closed);
            float n2 = Noise.Along(a, 0.0340f, phase * 2.3f, time * 0.85f + 3.1f, total, s.Closed);
            float pulse = Max(0f, lum[i] - 0.85f);
            heat[i] = Math.Clamp(0.58f + 0.34f * n1 + 0.16f * n2 + 0.60f * pulse + 0.42f * agit - cool, 0.10f, 1.30f);
        }

        Mb.Clear();

        // 1. Bloom: a wide faint tent, strongest where the metal is hottest.
        {
            Span<float> half = stackalloc float[heat.Length];
            Span<uint> col = stackalloc uint[heat.Length];
            float reach = Max(9f * px, width * 1.7f * soften);
            for (int i = 0; i < heat.Length; i++)
            {
                half[i] = reach * (0.75f + 0.25f * heat[i]);
                col[i] = Tint(_palette.Sample(0.24f + 0.10f * heat[i]), alpha * 0.30f * near * Min(heat[i], 1.2f), overridden);
            }
            Mb.Tent(pts.AsSpan(0, heat.Length), nrm.AsSpan(0, heat.Length), half, col);
        }

        // 2. The bar: a grid of rows along it by columns across it, so the cross-section can go from rim to core.
        Mb.Reserve(heat.Length * Cols, (heat.Length - 1) * (Cols - 1) * 6);
        int first = -1;
        for (int i = 0; i < heat.Length; i++)
        {
            float h = heat[i];
            float hw = width * 0.5f * (0.82f + 0.24f * h);

            for (int c = 0; c < Cols; c++)
            {
                float u = Across[c];
                bool fringe = c == 0 || c == Cols - 1;
                float uc = Math.Clamp(u, -1f, 1f);
                float prof = 1f - uc * uc;  // 1 at the core, 0 at the rim

                // Temperature across the section: the core carries the full heat, the rim well under it.
                float temp = h * Pow(Max(prof, 0f), 0.85f) + 0.04f;
                float cv = Saturate(0.10f + 0.90f * temp);
                float a = fringe ? 0f : Saturate(prof * 2.4f) * (0.62f + 0.38f * Min(h, 1f));

                uint color = Tint(_palette.Sample(cv), alpha * near * a, overridden);
                float off = fringe ? Math.Sign(u) * (hw + 1.2f * px * soften) : u * hw;
                int v = Mb.VertexReserved(pts[i] + nrm[i] * off, color);
                if (first < 0) first = v;
            }
        }
        Mb.StitchGrid(first, heat.Length, Cols);
        Mb.Flush(ctx.Gpu);

        // The pen: where it is still being laid, the metal is white-hot.
        if (reveal < 0.999f && s.TipFlare > 0.001f)
            DrawTip(pts[heat.Length - 1], width, Saturate(s.TipFlare) * alpha * near, in ctx, overridden);
    }

    void DrawTip(Vector2 tip, float width, float k, in MaterialContext ctx, bool overridden)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { width * 0.9f, width * 2.8f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(_palette.Sample(0.70f), 0.40f * k),
            WithAlpha(_palette.Sample(0.30f), 0f),
        };
        var mb = MeshBuilder.Scratch;
        mb.Radial(tip, WithAlpha(_palette.Sample(1f), 0.95f * k), 12, rr, cc, 0f, 1f, 0, 0f);
        mb.Disc(tip, Max(1.4f, width * 0.36f), Tint(_palette.Sample(1f), 0.95f * k, overridden));
        mb.Flush(ctx.Gpu);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Sparks lifting off the hot metal.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Cinder,
            DensityPer100px: 0.75f,
            SpeedMin: 18f, SpeedMax: 80f,
            LifespanMin: 0.9f, LifespanMax: 2.0f,
            SizeMin: 1.6f, SizeMax: 3.4f,
            SpreadRadians: 1.2f,
            BiasVelocity: new Vector2(0f, -34f),
            PrimaryDirection: new Vector2(0f, -1f)),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// Struck, it throws a shower of sparks.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Cinder, CountMin: 10, CountMax: 20,
            SpeedMin: 140f, SpeedMax: 520f, LifespanMin: 0.7f, LifespanMax: 1.6f,
            SizeMin: 1.8f, SizeMax: 4.0f, ConeRadians: 1.1f, Gravity: new Vector2(0f, 320f)),
    };
}

/// Hellfire and blood: dried-blood black through crimson and arterial red to ember orange and a pale gold core.
internal static class DoomColor
{
    /// Dim to hot: 0 dried-blood black, 0.25 crimson, 0.5 blood red, 0.72 red-orange, 0.88 orange, 1 pale gold.
    public static readonly Palette Glow = new(
        (0.00f, 0.170f, 0.008f, 0.010f),
        (0.25f, 0.520f, 0.024f, 0.020f),
        (0.50f, 0.920f, 0.095f, 0.026f),
        (0.72f, 1.000f, 0.300f, 0.046f),
        (0.88f, 1.000f, 0.560f, 0.130f),
        (1.00f, 1.000f, 0.900f, 0.600f));

    /// A flame's temperature ramp: smouldering maroon at the cool edge to pale gold-white at the heart.
    public static readonly Palette Flame = new(
        (0.00f, 0.140f, 0.006f, 0.008f),
        (0.16f, 0.440f, 0.020f, 0.014f),
        (0.38f, 0.860f, 0.100f, 0.020f),
        (0.60f, 1.000f, 0.300f, 0.040f),
        (0.80f, 1.000f, 0.560f, 0.120f),
        (1.00f, 1.000f, 0.880f, 0.520f));

    /// Edge tint for the screen's vignette: near-black blood.
    public static readonly uint Vignette = Pack(0.022f, 0.003f, 0.004f);

    /// The flash an infernal cast lands with (orange-red, so it stays chromatic under a colour override).
    public static readonly uint Flash = Pack(1.00f, 0.36f, 0.12f);
}

internal sealed class DoomMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // Smoke over a hellfire: ember-lit oxblood while it is young, soot once it has risen out of the light
        new ParticlePuff("particle.brimstone", new[] { "brimstone", "sulphur", "sulfur", "hellsmoke" },
            new ParticlePuff.Look(
                Warm: Pack(0.46f, 0.075f, 0.030f), Cool: Pack(0.030f, 0.020f, 0.024f), CoolSpan: 0.55f,
                GrowFrom: 0.60f, GrowBy: 1.05f, FadeIn: 0.22f, FadeOutAt: 0.58f,
                Alpha: 0.46f, Squash: 0.84f, Irregular: 0.55f, MinSize: 2f,
                Highlight: Pack(0.95f, 0.28f, 0.05f), Thin: 0.28f, LitFromBelow: true),
            new StrokeEmission(Role: PrimitiveRole.Smoke,
                DensityPer100px: 0.45f,
                SpeedMin: 8f, SpeedMax: 22f,
                LifespanMin: 2.4f, LifespanMax: 4.2f,
                SizeMin: 14f, SizeMax: 28f,
                SpreadRadians: 1.3f,
                BiasVelocity: new Vector2(0f, -12f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new RegionFirelight("region.hellglow", DoomColor.Flame),
        new StrokeSigil("stroke.brand", DoomColor.Glow, "particle.hellmote", "brand", "brands", "branded", "scorched"),
        new StrokeGlow("stroke.hellglow", DoomColor.Glow, "hellglow", "hellglare", "brimglow"),
        new ParticleEmber("particle.hellfire", DoomColor.Flame, "hellfire", "hellflame", "hellflames", "inferno", "infernal"),
        new ParticleRune("particle.hellrune", DoomColor.Glow, RuneGlyphs.FirstInfernal, RuneGlyphs.InfernalCount, "occult", "hex", "hexes", "hexglyph"),
        new ParticleMote("particle.hellmote", DoomColor.Glow, false, "emberlight", "fireflies", "firefly"),
    };
}
