namespace RealDebuffs.Effects.Framework.Materials;

/// Spin, flip and glint of a tumbling bit: the plate foreshortens as it flips and flashes once per turn.
internal readonly struct Tumble
{
    public readonly float Spin, Squash, Glint;

    public Tumble(int seed, float time, float spinRate, float flipLo, float flipHi, float squashMin, float glintShift, float glintPower)
    {
        Spin = Hash01(seed + 1) * Tau + time * HashRange(seed + 2, -spinRate, spinRate);
        float flip = Hash01(seed + 3) * Tau + time * HashRange(seed + 4, flipLo, flipHi);
        Squash = Lerp(squashMin, 1f, Abs(Cos(flip)));
        Glint = Pow(Max(0f, Cos(flip - glintShift)), glintPower);
    }
}

/// A tumbling chip of rust, scale or paint: a foreshortened glinting pentagon, streaked when fast.
public sealed class ParticleFlake : IParticleMaterial
{
    public string Name => "particle.flake";
    public string[] NaturalLanguageWords { get; } = { "rust", "rusty", "debris", "scrap" };

    static readonly uint Rust  = Pack(0.58f, 0.24f, 0.08f);
    static readonly uint Scale = Pack(0.16f, 0.15f, 0.16f);
    static readonly uint Metal = Pack(0.78f, 0.74f, 0.68f);

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.3f || ctx.Gpu?.Fx is not { } fx) return;

        int seed = p.Seed;
        var tumble = new Tumble(seed, ctx.Time, spinRate: 9f, flipLo: 3f, flipHi: 11f, squashMin: 0.12f, glintShift: 0.7f, glintPower: 6f);
        float pick = Hash01(seed + 5);
        uint baseCol = pick < 0.62f ? Rust : (pick < 0.88f ? Scale : Metal);
        uint lit = LerpColor(baseCol, Metal, tumble.Glint * 0.65f);
        float size = p.Size * (1f - 0.25f * p.AgeRatio) * 2.0f;
        float rx = ctx.Time * HashRange(seed + 1, 1.8f, 5.5f) * Sign(seed + 2) + Hash01(seed + 3) * Tau;
        float ry = ctx.Time * HashRange(seed + 4, 1.2f, 4.5f) * Sign(seed + 5) + Hash01(seed + 6) * Tau;
        float speed = p.Velocity.Length();
        if (speed > 160f)
        {
            float len = Min(speed * 0.028f, 26f);
            Vector2 tail = p.DrawPos - p.Velocity / speed * len;
            fx.Segment(FxStrip.Shade, tail, p.DrawPos, Max(0.5f, size * 0.35f), Max(0.5f, size * 0.55f),
                       WithAlpha(lit, k * 0.12f), WithAlpha(lit, k * 0.42f), size * 0.45f, 0.65f, seed);
        }
        fx.Shard(p.DrawPos, size, 0.34f, new(rx, ry, tumble.Spin), Saturate(k * (0.55f + 0.45f * (0.55f + 0.45f * Hash01(seed + 6)))), WithAlpha(lit, 1f), seed);
        if (tumble.Glint > 0.55f)
            fx.Sprite(FxSprite.Orb, p.DrawPos, new(size * 0.45f, size * 0.45f), WithAlpha(0xFFFFFFFFu, k * 0.60f * tumble.Glint), seed, p0: 0.05f);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Flake,
            DensityPer100px: 0.50f,
            SpeedMin: 6f, SpeedMax: 30f,
            LifespanMin: 1.0f, LifespanMax: 2.0f,
            SizeMin: 1.4f, SizeMax: 3.0f,
            SpreadRadians: 1.0f,
            BiasVelocity: new Vector2(0f, 10f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 520f)),
    };
}

/// A loose filament of hemp, wool or hair drifting down: a hair-thin three-segment curl that glints in the light.
public sealed class ParticleFibre : IParticleMaterial
{
    public string Name => "particle.fibre";
    public string[] NaturalLanguageWords { get; } = { "fibre", "fibres", "fiber", "fibers", "lint", "fluff" };

    static readonly uint Lit   = Pack(0.86f, 0.74f, 0.54f);
    static readonly uint Dull  = Pack(0.52f, 0.42f, 0.28f);
    static readonly uint Glint = Pack(1.00f, 0.94f, 0.80f);

