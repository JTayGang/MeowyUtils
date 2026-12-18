using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FPSBooster;

/// The game's scene depth as a shader resource: a view over RenderTargetManager's depth texture, made on the device that owns it and rebuilt only when the game replaces the texture. It replaces the old OMSetRenderTargets hook; nothing is bound, copied or captured, so there is nothing to start. Read-only: the view is never used as an output.
public sealed class SceneDepth : IDisposable
{
    ID3D11ShaderResourceView? _view;
    nint _key;

    /// What the last TryAcquire found, for the settings readout.
    public string Status { get; private set; } = "Not used yet.";

    /// A caller-owned reference to the depth view (dispose it) and the rendered size of the depth image; sample it with Load at screen UV times that size. False with the reason in status when the game has no readable depth yet.
    public bool TryAcquire(out ID3D11ShaderResourceView? view, out uint width, out uint height, out string status)
    {
        view = null;
        width = height = 0;
        if (!GameScene.TryCaptureTargets(out GameTargets game, out status))
        {
            Status = status;
            return false;
        }

        try
        {
            if (_view == null || _key != game.DepthTexture)
            {
                Release();
                using ID3D11Texture2D texture = GameScene.Borrow(game.DepthTexture);
                _view = CreateView(texture.Device, texture);   // the wrapper Device returns belongs to the texture wrapper; it is used only inside this call
                _key = game.DepthTexture;   // the view keeps the texture alive, so the pointer cannot be reused while cached
            }
        }
        catch (Exception ex)
        {
            Release();
            status = Status = "Scene depth cannot be read: " + ex.GetBaseException().Message;
            return false;
        }

        Marshal.AddRef(_view!.NativePointer);
        view = new(_view.NativePointer);
        width = game.DepthWidth;
        height = game.DepthHeight;
        status = Status = $"Game depth {width}×{height}, read directly.";
        return true;
    }

    /// A shader view over a typeless game depth texture, on the device that owns it. Throws for formats or sample counts a shader cannot Load from.
    public static ID3D11ShaderResourceView CreateView(ID3D11Device device, ID3D11Texture2D depthTexture)
    {
        Texture2DDescription description = depthTexture.Description;
        Format format = description.Format switch
        {
            Format.R24G8_Typeless => Format.R24_UNorm_X8_Typeless,
            Format.R32_Typeless => Format.R32_Float,
            Format.R32G8X24_Typeless => Format.R32_Float_X8X24_Typeless,
            Format.R16_Typeless => Format.R16_UNorm,
            _ => throw new NotSupportedException($"Scene depth format {description.Format} cannot be read."),
        };
        if (description.SampleDescription.Count != 1)
            throw new NotSupportedException("Scene depth is multisampled.");

        return device.CreateShaderResourceView(depthTexture, new(ShaderResourceViewDimension.Texture2D, format, 0, 1));
    }

    void Release()
    {
        _view?.Dispose();
        _view = null;
        _key = 0;
    }

    public void Dispose() => Release();
}
