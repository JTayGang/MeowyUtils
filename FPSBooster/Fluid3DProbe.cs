using System;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Vortice.Direct3D11;

namespace FPSBooster;

/// <summary>
/// Experimental 3D particle-fluid lab. A CPU Position-Based Fluids solver keeps particles in
/// world space over a BGCollision-sampled floor; the renderer reconstructs a smooth screen-space
/// liquid surface from sphere intersections and uses the selected DSV-bound Control matrix/depth
/// SRV for projection and optional scene occlusion.
/// </summary>
public sealed unsafe class Fluid3DProbe : IDisposable
{
    private const int GroundGridSize = 9;
    private const float GroundExtent = 1.35f;
    private const float FixedStepSeconds = 1f / 60f;
    private const int MaximumStepsPerFrame = 4;

    private readonly FluidSimulationProbe _sharedFluid;
    private readonly SceneDepthCaptureProbe _sceneDepth;
    private readonly IObjectTable _objectTable;
    private readonly Fluid3DSolver _solver = new();
    private readonly Fluid3DRenderer _renderer;
    private readonly float[] _groundHeights = new float[GroundGridSize * GroundGridSize];
    private readonly Vector3[] _groundNormals = new Vector3[GroundGridSize * GroundGridSize];
    private readonly bool[] _groundValid = new bool[GroundGridSize * GroundGridSize];

    private bool _hasAnchor;
    private bool _enabled;
    private bool _running = true;
    private bool _pouring;
    private bool _useSceneDepth = true;
    private bool _playerCollisionEnabled = true;
    private float _playerCollisionRadiusScale = 1.5f;
    private float _playerCollisionFallbackHeight = 1.8f;
    private float _currentPlayerRadius;
    private float _currentPlayerHeight;
    private float _playerGroundOffset;
    private bool _hasPlayerGroundOffset;
    private long _lastPlayerGroundSampleTimestamp;
    private bool _hasPlayerGroundSample;
    private string _playerColliderStatus = "Player collider has not been sampled yet.";
    private Vector3 _anchor;
    private Vector3 _right = Vector3.UnitX;
    private Vector3 _forward = Vector3.UnitZ;
    private Vector3 _groundNormal = Vector3.UnitY;
    private int _groundHits;
    private float _gravity = 9.81f;
    private float _viscosity = 0.18f;
    private float _surfaceCohesion = 0.45f;
    private float _particleRadius = 0.075f;
    private float _simulationSpeed = 1f;
    private float _normalSmoothing = 0.72f;
    private float _surfaceMerge = 0.68f;
    private float _visualRadiusScale = 1.18f;
    private float _roughness = 0.12f;
    private float _opacity = 0.88f;
    private float _depthBias = 0.0000001f;
    private int _debugMode;
    private double _accumulator;
    private double _pourAccumulator;
    private long _lastFrameTimestamp;
    private double _lastStepMilliseconds;
    private int _stepsThisFrame;
    private string _status = "Place a grounded volume to begin the 3D fluid experiment.";
    private string _renderStatus = "3D renderer has not run yet.";
    private bool _disposed;

    internal bool IsActive => _enabled && _hasAnchor;

    public Fluid3DProbe(FluidSimulationProbe sharedFluid, SceneDepthCaptureProbe sceneDepth, IObjectTable objectTable)
    {
        _sharedFluid = sharedFluid;
        _sceneDepth = sceneDepth;
        _objectTable = objectTable;
        _renderer = new Fluid3DRenderer(sharedFluid);
    }

