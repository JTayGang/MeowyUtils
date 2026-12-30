namespace RealDebuffs.Effects.Framework.Materials;

/// A shadow's arm along a path, with a hand at its end: TipFlare how open the hand is, the sign of Twist which side its thumb is on, WidthHint how thick the arm is where it begins.
/// Everything about it is Shade.hlsl's; without the Fx layer there is none.
public sealed class StrokeShadowHand : IStrokeMaterial
{
    /// An arm's thickness at its root, in hand lengths.
    public const float WidthOf = 0.28f;
    public string Name => "stroke.shadowhand";
    public string[] NaturalLanguageWords { get; } = ["shadow hand", "shadowhand", "shadowhands", "hand", "hands", "arms", "claws"];

    static readonly ImpactEmission[] Thrown = [];
    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Thrown;
    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide) => Max(1f, ShadowHand.Arm(Saturate(arc / Max(s.Path.Length, 1f))) * s.WidthHint / WidthOf);

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { } fx || !s.Visible(in ctx, out float alpha, out float reveal)) return;
        const int rows = 28; float length = s.Path.Length * reveal, size = s.WidthHint / WidthOf;
        if (length < 8f || size < 4f) return;
        Span<Vector4> arm = stackalloc Vector4[rows], fingers = stackalloc Vector4[ShadowHand.Points]; Span<Vector3> hand = stackalloc Vector3[ShadowHand.Points];
        for (int i = 0; i < rows; i++) { float u = i / (rows - 1f); s.Path.SampleAtArc(length * u, out Vector2 p, out _); arm[i] = new(p, ShadowHand.Arm(u) * size, 0f); }
        Vector2 end = new(arm[rows - 1].X, arm[rows - 1].Y), before = new(arm[rows - 4].X, arm[rows - 4].Y), way = end - before; way = way.LengthSquared() > 1e-4f ? Vector2.Normalize(way) : -Vector2.UnitY;
        Vector3 along = new(way, 0f), thumb = new Vector3(-way.Y, way.X, 0f) * (s.Twist < 0f ? -1f : 1f);
        ShadowHand.Open(hand, new(end, 0f), along, thumb, Vector3.Normalize(new Vector3(0f, 0f, 0.62f) - thumb * 0.78f), size,      // bent sideways as much as toward the viewer: a claw, not a mitten
                        Saturate(s.TipFlare), 0.95f * (1f - Saturate(s.TipFlare)), 0.4f + 0.6f * s.Agitation, ctx.Time, s.Seed);
        for (int i = 0; i < ShadowHand.Points; i++) fingers[i] = new(hand[i].X, hand[i].Y, ShadowHand.Radius(i % ShadowHand.Joints, i / ShadowHand.Joints) * size, 0f);
        bool tinted = s.ColorOverride.HasValue; uint tint = s.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        float blink = ctx.Time * 0.23f + Hash01(s.Seed + 3); blink -= Floor(blink);
        Vector2 knuckle = new(hand[11].X, hand[11].Y), palm = Vector2.Lerp(end, knuckle, 0.62f);
        float open = Hash01(s.Seed + 4) < 0.5f ? Saturate(s.TipFlare * 2f - 0.5f) * Saturate(blink / 0.02f) * Saturate((0.75f - blink) / 0.02f) : 0f;
        fx.ShadeHand(arm, fingers, size, 0f, alpha, tint, tinted, s.Seed, new(palm, 0.088f * size, open), new(0.3f * Sin(ctx.Time * 0.7f + s.Seed), 0f, Atan2(thumb.Y, thumb.X), (s.Seed & 0xFFFF) % 5));
    }
}

