using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>One drip pool prepared for the GPU puddle pass. <see cref="Center"/> is already lifted off the collision hit.</summary>
internal struct PuddleInstance
{
    public Vector3 Center, AxisX, AxisZ, Normal;
    public int Kind;                    // 0 blood, 1 water, 2 slime, 3 drool (LiquidLab.Kind order)
    public float Wet, Fade;
    public float EdgeThickness;         // film thickness (yalms) at which the rim is drawn
    public float EdgeSoftness;          // thickness range (yalms) over which opacity ramps in above the rim
    public int MinU, MaxU, MinV, MaxV;  // occupied cell bounds
    public float[] Thickness;           // GridCells * GridCells film thickness in yalms
}

/// <summary>Per-frame settings shared by every puddle.</summary>
internal struct PuddleFrameSettings
{
    public Matrix4x4 ViewProjection;
    public Vector3 Eye;
    public Vector3 Light;
    public Vector2 ViewportSize;
    public float Relief, Ambient, Gloss, Shininess, Opacity;
    public int DebugMode;               // 0 off, 1 = paint depth-rejected puddle pixels magenta
}

/// <summary>
/// Packs LiquidLab's pools into two small GPU inputs for <see cref="PuddleShader"/>: a float4 parameter row and an
/// R32_Float thickness atlas. Pure managed code (no D3D) so it can be exercised headless. The texel layout here and the
/// reads in the HLSL must stay in step.
///
/// Parameter row (float4 texels):
///   0 viewport.xy, poolCount, -            1 patch rect xy, wh           2 eye.xyz, reserved
///   3 light.xyz, relief                    4 ambient, gloss, shininess, opacity
///   5 reserved.xyz, conservative           6 sceneDepth w,h, debugMode, reserved
///   7 layer-A rect xywh                    8 layer-A texture w,h, hasLayerA, cellSize
///   9 gridCells, atlasTilesPerRow, 0, 0
///   pool i at 16 + 10*i:  +0 c0  +1 cx  +2 cz  (clip-space plane basis)  +3 center.xyz,kind  +4 axisX.xyz,wet
///                         +5 axisZ.xyz,fade  +6 normal.xyz,tile  +7 edge,soft,rectMin.xy  +8 rectMax.xy
/// </summary>
internal sealed class PuddleGpuData
{
    public const int MaxPuddles = 8;
    public const int GridCells = 40;          // = LiquidLab.N
    public const float CellSize = 0.06f;      // = LiquidLab.CellSize
    public const int AtlasColumns = 4;
    public const int AtlasRows = 2;
    public const int AtlasWidth = GridCells * AtlasColumns;
    public const int AtlasHeight = GridCells * AtlasRows;
    public const int GlobalTexels = 16;
    public const int PoolStride = 10;
    public const int ParameterTexels = 128;   // >= GlobalTexels + MaxPuddles * PoolStride

    public readonly float[] Parameters = new float[ParameterTexels * 4];
    public readonly float[] Atlas = new float[AtlasWidth * AtlasHeight];

    private PuddleFrameSettings _settings;
    private int _count;
    private Vector2 _patchMin, _patchMax;

    public int Count => _count;
    /// <summary>Screen rectangle (viewport pixels) that covers every puddle added this frame.</summary>
    public Vector2 PatchMin => _patchMin;
    public Vector2 PatchMax => _patchMax;

    public void Begin(in PuddleFrameSettings settings)
    {
        _settings = settings;
        _count = 0;
        _patchMin = new Vector2(float.MaxValue, float.MaxValue);
        _patchMax = new Vector2(float.MinValue, float.MinValue);
        Array.Clear(Parameters);
        Array.Clear(Atlas);
    }

    /// <summary>Adds a pool. Returns false when it is empty, off-screen, or the batch is full.</summary>
    public bool Add(in PuddleInstance pool)
    {
        if (_count >= MaxPuddles || pool.Thickness == null || pool.Thickness.Length != GridCells * GridCells) return false;
        if (pool.MaxU < pool.MinU || pool.MaxV < pool.MinV) return false;

        if (!TryScreenRect(pool, out Vector2 rectMin, out Vector2 rectMax)) return false;

        int tile = _count;
        int baseX = (tile % AtlasColumns) * GridCells, baseY = (tile / AtlasColumns) * GridCells;
        for (int v = 0; v < GridCells; v++)
            Array.Copy(pool.Thickness, v * GridCells, Atlas, (baseY + v) * AtlasWidth + baseX, GridCells);

        Matrix4x4 vp = _settings.ViewProjection;
        Vector4 c0 = Vector4.Transform(new Vector4(pool.Center, 1f), vp);
        Vector4 cx = Vector4.Transform(new Vector4(pool.AxisX, 0f), vp);
        Vector4 cz = Vector4.Transform(new Vector4(pool.AxisZ, 0f), vp);

        int b = GlobalTexels + _count * PoolStride;
        Put(b + 0, c0.X, c0.Y, c0.Z, c0.W);
        Put(b + 1, cx.X, cx.Y, cx.Z, cx.W);
        Put(b + 2, cz.X, cz.Y, cz.Z, cz.W);
        Put(b + 3, pool.Center.X, pool.Center.Y, pool.Center.Z, pool.Kind);
        Put(b + 4, pool.AxisX.X, pool.AxisX.Y, pool.AxisX.Z, pool.Wet);
        Put(b + 5, pool.AxisZ.X, pool.AxisZ.Y, pool.AxisZ.Z, pool.Fade);
        Put(b + 6, pool.Normal.X, pool.Normal.Y, pool.Normal.Z, tile);
        Put(b + 7, pool.EdgeThickness, pool.EdgeSoftness, rectMin.X, rectMin.Y);
        Put(b + 8, rectMax.X, rectMax.Y, 0f, 0f);

        _patchMin = Vector2.Min(_patchMin, rectMin);
        _patchMax = Vector2.Max(_patchMax, rectMax);
        _count++;
        return true;
    }

