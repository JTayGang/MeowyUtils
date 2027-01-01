using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace RealDebuffs.Gpu;

/// The in-game half of the real shadows: tells SunShadows when the game has drawn its shadow maps. The hook is made when a mesh first stands in the world, and everything it relies on is compared before use:
/// anything unlike what is expected means no shadow of ours. Any error switches it off for the session.
public sealed unsafe class ShadowCaster(IDalamudPluginInterface pi, IGameInteropProvider interop, FxRenderer fx, IPluginLog log) : IDisposable
{
    delegate nint SetTarget(ImmediateContext* context, RenderCommandSetTarget* command);

    delegate void SetViewports(nint context, uint count, Viewport* views);

    readonly object _gate = new();              // held by the render thread while it works on ours, and by whoever takes ours away
    Hook<SetTarget>? _hook;
    ID3D11Device? _device;
    ID3D11DeviceContext1? _context;
    SunShadows? _sun;
    LampShadows? _lamps;
    Hook<SetViewports>? _views;
    nint _lamp;                                 // the lamp's map that the game is drawing now
    string? _noLamps;                           // why lamps are left alone
    CameraWatch? _watch;
    int _looks;                                 // how often this frame's picture may still be asked for its camera
    volatile bool _on, _failed;
    string _status = "not used yet";

    public string Status => _on && _sun != null ? $"{_status}; {_sun.Status}; {_noLamps ?? _lamps?.Status}; camera: {ImageCamera.Status}" : _status;

    /// Once a frame, before the effects: whether they are to say what of theirs casts one.
    public bool Update(bool enabled)
    {
        if (!enabled) { if (_on) Stop("switched off"); }
        else if (!_on && !_failed && fx.HasCasters) Start();
        return enabled && !_failed;
    }

