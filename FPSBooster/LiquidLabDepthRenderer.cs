using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FPSBooster;

/// <summary>
/// Collects LiquidLab's projected triangles, rasterizes color and reversed-Z device depth into
/// plugin-owned textures, then composites them against the read-only FFXIV scene-depth SRV.
/// Uses only the plugin-owned D3D device/context exposed by FluidSimulationProbe.
/// </summary>
internal sealed unsafe class LiquidLabDepthRenderer : IDisposable
{
    private const int MaximumTargetDimension = 1536;
    private const float DepthTieEpsilon = 0.0000005f;
    private const uint TargetQuantum = 32;   // layer-A texture sizes round up to this so a 1px change in bounds does not reallocate
    private const uint OutputQuantum = 64;

    private const string ShaderSource = """
        struct VertexOutput
        {
            float4 Position : SV_Position;
        };

        VertexOutput VSMain(uint vertexId : SV_VertexID)
        {
            float2 p = float2((vertexId << 1) & 2, vertexId & 2);
            VertexOutput output;
            output.Position = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return output;
        }

        Texture2D<float4> LiquidColor : register(t0);
        Texture2D<float> LiquidDepth : register(t1);
        Texture2D<float> SceneDepth : register(t2);
        Texture2D<float4> Parameters : register(t3);

        float4 PSMain(VertexOutput input) : SV_Target
        {
            uint outputWidth;
            uint outputHeight;
            LiquidColor.GetDimensions(outputWidth, outputHeight);
            int2 pixel = clamp(int2(input.Position.xy), int2(0, 0), int2(outputWidth, outputHeight) - 1);
            float4 color = LiquidColor.Load(int3(pixel, 0));
            if (color.a < 0.001)
                return float4(0.0, 0.0, 0.0, 0.0);

            float4 screenRect = Parameters.Load(int3(0, 0, 0));
            float4 dimensions = Parameters.Load(int3(1, 0, 0));
            float liquidDepth = LiquidDepth.Load(int3(pixel, 0));
            float2 localUv = input.Position.xy / float2(outputWidth, outputHeight);
            float2 screenPixel = screenRect.xy + localUv * screenRect.zw;
            float2 depthUv = screenPixel / max(dimensions.xy, float2(1.0, 1.0));
            float4 options = Parameters.Load(int3(2, 0, 0)); // x reserved; y selects conservative 2x2 depth sampling
            int2 depthSize = int2(dimensions.zw);
            int2 depthPixel = clamp(int2(depthUv * dimensions.zw), int2(0, 0), depthSize - 1);
            float sceneDepth = SceneDepth.Load(int3(depthPixel, 0));
            if (options.y > 0.5)
            {
                int2 depthMaximum = depthSize - 1;
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(1, 0), depthMaximum), 0)));
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(0, 1), depthMaximum), 0)));
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(1, 1), depthMaximum), 0)));
            }

            // FFXIV's captured scene depth is reversed-Z: larger means closer to camera.
            // Both depths were projected with the same DSV-bound Control.ViewProjection matrix.
            bool occluded = sceneDepth > 0.000001 && sceneDepth > liquidDepth;
            return occluded ? float4(0.0, 0.0, 0.0, 0.0) : color;
        }
        """;

    private struct Vertex
    {
        public Vector2 Screen;
        public float Depth;
        public uint Color;
    }

    private readonly FluidSimulationProbe _fluid;
    private readonly List<Vertex> _vertices = new(12000);
    private float[] _workingDepth = Array.Empty<float>();
    private byte[] _workingColor = Array.Empty<byte>();
    private readonly float[] _parameters = new float[12];

    // GPU puddle pass: its own pixel shader, so a failure there can never take down the drop/splash compositor.
    private readonly PuddleGpuData _puddles = new();
    private bool _puddlesActive;
    private bool _puddleShaderFailed;
    private string _puddleStatus = "GPU puddle pass has not been prepared yet.";
    private ID3D11PixelShader? _puddlePixelShader;
    private ID3D11Texture2D? _puddleParameterTexture;
    private ID3D11ShaderResourceView? _puddleParameterSrv;
    private ID3D11Texture2D? _atlasTexture;
    private ID3D11ShaderResourceView? _atlasSrv;
    private ID3D11Texture2D? _stubColorTexture;
    private ID3D11ShaderResourceView? _stubColorSrv;
    private ID3D11Texture2D? _stubDepthTexture;
    private ID3D11ShaderResourceView? _stubDepthSrv;
    private uint _outputAllocatedWidth;
    private uint _outputAllocatedHeight;
    private uint _outputWidth;
    private uint _outputHeight;

