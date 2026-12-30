namespace RealDebuffs.Effects;

/// Charm: a rose-scented fog closes in and whispers sweet nothings from every direction.
public sealed class CharmEffect : SceneEffect, IUsesWorld
{
    // The fog is what a "made of X" phrase replaces.
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Particle(PrimitiveRole.Mist, "Fog", "particle.rosefog", hero: true),
        Slot.Particle(PrimitiveRole.Whisper, "Whispers", "particle.whisper"),
        Slot.Particle(PrimitiveRole.Mote, "Stardust", "particle.stardust"),
        Slot.Particle(PrimitiveRole.Glint, "Sparkles", "particle.twinkle"),
    ];

    const float IntroSecs = 1.8f;  // the fog arrives and the vignette closes
    const float FirstWhisper = 0.55f, FirstBeat = 1.6f;

    // fog: billows in three depths; each slot lives one cycle, then comes back somewhere else
    readonly record struct Tier(int Count, float SizeMin, float SizeMax, float Speed, float Alpha, float EdgeBias, float PeriodMin, float PeriodMax, float Arrive, int Squash);
    static readonly Tier[] Tiers =
    {
        new(12, 330f, 560f,  7f, 0.92f, 0.45f, 22f, 34f, 1.00f, 0),  // far: broad, slow, everywhere
        new(14, 250f, 440f, 15f, 1.05f, 0.80f, 17f, 27f, 0.80f, 0),  // mid: banked toward the edges
        new( 8, 320f, 540f, 38f, 0.20f, 1.00f, 11f, 18f, 0.65f, 56),  // near: wisps that sweep past the lens
    };
    const int TierStride = 64;

    // sparkles: stars that flare and fade where they are, each slot coming back somewhere else
    const int Sparkles = 22;

    // in the world: both hang around the character, thinning out toward the edge of these boxes (yalms)
    const int WorldSparkles = 64, WorldDust = 90;
    static readonly Vector3 SparkleBox = new(8f, 3.4f, 8f), DustBox = new(9f, 3.6f, 9f);
    readonly WorldAura _aura = new();

    static readonly uint Haze = Pack(0.95f, 0.42f, 0.66f);

    CastFrame _f;
    // the fog as a volume, a slab per tier, marched in world space against the game's depth where the GPU can (FogVolumeParams); the billows below carry the slab and draw as sprites only when it cannot
    readonly FogVolumeParams[] _vol = { new() { Near = 14f, Far = 40f }, new() { Near = 6f, Far = 14f }, new() { Near = 0.6f, Far = 6f } };
    readonly MoteField _motes = new(40, 650f, -420f, (8f, 26f), (10f, 40f), (1.6f, 4.2f));

    readonly WhisperField _whispers = new(CharmWhispers.Phrases);

    // per-cast layout
    int _seed;
    float _density, _beatEvery;

    // Vanilla English status is "Seduced"; "Charmed" is also an emote name, not this status row.
    public CharmEffect() : base(DebuffKind.Charm, "Charm",
        "A rose-scented fog closes in and whispers sweet nothings from every direction, in slow script that comes into focus and fades back into the haze.",
        PaintOrder.Charm, "Seduced",
        keywords: ["charm", "charmed", "enthralled", "bewitched", "beguiled", "infatuated", "smitten", "entranced"], envelope: true)
    {
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _f = f;
        if (f.Fresh || f.Resized) { if (f.Fresh) BeginCast(f.Seed); else _whispers.Clear(); }

        float intro = Smooth(f.Age / IntroSecs);
        float beat = f.Age < FirstBeat ? 0f : Pulse((f.Age - FirstBeat) % _beatEvery);

        EmitAtmosphere(scene, intro, beat);
        // the dazed eye: highlights bleed rose and swell with the charm's beat
        if (scene.Gpu.Fx is { } fx)
            fx.Full(FxScreen.Lens, 0xFFB49CFF, Saturate(f.Alpha) * intro, 0.75f + 0.55f * beat, 2f, f.Size * 0.5f, f.Size.Y * 0.62f);
        _aura.Update(scene, in f);
        _whispers.Update(in f, _aura);

        // Particles draw in the order they are submitted: far to near.
        EmitFog(scene, 0, beat);
        _whispers.Emit(scene, in f, 2);
        EmitFog(scene, 1, beat);
        _whispers.Emit(scene, in f, 1);
        if (_aura.On) EmitAround(scene, intro);
        var cam = new LayerCamera(f.Center, 1500f * f.Px, 0f, 0f);
        if (!_aura.On) _motes.Emit(scene, in cam, 1500f * f.Px, f.Size, f.Px, f.Age, f.Alpha * 0.9f * intro * (1f - f.Leave), blurDim: 0.45f, twinkle: 0.5f, f.Color);
        if (!_aura.On) EmitSparkles(scene, near: false, intro);
        _whispers.Emit(scene, in f, 0);
        if (!_aura.On) EmitSparkles(scene, near: true, intro);
        EmitFog(scene, 2, beat);
    }

    void BeginCast(int seed)
    {
        _seed = seed;
        _whispers.Begin(seed, FirstWhisper);
        _density = HashRange(seed + 6, 0.88f, 1.12f);
        _beatEvery = HashRange(seed + 10, 3.4f, 4.4f);
        _motes.Seed(seed);
    }


    /// Slow heartbeat 0..1: seconds since a beat began, two soft swells (second half as strong), no sharp edges.
    internal static float Pulse(float since)
        => Max(Swell(since, 0.45f, 1.1f), 0.55f * Swell(since - 0.65f, 0.40f, 1.0f));

    static float Swell(float t, float rise, float fall)
        => t <= 0f || t >= rise + fall ? 0f : t < rise ? Smooth(t / rise) : 1f - Smooth((t - rise) / fall);

    void EmitAtmosphere(EffectScene scene, float intro, float beat)
    {
        ref readonly CastFrame f = ref _f;

        // The vignette closes in as the fog arrives and swells a little on every beat.
        scene.RequestVignette(CharmColor.Vignette, 0.16f + 0.22f * intro, Min(1f, f.Alpha * 0.34f * intro * (0.88f + 0.22f * beat)), priority: 22, f.Color);
        scene.Wash(f.Size, Haze, 0.02f * f.Alpha * intro * (1f + 0.40f * beat), f.Color);
    }

    // fog

    void EmitFog(EffectScene scene, int tier, float beat)
    {
        ref readonly CastFrame f = ref _f;
        ref readonly Tier T = ref Tiers[tier];
        float px = f.Px, halfW = f.Size.X * 0.5f, halfH = f.Size.Y * 0.5f;
        float arrive = Smooth(f.Age / (IntroSecs * T.Arrive + 0.2f));
        float level = f.Alpha * T.Alpha * _density * (1f - 0.6f * f.Leave) * (0.91f + 0.18f * beat);
        float edgeExp = 1f - 0.62f * T.EdgeBias;
        FogVolumeParams vol = _vol[tier];
        vol.Style = 1; vol.Steps = 9; vol.Depth = 0.80f; vol.Sigma = 0.48f; vol.Cover = 0.62f; vol.EnvIn = 0.45f; vol.EnvOut = 1.40f;
        vol.Intensity = Min(1f, level * 1.15f * (0.7f + 0.3f * arrive)); vol.Beat = beat; vol.Rise = 0.45f; vol.Wind = new(0.25f, 0f, 0.10f);
        vol.Seed = (_seed & 1023) * 0.0137f + tier * 0.31f;

        for (int i = 0; i < T.Count; i++)
        {
            int slot = _seed + (tier * TierStride + i) * 977;
            float period = HashRange(slot + 1, T.PeriodMin, T.PeriodMax);
            float u = f.Age / period + Hash01(slot + 2);
            int cycle = (int)Floor(u);
            float life = u - cycle;
            int cs = slot + cycle * 7919;

            // Where this cycle's billow forms: banked toward the edges, so the middle stays thinnest.
            float ux = Hash01(cs + 3) * 2f - 1f, uy = Hash01(cs + 4) * 2f - 1f;
            Vector2 home = f.Center + new Vector2(MathF.Sign(ux) * Pow(Abs(ux), edgeExp) * halfW * 1.05f,
                                                  MathF.Sign(uy) * Pow(Abs(uy), edgeExp) * halfH * 1.05f);

            // It drifts with the wind from the moment it formed.
            float bearing = _whispers.WindAngle + HashRange(cs + 6, -0.35f, 0.35f);
            float born = (cycle - Hash01(slot + 2)) * period;
            float run = (_whispers.Wind(f.Age) - _whispers.Wind(born)) * T.Speed * px;
            Vector2 at = home + Dir(bearing) * run;

            // On arrival it comes in from beyond the edge; as the status lifts it is blown back out.
            Vector2 away = at - f.Center;
            float al = away.Length();
            away = al > 1f ? away / al : new Vector2(0f, -1f);
            at += away * (f.Short * (0.55f * (1f - arrive) * (1f - arrive) + 0.30f * f.Leave));

            scene.AddParticle(new ParticlePrimitive
            {
                Position = at, Size = HashRange(cs + 5, T.SizeMin, T.SizeMax) * px * (0.55f + 0.45f * arrive) * (1f + 0.04f * beat),
                AgeRatio = life, Brightness = level * (0.7f + 0.3f * arrive), Seed = cs, Rotation = bearing, Variant = T.Squash, Role = PrimitiveRole.Mist, ColorOverride = f.Color, Volume = vol,
            });
        }
    }


    /// Stars and stardust in the air around the character: each has a place in the world, so you walk through them and things hide them.
    void EmitAround(EffectScene scene, float intro)
    {
        ref readonly CastFrame f = ref _f;
        float level = f.Alpha * intro * (1f - f.Leave), reach = _aura.Reach;
        _aura.Dust(scene, in f, _seed + 70001, WorldDust, DustBox, level);
        for (int i = 0; i < WorldSparkles; i++)
        {
            int slot = _seed + 90001 + i * 1237;
            float period = HashRange(slot + 2, 2.6f, 5.2f), u = f.Age / period + Hash01(slot + 3);
            int cycle = (int)Floor(u), cs = slot + cycle * 7919;
            float life = u - cycle, flare = Sin(PI * Pow(life, 0.55f));
            Vector3 home = new Vector3(Hash01(cs + 4), Hash01(cs + 5), Hash01(cs + 6)) * SparkleBox + new Vector3(0f, 0.25f * life, 0f);
            Vector3 at = _aura.Nearest(home, SparkleBox, out float outward);
            var p = new ParticlePrimitive { Brightness = flare * flare * level * (1f - Smooth(Saturate(outward * 2.2f - 1.2f))), Seed = cs, Role = PrimitiveRole.Glint, ColorOverride = f.Color };
            if (p.Brightness > 0.01f && _aura.Place(ref p, at, HashRange(cs + 7, 0.034f, 0.085f) * reach, 3f * f.Px)) scene.AddParticle(p);
        }
    }

    void EmitSparkles(EffectScene scene, bool near, float intro)
    {
        ref readonly CastFrame f = ref _f;
        float level = f.Alpha * intro * (1f - f.Leave);
        for (int i = 0; i < Sparkles; i++)
        {
            int slot = _seed + 90001 + i * 1237;
            if ((Hash01(slot + 1) < 0.35f) != near) continue;

            float period = HashRange(slot + 2, 2.6f, 5.2f);
            float u = f.Age / period + Hash01(slot + 3);
            int cycle = (int)Floor(u);
            int cs = slot + cycle * 7919;

            // A quick flare and a slow fade.
            float flare = Sin(PI * Pow(u - cycle, 0.55f));
            scene.AddParticle(new ParticlePrimitive
            {
                Position = new(Hash01(cs + 4) * f.Size.X, Hash01(cs + 5) * f.Size.Y),
                Size = (near ? HashRange(cs + 6, 15f, 27f) : HashRange(cs + 6, 7f, 14f)) * f.Px,
                Brightness = flare * flare * level * (near ? 1f : 0.7f), Seed = cs, Role = PrimitiveRole.Glint, ColorOverride = f.Color,
            });
        }
    }
}
