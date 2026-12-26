namespace RealDebuffs.Effects;

/// Blind: a black-out beat, then a near-black wash and heavy vignette (priority 100, so it owns the vignette).
public sealed class BlindEffect : SceneEffect, IHasSwappableSlots
{
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Region(RegionKind.FlatFill, "Screen wash", "region.flat-fill", hero: true),
    };

    const uint Black = 0xFF000000u;

    public BlindEffect() : base(DebuffKind.Blind, "Blind", "The lights cut out, then the screen stays dark with a heavy vignette.", 0, "Blind", envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        float a = f.Alpha * (0.92f + 0.08f * Pulse(f.Time, 2.6f));

        // The lights cut out: a hard black beat on the cast that settles into tunnel vision.
        float cut = Exp(-f.Age / 0.30f);
        if (scene.Gpu.Fx is { } fx && scene.Materials.Region(scene.CurrentOwner, RegionKind.FlatFill)?.Name == "region.flat-fill")
        {
            // Sight failing as an eye would: a reflex blink as the lights cut, then a restless tunnel that strains to open and
            // cannot, with the odd slow blink to clear it.
            float since = f.Age;
            float blink = since < 0.34f ? Sin(Saturate(since / 0.34f) * PI) : 0f;
            float every = 5.3f, into = (f.Time + 1.7f) % every;
            if (since > 2f && into < 0.30f) blink = Max(blink, Sin(into / 0.30f * PI));
            float closed = Smooth(Saturate(since / 0.45f));
            float strain = 0.07f * Sin(f.Time * 1.35f) + 0.035f * Sin(f.Time * 3.1f + 1f);
            float tunnel = Saturate((0.68f + 0.22f * Exp(-since / 0.9f) + strain) * closed);
            fx.Full(FxScreen.Vision, f.Color is { } c ? Pack(c.X, c.Y, c.Z) : Black, Saturate(f.Alpha), tunnel, blink * f.Gate);
        }
        else scene.Wash(f.Size, Black, Min(1f, a * 0.55f + 0.40f * cut * f.Gate), f.Color);
        scene.RequestVignette(Black, 0.22f + 0.16f * Exp(-f.Age / 0.45f), scene.Gpu.Fx != null ? a * 0.7f : a, priority: 100, f.Color);
    }
}

