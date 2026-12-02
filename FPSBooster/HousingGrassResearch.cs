using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FPSBooster;

/// <summary>
/// Experimental world-space housing grass. A procedural crossed-blade mesh is generated in
/// the vertex shader from SV_InstanceID and rendered into a plugin-owned transparent target.
/// Plot placement is derived from the active native OutdoorAreaLayoutData instead of manual
/// player capture / width / rotation controls.
/// </summary>
public sealed unsafe class HousingGrassResearch : IDisposable
{
    private const float RootHeightOffset = 0.025f;
    private const float PlotEdgeInset = 4.0f;
    private const float PlotFootprintScale = 0.82f;
    // Do not decide which side of the entrance is the yard while the player is still
    // standing in/just outside the gate trigger. Wait until they are clearly inside.
    private const float MinimumInteriorDepth = 6.5f;
    private const int PlotsPerDivision = 30;
    private const int TotalHousingPlots = PlotsPerDivision * 2;

    private readonly IObjectTable _objectTable;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly FluidSimulationProbe _fluid;
    private readonly SceneDepthCaptureProbe _sceneDepth;
    private readonly HousingGrassGpuRenderer _renderer;

    private Vector3 _plotCenter;
    private Vector3 _plotEntrance;
    private nint _plotTerritory;
    private sbyte _plotIndex = -1;
    private byte _plotDivision;
    private sbyte _apiPlotIndex = -1;
    private byte _apiHousePlotIndex = byte.MaxValue;
    private ushort _apiHouseTerritoryId;
    private sbyte _apiWardIndex = -1;
    private byte _apiDivision;
    private int _plotLayoutIndex = -1;
    private int _layoutSpanLength;
    private int _divisionSliceStart;
    private string _layoutSource = "Not resolved";
    private string _plotIndexMapping = "Not resolved";
    private nint _lastTerritory;
    private sbyte _lastPlot = -1;
    private byte _lastDivision;
    private float _plotWidth;
    private float _neighborPitch;
    private float _plotYawDegrees;
    private float _entrancePlayerDistance;
    private float _plotGroundY;
    private float _playerYAtFit;
    private Vector3 _groundSampleOrigin;
    private float _groundSampleMinY;
    private float _groundSampleMaxY;
    private int _groundSampleCount;
    private float _frontageProjection;
    private Vector2 _frontageAxis;
    private bool _reverseYardSideForDiagnostics;
    private float _entranceVfxY;
    private float _entranceToCenterOffset;
    private int _axisSupportCount;
    private int _axisValidAnchorCount;
    private float _axisNearestAnchorDistance;
    private string _axisBasis = "Not resolved";
    private float _yardSideProjection;
    private float _yardSideConfidence;
    private string _yardSideBasis = "Not resolved";
    private Vector2 _inwardDirection;
    private Vector3 _playerFitPosition;
    private int _neighborCount;
    private string _fitBasis = "Not fitted";
    private string _plotSizeName = "Unknown";
    private string _lastAnchorFailureLog = string.Empty;
    private float _bladeHeight = 0.30f;
    private float _bladeWidth = 0.024f;
    private float _windStrength = 0.055f;
    private float _windSpeed = 1.2f;
    private int _gridSide = 96;
    private bool _hasAutoFit;
    private bool _showAutoFitBounds = true;
    private bool _enabled;
    private bool _disposed;
    private string _status = "Waiting for an outdoor housing plot and its native layout data.";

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
        _hasAutoFit = false;
        _renderer.Dispose();
    }

    public void Draw()
    {
        ImGui.TextDisabled("Experimental GPU-instanced grass for housing plots.");
        ImGui.Separator();

        bool inPlot = TryGetOutdoorPlot(out var territory, out var plotIndex, out var division);
        if (inPlot)
        {
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), $"Outdoor plot detected · {GetDivisionName(division)} · plot {GetLocalPlotNumber(plotIndex, division)}");
            if (!_hasAutoFit || _plotTerritory != (nint)territory || _plotIndex != plotIndex || _plotDivision != division)
                TryAutoFitPlot(territory, plotIndex, division);
        }
        else
        {
            _enabled = false;
            ImGui.TextColored(new Vector4(1f, .65f, .35f, 1f), "Enter a housing plot exterior to calculate its footprint.");
        }

        if (ImGui.TreeNode("Plot detection diagnostics"))
        {
            ImGui.TextDisabled($"Territory: 0x{(nint)territory:X} · ward {_apiWardIndex} · division {_apiDivision}");
            ImGui.TextDisabled($"GetCurrentPlot: {_apiPlotIndex} · HouseId plot: {_apiHousePlotIndex} · territory ID: {_apiHouseTerritoryId}");
            if (_plotLayoutIndex >= 0)
            {
                ImGui.TextDisabled($"Layout: {_layoutSource} · slot {_plotLayoutIndex} · ward slot {_plotIndex}");
                ImGui.TextDisabled($"Mapping: {_plotIndexMapping} · array length {_layoutSpanLength} · division slice [{_divisionSliceStart},{_divisionSliceStart + PlotsPerDivision})");
                ImGui.TextDisabled($"Valid anchors: {_axisValidAnchorCount} · nearest: {_axisNearestAnchorDistance:0.0} yalms · axis supports: {_axisSupportCount}");
                ImGui.TextDisabled($"Axis: {_axisBasis} · vector ({_frontageAxis.X:0.000}, {_frontageAxis.Y:0.000}) · yaw {_plotYawDegrees:0.0}°");
                ImGui.TextDisabled($"Entrance: ({_plotEntrance.X:0.00}, {_plotEntrance.Y:0.00}, {_plotEntrance.Z:0.00}) · player distance {_entrancePlayerDistance:0.0}");
                ImGui.TextDisabled($"Center: ({_plotCenter.X:0.00}, {_plotCenter.Y:0.00}, {_plotCenter.Z:0.00}) · offset {_entranceToCenterOffset:0.0} yalms · {_plotWidth:0.0} × {_plotWidth:0.0}");
                ImGui.TextDisabled($"Yard side: ({_inwardDirection.X:0.000}, {_inwardDirection.Y:0.000}) · projection {_yardSideProjection:0.0} · confidence {_yardSideConfidence:P0} · {_yardSideBasis}");
                ImGui.TextDisabled($"Ground Y: {_plotGroundY:0.00} · range {_groundSampleMinY:0.00}..{_groundSampleMaxY:0.00} · hits {_groundSampleCount} · probe ({_groundSampleOrigin.X:0.0}, {_groundSampleOrigin.Z:0.0})");
                ImGui.TextDisabled($"Player at fit: ({_playerFitPosition.X:0.00}, {_playerFitPosition.Y:0.00}, {_playerFitPosition.Z:0.00}) · player Y {_playerYAtFit:0.00} · entrance Y {_entranceVfxY:0.00}");
                ImGui.TextDisabled($"Fit basis: {_fitBasis} · local anchors {_neighborCount} · frontage projection {_frontageProjection:0.0}");
            }
            ImGui.TreePop();
        }

        ImGui.Separator();
        ImGui.Text("Plot fit");
        if (_hasAutoFit)
        {
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), $"Fit ready · {GetDivisionName(_plotDivision)} · plot {GetLocalPlotNumber(_plotIndex, _plotDivision)} · {_plotSizeName} · {_plotWidth:0.0} yalms");
            if (_fitBasis.Contains("fallback", StringComparison.OrdinalIgnoreCase) || _yardSideConfidence < 0.35f)
                ImGui.TextColored(new Vector4(1f, .72f, .32f, 1f), "Low-confidence orientation. Check the outline before enabling grass.");
            if (ImGui.Button("Refresh fit"))
            {
                bool wasEnabled = _enabled;
                if (TryGetOutdoorPlot(out var refreshTerritory, out var refreshPlot, out var refreshDivision)
                    && TryAutoFitPlot(refreshTerritory, refreshPlot, refreshDivision))
                    _enabled = wasEnabled;
            }
            ImGui.SameLine();
            ImGui.Checkbox("Show footprint", ref _showAutoFitBounds);
            bool reverseYardSide = _reverseYardSideForDiagnostics;
            if (ImGui.Checkbox("Reverse yard side (test)", ref reverseYardSide))
            {
                _reverseYardSideForDiagnostics = reverseYardSide;
                _hasAutoFit = false;
                _enabled = false;
                _status = reverseYardSide
                    ? "Using the opposite yard side on the next fit."
                    : "Using the player-inferred yard side on the next fit.";
            }
            ImGui.TextDisabled("The outline is an estimate, not an exact plot boundary.");
        }
        else
        {
            ImGui.TextColored(new Vector4(1f, .72f, .32f, 1f), _status);
            ImGui.TextDisabled($"Auto-fit waits until you are at least {MinimumInteriorDepth:0.0} yalms inside the yard.");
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
        if (ImGui.SliderFloat("Wind strength", ref windStrength, 0f, 0.30f, "%.3f yalms"))
            _windStrength = windStrength;
        float windSpeed = _windSpeed;
        if (ImGui.SliderFloat("Wind speed", ref windSpeed, 0f, 4f, "%.2f"))
            _windSpeed = windSpeed;

        ImGui.Separator();
        ImGui.Text("Requirements");
        if (!_fluid.IsCreated)
        {
            ImGui.TextColored(new Vector4(1f, .72f, .32f, 1f), "Shared GPU device not initialized.");
            if (ImGui.Button("Create shared GPU device"))
                _fluid.Create();
        }
        else
        {
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), "GPU device ready.");
        }

        if (!_sceneDepth.IsCapturing)
            ImGui.TextColored(new Vector4(1f, .72f, .32f, 1f), "Scene-depth capture is off. Start it in Liquid Lab > Grounded Patch > Scene depth tools.");
        else
            ImGui.TextColored(new Vector4(.45f, .85f, .45f, 1f), "Scene-depth capture running.");

        bool canEnable = _hasAutoFit && inPlot && _fluid.IsCreated && _sceneDepth.IsCapturing
            && (nint)territory == _plotTerritory && plotIndex == _plotIndex && division == _plotDivision;
        bool canToggle = _enabled || canEnable;
        bool enabled = _enabled;
        if (!canToggle) ImGui.BeginDisabled();
        if (ImGui.Checkbox("Enable GPU grass", ref enabled))
        {
            _enabled = enabled;
            _status = enabled ? "GPU grass enabled." : "GPU grass disabled.";
        }
        if (!canToggle) ImGui.EndDisabled();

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
            if (!TryGetOutdoorPlot(out var territory, out var plotIndex, out var division)
                || (nint)territory != _plotTerritory || plotIndex != _plotIndex || division != _plotDivision)
            {
                _enabled = false;
                _hasAutoFit = false;
                _status = "Grass overlay stopped because the active housing plot changed.";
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
                        controlViewProjection, viewportSize, _plotCenter, _plotWidth, _plotYawDegrees,
                        RootHeightOffset, _gridSide, _bladeHeight, _bladeWidth, _windStrength, _windSpeed))
                {
                    Vector2 min = viewport.Pos;
                    Vector2 max = viewport.Pos + viewport.Size;
                    var drawList = ImGui.GetBackgroundDrawList();
                    drawList.AddImage(_renderer.TextureId, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF);
                    if (_showAutoFitBounds)
                        DrawAutoFitBounds(drawList, viewport.Pos, viewportSize, controlViewProjection);
                    _status = "World-space grass rendered using automatic LayoutWorld plot fit, the DSV-bound Control.ViewProjection matrix, and per-pixel reversed-Z occlusion.";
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

    private bool TryAutoFitPlot(HousingTerritory* territory, sbyte globalPlotIndex, byte division)
    {
        int globalDivisionStart = (division - 1) * PlotsPerDivision;
        int globalDivisionEnd = globalDivisionStart + PlotsPerDivision;
        if (territory == null || division is < 1 or > 2
            || globalPlotIndex < globalDivisionStart || globalPlotIndex >= globalDivisionEnd)
        {
            _status = $"Cannot auto-fit: invalid outdoor plot context (division={division}, normalized global slot={globalPlotIndex}, GetCurrentPlot()={_apiPlotIndex}).";
            return false;
        }

        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _status = "Cannot auto-fit: local player is unavailable.";
            return false;
        }

        LayoutWorld* layoutWorld = LayoutWorld.Instance();
        if (layoutWorld == null)
        {
            _status = "Cannot auto-fit: LayoutWorld is not available yet.";
            return false;
        }

        // GetCurrentPlot() is a plot identity, not a hint for a spatial nearest-neighbor search.
        // Resolve that exact ward slot in both native layout candidates. The selected layout must
        // also contain usable same-division anchor geometry; current-entrance distance alone does
        // not prove that the rest of its OutdoorAreaData is the correct world-space set.
        bool activeFound = TryGetMappedLayoutPlotEntrance(layoutWorld->ActiveLayout, division,
            globalPlotIndex, player.Position, out var activeArea, out int activeLayoutIndex,
            out int activeDivisionStart, out int activeDivisionEnd, out var activeEntrance,
            out float activeDistance, out string activeFailure);

        bool globalFound = false;
        OutdoorAreaLayoutData* globalArea = null;
        int globalLayoutIndex = -1;
        int globalLayoutDivisionStart = 0;
        int globalLayoutDivisionEnd = 0;
        Vector3 globalEntrance = default;
        float globalDistance = float.MaxValue;
        string globalFailure = "not checked";
        if (layoutWorld->GlobalLayout != layoutWorld->ActiveLayout)
        {
            globalFound = TryGetMappedLayoutPlotEntrance(layoutWorld->GlobalLayout, division,
                globalPlotIndex, player.Position, out globalArea, out globalLayoutIndex,
                out globalLayoutDivisionStart, out globalLayoutDivisionEnd, out globalEntrance,
                out globalDistance, out globalFailure);
        }

        // Select the layout candidate using both the exact plot anchor and its division-wide
        // geometry. A nearby current-plot anchor alone is not enough: ActiveLayout can contain
        // a valid current entrance while its other plot records are sparse/unusable. Prefer the
        // candidate whose same-division entrance set yields a supported frontage axis.
        bool activeAxisFound = false;
        Vector2 activeAxis = default;
        float activePitch = 0f;
        int activeSupport = 0;
        int activeNeighborCount = 0;
        int activeValidAnchorCount = 0;
        float activeNearestAnchorDistance = float.MaxValue;
        string activeAxisBasis = "not available";
        string activeAxisFailure = activeFound ? "not evaluated" : activeFailure;
        if (activeFound && activeArea != null)
        {
            Span<OutdoorPlotLayoutData> activePlots = activeArea->Plots;
            activeAxisFound = TryInferFrontageAxis(activePlots, activeLayoutIndex,
                activeDivisionStart, activeDivisionEnd, out activeAxis, out activePitch,
                out activeSupport, out activeNeighborCount, out activeValidAnchorCount,
                out activeNearestAnchorDistance, out activeAxisBasis, out activeAxisFailure);
        }

        bool globalAxisFound = false;
        Vector2 globalAxis = default;
        float globalPitch = 0f;
        int globalSupport = 0;
        int globalNeighborCount = 0;
        int globalValidAnchorCount = 0;
        float globalNearestAnchorDistance = float.MaxValue;
        string globalAxisBasis = "not available";
        string globalAxisFailure = globalFound ? "not evaluated" : globalFailure;
        if (globalFound && globalArea != null)
        {
            Span<OutdoorPlotLayoutData> globalPlots = globalArea->Plots;
            globalAxisFound = TryInferFrontageAxis(globalPlots, globalLayoutIndex,
                globalLayoutDivisionStart, globalLayoutDivisionEnd, out globalAxis, out globalPitch,
                out globalSupport, out globalNeighborCount, out globalValidAnchorCount,
                out globalNearestAnchorDistance, out globalAxisBasis, out globalAxisFailure);
        }

        bool useActive;
        if (activeAxisFound && globalAxisFound)
        {
            // Prefer stronger collinear support. When support is equal, prefer a more complete
            // local neighborhood, then the closer exact entrance anchor.
            useActive = activeSupport > globalSupport
                || (activeSupport == globalSupport && activeNeighborCount > globalNeighborCount)
                || (activeSupport == globalSupport && activeNeighborCount == globalNeighborCount
                    && activeDistance <= globalDistance);
        }
        else if (activeAxisFound)
        {
            useActive = true;
        }
        else if (globalAxisFound)
        {
            useActive = false;
        }
        else
        {
            if (!activeFound && !globalFound)
            {
                _status = $"Cannot auto-fit {GetDivisionName(division)} plot {GetLocalPlotNumber(globalPlotIndex, division)}: exact layout record is unavailable. " +
                    $"Expected global slot {globalPlotIndex} (GetCurrentPlot()={_apiPlotIndex}). ActiveLayout: {activeFailure}; GlobalLayout: {globalFailure}.";
            }
            else
            {
                _status = $"Exact plot slot resolved, but neither layout has enough same-division entrance geometry to infer frontage. " +
                    $"ActiveLayout: {activeAxisFailure} (valid anchors={activeValidAnchorCount}, nearest={FormatDistance(activeNearestAnchorDistance)}); " +
                    $"GlobalLayout: {globalAxisFailure} (valid anchors={globalValidAnchorCount}, nearest={FormatDistance(globalNearestAnchorDistance)}).";
            }
            if (!string.Equals(_lastAnchorFailureLog, _status, StringComparison.Ordinal))
            {
                _lastAnchorFailureLog = _status;
                _log.Warning("FPSBooster: housing grass frontage inference failed division={Division} globalPlot={Plot} apiPlot={ApiPlot} ward={Ward} activeFound={ActiveFound} activeAxis={ActiveAxis} activeReason={ActiveReason} activeValid={ActiveValid} activeNearest={ActiveNearest:0.0} globalFound={GlobalFound} globalAxis={GlobalAxis} globalReason={GlobalReason} globalValid={GlobalValid} globalNearest={GlobalNearest:0.0}.",
                    division, globalPlotIndex, _apiPlotIndex, _apiWardIndex, activeFound, activeAxisFound,
                    activeAxisFailure, activeValidAnchorCount, activeNearestAnchorDistance,
                    globalFound, globalAxisFound, globalAxisFailure, globalValidAnchorCount,
                    globalNearestAnchorDistance);
            }
            return false;
        }

        bool foundLayoutAnchor = useActive ? activeFound : globalFound;
        OutdoorAreaLayoutData* area = useActive ? activeArea : globalArea;
        int layoutPlotIndex = useActive ? activeLayoutIndex : globalLayoutIndex;
        int divisionStart = useActive ? activeDivisionStart : globalLayoutDivisionStart;
        Vector3 entrance = useActive ? activeEntrance : globalEntrance;
        float playerDistance = useActive ? activeDistance : globalDistance;
        Vector2 rowAxis = useActive ? activeAxis : globalAxis;
        float inferredPlotPitch = useActive ? activePitch : globalPitch;
        int axisSupport = useActive ? activeSupport : globalSupport;
        int neighborCount = useActive ? activeNeighborCount : globalNeighborCount;
        int validAnchorCount = useActive ? activeValidAnchorCount : globalValidAnchorCount;
        float nearestAnchorDistance = useActive ? activeNearestAnchorDistance : globalNearestAnchorDistance;
        string axisBasis = useActive ? activeAxisBasis : globalAxisBasis;
        _layoutSource = useActive ? "ActiveLayout" : "GlobalLayout";

        if (!foundLayoutAnchor || area == null)
        {
            _status = $"Cannot auto-fit {GetDivisionName(division)} plot {GetLocalPlotNumber(globalPlotIndex, division)}: exact layout record is unavailable. " +
                $"Expected global slot {globalPlotIndex} (GetCurrentPlot()={_apiPlotIndex}). ActiveLayout: {activeFailure}; GlobalLayout: {globalFailure}.";
            return false;
        }

        Span<OutdoorPlotLayoutData> plots = area->Plots;
        sbyte resolvedPlotIndex = globalPlotIndex;
        string sizeName = GetPlotSizeName(territory, resolvedPlotIndex);

        // EntrancePosition is the entrance VFX object location, not a yard normal. Test both
        // perpendicular directions against the player; only the plot's already-resolved entrance
        // and same-division entrance-anchor geometry participate in the transform.
        Vector2 towardPlayer = new(player.Position.X - entrance.X, player.Position.Z - entrance.Z);
        Vector2 normalA = new(-rowAxis.Y, rowAxis.X);
        float frontageProjection = Vector2.Dot(towardPlayer, rowAxis);
        float sideProjection = Vector2.Dot(towardPlayer, normalA);
        float planarPlayerDistance = towardPlayer.Length();
        float sideConfidence = planarPlayerDistance > 0.001f
            ? MathF.Abs(sideProjection) / planarPlayerDistance
            : 0f;

        float fieldWidth = inferredPlotPitch * PlotFootprintScale - PlotEdgeInset * 2f;
        if (!float.IsFinite(fieldWidth) || fieldWidth < 4f)
        {
            _status = $"Inferred plot pitch ({inferredPlotPitch:0.0}) is too small after the {PlotEdgeInset:0.0}-yalm safety inset.";
            return false;
        }

        float halfField = fieldWidth * 0.5f;
        float lateralMargin = 3.0f;
        bool playerInsidePositive = sideProjection >= MinimumInteriorDepth
            && MathF.Abs(frontageProjection) <= halfField + lateralMargin;
        bool playerInsideNegative = sideProjection <= -MinimumInteriorDepth
            && MathF.Abs(frontageProjection) <= halfField + lateralMargin;
        if (playerInsidePositive == playerInsideNegative)
        {
            _status = $"Exact plot and frontage axis found, but the player is not clearly inside one candidate yard side. Move at least {MinimumInteriorDepth:0.0} yalms into the yard; fit will retry automatically.";
            return false;
        }

        Vector2 inferredYardDirection = playerInsidePositive ? normalA : -normalA;
        Vector2 yardDirection = _reverseYardSideForDiagnostics ? -inferredYardDirection : inferredYardDirection;
        float directionConfidence = Math.Clamp(0.65f + sideConfidence * 0.35f, 0.65f, 1f);
        string yardSideBasis = _reverseYardSideForDiagnostics
            ? "diagnostic override: opposite of player-inferred side"
            : "player confirmed inside one candidate yard side";

        float yawRadians = MathF.Atan2(rowAxis.Y, rowAxis.X);
        float yawDegrees = yawRadians * (180f / MathF.PI);
        float centerOffset = fieldWidth * 0.5f + PlotEdgeInset;
        float centerX = entrance.X + yardDirection.X * centerOffset;
        float centerZ = entrance.Z + yardDirection.Y * centerOffset;
        Vector3 groundSampleOrigin = new(player.Position.X, player.Position.Y, player.Position.Z);
        if (!TrySamplePlotGroundY(groundSampleOrigin.X, groundSampleOrigin.Z, rowAxis, yardDirection,
                groundSampleOrigin.Y, out float plotGroundY, out int groundSamples, out float groundMinY, out float groundMaxY))
        {
            _status = "Yard side identified, but BGCollision did not find at least three upward-facing ground samples beneath the player's current plot position.";
            return false;
        }

        Vector3 fieldCenter = new(centerX, plotGroundY, centerZ);
        _plotCenter = fieldCenter;
        _plotEntrance = entrance;
        _neighborPitch = inferredPlotPitch;
        _plotWidth = fieldWidth;
        _plotYawDegrees = yawDegrees;
        _entrancePlayerDistance = playerDistance;
        _plotGroundY = plotGroundY;
        _playerYAtFit = player.Position.Y;
        _groundSampleOrigin = groundSampleOrigin;
        _groundSampleMinY = groundMinY;
        _groundSampleMaxY = groundMaxY;
        _groundSampleCount = groundSamples;
        _frontageProjection = frontageProjection;
        _frontageAxis = rowAxis;
        _entranceVfxY = entrance.Y;
        _entranceToCenterOffset = centerOffset;
        _axisSupportCount = axisSupport;
        _axisValidAnchorCount = validAnchorCount;
        _axisNearestAnchorDistance = nearestAnchorDistance;
        _axisBasis = axisBasis;
        _yardSideProjection = sideProjection;
        _yardSideConfidence = directionConfidence;
        _yardSideBasis = yardSideBasis;
        _inwardDirection = yardDirection;
        _playerFitPosition = player.Position;
        _neighborCount = neighborCount;
        _fitBasis = "exact HousingManager plot slot + " + axisBasis + " + " + yardSideBasis;
        _plotSizeName = sizeName;
        _plotTerritory = (nint)territory;
        _plotIndex = resolvedPlotIndex;
        _plotDivision = division;
        _plotLayoutIndex = layoutPlotIndex;
        _layoutSpanLength = plots.Length;
        _divisionSliceStart = divisionStart;
        _plotIndexMapping = $"GetCurrentPlot()={_apiPlotIndex} → local index={globalPlotIndex - globalDivisionStart} → global layout slot={globalPlotIndex}; HouseId.Unit.PlotIndex={_apiHousePlotIndex}";
        _hasAutoFit = true;
        _enabled = false;
        int localPlotNumber = GetLocalPlotNumber(resolvedPlotIndex, division);
        _status = $"Automatically fitted {GetDivisionName(division)} plot {localPlotNumber} from {_layoutSource} (exact array slot {layoutPlotIndex}, global slot {globalPlotIndex}, entrance distance {playerDistance:0.0}, pitch {inferredPlotPitch:0.0}, field {fieldWidth:0.0}, yaw {yawDegrees:0.0}°, axis {axisBasis}); ground Y from {groundSamples} BGCollision sample(s).";
        _lastAnchorFailureLog = string.Empty;
        _log.Information("FPSBooster: housing grass auto-fit division={Division} apiPlot={ApiPlot} plotGlobal={Plot} plotNumber={PlotNumber} layoutSource={LayoutSource} layoutSlot={LayoutSlot} entranceDistance={EntranceDistance:0.0} size={Size} neighbors={NeighborCount} axisSupport={AxisSupport} axisBasis={AxisBasis} pitch={Pitch:0.0} center=({X:0.00},{Y:0.00},{Z:0.00}) width={Width:0.0} yaw={Yaw:0.0} direction=({DirX:0.000},{DirZ:0.000}) plotGroundY={GroundY:0.00} groundSamples={GroundSamples} playerY={PlayerY:0.00} basis={Basis}.",
            division, _apiPlotIndex, globalPlotIndex, localPlotNumber, _layoutSource, layoutPlotIndex, playerDistance,
            _plotSizeName, _neighborCount, _axisSupportCount, _axisBasis, _neighborPitch, _plotCenter.X, _plotCenter.Y,
            _plotCenter.Z, _plotWidth, _plotYawDegrees, _inwardDirection.X, _inwardDirection.Y,
            _plotGroundY, groundSamples, _playerYAtFit, _fitBasis);
        return true;
    }

    private static bool TryInferFrontageAxis(Span<OutdoorPlotLayoutData> plots, int selectedArrayIndex,
        int divisionStart, int divisionEnd, out Vector2 axis, out float pitch,
        out int supportCount, out int neighborCount, out int validAnchorCount,
        out float nearestAnchorDistance, out string basis, out string failure)
    {
        axis = default;
        pitch = 0f;
        supportCount = 0;
        neighborCount = 0;
        validAnchorCount = 0;
        nearestAnchorDistance = float.MaxValue;
        basis = "not resolved";
        failure = "not resolved";

        if (selectedArrayIndex < divisionStart || selectedArrayIndex >= divisionEnd
            || selectedArrayIndex >= plots.Length)
        {
            failure = $"selected array index {selectedArrayIndex} is outside division slice [{divisionStart},{divisionEnd}) (array length={plots.Length})";
            return false;
        }

        Vector3 selected = plots[selectedArrayIndex].EntrancePosition;
        if (!IsFinite(selected)
            || (MathF.Abs(selected.X) < 0.001f && MathF.Abs(selected.Z) < 0.001f))
        {
            failure = $"selected entrance position is invalid at array index {selectedArrayIndex}";
            return false;
        }

        Vector2 selectedXZ = new(selected.X, selected.Z);
        var neighbors = new List<(Vector2 Delta, float Distance)>(Math.Max(0, divisionEnd - divisionStart - 1));
        int validRecords = 0;
        const float MinimumAnchorSeparation = 2f;
        const float MaximumAnchorSearchDistance = 300f;

        // Do not assume the 30 records are stored in plot-number adjacency order. Collect the
        // actual world-space entrance positions for the entire selected division, then infer
        // the row axis from collinear anchor clusters around this exact plot.
        for (int i = divisionStart; i < divisionEnd && i < plots.Length; i++)
        {
            if (!TryGetEntranceXZ(plots, i, divisionStart, divisionEnd, out Vector2 candidate))
                continue;

            validRecords++;
            if (i == selectedArrayIndex)
                continue;

            Vector2 delta = candidate - selectedXZ;
            float distance = delta.Length();
            if (!float.IsFinite(distance) || distance < MinimumAnchorSeparation
                || distance > MaximumAnchorSearchDistance)
                continue;

            neighbors.Add((delta, distance));
            nearestAnchorDistance = MathF.Min(nearestAnchorDistance, distance);
        }

        validAnchorCount = validRecords;
        neighborCount = neighbors.Count;
        if (neighbors.Count == 0)
        {
            failure = $"only {validRecords} valid EntrancePosition record(s) in division slice [{divisionStart},{divisionEnd}); no other entrance lies within {MinimumAnchorSeparation:0.0}–{MaximumAnchorSearchDistance:0.0} yalms";
            return false;
        }

        // Score candidate axes by how many nearby entrance anchors lie on the same line.
        // This uses the spatial pattern rather than N-1/N+1 array records (the array's ordering
        // is not documented). Bilateral support and consistent spacing break ties, preventing
        // a lone perpendicular vector from winning over a populated row.
        int bestSupport = 0;
        int bestPositiveSupport = 0;
        int bestNegativeSupport = 0;
        float bestPitch = float.MaxValue;
        float bestSymmetry = float.MaxValue;
        Vector2 bestAxis = default;
        int bestLineCount = 0;

        foreach (var seed in neighbors)
        {
            Vector2 candidateAxis = Vector2.Normalize(seed.Delta);
            if (candidateAxis.X < 0f || (MathF.Abs(candidateAxis.X) < 0.0001f && candidateAxis.Y < 0f))
                candidateAxis = -candidateAxis;

            int support = 0;
            int positiveSupport = 0;
            int negativeSupport = 0;
            float nearestPositive = float.MaxValue;
            float nearestNegative = float.MaxValue;
            float localRadius = MathF.Min(MaximumAnchorSearchDistance, nearestAnchorDistance * 2.5f + 4f);
            if (seed.Distance > localRadius)
                continue;

            foreach (var candidate in neighbors)
            {
                if (candidate.Distance > localRadius)
                    continue;

                float along = Vector2.Dot(candidate.Delta, candidateAxis);
                float cross = MathF.Abs(candidate.Delta.X * candidateAxis.Y - candidate.Delta.Y * candidateAxis.X);
                float tolerance = MathF.Max(2.0f, candidate.Distance * 0.055f);
                if (MathF.Abs(along) < MinimumAnchorSeparation || cross > tolerance)
                    continue;

                support++;
                if (along > 0f)
                {
                    positiveSupport++;
                    nearestPositive = MathF.Min(nearestPositive, along);
                }
                else
                {
                    negativeSupport++;
                    nearestNegative = MathF.Min(nearestNegative, -along);
                }
            }

            if (support == 0)
                continue;

            bool bilateral = positiveSupport > 0 && negativeSupport > 0;
            float localPitch = bilateral
                ? (nearestPositive + nearestNegative) * 0.5f
                : MathF.Min(nearestPositive, nearestNegative);
            if (!float.IsFinite(localPitch) || localPitch < 2f || localPitch > MaximumAnchorSearchDistance)
                continue;

            float symmetry = bilateral
                ? MathF.Abs(nearestPositive - nearestNegative) / MathF.Max(nearestPositive, nearestNegative)
                : 1f;

            bool bestBilateral = bestPositiveSupport > 0 && bestNegativeSupport > 0;
            bool better = support > bestSupport
                || (support == bestSupport && bilateral && !bestBilateral)
                || (support == bestSupport && bilateral == bestBilateral && symmetry < bestSymmetry - 0.01f)
                || (support == bestSupport && bilateral == bestBilateral
                    && MathF.Abs(symmetry - bestSymmetry) <= 0.01f && localPitch < bestPitch);
            if (!better)
                continue;

            bestAxis = candidateAxis;
            bestSupport = support;
            bestPositiveSupport = positiveSupport;
            bestNegativeSupport = negativeSupport;
            bestPitch = localPitch;
            bestSymmetry = symmetry;
            bestLineCount = support;
        }

        if (bestSupport == 0 || !float.IsFinite(bestPitch)
            || bestPitch < 2f || bestPitch > MaximumAnchorSearchDistance)
        {
            failure = $"found {validRecords} valid division anchors and {neighbors.Count} other anchors within {MaximumAnchorSearchDistance:0.0} yalms, but none form a stable collinear row";
            return false;
        }

        axis = bestAxis;
        pitch = bestPitch;
        supportCount = bestSupport;
        neighborCount = bestLineCount;
        basis = bestSupport >= 2
            ? "same-division collinear entrance-anchor cluster"
            : "single neighboring entrance anchor (low confidence)";
        failure = string.Empty;
        return true;
    }

    private static string FormatDistance(float distance)
        => float.IsFinite(distance) && distance < float.MaxValue ? $"{distance:0.0}" : "none";

    private static bool TryGetEntranceXZ(Span<OutdoorPlotLayoutData> plots, int index,
        int divisionStart, int divisionEnd, out Vector2 position)
    {
        position = default;
        if (index < divisionStart || index >= divisionEnd || index >= plots.Length)
            return false;
        Vector3 entrance = plots[index].EntrancePosition;
        if (!IsFinite(entrance) || MathF.Abs(entrance.X) > 100000f
            || MathF.Abs(entrance.Z) > 100000f
            || (MathF.Abs(entrance.X) < 0.001f && MathF.Abs(entrance.Z) < 0.001f))
            return false;
        position = new Vector2(entrance.X, entrance.Z);
        return true;
    }

    private static bool TrySamplePlotGroundY(float centerX, float centerZ, Vector2 frontageAxis,
        Vector2 inwardDirection, float referenceY, out float groundY, out int sampleCount,
        out float minGroundY, out float maxGroundY)
    {
        groundY = 0f;
        sampleCount = 0;
        minGroundY = float.PositiveInfinity;
        maxGroundY = float.NegativeInfinity;

        // Five short-offset downward rays around the player's current X/Z. The player is known
        // to be within the active plot, unlike the not-yet-validated predicted lawn center.
        // Start high and cast far enough to reach the lawn even when the player is jumping.
        const float sampleOffset = 1.5f;
        Span<Vector2> offsets = stackalloc Vector2[5];
        offsets[0] = Vector2.Zero;
        offsets[1] = frontageAxis * sampleOffset;
        offsets[2] = -frontageAxis * sampleOffset;
        offsets[3] = inwardDirection * sampleOffset;
        offsets[4] = -inwardDirection * sampleOffset;
        Span<float> heights = stackalloc float[5];
        foreach (Vector2 offset in offsets)
        {
            Vector3 query = new(centerX + offset.X, referenceY, centerZ + offset.Y);
            if (!CollisionProbe.TrySampleGroundPoint(query, 64f, 160f, 1,
                    out Vector3 hitPoint, out Vector3 surfaceNormal)
                || !float.IsFinite(hitPoint.Y) || surfaceNormal.Y < 0.65f)
                continue;

            heights[sampleCount++] = hitPoint.Y;
            minGroundY = MathF.Min(minGroundY, hitPoint.Y);
            maxGroundY = MathF.Max(maxGroundY, hitPoint.Y);
        }

        if (sampleCount < 3)
            return false;

        // In-place insertion sort for the at-most-five valid height samples.
        for (int i = 1; i < sampleCount; i++)
        {
            float value = heights[i];
            int j = i - 1;
            while (j >= 0 && heights[j] > value)
            {
                heights[j + 1] = heights[j];
                j--;
            }
            heights[j + 1] = value;
        }

        groundY = heights[sampleCount / 2];
        return float.IsFinite(groundY) && float.IsFinite(minGroundY) && float.IsFinite(maxGroundY);
    }

    private static bool TryGetMappedLayoutPlotEntrance(LayoutManager* layout, byte division,
        sbyte globalPlotIndex, Vector3 playerPosition, out OutdoorAreaLayoutData* area,
        out int layoutPlotIndex, out int divisionStart, out int divisionEnd,
        out Vector3 entrance, out float playerDistance, out string failure)
    {
        area = null;
        layoutPlotIndex = -1;
        divisionStart = 0;
        divisionEnd = 0;
        entrance = default;
        playerDistance = float.MaxValue;
        failure = string.Empty;

        if (layout == null)
        {
            failure = "layout pointer is null";
            return false;
        }
        if (layout->InitState < 7)
        {
            failure = $"layout is not ready (InitState={layout->InitState}, requires 7)";
            return false;
        }
        if (layout->OutdoorAreaData == null)
        {
            failure = $"OutdoorAreaData is null (territory={layout->TerritoryTypeId})";
            return false;
        }

        int globalDivisionStart = (division - 1) * PlotsPerDivision;
        int globalDivisionEnd = globalDivisionStart + PlotsPerDivision;
        if (globalPlotIndex < globalDivisionStart || globalPlotIndex >= globalDivisionEnd)
        {
            failure = $"normalized global plot slot {globalPlotIndex} is outside division range [{globalDivisionStart},{globalDivisionEnd})";
            return false;
        }

        OutdoorAreaLayoutData* candidateArea = layout->OutdoorAreaData;
        Span<OutdoorPlotLayoutData> plots = candidateArea->Plots;
        int localPlotIndex = globalPlotIndex - globalDivisionStart;
        int arrayIndex;
        if (plots.Length >= TotalHousingPlots)
        {
            arrayIndex = globalPlotIndex;
            divisionStart = globalDivisionStart;
            divisionEnd = globalDivisionEnd;
        }
        else if (plots.Length >= PlotsPerDivision)
        {
            arrayIndex = localPlotIndex;
            divisionStart = 0;
            divisionEnd = PlotsPerDivision;
        }
        else
        {
            failure = $"OutdoorAreaData has only {plots.Length} plot records (requires 30 for the active division)";
            return false;
        }

        if (!TryGetEntranceXZ(plots, arrayIndex, divisionStart, divisionEnd, out _))
        {
            failure = $"exact plot record at array slot {arrayIndex} has an invalid EntrancePosition (array length={plots.Length}, territory={layout->TerritoryTypeId})";
            return false;
        }

        entrance = plots[arrayIndex].EntrancePosition;
        playerDistance = Vector2.Distance(new Vector2(playerPosition.X, playerPosition.Z),
            new Vector2(entrance.X, entrance.Z));
        if (!float.IsFinite(playerDistance) || playerDistance > 100f)
        {
            failure = $"exact plot entrance at slot {arrayIndex} is {playerDistance:0.0} yalms from player (maximum 100; territory={layout->TerritoryTypeId})";
            return false;
        }

        area = candidateArea;
        layoutPlotIndex = arrayIndex;
        return true;
    }

    private void DrawAutoFitBounds(ImDrawListPtr drawList, Vector2 viewportPosition, Vector2 viewportSize, Matrix4x4 viewProjection)
    {
        float half = _plotWidth * 0.5f;
        float yaw = _plotYawDegrees * (MathF.PI / 180f);
        float c = MathF.Cos(yaw);
        float s = MathF.Sin(yaw);
        Vector3[] corners =
        {
            GetCorner(-half, -half),
            GetCorner( half, -half),
            GetCorner( half,  half),
            GetCorner(-half,  half),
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

        Vector3 GetCorner(float localX, float localZ)
            => new(_plotCenter.X + localX * c - localZ * s,
                _plotCenter.Y + RootHeightOffset + 0.015f,
                _plotCenter.Z + localX * s + localZ * c);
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

    private static string GetPlotSizeName(HousingTerritory* territory, sbyte plotIndex)
    {
        if (territory == null || plotIndex < 0)
            return "Unknown size";

        OutdoorTerritory* outdoor = (OutdoorTerritory*)territory;
        Span<PlotDetail> plots = outdoor->Plots;
        if (plotIndex >= plots.Length)
            return "Unknown size";

        return plots[plotIndex].Size.ToString();
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private bool TryGetOutdoorPlot(out HousingTerritory* territory, out sbyte globalPlotIndex, out byte division)
    {
        territory = null;
        globalPlotIndex = -1;
        division = 0;
        _apiPlotIndex = -1;
        _apiHousePlotIndex = byte.MaxValue;
        _apiHouseTerritoryId = 0;
        _apiWardIndex = -1;
        _apiDivision = 0;

        HousingManager* manager = HousingManager.Instance();
        if (manager == null || manager->CurrentTerritory == null
            || manager->GetCurrentHousingTerritoryType() != HousingTerritoryType.Outdoor)
            return false;

        division = manager->GetCurrentDivision(); // 1 = Main, 2 = Subdivision.
        _apiDivision = division;
        _apiPlotIndex = manager->GetCurrentPlot();
        _apiWardIndex = manager->GetCurrentWard();
        HouseId currentHouseId = manager->GetCurrentHouseId();
        _apiHousePlotIndex = currentHouseId.Unit.PlotIndex;
        _apiHouseTerritoryId = currentHouseId.TerritoryTypeId;
        if (division is < 1 or > 2 || _apiPlotIndex < 0)
            return false;

        int globalDivisionStart = (division - 1) * PlotsPerDivision;
        int globalDivisionEnd = globalDivisionStart + PlotsPerDivision;
        int normalizedGlobalIndex;
        if (_apiPlotIndex >= 0 && _apiPlotIndex < PlotsPerDivision)
        {
            // GetCurrentPlot is the division-local, zero-based plot selector.
            normalizedGlobalIndex = globalDivisionStart + _apiPlotIndex;
        }
        else if (_apiPlotIndex >= globalDivisionStart && _apiPlotIndex < globalDivisionEnd)
        {
            // Retain compatibility if a client build reports the already-global slot.
            normalizedGlobalIndex = _apiPlotIndex;
        }
        else
        {
            return false;
        }

        territory = manager->CurrentTerritory;
        globalPlotIndex = (sbyte)normalizedGlobalIndex;
        return true;
    }

    private static int GetLocalPlotNumber(sbyte globalPlotIndex, byte division)
        => globalPlotIndex - ((division - 1) * PlotsPerDivision) + 1;

    private static string GetDivisionName(byte division)
        => division == 1 ? "Main Division" : division == 2 ? "Subdivision" : $"Unknown division ({division})";

    private void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed) return;
        try
        {
            HousingTerritory* currentTerritory = null;
            sbyte currentPlot = -1;
            if (TryGetOutdoorPlot(out var current, out currentPlot, out var currentDivision))
                currentTerritory = current;

            nint address = (nint)currentTerritory;
            if (_lastTerritory != 0 && (address != _lastTerritory || currentPlot != _lastPlot || currentDivision != _lastDivision))
            {
                _enabled = false;
                _hasAutoFit = false;
                _plotTerritory = 0;
                _plotIndex = -1;
                _plotDivision = 0;
                _plotLayoutIndex = -1;
                _layoutSpanLength = 0;
                _divisionSliceStart = 0;
                _yardSideProjection = 0f;
                _yardSideConfidence = 0f;
                _yardSideBasis = "Not resolved";
                _status = "Housing plot or division changed; the next UI frame will calculate a fresh automatic fit.";
            }
            _lastTerritory = address;
            _lastPlot = currentPlot;
            _lastDivision = currentDivision;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: housing grass plot monitor failed.");
        }
    }
}

