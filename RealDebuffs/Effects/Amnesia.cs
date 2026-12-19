namespace RealDebuffs.Effects;

/// What the fog murmurs as it forgets. Edit freely: lowercase letters, spaces and ' , . ! ? - only (anything else is left blank).
public static class AmnesiaWhispers
{
    public static readonly string[] Phrases =
    {
        "what was i doing", "where was i going", "it was just here", "on the tip of my tongue", "who was i talking to", "why did i come here",
        "i knew this", "wait", "what was i saying", "something important", "i was just about to", "how long have i been here",
        "the name, the name", "it's slipping away", "never mind", "what day is it", "have we met", "which button was it",
        "what was the mechanic", "who has the tether", "what was my rotation", "i had a plan", "left or right", "was i afraid",
        "hold on", "it doesn't matter", "i remember...", "no, wait", "where am i", "who am i",
        "i can't think", "something about a door", "what was it", "i'm sure i knew", "just a second ago", "forgive me, i forgot",
    };
}

/// Amnesia: a pale spiral turning behind milky fog.
public sealed class AmnesiaEffect : SceneEffect, IHasSwappableSlots
{
    // The fog is what a "made of X" phrase replaces.
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Particle(PrimitiveRole.Mist, "Fog", "particle.pearlfog", hero: true),
        // The murmurs are the secondary layer targeted by "with X" and modifier-colour phrases.
        Slot.Particle(PrimitiveRole.Whisper, "Murmurs", "particle.fugue", modifier: true),
        Slot.Particle(PrimitiveRole.Mote, "Memories", "particle.lethe"),
        Slot.Region(RegionKind.FlatFill, "Spiral and fog", "region.vortex"),
    };

    const float CameraDistance = 1500f;
    readonly SigilView _view = new(new SigilSway(BaseTilt: 0.07f, TiltSway: 0.045f, Precession: 0.09f, LurchTilt: 0.18f, LurchSeconds: 0.9f, BreathBase: 0.94f, BreathAmp: 0.06f), CameraDistance);

    // Pacing: how fast it all feels.
    const float CruiseSpeed = 440f;                      // px/s down the tunnel at 1080p; a lap takes about 15 s
    const float IntroSecs = 2.4f, IntroSpin = 2.4f;     // the cast rushes in and slows; the view whips round this many radians
    const float FirstWhisper = 1.4f;

    // Spiral outflow speed (short side/s, matches the fall) and the cast's initial rush.
    const float SpiralFlow = 0.045f, SpiralRush = 4f;

    // What drifts down the tunnel, and how strongly the words show through the fog over them.
    const int Billows = 14, Specks = 70;
    const float WhisperOpacity = 0.65f;

    /// Something drawn this frame at some height down the tunnel: collected, sorted far to near, then drawn.
    struct Thing { public float Height; public ParticlePrimitive Particle; }

    static readonly Comparison<Thing> FarToNear = (a, b) => a.Height.CompareTo(b.Height);

    /// The spiral for this cast: the fog's arm count and twist, and the spiral's own arm count and band gap.
    struct Spiral { public int Arms, BandArms; public float Pitch, Gap; }
    Spiral _spiral;

    readonly TunnelFlight _tunnel = new(VortexField.FarHeight, VortexField.NearHeight);

    CastFrame _f;
    readonly VortexField _field = new();
    readonly WhisperField _whispers = new(AmnesiaWhispers.Phrases, WhisperOpacity, belowVeil: true);
    readonly float[] _fogAt = new float[Billows], _speckAt = new float[Specks];
    readonly List<Thing> _things = new(128);

    int _seed;
    float _hand, _spinDir, _spinRate, _spinPhase, _baseAngle, _cruise, _pullEvery, _pullPhase, _turn, _appear;

    public AmnesiaEffect() : base(DebuffKind.Amnesia, "Amnesia",
        "A pale spiral turns behind milky fog that murmurs what it forgets, and the fog thins toward the middle so you can still see.",
        11, "Amnesia",
        keywords: ["amnesia", "amnesiac", "forgot", "forgotten", "forgetful", "oblivion", "memory loss", "dazed"], envelope: true)
    {
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        if (f.Fresh) BeginCast(f.Seed);
        else if (f.Resized) _whispers.Clear();

        float pull = 0.5f + 0.5f * Sin(Tau * f.Age / _pullEvery + _pullPhase);
        _appear = Prog(f.Age, 0.10f, 1.0f);

        _tunnel.Advance(f.Dt, CruiseSpeed * _cruise * Intro(f.Age, 11f));

        // The spiral turns so its bands flow outward, the way the fog does.
        float omega = SpiralFlow * Tau / (_spiral.BandArms * _spiral.Gap);
        _turn = (_turn - _hand * omega * Intro(f.Age, SpiralRush) * f.Dt) % Tau;

        // The fall breathes in.
        _view.Update(in f, extraTilt: 0.03f * pull, distanceScale: 1f - 0.04f * pull);

        EmitTunnel(scene, SpinAt(f.Age), pull);
        EmitAtmosphere(scene, pull);

        // Particles draw over every stroke, in the order they are submitted: the things far to near. The whispers hang under the fog.
        _things.Clear();
        CollectFog();
        CollectSpecks();
        _things.Sort(FarToNear);
        for (int i = 0; i < _things.Count; i++) scene.AddParticle(_things[i].Particle);
        _whispers.Update(in f);
        for (int depth = 2; depth >= 0; depth--) _whispers.Emit(scene, in f, depth);
    }


    void BeginCast(int seed)
    {
        _seed = seed;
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

        _spiral = Roll();

        // Where each thing starts along the tunnel.
        _turn = Hash01(seed + 16) * Tau;
        _tunnel.Travel = Hash01(seed + 12) * _tunnel.Length;
        Spread(_fogAt, seed + 700, _tunnel.Length);
        Spread(_speckAt, seed + 800, _tunnel.Length);
    }

    static void Spread(float[] offsets, int seed, float length)
    {
        for (int i = 0; i < offsets.Length; i++) offsets[i] = length * (i + Hash01(seed + i * 17)) / offsets.Length;
    }

    /// The cast's spiral: the fog's arm count and twist, and the spiral's own arm count (2 or 4) and gap between bands.
    Spiral Roll()
    {
        int s = _seed + 100;
        return new()
        {
            Arms = 3 + (int)(Hash01(s + 1) * 3f), Pitch = HashRange(s + 2, 0.00065f, 0.00105f),
            BandArms = Hash01(s + 3) < 0.65f ? 2 : 4, Gap = HashRange(s + 4, 0.075f, 0.105f),
        };
    }

    /// The cast rushes in: 1 at rest, 1 + rush at the start, easing back.
    static float Intro(float age, float rush) => 1f + rush * Exp(-age / 0.70f);

    /// How far the view has rolled: a steady turn, a slow surge and the whip of the cast.
    float SpinAt(float age)
        => _baseAngle + _spinDir * (_spinRate * age + 0.25f * Sin(0.29f * age + _spinPhase) + IntroSpin * (1f - Exp(-age / 1.2f)));

    static float Prog(float age, float start, float secs) => Smooth(Saturate((age - start) / secs));

    /// Fades a thing in out of the far end and out again once it has passed the lens.
    static float DepthFade(float near, float inEnd, float outStart)
        => Smooth(near / inEnd) * (1f - Smooth((near - outStart) / (1f - outStart)));

    // the tunnel and its atmosphere

    void EmitTunnel(EffectScene scene, float spin, float pull)
    {
        ref readonly CastFrame f = ref _f;
        var v = _field;
        v.Flight = _tunnel; v.Cam = _view.Cam; v.Px = f.Px; v.Short = f.Short; v.Time = f.Time;
        v.Swirl = _hand * _spiral.Pitch * (1f - 0.5f * Smooth(f.Leave)); v.Roll = spin;
        v.Breath = 1f - 0.02f * pull; v.Alpha = f.Alpha * (1f - 0.35f * f.Leave);
        v.Arms = _spiral.Arms; v.Appear = _appear;
        v.SpiralArms = _spiral.BandArms; v.SpiralPitch = _spiral.Gap; v.SpiralHand = _hand; v.SpiralTurn = _turn; v.SpiralReach = _appear;

        // The cast lands as a ring of light racing down the tunnel from its far end.
        float ring = f.Age < 1.6f ? f.Age : -1f;
        v.Front = VortexField.FarHeight + _tunnel.Length * EaseOutCubic(Saturate(ring / 1.1f));
        v.FrontGain = ring >= 0f && ring < 1.6f ? 0.9f * Exp(-ring / 0.8f) : 0f;

        // The spiral, then the fog over it (the whispers are drawn between the two).
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, State = v, ColorOverride = f.Color });
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, State = v, ColorOverride = f.Color, Veil = true });
    }

    void EmitAtmosphere(EffectScene scene, float pull)
    {
        ref readonly CastFrame f = ref _f;
        float intro = Smooth(f.Age / IntroSecs);

        // The edges bleach rather than darken, the vignette breathes with the fall, and it sits over the spiral and fog.
        scene.RequestVignette(MemoryColor.Vignette, 0.18f + 0.08f * intro, Min(1f, f.Alpha * 0.60f * intro * (0.90f + 0.15f * pull)), priority: 22, f.Color, over: true);
    }

    // things that drift down the tunnel

    void AddThing(float height, in ParticlePrimitive particle) => _things.Add(new() { Height = height, Particle = particle });

    /// Billows of milky fog along the walls, swelling as they pass the lens.
    void CollectFog()
    {
        ref readonly CastFrame f = ref _f;
        for (int i = 0; i < Billows; i++)
        {
            float hu = _tunnel.HeightOf(_fogAt[i], out int lap);
            float near = _tunnel.Near(hu);
            int s = _seed + 7000 + i * 7919 + lap * 104729;
            Vector2 at = _field.At(Hash01(s + 2) * Tau, hu, HashRange(s + 1, 0.25f, 1.0f), out float scale);

            float k = f.Alpha * _appear * DepthFade(near, 0.20f, 0.85f) * 0.55f * (1f - 0.6f * f.Leave) * Smooth(0.22f, 0.57f, (at - f.Center).Length() / f.Short);
            if (k < 0.02f) continue;

            AddThing(hu, new ParticlePrimitive
            {
                Position = at, Size = HashRange(s + 3, 240f, 440f) * f.Px * scale * 0.75f, AgeRatio = 0.45f, Brightness = k,
                Seed = s, Role = PrimitiveRole.Mist, Rotation = Hash01(s + 4) * Tau, Variant = 60, ColorOverride = f.Color,
            });
        }
    }

    /// Specks of light streaming out of the far end: nothing says speed like dust going by.
    void CollectSpecks()
    {
        ref readonly CastFrame f = ref _f;
        for (int i = 0; i < Specks; i++)
        {
            float hu = _tunnel.HeightOf(_speckAt[i], out int lap);
            float near = _tunnel.Near(hu);
            int s = _seed + 8000 + i * 7919 + lap * 104729;
            Vector2 at = _field.At(Hash01(s + 2) * Tau, hu, HashRange(s + 1, 0.10f, 1.0f), out float scale);

            float k = f.Alpha * _appear * DepthFade(near, 0.10f, 0.92f) * HashRange(s + 3, 0.35f, 0.90f) * (1f - f.Leave) * Smooth(0.22f, 0.52f, (at - f.Center).Length() / f.Short);
            if (k < 0.02f) continue;

            AddThing(hu, new ParticlePrimitive
            {
                Position = at, Size = HashRange(s + 5, 2.5f, 7f) * f.Px * scale, AgeRatio = 0.5f, Brightness = k,
                Seed = s, Role = PrimitiveRole.Mote, ColorOverride = f.Color,
            });
        }
    }
}

