using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Vortice.Direct3D11;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using FfxivVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

namespace FPSBooster;

/// <summary>
/// Local-only procedural tentacle test. Four roots are sampled once in world space; each Verlet
/// centerline drives a generated 3D tube/sucker mesh, drawn with the render camera of the frame on screen
/// and depth-tested against FFXIV's reversed-Z scene depth (see <see cref="TentacleGpuRenderer"/>).
/// </summary>
public sealed unsafe class TentacleGrabLab : IDisposable
{
    private const int TentacleCount = 4;
    private const int CenterlineNodes = GrabTentacleDriver.CenterlineNodes;

    private readonly IObjectTable _objects;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly LiquidLab _liquid;
    private readonly SceneDepthCaptureProbe _sceneDepth;
    private readonly FluidSimulationProbe _fluid;
    private readonly LiquidLabDepthRenderer _depthRenderer;
    private readonly TentacleGrabMeshRenderer _meshRenderer = new();
    private readonly TentacleGpuRenderer _gpu = new();
    private bool _useGpuRenderer = true;
    private bool _gpuFailed;
    private string _gpuError = string.Empty;
    private bool _useControlCamera;
    private float _cameraDragPeak;
    private double _cameraDragPeakAt;
    private TentacleSceneLight _light = TentacleSceneLight.Default;
    private readonly TentacleMovementInputLock _movementInputLock;
    private readonly TentacleVisualLimbPose _visualLimbPose;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly GrabTentacleDriver[] _drivers = new GrabTentacleDriver[TentacleCount];
    private readonly List<LivePoseBoneChoice> _boneChoices = new();
    private readonly List<RuntimeLimbTarget> _limbTargets = new();
    private readonly int[] _assignedLimbTargets = { -1, -1, -1, -1 };
    private bool[] _claimedLimbTargets = Array.Empty<bool>();
    private float _rootRadius = 2.0f;
    private float _activationRadius = 2.8f;
    private float _releaseDistance = 5.0f;
    private float _coilRadius = 0.040f;
    private float _baseRadius = 0.065f;
    private bool _forceWalkWhileHeld = true;
    private bool _lockMovementWhenAllFourHeld = true;
    private bool _visualLiftWhenAllFourHeld = true;
    private float _visualLiftHeight = 0.80f;
    private bool _pullLimbsVisually = true;
    private float _visualLimbPullDistance = 0.48f;
    // Whole-body suspension (controller -> body solver -> retargeter, running in the render hook).
    private bool _suspensionMode = true;
    private readonly HoldConfig _holdConfig = new();
    private readonly TentacleSuspensionSettings _bodySettings = new();
    private LegConvention _legConvention = LegConvention.Auto;
    private bool _useSkinWrap = true;
    private float _skinGirth = 1f, _skinEmbed = 0.22f, _skinTurns = 1.25f, _skinStart = 0.26f, _skinEnd = 0.90f;
    private bool _scaleInputByHolds;
    private readonly LimbSkinProfile _forearmProfile = LimbSkinProfile.Forearm();
    private readonly LimbSkinProfile _shinProfile = LimbSkinProfile.Shin();
    private bool _allFourHeld;
    private float _visualLiftProgress;
    private bool _visualLiftApplied;
    private nint _visualLiftDrawObjectAddress;
    private FfxivVector3 _visualLiftBaseDrawOffset;
    private string _restraintStatus = "Waiting for all four tentacles to hold distinct limb targets.";
    private string _visualLiftStatus = "Visual lift is inactive; player world position and collision are untouched.";
    private bool _boneScanAttempted;
    private double _lastBoneScanTime;
    private bool _running;
    private bool _walkOverrideActive;
    private bool _walkStateBeforeOverride;
    private nint _playerAddress;
    private float _lastUpdate;
    private int _lastMeshTriangles;
    private string _boneStatus = "Scan the local skeleton to discover forearms and shins automatically.";
    private string _status = "Stopped. Roots are captured at spawn and remain fixed in world space.";
    private string _renderStatus = "Prepare the GPU renderer and scene-depth capture to display the procedural mesh.";
    private string _lastWalkStatus = "Walk override is inactive.";
    private bool _loggedRenderFault;
    private bool _disposed;

    public bool IsRunning => _running;
    public string Status => _status;

    public TentacleGrabLab(
        IObjectTable objects,
        IFramework framework,
        IPluginLog log,
        LiquidLab liquid,
        SceneDepthCaptureProbe sceneDepth,
        FluidSimulationProbe fluid,
        IGameInteropProvider interop,
        ISigScanner sigScanner)
    {
        _objects = objects;
        _framework = framework;
        _log = log;
        _liquid = liquid;
        _sceneDepth = sceneDepth;
        _fluid = fluid;
        _depthRenderer = new LiquidLabDepthRenderer(fluid);
        _movementInputLock = new TentacleMovementInputLock(interop, sigScanner, log);
        _visualLimbPose = new TentacleVisualLimbPose(objects, interop, sigScanner, log);

        for (int i = 0; i < TentacleCount; i++)
            _drivers[i] = new GrabTentacleDriver();

        _framework.Update += OnFrameworkUpdate;
    }