/// Burns: soot vignette, firelight, smoke, four flame layers and cinders; fire catches along the bottom over ~2s.
public sealed class BurnsEffect : SceneEffect, IHasSwappableSlots
{
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Particle(PrimitiveRole.Ember, "Flames", "particle.ember", hero: true),
        Slot.Particle(PrimitiveRole.Cinder, "Cinders", "particle.cinder"),
        Slot.Particle(PrimitiveRole.Smoke, "Smoke", "particle.smoke"),
        Slot.Region(RegionKind.EdgeGlow, "Firelight", "region.firelight"),
    };

    static readonly uint Soot = Pack(0.045f, 0.012f, 0.006f);
    static readonly uint Glow = Pack(1.00f, 0.42f, 0.07f);

    const float BuildSeconds = 1.30f, BuildFloor = 0.30f;
    const int BottomSites = 14, SideSites = 2;

    // Drawn back to front; layers catch in sequence after a site ignites.
    static readonly FlameLayer[] BottomLayers =
    {
        new(FlameLayer.Back,  1.50f, 6, 46f, 73f, 0.40f),
        new(FlameLayer.Bed,   1.20f, 6, 67f, 106f),
        new(FlameLayer.Body,  1.15f, 6, 31f, 54f, 0.14f),
        new(FlameLayer.Front, 0.82f, 6, 20f, 37f, 0.24f),
    };

    static readonly FlameLayer[] SideLayers =
    {
        new(FlameLayer.Back,  1.50f, 6, 46f, 70f, 0.40f),
        new(FlameLayer.Body,  1.15f, 6, 30f, 49f, 0.14f),
        new(FlameLayer.Front, 0.82f, 6, 19f, 33f, 0.24f),
    };

    struct Site
    {
        public byte Edge;  // 0 bottom, 1 left, 2 right
        public float Along, Ignition, Boost, OscPeriod, OscPhase, Spread;
        public int Seed;
    }

    readonly Site[] _sites = new Site[BottomSites + 2 * SideSites];
    readonly FireDrift _drift;
    CastFrame _f;
    bool _burst;

    public BurnsEffect() : base(DebuffKind.Burns, "Burns",
        "Flames lick up from the bottom and sides of the screen, with smoke and rising cinders.",
        1, "Burns",
        keywords: ["flame", "flames", "burning", "scorch", "ignite"])
    {
        for (int i = 0; i < _sites.Length; i++)
            _sites[i].Edge = (byte)(i < BottomSites ? 0 : i < BottomSites + SideSites ? 1 : 2);

        _drift = new(0x8405, cinderMax: 96, smokeMax: 24, cinderPos: seed => Spawn(seed, 0f, 0.05f), smokePos: seed => Spawn(seed, 0.10f, 0.26f))
        {
            CinderSpeed = new(150f, 420f), CinderRate = 4f, SmokeRate = 1.2f,
        };
    }

    // Cinders and smoke leave from the bottom edge; smoke is lifted so it starts where the flames end.
    Vector2 Spawn(int seed, float liftLo, float liftHi)
    {
        Site s = _sites[(int)((uint)seed % BottomSites)];
        float x = (s.Along + HashRange(seed + 20, -1f, 1f) * s.Spread * 1.3f) * _f.Size.X;
        return new(x, _f.Size.Y + 2f - HashRange(seed + 22, liftLo, liftHi) * _f.Short);
    }

    // Per cast: sites jitter inside their own cell so no gaps open; ignition spreads out from a random origin.
    void BuildLayout(int castSeed)
    {
        float cell = 1f / BottomSites;
        float origin = 0.5f + HashRange(castSeed + 11, -0.10f, 0.10f);
        int hotA = Math.Clamp((int)(Hash01(castSeed + 21) * BottomSites), 0, BottomSites - 1);
        int hotB = (hotA + 4 + (int)(Hash01(castSeed + 22) * (BottomSites - 8))) % BottomSites;

        for (int n = 0; n < _sites.Length; n++)
        {
            ref Site st = ref _sites[n];
            int index = st.Edge == 0 ? n : (n - BottomSites) % SideSites;
            int s = unchecked(castSeed + (st.Edge * 31 + index) * 977 + 31);
            st.Seed = s;

            if (st.Edge == 0)
            {
                st.Along = Math.Clamp((index + 0.5f + HashRange(s, -0.28f, 0.28f)) * cell, 0.015f, 0.985f);
                float middle = 1f - Abs(st.Along - 0.5f) * 2f;
                float hot = index == hotA || index == hotB ? HashRange(s + 9, 1.20f, 1.40f) : 1f;
                st.Boost = HashRange(s + 3, 0.86f, 1.20f) * (0.93f + 0.14f * middle) * hot;
                st.Ignition = Abs(st.Along - origin) * 0.70f;
                st.Spread = cell * HashRange(s + 1, 0.45f, 0.60f);
            }
            else
            {
                st.Along = Math.Clamp((index + 0.5f + HashRange(s, -0.30f, 0.30f)) / SideSites * 0.58f, 0.02f, 0.60f);
                st.Boost = HashRange(s + 3, 0.62f, 0.92f) * (1f - 0.35f * st.Along);
                st.Ignition = 0.55f + st.Along * 0.85f;
                st.Spread = 0.10f;
            }
            st.OscPeriod = HashRange(s + 6, 0.70f, 1.90f);
            st.OscPhase = HashRange(s + 7, 0f, PI * 2f);
        }
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        _drift.Px = f.Px;

        if (f.Fresh)
        {
            _drift.Clear();
            _burst = false;
            BuildLayout(f.Seed);
        }

        // Three-octave flicker drives the vignette, firelight and flame brightness together.
        float flicker = 0.55f * Pulse(f.Time, 0.31f)
                      + 0.30f * Pulse(f.Time, 0.17f, 0.35f)
                      + 0.15f * Pulse(f.Time, 0.53f, 0.60f);

        scene.RequestVignette(Soot, 0.13f, f.Alpha * (0.42f + 0.22f * flicker), priority: 30, f.Color);

        // Firelight grows in over ~1.2s with a bright flash at ignition.
        float reach = f.Short * 0.46f * EaseOutCubic(Saturate(f.Age / 1.2f));
        scene.Pool(f.Size, reach, Glow, f.Alpha * (0.30f + 0.34f * Exp(-f.Age / 0.50f)) * (0.76f + 0.24f * flicker), f.Color);

        _drift.EmitSmoke(scene, f.Time, f.Dt, f.Short, f.Alpha, Saturate((f.Age - 0.7f) / 1.4f), f.Color);

        float level = f.Alpha * (0.88f + 0.24f * flicker) * (1f + 0.25f * Exp(-f.Age / 0.60f));
        if (scene.Gpu.Fx is { } fx && DefaultFlames(scene)) FireField(fx, in f, level);
        else
        {
            EmitFlames(scene, in f, BottomLayers, true, level);
            EmitFlames(scene, in f, SideLayers, false, level);
        }

        if (!_burst && f.Age > 0.25f) { _burst = true; _drift.BurstCinders(40, f.Time); }
        float cinders = f.Age > 0.18f ? 0.35f + 0.65f * EaseOutCubic(Saturate((f.Age - 0.18f) / BuildSeconds)) : 0f;
        _drift.EmitCinders(scene, f.Time, f.Dt, f.Alpha, cinders, f.Color);
    }

    // The continuous fire stands in only for the default flames: a swapped-in material still arrives as tongues.
    static bool DefaultFlames(EffectScene scene)
    {
        var probe = new ParticlePrimitive { Owner = scene.CurrentOwner, Role = PrimitiveRole.Ember };
        return scene.Materials.Particle(in probe)?.Name == "particle.ember";
    }

    // The sites' behaviour as a height and heat profile along the edges; Fx.hlsl turns it into turbulent flame.
    void FireField(FxBatch fx, in CastFrame f, float level)
    {
        float life = Sqrt(Saturate(f.Alpha));
        float tallest = 0f;
        for (int edge = 0; edge < 3; edge++)
        {
            int count = edge == 0 ? FxBatch.FireBottom : FxBatch.FireSide;
            int first = edge == 0 ? 0 : FxBatch.FireBottom + (edge - 1) * FxBatch.FireSide;
            for (int i = 0; i < count; i++)
            {
                float s = (i + 0.5f) / count, sum = 0f, heat = 0f;
                foreach (ref readonly Site st in _sites.AsSpan())
                {
                    if (st.Edge != edge) continue;
                    float since = f.Age - st.Ignition;
                    if (since <= 0f) continue;
                    float d = (s - st.Along) / (st.Spread * (edge == 0 ? 1.15f : 1f));
                    if (Abs(d) > 2.6f) continue;
                    float w = Exp(-d * d);
                    float build = Lerp(BuildFloor, 1f, EaseOutCubic(Saturate(since / BuildSeconds))) * Saturate(since / 0.12f);
                    // a fire of this size sheds a vortex ring two or three times a second: the whole column swells and pinches with it
                    float puff = 1f + 0.13f * Sin(Tau * (2.1f + 1.3f * Hash01(st.Seed + 4)) * f.Time + st.OscPhase);
                    float breath = 0.82f + 0.32f * Pulse(f.Time, st.OscPeriod, st.OscPhase);
                    float flare = 1f + 0.45f * Exp(-since / 0.40f);
                    float tall = (edge == 0 ? 138f : 76f) * f.Px * st.Boost * build * puff * breath * flare * w;
                    sum += tall * tall * tall;
                    heat = Max(heat, Saturate(build * 1.3f) * (0.72f + 0.28f * w) * (1f + 0.22f * Exp(-since / 0.5f)));
                }
                float h = sum > 0f ? Pow(sum, 1f / 3f) : 0f;
                h *= life * (0.86f + 0.28f * Saturate(0.5f + 0.5f * Noise.Value(s * (edge == 0 ? 31f : 9f), f.Time * 0.9f + edge * 7.3f)));
                if (edge != 0) h *= Smooth(Saturate((0.78f - s) / 0.35f));
                fx.Fire[first + i] = new(h, heat, 0f, 0f);
                tallest = Max(tallest, h);
            }
        }
        if (tallest <= 2f) return;
        fx.Full(FxScreen.Haze, 0xFFFFFFFF, Saturate(f.Alpha * f.Age), tallest * 2.3f);
        fx.FireField(Min(1f, f.Alpha * 1.1f) * (0.92f + 0.08f * level), tallest, f.Color ?? Vector4.One, f.Color.HasValue ? 1f : 0f);
    }

    // Layers outer, sites inner, so every back flame is drawn before any front one.
    void EmitFlames(EffectScene scene, in CastFrame f, FlameLayer[] layers, bool bottom, float level)
    {
        foreach (var layer in layers)
        {
            for (int n = 0; n < _sites.Length; n++)
            {
                ref readonly Site st = ref _sites[n];
                if (bottom != (st.Edge == 0)) continue;

                float since = f.Age - st.Ignition - layer.Delay;
                if (since < 0f) continue;

                // Builds up from BuildFloor, flares briefly as it catches, then breathes.
                float build = Lerp(BuildFloor, 1f, EaseOutCubic(Saturate(since / BuildSeconds)));
                float breath = 0.85f + 0.30f * Pulse(f.Time, st.OscPeriod, st.OscPhase + layer.Variant * 0.9f);
                float sizeMul = f.Px * st.Boost * build * breath * (1f + 0.25f * Exp(-since / 0.40f));

                Vector2 at; Vector2 spread; float lean = 0f;
                switch (st.Edge)
                {
                    case 0: at = new(st.Along * f.Size.X, f.Size.Y + 2f); spread = new(st.Spread * f.Size.X, 0f); break;
                    case 1: at = new(-2f, (1f - st.Along) * f.Size.Y); spread = new(0f, st.Spread * f.Size.Y); lean = 26f; break;
                    default: at = new(f.Size.X + 2f, (1f - st.Along) * f.Size.Y); spread = new(0f, st.Spread * f.Size.Y); lean = -26f; break;
                }
                Flames.Tongues(scene, in layer, at, st.Seed + layer.Variant * 131, f.Time, sizeMul, spread, lean, 0f, level, f.Color);
            }
        }
    }
}

