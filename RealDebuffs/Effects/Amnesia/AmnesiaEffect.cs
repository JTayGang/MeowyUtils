namespace RealDebuffs.Effects;

/// Amnesia: everything goes round. Thin milky fog wound into the arms of one great slow spiral, and memories that wheel away from the character.
public sealed class AmnesiaEffect : SceneEffect, IUsesWorld
{
    // The fog is what a "made of X" phrase replaces.
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Particle(PrimitiveRole.Mist, "Fog", "particle.pearlfog", hero: true),
        // The murmurs are the secondary layer targeted by "with X" and modifier-colour phrases.
        Slot.Particle(PrimitiveRole.Whisper, "Murmurs", "particle.fugue", modifier: true),
        Slot.Particle(PrimitiveRole.Mote, "Memories", "particle.lethe"),
        Slot.Region(RegionKind.FlatFill, "Slipping sight", "region.vortex"),
    ];

    const float CameraDistance = 1500f;
    readonly SigilView _view = new(new SigilSway(BaseTilt: 0.07f, TiltSway: 0.045f, Precession: 0.09f, LurchTilt: 0.18f, LurchSeconds: 0.9f, BreathBase: 0.94f, BreathAmp: 0.06f), CameraDistance);

    // Pacing: how fast it all feels.
    const float CruiseSpeed = 440f;                      // px/s down the tunnel at 1080p; a lap takes about 15 s
    const float IntroSecs = 2.4f, IntroSpin = 0.5f;     // the cast rushes in and slows; the drift turns this many radians as it does
    const float FirstWhisper = 1.4f;

    // The spiral carved into the fog: how plain it is, how fast it turns (radians/s) and the cast's initial rush.
    const float SpiralLevel = 0.94f, SpiralSpeed = 0.57f, SpiralRush = 2f;

    /// How far the drifting specks wind round for each px they come nearer, radians.
    const float Pitch = 0.00085f;

    // What drifts down the tunnel, and how strongly the words show through the fog over them.
    const int Billows = 14, Specks = 90;
    const float WhisperOpacity = 0.65f;

    readonly WorldAura _aura = new();
    struct Memory { public Vector3 Home; public float Born, Life, Left; public int Seed; }
    readonly Memory[] _memories = new Memory[Specks];
    int _memoryCount;
    readonly TunnelDrift _drift = new(VortexField.FarHeight, VortexField.NearHeight, capacity: 128);

    CastFrame _f;
    readonly VortexField _field = new();
    readonly WhisperField _whispers = new(AmnesiaWhispers.Phrases, WhisperOpacity, belowVeil: true);
    readonly float[] _fogAt = new float[Billows], _speckAt = new float[Specks];

    int _seed;
    float _arms, _wind, _hand, _spinDir, _spinRate, _spinPhase, _baseAngle, _cruise, _pullEvery, _pullPhase, _turn, _appear;

    public AmnesiaEffect() : base(DebuffKind.Amnesia, "Amnesia",
        "A slow spiral of milky fog winds round your sight and murmurs what it forgets. Memories wheel away from you. Between its arms, and in the middle, you can still see.",
        PaintOrder.Amnesia, "Amnesia",
        keywords: ["amnesia", "amnesiac", "forgot", "forgotten", "forgetful", "oblivion", "memory loss", "dazed"], envelope: true)
    {
    }

    // the fog as a volume (FogVolumeParams): marched in world space against the game's depth when available; otherwise the billows use the GPU fog atlas.
    readonly FogVolumeParams _vol = new() { Style = 0, Near = 0.6f, Far = 26f, Steps = 22, Sigma = 0.34f, Cover = 0.60f, EnvIn = 0.45f, EnvOut = 1.85f, Wind = new(0.35f, 0f, 0f) };
    Vector3 _fogTravel;

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        if (f.Fresh) BeginCast(f.Seed);
        else if (f.Resized) _whispers.Clear();

        float pull = 0.5f + 0.5f * Sin(Tau * f.Age / _pullEvery + _pullPhase);
        _appear = Prog(f.Age, 0.10f, 1.0f);

        _drift.Flight.Advance(f.Dt, CruiseSpeed * _cruise * Intro(f.Age, 11f));
        // the fog streams away ahead of you, into the spiral, whichever way you face
        _fogTravel = f.Fresh ? Vector3.Zero : _fogTravel + (scene.World is { HasCamera: true } w ? w.Forward : Vector3.UnitZ) * (f.Dt * 1.6f * _cruise * Intro(f.Age, 11f));
        _vol.Travel = _fogTravel; _vol.Intensity = Min(1f, f.Alpha * _appear * (1f - 0.6f * f.Leave) * 1.1f); _vol.Seed = (f.Seed & 1023) * 0.0137f;

        // The spiral turns so its bands sink toward the middle.
        Mislead(scene);
        _turn = (_turn - SpiralSpeed * (Intro(f.Age, SpiralRush) + 5.5f * _surge * (1f - _surge * 0.35f)) * f.Dt) % Tau;
        _vol.Spiral = SpiralLevel * Prog(f.Age, 0.6f, 2.4f); _vol.SpiralArms = _hand * _arms; _vol.SpiralWind = _wind; _vol.SpiralTurn = _turn;

        // The fall breathes in.
        _view.Update(in f, extraTilt: 0.03f * pull, distanceScale: 1f - 0.04f * pull);

        EmitSight(scene, SpinAt(f.Age), pull);
        EmitAtmosphere(scene, pull);

        // Particles draw over every stroke, in the order they are submitted: the things far to near. The whispers hang under the fog.
        _drift.Clear();
        CollectFog();
        _aura.Update(scene, in f);
        if (_aura.On) EmitMemories(scene); else CollectSpecks();
        _drift.Submit(scene);
        _whispers.Update(in f, _aura);
        for (int depth = 2; depth >= 0; depth--) _whispers.Emit(scene, in f, depth);
    }


    /// The hotbars go round with everything else.
    public override bool CoversInterface => true;

    public override string? HardcoreNote => "You forget which way is which: your movement keys take you in the wrong directions, and every so often, when the spiral lurches, they are mixed up anew. It doesn't touch flying, riding or swimming. That lasts in combat too.";

    // How they are led astray: which way (Astray), when that changes next, and the lurch of the spiral as it does.
    const float FirstLost = 1.6f;
    int _way; float _changeAt, _surge;

    /// The same wrong directions for a while, long enough to learn them, and then others.
    void Mislead(EffectScene scene)
    {
        _surge *= Exp(-_f.Dt * 2.1f);
        if (!scene.Hardcore || scene.Cleansed || _f.Leaving) { _way = 0; return; }
        if (_f.Age >= _changeAt)
        {
            int s = unchecked(_f.Seed + 70001 + (int)(_changeAt * 100f) * 811);
            _way = Framework.Anatomy.Astray.Next(_way, Hash01(s)); _changeAt = _f.Age + HashRange(s + 1, 7.5f, 13f); _surge = 1f;
        }
        scene.Hold.Lost = _way;
    }

    void BeginCast(int seed)
    {
        _seed = seed; _way = 0; _changeAt = FirstLost; _surge = 0f;
        _view.Begin(seed);
        _field.Begin(seed);
        _whispers.Begin(seed, FirstWhisper);

        _hand = Sign(seed + 1);
        _spinDir = Sign(seed + 2);
        _spinRate = HashRange(seed + 3, 0.10f, 0.20f);
        _spinPhase = Hash01(seed + 4) * Tau;
        _baseAngle = Hash01(seed + 5) * Tau;
        _cruise = HashRange(seed + 7, 0.85f, 1.15f);
        _pullEvery = HashRange(seed + 8, 5.5f, 8.0f);
        _pullPhase = Hash01(seed + 9) * Tau;

        _arms = Hash01(seed + 103) < 0.65f ? 2 : 3;
        _wind = HashRange(seed + 104, 10.5f, 12.5f);

        // Where each thing starts along the tunnel.
        _turn = Hash01(seed + 16) * Tau;
        _drift.Flight.Travel = Hash01(seed + 12) * _drift.Flight.Length;
        _drift.Spread(_fogAt, seed + 700);
        _drift.Spread(_speckAt, seed + 800);
    }

    /// The cast rushes in: 1 at rest, 1 + rush at the start, easing back.
    static float Intro(float age, float rush) => 1f + rush * Exp(-age / 0.70f);

    /// How far the view has rolled: a steady turn, a slow surge and the whip of the cast.
    float SpinAt(float age)
        => _baseAngle + _spinDir * (_spinRate * age + 0.25f * Sin(0.29f * age + _spinPhase) + IntroSpin * (1f - Exp(-age / 1.2f)));

    static float Prog(float age, float start, float secs) => Smooth(Saturate((age - start) / secs));

    // what the eye sees, and the atmosphere

    void EmitSight(EffectScene scene, float spin, float pull)
    {
        ref readonly CastFrame f = ref _f;
        var v = _field;
        v.Flight = _drift.Flight; v.Cam = _view.Cam; v.Px = f.Px; v.Short = f.Short; v.Time = f.Time;
        v.Swirl = _hand * Pitch * (1f - 0.5f * Smooth(f.Leave)); v.Roll = spin;
        v.Breath = 1f - 0.02f * pull; v.Alpha = f.Alpha * (1f - 0.35f * f.Leave); v.Appear = _appear;
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, State = v, ColorOverride = f.Color });
    }

    void EmitAtmosphere(EffectScene scene, float pull)
    {
        ref readonly CastFrame f = ref _f;
        float intro = Smooth(f.Age / IntroSecs);

        // The edges bleach rather than darken, the vignette breathes with the fall, and it sits over the spiral and fog.
        scene.RequestVignette(AmnesiaColor.Vignette, 0.14f + 0.06f * intro, Min(1f, f.Alpha * 0.20f * intro * (0.90f + 0.15f * pull)), priority: 22, f.Color, over: true);
    }

    // things that drift down the tunnel

    /// Billows of milky fog along the walls, swelling as they pass the lens.
    void CollectFog()
    {
        ref readonly CastFrame f = ref _f;
        for (int i = 0; i < Billows; i++)
        {
            _drift.Ride(_fogAt, i, _seed + 7000, out float hu, out float near, out int s);
            Vector2 at = _field.At(Hash01(s + 2) * Tau, hu, HashRange(s + 1, 0.25f, 1.0f), out float scale);

            float k = f.Alpha * _appear * TunnelDrift.DepthFade(near, 0.20f, 0.85f) * 0.55f * (1f - 0.6f * f.Leave) * Smooth(0.22f, 0.57f, (at - f.Center).Length() / f.Short);
            if (k < 0.02f) continue;

            _drift.Add(hu, new ParticlePrimitive
            {
                Position = at, Size = HashRange(s + 3, 240f, 440f) * f.Px * scale * 0.75f, AgeRatio = 0.45f, Brightness = k,
                Seed = s, Role = PrimitiveRole.Mist, Rotation = Hash01(s + 4) * Tau, Variant = 60, ColorOverride = f.Color, Volume = _vol,
            });
        }
    }

    /// Memories leaving: specks that come off the character and wind away from where they left, the way the spiral turns. A character
    /// who walks on leaves them there, and sheds new ones.
    void EmitMemories(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        float level = f.Alpha * _appear * (1f - f.Leave), reach = _aura.Reach;
        for (int i = 0; i < Specks; i++)
        {
            ref Memory m = ref _memories[i];
            if (f.Fresh) m = default;
            float gone = m.Left > 0f ? Saturate((f.Age - m.Left) / 0.9f) : 0f;
            if (m.Seed == 0 || f.Age >= m.Born + m.Life || gone >= 1f)
            {
                bool first = m.Seed == 0;
                int s0 = _seed + 8000 + i * 7919 + ++_memoryCount * 104729;
                m = new() { Seed = s0 | 1, Life = HashRange(s0 + 1, 7f, 12f), Home = _aura.Ahead(Hash01(s0 + 7)) };
                m.Born = f.Age - (first ? Hash01(s0 + 2) * m.Life : 0f);
            }
            if (m.Left == 0f && _aura.Passed(m.Home, 5f)) m.Left = f.Age;

            int s = m.Seed;
            float life = (f.Age - m.Born) / m.Life, angle = (s / 2 % 3 + HashRange(s + 1, -0.16f, 0.16f)) * Tau / 3f + _baseAngle + _hand * (0.22f * f.Age + 5.2f * Sqrt(life)), away = 0.25f + HashRange(s + 2, 3.7f, 4.5f) * Pow(life, 0.85f);
            Vector3 at = m.Home + new Vector3(Sin(angle) * away, HashRange(s + 3, 0.15f, 1.75f) * _aura.View.Body!.Scale + HashRange(s + 4, 0.1f, 0.8f) * life, Cos(angle) * away);
            var p = new ParticlePrimitive
            {
                AgeRatio = 0.5f, Brightness = level * (1f - gone) * HashRange(s + 5, 0.45f, 1f) * Smooth(Saturate((f.Age - m.Born) / Lerp(1.1f, 0.35f, _aura.Hurry))) * (1f - Smooth(Saturate((life - 0.6f) / 0.4f))),
                Seed = s, Role = PrimitiveRole.Mote, ColorOverride = f.Color,
            };
            if (p.Brightness > 0.01f && _aura.Place(ref p, at, HashRange(s + 6, 0.009f, 0.020f) * reach, 1.4f * f.Px)) scene.AddParticle(p);
        }
    }

    /// Specks of light streaming out of the far end: nothing says speed like dust going by.
    void CollectSpecks()
    {
        ref readonly CastFrame f = ref _f;
        for (int i = 0; i < Specks; i++)
        {
            _drift.Ride(_speckAt, i, _seed + 8000, out float hu, out float near, out int s);
            Vector2 at = _field.At(Hash01(s + 2) * Tau, hu, HashRange(s + 1, 0.10f, 1.0f), out float scale);

            float k = f.Alpha * _appear * TunnelDrift.DepthFade(near, 0.10f, 0.92f) * HashRange(s + 3, 0.35f, 0.90f) * (1f - f.Leave) * Smooth(0.22f, 0.52f, (at - f.Center).Length() / f.Short);
            if (k < 0.02f) continue;

            _drift.Add(hu, new ParticlePrimitive
            {
                Position = at, Size = HashRange(s + 5, 2.5f, 7f) * f.Px * scale, AgeRatio = 0.5f, Brightness = k,
                Seed = s, Role = PrimitiveRole.Mote, ColorOverride = f.Color,
            });
        }
    }
}
