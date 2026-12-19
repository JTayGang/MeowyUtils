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
        _field.Fog = prog * 1.35f + 0.08f;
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
    public readonly Dendrite Ferns = new();

    /// Static per-vertex mottling (0..1): frost is never an even coat.
    public float[] Mottle = [];

    /// Static per-vertex cold rim (1 at the screen border, falling smoothly to 0 inward).
    public float[] Rim = [];

    /// Static per-vertex thinning toward the middle of the glass (1 near the borders, 0 deep inside).
    public float[] Cap = [];

    /// Haze vertex colors, laid out like Growth.Positions; rebuilt only when they would change.
    public uint[] Haze = [];

    /// Overall opacity and clock time the haze was last built at (see RegionFrost).
    public float HazeAlpha, HazeTime = float.NegativeInfinity;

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
    public float Fog;  // how far the condensation has come (leads Progress)
    public float Alpha;  // overall opacity including fades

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
        Growth.Build(seed, size, new ScreenGrowth.Settings(Depth: 0.30f, SpreadRate: 0.55f, DepthWeight: 0.75f, Warp: 0.85f, Sites: 8));

        int nv = (Growth.Cols + 1) * (Growth.Rows + 1);
        if (Mottle.Length != nv)
        {
            Mottle = new float[nv];
            Rim = new float[nv];
            Cap = new float[nv];
            Haze = new uint[nv];
        }
        HazeTime = float.NegativeInfinity;  // a rebuilt field must rebuild its haze

        float ss = Max(1f, Min(size.X, size.Y));
        float off = (seed & 255) * 2.3f;
        for (int i = 0; i < nv; i++)
        {
            var p = Growth.Positions[i];
            // Two octaves at wavelength >= ~5 cells: finer shows as blocks on a 20 px grid (the ferns carry fine detail).
            float n = Noise.Fbm(p.X / ss * 7f + off, p.Y / ss * 7f - off, 2);
            Mottle[i] = Saturate(0.5f + 0.5f * n * 1.1f);
            Cap[i] = 1f - Smooth((Growth.Arrival[i] - 0.25f) / 0.80f);

            float dEdge = Min(Min(p.X, size.X - p.X), Min(p.Y, size.Y - p.Y)) / ss;
            float k = 1f - Saturate(dEdge / 0.20f);
            Rim[i] = k * k;
        }

        BuildFerns(seed, size, ss);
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

    void BuildFerns(int seed, Vector2 size, float ss)
    {
        float px = ss / 1080f;
        Ferns.Clear(size);

        // Three scales of the same shape. Frost is overlapping crystals of every size, not a few big ferns.
        var big   = new Dendrite.FernStyle(StemPieces: 6, Pairs: 12, BranchAngle: 0.85f, BranchLength: 0.22f, Twigs: 2, TwigLength: 0.36f, Curl: 0.55f, Duration: 1.7f);
        var mid   = new Dendrite.FernStyle(StemPieces: 4, Pairs: 8, BranchAngle: 0.85f, BranchLength: 0.24f, Twigs: 2, TwigLength: 0.36f, Curl: 0.65f, Duration: 1.1f);
        var small = new Dendrite.FernStyle(StemPieces: 3, Pairs: 6, BranchAngle: 0.90f, BranchLength: 0.26f, Twigs: 1, TwigLength: 0.34f, Curl: 0.70f, Duration: 0.8f);

        // Big ferns: one fanning in from each nucleation point, plus some along the border.
        int n = 0;
        foreach (var site in Growth.Sites)
        {
            float baseAng = Atan2(site.Inward.Y, site.Inward.X);
            GrowFrom(site.Pos, baseAng + (Hash01(seed + 600 + n) - 0.5f) * 0.9f, seed + 700 + n * 31, big, px, ss, 1f);
            n++;
        }

        BorderRoots(seed + 1000, size, 520f * px, big, px, ss, 1f);
        BorderRoots(seed + 3000, size, 190f * px, mid, px, ss, 0.42f);

        // Small ferns nucleate wherever the ice has reached and grow away from the border, filling gaps.
        int placed = 0;
        for (int i = 0; i < 700 && placed < 60; i++)
        {
            float x = Hash01(seed + 5000 + i * 3) * size.X;
            float y = Hash01(seed + 5001 + i * 3) * size.Y;
            float a = Growth.ArrivalAt(x, y);
            if (a < 0.04f || a > 0.95f) continue;
            if (Hash01(seed + 5002 + i * 3) > Pow(1f - a, 1.1f)) continue;

            float gx = Growth.ArrivalAt(x + 8f, y) - Growth.ArrivalAt(x - 8f, y);
            float gy = Growth.ArrivalAt(x, y + 8f) - Growth.ArrivalAt(x, y - 8f);
            float ang = Atan2(gy, gx) + (Hash01(seed + 5003 + i) - 0.5f) * 2.2f;
            float len = (0.045f + 0.075f * Hash01(seed + 5004 + i)) * ss;
            Ferns.AddFern(new(x, y), ang, len, AgeFor(a * 0.85f) + 0.25f * Hash01(seed + 5005 + i), 1.3f * px, seed + 6000 + i * 41, small);
            placed++;
        }

        // Fine hairs between everything: texture, not structure.
        int needles = 0;
        for (int i = 0; i < 2400 && needles < 700; i++)
        {
            float x = Hash01(seed + 9000 + i * 3) * size.X;
            float y = Hash01(seed + 9001 + i * 3) * size.Y;
            float a = Growth.ArrivalAt(x, y);
            if (a > 1.0f || Hash01(seed + 9002 + i * 3) > Pow(1.02f - a, 1.4f)) continue;
            Ferns.AddNeedle(new(x, y), Hash01(seed + 9003 + i) * 6.28f, (4f + 9f * Hash01(seed + 9004 + i)) * px,
                            AgeFor(a * 0.9f) + 0.5f * Hash01(seed + 9005 + i), 1f * px, Hash01(seed + 9006 + i) * 6.28f);
            needles++;
        }
    }

    /// Roots spaced about spacing pixels apart along every screen edge, pointing inward.
    void BorderRoots(int seed, Vector2 size, float spacing, in Dendrite.FernStyle style, float px, float ss, float maxLenFrac)
    {
        for (int e = 0; e < 4; e++)
        {
            var edge = (ScreenEdge)e;
            float length = edge is ScreenEdge.Top or ScreenEdge.Bottom ? size.X : size.Y;
            int count = Math.Max(2, (int)Round(length / spacing));
            Vector2 inward = ScreenEdges.Inward(edge);
            float inwardAng = Atan2(inward.Y, inward.X);

            for (int i = 0; i < count; i++)
            {
                int k = e * 64 + i;
                Vector2 pos = ScreenEdges.Anchor(size, edge, (i + Hash01(seed + k)) / count, 0f);
                float jitter = (Hash01(seed + 300 + k) - 0.5f) * 0.9f;
                GrowFrom(pos, inwardAng + jitter, seed + 600 + k * 37, style, px, ss, maxLenFrac);
            }
        }
    }

    void GrowFrom(Vector2 root, float angle, int seed, in Dendrite.FernStyle style, float px, float ss, float maxLenFrac)
    {
        // Run the fern inward until it reaches the final extent of the ice, so its tips meet the front.
        var dir = Dir(angle);
        float len = 0f, max = 0.5f * ss * maxLenFrac;
        while (len < max && Growth.ArrivalAt(root.X + dir.X * len, root.Y + dir.Y * len) < 1.05f) len += 12f * px;
        len = Math.Clamp(len * 1.05f, Min(0.08f * ss, max), max);

        float start = AgeFor(Growth.ArrivalAt(root.X + dir.X * 24f * px, root.Y + dir.Y * 24f * px) * 0.8f);
        Ferns.AddFern(root, angle, len, start, 1.7f * px, seed, style);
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

/// Branching growing lines (frost fern, lightning, roots): built once, Draw(age) shows what has grown.
internal sealed class Dendrite
{
    /// Shape and pace of one fern.
    public readonly record struct FernStyle(
        int StemPieces,  // line pieces the stem is split into (more = smoother curve)
        int Pairs,  // side-branch pairs along the stem
        float BranchAngle,  // radians between stem and branch
        float BranchLength,  // branch length as a fraction of stem length (at its fullest)
        int Twigs,  // twigs per branch
        float TwigLength,  // twig length as a fraction of its branch
        float Curl,  // random bend per stem piece, radians
        float Duration);  // seconds for the stem to reach full length

    const int MaxChainPoints = 8;

    /// Number of chains (polylines).
    public int Count { get; private set; }

    /// Total line segments across all chains: the number that drives draw cost.

    // Flat arrays: points (x, y, arrival time, strip normal) and per-chain metadata
    float[] _px = new float[4096], _py = new float[4096], _pt = new float[4096];
    Vector2[] _nm = new Vector2[4096];
    int _pn;
    int[] _start = new int[1024];
    byte[] _len = new byte[1024], _gen = new byte[1024];
    float[] _width = new float[1024], _sinP = new float[1024], _cosP = new float[1024];
    Vector2 _min, _max;

    public void Clear(Vector2 bounds)
    {
        Count = 0;
        _pn = 0;
        _min = new(-48f, -48f);
        _max = bounds + new Vector2(48f, 48f);
    }

    static Vector2 Dir(float a) => new(Cos(a), Sin(a));

    /// Adds a polyline that starts growing at t0 and extends at speed px/s.
    public void AddChain(ReadOnlySpan<Vector2> pts, float t0, float speed, float width, byte gen, float phase)
    {
        int n = Math.Min(pts.Length, MaxChainPoints);
        if (n < 2) return;

        // Anything that never comes near the screen would only cost draw calls.
        bool left = true, right = true, above = true, below = true;
        for (int i = 0; i < n; i++)
        {
            left &= pts[i].X < _min.X; right &= pts[i].X > _max.X;
            above &= pts[i].Y < _min.Y; below &= pts[i].Y > _max.Y;
        }
        if (left || right || above || below) return;

        if (Count == _start.Length)
        {
            int c = Count * 2;
            Array.Resize(ref _start, c); Array.Resize(ref _len, c); Array.Resize(ref _gen, c);
            Array.Resize(ref _width, c); Array.Resize(ref _sinP, c); Array.Resize(ref _cosP, c);
        }
        if (_pn + n > _px.Length)
        {
            int c = _px.Length * 2;
            Array.Resize(ref _px, c); Array.Resize(ref _py, c); Array.Resize(ref _pt, c); Array.Resize(ref _nm, c);
        }

        int k = Count++;
        _start[k] = _pn; _len[k] = (byte)n; _gen[k] = gen; _width[k] = width;
        _sinP[k] = Sin(phase); _cosP[k] = Cos(phase);
        Span<Vector2> nrm = stackalloc Vector2[MaxChainPoints];
        MeshBuilder.MiterNormals(pts[..n], nrm);
        float t = t0, invSpeed = 1f / Max(1f, speed);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) t += Vector2.Distance(pts[i], pts[i - 1]) * invSpeed;
            _px[_pn] = pts[i].X; _py[_pn] = pts[i].Y; _pt[_pn] = t; _nm[_pn] = nrm[i];
            _pn++;
        }
    }

    /// A single short hair at at; cheap texture for the area between the ferns.
    public void AddNeedle(Vector2 at, float angle, float length, float t0, float width, float phase)
    {
        Span<Vector2> p = stackalloc Vector2[2];
        p[0] = at;
        p[1] = at + Dir(angle) * length;
        AddChain(p, t0, length / 0.25f, width, 3, phase);
    }

    /// Grows a fern from root heading along angle for length pixels, starting at t0 seconds.
    public void AddFern(Vector2 root, float angle, float length, float t0, float width, int seed, in FernStyle st)
    {
        int pieces = Math.Clamp(st.StemPieces, 2, MaxChainPoints - 1);
        Span<Vector2> p = stackalloc Vector2[pieces + 1];
        Span<float> tt = stackalloc float[pieces + 1];
        Span<float> ang = stackalloc float[pieces];

        float speed = length / Max(0.1f, st.Duration);
        float pieceLen = length / pieces;
        p[0] = root;
        tt[0] = t0;
        float a = angle;
        for (int i = 0; i < pieces; i++)
        {
            a += (Hash01(seed + i * 3) - 0.5f) * st.Curl;
            ang[i] = a;
            float len = pieceLen * (0.9f + 0.2f * Hash01(seed + i * 3 + 1));
            p[i + 1] = p[i] + Dir(a) * len;
            tt[i + 1] = tt[i] + len / speed;
        }
        AddChain(p, t0, speed, width, 0, Hash01(seed) * 6.28f);

        // Side branches in pairs along the stem, longest around the lower-middle and tapering to the tip.
        for (int k = 0; k < st.Pairs; k++)
        {
            float s = (k + 0.7f) / (st.Pairs + 0.4f);  // 0..1 along the stem
            float f = s * pieces;
            int pi = Math.Min(pieces - 1, (int)f);
            float u = f - pi;
            Vector2 pos = p[pi] + (p[pi + 1] - p[pi]) * u;
            float tAttach = Lerp(tt[pi], tt[pi + 1], u);
            float stemAng = ang[pi];

            float profile = Pow(1f - s, 0.85f) * (0.55f + 0.45f * Sin(Min(1f, s * 2.4f) * 1.5708f));
            for (int side = -1; side <= 1; side += 2)
            {
                int bs = seed + 1000 + k * 17 + (side + 1) * 5;
                float blen = length * st.BranchLength * profile * (0.75f + 0.5f * Hash01(bs));
                if (blen < 6f) continue;
                float bang = stemAng + side * st.BranchAngle * (0.9f + 0.2f * Hash01(bs + 1));
                AddBranch(pos, bang, blen, tAttach + 0.04f, width * 0.62f, side, bs, st, speed * 0.85f);
            }
        }
    }

    void AddBranch(Vector2 start, float angle, float length, float t0, float width, int side, int seed, in FernStyle st, float speed)
    {
        const int Pieces = 2;
        Span<Vector2> p = stackalloc Vector2[Pieces + 1];
        Span<float> tt = stackalloc float[Pieces + 1];
        float pieceLen = length / Pieces;
        p[0] = start;
        tt[0] = t0;
        float a = angle;
        Span<float> ang = stackalloc float[Pieces];
        for (int i = 0; i < Pieces; i++)
        {
            // Branches curve back toward the direction the stem is growing: the feathery look.
            a -= side * 0.26f;
            ang[i] = a;
            p[i + 1] = p[i] + Dir(a) * pieceLen;
            tt[i + 1] = tt[i] + pieceLen / speed;
        }
        AddChain(p, t0, speed, width, 1, Hash01(seed) * 6.28f);

        // Twigs, alternating sides, spread along the branch and shortening toward its tip.
        Span<Vector2> tw = stackalloc Vector2[2];
        for (int k = 0; k < st.Twigs; k++)
        {
            float s = (k + 0.5f) / st.Twigs;
            float f = s * Pieces;
            int pi = Math.Min(Pieces - 1, (int)f);
            float u = f - pi;
            Vector2 tp = p[pi] + (p[pi + 1] - p[pi]) * u;
            float tlen = length * st.TwigLength * (1f - 0.55f * s) * (0.7f + 0.6f * Hash01(seed + 50 + k));
            if (tlen < 3f) continue;
            int ts = seed + 70 + k * 3;
            float tdir = (k & 1) == 0 ? 1f : -1f;
            float tang = ang[pi] + tdir * (0.85f + 0.3f * Hash01(ts)) - side * 0.12f;
            tw[0] = tp;
            tw[1] = tp + Dir(tang) * tlen;
            AddChain(tw, Lerp(tt[pi], tt[pi + 1], u) + 0.02f, speed * 0.8f, width * 0.6f, 2, Hash01(ts + 2) * 6.28f);
        }
    }

    /// Chain drawing: shifted shadow, wide faint Body, bright core (colours via WithAlpha, so overrides apply).
    public readonly record struct DrawStyle(
        Palette Core, uint Shadow, Vector2 ShadowOffset, float ShadowAlpha,
        uint Body, float BodyAlpha, float WidthScale, float Alpha, float Time);

    /// Deepest generation that gets a shadow underlay (0 = stems, 1 = branches); 0 saves about a fifth of the geometry.
    const int ShadowMaxGen = 1;

    const int ShimmerSteps = 16;
    static readonly Vector3[] CoreRgb = new Vector3[4 * (ShimmerSteps + 1)];

    /// Packs everything grown by age seconds as three GPU ribbons (shadow, body, crystal) of fibres in the batch's under picture, in the layer order the mesh had; a null or not-ready batch draws nothing.
    public void Draw(ImDrawListPtr dl, GpuBatch? gpu, float age, in DrawStyle st)
    {
        if (st.Alpha <= 0.002f || gpu is not { Ready: true }) return;

        var b = gpu.Under;
        var spec = new GpuBatch.RibbonSpec { Style = GpuBatch.RibbonFibre, Group = -1, Alpha = 1f };  // the ice's own tint is applied here, not by the GPU's recolour
        static Vector3 Rgb(uint c) => CoatDraw.Rgb(WithAlpha(c, 1f));
        Span<Vector2> buf = stackalloc Vector2[MaxChainPoints];
        Span<Vector2> nrm = stackalloc Vector2[MaxChainPoints];
        Span<float> hw = stackalloc float[MaxChainPoints];
        float px = st.WidthScale;
        bool any = false;

        // Layer 1: shadow under stems and branches gives the crystals relief.
        if (st.ShadowAlpha > 0.002f && b.BeginRibbon(spec))
        {
            float a = st.ShadowAlpha * st.Alpha; Vector3 shadow = Rgb(st.Shadow);
            for (int c = 0; c < Count; c++)
            {
                if (_gen[c] > ShadowMaxGen) continue;
                int n = Visible(c, age, buf, nrm, out _);
                if (n < 2) continue;
                for (int i = 0; i < n; i++) buf[i] += st.ShadowOffset;
                Taper(hw, n, _width[c] * px * 0.95f + 1.3f * px, 0.55f);
                Tent(b, buf, nrm, hw, n, shadow, a);
            }
            b.EndRibbon(); any = true;
        }

        // Layer 2: the milky body around stems and branches.
        if (st.BodyAlpha > 0.002f && b.BeginRibbon(spec))
        {
            float a0 = st.BodyAlpha * st.Alpha, a1 = st.BodyAlpha * 0.8f * st.Alpha; Vector3 body = Rgb(st.Body);
            for (int c = 0; c < Count; c++)
            {
                if (_gen[c] > 1) continue;
                int n = Visible(c, age, buf, nrm, out _);
                if (n < 2) continue;
                float w = _width[c] * px;
                Taper(hw, n, Max(1.1f * px, w * 1.5f) + (1.4f + w * 0.8f) * px, 0.45f);
                Tent(b, buf, nrm, hw, n, body, _gen[c] == 0 ? a0 : a1);
            }
            b.EndRibbon(); any = true;
        }

        // Layer 3: the crystal itself - bright and thin, brightest while it is still growing.
        for (int g = 0; g < 4; g++)
            for (int k = 0; k <= ShimmerSteps; k++)
                CoreRgb[g * (ShimmerSteps + 1) + k] = Rgb(st.Core.Sample(0.55f + 0.45f * (0.6f + 0.4f * k / ShimmerSteps)));
        // sin(t*1.3 + phase) from the chain's stored sin/cos: two multiplies instead of a sin per chain.
        float sinT = Sin(st.Time * 1.3f), cosT = Cos(st.Time * 1.3f);

        if (b.BeginRibbon(spec))
        {
            for (int c = 0; c < Count; c++)
            {
                int n = Visible(c, age, buf, nrm, out bool growing);
                if (n < 2) continue;

                int step = ShimmerSteps;  // growing chains are at full brightness
                if (!growing)
                {
                    float shimmer = 0.80f + 0.20f * (sinT * _cosP[c] + cosT * _sinP[c]);
                    step = Math.Clamp((int)((shimmer - 0.6f) * (ShimmerSteps / 0.4f) + 0.5f), 0, ShimmerSteps);
                }
                int gen = _gen[c];
                Vector3 col = CoreRgb[gen * (ShimmerSteps + 1) + step];
                float a = (gen == 0 ? 0.95f : (gen == 1 ? 0.85f : (gen == 2 ? 0.65f : 0.45f))) * st.Alpha;
                float half = Max(0.5f, _width[c] * px * 0.5f);

                if (n == 2 && gen >= 2)
                {
                    // A twig or needle: one tapering spike.
                    Vector2 d = buf[1] - buf[0]; float len = d.Length();
                    if (len < 1e-3f) continue;
                    Vector2 perp = new Vector2(-d.Y, d.X) / len;
                    b.AddRibbonRow(new GpuBatch.RibbonRow { P = buf[0], D = perp, Skirt = half + 0.55f, Alpha = a, C0 = col });
                    b.AddRibbonRow(new GpuBatch.RibbonRow { P = buf[1], D = perp, Alpha = a * 0.6f, C0 = col, Gap = true });
                }
                else if (gen == 0)
                {
                    Taper(hw, n, half, 0.5f);
                    Fibre(b, buf, nrm, hw, n, 0.8f, col, a, flat: true);  // the stem is thick enough to need a flat core
                }
                else
                {
                    Taper(hw, n, half + 0.55f, 0.55f);
                    Tent(b, buf, nrm, hw, n, col, a);
                }
            }
            b.EndRibbon(); any = true;
        }
        if (any) gpu.PlaceUnderOnce(dl);
    }

    /// A soft strip: alpha falling linearly from the strand to nothing reach px either side.
    static void Tent(GpuBatch b, ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> nrm, ReadOnlySpan<float> reach, int n, Vector3 rgb, float a) => Fibre(b, pts, nrm, reach, n, 0f, rgb, a, flat: false);

    // One chain as rows of a fibre ribbon: a flat core of half-width hw (or none) and a skirt that fades out over `feather` (or over hw, for a tent).
    static void Fibre(GpuBatch b, ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> nrm, ReadOnlySpan<float> hw, int n, float feather, Vector3 rgb, float a, bool flat)
    {
        if (a < 0.004f) return;
        for (int i = 0; i < n; i++)
        {
            float nl = nrm[i].Length(), w = Max(0f, hw[i]) * nl;
            Vector2 d = nl > 1e-6f ? nrm[i] / nl : Vector2.UnitX;
            b.AddRibbonRow(new GpuBatch.RibbonRow
            {
                P = pts[i], D = d, Wl = flat ? w : 0f, Wr = flat ? w : 0f, Skirt = flat ? feather : w,
                Alpha = a, C0 = rgb, Gap = i == n - 1,   // the chain ends here: no strip to the next chain's first row
            });
        }
    }

    /// Half-widths easing from root at the first point to root * tipFraction at the last.
    static void Taper(Span<float> hw, int n, float root, float tipFraction)
    {
        float inv = n > 1 ? 1f / (n - 1) : 0f;
        for (int i = 0; i < n; i++) hw[i] = root * (1f - (1f - tipFraction) * (i * inv));
    }

    /// Copies the grown part of chain c (positions and strip normals) into the buffers; returns the point count.
    int Visible(int c, float age, Span<Vector2> buf, Span<Vector2> nrm, out bool growing)
    {
        growing = false;
        int off = _start[c], n = _len[c];
        if (!(age > _pt[off])) return 0;  // also rejects a NaN start time

        int k = 0;
        while (k < n && age >= _pt[off + k])
        {
            buf[k] = new(_px[off + k], _py[off + k]);
            nrm[k] = _nm[off + k];
            k++;
        }
        if (k < n)
        {
            float t0 = _pt[off + k - 1], t1 = _pt[off + k];
            float u = t1 > t0 ? (age - t0) / (t1 - t0) : 1f;
            var a = buf[k - 1];
            buf[k] = a + (new Vector2(_px[off + k], _py[off + k]) - a) * u;
            nrm[k] = _nm[off + k];
            growing = true;
            return k + 1;
        }
        return k;
    }
}