    const int Segments = 3;

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.5f || ctx.Gpu?.Fx is not { } fx) return;

        int seed = p.Seed;
        var tumble = new Tumble(seed, ctx.Time, spinRate: 2.2f, flipLo: 1.5f, flipHi: 5f, squashMin: 0.30f, glintShift: 0.9f, glintPower: 8f);
        uint lit = Lit, dull = Dull, glint = Glint;
        if (p.Variant is >= 1 and <= 3)
        {
            // A rope's shed fibres inherit its surface material rather than using the generic beige lint palette.
            Vector3 baseColour = RealDebuffs.Effects.Framework.Materials.StrokeRope.FibreColor(p.Variant);
            baseColour = Vector3.Lerp(baseColour, new Vector3(Vector3.Dot(baseColour, new Vector3(0.30f, 0.59f, 0.11f))), 0.35f);      // thin and lit through: paler than the rope, not more orange
            lit = Pack(Vector3.Min(Vector3.One, baseColour * 1.5f + new Vector3(0.025f)));
            dull = Pack(Vector3.Min(Vector3.One, baseColour * 1.12f));
            glint = Pack(Vector3.Min(Vector3.One, baseColour * 1.75f + new Vector3(0.05f)));
        }
        uint col = LerpColor(Hash01(seed + 5) < 0.6f ? lit : dull, glint, tumble.Glint * 0.7f);
        float dye = ColorOverrideChroma;
        if (dye > 0f) col = Dyed(col, dye);

        const int points = Segments + 1;
        Span<Vector2> path = stackalloc Vector2[points];
        Span<float> half = stackalloc float[points];
        Span<uint> colors = stackalloc uint[points];
        float step = p.Size * (1f - 0.20f * p.AgeRatio) / Segments;
        float bend = HashRange(seed + 6, -1.1f, 1.1f);
        float width = Max(0.45f, ctx.ScreenScale * 0.52f);
        float heading = tumble.Spin;
        path[0] = p.DrawPos;
        for (int i = 0; i < Segments; i++)
        {
            heading += bend / Segments;
            path[i + 1] = path[i] + new Vector2(Cos(heading), Sin(heading) * tumble.Squash) * step;
        }
        half.Fill(width);
        for (int i = 0; i < points; i++) colors[i] = WithAlpha(col, k * 0.80f * (1f - 0.20f * i));
        fx.Strand(FxStrip.Glow, path, half, colors, Max(1.2f, width * 2.4f), 0.72f, seed, minStepPx: 1.5f);
    }

    static uint Dyed(uint packed, float saturation)
    {
        var c = new Vector3((packed & 255) / 255f, ((packed >> 8) & 255) / 255f, ((packed >> 16) & 255) / 255f);
        c = WithSaturation(c, saturation);
        return Pack(c);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Fibre,
            DensityPer100px: 0.55f,
            SpeedMin: 3f, SpeedMax: 16f,
            LifespanMin: 1.4f, LifespanMax: 2.8f,
            SizeMin: 7f, SizeMax: 15f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, 5f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 14f)),
    };
}

/// Base for liquid particles (water, blood, slime): a GoopDraw drop shaded by its LiquidSpec, dripping as its viscosity dictates.
public abstract class ParticleGoop : IParticleMaterial, ICoatMatter
{
    static readonly StrokeEmission[] Coat = { StrokeEmission.Coated(PrimitiveRole.Goop) };
    LiquidMatter? _matter;

    protected ParticleGoop(in LiquidSpec look)
    {
        Liquid = new(in look);
    }

    public abstract string Name { get; }
    public virtual string[] NaturalLanguageWords => [];

    public Liquid Liquid { get; }

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx) =>
        GoopDraw.Draw(in p, Liquid, in ctx);

    public ReadOnlySpan<StrokeEmission> Emissions => Coat;

    public CoatMatter Matter => _matter ??= new LiquidMatter(Name, Liquid);

    public bool DrawsWithHost => true;
}

/// Thick, translucent, sickly-green mucus: hangs in long strings, lets go, falls as a glossy teardrop.
public sealed class ParticleSlime : ParticleGoop
{
    public ParticleSlime() : base(LiquidPresets.Slime) { }

    public override string Name => "particle.slime";
    public override string[] NaturalLanguageWords { get; } =
        { "slime", "slimy", "ooze", "oozing", "goo", "goop", "mucus", "gunk" };
}

/// Blood: runnier and darker than slime, so it hangs in shorter necks.
public sealed class ParticleBlood : ParticleGoop
{
    public ParticleBlood() : base(LiquidPresets.Blood) { }

    public override string Name => "particle.blood";
    public override string[] NaturalLanguageWords { get; } =
        { "blood", "bloody", "bloodied", "gore", "gory" };
}

/// Water: clear, quick to let go, falling as a bright bead.
public sealed class ParticleWater : ParticleGoop
{
    public ParticleWater() : base(LiquidPresets.Water) { }

    public override string Name => "particle.water";
    public override string[] NaturalLanguageWords { get; } =
        { "water", "watery", "aqua", "brine", "seawater" };
}

