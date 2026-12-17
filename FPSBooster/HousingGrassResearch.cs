using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FPSBooster;

/// <summary>
/// Experimental world-space housing grass. It deliberately does not resolve a plot number,
/// entrance position, frontage, or plot-layout array. Instead it captures the collision material
/// beneath the player, flood-fills the contiguous matching ground surface, and fits a bounded
/// axis-aligned square inside that surface. Ground heights are uploaded to the GPU so the grass
/// roots follow the sampled terrain.
/// </summary>
public sealed unsafe class HousingGrassResearch : IDisposable
{
    private const float RootHeightOffset = 0.025f;
    private const float SampleSpacing = 0.75f;
    private const float DefaultScanRadius = 15.0f;
    private const float RayStartHeight = 3.0f;
    private const float RayMaxDistance = 14.0f;
    private const float MinimumSurfaceNormalY = 0.82f;
    private const float MaximumAdjacentHeightDelta = 0.55f;
    private const float MinimumSquareWidth = 4.5f;
    private const int QueriesPerFrameworkUpdate = 80;
    private const int CollisionLayerMask = 1;

    private readonly IObjectTable _objectTable;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly FluidSimulationProbe _fluid;
    private readonly SceneDepthCaptureProbe _sceneDepth;
    private readonly HousingGrassGpuRenderer _renderer;

    private struct GroundSample
    {
        public bool Found;
        public Vector3 Point;
        public Vector3 Normal;
        public ulong Material;
        public string? ResourcePath;
        public ulong LayoutObjectId;
        public int ColliderType;
        public nint ColliderAddress;
    }

    private GroundSample[] _scanSamples = Array.Empty<GroundSample>();
    private bool[] _surfaceComponent = Array.Empty<bool>();
    private float[] _heightField = Array.Empty<float>();
    private int _scanSide;
    private int _scanCursor;
    private int _scanValidSamples;
    private int _componentSamples;
    private int _heightFieldSide;
    private bool _scanRunning;
    private bool _hasAutoFit;
    private bool _enabled;
    private bool _resumeEnabledAfterScan;
    private bool _showAutoFitBounds = true;
    private bool _wasOutdoor;
    private bool _disposed;

    private nint _territoryAddress;
    private Vector3 _scanOrigin;
    private Vector3 _fieldCenter;
    private float _fieldWidth;
    private float _fieldMinY;
    private float _fieldMaxY;
    private ulong _surfaceMaterial;
    private string _seedResourcePath = string.Empty;
    private string _seedColliderType = "unknown";
    private ulong _seedLayoutObjectId;
    private nint _seedColliderAddress;
    private string[] _scanMaterialSummary = Array.Empty<string>();
    private int _componentResourceCount;
    private int _componentLayoutObjectCount;
    private int _componentColliderCount;
    private string[] _componentResourcePaths = Array.Empty<string>();
    private float _scanRadius = DefaultScanRadius;
    private float _maximumFieldWidth = 16.0f;
    private float _bladeHeight = 0.30f;
    private float _bladeWidth = 0.024f;
    private float _windStrength = 0.055f;
    private float _windSpeed = 1.2f;
    private int _gridSide = 96;
    private string _status = "Enter an outdoor housing ward to scan the ground around the player.";

    public bool IsActive => _enabled && _hasAutoFit;

    public HousingGrassResearch(IObjectTable objectTable, IFramework framework, IPluginLog log,
        FluidSimulationProbe fluid, SceneDepthCaptureProbe sceneDepth)
    {
        _objectTable = objectTable;
        _framework = framework;
        _log = log;
        _fluid = fluid;
        _sceneDepth = sceneDepth;
        _renderer = new HousingGrassGpuRenderer();
        _framework.Update += OnFrameworkUpdate;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _framework.Update -= OnFrameworkUpdate;
        _enabled = false;
        _scanRunning = false;
        _hasAutoFit = false;
        _renderer.Dispose();
    }

