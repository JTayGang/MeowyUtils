using System;
using System.Diagnostics;
using System.Text;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace FPSBooster;

/// <summary>
/// Draws a grounded tentacle as a lit, shadowed 3D mesh in place of the 2D strokes. The plugin supplies one; the
/// headless tests leave it absent, so this file needs no graphics device.
/// </summary>
public interface ITentacleMeshDrawer : IDisposable
{
    /// <summary>False when it could not draw this frame; the lab then keeps its 2D strokes.</summary>
    bool TryDraw(ReadOnlySpan<Vector3> path, float rootRadius, float phase, float time);
    void DrawSettings();
    string Status { get; }
}

/// <summary>
/// Research bench for RealDebuffs' tentacle. One 3D rig (TentacleRig3D, a world-space port of the Disease tentacle's strand and
/// behaviour) can be shown two ways at once, on identical motion:
///  1. through RealDebuffs' own tentacle renderer (the vendored code in RealDebuffsTentacle/), projected through the game camera;
///  2. as the pose of the native skinned model in Native Models, drawn by the game's own renderer.
/// It also hosts RealDebuffs' Disease effect exactly as shipped (six tentacles from the screen edges) for reference.
///
/// Everything with a game dependency lives here; the maths is in TentacleRig3D / TentacleBoneSolver / TentacleOverlay and is
/// covered by Tests/NativeTentacle. This file has not been run in game.
/// </summary>
public sealed class TentacleLab : INativeBoneDriver, IDisposable
{
    const int Bones = TentacleBoneSolver.Bones;

    readonly IObjectTable _objects;
    readonly IFramework _framework;
    readonly IPluginLog _log;
    readonly TentacleOverlay _overlay;
    readonly TentacleRig3D _rig = new();
    readonly TentacleBoneSolver _solver = new();
    readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    readonly Func<double> _clock;   // seconds; the stopwatch unless a test supplies its own
    readonly TentacleOverlay.ProjectFn _projectFn;
    NativeSkeletalModelProbe? _probe;
    ITentacleMeshDrawer? _mesh;
    bool _litMesh;
    readonly Vector3[] _meshPts = new Vector3[32];

    // rig settings (session only)
    float _length = 1.6f, _lengthScale = 1f, _forwardOffset = 2.0f, _grow = 1.3f, _interest;
    bool _matchModelLength = true, _snapGround = true, _allowGrip = true;
    int _seed = 1;
    bool _restartRequested = true;

    // native-model settings
    bool _driveNative;
    float _nativeThickness = 1f, _nativeRoll;
    bool _showTrace, _flipYaw;

    // overlay tint
    bool _tintOn;
    float _tintR = 0.55f, _tintG = 0.85f, _tintB = 0.35f;

    // per-frame state
    float _lastUpdate, _lastDraw;
    bool _active, _drivenThisFrame;
    Vector3 _anchor, _rootWorld;
    float _yaw, _floorY, _now;
    int _restVersion = -1;
    string _projStatus = "not captured";
    string _lastFault = string.Empty;
    bool _loggedDrawFault, _loggedUpdateFault;
    Matrix4x4 _vp;
    Vector2 _viewportPos, _viewportSize;

    readonly Vector3[] _restPos = new Vector3[Bones];
    readonly Quaternion[] _restRot = new Quaternion[Bones];
    readonly Vector3[] _restScale = new Vector3[Bones];
    readonly Vector3[] _worldPts = new Vector3[Bones];
    readonly Vector3[] _modelPts = new Vector3[Bones];
    readonly float[] _radius = new float[Bones];

    public TentacleOverlay Overlay => _overlay;
    public TentacleRig3D Rig => _rig;

    public TentacleLab(IObjectTable objects, IFramework framework, IPluginLog log, Func<double>? clock = null)
    {
        _clock = clock ?? (() => _stopwatch.Elapsed.TotalSeconds);
        _objects = objects;
        _framework = framework;
        _log = log;
        _overlay = new TentacleOverlay(message => _log.Warning("TentacleLab: " + message));
        _projectFn = ProjectToScreen;
        // Constructed before NativeSkeletalModelProbe on purpose: framework updates run in subscription order, so the rig steps
        // first and the probe then writes bones from this same frame's rig.
        _framework.Update += OnFrameworkUpdate;
    }

