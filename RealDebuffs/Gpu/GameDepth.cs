using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace RealDebuffs.Gpu;

/// The game's camera and scene depth, as the volumetric fog reads them. Ported from the research plugin (FPSBooster 0.3.0.146: GameScene, SceneDepth): the camera is Control.ViewProjectionMatrix read at draw time
/// (row-vector convention, reversed-Z depth), the depth is a read-only view over RenderTargetManager's depth texture. Nothing is hooked, bound or copied.
internal sealed unsafe class GameDepth : IDisposable
{
    ID3D11ShaderResourceView? _view;
    nint _key;

    /// What the last call found, for '/realdebuffs gpu'.
    public string Status { get; private set; } = "Not used yet.";

    /// Control.ViewProjectionMatrix: places geometry on screen and encodes the same reversed-Z depth the depth texture holds.
    public bool TryViewProjection(out Matrix4x4 viewProjection)
    {
        viewProjection = default;
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control == null) { Status = "Control.Instance() is unavailable."; return false; }
            viewProjection = control->ViewProjectionMatrix;
            return true;
        }
        catch (Exception ex) { Status = "Camera sampling failed: " + ex.Message; return false; }
    }

    /// A view over the game's depth (owned here: do not dispose it) and the depth image's rendered size, which is smaller than its allocation under dynamic resolution; sample it with Load at screen UV times that size.
    public bool TryDepth(ID3D11Device device, out ID3D11ShaderResourceView? view, out uint width, out uint height)
    {
        view = null; width = height = 0;
        RenderTargetManager* manager = RenderTargetManager.Instance();
        Texture* depth = manager != null ? manager->DepthStencil : null;
        if (depth == null || depth->D3D11Texture2D == null || depth->ActualWidth == 0 || depth->ActualHeight == 0)
        {
            Status = "The game's scene depth target is not available yet.";
            return false;
        }
        try
        {
            nint key = (nint)depth->D3D11Texture2D;
            if (_view == null || _key != key)
            {
                Release();
                Marshal.AddRef(key);
                using ID3D11Texture2D texture = new(key);   // a new COM reference; disposing releases only that
                Texture2DDescription d = texture.Description;
                Format format = d.Format switch
                {
                    Format.R24G8_Typeless => Format.R24_UNorm_X8_Typeless,
                    Format.R32_Typeless => Format.R32_Float,
                    Format.R32G8X24_Typeless => Format.R32_Float_X8X24_Typeless,
                    Format.R16_Typeless => Format.R16_UNorm,
                    _ => throw new NotSupportedException($"Scene depth format {d.Format} cannot be read."),
                };
                if (d.SampleDescription.Count != 1) throw new NotSupportedException("Scene depth is multisampled.");
                _view = device.CreateShaderResourceView(texture, new(ShaderResourceViewDimension.Texture2D, format, 0, 1));
                _key = key;
            }
        }
        catch (Exception ex) { Release(); Status = "Scene depth cannot be read: " + ex.GetBaseException().Message; return false; }
        view = _view; width = depth->ActualWidth; height = depth->ActualHeight;
        Status = $"Game depth {width}x{height}, read directly.";
        return true;
    }

    void Release() { _view?.Dispose(); _view = null; _key = 0; }

    public void Dispose() => Release();
}