/// The frost: a milky coating creeping in from the edges, one sparse vertex mesh over a FrostField.
internal sealed class RegionFrost : RegionMaterial<FrostField>
{
    public override string Name => "region.frost-cover";

    // look
    const float FilmAlpha = 0.05f;  // the thin film that coats even the middle of the glass
    const float IceAlpha  = 0.80f;  // extra opacity of thick ice
    const float SettleAge = 8f;  // front has all but stopped; haze rebuilds only occasionally
    const float HazeRefresh = 0.12f;  // seconds between rebuilds once settled (also the colour-override lag)

    protected override void Draw(ImDrawListPtr dl, FrostField f, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha * f.Alpha;
        if (a <= 0.002f) return;

        // Everything looks colder as the glass freezes: one very faint blue wash across the screen.
        float wash = a * 0.07f * Saturate(f.Progress);
        if (wash > 0.003f)
            dl.AddRectFilled(Vector2.Zero, new(ctx.ScreenW, ctx.ScreenH), WithAlpha(DrawHelpers.Pack(0.45f, 0.65f, 0.95f), wash));

        DrawHaze(dl, f, a, ctx);

        var style = new Dendrite.DrawStyle(
            IceColor.Crystal,
            Shadow: DrawHelpers.Pack(0.07f, 0.17f, 0.36f),
            ShadowOffset: StudioLighting.ShadowDirection * (1.3f * ctx.ScreenScale * StudioLighting.ShadowStrength),
            ShadowAlpha: 0.22f * StudioLighting.ShadowStrength,
            Body: IceColor.Pack(0.88f, 0.94f, 1.00f), BodyAlpha: 0.20f,
            WidthScale: ctx.ScreenScale, Alpha: a, Time: ctx.Time);
        f.Ferns.Draw(dl, ctx.Gpu, f.Age, style);
    }

