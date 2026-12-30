namespace RealDebuffs.Effects.Framework;

/// Uniform full-rectangle fill; ignores the edge mask (flat washes like Blind's darkening, solid bands).
public sealed class RegionFlatFill : IRegionMaterial
{
    public string Name => "region.flat-fill";

    public void Draw(in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.001f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;
        fx.Full(FxScreen.Wash, WithAlpha(r.Tint, 1f), a);
    }
}

/// Per-edge fading gradient: each enabled edge draws a band fading toward the centre; corners double-tint.
public sealed class RegionEdgeGlow : IRegionMaterial
{
    public string Name => "region.edge-glow";

    public void Draw(in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.001f) return;

        if (ctx.Gpu?.Fx is not { } fx) return;
        fx.EdgeLight(r.Min, r.Max, (r.Top ? 1 : 0) | (r.Bottom ? 2 : 0) | (r.Left ? 4 : 0) | (r.Right ? 8 : 0), WithAlpha(r.Tint, 1f), a);
    }
}

/// Firelight on the surroundings as a vertex grid: alpha ~(1-s)^2.2 down the rows, per-column drift.
public sealed class RegionFirelight : IRegionMaterial
{
    readonly string _name;
    readonly Palette _ramp;

    public RegionFirelight() : this("region.firelight", FireColor.Flame) { }

    /// The same thrown light on another heat ramp: one registered per theme (see region.hellglow).
    internal RegionFirelight(string name, Palette ramp)
    {
        _name = name;
        _ramp = ramp;
    }

    public string Name => _name;

    public void Draw(in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.002f || ctx.Gpu?.Fx is not { } fx) return;
        fx.EdgeLight(r.Min, r.Max, 2 | 4 | 8, WithAlpha(_ramp.Sample(0.42f), 1f), a * 0.45f, flicker: 1f);
    }
}

/// Region helpers shared by the effects: washes, edge light, pools, murk.
internal static class SceneRegions
{
    public static void Wash(this EffectScene scene, Vector2 size, uint tint, float alpha, Vector4? color)
    {
        if (alpha <= 0.002f) return;
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = size, Tint = tint, Alpha = alpha, ColorOverride = color });
    }

    /// A wash that comes and goes in an instant. Always use this for one, never Wash: FlashLimiter keeps it gentle.
    public static void Flash(this EffectScene scene, in CastFrame f, uint tint, float alpha) =>
        scene.Wash(f.Size, tint, scene.Flashes.Take(alpha, f.Color is { } c ? Pack(c.X, c.Y, c.Z) : tint, f.Dt), f.Color);

    /// Light spilling in from all four screen edges.
    public static void EdgeSpill(this EffectScene scene, Vector2 size, float depth, uint tint, float alpha, Vector4? color)
    {
        if (alpha <= 0.002f) return;
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = new(size.X, depth), Tint = tint, Alpha = alpha, Top = true, ColorOverride = color });
        scene.AddRegion(new RegionPrimitive { Min = new(0f, size.Y - depth), Max = size, Tint = tint, Alpha = alpha, Bottom = true, ColorOverride = color });
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = new(depth, size.Y), Tint = tint, Alpha = alpha, Left = true, ColorOverride = color });
        scene.AddRegion(new RegionPrimitive { Min = new(size.X - depth, 0f), Max = size, Tint = tint, Alpha = alpha, Right = true, ColorOverride = color });
    }

    /// A band of light or gloom pooled along the bottom edge.
    public static void Pool(this EffectScene scene, Vector2 size, float depth, uint tint, float alpha, Vector4? color)
    {
        if (alpha <= 0.002f || depth <= 1f) return;
        scene.AddRegion(new RegionPrimitive { Min = new(0f, size.Y - depth), Max = size, Tint = tint, Alpha = alpha, Bottom = true, ColorOverride = color });
    }

    /// The dim mood under a heavy effect: an edge vignette plus gloom pooled along the bottom, swelling slowly.
    public static void Murk(this EffectScene scene, in CastFrame f, in MurkStyle m)
    {
        float ramp = Saturate(f.Age / m.RampSeconds);
        scene.RequestVignette(m.Vignette, 0.12f, f.Alpha * m.VignetteAlpha * ramp, priority: 20, f.Color);
        float depth = f.Size.Y * m.PoolDepth * (1f + m.Swell * Pulse(f.Time, m.SwellSeconds)) * ramp;
        scene.Pool(f.Size, depth, m.Pool, m.PoolAlpha * f.Alpha, f.Color);
    }
}

/// Tints and timing for SceneRegions.Murk (alphas and depth are fractions; the pool depth is of screen height).
internal readonly record struct MurkStyle(uint Vignette, float VignetteAlpha, uint Pool, float PoolAlpha, float PoolDepth,
                                          float RampSeconds, float Swell, float SwellSeconds);
