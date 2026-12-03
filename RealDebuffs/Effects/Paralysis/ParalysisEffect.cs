namespace RealDebuffs.Effects;

/// Paralysis: being shocked rigid, over and over.
public sealed class ParalysisEffect : SceneEffect, IHasSwappableSlots
{
    // The arcs are what a "made of X" phrase replaces; a particle there also replaces their crackle and sparks.
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Stroke(PrimitiveRole.MainStroke, "Arcs", "stroke.lightning", hero: true),
        Slot.Stroke(PrimitiveRole.Halo, "Arc afterglow", "stroke.corona"),
        Slot.Stroke(PrimitiveRole.Edge, "Edge arcs", "stroke.lightning"),
        Slot.Particle(PrimitiveRole.Arc, "Crackle", "particle.arc", modifier: true),
        Slot.Particle(PrimitiveRole.Spark, "Sparks", "particle.spark"),
        Slot.Particle(PrimitiveRole.Flash, "Flare", "particle.flare"),
        Slot.Particle(PrimitiveRole.Mote, "Static", "particle.static"),
        Slot.Particle(PrimitiveRole.Haze, "Thunderhead", "particle.thunderhead"),
        Slot.Region(RegionKind.EdgeGlow, "Storm light", "region.edge-glow"),
        Slot.Region(RegionKind.FlatFill, "Strike flash", "region.flat-fill"),
    };

    const float ShockMin = 6f, ShockMax = 10f;  // seconds from one shock to the next
    const float FirstShock = 0.08f;  // the cast is the first shock (a hair late, after the fade-in starts)
    const float ChargeLead = 2.6f;  // the static builds for this long before a shock
    const float DefaultLeader = 0.075f;  // seconds a leader takes to run an arc's length (a shock rolls its own)
    const float ZapSeconds = 2.0f;  // an arc is spent this long after its strike
    const int MinActive = 6;  // a shock always strikes at least this many arcs

    const float CameraDistance = 1500f;  // px at 1080p; smaller = stronger perspective
    readonly SigilView _view = new(new SigilSway(BaseTilt: 0.08f, TiltSway: 0.020f, Precession: 0.10f, LurchTilt: 0f, LurchSeconds: 1f, BreathBase: 1f, BreathAmp: 0f), CameraDistance);
    const float PunchTilt = 0.06f;  // lean kicked by a shock
    const float PunchDepth = 0.10f;  // camera yank toward the layers on a shock: near arcs surge at the lens
    const float ShakeAmp = 13f;  // px at 1080p the first spasm throws the view
    const float Tremor = 2.2f;  // px of per-frame shiver that rides the spasm

    // the arcs
    const int ArcSegments = 40;
    const float HalfLinks = 26f;  // chain links are 2x this however long the arc (see EmitArcs width)
    const float HaloWidthOverArc = 1.8f;
    const float AnchorOverhang = 0.05f;  // of the short side: anchors start just off the screen
    const float AnchorMargin = 40f;  // px at 1080p an anchor sits beyond the screen edge, whatever the tilt
    const float TwitchAmp = 30f;  // px at 1080p a shock bends an arc sideways, at first

    readonly record struct LayerSpec(int Count, float Height, float Depth, float SpanMin, float SpanMax,
                                             float BulgeMin, float BulgeMax, float Bright, float Width, float Stagger);

    // Heights are px toward the viewer (negative = behind the screen plane); span is in screen perimeters.
    static readonly LayerSpec[] Layers =
    {
        new(3, -360f, 0.70f, 0.75f, 1.05f, 0.06f, 0.12f, 0.42f, 0.62f, 0.080f),  // far: hazy, thin, wide sweeps
        new(3, -170f, 0.38f, 0.50f, 0.80f, 0.05f, 0.10f, 0.70f, 0.80f, 0.050f),
        new(4,    0f, 0.06f, 0.36f, 0.60f, 0.04f, 0.08f, 1.00f, 1.00f, 0.000f),  // the screen plane: the cage proper
        new(2,  150f, 0.00f, 0.28f, 0.46f, 0.03f, 0.06f, 1.15f, 1.25f, 0.020f),  // near: big, bright, crisp
    };
    const int ArcCount = 12;

    // Re-strikes after the return stroke: delay (s), brightness, and the brightness of a current run.
    static readonly float[] RestrikeGain = { 0.70f, 0.45f, 0.30f };
    static readonly float[] RestrikeSurge = { 1.5f, 1.0f, 0.8f };

    // sprinkled on top
    const int CrawlSlots = 16;
    const int EdgeSlots = 4, EdgePoints = 28;  // bolts that surge along the screen's edges
    const int PopSlots = 6;  // static pops at the edges
    const int HazeCount = 8;
    const float HazeHeightA = -430f, HazeHeightB = -260f;

    static readonly uint FlashTint = StormColor.Flash;
    static readonly uint NumbTint = Pack(0.050f, 0.025f, 0.004f);
    static readonly uint StormLight = Pack(1.00f, 0.66f, 0.14f);

    // A shock's spasm: the view snaps to a new offset at each of these times (s) with these gains, then rings out.
    static readonly float[] SpasmAt = { 0.000f, 0.032f, 0.080f, 0.135f, 0.205f, 0.290f };
    static readonly float[] SpasmGain = { 1.00f, -0.85f, 0.65f, -0.50f, 0.32f, -0.18f };

    /// One shock, decided in advance.
    struct Plan
    {
        public int Seed;
        public float Power;  // overall strength
        public float HitAngle;  // the direction it comes from (screen radians)
        public float Bias;  // how much the arcs facing HitAngle are favoured over those facing away
        public float Participation;  // roughly what share of the arcs it strikes
        public int Order;  // 0 by layer, 1 a sweep round the perimeter, 2 a wave from the hit, 3 all at once
        public float Sweep;  // seconds the sweep or wave takes to cross the screen
        public float SweepStart, SweepDir;
        public float Leader;  // seconds a leader takes to cross an arc
        public int Restrikes;  // re-strikes after the return stroke (1-3)
        public float FlashScale;  // 0..1 of the full-screen flash
        public bool ReFlash;  // whether the weaker second flash follows
        public float Violence;  // how thrashing the arcs are (a multiplier)
    }

    struct Arc
    {
        public float P0, Span, Bulge, Height, Depth, Bright, Width, Stagger, WobblePhase, ZapStart, ZapPower, ZapLeader, RollPower, Facing;
        public int Seed, Layer, LayerIdx, ZapId, StruckId, ZapRestrikes;
        public bool Active, StreamerOn;
    }

    readonly Arc[] _arcs = new Arc[ArcCount];
    readonly StrandPath[] _paths = new StrandPath[ArcCount];
    readonly float[] _arcScale = new float[ArcCount], _arcLevel = new float[ArcCount], _arcReveal = new float[ArcCount];
    readonly float[] _visA = new float[ArcCount], _visB = new float[ArcCount];  // the span of each arc that is on screen, as fractions of its length (-1 if none)
    readonly float[] _layerStart = new float[Layers.Length];
    readonly float[] _spT = new float[SpasmAt.Length], _spG = new float[SpasmGain.Length];
    readonly StrandPath[] _edgePaths = new StrandPath[EdgeSlots];
    readonly MoteField _motes = new(34, 650f, -420f, (8f, 26f), (10f, 40f), (1.6f, 3.8f));

    CastFrame _f;
    Plan _plan, _fired;  // _plan: the next shock (the arcs are laid out for it)
    bool _dirty;  // the arcs need laying out again for _plan, as soon as they are all spent
    int _seed, _shockCount;
    float _shockAt, _nextShock, _nextStray, _spasmAngle;

    public ParalysisEffect() : base(DebuffKind.Paralysis, "Paralysis",
        "Bolts surge along the screen's edges, static builds, then a different shock slams arcs of electricity across the screen every few seconds.",
        7, "Paralysis",
        keywords: ["paralysis", "paralyzed", "paralysed", "shocked", "electrified", "twitching"], envelope: true)
    {
        for (int i = 0; i < ArcCount; i++) _paths[i] = new(ArcSegments + 1);
        for (int i = 0; i < EdgeSlots; i++) _edgePaths[i] = new(EdgePoints);
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        if (f.Fresh) BeginCast(f.Seed, f.Size);

        // The schedule: a shock every ShockMin..ShockMax seconds, and between them an occasional stray arc
        if (!f.Leaving)
        {
            if (_dirty && AllSpent(f.Age)) RollAll(f.Size);
            if (f.Age >= _nextShock) Shock(f.Age);
            else if (f.Age >= _nextStray)
            {
                if (!_dirty && f.Age < _nextShock - ChargeLead * 0.9f && f.Age > _shockAt + 2.4f) Stray(f.Age, f.Size);
                _nextStray = f.Age + HashRange(_seed + _shockCount * 211 + 9, 1.6f, 3.4f);
            }
        }

        float tau = f.Age - _shockAt;  // seconds since the latest shock
        float charge = Charge(f.Age);
        float quiet = tau < 0f ? 1f : Smooth((tau - 0.8f) / 0.9f);  // the idle crackle gives way to a shock, then returns
        float light = Saturate(ShockLight(tau, out float flash) * _fired.Power * 0.9f + 0.12f * charge * charge);

        // The camera: nearly still between shocks; a shock yanks it toward the layers and throws it about.
        Vector2 spasm = Spasm(tau, out float punch);
        float aspect = f.Size.X / f.Size.Y;
        float tiltK = Min(1f, 1.78f / aspect);
        float lean = PunchTilt * punch * _fired.Power * (Bolt.Lattice(_seed, _shockCount, 5) < 0f ? -1f : 1f);
        _view.Update(in f, extraTilt: lean, shift: spasm, distanceScale: 1f - PunchDepth * punch * _fired.Power, tiltScale: tiltK);

        EmitAtmosphere(scene, tau, flash, light, charge);
        EmitHaze(scene, light, charge);
        EmitArcs(scene, tau, charge, quiet);
        EmitCrawlers(scene, tau, charge, quiet);
        EmitEdgeArcs(scene, charge, quiet);
        EmitPops(scene, charge, quiet);
        EmitMotes(scene, light, charge);
    }

    // the cycle

    void BeginCast(int seed, Vector2 size)
    {
        _seed = seed;
        _view.Begin(seed);
        _shockCount = 0;

        int n = 0;
        for (int l = 0; l < Layers.Length; l++)
        {
            ref readonly LayerSpec L = ref Layers[l];
            for (int i = 0; i < L.Count; i++, n++)
                _arcs[n] = new() { Layer = l, LayerIdx = i, Height = L.Height, Depth = L.Depth, Bright = L.Bright, Width = L.Width, ZapStart = -100f };
        }

        _motes.Seed(seed);

        _shockAt = -100f;
        _nextShock = FirstShock;
        _nextStray = 0f;
        _plan = RollPlan(0, true);
        RollAll(size);
        Shock(FirstShock);  // the cast is the first shock, and a bigger one
    }

    /// Decides one shock: how strong, where from, how many arcs, in what order, how many times re-struck.
    Plan RollPlan(int index, bool intro)
    {
        int s = _seed + index * 8191 + 101;
        return new()
        {
            Seed = s,
            Power = intro ? 1.2f : HashRange(s + 1, 0.85f, 1.2f),
            Order = intro ? 0 : (int)(Hash01(s + 2) * 4f) % 4,
            HitAngle = Hash01(s + 3) * Tau,
            Bias = intro ? 0.12f : HashRange(s + 4, 0.15f, 0.55f),
            Participation = intro ? 1f : HashRange(s + 5, 0.60f, 1.00f),
            Leader = HashRange(s + 6, 0.060f, 0.105f),
            Restrikes = intro ? 2 : 1 + (int)(Hash01(s + 7) * 3f) % 3,
            Sweep = HashRange(s + 8, 0.22f, 0.42f),
            SweepStart = Hash01(s + 9) * 4f,
            SweepDir = Sign(s + 10),
            FlashScale = intro ? 1f : HashRange(s + 11, 0.70f, 1.00f),
            ReFlash = intro || Hash01(s + 12) < 0.70f,
            Violence = HashRange(s + 13, 0.85f, 1.15f),
        };
    }

    bool AllSpent(float age)
    {
        for (int i = 0; i < ArcCount; i++)
            if (age - _arcs[i].ZapStart <= ZapSeconds) return false;
        return true;
    }

    /// Lays the cage out afresh for _plan: each layer's arcs spread round the perimeter from a new random start.
    void RollAll(Vector2 size)
    {
        Plan p = _plan;
        Vector2 c = size * 0.5f;
        for (int l = 0; l < Layers.Length; l++) _layerStart[l] = Hash01(p.Seed + 30 + l) * 4f;

        int active = 0;
        for (int n = 0; n < ArcCount; n++)
        {
            ref Arc a = ref _arcs[n];
            ref readonly LayerSpec L = ref Layers[a.Layer];
            int s = p.Seed + n * 7919 + 13;
            float slot = 4f / L.Count;

            a.P0 = _layerStart[a.Layer] + slot * a.LayerIdx + HashRange(s + 1, -0.12f, 0.12f) * slot;
            a.Span = HashRange(s + 2, L.SpanMin, L.SpanMax);
            a.Bulge = HashRange(s + 3, L.BulgeMin, L.BulgeMax);
            a.WobblePhase = Hash01(s + 7) * Tau;
            a.Seed = s;

            // How squarely this arc faces the hit, 0 (away) to 1 (into it).
            Vector2 mid = ScreenEdges.FromPerimeter(size, a.P0 + a.Span * 0.5f, 0f, out _) - c;
            float angle = Atan2(mid.Y, mid.X);
            a.Facing = 0.5f + 0.5f * Cos(angle - p.HitAngle);
            float favour = p.Bias * (a.Facing * 2f - 1f);
            a.Active = Hash01(s + 9) < Math.Clamp(p.Participation + favour, 0.15f, 1f);
            a.RollPower = p.Power * (1f + favour);
            a.StreamerOn = Hash01(s + 10) < 0.55f;

            float jitter = Hash01(s + 4);
            a.Stagger = p.Order switch
            {
                1 => Wrap((a.P0 + a.Span * 0.5f - p.SweepStart) * p.SweepDir / 4f, 1f) * p.Sweep + jitter * 0.015f,  // round the perimeter
                2 => (1f - a.Facing) * p.Sweep + jitter * 0.015f,  // a wave from the hit
                3 => jitter * 0.02f,  // all at once
                _ => L.Stagger + 0.012f * a.LayerIdx + jitter * 0.02f,
            };
            if (a.Active) active++;
        }

        // A shock always has body: if the roll left too few arcs, call up the ones facing the hit.
        while (active < MinActive)
        {
            int best = -1;
            for (int n = 0; n < ArcCount; n++)
                if (!_arcs[n].Active && (best < 0 || _arcs[n].Facing > _arcs[best].Facing)) best = n;
            if (best < 0) break;
            _arcs[best].Active = true;
            active++;
        }
        _dirty = false;
    }

    /// A shock: the planned arcs strike (a hair apart, in plan order) and the view is thrown away from the hit.
    void Shock(float at)
    {
        _fired = _plan;
        _shockAt = at;
        _shockCount++;
        _spasmAngle = _fired.HitAngle + PI;  // thrown away from where it came from
        for (int k = 0; k < SpasmAt.Length; k++)
        {
            _spT[k] = SpasmAt[k] * HashRange(_fired.Seed + 70 + k, 0.85f, 1.15f);
            _spG[k] = SpasmGain[k] * HashRange(_fired.Seed + 80 + k, 0.75f, 1.25f);
        }
        _nextShock = at + HashRange(_seed + _shockCount * 97 + 6, ShockMin, ShockMax);
        _nextStray = at + 2.6f;

        for (int i = 0; i < ArcCount; i++)
        {
            if (!_arcs[i].Active) continue;
            _arcs[i].ZapStart = at + _arcs[i].Stagger;
            _arcs[i].ZapPower = _arcs[i].RollPower;
            _arcs[i].ZapLeader = _fired.Leader;
            _arcs[i].ZapRestrikes = _fired.Restrikes;
            _arcs[i].ZapId++;
        }

        _plan = RollPlan(_shockCount, false);
        _dirty = true;
    }

    /// A stray: one arc (not from the faint far layer) fires alone at about half strength; no flash, no spasm.
    void Stray(float age, Vector2 size)
    {
        float shortSide = Min(size.X, size.Y);
        int first = (int)(Hash01(_seed + _shockCount * 331 + (int)(age * 10f)) * 9f) % 9;
        for (int k = 0; k < 9; k++)
        {
            int pick = 3 + (first + k) % 9;  // arcs 3-11: everything but the faint far layer
            if (VisibleLength(_paths[pick], size, out float reach) < 0.40f * shortSide || reach < 0.05f * shortSide) continue;
            _arcs[pick].ZapStart = age;
            _arcs[pick].ZapPower = 0.55f;
            _arcs[pick].ZapLeader = DefaultLeader;
            _arcs[pick].ZapRestrikes = 1;
            _arcs[pick].ZapId++;
            return;
        }
    }

    /// Path length in px on screen, and how far in from the nearest edge its deepest point reaches.
    static float VisibleLength(StrandPath path, Vector2 size, out float reach)
    {
        float len = 0f;
        reach = 0f;
        for (int i = 0; i < path.Count; i++)
        {
            Vector2 a = path.Points[i];
            float edge = Min(Min(a.X, size.X - a.X), Min(a.Y, size.Y - a.Y));
            reach = Max(reach, edge);
            if (i == 0) continue;
            Vector2 b = path.Points[i - 1];
            bool ia = a.X >= 0f && a.Y >= 0f && a.X <= size.X && a.Y <= size.Y;
            bool ib = b.X >= 0f && b.Y >= 0f && b.X <= size.X && b.Y <= size.Y;
            if (ia && ib) len += Vector2.Distance(a, b);
        }
        return len;
    }

    /// 0 while the screen is quiet, rising to 1 over the ChargeLead seconds before the next shock.
    float Charge(float age)
    {
        float c = Saturate(1f - (_nextShock - age) / ChargeLead);
        return c * c * (3f - 2f * c);
    }


    /// Lighting after a shock: a quick flash, usually one weaker re-flash (two in all, to stay safe), then a slower wash.
    float ShockLight(float tau, out float flash)
    {
        flash = 0f;
        if (tau < 0f) return 0f;
        float f1 = Exp(-tau / 0.07f);
        float f2 = _fired.ReFlash && tau >= 0.22f ? 0.45f * Exp(-(tau - 0.22f) / 0.07f) : 0f;
        flash = Max(f1, f2) * _fired.FlashScale;
        return flash + 0.35f * Exp(-tau / 0.60f);
    }

    /// The spasm: the view snaps to a new offset at each spasm time, ringing out after the last with a shiver.
    Vector2 Spasm(float tau, out float punch)
    {
        punch = 0f;
        if (tau < 0f || tau > 1.2f) return Vector2.Zero;
        punch = Exp(-tau / 0.10f);

        float amp = ShakeAmp * _f.Px * _fired.Power;
        int k = 0;
        while (k + 1 < _spT.Length && tau >= _spT[k + 1]) k++;
        Vector2 cur = Offset(k, amp);
        Vector2 prev = k > 0 ? Offset(k - 1, amp) : Vector2.Zero;
        float snap = Smooth((tau - _spT[k]) / 0.016f);
        Vector2 v = prev + (cur - prev) * snap;
        if (k == _spT.Length - 1) v *= Exp(-Max(0f, tau - _spT[k] - 0.016f) / 0.20f);

        float shiver = Exp(-tau / 0.40f) * Tremor * _f.Px;
        int tick = (int)(tau * 55f);
        v += new Vector2(Bolt.Lattice(_seed + 7, tick, _shockCount), Bolt.Lattice(_seed + 8, tick, _shockCount)) * shiver;
        return v;
    }

    Vector2 Offset(int k, float amp)
    {
        float a = _spasmAngle + k * 2.4f;  // each snap goes somewhere new, not back and forth
        return Dir(a) * (_spG[k] * amp);
    }

    /// One arc's strike, as a function of the seconds since it fired: a dim leader runs the channel
    static void Envelope(float tau, float power, float leader, int restrikes, out float reveal, out float level, out float glow, out float agit, out float width, out float surgeAt, out float surgeGain)
    {
        reveal = level = glow = agit = 0f;
        width = 0.6f;
        surgeAt = surgeGain = 0f;
        if (tau < 0f || tau > ZapSeconds) return;

        reveal = Saturate(tau / leader);
        float since = tau - leader;
        if (since < 0f)
        {
            level = 0.30f * power;
            agit = 1f;
            return;
        }

        float re = 0f;
        for (int k = 0; k < restrikes && k < RestrikeGain.Length; k++)
        {
            float t = 0.13f + 0.19f * k;
            if (since >= t) re += RestrikeGain[k] * Exp(-(since - t) / 0.07f);
            if (since >= t && since < t + 0.04f)
            {
                float u = (since - t) / 0.04f;
                surgeAt = (k & 1) == 0 ? u : 1f - u;  // each re-strike runs the other way
                surgeGain = RestrikeSurge[k] * power;
            }
        }
        float dying = 1f - Smooth((since - 0.85f) / 0.55f);
        level = power * (Exp(-since / 0.11f) + 0.55f * Exp(-since / 0.55f) + re) * dying;
        glow = power * 0.9f * Exp(-since / 0.45f) * (1f - Smooth((since - 1.0f) / 0.8f));
        agit = Saturate(power * (0.25f + 0.75f * Exp(-since / 0.30f)));
        width = 0.60f + 0.40f * Saturate(level);

        if (since < 0.05f) { surgeAt = 1f - since / 0.05f; surgeGain = 2.4f * power; }  // the return stroke: far end back to the start
    }


    void EmitAtmosphere(EffectScene scene, float tau, float flash, float light, float charge)
    {
        float castIn = Smooth(_f.Age / 0.40f);

        scene.RequestVignette(StormColor.Vignette, 0.14f, _f.Alpha * (0.14f + 0.20f * light + 0.10f * charge) * castIn, priority: 12, _f.Color);

        // Edge light follows the smoothed lighting of the whole view, never an individual flicker.
        scene.EdgeSpill(_f.Size, _f.Short * 0.12f, StormLight, 0.10f * _f.Alpha * castIn * (0.32f + 1.7f * light + 0.6f * charge * charge), _f.Color);

        if (tau < 0f) return;

        // The shock: a flash and (usually) a weaker re-flash, then the world going numb for a beat.
        scene.Wash(_f.Size, FlashTint, 0.26f * _fired.Power * flash * _f.Gate, _f.Color);

        float numb = Smooth(tau / 0.12f) * (1f - Smooth((tau - 0.20f) / 1.0f));
        scene.Wash(_f.Size, NumbTint, 0.18f * _fired.Power * numb * _f.Gate, _f.Color);
    }

    /// The far layer: a deck of dark cloud that only shows when the shock lights it from inside.
    void EmitHaze(EffectScene scene, float light, float charge)
    {
        ref readonly LayerCamera cam = ref _view.Cam;
        float px = _f.Px, dist = CameraDistance * px;
        float ramp = Smooth(_f.Age / 0.40f) * (1f - Smooth(_f.Leave));
        if (ramp <= 0.002f) return;

        float shortSide = Min(_f.Size.X, _f.Size.Y);
        Vector2 c = _f.Size * 0.5f;
        for (int i = 0; i < HazeCount; i++)
        {
            int s = _seed + i * 4217 + 91;
            float h = HashRange(s + 1, HazeHeightA, HazeHeightB) * px;
            float pf = Max(0.12f, 1f - h / dist);
            float perimeter = (i + Hash01(s + 2) * 0.8f) * (4f / HazeCount);
            Vector2 at0 = ScreenEdges.FromPerimeter(_f.Size, perimeter, -shortSide * 0.07f, out _);
            Vector2 drift = new(Sin(_f.Age * 0.11f + i) * 26f * px, Cos(_f.Age * 0.09f + i * 1.7f) * 20f * px);
            Vector2 at = cam.Project((at0.X - c.X) * pf + drift.X, (at0.Y - c.Y) * pf + drift.Y, h, out float scale);

            float period = HashRange(s + 3, 8f, 13f);
            float cycle = _f.Age / period + Hash01(s + 4);
            cycle -= Floor(cycle);

            scene.AddParticle(new ParticlePrimitive
            {
                Position = at, Size = HashRange(s + 5, 440f, 780f) * px * scale, AgeRatio = cycle,
                Brightness = _f.Alpha * ramp * (0.06f + 0.62f * light + 0.18f * charge), Seed = s, Role = PrimitiveRole.Haze, ColorOverride = _f.Color,
            });
        }
    }


    void EmitArcs(EffectScene scene, float tau, float charge, float quiet)
    {
        ref readonly LayerCamera cam = ref _view.Cam;
        float px = _f.Px, dist = CameraDistance * px;
        Vector2 c = _f.Size * 0.5f;
        float overhang = _f.Short * AnchorOverhang;
        float margin = AnchorMargin * px;
        float shockEnv = tau >= 0f ? Exp(-tau / 0.25f) * _fired.Power : 0f;
        int thrash = (int)(Max(tau, 0f) * 30f);
        // Idle streamers flicker at the edges even when nothing is about to happen
        float stream = (0.22f + 0.78f * Smooth(charge)) * quiet;

        for (int i = 0; i < ArcCount; i++)
        {
            ref Arc a = ref _arcs[i];
            StrandPath path = _paths[i];

            // Layout is written as what the viewer sees
            float h = a.Height * px;
            float pf = Max(0.12f, 1f - h / dist);
            Vector2 A = KeepOffscreen((ScreenEdges.FromPerimeter(_f.Size, a.P0, overhang, out _) - c) * pf, h, in cam, _f.Size, margin);
            Vector2 B = KeepOffscreen((ScreenEdges.FromPerimeter(_f.Size, a.P0 + a.Span, overhang, out _) - c) * pf, h, in cam, _f.Size, margin);
            Vector2 toCentre = -(A + B) * 0.5f;
            float tcl = toCentre.Length();
            Vector2 inward = tcl > 1e-3f ? toCentre / tcl : Vector2.UnitY;
            Vector2 bow = inward * (a.Bulge * _f.Short * pf * (1f + 0.10f * Sin(_f.Age * 0.9f + a.WobblePhase)));

            // A shock bends an arc hard every which way for a moment (random each 1/30 s, not a sine).
            float tw = Bolt.Lattice(a.Seed, 0, thrash) * TwitchAmp * px * pf * shockEnv;
            var wobble = new RingWobble(5f * px * pf + tw, 1, a.WobblePhase + 0.9f * _f.Age, 2f * px * pf + 0.4f * tw, 2, a.WobblePhase * 1.7f - 1.3f * _f.Age);
            SigilGeometry.Span(path, ArcSegments, in cam, A, B, bow, h, in wobble);
            float scale = cam.ScaleAt(h);
            _arcScale[i] = scale;
            MeasureVisible(i, path, _f.Size);

            // Where is this arc in its life?
            float arcTau = _f.Age - a.ZapStart;
            bool zapping = arcTau >= 0f && arcTau <= ZapSeconds;
            float leader = zapping ? a.ZapLeader : DefaultLeader;
            float reveal, level, glow, agit, widthMul, surgeAt, surgeGain;
            if (zapping)
            {
                Envelope(arcTau, a.ZapPower, leader, a.ZapRestrikes, out reveal, out level, out glow, out agit, out widthMul, out surgeAt, out surgeGain);
                agit = Saturate(agit * _fired.Violence);
            }
            else
            {
                // Between shocks: short dim streamers from the anchors of the arcs the next shock will strike
                reveal = level = glow = agit = surgeAt = surgeGain = 0f;
                widthMul = 0.6f;
                if (a.Active && a.StreamerOn && stream > 0.04f)
                {
                    int tick = (int)Floor(_f.Age * 9f + a.WobblePhase * 3f);
                    if (Hash01(a.Seed + tick * 37) < 0.12f + 0.65f * stream)
                    {
                        reveal = (0.15f + 0.20f * stream) * (0.5f + 0.5f * Hash01(a.Seed + tick * 53 + 1));
                        level = (0.14f + 0.50f * stream);
                        agit = 0.15f + 0.50f * stream;
                    }
                }
            }

            if (_f.Leave > 0f) reveal = Min(reveal, 1f - 0.85f * _f.Leave);
            _arcReveal[i] = reveal;
            _arcLevel[i] = level;
            if (reveal <= 0.001f || (level <= 0.01f && glow <= 0.01f)) continue;

            // Link count is pinned (width follows arc length), so links never re-space as the stack zooms or tilts.
            float width = a.Width * widthMul * path.Length / (1.2f * HalfLinks);
            float bright = _f.Alpha * a.Bright * level;

            if (level > 0.01f)
                scene.AddStroke(new StrokePrimitive
                {
                    Path = path, Role = PrimitiveRole.MainStroke, Reveal = reveal, WidthHint = width,
                    Brightness = bright, Seed = a.Seed + 22, Phase = i * 0.7f, Depth = a.Depth, Agitation = agit,
                    TipFlare = reveal < 0.999f ? 1f : 0f, SurgeAt = surgeAt, SurgeGain = surgeGain, ColorOverride = _f.Color,
                });

            // The afterglow: the channel's heat, which outlasts the bolt.
            if (reveal >= 0.999f && glow > 0.02f && _f.Leave <= 0f)
                scene.AddStroke(new StrokePrimitive
                {
                    Path = path, Role = PrimitiveRole.Halo, Reveal = 1f, WidthHint = width * HaloWidthOverArc,
                    Brightness = _f.Alpha * a.Bright * glow * 0.50f, Seed = a.Seed + 21, Phase = i * 0.9f + 2f, Depth = a.Depth, Agitation = 0.2f, ColorOverride = _f.Color,
                });

            // The anchors: a flare where each end meets the screen's edge, and on a strike a spray of sparks.
            if (level <= 0.01f) continue;
            bool haveA = ScreenEdges.TryFindEntry(path, _f.Size, out Vector2 pa, out Vector2 ia);
            bool streamer = reveal < 0.999f;
            Vector2 pb = default, ob = default;
            bool haveB = !streamer && ScreenEdges.TryFindExit(path, _f.Size, out pb, out ob);

            float strike = zapping ? Exp(-Max(0f, arcTau - leader) / 0.12f) : 0f;
            float flareSize = (streamer ? 7f : 9f + 40f * strike * a.ZapPower) * px * scale;
            float flareBright = _f.Alpha * a.Bright * (0.30f + 0.70f * Min(level, 1.6f));
            if (haveA) AddFlare(scene, pa + ia * (4f * px), flareSize, flareBright, a.Seed + 31, _f.Color);
            if (haveB) AddFlare(scene, pb - ob * (4f * px), flareSize, flareBright, a.Seed + 32, _f.Color);

            if (zapping && arcTau >= leader && a.StruckId != a.ZapId)
            {
                a.StruckId = a.ZapId;
                if (haveA) AddStrike(scene, pa, ia, 0.6f * a.ZapPower, _f.Alpha, a.Seed + 41 + a.ZapId, _f.Color);
                if (haveB) AddStrike(scene, pb, -ob, 0.4f * a.ZapPower, _f.Alpha, a.Seed + 42 + a.ZapId, _f.Color);
            }
        }
    }

    /// Records which stretch of an arc is on screen (fractions of its length), so crackles land where seen.
    void MeasureVisible(int i, StrandPath path, Vector2 size)
    {
        int first = -1, last = -1;
        for (int k = 0; k < path.Count; k++)
        {
            Vector2 p = path.Points[k];
            if (p.X < 4f || p.Y < 4f || p.X > size.X - 4f || p.Y > size.Y - 4f) continue;
            if (first < 0) first = k;
            last = k;
        }
        if (first < 0 || last <= first) { _visA[i] = _visB[i] = -1f; return; }
        float inv = 1f / (path.Count - 1);
        _visA[i] = first * inv;
        _visB[i] = last * inv;
    }

    /// Pushes a plane point outward (away from the centre) until, as the camera projects it
    static Vector2 KeepOffscreen(Vector2 plane, float h, in LayerCamera cam, Vector2 size, float margin)
    {
        for (int it = 0; it < 5; it++)
        {
            Vector2 s = cam.Project(plane.X, plane.Y, h, out float scale);
            float inside = Min(Min(s.X, size.X - s.X), Min(s.Y, size.Y - s.Y));  // above 0 = on screen
            float need = inside + margin;  // px still to travel outward
            if (need <= 0f) break;
            float len = plane.Length();
            if (len < 1e-3f) break;
            plane += plane / len * (need / Max(scale, 0.2f) * 1.05f);
        }
        return plane;
    }

    static void AddFlare(EffectScene scene, Vector2 at, float size, float brightness, int seed, Vector4? color) =>
        scene.AddParticle(new ParticlePrimitive
        {
            Position = at, Size = size, AgeRatio = 0.5f, Brightness = brightness,
            Seed = seed, Role = PrimitiveRole.Flash, ColorOverride = color,
        });

    static void AddStrike(EffectScene scene, Vector2 at, Vector2 inward, float strength, float alpha, int seed, Vector4? color) =>
        scene.AddImpact(new ImpactPrimitive
        {
            StrokeRole = PrimitiveRole.MainStroke, Position = at, Direction = inward, Strength = strength,
            Brightness = alpha, Seed = seed, ColorOverride = color,
        });

    // the idle crackle

    /// Short crackles that hop off the arcs and die, placed on the on-screen part of each arc; stateless.
    void EmitCrawlers(EffectScene scene, float tau, float charge, float quiet)
    {
        float ramp = Smooth((_f.Age - 0.20f) / 0.5f) * (1f - Smooth(_f.Leave));
        if (ramp <= 0.002f) return;
        float after = tau >= 0f ? Exp(-tau / 0.5f) * _fired.Power : 0f;
        float chance = 0.26f * quiet + 0.45f * charge + 0.90f * after;

        for (int slot = 0; slot < CrawlSlots; slot++)
        {
            float rate = 3.2f + 3.0f * Hash01(slot * 13 + 1);
            float x = _f.Age * rate + Hash01(slot * 7 + 2) * 10f;
            int epoch = (int)Floor(x);
            float f = x - epoch;
            if (f > 0.7f) continue;

            int hs = _seed + slot * 9173 + epoch * 7919;
            if (Hash01(hs + 1) > chance) continue;

            int ai = (int)(Hash01(hs + 2) * ArcCount) % ArcCount;
            for (int tries = 0; tries < ArcCount && _visB[ai] <= _visA[ai]; tries++) ai = (ai + 1) % ArcCount;
            if (_visB[ai] <= _visA[ai]) continue;
            StrandPath path = _paths[ai];

            // Near an end of the visible stretch while quiet (they hop off the edges), anywhere once the arc is lit.
            float lit = Min(_arcLevel[ai], 1.6f);
            float r = Hash01(hs + 3);
            float span = _visB[ai] - _visA[ai];
            float u = lit > 0.3f ? _visA[ai] + span * r
                                 : _visA[ai] + span * (r < 0.5f ? 0.28f * r * 2f : 1f - 0.28f * (r - 0.5f) * 2f);
            path.SampleAtArc(u * path.Length, out Vector2 pos, out Vector2 tan);

            float side = Sign(hs + 4);
            Vector2 dir = Rotate(tan, side * (0.9f + 0.9f * Hash01(hs + 5)));
            float half = (9f + 8f * Hash01(hs + 6)) * _f.Px * _arcScale[ai];

            scene.AddParticle(new ParticlePrimitive
            {
                Position = pos + dir * (half * 0.9f), Size = half, AgeRatio = f / 0.7f,
                Brightness = _f.Alpha * ramp * (0.30f * quiet + 0.50f * charge + 0.90f * lit),
                Seed = hs, Role = PrimitiveRole.Arc, Rotation = Atan2(dir.X, -dir.Y), ColorOverride = _f.Color,
            });
        }
    }

    /// Bolts surging along the screen edges: real lightning strands (same material, forks, glow and core as the arcs).
    void EmitEdgeArcs(EffectScene scene, float charge, float quiet)
    {
        float ramp = Smooth((_f.Age - 0.6f) / 0.8f) * (1f - Smooth(_f.Leave)) * quiet;
        if (ramp <= 0.002f) return;
        float px = _f.Px;
        float perimeter = 2f * (_f.Size.X + _f.Size.Y);
        float margin = 30f * px;

        for (int slot = 0; slot < EdgeSlots; slot++)
        {
            float period = 1.7f + 1.3f * Hash01(slot * 17 + 3);
            float x = _f.Age / period + Hash01(slot * 29 + 5);
            int epoch = (int)Floor(x);
            float f = x - epoch;
            const float liveFrac = 0.50f;  // each cycle a bolt is up for this share of it
            if (f > liveFrac) continue;

            int hs = _seed + slot * 7717 + epoch * 104729;
            if (Hash01(hs + 1) > 0.70f + 0.25f * charge) continue;

            float t = f * period;  // seconds since it struck
            float life = liveFrac * period;  // seconds it lasts

            // Where: an edge (more often a long one), a stretch clear of the corners, and how far it bows in.
            float pick = Hash01(hs + 2) * perimeter;
            int edge = 0;
            float edgeLen = _f.Size.X;
            while (edge < 3 && pick >= edgeLen) { pick -= edgeLen; edge++; edgeLen = (edge & 1) == 0 ? _f.Size.X : _f.Size.Y; }
            float len = Min((280f + 340f * Hash01(hs + 3)) * px, edgeLen - 2f * margin - 1f);
            if (len < 60f * px) continue;
            float along0 = margin + Hash01(hs + 4) * (edgeLen - 2f * margin - len);
            bool flip = Hash01(hs + 5) < 0.5f;  // which end the leader sets out from
            float bow = (28f + 55f * Hash01(hs + 6)) * px;

            StrandPath path = _edgePaths[slot];
            for (int i = 0; i < EdgePoints; i++)
            {
                float u = i / (float)(EdgePoints - 1);
                float along = along0 + len * (flip ? 1f - u : u);
                float depth = -3f * px + bow * Pow(Max(0f, Sin(PI * u)), 0.8f);  // ends touch the border (sin(pi) is a hair negative; a negative base to 0.8 is NaN)
                path.Points[i] = EdgePoint(_f.Size, edge, along, depth);
            }
            path.Count = EdgePoints;
            path.BuildArc();

            // A quick leader, then crackle and pulse (a surge every ~0.25 s, alternating direction), then it dies away.
            const float leader = 0.10f;
            float reveal = Saturate(t / leader);
            float fade = 1f - Smooth((t - (life - 0.38f)) / 0.38f);
            float flick = 0.75f + 0.25f * Hash01(hs * 13 + (int)(_f.Age * 14f));
            float level = (0.34f + 0.40f * charge) * ramp * fade * flick;
            if (level <= 0.01f) continue;

            float surgeAt = 0f, surgeGain = 0f;
            float ts = t - leader;
            if (ts >= 0f)
            {
                const float surgePeriod = 0.27f;
                int k = (int)(ts / surgePeriod);
                float u = (ts - k * surgePeriod) / surgePeriod;
                surgeAt = (k & 1) == 0 ? u : 1f - u;
                surgeGain = 0.9f + 0.4f * charge;
            }

            scene.AddStroke(new StrokePrimitive
            {
                Path = path, Role = PrimitiveRole.Edge, Reveal = reveal, WidthHint = (16f + 8f * Hash01(hs + 7)) * px,
                Brightness = _f.Alpha * level, Seed = hs, Phase = slot * 0.9f, Depth = 0f, Agitation = reveal < 0.999f ? 1f : 0.35f + 0.35f * charge,
                TipFlare = reveal < 0.999f ? 1f : 0f, SurgeAt = surgeAt, SurgeGain = surgeGain, ColorOverride = _f.Color,
            });

            // Anchored: a small flash of light where each end meets the border.
            float anchor = _f.Alpha * level * (0.9f + 0.6f * (1f - Smooth(t / 0.25f)));
            AddFlare(scene, EdgePoint(_f.Size, edge, along0, 4f * px), 11f * px, anchor, hs + 8, _f.Color);
            AddFlare(scene, EdgePoint(_f.Size, edge, along0 + len, 4f * px), 11f * px, anchor, hs + 9, _f.Color);
        }
    }

    /// A point on the screen's border: edge 0 top, 1 right, 2 bottom, 3 left (each clockwise).
    static Vector2 EdgePoint(Vector2 size, int edge, float along, float depth) => edge switch
    {
        0 => new Vector2(along, depth),
        1 => new Vector2(size.X - depth, along),
        2 => new Vector2(size.X - along, size.Y - depth),
        _ => new Vector2(depth, size.Y - along),
    };

    /// Static pops at the edges: a small crackle and a 0.2 s flash of light somewhere along the border.
    void EmitPops(EffectScene scene, float charge, float quiet)
    {
        float ramp = Smooth((_f.Age - 0.6f) / 0.8f) * (1f - Smooth(_f.Leave)) * quiet;
        if (ramp <= 0.002f) return;
        float px = _f.Px, perimeter = 2f * (_f.Size.X + _f.Size.Y);

        for (int slot = 0; slot < PopSlots; slot++)
        {
            float rate = 0.7f + 0.9f * Hash01(slot * 19 + 1);
            float x = _f.Age * rate + Hash01(slot * 23 + 2) * 10f;
            int epoch = (int)Floor(x);
            float f = x - epoch;
            if (f > 0.25f) continue;

            int hs = _seed + slot * 5381 + epoch * 7907;
            if (Hash01(hs + 1) > 0.55f + 0.40f * charge) continue;

            float inset = (8f + 40f * Hash01(hs + 3)) * px;
            Vector2 p = PerimeterPoint(_f.Size, Hash01(hs + 2) * perimeter, inset, out _);
            float ar = f / 0.25f;
            float k = _f.Alpha * ramp * (0.55f + 0.45f * charge);
            float ang = Hash01(hs + 4) * Tau;

            scene.AddParticle(new ParticlePrimitive
            {
                Position = p, Size = (16f + 16f * Hash01(hs + 5)) * px, AgeRatio = ar, Brightness = k,
                Seed = hs, Role = PrimitiveRole.Arc, Rotation = ang, ColorOverride = _f.Color,
            });
            scene.AddParticle(new ParticlePrimitive
            {
                Position = p, Size = (12f + 8f * Hash01(hs + 6)) * px, AgeRatio = ar, Brightness = k * 0.85f,
                Seed = hs + 3, Role = PrimitiveRole.Flash, ColorOverride = _f.Color,
            });
        }
    }

    /// A point inset px inside the screen's border, s round it (clockwise from the top-left corner).
    static Vector2 PerimeterPoint(Vector2 size, float s, float inset, out Vector2 tangent)
    {
        float w = size.X, h = size.Y, perimeter = 2f * (w + h);
        s %= perimeter;
        if (s < 0f) s += perimeter;
        if (s < w) { tangent = Vector2.UnitX; return new(s, inset); }
        s -= w;
        if (s < h) { tangent = Vector2.UnitY; return new(w - inset, s); }
        s -= h;
        if (s < w) { tangent = -Vector2.UnitX; return new(w - s, h - inset); }
        s -= w;
        tangent = -Vector2.UnitY;
        return new(inset, h - s);
    }

    // Static charge hanging at every depth: it twinkles, builds with the charge and flares with a shock.
    void EmitMotes(EffectScene scene, float light, float charge)
    {
        ref readonly LayerCamera cam = ref _view.Cam;
        float ramp = Smooth((_f.Age - 0.20f) / 1.0f) * (1f - Smooth(_f.Leave));
        float energy = Min(1.3f, 0.26f + 0.60f * charge + 0.80f * light);
        _motes.Emit(scene, in cam, CameraDistance * _f.Px, _f.Size, _f.Px, _f.Age, _f.Alpha * ramp * energy, blurDim: 0.65f, twinkle: 0.35f, _f.Color);
    }
}