/// Dropsy: water leaking, spraying and pouring in from the top of the screen into a shallow pool.
public sealed class DropsyEffect : SceneEffect, IHasSwappableSlots
{
    // One liquid for everything: swap it ("made of blood") and the streams, pool, splashes and drips all change with it.
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Particle(PrimitiveRole.Goop, "Liquid", "particle.water", hero: true),
        Slot.Region(RegionKind.EdgeGlow, "Pool and streams", "region.liquid"),
        Slot.Region(RegionKind.FlatFill, "Flash", "region.flat-fill"),
    };

    const float PoolDepth = 0.135f;  // of the screen height
    const float SideZone = 0.20f;  // leaks may also start this far down the side edges
    const int Leaks = 9, Drips = 12;
    const float FluxRef = 215000f;  // typical inflow at 1080p (px²/s, measured: stream width x speed plus drops); the pool holds full depth against it

    enum Size { Gusher, Medium, Pinhole }

    /// One leak: where it starts, how hard it is pushed, and how it opens, runs and sputters out.
    sealed class Leak
    {
        public LiquidJet Jet = null!;
        public bool Live;
        public Vector2 At;
        public bool Side;
        public float Born, Life, Base, Gush, GushSecs;
        public float Speed, Angle, Wander, WanderW;  // 1080p px/s, radians
        public float W1, P1, W2, P2, FlutterW, GlugEvery, GlugAt, GlugLen;
        public float Dribble;  // seconds of drip it leaves behind
    }

    struct Burst { public Vector2 At; public float Angle, Spread, Speed, Radius, Left, Owed, Rate; }

    readonly LiquidField _field = new();
    internal LiquidField Field => _field;
    readonly Leak[] _leaks = new Leak[Leaks];
    readonly float[] _dripEnd = new float[Drips];
    Burst _burst;
    float _nextLeak, _nextEvent, _nextDrip, _fill;
    int _target, _spawned;

    public DropsyEffect() : base(DebuffKind.Dropsy, "Dropsy",
        "Water leaks, sprays and pours in from the top of the screen, running and dripping into a shallow pool that splashes, foams and ripples.",
        9, "Dropsy",
        keywords: ["dropsy", "drowning", "drenched", "waterlogged", "flooded"], envelope: true)
    {
        for (int i = 0; i < Leaks; i++) _leaks[i] = new();
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        var liquid = Liquid.Resolve(scene, Kind, PrimitiveRole.Goop);

        if (f.Fresh || f.Resized) Lay(scene, in f, liquid);
        _field.SetLiquid(liquid);
        _field.Color = f.Color;

        Drive(in f);
        for (float left = f.Dt; left > 1e-4f;)
        {
            float h = Min(left, 1f / 30f);
            _field.Step(h);
            left -= h;
        }

        Mood(scene, in f, liquid);
        _field.Emit(scene, f.Alpha);
    }

    /// Starts a cast: how busy it is, and the pool's depth.
    void Lay(EffectScene scene, in CastFrame f, Liquid liquid)
    {
        _field.Begin(scene.CurrentOwner, f.Size, liquid, f.Seed, Leaks, Drips);
        for (int i = 0; i < Leaks; i++) { _leaks[i].Jet = _field.Jets[i]; _leaks[i].Live = false; }
        Array.Clear(_dripEnd);
        _burst = default;
        _spawned = 0;
        _target = 4 + (int)(_field.Rand() * 3f);
        _fill = _field.Rand(0.88f, 1.12f);
        _field.Reservoir = true;
        _nextLeak = 0f;
        _nextEvent = _field.Rand(2.4f, 4f);
        _nextDrip = 0f;
    }

    /// Runs the cast: opens and closes leaks, sets each one's flow and aim, fires the odd spray, and sets the pool's depth.
    void Drive(in CastFrame f)
    {
        float t = f.Age, dt = f.Dt, keep = 1f - f.Leave;
        bool open = f.Leave < 0.01f;

        // new leaks open at random places whenever fewer than the cast's share are running
        int live = 0;
        foreach (var l in _leaks) if (l.Live) live++;
        if (open && live < _target + (t < 2f ? 1 : 0) && t >= _nextLeak)
        {
            if (Open(in f)) _nextLeak = t + (_spawned < 3 ? _field.Rand(0.03f, 0.15f) : t < 1.4f ? _field.Rand(0.12f, 0.35f) : _field.Rand(0.7f, 2.2f));
        }

        foreach (var l in _leaks) if (l.Live) Run(l, in f, keep);

        for (int i = 0; i < Drips; i++) Drip(i, in f, open);
        if (open) Events(in f);
        Spritz(dt);

        // the pool holds the water that landed (LiquidField.Reservoir); this sets only its settled depth and drain
        _field.PoolDepthRef = f.Size.Y * PoolDepth * _fill;
        _field.PoolFluxRef = FluxRef * f.Px * f.Px;
        _field.Leaving = f.Leave;
        _field.Chop = 1.55f;  // keep the pool's opening-level agitation throughout the cast
    }

    /// Where a leak can start: along the top (favouring corners) or the top fifth of a side edge; down is +1 if the water heads right.
    Vector2 Origin(in CastFrame f, bool corner, out bool side, out float toward)
    {
        float W = f.Size.X, H = f.Size.Y, px = f.Px;
        if (!corner && _field.Rand() < 0.26f)
        {
            bool left = _field.Rand() < 0.5f;
            side = true; toward = left ? 1f : -1f;
            return new(left ? -24f * px : W + 24f * px, H * _field.Rand(0.02f, SideZone));
        }
        side = false;
        float x = W * (corner || _field.Rand() < 0.62f ? (_field.Rand() < 0.5f ? _field.Rand(0.01f, 0.28f) : _field.Rand(0.72f, 0.99f)) : _field.Rand(0.02f, 0.98f));
        toward = x < W * 0.5f ? 1f : -1f;
        return new(x, -24f * px);
    }

    bool Open(in CastFrame f)
    {
        Leak? l = null;
        foreach (var c in _leaks) if (!c.Live && c.Jet.Idle) { l = c; break; }
        if (l == null) return false;

        // the first two are always big pours, so the opening is a gush
        bool first = _spawned < 2;
        float roll = _field.Rand();
        var size = first || roll < 0.22f ? Size.Gusher : roll < 0.62f ? Size.Medium : Size.Pinhole;
        l.At = Origin(in f, first, out l.Side, out float toward);

        float radius, limit;
        switch (size)
        {
            case Size.Gusher: radius = _field.Rand(34f, 56f); limit = 0.28f; l.Life = _field.Rand(6f, 13f); l.Gush = _field.Rand(1.4f, 2.2f); l.Wander = 0.03f; break;
            case Size.Medium: radius = _field.Rand(9f, 18f); limit = 0.75f; l.Life = _field.Rand(3.5f, 8f); l.Gush = _field.Rand(0.9f, 1.4f); l.Wander = 0.08f; break;
            default: radius = _field.Rand(2.5f, 6f); limit = 1.25f; l.Life = _field.Rand(1.2f, 4.5f); l.Gush = _field.Rand(0.5f, 1.0f); l.Wander = 0.16f; break;
        }

        // pressure: the smaller the hole, the harder it is pushed, so thin leaks shoot further than fat ones
        l.Speed = Math.Clamp(1150f * Pow(6f / radius, 0.7f) * _field.Rand(0.85f, 1.15f), size == Size.Gusher ? 460f : 240f, 1900f);
        l.Angle = l.Side ? toward * (PI * 0.5f + _field.Rand(-0.45f, 0.35f)) : toward * _field.Rand(-0.2f, 1f) * limit;

        l.Born = f.Age; l.Live = true; _spawned++;
        l.Base = _field.Rand(0.65f, 1f);
        l.GushSecs = _field.Rand(0.5f, 0.9f);
        l.WanderW = _field.Rand(0.8f, 2.2f);
        l.W1 = _field.Rand(0.45f, 0.9f); l.P1 = _field.Rand(0f, Tau); l.W2 = _field.Rand(1.4f, 2.6f); l.P2 = _field.Rand(0f, Tau);
        l.FlutterW = _field.Rand(5f, 9f);
        l.GlugEvery = _field.Rand(2.2f, 4.5f); l.GlugAt = _field.Rand(0f, 3f); l.GlugLen = _field.Rand(0.30f, 0.55f);
        l.Dribble = _field.Rand() < 0.7f ? _field.Rand(3f, 6.5f) : 0f;

        _field.Launch(l.Jet, l.At, l.Speed, l.Angle, radius, f.Seed + _spawned * 977);
        l.Jet.Churn = size == Size.Gusher ? _field.Rand(1f, 1.3f) : _field.Rand(0.7f, 1.1f);
        l.Jet.Flow = 0.01f;
        return true;
    }

    /// One leak's flow and aim this frame; it sputters out at the end and may leave a dribble.
    void Run(Leak l, in CastFrame f, float keep)
    {
        float age = f.Age - l.Born, rem = l.Life - age;
        if (rem < -0.15f || keep < 0.02f)
        {
            l.Live = false; l.Jet.Flow = 0f;
            if (l.Dribble > 0f && keep > 0.5f) Dribble(l, in f);
            return;
        }

        float swell = 1f + 0.13f * Sin(l.W1 * age + l.P1) + 0.07f * Sin(l.W2 * age + l.P2);
        float flutter = 1f + 0.20f * l.Jet.Churn * Noise.Value(age * l.FlutterW + l.P1, l.Jet.Seed * 0.1f);  // the quick lumpiness of a ragged flow
        float glug = 1f - 0.34f * Bump(Cycle(age - l.GlugAt, l.GlugEvery) / l.GlugLen);  // air gulped in the pipe
        float gush = 1f + l.Gush * Exp(-age / l.GushSecs);
        float taper = Smooth(rem / 1.6f);
        float sputter = rem < 1.8f ? 0.30f + 0.70f * Smooth(0f, 0.55f, 0.5f + 0.5f * Sin(age * (12f + 8f * (1.8f - rem)) + l.P2)) : 1f;
        float flow = l.Base * Smooth(age / 0.012f) * gush * swell * flutter * glug * taper * sputter * keep * keep;

        l.Jet.Flow = Max(flow, 0.003f);
        l.Jet.Speed = l.Speed * f.Px * (0.97f + 0.03f * swell);  // pressure holds steady, so parcels launched together fly together
        l.Jet.Angle = l.Angle + l.Wander * (Noise.Value(age * l.WanderW + l.P1, 5.5f) + 0.5f * Sin(age * l.WanderW * 2.3f + l.P2));
    }

    /// When a leak stops, what is left in the pipe drips from its mouth for a while.
    void Dribble(Leak l, in CastFrame f)
    {
        for (int i = 0; i < Drips; i++)
        {
            if (_field.Seeps[i].Live || _field.Seeps[i].Fade > 0.05f) continue;
            float px = f.Px;
            var at = l.Side ? new Vector2(l.At.X < 0f ? 3f * px : f.Size.X - 3f * px, l.At.Y) : new Vector2(l.At.X, 0f);
            _field.Place(_field.Seeps[i], at, _field.Rand(0.9f, 1.7f), _field.Rand(1.2f, 2.2f), f.Seed + 400 + _spawned * 23 + i);
            _dripEnd[i] = f.Age + l.Dribble;
            return;
        }
    }

    /// Ceiling drips come and go: each runs for a while, then another starts somewhere else.
    void Drip(int i, in CastFrame f, bool open)
    {
        var s = _field.Seeps[i];
        s.Boost = 1f + 1.2f * Exp(-f.Age / 2.5f);
        if (s.Live)
        {
            if (f.Age > _dripEnd[i] || !open) s.Live = false;
            return;
        }
        if (!open || s.Fade > 0.05f || f.Age < _nextDrip) return;

        int running = 0;
        foreach (var o in _field.Seeps) if (o.Live) running++;
        if (running >= 7) return;

        var at = Origin(in f, false, out bool side, out _);
        at = side ? new Vector2(at.X < 0f ? 3f * f.Px : f.Size.X - 3f * f.Px, at.Y) : new Vector2(at.X, 0f);
        _field.Place(s, at, _field.Rand(0.8f, 1.6f), _field.Rand(0.9f, 2.0f), f.Seed + 400 + i * 23 + (int)(f.Age * 10f));
        _dripEnd[i] = f.Age + _field.Rand(4f, 12f);
        _nextDrip = f.Age + _field.Rand(0.3f, 1.4f);
    }

    /// Now and then: a spritz from a crack, a fat gout falling, or a splat thrown at the lens.
    void Events(in CastFrame f)
    {
        if (f.Age < _nextEvent) return;
        _nextEvent = f.Age + _field.Rand(2.2f, 5.5f);
        float px = f.Px, roll = _field.Rand();

        if (roll < 0.45f)
        {
            var at = Origin(in f, false, out bool side, out float toward);
            _burst = new()
            {
                At = at, Spread = _field.Rand(0.15f, 0.4f), Speed = _field.Rand(800f, 1700f), Radius = _field.Rand(2f, 4.2f),
                Angle = side ? toward * (PI * 0.5f + _field.Rand(-0.45f, 0.35f)) : toward * _field.Rand(-0.2f, 1.1f),
                Left = _field.Rand(0.18f, 0.45f), Rate = _field.Rand(45f, 110f),
            };
            _burst.Rate /= _burst.Left;
        }
        else if (roll < 0.70f)
        {
            // a fat gout falls, with a few small ones in its wake
            var at = Origin(in f, false, out _, out float toward);
            float vx = toward * _field.Rand(40f, 260f), vy = _field.Rand(150f, 500f);
            _field.Fling(at, new(vx, vy), _field.Rand(5.5f, 11f));
            for (int k = 0, n = (int)_field.Rand(2f, 6f); k < n; k++)
                _field.Fling(at + new Vector2(_field.Rand(-12f, 12f) * px, -_field.Rand(20f, 90f) * px), new(vx * _field.Rand(0.8f, 1.1f), vy * _field.Rand(0.8f, 1.05f)), _field.Rand(1.5f, 3.2f));
        }
        else
            _field.Splat(new(f.Size.X * _field.Rand(0.05f, 0.95f), f.Size.Y * _field.Rand(0.05f, 0.6f)), _field.Rand(3.5f, 6.5f), (int)_field.Rand(6f, 13f));
    }

    void Spritz(float dt)
    {
        if (_burst.Left <= 0f) return;
        float step = Min(dt, _burst.Left);
        _burst.Left -= step;
        _burst.Owed += _burst.Rate * step;
        int n = (int)_burst.Owed;
        _burst.Owed -= n;
        if (n > 0) _field.Spray(_burst.At, _burst.Angle, _burst.Spread, _burst.Speed, n, _burst.Radius);
    }

    static float Cycle(float t, float period) => t - period * Floor(t / period);
    static float Bump(float u) => u is > 0f and < 1f ? Sin(PI * u) : 0f;

    /// A dark vignette, and a flash as the water arrives, in the liquid's own colour.
    void Mood(EffectScene scene, in CastFrame f, Liquid liquid)
    {
        var look = liquid.Look;
        Vector3 deep = Matcap.ToDisplay(look.Deep * 0.55f), pale = Matcap.ToDisplay(look.Thin * 1.5f);
        float ramp = Saturate(f.Age / 2.4f);
        scene.RequestVignette(Pack(deep.X * 0.15f, deep.Y * 0.15f, deep.Z * 0.15f), 0.14f, f.Alpha * 0.85f * ramp, priority: 20, f.Color);
        scene.Wash(f.Size, Pack(pale), 0.30f * f.Gate * Exp(-f.Age / 0.22f), f.Color);
    }
}
