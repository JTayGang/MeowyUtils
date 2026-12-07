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

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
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
        gpu.PlaceOnce(dl);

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
            DrawTip(dl, pts[n - 1], width, Saturate(s.TipFlare) * alpha, in ctx);
    }

    /// Round end: the half-width falls away like a circle's over the last capLen px.
    static float Cap(float distanceToEnd, float capLen)
    {
        if (distanceToEnd >= capLen) return 1f;
        float k = 1f - Max(0f, distanceToEnd) / capLen;
        return Sqrt(Max(0f, 1f - k * k));
    }

    /// A bright pip in a pool of ember light: the hot point of the pen that lays the paint down.
    static void DrawTip(ImDrawListPtr dl, Vector2 tip, float width, float k, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);
        Span<float> rr = stackalloc float[2] { width * 0.55f, width * 1.9f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(HellColor.Glow.Sample(0.62f), 0.38f * k),
            WithAlpha(HellColor.Glow.Sample(0.30f), 0f),
        };
        MeshDraw.Radial(dl, tip, uv, WithAlpha(HellColor.Glow.Sample(1f), 0.95f * k), 12, rr, cc, 0f, 1f, 0, 0f);
        dl.AddCircleFilled(tip, Max(1.2f, width * 0.30f), WithAlpha(HellColor.Glow.Sample(0.55f), 0.95f * k));
        dl.AddCircleFilled(tip, Max(0.8f, width * 0.12f), WithAlpha(HellColor.Glow.Sample(1f), 0.95f * k));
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

/// A candle: a wax pillar lit by the key light and its own flame, with molten wax glowing on top.
public sealed class ParticleCandle : IParticleMaterial
{
    public string Name => "particle.candle";
    public string[] NaturalLanguageWords { get; } = { "candle", "candles", "taper", "tapers", "wax" };

    const int FlameCols = 4, FlameRows = 8;

    const float Lean = 0.347f;  // radians the pillar leans toward the viewer, so the melt on top shows as the 0.34-aspect ellipse it is seen as

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        float k = p.Brightness * ctx.Alpha;
        float R = p.Size;
        if (gpu is not { Ready: true } || k <= 0.004f || R <= 1.5f) return;

        float px = ctx.ScreenScale;
        float time = ctx.Time;
        bool overridden = ColorOverrideActive;
        Vector2 uv = MeshDraw.WhiteUv(time);

        int seed = p.Seed;
        float H = R * (5.4f + 3.4f * Hash01(seed + 1));

        float lit = Saturate(p.AgeRatio);
        float vigor = p.Variant == 0 ? 1f : Saturate((p.Variant & 0xFF) / 255f);
        float burn = Smooth(lit) * vigor;  // how much flame there is

        float ph = Hash01(seed + 2) * 40f;
        float flick = 0.5f + 0.5f * Noise.Value(time * 7.3f + ph, 1.3f);  // 0..1, quick
        float slow = Noise.Value(time * 1.9f + ph, 4.1f);
        float glow = burn * (0.80f + 0.20f * flick);

        Vector2 up = new(Sin(p.Rotation), -Cos(p.Rotation));
        Vector2 right = new(-up.Y, up.X);  // screen-right when upright
        Vector2 b = p.DrawPos;
        Vector2 top = b + up * H;

        // The pillar and its melt are the GPU's; everything drawn below lands over it, as the pool of light, wax runs, wick and flame should.
        int group = gpu.SharedGroup(ColorOverrideParams);
        gpu.AddCandle(new(b, gpu.TubeCount * GpuBatch.LayerPx), R, new(up.X * Cos(Lean), up.Y * Cos(Lean), Sin(Lean)), new(right, 0f), H / Cos(Lean) / R, H / R, glow, k, seed, group);
        gpu.PlaceOnce(dl);