    public void Draw()
    {
        bool inOutdoorHousing = TryGetOutdoorHousing(out nint territoryAddress);
        if (inOutdoorHousing)
        {
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), "Outdoor housing ward detected · plot identity not used");
        }
        else
        {
            ImGui.TextColored(new Vector4(1f, .65f, .35f, 1f), "Enter an outdoor housing ward to use Housing Grass.");
        }

        ImGui.TextDisabled("Scans the collision surface under you, finds its connected area, and fits a square inside it.");
        ImGui.Separator();

        float scanRadius = _scanRadius;
        if (ImGui.SliderFloat("Scan radius", ref scanRadius, 8f, 22f, "%.1f yalms"))
            _scanRadius = scanRadius;
        float maxWidth = _maximumFieldWidth;
        if (ImGui.SliderFloat("Maximum square width", ref maxWidth, 4.5f, 24f, "%.1f yalms"))
            _maximumFieldWidth = maxWidth;
        ImGui.TextDisabled($"Ground samples: {_scanSide} × {_scanSide} · spacing {SampleSpacing:0.00} yalms · {_scanSamples.Length:N0} raycasts per scan");

        bool canScan = inOutdoorHousing && !_scanRunning;
        if (!canScan) ImGui.BeginDisabled();
        if (ImGui.Button("Scan ground around player"))
            BeginScan(territoryAddress);
        if (!canScan) ImGui.EndDisabled();
        if (_scanRunning)
        {
            float progress = _scanSamples.Length > 0 ? (float)_scanCursor / _scanSamples.Length : 0f;
            ImGui.TextDisabled($"Scanning collision ground · {_scanCursor:N0}/{_scanSamples.Length:N0} ({progress:P0})");
        }

        ImGui.Separator();
        ImGui.Text("Detected surface");
        if (_hasAutoFit)
        {
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), $"Square fit · {_fieldWidth:0.00} × {_fieldWidth:0.00} yalms");
            ImGui.TextDisabled($"Seed material: 0x{_surfaceMaterial:X} · connected samples: {_componentSamples:N0} · usable hits: {_scanValidSamples:N0}");
            ImGui.TextDisabled($"Seed collider: {_seedColliderType} · LayoutObjectId: 0x{_seedLayoutObjectId:X}");
            ImGui.TextWrapped($"Seed resource: {(_seedResourcePath.Length > 0 ? _seedResourcePath : "(no mesh resource path)")}");
            ImGui.TextDisabled($"Component: {_componentResourceCount} mesh resources · {_componentLayoutObjectCount} layout objects · {_componentColliderCount} colliders");
            ImGui.TextDisabled($"Center: ({_fieldCenter.X:0.00}, {_fieldCenter.Y:0.00}, {_fieldCenter.Z:0.00}) · ground range {_fieldMinY:0.00}..{_fieldMaxY:0.00}");
            ImGui.Checkbox("Show fitted square", ref _showAutoFitBounds);
        }
        else if (!_scanRunning)
        {
            ImGui.TextColored(new Vector4(1f, .72f, .32f, 1f), _status);
            ImGui.TextDisabled("Stand on the surface you want to cover before scanning. The material under your feet seeds the connected-region search.");
        }

        ImGui.Separator();
        ImGui.Text("Grass appearance");
        int gridSide = _gridSide;
        if (ImGui.SliderInt("Clump grid side", ref gridSide, 20, 180))
            _gridSide = gridSide;
        ImGui.TextDisabled($"{_gridSide * _gridSide:N0} clumps · {_gridSide * _gridSide * 4L:N0} blades");
        float bladeHeight = _bladeHeight;
        if (ImGui.SliderFloat("Blade height", ref bladeHeight, 0.08f, 0.75f, "%.3f yalms"))
            _bladeHeight = bladeHeight;
        float bladeWidth = _bladeWidth;
        if (ImGui.SliderFloat("Blade width", ref bladeWidth, 0.006f, 0.08f, "%.3f yalms"))
            _bladeWidth = bladeWidth;
        float windStrength = _windStrength;
        if (ImGui.SliderFloat("Wind strength", ref windStrength, 0f, 0.25f, "%.3f yalms"))
            _windStrength = windStrength;
        float windSpeed = _windSpeed;
        if (ImGui.SliderFloat("Wind speed", ref windSpeed, 0f, 4f, "%.2f×"))
            _windSpeed = windSpeed;

        bool canToggle = inOutdoorHousing && !_scanRunning && _hasAutoFit;
        bool enabled = _enabled;
        if (!canToggle) ImGui.BeginDisabled();
        if (ImGui.Checkbox("Enable GPU grass", ref enabled))
        {
            _enabled = enabled;
            _status = enabled ? "GPU grass enabled." : "GPU grass disabled.";
        }
        if (!canToggle) ImGui.EndDisabled();

        if (ImGui.TreeNode("Surface scan diagnostics"))
        {
            ImGui.TextDisabled($"Territory pointer: 0x{_territoryAddress:X} · scan origin: ({_scanOrigin.X:0.00}, {_scanOrigin.Y:0.00}, {_scanOrigin.Z:0.00})");
            ImGui.TextDisabled($"Grid: {_scanSide} × {_scanSide} · cursor {_scanCursor}/{_scanSamples.Length} · valid {_scanValidSamples} · component {_componentSamples}");
            ImGui.TextDisabled($"Material: 0x{_surfaceMaterial:X} · field grid {_heightFieldSide} × {_heightFieldSide} · width {_fieldWidth:0.00}");
            ImGui.TextDisabled($"Seed collider: {_seedColliderType} · address 0x{_seedColliderAddress:X}");
            ImGui.TextDisabled($"Seed LayoutObjectId: 0x{_seedLayoutObjectId:X} · component resources/layouts/colliders: {_componentResourceCount}/{_componentLayoutObjectCount}/{_componentColliderCount}");
            ImGui.TextWrapped($"Seed resource: {(_seedResourcePath.Length > 0 ? _seedResourcePath : "(no mesh resource path)")}");
            if (_scanMaterialSummary.Length > 0 && ImGui.TreeNode($"Scan material histogram ({_scanMaterialSummary.Length} shown)"))
            {
                foreach (string materialLine in _scanMaterialSummary)
                    ImGui.TextDisabled(materialLine);
                ImGui.TreePop();
            }
            if (_componentResourcePaths.Length > 0 && ImGui.TreeNode($"Component resource paths ({_componentResourcePaths.Length} shown)"))
            {
                foreach (string path in _componentResourcePaths)
                    ImGui.TextWrapped(path);
                ImGui.TreePop();
            }
            ImGui.TextDisabled($"Ground min/max: {_fieldMinY:0.000} / {_fieldMaxY:0.000} · sample spacing {SampleSpacing:0.000}");
            ImGui.TextWrapped(_status);
            ImGui.TreePop();
        }

        ImGui.Separator();
        ImGui.Text("Status");
        ImGui.TextWrapped(_status);
        ImGui.TextDisabled(_renderer.Status);
    }

    /// <summary>Called from UiBuilder.Draw after scene-depth capture has processed the current frame.</summary>
    public void DrawOverlay()
    {
        if (_disposed || !_enabled || !_hasAutoFit)
            return;

        try
        {
            if (!TryGetOutdoorHousing(out nint territoryAddress) || territoryAddress != _territoryAddress)
            {
                _enabled = false;
                _hasAutoFit = false;
                _status = "Grass overlay stopped because the active outdoor housing territory changed.";
                return;
            }

            ID3D11Device? device = _fluid.Device;
            ID3D11DeviceContext? immediate = _fluid.ImmediateContext;
            if (!_fluid.IsCreated || device == null || immediate == null)
            {
                _status = "Waiting for shared Liquid Lab GPU resources.";
                return;
            }

            var viewport = ImGui.GetMainViewport();
            Vector2 viewportSize = viewport.Size;
            if (viewportSize.X <= 1f || viewportSize.Y <= 1f)
                return;

            if (!_sceneDepth.TryAcquireSelectedDepthSrv(out var depthSrv, out uint depthWidth, out uint depthHeight,
                    out _, out _, out Matrix4x4 controlViewProjection, out bool hasProjection, out string projectionStatus))
            {
                _status = "Waiting for a selected scene-depth SRV. " + projectionStatus;
                return;
            }

            using (depthSrv)
            {
                if (depthSrv == null || !hasProjection)
                {
                    _status = "Scene-depth SRV is available, but its matching DSV camera matrix is not.";
                    return;
                }

                if (_renderer.Render(device, immediate, depthSrv, depthWidth, depthHeight,
                        controlViewProjection, viewportSize, _fieldCenter, _fieldWidth, 0f,
                        RootHeightOffset, _gridSide, _bladeHeight, _bladeWidth, _windStrength, _windSpeed,
                        _heightField, _heightFieldSide))
                {
                    Vector2 min = viewport.Pos;
                    Vector2 max = viewport.Pos + viewport.Size;
                    var drawList = ImGui.GetBackgroundDrawList();
                    drawList.AddImage(_renderer.TextureId, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF);
                    if (_showAutoFitBounds)
                        DrawAutoFitBounds(drawList, viewport.Pos, viewportSize, controlViewProjection);
                    _status = $"Rendered ground-conforming grass · {_fieldWidth:0.0} × {_fieldWidth:0.0} yalms · material 0x{_surfaceMaterial:X} · per-pixel reversed-Z occlusion.";
                }
                else
                {
                    _status = _renderer.Status;
                }
            }
        }
        catch (Exception ex)
        {
            _status = "GPU grass overlay failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: GPU housing grass render failed.");
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed) return;
        try
        {
            if (!TryGetOutdoorHousing(out nint territoryAddress))
            {
                if (_wasOutdoor || _territoryAddress != 0)
                    ResetForTerritory(0);
                _wasOutdoor = false;
                return;
            }

            if (!_wasOutdoor || _territoryAddress != territoryAddress)
            {
                ResetForTerritory(territoryAddress);
                _wasOutdoor = true;
                BeginScan(territoryAddress);
            }

            if (_scanRunning)
                ProcessScanBatch();
        }
        catch (Exception ex)
        {
            _scanRunning = false;
            _enabled = false;
            _status = "Surface scan failed: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: housing grass surface scan failed.");
        }
    }

    private static bool TryGetOutdoorHousing(out nint territoryAddress)
    {
        territoryAddress = 0;
        HousingManager* manager = HousingManager.Instance();
        if (manager == null || manager->CurrentTerritory == null
            || manager->GetCurrentHousingTerritoryType() != HousingTerritoryType.Outdoor)
            return false;

        // This is only a territory-type gate. No plot, ward, division, or entrance identity is read.
        territoryAddress = (nint)manager->CurrentTerritory;
        return true;
    }

    private void ResetForTerritory(nint territoryAddress)
    {
        _enabled = false;
        _scanRunning = false;
        _hasAutoFit = false;
        _scanSamples = Array.Empty<GroundSample>();
        _surfaceComponent = Array.Empty<bool>();
        _heightField = Array.Empty<float>();
        _fieldCenter = default;
        _fieldWidth = 0f;
        _fieldMinY = 0f;
        _fieldMaxY = 0f;
        _surfaceMaterial = 0;
        _scanSide = 0;
        _scanCursor = 0;
        _scanValidSamples = 0;
        _componentSamples = 0;
        _heightFieldSide = 0;
        _seedResourcePath = string.Empty;
        _seedColliderType = "unknown";
        _seedLayoutObjectId = 0;
        _seedColliderAddress = 0;
        _scanMaterialSummary = Array.Empty<string>();
        _componentResourceCount = 0;
        _componentLayoutObjectCount = 0;
        _componentColliderCount = 0;
        _componentResourcePaths = Array.Empty<string>();
        _territoryAddress = territoryAddress;
        _status = territoryAddress == 0
            ? "Not in an outdoor housing ward."
            : "Outdoor housing ward detected. Preparing a collision surface scan.";
    }

    private void BeginScan(nint territoryAddress)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _status = "Cannot scan: local player is unavailable.";
            return;
        }

        _resumeEnabledAfterScan = _enabled;
        _enabled = false;
        _hasAutoFit = false;
        _scanOrigin = player.Position;
        _territoryAddress = territoryAddress;
        int halfSamples = Math.Max(1, (int)MathF.Ceiling(_scanRadius / SampleSpacing));
        _scanSide = halfSamples * 2 + 1;
        int sampleCount = checked(_scanSide * _scanSide);
        _scanSamples = new GroundSample[sampleCount];
        _surfaceComponent = new bool[sampleCount];
        _heightField = Array.Empty<float>();
        _heightFieldSide = 0;
        _fieldCenter = default;
        _fieldWidth = 0f;
        _fieldMinY = 0f;
        _fieldMaxY = 0f;
        _surfaceMaterial = 0;
        _seedResourcePath = string.Empty;
        _seedColliderType = "unknown";
        _seedLayoutObjectId = 0;
        _seedColliderAddress = 0;
        _scanMaterialSummary = Array.Empty<string>();
        _componentResourceCount = 0;
        _componentLayoutObjectCount = 0;
        _componentColliderCount = 0;
        _componentResourcePaths = Array.Empty<string>();
        _scanCursor = 0;
        _scanValidSamples = 0;
        _componentSamples = 0;
        _scanRunning = true;
        _status = $"Scanning {_scanSide} × {_scanSide} ground points around the player; matching the seed collision material.";
    }

    private void ProcessScanBatch()
    {
        if (!_scanRunning || _scanSide < 3 || _scanSamples.Length == 0)
            return;

        int half = _scanSide / 2;
        int end = Math.Min(_scanCursor + QueriesPerFrameworkUpdate, _scanSamples.Length);
        for (; _scanCursor < end; _scanCursor++)
        {
            int x = _scanCursor % _scanSide;
            int z = _scanCursor / _scanSide;
            Vector3 query = new(
                _scanOrigin.X + (x - half) * SampleSpacing,
                _scanOrigin.Y,
                _scanOrigin.Z + (z - half) * SampleSpacing);

            if (!CollisionProbe.TrySampleGroundPoint(query, RayStartHeight, RayMaxDistance,
                    CollisionLayerMask, out Vector3 hitPoint, out Vector3 normal, out ulong material,
                    out string resourcePath, out ulong layoutObjectId, out int colliderType, out nint colliderAddress))
                continue;

            if (!IsFinite(hitPoint) || !IsFinite(normal) || normal.Y < MinimumSurfaceNormalY)
                continue;

            _scanSamples[_scanCursor] = new GroundSample
            {
                Found = true,
                Point = hitPoint,
                Normal = Vector3.Normalize(normal),
                Material = material,
                ResourcePath = resourcePath,
                LayoutObjectId = layoutObjectId,
                ColliderType = colliderType,
                ColliderAddress = colliderAddress,
            };
            _scanValidSamples++;
        }

        if (_scanCursor >= _scanSamples.Length)
            FinishScan();
    }

    private void FinishScan()
    {
        _scanRunning = false;
        CollectScanMaterialSummary();
        int half = _scanSide / 2;
        int seedX = half;
        int seedZ = half;
        if (!FindSeedSample(ref seedX, ref seedZ))
        {
            _status = $"No usable ground hit near the player's feet ({_scanValidSamples:N0}/{_scanSamples.Length:N0} valid samples). Move onto the surface and scan again.";
            _enabled = false;
            return;
        }

        GroundSample seed = _scanSamples[seedZ * _scanSide + seedX];
        _surfaceMaterial = seed.Material;
        _surfaceComponent = new bool[_scanSamples.Length];
        int[] queue = new int[_scanSamples.Length];
        int head = 0;
        int tail = 0;
        int seedIndex = seedZ * _scanSide + seedX;
        _surfaceComponent[seedIndex] = true;
        queue[tail++] = seedIndex;

        while (head < tail)
        {
            int index = queue[head++];
            int x = index % _scanSide;
            int z = index / _scanSide;
            TryVisit(x - 1, z, index);
            TryVisit(x + 1, z, index);
            TryVisit(x, z - 1, index);
            TryVisit(x, z + 1, index);
        }

        _componentSamples = tail;
        CollectComponentDiagnostics(seed);
        if (!TryFitLargestSquare(seedX, seedZ, out int left, out int top, out int bestSide))
        {
            _hasAutoFit = false;
            _enabled = false;
            _status = $"Found {_componentSamples:N0} connected samples with material 0x{_surfaceMaterial:X}, but no square at least {MinimumSquareWidth:0.0} yalms wide fits around the seed. Try a larger open surface or scan from its center.";
            return;
        }

        _heightFieldSide = bestSide;
        _heightField = new float[bestSide * bestSide];
        float minY = float.MaxValue;
        float maxY = float.MinValue;
        double sumY = 0.0;
        for (int z = 0; z < bestSide; z++)
        {
            for (int x = 0; x < bestSide; x++)
            {
                GroundSample sample = _scanSamples[(top + z) * _scanSide + left + x];
                float y = sample.Point.Y;
                _heightField[z * bestSide + x] = y;
                minY = MathF.Min(minY, y);
                maxY = MathF.Max(maxY, y);
                sumY += y;
            }
        }

        float centerGridX = left + (bestSide - 1) * 0.5f;
        float centerGridZ = top + (bestSide - 1) * 0.5f;
        float centerX = _scanOrigin.X + (centerGridX - half) * SampleSpacing;
        float centerZ = _scanOrigin.Z + (centerGridZ - half) * SampleSpacing;
        float centerY = (float)(sumY / _heightField.Length);
        _fieldCenter = new Vector3(centerX, centerY, centerZ);
        _fieldWidth = (bestSide - 1) * SampleSpacing;
        _fieldMinY = minY;
        _fieldMaxY = maxY;
        _hasAutoFit = true;
        _enabled = _resumeEnabledAfterScan;
        _resumeEnabledAfterScan = false;
        _status = $"Fitted {_fieldWidth:0.00}-yalm square inside {_componentSamples:N0} connected samples (material 0x{_surfaceMaterial:X}, {_componentResourceCount} mesh resources); ground height range {minY:0.00}..{maxY:0.00}.";
        _log.Information("FPSBooster: housing grass surface fit material=0x{Material:X} validSamples={ValidSamples} componentSamples={ComponentSamples} fieldGrid={FieldGrid} width={Width:0.00} center=({X:0.00},{Y:0.00},{Z:0.00}) heightRange={MinY:0.00}..{MaxY:0.00}.",
            _surfaceMaterial, _scanValidSamples, _componentSamples, _heightFieldSide, _fieldWidth,
            _fieldCenter.X, _fieldCenter.Y, _fieldCenter.Z, _fieldMinY, _fieldMaxY);
        return;

        void TryVisit(int x, int z, int fromIndex)
        {
            if ((uint)x >= (uint)_scanSide || (uint)z >= (uint)_scanSide)
                return;
            int candidateIndex = z * _scanSide + x;
            if (_surfaceComponent[candidateIndex])
                return;

            GroundSample candidate = _scanSamples[candidateIndex];
            if (!candidate.Found || candidate.Material != _surfaceMaterial)
                return;

            GroundSample from = _scanSamples[fromIndex];
            if (MathF.Abs(candidate.Point.Y - from.Point.Y) > MathF.Max(MaximumAdjacentHeightDelta, SampleSpacing * 0.72f))
                return;
            if (Vector3.Dot(candidate.Normal, from.Normal) < 0.78f)
                return;

            _surfaceComponent[candidateIndex] = true;
            queue[tail++] = candidateIndex;
        }
    }

    private void CollectScanMaterialSummary()
    {
        var counts = new Dictionary<ulong, int>();
        foreach (GroundSample sample in _scanSamples)
        {
            if (!sample.Found)
                continue;
            counts.TryGetValue(sample.Material, out int count);
            counts[sample.Material] = count + 1;
        }

        var ordered = new List<KeyValuePair<ulong, int>>(counts);
        ordered.Sort((a, b) => b.Value.CompareTo(a.Value));
        int take = Math.Min(8, ordered.Count);
        _scanMaterialSummary = new string[take];
        for (int i = 0; i < take; i++)
            _scanMaterialSummary[i] = $"0x{ordered[i].Key:X16} · {ordered[i].Value:N0} hits";
    }

    private void CollectComponentDiagnostics(in GroundSample seed)
    {
        _seedResourcePath = seed.ResourcePath ?? string.Empty;
        _seedLayoutObjectId = seed.LayoutObjectId;
        _seedColliderAddress = seed.ColliderAddress;
        _seedColliderType = seed.ColliderType >= 0
            ? ((ColliderType)seed.ColliderType).ToString()
            : "unknown";

        var resourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resourcePaths = new List<string>(8);
        var layoutObjects = new HashSet<ulong>();
        var colliders = new HashSet<nint>();
        for (int i = 0; i < _surfaceComponent.Length; i++)
        {
            if (!_surfaceComponent[i])
                continue;

            GroundSample sample = _scanSamples[i];
            if (!string.IsNullOrWhiteSpace(sample.ResourcePath) && resourceSet.Add(sample.ResourcePath)
                && resourcePaths.Count < 8)
                resourcePaths.Add(sample.ResourcePath);
            if (sample.LayoutObjectId != 0)
                layoutObjects.Add(sample.LayoutObjectId);
            if (sample.ColliderAddress != 0)
                colliders.Add(sample.ColliderAddress);
        }

        _componentResourceCount = resourceSet.Count;
        _componentLayoutObjectCount = layoutObjects.Count;
        _componentColliderCount = colliders.Count;
        _componentResourcePaths = resourcePaths.ToArray();
    }

    private bool FindSeedSample(ref int seedX, ref int seedZ)
    {
        int directIndex = seedZ * _scanSide + seedX;
        if (_scanSamples[directIndex].Found)
            return true;

        int bestX = -1;
        int bestZ = -1;
        float bestDistanceSquared = float.MaxValue;
        for (int z = Math.Max(0, seedZ - 2); z <= Math.Min(_scanSide - 1, seedZ + 2); z++)
        {
            for (int x = Math.Max(0, seedX - 2); x <= Math.Min(_scanSide - 1, seedX + 2); x++)
            {
                if (!_scanSamples[z * _scanSide + x].Found)
                    continue;
                float dx = x - seedX;
                float dz = z - seedZ;
                float distanceSquared = dx * dx + dz * dz;
                if (distanceSquared >= bestDistanceSquared)
                    continue;
                bestDistanceSquared = distanceSquared;
                bestX = x;
                bestZ = z;
            }
        }

        if (bestX < 0)
            return false;
        seedX = bestX;
        seedZ = bestZ;
        return true;
    }

    private bool TryFitLargestSquare(int seedX, int seedZ, out int bestLeft, out int bestTop, out int bestSide)
    {
        bestLeft = 0;
        bestTop = 0;
        bestSide = 0;
        int maxNodeSide = Math.Max(2, (int)MathF.Floor(_maximumFieldWidth / SampleSpacing) + 1);
        int minimumNodeSide = Math.Max(2, (int)MathF.Ceiling(MinimumSquareWidth / SampleSpacing) + 1);
        int[] previous = new int[_scanSide];
        int[] current = new int[_scanSide];
        float bestCenterDistanceSquared = float.MaxValue;

        for (int z = 0; z < _scanSide; z++)
        {
            Array.Clear(current);
            for (int x = 0; x < _scanSide; x++)
            {
                int index = z * _scanSide + x;
                if (!_surfaceComponent[index])
                    continue;

                int side = 1;
                if (x > 0 && z > 0)
                    side += Math.Min(previous[x], Math.Min(current[x - 1], previous[x - 1]));
                side = Math.Min(side, maxNodeSide);
                current[x] = side;
                if (side < minimumNodeSide)
                    continue;

                int left = x - side + 1;
                int top = z - side + 1;
                if (seedX < left || seedX > x || seedZ < top || seedZ > z)
                    continue;

                float centerX = (left + x) * 0.5f;
                float centerZ = (top + z) * 0.5f;
                float dx = centerX - seedX;
                float dz = centerZ - seedZ;
                float distanceSquared = dx * dx + dz * dz;
                if (side > bestSide || (side == bestSide && distanceSquared < bestCenterDistanceSquared))
                {
                    bestSide = side;
                    bestLeft = left;
                    bestTop = top;
                    bestCenterDistanceSquared = distanceSquared;
                }
            }

            (previous, current) = (current, previous);
        }

        return bestSide >= minimumNodeSide && (bestSide - 1) * SampleSpacing >= MinimumSquareWidth;
    }

    private void DrawAutoFitBounds(ImDrawListPtr drawList, Vector2 viewportPosition, Vector2 viewportSize, Matrix4x4 viewProjection)
    {
        float half = _fieldWidth * 0.5f;
        int last = _heightFieldSide - 1;
        float y00 = _heightField.Length > 0 ? _heightField[0] : _fieldCenter.Y;
        float y10 = _heightField.Length > 0 ? _heightField[last] : _fieldCenter.Y;
        float y11 = _heightField.Length > 0 ? _heightField[last * _heightFieldSide + last] : _fieldCenter.Y;
        float y01 = _heightField.Length > 0 ? _heightField[last * _heightFieldSide] : _fieldCenter.Y;
        Vector3[] corners =
        {
            new(_fieldCenter.X - half, y00 + RootHeightOffset + 0.02f, _fieldCenter.Z - half),
            new(_fieldCenter.X + half, y10 + RootHeightOffset + 0.02f, _fieldCenter.Z - half),
            new(_fieldCenter.X + half, y11 + RootHeightOffset + 0.02f, _fieldCenter.Z + half),
            new(_fieldCenter.X - half, y01 + RootHeightOffset + 0.02f, _fieldCenter.Z + half),
        };
        Vector2[] screen = new Vector2[4];
        bool[] visible = new bool[4];
        for (int i = 0; i < 4; i++)
            visible[i] = TryProjectWorld(corners[i], viewProjection, viewportPosition, viewportSize, out screen[i]);

        const uint color = 0xFF32D8F2;
        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) & 3;
            if (visible[i] && visible[next])
                drawList.AddLine(screen[i], screen[next], color, 2f);
        }
    }

    private static bool TryProjectWorld(Vector3 world, Matrix4x4 viewProjection, Vector2 viewportPosition, Vector2 viewportSize, out Vector2 screen)
    {
        Vector4 clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
        if (!float.IsFinite(clip.W) || clip.W <= 0.001f)
        {
            screen = default;
            return false;
        }

        float invW = 1f / clip.W;
        float ndcX = clip.X * invW;
        float ndcY = clip.Y * invW;
        if (!float.IsFinite(ndcX) || !float.IsFinite(ndcY))
        {
            screen = default;
            return false;
        }

        screen = viewportPosition + new Vector2((ndcX + 1f) * 0.5f * viewportSize.X,
            (1f - ndcY) * 0.5f * viewportSize.Y);
        return true;
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>Procedural GPU renderer for a deterministic square field of crossed grass blades.</summary>
internal sealed unsafe class HousingGrassGpuRenderer : IDisposable
{
    private const int ParameterTexelCount = 8;

    private const string ShaderSource = """
        Texture2D<float> SceneDepth : register(t0);
        Texture2D<float4> Parameters : register(t1);
        Texture2D<float> GroundHeight : register(t2);

        uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352d;
            x ^= x >> 15;
            x *= 0x846ca68b;
            x ^= x >> 16;
            return x;
        }

        float Random01(uint seed)
        {
            return (Hash(seed) & 0x00ffffff) * (1.0 / 16777216.0);
        }

        struct VertexOutput
        {
            float4 Position : SV_Position;
            float HeightT : TEXCOORD0;
            float Variation : TEXCOORD1;
            float3 Normal : TEXCOORD2;
        };

        VertexOutput VSMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
        {
            float4 m0 = Parameters.Load(int3(0, 0, 0));
            float4 m1 = Parameters.Load(int3(1, 0, 0));
            float4 m2 = Parameters.Load(int3(2, 0, 0));
            float4 m3 = Parameters.Load(int3(3, 0, 0));
            float4 field = Parameters.Load(int3(4, 0, 0)); // world-space field center X/Z, root lift, field width
            float4 layout = Parameters.Load(int3(5, 0, 0)); // width, yaw, clump grid side, ground-height grid side
            float4 blade = Parameters.Load(int3(6, 0, 0)); // height, width, wind strength, time

            uint gridSide = max(1u, (uint)round(layout.z));
            uint column = instanceId % gridSide;
            uint row = instanceId / gridSide;
            uint seed = instanceId * 747796405u + 2891336453u;
            float jitterX = Random01(seed + 17u);
            float jitterZ = Random01(seed + 53u);
            float yaw = Random01(seed + 89u) * 6.28318530718;
            float scale = lerp(0.72, 1.30, Random01(seed + 131u));
            float variation = Random01(seed + 197u);
            float phase = Random01(seed + 251u) * 6.28318530718;

            float localX = ((column + jitterX) / gridSide - 0.5) * layout.x;
            float localZ = ((row + jitterZ) / gridSide - 0.5) * layout.x;
            float fieldCos = cos(layout.y);
            float fieldSin = sin(layout.y);
            float2 localXZ = float2(localX, localZ);
            float2 heightUv = saturate(localXZ / max(layout.x, 0.001) + 0.5);
            uint heightSide = max(2u, (uint)round(layout.w));
            float2 heightCoord = heightUv * (heightSide - 1u);
            int2 heightA = (int2)floor(heightCoord);
            int maxHeightCoord = (int)heightSide - 1;
            int2 heightB = min(heightA + 1, int2(maxHeightCoord, maxHeightCoord));
            float2 heightFraction = frac(heightCoord);
            float h00 = GroundHeight.Load(int3(heightA.x, heightA.y, 0));
            float h10 = GroundHeight.Load(int3(heightB.x, heightA.y, 0));
            float h01 = GroundHeight.Load(int3(heightA.x, heightB.y, 0));
            float h11 = GroundHeight.Load(int3(heightB.x, heightB.y, 0));
            float groundY = lerp(lerp(h00, h10, heightFraction.x),
                                 lerp(h01, h11, heightFraction.x), heightFraction.y);
            float3 clumpBase = field.xyz + float3(
                localX * fieldCos - localZ * fieldSin,
                0.0,
                localX * fieldSin + localZ * fieldCos);
            clumpBase.y = groundY + field.y;

            uint bladeIndex = vertexId / 6u;
            uint corner = vertexId % 6u;
            float sideSign;
            float heightT;
            if (corner == 0u)      { sideSign = -1.0; heightT = 0.0; }
            else if (corner == 1u) { sideSign =  1.0; heightT = 0.0; }
            else if (corner == 2u) { sideSign = -0.12; heightT = 1.0; }
            else if (corner == 3u) { sideSign = -0.12; heightT = 1.0; }
            else if (corner == 4u) { sideSign =  1.0; heightT = 0.0; }
            else                   { sideSign =  0.12; heightT = 1.0; }

            float bladeYaw = yaw + bladeIndex * 0.78539816339;
            float2 across = float2(cos(bladeYaw), sin(bladeYaw));
            float2 forward = float2(-across.y, across.x);
            float bladeWidth = blade.y * scale * lerp(0.72, 1.25, Random01(seed + bladeIndex * 23u + 301u));
            float bladeHeight = blade.x * scale * lerp(0.70, 1.28, Random01(seed + bladeIndex * 29u + 359u));
            float bladeOffset = ((float)bladeIndex - 1.5) * bladeWidth * 0.45;
            float wind = sin(blade.w * 1.7 + phase + clumpBase.x * 0.18 + clumpBase.z * 0.13) * blade.z;
            float bend = heightT * heightT;

            float3 world = clumpBase;
            world.xz += across * (bladeOffset + sideSign * bladeWidth * 0.5);
            world.xz += forward * (wind * bend + sideSign * bladeWidth * 0.08);
            world.y += bladeHeight * heightT;

            float3 bladeDirection = normalize(float3(forward.x * (wind + 0.04), max(bladeHeight, 0.001), forward.y * (wind + 0.04)));
            float3 normal = normalize(cross(float3(across.x, 0.0, across.y), bladeDirection));
            float4 world4 = float4(world, 1.0);
            float4 clip = float4(dot(world4, m0), dot(world4, m1), dot(world4, m2), dot(world4, m3));

            VertexOutput output;
            output.Position = clip;
            output.HeightT = heightT;
            output.Variation = saturate(variation * 0.65 + Random01(seed + bladeIndex * 7u) * 0.35);
            output.Normal = normal;
            return output;
        }

        float4 PSMain(VertexOutput input) : SV_Target
        {
            float4 screen = Parameters.Load(int3(7, 0, 0)); // output target width/height, depth width/height
            float2 uv = input.Position.xy / max(screen.xy, float2(1.0, 1.0));
            int2 depthSize = max(int2(screen.zw), int2(1, 1));
            int2 pixel = clamp(int2(uv * screen.zw), int2(0, 0), depthSize - 1);
            float sceneDepth = SceneDepth.Load(int3(pixel, 0));

            // FFXIV uses reversed-Z: a larger scene value is closer to the camera.
            // Reject a blade fragment only when scene geometry is strictly in front of it.
            if (sceneDepth > 0.000001 && sceneDepth > input.Position.z)
                clip(-1.0);

            float3 lightDirection = normalize(float3(-0.35, 0.82, -0.45));
            float diffuse = abs(dot(normalize(input.Normal), lightDirection));
            float lighting = 0.52 + diffuse * 0.48;
            float hue = lerp(0.78, 1.22, input.Variation);
            float3 baseColor = lerp(float3(0.035, 0.105, 0.018), float3(0.105, 0.255, 0.035), input.Variation);
            float tipLight = lerp(0.78, 1.18, input.HeightT);
            float3 color = saturate(baseColor * hue * lighting * tipLight);
            return float4(color, 1.0);
        }
        """;

    private readonly float[] _parameters = new float[ParameterTexelCount * 4];
    private ID3D11DeviceContext? _deferredContext;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11Texture2D? _parameterTexture;
    private ID3D11ShaderResourceView? _parameterSrv;
    private ID3D11Texture2D? _heightTexture;
    private ID3D11ShaderResourceView? _heightSrv;
    private int _heightTextureSide;
    private ID3D11Texture2D? _outputTexture;
    private ID3D11ShaderResourceView? _outputSrv;
    private ID3D11RenderTargetView? _outputRtv;
    private ID3D11RasterizerState? _rasterizerState;
    private nint _devicePointer;
    private uint _outputWidth;
    private uint _outputHeight;
    private double _clockSeconds;
    private DateTime _lastFrameUtc;
    private string _status = "GPU grass renderer has not been initialized.";
    private bool _disposed;

    public HousingGrassGpuRenderer() { }

    public ImTextureID TextureId
    {
        get
        {
            nint pointer = _outputSrv?.NativePointer ?? 0;
            return Unsafe.As<nint, ImTextureID>(ref pointer);
        }
    }

    public string Status => _status;

    public bool Render(ID3D11Device device, ID3D11DeviceContext immediate, ID3D11ShaderResourceView sceneDepthSrv,
        uint depthWidth, uint depthHeight, Matrix4x4 viewProjection, Vector2 viewportSize,
        Vector3 fieldCenter, float fieldWidth, float fieldYawDegrees, float rootHeightOffset,
        int gridSide, float bladeHeight, float bladeWidth, float windStrength, float windSpeed,
        float[] groundHeights, int heightFieldSide)
    {
        if (_disposed || sceneDepthSrv == null || depthWidth == 0 || depthHeight == 0
            || viewportSize.X <= 1f || viewportSize.Y <= 1f || gridSide < 1
            || groundHeights == null || heightFieldSide < 2 || groundHeights.Length != heightFieldSide * heightFieldSide
            || !float.IsFinite(fieldWidth) || fieldWidth <= 0f)
        {
            _status = "Invalid renderer inputs or missing scene depth.";
            return false;
        }

        try
        {
            EnsurePipeline(device);
            EnsureHeightField(device, heightFieldSide);
            uint width = checked((uint)Math.Clamp((int)MathF.Ceiling(viewportSize.X), 1, 4096));
            uint height = checked((uint)Math.Clamp((int)MathF.Ceiling(viewportSize.Y), 1, 4096));
            EnsureOutput(device, width, height);
            if (_outputRtv == null || _outputSrv == null || _parameterSrv == null || _heightSrv == null || _deferredContext == null
                || _vertexShader == null || _pixelShader == null)
            {
                _status = "GPU grass pipeline resources are incomplete.";
                return false;
            }

            DateTime now = DateTime.UtcNow;
            if (_lastFrameUtc != DateTime.MinValue)
                _clockSeconds += Math.Clamp((now - _lastFrameUtc).TotalSeconds, 0.0, 0.1);
            _lastFrameUtc = now;

            // System.Numerics.Vector4.Transform uses a row-vector transform. Store matrix columns so
            // dot(world, columnN) reproduces the exact C# clip X/Y/Z/W components in HLSL.
            _parameters[0] = viewProjection.M11; _parameters[1] = viewProjection.M21; _parameters[2] = viewProjection.M31; _parameters[3] = viewProjection.M41;
            _parameters[4] = viewProjection.M12; _parameters[5] = viewProjection.M22; _parameters[6] = viewProjection.M32; _parameters[7] = viewProjection.M42;
            _parameters[8] = viewProjection.M13; _parameters[9] = viewProjection.M23; _parameters[10] = viewProjection.M33; _parameters[11] = viewProjection.M43;
            _parameters[12] = viewProjection.M14; _parameters[13] = viewProjection.M24; _parameters[14] = viewProjection.M34; _parameters[15] = viewProjection.M44;
            // field.y carries the small root lift; each individual base Y comes from GroundHeight.
            _parameters[16] = fieldCenter.X; _parameters[17] = rootHeightOffset; _parameters[18] = fieldCenter.Z; _parameters[19] = fieldWidth;
            _parameters[20] = fieldWidth; _parameters[21] = fieldYawDegrees * (MathF.PI / 180f); _parameters[22] = gridSide; _parameters[23] = heightFieldSide;
            _parameters[24] = bladeHeight; _parameters[25] = bladeWidth; _parameters[26] = windStrength; _parameters[27] = (float)_clockSeconds * windSpeed;
            _parameters[28] = _outputWidth; _parameters[29] = _outputHeight; _parameters[30] = depthWidth; _parameters[31] = depthHeight;

            fixed (float* parameterPointer = _parameters)
                immediate.UpdateSubresource(_parameterTexture!, 0u, null, (IntPtr)parameterPointer, ParameterTexelCount * 16u, ParameterTexelCount * 16u);
            fixed (float* heightPointer = groundHeights)
            {
                uint rowPitch = checked((uint)(heightFieldSide * sizeof(float)));
                uint depthPitch = checked(rowPitch * (uint)heightFieldSide);
                immediate.UpdateSubresource(_heightTexture!, 0u, null, (IntPtr)heightPointer, rowPitch, depthPitch);
            }

            immediate.ClearRenderTargetView(_outputRtv, new Color4(0f, 0f, 0f, 0f));

            _deferredContext!.OMSetRenderTargets(_outputRtv);
            _deferredContext.RSSetViewport(0f, 0f, _outputWidth, _outputHeight);
            _deferredContext.RSSetState(_rasterizerState);
            _deferredContext.IASetInputLayout(null);
            _deferredContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _deferredContext.VSSetShader(_vertexShader!);
            _deferredContext.PSSetShader(_pixelShader!);
            // Parameters is declared at t1 in HLSL. Keep the vertex-stage binding aligned
            // with that register; binding at t0 leaves every VS parameter read unbound and
            // collapses the generated world-space blades even though DrawInstanced succeeds.
            _deferredContext.VSSetShaderResources(1, new[] { _parameterSrv! });
            _deferredContext.VSSetShaderResources(2, new[] { _heightSrv! });
            _deferredContext.PSSetShaderResources(0, new[] { sceneDepthSrv, _parameterSrv! });
            _deferredContext.DrawInstanced(24u, checked((uint)(gridSide * gridSide)), 0u, 0u);
            _deferredContext.VSUnsetShaderResources(1, 2);
            _deferredContext.PSUnsetShaderResources(0, 2);
            _deferredContext.UnsetRenderTargets();

            using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);
            immediate.ExecuteCommandList(commandList, true);

            _status = $"Rendered {gridSide * gridSide:N0} clumps / {gridSide * gridSide * 4L:N0} blades · ground height field {heightFieldSide}×{heightFieldSide} · target {_outputWidth}×{_outputHeight} · scene depth {depthWidth}×{depthHeight} · DSV-bound Control VP · reversed-Z occlusion.";
            return true;
        }
        catch (Exception ex)
        {
            _status = "GPU grass render failed: " + ex.GetBaseException().Message;
            return false;
        }
    }

    private void EnsurePipeline(ID3D11Device device)
    {
        if (_devicePointer != device.NativePointer)
        {
            ReleaseGpuResources();
            _devicePointer = device.NativePointer;
        }

        _deferredContext ??= device.CreateDeferredContext();
        _vertexShader ??= device.CreateVertexShader(ShaderCompiler.Compile(ShaderSource, "VSMain", "vs_5_0"));
        _pixelShader ??= device.CreatePixelShader(ShaderCompiler.Compile(ShaderSource, "PSMain", "ps_5_0"));
        _rasterizerState ??= device.CreateRasterizerState(RasterizerDescription.CullNone);
        if (_parameterTexture == null || _parameterSrv == null)
        {
            _parameterTexture = device.CreateTexture2D(Format.R32G32B32A32_Float,
                ParameterTexelCount, 1, arraySize: 1, mipLevels: 1, initialData: null,
                bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _parameterSrv = device.CreateShaderResourceView(_parameterTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
    }

    private void EnsureHeightField(ID3D11Device device, int side)
    {
        if (_heightTexture != null && _heightSrv != null && _heightTextureSide == side)
            return;

        _heightSrv?.Dispose(); _heightSrv = null;
        _heightTexture?.Dispose(); _heightTexture = null;
        _heightTexture = device.CreateTexture2D(Format.R32_Float,
            (uint)side, (uint)side, arraySize: 1, mipLevels: 1, initialData: null,
            bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _heightSrv = device.CreateShaderResourceView(_heightTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
        _heightTextureSide = side;
    }

    private void EnsureOutput(ID3D11Device device, uint width, uint height)
    {
        if (_outputTexture != null && _outputSrv != null && _outputRtv != null
            && _outputWidth == width && _outputHeight == height)
            return;

        ReleaseOutput();
        _outputTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm,
            width, height, arraySize: 1, mipLevels: 1, initialData: null,
            bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
        _outputSrv = device.CreateShaderResourceView(_outputTexture,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        _outputRtv = device.CreateRenderTargetView(_outputTexture,
            new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
        _outputWidth = width;
        _outputHeight = height;
    }

    private void ReleaseOutput()
    {
        _outputRtv?.Dispose(); _outputRtv = null;
        _outputSrv?.Dispose(); _outputSrv = null;
        _outputTexture?.Dispose(); _outputTexture = null;
        _outputWidth = 0;
        _outputHeight = 0;
    }

    private void ReleaseGpuResources()
    {
        ReleaseOutput();
        _rasterizerState?.Dispose(); _rasterizerState = null;
        _heightSrv?.Dispose(); _heightSrv = null;
        _heightTexture?.Dispose(); _heightTexture = null;
        _heightTextureSide = 0;
        _parameterSrv?.Dispose(); _parameterSrv = null;
        _parameterTexture?.Dispose(); _parameterTexture = null;
        _pixelShader?.Dispose(); _pixelShader = null;
        _vertexShader?.Dispose(); _vertexShader = null;
        _deferredContext?.Dispose(); _deferredContext = null;
        _devicePointer = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseGpuResources();
    }
}