/// Amnesia: milky lilac fog and pearl light over deep indigo ink.
internal static class MemoryColor
{
    /// Light, dim to hot: 0 = indigo ink, 0.3 = periwinkle, 0.55 = lavender, 0.78 = pearl lilac, 1 = warm pearl.
    public static readonly Palette Glow = new(
        (0.00f, 0.100f, 0.100f, 0.270f),
        (0.30f, 0.300f, 0.330f, 0.620f),
        (0.55f, 0.580f, 0.620f, 0.880f),
        (0.78f, 0.820f, 0.860f, 0.980f),
        (1.00f, 1.000f, 0.980f, 0.960f));

    /// Fog lit from within: 0 = slate indigo shadow, 0.4 = periwinkle, 0.75 = milky lilac, 1 = pearl.
    public static readonly Palette Fog = new(
        (0.00f, 0.420f, 0.430f, 0.620f),
        (0.40f, 0.660f, 0.680f, 0.860f),
        (0.75f, 0.880f, 0.890f, 0.980f),
        (1.00f, 0.990f, 0.980f, 0.990f));

    /// Script: soft cool grey, dim to light, so the words sit in the fog instead of glowing on it.
    public static readonly Palette Murmur = new(
        (0.00f, 0.300f, 0.310f, 0.350f),
        (0.30f, 0.480f, 0.490f, 0.550f),
        (0.55f, 0.640f, 0.650f, 0.710f),
        (0.78f, 0.780f, 0.790f, 0.840f),
        (1.00f, 0.900f, 0.900f, 0.930f));