    private ID3D11DeviceContext? _deferredContext;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11Texture2D? _colorTexture;
    private ID3D11ShaderResourceView? _colorSrv;
    private ID3D11Texture2D? _depthTexture;
    private ID3D11ShaderResourceView? _depthSrv;
    private ID3D11Texture2D? _outputTexture;
    private ID3D11ShaderResourceView? _outputSrv;
    private ID3D11RenderTargetView? _outputRtv;
    private ID3D11Texture2D? _parameterTexture;
    private ID3D11ShaderResourceView? _parameterSrv;

    private nint _devicePointer;
    private uint _targetWidth;
    private uint _targetHeight;
    private uint _allocatedWidth;
    private uint _allocatedHeight;
    private Vector2 _viewportSize;
    private Vector2 _rectMin;
    private Vector2 _rectMax;
    private int _coveredPixels;
    private string _status = "Depth compositor is waiting for scene-depth capture and shared GPU resources.";
    private bool _disposed;

    public LiquidLabDepthRenderer(FluidSimulationProbe fluid) => _fluid = fluid;

    public ImTextureID TextureId
    {
        get
        {
            nint pointer = _outputSrv?.NativePointer ?? 0;
            return Unsafe.As<nint, ImTextureID>(ref pointer);
        }
    }

    public string Status => _status;
    public int TriangleCount => _vertices.Count / 3;
    public int CoveredPixels => _coveredPixels;
    public PuddleGpuData Puddles => _puddles;
    public bool PuddleShaderFailed => _puddleShaderFailed;
    public string PuddleStatus => _puddleStatus;
    /// <summary>UV extent of the drawn patch inside the (possibly larger) output texture; use as uvMax for AddImage.</summary>
    public Vector2 ImageUvMax { get; private set; } = Vector2.One;

    public void BeginFrame(Vector2 viewportSize)
    {
        _vertices.Clear();
        _viewportSize = viewportSize;
        _coveredPixels = 0;
        _puddlesActive = false;
    }

