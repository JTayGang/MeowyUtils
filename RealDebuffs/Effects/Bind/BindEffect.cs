namespace RealDebuffs.Effects;

/// Bind: rope. Over the screen a tangle of it is flung and hauled taut (Tangle); in the world the ground is set with snares, and whoever puts a foot in one is strung up by it (Snares).
public sealed class BindEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Stroke(PrimitiveRole.MainStroke, "Ropes", "stroke.rope", hero: true),
        Slot.Particle(PrimitiveRole.Fibre, "Fibres", "particle.fibre"),
        Slot.Particle(PrimitiveRole.Dust, "Dust", "particle.dust"),
        Slot.Region(RegionKind.FlatFill, "Snares in the world", "region.snares"),
    ];

    const float VignetteAlpha = 0.12f, VignetteDepth = 0.11f, VignetteTighten = 0.05f;
    static readonly uint Vignette = Pack(0.022f, 0.015f, 0.010f);

    readonly Tangle _tangle = new();
    readonly WorldAura _aura = new();
    readonly Snares _snares = new();
    float _left = -1f;      // when the debuff ended
    float _from; int _again;      // when the ropes on the screen were flung, and how many times over
    bool _clings;      // a snare has them, and will keep them past the end

    /// Rope does not fade: it goes slack and drops, and the snares are drawn back into the ground; but the one that has them holds on.
    public override float FadeOutSeconds => _clings ? Captivity.Lingering : 2.6f;
    /// Seconds after the end when the last of those on the screen has dropped out of it.
    const float Fallen = 1.43f;

    public override string? HardcoreNote => "A snare hauls you off your feet and hangs you from its pole until it lets go. Without this the rope only snags your ankle and slips off. Your controls are left alone in combat.";
    public override bool HardcoreNeedsWorld => true;

    public BindEffect() : base(DebuffKind.Bind, "Bind",
        "Ropes are flung across the screen and hauled into a taut tangle, while snares lie in wait on the ground: step in one and it strings you up.",
        PaintOrder.Bind, "Bind",
        keywords: ["rope", "ropes", "bound", "tied", "tether", "tethered", "snared", "snare", "entangled"], envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        if (f.Fresh) { _from = f.Age; _again = 0; _clings = false; _left = -1f; }
        bool anew = !f.Leaving && _left >= 0f;      // applied again before it was all gone: those ropes are down, so others are flung
        if (anew) { _from = f.Age; _again++; }
        if (f.Fresh || f.Resized || anew) _tangle.Begin(unchecked(f.Seed + _again * 7907), f.Size, f.Age - _from);
        _aura.Update(scene, in f);
        // Alpha falls evenly over the whole of the leaving, and rope does not turn to glass: that is taken back out
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f;
        if (_aura.On)
        {
            _snares.Update(scene, in f, _aura, strength);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _snares });
        }
        _clings = _aura.On && (f.Leaving ? _clings && _snares.Up : _snares.Caught) && scene.Hardcore;
        _left = !f.Leaving ? -1f : _left < 0f ? f.Time : _left;
        float gone = _left < 0f ? -1f : Max(f.Time - _left, f.Leave * FadeOutSeconds), age = f.Age - _from;

        float haul = 0f;
        if (gone < Fallen)
        {
            _tangle.Step(age, f.Dt, f.Px, gone);
            for (int i = 0; i < _tangle.Count; i++)
            {
                var c = _tangle[i];
                if (c.Path.Count < 2) continue;
                if (c.Taut) haul += 1f / _tangle.Count;
                scene.AddStroke(new StrokePrimitive
                {
                    Path = c.Path, Lift = c.Lift, Open = c.Open,
                    Role = PrimitiveRole.MainStroke,
                    Reveal = 1f,
                    WidthHint = c.Diameter,
                    Brightness = strength,
                    Seed = c.Seed,
                    Phase = c.Seed % 63 * 0.1f,
                    Agitation = c.Agitation,
                    TipFlare = c.Landed ? 0f : 1f,
                    ColorOverride = f.Color,
                });
                if (c.LandedNow) End(scene, c, in f, false, 0.55f, strength);
                if (c.TautNow) Snap(scene, c, in f, strength);
            }
        }

        // The vignette closes in as the ropes are hauled taut.
        scene.RequestVignette(Vignette, VignetteDepth + VignetteTighten * haul,
                              strength * (1f - Smooth(Saturate(gone / 2.4f))) * VignetteAlpha * Saturate(age / 0.7f) * (0.7f + 0.3f * haul), priority: 20, f.Color);
    }

    /// Dust and fibres where a rope strikes the edge of the screen.
    static void End(EffectScene scene, Tangle.Cord c, in CastFrame f, bool start, float strength, float alpha)
    {
        Vector2 at, inward;
        if (start) { if (!ScreenEdges.TryFindEntry(c.Path, f.Size, out at, out inward)) return; }
        else { if (!ScreenEdges.TryFindExit(c.Path, f.Size, out at, out Vector2 outward)) return; inward = -outward; }
        Hit(scene, c, in f, at, inward * 0.65f + ScreenEdges.Inward(ScreenEdges.Nearest(f.Size, at)) * 0.5f, strength, alpha, start ? 31 : 17);
    }

    /// Pulled taut, it is shaken loose of its dust all along.
    static void Snap(EffectScene scene, Tangle.Cord c, in CastFrame f, float alpha)
    {
        End(scene, c, in f, true, 0.40f, alpha); End(scene, c, in f, false, 0.40f, alpha);
        for (int k = 1; k <= 3; k++)
        {
            c.Path.SampleAtArc(c.Path.Length * k / 4f, out Vector2 at, out _);
            if (at.X > 0f && at.Y > 0f && at.X < f.Size.X && at.Y < f.Size.Y) Hit(scene, c, in f, at, Vector2.UnitY, 0.30f, alpha, 7919 * k);
        }
    }

    static void Hit(EffectScene scene, Tangle.Cord c, in CastFrame f, Vector2 at, Vector2 way, float strength, float alpha, int salt) => scene.AddImpact(new ImpactPrimitive
    {
        StrokeRole = PrimitiveRole.MainStroke, Position = at, Direction = way.LengthSquared() > 1e-6f ? Vector2.Normalize(way) : Vector2.UnitY,
        Strength = strength, Brightness = alpha, Seed = unchecked(c.Seed + salt), StrokeSeed = c.Seed, ColorOverride = f.Color,
    });
}
