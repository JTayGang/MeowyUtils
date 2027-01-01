namespace RealDebuffs.Effects.Framework.Materials;

/// Frost in the world: snow that spreads out from where the character was frozen, and clusters of ice that burst out of it about them.
/// The ice stays where it came up; what is left behind breaks and sinks, and more comes up ahead. A few low crystals close in on the feet
/// of someone who stands still. RegionIcescape draws it.
internal sealed class Icescape : IRegionState
{
    const float Start = 0.35f, SinkSecs = 0.55f;
    const int Surges = 3;

    /// Degrees from straight ahead, yalms away, height of the tallest crystal, crystals. The way ahead is left open. The last ones hug the feet.
    static readonly (float Angle, float Away, float Size, int Count)[] Places =
    [
        (-34f, 4.4f, 1.75f, 8), (37f, 4.7f, 2.05f, 9), (-66f, 3.7f, 1.25f, 7), (69f, 3.6f, 1.40f, 8), (-19f, 7.4f, 1.50f, 7), (22f, 8.2f, 1.80f, 8),
        (-46f, 8.0f, 2.70f, 9), (52f, 7.6f, 2.50f, 9), (-101f, 3.3f, 0.85f, 6), (104f, 3.5f, 0.95f, 6),
        (20f, 0.80f, 0.34f, 5), (95f, 0.72f, 0.42f, 5), (168f, 0.85f, 0.30f, 5), (236f, 0.74f, 0.44f, 5), (305f, 0.82f, 0.36f, 5),
    ];
    const int Feet = 10;    // from here on

    struct Cluster
    {
        public bool On;
        public Vector3 Foot;
        public Vector2 Lean;
        public float Born, Left, Size, Spread, Pace, Behind, Distance;
        public int Seed;
        public float Retry;      // no ground for it: looked for again then
    }

    readonly Cluster[] _ice = new Cluster[Places.Length];
    readonly List<(float Dist, int I)> _order = new(16);
    WorldAura _aura = null!;
    CastFrame _f;
    Vector3 _origin, _root;
    float _since, _still, _gust;
    int _seed, _made;

    /// The wind, fixed in the world for a cast.
    public Vector3 Wind { get; private set; } = Vector3.UnitX;
    /// How much of the cover lies, 0..1.
    public float Depth { get; private set; }
    /// How strong it all is, whatever has melted: the melt takes each part away in its own time, rather than fading the lot.
    float Strength => _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f;
    /// How far a part has melted that starts and is done at these points of the way out.
    public float Melted(float from, float to) => Smooth(Saturate((_f.Leave - from) / (to - from)));

    /// How much of the ground the thaw has bared: patches within the first few seconds, and as many more each second until none is left.
    float Bare => Saturate((_f.Leave - 0.02f) / 0.94f);

    public void Update(in CastFrame f, WorldAura aura, float gust)
    {
        _f = f; _aura = aura; _gust = gust;
        var w = aura.View;
        if (f.Fresh || Vector3.Distance(aura.Root, _root) > 30f)
        {
            _seed = f.Seed; _origin = aura.Root; _since = f.Age; _still = 0f; _made = 0;
            Array.Clear(_ice);
            // it starts out crossing the view
            Vector3 d = w.Right * ((f.Seed & 1) == 0 ? 1f : -1f) - new Vector3(w.Forward.X, 0f, w.Forward.Z) * 0.35f;
            d.Y = 0f;
            Wind = d.LengthSquared() > 1e-4f ? Vector3.Normalize(d) : Vector3.UnitX;
        }
        _root = aura.Root;
        float age = f.Age - _since;
        Depth = (0.25f + 0.75f * Smooth(Saturate(age / 7f))) * Smooth(Saturate(age / 0.8f)) * (1f - 0.5f * f.Leave);
        _still = aura.Velocity.Length() < 0.8f ? _still + f.Dt : 0f;

        Vector3 ahead = aura.Velocity.Length() > 1.5f ? aura.Velocity : w.Forward;
        ahead.Y = 0f;
        ahead = ahead.LengthSquared() > 1e-4f ? Vector3.Normalize(ahead) : Vector3.UnitZ;
        for (int i = 0; i < _ice.Length; i++)
        {
            ref Cluster c = ref _ice[i];
            bool feet = i >= Feet;
            if (!c.On)
            {
                if (f.Leaving || f.Age < c.Retry || feet && _still < 1.2f) continue;
                bool first = c.Seed == 0 && !feet;
                Raise(ref c, i, ahead, f.Age + (first ? Start + 0.20f * i : 0.05f + 0.5f * Hash01(_seed + i * 31 + _made)));
                continue;
            }
            Vector3 d = c.Foot - aura.Root; d.Y = 0f;
            float away = d.Length();
            c.Behind = !feet && aura.Hurry < 0.3f && Vector3.Dot(d, ahead) < -0.6f * away ? c.Behind + f.Dt : 0f;
            if (c.Left == 0f && (feet ? _still <= 0f && away > 0.3f && aura.Velocity.Length() > 1f : aura.Passed(c.Foot, 5.5f) || c.Behind > 1f)) c.Left = f.Age;
            if (c.Left > 0f && (f.Age - c.Left > SinkSecs + 1f || f.Age < c.Born)) c.On = false;
            c.Distance = Vector3.Distance(w.Eye, c.Foot + new Vector3(0f, 0.4f * c.Size, 0f));
        }
    }