    /// <summary>Connects the native model probe; Tentacle Lab can then drive it.</summary>
    public void AttachProbe(NativeSkeletalModelProbe probe) => _probe = probe;

    /// <summary>Makes the lit 3D mesh available. The lab owns it from here and disposes it.</summary>
    public void AttachMeshDrawer(ITentacleMeshDrawer drawer) => _mesh = drawer;

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        if (_probe != null && ReferenceEquals(_probe.Driver, this))
            _probe.Driver = null;
        _mesh?.Dispose();
        _mesh = null;
    }

    // ---- per-frame rig ------------------------------------------------------------------------------------------

    void OnFrameworkUpdate(IFramework framework)
    {
        _now = (float)_clock();
        float dt = Math.Clamp(_now - _lastUpdate, 0f, 0.1f);
        _lastUpdate = _now;
        _drivenThisFrame = false;

        try
        {
            var player = _objects.LocalPlayer;
            bool nativeWanted = _driveNative && _probe != null && _probe.IsSpawned;
            if (player == null || player.Address == 0 || !(_overlay.ShowWorld || nativeWanted || _showTrace))
            {
                _active = false;
                return;
            }

            SyncRestPose();
            bool haveRest = nativeWanted && _solver.HasRest && _probe!.HasResolvedSkeleton;

            float yaw = player.Rotation;
            Vector3 forward = new(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
            Vector3 anchor = player.Position + forward * _forwardOffset;
            anchor.Y = player.Position.Y;
            if (_snapGround && CollisionProbe.TrySampleGroundPoint(anchor, 3f, 12f, 1, out Vector3 ground, out _))
                anchor.Y = ground.Y;
            _anchor = anchor; _yaw = yaw; _floorY = anchor.Y;

            // With the native actor the rig's root is where the model's first bone sits, so both renderers start in the same place.
            Vector3 root = haveRest ? anchor + ModelToWorldVector(_solver.RestPosition(0)) : anchor;
            _rootWorld = root;

            _rig.Length = haveRest && _matchModelLength ? MathF.Max(0.3f, _solver.RestLength * _lengthScale) : _length;
            _rig.FloorY = _floorY;
            _rig.Grow = _grow;
            _rig.AllowGrip = _allowGrip;
            _rig.Interest = _interest;
            _rig.InterestPoint = _interest > 0.001f ? player.Position + new Vector3(0f, 1.1f, 0f) : null;
            _rig.SampleGround ??= SampleGround;

            if (_restartRequested)
            {
                _rig.Restart(_seed, root, forward, _now);
                _restartRequested = false;
            }

            _rig.Step(dt, _now, root, forward);
            _active = true;
            _drivenThisFrame = nativeWanted;
        }
        catch (Exception ex)
        {
            _active = false;
            _lastFault = ex.GetType().Name + ": " + ex.Message;
            if (!_loggedUpdateFault)
            {
                _loggedUpdateFault = true;   // once: this runs every frame, and a per-frame log line would bury everything else
                _log.Warning(ex, "FPSBooster: Tentacle Lab update failed (further failures are not logged).");
            }
        }
    }

    void SyncRestPose()
    {
        if (_probe == null || !_probe.HasResolvedSkeleton || _probe.RestPoseVersion == _restVersion)
            return;
        if (!_probe.TryGetRestPose(_restPos, _restRot, _restScale))
            return;
        _restVersion = _probe.RestPoseVersion;
        if (!_solver.SetRest(_restPos, _restRot, _restScale))
            _lastFault = "The captured rest pose could not be used (coincident or non-finite bones).";
    }

    /// <summary>The rig asks for ground near a world XZ point; answers with BGCollision, refusing steep ground.</summary>
    static Vector3? SampleGround(Vector3 world)
    {
        if (!CollisionProbe.TrySampleGroundPoint(world, 2.5f, 6f, 1, out Vector3 hit, out Vector3 normal))
            return null;
        return normal.Y >= 0.6f ? hit : null;
    }

    // model space <-> world: the actor stands at _anchor, turned about Y by the player's yaw (optionally flipped, for debugging)
    Quaternion ModelRotation() => Quaternion.CreateFromAxisAngle(Vector3.UnitY, _flipYaw ? -_yaw : _yaw);
    Vector3 ModelToWorldVector(Vector3 model) => Vector3.Transform(model, ModelRotation());

    // ---- INativeBoneDriver --------------------------------------------------------------------------------------

    public bool TryGetPlacement(out Vector3 position, out float yaw)
    {
        position = _anchor;
        yaw = _yaw;
        return _active && _drivenThisFrame;
    }

    public bool Solve(float dt, ReadOnlySpan<Vector3> restPositions, ReadOnlySpan<Quaternion> restRotations, ReadOnlySpan<Vector3> restScales,
        Span<Vector3> positions, Span<Quaternion> rotations, Span<Vector3> scales)
    {
        if (!_active || !_drivenThisFrame || !_solver.HasRest || _probe == null || _probe.RestPoseVersion != _restVersion)
            return false;

        float reveal = _rig.Reveal;
        _rig.SampleEven(_worldPts, reveal);

        Quaternion toModel = Quaternion.Conjugate(ModelRotation());
        float grown = Smooth(reveal / 0.4f);   // it thickens in as it rises, rather than appearing as a short fat stub
        for (int i = 0; i < Bones; i++)
        {
            _modelPts[i] = Vector3.Transform(_worldPts[i] - _anchor, toModel);
            _radius[i] = _nativeThickness * TentacleProfile.Taper(reveal * i / (Bones - 1f)) * grown;
        }

        _solver.Solve(_modelPts, _radius, _nativeRoll + _rig.Twist(_now), default, positions, rotations, scales);
        return true;
    }

    // ---- overlay ------------------------------------------------------------------------------------------------

    bool ProjectToScreen(Vector3 world, out Vector2 screen, out float viewDepth)
    {
        viewDepth = Vector4.Transform(new Vector4(world, 1f), _vp).W;
        return CollisionProbe.TryProjectWorldScreenAllowOffscreen(world, _vp, _viewportPos, _viewportSize, out screen);
    }

    /// <summary>Hooked to UiBuilder.Draw: the RealDebuffs renderer, and the bone trace.</summary>
    public void DrawOverlay()
    {
        try
        {
            var viewport = ImGui.GetMainViewport();
            Vector2 size = viewport.Size;
            if (size.X <= 1f || size.Y <= 1f)
                return;

            float now = (float)_clock();
            float dt = Math.Clamp(now - _lastDraw, 1f / 240f, 0.1f);
            _lastDraw = now;

            bool havePrj = false;
            float focalPx = 0f;
            if ((_overlay.ShowWorld || _showTrace) && _active)
            {
                havePrj = CollisionProbe.TryCaptureOverlayProjection(out _vp, out Matrix4x4 projection, out _projStatus);
                if (havePrj)
                {
                    _viewportPos = viewport.Pos; _viewportSize = size;
                    focalPx = projection.M22 * size.Y * 0.5f;   // row-vector D3D projection: M22 is cot(fovY / 2)
                }
            }

            _overlay.Tint = _tintOn ? new Vector4(_tintR, _tintG, _tintB, 1f) : null;
            ImDrawListPtr dl = ImGui.GetBackgroundDrawList();
            bool meshDrawn = false;
            if (_litMesh && _mesh != null && _active && _overlay.ShowWorld && _rig.Reveal > 0.01f)
            {
                _rig.SampleEven(_meshPts, _rig.Reveal);
                // thicken in as it rises, as the native-model path does
                meshDrawn = _mesh.TryDraw(_meshPts, _overlay.BaseRadius * Smooth(_rig.Reveal / 0.4f), _seed, now);
            }
            _overlay.Draw(dl, size, now, dt, _active && !meshDrawn ? _rig : null, havePrj ? _projectFn : null, focalPx);
            if (_showTrace && havePrj && _active)
                DrawTrace(dl);
        }
        catch (Exception ex)
        {
            _lastFault = ex.GetType().Name + ": " + ex.Message;
            if (!_loggedDrawFault)
            {
                _loggedDrawFault = true;   // once: a per-frame log line would bury everything else
                _log.Warning(ex, "FPSBooster: Tentacle Lab overlay failed (further failures are not logged).");
            }
        }
    }

    /// <summary>The 16 positions the bones are driven to, projected: lay them over the native model to see whether the two agree.</summary>
    void DrawTrace(ImDrawListPtr dl)
    {
        _rig.SampleEven(_worldPts, _rig.Reveal);
        uint line = ImGui.ColorConvertFloat4ToU32(new Vector4(0.25f, 0.9f, 1f, 0.9f));
        uint root = ImGui.ColorConvertFloat4ToU32(new Vector4(0.3f, 1f, 0.3f, 1f));
        uint tip = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.35f, 0.3f, 1f));
        uint grip = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.85f, 0.2f, 1f));

        Vector2 previous = default;
        bool havePrevious = false;
        for (int i = 0; i < Bones; i++)
        {
            if (!ProjectToScreen(_worldPts[i], out Vector2 s, out _))
            {
                havePrevious = false;
                continue;
            }

            if (havePrevious)
                dl.AddLine(previous, s, line, 1.6f);
            dl.AddCircleFilled(s, i == 0 || i == Bones - 1 ? 4.5f : 2.5f, i == 0 ? root : i == Bones - 1 ? tip : line);
            previous = s;
            havePrevious = true;
        }

        if (_rig.CurrentMode is TentacleRig3D.Mode.Reach or TentacleRig3D.Mode.Grip
            && ProjectToScreen(_rig.GripPoint, out Vector2 g, out _))
        {
            dl.AddCircleFilled(g, 5f, grip);
            dl.AddText(g + new Vector2(8f, -8f), grip, _rig.CurrentMode.ToString().ToLowerInvariant());
        }

        if (ProjectToScreen(_anchor, out Vector2 a, out _))
            dl.AddText(a + new Vector2(8f, 6f), root, "anchor");
    }

    // ---- UI -----------------------------------------------------------------------------------------------------

    public void Draw()
    {
        ImGui.TextWrapped("One 3D tentacle rig, shown two ways on identical motion: through RealDebuffs' own tentacle renderer (an overlay), and as the pose of the native model, which the game's renderer draws. RealDebuffs' code here is a vendored copy; this tab changes nothing in RealDebuffs.");
        ImGui.Separator();

        DrawRigControls();
        ImGui.Separator();
        DrawOverlayControls();
        ImGui.Separator();
        DrawNativeControls();
        ImGui.Separator();
        DrawStatus();
    }

    void DrawRigControls()
    {
        ImGui.Text("Tentacle");
        ImGui.Checkbox("Reach for the ground and grip it (uses collision sampling)", ref _allowGrip);
        ImGui.SliderFloat("Curiosity about you", ref _interest, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Rise time", ref _grow, 0.3f, 4f, "%.1f s");
        ImGui.SliderFloat("Distance in front of you", ref _forwardOffset, 0.8f, 6f, "%.1f yalms");
        ImGui.Checkbox("Plant the root on the ground under that point", ref _snapGround);

        ImGui.Checkbox("Match the native model's own length when it is driving", ref _matchModelLength);
        if (_matchModelLength && _driveNative && _solver.HasRest)
            ImGui.SliderFloat("Length vs the model's rest length", ref _lengthScale, 0.5f, 3f, "%.2fx");
        else
            ImGui.SliderFloat("Length", ref _length, 0.6f, 4f, "%.2f yalms");

        if (ImGui.Button("Restart (same seed)")) _restartRequested = true;
        ImGui.SameLine();
        if (ImGui.Button("New tentacle"))
        {
            _seed = Environment.TickCount;
            _restartRequested = true;
        }
    }

    void DrawOverlayControls()
    {
        ImGui.Text("RealDebuffs renderer (overlay)");
        ImGui.Checkbox("World tentacle: the rig above, projected through the game camera", ref _overlay.ShowWorld);
        if (_mesh != null && _overlay.ShowWorld)
        {
            ImGui.Checkbox("Draw it as a lit 3D mesh with shadows and scene occlusion (instead of the 2D strokes)", ref _litMesh);
            if (_litMesh)
            {
                _mesh.DrawSettings();
                ImGui.TextDisabled(_mesh.Status);
            }
        }
        ImGui.Checkbox("Reference: RealDebuffs' Disease effect as shipped (six tentacles from the screen edges)", ref _overlay.ShowClassic);
        if (_overlay.ShowClassic)
        {
            ImGui.SameLine();
            if (ImGui.Button("Restart##classic")) _overlay.RestartClassic();
        }

        ImGui.SliderFloat("Opacity", ref _overlay.Opacity, 0.1f, 1f, "%.2f");
        ImGui.SliderFloat("World tentacle root radius", ref _overlay.BaseRadius, 0.02f, 0.3f, "%.3f yalms");
        ImGui.Checkbox("Flat-cut root instead of a rounded cap", ref _overlay.FlushRoot);
        ImGui.Checkbox("Tint", ref _tintOn);
        if (_tintOn)
        {
            ImGui.SliderFloat("Tint red", ref _tintR, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Tint green", ref _tintG, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Tint blue", ref _tintB, 0f, 1f, "%.2f");
        }

        if (!string.IsNullOrEmpty(_overlay.Fault))
        {
            ImGui.TextColored(new Vector4(1f, .45f, .35f, 1f), "The renderer faulted and switched itself off: " + _overlay.Fault);
            if (ImGui.Button("Clear fault")) _overlay.ClearFault();
        }
    }

    void DrawNativeControls()
    {
        ImGui.Text("Native model (drawn by the game's renderer)");
        bool hasProbe = _probe != null;
        ImGui.BeginDisabled(!hasProbe);

        bool spawned = hasProbe && _probe!.IsSpawned;
        if (!spawned)
        {
            if (ImGui.Button("Spawn the native test model", new Vector2(220f, 0f)))
                _probe!.RequestSpawn();
            ImGui.SameLine();
            ImGui.TextDisabled("(same as the Native Models tab; needs Penumbra and the local assets)");
        }
        else
        {
            if (ImGui.Button("Remove the native test model", new Vector2(220f, 0f)))
                _probe!.RequestRemove();
        }

        bool before = _driveNative;
        ImGui.Checkbox("Drive the native model with this tentacle", ref _driveNative);
        if (_driveNative != before && _probe != null)
            _probe.Driver = _driveNative ? this : null;

        ImGui.SliderFloat("Native thickness", ref _nativeThickness, 0.2f, 3f, "%.2fx");
        ImGui.SliderFloat("Native roll about its axis", ref _nativeRoll, -3.14f, 3.14f, "%.2f rad");
        ImGui.Checkbox("Trace the driven bone positions over the screen (cyan line; green = root, red = tip)", ref _showTrace);
        ImGui.Checkbox("Debug: flip the sign of the model's yaw when converting world to model space", ref _flipYaw);
        ImGui.EndDisabled();

        ImGui.TextWrapped("With both on, the overlay tentacle should lie along the native model. If the trace is mirrored or offset from the model, flip the yaw switch; if it is along the model but the mesh is stretched or thin, adjust length and thickness. That comparison is the main thing this tab is for.");
    }

    void DrawStatus()
    {
        ImGui.Text("Status");
        ImGui.TextDisabled(_active
            ? $"Rig: {_rig.CurrentMode}, age {_rig.Age:F1} s, risen {_rig.Reveal * 100f:F0}%, tension {_rig.Tension:F2}, length {_rig.Length:F2} yalms"
            : "Rig idle: switch on the world tentacle, the native driver or the trace (and be logged in).");
        ImGui.TextDisabled($"Overlay: {_overlay.LastStrokeCount} strokes, {_overlay.LastParticleCount} particles, renderer {_overlay.LastRenderMs:F2} ms, {(_overlay.LastWorldVisible ? "world tentacle on screen" : "world tentacle not drawn")}, path {_overlay.LastPathPoints} points, root {_overlay.LastWidthPx:F0} px wide");
        ImGui.TextDisabled("Camera: " + _projStatus);
        if (_probe != null)
            ImGui.TextDisabled($"Native: spawned={_probe.IsSpawned}, skeleton resolved={_probe.HasResolvedSkeleton}, driven={(ReferenceEquals(_probe.Driver, this))}, bone axis={(_solver.HasRest ? DescribeAxes() : "n/a")}, rest curvature={(_solver.HasRest ? (_solver.RestCurvature * 100f).ToString("F1") + "%" : "n/a")}");
        if (!string.IsNullOrEmpty(_lastFault))
            ImGui.TextColored(new Vector4(1f, .55f, .35f, 1f), _lastFault);
        if (TentacleOverlay.Faults > 0)
            ImGui.TextColored(new Vector4(1f, .75f, .35f, 1f), $"Renderer contained {TentacleOverlay.Faults} material fault(s); {TentacleOverlay.Quarantined} quarantined.");

        if (ImGui.Button("Copy Tentacle Lab report"))
            ImGui.SetClipboardText(BuildReport());
    }

    string DescribeAxes()
    {
        var axes = _solver.AlongAxes;
        return (_solver.AlongAxisConsistent ? "local " : "mixed, first bone local ") + "XYZ"[axes[0]];
    }

    public string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FPSBooster Tentacle Lab");
        sb.AppendLine($"Rig active={_active}, mode={_rig.CurrentMode}, age={_rig.Age:F2}s, reveal={_rig.Reveal:F3}, tension={_rig.Tension:F2}, length={_rig.Length:F3}, seed={_seed}");
        sb.AppendLine($"Anchor={Vec(_anchor)}, yaw={_yaw:F3}, floorY={_floorY:F2}, rootWorld={Vec(_rootWorld)}, flipYaw={_flipYaw}");
        sb.AppendLine($"Overlay: world={_overlay.ShowWorld}, classic={_overlay.ShowClassic}, strokes={_overlay.LastStrokeCount}, particles={_overlay.LastParticleCount}, renderMs={_overlay.LastRenderMs:F2}, worldVisible={_overlay.LastWorldVisible}, pathPoints={_overlay.LastPathPoints}, reveal(screen)={_overlay.LastReveal:F3}, rootWidthPx={_overlay.LastWidthPx:F1}, pathLengthPx={_overlay.LastPathLengthPx:F0}");
        sb.AppendLine($"Overlay fault: {(_overlay.Fault ?? "none")}; renderer faults={TentacleOverlay.Faults}, quarantined={TentacleOverlay.Quarantined}; lab fault: {(_lastFault.Length == 0 ? "none" : _lastFault)}");
        sb.AppendLine("Camera: " + _projStatus);
        sb.AppendLine($"Lit mesh: enabled={_litMesh}, {_mesh?.Status ?? "not available"}");
        sb.AppendLine($"Native: driveRequested={_driveNative}, spawned={_probe?.IsSpawned}, skeleton={_probe?.HasResolvedSkeleton}, restVersion={_restVersion}, solverHasRest={_solver.HasRest}");
        if (_solver.HasRest)
        {
            sb.AppendLine($"  rest length={_solver.RestLength:F4}, curvature={_solver.RestCurvature * 100f:F2}%, alongAxisConsistent={_solver.AlongAxisConsistent}, alongAxes={string.Join("", Array.ConvertAll(_solver.AlongAxes.ToArray(), a => "XYZ"[a]))}");
            sb.AppendLine($"  rest bone0={Vec(_solver.RestPosition(0))}, bone15={Vec(_solver.RestPosition(Bones - 1))}, thickness={_nativeThickness:F2}x, roll={_nativeRoll:F2}");
        }
        return sb.ToString();
    }

    static string Vec(Vector3 v) => $"({v.X:F2}, {v.Y:F2}, {v.Z:F2})";

    static float Smooth(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }
}