/// One flame tongue rendered by the GPU flame sprite; the shader shapes its density and temperature.
public sealed class ParticleEmber : IParticleMaterial, ICoatMatter
{
    FlameMatter? _matter;
    readonly string _name;
    readonly Palette _ramp;

    /// The orange black-body flame (particle.ember).
    public ParticleEmber() : this("particle.ember", FireColor.Flame, "fire", "flame", "flames", "ember", "embers", "burning", "burnt", "blazing", "fiery", "aflame", "ablaze", "scorching") { }

    /// The same flame tongue on another temperature ramp: one registered per theme (see particle.hellfire).
    internal ParticleEmber(string name, Palette ramp, params string[] words)
    {
        _name = name;
        _ramp = ramp;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.5f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;
        FxTongue(fx, in p, in ctx, k);
    }

    // The same tongue as a GPU flame: its base, size and life; the shader gives it its shape and temperature.
    void FxTongue(FxBatch fx, in ParticlePrimitive p, in MaterialContext ctx, float k)
    {
        float grow = Smooth(p.AgeRatio / 0.20f), decay = Smooth((p.AgeRatio - 0.50f) / 0.50f);
        float layer = p.Variant switch { 1 => 0.55f, 2 => 1f, 3 => 0.9f, _ => 0.85f };
        float tall = p.Variant switch { 2 => 0.86f, 3 => 0.55f, _ => 1f };
        float w = p.Size * 1.25f * (0.70f + 0.30f * grow) * (1f - 0.35f * decay);
        float h = p.Size * 2f * (2.3f + 1.4f * Hash01(p.Seed + 3)) * tall * (0.30f + 0.70f * grow) * (1f - 0.45f * decay);
        if (h < 1.5f) return;
        float own = ColorOverrideActive ? 1f : _name != "particle.ember" ? 0.45f : 0f;   // a theme's flame leans to its hue
        float lean = Math.Clamp((Hash01(p.Seed + 5) - 0.5f) * 0.3f - p.Velocity.X * 0.0016f, -0.4f, 0.4f);
        Vector2 up = new(Sin(lean), -Cos(lean));
        fx.Sprite(FxSprite.Flame, p.DrawPos + up * (h * 0.46f), new(w, h * 0.55f), WithAlpha(_ramp.Sample(0.66f), Saturate(k * layer)),
                  p.Seed, rotation: lean, p0: 0.90f - 0.2f * decay, p1: own);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Coat;

    static readonly StrokeEmission[] Coat = { StrokeEmission.Coated(PrimitiveRole.Ember) };

    public CoatMatter Matter => _matter ??= new FlameMatter(_name, _ramp);
}

/// A fleck thrown off a fire: cools along the heat ramp as it ages, flickers, smears a streak from its velocity.
public sealed class ParticleCinder : IParticleMaterial
{
    public string Name => "particle.cinder";
    public string[] NaturalLanguageWords { get; } = { "cinder", "cinders", "ash", "ashes" };

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.2f) return;

        float t = ctx.Time;
        float age = p.AgeRatio;

        float flick = 0.62f + 0.38f * Noise.Perlin(p.Seed * 0.0131f, t * 10.5f);
        uint hot = FireColor.Flame.Sample(0.88f - 0.72f * Smooth(age * 1.05f));

        float r = p.Size * (1f - 0.35f * age);
        Vector2 pos = p.DrawPos;
        float a = k * flick;
        float speed = p.Velocity.Length();
        if (ctx.Gpu?.Fx is not { } fx) return;

        // An ember in the air: a hot grain that the eye smears along its path.
        if (speed > 30f)
        {
            float half = Min(speed * 0.030f, 30f * ctx.ScreenScale) + r;
            Vector2 way = p.Velocity / speed;
            fx.Sprite(FxSprite.Streak, pos - way * (half - r), new(half + r * 2f, r * 3.2f), WithAlpha(hot, a), p.Seed, rotation: Atan2(way.Y, way.X));
        }
        else fx.Sprite(FxSprite.Orb, pos, new(r * 4f, r * 4f), WithAlpha(hot, a), p.Seed, p0: 0.22f);
    }
}

/// Hot fleck: white core, gold halo, velocity trail; sharp grow-in and fast fade so it reads as impact.
public sealed class ParticleSpark : IParticleMaterial
{
    public string Name => "particle.spark";
    public string[] NaturalLanguageWords { get; } = { "spark", "sparks" };