    /// <summary>Writes the global texels. Call after every <see cref="Add"/>; the renderer supplies the patch, layer-A and depth values.</summary>
    public void Finish(Vector2 patchMin, Vector2 patchMax, bool conservative,
        uint sceneDepthWidth, uint sceneDepthHeight,
        Vector2 layerAMin, Vector2 layerASize, uint layerATexWidth, uint layerATexHeight, bool hasLayerA)
    {
        PuddleFrameSettings s = _settings;
        Put(0, s.ViewportSize.X, s.ViewportSize.Y, _count, 0f);
        Put(1, patchMin.X, patchMin.Y, patchMax.X - patchMin.X, patchMax.Y - patchMin.Y);
        Put(2, s.Eye.X, s.Eye.Y, s.Eye.Z, 0f);
        Put(3, s.Light.X, s.Light.Y, s.Light.Z, s.Relief);
        Put(4, s.Ambient, s.Gloss, s.Shininess, s.Opacity);
        Put(5, 0f, 0f, 0f, conservative ? 1f : 0f);
        Put(6, sceneDepthWidth, sceneDepthHeight, s.DebugMode, 0f);
        Put(7, layerAMin.X, layerAMin.Y, layerASize.X, layerASize.Y);
        Put(8, layerATexWidth, layerATexHeight, hasLayerA ? 1f : 0f, CellSize);
        Put(9, GridCells, AtlasColumns, 0f, 0f);
    }

    private void Put(int texel, float x, float y, float z, float w)
    {
        int i = texel * 4;
        Parameters[i] = x; Parameters[i + 1] = y; Parameters[i + 2] = z; Parameters[i + 3] = w;
    }

    /// <summary>Conservative viewport-pixel bounds of the pool's occupied cells (plus a margin); the whole viewport if any corner is behind the camera.</summary>
    private bool TryScreenRect(in PuddleInstance pool, out Vector2 min, out Vector2 max)
    {
        const int margin = 3;
        float u0 = (Math.Max(0, pool.MinU - margin) - GridCells * 0.5f) * CellSize;
        float u1 = (Math.Min(GridCells, pool.MaxU + 1 + margin) - GridCells * 0.5f) * CellSize;
        float v0 = (Math.Max(0, pool.MinV - margin) - GridCells * 0.5f) * CellSize;
        float v1 = (Math.Min(GridCells, pool.MaxV + 1 + margin) - GridCells * 0.5f) * CellSize;
        Vector2 size = _settings.ViewportSize;
        min = new Vector2(float.MaxValue, float.MaxValue);
        max = new Vector2(float.MinValue, float.MinValue);
        bool behind = false;
        for (int i = 0; i < 4; i++)
        {
            float u = (i & 1) == 0 ? u0 : u1, v = (i & 2) == 0 ? v0 : v1;
            Vector3 world = pool.Center + pool.AxisX * u + pool.AxisZ * v;
            Vector4 clip = Vector4.Transform(new Vector4(world, 1f), _settings.ViewProjection);
            if (!float.IsFinite(clip.W) || clip.W <= 0.01f) { behind = true; break; }
            Vector2 px = new((clip.X / clip.W * 0.5f + 0.5f) * size.X, (0.5f - clip.Y / clip.W * 0.5f) * size.Y);
            if (!float.IsFinite(px.X) || !float.IsFinite(px.Y)) { behind = true; break; }
            min = Vector2.Min(min, px);
            max = Vector2.Max(max, px);
        }
        if (behind) { min = Vector2.Zero; max = size; }
        min = Vector2.Clamp(new Vector2(MathF.Floor(min.X) - 2f, MathF.Floor(min.Y) - 2f), Vector2.Zero, size);
        max = Vector2.Clamp(new Vector2(MathF.Ceiling(max.X) + 2f, MathF.Ceiling(max.Y) + 2f), Vector2.Zero, size);
        return max.X - min.X >= 1f && max.Y - min.Y >= 1f;
    }
}
