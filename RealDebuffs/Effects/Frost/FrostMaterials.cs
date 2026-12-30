namespace RealDebuffs.Effects;

/// The frost: a GPU-baked milky coating revealed by the edge-growth field.
internal sealed class RegionFrost : RegionMaterial<FrostField>
{
    public override string Name => "region.frost-cover";

    protected override void Draw(FrostField f, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha * f.Alpha;
        if (a <= 0.002f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;
        bool over = fx.Over;
        fx.Over |= f.OverWorld;
        if (f.Film(fx) is { } film)
            fx.FrostFilm(film, f.Progress * 0.97f, a, f.Age, WithAlpha(IceColor.Cold, 1f));
        fx.Over = over;
    }


}

/// Snow speck: dot with pale halo, a glint cross on ~1/4, and a comet streak when wind-blown.
public sealed class ParticleSnow : IParticleMaterial, ICoatMatter
{
    GranularMatter? _matter;
    public string Name => "particle.snow";
    public string[] NaturalLanguageWords { get; } = { "snow", "frost", "hoarfrost", "rime", "ice", "icy", "frozen", "frosty", "snowy", "wintry", "icicle", "icicles" };

    const float StreakFromSpeed = 100f;  // px/s at 1080p; chain-shed snow tops out near 57, so it never streaks
    const float StreakSeconds = 0.07f;  // seconds of travel drawn behind a speck
    const float StreakMinSizes = 0.6f;  // streak must be this many specks long before the comet replaces the dot

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.3f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.15f, riseFrom: 0.30f, fallStart: 0.80f, floor: 0.10f);
        if (size <= 0.3f) return;

        Vector2 pos = p.DrawPos;

        float speed = p.Velocity.Length();
        if (ctx.Gpu?.Fx is not { } fx) return;

        // Blowing snow as a camera sees it: near flakes are soft crystals, far ones points, fast ones smears.
        float run = Min(Max(0f, speed - StreakFromSpeed * ctx.ScreenScale) * StreakSeconds, size * 14f);
            if (run > size * StreakMinSizes)
            {
                Vector2 way = p.Velocity / speed;
                float half = run * 0.5f + size;
                fx.Sprite(FxSprite.Streak, pos - way * (run * 0.5f), new(half + size, size * 2.4f), WithAlpha(IceColor.Core, alpha * 0.55f), p.Seed, rotation: Atan2(way.Y, way.X));
            }
            else if (size > 2.4f * ctx.ScreenScale)
                fx.Sprite(FxSprite.Flake, pos, new(size * 2.6f, size * 2.6f), WithAlpha(IceColor.Core, alpha * 0.8f), p.Seed,
                          rotation: ctx.Time * HashRange(p.Seed, -1.6f, 1.6f) + p.Seed,
                          p0: 0.45f + 0.55f * Abs(Sin(ctx.Time * HashRange(p.Seed + 1, 0.6f, 2.2f) + p.Seed)), p2: size > 4f * ctx.ScreenScale ? 0.09f : 0f);
            else fx.Sprite(FxSprite.Orb, pos, new(size * 2.4f, size * 2.4f), WithAlpha(IceColor.Core, alpha * 0.8f), p.Seed, p0: 0.34f);
            return;
    }

    // A teardrop (bright head, tail fading to nothing) as one fan.
    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    public CoatMatter Matter => _matter ??= new GranularMatter(Name);

    static readonly StrokeEmission[] Shed =
    {
        StrokeEmission.Coated(PrimitiveRole.Snow),

        new(Role: PrimitiveRole.Snow,
            DensityPer100px: 4f,
            SpeedMin: 18f, SpeedMax: 45f,
            LifespanMin: 0.8f, LifespanMax: 1.4f,
            SizeMin: 1f, SizeMax: 2.4f,
            SpreadRadians: 0.7f,
            BiasVelocity: new Vector2(0f, 12f),
            PrimaryDirection: new Vector2(0f, 1f),
            RenderMaterial: "particle.snow"),

        new(Role: PrimitiveRole.Snowflake,
            DensityPer100px: 0.6f,
            SpeedMin: 10f, SpeedMax: 25f,
            LifespanMin: 1.6f, LifespanMax: 2.8f,
            SizeMin: 5f, SizeMax: 9f,
            SpreadRadians: 0.9f,
            BiasVelocity: new Vector2(0f, 6f),
            PrimaryDirection: new Vector2(0f, 1f),
            RenderMaterial: "particle.snowflake"),
    };
}

/// Six-armed crystal: three branch pairs and a forked tip per arm over a faint hexagon; turns slowly with age.
public sealed class ParticleSnowflake : IParticleMaterial
{
    public string Name => "particle.snowflake";
    public string[] NaturalLanguageWords { get; } = { "snowflake", "snowflakes" };

    // Saturation just above 0.05, so a colour override tints it pale instead of treating it as grey.
    static readonly uint Frosted = Pack(0.94f, 0.98f, 1.00f);

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.5f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.20f, riseFrom: 0.40f, fallStart: 0.75f, floor: 0.10f);
        if (size <= 0.5f) return;

        float rot = (p.Seed & 0xFF) * 0.0246f + p.AgeRatio * 2.2f;
        Vector2 pos = p.DrawPos;
        if (ctx.Gpu?.Fx is not { } fx) return;

            // a stellar frost flower lying on the glass
            fx.Sprite(FxSprite.Flake, pos, new(size * 1.35f, size * 1.35f), WithAlpha(Frosted, alpha * 0.36f), p.Seed, rotation: rot, p0: 0.9f, p2: 0.07f);
            return;
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Snowflake,
            DensityPer100px: 1.2f,
            SpeedMin: 12f, SpeedMax: 30f,
            LifespanMin: 1.4f, LifespanMax: 2.6f,
            SizeMin: 4f, SizeMax: 8f,
            SpreadRadians: 0.9f,
            BiasVelocity: new Vector2(0f, 8f),
            PrimaryDirection: new Vector2(0f, 1f)),
    };
}

/// Four-point sparkle. Brightness is the twinkle and scales size. Size is the long ray; Seed rotates it.
public sealed class ParticleGlint : IParticleMaterial
{
    readonly string _name;
    readonly uint _white, _cold;

    public ParticleGlint() : this("particle.glint", IceColor.White, IceColor.Cold, "glint", "glints", "sparkle", "sparkles", "glitter") { }

    /// The same star in another light: a bright heart and the tint of its rays.
    internal ParticleGlint(string name, uint white, uint cold, params string[] words)
    {
        _name = name; _white = white; _cold = cold;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.01f || p.Size <= 1f) return;

        float inten = Min(1f, k);
        float R = p.Size * (0.30f + 0.70f * Sqrt(inten));
        float rot = Hash01(p.Seed + 1) * PI * 0.5f;
        if (ctx.Gpu?.Fx is not { } fx) return;

            fx.Sprite(FxSprite.Star, p.DrawPos, new(R * 1.5f, R * 1.5f), WithAlpha(_white, inten), p.Seed, rotation: rot, p0: Hash01(p.Seed + 2) > 0.6f ? 6f : 4f);
            return;
    }
}