    static readonly uint Gold  = Pack(1.00f, 0.78f, 0.32f);

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.3f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.12f, riseFrom: 0.25f, fallStart: 0.12f, floor: 0.05f);
        if (size <= 0.3f) return;

        float heat = Hash01(p.Seed);
        uint core = LerpColor(Gold, IceColor.White, heat);
        uint halo = LerpColor(Gold, IceColor.White, heat * 0.5f);

        Vector2 pos = p.DrawPos;

        // Stateless trail: where the spark was 60ms ago, from its current velocity.
        float speed = p.Velocity.Length();
        if (ctx.Gpu?.Fx is not { } fx) return;

            if (speed > 40f)
            {
                float half = Min(speed * 0.035f, 36f) + size;
                Vector2 way = p.Velocity / speed;
                fx.Sprite(FxSprite.Streak, pos - way * (half - size), new(half + size * 2f, size * 3f), WithAlpha(core, alpha), p.Seed, rotation: Atan2(way.Y, way.X));
            }
            else fx.Sprite(FxSprite.Orb, pos, new(size * 4f, size * 4f), WithAlpha(halo, alpha), p.Seed, p0: 0.24f);
            return;
}

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // Launched hard (1000-2000 px/s), pulled down; gusts ~0.45s apart share one direction (fan +-0.12 rad).
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Spark,
            DensityPer100px: 0.1f,
            SpeedMin: 1000f, SpeedMax: 2000f,
            LifespanMin: 0.30f, LifespanMax: 0.55f,
            SizeMin: 1.2f, SizeMax: 3.0f,
            SpreadRadians: 0.40f,
            BiasVelocity: Vector2.Zero,
            PrimaryDirection: new Vector2(0f, -1f),
            Gravity: new Vector2(0f, 5000f),
            ClusterWindowSeconds: 0.45f,
            ClusterConeRadians: 0.12f),
    };
}

/// A rimless soft puff: smoke, mist, dust and miasma are one mesh with different Looks; a Look with a Ramp draws as a lit, noise-shaped billow.
public sealed class ParticlePuff : IParticleMaterial
{
    /// Colour runs Warm to Cool over CoolSpan (0 = Warm); radius = Size*(GrowFrom + GrowBy*smooth(age)); with a Ramp, Variant = squash %, Rotation = stretch, FogStyle selects GPU fog profile (0 = pearl/Amnesia, 1 = rose/Charm). VolumeRamp colours a rampless puff when its effect gives it a volume.
    internal readonly record struct Look(
        uint Warm, uint Cool, float CoolSpan,
        float GrowFrom, float GrowBy,
        float FadeIn, float FadeOutAt,
        float Alpha, float Squash, float Irregular, float MinSize,
        uint Highlight = 0, float Thin = 0f, bool LitFromBelow = false, Palette? Ramp = null, bool GpuTile = false, int FogStyle = 0, Palette? VolumeRamp = null);

    public static readonly ParticlePuff Smoke = new("particle.smoke", new[] { "smoke", "smog", "soot" },
        new Look(Warm: Pack(0.36f, 0.19f, 0.11f), Cool: Pack(0.17f, 0.16f, 0.16f), CoolSpan: 0.55f,
                 GrowFrom: 0.70f, GrowBy: 1.70f, FadeIn: 0.25f, FadeOutAt: 0.35f,
                 Alpha: 0.24f, Squash: 0.88f, Irregular: 0.55f, MinSize: 1f));

    /// Cold breath as a volume, shadow to peak.
    static readonly Palette ColdMist = new((0.00f, 0.50f, 0.62f, 0.78f), (0.40f, 0.68f, 0.80f, 0.92f), (0.75f, 0.84f, 0.93f, 1.00f), (1.00f, 0.96f, 0.99f, 1.00f));

