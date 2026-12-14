using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;

namespace FPSBooster;

/// <summary>
/// The game textures the GPU tentacle renderer reads, taken from the renderer's own structures at draw time. No hook is
/// installed, so nothing runs on the game's OMSetRenderTargets calls on the tentacles' behalf.
/// </summary>
internal static unsafe class TentacleGameAccess
{
    public static bool TryCapture(out TentacleGameTargets targets, out string status)
    {
        targets = default;
        RenderTargetManager* manager = RenderTargetManager.Instance();
        Texture* depth = manager != null ? manager->DepthStencil : null;
        if (depth == null || depth->D3D11Texture2D == null || depth->ActualWidth == 0 || depth->ActualHeight == 0)
        {
            status = "The game's scene depth target is not available yet.";
            return false;
        }

        Device* device = Device.Instance();
        Texture* backBuffer = device != null && device->SwapChain != null ? device->SwapChain->BackBuffer : null;
        targets = new TentacleGameTargets(
            (nint)depth->D3D11Texture2D,
            depth->ActualWidth,
            depth->ActualHeight,
            backBuffer != null ? (nint)backBuffer->D3D11Texture2D : 0);
        status = string.Empty;
        return true;
    }
}
