// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Materials/Regions.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
namespace RealDebuffs.Effects.Framework;

/// Uniform full-rectangle fill; ignores the edge mask (flat washes like Blind's darkening, solid bands).
public sealed class RegionFlatFill : IRegionMaterial
{
    public string Name => "region.flat-fill";

    public void Draw(ImDrawListPtr dl, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.001f) return;

        dl.AddRectFilled(r.Min, r.Max, WithAlpha(r.Tint, a));
    }
}

/// Per-edge fading gradient: each enabled edge draws a band fading toward the centre; corners double-tint.
public sealed class RegionEdgeGlow : IRegionMaterial
{
    public string Name => "region.edge-glow";

    public void Draw(ImDrawListPtr dl, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.001f) return;

        uint tint = WithAlpha(r.Tint, a);
        uint clear = WithAlpha(r.Tint, 0f);
        var tl = r.Min;
        var br = r.Max;

        if (r.Top)
            dl.AddRectFilledMultiColor(tl, br, tint, tint, clear, clear);

        if (r.Bottom)
            dl.AddRectFilledMultiColor(tl, br, clear, clear, tint, tint);

        if (r.Left)
            dl.AddRectFilledMultiColor(tl, br, tint, clear, clear, tint);

        if (r.Right)
            dl.AddRectFilledMultiColor(tl, br, clear, tint, tint, clear);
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

    const int Rows = 8;

    public void Draw(ImDrawListPtr dl, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.002f) return;

        float t = ctx.Time;
        Vector2 uv = MeshDraw.WhiteUv(t);

        float left = r.Min.X, right = r.Max.X, bottom = r.Max.Y;
        float width = right - left;
        float reach = r.Max.Y - r.Min.Y;
        if (width < 8f || reach < 4f) return;

        // bottom glow
        int cols = Math.Clamp((int)(width / 46f), 10, 40);

        // Brighter mid-screen (flames are tallest there) plus per-column drifting flicker; both depend only on the column
        Span<float> mid = stackalloc float[cols + 1];
        Span<float> flick = stackalloc float[cols + 1];
        for (int c = 0; c <= cols; c++)
        {
            float x01 = c / (float)cols;
            mid[c] = 1f - 0.32f * Abs(x01 - 0.5f) * 2f;
            float f = 0.68f + 0.32f * (0.5f + 0.5f * Noise.Perlin(x01 * 7.5f + 3.1f, t * 1.15f));
            f *= 0.90f + 0.10f * (0.5f + 0.5f * Noise.Perlin(x01 * 19f, t * 3.4f));
            flick[c] = f;
        }

        int i = 0;
        for (int row = 0; row <= Rows; row++)
        {
            float s = row / (float)Rows;
            float fall = Pow(1f - s, 2.2f);
            float y = bottom - s * reach;
            uint baseCol = _ramp.Sample(0.60f - 0.34f * s);

            for (int c = 0; c <= cols; c++)
            {
                MeshDraw.P[i] = new(left + c / (float)cols * width, y);
                MeshDraw.C[i] = WithAlpha(baseCol, a * fall * mid[c] * flick[c]);
                i++;
            }
        }
        MeshDraw.Grid(dl, cols, Rows, uv);

        // lower side glow (both sides, mirrored)
        float sideW = Min(width * 0.20f, ctx.ShortSide * 0.34f);
        float sideH = Min(reach * 1.25f, ctx.ScreenH * 0.55f);
        const int sCols = 5, sRows = 8;
        Span<float> hFall = stackalloc float[sCols + 1];
        for (int c = 0; c <= sCols; c++)
            hFall[c] = Pow(1f - c / (float)sCols, 2.0f);  // c/sCols: 0 at the screen edge -> 1 inward

        for (int side = 0; side < 2; side++)
        {
            i = 0;
            for (int row = 0; row <= sRows; row++)
            {
                float sy = row / (float)sRows;
                float y = bottom - sy * sideH;
                float vFall = Pow(1f - sy, 1.6f);
                float rowFlick = 0.7f + 0.3f * (0.5f + 0.5f * Noise.Perlin(sy * 3f + side * 11f, t * 1.3f));
                uint col = _ramp.Sample(0.55f - 0.30f * sy);

                for (int c = 0; c <= sCols; c++)
                {
                    float sx = c / (float)sCols;
                    float x = side == 0 ? left + sx * sideW : right - sx * sideW;
                    MeshDraw.P[i] = new(x, y);
                    MeshDraw.C[i] = WithAlpha(col, a * 0.62f * hFall[c] * vFall * rowFlick);
                    i++;
                }
            }
            MeshDraw.Grid(dl, sCols, sRows, uv);
        }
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
