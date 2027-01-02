namespace RealDebuffs.Effects;

/// Doom: a summoning. In the world, a burning star on the ground round the character, horns and skulls heaving up before them (Hellscape), and
/// on the glass a sigil of blood that runs out with the time left (DoomCountdown.cs). Without a camera, the older circle over the screen.
public sealed partial class DoomEffect : SceneEffect, IUsesWorld, IReceivesTimer, IUsesHotbar
{
    // The blood ring is what a "made of X" phrase replaces; a particle in that phrase also replaces the hellfire.
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Stroke(PrimitiveRole.MainStroke, "Blood ring", "stroke.blood", hero: true),
        Slot.Stroke(PrimitiveRole.Halo, "Ring glow", "stroke.hellglow"),
        Slot.Stroke(PrimitiveRole.Edge, "Star and circle", "stroke.magma"),
        Slot.Stroke(PrimitiveRole.Inscription, "Outer rings", "stroke.brand"),
        Slot.Stroke(PrimitiveRole.Horn, "Horns", "stroke.horn"),
        Slot.Particle(PrimitiveRole.Ember, "Hellfire", "particle.hellfire", modifier: true),
        Slot.Particle(PrimitiveRole.Cinder, "Cinders", "particle.cinder"),
        Slot.Particle(PrimitiveRole.Smoke, "Smoke", "particle.brimstone"),
        Slot.Particle(PrimitiveRole.Rune, "Runes", "particle.hellrune"),
        Slot.Particle(PrimitiveRole.Mote, "Floating embers", "particle.hellmote"),
        Slot.Particle(PrimitiveRole.Goop, "Blood", "particle.blood"),
        Slot.Particle(PrimitiveRole.Candle, "Candles", "particle.candle"),
        Slot.Region(RegionKind.EdgeGlow, "Firelight", "region.hellglow"),
        Slot.Region(RegionKind.FlatFill, "Hellscape", "region.hellscape"),
    ];

    const float CameraDistance = 1500f;  // px at 1080p; smaller = stronger perspective
    readonly SigilView _view = new(new SigilSway(BaseTilt: 0.17f, TiltSway: 0.030f, Precession: 0.17f, LurchTilt: 0.22f, LurchSeconds: 1.0f, BreathBase: 0.92f, BreathAmp: 0.08f), CameraDistance);

    // layout: what the viewer sees: Radii are fractions of the short side as they land on screen
    const float FarHeight = -360f, BloodHeight = -150f, BandHeight = -55f, CircleHeight = 40f;
    const float FarRadius = 0.80f, BloodRadius = 0.545f, BandOuter = 0.490f, BandInner = 0.430f, RuneRadius = 0.460f, CircleRadius = 0.375f;

    // Spin, rad/s, per layer (signs alternate so neighbours turn against each other).
    const float FarSpin = 0.035f, BandSpin = 0.045f, CircleSpin = -0.040f;

    // the hero ring

    // line weights, px at 1080p (the glowing width; a physical material reads them as diameters)
    const float FarWidth = 9f, BandWidth = 8f, CircleWidth = 12f, StarWidth = 11f, FireGlowWidth = 66f;

    // the cast: when each piece starts being drawn, and how long the pen takes
    const float BloodStart = 0.06f,  BloodSecs = 1.35f, FarStart = 0.12f,    FarSecs = 1.15f;
    const float BandStart = 0.35f,   BandSecs = 1.00f, CircleStart = 0.60f, CircleSecs = 1.00f;
    const float StarStart = 0.85f,   StarSecs = 1.15f;
    const float IgniteAt = StarStart + StarSecs;  // the star closes: the circle takes light

    // runes
    const float RuneSize = 25f;  // half-height in px at 1080p
    const int   MaxRunes = 40;

    // candles
    const float CandleSize = 15f;  // the pillar's half-width in px at 1080p
    const float LightGap = 0.14f;  // seconds between one candle taking and the next

    // hellfire: one ring of flame, px at 1080p; a material put in its place arrives as tongues round the circle
    const float FireHeight = 84f, FireWidth = 11f;
    const int   FireSites = 26;
    static readonly FlameLayer FlameBack = new(FlameLayer.Back, 1.65f, 1, 23f, 33f);
    static readonly FlameLayer FlameBody = new(FlameLayer.Body, 1.10f, 2, 17f, 26f);
    static readonly FlameLayer FlameFront = new(FlameLayer.Front, 0.82f, 2, 11f, 17f);

    // horns: rising from the bottom corners
    const float HornStart = IgniteAt + 0.35f, HornSecs = 1.6f;
    const int   HornPoints = 40;

    // the toll: every few seconds the circle charges and then tolls
    const float ChargeSecs = 0.9f;  // the build-up before it lands
    const float EchoDelay = 0.42f;  // seconds after the toll that a weaker echo can follow
    const float TollSpan = 3.2f;  // a toll has finished with by then; the next is rolled

    // floating embers
    const int   MoteCount = 36;

    static readonly uint Wash = Pack(0.070f, 0.004f, 0.010f);

    const int RingSegments = 128, BloodSegments = 160, StarMax = 9, Pens = 6;

    readonly StrandPath _far = new(RingSegments + 1);
    readonly StrandPath _blood = new(BloodSegments + 1);
    readonly StrandPath _bandOuter = new(RingSegments + 1), _bandInner = new(RingSegments + 1);
    readonly StrandPath _circle = new(RingSegments + 1);
    readonly StrandPath _star = new(StarMax + 1);
    readonly StrandPath _hornL = new(HornPoints), _hornR = new(HornPoints);
    float _hornLen, _hornCurl, _hornSkew, _hornBase;

    CastFrame _f;

    readonly FireDrift _drift;
    readonly Func<int, Vector2> _ringPos;

    readonly MoteField _motes = new(MoteCount, 160f, -420f, (14f, 46f), (10f, 38f), (1.6f, 3.6f));

    // The toll in progress (see UpdateToll): when it lands, how hard, which corner of the star it shakes from
    struct Toll { public float Charge, Hit, Echo, Power; public int Vertex; }
    Toll _toll;
    float _tollAt, _tollPower;
    int _tollIndex, _tollVertex, _tollFired = -1;
    bool _tollEcho;

    // Sparks thrown off the pen while it draws (burst only; the pen is wherever each reveal has got to).
    readonly ParticleSystem _sparks = new(72, 0xD0031, new ParticlePhysics(Gravity: new Vector2(0f, 900f), Drag: 0.9f));
    readonly Func<int, Vector2> _sparkPos, _sparkVel;
    readonly Vector2[] _pen = new Vector2[Pens];
    readonly bool[] _penOn = new bool[Pens];
    Vector2 _sparkAt;
    float _sparkNext;

    // per-cast layout
    int _seed, _starN, _starK, _runeCount;
    float _farAng, _bloodSeam, _bandAng, _circleAng;

    public DoomEffect() : base(DebuffKind.Doom, "Doom",
        "A star is burnt into the ground around you and set alight, horns and skulls heave up out of the earth, and a sigil of blood counts down the time you have left. In the last seconds it grows to fill the screen, and a wolf's skull rises in it to claim you.",
        PaintOrder.Doom, "Doom",
        keywords: ["doom", "doomed", "demonic", "damned", "condemned"], envelope: true)
    {

        // Cinders and smoke leave the circle itself, wherever it is on screen now.
        _ringPos = seed =>
        {
            int i = (int)((uint)seed % (uint)Math.Max(1, _circle.Count - 1));
            return _circle.Points[i] + new Vector2(HashRange(seed + 7, -14f, 14f), HashRange(seed + 8, -10f, 6f)) * _f.Px;
        };
        _drift = new(0xD0041, cinderMax: 40, smokeMax: 24, _ringPos, _ringPos);

        _sparkPos = _ => _sparkAt;
        _sparkVel = seed =>
        {
            float a = Hash01(seed + 5) * Tau;
            float sp = HashRange(seed + 6, 70f, 340f) * _f.Px;
            return new Vector2(Cos(a) * sp, Sin(a) * sp - 120f * _f.Px);
        };
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        if (f.Fresh) BeginCast(f.Seed);
        _drift.Px = f.Px;
        StepTimer(in f);
        _aura.Update(scene, in f);

        _toll = UpdateToll(f.Age);
        _view.Update(in f, extraTilt: 0.11f * _toll.Power * _toll.Hit + 0.04f * _toll.Echo);  // the toll thumps the whole stack

        EmitSeals(scene);
        if (_aura.On) { EmitInWorld(scene); EmitCurse(scene); return; }

        _f = new CastFrame(f.Size, f.Alpha * (1f - Smooth(Bite)), f.Gate, f.Leave, f.Leaving, f.Age, f.Time, f.Dt, f.Seed, f.Fresh, f.Resized, f.Color);       // the circle goes as the curse falls
        Span<ShockFront> fronts = stackalloc ShockFront[5];
        int frontCount = BuildFronts(fronts, f.Age, f.Short);

        EmitAtmosphere(scene);
        EmitCircle(scene, fronts[..frontCount]);

        float fire = FireLevel();
        EmitHorns(scene, fire);

        // Particles draw over every stroke, in the order they are submitted: far to near.
        EmitRunes(scene);
        _drift.EmitSmoke(scene, f.Time, f.Dt, f.Short, f.Alpha, fire, f.Color);
        if (scene.Gpu.Fx is { } fx && scene.Materials.IsDefault(Kind, PrimitiveRole.Ember)) RingOfFire(fx, fire);
        else { EmitFlames(scene, fire, back: true); EmitFlames(scene, fire, back: false); }
        EmitCandles(scene);
        EmitSparks(scene);
        EmitCinders(scene, fire);
        EmitMotes(scene);
        _f = f;
        EmitCurse(scene);
    }


    void BeginCast(int seed)
    {
        _seed = seed;

        _view.Begin(seed);

        // The star: usually the classic pentagram, now and then a heptagram or an octagram.
        float r = Hash01(seed + 3);
        (_starN, _starK) = r < 0.55f ? (5, 2) : r < 0.72f ? (7, 3) : r < 0.88f ? (7, 2) : (8, 3);

        _runeCount = 26 + (int)(Hash01(seed + 4) * 9f);

        // The horns: how long, how tightly they curl in, how much longer one is than the other, how thick.
        _hornLen = HashRange(seed + 40, 0.60f, 0.74f);
        _hornCurl = HashRange(seed + 41, 0.60f, 1.05f);
        _hornSkew = HashRange(seed + 42, -0.12f, 0.12f);
        _hornBase = HashRange(seed + 43, 0.105f, 0.130f);
        _farAng = Hash01(seed + 5) * Tau;
        _bloodSeam = Hash01(seed + 6) < 0.5f ? -PI * 0.5f : PI * 0.5f;
        _bandAng = Hash01(seed + 7) * Tau;
        _circleAng = Hash01(seed + 8) * Tau;

        _tollIndex = 0;
        _tollFired = -1;
        _tollAt = IgniteAt + 3.2f + 2.6f * Hash01(seed + 50);
        _tollPower = 1f;
        _tollVertex = (int)(Hash01(seed + 51) * _starN) % _starN;
        _tollEcho = true;

        _sparks.Clear();
        _sparkNext = 0f;
        _drift.Clear();

        _motes.Seed(seed);
    }

    /// The shocks through the stack: the circle igniting (outward) and a toll charging (drawn inward).
    int BuildFronts(Span<ShockFront> into, float age, float shortSide)
    {
        int n = 0;
        float ti = age - IgniteAt;
        if (ti > 0f && ti < 1.2f)
            into[n++] = new(shortSide * (0.04f + 1.5f * ti), shortSide * 0.07f, 1.2f * Pow(1f - ti / 1.2f, 1.4f));

        if (_toll.Charge > 0.01f)
            into[n++] = new(shortSide * (0.80f - 0.70f * _toll.Charge), shortSide * 0.08f, 0.55f * _toll.Charge * _toll.Power);

        float t = age - _tollAt;
        if (t >= 0f && t < 1.5f)
            into[n++] = new(shortSide * (0.03f + 1.55f * t), shortSide * 0.09f, 1.3f * _toll.Power * Pow(1f - t / 1.5f, 1.5f));
        float te = t - EchoDelay;
        if (_tollEcho && te >= 0f && te < 1.3f)
            into[n++] = new(shortSide * (0.03f + 1.45f * te), shortSide * 0.08f, 0.60f * _toll.Power * Pow(1f - te / 1.3f, 1.5f));
        return n;
    }


    /// The circle's cycle: charging (0..1 over the second before it lands), just struck (decaying), or at rest.
    Toll UpdateToll(float age)
    {
        if (age > _tollAt + TollSpan) RollToll(age);
        if (_left > 0f && _aura.On) TimeToll(age);

        float t = age - _tollAt;
        var r = new Toll { Power = _tollPower, Vertex = _tollVertex };
        if (t < 0f)
            r.Charge = Smooth(Saturate((t + ChargeSecs) / ChargeSecs));
        else
        {
            r.Hit = Exp(-t / 0.50f) * Smooth(t / 0.03f);
            float te = t - EchoDelay;
            if (_tollEcho && te > 0f) r.Echo = 0.55f * Exp(-te / 0.50f) * Smooth(te / 0.03f);
        }
        return r;
    }

    void RollToll(float age)
    {
        _tollIndex++;
        int s = _seed + _tollIndex * 7919;
        _tollAt = age + HashRange(s + 1, 6.5f, 10.5f);
        _tollPower = HashRange(s + 2, 0.75f, 1.25f);
        _tollVertex = (int)(Hash01(s + 3) * _starN) % _starN;
        _tollEcho = Hash01(s + 4) < 0.6f;
    }

    static float Prog(float age, float start, float secs) => Smooth(Saturate((age - start) / secs));


    void EmitAtmosphere(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        float castIn = Smooth(f.Age / 0.45f);
        float lit = Smooth((f.Age - IgniteAt + 0.2f) / 1.0f);

        // The vignette closes in as a toll charges and pumps as it lands.
        scene.RequestVignette(DoomColor.Vignette, 0.20f + 0.05f * _toll.Charge, Min(1f, f.Alpha * 0.80f * castIn * (_view.Breath + 0.30f * _toll.Charge + 0.30f * _toll.Hit)), priority: 22, f.Color);

        // A flat wash keeps the glow readable on a bright scene.
        scene.Wash(f.Size, Wash, (_aura.On ? 0.14f : 0.22f) * f.Alpha * castIn, f.Color);

        // The cast flash uses f.Gate so the fade-in can't swallow it.
        float flash = f.Age < 0.5f ? Exp(-f.Age / 0.10f) : 0f;
        scene.Flash(in f, DoomColor.Flash, 0.46f * flash * f.Gate);
        scene.Flash(in f, DoomColor.Flash, (0.18f * _toll.Power * _toll.Hit + 0.07f * _toll.Echo) * f.Alpha);

        // Firelight thrown up from below once the circle has caught.
        scene.Pool(f.Size, f.Short * 0.36f, 0u, Min(1f, (_aura.On ? 0.12f : 0.34f) * f.Alpha * lit * (_view.Breath + 0.45f * _toll.Hit)), f.Color);
    }


    void EmitCircle(EffectScene scene, ReadOnlySpan<ShockFront> fronts)
    {
        ref readonly CastFrame f = ref _f;
        ref readonly LayerCamera cam = ref _view.Cam;
        float px = _f.Px, dist = CameraDistance * px;
        Array.Clear(_penOn);

        // Far: one thin ring, nearly off the screen, that only shows at the sides.
        {
            float h = FarHeight * px, scale = cam.ScaleAt(h);
            float rs = FarRadius * f.Short;
            float reveal = Prog(f.Age, FarStart, FarSecs);
            float excite = ShockFront.Excite(fronts, rs);
            SigilGeometry.Ring(_far, RingSegments, in cam, SigilGeometry.PlaneRadius(rs, h, dist), h, _farAng + FarSpin * f.Age, RingWobble.None);
            scene.Ring(_far, PrimitiveRole.Inscription, _seed, 1, FarWidth * px * scale, f.Alpha * _view.Breath * 0.55f * (1f + 0.5f * excite), 0.65f, excite, reveal, 0f, f.Color);
        }

        // Blood: the hero ring, under a halo of its own so any material keeps the hell-light.
        {
            float h = BloodHeight * px;
            float rs = BloodRadius * f.Short;
            float reveal = Prog(f.Age, BloodStart, BloodSecs);
            float excite = ShockFront.Excite(fronts, rs);
            float bright = f.Alpha * _view.Breath;

            var wobble = new RingWobble(0.008f + 0.014f * excite, 3, _seed * 0.0007f - 0.30f * f.Age, 0.005f, 5, _seed * 0.0011f + 0.42f * f.Age);
            // The ring is round, so turning it shows only in its wobble, which already moves
            SigilGeometry.Ring(_blood, BloodSegments, in cam, SigilGeometry.PlaneRadius(rs, h, dist), h, _bloodSeam, in wobble);

            scene.HeroRing(_blood, _seed, reveal, bright, 0.95f, 0.30f, 0.06f, Saturate(excite * 0.8f), reveal < 0.999f ? 1f : 0f, f.Color, haloScale: 2.6f);
            TrackPen(0, _blood, reveal);
        }

        // Band: two thin rings with the runes between them (EmitRunes).
        {
            float h = BandHeight * px, scale = cam.ScaleAt(h);
            float eo = BandOuter * f.Short, ei = BandInner * f.Short;
            float ro = Prog(f.Age, BandStart, BandSecs), ri = Prog(f.Age, BandStart + 0.10f, BandSecs);
            float xo = ShockFront.Excite(fronts, eo), xi = ShockFront.Excite(fronts, ei);
            float bright = f.Alpha * _view.Breath;
            SigilGeometry.Ring(_bandOuter, RingSegments, in cam, SigilGeometry.PlaneRadius(eo, h, dist), h, _bandAng + BandSpin * f.Age, RingWobble.None);
            SigilGeometry.Ring(_bandInner, RingSegments, in cam, SigilGeometry.PlaneRadius(ei, h, dist), h, _bandAng + BandSpin * f.Age, RingWobble.None);
            scene.Ring(_bandOuter, PrimitiveRole.Inscription, _seed, 3, BandWidth * px * scale, bright * 0.80f * (1f + 0.5f * xo), 0.10f, xo, ro, 0f, f.Color);
            scene.Ring(_bandInner, PrimitiveRole.Inscription, _seed, 4, BandWidth * px * scale, bright * 0.80f * (1f + 0.5f * xi), 0.10f, xi, ri, 0f, f.Color);
            TrackPen(1, _bandOuter, ro);
            TrackPen(2, _bandInner, ri);
        }

        // Circle and star: the inner ring, and the star drawn in one stroke inside it.
        {
            float h = CircleHeight * px, scale = cam.ScaleAt(h);
            float rs = CircleRadius * f.Short;
            float planeR = SigilGeometry.PlaneRadius(rs, h, dist);
            float rc = Prog(f.Age, CircleStart, CircleSecs), rst = Prog(f.Age, StarStart, StarSecs);
            float excite = ShockFront.Excite(fronts, rs * 0.8f);
            float bright = f.Alpha * _view.Breath;
            float ang = _circleAng + CircleSpin * f.Age;

            SigilGeometry.Ring(_circle, RingSegments, in cam, planeR, h, ang, RingWobble.None);
            SigilGeometry.Star(_star, in cam, _starN, _starK, planeR, h, ang + PI * 0.5f);

            // Under the ring of fire, a glow the flames stand in.
            float fire = FireLevel();
            if (fire > 0.01f)
                scene.AddStroke(new StrokePrimitive
                {
                    Path = _circle, Role = PrimitiveRole.Halo, Reveal = 1f, WidthHint = FireGlowWidth * px * scale,
                    Brightness = Min(1f, f.Alpha * fire) * 0.80f, Seed = _seed + 23, Phase = 3f, Depth = 0f, Agitation = Saturate(excite), Closed = true, ColorOverride = f.Color,
                });

            scene.Ring(_circle, PrimitiveRole.Edge, _seed, 5, CircleWidth * px * scale, bright * 0.95f, 0f, excite, rc, 0f, f.Color, agitGain: 0.8f);
            scene.Ring(_star, PrimitiveRole.Edge, _seed, 6, StarWidth * px * scale, bright, 0f, excite, rst, 0f, f.Color, agitGain: 0.8f);
            TrackPen(3, _circle, rc);
            TrackPen(4, _star, rst);
        }
    }

    /// Remembers where the pen of this stroke is while it is still being drawn.
    void TrackPen(int i, StrandPath path, float reveal)
    {
        if (reveal <= 0.001f || reveal >= 0.999f) return;
        path.SampleAtArc(path.Length * reveal, out _pen[i], out _);
        _penOn[i] = true;
    }

    // runes

    void EmitRunes(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        ref readonly LayerCamera cam = ref _view.Cam;
        float px = _f.Px, dist = CameraDistance * px;
        float h = BandHeight * px;
        float shortSide = px * 1080f;
        float planeR = SigilGeometry.PlaneRadius(RuneRadius * shortSide, h, dist);
        float ang = _bandAng + BandSpin * f.Age;
        float reveal = Prog(f.Age, BandStart + 0.05f, BandSecs);
        int count = Math.Min(_runeCount, MaxRunes);

        for (int i = 0; i < count; i++)
        {
            // A rune lights as the pen reaches it, in the order it is drawn.
            float lit = Saturate(reveal * count - i + 0.5f);
            if (lit <= 0.001f) continue;

            float a = ang + Tau * i / count;
            Vector2 at = SigilGeometry.PointOn(in cam, planeR, h, a, out float scale, out Vector2 outward);
            int seed = _seed + i * 7919 + 13;

            // As a toll charges a bright run of runes travels once round the band; as it lands they all flare.
            float d = Abs(i - _toll.Charge * count); d = Min(d, count - d);
            float boost = 1f + 0.95f * Exp(-d * d / 6f) * Sin(PI * _toll.Charge) + 0.80f * _toll.Hit + 0.35f * _toll.Echo;
            float size = RuneSize * px * scale * HashRange(seed + 1, 0.86f, 1.12f);

            scene.AddParticle(new ParticlePrimitive
            {
                Position = at, AgeRatio = 0.14f + 0.36f * lit, Size = size,
                Brightness = Min(1f, f.Alpha * _view.Breath * 0.92f * lit * boost), Seed = seed, Role = PrimitiveRole.Rune, ColorOverride = f.Color,
                Variant = 1, Rotation = Atan2(outward.X, -outward.Y),
            });
        }
    }

    // sparks off the pen

    void EmitSparks(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        _sparks.Step(f.Time, f.Dt);

        if (f.Age < IgniteAt + 0.05f && f.Time >= _sparkNext)
        {
            _sparkNext = f.Time + 0.045f;
            for (int i = 0; i < Pens; i++)
            {
                if (!_penOn[i]) continue;
                _sparkAt = _pen[i];
                _sparks.Burst(1, f.Time + i * 0.0137f, new ParticleSpawn(_sparkPos, _sparkVel, (0.5f, 1.1f), (1.8f * _f.Px, 3.4f * _f.Px)));
            }
        }
        _sparks.Emit(scene, f.Time, new ParticleStyle(PrimitiveRole.Cinder, f.Alpha, f.Color));
    }

    // horns

    /// Two horns rise from the bottom corners and curl in over the circle.
    void EmitHorns(EffectScene scene, float fire)
    {
        ref readonly CastFrame f = ref _f;
        for (int side = 0; side < 2; side++)
        {
            float sgn = side == 0 ? -1f : 1f;  // -1: left horn (curls right), +1: right horn (curls left)
            float grow = Prog(f.Age, HornStart + 0.12f * side, HornSecs) * (1f - Smooth(f.Leave * 1.4f));
            if (grow <= 0.001f) continue;

            float len = (_hornLen + _hornSkew * sgn) * f.Size.Y;
            // It leaves the corner leaning outward and turns steadily in, a little faster toward the tip, as a horn grows: no straight run, no elbow.
            float lean = 0.62f + 0.10f * _hornCurl, turn = lean + 0.85f + 0.55f * _hornCurl, sway = 0.014f * Sin(f.Age * 0.55f + side * 2.1f + _seed * 0.01f);
            StrandPath path = side == 0 ? _hornL : _hornR;
            Vector2 at = default;
            float widest = 0f, step = len / (HornPoints - 1f);
            for (int i = 0; i < HornPoints; i++)
            {
                path.Points[i] = at;
                float u = (i + 0.5f) / (HornPoints - 1f), a = lean - turn * (0.72f * u + 0.28f * u * u) + sway * u;
                at += new Vector2(sgn * Sin(a), -Cos(a)) * step;
                widest = Max(widest, sgn * at.X);
            }
            // the outermost bend just clears the edge of the screen
            float thick = 0.5f * _hornBase * f.Size.Y, edge = widest + thick * 0.75f + 0.012f * f.Size.X;
            Vector2 root = new(side == 0 ? edge : f.Size.X - edge, f.Size.Y + 0.35f * thick);
            for (int i = 0; i < HornPoints; i++) path.Points[i] += root;
            path.Count = HornPoints;
            path.BuildArc();

            scene.AddStroke(new StrokePrimitive
            {
                Path = path, Role = PrimitiveRole.Horn, Reveal = grow, WidthHint = _hornBase * f.Size.Y,
                Brightness = f.Alpha, Seed = _seed + 61 + side * 17, Depth = 0f, Agitation = Saturate(fire * 0.7f), Closed = false, ColorOverride = f.Color,
            });
        }
    }

    // hellfire, candles, smoke, cinders, embers

    /// How much fire: none until ignition, a roar as it takes, a steady burn, guttering out as the curse lifts.
    float FireLevel()
    {
        ref readonly CastFrame f = ref _f;
        float ti = f.Age - IgniteAt;
        if (ti <= 0f) return 0f;
        float ramp = Smooth(ti / 0.7f);
        float roar = 0.55f * Exp(-ti * 2.2f) * Smooth(ti / 0.15f);
        // A toll draws the fire in as it charges and bursts it out as it lands.
        float toll = -0.28f * _toll.Charge + 0.62f * _toll.Power * _toll.Hit + 0.30f * _toll.Echo;
        return (ramp + roar + toll) * (1f - Smooth(f.Leave * 1.6f));
    }

    /// The inner circle's plane radius, height and turn angle, shared by everything standing on it.
    void CircleFrame(out float planeR, out float h, out float ang)
    {
        float px = _f.Px;
        float shortSide = px * 1080f;
        h = CircleHeight * px;
        planeR = SigilGeometry.PlaneRadius(CircleRadius * shortSide, h, CameraDistance * px);
        ang = _circleAng + CircleSpin * _f.Age;
    }

    /// The fire on the inner circle, low where a candle stands.
    void RingOfFire(FxBatch fx, float fire)
    {
        ref readonly CastFrame f = ref _f;
        if (fire <= 0.01f) return;
        ref readonly LayerCamera cam = ref _view.Cam;
        CircleFrame(out float planeR, out float h, out float ang);
        Vector2 e = cam.Project(planeR, 0f, h, out _), w = cam.Project(-planeR, 0f, h, out _), s = cam.Project(0f, planeR, h, out _), n = cam.Project(0f, -planeR, h, out _);
        fx.Over = true;
        fx.FireRing((e + w + s + n) * 0.25f, (e - w) * 0.5f, (s - n) * 0.5f, FireHeight * f.Px * (0.35f + 0.65f * Min(fire, 1.45f)), FireWidth * f.Px, Saturate(f.Alpha * fire * 1.4f),
                    f.Color is { } c ? Pack(c.X, c.Y, c.Z) : DoomColor.Flame.Sample(0.50f), f.Color.HasValue ? 1f : 0.30f, _starN, ang + PI * 0.5f, _seed);
        fx.Over = false;
    }

    void EmitFlames(EffectScene scene, float fire, bool back)
    {
        ref readonly CastFrame f = ref _f;
        ref readonly LayerCamera cam = ref _view.Cam;
        if (fire <= 0.01f) return;
        CircleFrame(out float planeR, out float h, out float ang);
        float bright = Min(1f, f.Alpha * fire * 1.1f);

        // Back tongues are tall, dim and soft; body and front are the fire proper.
        for (int layer = back ? 0 : 1; layer < (back ? 1 : 3); layer++)
        {
            FlameLayer style = layer == 0 ? FlameBack : layer == 1 ? FlameBody : FlameFront;
            for (int site = 0; site < FireSites; site++)
            {
                int ss = _seed + site * 977 + layer * 131;
                float a0 = ang + Tau * (site + HashRange(ss + 1, -0.30f, 0.30f)) / FireSites;
                Vector2 at = cam.Project(planeR * Cos(a0), planeR * Sin(a0), h, out float scale);

                // Top tongues leave at once; bottom tongues climb into view, so the bottom burns taller.
                float low = Saturate((at.Y - _f.Center.Y) / (0.5f * f.Short) * 0.5f + 0.5f);
                float weight = 0.55f + 0.65f * low;
                float site01 = 0.78f + 0.44f * Hash01(ss + 2);

                Flames.Tongues(scene, in style, at, ss, f.Time, _f.Px * scale * weight * site01 * Min(fire, 1.25f),
                               new(9f * _f.Px, 0f), 0f, 0.85f, bright, f.Color);
            }
        }
    }

    void EmitCandles(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        ref readonly LayerCamera cam = ref _view.Cam;
        CircleFrame(out float planeR, out float h, out float ang);
        float px = _f.Px;
        float pen = Prog(f.Age, StarStart, StarSecs);
        float starAng = ang + PI * 0.5f;

        for (int j = 0; j < _starN; j++)
        {
            // The pen reaches corner j when the star is j/n drawn: that is when its candle stands up.
            int m = (j * _starK) % _starN;
            float appear = Saturate((pen * _starN - j) / 0.6f);
            if (appear <= 0.001f) continue;

            float a = starAng + Tau * m / _starN;
            Vector2 at = cam.Project(planeR * Cos(a), planeR * Sin(a), h, out float scale);
            int seed = _seed + m * 4513 + 29;

            float lit = Saturate((f.Age - (IgniteAt + 0.10f + LightGap * j)) / 1.0f);
            float out01 = Smooth(f.Leave * 2.2f);  // blown out as the curse lifts
            // The draught: a faint breath; drawn in toward the middle as a toll charges, then blown outward by it.
            float outward = at.X >= _f.Center.X ? 1f : -1f;
            float draught = (0.7f * Sin(f.Age * 0.8f + seed * 0.1f) - 7f * outward * _toll.Charge + 26f * outward * (_toll.Hit + 0.5f * _toll.Echo)) * px;
            float gutter = Saturate(0.30f * _toll.Charge + 0.62f * _toll.Hit + 0.30f * _toll.Echo);

            scene.AddParticle(new ParticlePrimitive
            {
                Position = at, AgeRatio = lit, Size = CandleSize * px * scale, Brightness = f.Alpha * appear * (1f - 0.5f * out01),
                Seed = seed, Role = PrimitiveRole.Candle, ColorOverride = f.Color,
                Rotation = 0.045f * Sin(f.Age * 0.9f + seed * 0.37f), Sway = draught,
                Variant = (int)(255f * (1f - out01) * (1f - gutter)) | 0x100,
            });
        }
    }

    void EmitCinders(EffectScene scene, float fire)
    {
        ref readonly CastFrame f = ref _f;
        if (_tollFired != _tollIndex && _toll.Hit > 0.5f)
        {
            _tollFired = _tollIndex;
            _drift.BurstCinders((int)(26 * _toll.Power), f.Time);
        }
        _drift.EmitCinders(scene, f.Time, f.Dt, f.Alpha, fire, f.Color);
    }

    /// Embers drifting up through the whole depth: far ones small and bright, near ones large soft discs.
    void EmitMotes(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        float fire = Smooth((f.Age - IgniteAt + 0.4f) / 1.2f);
        _motes.Emit(scene, in _view.Cam, CameraDistance * f.Px, f.Size, f.Px, f.Age, f.Alpha * fire * 0.85f, blurDim: 0.5f, twinkle: 0.4f, f.Color);
    }
}