    /// The shade behind script: slate grey.
    public static readonly uint MurmurInk = Pack(0.300f, 0.310f, 0.360f);

    /// The deep tone of the spiral's ink arms.
    public static readonly uint Ink = Pack(0.070f, 0.070f, 0.200f);

    /// Edge tint for the screen's vignette: pale lilac, so the edges bleach rather than darken.
    public static readonly uint Vignette = Pack(0.800f, 0.820f, 0.940f);
}

internal sealed class MemoryMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // Milky haze: a billow of pearl and lilac, slate in its folds
        new ParticlePuff("particle.pearlfog", new[] { "pearlfog", "milk", "cloud", "clouds", "brume" },
            new ParticlePuff.Look(
                Warm: Pack(0.84f, 0.86f, 0.96f), Cool: 0, CoolSpan: 0f,
                GrowFrom: 0.80f, GrowBy: 0.28f, FadeIn: 0.20f, FadeOutAt: 0.72f,
                Alpha: 0.56f, Squash: 0.78f, Irregular: 0.30f, MinSize: 6f, Ramp: MemoryColor.Fog, GpuTile: true),
            new StrokeEmission(Role: PrimitiveRole.Mist,
                DensityPer100px: 0.30f,
                SpeedMin: 5f, SpeedMax: 12f,
                LifespanMin: 3.0f, LifespanMax: 5.0f,
                SizeMin: 40f, SizeMax: 80f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new ParticleWhisper("particle.fugue", MemoryColor.Murmur, MemoryColor.MurmurInk, AmnesiaWhispers.Phrases, "fugue", "forgotten", "oblivion", "mumbling"),
        new ParticleMote("particle.lethe", MemoryColor.Glow, true, "lethe", "memory", "memories", "recollections"),
    };
}

