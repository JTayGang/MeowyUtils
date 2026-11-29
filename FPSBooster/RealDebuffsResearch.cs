using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using SceneCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Camera;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;
using RenderManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Manager;
using RenderTargetManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.RenderTargetManager;
using GameTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;
using EnvManager = FFXIVClientStructs.FFXIV.Client.Graphics.Environment.EnvManager;
using PostEffectManager = FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect.PostEffectManager;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using NativeMatrix4x4 = FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4;

namespace FPSBooster;

/// <summary>
/// Read-only research tab for the RealDebuffs plan (Part III, experiments E1-E16).
/// Nothing here writes to game memory. Native reads are range-checked; hooks are opt-in and log-only.
/// </summary>
public sealed unsafe class RealDebuffsResearch : IDisposable
{
    private const string Draw2DSignature = "48 83 EC ?? ?? ?? ?? FF 50 ?? 48 8B C8 48 83 C4 ?? E9 ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? 40 53 48 83 EC ?? ?? ?? ?? 48 8B D9";
    private const string ProcessHotDotSignature = "48 8B C4 48 89 58 ?? 48 89 68 ?? 48 89 70 ?? 57 41 54 41 56 48 83 EC ?? 4C 89 78";
    private const int SceneCameraOffset = 0x10;
    private const float MatrixEqualEpsilon = 1e-5f;
    private const float MotionEpsilon = 1e-4f;

    private static readonly Vector4 Good = new(.45f, .85f, .45f, 1f);
    private static readonly Vector4 Warn = new(.95f, .75f, .30f, 1f);
    private static readonly Vector4 Bad = new(.95f, .40f, .40f, 1f);
    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");

    private delegate void Draw2DDelegate(nint uiModule);
    private delegate void ProcessHotDotDelegate(nint statusManager, nint target, uint statusId, int tickMode, uint value, uint sourceEntityId, int damageType);

    private readonly IObjectTable _objects;
    private readonly IFramework _framework;
    private readonly ITextureProvider _textures;
    private readonly IGameInteropProvider _interop;
    private readonly ISigScanner _sigScanner;
    private readonly IPluginLog _log;
    private readonly SceneDepthCaptureProbe _depth;
    private readonly StringBuilder _report = new(8192);
    private string _lastReport = string.Empty;
    private string _copyStatus = string.Empty;

    // frame timing (UI frame interval; Draw() runs once per UI frame while the tab is visible)
    private long _lastTimestamp;
    private double _frameMs;
    private readonly double[] _frameRing = new double[240];
    private int _frameRingCount;
    private int _frameRingIndex;
    private long _uiFrames;
    private int _frameworkThread;

    // E2 matrix comparison
    private bool _hasPrevLive;
    private Matrix4x4 _prevLiveControlVp;
    private long _e2Frames, _e2EqLive, _e2EqPrev, _e2Other, _e2MovingFrames, _e2MovingEqLive, _e2MovingEqPrev, _e2MovingOther;
    private long _e2MainEqLive, _e2MainSamples, _e2SceneXRenderEqLive, _e2SceneXRenderSamples;
    private float _e2WorstOtherDiff;

    // E1 depth identity
    private long _e1Samples, _e1Equal, _e1NoSelection;
    private string _e1Last = "no sample yet";

    // E7 texture browser
    private int _texSelected;
    private float _texWidth = 480f;
    private bool _texShowAll;

    // E13 status tracking
    private sealed class StatusTrack
    {
        public uint Id;
        public float Last;
        public ushort Param;
        public long Frames, Smooth, Held, Refresh, Step, Permanent;
        public float MinSeen = float.MaxValue, MaxSeen;
    }
    private readonly Dictionary<uint, StatusTrack> _statusTracks = new();

    // E10 collider log
    private readonly List<string> _colliderLog = new();

    // E16 blur-behind
    private bool _blurEnabled;
    private float _blurStrength = 1.5f, _blurRounding = 16f, _blurNoise = 0.17f;
    private float _blurX = 0.55f, _blurY = 0.10f, _blurW = 0.40f, _blurH = 0.60f;
    private float _blurTintAlpha, _blurLumAlpha;
    private string _blurError = string.Empty;
    private readonly AbTest _blurAb = new("AddBlurBehind", 30);

    // E6/E14 capture
    private bool _capWanted;
    private bool _capAuto = true, _capBeforeImGui = true, _capKeepAlpha = true;
    private Task<IDalamudTextureWrap>? _capTask;
    private IDalamudTextureWrap? _cap;
    private string _capStatus = "Not created.";
    private float _capPreviewWidth = 480f;
    private readonly AbTest _capAb = new("Viewport capture", 90);

    // E11 / E15 hooks
    private Hook<Draw2DDelegate>? _draw2DHook;
    private Hook<ProcessHotDotDelegate>? _hotDotHook;
    private bool _draw2DEnabled;
    private bool _hotDotEnabled;
    private string _draw2DStatus = "Off (opt-in).";
    private string _hotDotStatus = "Off (opt-in).";
    private long _draw2DCalls;
    private int _draw2DManagedThread, _draw2DNativeThread;
    private long _draw2DFramesAtInstall;
    private long _hotDotCalls;
    private nint _localPlayerAddress;
    private readonly object _hotDotLock = new();
    private readonly List<string> _hotDotLog = new();

    /// <summary>One DoT/HoT tick that landed on the local player, captured by the opt-in ProcessHotDot hook.</summary>
    public struct LocalTick
    {
        public long Sequence;
        public uint StatusId;
        public uint Value;
        public int TickMode;
        public int DamageType;
    }

    private long _localTickSequence;
    private LocalTick _lastLocalTick;
    private readonly object _tickLock = new();

    public long LocalTickSequence => Interlocked.Read(ref _localTickSequence);
    public bool HotDotHookEnabled => _hotDotEnabled;

    public bool TryGetLastLocalTick(out LocalTick tick)
    {
        lock (_tickLock) { tick = _lastLocalTick; return tick.Sequence > 0; }
    }

    public void SetHotDotHook(bool enabled)
    {
        if (enabled) InstallHotDot(); else RemoveHotDot();
    }

    /// <summary>Lets other tabs tell the hook which object is the local player (the hook thread must not query the object table).</summary>
    public void NotifyLocalPlayerAddress(nint address) => Volatile.Write(ref _localPlayerAddress, address);

    /// <summary>The embedded shadow camera's view z-axis; its sign is unverified (E4), so callers should treat it as +/- the light direction.</summary>
    public bool TryGetShadowCameraAxis(out Vector3 axis)
    {
        axis = default;
        EnvManager* env = EnvManager.Instance();
        if (env == null || !Readable((nint)env, 0xA00)) return false;
        RenderCamera* shadow = (RenderCamera*)&env->ShadowCamera;
        Matrix4x4 view = shadow->ViewMatrix;
        axis = new Vector3(view.M13, view.M23, view.M33);
        return float.IsFinite(axis.X) && float.IsFinite(axis.Y) && float.IsFinite(axis.Z) && axis.LengthSquared() > 0.01f;
    }