    public void Draw()
    {
        if (!_running && (!_boneScanAttempted
            || (_limbTargets.Count == 0 && _clock.Elapsed.TotalSeconds - _lastBoneScanTime > 2.0)))
            RefreshBoneChoices();

        ImGui.TextWrapped("Four procedural 3D tentacles with fixed world-space roots. Their generated tube meshes have two raised rows of suction cups, a ribbed dorsal surface, and a tapered green body. Each mesh is projected from world coordinates and composited against FFXIV scene depth, so foreground geometry can hide it.");
        ImGui.Separator();
        DrawRenderingSettings();

        ImGui.Separator();
        ImGui.Text("Automatic forearm / shin detection");
        ImGui.BeginDisabled(_running);
        if (ImGui.Button("Scan local-player skeleton"))
            RefreshBoneChoices();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled($"{_boneChoices.Count} bones · {_limbTargets.Count}/4 eligible targets");
        ImGui.TextWrapped("Only the four first-pass grab regions are eligible: left/right forearms and left/right shins. Upper arms and thighs are intentionally excluded until a more capable skin/wrap solver is available. Each tentacle claims the nearest available eligible segment.");
        ImGui.TextDisabled("Eligible targets: " + (_limbTargets.Count == 0 ? "none yet" : string.Join(" · ", _limbTargets.ConvertAll(t => t.Definition.Label))));
        ImGui.TextDisabled("Target discovery and LivePose sampling remain read-only. The optional render-only IK layer below can pose the local character's arms/legs after animation, without changing player world position or physics.");
        ImGui.TextWrapped(_boneStatus);

        ImGui.Separator();
        ImGui.Text("Visual limb pull (experimental)");
        ImGui.Checkbox("Pull held forearms and shins toward their tentacle coils", ref _pullLimbsVisually);
        ImGui.SliderFloat("Maximum visual limb pull toward coil", ref _visualLimbPullDistance, 0.08f, 0.75f, "%.2f yalms");
        ImGui.TextWrapped("Uses a SlappyGrabby-style post-animation Havok pose edit: arms get a j_sako clavicle assist (up to 22°), then full geometric upper-arm/forearm IK; shins use upper-leg/calf IK. The solver aligns the elbow/knee hinge from the skeleton reference pose, keeps its bend side stable between frames, and clamps the interior joint angle (elbows 78–168°, knees 100–172°) so joints cannot collapse while segment rotations still reach the solved geometry. The hand/foot moves up to 82% of the current coil gap, capped by the slider. Pull eases in while held and eases back on release. This changes the local model-space pose only; it does not move GameObject.Position or change movement, hitbox, collision, velocity, or physics. Other plugins that edit the same skeleton pose may conflict.");
        ImGui.TextWrapped("Pose status: " + _visualLimbPose.Status);
        ImGui.TextWrapped("Baseline sampling: " + _visualLimbPose.BaselinePoseStatus);

        ImGui.Separator();
        ImGui.Text("Whole-body suspension (replaces the limb-only IK above)");
        ImGui.Checkbox("Solve the whole body: pull, lift, hang or pin the player by the held limbs", ref _suspensionMode);
        ImGui.TextWrapped("Runs in the post-animation hook: an 18-segment ragdoll with joint ranges and muscles pins each held wrist or ankle to the point its tentacle is holding. Face, hair, ears and hat skeletons are carried with the head. Holds on one limb tug it; once enough limbs are gripped the player is lifted, or dragged down onto their back. Needs the pose hook above. The old DrawOffset lift is unused in this mode.");
        if (_suspensionMode)
        {
            int minSuspend = _holdConfig.MinLimbsToSuspend, minHalt = _holdConfig.MinLimbsToHalt;
            ImGui.SliderInt("Limbs needed to lift the player##susp", ref minSuspend, 1, 4);
            ImGui.SliderInt("Limbs needed to stop movement##susp", ref minHalt, 1, 4);
            _holdConfig.MinLimbsToSuspend = minSuspend;
            _holdConfig.MinLimbsToHalt = minHalt;
            ImGui.Checkbox("Allow lifting / pinning##susp", ref _holdConfig.EnableSuspension);
            int style = (int)_holdConfig.Style;
            ImGui.RadioButton("Lift and hang##susp", ref style, (int)HoldStyle.Suspend);
            ImGui.SameLine();
            ImGui.RadioButton("Pull down and pin to the ground##susp", ref style, (int)HoldStyle.PinToGround);
            _holdConfig.Style = (HoldStyle)style;
            ImGui.SliderFloat("Height of the lowest body part above the ground##susp", ref _holdConfig.LiftHeight, 0.0f, 1.6f, "%.2f yalms");
            ImGui.SliderFloat("Lift duration##susp", ref _holdConfig.LiftSeconds, 0.8f, 8f, "%.1f s");
            ImGui.SliderFloat("Grip tightening time##susp", ref _holdConfig.GripSeconds, 0.1f, 1.5f, "%.2f s");
            ImGui.SliderFloat("Pre-lift tug toward the tentacle##susp", ref _holdConfig.TugDistance, 0f, 0.8f, "%.2f yalms");
            ImGui.SliderFloat("Limb splay when several are held##susp", ref _holdConfig.Splay, 0f, 1.5f, "%.2f");
            ImGui.SliderFloat("Pose variety##susp", ref _holdConfig.PoseVariety, 0f, 1f, "%.2f");
            ImGui.TextDisabled("0 = always the same pose. Higher rolls a different one for every lift: hanging upright, tilted back onto the back, forward onto the tummy, inverted or on a side, with varied spread, facing and height. Needs three or more limbs held to tilt; with fewer, gravity decides the orientation and only the spread varies.");
            ImGui.InputInt("Pose seed (0 = random every time)##susp", ref _holdConfig.PoseSeed);
            if (ImGui.Button("Roll a new pose now##susp")) _holdConfig.RerollRequest++;
            ImGui.SliderFloat("Slowdown per gripped limb##susp", ref _holdConfig.SlowPerLimb, 0f, 0.5f, "%.2f");
            ImGui.Checkbox("Experimental: also scale movement input by that slowdown##susp", ref _scaleInputByHolds);
            ImGui.TextDisabled("Walking is already forced while held; scaling input only helps if the game turns reduced stick/key magnitude into reduced speed (unverified).");
            ImGui.SliderFloat("Muscle strength##susp", ref _bodySettings.Muscle, 0.2f, 2.5f, "×%.2f");
            ImGui.SliderFloat("Struggle##susp", ref _bodySettings.Struggle, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Gravity##susp", ref _bodySettings.Gravity, 1f, 20f, "%.1f");
            ImGui.SliderFloat("Torso limpness##susp", ref _bodySettings.LimpTorso, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Head limpness##susp", ref _bodySettings.LimpHead, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Arm limpness##susp", ref _bodySettings.LimpArms, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Leg limpness##susp", ref _bodySettings.LimpLegs, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Foot limpness##susp", ref _bodySettings.LimpFeet, 0f, 1f, "%.2f");
            ImGui.SliderFloat("Swing damping (torso)##susp", ref _bodySettings.DampTorso, 0.2f, 8f, "%.1f /s");
            ImGui.SliderFloat("Swing damping (limbs)##susp", ref _bodySettings.DampLimbs, 0.2f, 8f, "%.1f /s");
            ImGui.Checkbox("Collide with the ground plane under the player##susp", ref _bodySettings.Floor);
            ImGui.TextDisabled("Limpness: 0 = muscles hold the animated pose, 1 = nearly dead weight. Muscle strength scales every joint; Struggle adds bursts of effort against the hold.");
            int legs = (int)_legConvention;
            ImGui.Text("Leg bones");
            ImGui.RadioButton("Auto-detect##legs", ref legs, (int)LegConvention.Auto);
            ImGui.RadioButton("hip a, knee b, ankle c, toe d##legs", ref legs, (int)LegConvention.KneeIsB);
            ImGui.RadioButton("hip a, knee b, (c = calf helper) ankle d, toe e##legs", ref legs, (int)LegConvention.KneeIsBAnkleIsD);
            ImGui.RadioButton("hip a, knee c, ankle d, toe e (the old chain)##legs", ref legs, (int)LegConvention.KneeIsC);
            _legConvention = (LegConvention)legs;
            ImGui.TextDisabled("Auto tries each layout in turn and keeps the first whose measured thigh/shin/foot lengths look like a leg and whose bones form a real parent chain. On a Rue+ skeleton c to d measures a full shin (0.41), so c sits at the knee and d is the ankle. The report prints the choice and the lengths.");
            var hold = _visualLimbPose.GetHoldStatus();
            if (hold == null) ImGui.TextWrapped("Rig: waiting for the first render frame.");
            else if (hold.RigOk) ImGui.TextWrapped("Rig: OK · " + hold.Rig);
            else ImGui.TextWrapped("Rig: NOT RESOLVED, so the legacy limb-only IK is in use. " + hold.Detail);
            if (hold is { RigOk: true }) ImGui.TextWrapped("Suspension: " + hold.Detail);
        }

        ImGui.Separator();
        ImGui.Text("Skin-aware wrap");
        ImGui.Checkbox("Wrap the limb's real, posed surface (tapered elliptical cross-section)##skin", ref _useSkinWrap);
        ImGui.SliderFloat("Limb girth##skin", ref _skinGirth, 0.5f, 2.0f, "×%.2f");
        ImGui.SliderFloat("Press into the skin##skin", ref _skinEmbed, 0f, 0.6f, "%.2f of tube radius");
        ImGui.SliderFloat("Coil turns##skin", ref _skinTurns, 0.6f, 3f, "%.2f");
        ImGui.SliderFloat("Coil starts at##skin", ref _skinStart, 0.05f, 0.6f, "%.2f along the segment");
        ImGui.SliderFloat("Coil ends at##skin", ref _skinEnd, 0.5f, 0.97f, "%.2f along the segment");
        ImGui.TextDisabled("Radii come from segment length (so any race or height fits) and taper along the forearm / bulge at the calf. The tube sits slightly inside the skin; the scene-depth composite hides the buried part, which reads as pressing into flesh. The coil follows the posed limb's own roll and keeps its start angle and winding, so it no longer spins around the limb or flips when the limb inverts. Mesh-measured profiles (parsing the worn .mdl files) are not implemented.");

        ImGui.Separator();
        ImGui.SliderFloat("World root ring radius", ref _rootRadius, 0.8f, 4.0f, "%.2f yalms");
        ImGui.SliderFloat("Reach activation radius", ref _activationRadius, 1.0f, 5.0f, "%.2f yalms");
        ImGui.SliderFloat("Release distance", ref _releaseDistance, 2.0f, 9.0f, "%.2f yalms");
        ImGui.SliderFloat("Estimated limb surface radius (legacy wrap; × girth baseline for skin wrap)", ref _coilRadius, 0.02f, 0.10f, "%.3f yalms");
        ImGui.SliderFloat("Tentacle base radius", ref _baseRadius, 0.03f, 0.14f, "%.3f yalms");
        ImGui.TextDisabled("Wrap centerline radius = estimated limb surface radius + tentacle tube radius. Shins receive an 18% larger surface estimate.");
        ImGui.Checkbox("Force walk while at least one tentacle is holding", ref _forceWalkWhileHeld);
        ImGui.TextDisabled("Walking is forced during partial restraint only; once all four limbs are held, the pre-hold walking state is restored. It is also restored on release, stop, or plugin unload.");

        ImGui.Separator();
        ImGui.Text("All-four restraint and visual suspension");
        ImGui.Checkbox("Suppress normal movement input at the restraint threshold (all four held in legacy mode; see 'Limbs needed to stop movement')", ref _lockMovementWhenAllFourHeld);
        ImGui.TextDisabled("Enabled by default. Ground input filtering zeros normal movement/turn axes only when the game's ordinary-input gates are active; flight filtering zeros its directional/vertical/turn axes. Knockbacks, server corrections, scripted displacement, teleports, and separate action inputs remain untouched. Stop Tentacle Grab for emergency release.");
        ImGui.Checkbox("Visually lift the character when all four tentacles are holding", ref _visualLiftWhenAllFourHeld);
        ImGui.SliderFloat("Visual-only lift height", ref _visualLiftHeight, 0.10f, 1.60f, "%.2f yalms");
        ImGui.TextDisabled("Uses GameObject.SetDrawOffset and restores the captured offset. When movement suppression is enabled, the visual lift waits until its input hooks are confirmed active. GameObject.Position, hitbox, collision, velocity, and player physics are never written. Disable this checkbox or stop the test to lower the rendered model.");
        ImGui.TextWrapped("Restraint: " + _restraintStatus);
        ImGui.TextWrapped("Visual position: " + _visualLiftStatus);
        ImGui.TextDisabled("Movement hook: " + _movementInputLock.Status);

        ImGui.Separator();
        bool canStart = _limbTargets.Count > 0 && CanRender;
        ImGui.BeginDisabled(_running || !canStart);
        if (ImGui.Button("Spawn four procedural depth-aware tentacles", new Vector2(300f, 0f)))
            StartTest();
        ImGui.EndDisabled();
        if (_running)
        {
            ImGui.SameLine();
            if (ImGui.Button("Stop / release all"))
                StopTest("Stopped by user; all procedural tentacles were released.");
        }

        ImGui.Separator();
        ImGui.Text("Status");
        ImGui.TextWrapped(_status);
        int holding = 0, reaching = 0;
        for (int i = 0; i < TentacleCount; i++)
        {
            if (_drivers[i].IsHolding) holding++;
            if (_drivers[i].IsReaching) reaching++;
        }
        ImGui.TextDisabled($"World meshes: {(_running ? TentacleCount : 0)}/{TentacleCount} · reaching: {reaching} · holding: {holding} · mesh triangles: {_lastMeshTriangles:N0}");
        ImGui.TextDisabled(_lastWalkStatus);
        for (int i = 0; i < TentacleCount; i++)
            ImGui.TextDisabled($"Tentacle {i + 1}: {_drivers[i].Status}");
        ImGui.TextDisabled(UsingGpu ? _gpu.Status : _depthRenderer.Status);

        if (ImGui.Button("Copy Tentacle Grab report"))
            ImGui.SetClipboardText(BuildReport());
    }

    private bool UsingGpu => _useGpuRenderer && !_gpuFailed;

    // The GPU renderer reads the game's targets itself. The CPU fallback needs the shared resources and a captured depth.
    private bool CanRender => UsingGpu || (_fluid.IsCreated && _sceneDepth.IsCapturing);

    private void DrawRenderingSettings()
    {
        ImGui.Text("3D rendering");
        if (ImGui.Checkbox("GPU renderer: game lighting, shadows, far cheaper##tgrab", ref _useGpuRenderer))
            _gpuFailed = false;
        if (UsingGpu)
        {
            _gpu.DrawSettings("tgrab");
            ImGui.TextDisabled("Light: " + _light.Description);
        }
        else
        {
            if (_gpuFailed)
            {
                ImGui.TextColored(new Vector4(1f, 0.55f, 0.35f, 1f), "GPU renderer failed, CPU fallback active: " + _gpuError);
                if (ImGui.Button("Retry GPU renderer##tgrab"))
                    _gpuFailed = false;
            }
            DrawCpuPrerequisites();
        }
        ImGui.TextWrapped(_renderStatus);

        ImGui.Checkbox("Use the previous camera matrix (to compare camera drag)##tgrab", ref _useControlCamera);
        ImGui.TextDisabled($"Previous matrix vs render camera: up to {_cameraDragPeak:F1} px apart in the last few seconds (expect 0 with the camera still).");
    }

    private void DrawCpuPrerequisites()
    {
        if (!_fluid.IsCreated)
        {
            if (ImGui.Button("Initialize shared GPU resources"))
            {
                try
                {
                    _fluid.Create();
                    _renderStatus = _fluid.Status;
                }
                catch (Exception ex)
                {
                    _renderStatus = "GPU initialization failed: " + ex.GetBaseException().Message;
                    _log.Warning(ex, "FPSBooster: Tentacle Grab could not initialize its GPU resources.");
                }
            }
            ImGui.SameLine();
            ImGui.TextDisabled("Required for the plugin-owned mesh/depth compositor.");
        }
        else
        {
            ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.45f, 1f), "Shared GPU resources ready");
        }

        if (!_sceneDepth.IsCapturing)
        {
            if (ImGui.Button("Start read-only scene-depth capture"))
            {
                bool started = _sceneDepth.EnsureCaptureStarted();
                _renderStatus = started ? "Scene-depth capture started; waiting for a compatible DSV snapshot." : _sceneDepth.HookStatus + " " + _sceneDepth.Status;
            }
        }
        else
        {
            ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.45f, 1f), "Scene-depth capture active");
        }
        if (!string.IsNullOrWhiteSpace(_fluid.Error))
            ImGui.TextColored(new Vector4(1f, 0.55f, 0.35f, 1f), _fluid.Error);
        ImGui.TextDisabled(_sceneDepth.HookStatus + " · " + _sceneDepth.Status);
    }

    /// <summary>Runs after scene-depth capture and Liquid Lab's own draw hook.</summary>
    public void DrawOverlay()
    {
        if (_disposed || !_running)
            return;

        try
        {
            var viewport = ImGui.GetMainViewport();
            Vector2 viewportPosition = viewport.Pos;
            Vector2 viewportSize = viewport.Size;
            if (viewportSize.X <= 1f || viewportSize.Y <= 1f)
                return;

            // Read here, not at the depth bind: this is the camera of the frame the overlay lands on.
            if (!CollisionProbe.TryCaptureOverlayCamera(out OverlayCamera camera, out string cameraStatus))
            {
                _renderStatus = cameraStatus;
                return;
            }
            MeasureCameraDrag(camera, viewportSize);
            if (_useControlCamera)
                camera = camera.UsingControlMatrix();

            if (UsingGpu)
                DrawGpu(camera, viewportPosition, viewportSize);
            else
                DrawCpu(camera, viewportPosition, viewportSize);
        }
        catch (Exception ex)
        {
            _renderStatus = "Tentacle mesh render failed: " + ex.GetBaseException().Message;
            if (UsingGpu)
            {
                // fall back to the CPU path from the next frame; the UI offers a retry
                _gpuFailed = true;
                _gpuError = ex.GetBaseException().Message;
                _gpu.Dispose();
            }
            if (!_loggedRenderFault)
            {
                _loggedRenderFault = true;
                _log.Warning(ex, "FPSBooster: Tentacle Grab mesh rendering failed (further failures are suppressed until recovery).");
            }
        }
    }

    private void MeasureCameraDrag(in OverlayCamera camera, Vector2 viewportSize)
    {
        double now = _clock.Elapsed.TotalSeconds;
        for (int i = 0; i < TentacleCount; i++)
        {
            if (!_drivers[i].IsEnabled)
                continue;
            float pixels = camera.ControlDisagreementPixels(_drivers[i].Centerline[0], viewportSize);
            if (pixels >= _cameraDragPeak || now - _cameraDragPeakAt > 5.0)
            {
                _cameraDragPeak = pixels;
                _cameraDragPeakAt = now;
            }
            return;
        }
    }

    private void DrawGpu(in OverlayCamera camera, Vector2 viewportPosition, Vector2 viewportSize)
    {
        if (!TentacleGameAccess.TryCapture(out TentacleGameTargets game, out string unavailable))
        {
            _renderStatus = unavailable;
            return;
        }

        _gpu.Begin();
        for (int i = 0; i < TentacleCount; i++)
        {
            GrabTentacleDriver driver = _drivers[i];
            if (driver.IsEnabled)
                _gpu.AddStrand(driver.Centerline, _baseRadius, driver.IsHolding, driver.Phase);
        }

        _light = TentacleSceneLight.Capture();
        if (_gpu.TryRender(camera, _light, game, viewportSize, (float)_clock.Elapsed.TotalSeconds,
                out Vector2 imageMin, out Vector2 imageMax, out Vector2 uvMax))
        {
            ImGui.GetBackgroundDrawList().AddImage(_gpu.TextureId,
                viewportPosition + imageMin, viewportPosition + imageMax, Vector2.Zero, uvMax, 0xFFFFFFFF);
        }
        _renderStatus = "Active · GPU renderer · render-camera matrices · reversed-Z scene occlusion.";
        _loggedRenderFault = false;
    }

    private void DrawCpu(in OverlayCamera camera, Vector2 viewportPosition, Vector2 viewportSize)
    {
        if (!_fluid.IsCreated)
        {
            _renderStatus = "Waiting for shared GPU resources. Initialize them in this tab.";
            return;
        }
        if (!_sceneDepth.IsCapturing)
        {
            _renderStatus = "Scene-depth capture is stopped. Start it in this tab to render the tentacles.";
            return;
        }

        ID3D11ShaderResourceView? depthSrv = null;
        try
        {
            if (!_sceneDepth.TryAcquireSelectedDepthSrv(out depthSrv, out uint depthWidth, out uint depthHeight,
                    out _, out _, out _, out _, out string projectionStatus) || depthSrv == null)
            {
                _renderStatus = "Waiting for a compatible single-sample scene-depth SRV. " + projectionStatus;
                return;
            }

            _depthRenderer.BeginFrame(viewportSize);
            _lastMeshTriangles = 0;
            float now = (float)_clock.Elapsed.TotalSeconds;
            for (int i = 0; i < TentacleCount; i++)
            {
                GrabTentacleDriver driver = _drivers[i];
                if (!driver.IsEnabled)
                    continue;

                _meshRenderer.AddStrand(driver.Centerline, _baseRadius, driver.Phase, now, driver.IsHolding,
                    _depthRenderer, camera.ViewProjection, camera.DepthViewProjection, viewportPosition, viewportSize);
                _lastMeshTriangles += _meshRenderer.LastTriangleCount;
            }

            if (_depthRenderer.TryRender(depthSrv, depthWidth, depthHeight, true, out Vector2 imageMin, out Vector2 imageMax))
            {
                ImGui.GetBackgroundDrawList().AddImage(_depthRenderer.TextureId,
                    viewportPosition + imageMin, viewportPosition + imageMax,
                    Vector2.Zero, _depthRenderer.ImageUvMax, 0xFFFFFFFF);
                _renderStatus = $"Active · CPU fallback · {_lastMeshTriangles:N0} triangles · render-camera matrices · reversed-Z scene occlusion.";
                _loggedRenderFault = false;
            }
            else
            {
                _renderStatus = "Depth-aware mesh compositor did not produce a visible patch. " + _depthRenderer.Status;
            }
        }
        finally
        {
            depthSrv?.Dispose();
        }
    }

    private void RefreshBoneChoices()
    {
        if (_running)
            return;

        _boneScanAttempted = true;
        _lastBoneScanTime = _clock.Elapsed.TotalSeconds;
        _boneChoices.Clear();
        _limbTargets.Clear();
        Array.Fill(_assignedLimbTargets, -1);
        try
        {
            _boneChoices.AddRange(_liquid.GetAvailablePlayerBoneChoices());
            var namedBones = new List<TentacleLimbBone>(_boneChoices.Count);
            foreach (var choice in _boneChoices)
                namedBones.Add(new TentacleLimbBone(choice.PartialIndex, choice.BoneIndex, choice.PoseSlot, choice.Name));

            foreach (var target in TentacleLimbTargetResolver.Discover(namedBones))
                _limbTargets.Add(new RuntimeLimbTarget(target));

            _claimedLimbTargets = new bool[_limbTargets.Count];
            _boneStatus = _limbTargets.Count > 0
                ? $"LivePose map ready. Automatically detected {_limbTargets.Count} forearm/shin targets; upper arms and thighs are excluded."
                : _boneChoices.Count > 0
                    ? "Skeleton loaded, but no recognized forearm/shin bone pairs were found. This character may use a nonstandard or heavily modified skeleton."
                    : "No live character bones are available yet; make sure the local character is fully loaded.";
        }
        catch (Exception ex)
        {
            _boneStatus = "Automatic limb scan failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: Tentacle Grab Lab could not discover body-part targets.");
        }
    }

    private void StartTest()
    {
        if (_disposed || _running || !CanRender)
            return;

        RefreshBoneChoices();
        if (_limbTargets.Count == 0)
        {
            _status = "Cannot spawn: no supported forearm/shin segments were discovered on the local skeleton. Copy the report for the detected bone list.";
            return;
        }

        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0)
        {
            _status = "Cannot spawn: the local player is unavailable.";
            return;
        }

        Vector3 playerPosition = player.Position;
        float playerYaw = player.Rotation;
        if (!IsFinite(playerPosition) || !float.IsFinite(playerYaw))
        {
            _status = "Cannot spawn: the local-player transform is invalid.";
            return;
        }

        _playerAddress = player.Address;
        _allFourHeld = false;
        _visualLiftProgress = 0f;
        _visualLiftApplied = false;
        _visualLiftDrawObjectAddress = 0;
        _visualLiftBaseDrawOffset = default;
        _movementInputLock.SetLocked(false);
        float now = (float)_clock.Elapsed.TotalSeconds;
        for (int i = 0; i < TentacleCount; i++)
        {
            float angle = playerYaw + i * (MathF.Tau / TentacleCount);
            Vector3 outward = new(MathF.Sin(angle), 0f, MathF.Cos(angle));
            Vector3 root = playerPosition + outward * _rootRadius;
            if (CollisionProbe.TrySampleGroundPoint(root, 3f, 9f, 1, out Vector3 ground, out _))
                root = ground;
            else
                root.Y = playerPosition.Y;

            float inwardYaw = MathF.Atan2(playerPosition.X - root.X, playerPosition.Z - root.Z);
            _drivers[i].Start(root, inwardYaw, i * (MathF.Tau / TentacleCount), now);
        }

        Array.Fill(_assignedLimbTargets, -1);
        _running = true;
        _lastUpdate = now;
        _lastMeshTriangles = 0;
        if (_pullLimbsVisually && !_visualLimbPose.EnsureInstalled())
            _boneStatus = "Tentacles are running, but the optional visual limb-pose hook could not be installed: " + _visualLimbPose.Status;
        _status = $"Four procedural tentacles spawned. {_limbTargets.Count} forearm/shin targets were auto-detected; each tentacle acquires a distinct nearby segment. Roots are fixed in world space and meshes use scene depth.";
    }

    private void StopTest(string reason)
    {
        if (!_running)
        {
            _visualLimbPose.ClearRequests();
            _movementInputLock.SetLocked(false);
            RestoreVisualLift();
            RestoreWalkStateSafely();
            _allFourHeld = false;
            _status = reason;
            return;
        }

        _running = false;
        _visualLimbPose.ClearRequests();
        _movementInputLock.SetLocked(false);
        RestoreVisualLift();
        _allFourHeld = false;
        _restraintStatus = "Inactive; Tentacle Grab has stopped.";
        for (int i = 0; i < TentacleCount; i++)
            _drivers[i].Stop();
        RestoreWalkStateSafely();
        _playerAddress = 0;
        Array.Fill(_assignedLimbTargets, -1);
        _lastMeshTriangles = 0;
        _status = reason;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed || !_running) return;

        float now = (float)_clock.Elapsed.TotalSeconds;
        float dt = Math.Clamp(now - _lastUpdate, 0f, 0.1f);
        _lastUpdate = now;

        try
        {
            var player = _objects.LocalPlayer;
            if (player == null || player.Address == 0 || player.Address != _playerAddress)
            {
                StopTest("Local player changed or became unavailable; tentacles and walk override are being released.");
                return;
            }

            // DrawOffset is applied through the character's draw API, never through Position.
            // When movement restraint is requested, wait until both input hooks are actually
            // active before raising the rendered character.
            // (The whole-body suspension path moves the body through the pose itself; the old DrawOffset lift is then unused.)
            bool shouldLift = !_suspensionMode && _visualLiftWhenAllFourHeld && _allFourHeld
                && (!_lockMovementWhenAllFourHeld || _movementInputLock.IsLocked);
            AdvanceVisualLift(player, shouldLift, dt);
            if (!_suspensionMode && _allFourHeld && _visualLiftWhenAllFourHeld
                && _lockMovementWhenAllFourHeld && !_movementInputLock.IsLocked)
                _visualLiftStatus = "Waiting for the movement-input hooks to initialize; the character remains at its normal draw offset.";
            // Install the pose hook before sampling when visual IK is enabled. Its render callback
            // publishes the original animation pose before applying IK; sampling that snapshot
            // prevents the tentacles from following the limbs that they themselves pulled.
            if (_pullLimbsVisually && !_visualLimbPose.IsAvailable)
                _visualLimbPose.EnsureInstalled();
            PublishSuspensionOptions();
            SampleLimbTargets();
            Vector3 playerPosition = player.Position;
            bool anyHolding = false;

            // Preserve targets already being approached/held, then let idle strands claim the
            // nearest unclaimed segment. This prevents all four roots from selecting one wrist.
            Array.Clear(_claimedLimbTargets, 0, _claimedLimbTargets.Length);
            for (int i = 0; i < TentacleCount; i++)
            {
                int assigned = _assignedLimbTargets[i];
                if (_drivers[i].IsEngaged && assigned >= 0 && assigned < _limbTargets.Count
                    && _limbTargets[assigned].IsValid)
                    _claimedLimbTargets[assigned] = true;
            }

            for (int i = 0; i < TentacleCount; i++)
            {
                GrabTentacleDriver driver = _drivers[i];
                int targetIndex = -1;
                if (driver.IsEngaged)
                {
                    int assigned = _assignedLimbTargets[i];
                    if (assigned >= 0 && assigned < _limbTargets.Count && _limbTargets[assigned].IsValid)
                        targetIndex = assigned;
                }
                else if (driver.CanAcquire)
                {
                    float bestDistance = _activationRadius;
                    for (int candidate = 0; candidate < _limbTargets.Count; candidate++)
                    {
                        RuntimeLimbTarget target = _limbTargets[candidate];
                        if (!target.IsValid || _claimedLimbTargets[candidate])
                            continue;

                        Vector3 midpoint = (target.ProximalWorld + target.DistalWorld) * 0.5f;
                        float distance = driver.DistanceToAnchor(midpoint);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            targetIndex = candidate;
                        }
                    }

                    if (targetIndex >= 0)
                    {
                        _assignedLimbTargets[i] = targetIndex;
                        _claimedLimbTargets[targetIndex] = true;
                    }
                }

                bool hasTarget = targetIndex >= 0;
                Vector3 proximal = hasTarget ? _limbTargets[targetIndex].ProximalWorld : default;
                Vector3 distal = hasTarget ? _limbTargets[targetIndex].DistalWorld : default;
                float limbSurfaceRadius = _coilRadius;
                if (hasTarget && _limbTargets[targetIndex].Definition.Label.Contains("shin", StringComparison.OrdinalIgnoreCase))
                    limbSurfaceRadius *= 1.18f;

                bool skinWrap = hasTarget && _useSkinWrap && _limbTargets[targetIndex].HasFront;
                if (skinWrap)
                {
                    bool shin = _limbTargets[targetIndex].Definition.Label.Contains("shin", StringComparison.OrdinalIgnoreCase);
                    var skin = new SkinWrapSettings
                    {
                        Embed = _skinEmbed, Turns = _skinTurns, StartT = _skinStart, EndT = _skinEnd, Girth = _skinGirth * (_coilRadius / 0.040f),
                        PhaseRate = 2.0f,
                    };
                    driver.SetSkin(_limbTargets[targetIndex].Front, shin ? _shinProfile : _forearmProfile, skin);
                }
                else driver.SetSkin(default, null, default);

                driver.Step(dt, now, playerPosition, hasTarget, proximal, distal,
                    _activationRadius, _releaseDistance, limbSurfaceRadius, _baseRadius);

                if (!driver.IsEngaged)
                    _assignedLimbTargets[i] = -1;
                anyHolding |= driver.IsHolding;
            }

            int validHeldTargets = 0;
            for (int i = 0; i < TentacleCount; i++)
            {
                int assigned = _assignedLimbTargets[i];
                if (_drivers[i].IsHolding && assigned >= 0 && assigned < _limbTargets.Count
                    && _limbTargets[assigned].IsValid)
                    validHeldTargets++;
            }

            _allFourHeld = validHeldTargets == TentacleCount;

            TentacleVisualLimbPose.HoldStatus? hold = _suspensionMode ? _visualLimbPose.GetHoldStatus() : null;
            if (hold is { RigOk: true })
            {
                // The controller in the render hook decides the restraint: slow per gripped limb, stopped at the threshold or when lifted.
                bool locked = hold.MovementLocked;
                if (_forceWalkWhileHeld && anyHolding && !locked) ForceWalkState();
                else RestoreWalkState();
                if (_lockMovementWhenAllFourHeld) _movementInputLock.SetLocked(locked);
                else _movementInputLock.SetLocked(false);
                _movementInputLock.SetInputScale(_scaleInputByHolds && !locked ? hold.SpeedScale : 1f);
                _restraintStatus = $"{hold.Phase}: {hold.Gripped} gripped · lift {hold.Lift:P0} · limp {hold.Limp:P0} · speed ×{hold.SpeedScale:F2}"
                    + (locked ? " · movement stopped" : string.Empty);
            }
            else
            {
            _movementInputLock.SetInputScale(1f);
            // Keep the existing walk-while-grabbed behavior during partial restraint, but stop
            // forcing the walking flag once all four limbs are held and the full restraint begins.
            if (_forceWalkWhileHeld && anyHolding && !_allFourHeld)
                ForceWalkState();
            else
                RestoreWalkState();

            if (_allFourHeld)
            {
                if (_lockMovementWhenAllFourHeld)
                {
                    bool locked = _movementInputLock.SetLocked(true);
                    _restraintStatus = locked
                        ? "All four distinct limb targets are held; normal movement input is suppressed."
                        : "All four targets are held, but movement suppression is unavailable. Visual lift is waiting too; see hook status and stop the test if needed.";
                }
                else
                {
                    _movementInputLock.SetLocked(false);
                    _restraintStatus = "All four distinct limb targets are held; movement suppression is opt-in and currently disabled.";
                }
            }
            else
            {
                _movementInputLock.SetLocked(false);
                _restraintStatus = $"Waiting for four valid holds ({validHeldTargets}/4 currently holding).";
            }
            }

            PublishVisualLimbRequests();
        }
        catch (Exception ex)
        {
            StopTest("Tentacle Grab update failed; all strands were released. " + ex.GetBaseException().Message);
            _log.Warning(ex, "FPSBooster: Tentacle Grab Lab update failed; the test was stopped for safety.");
        }
    }

    private void PublishSuspensionOptions()
    {
        // Fresh clones every frame: the render thread keeps the reference it read and never sees a half-edited set.
        _visualLimbPose.SetSuspensionOptions(new TentacleVisualLimbPose.SuspensionOptions
        {
            Enabled = _suspensionMode && _pullLimbsVisually,
            Hold = _holdConfig.Clone(),
            Solver = _bodySettings.Clone(),
            Legs = _legConvention,
        });
    }

    private void PublishVisualLimbRequests()
    {
        _visualLimbPose.PullDistance = _visualLimbPullDistance;
        var requests = new TentacleVisualLimbPose.PoseRequest[4];
        if (_running && _pullLimbsVisually)
        {
            for (int tentacle = 0; tentacle < TentacleCount; tentacle++)
            {
                if (!_drivers[tentacle].IsHolding)
                    continue;

                int targetIndex = _assignedLimbTargets[tentacle];
                if (targetIndex < 0 || targetIndex >= _limbTargets.Count || targetIndex >= requests.Length)
                    continue;

                string label = _limbTargets[targetIndex].Definition.Label;
                bool isForearm = label.Contains("forearm", StringComparison.OrdinalIgnoreCase);
                bool isLeft = label.StartsWith("Left", StringComparison.OrdinalIgnoreCase);
                requests[targetIndex] = new TentacleVisualLimbPose.PoseRequest(
                    true, isForearm, isLeft,
                    _suspensionMode ? new Vector3(float.NaN) : _drivers[tentacle].GetVisualPullTarget(
                        _limbTargets[targetIndex].ProximalWorld, _limbTargets[targetIndex].DistalWorld),
                    _drivers[tentacle].RootWorld);
            }
        }

        if (_running && _pullLimbsVisually && !_visualLimbPose.IsAvailable)
            _visualLimbPose.EnsureInstalled();
        _visualLimbPose.SetRequests(requests);
    }

    private void SampleLimbTargets()
    {
        int valid = 0;
        foreach (RuntimeLimbTarget target in _limbTargets)
        {
            bool isForearm = target.Definition.Label.Contains("forearm", StringComparison.OrdinalIgnoreCase);
            bool isLeft = target.Definition.Label.StartsWith("Left", StringComparison.OrdinalIgnoreCase);
            bool hasStart;
            bool hasEnd;
            string startStatus;
            string endStatus;

            target.HasFront = false;
            if (_suspensionMode && _visualLimbPose.IsAvailable && _visualLimbPose.GetHoldStatus() is not { RigOk: false })
            {
                // Whole-body mode: wrap the limb as it is actually posed this frame (after our own changes), with its true roll.
                hasStart = _visualLimbPose.TryGetPosedLimb(_playerAddress, isForearm, isLeft, out WrapLimb posed, out string posedStatus);
                hasEnd = hasStart;
                startStatus = endStatus = posedStatus;
                if (hasStart)
                {
                    target.ProximalWorld = posed.Start;
                    target.DistalWorld = posed.End;
                    target.Front = posed.Front;
                    target.HasFront = true;
                }
            }
            else if (_visualLimbPose.IsAvailable)
            {
                // Once the IK hook is active, never sample LivePose's post-IK result. The hook
                // exposes a fresh snapshot captured after restoring our prior writes and before
                // applying this frame's new IK, so tentacle geometry and IK targets share the
                // same independent animation-pose source.
                hasStart = _visualLimbPose.TryGetUnmodifiedLimbWorldPositions(_playerAddress,
                    isForearm, isLeft, out target.ProximalWorld, out target.DistalWorld, out string baselineStatus);
                hasEnd = hasStart;
                startStatus = baselineStatus;
                endStatus = baselineStatus;
            }
            else
            {
                // If the post-animation hook could not be installed, no visual IK writes are
                // possible; the normal read-only LivePose path remains safe as a fallback.
                hasStart = _liquid.TryGetPlayerBoneWorldPosition(ToLivePoseChoice(target.Definition.Proximal),
                    out target.ProximalWorld, out startStatus);
                hasEnd = _liquid.TryGetPlayerBoneWorldPosition(ToLivePoseChoice(target.Definition.Distal),
                    out target.DistalWorld, out endStatus);
            }

            target.SegmentLength = 0f;
            target.FailureReason = string.Empty;
            target.IsValid = hasStart && hasEnd;

            if (!hasStart || !hasEnd)
                target.FailureReason = !hasStart ? "base pose: " + startStatus : "base pose: " + endStatus;

            if (target.IsValid)
            {
                target.SegmentLength = Vector3.Distance(target.ProximalWorld, target.DistalWorld);
                target.IsValid = float.IsFinite(target.SegmentLength)
                    && target.SegmentLength >= 0.07f && target.SegmentLength <= 1.35f;
                if (!target.IsValid)
                    target.FailureReason = $"implausible segment length {target.SegmentLength:F3} yalms (expected 0.07–1.35)";
            }

            if (target.IsValid)
                valid++;
        }

        _boneStatus = valid > 0
            ? (_visualLimbPose.IsAvailable
                ? $"Automatic targets live: {valid}/{_limbTargets.Count} detected forearm/shin segments sampled from the unmodified pre-IK animation pose."
                : $"Automatic targets live: {valid}/{_limbTargets.Count} detected forearm/shin segments sampled through read-only LivePose (visual IK hook unavailable/inactive).")
            : "Waiting for a fresh, unmodified animation-pose snapshot or valid read-only LivePose bones.";
    }

    private static LivePoseBoneChoice ToLivePoseChoice(TentacleLimbBone bone)
        => new(bone.PartialIndex, bone.BoneIndex, bone.PoseSlot, bone.Name);

    private sealed class RuntimeLimbTarget
    {
        public TentacleLimbTarget Definition { get; }
        public Vector3 ProximalWorld;
        public Vector3 DistalWorld;
        public Vector3 Front;
        public bool HasFront;
        public bool IsValid;
        public float SegmentLength;
        public string FailureReason = string.Empty;

        public RuntimeLimbTarget(TentacleLimbTarget definition) => Definition = definition;
    }

    private void AdvanceVisualLift(IPlayerCharacter player, bool shouldLift, float dt)
    {
        float duration = shouldLift ? 0.85f : 0.55f;
        float step = Math.Clamp(dt / duration, 0f, 1f);
        _visualLiftProgress = shouldLift
            ? Math.Min(1f, _visualLiftProgress + step)
            : Math.Max(0f, _visualLiftProgress - step);

        float eased = _visualLiftProgress * _visualLiftProgress * (3f - 2f * _visualLiftProgress);
        float offset = _visualLiftHeight * eased;
        if (offset > 0.001f)
        {
            if (TryApplyVisualLift(player, offset))
                _visualLiftStatus = $"Render-only lift active: +{offset:F2} yalms; GameObject.Position and collision remain at ground position.";
        }
        else if (_visualLiftApplied)
        {
            RestoreVisualLift();
        }
        else
        {
            _visualLiftStatus = "Visual lift is inactive; player world position and collision are untouched.";
        }
    }

    private bool TryApplyVisualLift(IPlayerCharacter player, float offset)
    {
        if (player.Address == 0 || player.Address != _playerAddress)
        {
            _visualLiftStatus = "Visual lift skipped: local-player address changed.";
            return false;
        }

        GameObjectStruct* gameObject = (GameObjectStruct*)player.Address;
        if (gameObject == null || gameObject->DrawObject == null)
        {
            _visualLiftStatus = "Visual lift waiting: the local character has no DrawObject.";
            return false;
        }

        if (!_visualLiftApplied)
        {
            // Preserve any pre-existing visual offset (including offsets applied by other
            // systems) so stopping this test does not snap the character to a hard-coded zero.
            _visualLiftBaseDrawOffset = gameObject->DrawOffset;
            _visualLiftDrawObjectAddress = (nint)gameObject->DrawObject;
        }

        FfxivVector3 drawOffset = _visualLiftBaseDrawOffset;
        drawOffset.Y += offset;
        // Use the game's dedicated draw-offset setter rather than touching Position or the
        // DrawObject transform directly. This affects the rendered character only.
        gameObject->SetDrawOffset(drawOffset.X, drawOffset.Y, drawOffset.Z);
        _visualLiftApplied = true;
        return true;
    }

    private void RestoreVisualLift()
    {
        try
        {
            var player = _objects.LocalPlayer;
            if (_visualLiftApplied && player != null && player.Address != 0
                && player.Address == _playerAddress)
            {
                GameObjectStruct* gameObject = (GameObjectStruct*)player.Address;
                if (gameObject != null && gameObject->DrawObject != null)
                {
                    // Restore the exact visual offset captured before the lift began. Never call
                    // SetPosition and never modify the GameObject.Position field.
                    gameObject->SetDrawOffset(
                        _visualLiftBaseDrawOffset.X,
                        _visualLiftBaseDrawOffset.Y,
                        _visualLiftBaseDrawOffset.Z);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: could not restore the visual-only Tentacle Grab lift.");
        }
        finally
        {
            _visualLiftApplied = false;
            _visualLiftDrawObjectAddress = 0;
            _visualLiftBaseDrawOffset = default;
            _visualLiftProgress = 0f;
            _visualLiftStatus = "Visual lift restored/cleared; no game-world position was changed.";
        }
    }

    private void ForceWalkState()
    {
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control == null)
            {
                _lastWalkStatus = "Walk override unavailable: Control.Instance() is null.";
                return;
            }

            if (!_walkOverrideActive)
            {
                _walkStateBeforeOverride = control->IsWalking;
                _walkOverrideActive = true;
            }

            control->IsWalking = true;
            _lastWalkStatus = $"Walk override active; previous IsWalking={_walkStateBeforeOverride}.";
        }
        catch (Exception ex)
        {
            _lastWalkStatus = "Walk override failed: " + ex.GetBaseException().Message;
            RestoreWalkState();
        }
    }

    private void RestoreWalkStateSafely()
    {
        if (!_walkOverrideActive) return;
        if (_framework.IsInFrameworkUpdateThread)
        {
            RestoreWalkState();
            return;
        }

        try
        {
            if (!_framework.RunOnFrameworkThread(RestoreWalkState).Wait(2000))
                _log.Warning("FPSBooster: timed out waiting for the framework thread to restore Control.IsWalking.");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: could not schedule walk-state restoration on the framework thread.");
        }
    }

    private void RestoreWalkState()
    {
        if (!_walkOverrideActive) return;
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control != null)
                control->IsWalking = _walkStateBeforeOverride;
            _lastWalkStatus = $"Walk override restored (IsWalking={_walkStateBeforeOverride}).";
        }
        catch (Exception ex)
        {
            _lastWalkStatus = "Walk state restore failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: could not restore the walk state after Tentacle Grab.");
        }
        finally
        {
            _walkOverrideActive = false;
        }
    }

    public string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FPSBooster Tentacle Grab Lab");
        sb.AppendLine($"running={_running}, player=0x{_playerAddress:X}, rootsWorldAnchored=true, tentacles={TentacleCount}");
        sb.AppendLine($"automaticForearmShinTargets={_limbTargets.Count}/4, availableBones={_boneChoices.Count}");
        sb.AppendLine($"suspensionMode={_suspensionMode}, skinWrap={_useSkinWrap} (girth ×{_skinGirth:F2}, embed {_skinEmbed:F2}, turns {_skinTurns:F2}), legConvention={_legConvention}, inputScale={_movementInputLock.InputScale:F2}");
        sb.AppendLine($"body: style={_holdConfig.Style}, poseVariety={_holdConfig.PoseVariety:F2}, poseSeed={_holdConfig.PoseSeed}, muscle={_bodySettings.Muscle:F2}, struggle={_bodySettings.Struggle:F2}, limp(torso,head,arms,legs,feet)={_bodySettings.LimpTorso:F2},{_bodySettings.LimpHead:F2},{_bodySettings.LimpArms:F2},{_bodySettings.LimpLegs:F2},{_bodySettings.LimpFeet:F2}");
        var holdReport = _visualLimbPose.GetHoldStatus();
        if (holdReport != null)
        {
            sb.AppendLine($"hold: phase={holdReport.Phase}, gripped={holdReport.Gripped}, lift={holdReport.Lift:F2}, limp={holdReport.Limp:F2}, blend={holdReport.Blend:F2}, speedScale={holdReport.SpeedScale:F2}, movementLocked={holdReport.MovementLocked}, frames={holdReport.Frames}");
            sb.AppendLine($"rig: ok={holdReport.RigOk} {holdReport.Rig}");
            sb.AppendLine($"detail: {holdReport.Detail}");
            sb.AppendLine($"pinLoad(forearmL,forearmR,shinL,shinR)={string.Join(", ", Array.ConvertAll(holdReport.PinLoad, v => v.ToString("F2")))}");
        }
        foreach (var target in _limbTargets)
            sb.AppendLine($"Detected target: {target.Definition.Label} ({target.Definition.Proximal.Name} -> {target.Definition.Distal.Name}); valid={target.IsValid}; segmentLength={target.SegmentLength:F3}; failure={target.FailureReason}");
        if (_limbTargets.Count == 0)
        {
            foreach (var choice in _boneChoices)
                sb.AppendLine($"Bone map: P{choice.PartialIndex}/B{choice.BoneIndex} {choice.Name}");
        }
        for (int i = 0; i < TentacleCount; i++)
            sb.AppendLine($"Tentacle {i + 1} target={(_assignedLimbTargets[i] >= 0 && _assignedLimbTargets[i] < _limbTargets.Count ? _limbTargets[_assignedLimbTargets[i]].Definition.Label : "none")}");
        sb.AppendLine($"activation={_activationRadius:F2}, release={_releaseDistance:F2}, rootRadius={_rootRadius:F2}, limbSurfaceRadius={_coilRadius:F3} (shins x1.18), baseRadius={_baseRadius:F3}, centerlineNodes={CenterlineNodes}");
        sb.AppendLine($"forceWalkWhileHeld={_forceWalkWhileHeld}, walkOverrideActive={_walkOverrideActive}, previousIsWalking={_walkStateBeforeOverride}, walkStatus={_lastWalkStatus}");
        sb.AppendLine($"allFourHeld={_allFourHeld}, lockMovementWhenAllFourHeld={_lockMovementWhenAllFourHeld}, movementInputLocked={_movementInputLock.IsLocked}, restraintStatus={_restraintStatus}");
        sb.AppendLine($"movementInputStatus={_movementInputLock.Status}, suppressedWalkFrames={_movementInputLock.SuppressedWalkFrames}, suppressedFlyFrames={_movementInputLock.SuppressedFlyFrames}");
        sb.AppendLine($"visualLiftEnabled={_visualLiftWhenAllFourHeld}, visualLiftHeight={_visualLiftHeight:F2}, visualLiftProgress={_visualLiftProgress:F2}, visualLiftApplied={_visualLiftApplied}, visualLiftBaseOffset={_visualLiftBaseDrawOffset}, drawObject={(nint)_visualLiftDrawObjectAddress:X}, visualLiftStatus={_visualLiftStatus}");
        sb.AppendLine($"visualLimbPullEnabled={_pullLimbsVisually}, visualLimbPullDistance={_visualLimbPullDistance:F2}, poseHookAvailable={_visualLimbPose.IsAvailable}, poseFrames={_visualLimbPose.PoseFrames}, poseSkippedFrames={_visualLimbPose.SkippedFrames}, poseFailedTargets={_visualLimbPose.FailedTargets}, poseStatus={_visualLimbPose.Status}");
        sb.AppendLine($"baselinePoseFrames={_visualLimbPose.BaselinePoseFrames}, baselinePoseValidTargets={_visualLimbPose.BaselinePoseValidTargets}/4, baselinePoseStatus={_visualLimbPose.BaselinePoseStatus}");
        sb.AppendLine("Safety: ground movement hook zeros normal directional/turn axes only when both ordinary-input gates pass; flight hook zeros its directional/vertical/turn axes while restraint is active. This is not a server/forced-motion freeze. Visual lift uses GameObject.SetDrawOffset and restores the captured DrawOffset. GameObject.Position/SetPosition, hitbox, collision, velocity, and physics are not modified.");
        sb.AppendLine("Bone status: " + _boneStatus);
        sb.AppendLine("Render status: " + _renderStatus);
        sb.AppendLine($"renderer={(UsingGpu ? "GPU" : "CPU fallback")}, gameLighting={_gpu.GameLighting}, sceneAdapt={_gpu.SceneAdapt:F2}, shadows={_gpu.ShadowStrength:F2}, hudOnTop={_gpu.KeepHudOnTop}, previousCameraMatrix={_useControlCamera}, previousMatrixDragPeakPx={_cameraDragPeak:F1}");
        sb.AppendLine("GPU renderer: " + _gpu.Status + (_gpuFailed ? " FAILED: " + _gpuError : string.Empty));
        sb.AppendLine("Light: " + _light.Description);
        sb.AppendLine("Depth renderer (CPU fallback): " + _depthRenderer.Status);
        sb.AppendLine("Status: " + _status);
        for (int i = 0; i < TentacleCount; i++)
            sb.AppendLine($"Tentacle {i + 1}: {_drivers[i].Status}; enabled={_drivers[i].IsEnabled}; holding={_drivers[i].IsHolding}");
        sb.AppendLine("Rendering: procedural world-space tube mesh, two raised sucker rows, dorsal ribbing, render-camera matrices, reversed-Z scene-depth composite.");
        sb.AppendLine("Target filter: left/right forearms and left/right shins only; shins use foot j_asi_d -> calf j_asi_c as the two segment endpoints (not a standalone foot target). Upper arms and thighs are excluded; j_asi_e toe/foot extras are unused.");
        sb.AppendLine("Wrap solver: root-facing helical approach, body-surface orbit radius plus tube radius, 24 centerline nodes, per-link rest lengths, and reduced bend resistance while holding.");
        sb.AppendLine("Player limb pose: automatic name-based forearm/shin discovery. When visual IK is installed, tentacle geometry and IK goals are sampled only from a per-render unmodified P0 animation-pose snapshot published after prior plugin writes are restored and before current-frame IK is applied; this explicitly breaks the self-following feedback loop. The current coil contact point is smoothed and speed-limited, then bounded two-bone IK is applied to the local P0 Havok model-space pose. Forearms use j_ude_a/b -> j_te; shins use j_asi_a/c -> j_asi_d, with j_asi_b compatibility fallback. It preserves the current elbow/knee bend plane, eases in/out, validates full chains before writing, and journals base/result transforms. It changes only the local rendered skeleton pose; GameObject.Position/SetPosition, hitbox, collision, movement, velocity and physics are not written by this layer. Stop/unload attempts to restore previous model-space transforms. Other bone-editing plugins may conflict.");
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _framework.Update -= OnFrameworkUpdate;
        _running = false;
        _visualLimbPose.ClearRequests();
        _movementInputLock.SetLocked(false);
        RestoreVisualLift();
        RestoreWalkStateSafely();
        for (int i = 0; i < TentacleCount; i++)
            _drivers[i].Stop();
        _movementInputLock.Dispose();
        _visualLimbPose.Dispose();
        _depthRenderer.Dispose();
        _gpu.Dispose();
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

}