/// <summary>Procedural GPU renderer for a deterministic square field of crossed grass blades.</summary>
internal sealed unsafe class HousingGrassGpuRenderer : IDisposable
{
    private const int ParameterTexelCount = 8;

    private const string ShaderSource = """
        Texture2D<float> SceneDepth : register(t0);
        Texture2D<float4> Parameters : register(t1);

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
            float4 field = Parameters.Load(int3(4, 0, 0)); // world-space field center xyz, plot width
            float4 layout = Parameters.Load(int3(5, 0, 0)); // width, yaw, grid side, reserved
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
            float3 clumpBase = field.xyz + float3(
                localX * fieldCos - localZ * fieldSin,
                0.0,
                localX * fieldSin + localZ * fieldCos);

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
        Vector3 plotCenter, float plotWidth, float plotYawDegrees, float rootHeightOffset,
        int gridSide, float bladeHeight, float bladeWidth, float windStrength, float windSpeed)
    {
        if (_disposed || sceneDepthSrv == null || depthWidth == 0 || depthHeight == 0
            || viewportSize.X <= 1f || viewportSize.Y <= 1f || gridSide < 1)
        {
            _status = "Invalid renderer inputs or missing scene depth.";
            return false;
        }

        try
        {
            EnsurePipeline(device);
            uint width = checked((uint)Math.Clamp((int)MathF.Ceiling(viewportSize.X), 1, 4096));
            uint height = checked((uint)Math.Clamp((int)MathF.Ceiling(viewportSize.Y), 1, 4096));
            EnsureOutput(device, width, height);
            if (_outputRtv == null || _outputSrv == null || _parameterSrv == null || _deferredContext == null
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
            _parameters[16] = plotCenter.X; _parameters[17] = plotCenter.Y + rootHeightOffset; _parameters[18] = plotCenter.Z; _parameters[19] = plotWidth;
            _parameters[20] = plotWidth; _parameters[21] = plotYawDegrees * (MathF.PI / 180f); _parameters[22] = gridSide; _parameters[23] = 0f;
            _parameters[24] = bladeHeight; _parameters[25] = bladeWidth; _parameters[26] = windStrength; _parameters[27] = (float)_clockSeconds * windSpeed;
            _parameters[28] = _outputWidth; _parameters[29] = _outputHeight; _parameters[30] = depthWidth; _parameters[31] = depthHeight;

            fixed (float* parameterPointer = _parameters)
                immediate.UpdateSubresource(_parameterTexture!, 0u, null, (IntPtr)parameterPointer, ParameterTexelCount * 16u, ParameterTexelCount * 16u);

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
            _deferredContext.PSSetShaderResources(0, new[] { sceneDepthSrv, _parameterSrv! });
            _deferredContext.DrawInstanced(24u, checked((uint)(gridSide * gridSide)), 0u, 0u);
            _deferredContext.VSUnsetShaderResources(1, 1);
            _deferredContext.PSUnsetShaderResources(0, 2);
            _deferredContext.UnsetRenderTargets();

            using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);
            immediate.ExecuteCommandList(commandList, true);

            _status = $"Rendered {gridSide * gridSide:N0} clumps / {gridSide * gridSide * 4L:N0} blades ({gridSide * gridSide * 24L:N0} vertex invocations) · target {_outputWidth}×{_outputHeight} · scene depth {depthWidth}×{depthHeight} · DSV-bound Control VP · reversed-Z occlusion.";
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