    void Raise(ref Cluster c, int i, Vector3 ahead, float born)
    {
        int s = (_seed + i * 7919 + ++_made * 104729) | 1;
        var (angle, away, size, _) = Places[i];
        bool feet = i >= Feet;
        if (Abs(angle) < 40f && !feet) angle += (angle < 0f ? -28f : 28f) * _aura.Hurry;   // out of a runner's way
        float a = Atan2(ahead.X, ahead.Z) - (angle + HashRange(s + 1, -7f, 7f)) * PI / 180f;
        Vector3 off = new Vector3(Sin(a), 0f, Cos(a)) * (away * HashRange(s + 2, 0.92f, 1.12f)), foot = default; float? floor = null;
        for (int k = 0; k < 4 && floor == null; k++) { foot = (feet ? _aura.Root : Vector3.Lerp(_aura.Root, _aura.Ahead(1f), 1f - k / 3f)) + off * (1f - 0.12f * k); floor = _aura.View.Solid(foot, 0.30f * size); }
        if (floor == null) { c.Retry = _f.Age + 0.6f; return; }
        foot.Y = floor.Value;
        Vector2 way = Vector2.Normalize(new(off.X, off.Z)), wind = new(Wind.X, Wind.Z);
        c = new()
        {
            On = true, Foot = foot, Born = born, Seed = s, Size = size * HashRange(s + 3, 0.85f, 1.15f), Spread = HashRange(s + 4, 0.80f, 1.15f), Pace = 1f - 0.4f * _aura.Hurry,
            Lean = feet ? way * -0.5f : way * HashRange(s + 5, 0.1f, 0.7f) + wind * 0.35f,   // away from where it burst, and with the wind; those at the feet reach inward
        };
        c.Distance = Vector3.Distance(_aura.View.Eye, foot);
    }

    static float Heave(in Cluster c, int k) => k == 0 ? 0f : k == 1 ? HashRange(c.Seed + 61, 0.10f, 0.22f) * c.Pace : HashRange(c.Seed + 62, 0.32f, 0.55f) * c.Pace;

    /// It comes in cracks: most of it at once, then a little more, and a little more.
    float Grown(in Cluster c)
    {
        float t = _f.Age - c.Born, g = 0f;
        if (t <= 0f) return 0f;
        for (int k = 0; k < Surges; k++)
        {
            float x = t - Heave(in c, k), share = k == 0 ? 0.55f : k == 1 ? 0.30f : 0.15f;
            if (x > 0f) g += share * (1f - Exp(-x * 22f));
        }
        if (c.Left > 0f) g *= 1f - Smooth(Saturate((_f.Age - c.Left) / SinkSecs));
        return g * (1f - 0.55f * Thawed(in c));   // the rest of it goes in size
    }

