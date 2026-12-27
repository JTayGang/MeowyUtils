namespace RealDebuffs.Effects;

/// Frost: condensation, then creeping ice (ferns, glints, mist from one growth field) and wind-blown snow.
public sealed class FrostEffect : SceneEffect, IHasSwappableSlots
{
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Particle(PrimitiveRole.Snowflake, "Frost flowers", "particle.snowflake", hero: true),
        Slot.Particle(PrimitiveRole.Glint, "Glints", "particle.glint"),
        Slot.Particle(PrimitiveRole.Mist, "Mist", "particle.mist"),
        Slot.Particle(PrimitiveRole.Snow, "Blowing snow", "particle.snow"),
        Slot.Region(RegionKind.EdgeGlow, "Frost cover", "region.frost-cover"),
        Slot.Region(RegionKind.FlatFill, "Intro flash", "region.flat-fill"),
    };

    // palette
    static readonly uint Flash = Pack(0.70f, 0.86f, 1.00f);

    // state
    readonly FrostField _field = new();

    // Mist is the only emitter-driven particle; spawn callbacks are built once, so nothing allocates per frame.
    readonly ParticleSystem _mist = new(18, 0xF05701);
    readonly Func<int, Vector2> _mistPos, _mistVel;

    // The wind: a fixed direction per cast (either way), a gusting strength, and the snow it carries.
    readonly WindField _snow = new();
    Vector2 _windDir = new(1f, 0.18f);
    float _gustSeed;
    const float WindSpeed = 560f;  // px/s at 1080p in a full gust (near flakes go ~1.4x, far ~0.4x)

    CastFrame _f;

    public FrostEffect() : base(DebuffKind.Frost, "Frostbite / Deep Freeze",
        "Icy blue creeps in from the edges.",
        3, new Dictionary<string, float> { ["Frostbite"] = 0.55f, ["Deep Freeze"] = 1.0f },
        keywords: ["frost", "frozen", "freezing", "chill", "icy", "ice"])
    {
        _mistPos = seed =>
        {
            var spots = _field.MistSpots;
            if (spots.Length == 0) return _f.Size * 0.5f;
            var jitter = new Vector2(HashRange(seed + 7, -40f, 40f), HashRange(seed + 8, -40f, 40f));
            return spots[(int)((uint)seed % (uint)spots.Length)] + jitter * _f.Px;
        };
        // Rises a little and is carried downwind.
        _mistVel = seed => (new Vector2(HashRange(seed + 3, -7f, 7f), HashRange(seed + 4, -16f, -4f))
                            + _windDir * HashRange(seed + 9, 22f, 52f)) * _f.Px;
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;

        // Fresh application (or a resized screen): lay out a new freeze.
        if (f.Fresh || f.Resized)
        {
            _field.Build(f.Seed, f.Size);
            _mist.Clear();

            int seed = f.Seed;
            _windDir = Vector2.Normalize(new(Sign(seed + 21), 0.18f));
            _gustSeed = Hash01(seed + 22) * Tau;
            int flakes = Math.Clamp((int)(380f * Sqrt(f.Size.X * f.Size.Y / (1920f * 1080f))), 200, 560);
            _snow.Build(flakes, seed + 23, f.Size);
        }

        float thaw = Min(1f, f.Alpha);  // the front retreats as the effect fades out
        float prog = FrostField.ProgressAt(f.Age) * Pow(thaw, 0.6f);

        _field.Age = f.Age;
        _field.Progress = prog;
        _field.Alpha = f.Alpha;

        // the cover and the intro flash
        scene.AddRegion(new RegionPrimitive
        {
            Min = Vector2.Zero, Max = f.Size,
            Bottom = true,  // marks it an edge region -> the "Frost cover" slot
            Alpha = 1f,
            ColorOverride = f.Color,
            State = _field,
        });

        float introFlash = f.Age < 0.30f ? Exp(-f.Age / 0.07f) : 0f;
        if (introFlash > 0.01f)
        {
            scene.AddRegion(new RegionPrimitive
            {
                Min = Vector2.Zero, Max = f.Size,
                Tint = Flash,
                Alpha = introFlash * 0.34f * f.Alpha,
                ColorOverride = f.Color,
            });
        }

        // crystals on the glass (the hero slot)
        foreach (var fl in _field.Flowers)
        {
            float growth = Saturate((f.Age - fl.Start) / 0.9f);
            if (growth <= 0f) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = fl.Pos, Size = fl.Size,
                AgeRatio = growth < 1f ? 0.20f * growth : 0.45f,  // grows in, then holds (no tumble)
                Brightness = f.Alpha * (0.55f + 0.40f * growth),
                Seed = fl.Seed, Role = PrimitiveRole.Snowflake, ColorOverride = f.Color,
            });
        }

        // mist, hanging just inside the front
        if (f.Age > 0.4f && _field.MistSpots.Length > 0)
        {
            _mist.Stream(f.Time, f.Dt, (0.30f, 0.75f), new ParticleSpawn(_mistPos, _mistVel, (3.5f, 5.5f), (70f * f.Px, 140f * f.Px)));
        }
        _mist.Emit(scene, f.Time, new ParticleStyle(PrimitiveRole.Mist, f.Alpha * Saturate(f.Age * 0.6f), f.Color));

        // glints: nucleation flashes first, then the steady twinkle
        foreach (var site in _field.Growth.Sites)
        {
            float t = f.Age - FrostField.AgeFor(site.Delay * 0.9f);
            if (t < 0f || t > 0.8f) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = site.Pos + site.Inward * (14f * f.Px), Size = 78f * f.Px,
                Brightness = f.Alpha * Exp(-t / 0.20f),
                Seed = (int)(site.Pos.X * 7f + site.Pos.Y), Role = PrimitiveRole.Glint, ColorOverride = f.Color,
            });
        }
        foreach (var g in _field.Glints)
        {
            float since = f.Age - g.Start;
            if (since < 0f) continue;
            float twinkle = Pow(Max(0f, Sin(f.Age * g.Rate * 6.2832f + g.Phase)), g.Sharp);
            float born = since < 0.3f ? 0.9f * (1f - since / 0.3f) : 0f;  // a flash as the ice forms under it
            float inten = Max(twinkle, born);
            if (inten < 0.06f) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = g.Pos, Size = g.Size, Brightness = f.Alpha * inten,
                Seed = g.Seed, Role = PrimitiveRole.Glint, ColorOverride = f.Color,
            });
        }

        // wind and snow: builds as the glass freezes, drops away as it thaws; gusts streak the flakes
        float gust = WindField.Gust(f.Age, _gustSeed);
        float build = Saturate((f.Age - 0.4f) / 3.5f);
        float density = build * Pow(thaw, 0.6f) * (0.70f + 0.30f * gust);
        _snow.Update(f.Time, f.Dt, f.Size, f.Px, _windDir * (WindSpeed * f.Px), gust);
        // Snow is white by nature, so it takes the override's hue but stays pale (see IceColor.Pastel).
        _snow.Emit(scene, f.Size, f.Px, PrimitiveRole.Snow, density, brightness: f.Alpha * (0.80f + 0.20f * gust), IceColor.Pastel(f.Color));
    }
}

