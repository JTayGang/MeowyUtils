namespace RealDebuffs.Effects;

/// Haunting: ink through violet to a white with a little of it left.
internal static class HysteriaColor
{
    /// Light, dim to hot: 0 = ink, 0.3 = plum, 0.55 = violet, 0.78 = lilac, 1 = nearly white.
    public static readonly Palette Glow = new(
        (0.00f, 0.070f, 0.035f, 0.110f),
        (0.30f, 0.270f, 0.110f, 0.420f),
        (0.55f, 0.600f, 0.270f, 0.900f),
        (0.78f, 0.850f, 0.640f, 1.000f),
        (1.00f, 0.985f, 0.940f, 1.000f));

    /// Edge tint for the screen's vignette.
    public static readonly uint Vignette = Pack(0.018f, 0.008f, 0.028f);
}

/// What is scrawled in the air.
internal static class HysteriaScrawl
{
    public static readonly string[] Phrases =
    [
        "it sees you", "don't look", "behind you", "they are under you", "hold still", "not alone", "stay down", "who is that", "don't move", "look at me", "it was always here",
        "you let it in", "count the hands", "too many eyes", "it knows your name", "do you hear it", "don't blink", "stop looking", "it's in the floor", "there is no one else here",
    ];
}

internal sealed class HysteriaMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // The dark that comes with a haunting: ink with a cold sheen where something pale catches it
        new ParticlePuff("particle.gloom", new[] { "gloom", "gloaming", "umbra" },
            new ParticlePuff.Look(
                Warm: Pack(0.22f, 0.13f, 0.30f), Cool: Pack(0.020f, 0.010f, 0.030f), CoolSpan: 0.80f,
                GrowFrom: 0.60f, GrowBy: 0.60f, FadeIn: 0.25f, FadeOutAt: 0.55f,
                Alpha: 0.42f, Squash: 0.80f, Irregular: 0.55f, MinSize: 2f,
                Highlight: Pack(0.66f, 0.48f, 0.80f), Thin: 0.30f),
            new StrokeEmission(Role: PrimitiveRole.Miasma,
                DensityPer100px: 0.30f,
                SpeedMin: 4f, SpeedMax: 12f,
                LifespanMin: 2.6f, LifespanMax: 4.4f,
                SizeMin: 16f, SizeMax: 30f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new StrokeSigil("stroke.haunt", HysteriaColor.Glow, "particle.spirit", "ghostlight", "spectral", "specter", "wraithlight"),
        new StrokeGlow("stroke.hauntglow", HysteriaColor.Glow, "hauntglow", "ghostglow", "pallor"),
        new ParticleRune("particle.omen", HysteriaColor.Glow, 0, RuneGlyphs.FirstSilence, "omen", "omens", "hallucination", "hallucinations"),
        new ParticleMote("particle.spirit", HysteriaColor.Glow, false, "spirit", "spirits", "soul", "souls", "wraith", "wraiths"),
        new ParticleWhisper("particle.scrawl", HysteriaColor.Glow, HysteriaColor.Vignette, HysteriaScrawl.Phrases, "scrawl", "scrawls", "scribble", "scribbles"),
    };
}

/// A wispy streamer: a soft tapered trail of light fading behind its head; the path runs tail to head.
public sealed class StrokeWisp : IStrokeMaterial
{
    readonly string _name;
    readonly Palette _palette;

    public StrokeWisp() : this("stroke.wisp", HysteriaColor.Glow, "streamer", "streamers", "trail", "trails") { }