    static void DrawHaze(ImDrawListPtr dl, FrostField f, float a, in MaterialContext ctx)
    {
        var g = f.Growth;

        // Once settled the haze barely moves, so it rebuilds a few times a second (or at once on an opacity change).
        bool fresh = f.Age <= SettleAge || a != f.HazeAlpha || Abs(ctx.Time - f.HazeTime) >= HazeRefresh;
        if (fresh)
        {
            BuildHaze(f, a);
            f.HazeAlpha = a;
            f.HazeTime = ctx.Time;
        }

        MeshDraw.SparseGrid(dl, g.Cols, g.Rows, g.Positions, f.Haze, MeshDraw.WhiteUv(ctx.Time));
    }

    static void BuildHaze(FrostField f, float a)
    {
        var g = f.Growth;
        int nv = (g.Cols + 1) * (g.Rows + 1);
        float ice = f.Progress, fog = f.Fog;

        float slam = Exp(-f.Age / 0.45f);  // the border darkens hard at first, then settles
        float rimAlpha = a * (0.30f + 0.45f * slam);
        bool overridden = ColorOverrideActive;  // no override: skip the per-vertex remap entirely

        float[] arrivalArr = g.Arrival, mottle = f.Mottle, rimArr = f.Rim, cap = f.Cap;
        uint[] haze = f.Haze;

        for (int i = 0; i < nv; i++)
        {
            float arrival = arrivalArr[i];
            float mott = mottle[i];
            float rim = rimArr[i];

            // Bottom layer: the cold rim, there from the first frame.
            float cr = 0.09f, cg = 0.20f, cb = 0.42f, ca = rimAlpha * rim;

            // Condensation: a thin cool film that is already on the glass before the ice arrives.
            float fogLead = fog - arrival;
            if (fogLead > 0f)
                Over(ref cr, ref cg, ref cb, ref ca, 0.55f, 0.72f, 0.95f, a * 0.12f * Saturate(fogLead * 1.8f) * (0.7f + 0.3f * mott));

            // Ice: a fairly crisp front, then thickening and whitening behind it.
            float lead = ice - arrival;
            if (lead > 0f)
            {
                // A front soft enough for the grid to show cleanly (a sharper one aliases into steps).
                float edge = Smooth(lead / 0.26f);
                float thick = Saturate(lead / 0.75f);
                // Frost is thickest at the border and thins toward the clear middle: the ferns reach in, the coat doesn't.
                float dens = Saturate(thick * cap[i] * (0.60f + 0.40f * mott) + 0.55f * rim * thick);
                uint c = IceColor.Frost.Sample(0.15f + 0.85f * dens);
                Over(ref cr, ref cg, ref cb, ref ca,
                     (c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f,
                     a * edge * (FilmAlpha + IceAlpha * dens));

                // A faint bright band just behind the front, where the ice is still forming.
                float d = (lead - 0.14f) / 0.12f;
                if (d * d < 6f)
                    Over(ref cr, ref cg, ref cb, ref ca, 0.96f, 0.99f, 1f, a * 0.14f * Exp(-d * d));
            }

            // Vertex colours aren't premultiplied: a transparent vertex must still carry frost-coloured RGB
            if (ca <= 0.002f) { cr = 0.55f; cg = 0.72f; cb = 0.92f; ca = 0f; }
            haze[i] = Pack(cr, cg, cb, ca, overridden);
        }
    }

    /// Opaque colour plus alpha: WithAlpha(Pack(rgb), alpha) minus the override lookup
    static uint Pack(float r, float g, float b, float alpha, bool overridden)
    {
        uint rgb = DrawHelpers.Pack(r, g, b);
        if (overridden) return WithAlpha(IceColor.Tintable(rgb), alpha);
        return (rgb & 0x00FFFFFFu) | AlphaBits(alpha);
    }

    /// Straight-alpha "over": layer (r, g, b, a) on top of the accumulated color.
    static void Over(ref float r, ref float g, ref float b, ref float a, float r2, float g2, float b2, float a2)
    {
        float outA = Lerp(a2, 1f, a);
        if (outA <= 1e-5f) return;
        float k1 = a2 / outA, k0 = 1f - k1;
        r = r2 * k1 + r * k0;
        g = g2 * k1 + g * k0;
        b = b2 * k1 + b * k0;
        a = outA;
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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.3f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.15f, riseFrom: 0.30f, fallStart: 0.80f, floor: 0.10f);
        if (size <= 0.3f) return;

        Vector2 pos = p.DrawPos;

        float speed = p.Velocity.Length();
        float streak = Min(Max(0f, speed - StreakFromSpeed * ctx.ScreenScale) * StreakSeconds, size * 14f);
        if (streak > size * StreakMinSizes)
        {
            DrawComet(dl, pos, p.Velocity / speed, size, streak, alpha, ctx);
            return;
        }

        dl.AddCircleFilled(pos, size * 2.2f, WithAlpha(IceColor.Cold, alpha * 0.22f));
        dl.AddCircleFilled(pos, size,        WithAlpha(IceColor.Core, alpha * 0.92f));

        // Seed-based, so a speck keeps its glint for life.
        if ((p.Seed & 3) == 0)
        {
            float r = size * 2.6f;
            uint glint = WithAlpha(IceColor.Core, alpha * 0.55f);
            dl.AddLine(pos + new Vector2(-r, 0f), pos + new Vector2(r, 0f), glint, 0.7f);
            dl.AddLine(pos + new Vector2(0f, -r), pos + new Vector2(0f, r), glint, 0.7f);
        }
    }