    public static readonly ParticlePuff Mist = new("particle.mist", new[] { "mist", "fog", "vapor", "vapour", "breath" },
        new Look(Warm: Pack(0.74f, 0.86f, 0.98f), Cool: 0, CoolSpan: 0f,
                 GrowFrom: 0.55f, GrowBy: 0.45f, FadeIn: 0.25f, FadeOutAt: 0.45f,
                 Alpha: 0.20f, Squash: 0.80f, Irregular: 0.50f, MinSize: 2f, VolumeRamp: ColdMist),
        new StrokeEmission(Role: PrimitiveRole.Mist,
            DensityPer100px: 0.5f,
            SpeedMin: 6f, SpeedMax: 14f,
            LifespanMin: 2.0f, LifespanMax: 4.0f,
            SizeMin: 12f, SizeMax: 24f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, -6f),
            PrimaryDirection: new Vector2(0f, -1f)));

    public static readonly ParticlePuff Dust = new("particle.dust", new[] { "dust", "dusty", "dirt", "grit" },
        new Look(Warm: Pack(0.19f, 0.19f, 0.21f), Cool: 0, CoolSpan: 0f,
                 GrowFrom: 0.55f, GrowBy: 1.10f, FadeIn: 0f, FadeOutAt: 1f,
                 Alpha: 0.46f, Squash: 0.86f, Irregular: 0.55f, MinSize: 1f,
                 Highlight: Pack(0.64f, 0.57f, 0.47f), Thin: 0.60f),
        new StrokeEmission(Role: PrimitiveRole.Dust,
            DensityPer100px: 0.55f,
            SpeedMin: 4f, SpeedMax: 18f,
            LifespanMin: 1.8f, LifespanMax: 3.4f,
            SizeMin: 5f, SizeMax: 11f,
            SpreadRadians: 1.2f,
            BiasVelocity: new Vector2(0f, 6f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 22f)));

    /// The curse's breath as a volume, shadow to peak.
    static readonly Palette HexMist = new((0.00f, 0.10f, 0.025f, 0.19f), (0.40f, 0.30f, 0.085f, 0.47f), (0.75f, 0.56f, 0.24f, 0.76f), (1.00f, 0.82f, 0.50f, 0.96f));

    public static readonly ParticlePuff Miasma = new("particle.miasma", new[] { "miasma", "murk" },
        new Look(Warm: Pack(0.42f, 0.13f, 0.56f), Cool: Pack(0.07f, 0.015f, 0.12f), CoolSpan: 0.85f,
                 GrowFrom: 0.60f, GrowBy: 0.90f, FadeIn: 0.25f, FadeOutAt: 0.55f,
                 Alpha: 0.30f, Squash: 0.82f, Irregular: 0.55f, MinSize: 2f,
                 Highlight: Pack(0.85f, 0.30f, 0.80f), Thin: 0.35f, VolumeRamp: HexMist),
        new StrokeEmission(Role: PrimitiveRole.Miasma,
            DensityPer100px: 0.4f,
            SpeedMin: 5f, SpeedMax: 14f,
            LifespanMin: 2.4f, LifespanMax: 4.2f,
            SizeMin: 14f, SizeMax: 28f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, -8f),
            PrimaryDirection: new Vector2(0f, -1f)));

    public static readonly ParticlePuff[] All = { Smoke, Mist, Dust, Miasma };

    readonly Look _look;
    readonly StrokeEmission[] _emissions;

    internal ParticlePuff(string name, string[] words, in Look look, params StrokeEmission[] emissions)
    {
        Name = name; NaturalLanguageWords = words; _look = look; _emissions = emissions;
    }

    public string Name { get; }
    public string[] NaturalLanguageWords { get; }
    public ReadOnlySpan<StrokeEmission> Emissions => _emissions;

    /// Returns the same projected fog-quad width used by Draw, allowing SceneRenderer to budget atlas refinement before painter-order submission.
    internal bool TryGetFogQuadPx(in ParticlePrimitive p, in MaterialContext ctx, out float quadPx)
    {
        quadPx = 0f;
        ref readonly Look L = ref _look;
        if (!L.GpuTile || L.Ramp is null || p.Owner is not (DebuffKind.Amnesia or DebuffKind.Charm)) return false;
        if (p.Volume != null && ctx.Gpu is { FogVolReady: true }) return false;   // a volume's billows are not sprites
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.003f || p.Size <= L.MinSize || !float.IsFinite(k) || !float.IsFinite(p.Size)) return false;
        float age = p.AgeRatio;
        float radius = p.Size * (L.GrowFrom + L.GrowBy * Smooth(age));
        float fade = (L.FadeIn > 0f ? Min(age / L.FadeIn, 1f) : 1f)
                   * (L.FadeOutAt < 1f ? 1f - Smooth((age - L.FadeOutAt) / (1f - L.FadeOutAt)) : 1f);
        float alpha = k * fade * L.Alpha * (1f - L.Thin * Smooth(age));
        float ext = 1f + L.Irregular * 0.6f;
        quadPx = 2f * radius * ext;
        return alpha > 0.002f && radius > L.MinSize && float.IsFinite(alpha)
            && float.IsFinite(quadPx) && quadPx > 0f && float.IsFinite(p.Rotation);
    }

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        ref readonly Look L = ref _look;
        if (k <= 0.003f || p.Size <= L.MinSize) return;

        float age = p.AgeRatio;
        float radius = p.Size * (L.GrowFrom + L.GrowBy * Smooth(age));
        float fade = (L.FadeIn > 0f ? Min(age / L.FadeIn, 1f) : 1f)
                   * (L.FadeOutAt < 1f ? 1f - Smooth((age - L.FadeOutAt) / (1f - L.FadeOutAt)) : 1f);
        float alpha = k * fade * L.Alpha * (1f - L.Thin * Smooth(age));
        if (alpha <= 0.002f || radius <= L.MinSize) return;

        if (p.Volume != null && L.VolumeRamp is { } cold && ctx.Gpu is { FogVolReady: true } cv && DrawFogVolume(cv, p.Volume, cold)) return;
        if (L.Ramp is { } ramp)
        {
            if (p.Volume != null && ctx.Gpu is { FogVolReady: true } gv && DrawFogVolume(gv, p.Volume, ramp)) return;
            float squash = p.Variant > 0 ? p.Variant * 0.01f : L.Squash;
            // The volume and atlas are both GPU paths. Atlas exhaustion or device loss skips this billow rather than drawing it on CPU.
            if (FogPlan.UsesAtlas(p.Owner)) { TryDrawFogTile(in p, in ctx, ramp, radius, alpha, squash, L.Irregular, ctx.Time, L.FogStyle); return; }
            // Every other owner's ramp billow is a smoke sprite in the Fx layer, coloured along the ramp as it ages.
            ctx.Gpu?.Fx?.Sprite(FxSprite.Smoke, p.DrawPos, new(radius * 1.35f, radius * 1.35f * squash), WithAlpha(ramp.Sample(Lerp(0.80f, 0.20f, Smooth(age))), Saturate(alpha * 1.5f)), p.Seed,
                                rotation: (Hash01(p.Seed + 9) - 0.5f) * 1.2f);
            return;
        }

        if (ctx.Gpu?.Fx is not { } fx) return;
        uint body = L.CoolSpan > 0f ? LerpColor(L.Warm, L.Cool, Smooth(age / L.CoolSpan)) : L.Warm;
        float under = L.CoolSpan > 0f && Name == "particle.smoke" ? 1f - Smooth(age / L.CoolSpan) : 0f;
        fx.Sprite(FxSprite.Smoke, p.DrawPos, new(radius * 1.35f, radius * 1.35f * L.Squash), WithAlpha(body, Saturate(alpha * (Name == "particle.mist" ? 0.8f : 1.5f))), p.Seed,
                  rotation: (Hash01(p.Seed + 9) - 0.5f) * 1.2f, p0: under, p1: Name is "particle.smoke" or "particle.brimstone" ? 1f : 0f);
    }

    /// Registers the billow's slab with the batch (the ramp's four stops become its colours) and, for the first billow of the frame, puts the slab's image in the draw list. If the volume path cannot be used, Draw tries the GPU fog atlas.
    static bool DrawFogVolume(GpuBatch gpu, FogVolumeParams vol, Palette ramp)
    {
        int slot = gpu.FogSlabSlot(vol);
        if (slot < 0)
        {
            int n = Math.Max(1, Math.Min(4, ramp.StopCount));
            Vector3 Stop(int i) { Vector4 s = ramp.StopAt(Math.Min(i, n - 1)); return new(s.X, s.Y, s.Z); }
            vol.Shadow = Stop(0); vol.Mid = Stop(1); vol.Lit = Stop(2); vol.Peak = Stop(3);
            vol.Recolour = ColorOverrideParams;
            slot = gpu.AddFogSlab(vol);
            if (slot < 0) return false;
        }
        if (gpu.TakeFogSlabPlace(slot)) gpu.Surface?.FogSlab(slot);
        return true;
    }

    static bool TryDrawFogTile(in ParticlePrimitive p, in MaterialContext ctx, Palette ramp,
                               float radius, float alpha, float squash, float irregular, float time, int fogStyle)
    {
        // The detailed atlas is scoped to the built-in Amnesia and Charm fog materials.
        if (!FogPlan.UsesAtlas(p.Owner)) return false;
        var gpu = ctx.Gpu;
        if (gpu is not { Ready: true, FogReady: true, Surface: { } surface }) return false;
        if (!(alpha > 0f) || !(radius > 0f) || !float.IsFinite(alpha) || !float.IsFinite(radius)
            || !float.IsFinite(squash) || squash < 0.01f || !float.IsFinite(irregular) || !float.IsFinite(time) || !float.IsFinite(p.Rotation))
            return false;
        if (!surface.EnsureFogAtlas()) return false;

        float cosR = Cos(p.Rotation), sinR = Sin(p.Rotation);
        // Bounded per-billow offsets keep float32 precision intact at arbitrarily large session times.
        float ox = HashRange(p.Seed + 14, 0f, 64f);
        float oy = HashRange(p.Seed + 15, 0f, 64f);
        float freq = HashRange(p.Seed + 16, 0.95f, 1.45f);
        float seedPhase = Hash01(p.Seed + 12) * Tau;

        // Screen-up (-Y) mapped into tile-local un-squashed axes so stratification/curls stay world-oriented.
        float upx = -sinR, upy = -cosR;

        Vector2 toLight = new(StudioLighting.Key.X, StudioLighting.Key.Y);
        float projected = toLight.Length();
        float side = Saturate(projected * 1.35f);
        toLight = projected > 1e-3f ? toLight / projected : new Vector2(0f, -1f);
        float lx = toLight.X * cosR + toLight.Y * sinR;
        float ly = -toLight.X * sinR + toLight.Y * cosR;

        float ext = 1f + irregular * 0.6f;
        float quadPx = 2f * radius * ext;
        if (!float.IsFinite(ext) || ext <= 0f || !float.IsFinite(quadPx) || quadPx <= 0f || !float.IsFinite(p.AgeRatio)
            || !float.IsFinite(side) || !float.IsFinite(lx) || !float.IsFinite(ly)) return false;

        // Subdivide only large billows. Every patch samples a continuous window of the same parent fog field.
        int grid = p.FogSubdivision is >= 1 and <= 3 ? p.FogSubdivision : GpuBatch.FogSubdivisionFor(quadPx);
        int tileCount = grid * grid;
        if (!gpu.CanReserveFogTiles(tileCount)) return false;

        int palette = gpu.FogPalette(ramp);
        if (palette < 0) return false;

        // Split-alpha: put the billow's macro alpha byte into ImGui vertex colour and rescale the atlas alpha to preserve fidelity on faint billows.
        int ab = Math.Clamp((int)Ceiling(alpha * 255f), 1, 255);
        float aVert = ab / 255f;
        float alphaScale = alpha / aVert;
        if (!float.IsFinite(alphaScale)) return false;
        uint col = ((uint)ab << 24) | 0x00FFFFFFu;

        if (!gpu.TryReserveFogTiles(tileCount, out int firstSlot)) return false;

        Vector2 center = p.DrawPos;
        Vector2 rx = new Vector2(cosR, sinR) * (radius * ext);
        Vector2 ry = new Vector2(-sinR, cosR) * (radius * ext * squash);

        // Reserve-all-before-write prevents partial billows; insufficient atlas space skips this puff.
        for (int y = 0; y < grid; y++)
        for (int x = 0; x < grid; x++)
        {
            Vector4 patch = GpuBatch.FogPatchBounds(grid, x, y);
            int slot = firstSlot + y * grid + x;
            gpu.WriteFogTile(slot, ox, oy, freq, seedPhase, upx, upy, lx, ly,
                             side, squash, p.AgeRatio, alphaScale,
                             time, ext, irregular, quadPx, palette, fogStyle, firstSlot, grid, ColorOverrideParams, patch);

            Vector2 p1 = center + rx * patch.X + ry * patch.Y;
            Vector2 p2 = center + rx * patch.Z + ry * patch.Y;
            Vector2 p3 = center + rx * patch.Z + ry * patch.W;
            Vector2 p4 = center + rx * patch.X + ry * patch.W;
            surface.FogTile(slot, p1, p2, p3, p4, col);
        }
        return true;
    }

    // Centre at alpha * centre, mid ring at 0.65 of that, outer ring transparent.
}