/// One frame of a spiral tunnel: set by the effect, drawn by RegionVortex, and the place both agree on (see At).
internal sealed class VortexField : IRegionState
{
    /// Heights are px toward the viewer at 1080p (LayerCamera's); the far end is a light, the near end is past the lens.
    public const float FarHeight = -6000f, NearHeight = 700f;

    /// The wall's radius at the lens and at the far end, as fractions of the short side at the focal plane.
    public const float WallRadius = 0.90f, Narrow = 0.50f;

    /// Length of one swell of the throat: the tunnel's whole length divided by seven, so a lap never jumps.
    public const float RippleEvery = (NearHeight - FarHeight) / 7f;

    public readonly TunnelField.WallTexture Wall = new();
    public TunnelFlight Flight = null!;
    public LayerCamera Cam;
    public int Seed, Arms = 3;
    public float Px, Short, Time;

    /// Twist of the walls per px of height, and roll of the whole view, radians; so the arms are helices.
    public float Swirl, Roll;

    public float Breath = 1f, Alpha = 1f;

    /// 0..1: the tunnel builds out from its far end.
    public float Appear = 1f;

    /// The fog thins to nothing inside the eye (EyeIn, a fraction of the short side from centre), full by EyeOut.
    public const float EyeIn = 0.24f, EyeOut = 0.62f, VeilMax = 0.60f;

    /// Spiral: even arm count, band gap (short side), wind direction, turn, and drawn extent (0..1 from the centre).
    public int SpiralArms = 2;
    public float SpiralPitch = 0.09f, SpiralHand = 1f, SpiralTurn, SpiralReach = 1f;

    /// A bright ring racing down the tunnel: its height and strength.
    public float Front, FrontGain;

    float _bendPhase, _bendDir = 1f;

    public void Begin(int seed)
    {
        Seed = seed;
        _bendPhase = Hash01(seed + 14) * Tau;
        _bendDir = Sign(seed + 15);
    }

    /// Where the tunnel's middle is at this height (px at 1080p): it wanders as it recedes.
    public Vector2 Bend(float hu)
    {
        float s = Math.Clamp((NearHeight - hu) / (NearHeight - FarHeight), 0f, 1.25f);
        float phi = _bendPhase + _bendDir * 0.14f * Time;
        var d = Dir(phi);
        return d * (Short * 0.16f * s * s) + new Vector2(-d.Y, d.X) * (Short * 0.04f * s * Sin(2.4f * s + 0.33f * Time + _bendPhase * 3f));
    }

