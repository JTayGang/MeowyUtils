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

    const int Corners = 5;

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.3f) return;

        int seed = p.Seed;
        var tumble = new Tumble(seed, ctx.Time, spinRate: 9f, flipLo: 3f, flipHi: 11f, squashMin: 0.12f, glintShift: 0.7f, glintPower: 6f);

        float pick = Hash01(seed + 5);
        uint baseCol = pick < 0.62f ? Rust : (pick < 0.88f ? Scale : Metal);
        float tone = 0.55f + 0.45f * Hash01(seed + 6);
        uint lit = LerpColor(baseCol, Metal, tumble.Glint * 0.65f);

        float size = p.Size * (1f - 0.25f * p.AgeRatio);
        float cs = Cos(tumble.Spin), sn = Sin(tumble.Spin);
        Vector2 pos = p.DrawPos;

        // Irregular pentagon, squashed along the tilt axis, then rotated.
        Span<Vector2> pts = stackalloc Vector2[Corners];
        for (int i = 0; i < Corners; i++)
        {
            float a = i * (Tau / Corners) + HashRange(seed + 20 + i, -0.35f, 0.35f);
            float r = size * HashRange(seed + 30 + i, 0.55f, 1.15f);
            float lx = Cos(a) * r;
            float ly = Sin(a) * r * tumble.Squash;
            pts[i] = pos + new Vector2(lx * cs - ly * sn, lx * sn + ly * cs);
        }

        float speed = p.Velocity.Length();
        if (speed > 160f)
        {
            float len = Min(speed * 0.028f, 26f);
            dl.AddLine(pos, pos - p.Velocity / speed * len, WithAlpha(lit, k * 0.22f), Max(1f, size * 0.7f));
        }

        dl.AddConvexPolyFilled(ref pts[0], Corners, WithAlpha(lit, k * (0.55f + 0.45f * tone)));

        if (tumble.Glint > 0.55f)
            dl.AddCircleFilled(pos, Max(0.6f, size * 0.38f), WithAlpha(0xFFFFFFFFu, k * 0.60f * tumble.Glint));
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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.5f) return;

        int seed = p.Seed;
        var tumble = new Tumble(seed, ctx.Time, spinRate: 2.2f, flipLo: 1.5f, flipHi: 5f, squashMin: 0.30f, glintShift: 0.9f, glintPower: 8f);

        uint col = LerpColor(Hash01(seed + 5) < 0.6f ? Lit : Dull, Glint, tumble.Glint * 0.7f);

        // A chromatic override keeps each colour's saturation, so it matches the rope's dye instead of muted hemp.
        float dye = ColorOverrideChroma;
        if (dye > 0f) col = Dyed(col, dye);

        float step = p.Size * (1f - 0.20f * p.AgeRatio) / Segments;
        float bend = HashRange(seed + 6, -1.1f, 1.1f);
        float width = Max(0.9f, ctx.ScreenScale * 1.05f);

        float heading = tumble.Spin;
        Vector2 prev = p.DrawPos;
        for (int i = 0; i < Segments; i++)
        {
            heading += bend / Segments;
            Vector2 next = prev + new Vector2(Cos(heading), Sin(heading) * tumble.Squash) * step;
            dl.AddLine(prev, next, WithAlpha(col, k * 0.80f * (1f - 0.28f * i)), width);
            prev = next;
        }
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
public abstract class ParticleGoop : IParticleMaterial, ICoatMatter, IBatchedParticleMaterial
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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx) =>
        GoopDraw.Draw(dl, in p, Liquid, in ctx);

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