    // A teardrop (bright head, tail fading to nothing) as one fan.
    static void DrawComet(ImDrawListPtr dl, Vector2 pos, Vector2 dir, float size, float streak, float alpha, in MaterialContext ctx)
    {
        Vector2 nrm = new(-dir.Y, dir.X);
        Vector2 mid = pos - dir * (streak * 0.5f);

        uint head = WithAlpha(IceColor.Core, alpha * 0.95f);
        uint side = WithAlpha(IceColor.Core, alpha * 0.80f);
        uint back = WithAlpha(IceColor.Cold, alpha * 0.30f);
        uint end  = WithAlpha(IceColor.Cold, 0f);

        Span<Vector2> rim = stackalloc Vector2[6]
        {
            pos - dir * streak,
            mid - nrm * (size * 0.8f),
            pos - nrm * size,
            pos + dir * size,
            pos + nrm * size,
            mid + nrm * (size * 0.8f),
        };
        Span<uint> rimCol = stackalloc uint[6] { end, back, side, head, side, back };
        MeshDraw.Fan(dl, MeshDraw.WhiteUv(ctx.Time), pos, head, rim, rimCol);
    }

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

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        if (p.Brightness <= 0.005f || p.Size <= 0.5f) return;

        float alpha = p.Brightness * ctx.Alpha;
        if (alpha <= 0.005f) return;