    /// The wall's radius in px at this height: a funnel that narrows toward the light, swelling and easing as it passes.
    public float RadiusAt(float hu)
    {
        float funnel = Narrow + (1f - Narrow) * Pow(Flight.Near(hu), 0.6f);
        float swell = 1f + 0.035f * Sin(Tau * (hu - Flight.Travel) / RippleEvery);
        return WallRadius * Short * Breath * funnel * swell;
    }

    /// Where the point at angle theta, this fraction of the wall's radius, at height hu lands on screen, and its magnification.
    public Vector2 At(float theta, float hu, float frac, out float scale)
    {
        float a = theta + Swirl * hu + Roll, r = RadiusAt(hu) * frac;
        Vector2 b = Bend(hu);
        return Cam.Project(r * Cos(a) + b.X, r * Sin(a) + b.Y, hu * Px, out scale);
    }
}

/// Flat spiral behind a banded fog tunnel: a plain region draws the spiral, a Veil one the fog.
internal sealed class RegionVortex : RegionMaterial<VortexField>
{
    public override string Name => "region.vortex";

    const int Rings = 40, Segs = 144;
    const float MaxScale = 1.75f, TextureEvery = 2600f, BandEvery = 1150f;
    static readonly Vector2[] Pos = new Vector2[(Rings + 1) * (Segs + 1)];
    static readonly uint[] Col = new uint[(Rings + 1) * (Segs + 1)];
    static readonly float[] Cos = Table(MathF.Cos), Sin = Table(MathF.Sin);

    static float[] Table(Func<float, float> f)
    {
        var t = new float[Segs + 1];
        for (int j = 0; j <= Segs; j++) t[j] = f(Tau * j / Segs);
        return t;
    }

    protected override void DrawWithoutState(ImDrawListPtr dl, in RegionPrimitive r, in MaterialContext ctx) => FlatFill(dl, in r, in ctx);

    protected override void Draw(ImDrawListPtr dl, VortexField f, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha * f.Alpha;
        if (a <= 0.003f) return;

        Vector2 uv = MeshDraw.WhiteUv(ctx.Time);
        if (!r.Veil) { DrawSpiral(dl, f, a, (r.Min + r.Max) * 0.5f, r.Max - r.Min, uv); return; }

        f.Wall.Ensure(f.Seed);
        DrawWall(dl, f, a, uv, (r.Min + r.Max) * 0.5f);
    }

    // The spiral: Archimedean arms, alternately ink and pearl with clear gaps, so it reads over dark and bright scenes.
    const int SpiralCols = 4, MaxSamples = 1600;
    const float Duty = 0.5f, SpiralAlpha = 0.15f, Step = 0.06f;   // Step: radians between samples, small enough that no corner shows
    static readonly MeshBuilder Mb = new();

    static void DrawSpiral(ImDrawListPtr dl, VortexField f, float a, Vector2 centre, Vector2 size, Vector2 uv)
    {
        if (f.SpiralReach <= 0.01f) return;

        float px = f.Px, pitch = f.SpiralPitch * f.Short;
        float perRad = f.SpiralArms * pitch / Tau;                          // radius gained per radian along an arm
        float rEnd = (0.5f * size.Length() + pitch) * f.SpiralReach, tip = 0.18f * rEnd;
        float hw0 = pitch * Duty * 0.5f, hole = 0.9f * pitch;                      // arms are pointed at both ends: they grow from the middle over one hole's radius
        float k = a * SpiralAlpha;

        uint pearl = MemoryColor.Glow.Sample(0.90f);  // sampled per draw: a static would bake whichever override was active at first use
        uint inkClear = WithAlpha(MemoryColor.Ink, 0f), pearlClear = WithAlpha(pearl, 0f);
        Mb.Reserve(f.SpiralArms * MaxSamples * SpiralCols, f.SpiralArms * MaxSamples * 6 * (SpiralCols - 1));

        for (int arm = 0; arm < f.SpiralArms; arm++)
        {
            bool ink = arm % 2 == 0;
            uint clear = ink ? inkClear : pearlClear, solid = WithAlpha(ink ? MemoryColor.Ink : pearl, k);
            float offset = Tau * arm / f.SpiralArms + f.SpiralTurn;
            int first = Mb.Vertices, rows = 0;

            float phi = 0f;
            while (rows < MaxSamples)
            {
                float r = Min(perRad * phi, rEnd);
                float hw = hw0 * Smooth(r / hole) * (1f - Smooth((r - (rEnd - tip)) / tip));
                float feather = Min(Max(1.5f * px, 0.08f * hw), hw);
                float ang = f.SpiralHand * phi + offset;
                var dir = Dir(ang);

                float i0 = Max(0f, r - hw - feather), i1 = Max(i0, r - hw + feather), o1 = r + hw - feather, o0 = r + hw + feather;
                Mb.VertexReserved(centre + dir * i0, clear);
                Mb.VertexReserved(centre + dir * i1, solid);
                Mb.VertexReserved(centre + dir * o1, solid);
                Mb.VertexReserved(centre + dir * o0, clear);
                rows++;

                if (r >= rEnd) break;
                phi += Step;
            }
            Mb.StitchGrid(first, rows, SpiralCols);
        }
        Mb.Flush(dl, uv);
    }