/// One flame tongue as a CPU-shaded mesh: noise-eroded density drives alpha and temperature.
public sealed class ParticleEmber : IParticleMaterial, ICoatMatter
{
    FlameMatter? _matter;
    // Straight alpha: a dim dark fringe would ink an outline round every tongue
    const float RimLo = 0.12f, RimHi = 0.52f, TempFloor = 0.20f;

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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.5f) return;

        float t = ctx.Time;
        int seed = p.Seed;
        float sf = (seed & 0x3FFF) * 0.0173f;  // this tongue's private offset into the noise field
        float age = p.AgeRatio;

        // Layer tuning: heat scales temperature, alphaK opacity, tall the aspect, rough the noise erosion.
        float heat, alphaK, tall, rough;
        switch (p.Variant)
        {
            case 1:  heat = 0.78f; alphaK = 0.44f; tall = 1.02f; rough = 1.95f; break;  // back
            case 2:  heat = 1.22f; alphaK = 0.92f; tall = 0.86f; rough = 0.90f; break;  // front
            case 3:  heat = 1.08f; alphaK = 0.90f; tall = 0.42f; rough = 0.80f; break;  // bed: wide, low, continuous
            default: heat = 1.00f; alphaK = 0.82f; tall = 1.00f; rough = 1.00f; break;  // body
        }

        // Life envelope: catch fast, hold, then shrink and cool.
        float grow   = Smooth(age / 0.20f);
        float decay  = Smooth((age - 0.50f) / 0.50f);
        float widthK  = (0.70f + 0.30f * grow) * (1f - 0.35f * decay);
        float heightK = (0.30f + 0.70f * grow) * (1f - 0.45f * decay);
        heat *= 1f - 0.22f * decay;

        float w = p.Size * 2f * widthK;  // Size is radius-like (half-width)
        float aspect = (2.3f + 1.4f * Hash01(seed + 3)) * tall;
        float h = w * aspect * heightK;
        if (h < 1.5f) return;

        // LOD: vertex count is the cost, so soft back/bed layers and narrow tongues get fewer rows/columns.
        float px = ctx.ScreenScale;
        int rows = Math.Clamp((int)(h / 17f) + 3, 5, 11);
        if (p.Variant == 1 || p.Variant == 3) rows = Math.Max(5, rows - 3);
        int cols = w > 42f * px ? 4 : (w > 12f * px ? 3 : 2);

        // Lean: per-tongue (squared hash, usually mild), a breeze varying with screen X and time, plus its own motion.
        float lr = Hash01(seed + 5) * 2f - 1f;
        float hk = Hash01(seed + 6);
        float own = lr * (0.22f + 0.42f * hk * hk);
        float breeze = Noise.Value(t * 0.42f + p.Position.X * 0.0035f, 3.7f) * 0.34f;
        float lean = Math.Clamp(own + breeze - p.Velocity.X * 0.0016f, -0.46f, 0.46f);

        Vector2 b = p.DrawPos;
        float flickerPhase = sf * 2.3f;

        // Vertices 0..cols are the skirt row (filled after the loop); the flame proper starts at 'stride'.
        int stride = cols + 1;
        int i = stride;
        for (int r = 0; r <= rows; r++)
        {
            float v = r / (float)rows;
            float vPow = v * Sqrt(v);  // v^1.5: bends grow toward the tip

            float sway = Noise.Value(sf * 3.1f + v * 1.25f, flickerPhase - t * 1.55f) * 0.60f
                       + Noise.Value(sf * 1.7f + v * 3.20f, flickerPhase * 1.7f - t * 3.60f) * 0.22f;
            float cx = b.X + lean * h * 0.50f * vPow + sway * w * 1.05f * v;
            float cy = b.Y - v * h;

            float taper = Pow(1f - v, 0.85f);
            float belly = 0.50f + 0.50f * Smooth(v / 0.16f);
            float wobble = 1f + 0.18f * Sin(v * 5.1f + t * 1.9f + flickerPhase);
            float half = 0.5f * w * taper * belly * wobble;

            float longi = Pow(1f - v, 0.55f);
            float erodeGain = (0.14f + 0.86f * Smooth(v / 0.75f)) * rough;
            float tipFade = Smooth((1f - v) / 0.10f);  // exactly 0 at the tip vertex
            bool fine = v > 0.22f;  // no fine octave near the base

            for (int c = 0; c <= cols; c++)
            {
                float u = -1f + 2f * c / cols;
                float au = Abs(u);

                float cross = 1f - u * u;
                cross *= Sqrt(cross);  // (1-u^2)^1.5

                float n1 = 0.5f + 0.5f * Noise.Value(u * 1.5f + sf * 5.3f, v * 2.7f - t * 2.6f + flickerPhase);
                float n = n1;
                if (fine)
                {
                    float n2 = 0.5f + 0.5f * Noise.Value(u * 3.4f + sf * 2.1f, v * 5.6f - t * 4.4f);
                    n = n1 * 0.62f + n2 * 0.38f;
                }
                float erode = (n - 0.5f) * erodeGain * 1.05f;

                float d = cross * longi + erode;
                d *= 1f - Smooth((au - 0.62f) / 0.38f);  // silhouette edge is exactly 0
                d *= tipFade;
                d = Saturate(d);

                float temp = d * (1.30f - 0.62f * v) * heat;
                temp = Lerp(TempFloor, 1f, temp);

                float a = Smooth((d - RimLo) / (RimHi - RimLo));

                MeshDraw.P[i] = new(cx + u * half, cy);
                MeshDraw.C[i] = WithAlpha(_ramp.Sample(temp), a * k * alphaK);
                i++;
            }
        }

        // Skirt: the base row copied lower at zero alpha, so a lifted flame dissolves instead of showing a flat cut.
        float skirt = h * 0.18f;
        for (int c = 0; c <= cols; c++)
        {
            MeshDraw.P[c] = MeshDraw.P[stride + c] + new Vector2(0f, skirt);
            MeshDraw.C[c] = MeshDraw.C[stride + c] & 0x00FFFFFFu;
        }

        MeshDraw.Grid(dl, cols, rows + 1, MeshDraw.WhiteUv(t));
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

    static readonly uint White = Pack(1.00f, 0.97f, 0.85f);

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.2f) return;

        float t = ctx.Time;
        float age = p.AgeRatio;

        float flick = 0.62f + 0.38f * Noise.Perlin(p.Seed * 0.0131f, t * 10.5f);
        uint hot = FireColor.Flame.Sample(0.88f - 0.72f * Smooth(age * 1.05f));

        float r = p.Size * (1f - 0.35f * age);
        Vector2 pos = p.DrawPos;
        Vector2 uv = MeshDraw.WhiteUv(t);
        float a = k * flick;

        float speed = p.Velocity.Length();
        if (speed > 30f)
        {
            float len = Min(speed * 0.045f, 42f * ctx.ScreenScale);
            Vector2 dir = p.Velocity / speed;
            Vector2 nrm = new Vector2(-dir.Y, dir.X) * (r * 0.9f);
            Vector2 tail = pos - dir * len;

            uint head = WithAlpha(hot, a * 0.80f);
            uint none = WithAlpha(hot, 0f);
            MeshDraw.Quad(dl, uv,
                          pos + nrm, head, pos - nrm, head,
                          tail - nrm * 0.15f, none, tail + nrm * 0.15f, none);
        }

        Span<float> rr = stackalloc float[1] { r * 4.2f };
        Span<uint>  cc = stackalloc uint[1] { WithAlpha(hot, 0f) };
        MeshDraw.Radial(dl, pos, uv, WithAlpha(hot, a * 0.32f),
                        8, rr, cc, rotation: 0f, squashY: 1f, seed: p.Seed, irregular: 0f);

        uint core = LerpColor(hot, White, Max(0f, 1f - age * 2.2f) * 0.75f);
        dl.AddCircleFilled(pos, r, WithAlpha(core, a * 0.95f));
    }
}