    void Start()
    {
        try
        {
            nint at = ImmediateContext.Addresses.DoSetTargetCommand.Value, handle = pi.UiBuilder.DeviceHandle;
            if (at == 0 || handle == 0) { _failed = true; _status = "the game's drawing could not be followed"; return; }
            if (_sun == null)
            {
                Marshal.AddRef(handle); _device = new ID3D11Device(handle);
                _context = _device.ImmediateContext.QueryInterface<ID3D11DeviceContext1>(); _sun = new SunShadows(_device); _watch = new CameraWatch(_device); _lamps = new LampShadows(_device);
            }
            _hook ??= interop.HookFromAddress<SetTarget>(at, OnSetTarget);
            _status = "on"; _on = true; _hook.Enable(); _lamp = 0;
            try { _views ??= interop.HookFromAddress<SetViewports>((*(nint**)_context!.NativePointer)[LampShadows.SetViewportsAt], OnViewports); if (_noLamps == null) _views.Enable(); }
            catch (Exception ex) { NoLamps(ex); }
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Stop(string why) { _on = false; _status = why; _hook?.Disable(); _views?.Disable(); }

    /// Lamps are an extra: what goes wrong with them leaves the sun's shadows as they are.
    void NoLamps(Exception ex) { _noLamps = "lamps: off: " + ex.GetBaseException().Message; _lamp = 0; _views?.Disable(); log.Warning(ex, "RealDebuffs: lamps cast no shadows of effects this session."); }

    void Fail(Exception ex) { _on = false; _failed = true; _status = "off: " + ex.GetBaseException().Message; log.Error(ex, "RealDebuffs: shadows are off for this session."); }

    /// On the game's render thread, each time it is about to turn to another target; what it drew last is still bound.
    nint OnSetTarget(ImmediateContext* context, RenderCommandSetTarget* command)
    {
        if (_on && fx.HasCasters) lock (_gate) if (_on) try { Leaving(context, command); } catch (Exception ex) { Fail(ex); }
        return _hook!.Original(context, command);
    }

    /// Every change of viewport, whoever makes it; only the game's own within a lamp's map matter.
    void OnViewports(nint context, uint count, Viewport* views)
    {
        if (_on && _lamp != 0 && _context is { } own && context == own.NativePointer) lock (_gate) if (_on && _lamp != 0) try
        {
            uint n = 1; Viewport now = default; own.RSGetViewports(ref n, &now);
            if (n > 0 && (count == 0 || views == null || now.X != views->X || now.Y != views->Y || now.Width != views->Width || now.Height != views->Height)) _lamps!.EndTile(own);
        }
        catch (Exception ex) { NoLamps(ex); }
        _views!.Original(context, count, views);
    }

    /// The maps of single lamps, by their places (shadowlab/README.md): one for each, and the one that characters near a lamp are drawn into. Not 0x160 and 0x230: the game keeps those from frame to frame
    /// and draws them anew a piece at a time, so a shadow of ours would stay behind in them.
    static bool IsLamp(RenderTargetManager* t, Texture* map)
    {
        if (map == null) return false;
        if (*(Texture**)((byte*)t + 0x138) == map) return true;
        for (int at = 0x188; at <= 0x220; at += 8) if (*(Texture**)((byte*)t + at) == map) return true;
        return false;
    }

    void Lamps(RenderTargetManager* targets, Texture* was, Texture* next)
    {
        if (was == next && _lamp != 0) { _lamps!.EndTile(_context!); return; }
        if (_lamp != 0)
        {
            bool same = was != null && _lamp == (nint)was; _lamp = 0;
            if (same && was->D3D11Texture2D != null && ReallyBound((nint)was->D3D11Texture2D))
            {
                _lamps!.EndTile(_context!); var (centre, reach) = fx.CastBounds;
                Marshal.AddRef((nint)was->D3D11Texture2D); using var texture = new ID3D11Texture2D((nint)was->D3D11Texture2D); _lamps.Inject(_context!, texture, fx.Cast, centre, reach);
            }
        }
        if (fx.HasSolid && IsLamp(targets, next)) { _lamps!.Enter(_context!); _lamp = (nint)next; }
    }

    /// The sun's cascades, one under another. ClientStructs has the field without a name of its own, so it is read by its place, and never followed unless the game has just drawn into it.
    static Texture* Atlas(RenderTargetManager* t) => *(Texture**)((byte*)t + 0x128);

    void Leaving(ImmediateContext* context, RenderCommandSetTarget* command)
    {
        var targets = RenderTargetManager.Instance();
        if (targets == null || context == null || command == null || _sun == null) return;
        Texture* atlas = Atlas(targets);
        if (_noLamps == null) try { Lamps(targets, context->CurrentDepthStencilBuffer, command->DepthBuffer); } catch (Exception ex) { NoLamps(ex); }
        if (atlas != null && command->DepthBuffer == atlas && context->CurrentDepthStencilBuffer != atlas) { _looks = 0; _sun.Enter(_context!); return; }
        // the picture itself: the first few times the game leaves it, whatever drew last had the camera bound
        if (_looks > 0 && targets->DepthStencil != null && context->CurrentDepthStencilBuffer == targets->DepthStencil) { _looks--; _watch!.Take(_context!, ImageCamera.Drawing); return; }
        if (atlas == null || context->CurrentDepthStencilBuffer != atlas || atlas->D3D11Texture2D == null || atlas->ActualHeight <= atlas->ActualWidth) return;
        if (!ReallyBound((nint)atlas->D3D11Texture2D)) { _status = "the shadow map is not what is bound"; return; }
        _status = "on";
        _sun.EndCascade(_context!, (int)atlas->ActualWidth);
        if (command->DepthBuffer == atlas) return;
        Marshal.AddRef((nint)atlas->D3D11Texture2D);
        using var texture = new ID3D11Texture2D((nint)atlas->D3D11Texture2D);
        _sun.Inject(_context!, texture, fx.Cast);
        _watch!.Collect(_context!); _looks = 6;
        fx.CastDone(); _lamps?.Next();
    }

    bool ReallyBound(nint texture)
    {
        var colour = new ID3D11RenderTargetView[1];
        _context!.OMGetRenderTargets(1, colour, out var depth);
        using var resource = depth?.Resource;
        bool same = resource != null && resource.NativePointer == texture;
        depth?.Dispose(); colour[0]?.Dispose();
        return same;
    }

    public void Dispose()
    {
        _failed = true; Stop("closed");
        lock (_gate) { _sun?.Dispose(); _sun = null; _lamps?.Dispose(); _lamps = null; _watch?.Dispose(); _watch = null; _context?.Dispose(); _context = null; _device?.Dispose(); _device = null; }
        _views?.Dispose(); _hook?.Dispose();
    }
}
