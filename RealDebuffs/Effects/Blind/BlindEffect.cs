namespace RealDebuffs.Effects;

/// Blind: a blindfold is pulled down over the eyes and tied. The world shows only as shapes through the cloth, and plainly in the gap below it.
public sealed class BlindEffect : SceneEffect
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Region(RegionKind.FlatFill, "Blindfold", "region.flat-fill", hero: true),
    ];

    const uint Black = 0xFF000000u;
    /// Near-black wool with a trace of blue.
    static readonly uint Cloth = Pack(0.34f, 0.325f, 0.375f);

    const float DrawnDown = 0.95f, TiedAt = 1.05f;   // seconds: the cloth comes down, then two tugs as it is knotted

    public BlindEffect() : base(DebuffKind.Blind, "Blind", "A dark blindfold comes down over your eyes and is pulled tight: only shapes show through the cloth, and a sliver of the world below it.", PaintOrder.Blind, "Blind", envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        float down = Smooth(Saturate(f.Age / DrawnDown));
        if (scene.Gpu.Fx is not { } fx || !scene.Materials.IsDefault(Kind, RegionKind.FlatFill))
        {
            scene.Wash(f.Size, Black, 0.62f * f.Alpha * down, f.Color);
            scene.RequestVignette(Black, 0.24f, f.Alpha, priority: 100, f.Color);
            return;
        }

        float knot = f.Age - TiedAt;
        float tug = knot > 0f ? Exp(-knot * 5f) * Sin(knot * 15f) : 0f;
        float drop = down + 0.012f * tug + 0.004f * Sin(f.Time * 1.1f);      // it stirs as you breathe
        float swing = (1f - down) * Sign(f.Seed) * 1.3f + 0.35f * tug;
        // when the status lifts the cloth is drawn back up, still opaque, rather than fading where it hangs
        drop *= 1f - Smooth(Saturate(f.Leave * 1.25f));
        fx.Full(FxScreen.Vision, f.Color is { } c ? Pack(c.X * 0.6f, c.Y * 0.6f, c.Z * 0.6f) : Cloth, Saturate(f.Alpha * 4f), drop, swing, new(Hash01(f.Seed + 5) * 7f, 0f));
        scene.RequestVignette(Black, 0.20f, 0.45f * f.Alpha * down, priority: 100, f.Color);
    }
}
