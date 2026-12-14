using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FPSBooster;

/// <summary>
/// The game's textures a tentacle frame reads. <see cref="DepthWidth"/>/<see cref="DepthHeight"/> are the rendered part
/// of the depth texture, which is smaller than its allocation under dynamic resolution or upscaling.
/// </summary>
internal readonly record struct TentacleGameTargets(nint DepthTexture, uint DepthWidth, uint DepthHeight, nint BackBuffer);

/// <summary>
/// Draws grounded tentacles on the GPU: an instanced tube and suckers expanded from 49 frames per strand, depth-tested
/// against the game's scene depth, lit from the game's environment and surroundings, with soft ground and contact shadows
/// cast onto whatever the depth buffer holds. Output is one texture covering only the pixels involved, shown through
/// ImGui. Nothing is written to the game's own targets.
/// </summary>
internal sealed unsafe class TentacleGpuRenderer : IDisposable
{
    public const int MaxStrands = 4;
    private const int Samples = TentacleStrandFrames.Count;
    private const int Ring = 12;
    private const int SuckersPerStrand = 20;
    private const int SuckerVertices = 41;
    private const int TargetStep = 128;
    private const int ShadowSampleStep = 4; // every 4th frame sample is enough to bound where shadows fall
    private const int ShadowGroups = 4;     // matches GROUPS in the shader

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants
    {
        public Matrix4x4 ViewProjection, DepthViewProjection, InverseDepthViewProjection;
        public Vector4 Screen, DepthSize, ToLight, KeyLight, Ambient, Look;
        public ShadowBounds Bounds;
        public uint Strands, Pad0, Pad1, Pad2;
    }

    [InlineArray(MaxStrands * ShadowGroups)]
    private struct ShadowBounds { private Vector4 _first; }

    // settings, edited through DrawSettings
    public bool GameLighting = true;
    public float SceneAdapt = 0.75f;
    public float ShadowStrength = 0.55f;
    public bool KeepHudOnTop = true;

    // strand frames in world space, filled by AddStrand
    private readonly Vector3[] _centers = new Vector3[MaxStrands * Samples];
    private readonly Vector3[] _tangents = new Vector3[MaxStrands * Samples];
    private readonly Vector3[] _sides = new Vector3[MaxStrands * Samples];
    private readonly float[] _radii = new float[MaxStrands * Samples];
    private readonly float[] _holding = new float[MaxStrands];
    private readonly float[] _phase = new float[MaxStrands];
    private readonly Vector4[] _strandConstants = new Vector4[MaxStrands * Samples * 3];
    private int _strands;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _deferred;
    private ID3D11VertexShader? _tubeVs, _suckerVs, _fullscreenVs;
    private ID3D11PixelShader? _objectPs, _probePs, _shadowPs, _compositePs;
    private ID3D11Buffer? _frameBuffer, _strandBuffer, _tubeIndices, _suckerIndices;
    private ID3D11RasterizerState? _rasterizer;
    private ID3D11DepthStencilState? _nearerWins, _noDepth;
    private ID3D11BlendState? _probeBlend;
    private ID3D11SamplerState? _linear;
    private ID3D11Texture2D? _probe, _objectColor, _objectDepth, _shadow, _composite, _backBufferCopy;
    private ID3D11RenderTargetView? _probeTarget, _objectTarget, _shadowTarget, _compositeTarget;
    private ID3D11DepthStencilView? _objectDepthView;
    private ID3D11ShaderResourceView? _probeView, _objectView, _shadowView, _compositeView, _backBufferView, _depthView;
    private nint _depthKey;
    private Format _backBufferFormat;
    private int _targetWidth, _targetHeight;
    private int _tubeIndexCount, _suckerIndexCount;
    private long _lastProbeTime;
    private bool _probeReady;