    public RealDebuffsResearch(IObjectTable objects, IFramework framework, ITextureProvider textures,
        IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log, SceneDepthCaptureProbe depth)
    {
        _objects = objects;
        _framework = framework;
        _textures = textures;
        _interop = interop;
        _sigScanner = sigScanner;
        _log = log;
        _depth = depth;
        _framework.Update += OnFrameworkUpdate;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsBadReadPtr(nint pointer, nuint bytes);

    private void OnFrameworkUpdate(IFramework _) => Volatile.Write(ref _frameworkThread, Environment.CurrentManagedThreadId);

    // ------------------------------------------------------------------ UI entry point

    public void Draw()
    {
        UpdateFrameTiming();
        _report.Clear();
        _report.Append("RealDebuffs research report, FPSBooster 0.3.0.75, ").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

        ImGui.TextWrapped("Read-only experiments for the RealDebuffs plan (Part III, section III.5). Each section ends with a one-line verdict where possible. "
            + "Press 'Copy report' after exercising a section and paste the text back. Hooks and capture are opt-in and log-only.");
        if (ImGui.Button("Copy report"))
        {
            try { ImGui.SetClipboardText(new ImU8String(_lastReport).Span); _copyStatus = "Copied " + _lastReport.Length.ToString(CultureInfo.InvariantCulture) + " characters."; }
            catch (Exception ex) { _copyStatus = "Copy failed: " + ex.Message; }
        }
        ImGui.SameLine();
        ImGui.TextDisabled(_copyStatus);
        ImGui.Text($"UI frame interval: {_frameMs:F2} ms avg over {_frameRingCount} frames ({(_frameMs > 0 ? 1000.0 / _frameMs : 0):F0} fps). Turn vsync off and keep the scene still for cleaner cost tests.");
        ImGui.Separator();

        Safe("Environment and post effects (E3, E4, E5)", DrawEnvironment);
        Safe("Camera, depth identity, threads (E1, E2)", DrawCameraAndDepth);
        Safe("Game texture browser (E7)", DrawTextureBrowser);
        Safe("Status timers (E13)", DrawStatuses);
        Safe("Player collider (E10)", DrawCollider);
        Safe("Blur behind (E16)", DrawBlur);
        Safe("Viewport capture and HUD alpha (E6, E14)", DrawCapture);
        Safe("Hook logs (E11 Draw2D, E15 ProcessHotDot)", DrawHooks);

        _lastReport = _report.ToString();
    }

    private delegate void SectionBody();

    private void Safe(string title, SectionBody body)
    {
        if (!ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen))
            return;
        try { body(); }
        catch (Exception ex)
        {
            ImGui.TextColored(Bad, "Section failed: " + ex.Message);
            _report.Append("[").Append(title).Append("] FAILED: ").AppendLine(ex.Message);
        }
    }