        float size = p.Size * LifeSize(p.AgeRatio, riseEnd: 0.20f, riseFrom: 0.40f, fallStart: 0.75f, floor: 0.10f);
        if (size <= 0.5f) return;

        float rot = (p.Seed & 0xFF) * 0.0246f + p.AgeRatio * 2.2f;
        Vector2 pos = p.DrawPos;

        dl.AddCircleFilled(pos, size * 0.95f, WithAlpha(IceColor.Cold, alpha * 0.08f));
        dl.AddCircleFilled(pos, size * 0.55f, WithAlpha(IceColor.Cold, alpha * 0.12f));

        // Inner hexagon: breaks up the six-spoke silhouette.
        float hexR = size * 0.55f;
        for (int i = 0; i < 6; i++)
        {
            float a1 = rot + i * (PI / 3f);
            float a2 = rot + (i + 1) * (PI / 3f);
            Vector2 v1 = pos + Dir(a1) * hexR;
            Vector2 v2 = pos + Dir(a2) * hexR;
            dl.AddLine(v1, v2, WithAlpha(IceColor.Cold, alpha * 0.18f), 0.7f);
        }

        for (int arm = 0; arm < 6; arm++)
        {
            float ang = rot + arm * (PI / 3f);
            Vector2 dir = Dir(ang);
            Vector2 tip = pos + dir * size;

            dl.AddLine(pos, tip, WithAlpha(IceColor.Cold, alpha * 0.42f), 1.9f);
            dl.AddLine(pos, tip, WithAlpha(Frosted, alpha * 0.90f), 0.9f);

            for (int b = 0; b < 3; b++)
            {
                Vector2 at = Vector2.Lerp(pos, tip, 0.32f + 0.22f * b);
                float branchLen = size * (0.30f - 0.06f * b);

                for (int side = -1; side <= 1; side += 2)
                {
                    float bang = ang + side * 1.0f;
                    Vector2 btip = at + Dir(bang) * branchLen;
                    dl.AddLine(at, btip, WithAlpha(IceColor.Cold, alpha * 0.28f), 1.2f);
                    dl.AddLine(at, btip, WithAlpha(Frosted, alpha * 0.72f), 0.55f);
                }
            }

            // Forked tip: the detail that reads as snowflake rather than asterisk.
            Vector2 forkBase = pos + dir * (size * 0.92f);
            for (int side = -1; side <= 1; side += 2)
            {
                float fang = ang + side * 0.5f;
                Vector2 ftip = forkBase + Dir(fang) * (size * 0.14f);
                dl.AddLine(forkBase, ftip, WithAlpha(Frosted, alpha * 0.65f), 0.5f);
            }
        }

