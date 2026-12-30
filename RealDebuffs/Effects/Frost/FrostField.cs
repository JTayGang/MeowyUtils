namespace RealDebuffs.Effects;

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
    public bool OverWorld;  // lies over the snow and ice in the world, and blurs them rather than the bare picture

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
