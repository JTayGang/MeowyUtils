namespace RealDebuffs.Effects;

/// Bleeding's palette: a near-black opening, torn flesh lips, and wet blood with a pale sheen.
internal static class BleedingColor
{
    // The wound's other colours (opening, walls, lips, blood, sheen) live with its shading, in Gpu3D.hlsl.
    public static readonly Vector3 Bruise = new(0.30f, 0.020f, 0.040f);
}

/// A flat cut: pointed slit, torn lips, dark opening with blood pooled on its lower wall and a spreading bruise.
public sealed class StrokeGash : IStrokeMaterial
{
    public string Name => "stroke.gash";
    public string[] NaturalLanguageWords { get; } = { "gash", "gashes", "wound", "wounds", "laceration", "lacerations", "slash", "slashes" };

    // The opening is HalfOpen of the stroke's width either side; a lip is LipFrac of that again (plus a pixel).
    const float HalfOpen = 0.30f, LipFrac = 0.55f;

    static readonly LightStrand Strand = new();

    /// Lens-shaped across the cut's length: sharp at both ends, fullest a little before the middle.
    static float Profile(float t)
    {
        t = Saturate(t);
        return Pow(Max(0f, Sin(PI * Pow(t, 0.76f))), 1.1f);
    }

    /// How open the cut is at an arc, 0 to 1: its lens shape, narrowed to a point at the pen's tip while it is drawn.
    static float Open(float arc, float total, float reveal, float px)
    {
        float tipLen = Max(22f * px, 0.12f * total);
        float edgeAt = reveal >= 0.999f ? total + tipLen : total * reveal;
        return Profile(arc / total) * Smooth((edgeAt - arc) / tipLen);
    }

    /// A torn edge: the half-width wobbles from place to place, differently on each side.
    static float Torn(float arc, float phase) =>
        Max(0.5f, 1f + 0.16f * (0.6f * Sin(arc * 0.09f + phase) + 0.4f * Sin(arc * 0.23f + phase * 1.7f)));

    // Drips only hang where the opening has a lip to hang from: not on the tapered ends, nor at the pen's tip.
    const float DripFloor = 0.42f;

    public bool CanDripAt(in StrokePrimitive s, float arc, float shortSide) =>
        Open(arc, Max(1f, s.Path.Length), s.Reveal, shortSide / 1080f) >= DripFloor;

    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
    {
        float open = Max(2f * shortSide / 1080f, s.WidthHint) * HalfOpen;
        return Max(1f, open * (1f + LipFrac) * Profile(arc / Max(1f, s.Path.Length)));
    }

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        var path = s.Path;
        float alpha = s.Brightness * ctx.Alpha;
        if (gpu is not { Ready: true } || path.Count < 2 || alpha <= 0.004f || s.Reveal <= 0.001f) return;
        float total = path.Length;
        if (total < 3f) return;

        float px = ctx.ScreenScale;
        float visible = total * Saturate(s.Reveal);
        float open = Max(2f * px, s.WidthHint) * HalfOpen;
        float agit = Saturate(s.Agitation);
        Vector2 light = -StudioLighting.ShadowDirection;
        float phA = Hash01(s.Seed + 3) * Tau, phB = Hash01(s.Seed + 5) * Tau, phF = Hash01(s.Seed + 7) * Tau;

        var st = Strand;
        st.Resample(path, visible, Math.Clamp(9f * px, 6f, 14f));
        int n = st.Count;
        if (n < 2) return;
        if (gpu.Fx is { } fx)
        {
            // the cut as flesh: swollen skin, raised torn lips, a wet cavity. It lies beneath the drops it sheds.
            Span<float> half = stackalloc float[n];
            Span<uint> blood = stackalloc uint[n];
            float widest = 0f;
            for (int i = 0; i < n; i++)
            {
                float prof = Open(st.Arc[i], total, s.Reveal, px);
                half[i] = open * prof * Torn(st.Arc[i], phA) * 1.25f;
                widest = Max(widest, half[i]);
                blood[i] = DrawHelpers.Tint(Pack(0.66f, 0.015f, 0.035f), Saturate(prof * 3f), ColorOverrideActive);
            }
            fx.Strand(FxStrip.Wound, st.Pts.AsSpan(0, n), half, blood, widest * 2.2f + 5f * px, alpha, s.Seed, minStepPx: 6f * px, over: false);
            return;
        }
        int group = gpu.SharedGroup(ColorOverrideParams);

        // The bruise first, under everything: a soft tent across the cut's reach.
        if (gpu.BeginRibbon(new GpuBatch.RibbonSpec { Style = GpuBatch.RibbonTrail, Z = gpu.NextZ, Group = group, NoBoost = true, Alpha = alpha * 0.32f, A = new(BleedingColor.Bruise, 0f) }))
        {
            for (int i = 0; i < n; i++)
            {
                Vector2 nm = st.Nrm[i];
                float prof = Open(st.Arc[i], total, s.Reveal, px), reach = prof * (open * (1f + LipFrac) * 2.4f + 4f * px) * nm.Length();
                gpu.AddRibbonRow(new GpuBatch.RibbonRow { P = st.Pts[i], D = nm.LengthSquared() > 1e-8f ? Vector2.Normalize(nm) : Vector2.UnitY, Wl = reach, Wr = reach, Alpha = 1f });
            }
            gpu.EndRibbon();
        }

        // The cut: its opening, lips and feather are one ribbon the GPU shades across (WoundInside, WoundLip in Gpu3D.hlsl).
        if (!gpu.BeginRibbon(new GpuBatch.RibbonSpec { Style = GpuBatch.RibbonGash, Z = gpu.NextZ, Group = group, NoBoost = true, Alpha = alpha, A = new(StudioLighting.ShadowStrength, 1.6f * px, 0f, 0f) })) return;
        for (int i = 0; i < n; i++)
        {
            Vector2 nm = st.Nrm[i];
            float nl = nm.Length();
            Vector2 unit = nl > 1e-4f ? nm / nl : new Vector2(0f, 1f);
            float a = st.Arc[i], prof = Open(a, total, s.Reveal, px), h = open * prof;
            gpu.AddRibbonRow(new GpuBatch.RibbonRow
            {
                P = st.Pts[i], D = unit, Wl = h * Torn(a, phA), Wr = h * Torn(a, phB),
                Skirt = prof > 0.02f ? 0.7f * px : 0f,                                  // a lip is a share of the opening plus this
                Alpha = Smooth(prof * 4f),
                Slope = unit.Y >= 0f ? 1f : -1f,                                        // which side of the cut is downhill
                Gate = Vector2.Dot(unit, light) >= 0f ? 1f : -1f,                       // which side faces the light
                Born = 0.55f + 0.45f * Sin(a * 0.021f - ctx.Time * 1.4f + phF),         // the sheen's travel along the blood
                Gain = 0.52f + 0.10f * Sin(a * 0.013f + phF) + 0.20f * agit,            // how much of the opening has blood pooled in it
                Dark = agit,
            });
        }
        gpu.EndRibbon();
        gpu.PlaceOnce();
    }

    // what it sheds, and what happens when it is hit

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Blood running over the lower lip and letting go; only where the opening can hold it (CanDripAt), and a cut has no skin to gloss.
    static readonly StrokeEmission[] Shed =
    {
        StrokeEmission.Coated(PrimitiveRole.Goop, supply: 1.0f, clump: 0.5f, skin: 0f),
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