/// Everything RegionFrost draws for one cast (built by FrostEffect, passed via RegionPrimitive.State).
internal sealed class FrostField : IRegionState
{
    public readonly ScreenGrowth Growth = new();

    // per-cast layout of the things that sit on the frost, all placed from the arrival field

    /// A static six-fold crystal on the glass.
    public readonly record struct Flower(Vector2 Pos, float Size, float Start, int Seed);

    /// A facet that catches the light now and then.
    public readonly record struct Glint(Vector2 Pos, float Size, float Start, float Phase, float Rate, float Sharp, int Seed);

    public Flower[] Flowers { get; private set; } = [];
    public Glint[]  Glints  { get; private set; } = [];

    /// Spots just behind the ice front where condensation hangs.
    public Vector2[] MistSpots { get; private set; } = [];

    // animated each frame by the effect
    public float Age;  // seconds since the cast began
    public float Progress;  // how far the ice front has come, in ScreenGrowth arrival units
    public float Alpha;  // overall opacity including fades

    // The GPU film: a fern-frost picture grown once per freeze (off the render thread in game) and revealed by Progress.
    FrostBake? _film;
    System.Threading.Tasks.Task<FrostBake>? _growing;
    int _seed;
    Vector2 _size;

    public FrostBake? Film(FxBatch fx)
    {
        int w = (int)_size.X, h = (int)_size.Y, seed = _seed;
        if (_film != null) return _film;
        if (fx.BakeNow) return _film = new FrostBake(w, h, seed);
        _growing ??= System.Threading.Tasks.Task.Run(() => new FrostBake(w, h, seed));
        if (!_growing.IsCompletedSuccessfully) return null;
        return _film = _growing.Result;
    }