/// A drawn eye, cut from the same paper as the hands. Takes what ParticleEye takes (Held); only the style of its pupil differs: the five drawn ones in turn.
public sealed class ParticleInkEye : IParticleMaterial
{
    public string Name => "particle.inkeye";
    public string[] NaturalLanguageWords { get; } = ["ink eye", "inkeye", "ink eyes", "drawn eyes", "graffiti"];

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float alpha = Saturate(p.Brightness * ctx.Alpha);
        if (ctx.Gpu?.Fx is not { } fx || alpha <= 0.004f || p.Size < 2f) return;
        ParticleEye.Read(in p, out float open, out var style, out bool mirror, out float forward);
        // at whoever it haunts: they are in the middle of the picture; with a glance aside now and then
        Vector2 to = new Vector2(ctx.ScreenW * 0.5f, ctx.ScreenH * 0.52f) - p.DrawPos; float l = to.Length(); to = l > 1f ? to / l * Saturate(l / (p.Size * 2.5f)) : default;
        int glance = (int)(ctx.Time * 0.9f + Hash01(p.Seed) * 10f); if (Hash01(p.Seed * 3 + glance * 17) < 0.14f) to = new(Hash01(p.Seed + glance) * 2f - 1f, 0.2f);
        float c = Cos(p.Rotation), s = Sin(p.Rotation); Vector2 gaze = new Vector2(to.X * c + to.Y * s, -to.X * s + to.Y * c) * (1f - forward);
        bool tinted = p.ColorOverride.HasValue; uint tint = p.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        fx.ShadeEye(p.DrawPos, p.Size, p.Rotation, alpha, open, gaze, (int)style % 5, p.ViewDepth, 0.5f + 0.5f * Sin(ctx.Time * 2.2f + p.Seed % 9), mirror, tint, tinted, p.Seed);
    }

    static readonly StrokeEmission[] Shed =
    [
        new(Role: PrimitiveRole.Eye, DensityPer100px: 0.16f, SpeedMin: 3f, SpeedMax: 10f, LifespanMin: 2.2f, LifespanMax: 4.0f, SizeMin: 9f, SizeMax: 17f, SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, -5f), PrimaryDirection: new Vector2(0f, -1f)),
    ];
    public ReadOnlySpan<StrokeEmission> Emissions => Shed;
}

/// A scrap of black paper with a bright edge, turning over as it drifts.
public sealed class ParticleScrap : IParticleMaterial
{
    public string Name => "particle.scrap";
    public string[] NaturalLanguageWords { get; } = ["paper", "paper scrap", "paper scraps", "confetti"];

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float alpha = Saturate(p.Brightness * ctx.Alpha * Smooth(Saturate(p.AgeRatio / 0.1f)) * (1f - Smooth(Saturate((p.AgeRatio - 0.75f) / 0.25f))));
        if (ctx.Gpu?.Fx is not { } fx || alpha <= 0.004f || p.Size < 0.8f) return;
        bool tinted = p.ColorOverride.HasValue; uint tint = p.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        fx.ShadeScrap(p.DrawPos, p.Size, p.Rotation, Cos(ctx.Time * HashRange(p.Seed + 11, 0.9f, 2.6f) + p.Seed % 13), alpha, p.ViewDepth, tint, tinted, p.Seed);
    }

    static readonly StrokeEmission[] Shed =
    [
        new(Role: PrimitiveRole.Mote, DensityPer100px: 0.5f, SpeedMin: 6f, SpeedMax: 22f, LifespanMin: 1.4f, LifespanMax: 3f, SizeMin: 3f, SizeMax: 8f, SpreadRadians: 2.2f,
            BiasVelocity: new Vector2(0f, -10f), PrimaryDirection: new Vector2(0f, -1f)),
    ];
    public ReadOnlySpan<StrokeEmission> Emissions => Shed;
}

/// How far the torn paper has closed in, and the pulse in it.
internal sealed class TornDark : IRegionState { public float Close, Beat; public int Seed; }

/// Torn paper round the edges of the screen; without its state, a plain wash of its tint.
internal sealed class RegionPapercut : RegionMaterial<TornDark>
{
    public override string Name => "region.papercut";
    protected override void Draw(TornDark d, in RegionPrimitive r, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { } fx) return;
        bool tinted = r.ColorOverride.HasValue; uint tint = r.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        fx.ShadeBorder(r.Alpha * ctx.Alpha, d.Close, d.Beat, tint, tinted, d.Seed);
    }
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { } fx) return;
        bool tinted = r.ColorOverride.HasValue; uint tint = r.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        fx.ShadeBorder(r.Alpha * ctx.Alpha, 0.8f, 0f, tint, tinted, 1);
    }
}