        // The pool of light round a burning candle, over whatever is behind it.
        if (glow > 0.01f)
        {
            Vector2 fc = top + up * (R * 2.0f);
            Span<float> rr = stackalloc float[3] { R * 2.2f, R * 6.0f, R * 14f };
            Span<uint> rc = stackalloc uint[3]
            {
                WithAlpha(HellColor.Glow.Sample(0.80f), 0.30f * glow * k),
                WithAlpha(HellColor.Glow.Sample(0.62f), 0.11f * glow * k),
                WithAlpha(HellColor.Glow.Sample(0.45f), 0f),
            };
            MeshDraw.Radial(dl, fc, uv, WithAlpha(HellColor.Glow.Sample(0.92f), 0.55f * glow * k), 16, rr, rc, 0f, 1f, 0, 0f);
        }

        // Wax run down the side: a thin pale rope ending in a bead, set hard.
        for (int d = 0; d < 2; d++)
        {
            float side = Sign(seed + 30 + d * 5);
            float u0 = side * HashRange(seed + 31 + d * 5, 0.45f, 0.82f);
            float len = H * HashRange(seed + 32 + d * 5, 0.16f, 0.52f) * (d == 0 ? 1f : 0.65f);
            Vector2 s0 = top + right * (u0 * R) + up * (-R * 0.04f);
            Vector2 s1 = s0 - up * len;
            Vector3 wc = new Vector3(0.95f, 0.88f, 0.74f) * (1.04f - 0.10f * Abs(u0));
            wc += new Vector3(1.00f, 0.50f, 0.15f) * (glow * 0.28f);
            uint wcol = Tint(Pack(wc), 0.95f * k, overridden);
            dl.AddLine(s0, s1, wcol, Max(1.2f * px, R * 0.20f));
            dl.AddCircleFilled(s1, Max(1.0f * px, R * 0.17f), wcol);
        }

        // The wick: dark, and curled a little toward the draught.
        Vector2 wickTop = top + up * (R * 0.34f) + right * (R * 0.05f * slow);
        dl.AddLine(top, wickTop, Tint(Pack(0.06f, 0.05f, 0.045f), 0.95f * k, overridden), Max(1.1f * px, R * 0.13f));
        if (burn <= 0.01f)
        {
            // Unlit but not cold: a bead of red where it has just gone out, or is about to catch.
            if (lit > 0.0f)
                dl.AddCircleFilled(wickTop, Max(1.0f * px, R * 0.12f), WithAlpha(HellColor.Glow.Sample(0.70f), 0.9f * k));
            return;
        }