    // diagnostics, formatted only when read
    private int _lastWidth, _lastHeight, _lastStrands;
    private bool _lastShadows, _lastSurroundings, _lastHudMask;
    public double LastCpuMilliseconds { get; private set; }
    /// <summary>How often shaders and buffers were (re)built. More than once per session means something is wrong.</summary>
    public int DeviceBuilds { get; private set; }

    public string Status => _device == null
        ? "GPU renderer not started yet."
        : $"GPU mesh · {_lastStrands} strands · {_lastStrands * (Samples - 1) * Ring * 2:N0} tube triangles · drawn area {_lastWidth}×{_lastHeight} · "
            + $"CPU {LastCpuMilliseconds:F2} ms · shadows {OnOff(_lastShadows)} · surroundings light {OnOff(_lastSurroundings)} · HUD mask {OnOff(_lastHudMask)} · built {DeviceBuilds}×.";

    private static string OnOff(bool value) => value ? "on" : "off";

    public ImTextureID TextureId => _compositeView == null ? default : new ImTextureID(_compositeView.NativePointer);

    /// <summary>The same controls in every lab that uses this renderer.</summary>
    public void DrawSettings(string id)
    {
        ImGui.Checkbox("Light with the game's sun, moon and surroundings##" + id, ref GameLighting);
        if (GameLighting)
            ImGui.SliderFloat("Match surrounding brightness##" + id, ref SceneAdapt, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Shadow strength##" + id, ref ShadowStrength, 0f, 1f, "%.2f");
        ImGui.Checkbox("Keep the game's HUD on top##" + id, ref KeepHudOnTop);
        ImGui.TextDisabled("Reads the game's depth, camera, light and finished frame; writes only its own textures. Shadows are drawn by the plugin from the depth buffer, not by the game's shadow maps.");
    }

    public void Begin() => _strands = 0;

    /// <summary>Adds one centerline (at least four points, world space).</summary>
    public void AddStrand(ReadOnlySpan<Vector3> path, float baseRadius, bool holding, float phase)
    {
        if (_strands >= MaxStrands || path.Length < 4 || !(baseRadius > 0.001f))
            return;

        int start = _strands * Samples;
        TentacleStrandFrames.Build(path, baseRadius, holding,
            _centers.AsSpan(start, Samples), _tangents.AsSpan(start, Samples), _sides.AsSpan(start, Samples),
            _radii.AsSpan(start, Samples));
        _holding[_strands] = holding ? 1f : 0f;
        _phase[_strands] = phase;
        _strands++;
    }

    /// <summary>
    /// Renders the added strands. <paramref name="imageMin"/>/<paramref name="imageMax"/> are viewport-relative pixels to
    /// show the texture at, with UVs from zero to <paramref name="uvMax"/>. False when there is nothing on screen.
    /// </summary>
    public bool TryRender(in OverlayCamera camera, in TentacleSceneLight light, in TentacleGameTargets game,
        Vector2 viewport, float time, out Vector2 imageMin, out Vector2 imageMax, out Vector2 uvMax)
    {
        imageMin = imageMax = uvMax = default;
        if (_strands == 0 || game.DepthTexture == 0 || viewport.X < 64f || viewport.Y < 64f)
            return false;

        long started = Stopwatch.GetTimestamp();
        if (_depthKey != game.DepthTexture)
        {
            // Only when the game recreates its depth target: asking a resource for its device allocates a large wrapper.
            using var depthTexture = Borrow(game.DepthTexture);
            EnsureDevice(depthTexture);
            EnsureDepthView(depthTexture, game.DepthTexture);
        }

        // Everything below is relative to the camera.
        Vector3 origin = camera.Position;
        Matrix4x4 viewProjection = Matrix4x4.CreateTranslation(origin) * camera.ViewProjection;
        Matrix4x4 depthViewProjection = Matrix4x4.CreateTranslation(origin) * camera.DepthViewProjection;
        if (!Matrix4x4.Invert(depthViewProjection, out Matrix4x4 inverseDepth))
            return false;

        float shadowStrength = Math.Clamp(ShadowStrength, 0f, 1f);
        float screenWidth = MathF.Floor(viewport.X), screenHeight = MathF.Floor(viewport.Y);
        if (!TryBoundRectangle(origin, viewProjection, camera.ProjectionScaleY, light.ToLight, shadowStrength > 0f,
                screenWidth, screenHeight, out int left, out int top, out int width, out int height))
            return false;
        EnsureTargets(width, height, (int)screenWidth, (int)screenHeight);

        bool wantSurroundings = GameLighting && SceneAdapt > 0f;
        bool depthIsScaled = game.DepthWidth != (uint)screenWidth || game.DepthHeight != (uint)screenHeight;
        ID3D11Texture2D? backBuffer = null;
        try
        {
            if (game.BackBuffer != 0 && (wantSurroundings || KeepHudOnTop))
            {
                backBuffer = Borrow(game.BackBuffer);
                if (!EnsureBackBufferCopy(backBuffer))
                {
                    backBuffer.Dispose();
                    backBuffer = null;
                }
            }
            bool haveBackBuffer = backBuffer != null;
            // Upscaling rescales the alpha channel that carries the HUD mask, so it is only trusted at native resolution.
            bool hudMask = haveBackBuffer && KeepHudOnTop && !depthIsScaled;
            float adapt = haveBackBuffer && wantSurroundings ? Math.Clamp(SceneAdapt, 0f, 1f) : 0f;

            var frame = new FrameConstants
            {
                ViewProjection = viewProjection,
                DepthViewProjection = depthViewProjection,
                InverseDepthViewProjection = inverseDepth,
                Screen = new Vector4(screenWidth, screenHeight, left, top),
                DepthSize = new Vector4(game.DepthWidth, game.DepthHeight, (_targetWidth + 1) / 2, (_targetHeight + 1) / 2),
                ToLight = new Vector4(light.ToLight, shadowStrength * (GameLighting ? light.DayExposure : 1f)),
                KeyLight = new Vector4(light.KeyChroma, light.KeyShare),
                Ambient = new Vector4(light.AmbientChroma, light.DayExposure),
                Look = new Vector4(GameLighting ? 1f : 0f, adapt, hudMask ? 1f : 0f, time),
                Strands = (uint)_strands,
            };
            FillStrandConstants(origin, ref frame);

            ID3D11DeviceContext context = _deferred!;
            Upload(context, _frameBuffer!, new ReadOnlySpan<FrameConstants>(in frame));
            Upload(context, _strandBuffer!, (ReadOnlySpan<Vector4>)_strandConstants);
            if (haveBackBuffer)
                context.CopyResource(_backBufferCopy!, backBuffer!);
            Record(context, adapt > 0f, haveBackBuffer, shadowStrength > 0f, left, top, width, height, (int)screenWidth, (int)screenHeight);
            using ID3D11CommandList commands = context.FinishCommandList(false);
            _device!.ImmediateContext.ExecuteCommandList(commands, true);

            _lastSurroundings = adapt > 0f;
            _lastHudMask = hudMask;
        }
        finally
        {
            // Never keep a reference to the swap chain's buffer: it would make the game's next resize fail.
            backBuffer?.Dispose();
        }

        imageMin = new Vector2(left, top);
        imageMax = new Vector2(left + width, top + height);
        uvMax = new Vector2(width / (float)_targetWidth, height / (float)_targetHeight);
        _lastWidth = width;
        _lastHeight = height;
        _lastStrands = _strands;
        _lastShadows = shadowStrength > 0f;
        LastCpuMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return true;
    }

    private void Record(ID3D11DeviceContext context, bool probe, bool haveBackBuffer, bool shadows, int left, int top,
        int width, int height, int screenWidth, int screenHeight)
    {
        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.RSSetState(_rasterizer);
        context.VSSetConstantBuffer(0, _frameBuffer);
        context.VSSetConstantBuffer(1, _strandBuffer);
        context.PSSetConstantBuffer(0, _frameBuffer);
        context.PSSetConstantBuffer(1, _strandBuffer);
        context.PSSetSampler(0, _linear);

        if (probe)
        {
            // Exponential smoothing on the GPU: the blend factor is the weight of this frame's sample.
            long now = Stopwatch.GetTimestamp();
            float elapsed = (float)Stopwatch.GetElapsedTime(_lastProbeTime, now).TotalSeconds;
            _lastProbeTime = now;
            float weight = _probeReady ? 1f - MathF.Exp(-elapsed / 0.35f) : 1f;
            _probeReady = true;

            context.OMSetRenderTargets(_probeTarget!);
            context.OMSetBlendState(_probeBlend, new Vortice.Mathematics.Color4(weight, weight, weight, weight));
            context.OMSetDepthStencilState(_noDepth);
            context.RSSetViewport(0f, 0f, 1f, 1f);
            context.VSSetShader(_fullscreenVs);
            context.PSSetShader(_probePs);
            context.PSSetShaderResource(1, _backBufferView!);
            context.Draw(3, 0);
            context.OMSetBlendState(null);
        }

        // objects: multisampled, only the drawn rectangle (the viewport is shifted so no matrix changes)
        context.ClearRenderTargetView(_objectTarget!, new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));
        context.ClearDepthStencilView(_objectDepthView!, DepthStencilClearFlags.Depth, 0f, 0);
        context.OMSetRenderTargets(_objectTarget!, _objectDepthView);
        context.OMSetDepthStencilState(_nearerWins);
        context.RSSetViewport(-left, -top, screenWidth, screenHeight);
        context.PSSetShaderResource(0, _depthView!);
        context.PSSetShaderResource(2, _probeView!);
        context.PSSetShader(_objectPs);
        context.VSSetShader(_tubeVs);
        context.IASetIndexBuffer(_tubeIndices, Format.R16_UInt, 0);
        context.DrawIndexedInstanced((uint)_tubeIndexCount, (uint)_strands, 0, 0, 0);
        context.VSSetShader(_suckerVs);
        context.IASetIndexBuffer(_suckerIndices, Format.R16_UInt, 0);
        context.DrawIndexedInstanced((uint)_suckerIndexCount, (uint)(_strands * SuckersPerStrand), 0, 0, 0);

        context.OMSetDepthStencilState(_noDepth);
        context.VSSetShader(_fullscreenVs);
        if (shadows)
        {
            context.OMSetRenderTargets(_shadowTarget!);
            context.RSSetViewport(0f, 0f, (width + 1) / 2, (height + 1) / 2);
            context.ClearRenderTargetView(_shadowTarget!, new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));
            context.PSSetShader(_shadowPs);
            context.Draw(3, 0);
        }