/// The generic puffs; themed puffs register with their theme.
internal sealed class PuffMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials => ParticlePuff.All;
}

/// A glowing rune: Size is half-height in px; Seed picks its letter (stable for life).
public sealed class ParticleRune : IParticleMaterial
{
    readonly string _name;
    readonly Palette _palette;
    readonly int _firstGlyph, _glyphCount;

    public ParticleRune() : this("particle.rune", CurseColor.Glow, 0, RuneGlyphs.LegacyCount, "rune", "runes", "glyph", "glyphs") { }

    /// The glowing rune in another palette and letter set: one registered per theme (see particle.hellrune).
    internal ParticleRune(string name, Palette palette, int firstGlyph, int glyphCount, params string[] words)
    {
        _name = name;
        _palette = palette;
        _firstGlyph = firstGlyph;
        _glyphCount = glyphCount;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    const int MaxPts = 24;
    static readonly Vector2[] Pts = new Vector2[MaxPts];

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 2f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.14f, riseFrom: 0.35f, fallStart: 0.82f, floor: 0.12f);
        if (size <= 2f) return;

        bool inscribed = (p.Variant & 1) != 0;
        int forced = p.Variant >> 1;
        int glyph = forced > 0 ? forced - 1 : RuneGlyphs.Pick(p.Seed, _firstGlyph, _glyphCount);