        DrawFlame(dl, uv, wickTop, up, right, R, burn, lit, flick, slow, p.Sway, k);
    }

    /// The flame: a teardrop cooling from a pale core to an orange skirt, with a blue cone at its foot.
    static void DrawFlame(ImDrawListPtr dl, Vector2 uv, Vector2 foot, Vector2 up, Vector2 right, float R,
                                  float burn, float lit, float flick, float slow, float sway, float k)
    {
        // Catching: it flares past its steady size and settles.
        float pop = 1f + 1.1f * lit * (1f - lit) * (1f - lit) * 2.6f;
        float size = burn * pop;
        float Hf = R * (4.6f + 0.8f * flick) * size;
        float Wf = R * 1.05f * (0.92f + 0.10f * flick) * Sqrt(size);
        float push = (sway + slow * R * 0.30f) * burn;  // how far the tip is blown sideways

        int i = 0;
        for (int row = 0; row <= FlameRows; row++)
        {
            float v = row / (float)FlameRows;
            Vector2 centre = foot + up * (Hf * v) + right * (push * v * v);
            // A teardrop: full a quarter of the way up, closing to a point. The tip flickers in width.
            float prof = Pow(Sin(PI * Pow(v, 0.58f)), 0.85f);
            float half = Wf * prof * (v > 0.6f ? 0.94f + 0.12f * Sin(v * 11f + flick * 6f) : 1f);

            for (int c = 0; c <= FlameCols; c++)
            {
                float u = (c / (float)FlameCols) * 2f - 1f;
                float rho = Abs(u);

                // Hot in the middle and low down; cool at the skirt and the tip.
                float temp = Pow(1f - rho, 1.15f) * (1f - 0.50f * v) * (0.80f + 0.20f * flick);
                uint col = HellColor.Flame.Sample(0.30f + 0.95f * temp);
                float a = k * (1f - Pow(rho, 2.2f)) * (1f - 0.35f * v * v * v) * Smooth(0f, 0.12f, v + 0.02f) * (v >= 1f ? 0f : 1f);

                // The blue cone at the foot, where it is burning cleanest.
                if (v < 0.30f && rho < 0.85f)
                {
                    float bl = (1f - v / 0.30f) * (1f - rho / 0.85f);
                    col = LerpColor(col, Pack(0.30f, 0.42f, 1.00f), bl * 0.75f);
                }

                MeshDraw.P[i] = centre + right * (u * half);
                MeshDraw.C[i] = WithAlpha(col, a);
                i++;
            }
        }
        MeshDraw.Grid(dl, FlameCols, FlameRows, uv);

        // The heart: a smaller, hotter teardrop of pale gold set low in the flame.
        {
            Vector2 heart = foot + up * (Hf * 0.27f);
            Span<float> hr = stackalloc float[2] { Wf * 0.34f, Wf * 0.80f };
            Span<uint> hc = stackalloc uint[2]
            {
                WithAlpha(HellColor.Flame.Sample(1f), 0.80f * k * burn),
                WithAlpha(HellColor.Flame.Sample(0.82f), 0f),
            };
            MeshDraw.Radial(dl, heart, uv, WithAlpha(HellColor.Flame.Sample(1f), 0.95f * k * burn), 10, hr, hc, 0f, 1.7f, 0, 0f);
        }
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

    /// Half-width at fraction s of the horn's length: a gentle belly near the base, then a long taper.
    static float Radius(float s, float r0) => r0 * Pow(Max(0f, 1f - s), 0.82f) * (1f + 0.07f * Sin(s * 3.1f));

    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
    {
        float total = Max(1f, s.Path.Length);
        return Max(0.6f, Radius(arc / total, 0.5f * Max(6f, s.WidthHint)));
    }

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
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
        gpu.PlaceOnce(dl);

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
            float ridgeAmp = Smooth(0.03f, 0.18f, f) * (1f - 0.55f * f);
            float emerge = Smooth(0.0f, 0.22f, f);  // the base fades into the dark it rises from; the tip stays crisp

            gpu.AddRow(pts[i], r, a, tan, 0f, 1f, phase * Tau, emerge, ridgeAmp, 0f, f, 0f, 0f, 0f);
        }
        gpu.EndTube(Max(4f * px, 0.4f * r0), Max(2.5f * px, 0.25f * r0), r0 * 1.05f);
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

    public StrokeMagma() : this("stroke.magma", HellColor.Glow, "magma", "lava", "molten") { }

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

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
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
        Mb.Flush(dl, MeshDraw.WhiteUv(time));

        // The pen: where it is still being laid, the metal is white-hot.
        if (reveal < 0.999f && s.TipFlare > 0.001f)
            DrawTip(dl, pts[heat.Length - 1], width, Saturate(s.TipFlare) * alpha * near, in ctx, overridden);
    }

    void DrawTip(ImDrawListPtr dl, Vector2 tip, float width, float k, in MaterialContext ctx, bool overridden)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { width * 0.9f, width * 2.8f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(_palette.Sample(0.70f), 0.40f * k),
            WithAlpha(_palette.Sample(0.30f), 0f),
        };
        MeshDraw.Radial(dl, tip, MeshDraw.WhiteUv(ctx.Time), WithAlpha(_palette.Sample(1f), 0.95f * k), 12, rr, cc, 0f, 1f, 0, 0f);
        dl.AddCircleFilled(tip, Max(1.4f, width * 0.36f), Tint(_palette.Sample(1f), 0.95f * k, overridden));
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
