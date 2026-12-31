using System.Runtime.InteropServices;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using RealWeathers.Gpu;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace RealWeathers.Game;

/// The game's finished frame and scene depth, read where they lie. Nothing is hooked, bound or written. As RealDebuffs' GameDepth.
internal sealed unsafe class GameFrame(IDalamudPluginInterface pi) : IFrameSource, IDisposable
{
    ID3D11ShaderResourceView? _view;
    nint _key;

    public nint DeviceHandle => pi.UiBuilder.DeviceHandle;

    public ID3D11Texture2D? BackBuffer()
    {
        var device = Device.Instance();
        Texture* back = device != null && device->SwapChain != null ? device->SwapChain->BackBuffer : null;
        return back == null || back->D3D11Texture2D == null ? null : Borrow(back);
    }

    public ID3D11Texture2D? DepthTexture(out uint width, out uint height)
    {
        width = height = 0;
        var manager = RenderTargetManager.Instance();
        Texture* depth = manager != null ? manager->DepthStencil : null;
        if (depth == null || depth->D3D11Texture2D == null || depth->ActualWidth == 0 || depth->ActualHeight == 0) return null;
        width = depth->ActualWidth; height = depth->ActualHeight;      // the rendered part: smaller than the texture under dynamic resolution
        return Borrow(depth);
    }

    public ID3D11ShaderResourceView? Depth(ID3D11Device device, out uint width, out uint height)
    {
        using ID3D11Texture2D? texture = DepthTexture(out width, out height);
        if (texture == null) return null;
        if (_view != null && _key == texture.NativePointer) return _view;
        Dispose();
        Texture2DDescription d = texture.Description;
        if (d.SampleDescription.Count != 1) return null;
        Format format = d.Format switch
        {
            Format.R24G8_Typeless => Format.R24_UNorm_X8_Typeless, Format.R32_Typeless => Format.R32_Float,
            Format.R32G8X24_Typeless => Format.R32_Float_X8X24_Typeless, Format.R16_Typeless => Format.R16_UNorm,
            _ => throw new NotSupportedException($"Scene depth format {d.Format} cannot be read."),
        };
        _view = device.CreateShaderResourceView(texture, new(ShaderResourceViewDimension.Texture2D, format, 0, 1));
        _key = texture.NativePointer;
        return _view;
    }

    static ID3D11Texture2D Borrow(Texture* t) { Marshal.AddRef((nint)t->D3D11Texture2D); return new((nint)t->D3D11Texture2D); }

    public void Dispose() { _view?.Dispose(); _view = null; _key = 0; }
}
