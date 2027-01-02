namespace RealDebuffs.Effects.Framework;

/// Cloth (Cloth.hlsl): sheets drawn as meshes, from the net of points that moves them.
public sealed partial class FxBatch
{
    /// A sheet to draw: where its header is, and whether it hangs over the screen (then it has a picture of its own, placed by Veil) or stands in the world.
    public readonly record struct Woven(bool Over, int First, bool Screen);
    public readonly List<Woven> Cloths = new(8);

    /// A sheet of cloth from its points, row after row. In the world, or on the screen when `screen` (pixels, z toward the viewer). size: how large it is when it lies flat, in its own unit;
    /// dense 0..1: how little shows through; pulled 0..1: how hard it is being drawn out along its length, which creases it.
    public bool Cloth(ReadOnlySpan<Vector3> at, ReadOnlySpan<float> slack, int cols, int rows, Vector2 size, bool screen, float alpha, float dense, float ground, uint tint, bool tinted, int seed, float pulled = 0f)
    {
        int n = cols * rows;
        if (screen && NoGlass || !screen && View == null || alpha <= 0.004f || n < 9 || at.Length < n || FleshUsed + 4 + n > FleshTexels) return false;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed; var d = FleshData.AsSpan(first);
        d[0] = new(cols, rows, screen ? 1f : 0f, ground);
        d[1] = new(Saturate(alpha), Saturate(dense), Saturate(pulled), 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(size, (seed & 1023) * 0.0137f, 0f);
        for (int i = 0; i < n; i++) d[4 + i] = new(at[i], slack.IsEmpty ? 0f : slack[i]);
        FleshUsed += 4 + n;
        Cloths.Add(new(Over, first, screen));
        NeedsScene = true; if (!screen) UsesWorld = true;
        return true;
    }

    /// Lays the picture of the sheets that hang over the screen here, and their shadow on what is behind them.
    public void Veil(float alpha)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Veil);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f); d[1] = new(0f, 0f, Screen.X, Screen.Y); d[2] = d[3] = d[4] = d[5] = default;
        NeedsScene = true;
    }
}