        // A slow private flicker, so a ring of runes never pulses in unison.
        float seedPhase = Hash01(p.Seed + 4) * Tau;
        float flicker = inscribed ? 0.93f + 0.07f * Sin(ctx.Time * 1.9f + seedPhase)
                                  : 0.80f + 0.20f * Sin(ctx.Time * 2.6f + seedPhase);
        k *= flicker;

        float px = ctx.ScreenScale;
        Vector2 pos = p.DrawPos;
        bool overridden = ColorOverrideActive;

        // The pool of light the rune sits in.
        if (ctx.Gpu?.Fx is not { } fx) return;

            fx.Sprite(FxSprite.Orb, pos, new(size * 2.0f, size * 2.0f), WithAlpha(_palette.Sample(0.30f), k * (inscribed ? 0.14f : 0.26f)), p.Seed, p0: 0.02f);
            float c2 = Cos(p.Rotation), s2 = Sin(p.Rotation);
            var lines = RuneGlyphs.Strokes(glyph);
            Span<float> w = stackalloc float[MaxPts];
            Span<uint> ink = stackalloc uint[MaxPts];
            w.Fill(Max(0.55f * px, size * 0.042f));
            ink.Fill(Tint(_palette.Sample(0.70f), Saturate(k), overridden));
            int stroke = 0;
            foreach (var line in lines)
            {
                int n = Math.Min(line.Length, MaxPts);
                if (n < 2) continue;
                for (int i = 0; i < n; i++)
                {
                    Vector2 g = line[i] * size;
                    Pts[i] = pos + new Vector2(g.X * c2 - g.Y * s2, g.X * s2 + g.Y * c2);
                }
                fx.Strand(FxStrip.Glow, Pts.AsSpan(0, n), w[..n], ink[..n], Max(3f * px, size * (inscribed ? 0.20f : 0.32f)), 1.25f, p.Seed + stroke++, minStepPx: 2f);
            }
            return;
}

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // As a stroke emitter: runes peeling off the line and floating away.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Rune,
            DensityPer100px: 0.35f,
            SpeedMin: 6f, SpeedMax: 18f,
            LifespanMin: 2.0f, LifespanMax: 3.6f,
            SizeMin: 9f, SizeMax: 16f,
            SpreadRadians: 1.2f,
            BiasVelocity: new Vector2(0f, -12f),
            PrimaryDirection: new Vector2(0f, -1f)),
    };
}