    /// The same streamer in another palette: register one per theme.
    internal StrokeWisp(string name, Palette palette, params string[] words)
    {
        _name = name;
        _palette = palette;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    static readonly LightStrand Strand = new();
    static readonly MeshBuilder Mb = new();

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        float alpha = s.Brightness * ctx.Alpha;
        if (path.Count < 2 || alpha <= 0.004f) return;

        float total = path.Length;
        if (total < 6f) return;

        float px = ctx.ScreenScale;
        float width = Max(2f * px, s.WidthHint);
        float depth = Saturate(s.Depth);
        float haze = 1f - 0.5f * depth;

        // Soft, so a coarse step will do.
        var st = Strand;
        st.Resample(path, total, Math.Clamp(width * 1.1f, 12f * px, 26f * px));
        int n = st.Count;

        var pts = st.Pts.AsSpan(0, n);
        var nrm = st.Nrm.AsSpan(0, n);
        var half = st.Half.AsSpan(0, n);
        var col = st.Col.AsSpan(0, n);

        bool overridden = ColorOverrideActive;
        float shimmer = ctx.Time * 1.7f + s.Phase;
        float slow = ctx.Time * 0.8f + s.Phase * 2.3f;

        // Smoke doesn't hold a line: the tail wanders, more when agitated; then the normals again for the new line.
        float wander = width * (0.75f + 0.9f * Saturate(s.Agitation));
        for (int i = 0; i < n; i++)
        {
            float u = st.Arc[i] / total;
            pts[i] += nrm[i] * (wander * (1f - u) * Sin(st.Arc[i] * 0.017f / px + slow));
        }
        MeshBuilder.MiterNormals(pts, nrm);

        // A second strand twines about the first, so it reads as wisps of smoke and not as a stroke.
        var twin = TwinPts.AsSpan(0, n);
        var twinN = TwinNrm.AsSpan(0, n);
        for (int i = 0; i < n; i++)
        {
            float u = st.Arc[i] / total;
            twin[i] = pts[i] + nrm[i] * (width * 0.55f * (0.25f + 0.75f * (1f - u)) * Sin(st.Arc[i] * 0.011f / px + slow * 1.3f + 2.1f));
        }
        MeshBuilder.MiterNormals(twin, twinN);

        Mb.Clear();

        // 1. Bloom, under the main strand.
        for (int i = 0; i < n; i++)
        {
            float u = st.Arc[i] / total;
            half[i] = Width(u, width) * 4.4f;
            col[i] = Tint(_palette.Sample(0.24f), alpha * 0.17f * haze * Profile(u, st.Arc[i], shimmer), overridden);
        }
        Mb.Tent(pts, nrm, half, col);

        // 2. Body: the two strands, soft-edged and translucent.
        float feather = Max(2f * px, width * 0.85f);
        for (int strand = 0; strand < 2; strand++)
        {
            for (int i = 0; i < n; i++)
            {
                float u = st.Arc[i] / total;
                half[i] = Width(u, width) * (strand == 0 ? 0.62f : 0.44f);
                col[i] = Tint(_palette.Sample(0.46f + 0.24f * u), alpha * (strand == 0 ? 0.34f : 0.22f) * haze * Profile(u, st.Arc[i], shimmer), overridden);
            }
            if (strand == 0) Mb.Ribbon(pts, nrm, half, col, feather);
            else Mb.Ribbon(twin, twinN, half, col, feather);
        }

        // 3. Core: a hot hair of light along the main strand, only where very bright (a surge or flash).
        if (alpha * haze > 0.50f)
        {
            for (int i = 0; i < n; i++)
            {
                float u = st.Arc[i] / total;
                half[i] = Max(0.45f * px, Width(u, width) * 0.07f);
                col[i] = Tint(_palette.Sample(0.92f), alpha * 0.55f * haze * Pow(Profile(u, st.Arc[i], shimmer), 1.4f), overridden);
            }
            Mb.Ribbon(pts, nrm, half, col, 0.8f * px);
        }

        Mb.Flush(ctx.Gpu);
    }

    static readonly Vector2[] TwinPts = new Vector2[LightStrand.MaxSamples];
    static readonly Vector2[] TwinNrm = new Vector2[LightStrand.MaxSamples];

    /// Width along the streamer: a hair at the tail, full toward the head, drawn in at the very end (no blunt tip).
    static float Width(float u, float width)
    {
        // Fattening from the tail to a rounded head: over the last fifth the width closes to nothing along an ellipse.
        float cap = u > HeadStart ? Sqrt(Max(0f, 1f - Pow((u - HeadStart) / (1f - HeadStart), 2f))) : 1f;
        return width * (0.08f + 0.92f * Pow(u, 0.9f)) * cap;
    }

    const float HeadStart = 0.80f;

    /// Brightness along the streamer: rising from the tail, fading out over the last fifth, with a slow shimmer.
    static float Profile(float u, float arc, float shimmer)
        => Pow(u, 1.4f) * (1f - Smooth((u - HeadStart) / (1f - HeadStart))) * (0.82f + 0.18f * Sin(arc * 0.021f + shimmer));
}