    static void DrawWall(ImDrawListPtr dl, VortexField f, float a, Vector2 uv, Vector2 centre)
    {
        var fl = f.Flight;
        float px = f.Px, depth = f.Cam.Distance / px;
        float scaleFar = f.Cam.ScaleAt(VortexField.FarHeight * px);
        int i = 0;

        for (int ring = 0; ring <= Rings; ring++)
        {
            // Rings are spaced evenly in magnification, so on screen they are evenly spaced.
            float sc = Lerp(scaleFar, MaxScale, ring / (float)Rings);
            float hu = Max(VortexField.FarHeight, depth * (1f - 1f / sc));
            float near = fl.Near(hu), s = hu - fl.Travel;

            // The wall builds out from the light, edges soft; far fog is thin and low in contrast.
            float mask = Smooth((f.Appear * 1.4f - near) / 0.4f) * Smooth(near / 0.05f);
            float contrast = 0.35f + 0.65f * Pow(near, 0.7f);
            float glow = 0.38f * Pow(1f - near, 1.6f);
            float swell = MathF.Sin(Tau * s / VortexField.RippleEvery);
            float band = Pow(0.5f + 0.5f * MathF.Cos(Tau * s / BandEvery), 18f);
            float front = f.FrontGain > 0f ? f.FrontGain * Exp(-Pow((hu - f.Front) / 190f, 2f)) : 0f;

            float twist = f.Swirl * hu + f.Roll;
            float cs = MathF.Cos(twist), sn = MathF.Sin(twist);
            float radius = f.RadiusAt(hu);
            Vector2 bend = f.Bend(hu);

            for (int j = 0; j <= Segs; j++, i++)
            {
                // Rows and columns follow the arms (a column is a helix), so their edges never alias against the mesh.
                Pos[i] = f.Cam.Project(radius * (Cos[j] * cs - Sin[j] * sn) + bend.X, radius * (Sin[j] * cs + Cos[j] * sn) + bend.Y, hu * px, out _);

                Vector3 tex = f.Wall.Sample(j / (float)Segs, s / TextureEvery);
                float mottle = tex.X, streak = tex.Y;
                float phase = f.Arms * (Tau * j / Segs + 0.35f * (mottle - 0.5f));
                float arm = Smooth(0.08f, 0.92f, 0.5f + 0.5f * MathF.Cos(phase));
                float ridge = -MathF.Sin(phase);

                // Lit from the far end: banded arms, streaks running down the wall, the throat's swells and thin bright rings.
                float lit = 0.52f + glow + contrast * (0.95f * (arm - 0.5f) + 0.16f * ridge + 0.24f * streak - 0.14f * (1f - mottle)) + 0.10f * swell + 0.42f * band + 0.55f * front;

                // The fog follows the arms (milky bands, near-clear gaps) and thins to nothing toward the centre.
                float rim = Smooth(VortexField.EyeIn, VortexField.EyeOut, (Pos[i] - centre).Length() / f.Short);
                float veil = VortexField.VeilMax * rim * (0.10f + 0.90f * Pow(arm, 1.4f)) * (0.75f + 0.5f * (mottle - 0.5f) + 0.25f * band);
                Col[i] = WithAlpha(MemoryColor.Fog.Sample(lit), a * mask * Saturate(veil));
            }
        }

        MeshDraw.SparseGrid(dl, Segs, Rings, Pos, Col, uv);
    }
}