        // composite: resolve + shadow + HUD mask, straight alpha for ImGui
        context.OMSetRenderTargets(_compositeTarget!);
        context.RSSetViewport(0f, 0f, width, height);
        context.PSSetShader(_compositePs);
        context.PSSetShaderResource(4, _shadowView!);
        if (haveBackBuffer)
            context.PSSetShaderResource(1, _backBufferView!);
        context.PSSetShaderResource(3, _objectView!);
        context.Draw(3, 0);
    }

    private void FillStrandConstants(Vector3 origin, ref FrameConstants frame)
    {
        for (int s = 0; s < _strands; s++)
        {
            for (int i = 0; i < Samples; i++)
            {
                int index = s * Samples + i;
                _strandConstants[index] = new Vector4(_centers[index] - origin, _radii[index]);
                _strandConstants[MaxStrands * Samples + index] = new Vector4(_sides[index], _holding[s]);
                _strandConstants[2 * MaxStrands * Samples + index] = new Vector4(_tangents[index], _phase[s]);
            }

            // A bounding sphere per run of twelve segments lets most shadow pixels skip most capsules.
            const int span = (Samples - 1) / ShadowGroups;
            for (int g = 0; g < ShadowGroups; g++)
            {
                int first = s * Samples + g * span;
                Vector3 middle = Vector3.Zero;
                for (int i = first; i <= first + span; i++)
                    middle += _centers[i] - origin;
                middle /= span + 1;

                float reach = 0f, thickest = 0f;
                for (int i = first; i <= first + span; i++)
                {
                    reach = MathF.Max(reach, Vector3.Distance(middle, _centers[i] - origin));
                    thickest = MathF.Max(thickest, _radii[i]);
                }
                // contact darkening reaches 2.5 radii past the surface; penumbrae spread further with distance
                frame.Bounds[s * ShadowGroups + g] = new Vector4(middle, reach + thickest * 3.5f + 0.25f);
            }
        }
    }

    /// <summary>The screen rectangle holding the strands and, if wanted, their shadows on the ground at their roots.</summary>
    private bool TryBoundRectangle(Vector3 origin, in Matrix4x4 viewProjection, float scaleY, Vector3 toLight, bool shadows,
        float screenWidth, float screenHeight, out int left, out int top, out int width, out int height)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        bool behind = false;
        for (int s = 0; s < _strands; s++)
        {
            float ground = _centers[s * Samples].Y - origin.Y - 0.055f;
            for (int i = 0; i < Samples; i++)
            {
                Vector3 center = _centers[s * Samples + i] - origin;
                float radius = _radii[s * Samples + i];
                behind |= !Include(center, radius * 4f, viewProjection, scaleY, screenWidth, screenHeight, ref min, ref max);
                if (shadows && i % ShadowSampleStep == 0 && toLight.Y > 0.05f)
                {
                    Vector3 fallen = center - toLight * (MathF.Max(0f, center.Y - ground) / toLight.Y);
                    behind |= !Include(fallen, radius * 5f, viewProjection, scaleY, screenWidth, screenHeight, ref min, ref max);
                }
            }
        }

        if (behind)
        {
            // part of a strand is beside or behind the camera: the projected hull is meaningless, take the screen
            min = Vector2.Zero;
            max = new Vector2(screenWidth, screenHeight);
        }

        left = (int)Math.Clamp(min.X - 2f, 0f, screenWidth);
        top = (int)Math.Clamp(min.Y - 2f, 0f, screenHeight);
        width = (int)Math.Clamp(MathF.Ceiling(max.X) + 2f, 0f, screenWidth) - left;
        height = (int)Math.Clamp(MathF.Ceiling(max.Y) + 2f, 0f, screenHeight) - top;
        return width > 0 && height > 0;
    }

    private static bool Include(Vector3 point, float worldPad, in Matrix4x4 viewProjection, float scaleY,
        float screenWidth, float screenHeight, ref Vector2 min, ref Vector2 max)
    {
        Vector4 clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
        if (!(clip.W > 0.15f))
            return false;
        var screen = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * screenWidth, (0.5f - clip.Y / clip.W * 0.5f) * screenHeight);
        var pad = new Vector2(worldPad * scaleY * screenHeight * 0.5f / clip.W + 4f);
        min = Vector2.Min(min, screen - pad);
        max = Vector2.Max(max, screen + pad);
        return true;
    }

    // ---- resources ----------------------------------------------------------------------------------------------

    // A wrapper that owns its own reference, so disposing it leaves the game's reference count as it found it.
    private static ID3D11Texture2D Borrow(nint pointer)
    {
        Marshal.AddRef(pointer);
        return new ID3D11Texture2D(pointer);
    }

    private void EnsureDevice(ID3D11Texture2D anyGameTexture)
    {
        // The wrapper this property returns belongs to the texture wrapper and is disposed with it,
        // so take our own reference to the device rather than keeping that object.
        nint pointer = anyGameTexture.Device.NativePointer;
        if (_device != null && _device.NativePointer == pointer)
            return;

        Dispose();
        Marshal.AddRef(pointer);
        ID3D11Device device = _device = new ID3D11Device(pointer);
        DeviceBuilds++;
        _deferred = device.CreateDeferredContext();
        _tubeVs = device.CreateVertexShader(Compile("VSTube", "vs_5_0"));
        _suckerVs = device.CreateVertexShader(Compile("VSSucker", "vs_5_0"));
        _fullscreenVs = device.CreateVertexShader(Compile("VSFullscreen", "vs_5_0"));
        _objectPs = device.CreatePixelShader(Compile("PSObject", "ps_5_0"));
        _probePs = device.CreatePixelShader(Compile("PSProbe", "ps_5_0"));
        _shadowPs = device.CreatePixelShader(Compile("PSShadow", "ps_5_0"));
        _compositePs = device.CreatePixelShader(Compile("PSComposite", "ps_5_0"));

        _frameBuffer = device.CreateBuffer(new BufferDescription((uint)sizeof(FrameConstants), BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic, CpuAccessFlags.Write));
        _strandBuffer = device.CreateBuffer(new BufferDescription((uint)(_strandConstants.Length * sizeof(Vector4)),
            BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        ushort[] tube = BuildTubeIndices();
        ushort[] sucker = BuildSuckerIndices();
        _tubeIndexCount = tube.Length;
        _suckerIndexCount = sucker.Length;
        _tubeIndices = device.CreateBuffer(tube, BindFlags.IndexBuffer, ResourceUsage.Immutable);
        _suckerIndices = device.CreateBuffer(sucker, BindFlags.IndexBuffer, ResourceUsage.Immutable);

        _rasterizer = device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
        {
            DepthClipEnable = true,
            MultisampleEnable = true,
        });
        _nearerWins = device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.GreaterEqual));
        _noDepth = device.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always));
        var blend = new BlendDescription();
        blend.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.BlendFactor,
            DestinationBlend = Blend.InverseBlendFactor,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.Zero,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All,
        };
        _probeBlend = device.CreateBlendState(blend);
        _linear = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp,
            TextureAddressMode.Clamp, TextureAddressMode.Clamp, 0f, 1, ComparisonFunction.Never, 0f, float.MaxValue));

        _probe = device.CreateTexture2D(Format.R16G16B16A16_Float, 1, 1, 1, 1, null, BindFlags.RenderTarget | BindFlags.ShaderResource);
        _probeTarget = device.CreateRenderTargetView(_probe);
        _probeView = device.CreateShaderResourceView(_probe);
        device.ImmediateContext.ClearRenderTargetView(_probeTarget, new Vortice.Mathematics.Color4(0.45f, 0.45f, 0.45f, 1f));
        _probeReady = false;
    }

    private static byte[] Compile(string entry, string target) => ShaderCompiler.Compile(TentacleGpuShaders.Source, entry, target);

    private static ushort[] BuildTubeIndices()
    {
        var indices = new ushort[((Samples - 1) * Ring * 2 + Ring * 2) * 3];
        int n = 0;
        for (int i = 0; i < Samples - 1; i++)
        {
            for (int ring = 0; ring < Ring; ring++)
            {
                int next = (ring + 1) % Ring;
                int a = i * Ring + ring, b = i * Ring + next, c = a + Ring, d = b + Ring;
                Put(indices, ref n, a, b, c);
                Put(indices, ref n, b, d, c);
            }
        }
        int rootCentre = Samples * Ring, tipCentre = rootCentre + 1, lastRing = (Samples - 1) * Ring;
        for (int ring = 0; ring < Ring; ring++)
        {
            int next = (ring + 1) % Ring;
            Put(indices, ref n, rootCentre, next, ring);
            Put(indices, ref n, tipCentre, lastRing + ring, lastRing + next);
        }
        return indices;
    }

    private static ushort[] BuildSuckerIndices()
    {
        const int around = 8, across = 4, disk = around * across, centre = SuckerVertices - 1;
        var indices = new ushort[(around * across * 2 + around) * 3];
        int n = 0;
        for (int minor = 0; minor < across; minor++)
        {
            for (int major = 0; major < around; major++)
            {
                int a = minor * around + major, b = minor * around + (major + 1) % around;
                int c = (minor + 1) % across * around + major, d = (minor + 1) % across * around + (major + 1) % around;
                Put(indices, ref n, a, b, c);
                Put(indices, ref n, b, d, c);
            }
        }
        for (int i = 0; i < around; i++)
            Put(indices, ref n, centre, disk + i, disk + (i + 1) % around);
        return indices;
    }

    private static void Put(ushort[] indices, ref int n, int a, int b, int c)
    {
        indices[n++] = (ushort)a;
        indices[n++] = (ushort)b;
        indices[n++] = (ushort)c;
    }

    private void EnsureDepthView(ID3D11Texture2D depthTexture, nint key)
    {
        Texture2DDescription description = depthTexture.Description;
        Format format = description.Format switch
        {
            Format.R24G8_Typeless => Format.R24_UNorm_X8_Typeless,
            Format.R32_Typeless => Format.R32_Float,
            Format.R32G8X24_Typeless => Format.R32_Float_X8X24_Typeless,
            Format.R16_Typeless => Format.R16_UNorm,
            _ => throw new NotSupportedException($"Scene depth format {description.Format} cannot be read."),
        };
        if (description.SampleDescription.Count != 1)
            throw new NotSupportedException("Scene depth is multisampled.");

        _depthView?.Dispose();
        _depthView = _device!.CreateShaderResourceView(depthTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, format, 0, 1));
        _depthKey = key;   // the view keeps the texture alive, so the pointer cannot be reused while cached
    }

    private bool EnsureBackBufferCopy(ID3D11Texture2D backBuffer)
    {
        Texture2DDescription description = backBuffer.Description;
        if (description.SampleDescription.Count != 1)
            return false;
        if (_backBufferCopy != null && _backBufferCopy.Description.Width == description.Width
            && _backBufferCopy.Description.Height == description.Height && _backBufferFormat == description.Format)
            return true;

        // Typeless copy + plain UNorm view: sampled values stay in the display encoding ImGui output uses.
        (Format texture, Format view) = description.Format switch
        {
            Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless
                => (Format.R8G8B8A8_Typeless, Format.R8G8B8A8_UNorm),
            Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless
                => (Format.B8G8R8A8_Typeless, Format.B8G8R8A8_UNorm),
            Format.R10G10B10A2_UNorm => (Format.R10G10B10A2_UNorm, Format.R10G10B10A2_UNorm),
            _ => (Format.Unknown, Format.Unknown),
        };
        if (texture == Format.Unknown)
            return false;

        _backBufferView?.Dispose();
        _backBufferCopy?.Dispose();
        _backBufferCopy = _device!.CreateTexture2D(texture, description.Width, description.Height, 1, 1, null, BindFlags.ShaderResource);
        _backBufferView = _device.CreateShaderResourceView(_backBufferCopy,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, view, 0, 1));
        _backBufferFormat = description.Format;
        return true;
    }

    // Targets sized in steps of 128 px and shrunk only when far too large, so a moving creature does not reallocate.
    private void EnsureTargets(int width, int height, int screenWidth, int screenHeight)
    {
        int wantWidth = Math.Min(screenWidth, (width + TargetStep - 1) / TargetStep * TargetStep);
        int wantHeight = Math.Min(screenHeight, (height + TargetStep - 1) / TargetStep * TargetStep);
        if (_composite != null && width <= _targetWidth && height <= _targetHeight
            && (long)_targetWidth * _targetHeight <= (long)wantWidth * wantHeight * 3)
            return;

        DisposeTargets();
        _targetWidth = wantWidth;
        _targetHeight = wantHeight;
        _objectColor = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)wantWidth, Height = (uint)wantHeight, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(4, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        _objectDepth = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)wantWidth, Height = (uint)wantHeight, MipLevels = 1, ArraySize = 1, Format = Format.D32_Float,
            SampleDescription = new SampleDescription(4, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.DepthStencil,
        });
        _shadow = _device.CreateTexture2D(Format.R8_UNorm, (uint)(wantWidth + 1) / 2, (uint)(wantHeight + 1) / 2, 1, 1, null,
            BindFlags.RenderTarget | BindFlags.ShaderResource);
        _shadowTarget = _device.CreateRenderTargetView(_shadow);
        _shadowView = _device.CreateShaderResourceView(_shadow);
        _composite = _device.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)wantWidth, (uint)wantHeight, 1, 1, null,
            BindFlags.RenderTarget | BindFlags.ShaderResource);
        _objectTarget = _device.CreateRenderTargetView(_objectColor);
        _objectView = _device.CreateShaderResourceView(_objectColor);
        _objectDepthView = _device.CreateDepthStencilView(_objectDepth);
        _compositeTarget = _device.CreateRenderTargetView(_composite);
        _compositeView = _device.CreateShaderResourceView(_composite);
    }

    private static void Upload<T>(ID3D11DeviceContext context, ID3D11Buffer buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        MappedSubresource mapped = context.Map(buffer, MapMode.WriteDiscard);
        data.CopyTo(new Span<T>((void*)mapped.DataPointer, data.Length));
        context.Unmap(buffer);
    }

    private void DisposeTargets()
    {
        _objectTarget?.Dispose(); _objectTarget = null;
        _objectView?.Dispose(); _objectView = null;
        _objectDepthView?.Dispose(); _objectDepthView = null;
        _compositeTarget?.Dispose(); _compositeTarget = null;
        _compositeView?.Dispose(); _compositeView = null;
        _objectColor?.Dispose(); _objectColor = null;
        _objectDepth?.Dispose(); _objectDepth = null;
        _composite?.Dispose(); _composite = null;
        _shadowTarget?.Dispose(); _shadowTarget = null;
        _shadowView?.Dispose(); _shadowView = null;
        _shadow?.Dispose(); _shadow = null;
        _targetWidth = _targetHeight = 0;
    }

    public void Dispose()
    {
        DisposeTargets();
        _depthView?.Dispose(); _depthView = null; _depthKey = 0;
        _backBufferView?.Dispose(); _backBufferView = null;
        _backBufferCopy?.Dispose(); _backBufferCopy = null;
        _probeView?.Dispose(); _probeView = null;
        _probeTarget?.Dispose(); _probeTarget = null;
        _probe?.Dispose(); _probe = null;
        _linear?.Dispose(); _linear = null;
        _probeBlend?.Dispose(); _probeBlend = null;
        _noDepth?.Dispose(); _noDepth = null;
        _nearerWins?.Dispose(); _nearerWins = null;
        _rasterizer?.Dispose(); _rasterizer = null;
        _suckerIndices?.Dispose(); _suckerIndices = null;
        _tubeIndices?.Dispose(); _tubeIndices = null;
        _strandBuffer?.Dispose(); _strandBuffer = null;
        _frameBuffer?.Dispose(); _frameBuffer = null;
        _compositePs?.Dispose(); _compositePs = null;
        _shadowPs?.Dispose(); _shadowPs = null;
        _probePs?.Dispose(); _probePs = null;
        _objectPs?.Dispose(); _objectPs = null;
        _fullscreenVs?.Dispose(); _fullscreenVs = null;
        _suckerVs?.Dispose(); _suckerVs = null;
        _tubeVs?.Dispose(); _tubeVs = null;
        _deferred?.Dispose(); _deferred = null;
        _device?.Dispose(); _device = null;
    }
}
