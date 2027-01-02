namespace RealDebuffs.Effects;

/// Frost. In the world, snow settles over everything and ice breaks out of the ground (Icescape), with only a rim of frost on the glass.
/// Without a camera, the older frost: condensation, then creeping ice (ferns, glints, mist from one growth field) and wind-blown snow.
public sealed class FrostEffect : SceneEffect, IUsesWorld, IUsesHotbar
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Particle(PrimitiveRole.Snowflake, "Frost flowers", "particle.snowflake", hero: true),
        Slot.Particle(PrimitiveRole.Glint, "Glints", "particle.glint"),
        Slot.Particle(PrimitiveRole.Mist, "Mist", "particle.mist"),
        Slot.Particle(PrimitiveRole.Snow, "Blowing snow", "particle.snow"),
        Slot.Region(RegionKind.EdgeGlow, "Frost cover", "region.frost-cover"),
        Slot.Region(RegionKind.FlatFill, "Snow and ice", "region.icescape"),
    ];

    // palette
    static readonly uint Flash = Pack(0.70f, 0.86f, 1.00f);

    // state
    readonly FrostField _field = new();

    // Mist is the only emitter-driven particle; spawn callbacks are built once, so nothing allocates per frame.
    readonly ParticleSystem _mist = new(18, 0xF05701);
    readonly Func<int, Vector2> _mistPos, _mistVel;

    // The wind: a fixed direction per cast (either way), a gusting strength, and the snow it carries.
    readonly WindField _snow = new();

    // in the world
    const int WorldFlakes = 300;
    const float GlassReach = 0.13f;   // how much of the frost still reaches in over the glass
    static readonly Vector3 FlakeBox = new(13f, 5.5f, 13f);
    readonly WorldAura _aura = new();
    readonly Icescape _ice = new();
    Vector2 _windDir = new(1f, 0.18f);
    float _gustSeed;
    const float WindSpeed = 560f;  // px/s at 1080p in a full gust (near flakes go ~1.4x, far ~0.4x)

    // the mist as a volume, marched against the game's depth; the drifting puffs carry it and draw as sprites only when the GPU cannot
    readonly FogVolumeParams _cold = new() { Style = 0, Near = 0.8f, Far = 18f, Steps = 14, Sigma = 0.34f, Cover = 0.56f, EnvIn = 0.75f, EnvOut = 1.75f, Rise = -0.10f };

    CastFrame _f;

    /// It thaws: the wind drops and the glass clears within seconds, the ice drips away, and the snow goes last.
    public override float FadeOutSeconds => 30f;
    const float GlassClears = 0.16f;   // of that, for what is on the glass

    public override string? HardcoreNote => "Your hotbars ice over and stay frozen: the icons and their cooldowns are hard to make out until the frost is gone. The buttons still work. That lasts in combat too.";

    const float HotbarClears = 0.05f;      // of the thaw: the hotbars are free well before the world is
    readonly SlotSpell _iced = new();

    /// The ice takes a few icons first and spreads to the rest.
    void EmitFrozen(EffectScene scene, float strength)
    {
        if (_f.Fresh) _iced.Clear();
        if (!scene.Hardcore || scene.Gpu.Fx is not { } fx) return;
        foreach (var slot in scene.Hotbar)
        {
            int s = _f.Seed + 90001 + slot.Key * 1013;
            float to = _f.Age < HashRange(s, 0.6f, 4.5f) ? 0f : 1f - Saturate(_f.Leave / HotbarClears);
            fx.Slot(FxSlot.Frozen, slot, Min(1f, strength * 2f), _iced.Step(slot.Key, to, _f.Dt, 0.42f, 1.2f), 0f, s, _f.Color);
        }
    }

    public FrostEffect() : base(DebuffKind.Frost, "Frostbite / Deep Freeze",
        "Snow settles over the world and shards of ice break out of the ground around you, while frost rims the edge of your sight.",
        PaintOrder.Frost, new Dictionary<string, float> { ["Frostbite"] = 0.55f, ["Deep Freeze"] = 1.0f },
        keywords: ["frost", "frozen", "freezing", "chill", "icy", "ice"], envelope: true)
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
        _aura.Update(scene, in f);
        // what is on the glass melts long before the world does
        float clear = Saturate(f.Leave / GlassClears), strength = f.Leave < 0.999f ? f.Alpha / (1f - f.Leave) : 0f, onGlass = strength * (1f - clear);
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

        EmitFrozen(scene, strength);

        float thaw = Min(1f, onGlass);  // the front retreats as the effect fades out
        float prog = FrostField.ProgressAt(f.Age) * Pow(thaw, 0.6f) * (_aura.On ? GlassReach : 1f);
        float gust = WindField.Gust(f.Age, _gustSeed);
        if (_aura.On)
        {
            _ice.Update(in f, _aura, gust);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _ice });
        }

        _field.Age = f.Age;
        _field.Progress = prog;
        _field.Alpha = onGlass;
        _field.OverWorld = _aura.On;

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
        scene.Flash(in f, Flash, introFlash * 0.34f * onGlass);

        // crystals on the glass (the hero slot)
        foreach (var fl in _field.Flowers)
        {
            float growth = Saturate((f.Age - fl.Start) / 0.9f);
            if (growth <= 0f || _aura.On && _field.Growth.ArrivalAt(fl.Pos.X, fl.Pos.Y) > prog) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = fl.Pos, Size = fl.Size,
                AgeRatio = growth < 1f ? 0.20f * growth : 0.45f,  // grows in, then holds (no tumble)
                Brightness = onGlass * (0.55f + 0.40f * growth),
                Seed = fl.Seed, Role = PrimitiveRole.Snowflake, ColorOverride = f.Color,
            });
        }

        // mist, hanging just inside the front
        if (f.Age > 0.4f && _field.MistSpots.Length > 0)
        {
            _mist.Stream(f.Time, f.Dt, (0.30f, 0.75f), new ParticleSpawn(_mistPos, _mistVel, (3.5f, 5.5f), (70f * f.Px, 140f * f.Px)));
        }
        int firstPuff = scene.Particles.Count;
        if (scene.Shown != Shown.World) _mist.Emit(scene, f.Time, new ParticleStyle(PrimitiveRole.Mist, onGlass * Saturate(f.Age * 0.6f), f.Color));
        _cold.Intensity = 0.55f * onGlass * Smooth(Saturate((f.Age - 0.6f) / 3f)); _cold.Wind = _aura.On ? _ice.Wind * 0.5f : new(_windDir.X * 0.5f, 0f, 0.15f); _cold.Seed = (f.Seed & 1023) * 0.0137f;
        foreach (ref var puff in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(scene.Particles)[firstPuff..]) puff.Volume = _cold;

        // glints: nucleation flashes first, then the steady twinkle
        foreach (var site in _field.Growth.Sites)
        {
            float t = f.Age - FrostField.AgeFor(site.Delay * 0.9f);
            if (t < 0f || t > 0.8f || _aura.On) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = site.Pos + site.Inward * (14f * f.Px), Size = 78f * f.Px,
                Brightness = onGlass * Exp(-t / 0.20f),
                Seed = (int)(site.Pos.X * 7f + site.Pos.Y), Role = PrimitiveRole.Glint, ColorOverride = f.Color,
            });
        }
        foreach (var g in _field.Glints)
        {
            float since = f.Age - g.Start;
            if (since < 0f || _aura.On && _field.Growth.ArrivalAt(g.Pos.X, g.Pos.Y) > prog) continue;
            float twinkle = Pow(Max(0f, Sin(f.Age * g.Rate * 6.2832f + g.Phase)), g.Sharp);
            float born = since < 0.3f ? 0.9f * (1f - since / 0.3f) : 0f;  // a flash as the ice forms under it
            float inten = Max(twinkle, born);
            if (inten < 0.06f) continue;
            scene.AddParticle(new ParticlePrimitive
            {
                Position = g.Pos, Size = g.Size, Brightness = onGlass * inten,
                Seed = g.Seed, Role = PrimitiveRole.Glint, ColorOverride = f.Color,
            });
        }

        // wind and snow: builds as the glass freezes, drops away as it thaws; gusts streak the flakes
        if (_aura.On) { EmitAround(scene, gust); return; }
        float build = Saturate((f.Age - 0.4f) / 3.5f);
        float density = build * Pow(thaw, 0.6f) * (0.70f + 0.30f * gust);
        _snow.Update(f.Time, f.Dt, f.Size, f.Px, _windDir * (WindSpeed * f.Px), gust);
        // Snow is white by nature, so it takes the override's hue but stays pale (see IceColor.Pastel).
        _snow.Emit(scene, f.Size, f.Px, PrimitiveRole.Snow, density, brightness: onGlass * (0.80f + 0.20f * gust), IceColor.Pastel(f.Color));
    }

    /// Flakes with a place in the air round the character, and glints on the ice.
    void EmitAround(EffectScene scene, float gust)
    {
        ref readonly CastFrame f = ref _f;
        float strength = f.Leave < 0.999f ? f.Alpha / (1f - f.Leave) : 0f, level = strength * Smooth(Saturate((f.Age - 0.4f) / 3f)) * (1f - _ice.Melted(0f, 0.12f));
        Vector4? pale = IceColor.Pastel(f.Color);
        for (int i = 0; i < WorldFlakes; i++)
        {
            int s = f.Seed + 50021 + i * 1723;
            float sway = f.Age * HashRange(s + 5, 0.7f, 1.6f) + i;
            Vector3 home = new Vector3(Hash01(s + 1), Hash01(s + 2), Hash01(s + 3)) * FlakeBox + _ice.Wind * (HashRange(s + 6, 0.8f, 1.5f) * f.Age)
                         + new Vector3(0.14f * Sin(sway), -HashRange(s + 4, 0.55f, 1.15f) * f.Age, 0.14f * Cos(sway * 0.83f));
            Vector3 at = _aura.Nearest(home, FlakeBox, out float outward);
            var p = new ParticlePrimitive { AgeRatio = 0.5f, Brightness = level * (0.75f + 0.25f * gust) * (1f - Smooth(Saturate(outward * 2.5f - 1.5f))), Seed = s, Role = PrimitiveRole.Snow, ColorOverride = pale };
            if (p.Brightness > 0.01f && _aura.Place(ref p, at, HashRange(s + 7, 0.008f, 0.019f), 0.9f * f.Px)) { p.Size = Min(p.Size, 3.8f * f.Px); scene.AddParticle(p); }
        }
        for (int i = 0; i < Icescape.Count; i++)
        {
            float x = f.Age / HashRange(f.Seed + i * 7, 2.2f, 4.0f) + Hash01(f.Seed + i), life = x - Floor(x);
            if (_ice.Tip(i) is not { } tip) continue;
            var p = new ParticlePrimitive { Brightness = strength * (1f - _ice.Melted(0f, 0.3f)) * Pow(Max(0f, Sin(PI * Saturate(life / 0.22f))), 2f), Seed = f.Seed + i * 91, Role = PrimitiveRole.Glint, ColorOverride = f.Color };
            if (p.Brightness > 0.02f && _aura.Place(ref p, tip, 0.11f, 4f * f.Px)) scene.AddParticle(p);
        }
    }
}