/// A speck of arcane light: a soft halo round a bright pip, with a four-point flare on some.
public sealed class ParticleMote : IParticleMaterial
{
    readonly string _name;
    readonly Palette _palette;
    readonly bool _flares;

    public ParticleMote() : this("particle.mote", CurseColor.Glow, true, "mote", "motes", "wisp", "wisps") { }

    /// The drifting speck of light in another palette: one registered per theme (see particle.static).
    internal ParticleMote(string name, Palette palette, bool flares, params string[] words)
    {
        _name = name;
        _palette = palette;
        _flares = flares;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    // Past this radius (at 1080p) a mote is drawn as a soft disc instead of a point of light.
    const float BokehFrom = 11f;

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.4f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.20f, riseFrom: 0.25f, fallStart: 0.70f, floor: 0.06f);
        if (size <= 0.4f) return;

        float twinkle = 0.72f + 0.28f * Sin(ctx.Time * (2.2f + 3.1f * Hash01(p.Seed + 6)) + Hash01(p.Seed + 5) * Tau);
        k *= twinkle;

        Vector2 pos = p.DrawPos;
        float px = ctx.ScreenScale;

        if (ctx.Gpu?.Fx is not { } fx) return;

            // near the lens a mote is a soft disc; in focus it is a pinpoint of light with its own glare
            if (size > BokehFrom * px)
                fx.Sprite(FxSprite.Bokeh, pos, new(size, size), WithAlpha(_palette.Sample(0.48f), Saturate(k * 0.55f)), p.Seed);
            else
            {
                fx.Sprite(FxSprite.Orb, pos, new(size * 4.2f, size * 4.2f), WithAlpha(_palette.Sample(0.62f), Saturate(k)), p.Seed, p0: 0.13f);
                if (_flares && (p.Seed & 7) == 0)
                    fx.Sprite(FxSprite.Star, pos, new(size * 6f, size * 6f), WithAlpha(_palette.Sample(0.85f), Saturate(k * 0.7f)), p.Seed, p0: 4f);
            }
            return;
}

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Mote,
            DensityPer100px: 0.6f,
            SpeedMin: 6f, SpeedMax: 24f,
            LifespanMin: 1.3f, LifespanMax: 2.6f,
            SizeMin: 1.6f, SizeMax: 3.6f,
            SpreadRadians: 1.5f,
            BiasVelocity: new Vector2(0f, -16f)),
    };
}