    /// <summary>
    /// Compiles the puddle shader and creates its small GPU inputs. Returns false (and remembers why) when the plugin-owned
    /// device is missing or the shader fails to build, so the caller can fall back to the CPU mesh path for the same frame.
    /// </summary>
    public bool TryPreparePuddles()
    {
        if (_disposed || _puddleShaderFailed) return false;
        ID3D11Device? device = _fluid.Device;
        if (device == null) { _puddleStatus = "GPU puddles are waiting for shared GPU resources."; return false; }
        try
        {
            EnsurePipeline(device);
            EnsurePuddleResources(device);
            return _puddlePixelShader != null;
        }
        catch (Exception ex)
        {
            _puddleShaderFailed = true;
            _puddleStatus = "GPU puddle pass unavailable (CPU mesh fallback in use): " + ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>Clears a remembered puddle-shader failure so the next frame tries again (e.g. after the device was recreated).</summary>
    public void RetryPuddles()
    {
        _puddleShaderFailed = false;
        _puddlePixelShader?.Dispose(); _puddlePixelShader = null;
        _puddleStatus = "GPU puddle pass will be retried.";
    }

    public void BeginPuddles(in PuddleFrameSettings settings)
    {
        _puddles.Begin(settings);
        _puddlesActive = true;
    }

    public void AddTriangle(Vector2 a, float za, uint ca, Vector2 b, float zb, uint cb, Vector2 c, float zc, uint cc)
    {
        if (_disposed || !Valid(a, za) || !Valid(b, zb) || !Valid(c, zc))
            return;
        _vertices.Add(new Vertex { Screen = a, Depth = za, Color = ca });
        _vertices.Add(new Vertex { Screen = b, Depth = zb, Color = cb });
        _vertices.Add(new Vertex { Screen = c, Depth = zc, Color = cc });
    }

    public bool TryRender(ID3D11ShaderResourceView sceneDepthSrv, uint depthWidth, uint depthHeight,
        bool conservativeSample, out Vector2 imageMin, out Vector2 imageMax)
    {
        imageMin = default;
        imageMax = default;
        bool wantPuddles = _puddlesActive && _puddles.Count > 0 && !_puddleShaderFailed;
        if (_disposed || sceneDepthSrv == null || depthWidth == 0 || depthHeight == 0
            || _viewportSize.X <= 1f || _viewportSize.Y <= 1f || (_vertices.Count == 0 && !wantPuddles))
        {
            _status = "No projected liquid triangles or compatible scene-depth input are available.";
            return false;
        }

        ID3D11Device? device = _fluid.Device;
        ID3D11DeviceContext? immediate = _fluid.ImmediateContext;
        if (device == null || immediate == null)
        {
            _status = "Initialize shared GPU resources to provide the plugin-owned D3D11 device.";
            return false;
        }

        try
        {
            // Device changes invalidate every GPU resource. Resolve that first, then allocate
            // this frame's size-dependent targets so EnsurePipeline cannot dispose them afterward.
            EnsurePipeline(device);

            bool puddles = false;
            if (wantPuddles)
            {
                try
                {
                    EnsurePuddleResources(device);
                    puddles = _puddlePixelShader != null && _puddleParameterSrv != null && _atlasSrv != null
                        && _stubColorSrv != null && _stubDepthSrv != null;
                }
                catch (Exception ex)
                {
                    // never let a puddle-shader problem take the drop/splash compositor down with it
                    _puddleShaderFailed = true;
                    _puddleStatus = "GPU puddle pass unavailable (CPU mesh fallback in use): " + ex.GetBaseException().Message;
                }
            }

            bool layerA = _vertices.Count > 0 && BuildRasterMaps(device);
            if (puddles)
                return RenderWithPuddles(device, immediate, sceneDepthSrv, depthWidth, depthHeight, conservativeSample, layerA, out imageMin, out imageMax);
            if (!layerA)
                return false;
            return RenderDropsOnly(device, immediate, sceneDepthSrv, depthWidth, depthHeight, conservativeSample, out imageMin, out imageMax);
        }
        catch (Exception ex)
        {
            _status = "Depth-aware liquid composite failed: " + ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>The original compositor pass: CPU-rasterised triangles only.</summary>
    private bool RenderDropsOnly(ID3D11Device device, ID3D11DeviceContext immediate, ID3D11ShaderResourceView sceneDepthSrv,
        uint depthWidth, uint depthHeight, bool conservativeSample, out Vector2 imageMin, out Vector2 imageMax)
    {
        imageMin = default;
        imageMax = default;
        EnsureOutput(device, _targetWidth, _targetHeight);

        if (_colorTexture == null || _depthTexture == null || _parameterTexture == null
            || _colorSrv == null || _depthSrv == null || _parameterSrv == null
            || _outputTexture == null || _outputSrv == null || _outputRtv == null
            || _deferredContext == null)
        {
            _status = "Depth compositor GPU resources were not fully initialized.";
            return false;
        }

        int expectedPixels = checked((int)(_targetWidth * _targetHeight));
        if (_workingDepth.Length != expectedPixels || _workingColor.Length != checked(expectedPixels * 4))
        {
            _status = "Depth compositor upload buffers do not match the allocated texture dimensions.";
            return false;
        }

        imageMin = _rectMin;
        imageMax = _rectMax;

        UploadLayerA(immediate);

        _parameters[0] = _rectMin.X;
        _parameters[1] = _rectMin.Y;
        _parameters[2] = _rectMax.X - _rectMin.X;
        _parameters[3] = _rectMax.Y - _rectMin.Y;
        _parameters[4] = _viewportSize.X;
        _parameters[5] = _viewportSize.Y;
        _parameters[6] = depthWidth;
        _parameters[7] = depthHeight;
        _parameters[9] = conservativeSample ? 1f : 0f;
        fixed (float* parameterPointer = _parameters)
            immediate.UpdateSubresource(_parameterTexture!, 0u, null, (IntPtr)parameterPointer, 48u, 48u);

        _deferredContext!.OMSetRenderTargets(_outputRtv!);
        _deferredContext.RSSetViewport(0f, 0f, _targetWidth, _targetHeight);
        _deferredContext.IASetInputLayout(null);
        _deferredContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _deferredContext.VSSetShader(_vertexShader!);
        _deferredContext.PSSetShader(_pixelShader!);
        _deferredContext.PSSetShaderResources(0, new[] { _colorSrv!, _depthSrv!, sceneDepthSrv, _parameterSrv! });
        _deferredContext.Draw(3, 0);
        _deferredContext.PSUnsetShaderResources(0, 4);
        _deferredContext.UnsetRenderTargets();

        using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);
        immediate.ExecuteCommandList(commandList, true);
        _status = $"Active · {TriangleCount:N0} projected triangles · {_coveredPixels:N0} covered pixels · patch {_targetWidth}×{_targetHeight} · scene depth {depthWidth}×{depthHeight} · raw reversed-Z occlusion.";
        return true;
    }

    /// <summary>Puddles evaluated per pixel on the GPU, composited with the CPU-rasterised drop/splash layer when there is one.</summary>
    private bool RenderWithPuddles(ID3D11Device device, ID3D11DeviceContext immediate, ID3D11ShaderResourceView sceneDepthSrv,
        uint depthWidth, uint depthHeight, bool conservativeSample, bool layerA, out Vector2 imageMin, out Vector2 imageMax)
    {
        imageMin = default;
        imageMax = default;

        Vector2 patchMin = _puddles.PatchMin, patchMax = _puddles.PatchMax;
        if (layerA)
        {
            patchMin = Vector2.Min(patchMin, Vector2.Max(_rectMin, Vector2.Zero));
            patchMax = Vector2.Max(patchMax, Vector2.Min(_rectMax, _viewportSize));
        }
        patchMin = new Vector2(MathF.Floor(patchMin.X), MathF.Floor(patchMin.Y));
        patchMax = new Vector2(MathF.Ceiling(patchMax.X), MathF.Ceiling(patchMax.Y));
        uint patchWidth = (uint)Math.Clamp((int)(patchMax.X - patchMin.X), 1, 8192);
        uint patchHeight = (uint)Math.Clamp((int)(patchMax.Y - patchMin.Y), 1, 8192);
        EnsureOutput(device, patchWidth, patchHeight);

        if (_outputTexture == null || _outputSrv == null || _outputRtv == null || _deferredContext == null
            || _puddleParameterTexture == null || _atlasTexture == null || _puddleParameterSrv == null || _atlasSrv == null
            || _stubColorSrv == null || _stubDepthSrv == null || _vertexShader == null || _puddlePixelShader == null)
        {
            _status = "GPU puddle resources were not fully initialized.";
            return false;
        }
        if (layerA && (_colorTexture == null || _depthTexture == null || _colorSrv == null || _depthSrv == null))
        {
            _status = "Depth compositor GPU resources were not fully initialized.";
            return false;
        }

        _puddles.Finish(patchMin, patchMax, conservativeSample, depthWidth, depthHeight,
            _rectMin, _rectMax - _rectMin, _targetWidth, _targetHeight, layerA);

        if (layerA)
            UploadLayerA(immediate);
        fixed (float* parameterPointer = _puddles.Parameters)
            immediate.UpdateSubresource(_puddleParameterTexture!, 0u, null, (IntPtr)parameterPointer,
                PuddleGpuData.ParameterTexels * 16u, PuddleGpuData.ParameterTexels * 16u);
        fixed (float* atlasPointer = _puddles.Atlas)
            immediate.UpdateSubresource(_atlasTexture!, 0u, null, (IntPtr)atlasPointer,
                PuddleGpuData.AtlasWidth * 4u, PuddleGpuData.AtlasWidth * PuddleGpuData.AtlasHeight * 4u);

        _deferredContext!.OMSetRenderTargets(_outputRtv!);
        _deferredContext.RSSetViewport(0f, 0f, patchWidth, patchHeight);
        _deferredContext.IASetInputLayout(null);
        _deferredContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _deferredContext.VSSetShader(_vertexShader!);
        _deferredContext.PSSetShader(_puddlePixelShader!);
        _deferredContext.PSSetShaderResources(0, new[]
        {
            layerA ? _colorSrv! : _stubColorSrv!, layerA ? _depthSrv! : _stubDepthSrv!, sceneDepthSrv, _puddleParameterSrv!, _atlasSrv!,
        });
        _deferredContext.Draw(3, 0);
        _deferredContext.PSUnsetShaderResources(0, 5);
        _deferredContext.UnsetRenderTargets();

        using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);
        immediate.ExecuteCommandList(commandList, true);

        imageMin = patchMin;
        imageMax = patchMax;
        _status = $"Active · GPU puddles {_puddles.Count} · {TriangleCount:N0} drop triangles · patch {patchWidth}×{patchHeight} · scene depth {depthWidth}×{depthHeight} · "
            + "raw reversed-Z occlusion.";
        return true;
    }

    private void UploadLayerA(ID3D11DeviceContext immediate)
    {
        fixed (byte* colorPointer = _workingColor)
            immediate.UpdateSubresource(_colorTexture!, 0u, null, (IntPtr)colorPointer, checked(_targetWidth * 4u), checked(_targetWidth * _targetHeight * 4u));
        fixed (float* depthPointer = _workingDepth)
            immediate.UpdateSubresource(_depthTexture!, 0u, null, (IntPtr)depthPointer, checked(_targetWidth * 4u), checked(_targetWidth * _targetHeight * 4u));
    }

    private bool BuildRasterMaps(ID3D11Device device)
    {
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        foreach (Vertex vertex in _vertices)
        {
            minX = Math.Min(minX, vertex.Screen.X);
            minY = Math.Min(minY, vertex.Screen.Y);
            maxX = Math.Max(maxX, vertex.Screen.X);
            maxY = Math.Max(maxY, vertex.Screen.Y);
        }

        minX = Math.Clamp(MathF.Floor(minX), 0f, _viewportSize.X);
        minY = Math.Clamp(MathF.Floor(minY), 0f, _viewportSize.Y);
        maxX = Math.Clamp(MathF.Ceiling(maxX), 0f, _viewportSize.X);
        maxY = Math.Clamp(MathF.Ceiling(maxY), 0f, _viewportSize.Y);
        float rectWidth = maxX - minX;
        float rectHeight = maxY - minY;
        if (rectWidth < 1f || rectHeight < 1f)
        {
            _status = "Projected liquid bounds are outside the viewport or smaller than one pixel.";
            return false;
        }

        float scale = Math.Min(1f, MaximumTargetDimension / Math.Max(rectWidth, rectHeight));
        uint requestedWidth = (uint)Math.Clamp((int)MathF.Ceiling(rectWidth * scale), 1, MaximumTargetDimension);
        uint requestedHeight = (uint)Math.Clamp((int)MathF.Ceiling(rectHeight * scale), 1, MaximumTargetDimension);
        // Round the texture up and grow the rectangle to match, so texels stay 1:1 with screen pixels but a one-pixel
        // change in bounds (every frame the camera moves) no longer reallocates textures and managed arrays.
        requestedWidth = Math.Min(RoundUp(requestedWidth, TargetQuantum), (uint)MaximumTargetDimension);
        requestedHeight = Math.Min(RoundUp(requestedHeight, TargetQuantum), (uint)MaximumTargetDimension);
        rectWidth = requestedWidth / scale;
        rectHeight = requestedHeight / scale;
        maxX = minX + rectWidth;
        maxY = minY + rectHeight;
        _rectMin = new Vector2(minX, minY);
        _rectMax = new Vector2(maxX, maxY);
        EnsureTargets(device, requestedWidth, requestedHeight);

        int pixelCount = checked((int)(_targetWidth * _targetHeight));
        if (_workingDepth.Length != pixelCount)
        {
            _workingDepth = new float[pixelCount];
            _workingColor = new byte[pixelCount * 4];
        }
        else
            Array.Clear(_workingColor, 0, _workingColor.Length);
        Array.Fill(_workingDepth, -1f);

        float sx = _targetWidth / rectWidth;
        float sy = _targetHeight / rectHeight;
        for (int i = 0; i < _vertices.Count; i += 3)
            RasterTriangle(_vertices[i], _vertices[i + 1], _vertices[i + 2], minX, minY, sx, sy);

        _coveredPixels = 0;
        for (int i = 3; i < _workingColor.Length; i += 4)
            if (_workingColor[i] != 0) _coveredPixels++;
        if (_coveredPixels == 0)
        {
            _status = "Projected liquid triangles did not cover any pixels in the viewport patch.";
            return false;
        }
        return true;
    }

    private void RasterTriangle(Vertex a, Vertex b, Vertex c, float rectX, float rectY, float scaleX, float scaleY)
    {
        float ax = (a.Screen.X - rectX) * scaleX, ay = (a.Screen.Y - rectY) * scaleY;
        float bx = (b.Screen.X - rectX) * scaleX, by = (b.Screen.Y - rectY) * scaleY;
        float cx = (c.Screen.X - rectX) * scaleX, cy = (c.Screen.Y - rectY) * scaleY;
        float denominator = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
        if (MathF.Abs(denominator) < 1e-5f) return;

        int minPixelX = Math.Clamp((int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx))), 0, (int)_targetWidth - 1);
        int maxPixelX = Math.Clamp((int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))), 0, (int)_targetWidth - 1);
        int minPixelY = Math.Clamp((int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy))), 0, (int)_targetHeight - 1);
        int maxPixelY = Math.Clamp((int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))), 0, (int)_targetHeight - 1);
        Unpack(a.Color, out float ar, out float ag, out float ab, out float aa);
        Unpack(b.Color, out float br, out float bg, out float bb, out float ba);
        Unpack(c.Color, out float cr, out float cg, out float cb, out float ca);

        for (int py = minPixelY; py <= maxPixelY; py++)
        {
            float sampleY = py + 0.5f;
            for (int px = minPixelX; px <= maxPixelX; px++)
            {
                float sampleX = px + 0.5f;
                float wa = ((by - cy) * (sampleX - cx) + (cx - bx) * (sampleY - cy)) / denominator;
                float wb = ((cy - ay) * (sampleX - cx) + (ax - cx) * (sampleY - cy)) / denominator;
                float wc = 1f - wa - wb;
                if (wa < -0.0001f || wb < -0.0001f || wc < -0.0001f) continue;

                float z = a.Depth * wa + b.Depth * wb + c.Depth * wc;
                int pixel = py * (int)_targetWidth + px;
                float previousDepth = _workingDepth[pixel];
                if (z < previousDepth - DepthTieEpsilon) continue;

                float r = Math.Clamp(ar * wa + br * wb + cr * wc, 0f, 1f);
                float g = Math.Clamp(ag * wa + bg * wb + cg * wc, 0f, 1f);
                float blue = Math.Clamp(ab * wa + bb * wb + cb * wc, 0f, 1f);
                float alpha = Math.Clamp(aa * wa + ba * wb + ca * wc, 0f, 1f);
                if (alpha <= 0.001f) continue;

                int offset = pixel * 4;
                byte nextR = ToByte(r), nextG = ToByte(g), nextB = ToByte(blue), nextA = ToByte(alpha);
                if (z > previousDepth + DepthTieEpsilon)
                {
                    _workingDepth[pixel] = z;
                    _workingColor[offset] = nextR;
                    _workingColor[offset + 1] = nextG;
                    _workingColor[offset + 2] = nextB;
                    _workingColor[offset + 3] = nextA;
                }
                else
                {
                    // Shared mesh edges can be visited by both adjacent triangles. Suppress
                    // the identical second fragment so the triangle diagonal does not darken.
                    if (Math.Abs(_workingColor[offset] - nextR) <= 1
                        && Math.Abs(_workingColor[offset + 1] - nextG) <= 1
                        && Math.Abs(_workingColor[offset + 2] - nextB) <= 1
                        && Math.Abs(_workingColor[offset + 3] - nextA) <= 1)
                        continue;
                    BlendSameDepth(offset, r, g, blue, alpha);
                }
            }
        }
    }

    private void BlendSameDepth(int offset, float r, float g, float b, float a)
    {
        float da = _workingColor[offset + 3] / 255f;
        float outA = a + da * (1f - a);
        if (outA <= 0.001f) return;
        float dr = _workingColor[offset] / 255f;
        float dg = _workingColor[offset + 1] / 255f;
        float db = _workingColor[offset + 2] / 255f;
        float inv = da * (1f - a);
        _workingColor[offset] = ToByte((r * a + dr * inv) / outA);
        _workingColor[offset + 1] = ToByte((g * a + dg * inv) / outA);
        _workingColor[offset + 2] = ToByte((b * a + db * inv) / outA);
        _workingColor[offset + 3] = ToByte(outA);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);

    private static void Unpack(uint color, out float r, out float g, out float b, out float a)
    {
        r = (color & 0xFF) / 255f;
        g = ((color >> 8) & 0xFF) / 255f;
        b = ((color >> 16) & 0xFF) / 255f;
        a = ((color >> 24) & 0xFF) / 255f;
    }

    private static bool Valid(Vector2 point, float depth) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(depth) && depth >= 0f && depth <= 1f;

    private void EnsurePipeline(ID3D11Device device)
    {
        if (_devicePointer != device.NativePointer)
        {
            ReleaseGpuResources();
            _devicePointer = device.NativePointer;
            _puddleShaderFailed = false;   // a new device deserves a fresh attempt at the puddle shader
        }
        _deferredContext ??= device.CreateDeferredContext();
        _vertexShader ??= device.CreateVertexShader(CompileShader("VSMain", "vs_5_0"));
        _pixelShader ??= device.CreatePixelShader(CompileShader("PSMain", "ps_5_0"));
        if (_parameterTexture == null || _parameterSrv == null)
            CreateParameterTexture(device);
    }

    private void CreateParameterTexture(ID3D11Device device)
    {
        _parameterSrv?.Dispose(); _parameterSrv = null;
        _parameterTexture?.Dispose(); _parameterTexture = null;
        _parameterTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, 3, 1, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _parameterSrv = device.CreateShaderResourceView(_parameterTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
    }

    private static uint RoundUp(uint value, uint quantum) => (value + quantum - 1u) / quantum * quantum;

    /// <summary>Layer-A (CPU-rasterised drops/splashes) textures, sized exactly to the quantised patch.</summary>
    private void EnsureTargets(ID3D11Device device, uint width, uint height)
    {
        if (_colorTexture != null && _colorSrv != null && _depthTexture != null && _depthSrv != null
            && _allocatedWidth == width && _allocatedHeight == height)
        {
            _targetWidth = width;
            _targetHeight = height;
            return;
        }
        ReleaseLayerATargets();

        _colorTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm, width, height, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _colorSrv = device.CreateShaderResourceView(_colorTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        _depthTexture = device.CreateTexture2D(Format.R32_Float, width, height, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _depthSrv = device.CreateShaderResourceView(_depthTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));

        _allocatedWidth = width;
        _allocatedHeight = height;
        _targetWidth = width;
        _targetHeight = height;
        _workingColor = new byte[checked((int)(width * height * 4))];
        _workingDepth = new float[checked((int)(width * height))];
    }

    /// <summary>
    /// The render target the compositor draws into. It is allocated in coarse steps and kept across small size changes
    /// (the drawn patch is a sub-rectangle, exposed through <see cref="ImageUvMax"/>), instead of being recreated whenever
    /// the projected bounds move by a pixel.
    /// </summary>
    private void EnsureOutput(ID3D11Device device, uint width, uint height)
    {
        uint wantWidth = RoundUp(width, OutputQuantum), wantHeight = RoundUp(height, OutputQuantum);
        bool reusable = _outputTexture != null && _outputSrv != null && _outputRtv != null
            && _outputAllocatedWidth >= width && _outputAllocatedHeight >= height
            && _outputAllocatedWidth <= wantWidth * 2u && _outputAllocatedHeight <= wantHeight * 2u;
        if (!reusable)
        {
            ReleaseOutput();
            _outputTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm, wantWidth, wantHeight, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _outputSrv = device.CreateShaderResourceView(_outputTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
            _outputRtv = device.CreateRenderTargetView(_outputTexture,
                new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
            _outputAllocatedWidth = wantWidth;
            _outputAllocatedHeight = wantHeight;
        }
        _outputWidth = width;
        _outputHeight = height;
        ImageUvMax = new Vector2(width / (float)_outputAllocatedWidth, height / (float)_outputAllocatedHeight);
    }

    private void EnsurePuddleResources(ID3D11Device device)
    {
        _puddlePixelShader ??= device.CreatePixelShader(CompileShader(PuddleShader.Source, PuddleShader.PixelEntry, "ps_5_0"));
        if (_puddleParameterTexture == null || _puddleParameterSrv == null)
        {
            _puddleParameterSrv?.Dispose(); _puddleParameterSrv = null;
            _puddleParameterTexture?.Dispose(); _puddleParameterTexture = null;
            _puddleParameterTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, PuddleGpuData.ParameterTexels, 1, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _puddleParameterSrv = device.CreateShaderResourceView(_puddleParameterTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
        if (_atlasTexture == null || _atlasSrv == null)
        {
            _atlasSrv?.Dispose(); _atlasSrv = null;
            _atlasTexture?.Dispose(); _atlasTexture = null;
            _atlasTexture = device.CreateTexture2D(Format.R32_Float, PuddleGpuData.AtlasWidth, PuddleGpuData.AtlasHeight, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _atlasSrv = device.CreateShaderResourceView(_atlasTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
        }
        // 1x1 stand-ins bound to the layer-A slots on frames that have no drops or splashes (the shader never reads them then)
        if (_stubColorTexture == null || _stubColorSrv == null)
        {
            _stubColorSrv?.Dispose(); _stubColorSrv = null;
            _stubColorTexture?.Dispose(); _stubColorTexture = null;
            _stubColorTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm, 1, 1, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _stubColorSrv = device.CreateShaderResourceView(_stubColorTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        }
        if (_stubDepthTexture == null || _stubDepthSrv == null)
        {
            _stubDepthSrv?.Dispose(); _stubDepthSrv = null;
            _stubDepthTexture?.Dispose(); _stubDepthTexture = null;
            _stubDepthTexture = device.CreateTexture2D(Format.R32_Float, 1, 1, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _stubDepthSrv = device.CreateShaderResourceView(_stubDepthTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
        }
    }

    private void ReleaseOutput()
    {
        _outputRtv?.Dispose(); _outputRtv = null;
        _outputSrv?.Dispose(); _outputSrv = null;
        _outputTexture?.Dispose(); _outputTexture = null;
        _outputAllocatedWidth = 0;
        _outputAllocatedHeight = 0;
        _outputWidth = 0;
        _outputHeight = 0;
        ImageUvMax = Vector2.One;
    }

    private void ReleaseLayerATargets()
    {
        _depthSrv?.Dispose(); _depthSrv = null;
        _depthTexture?.Dispose(); _depthTexture = null;
        _colorSrv?.Dispose(); _colorSrv = null;
        _colorTexture?.Dispose(); _colorTexture = null;
        _targetWidth = 0;
        _targetHeight = 0;
        _allocatedWidth = 0;
        _allocatedHeight = 0;
        _workingColor = Array.Empty<byte>();
        _workingDepth = Array.Empty<float>();
    }

    private void ReleaseTargets()
    {
        ReleaseOutput();
        ReleaseLayerATargets();
    }


    private void ReleaseGpuResources()
    {
        ReleaseTargets();
        _puddlePixelShader?.Dispose(); _puddlePixelShader = null;
        _puddleParameterSrv?.Dispose(); _puddleParameterSrv = null;
        _puddleParameterTexture?.Dispose(); _puddleParameterTexture = null;
        _atlasSrv?.Dispose(); _atlasSrv = null;
        _atlasTexture?.Dispose(); _atlasTexture = null;
        _stubColorSrv?.Dispose(); _stubColorSrv = null;
        _stubColorTexture?.Dispose(); _stubColorTexture = null;
        _stubDepthSrv?.Dispose(); _stubDepthSrv = null;
        _stubDepthTexture?.Dispose(); _stubDepthTexture = null;
        _parameterSrv?.Dispose(); _parameterSrv = null;
        _parameterTexture?.Dispose(); _parameterTexture = null;
        _pixelShader?.Dispose(); _pixelShader = null;
        _vertexShader?.Dispose(); _vertexShader = null;
        _deferredContext?.Dispose(); _deferredContext = null;
        _devicePointer = 0;
    }

    private static byte[] CompileShader(string entryPoint, string target) => ShaderCompiler.Compile(ShaderSource, entryPoint, target);

    private static byte[] CompileShader(string shaderSource, string entryPoint, string target) => ShaderCompiler.Compile(shaderSource, entryPoint, target);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseGpuResources();
        _vertices.Clear();
    }
}
