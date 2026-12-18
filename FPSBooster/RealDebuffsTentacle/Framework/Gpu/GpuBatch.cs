// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Gpu/GpuBatch.cs. Everything below the closing marker is byte-identical to the source. ----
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

/// What the GPU draws this frame, packed flat for upload: swept tubes with their cups, and revolved solids. Layout is shared with Gpu3D.hlsl.
public sealed class GpuBatch
{
    public const int MaxTubes = 32, MaxRows = 4096, MaxCups = 1024, MaxSolids = 2048;
    public const float DepthRange = 20000f, LayerPx = 600f;  // depth of the pass in px; tube i sits i * LayerPx in front of the first

    // Row, 4 x float4: (Px, Py, Radius, Arc) (Tx, Ty, SinA, CapW) (Psi, Wet, Tone, LumpTilt) (WX, WRing, BumpAmp, CapAxial)
    public readonly Vector4[] Rows = new Vector4[MaxRows * 4];
    // Tube, 4 x float4: (row0, rows, material, 0) (lenSegs, aroundSegs, z, alpha) (reliefOy, bumpWave, dye, fog) (agit, cups0, cups, 0)
    public readonly Vector4[] Tubes = new Vector4[1024];  // one texture row; MaxTubes * 4 are used
    // Cup, 1 x float4: (arc px, belt side +-1, radius px, tube index)
    public readonly Vector4[] Cups = new Vector4[MaxCups];
    // Solid, 4 x float4: (centre xyz, radius) (axis xyz, profile) (tangent xyz, material) (stretch, wet, tone, alpha)
    public readonly Vector4[] Solids = new Vector4[MaxSolids * 4];

    public int RowCount, TubeCount, CupCount, SolidCount;

    /// True once the host has a working GPU renderer; materials that can draw on it then submit here instead of building meshes.
    public bool Enabled;

    /// Set by the host each frame: draws the GPU picture into the draw list at the point the renderer chooses.
    public Action<ImDrawListPtr>? Place;

    public void Clear() => RowCount = TubeCount = CupCount = SolidCount = 0;

    /// Starts a tube; returns false if the batch is full. Add its rows with AddRow, its cups with AddCup, then call EndTube.
    public bool BeginTube(int material, float z, float alpha, float reliefOy, float bumpWave, float dye, float fog, float agit)
    {
        if (TubeCount >= MaxTubes) return false;
        int t = TubeCount * 4;
        Tubes[t] = new(RowCount, 0, material, 0);
        Tubes[t + 1] = new(0, 0, z, alpha);
        Tubes[t + 2] = new(reliefOy, bumpWave, dye, fog);
        Tubes[t + 3] = new(agit, CupCount, 0, 0);
        return true;
    }

    public bool AddRow(Vector2 p, float radius, float arc, Vector2 t, float sinA, float capW,
                       float psi, float wet, float tone, float lump, float wx, float wRing, float bump, float capAxial)
    {
        if (RowCount >= MaxRows) return false;
        int r = RowCount++ * 4;
        Rows[r] = new(p.X, p.Y, radius, arc);
        Rows[r + 1] = new(t.X, t.Y, sinA, capW);
        Rows[r + 2] = new(psi, wet, tone, lump);
        Rows[r + 3] = new(wx, wRing, bump, capAxial);
        return true;
    }

    public void AddCup(float arc, float belt, float radius)
    {
        if (CupCount < MaxCups) Cups[CupCount++] = new(arc, belt, radius, TubeCount);
    }

    /// Closes the tube; its tessellation follows its rows (about one segment per `segPx` along, one per `aroundPx` of the visible half-rim).
    public void EndTube(float segPx, float aroundPx, float maxRadius)
    {
        int t = TubeCount * 4;
        int rows = RowCount - (int)Tubes[t].X;
        if (rows < 2) { RowCount = (int)Tubes[t].X; CupCount = (int)Tubes[t + 3].Y; return; }
        float arc = Rows[(RowCount - 1) * 4].W - Rows[((int)Tubes[t].X) * 4].W;
        Tubes[t].Y = rows;
        Tubes[t + 1].X = Math.Clamp(Ceiling(arc / segPx), rows - 1, 600);
        Tubes[t + 1].Y = Math.Clamp(Ceiling(PI * maxRadius / aroundPx), 16, 96);
        Tubes[t + 3].Z = CupCount - (int)Tubes[t + 3].Y;
        TubeCount++;
    }

    /// A revolved solid (drop, eye, link, candle): centre, outward axis, tangent, size, profile and material.
    public void AddSolid(Vector3 c, float radius, Vector3 axis, int profile, Vector3 tangent, int material, float stretch, float wet, float tone, float alpha)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * 4;
        Solids[s] = new(c, radius);
        Solids[s + 1] = new(axis, profile);
        Solids[s + 2] = new(tangent, material);
        Solids[s + 3] = new(stretch, wet, tone, alpha);
    }
}

/// The GPU's material table, built from SurfacePresets so the shader and the matcaps cannot disagree. 4 x float4 per slot.
public static class GpuMaterials
{
    public const int Flesh = 0, WetCoat = 1, BlackIron = 2, WornSteel = 3, AgedIron = 4, Hemp = 5, Tarred = 6, Horn = 7, Tallow = 8, Rust = 9, Slots = 16;

    static readonly SurfaceSpec[] Specs =
    {
        SurfacePresets.ParasiteFlesh, SurfacePresets.WetCoat, SurfacePresets.BlackIron, SurfacePresets.WornSteel, SurfacePresets.AgedIron,
        SurfacePresets.Hemp, SurfacePresets.Tarred, SurfacePresets.Horn, SurfacePresets.Tallow, SurfacePresets.Rust,
    };

    public static void Fill(Vector4[] table)
    {
        for (int i = 0; i < Specs.Length; i++)
        {
            ref readonly SurfaceSpec s = ref Specs[i];
            table[i * 4] = new(s.Albedo, s.Metalness);
            table[i * 4 + 1] = new(s.F0, s.Roughness);
            table[i * 4 + 2] = new(s.EnvStrength, s.Ambient, s.Wrap, 0f);
            table[i * 4 + 3] = new(s.Scatter, 0f);
        }
    }
}