    /// The thin ones are gone first, and no two at once.
    float Thawed(in Cluster c)
    {
        float from = HashRange(c.Seed + 71, 0.02f, 0.16f);
        return Melted(from, from + 0.24f + 0.16f * Min(c.Size, 2.6f));
    }

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx || _aura is not { On: true }) return;
        float a = Saturate(Strength * alpha * ctx.Alpha), age = _f.Age - _since, still = 1f - Melted(0f, 0.12f);
        bool tinted = _f.Color.HasValue;
        uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        float reach = 1.6f * age * age + 2f * age + 8f * (1f - Exp(-age / 1.2f));   // soon faster than anyone runs
        fx.SnowCover(_origin, a * Smooth(Saturate(age / 0.4f)) * (1f - Melted(0.92f, 1f)), Depth, reach, Smooth(Saturate((age - 0.8f) / 6f)) * (1f - Melted(0f, 0.3f)),
                     Wind, _gust, tint, tinted, _seed, Melted(0.02f, 0.28f), Bare);

        // over the snow, so that ice bends the snowed world and not the bare one
        bool over = fx.Over;
        fx.Over = true;
        _order.Clear();
        for (int i = 0; i < _ice.Length; i++) if (_ice[i].On) _order.Add((_ice[i].Distance, i));
        _order.Sort(static (x, y) => y.Dist.CompareTo(x.Dist));
        foreach (var (dist, i) in _order)
        {
            ref readonly Cluster c = ref _ice[i];
            float g = Grown(in c), since = _f.Age - c.Born, thawed = Thawed(in c);
            if (g > 0.01f && thawed < 0.995f)
                fx.IceCluster(c.Foot, c.Size * (1f - 0.82f * thawed), g, Places[i].Count, Depth * Smooth(Saturate((since - 0.5f) / 4f)) * 0.85f + 0.15f * (1f - thawed), c.Lean, c.Spread * (1f - 0.35f * thawed), a * Smooth(Saturate((1f - thawed) / 0.12f)) * Smooth(Saturate((dist - 0.7f) / 0.8f)),
                              since < 0.9f ? Saturate(1f - since / 0.9f) : 0f, tint, tinted, c.Seed);
        }
        foreach (var (_, i) in _order) Debris(fx, in _ice[i], a, tinted ? _f.Color : null);
        foreach (var (_, i) in _order) Drip(fx, in _ice[i], a, tinted ? _f.Color : null);
        Breath(fx, a * still);
        fx.Flurry(a, Smooth(Saturate((age - 0.5f) / 3f)) * still, Wind, _gust, tint, tinted, _seed);
        fx.Over = over;
    }

    static uint Cold(Vector4? own, float r, float g, float b, float a)
        => own is { } c ? WithAlpha(Pack(r * Lerp(1f, c.X, 0.6f), g * Lerp(1f, c.Y, 0.6f), b * Lerp(1f, c.Z, 0.6f)), Saturate(a)) : WithAlpha(Pack(r, g, b), Saturate(a));

    /// Splinters and powder thrown out as it cracks through, and again as it breaks.
    void Debris(FxBatch fx, in Cluster c, float a, Vector4? own)
    {
        for (int h = 0; h <= Surges; h++)
        {
            bool breaking = h == Surges;
            if (breaking && c.Left <= 0f) continue;
            float x = breaking ? _f.Age - c.Left : _f.Age - c.Born - Heave(in c, h), force = breaking ? 0.7f : h == 0 ? 1.15f : 0.75f;
            if (x < 0f || x > 1.8f) continue;
            int chips = c.Size < 0.6f ? 5 : h == 0 || breaking ? 16 : 8;
            for (int i = 0; i < chips; i++)
            {
                int s = c.Seed + h * 331 + i * 53;
                float dir = Hash01(s) * Tau, speed = HashRange(s + 1, 0.3f, 1.7f) * force, up = HashRange(s + 2, 1.0f, 3.8f) * force * (0.5f + 0.3f * c.Size);
                float start = breaking ? c.Size * 0.7f * Hash01(s + 5) : 0f, y = start + up * x - 4.9f * x * x, land = (up + Sqrt(up * up + 19.6f * start)) / 9.8f, fly = Min(x, land);
                if (x > land + 0.7f) continue;
                Vector3 at = c.Foot + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.12f * c.Size + speed * fly) + new Vector3(0f, Max(0.012f, y), 0f);
                fx.Spark(FxSpark.Chip, at, at, HashRange(s + 3, 0.010f, 0.034f) * (0.6f + 0.4f * c.Size), 0.02f, Cold(own, 0.72f, 0.88f, 1f, a * 0.85f * Saturate((land + 0.7f - x) / 0.4f)), 1f, s);
            }
            for (int i = 0; i < (c.Size < 0.6f ? 2 : 5); i++)
            {
                int s = c.Seed + h * 331 + i * 59 + 7;
                float dir = Hash01(s) * Tau, grow = 1f - Exp(-x * 2.4f), size = (0.10f + 0.36f * grow) * (0.35f + 0.55f * c.Size) * force;
                Vector3 at = c.Foot + new Vector3(Cos(dir), 0f, Sin(dir)) * ((0.10f + 0.40f * grow) * c.Size) + Wind * (0.5f * x * grow) + new Vector3(0f, 0.08f + 0.28f * grow, 0f);
                fx.Spark(FxSpark.Vapor, at, at, size, size, Cold(own, 0.80f, 0.88f, 0.96f, a * 0.30f * Saturate(x / 0.05f) * (1f - Smooth(Saturate(x / 1.5f)))), 0.8f, s, softness: 0.25f);
            }
        }
    }

    /// Water running off ice as it melts.
    void Drip(FxBatch fx, in Cluster c, float a, Vector4? own)
    {
        float thawed = Thawed(in c);
        if (thawed is <= 0.02f or >= 0.97f || c.Left > 0f) return;
        for (int i = 0; i < 4; i++)
        {
            int s = c.Seed + i * 67;
            float every = HashRange(s, 0.7f, 1.6f), x = _f.Age / every + Hash01(s + 1), n = Floor(x), t = (x - n) * every;
            int k = s + (int)n * 13;
            float size = c.Size * (1f - 0.82f * thawed), dir = Hash01(k + 2) * Tau, from = size * HashRange(k + 3, 0.2f, 0.6f), y = from - 4.9f * t * t;
            if (y < 0f) continue;
            Vector3 at = c.Foot + new Vector3(Cos(dir), 0f, Sin(dir)) * (size * HashRange(k + 4, 0.08f, 0.22f)) + new Vector3(0f, y, 0f);
            fx.Spark(FxSpark.Mote, at, at + new Vector3(0f, 0.012f + 0.02f * t, 0f), 0.006f, 0.004f, Cold(own, 0.80f, 0.92f, 1f, a * 0.6f), 0.5f, k);
        }
    }

    /// Breath smoking in the cold.
    void Breath(FxBatch fx, float a)
    {
        if (_aura.View.Body is not { } body || a < 0.01f) return;
        float x = _f.Age - 1.2f, every = 3.1f, t = x % every;
        if (x < 0f || t > 1.7f) return;
        int n = (int)(x / every);
        Vector3 way = new(body.Forward.X, 0f, body.Forward.Z), mouth = body[Joint.Head] + way * (0.13f * body.Scale);
        for (int i = 0; i < 4; i++)
        {
            int s = _seed + n * 97 + i * 13;
            float u = Saturate((t - 0.07f * i) / 1.4f), size = (0.025f + 0.13f * u) * body.Scale;
            Vector3 at = mouth + way * (0.42f * Sqrt(u)) + Wind * (0.30f * u * u) + new Vector3(0f, 0.10f * u - 0.02f * i, 0f);
            fx.Spark(FxSpark.Vapor, at, at, size, size, WithAlpha(Pack(0.86f, 0.92f, 0.98f), a * 0.26f * Smooth(Saturate(u / 0.12f)) * (1f - Smooth(u))), 0.8f, s, softness: 0.1f);
        }
    }

    /// A point near the tip of cluster i's tallest crystal, for a glint; null when it is not standing.
    public Vector3? Tip(int i)
    {
        i %= _ice.Length;
        ref readonly Cluster c = ref _ice[i];
        if (!c.On || c.Left > 0f || _f.Age < c.Born + 0.8f) return null;
        Vector3 axis = Vector3.Normalize(new(c.Lean.X * 0.34f, 1f, c.Lean.Y * 0.34f));
        return c.Foot + axis * (c.Size * HashRange(c.Seed + 9, 0.55f, 0.93f) * Grown(in c));
    }

    public static int Count => Places.Length;
}

/// Draws an Icescape; any other region is a plain wash of its tint (the flash as the cold strikes).
internal sealed class RegionIcescape : RegionMaterial<Icescape>
{
    public override string Name => "region.icescape";
    protected override void Draw(Icescape state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
