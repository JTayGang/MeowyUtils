namespace RealDebuffs.Effects;

/// Everything the fog whispers. Edit freely: lowercase letters, spaces and ' , . ! ? - ♥ only (anything else is left blank).
public static class CharmWhispers
{
    public static readonly string[] Phrases =
    {
        "come closer", "stay with me", "look at me", "you're so lovely", "don't go", "just for me",
        "good", "shh", "yes, like that", "you belong here", "so beautiful", "let go",
        "only me", "forget them", "rest your eyes", "i see you", "be mine", "trust me",
        "darling", "stay", "closer", "listen", "so brave", "so good for me",
        "don't be afraid", "you're safe here", "hold still", "come here", "my favorite", "you're perfect",
        "stay a little longer", "give in", "that's it", "you were made for me", "sweet thing", "all mine ♥",
    };
}

/// Charm: a rose-scented fog closes in and whispers sweet nothings from every direction.
public sealed class CharmEffect : SceneEffect, IHasSwappableSlots
{
    // The fog is what a "made of X" phrase replaces.
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Particle(PrimitiveRole.Mist, "Fog", "particle.rosefog", hero: true),
        Slot.Particle(PrimitiveRole.Whisper, "Whispers", "particle.whisper"),
        Slot.Particle(PrimitiveRole.Mote, "Stardust", "particle.stardust"),
        Slot.Particle(PrimitiveRole.Glint, "Sparkles", "particle.twinkle"),
    };

    const float IntroSecs = 1.8f;  // the fog arrives and the vignette closes
    const float FirstWhisper = 0.55f, FirstBeat = 1.6f;

    // fog: billows in three depths; each slot lives one cycle, then comes back somewhere else
    readonly record struct Tier(int Count, float SizeMin, float SizeMax, float Speed, float Alpha, float EdgeBias, float PeriodMin, float PeriodMax, float Arrive, int Squash);
    static readonly Tier[] Tiers =
    {
        new(12, 330f, 560f,  7f, 0.60f, 0.45f, 22f, 34f, 1.00f, 0),  // far: broad, slow, everywhere
        new(14, 250f, 440f, 15f, 0.85f, 0.80f, 17f, 27f, 0.80f, 0),  // mid: banked toward the edges
        new( 8, 320f, 540f, 38f, 0.42f, 1.00f, 11f, 18f, 0.65f, 56),  // near: wisps that sweep past the lens
    };
    const int TierStride = 64;

    // sparkles: stars that flare and fade where they are, each slot coming back somewhere else
    const int Sparkles = 22;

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
        10, "Seduced",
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
        _whispers.Update(in f);

        // Particles draw in the order they are submitted: far to near.
        EmitBloom(scene);
        EmitFog(scene, 0, beat);
        _whispers.Emit(scene, in f, 2);
        EmitFog(scene, 1, beat);
        _whispers.Emit(scene, in f, 1);
        var cam = new LayerCamera(f.Center, 1500f * f.Px, 0f, 0f);
        _motes.Emit(scene, in cam, 1500f * f.Px, f.Size, f.Px, f.Age, f.Alpha * 0.9f * intro * (1f - f.Leave), blurDim: 0.45f, twinkle: 0.5f, f.Color);
        EmitSparkles(scene, near: false, intro);
        _whispers.Emit(scene, in f, 0);
        EmitSparkles(scene, near: true, intro);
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
        scene.RequestVignette(CharmColor.Vignette, 0.16f + 0.22f * intro, Min(1f, f.Alpha * 0.72f * intro * (0.88f + 0.22f * beat)), priority: 22, f.Color);
        scene.Wash(f.Size, Haze, 0.12f * f.Alpha * intro * (1f + 0.40f * beat), f.Color);

        // The cast flash uses f.Gate so the fade-in can't swallow it.
        float flash = f.Age < 0.8f ? Exp(-f.Age / 0.17f) : 0f;
        scene.Wash(f.Size, CharmColor.Flash, 0.50f * flash * f.Gate, f.Color);
    }

    /// The cast: one great breath of haze that opens at the middle of the screen and thins as the fog takes over.
    void EmitBloom(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        float life = f.Age / 2.4f;
        if (life >= 1f) return;
        scene.AddParticle(new ParticlePrimitive
        {
            Position = f.Center, Size = f.Short * 0.85f, AgeRatio = life, Brightness = 1.7f * f.Gate,
            Seed = _seed + 17, Role = PrimitiveRole.Mist, ColorOverride = f.Color,
        });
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
        vol.Style = 1; vol.Steps = 16; vol.Sigma = 0.48f; vol.Cover = 0.62f; vol.EnvIn = 0.45f; vol.EnvOut = 1.40f;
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

/// Charm: rose and blush light, a pearl core, and pink-lit fog from plum shadow to peach highlight.
internal static class CharmColor
{
    /// Light, dim to hot: 0 = deep plum, 0.3 = raspberry, 0.55 = rose, 0.78 = blush, 1 = pearl.
    public static readonly Palette Glow = new(
        (0.00f, 0.300f, 0.050f, 0.240f),
        (0.30f, 0.740f, 0.200f, 0.500f),
        (0.55f, 1.000f, 0.420f, 0.660f),
        (0.78f, 1.000f, 0.700f, 0.800f),
        (1.00f, 1.000f, 0.940f, 0.950f));

    /// Fog lit by that light: 0 = shadowed mauve, 0.4 = rose, 0.75 = lit pink, 1 = peach-pearl.
    public static readonly Palette Fog = new(
        (0.00f, 0.380f, 0.090f, 0.340f),
        (0.40f, 0.920f, 0.380f, 0.620f),
        (0.75f, 1.000f, 0.640f, 0.790f),
        (1.00f, 1.000f, 0.800f, 0.850f));

    /// Edge tint for the screen's vignette: deep rose-plum.
    public static readonly uint Vignette = Pack(0.360f, 0.050f, 0.240f);

    /// The flush a charm lands with (rose-white, so it stays chromatic under a colour override).
    public static readonly uint Flash = Pack(1.000f, 0.700f, 0.860f);
}

internal sealed class CharmMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // Perfumed haze: a billow lit from within, plum in its folds and peach at its rims
        new ParticlePuff("particle.rosefog", new[] { "rosefog", "haze", "perfume", "incense", "blush" },
            new ParticlePuff.Look(
                Warm: Pack(0.72f, 0.26f, 0.47f), Cool: 0, CoolSpan: 0f,
                GrowFrom: 0.80f, GrowBy: 0.28f, FadeIn: 0.20f, FadeOutAt: 0.72f,
                Alpha: 0.50f, Squash: 0.74f, Irregular: 0.30f, MinSize: 6f, Ramp: CharmColor.Fog, GpuTile: true, FogStyle: 1),
            new StrokeEmission(Role: PrimitiveRole.Mist,
                DensityPer100px: 0.30f,
                SpeedMin: 5f, SpeedMax: 12f,
                LifespanMin: 3.0f, LifespanMax: 5.0f,
                SizeMin: 40f, SizeMax: 80f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new ParticleWhisper("particle.whisper", CharmColor.Glow, CharmColor.Vignette, CharmWhispers.Phrases, "whisper", "whispers", "murmur", "murmurs", "words", "script"),
        new ParticleGlint("particle.twinkle", CharmColor.Glow.SampleBase(0.99f), CharmColor.Glow.SampleBase(0.62f), "twinkle", "twinkles", "starlight"),
        new ParticleMote("particle.stardust", CharmColor.Glow, true, "stardust", "pixie", "pixies", "faerie", "faeries"),
    };
}