/// Electricity: rust to burnt orange, amber and a pale yellow-white core (the vanilla paralysis spark).
internal static class StormColor
{
    /// Light, dim to hot: 0 = deep rust, 0.3 = burnt orange, 0.55 = vivid orange, 0.78 = amber, 1 = pale yellow-white.
    public static readonly Palette Glow = new(
        (0.00f, 0.34f, 0.080f, 0.010f),
        (0.30f, 0.78f, 0.300f, 0.020f),
        (0.55f, 1.00f, 0.560f, 0.070f),
        (0.78f, 1.00f, 0.800f, 0.200f),
        (1.00f, 1.00f, 0.975f, 0.760f));

    /// Edge tint for the screen's vignette: very dark umber.
    public static readonly uint Vignette = Pack(0.030f, 0.014f, 0.002f);

    /// The white-hot flash a strike lands with (yellow-tinged, so it stays chromatic under a colour override).
    public static readonly uint Flash = Pack(1.00f, 0.96f, 0.80f);
}

internal sealed class StormMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // A charged cloud deck: dark umber lit to amber by flashes the effect drives via Brightness.
        new ParticlePuff("particle.thunderhead", new[] { "thunderhead", "thundercloud", "stormcloud", "storm" },
            new ParticlePuff.Look(
                Warm: Pack(0.95f, 0.62f, 0.24f), Cool: Pack(0.075f, 0.055f, 0.045f), CoolSpan: 0.60f,
                GrowFrom: 0.60f, GrowBy: 0.50f, FadeIn: 0.30f, FadeOutAt: 0.55f,
                Alpha: 0.36f, Squash: 0.55f, Irregular: 0.35f, MinSize: 2f,
                Highlight: Pack(1.00f, 0.86f, 0.56f), Thin: 0.12f),
            new StrokeEmission(Role: PrimitiveRole.Haze,
                DensityPer100px: 0.35f,
                SpeedMin: 4f, SpeedMax: 12f,
                LifespanMin: 2.4f, LifespanMax: 4.4f,
                SizeMin: 16f, SizeMax: 30f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new StrokeGlow("stroke.corona", StormColor.Glow, "corona", "flare", "flares"),
        new ParticleMote("particle.static", StormColor.Glow, false, "static", "plasma", "ions"),
    };
}
