namespace RealDebuffs.Effects.Framework;

/// The styles of Hotbar.hlsl: append only.
public enum FxSlot { Sealed, Frozen, Withered }

public sealed partial class FxBatch
{
    /// How far past the icon a cover may reach, in sides of it (icicles, the glow of a seal).
    const float SlotMargin = 0.28f;

    readonly List<Vector4> _slots = new();

    /// Covers a hotbar icon. gone 0..1: untouched to wholly covered; heat: how hard a seal burns, or the thorns on a withered one. It goes in the under picture, which lies beneath every Dalamud window, and it is there whichever half of
    /// the effect is shown: the hotbar is neither the view nor the world.
    public void Slot(FxSlot style, in HotbarSlot slot, float alpha, float gone, float heat, int seed, Vector4? color)
    {
        alpha = Saturate(alpha * slot.Alpha);
        if (alpha <= 0.004f || gone <= 0.002f || slot.Side < 4f) return;
        Vector2 m = new(slot.Side * SlotMargin), lo = Vector2.Max(slot.Min - m, Vector2.Zero), hi = Vector2.Min(slot.Min + new Vector2(slot.Side) + m, Screen);
        if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        NeedsScene = true;
        _slots.Add(new((float)style, alpha, Saturate(gone), heat)); _slots.Add(new(lo.X, lo.Y, hi.X, hi.Y));
        _slots.Add(color is { } c ? new(c.X, c.Y, c.Z, 1f) : new(1f, 1f, 1f, 0f));
        _slots.Add(new(slot.Min, slot.Side, Hash01(seed + slot.Key * 7919)));
    }

    /// Puts the covers down, over everything else in the under picture; once all of that is there.
    public void LaySlots()
    {
        for (int i = 0; i + 3 < _slots.Count; i += 4)
        {
            var d = Add(FxPipe.Slot, over: false, top: true); if (d.IsEmpty) break;
            for (int k = 0; k < 4; k++) d[k] = _slots[i + k];
            d[4] = d[5] = default;
        }
        _slots.Clear();
    }
}