    public void Draw()
    {
        ImGui.TextWrapped("A separate 3D liquid experiment. Particles move in world space using a Position-Based Fluids solver. A two-pass GPU bilateral reconstruction smooths the particle depth/normal field and bridges tiny coherent gaps so the result reads as a continuous liquid surface instead of separate spheres. Native BGCollision supplies the floor and FFXIV scene depth hides the liquid behind foreground geometry. This remains a screen-space liquid renderer, not full GPU SPH or physically complete water rendering.");
        ImGui.Separator();

        if (!_sharedFluid.IsCreated)
        {
            ImGui.TextColored(new Vector4(1f, 0.72f, 0.32f, 1f), "The shared FPSBooster D3D11 device is not initialized.");
            if (ImGui.Button("Initialize shared D3D11 resources"))
                _sharedFluid.Create();
        }
        else
        {
            ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.45f, 1f), "Shared D3D11 device is ready.");
        }

        bool enabled = _enabled;
        if (ImGui.Checkbox("Render 3D liquid in world", ref enabled))
            _enabled = enabled;
        ImGui.SameLine();
        ImGui.Checkbox("Run simulation", ref _running);

        if (ImGui.Button("Place / refresh 3D volume at player"))
            PlaceAtPlayer();
        ImGui.SameLine();
        if (ImGui.Button("Clear particles"))
        {
            _solver.Clear();
            _pouring = false;
            _status = "3D particle volume cleared; ground placement preserved.";
        }

        if (_hasAnchor)
        {
            if (ImGui.Button("Seed 3D pool (9×4×9)"))
            {
                _solver.ParticleRadius = _particleRadius;
                int seeded = _solver.SeedPool();
                _status = $"Seeded {seeded:N0} world-space particles over the sampled collision floor.";
            }
            ImGui.SameLine();
            if (ImGui.Button("Inject falling droplet"))
                InjectDroplet();
            ImGui.SameLine();
            if (ImGui.Button(_pouring ? "Stop pour" : "Start pour"))
            {
                _pouring = !_pouring;
                _pourAccumulator = 0;
            }
        }

        ImGui.Separator();
        ImGui.Text("3D particle solver");
        ImGui.SliderFloat("Gravity", ref _gravity, 0f, 30f, "%.2f yalms/s²");
        ImGui.SliderFloat("Viscosity", ref _viscosity, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Surface cohesion", ref _surfaceCohesion, 0f, 1f, "%.2f");
        if (ImGui.SliderFloat("Particle radius", ref _particleRadius, 0.045f, 0.16f, "%.3f yalms"))
            _solver.ParticleRadius = _particleRadius;
        ImGui.SliderFloat("Simulation speed", ref _simulationSpeed, 0.25f, 2.5f, "%.2fx");
        ImGui.TextDisabled("Solver: CPU Position-Based Fluids · 4 density/constraint iterations · spatial-hash neighbor search · 60 Hz fixed step. Particle count is capped at 900; surface smoothing is GPU-side.");

        ImGui.Separator();
        ImGui.Text("Player interaction");
        ImGui.Checkbox("Collide with local player", ref _playerCollisionEnabled);
        if (_playerCollisionEnabled)
        {
            ImGui.SliderFloat("Player collider radius scale", ref _playerCollisionRadiusScale, 0.65f, 2.50f, "%.2fx");
            ImGui.SliderFloat("Fallback player height", ref _playerCollisionFallbackHeight, 1.0f, 2.6f, "%.2f yalms");
        }
        ImGui.TextDisabled(_playerColliderStatus);
        ImGui.TextDisabled($"Solver contacts: {_solver.PlayerCollisionLastStepContacts:N0} this step · {_solver.PlayerCollisionTotalContacts:N0} total · max push {_solver.PlayerCollisionTotalMaxPush:F3} yalms.");
        ImGui.TextDisabled("The collider base is aligned to a live BGCollision ground sample beneath the player, rather than assuming GameObject.Position.Y is the feet. The solver reports actual particle pushes above.");

        ImGui.Separator();
        ImGui.Text("Surface reconstruction / appearance");
        ImGui.SliderFloat("Surface merge", ref _surfaceMerge, 0f, 1f, "%.2f");
        ImGui.TextDisabled("GPU bilateral depth smoothing + tiny-gap filling. Higher values merge nearby particle surfaces more strongly.");
        ImGui.SliderFloat("Visual surface radius", ref _visualRadiusScale, 0.95f, 1.45f, "%.2fx");
        ImGui.TextDisabled("Rendering-only radius inflation; particle physics and collision radius are unchanged.");
        ImGui.SliderFloat("Normal smoothing", ref _normalSmoothing, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Water roughness", ref _roughness, 0.025f, 0.45f, "%.3f");
        ImGui.SliderFloat("Water opacity", ref _opacity, 0.15f, 1f, "%.2f");
        ImGui.Checkbox("Use scene-depth occlusion", ref _useSceneDepth);
        if (_useSceneDepth)
            ImGui.SliderFloat("Reversed-Z depth bias", ref _depthBias, 0f, 0.00001f, "%.8f");
        string[] debugViews = { "Glossy water surface", "Occlusion mask" };
        ImGui.Combo("Surface diagnostic", ref _debugMode, debugViews, debugViews.Length);
        ImGui.TextDisabled("The renderer ray-intersects 3D particle spheres, then runs horizontal + vertical GPU bilateral depth/normal filters before water shading. Nearby sphere caps are smoothed together and only small same-depth pinholes are filled. The 2D Fluid Lab texture is not used. Refraction and true environment reflections remain future work.");

        ImGui.Separator();
        ImGui.Text("3D simulation status");
        ImGui.TextWrapped(_status);
        ImGui.TextDisabled($"Particles: {_solver.Count:N0}/{_solver.Capacity:N0} · ground samples: {_groundHits}/{_groundValid.Length} · rest density: {_solver.RestDensity:F3}");
        ImGui.TextDisabled($"Simulation: {_stepsThisFrame} step(s)/frame · last step batch: {_lastStepMilliseconds:F2} ms · pouring: {(_pouring ? "active" : "off")}");
        ImGui.TextWrapped(_renderStatus);
        ImGui.TextDisabled($"Anchor: {_anchor.X:F3}, {_anchor.Y:F3}, {_anchor.Z:F3} · ground normal: {_groundNormal.X:F3}, {_groundNormal.Y:F3}, {_groundNormal.Z:F3}");
        ImGui.TextDisabled("The patch and particles remain at their saved world positions when the camera moves. Scene-depth occlusion is available when Scene Depth Capture is running with its automatic viewport-matching SRV selected.");

        if (_renderer.HasOutput)
        {
            ImGui.Separator();
            ImGui.TextDisabled("Latest 3D surface reconstruction");
            ImGui.Image(_renderer.TextureId, new Vector2(384f, 216f));
        }
    }

    private void PlaceAtPlayer()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _status = "Cannot place 3D volume: local player is unavailable.";
            _hasAnchor = false;
            return;
        }

        Vector3 playerPosition = player.Position;
        if (!CollisionProbe.TrySampleGroundPoint(playerPosition, 3f, 18f, 1,
                out Vector3 groundPoint, out Vector3 centerNormal))
        {
            _status = "Cannot place 3D volume: native BGCollision did not find ground beneath the player.";
            _hasAnchor = false;
            return;
        }

        _solver.Clear();
        _pouring = false;
        _hasPlayerGroundOffset = false;
        _hasPlayerGroundSample = false;
        _lastPlayerGroundSampleTimestamp = 0;
        _anchor = groundPoint;
        _groundNormal = centerNormal;
        _forward = Vector3.Normalize(new Vector3(MathF.Sin(player.Rotation), 0f, MathF.Cos(player.Rotation)));
        _right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, _forward));
        if (_right.LengthSquared() < 0.5f)
            _right = Vector3.UnitX;

        _groundHits = 0;
        float sampleSpacing = GroundExtent * 2f / (GroundGridSize - 1);
        for (int z = 0; z < GroundGridSize; z++)
        for (int x = 0; x < GroundGridSize; x++)
        {
            float localX = -GroundExtent + x * sampleSpacing;
            float localZ = -GroundExtent + z * sampleSpacing;
            Vector3 horizontal = _anchor + _right * localX + _forward * localZ;
            int index = z * GroundGridSize + x;
            if (CollisionProbe.TrySampleGroundPoint(horizontal, 3f, 18f, 1,
                    out Vector3 samplePoint, out Vector3 sampleNormal))
            {
                _groundHeights[index] = samplePoint.Y;
                _groundNormals[index] = sampleNormal;
                _groundValid[index] = true;
                _groundHits++;
            }
            else
            {
                _groundHeights[index] = _anchor.Y;
                _groundNormals[index] = _groundNormal;
                _groundValid[index] = false;
            }
        }

        // A failed edge sample falls back to the center height so the simulation remains bounded;
        // valid samples still shape the terrain under every particle.
        _solver.SetGround(_anchor, _right, _forward, _groundHeights, _groundNormals, _groundValid);
        _hasAnchor = true;
        _status = $"3D volume positioned at the player. Native collision found {_groundHits}/{_groundValid.Length} ground samples for its floor height field.";
    }

    private void InjectDroplet()
    {
        if (!_hasAnchor)
            return;
        _solver.ParticleRadius = _particleRadius;
        Vector3 center = _anchor + _forward * 0.25f - _right * 0.20f + Vector3.UnitY * 0.90f;
        int added = _solver.AddDroplet(center, new Vector3(0f, -2.4f, 0f), 3);
        _status = $"Injected {added} falling particles above the grounded volume.";
    }

    private void RefreshPlayerCollider()
    {
        if (!_playerCollisionEnabled)
        {
            _solver.ClearPlayerCollider();
            _playerColliderStatus = "Player collision disabled.";
            return;
        }

        var player = _objectTable.LocalPlayer;
        if (player == null || player.Address == 0)
        {
            _solver.ClearPlayerCollider();
            _currentPlayerRadius = 0f;
            _currentPlayerHeight = 0f;
            _playerColliderStatus = "Player collision waiting: local player unavailable.";
            return;
        }

        GameObject* nativePlayer = (GameObject*)player.Address;
        if (nativePlayer == null)
        {
            _solver.ClearPlayerCollider();
            _playerColliderStatus = "Player collision waiting: native player object unavailable.";
            return;
        }

        // The virtual GetHeight() accessor can return zero for the local player even though
        // GameObject exposes the underlying Height field. Try both native representations
        // before using a clearly labeled adjustable estimate, so one unimplemented/empty
        // accessor cannot leave player collision disabled indefinitely.
        float virtualHeight = nativePlayer->GetHeight();
        float fieldHeight = nativePlayer->Height;
        float height;
        string heightSource;
        if (IsUsablePlayerHeight(virtualHeight))
        {
            height = virtualHeight;
            heightSource = "GetHeight()";
        }
        else if (IsUsablePlayerHeight(fieldHeight))
        {
            height = fieldHeight;
            heightSource = "GameObject.Height field";
        }
        else
        {
            height = _playerCollisionFallbackHeight;
            heightSource = $"estimated fallback (native {virtualHeight:F2}/{fieldHeight:F2})";
        }

        float nativeRadius = nativePlayer->GetRadius(true);
        if (!float.IsFinite(nativeRadius) || nativeRadius <= 0f)
            nativeRadius = nativePlayer->HitboxRadius;
        float radius = nativeRadius * _playerCollisionRadiusScale;
        Vector3 position = player.Position;
        if (!float.IsFinite(height) || height <= 0f || !float.IsFinite(radius) || radius <= 0f
            || !float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
        {
            _solver.ClearPlayerCollider();
            _playerColliderStatus = $"Player collision waiting: invalid dimensions (height {height:F3} via {heightSource}, radius {nativeRadius:F3}).";
            return;
        }

        // Position.Y is a transform origin, not a guaranteed feet contact point. Sample the
        // actual collision floor beneath the player and retain the transform-to-floor offset
        // so jumping / vertical movement still moves the fluid collider with the character.
        long now = Stopwatch.GetTimestamp();
        if (_lastPlayerGroundSampleTimestamp == 0 || now - _lastPlayerGroundSampleTimestamp >= Stopwatch.Frequency / 10)
        {
            _lastPlayerGroundSampleTimestamp = now;
            _hasPlayerGroundSample = CollisionProbe.TrySampleGroundPoint(position, 3f, 18f, 1,
                out Vector3 groundPoint, out _);
            if (_hasPlayerGroundSample)
            {
                float measuredOffset = position.Y - groundPoint.Y;
                // Establish the origin-to-feet offset only from a plausible near-ground sample.
                if (!_hasPlayerGroundOffset && MathF.Abs(measuredOffset) <= 2.5f)
                {
                    _playerGroundOffset = measuredOffset;
                    _hasPlayerGroundOffset = true;
                }
                _playerGroundOffset = Math.Clamp(_playerGroundOffset, -0.25f, 2.5f);
            }
        }

        float colliderBaseY = _hasPlayerGroundOffset ? position.Y - _playerGroundOffset : position.Y;
        string baseSource = _hasPlayerGroundOffset ? "BGCollision-ground aligned" : "transform fallback";
        _solver.SetPlayerCollider(new Vector3(position.X, colliderBaseY, position.Z), height, radius);
        _currentPlayerRadius = _solver.PlayerColliderRadius;
        _currentPlayerHeight = _solver.PlayerColliderHeight;
        float verticalOffset = position.Y - colliderBaseY;
        _playerColliderStatus = $"Active · radius {_currentPlayerRadius:F3} yalms · height {_currentPlayerHeight:F3} yalms ({heightSource}) · {baseSource} · origin offset {verticalOffset:F2}.";
    }

    private static bool IsUsablePlayerHeight(float value) =>
        float.IsFinite(value) && value >= 0.25f && value <= 4.5f;

    private void AdvanceSimulation()
    {
        if (_solver.Count > 0)
            RefreshPlayerCollider();

        long now = Stopwatch.GetTimestamp();
        if (_lastFrameTimestamp == 0)
        {
            _lastFrameTimestamp = now;
            return;
        }
        double frameSeconds = Math.Clamp((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, 0d, 0.1d);
        _lastFrameTimestamp = now;
        _stepsThisFrame = 0;
        if (!_running || _solver.Count == 0)
            return;

        _accumulator += frameSeconds * Math.Clamp(_simulationSpeed, 0.25f, 2.5f);
        Stopwatch timer = Stopwatch.StartNew();
        while (_accumulator >= FixedStepSeconds && _stepsThisFrame < MaximumStepsPerFrame)
        {
            if (_pouring)
            {
                _pourAccumulator += FixedStepSeconds;
                if (_pourAccumulator >= 0.085d)
                {
                    _pourAccumulator = 0d;
                    Vector3 emitter = _anchor + _forward * 0.20f + Vector3.UnitY * 1.45f;
                    _solver.AddDroplet(emitter, new Vector3(0f, -3.2f, 0f), 2);
                }
            }
            _solver.Step(FixedStepSeconds, _gravity, _viscosity, _surfaceCohesion);
            _accumulator -= FixedStepSeconds;
            _stepsThisFrame++;
        }
        timer.Stop();
        _lastStepMilliseconds = timer.Elapsed.TotalMilliseconds;
        if (_stepsThisFrame >= MaximumStepsPerFrame && _accumulator > FixedStepSeconds * 4d)
            _accumulator = FixedStepSeconds * 4d;
    }

    /// <summary>Runs independently of the FPSBooster configuration-window visibility.</summary>
    public void DrawOverlay()
    {
        if (_disposed || !_enabled || !_hasAnchor || _solver.Count == 0)
            return;

        try
        {
            AdvanceSimulation();
            var viewport = ImGui.GetMainViewport();
            Vector2 viewportSize = viewport.Size;
            if (viewportSize.X <= 1f || viewportSize.Y <= 1f)
                return;

            ID3D11ShaderResourceView? sceneDepthSrv = null;
            uint depthWidth = 0;
            uint depthHeight = 0;
            Matrix4x4 depthScene = default;
            Matrix4x4 depthRender = default;
            Matrix4x4 depthControl = default;
            bool hasDepthProjection = false;
            string depthStatus = "Scene depth is not available.";
            bool hasDepth = _useSceneDepth
                && _sceneDepth.TryAcquireSelectedDepthSrv(out sceneDepthSrv, out depthWidth, out depthHeight,
                    out depthScene, out depthRender, out depthControl, out hasDepthProjection, out depthStatus)
                && hasDepthProjection;

            Matrix4x4 viewProjection;
            if (hasDepth)
            {
                viewProjection = depthControl;
            }
            else
            {
                sceneDepthSrv?.Dispose();
                sceneDepthSrv = null;
                if (!CollisionProbe.TryCaptureDepthProjectionCandidates(out _, out _, out _,
                        out Matrix4x4 liveControl, out string liveStatus))
                {
                    _renderStatus = "Camera projection unavailable: " + liveStatus;
                    return;
                }
                viewProjection = liveControl;
            }

            bool rendered;
            if (hasDepth && sceneDepthSrv != null)
            {
                using (sceneDepthSrv)
                {
                    rendered = _renderer.Render(_solver.Positions, _particleRadius, _visualRadiusScale,
                        viewProjection, viewportSize, sceneDepthSrv, depthWidth, depthHeight,
                        _opacity, _normalSmoothing, _surfaceMerge, _roughness, _depthBias, _debugMode);
                }
            }
            else
            {
                rendered = _renderer.Render(_solver.Positions, _particleRadius, _visualRadiusScale,
                    viewProjection, viewportSize, null, 0, 0,
                    _opacity, _normalSmoothing, _surfaceMerge, _roughness, _depthBias, _debugMode);
            }

            _renderStatus = (rendered ? "Rendered · " : "Render unavailable · ") + _renderer.Status
                + (hasDepth ? " DSV-bound Control projection + scene depth." : " Live Control projection; scene-depth occlusion unavailable.");
            if (rendered)
            {
                Vector2 min = viewport.Pos;
                Vector2 max = viewport.Pos + viewport.Size;
                ImGui.GetBackgroundDrawList().AddImage(_renderer.TextureId, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF);
            }
        }
        catch (Exception ex)
        {
            _renderStatus = "3D overlay failed: " + ex.GetBaseException().Message;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _renderer.Dispose();
        _solver.ClearPlayerCollider();
        _solver.Clear();
    }
}
