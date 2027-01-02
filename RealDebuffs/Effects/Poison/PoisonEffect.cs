namespace RealDebuffs.Effects;

/// Poison: slime. In the world it wells up out of the ground in pools; ropes of it rise out of them, close over arms and legs and drag the character down into it, where they stick (Infestation, as slime).
/// On the screen it creeps in round the edges, drips and hangs in strings (Ooze), and now and then more of it comes at once.
public sealed class PoisonEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Region(RegionKind.EdgeGlow, "Slime on the glass", "region.ooze", hero: true),
        Slot.Region(RegionKind.FlatFill, "Slime in the world", "region.slime-pit"),
    ];

    enum Gush { None, Splat, Swell, Pour }

    const float FirstMin = 3.5f, FirstMax = 6f, GapMin = 6f, GapMax = 12f;
    const int Fumes = 16;
    /// How much of the leaving what is on the screen takes; what is in the world lingers, as Disease's and Hysteria's do.
    const float Clears = 0.10f;

    readonly WorldAura _aura = new();
    readonly Infestation _haunt = new(slime: true);
    readonly Ooze _ooze = new();
    FlashSchedule _when;
    Gush _gush, _last;
    float _from, _life, _deep;

    public override float FadeOutSeconds => Captivity.Lingering;
    protected override float MaxStep => 0.05f;

    public override string? HardcoreNote => "Slime that has hold of you slows you to a walk, and pins you down, where you can't move. When the popup comes up, click it or tap Jump quickly to break free; a cleanse frees you at once. Without this it only grabs at you as you pass. That lasts in combat too.";
    public override bool HardcoreNeedsWorld => true;

    public PoisonEffect() : base(DebuffKind.Poison, "Poison",
        "You are wading in poisonous slime. It creeps in over your view, drips and hangs in strings, and ropes of it rise out of the ground, close over your arms and legs and drag you down until you are stuck fast.",
        PaintOrder.Poison, new Dictionary<string, float> { ["Poison"] = 1f, ["Toxicosis"] = 1f },
        keywords: ["poison", "poisoned", "venom", "envenomed", "toxic", "slime", "slimed", "ooze", "goo"], envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _aura.Update(scene, in f);
        if (f.Fresh) { _gush = _last = Gush.None; _deep = 0f; _ooze.Begin(f.Seed); _when.Begin(f.Seed, HashRange(f.Seed + 6, FirstMin, FirstMax)); }
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f, clear = 1f - Smooth(Saturate(f.Leave / Clears)), shown = strength * clear;

        if (_aura.On)
        {
            _haunt.Update(scene, in f, _aura, strength);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _haunt });
        }
        // down in it, more of it is on the glass
        _deep += ((_aura.On && _haunt.Has ? 1f : 0f) - _deep) * (1f - Exp(-f.Dt * 0.9f));
        if (shown <= 0.004f) return;

        Gushes(in f);
        float t = f.Age - _from, swell = _gush == Gush.Swell ? Smooth(Saturate(t / 1.3f)) * (1f - Smooth(Saturate((t - _life + 1.8f) / 1.8f))) : 0f;
        if (scene.Gpu.Fx is { } fx) Sicken(fx, in f, shown);
        // leaving, it draws back over the edges rather than fading
        float close = (1f - Exp(-f.Age * 1.5f)) * (1f + 0.05f * Sin(f.Age * 0.6f) + 0.22f * _deep + 0.55f * swell) * clear;
        _ooze.Update(in f, clear, close);
        scene.AddRegion(new RegionPrimitive { Top = true, Bottom = true, Left = true, Right = true, Min = Vector2.Zero, Max = f.Size, Tint = SlimeColor.Body, Alpha = strength * Saturate(clear * 3f), ColorOverride = f.Color, State = _ooze });
    }

    void Gushes(in CastFrame f)
    {
        if (_gush != Gush.None && f.Age >= _from + _life) { _last = _gush; _gush = Gush.None; _when.Finish(f.Age, GapMin, GapMax); }
        if (_gush != Gush.None || f.Leaving || !_when.TryStart(f.Age, out int s)) return;
        float roll = Hash01(s + 1); _gush = roll < 0.40f ? Gush.Splat : roll < 0.68f ? Gush.Swell : Gush.Pour;
        if (_gush == _last) _gush = (Gush)((int)_gush % 3 + 1);
        _from = f.Age;
        switch (_gush)
        {
            case Gush.Splat: _life = 5f; _ooze.Splat(f.Age, s); break;
            case Gush.Swell: _life = HashRange(s + 2, 4.5f, 6f); break;
            default: _life = 6.5f; _ooze.Pour(f.Age, s); break;
        }
    }

    /// The picture sours toward its edges, the colour of health leaves the skin, and fumes stand over it.
    void Sicken(FxBatch fx, in CastFrame f, float shown)
    {
        Vector4? own = f.Color;
        uint C(float r, float g, float b, float a = 1f) => WithAlpha(own is { } o ? Pack(o.X, o.Y, o.Z) : Pack(r, g, b), Saturate(a));
        float slow = 0.5f + 0.5f * Sin(f.Age * 1.3f + 0.8f * Sin(f.Age * 0.37f));
        fx.Lens(FxLens.Grade, shown * Smooth(Saturate(f.Age / 1.2f)), 0.24f + 0.10f * _deep, 0.25f + 0.25f * slow, C(0.81f, 1f, 0.59f),
                d3: new(0f, 0.08f, 0.26f + 0.10f * slow, (1.5f + 3f * slow) * f.Px), d4: new(0f, 5f * f.Px * slow, 0.42f, 1f));
        if (!_aura.On || _aura.View.Body is null) return;
        if (_aura.View.TryBodyRect(f.Size, 0.1f, out var lo, out var hi))
            fx.World(FxWorld.Pallor, shown, lo, hi, 0.45f * Smooth(Saturate(f.Age / 2f)), color: C(0.63f, 0.77f, 0.38f), d3: new(0.12f, 0f, 0f, 0f), top: true);
        for (int i = 0; i < Fumes; i++)
        {
            int s = f.Seed + 7000 + i * 131; float x = f.Age / (3f + 1.4f * Hash01(s)) + Hash01(s + 1), lap = Floor(x), u = x - lap; int k = s + (int)lap * 7919;
            float dir = Hash01(k + 1) * Tau + 0.6f * u, far = HashRange(k + 2, 0.4f, 2.6f), r = 0.13f + 0.20f * u;
            Vector3 at = _aura.Root + new Vector3(Cos(dir) * far, 0.10f + 0.65f * u * HashRange(k + 3, 0.4f, 1f), Sin(dir) * far);
            fx.Spark(FxSpark.Vapor, at, at, r, r, C(0.50f, 0.62f, 0.20f, shown * 0.15f * Smooth(Saturate(u / 0.25f)) * (1f - Smooth(Saturate((u - 0.5f) / 0.5f)))), 1f, k, softness: 0.3f);
        }
    }
}
