namespace RealDebuffs.Effects;

/// Sludge: tar. In the world a wide pit of it wells up where the character is and stays there; in it they can only wade, and can walk out of it (TarPit).
/// On the screen it creeps in round the edges and comes down in slow, heavy drips (Ooze, as tar), and a great bubble that bursts close by spatters it.
public sealed class SludgeEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Region(RegionKind.EdgeGlow, "Tar on the glass", "region.ooze", hero: true),
        Slot.Region(RegionKind.FlatFill, "Tar pit", "region.tar-pit"),
    ];

    const float FirstMin = 7f, FirstMax = 12f, GapMin = 13f, GapMax = 22f;
    const int Fumes = 14;
    /// How much of the leaving what is on the screen takes; the pit soaks away after it.
    const float Clears = 0.22f;

    readonly WorldAura _aura = new();
    readonly TarPit _pit = new();
    internal TarPit Pit => _pit;
    readonly Ooze _ooze = new() { Tar = true, Pace = 0.62f };
    FlashSchedule _when;
    float _deep, _until;

    public override float FadeOutSeconds => 9f;
    protected override float MaxStep => 0.05f;

    public override string? HardcoreNote => "The tar slows you to a walk, and you can't jump while you stand in it. Your controls are left alone in combat.";
    public override bool HardcoreNeedsWorld => true;

    public SludgeEffect() : base(DebuffKind.Sludge, "Sludge",
        "A wide pit of black, sticky tar wells up around you and stays where it is. While you are in it you can only wade: it strings after every step, climbs your boots and closes slowly over your footprints, while great bubbles burst and spatter your sight.",
        PaintOrder.Sludge, "Sludge", keywords: ["sludge", "muck", "mire", "tar", "pitch"], envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _aura.Update(scene, in f);
        if (f.Fresh) { _deep = 0f; _until = -1f; _ooze.Begin(f.Seed); _when.Begin(f.Seed, HashRange(f.Seed + 6, FirstMin, FirstMax)); }
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f, clear = 1f - Smooth(Saturate(f.Leave / Clears)), shown = strength * clear;

        if (_aura.On)
        {
            _pit.Update(scene, in f, _aura, strength);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _pit });
            if (_pit.Spat(out int seed)) _ooze.Splat(f.Age, seed);
        }
        // out of the pit there is less of it on the glass
        _deep += ((!_aura.On || _pit.Has ? 1f : 0f) - _deep) * (1f - Exp(-f.Dt * 0.8f));
        if (shown <= 0.004f) return;

        if (_until >= 0f && f.Age >= _until) { _until = -1f; _when.Finish(f.Age, GapMin, GapMax); }
        if (!f.Leaving && _until < 0f && _when.TryStart(f.Age, out int s)) { _until = f.Age + 10f; if (_aura.On || Hash01(s) < 0.5f) _ooze.Pour(f.Age, s); else _ooze.Splat(f.Age, s); }

        if (scene.Gpu.Fx is { } fx) Darken(fx, in f, shown);
        scene.RequestVignette(0xFF081014, 0.20f, shown * 0.40f * Smooth(Saturate(f.Age / 2f)), priority: 20, f.Color);
        float close = (1f - Exp(-f.Age * 0.9f)) * (0.62f + 0.30f * _deep + 0.04f * Sin(f.Age * 0.4f)) * clear;
        _ooze.Update(in f, clear, close);
        scene.AddRegion(new RegionPrimitive { Top = true, Bottom = true, Left = true, Right = true, Min = Vector2.Zero, Max = f.Size, Tint = TarColor.Body, Alpha = strength * Saturate(clear * 3f), ColorOverride = f.Color, State = _ooze });
    }

    /// The picture goes a little brown and dull, and a heavy haze lies over the pit.
    void Darken(FxBatch fx, in CastFrame f, float shown)
    {
        Vector4? own = f.Color;
        uint C(float r, float g, float b, float a = 1f) => WithAlpha(own is { } o ? Pack(o.X, o.Y, o.Z) : Pack(r, g, b), Saturate(a));
        fx.Lens(FxLens.Grade, shown * Smooth(Saturate(f.Age / 1.6f)), 0.16f + 0.10f * _deep, 0.25f, C(1f, 0.90f, 0.74f), d3: new(0f, 0.08f, 0.24f, 1f * f.Px), d4: new(0f, 0f, 0.42f, 1f));
        if (!_aura.On) return;
        for (int i = 0; i < Fumes; i++)
        {
            int s = f.Seed + 7000 + i * 131; float x = f.Age / (4.5f + 2f * Hash01(s)) + Hash01(s + 1), lap = Floor(x), u = x - lap; int k = s + (int)lap * 7919;
            float dir = Hash01(k + 1) * Tau + 0.4f * u, far = 6f * Sqrt(Hash01(k + 2)), r = 0.22f + 0.30f * u;
            Vector3 at = _pit.Centre + new Vector3(Cos(dir) * far, 0f, Sin(dir) * far); if (_pit.Full(at) < 0.6f) continue;
            at.Y = _pit.Top(at) + 0.10f + 0.55f * u;
            fx.Spark(FxSpark.Vapor, at, at, r, r, C(0.20f, 0.17f, 0.12f, shown * 0.09f * Smooth(Saturate(u / 0.25f)) * (1f - Smooth(Saturate((u - 0.5f) / 0.5f)))), 1f, k, softness: 0.3f);
        }
    }
}