/// Hot fleck: white core, gold halo, velocity trail; sharp grow-in and fast fade so it reads as impact.
public sealed class ParticleSpark : IParticleMaterial
{
    public string Name => "particle.spark";
    public string[] NaturalLanguageWords { get; } = { "spark", "sparks" };

    static readonly uint White = Pack(1.00f, 1.00f, 0.96f);
    static readonly uint Gold  = Pack(1.00f, 0.78f, 0.32f);

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.3f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.12f, riseFrom: 0.25f, fallStart: 0.12f, floor: 0.05f);
        if (size <= 0.3f) return;

        float heat = Hash01(p.Seed);
        uint core = LerpColor(Gold, White, heat);
        uint halo = LerpColor(Gold, White, heat * 0.5f);

        Vector2 pos = p.DrawPos;

        // Stateless trail: where the spark was 60ms ago, from its current velocity.
        float speed = p.Velocity.Length();
        if (speed > 40f)
        {
            Vector2 tail = pos - p.Velocity / speed * Min(speed * 0.06f, 60f);
            float trailAlpha = alpha * 0.55f;

            dl.AddLine(tail, pos, WithAlpha(halo, trailAlpha * 0.45f), size * 2.2f);

            // Four segments of rising alpha and width: AddLine is single-colour, so this stands in for a gradient.
            const int segments = 4;
            for (int i = 0; i < segments; i++)
            {
                float t0 = (float)i / segments;
                Vector2 a = Vector2.Lerp(tail, pos, t0);
                Vector2 b = Vector2.Lerp(tail, pos, (i + 1f) / segments);
                dl.AddLine(a, b, WithAlpha(core, trailAlpha * (0.15f + 0.85f * t0)), size * (0.55f + 1.25f * t0));
            }

            dl.AddCircleFilled(tail, size * 0.45f, WithAlpha(core, trailAlpha * 0.35f));
        }

        dl.AddCircleFilled(pos, size * 2.4f,  WithAlpha(halo, alpha * 0.16f));
        dl.AddCircleFilled(pos, size,         WithAlpha(core, alpha * 0.88f));
        dl.AddCircleFilled(pos, size * 0.45f, WithAlpha(White, alpha * 0.95f));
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
    /// Colour runs Warm to Cool over CoolSpan (0 = Warm); radius = Size*(GrowFrom + GrowBy*smooth(age)); with a Ramp, Variant = squash %, Rotation = stretch, FogStyle selects GPU fog profile (0 = pearl/Amnesia, 1 = rose/Charm).
    internal readonly record struct Look(
        uint Warm, uint Cool, float CoolSpan,
        float GrowFrom, float GrowBy,
        float FadeIn, float FadeOutAt,
        float Alpha, float Squash, float Irregular, float MinSize,
        uint Highlight = 0, float Thin = 0f, bool LitFromBelow = false, Palette? Ramp = null, bool GpuTile = false, int FogStyle = 0);

    public static readonly ParticlePuff Smoke = new("particle.smoke", new[] { "smoke", "smog", "soot" },
        new Look(Warm: Pack(0.30f, 0.125f, 0.055f), Cool: Pack(0.055f, 0.050f, 0.055f), CoolSpan: 0.55f,
                 GrowFrom: 0.65f, GrowBy: 1.15f, FadeIn: 0f, FadeOutAt: 1f,
                 Alpha: 0.34f, Squash: 0.88f, Irregular: 0.55f, MinSize: 1f));

    public static readonly ParticlePuff Mist = new("particle.mist", new[] { "mist", "fog", "vapor", "vapour", "breath" },
        new Look(Warm: Pack(0.74f, 0.86f, 0.98f), Cool: 0, CoolSpan: 0f,
                 GrowFrom: 0.55f, GrowBy: 0.45f, FadeIn: 0.25f, FadeOutAt: 0.45f,
                 Alpha: 0.20f, Squash: 0.80f, Irregular: 0.50f, MinSize: 2f),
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

    public static readonly ParticlePuff Miasma = new("particle.miasma", new[] { "miasma", "murk" },
        new Look(Warm: Pack(0.42f, 0.13f, 0.56f), Cool: Pack(0.07f, 0.015f, 0.12f), CoolSpan: 0.85f,
                 GrowFrom: 0.60f, GrowBy: 0.90f, FadeIn: 0.25f, FadeOutAt: 0.55f,
                 Alpha: 0.30f, Squash: 0.82f, Irregular: 0.55f, MinSize: 2f,
                 Highlight: Pack(0.85f, 0.30f, 0.80f), Thin: 0.35f),
        new StrokeEmission(Role: PrimitiveRole.Miasma,
            DensityPer100px: 0.4f,
            SpeedMin: 5f, SpeedMax: 14f,
            LifespanMin: 2.4f, LifespanMax: 4.2f,
            SizeMin: 14f, SizeMax: 28f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, -8f),
            PrimaryDirection: new Vector2(0f, -1f)));

    public static readonly ParticlePuff[] All = { Smoke, Mist, Dust, Miasma };

    const int Segs = 12;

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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        ref readonly Look L = ref _look;
        if (k <= 0.003f || p.Size <= L.MinSize) return;

        float age = p.AgeRatio;
        float radius = p.Size * (L.GrowFrom + L.GrowBy * Smooth(age));
        float fade = (L.FadeIn > 0f ? Min(age / L.FadeIn, 1f) : 1f)
                   * (L.FadeOutAt < 1f ? 1f - Smooth((age - L.FadeOutAt) / (1f - L.FadeOutAt)) : 1f);
        float a = k * fade * L.Alpha * (1f - L.Thin * Smooth(age));
        if (a <= 0.002f || radius <= L.MinSize) return;

        if (L.Ramp is { } ramp)
        {
            float squash = p.Variant > 0 ? p.Variant * 0.01f : L.Squash;
            if (!L.GpuTile || !TryDrawFogTile(dl, in p, in ctx, ramp, radius, a, squash, L.Irregular, ctx.Time, L.FogStyle))
                Billow(dl, in p, in ctx, ramp, radius, a, squash, L.Irregular, ctx.Time);
            return;
        }

        uint body = L.CoolSpan > 0f ? LerpColor(L.Warm, L.Cool, Smooth(age / L.CoolSpan)) : L.Warm;
        Vector2 pos = p.DrawPos;
        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);
        float rot = Hash01(p.Seed + 9) * Tau;

        Blob(dl, pos, uv, body, a, 1f, radius, rot, L.Squash, p.Seed, L.Irregular);

        if (L.Highlight != 0)
        {
            Vector2 toLight = L.LitFromBelow ? new Vector2(0f, 0.85f) : new Vector2(StudioLighting.Key.X, StudioLighting.Key.Y);
            Blob(dl, pos + toLight * (radius * 0.30f), uv, L.Highlight, a, 0.85f, radius * 0.70f, rot + 1.3f, L.Squash, p.Seed + 77, L.Irregular - 0.1f);
        }
    }

    static bool TryDrawFogTile(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx, Palette ramp,
                               float radius, float alpha, float squash, float irregular, float time, int fogStyle)
    {
        // Owner-scoped to Amnesia and Charm; custom material overrides on other effects stay on CPU Billow.
        if (p.Owner is not (DebuffKind.Amnesia or DebuffKind.Charm)) return false;
        var gpu = ctx.Gpu;
        if (gpu is not { Ready: true, FogReady: true } || gpu.PlaceFogTile is not { } place) return false;
        if (!(alpha > 0f) || !(radius > 0f) || !float.IsFinite(alpha) || !float.IsFinite(radius)
            || !float.IsFinite(squash) || squash < 0.01f || !float.IsFinite(irregular) || !float.IsFinite(time) || !float.IsFinite(p.Rotation))
            return false;
        if (gpu.EnsureFog is not { } ensure || !ensure()) return false;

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

        // Reserve-all-before-write means atlas exhaustion always falls back to the complete CPU billow, never half a puff.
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
            place(dl, slot, p1, p2, p3, p4, col);
        }
        return true;
    }

    // The billow: a polar mesh whose warped-noise folds are lit by the shared environment key.
    const int BillowRings = 7, BillowSegs = 28;
    static readonly MeshBuilder Mb = new();
    static readonly (float C, float S)[] Dir = BuildDirs();

    static (float, float)[] BuildDirs()
    {
        var d = new (float, float)[BillowSegs];
        for (int j = 0; j < BillowSegs; j++) d[j] = (Cos(Tau * j / BillowSegs), Sin(Tau * j / BillowSegs));
        return d;
    }

    static void Billow(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx, Palette ramp,
                               float radius, float a, float squash, float irregular, float time)
    {
        Vector2 c = p.DrawPos;
        float cosR = Cos(p.Rotation), sinR = Sin(p.Rotation);

        // The turn of the pattern: it slowly swirls about the billow's heart, one way or the other.
        float swirl = Hash01(p.Seed + 12) * Tau + time * HashRange(p.Seed + 13, -0.07f, 0.07f);
        float cosP = Cos(swirl), sinP = Sin(swirl);
        float ox = HashRange(p.Seed + 14, 0f, 200f) + time * 0.035f, oy = HashRange(p.Seed + 15, 0f, 200f);
        float freq = HashRange(p.Seed + 16, 0.95f, 1.45f);

        // The world key is already in view space like the other screen-space materials; a near-camera light has little screen-plane direction, so folds light more evenly.
        Vector2 toLight = new(StudioLighting.Key.X, StudioLighting.Key.Y);
        float projected = toLight.Length();
        float side = Saturate(projected * 1.35f);
        toLight = projected > 1e-3f ? toLight / projected : new Vector2(0f, -1f);
        float lux = (toLight.X * cosR + toLight.Y * sinR), luy = (-toLight.X * sinR + toLight.Y * cosR) / squash;
        float ll = Sqrt(lux * lux + luy * luy);
        lux /= ll; luy /= ll;
        float lnx = (cosP * lux - sinP * luy) * 0.70f * side, lny = (sinP * lux + cosP * luy) * 0.70f * side;

        Mb.Clear();
        Mb.Reserve(1 + BillowRings * BillowSegs, BillowSegs * 3 + (BillowRings - 1) * BillowSegs * 6);
        for (int r = -1; r < BillowRings; r++)
        {
            float rr = r < 0 ? 0f : (r + 1f) / BillowRings;
            for (int j = 0; j < (r < 0 ? 1 : BillowSegs); j++)
            {
                float ux = r < 0 ? 0f : Dir[j].C * rr, uy = r < 0 ? 0f : Dir[j].S * rr;
                float nx = (cosP * ux - sinP * uy) * freq + ox, ny = (sinP * ux + cosP * uy) * freq + oy;

                // Domain warp, so the folds curl rather than blob.
                float qx = nx + 0.6f * Noise.Value(nx * 0.55f + 3.1f, ny * 0.55f), qy = ny + 0.6f * Noise.Value(nx * 0.55f, ny * 0.55f + 7.7f);
                float d0 = 0.70f + 0.80f * Noise.Fbm(qx, qy, 2);
                float d1 = 0.70f + 0.80f * Noise.Fbm(qx + lnx, qy + lny, 2);

                float edge = 1f - Smooth(0.28f, 1f, rr);
                float dens = Saturate(d0);
                float core = Smooth(0.75f, 0.05f, rr);
                float lit = Saturate(0.46f + 0.95f * (d0 - d1) + 0.20f * side * (ux * lux + uy * luy) - 0.26f * core * dens);

                float wob = 1f + irregular * 0.5f * (d0 - 0.5f);
                float sx = ux * wob, sy = uy * wob * squash;
                Vector2 pos = c + new Vector2(sx * cosR - sy * sinR, sx * sinR + sy * cosR) * radius;
                // Thin fog at a rim stays rosy instead of washing out to white.
                float thick = edge * Pow(dens, 1.3f);
                Mb.VertexReserved(pos, WithAlpha(ramp.Sample(lit * (0.72f + 0.28f * Saturate(thick * 1.8f))), a * thick));
            }
        }

        for (int j = 0; j < BillowSegs; j++) Mb.TriReserved(0, 1 + j, 1 + (j + 1) % BillowSegs);
        for (int r = 0; r < BillowRings - 1; r++)
        {
            int a0 = 1 + r * BillowSegs, a1 = a0 + BillowSegs;
            for (int j = 0; j < BillowSegs; j++)
            {
                int jn = (j + 1) % BillowSegs;
                Mb.QuadReserved(a0 + j, a0 + jn, a1 + j, a1 + jn);
            }
        }
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));
    }

    // Centre at alpha * centre, mid ring at 0.65 of that, outer ring transparent.
    static void Blob(ImDrawListPtr dl, Vector2 pos, Vector2 uv, uint color, float a, float centre,
                             float radius, float rot, float squash, int seed, float irregular)
    {
        Span<float> rr = stackalloc float[2] { radius * 0.5f, radius };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(color, a * centre * 0.65f),
            WithAlpha(color, 0f),
        };
        MeshDraw.Radial(dl, pos, uv, WithAlpha(color, a * centre), Segs, rr, cc, rot, squash, seed, irregular);
    }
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
    static readonly MeshBuilder Mb = new();
    static readonly Vector2[] Pts = new Vector2[MaxPts];
    static readonly Vector2[] Nrm = new Vector2[MaxPts];
    static readonly float[] Reach = new float[MaxPts];

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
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
        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);
        Vector2 pos = p.DrawPos;
        bool overridden = ColorOverrideActive;

        // The pool of light the rune sits in.
        Span<float> rr = stackalloc float[2] { size * 0.75f, size * (inscribed ? 1.5f : 1.9f) };
        Span<uint> rc = stackalloc uint[2]
        {
            WithAlpha(_palette.Sample(0.30f), k * (inscribed ? 0.10f : 0.17f)),
            WithAlpha(_palette.Sample(0.20f), 0f),
        };
        MeshDraw.Radial(dl, pos, uv, WithAlpha(_palette.Sample(0.34f), k * (inscribed ? 0.15f : 0.26f)),
                        12, rr, rc, 0f, 1f, 0, 0f);

        float cos = Cos(p.Rotation), sin = Sin(p.Rotation);
        var strokes = RuneGlyphs.Strokes(glyph);

        float bloom = Max(2.2f * px, size * (inscribed ? 0.16f : 0.26f));
        float bodyHalf = Max(0.65f * px, size * 0.050f);
        float coreHalf = Max(0.40f * px, size * 0.020f);

        uint bloomCol = Tint(_palette.Sample(0.30f), k * 0.30f, overridden);
        uint bodyCol  = Tint(_palette.Sample(0.70f), k * 0.95f, overridden);
        uint coreCol  = Tint(_palette.Sample(0.95f), k * 0.90f, overridden);

        // Three passes across every stroke (bloom, body, core), so one stroke's glow never sits over another's core.
        Mb.Clear();
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var line in strokes)
            {
                int n = Math.Min(line.Length, MaxPts);
                if (n < 2) continue;

                for (int i = 0; i < n; i++)
                {
                    Vector2 g = line[i] * size;
                    Pts[i] = pos + new Vector2(g.X * cos - g.Y * sin, g.X * sin + g.Y * cos);
                }
                MeshBuilder.MiterNormals(Pts.AsSpan(0, n), Nrm.AsSpan(0, n));

                if (pass == 0)
                {
                    Array.Fill(Reach, bloom, 0, n);
                    Mb.Tent(Pts.AsSpan(0, n), Nrm.AsSpan(0, n), Reach.AsSpan(0, n), bloomCol);
                }
                else
                {
                    Array.Fill(Reach, pass == 1 ? bodyHalf : coreHalf, 0, n);
                    Mb.Ribbon(Pts.AsSpan(0, n), Nrm.AsSpan(0, n), Reach.AsSpan(0, n), pass == 1 ? bodyCol : coreCol, 0.8f * px);
                }
            }
        }
        Mb.Flush(dl, uv);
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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 0.4f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.20f, riseFrom: 0.25f, fallStart: 0.70f, floor: 0.06f);
        if (size <= 0.4f) return;

        float twinkle = 0.72f + 0.28f * Sin(ctx.Time * (2.2f + 3.1f * Hash01(p.Seed + 6)) + Hash01(p.Seed + 5) * Tau);
        k *= twinkle;

        Vector2 pos = p.DrawPos;
        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);
        float px = ctx.ScreenScale;

        if (size > BokehFrom * px)
        {
            // Out of focus: a dim disc with a slightly brighter rim.
            Span<float> rr = stackalloc float[3] { size * 0.80f, size * 0.93f, size };
            Span<uint> rc = stackalloc uint[3]
            {
                WithAlpha(_palette.Sample(0.34f), k * 0.17f),
                WithAlpha(_palette.Sample(0.50f), k * 0.26f),
                WithAlpha(_palette.Sample(0.40f), 0f),
            };
            MeshDraw.Radial(dl, pos, uv, WithAlpha(_palette.Sample(0.30f), k * 0.12f),
                            18, rr, rc, 0f, 1f, 0, 0f);
            return;
        }

        Span<float> hr = stackalloc float[2] { size * 1.4f, size * 3.2f };
        Span<uint> hc = stackalloc uint[2]
        {
            WithAlpha(_palette.Sample(0.45f), k * 0.30f),
            WithAlpha(_palette.Sample(0.25f), 0f),
        };
        MeshDraw.Radial(dl, pos, uv, WithAlpha(_palette.Sample(0.60f), k * 0.55f), 10, hr, hc, 0f, 1f, 0, 0f);
        dl.AddCircleFilled(pos, Max(0.7f, size * 0.55f), WithAlpha(_palette.Sample(0.97f), k * 0.95f));

        // A flare on about one in eight.
        if (_flares && (p.Seed & 7) == 0)
        {
            float r = size * 4.2f;
            uint ray = WithAlpha(_palette.Sample(0.85f), k * 0.55f);
            dl.AddLine(pos + new Vector2(-r, 0f), pos + new Vector2(r, 0f), ray, 0.8f);
            dl.AddLine(pos + new Vector2(0f, -r), pos + new Vector2(0f, r), ray, 0.8f);
        }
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
