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
/// centerline drives a generated 3D tube/sucker mesh, projected with the camera matrix captured at
/// the selected scene-depth bind and composited against FFXIV's reversed-Z depth buffer.
/// </summary>
public sealed unsafe class TentacleGrabLab : IDisposable
{
    private const int TentacleCount = 4;
    private const int CenterlineNodes = 24;

    private readonly IObjectTable _objects;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly LiquidLab _liquid;
    private readonly SceneDepthCaptureProbe _sceneDepth;
    private readonly FluidSimulationProbe _fluid;
    private readonly LiquidLabDepthRenderer _depthRenderer;
    private readonly TentacleGrabMeshRenderer _meshRenderer = new();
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
        ImGui.Text("3D rendering prerequisites");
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
        ImGui.TextWrapped(_renderStatus);
        if (!string.IsNullOrWhiteSpace(_fluid.Error))
            ImGui.TextColored(new Vector4(1f, 0.55f, 0.35f, 1f), _fluid.Error);
        ImGui.TextDisabled(_sceneDepth.HookStatus + " · " + _sceneDepth.Status);
        ImGui.TextDisabled("Depth is read-only: the mesh is rasterized into FPSBooster-owned textures and compared with the captured reversed-Z scene depth. It does not write to FFXIV's depth buffer or cast game-engine shadows.");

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
        ImGui.SliderFloat("World root ring radius", ref _rootRadius, 0.8f, 4.0f, "%.2f yalms");
        ImGui.SliderFloat("Reach activation radius", ref _activationRadius, 1.0f, 5.0f, "%.2f yalms");
        ImGui.SliderFloat("Release distance", ref _releaseDistance, 2.0f, 9.0f, "%.2f yalms");
        ImGui.SliderFloat("Estimated limb surface radius", ref _coilRadius, 0.02f, 0.10f, "%.3f yalms");
        ImGui.SliderFloat("Tentacle base radius", ref _baseRadius, 0.03f, 0.14f, "%.3f yalms");
        ImGui.TextDisabled("Wrap centerline radius = estimated limb surface radius + tentacle tube radius. Shins receive an 18% larger surface estimate.");
        ImGui.Checkbox("Force walk while at least one tentacle is holding", ref _forceWalkWhileHeld);
        ImGui.TextDisabled("Walking is forced during partial restraint only; once all four limbs are held, the pre-hold walking state is restored. It is also restored on release, stop, or plugin unload.");

        ImGui.Separator();
        ImGui.Text("All-four restraint and visual suspension");
        ImGui.Checkbox("Suppress normal movement input when all four tentacles are holding", ref _lockMovementWhenAllFourHeld);
        ImGui.TextDisabled("Enabled by default. Ground input filtering zeros normal movement/turn axes only when the game's ordinary-input gates are active; flight filtering zeros its directional/vertical/turn axes. Knockbacks, server corrections, scripted displacement, teleports, and separate action inputs remain untouched. Stop Tentacle Grab for emergency release.");
        ImGui.Checkbox("Visually lift the character when all four tentacles are holding", ref _visualLiftWhenAllFourHeld);
        ImGui.SliderFloat("Visual-only lift height", ref _visualLiftHeight, 0.10f, 1.60f, "%.2f yalms");
        ImGui.TextDisabled("Uses GameObject.SetDrawOffset and restores the captured offset. When movement suppression is enabled, the visual lift waits until its input hooks are confirmed active. GameObject.Position, hitbox, collision, velocity, and player physics are never written. Disable this checkbox or stop the test to lower the rendered model.");
        ImGui.TextWrapped("Restraint: " + _restraintStatus);
        ImGui.TextWrapped("Visual position: " + _visualLiftStatus);
        ImGui.TextDisabled("Movement hook: " + _movementInputLock.Status);

        ImGui.Separator();
        bool canStart = _limbTargets.Count > 0 && _fluid.IsCreated && _sceneDepth.IsCapturing;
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
        ImGui.TextDisabled(_depthRenderer.Status);