    /// How far the ice front has come, in arrival units: a fast sweep, then a slow creep.
    public static float ProgressAt(float age)
    {
        float sweep = 1f - Exp(-Max(0f, age - 0.05f) / 1.5f);
        float creep = 1f - Exp(-age / 9f);
        return 0.95f * sweep + 0.30f * creep;
    }

    /// Roughly the inverse of ProgressAt: when does the front reach arrival?
    public static float AgeFor(float arrival)
    {
        float k = arrival > 0f ? Min(arrival / 0.95f, 0.93f) : 0f;  // NaN or negative -> 0
        return 0.05f - 1.5f * Log(1f - k);
    }

    public void Build(int seed, Vector2 size)
    {
        _seed = seed; _size = size; _film = null; _growing = null;
        Growth.Build(seed, size, new ScreenGrowth.Settings(Depth: 0.30f, SpreadRate: 0.55f, DepthWeight: 0.75f, Warp: 0.85f, Sites: 8));

        float ss = Max(1f, Min(size.X, size.Y));
        BuildDecor(seed, size, ss);
    }

    void BuildDecor(int seed, Vector2 size, float ss)
    {
        float px = ss / 1080f;

        // Crystals on the glass, spaced apart so they don't pile up.
        var flowers = new List<Flower>(24);
        for (int i = 0; i < 400 && flowers.Count < 14; i++)
        {
            var at = new Vector2(Hash01(seed + 12000 + i * 3) * size.X, Hash01(seed + 12001 + i * 3) * size.Y);
            float a = Growth.ArrivalAt(at.X, at.Y);
            if (a < 0.14f || a > 0.80f) continue;
            bool crowded = false;
            foreach (var f in flowers) if (Vector2.DistanceSquared(f.Pos, at) < Pow(150f * px, 2f)) { crowded = true; break; }
            if (crowded) continue;
            flowers.Add(new(at, (15f + 20f * Hash01(seed + 12002 + i * 3)) * px, AgeFor(a * 0.9f) + 0.25f + 0.6f * Hash01(seed + 12003 + i), seed + 12004 + i));
        }
        Flowers = flowers.ToArray();

        // Glints scattered over the frost, denser where it is thicker.
        var glints = new List<Glint>(160);
        for (int i = 0; i < 1400 && glints.Count < 150; i++)
        {
            var at = new Vector2(Hash01(seed + 13000 + i * 3) * size.X, Hash01(seed + 13001 + i * 3) * size.Y);
            float a = Growth.ArrivalAt(at.X, at.Y);
            if (a > 1.0f || Hash01(seed + 13002 + i * 3) > Pow(1.05f - a, 1.2f)) continue;
            glints.Add(new(at, (10f + 14f * Hash01(seed + 13003 + i)) * px, AgeFor(a * 0.95f) + 0.2f,
                                 Hash01(seed + 13004 + i) * 6.28f, 0.35f + 0.9f * Hash01(seed + 13005 + i),
                                 5f + 9f * Hash01(seed + 13006 + i), seed + 13007 + i));
        }
        Glints = glints.ToArray();

        // Mist hangs just inside the front, where the glass is still fogging.
        var mist = new List<Vector2>(32);
        for (int i = 0; i < 300 && mist.Count < 24; i++)
        {
            var at = new Vector2(Hash01(seed + 14000 + i * 2) * size.X, Hash01(seed + 14001 + i * 2) * size.Y);
            float a = Growth.ArrivalAt(at.X, at.Y);
            if (a >= 0.35f && a <= 0.95f) mist.Add(at);
        }
        MistSpots = mist.ToArray();
    }
}

/// A fixed pool of wrapping flakes blown by gusting wind: steady density, constant cost, no allocation after Build.
internal sealed class WindField
{
    struct Flake
    {
        public Vector2 Pos, Vel;
        public float Depth;  // 0 far .. 1 near
        public float Phase;
        public int Seed;
    }