    private void UpdateFrameTiming()
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastTimestamp != 0)
        {
            double ms = (now - _lastTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (ms < 1000.0)
            {
                _frameRing[_frameRingIndex] = ms;
                _frameRingIndex = (_frameRingIndex + 1) % _frameRing.Length;
                if (_frameRingCount < _frameRing.Length) _frameRingCount++;
                double sum = 0;
                for (int i = 0; i < _frameRingCount; i++) sum += _frameRing[i];
                _frameMs = sum / _frameRingCount;
                _blurAb.Tick(ms);
                _capAb.Tick(ms);
            }
        }
        _lastTimestamp = now;
        _uiFrames++;
    }

    // ------------------------------------------------------------------ small native helpers

    private static bool Readable(nint pointer, int bytes) =>
        pointer > 0x10000 && (pointer & 7) == 0 && !IsBadReadPtr(pointer, (nuint)bytes);

    private static nint ReadPtr(void* basePointer, int offset)
    {
        nint address = (nint)basePointer + offset;
        return Readable(address, 8) ? *(nint*)address : 0;
    }

    private static GameTexture* SafeTexture(nint pointer)
    {
        if (!Readable(pointer, 0x90)) return null;
        GameTexture* texture = (GameTexture*)pointer;
        if (texture->ActualWidth == 0 || texture->ActualWidth > 16384 || texture->ActualHeight == 0 || texture->ActualHeight > 16384)
            return null;
        return texture;
    }

    private static float MaxAbsDiff(in Matrix4x4 a, in Matrix4x4 b)
    {
        float m = MathF.Abs(a.M11 - b.M11);
        m = MathF.Max(m, MathF.Abs(a.M12 - b.M12)); m = MathF.Max(m, MathF.Abs(a.M13 - b.M13)); m = MathF.Max(m, MathF.Abs(a.M14 - b.M14));
        m = MathF.Max(m, MathF.Abs(a.M21 - b.M21)); m = MathF.Max(m, MathF.Abs(a.M22 - b.M22)); m = MathF.Max(m, MathF.Abs(a.M23 - b.M23)); m = MathF.Max(m, MathF.Abs(a.M24 - b.M24));
        m = MathF.Max(m, MathF.Abs(a.M31 - b.M31)); m = MathF.Max(m, MathF.Abs(a.M32 - b.M32)); m = MathF.Max(m, MathF.Abs(a.M33 - b.M33)); m = MathF.Max(m, MathF.Abs(a.M34 - b.M34));
        m = MathF.Max(m, MathF.Abs(a.M41 - b.M41)); m = MathF.Max(m, MathF.Abs(a.M42 - b.M42)); m = MathF.Max(m, MathF.Abs(a.M43 - b.M43)); m = MathF.Max(m, MathF.Abs(a.M44 - b.M44));
        return m;
    }

    private static nint ComIdentity(nint pointer)
    {
        if (pointer == 0) return 0;
        Guid iid = IidIUnknown;
        int hr = Marshal.QueryInterface(pointer, in iid, out nint unknown);
        return hr >= 0 ? unknown : 0;
    }

    private static nint ViewResourceIdentity(nint view)
    {
        if (view == 0 || !Readable(view, 8)) return 0;
        nint* vtable = *(nint**)view;
        if (vtable == null || !Readable((nint)vtable, 8 * 8)) return 0;
        var getResource = (delegate* unmanaged[Stdcall]<void*, void**, void>)vtable[7];
        void* resource = null;
        getResource((void*)view, &resource);
        if (resource == null) return 0;
        nint identity = ComIdentity((nint)resource);
        Marshal.Release((nint)resource);
        return identity;
    }

    private static string F(float v) => v.ToString("F4", CultureInfo.InvariantCulture);

    private static string Vec(Vector3 v) => $"({v.X:F3}, {v.Y:F3}, {v.Z:F3})";

    private static ImTextureID ToTextureId(nint pointer) => Unsafe.As<nint, ImTextureID>(ref pointer);

    // ------------------------------------------------------------------ E3 / E4 / E5

    private void DrawEnvironment()
    {
        RenderTargetManager* rtm = RenderTargetManager.Instance();
        if (rtm != null && Readable((nint)rtm, 0x740))
        {
            float raw = rtm->FrametimeAverage;
            string unit = "unclear";
            if (_frameMs > 0 && raw > 0)
            {
                if (MathF.Abs(raw - (float)_frameMs) / (float)_frameMs < 0.15f) unit = "milliseconds";
                else if (MathF.Abs(raw * 1000f - (float)_frameMs) / (float)_frameMs < 0.15f) unit = "seconds";
                else if (MathF.Abs(1000f / raw - (float)_frameMs) / (float)_frameMs < 0.15f) unit = "frames per second";
            }
            ImGui.Text($"E3 FrametimeAverage raw {raw:F4} | measured UI interval {_frameMs:F2} ms | looks like: {unit}");
            ImGui.Text($"Resolution {rtm->Resolution_Width}x{rtm->Resolution_Height}, RenderHeight {rtm->RenderHeight} (min {rtm->MinRenderHeight}, max {rtm->MaxRenderHeight}), UpscalerRenderScale {rtm->UpscalerRenderScale:F3}, GraphicsRezoScale {rtm->GraphicsRezoScale:F3}/{rtm->GraphicsRezoScaleY:F3}");
            _report.AppendLine($"[E3] FrametimeAverage raw={raw:F4} measuredMs={_frameMs:F2} looksLike={unit}");
            _report.AppendLine($"[E3] Resolution {rtm->Resolution_Width}x{rtm->Resolution_Height} RenderHeight={rtm->RenderHeight} min={rtm->MinRenderHeight} max={rtm->MaxRenderHeight} upscaleScale={rtm->UpscalerRenderScale:F3} rezo={rtm->GraphicsRezoScale:F3}/{rtm->GraphicsRezoScaleY:F3}");
        }
        else ImGui.TextColored(Bad, "RenderTargetManager unavailable.");

        EnvManager* env = EnvManager.Instance();
        if (env != null && Readable((nint)env, 0xA00))
        {
            ImGui.Separator();
            float hours = env->DayTimeSeconds / 3600f;
            ImGui.Text($"E4 DayTimeSeconds {env->DayTimeSeconds:F1} (= {hours:F2} h if seconds of the day) | ActiveWeather {env->ActiveWeather} | TransitionProgress {env->TransitionProgress:F3}");
            ImGui.Text($"ActiveTransitionTime {env->ActiveTransitionTime:F2}, CurrentTransitionTime {env->CurrentTransitionTime:F2}, TransitionTime {env->TransitionTime:F2} | Rain {env->EnvState.Rain:F3}");
            RenderCamera* shadow = (RenderCamera*)&env->ShadowCamera;
            Matrix4x4 sv = shadow->ViewMatrix;
            Vector3 axis = new(sv.M13, sv.M23, sv.M33);
            ImGui.Text($"ShadowCamera view z-axis {Vec(axis)} | candidate light directions: {Vec(-axis)} (y {-axis.Y:F3}) or {Vec(axis)} (y {axis.Y:F3}). At midday the true light direction has y < 0.");
            ImGui.TextDisabled("Report which sign gives y < 0 at midday, and whether it flips at night.");
            _report.AppendLine($"[E4] DayTimeSeconds={env->DayTimeSeconds:F1} weather={env->ActiveWeather} transition={env->TransitionProgress:F3} activeT={env->ActiveTransitionTime:F2} currentT={env->CurrentTransitionTime:F2} rain={env->EnvState.Rain:F3}");
            _report.AppendLine($"[E4] shadowCamera zAxis={Vec(axis)} yPlus={axis.Y:F3}");

            var cf = env->EnvState.ColorFilter;
            ImGui.Text($"E5 EnvState.ColorFilter: strength {cf.Strength:F3} hue {cf.Hue:F3} sat {cf.Saturation:F3} bright {cf.Brightness:F3} contrast {cf.Contrast:F3} tint {Vec(cf.TintColor)}x{cf.TintStrength:F3} sepia {cf.Sepia:F3} mono {cf.Monochrome:F3} invert {cf.Invert:F3}");
            ImGui.Text($"dark: sat {cf.DarkSaturation:F3} tint {Vec(cf.DarkTintColor)}x{cf.DarkTintStrength:F3} threshold {cf.DarkThreshold:F3} range {cf.DarkRange:F3}");
            _report.AppendLine($"[E5] EnvState.ColorFilter strength={cf.Strength:F3} hue={cf.Hue:F3} sat={cf.Saturation:F3} bright={cf.Brightness:F3} contrast={cf.Contrast:F3} tintStrength={cf.TintStrength:F3} sepia={cf.Sepia:F3} mono={cf.Monochrome:F3} invert={cf.Invert:F3} darkSat={cf.DarkSaturation:F3} darkThreshold={cf.DarkThreshold:F3} darkRange={cf.DarkRange:F3}");

            if (ImGui.Button("E5b: call EnvColorFilterParameters.BuildMatrix once (native call)"))
            {
                Vector4* buffer = stackalloc Vector4[16];
                for (int i = 0; i < 16; i++) buffer[i] = default;
                env->EnvState.ColorFilter.BuildMatrix((NativeMatrix4x4*)buffer);
                _e5bResult = $"BuildMatrix output rows: {buffer[0]} | {buffer[1]} | {buffer[2]} | {buffer[3]}";
            }
            if (_e5bResult.Length > 0)
            {
                ImGui.TextWrapped(_e5bResult);
                _report.AppendLine("[E5b] " + _e5bResult);
            }
        }
        else ImGui.TextColored(Bad, "EnvManager unavailable.");

        PostEffectManager* pem = PostEffectManager.Instance();
        if (pem != null && Readable((nint)pem + 0x4700, 0x1C0))
        {
            ImGui.Separator();
            Vector4* matrix = (Vector4*)&pem->ColorFilter;
            ImGui.Text($"E5 PostEffectManager.ColorFilter 3x4 RGB transform: {matrix[0]} | {matrix[1]} | {matrix[2]}");
            ImGui.Text($"dark matrix: {matrix[3]} | {matrix[4]} | {matrix[5]} | DarkParameters {Vec(pem->ColorFilter.DarkParameters)} | Strength {pem->ColorFilter.Strength:F3} | curve {pem->ColorFilterCurve}");
            bool identity = MathF.Abs(matrix[0].X - 1f) < 0.01f && MathF.Abs(matrix[1].Y - 1f) < 0.01f && MathF.Abs(matrix[2].Z - 1f) < 0.01f
                && MathF.Abs(matrix[0].Y) + MathF.Abs(matrix[0].Z) + MathF.Abs(matrix[1].X) + MathF.Abs(matrix[1].Z) + MathF.Abs(matrix[2].X) + MathF.Abs(matrix[2].Y) < 0.02f;
            ImGui.TextColored(identity ? Good : Warn, identity ? "Verdict: applied grade is ~identity right now." : "Verdict: applied grade is NOT identity right now (note the zone/weather).");
            _report.AppendLine($"[E5] PostEffect.ColorFilter matrix rows={matrix[0]} | {matrix[1]} | {matrix[2]} identity={identity} strength={pem->ColorFilter.Strength:F3} darkParams={Vec(pem->ColorFilter.DarkParameters)}");
        }
        else ImGui.TextColored(Bad, "PostEffectManager unavailable.");
    }

    private string _e5bResult = string.Empty;

    // ------------------------------------------------------------------ E1 / E2

    private void DrawCameraAndDepth()
    {
        ControlStruct* control = ControlStruct.Instance();
        if (control == null) { ImGui.TextColored(Bad, "Control.Instance() unavailable."); return; }

        Matrix4x4 live = control->ViewProjectionMatrix;
        GameCamera* camera = control->CameraManager.GetActiveCamera();
        Matrix4x4 sceneXRender = default;
        bool hasScene = false;
        if (camera != null)
        {
            ImGui.Text($"Game.Camera: DirH {camera->DirH:F4} DirV {camera->DirV:F4} InputDeltaH {camera->InputDeltaH:F4} InputDeltaV {camera->InputDeltaV:F4} Distance {camera->Distance:F2} FoV {camera->FoV:F4}");
            _report.AppendLine($"[E2] camera DirH={camera->DirH:F4} DirV={camera->DirV:F4} dH={camera->InputDeltaH:F4} dV={camera->InputDeltaV:F4} dist={camera->Distance:F2} fov={camera->FoV:F4}");
            SceneCamera* scene = (SceneCamera*)((byte*)camera + SceneCameraOffset);
            RenderCamera* sceneRender = scene->RenderCamera;
            if (sceneRender != null)
            {
                sceneXRender = scene->ViewMatrix * sceneRender->ProjectionMatrix;
                hasScene = true;
            }
        }

        bool hasMain = false;
        Matrix4x4 mainVp = default;
        RenderManager* renderManager = RenderManager.Instance();
        if (renderManager != null)
        {
            RenderCamera* main = renderManager->MainCamera;
            if (main != null && Readable((nint)main, 0x210))
            {
                mainVp = main->ViewMatrix * main->ProjectionMatrix;
                hasMain = true;
                ImGui.Text($"Render.Manager.MainCamera: StandardZ {main->StandardZ} FiniteFarPlane {main->FiniteFarPlane} near {main->NearPlane:F3} far {main->FarPlane:F1} fov {main->FoV:F4} aspect {main->AspectRatio:F4}");
                _report.AppendLine($"[E2] mainCamera standardZ={main->StandardZ} finiteFar={main->FiniteFarPlane} near={main->NearPlane:F3} far={main->FarPlane:F1}");
            }
        }

        float motion = _hasPrevLive ? MaxAbsDiff(live, _prevLiveControlVp) : 0f;
        bool moving = motion > MotionEpsilon;

        if (hasMain)
        {
            _e2MainSamples++;
            if (MaxAbsDiff(mainVp, live) < MatrixEqualEpsilon) _e2MainEqLive++;
        }
        if (hasScene)
        {
            _e2SceneXRenderSamples++;
            if (MaxAbsDiff(sceneXRender, live) < MatrixEqualEpsilon) _e2SceneXRenderEqLive++;
        }

        ImGui.Separator();
        ImGui.Text($"Threads: UI draw {Environment.CurrentManagedThreadId} (native {GetCurrentThreadId()}) | framework update {Volatile.Read(ref _frameworkThread)} | depth-bind hook managed {_depth.LastBindManagedThreadId} native {_depth.LastBindNativeThreadId}");
        _report.AppendLine($"[E2] threads uiManaged={Environment.CurrentManagedThreadId} uiNative={GetCurrentThreadId()} framework={Volatile.Read(ref _frameworkThread)} bindManaged={_depth.LastBindManagedThreadId} bindNative={_depth.LastBindNativeThreadId}");

        if (!_depth.IsCapturing)
        {
            ImGui.TextColored(Warn, "Depth capture is off. Enable scene-depth capture in the Grounded Fluid tab, then return here and pan the camera.");
        }
        else
        {
            bool has = _depth.TryAcquireSelectedDepthSrv(out var view, out uint width, out uint height,
                out _, out _, out Matrix4x4 bindControlVp, out bool hasProjection, out string projectionStatus);
            try
            {
                if (has && hasProjection)
                {
                    float dLive = MaxAbsDiff(bindControlVp, live);
                    float dPrev = _hasPrevLive ? MaxAbsDiff(bindControlVp, _prevLiveControlVp) : float.MaxValue;
                    bool eqLive = dLive < MatrixEqualEpsilon;
                    bool eqPrev = dPrev < MatrixEqualEpsilon;
                    _e2Frames++;
                    if (moving) _e2MovingFrames++;
                    if (eqLive) { _e2EqLive++; if (moving) _e2MovingEqLive++; }
                    else if (eqPrev) { _e2EqPrev++; if (moving) _e2MovingEqPrev++; }
                    else { _e2Other++; if (moving) _e2MovingOther++; _e2WorstOtherDiff = MathF.Max(_e2WorstOtherDiff, dLive); }
                    ImGui.Text($"Selected depth {width}x{height}; bind-time Control.VP vs live: max diff {dLive:F6}; vs previous live: {(dPrev == float.MaxValue ? "n/a" : dPrev.ToString("F6", CultureInfo.InvariantCulture))}; camera motion {motion:F6} ({(moving ? "moving" : "still")})");
                }
                else ImGui.TextColored(Warn, "No valid bind-time snapshot yet: " + projectionStatus);
            }
            finally { view?.Dispose(); }
        }

        ImGui.Text($"E2 frames compared {_e2Frames}: snapshot==live {_e2EqLive}, ==previous live {_e2EqPrev}, neither {_e2Other} (worst diff {_e2WorstOtherDiff:F5}). While moving ({_e2MovingFrames}): ==live {_e2MovingEqLive}, ==previous {_e2MovingEqPrev}, neither {_e2MovingOther}");
        ImGui.Text($"MainCamera VP == Control.VP in {_e2MainEqLive}/{_e2MainSamples} frames; Scene.View x Render.Projection == Control.VP in {_e2SceneXRenderEqLive}/{_e2SceneXRenderSamples} frames");
        string verdict;
        Vector4 verdictColor;
        if (_e2MovingFrames < 120) { verdict = "Verdict: not enough moving frames yet; pan the camera continuously for a few seconds."; verdictColor = Warn; }
        else if (_e2MovingEqLive * 100 >= _e2MovingFrames * 99) { verdict = "Verdict: LIVE Control.ViewProjection matches the depth pass (>=99% while moving). A per-bind snapshot is not needed."; verdictColor = Good; }
        else if (_e2MovingEqPrev * 100 >= _e2MovingFrames * 99) { verdict = "Verdict: the depth pass matches the PREVIOUS frame's live matrix (one-frame lag). Keep a one-frame history instead of a hook."; verdictColor = Warn; }
        else { verdict = "Verdict: neither live nor previous-frame matches reliably. Keep the bind-time snapshot."; verdictColor = Bad; }
        ImGui.TextColored(verdictColor, verdict);
        _report.AppendLine($"[E2] frames={_e2Frames} eqLive={_e2EqLive} eqPrev={_e2EqPrev} other={_e2Other} worstOther={_e2WorstOtherDiff:F5} moving={_e2MovingFrames} movingEqLive={_e2MovingEqLive} movingEqPrev={_e2MovingEqPrev} movingOther={_e2MovingOther}");
        _report.AppendLine($"[E2] mainEqLive={_e2MainEqLive}/{_e2MainSamples} sceneXrenderEqLive={_e2SceneXRenderEqLive}/{_e2SceneXRenderSamples}");
        _report.AppendLine("[E2] " + verdict);

        if (ImGui.Button("Reset E1/E2 counters"))
        {
            _e2Frames = _e2EqLive = _e2EqPrev = _e2Other = _e2MovingFrames = _e2MovingEqLive = _e2MovingEqPrev = _e2MovingOther = 0;
            _e2MainEqLive = _e2MainSamples = _e2SceneXRenderEqLive = _e2SceneXRenderSamples = 0;
            _e2WorstOtherDiff = 0f;
            _e1Samples = _e1Equal = _e1NoSelection = 0;
        }

        _prevLiveControlVp = live;
        _hasPrevLive = true;

        ImGui.Separator();
        RenderTargetManager* rtm = RenderTargetManager.Instance();
        if (rtm == null) return;
        GameTexture* depthTexture = SafeTexture((nint)rtm->DepthStencil);
        if (depthTexture == null) { ImGui.TextColored(Bad, "E1: RenderTargetManager.DepthStencil is null or invalid."); return; }

        nint rtmIdentity = ComIdentity((nint)depthTexture->D3D11Texture2D);
        nint selectedIdentity = _depth.IsCapturing ? ViewResourceIdentity(_depth.SelectedDepthSrvPointer) : 0;
        nint swapDepthIdentity = 0;
        GameTexture* swapDepth = SafeTexture((nint)rtm->SwapChainDepthStencil);
        if (swapDepth != null) swapDepthIdentity = ComIdentity((nint)swapDepth->D3D11Texture2D);
        nint history0Identity = 0, history1Identity = 0;
        GameTexture* h0 = SafeTexture((nint)rtm->DepthHistory0);
        GameTexture* h1 = SafeTexture((nint)rtm->DepthHistory1);
        if (h0 != null) history0Identity = ComIdentity((nint)h0->D3D11Texture2D);
        if (h1 != null) history1Identity = ComIdentity((nint)h1->D3D11Texture2D);
        try
        {
            string match;
            if (selectedIdentity == 0) { _e1NoSelection++; match = "no selected depth resource (enable capture)"; }
            else
            {
                _e1Samples++;
                if (selectedIdentity == rtmIdentity) { _e1Equal++; match = "heuristic DSV == RenderTargetManager.DepthStencil"; }
                else if (selectedIdentity == swapDepthIdentity) match = "heuristic DSV == SwapChainDepthStencil";
                else if (selectedIdentity == history0Identity) match = "heuristic DSV == DepthHistory0";
                else if (selectedIdentity == history1Identity) match = "heuristic DSV == DepthHistory1";
                else match = "heuristic DSV matches none of the known depth textures";
            }
            _e1Last = match;
            ImGui.Text($"E1 RTM.DepthStencil: actual {depthTexture->ActualWidth}x{depthTexture->ActualHeight}, allocated {depthTexture->AllocatedWidth}x{depthTexture->AllocatedHeight}, format {depthTexture->TextureFormat}, uvScale {(float)depthTexture->ActualWidth / MathF.Max(1f, depthTexture->AllocatedWidth):F3} x {(float)depthTexture->ActualHeight / MathF.Max(1f, depthTexture->AllocatedHeight):F3}");
            ImGui.Text($"E1 identity check: {match}. Equal in {_e1Equal}/{_e1Samples} sampled frames.");
            bool good = _e1Samples >= 120 && _e1Equal * 100 >= _e1Samples * 99;
            ImGui.TextColored(good ? Good : (_e1Samples < 120 ? Warn : Bad), good ? "Verdict: RenderTargetManager.DepthStencil is the depth the heuristic finds (>=99%). The hook can go." : (_e1Samples < 120 ? "Verdict: keep capture on for a while, and try cutscene, GPose, DLSS/FSR, dynamic resolution." : "Verdict: they differ; report the label above."));
            _report.AppendLine($"[E1] depth actual={depthTexture->ActualWidth}x{depthTexture->ActualHeight} allocated={depthTexture->AllocatedWidth}x{depthTexture->AllocatedHeight} format={depthTexture->TextureFormat} equal={_e1Equal}/{_e1Samples} last='{match}'");
        }
        finally
        {
            if (rtmIdentity != 0) Marshal.Release(rtmIdentity);
            if (selectedIdentity != 0) Marshal.Release(selectedIdentity);
            if (swapDepthIdentity != 0) Marshal.Release(swapDepthIdentity);
            if (history0Identity != 0) Marshal.Release(history0Identity);
            if (history1Identity != 0) Marshal.Release(history1Identity);
        }
    }

    // ------------------------------------------------------------------ E7

    private struct TexEntry
    {
        public string Name;
        public nint Address;
    }

    private void DrawTextureBrowser()
    {
        var list = new List<TexEntry>(48);
        RenderTargetManager* rtm = RenderTargetManager.Instance();
        if (rtm != null && Readable((nint)rtm, 0x740))
        {
            for (int i = 0; i < 5; i++) Add(list, $"RTM GBuffer[{i}] (+0x{0x20 + i * 8:X})", ReadPtr(rtm, 0x20 + i * 8));
            Add(list, "RTM LightDiffuse (+0x58, internal in ClientStructs)", ReadPtr(rtm, 0x58));
            Add(list, "RTM LightSpecular (+0x60, internal in ClientStructs)", ReadPtr(rtm, 0x60));
            Add(list, "RTM DepthStencil", (nint)rtm->DepthStencil);
            Add(list, "RTM ViewPosition", (nint)rtm->ViewPosition);
            for (int i = 0; i < 5; i++) Add(list, $"RTM SemitransparentGBuffer[{i}] (+0x{0x98 + i * 8:X})", ReadPtr(rtm, 0x98 + i * 8));
            Add(list, "RTM SemitransparentLightDiffuse (+0xD0)", ReadPtr(rtm, 0xD0));
            Add(list, "RTM SemitransparentLightSpecular (+0xD8)", ReadPtr(rtm, 0xD8));
            Add(list, "RTM ToneAdjustSource", (nint)rtm->ToneAdjustSource);
            Add(list, "RTM SwapChainBackBuffer", (nint)rtm->SwapChainBackBuffer);
            Add(list, "RTM SwapChainDepthStencil", (nint)rtm->SwapChainDepthStencil);
            Add(list, "RTM DepthHistory0", (nint)rtm->DepthHistory0);
            Add(list, "RTM DepthHistory1", (nint)rtm->DepthHistory1);
            Add(list, "RTM Velocity", (nint)rtm->Velocity);
            Add(list, "RTM DepthOfFieldSource0", (nint)rtm->DepthOfFieldSource0);
            Add(list, "RTM DepthOfFieldSource1", (nint)rtm->DepthOfFieldSource1);
            Add(list, "RTM DepthOfFieldCocLut", (nint)rtm->DepthOfFieldCocLut);
            Add(list, "RTM DepthOfFieldEffectMask", (nint)rtm->DepthOfFieldEffectMask);
        }
        PostEffectManager* pem = PostEffectManager.Instance();
        if (pem != null && Readable((nint)pem + 0x4000, 0x100))
        {
            Add(list, "PostEffect SceneInput", (nint)pem->SceneInput);
            Add(list, "PostEffect SceneOutput", (nint)pem->SceneOutput);
            Add(list, "PostEffect Depth", (nint)pem->Depth);
        }

        ImGui.TextWrapped("Shows each game texture through its own shader-resource view with ImGui.Image (Dalamud's renderer binds the handle as an SRV). "
            + "Black or garbage usually means a typeless/depth format or a buffer that is not alive at this point of the frame. Note which ones show the clean scene (no HUD), normals, light, a character mask, and the HUD.");
        ImGui.Checkbox("Show all valid textures as a list##texall", ref _texShowAll);
        ImGui.SliderFloat("Preview width##texw", ref _texWidth, 120f, 900f, "%.0f px");

        int valid = 0;
        for (int i = 0; i < list.Count; i++)
        {
            GameTexture* t = SafeTexture(list[i].Address);
            if (t == null || t->D3D11ShaderResourceView == null) continue;
            valid++;
        }
        ImGui.Text($"{list.Count} entries listed, {valid} with a valid SRV.");
        _report.AppendLine($"[E7] textures listed={list.Count} withSrv={valid}");
        for (int i = 0; i < list.Count; i++)
        {
            GameTexture* t = SafeTexture(list[i].Address);
            string info = t == null ? "invalid/null" : $"{t->ActualWidth}x{t->ActualHeight} alloc {t->AllocatedWidth}x{t->AllocatedHeight} fmt {t->TextureFormat} srv {(t->D3D11ShaderResourceView != null ? "yes" : "none")}";
            _report.AppendLine($"[E7] {list[i].Name}: {info}");
        }

        if (list.Count == 0) return;
        if (_texShowAll)
        {
            for (int i = 0; i < list.Count; i++)
            {
                GameTexture* t = SafeTexture(list[i].Address);
                if (t == null || t->D3D11ShaderResourceView == null) continue;
                ImGui.Text($"{i}: {list[i].Name}  {t->ActualWidth}x{t->ActualHeight} {t->TextureFormat}");
                DrawTexture(t, _texWidth);
            }
            return;
        }

        _texSelected = Math.Clamp(_texSelected, 0, list.Count - 1);
        if (ImGui.Button("Prev##texprev")) _texSelected = (_texSelected + list.Count - 1) % list.Count;
        ImGui.SameLine();
        if (ImGui.Button("Next##texnext")) _texSelected = (_texSelected + 1) % list.Count;
        ImGui.SameLine();
        ImGui.SliderInt("##texidx", ref _texSelected, 0, list.Count - 1);
        _texSelected = Math.Clamp(_texSelected, 0, list.Count - 1);
        GameTexture* selected = SafeTexture(list[_texSelected].Address);
        ImGui.Text($"{_texSelected}: {list[_texSelected].Name}");
        if (selected == null) ImGui.TextColored(Warn, "Pointer is null or failed the sanity check.");
        else
        {
            ImGui.Text($"{selected->ActualWidth}x{selected->ActualHeight} (alloc {selected->AllocatedWidth}x{selected->AllocatedHeight}) format {selected->TextureFormat}");
            if (selected->D3D11ShaderResourceView == null) ImGui.TextColored(Warn, "No shader-resource view on this texture.");
            else DrawTexture(selected, _texWidth);
        }
    }

    private static void Add(List<TexEntry> list, string name, nint address) => list.Add(new TexEntry { Name = name, Address = address });

    private static void DrawTexture(GameTexture* texture, float width)
    {
        float aspect = texture->ActualHeight / MathF.Max(1f, texture->ActualWidth);
        ImGui.Image(ToTextureId((nint)texture->D3D11ShaderResourceView), new Vector2(width, width * aspect));
    }

    // ------------------------------------------------------------------ E13

    private void DrawStatuses()
    {
        var player = _objects.LocalPlayer;
        if (player == null) { ImGui.TextColored(Warn, "Local player unavailable."); return; }
        _localPlayerAddress = player.Address;
        float dt = (float)(_frameMs / 1000.0);
        long frame = _uiFrames;
        foreach (var status in player.StatusList)
        {
            if (status == null || status.StatusId == 0) continue;
            if (!_statusTracks.TryGetValue(status.StatusId, out var track))
            {
                track = new StatusTrack { Id = status.StatusId, Last = status.RemainingTime };
                _statusTracks[status.StatusId] = track;
                continue;
            }
            float remaining = status.RemainingTime;
            float delta = remaining - track.Last;
            track.Frames++;
            track.Param = status.Param;
            track.MinSeen = MathF.Min(track.MinSeen, remaining);
            track.MaxSeen = MathF.Max(track.MaxSeen, remaining);
            if (remaining <= 0f && track.Last <= 0f) track.Permanent++;
            else if (delta > 0.05f) track.Refresh++;
            else if (MathF.Abs(delta) < 1e-5f) track.Held++;
            else if (MathF.Abs(delta + dt) <= 0.25f * dt + 0.002f) track.Smooth++;
            else track.Step++;
            track.Last = remaining;
        }

        ImGui.TextWrapped("Smooth = remaining time dropped by about one frame; Held = unchanged; Step = another drop; Refresh = jumped up (reapplied). "
            + "A smooth timer needs no interpolation for status-driven ageing; a mostly Held/Step timer needs smoothing. Let a DoT or other debuff run for 10+ seconds.");
        foreach (var track in _statusTracks.Values)
        {
            if (track.Frames == 0) continue;
            double total = Math.Max(1, track.Frames - track.Permanent);
            string line = $"status {track.Id}: remaining {track.Last:F2} s (seen {track.MinSeen:F1}..{track.MaxSeen:F1}), Param {track.Param}, frames {track.Frames}: smooth {100.0 * track.Smooth / total:F0}% held {100.0 * track.Held / total:F0}% step {100.0 * track.Step / total:F0}% refresh {track.Refresh} permanent {track.Permanent}";
            ImGui.Text(line);
            _report.AppendLine("[E13] " + line);
        }
        if (ImGui.Button("Reset status stats")) _statusTracks.Clear();
        _ = frame;
    }

    // ------------------------------------------------------------------ E10

    private void DrawCollider()
    {
        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0) { ImGui.TextColored(Warn, "Local player unavailable."); return; }
        GameObject* obj = (GameObject*)player.Address;
        if (!Readable((nint)obj, 0x180)) { ImGui.TextColored(Bad, "GameObject not readable."); return; }
        float getHeight = obj->GetHeight();
        string row = $"GetHeight()={getHeight:F3} Height={obj->Height:F3} HitboxRadius={obj->HitboxRadius:F3} Scale={obj->Scale:F3} VfxScale={obj->VfxScale:F3} NameplateOffset={Vec(obj->NameplateOffset)} CameraOffset={Vec(obj->CameraOffset)} DrawOffset={Vec(obj->DrawOffset)} Position={Vec(obj->Position)} Rotation={obj->Rotation:F3}";
        ImGui.TextWrapped(row);
        ImGui.TextDisabled("Stand in the stated situation, then press the matching button to log a row. Several races/sizes help most.");
        if (ImGui.Button("Log: standing")) _colliderLog.Add("standing | " + row);
        ImGui.SameLine();
        if (ImGui.Button("Log: mounted")) _colliderLog.Add("mounted | " + row);
        ImGui.SameLine();
        if (ImGui.Button("Log: emote or sit")) _colliderLog.Add("emote/sit | " + row);
        ImGui.SameLine();
        if (ImGui.Button("Log: swimming")) _colliderLog.Add("swimming | " + row);
        ImGui.SameLine();
        if (ImGui.Button("Log: other")) _colliderLog.Add("other | " + row);
        if (ImGui.Button("Clear collider log")) _colliderLog.Clear();
        foreach (string entry in _colliderLog)
        {
            ImGui.TextWrapped(entry);
            _report.AppendLine("[E10] " + entry);
        }
        _report.AppendLine("[E10] live | " + row);
    }

    // ------------------------------------------------------------------ E16

    private void DrawBlur()
    {
        ImGui.TextWrapped("ImGuiHelpers.AddBlurBehind blurs what is already in the render target inside a rounded rectangle. Each call does a full-render-target copy and six passes, so cost should not depend on the rectangle size.");
        ImGui.Checkbox("Blur enabled##blur", ref _blurEnabled);
        ImGui.SliderFloat("Strength##blurs", ref _blurStrength, 0.05f, 8f, "%.2f");
        ImGui.SliderFloat("Rounding##blurr", ref _blurRounding, 0f, 80f, "%.0f px");
        ImGui.SliderFloat("Grain##blurn", ref _blurNoise, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Tint strength (grey tint)##blurt", ref _blurTintAlpha, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Luminosity blend##blurl", ref _blurLumAlpha, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Rect X##blurx", ref _blurX, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Rect Y##blury", ref _blurY, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Rect width##blurw", ref _blurW, 0.02f, 1f, "%.2f");
        ImGui.SliderFloat("Rect height##blurh", ref _blurH, 0.02f, 1f, "%.2f");
        DrawAbControls(_blurAb, "Measure blur cost");

        bool on = _blurAb.Running ? _blurAb.FeatureOn : _blurEnabled;
        if (on) ApplyBlur();
        if (_blurError.Length > 0) ImGui.TextColored(Bad, _blurError);
        ImGui.Text(_blurError.Length > 0 ? "Blur call failed: your Dalamud may lack it, or it threw." : "Look: does the rectangle show a clean blur of the scene, and how does it behave at the screen edge, with the HUD underneath, and at your resolution?");
        _report.AppendLine($"[E16] enabled={_blurEnabled} strength={_blurStrength:F2} rounding={_blurRounding:F0} rect=({_blurX:F2},{_blurY:F2},{_blurW:F2},{_blurH:F2}) error='{_blurError}'");
        if (_blurAb.Done) _report.AppendLine("[E16] " + _blurAb.Result);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ApplyBlur()
    {
        try
        {
            var viewport = ImGui.GetMainViewport();
            Vector2 size = viewport.Size;
            Vector2 pos = viewport.Pos;
            Vector2 min = pos + new Vector2(size.X * _blurX, size.Y * _blurY);
            Vector2 max = min + new Vector2(size.X * _blurW, size.Y * _blurH);
            Vector4 tint = new(0.5f, 0.5f, 0.5f, _blurTintAlpha);
            Vector4 luminosity = new(0.5f, 0.5f, 0.5f, _blurLumAlpha);
            ImGuiHelpers.AddBlurBehind(ImGui.GetBackgroundDrawList(), min, max, _blurStrength, _blurRounding, tint, luminosity, _blurNoise);
            _blurError = string.Empty;
        }
        catch (Exception ex)
        {
            _blurError = ex.GetType().Name + ": " + ex.Message;
            _blurEnabled = false;
        }
    }

    // ------------------------------------------------------------------ E6 / E14

    private void DrawCapture()
    {
        ImGui.TextWrapped("Captures the game screen with Dalamud's CreateFromImGuiViewportAsync. With 'keep transparency' on, the preview below sits on a magenta panel: "
            + "if HUD pixels are opaque and scene pixels show magenta, the backbuffer alpha encodes the HUD (E14). Toggle off and on to apply changed options.");
        ImGui.Checkbox("AutoUpdate##capauto", ref _capAuto);
        ImGui.SameLine();
        ImGui.Checkbox("TakeBeforeImGuiRender##capbefore", ref _capBeforeImGui);
        ImGui.SameLine();
        ImGui.Checkbox("KeepTransparency##capalpha", ref _capKeepAlpha);
        ImGui.Checkbox("Capture on##capon", ref _capWanted);
        ImGui.SliderFloat("Preview width##capw", ref _capPreviewWidth, 120f, 900f, "%.0f px");
        DrawAbControls(_capAb, "Measure capture cost");

        UpdateCaptureState(_capAb.Running ? _capAb.FeatureOn : _capWanted);
        ImGui.Text("Capture status: " + _capStatus);
        if (_cap != null)
        {
            Vector2 size = new(_capPreviewWidth, _capPreviewWidth * _cap.Height / Math.Max(1, _cap.Width));
            Vector2 origin = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(origin, origin + size, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0f, 1f, 1f)));
            ImGui.Image(_cap.Handle, size);
            ImGui.Text($"Capture {_cap.Width}x{_cap.Height}");
        }
        _report.AppendLine($"[E6/E14] wanted={_capWanted} auto={_capAuto} beforeImGui={_capBeforeImGui} keepAlpha={_capKeepAlpha} status='{_capStatus}' size={(_cap == null ? "none" : _cap.Width + "x" + _cap.Height)}");
        if (_capAb.Done) _report.AppendLine("[E6] " + _capAb.Result);
    }

    private void UpdateCaptureState(bool want)
    {
        if (_capTask != null && _capTask.IsCompleted)
        {
            if (_capTask.IsCompletedSuccessfully)
            {
                _cap = _capTask.Result;
                _capStatus = "Capture ready.";
            }
            else _capStatus = "Capture failed: " + (_capTask.Exception?.GetBaseException().Message ?? "unknown error");
            _capTask = null;
        }

        if (want && _cap == null && _capTask == null)
        {
            try
            {
                var args = new ImGuiViewportTextureArgs
                {
                    ViewportId = ImGui.GetMainViewport().ID,
                    AutoUpdate = _capAuto,
                    TakeBeforeImGuiRender = _capBeforeImGui,
                    KeepTransparency = _capKeepAlpha,
                };
                _capTask = _textures.CreateFromImGuiViewportAsync(args, "FPSBoosterResearchCapture");
                _capStatus = "Creating...";
            }
            catch (Exception ex) { _capStatus = "Create threw: " + ex.GetType().Name + ": " + ex.Message; _capWanted = false; }
        }
        else if (!want && (_cap != null || _capTask != null))
        {
            ReleaseCapture();
            _capStatus = "Released.";
        }
    }

    private void ReleaseCapture()
    {
        try { _cap?.Dispose(); } catch { }
        _cap = null;
        var pending = _capTask;
        _capTask = null;
        if (pending != null)
            pending.ContinueWith(static t => { if (t.IsCompletedSuccessfully) { try { t.Result.Dispose(); } catch { } } }, TaskScheduler.Default);
    }

    // ------------------------------------------------------------------ E11 / E15

    private void DrawHooks()
    {
        ImGui.TextWrapped("Both hooks only count and log, then call the original with unchanged arguments. Enable one at a time and leave it on briefly.");
        bool draw2D = _draw2DEnabled;
        if (ImGui.Checkbox("E11: hook UIModule.Draw2D (log only)##d2d", ref draw2D))
        {
            if (draw2D) InstallDraw2D(); else RemoveDraw2D();
        }
        ImGui.Text("Draw2D: " + _draw2DStatus);
        if (_draw2DEnabled)
        {
            long frames = Math.Max(1, _uiFrames - _draw2DFramesAtInstall);
            ImGui.Text($"calls {_draw2DCalls} over {frames} UI frames ({(double)_draw2DCalls / frames:F2} per frame) | last call thread managed {Volatile.Read(ref _draw2DManagedThread)} native {Volatile.Read(ref _draw2DNativeThread)} | UI draw thread managed {Environment.CurrentManagedThreadId} native {GetCurrentThreadId()} | framework thread {Volatile.Read(ref _frameworkThread)}");
            _report.AppendLine($"[E11] draw2D calls={_draw2DCalls} frames={frames} perFrame={(double)_draw2DCalls / frames:F2} thread managed={Volatile.Read(ref _draw2DManagedThread)} native={Volatile.Read(ref _draw2DNativeThread)} ui managed={Environment.CurrentManagedThreadId} native={GetCurrentThreadId()} framework={Volatile.Read(ref _frameworkThread)}");
        }
        else _report.AppendLine("[E11] hook off: " + _draw2DStatus);

        ImGui.Separator();
        bool hotDot = _hotDotEnabled;
        if (ImGui.Checkbox("E15: hook StatusManager.ProcessHotDot (log only)##hot", ref hotDot))
        {
            if (hotDot) InstallHotDot(); else RemoveHotDot();
        }
        ImGui.Text("ProcessHotDot: " + _hotDotStatus);
        if (_hotDotEnabled)
        {
            ImGui.Text($"calls {_hotDotCalls}. Stand with a DoT on you and, separately, on a target. Expect about one call per status per 3 seconds.");
            lock (_hotDotLock)
            {
                foreach (string line in _hotDotLog) ImGui.TextWrapped(line);
                _report.AppendLine($"[E15] processHotDot calls={_hotDotCalls}");
                foreach (string line in _hotDotLog) _report.AppendLine("[E15] " + line);
            }
            if (ImGui.Button("Clear hot/dot log")) { lock (_hotDotLock) _hotDotLog.Clear(); }
        }
        else _report.AppendLine("[E15] hook off: " + _hotDotStatus);
    }

    private bool TryResolveUnique(string signature, string name, out nint address, out string error)
    {
        address = 0;
        error = string.Empty;
        try
        {
            nint[] matches = _sigScanner.ScanAllText(signature);
            if (matches.Length != 1) { error = $"{name}: signature matched {matches.Length} locations (need exactly 1)."; return false; }
            address = matches[0];
            return true;
        }
        catch (Exception ex) { error = $"{name}: scan failed: {ex.Message}"; return false; }
    }

    private void InstallDraw2D()
    {
        if (_draw2DEnabled) return;
        try
        {
            if (_draw2DHook == null)
            {
                if (!TryResolveUnique(Draw2DSignature, "UIModule.Draw2D", out nint address, out string error)) { _draw2DStatus = error; return; }
                _draw2DHook = _interop.HookFromAddress<Draw2DDelegate>(address, Draw2DDetour);
                _draw2DStatus = $"Hooked at 0x{address:X}.";
            }
            _draw2DCalls = 0;
            _draw2DFramesAtInstall = _uiFrames;
            _draw2DHook.Enable();
            _draw2DEnabled = true;
        }
        catch (Exception ex) { _draw2DStatus = "Hook failed: " + ex.Message; }
    }

    // The hook object is kept (only disabled) so an in-flight detour can never lose its original pointer; it is disposed in Dispose().
    private void RemoveDraw2D()
    {
        _draw2DEnabled = false;
        try { _draw2DHook?.Disable(); } catch { }
        if (_draw2DHook != null) _draw2DStatus = "Disabled (hook kept until plugin unload).";
    }

    private void Draw2DDetour(nint uiModule)
    {
        Interlocked.Increment(ref _draw2DCalls);
        Volatile.Write(ref _draw2DManagedThread, Environment.CurrentManagedThreadId);
        Volatile.Write(ref _draw2DNativeThread, unchecked((int)GetCurrentThreadId()));
        _draw2DHook!.Original(uiModule);
    }

    private void InstallHotDot()
    {
        if (_hotDotEnabled) return;
        try
        {
            if (_hotDotHook == null)
            {
                if (!TryResolveUnique(ProcessHotDotSignature, "StatusManager.ProcessHotDot", out nint address, out string error)) { _hotDotStatus = error; return; }
                _hotDotHook = _interop.HookFromAddress<ProcessHotDotDelegate>(address, ProcessHotDotDetour);
                _hotDotStatus = $"Hooked at 0x{address:X}.";
            }
            _hotDotCalls = 0;
            _hotDotHook.Enable();
            _hotDotEnabled = true;
        }
        catch (Exception ex) { _hotDotStatus = "Hook failed: " + ex.Message; }
    }

    private void RemoveHotDot()
    {
        _hotDotEnabled = false;
        try { _hotDotHook?.Disable(); } catch { }
        if (_hotDotHook != null) _hotDotStatus = "Disabled (hook kept until plugin unload).";
    }

    private void ProcessHotDotDetour(nint statusManager, nint target, uint statusId, int tickMode, uint value, uint sourceEntityId, int damageType)
    {
        Interlocked.Increment(ref _hotDotCalls);
        try
        {
            bool local = target != 0 && target == Volatile.Read(ref _localPlayerAddress);
            if (local)
            {
                lock (_tickLock)
                {
                    _lastLocalTick = new LocalTick { Sequence = _localTickSequence + 1, StatusId = statusId, Value = value, TickMode = tickMode, DamageType = damageType };
                }
                Interlocked.Increment(ref _localTickSequence);
            }
            string line = $"{DateTime.Now:HH:mm:ss.fff} target 0x{target:X}{(local ? " (LOCAL PLAYER)" : string.Empty)} status {statusId} tickMode {tickMode} value {value} source 0x{sourceEntityId:X} damageType {damageType} thread {Environment.CurrentManagedThreadId}";
            lock (_hotDotLock)
            {
                _hotDotLog.Add(line);
                if (_hotDotLog.Count > 30) _hotDotLog.RemoveAt(0);
            }
        }
        catch { }
        _hotDotHook!.Original(statusManager, target, statusId, tickMode, value, sourceEntityId, damageType);
    }

    // ------------------------------------------------------------------ A/B cost tests

    private sealed class AbTest
    {
        private const int Window = 300;
        private readonly int _settleFrames;
        private int _settle;
        private int _frames;
        private double _sum;

        public AbTest(string name, int settleFrames)
        {
            Name = name;
            _settleFrames = settleFrames;
        }

        public string Name { get; }
        public bool Running { get; private set; }
        public bool Done { get; private set; }
        public int Phase { get; private set; }
        public double OffA { get; private set; }
        public double On { get; private set; }
        public double OffB { get; private set; }
        public bool FeatureOn => Running && Phase == 1;
        public string Progress => Running ? $"phase {(Phase == 0 ? "OFF (baseline)" : Phase == 1 ? "ON" : "OFF (check)")}, {(_settle > 0 ? "settling" : _frames + "/" + Window)}" : "idle";

        public string Result => Done
            ? $"{Name}: OFF {OffA:F2} ms, ON {On:F2} ms, OFF {OffB:F2} ms => cost about {On - (OffA + OffB) / 2:F2} ms per frame (UI frame interval; only meaningful when not vsync-limited)"
            : "not run";

        public void Start()
        {
            Running = true;
            Done = false;
            Phase = 0;
            _frames = 0;
            _sum = 0;
            _settle = _settleFrames;
        }

        public void Cancel() => Running = false;

        public void Tick(double frameMs)
        {
            if (!Running) return;
            if (_settle > 0) { _settle--; return; }
            _sum += frameMs;
            _frames++;
            if (_frames < Window) return;
            double average = _sum / _frames;
            if (Phase == 0) OffA = average;
            else if (Phase == 1) On = average;
            else
            {
                OffB = average;
                Running = false;
                Done = true;
                return;
            }
            Phase++;
            _frames = 0;
            _sum = 0;
            _settle = _settleFrames;
        }
    }

    private static void DrawAbControls(AbTest test, string label)
    {
        if (!test.Running)
        {
            if (ImGui.Button(label + "##" + test.Name)) test.Start();
        }
        else
        {
            if (ImGui.Button("Cancel test##" + test.Name)) test.Cancel();
            ImGui.SameLine();
            ImGui.Text(test.Progress);
        }
        if (test.Done) ImGui.TextColored(Good, test.Result);
    }

    // ------------------------------------------------------------------ lifetime

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        RemoveDraw2D();
        RemoveHotDot();
        try { _draw2DHook?.Dispose(); } catch { }
        try { _hotDotHook?.Dispose(); } catch { }
        _draw2DHook = null;
        _hotDotHook = null;
        ReleaseCapture();
    }
}
