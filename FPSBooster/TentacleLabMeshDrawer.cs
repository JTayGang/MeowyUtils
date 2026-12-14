using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace FPSBooster;

/// <summary>Tentacle Lab's world tentacle drawn by the same GPU renderer as the grab lab.</summary>
internal sealed class TentacleLabMeshDrawer : ITentacleMeshDrawer
{
    private readonly IPluginLog _log;
    private readonly TentacleGpuRenderer _gpu = new();
    private TentacleSceneLight _light = TentacleSceneLight.Default;
    private string _status = "Not drawn yet.";
    private bool _failed;

    public TentacleLabMeshDrawer(IPluginLog log) => _log = log;

    public string Status => _status;

    public void DrawSettings()
    {
        _gpu.DrawSettings("tlab");
        ImGui.TextDisabled("Light: " + _light.Description);
        if (_failed && ImGui.Button("Retry lit mesh##tlab"))
            _failed = false;
    }

    public bool TryDraw(ReadOnlySpan<Vector3> path, float rootRadius, float phase, float time)
    {
        if (_failed)
            return false;

        try
        {
            if (!CollisionProbe.TryCaptureOverlayCamera(out OverlayCamera camera, out string cameraStatus))
            {
                _status = cameraStatus;
                return false;
            }
            if (!TentacleGameAccess.TryCapture(out TentacleGameTargets game, out string unavailable))
            {
                _status = unavailable;
                return false;
            }

            var viewport = ImGui.GetMainViewport();
            _gpu.Begin();
            _gpu.AddStrand(path, rootRadius, false, phase);
            _light = TentacleSceneLight.Capture();
            if (_gpu.TryRender(camera, _light, game, viewport.Size, time, out Vector2 min, out Vector2 max, out Vector2 uvMax))
                ImGui.GetBackgroundDrawList().AddImage(_gpu.TextureId, viewport.Pos + min, viewport.Pos + max, Vector2.Zero, uvMax, 0xFFFFFFFF);
            _status = _gpu.Status;   // off screen is not a failure: there is simply nothing to show
            return true;
        }
        catch (Exception ex)
        {
            _failed = true;
            _status = "Lit mesh failed, using the 2D strokes: " + ex.GetBaseException().Message;
            _gpu.Dispose();
            _log.Warning(ex, "FPSBooster: Tentacle Lab's lit mesh failed.");
            return false;
        }
    }

    public void Dispose() => _gpu.Dispose();
}