    Flake[] _flakes = [];

    /// Lays out count flakes across the screen. Reuses the array when the count is unchanged.
    public void Build(int count, int seed, Vector2 size)
    {
        count = Math.Max(0, count);
        if (_flakes.Length != count) _flakes = new Flake[count];

        for (int i = 0; i < count; i++)
        {
            int s = seed + i * 7919;
            _flakes[i] = new()
            {
                Pos = new(Hash01(s + 2) * size.X, Hash01(s + 3) * size.Y),
                Depth = Pow(Hash01(s + 1), 1.7f),  // far flakes outnumber near ones
                Phase = Hash01(s + 4) * Tau,
                Seed = s,
            };
        }
    }

    /// Gust strength 0..1 (three incommensurate waves, squashed into lulls and gales).
    public static float Gust(float time, float seed)
    {
        float g = 0.62f
                + 0.26f * Sin(time * 0.29f + seed)
                + 0.17f * Sin(time * 0.71f + seed * 1.9f)
                + 0.09f * Sin(time * 1.70f + seed * 3.7f);
        return Smooth(g);
    }

    /// Advances every flake; wind is px/s at full gust (screen-scaled), gust 0..1, px scales settling and eddy motion.
    public void Update(float time, float dt, Vector2 size, float px, Vector2 wind, float gust)
    {
        if (_flakes.Length == 0 || dt <= 0f) return;

        float margin = 48f * px;
        float w = size.X + 2f * margin, h = size.Y + 2f * margin;
        Vector2 drive = wind * (0.30f + 0.70f * gust);  // a lull still drifts

        for (int i = 0; i < _flakes.Length; i++)
        {
            ref Flake f = ref _flakes[i];
            float d = f.Depth;
            float flutter = Sin(time * (1.3f + 1.4f * d) + f.Phase);

            Vector2 v = drive * (0.40f + 1.00f * d) * (1f + 0.10f * flutter);  // parallax: near is fast
            v.Y += (18f + 46f * d) * px * (1f + 0.5f * flutter);  // settling, with a flutter
            v.Y += Sin(time * 2.1f + f.Phase * 3.1f) * (26f + 70f * d) * px * gust;

            f.Vel = v;
            f.Pos += v * dt;
            f.Pos.X = Wrap(f.Pos.X + margin, w) - margin;
            f.Pos.Y = Wrap(f.Pos.Y + margin, h) - margin;
        }
    }

    /// Pushes flakes into the scene; density (0..1) is the fraction out, the last fading in.
    public void Emit(EffectScene scene, Vector2 size, float px, PrimitiveRole role, float density,
                     float brightness, Vector4? colorOverride)
    {
        float active = Saturate(density) * _flakes.Length;
        int n = Math.Min(_flakes.Length, (int)Ceiling(active));
        float cull = 40f * px;

        for (int i = 0; i < n; i++)
        {
            ref readonly Flake f = ref _flakes[i];
            if (f.Pos.X < -cull || f.Pos.X > size.X + cull || f.Pos.Y < -cull || f.Pos.Y > size.Y + cull) continue;

            float d = f.Depth;
            float on = Saturate(active - i);
            float flakeSize = (1.3f + 5.2f * d) * (0.85f + 0.30f * Hash01(f.Seed + 5)) * px;

            scene.AddParticle(new ParticlePrimitive
            {
                Position = f.Pos,
                Velocity = f.Vel,
                AgeRatio = 0.5f,  // the steady middle of a particle's life: full size
                Size = flakeSize,
                Brightness = brightness * on * (0.60f + 0.40f * d),
                Seed = f.Seed,
                Role = role,
                ColorOverride = colorOverride,
            });
        }
    }
}

/// The frost: a GPU-baked milky coating revealed by the edge-growth field.
internal sealed class RegionFrost : RegionMaterial<FrostField>
{
    public override string Name => "region.frost-cover";

    protected override void Draw(FrostField f, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha * f.Alpha;
        if (a <= 0.002f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;
        if (f.Film(fx) is { } film)
            fx.FrostFilm(film, f.Progress * 0.97f, a, f.Age, WithAlpha(IceColor.Cold, 1f));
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