        if (ImGui.Button("Copy Tentacle Grab report"))
            ImGui.SetClipboardText(BuildReport());
    }

    /// <summary>Runs after scene-depth capture and Liquid Lab's own draw hook.</summary>
    public void DrawOverlay()
    {
        if (_disposed || !_running)
            return;

        ID3D11ShaderResourceView? depthSrv = null;
        try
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

            var viewport = ImGui.GetMainViewport();
            Vector2 viewportPosition = viewport.Pos;
            Vector2 viewportSize = viewport.Size;
            if (viewportSize.X <= 1f || viewportSize.Y <= 1f)
                return;

            if (!_sceneDepth.TryAcquireSelectedDepthSrv(out depthSrv, out uint depthWidth, out uint depthHeight,
                    out _, out _, out Matrix4x4 depthControlViewProjection, out bool hasDepthProjection,
                    out string projectionStatus))
            {
                _renderStatus = "Waiting for a compatible single-sample scene-depth SRV. " + projectionStatus;
                return;
            }

            if (depthSrv == null || !hasDepthProjection)
            {
                _renderStatus = "Scene depth is available, but its DSV-bound camera snapshot is not. " + projectionStatus;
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
                    _depthRenderer, depthControlViewProjection, viewportPosition, viewportSize);
                _lastMeshTriangles += _meshRenderer.LastTriangleCount;
            }

            if (_depthRenderer.TryRender(depthSrv, depthWidth, depthHeight, true, out Vector2 imageMin, out Vector2 imageMax))
            {
                ImGui.GetBackgroundDrawList().AddImage(_depthRenderer.TextureId,
                    viewportPosition + imageMin, viewportPosition + imageMax,
                    Vector2.Zero, _depthRenderer.ImageUvMax, 0xFFFFFFFF);
                _renderStatus = $"Active · {TentacleCount} procedural world meshes · {_lastMeshTriangles:N0} triangles · DSV-bound Control.ViewProjection · reversed-Z scene occlusion.";
                _loggedRenderFault = false;
            }
            else
            {
                _renderStatus = "Depth-aware mesh compositor did not produce a visible patch. " + _depthRenderer.Status;
            }
        }
        catch (Exception ex)
        {
            _renderStatus = "Tentacle mesh render failed: " + ex.GetBaseException().Message;
            if (!_loggedRenderFault)
            {
                _loggedRenderFault = true;
                _log.Warning(ex, "FPSBooster: Tentacle Grab mesh rendering failed (further failures are suppressed until recovery).");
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
        if (_disposed || _running || !_fluid.IsCreated || !_sceneDepth.IsCapturing)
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
            bool shouldLift = _visualLiftWhenAllFourHeld && _allFourHeld
                && (!_lockMovementWhenAllFourHeld || _movementInputLock.IsLocked);
            AdvanceVisualLift(player, shouldLift, dt);
            if (_allFourHeld && _visualLiftWhenAllFourHeld
                && _lockMovementWhenAllFourHeld && !_movementInputLock.IsLocked)
                _visualLiftStatus = "Waiting for the movement-input hooks to initialize; the character remains at its normal draw offset.";
            // Install the pose hook before sampling when visual IK is enabled. Its render callback
            // publishes the original animation pose before applying IK; sampling that snapshot
            // prevents the tentacles from following the limbs that they themselves pulled.
            if (_pullLimbsVisually && !_visualLimbPose.IsAvailable)
                _visualLimbPose.EnsureInstalled();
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

            PublishVisualLimbRequests();
        }
        catch (Exception ex)
        {
            StopTest("Tentacle Grab update failed; all strands were released. " + ex.GetBaseException().Message);
            _log.Warning(ex, "FPSBooster: Tentacle Grab Lab update failed; the test was stopped for safety.");
        }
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
                    true, isForearm, isLeft, _drivers[tentacle].GetVisualPullTarget(
                        _limbTargets[targetIndex].ProximalWorld, _limbTargets[targetIndex].DistalWorld));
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

            if (_visualLimbPose.IsAvailable)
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
        sb.AppendLine("Depth renderer: " + _depthRenderer.Status);
        sb.AppendLine("Status: " + _status);
        for (int i = 0; i < TentacleCount; i++)
            sb.AppendLine($"Tentacle {i + 1}: {_drivers[i].Status}; enabled={_drivers[i].IsEnabled}; holding={_drivers[i].IsHolding}");
        sb.AppendLine("Rendering: procedural world-space tube mesh, two raised sucker rows, dorsal ribbing, DSV-bound Control.ViewProjection, reversed-Z scene-depth composite.");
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
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    /// <summary>World-space strand behavior; no native model or player-bone writes are involved.</summary>
    private sealed class GrabTentacleDriver
    {
        private enum GrabState { Idle, Reaching, Holding, Releasing }

        private readonly VerletStrand3 _strand = new(CenterlineNodes);
        private readonly Vector3[] _guide = new Vector3[CenterlineNodes];
        private readonly Vector3[] _holdFromGuide = new Vector3[CenterlineNodes];
        private Vector3 _anchor;
        private Vector3 _rootWorld;
        private float _yaw;
        private float _phase;
        private float _stateAge;
        private GrabState _state;
        private bool _enabled;
        private bool _blendIntoHold;
        private int _wrapStartIndex;
        private bool _hasWrapTarget;

        public bool IsEnabled => _enabled;
        public bool IsHolding => _state == GrabState.Holding && _enabled;
        public bool IsReaching => _state == GrabState.Reaching && _enabled;
        public bool IsEngaged => (_state == GrabState.Reaching || _state == GrabState.Holding) && _enabled;
        public bool CanAcquire => _state == GrabState.Idle && _enabled;
        /// <summary>Returns the current strand point nearest the held limb midpoint. Using the
        /// actual coil contact region makes the visual IK pull toward the wrap, not all the way
        /// toward the tentacle's distant world-space root.</summary>
        public Vector3 GetVisualPullTarget(Vector3 limbProximal, Vector3 limbDistal)
        {
            if (!_hasWrapTarget) return new Vector3(float.NaN);
            Vector3 midpoint = (limbProximal + limbDistal) * 0.5f;
            return TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
                _strand.Pos, _wrapStartIndex, midpoint, out Vector3 coilPoint)
                ? coilPoint
                : new Vector3(float.NaN);
        }

        public float DistanceToAnchor(Vector3 worldPosition) => Vector3.Distance(_anchor, worldPosition);
        public float Phase => _phase;
        public ReadOnlySpan<Vector3> Centerline => _strand.Pos;
        public string Status => _enabled
            ? $"{_state}; root=({_anchor.X:F1},{_anchor.Y:F1},{_anchor.Z:F1}); centerline={_strand.Count} nodes"
            : "stopped";

        public GrabTentacleDriver()
        {
            _strand.PinStart = true;
            _strand.PinEnd = false;
            _strand.Gravity = new Vector3(0f, -1.8f, 0f);
            _strand.Drag = 5.5f;
            _strand.Iterations = 14;
            _strand.BendStiffness = 0.30f;
        }

        public void Start(Vector3 anchor, float yaw, float phase, float now)
        {
            _anchor = anchor;
            _yaw = yaw;
            _phase = phase;
            _stateAge = 0f;
            _state = GrabState.Idle;
            _blendIntoHold = false;
            _hasWrapTarget = false;
            _enabled = true;
            _rootWorld = anchor + Vector3.UnitY * 0.055f;
            _strand.FloorY = anchor.Y;
            BuildIdleGuide(now);
            _strand.Place(_guide);
            _strand.PinEnd = false;
        }

        public void Stop()
        {
            _enabled = false;
            _state = GrabState.Idle;
            _strand.PinEnd = false;
        }

        public void Step(float dt, float now, Vector3 playerPosition, bool hasLimb, Vector3 limbProximal,
            Vector3 limbDistal, float activationRadius, float releaseDistance, float limbSurfaceRadius,
            float tentacleBaseRadius)
        {
            if (!_enabled) return;
            float safeDt = Math.Clamp(dt, 0f, 0.1f);
            _stateAge += safeDt;

            Vector3 midpoint = (limbProximal + limbDistal) * 0.5f;
            float playerDistance = Vector3.Distance(_anchor, playerPosition);
            float targetDistance = hasLimb ? Vector3.Distance(_anchor, midpoint) : float.PositiveInfinity;

            switch (_state)
            {
                case GrabState.Idle:
                    if (hasLimb && targetDistance <= activationRadius)
                    {
                        _state = GrabState.Reaching;
                        _stateAge = 0f;
                    }
                    break;
                case GrabState.Reaching:
                    if (!hasLimb || playerDistance > releaseDistance)
                    {
                        _state = GrabState.Releasing;
                        _stateAge = 0f;
                    }
                    else if (Vector3.Distance(_strand.Pos[CenterlineNodes - 1], limbDistal) < 0.24f || _stateAge >= 0.85f)
                    {
                        Array.Copy(_guide, _holdFromGuide, CenterlineNodes);
                        _blendIntoHold = true;
                        _state = GrabState.Holding;
                        _stateAge = 0f;
                    }
                    break;
                case GrabState.Holding:
                    if (!hasLimb || playerDistance > releaseDistance)
                    {
                        _state = GrabState.Releasing;
                        _stateAge = 0f;
                    }
                    break;
                case GrabState.Releasing:
                    if (Vector3.Distance(_strand.Pos[CenterlineNodes - 1], _guide[CenterlineNodes - 1]) < 0.30f)
                    {
                        _state = GrabState.Idle;
                        _stateAge = 0f;
                    }
                    break;
            }

            if (_state == GrabState.Holding && !hasLimb)
                _state = GrabState.Releasing;

            switch (_state)
            {
                case GrabState.Reaching:
                    BuildReachGuide(limbDistal);
                    _strand.ShapeStiffness = 118f;
                    _strand.Drag = 8f;
                    _strand.BendStiffness = 0.46f;
                    _strand.PinEnd = false;
                    break;
                case GrabState.Holding:
                    BuildWrapGuide(limbProximal, limbDistal, limbSurfaceRadius, tentacleBaseRadius);
                    if (_blendIntoHold)
                    {
                        float blend = Math.Clamp(_stateAge / 0.32f, 0f, 1f);
                        blend = blend * blend * (3f - 2f * blend);
                        for (int i = 0; i < CenterlineNodes; i++)
                            _guide[i] = Vector3.Lerp(_holdFromGuide[i], _guide[i], blend);
                        if (blend >= 0.999f)
                            _blendIntoHold = false;
                    }
                    _strand.ShapeStiffness = 154f;
                    _strand.Drag = 10f;
                    // The old 0.68 bend resistance fought the tight curvature needed to encircle
                    // a limb, flattening the helix into a broad hook. Let the guide drive the coil.
                    _strand.BendStiffness = 0.06f;
                    _strand.PinEnd = true;
                    break;
                case GrabState.Releasing:
                    _blendIntoHold = false;
                    BuildIdleGuide(now);
                    _strand.ShapeStiffness = 92f;
                    _strand.Drag = 7f;
                    _strand.BendStiffness = 0.34f;
                    _strand.PinEnd = false;
                    break;
                default:
                    BuildIdleGuide(now);
                    _strand.ShapeStiffness = 56f;
                    _strand.Drag = 5.5f;
                    _strand.BendStiffness = 0.28f;
                    _strand.PinEnd = false;
                    break;
            }

            _strand.Length = Math.Clamp(GuideLength(_guide), 0.35f, 5.5f);
            // The approach is much longer than the coil. Uniform link lengths stretch the short
            // wrap section open, so preserve the guide's actual spacing along every link.
            _strand.SetRestLengths(_guide);
            for (int i = 0; i < CenterlineNodes; i++)
                _strand.Target[i] = _guide[i];
            _strand.SetEnds(_rootWorld, _guide[CenterlineNodes - 1]);
            _strand.Step(dt);
        }

        private void BuildIdleGuide(float now)
        {
            _hasWrapTarget = false;
            Vector3 up = Vector3.UnitY;
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw));
            Vector3 tip = _rootWorld + up * (0.42f + 0.08f * MathF.Sin(now * 1.1f + _phase)) + forward * 0.08f;
            BuildBezier(_rootWorld, _rootWorld + up * 0.24f + forward * 0.10f,
                tip - up * 0.10f, tip, _guide);
        }

        private void BuildReachGuide(Vector3 target)
        {
            _hasWrapTarget = false;
            Vector3 delta = target - _rootWorld;
            Vector3 direction = delta.LengthSquared() > 1e-6f ? Vector3.Normalize(delta) : Vector3.UnitZ;
            Vector3 side = SafePerpendicular(direction);
            Vector3 p1 = _rootWorld + Vector3.UnitY * 0.60f + direction * 0.25f + side * MathF.Sin(_phase) * 0.12f;
            Vector3 p2 = target - direction * 0.34f + Vector3.UnitY * 0.22f;
            BuildBezier(_rootWorld, p1, p2, target, _guide);
        }

        private void BuildWrapGuide(Vector3 proximal, Vector3 distal, float limbSurfaceRadius, float tentacleBaseRadius)
        {
            float expectedTubeRadius = tentacleBaseRadius * 0.78f;
            _hasWrapTarget = TentacleGrabWrapSolver.TryBuild(_rootWorld, proximal, distal,
                limbSurfaceRadius, expectedTubeRadius, _guide, out _, out _wrapStartIndex);
            if (!_hasWrapTarget)
                BuildReachGuide(distal);
        }

        private static void BuildBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3[] output)
        {
            for (int i = 0; i < output.Length; i++)
                output[i] = Cubic(p0, p1, p2, p3, i / (output.Length - 1f));
        }

        private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float u = 1f - t;
            return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
        }

        private static float GuideLength(Vector3[] points)
        {
            float length = 0f;
            for (int i = 1; i < points.Length; i++)
                length += Vector3.Distance(points[i - 1], points[i]);
            return length;
        }

        private static Vector3 SafePerpendicular(Vector3 direction)
        {
            Vector3 value = Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            return value.LengthSquared() > 1e-6f ? Vector3.Normalize(value) : Vector3.UnitX;
        }
    }
}
