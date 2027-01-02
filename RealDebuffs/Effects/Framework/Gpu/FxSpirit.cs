namespace RealDebuffs.Effects.Framework;

/// Weakness's spirit (Spirit.hlsl).
public sealed partial class FxBatch
{
    /// The character's own picture, coming out of them within the rectangle lo..hi: off is how far its head has gone from theirs, the feet stay where they are. out_ 0..1 and a little over; jolt 0..1: it was just caught.
    public void Spirit(Vector2 lo, Vector2 hi, float alpha, float out_, float jolt, Vector3 off, Vector3 chest, int seed, uint color, bool tinted)
    {
        if (View == null || alpha <= 0.004f || hi.X <= lo.X || hi.Y <= lo.Y) return;
        var d = Add(FxPipe.Spirit, top: true); if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new(0f, Saturate(alpha), out_, jolt); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(color) with { W = tinted ? 1f : 0f };
        d[3] = new(off, (seed & 255) * 0.137f); d[4] = new(chest, 0f); d[5] = default;
    }

    /// The same as it is felt from inside: colour ebbs from the sides of the picture, and pale wisps go up there.
    public void Ebb(float alpha, float out_, float jolt, int seed, uint color, bool tinted)
    {
        if (NoGlass || alpha <= 0.004f) return;
        var d = Add(FxPipe.Spirit); if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new(1f, Saturate(alpha), out_, jolt); d[1] = new(0f, 0f, Screen.X, Screen.Y); d[2] = Col(color) with { W = tinted ? 1f : 0f };
        d[3] = new(0f, 0f, 0f, (seed & 255) * 0.137f); d[4] = d[5] = default;
    }
}