        dl.AddCircleFilled(pos, Max(0.8f, size * 0.10f), WithAlpha(IceColor.White, alpha * 0.95f));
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

    const int Rays = 8;  // alternating long / short: tip, notch, tip, notch ...

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.01f || p.Size <= 1f) return;

        float inten = Min(1f, k);
        float R = p.Size * (0.30f + 0.70f * Sqrt(inten));
        float rot = Hash01(p.Seed + 1) * PI * 0.5f;
        float squash = 0.55f + 0.30f * Hash01(p.Seed + 2);
        Vector2 c = p.Position;

        uint centerCol = WithAlpha(_white, inten);
        uint notchCol  = WithAlpha(_cold, inten * 0.55f);
        uint tipCol    = WithAlpha(_cold, 0f);

        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);

        // Soft bloom behind the star, so a small glint reads as a flash rather than a scratch.
        Span<float> hr = stackalloc float[1] { R * 0.60f };
        Span<uint> hc = stackalloc uint[1] { WithAlpha(_cold, 0f) };
        MeshDraw.Radial(dl, c, uv, WithAlpha(_cold, inten * 0.50f), 10, hr, hc, rot, squashY: 1f, seed: p.Seed, irregular: 0f);

        Span<Vector2> rim = stackalloc Vector2[Rays * 2];
        Span<uint> rimCol = stackalloc uint[Rays * 2];
        for (int j = 0; j < Rays; j++)
        {
            float ang = rot + j * (Tau / Rays);
            float tipR = (j & 1) == 0 ? R : R * 0.34f * squash;
            float nAng = ang + Tau / Rays * 0.5f;
            rim[j * 2]     = c + Dir(ang) * tipR;
            rim[j * 2 + 1] = c + Dir(nAng) * (R * 0.15f);
            rimCol[j * 2]     = tipCol;
            rimCol[j * 2 + 1] = notchCol;
        }
        MeshDraw.Fan(dl, uv, c, centerCol, rim, rimCol);

        dl.AddCircleFilled(c, Max(0.8f, R * 0.09f), WithAlpha(_white, inten));
    }
}
