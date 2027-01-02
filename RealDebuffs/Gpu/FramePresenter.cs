using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs.Gpu;

/// The one place that knows how a frame reaches the screen. It owns the two renderers' frame protocol and is the only code
/// that touches an ImGui draw list: materials pack batches, SceneRenderer orders them, this puts the finished pictures down.
/// Order of a frame: Begin (before effects emit), then Present (after they have).
internal sealed class FramePresenter : IFrameSurface
{
    private readonly GpuRenderer _gpu;
    private readonly FxRenderer _fx;
    private readonly SceneRenderer _renderer = new();
    private ImDrawListPtr _front, _back;
    private Vector2 _size;
    private bool _fxReady;

    /// 0..1: how far the pictures stay behind the game's own interface.
    public float KeepClear { set => _fx.KeepClear = value; }

    public FramePresenter(GpuRenderer gpu, FxRenderer fx)
    {
        _gpu = gpu;
        _fx = fx;
    }

    /// Clears the frame and offers the Fx layer to the effects about to emit (they check scene.Gpu.Fx).
    public void Begin(EffectScene scene, Vector2 screenSize)
    {
        _size = screenSize;
        scene.Clear();
        scene.ScreenSize = screenSize;
        _fxReady = _fx.Prepare((int)screenSize.X, (int)screenSize.Y);
        _fx.Batch.Clear();
        _fx.Batch.Screen = screenSize;
        scene.Gpu.Fx = _fxReady ? _fx.Batch : null;
    }

    /// Packs the scene, places the pictures and renders them. Without a renderer the materials that need it pack nothing.
    public void Present(EffectScene scene, float time, float intensity)
    {
        scene.Flashes.Intensity = intensity;   // for the next frame's flashes: effects have already emitted this one
        _front = ImGui.GetForegroundDrawList();
        _back = ImGui.GetBackgroundDrawList();

        var gpu = scene.Gpu;
        bool ready = _gpu.Prepare((int)_size.X, (int)_size.Y);
        bool volume = ready && _gpu.FogVolAvailable;
        gpu.BeginFrame(this, new GpuFrameCaps(ready,
            Fog: ready && _gpu.FogAvailable,
            EyeMesh: ready && _gpu.EyeMeshReady,
            FogVolume: volume,
            Camera: volume ? _gpu.CaptureFogCamera(_size.X / Math.Max(1f, _size.Y)) : default));

        _renderer.Render(scene, _size, time, intensity);

        bool drew = ready && gpu.HasContent;
        if (drew) _gpu.Render(gpu, StudioLighting.Current, time);
        if (_fxReady)
        {
            Span<nint> beneath = stackalloc nint[2];
            beneath[0] = drew && gpu.HasUnder ? _gpu.UnderView : 0;
            beneath[1] = drew && gpu.HasMain ? _gpu.MainView : 0;
            Span<nint> fog = stackalloc nint[GpuBatch.MaxFogSlabs];
            int slabs = drew && volume ? gpu.FogSlabCount : 0;
            for (int i = 0; i < slabs; i++) fog[i] = _gpu.FogSlabView(i);
            _fx.Render(time, StudioLighting.Key, drew ? beneath : default, fog[..slabs]);
        }
    }

    // ---- IFrameSurface: called during Render, so the draw lists are this frame's ----

    private void Full(ImDrawListPtr list, ImTextureID texture) =>
        list.AddImage(texture, Vector2.Zero, _size, Vector2.Zero, Vector2.One, 0xFFFFFFFF);

    public void Main() => Full(_front, _gpu.Texture);
    public void Under() => Full(_front, _gpu.TextureUnder);

    // The under picture holds everything that stands in for the game's own pixels (lost sight, water, frost, glass), so it goes on the
    // background list: other Dalamud windows stay on top of it and are never painted over with the captured frame.
    public void Fx(bool over) => Full(over ? _front : _back, _fx.Texture(over));

    public bool EnsureFogAtlas() => _gpu.EnsureFogAtlas();

    /// A volumetric fog slab's image over the whole screen, at the point in the draw order where its first billow would have drawn.
    public void FogSlab(int slot) => Full(_front, _gpu.FogSlabTexture(slot));

    /// One fog-atlas tile at the billow's own place in the draw order, with its split-alpha tint.
    public void FogTile(int slot, Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, uint col)
    {
        int colIdx = slot & (GpuBatch.FogAtlasCols - 1);
        int row = slot / GpuBatch.FogAtlasCols;
        const float invAtlas = 1f / GpuBatch.FogAtlasPx;
        const float pad = GpuBatch.FogTilePad;
        float x = colIdx * GpuBatch.FogTilePx;
        float y = row * GpuBatch.FogTilePx;
        var uv1 = new Vector2((x + pad) * invAtlas, (y + pad) * invAtlas);
        var uv2 = new Vector2((x + GpuBatch.FogTilePx - pad) * invAtlas, (y + pad) * invAtlas);
        var uv3 = new Vector2((x + GpuBatch.FogTilePx - pad) * invAtlas, (y + GpuBatch.FogTilePx - pad) * invAtlas);
        var uv4 = new Vector2((x + pad) * invAtlas, (y + GpuBatch.FogTilePx - pad) * invAtlas);
        _front.AddImageQuad(_gpu.FogTexture, p1, p2, p3, p4, uv1, uv2, uv3, uv4, col);
    }

    // ---- status ----

    public void StartSweep() => _gpu.StartSweep();

    public string Status(GpuBatch batch)
    {
        string fx = _fx.Error != null ? $"; photoreal GPU layer stopped; GPU-only visuals skipped: {_fx.Error}"
            : !_fxReady ? "; photoreal GPU layer waiting for the graphics device"
            : $"; photoreal GPU layer on, scene capture {_fx.CaptureStatus}, depth: {_fx.DepthStatus}, GPU {_fx.GpuMs:0.00} ms";
        if (_gpu.Error != null) return $"{fx}; stopped, GPU effects are not drawn: {_gpu.Error}";
        return $"{fx}; on, {batch.TubeCount} tubes {batch.CupCount} cups"
            + (batch.FogCount > 0 ? $", {batch.FogCount} fog tiles" : "")
            + $", GPU {_gpu.GpuMs:0.00} ms/frame (budget {GpuRenderer.BudgetMs:0.0}), render scale {_gpu.Scale:0.00}"
            + (_gpu.FogError is { } fe ? $"; fog GPU path unavailable ({fe})" : "")
            + $"; fog volume {(_gpu.FogVolAvailable ? "on" : "off")} ({_gpu.FogVolStatus}), eye meshes {(_gpu.EyeMeshReady ? "on" : "off")}{(_gpu.EyeMeshError is { } ee ? " (" + ee + ")" : "")}"
            + (_gpu.SweepProgress is { } sp ? $"; {sp}" : "") + (_gpu.SweepReport is { } sr ? $"; {sr}" : "");
    }
}
