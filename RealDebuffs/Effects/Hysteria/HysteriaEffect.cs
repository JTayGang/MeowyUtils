namespace RealDebuffs.Effects;

/// Hysteria: haunted by drawn things. In the world the ground is blotted with ink that looks back, and arms come up out of it, take hold and pin the character down (Infestation, with hands);
/// eyes hang in the air round them. On the screen torn paper closes in, hands reach round its edge (Grasping), and now and then something worse happens.
public sealed class HysteriaEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Stroke(PrimitiveRole.MainStroke, "Shadow hands", "stroke.shadowhand", hero: true),
        Slot.Particle(PrimitiveRole.Eye, "Eyes", "particle.inkeye", modifier: true),
        Slot.Particle(PrimitiveRole.Mote, "Paper scraps", "particle.scrap"),
        Slot.Region(RegionKind.EdgeGlow, "Torn dark", "region.papercut"),
        Slot.Region(RegionKind.FlatFill, "Hands in the world", "region.haunting"),
    ];

    enum Scare { None, Stare, GreatEye, Slam, Swarm }

    const float FirstScareMin = 4.5f, FirstScareMax = 7f, GapMin = 7f, GapMax = 13f;
    const int Hanging = 11, Crowd = 14, Scraps = 40;
    /// How much of the leaving what is on the screen takes; those in the world linger, as Disease's do.
    const float Clears = 0.10f;

    readonly WorldAura _aura = new();
    readonly Infestation _haunt = new(hands: true);
    readonly Grasping _hands = new();
    readonly TornDark _dark = new();
    readonly Heartbeat _heart = new();
    FlashSchedule _when;

    struct Watcher { public Vector2 At; public float Size, Roll, Delay; public int Seed; }
    readonly Watcher[] _crowd = new Watcher[Crowd];
    int _watching;

    Scare _scare, _last;
    float _from, _life, _stress;
    int _seed, _scareSeed;
    Vector3 _great; float _greatSize;

    public override float FadeOutSeconds => Captivity.Lingering;
    protected override float MaxStep => 0.05f;

    public override string? HardcoreNote => "Hands that have hold of you slow you to a walk, and drag you to the ground, where you can't move. When the popup comes up, click it or tap Jump quickly to break free; a cleanse frees you at once. Without this they only grab at you as you pass. That lasts in combat too. While the game itself moves you about, they leave your controls alone.";
    public override bool HardcoreNeedsWorld => true;

    public HysteriaEffect() : base(DebuffKind.Hysteria, "Hysteria",
        "Something drawn in ink is haunting you. Eyes open in the ground and the air and follow you, and shadowy arms reach out of the dark, seize you and pin you to the ground.",
        PaintOrder.Hysteria, "Hysteria",
        keywords: ["hysteria", "hysterical", "haunted", "possessed", "insane", "madness", "hallucination", "hallucinations", "delirium", "paranoia", "terror", "shadow hands", "shadows"], envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _aura.Update(scene, in f);
        if (f.Fresh) Begin(in f);
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f, clear = 1f - Smooth(Saturate(f.Leave / Clears)), shown = strength * clear;

        Scares(scene, in f);
        float t = f.Age - _from, on = _scare == Scare.None ? 0f : Smooth(Saturate(t / 0.12f)) * (1f - Smooth(Saturate((t - _life + 0.5f) / 0.5f)));
        _stress += (Max(on, _haunt.Has ? 0.75f : 0.15f) - _stress) * (1f - Exp(-f.Dt * 2.2f));
        float beat = _heart.Level(f.Age, _stress);

        if (_aura.On)
        {
            _haunt.Eyes = _scare == Scare.Stare ? 1f : 0.95f;
            _haunt.Update(scene, in f, _aura, strength);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _haunt });
        }
        if (shown <= 0.004f) return;

        // it closes over the eyes, and draws back to leave them looking at somewhere else
        _dark.Seed = f.Seed; _dark.Beat = beat * (0.35f + 0.65f * _stress);
        _dark.Close = Smooth(Saturate(f.Age / 0.35f)) * (1f + 0.95f * Exp(-Max(0f, f.Age - 0.55f) * 2.6f)) * (0.90f + 0.22f * _stress + 0.02f * Sin(f.Age * 0.7f)) * Lerp(0.2f, 1f, clear);
        scene.AddRegion(new RegionPrimitive { Top = true, Bottom = true, Left = true, Right = true, Min = Vector2.Zero, Max = f.Size, Tint = HysteriaColor.Vignette, Alpha = shown, ColorOverride = f.Color, State = _dark });
        if (scene.Gpu.Fx is { } fx)
            fx.Full(FxScreen.Lens, 0xFFC890B0, Saturate(shown * f.Age / 0.4f), 0.35f + 0.45f * _stress, 1f, f.Size * 0.5f, f.Size.Y * 0.62f, Saturate(beat * (0.4f + 0.6f * _stress)));
        if (_aura.On && scene.Gpu.Fx is { } dark)
            dark.ShadeFog(shown * Smooth(Saturate(f.Age / 1.6f)), 3.0f - 0.6f * _stress, 11f, 0.80f, f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF, f.Color.HasValue, f.Seed);

        Hang(scene, in f, shown);
        Drift(scene, in f, shown);
        if (_scare == Scare.Stare) Watch(scene, in f, t, shown);
        if (_scare == Scare.GreatEye) Loom(scene, in f, t, shown);
        _hands.Step(in f, _aura.On, _scare == Scare.Stare ? on : 0f);
        _hands.Emit(scene, in f, shown);
    }

    void Begin(in CastFrame f)
    {
        _seed = f.Seed; _scare = _last = Scare.None; _stress = 0.5f;
        _when.Begin(f.Seed, HashRange(f.Seed + 6, FirstScareMin, FirstScareMax));
        _heart.Begin(f.Seed, 0.5f); _hands.Begin(f.Seed);
        _hands.Swarm(in f, f.Seed + 77, 8, 1.7f);      // they come in with the dark
    }

    // ---- scares ----

    void Scares(EffectScene scene, in CastFrame f)
    {
        if (_scare != Scare.None && f.Age >= _from + _life) { _last = _scare; _scare = Scare.None; _when.Finish(f.Age, GapMin, GapMax); }
        if (_scare != Scare.None || f.Leaving || !_when.TryStart(f.Age, out int s)) return;
        float roll = Hash01(s + 1);
        _scare = roll < 0.28f ? Scare.Stare : roll < 0.50f ? Scare.GreatEye : roll < 0.78f ? Scare.Slam : Scare.Swarm;
        if (_scare == _last) _scare = (Scare)((int)_scare % 4 + 1);
        _from = f.Age; _scareSeed = s;
        switch (_scare)
        {
            case Scare.Stare: _life = HashRange(s + 2, 3.0f, 4.4f); Gather(in f, s); break;
            case Scare.GreatEye:
                _life = HashRange(s + 2, 4.0f, 5.5f);
                if (_aura.On)
                {
                    var v = _aura.View; float d = _aura.Distance + 4.5f, high = d / Max(v.ProjY, 0.1f);
                    _great = v.Eye + v.Forward * d + v.Up * (0.52f * high) + v.Right * (HashRange(s + 3, -0.45f, 0.45f) * high); _greatSize = 0.40f * high;
                }
                break;
            case Scare.Slam: _life = 2.6f; _hands.Slam(in f, s); break;
            default: _life = 2.4f; _hands.Swarm(in f, s, 8, 2.1f); break;
        }
    }

    /// Eyes all round the edge, every one turned to the middle.
    void Gather(in CastFrame f, int s)
    {
        _watching = 0;
        for (int k = 0; k < 120 && _watching < Crowd; k++)
        {
            Vector2 at = new(HashRange(s + 100 + k * 3, 0.05f, 0.95f), HashRange(s + 101 + k * 3, 0.07f, 0.90f)), off = (at - new Vector2(0.5f)) * f.Size;
            float d = off.Length() / f.Short, size = HashRange(s + 200 + k, 0.026f, 0.066f) * (0.7f + 0.6f * Min(d, 1f)); bool crowded = d < 0.36f;
            for (int i = 0; i < _watching && !crowded; i++) crowded = Vector2.Distance(_crowd[i].At * f.Size, at * f.Size) < (_crowd[i].Size + size) * f.Short * 1.55f;
            if (crowded) continue;
            _crowd[_watching] = new() { At = at, Size = size, Roll = HashRange(s + 300 + k, -0.45f, 0.45f), Delay = HashRange(s + 400 + k, 0f, 0.8f), Seed = s + 500 + k }; _watching++;
        }
    }

    void Watch(EffectScene scene, in CastFrame f, float t, float shown)
    {
        for (int i = 0; i < _watching; i++)
        {
            ref var w = ref _crowd[i]; float x = t - w.Delay, left = _life - 0.15f - 0.5f * w.Delay - t;
            if (x <= 0f || left <= 0f) continue;
            // snapped open, too wide, then steady; and all of them blink at once, halfway
            float open = Saturate(x / 0.10f) * (1f + 0.25f * Exp(-x * 9f)) * Saturate(left / 0.10f), blink = Abs(t - _life * 0.55f); open *= Saturate(blink / 0.09f);
            scene.AddParticle(new ParticlePrimitive
            {
                Position = w.At * f.Size, Size = w.Size * f.Short, Rotation = w.Roll, AgeRatio = 0.5f, Seed = w.Seed, Role = PrimitiveRole.Eye, ColorOverride = f.Color,
                Brightness = shown * Saturate(x / 0.08f) * Saturate(left / 0.08f), Variant = ParticleEye.Held(open, Style(w.Seed), Hash01(w.Seed + 1) < 0.5f),
            });
        }
    }

    /// One enormous eye, behind everything.
    void Loom(EffectScene scene, in CastFrame f, float t, float shown)
    {
        float open = Smooth(Saturate((t - 0.35f) / 0.55f)) * (1f - Smooth(Saturate((t - _life + 0.55f) / 0.35f))), blink = Abs(t - _life * 0.5f); open *= Saturate(blink / 0.12f);
        var p = new ParticlePrimitive
        {
            Position = new(f.Size.X * (0.5f + HashRange(_scareSeed + 3, -0.18f, 0.18f)), f.Size.Y * 0.22f), Size = 0.24f * f.Short, Rotation = 0.05f * Sin(f.Age * 0.4f), AgeRatio = 0.5f, Seed = _scareSeed,
            Role = PrimitiveRole.Eye, ColorOverride = f.Color, Brightness = shown * Smooth(Saturate(t / 0.35f)) * (1f - Smooth(Saturate((t - _life + 0.25f) / 0.25f))), Variant = ParticleEye.Held(open, Style(_scareSeed)),
        };
        if (_aura.On) { float b = p.Brightness; if (!_aura.Place(ref p, _great, _greatSize, 4f)) return; p.Brightness = b; }
        scene.AddParticle(p);
    }

    static EyeStyle Style(int seed) => (EyeStyle)(int)(Hash01(seed + 9) * 4.99f);

    // ---- what is always there ----

    /// Eyes that hang in the air round the character, and shut when one comes close. Without a world they are at the edges of the screen.
    void Hang(EffectScene scene, in CastFrame f, float shown)
    {
        Vector3 box = new(15f, 3.4f, 15f);
        for (int i = 0; i < Hanging; i++)
        {
            int s = _seed + 3000 + i * 911;
            float every = HashRange(s, 5f, 10f), x = f.Age / every + Hash01(s + 1), lap = Floor(x), u = (x - lap) * every, last = every * HashRange(s + 2, 0.55f, 0.8f); int k = s + (int)lap * 53;
            if (f.Age < 1.2f + 0.25f * i || u > last) continue;
            float open = Smooth(Saturate(u / 0.22f)) * (1f - Smooth(Saturate((u - last + 0.25f) / 0.25f))), wink = Abs(u - last * HashRange(k + 1, 0.3f, 0.7f)); open *= Saturate(wink / 0.09f);
            var p = new ParticlePrimitive
            {
                AgeRatio = 0.5f, Seed = k, Role = PrimitiveRole.Eye, ColorOverride = f.Color, Rotation = HashRange(k + 2, -0.5f, 0.5f) + 0.05f * Sin(f.Age * 0.8f + i),
                Brightness = shown * Saturate(u / 0.14f) * Saturate((last - u) / 0.14f), Variant = ParticleEye.Held(open, Style(k), Hash01(k + 3) < 0.5f),
            };
            if (_aura.On)
            {
                Vector3 home = new Vector3(Hash01(k + 4), Hash01(k + 5), Hash01(k + 6)) * box, at = _aura.Nearest(home, box, out float outward) + new Vector3(0f, 0.55f + 0.05f * Sin(f.Age * 1.1f + i), 0f);
                Vector3 off = at - _aura.Root, eye = _aura.View.Eye - _aura.Root; off.Y = eye.Y = 0f;
                float near = off.Length(); if (near < 1.5f || near < 4.5f && Vector3.Dot(off, eye) > 0.6f * near * eye.Length()) continue;       // not in their face, nor in the way
                p.Brightness *= 1f - Smooth(Saturate(outward * 2.6f - 1.6f));
                float b = p.Brightness; if (b < 0.01f || !_aura.Place(ref p, at, HashRange(k + 7, 0.13f, 0.34f), 5f * f.Px)) continue;
                p.Brightness = b;       // paper does not sink into the fog
            }
            else
            {
                if (i >= 6) continue;
                Vector2 side = new(Hash01(k + 4) < 0.5f ? HashRange(k + 5, 0.05f, 0.22f) : HashRange(k + 5, 0.78f, 0.95f), HashRange(k + 6, 0.10f, 0.85f));
                p.Position = side * f.Size; p.Size = HashRange(k + 7, 0.025f, 0.05f) * f.Short;
            }
            scene.AddParticle(p);
        }
    }

    void Drift(EffectScene scene, in CastFrame f, float shown)
    {
        Vector3 box = new(11f, 4f, 11f);
        for (int i = 0; i < Scraps; i++)
        {
            int s = _seed + 9000 + i * 1723; float turn = f.Age * HashRange(s + 4, 0.5f, 1.6f) * Sign(s + 8) + s % 7;
            var p = new ParticlePrimitive { AgeRatio = 0.5f, Seed = s, Role = PrimitiveRole.Mote, ColorOverride = f.Color, Rotation = turn, Brightness = shown * 0.9f * Smooth(Saturate(f.Age / 1.5f)), Sway = 0f, Age = f.Age };
            if (_aura.On)
            {
                Vector3 home = new Vector3(Hash01(s + 1), Hash01(s + 2), Hash01(s + 3)) * box + new Vector3(0.22f * Sin(f.Age * 0.6f + s), HashRange(s + 5, 0.12f, 0.36f) * f.Age, 0.22f * Cos(f.Age * 0.5f + s));
                Vector3 at = _aura.Nearest(home, box, out float outward); p.Brightness *= 1f - Smooth(Saturate(outward * 2.6f - 1.6f));
                float b = p.Brightness; if (b < 0.01f || !_aura.Place(ref p, at, HashRange(s + 6, 0.012f, 0.036f), 1.5f * f.Px)) continue;
                p.Brightness = b; p.Size = Min(p.Size, 26f * f.Px);
            }
            else
            {
                float y = Hash01(s + 2) + f.Age * HashRange(s + 5, 0.02f, 0.06f);
                p.Position = new Vector2(Hash01(s + 1) + 0.02f * Sin(f.Age * 0.6f + s), 1.05f - 1.1f * (y - Floor(y))) * f.Size; p.Size = HashRange(s + 6, 3f, 9f) * f.Px;
            }
            scene.AddParticle(p);
        }
    }
}
