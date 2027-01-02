using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RealWeathers.Gpu;

/// Where the renderer gets the frame from: the game (GameFrame), or the viewer's stand-in. Neither texture is written to.
public interface IFrameSource
{
    nint DeviceHandle { get; }
    /// The finished game frame before Dalamud draws. The caller disposes it, which releases only that reference.
    ID3D11Texture2D? BackBuffer();
    /// The scene's depth as something to read, and the size of its rendered part. Owned by the source.
    ID3D11ShaderResourceView? Depth(ID3D11Device device, out uint width, out uint height);
}

/// Draws Weather.hlsl into one picture the size of the screen, for ImGui to lay under every window.
/// Fails soft: any error turns it off for the session, with the reason in Error.
public sealed unsafe class WeatherRenderer(IFrameSource source, string? cacheFolder) : IDisposable
{
    // name, motes to a box (three boxes), in the shader's order
    static readonly (string Name, int Each)[] Motes = [("rain", 15000), ("snow", 9000), ("hail", 1800), ("dust", 9000), ("leaves", 700), ("pollen", 1300), ("fireflies", 512), ("petals", 1400), ("eaves", 4608)];
    const int RoofSide = ShelterMap.Side;

    ID3D11Device? _device;
    ID3D11DeviceContext? _imm, _ctx;
    ID3D11VertexShader? _vsFull, _vsMote;
    ID3D11PixelShader? _psTone, _psWorld, _psMote, _psFinal;
    ID3D11Buffer? _frame, _draw;
    ID3D11SamplerState? _wrap, _clamp;
    ID3D11BlendState? _over, _opaque;
    ID3D11RasterizerState? _raster;
    ID3D11DepthStencilState? _noDepth;
    ID3D11Texture2D? _noise, _roof, _layer, _out, _scene;
    ID3D11ShaderResourceView? _noiseSrv, _roofSrv, _layerSrv, _outSrv, _sceneSrv;
    ID3D11RenderTargetView? _layerRtv, _outRtv;
    // the sky's light, one pixel, read from one and written to the other
    readonly ID3D11Texture2D?[] _tone = new ID3D11Texture2D?[2]; readonly ID3D11ShaderResourceView?[] _toneSrv = new ID3D11ShaderResourceView?[2]; readonly ID3D11RenderTargetView?[] _toneRtv = new ID3D11RenderTargetView?[2];
    int _toneNow;
    int _w, _h; uint _sceneW, _sceneH; Format _sceneFormat;
    readonly (ID3D11Query Disjoint, ID3D11Query Start, ID3D11Query End, bool Pending)[] _timers = new (ID3D11Query, ID3D11Query, ID3D11Query, bool)[3];
    int _timer;
    Task<Compiled>? _compiling;
    sealed record Compiled(byte[] Full, byte[] Mote, byte[] Tone, byte[] World, byte[] PsMote, byte[] Final, byte[] Noise);

    /// What ended drawing for this session, or null.
    public string? Error { get; private set; }
    /// Why nothing can be drawn now, or null: an error, or a frame that could not be read so many times on end. The latter may pass: call Look.
    public string? Fault => Error ?? (_failed >= Enough ? _note : null);
    public string Status => Error ?? (_drawing ? $"on, {_sceneW}x{_sceneH} {_sceneFormat}, depth {_depthW}x{_depthH}" : _note);
    const int Enough = 120;
    string _note = "not used yet"; bool _drawing; int _failed; uint _depthW, _depthH;
    public double GpuMs { get; private set; }
    /// The finished picture, straight alpha.
    public nint Picture => _outSrv?.NativePointer ?? 0;

    /// Reads the game's frame and draws the weather over it. False when there is nothing to show this frame.
    /// keepInterface: off only for the viewer, to measure the weather where the interface lies.
    public bool Render(int w, int h, Conductor sky, bool keepInterface = true)
    {
        if (Error != null || w < 64 || h < 64) return false;
        try
        {
            if (Read(w, h, out uint dw, out uint dh) is not { } depth) return false;
            Vector4[] d = sky.Data;
            d[0] = new(w, h, 1f / w, 1f / h); d[1].Y = keepInterface ? 1f : 0f; d[11] = new(dw, dh, 1f, d[11].W);
            fixed (Vector4* p = d) _imm!.UpdateSubresource(_frame!, 0u, null, (IntPtr)p, 0u, 0u);
            if (sky.Shelter.Changed)
            {
                fixed (Vector2* p = sky.Shelter.Height) _imm!.UpdateSubresource(_roof!, 0u, null, (IntPtr)p, RoofSide * 8u, 0u);
                sky.Shelter.Changed = false;
            }

            Poll();
            int slot = _timer; bool timed = !_timers[slot].Pending;
            if (timed) { _imm!.Begin(_timers[slot].Disjoint); _imm.End(_timers[slot].Start); }
            Draw(depth, d);
            if (timed) { _imm!.End(_timers[slot].End); _imm.End(_timers[slot].Disjoint); _timers[slot].Pending = true; _timer = (slot + 1) % _timers.Length; }
            return true;
        }
        catch (Exception ex) { Stop(ex); return false; }
    }

    /// Gets ready to draw, before there is anything to. False while it needs more time; true as well when it has failed, which Fault tells.
    public bool Warm()
    {
        if (Error != null || _device != null) return true;
        try { return CreateDevice() || _failed >= Enough; } catch (Exception ex) { Stop(ex); return true; }
    }

    /// Tries to read a frame without drawing anything, to find out whether what was wrong has passed.
    public void Look(int w, int h)
    {
        if (Error != null || w < 64 || h < 64) return;
        try { Read(w, h, out _, out _); } catch (Exception ex) { Stop(ex); }
    }

    void Stop(Exception ex) { Error = ex.GetBaseException().Message; Release(); }

    /// The game's frame and depth, or null when one of them cannot be had this time.
    ID3D11ShaderResourceView? Read(int w, int h, out uint dw, out uint dh)
    {
        dw = dh = 0;
        if (!Prepare(w, h) || !Capture()) return null;
        if (source.Depth(_device!, out dw, out dh) is not { } depth) { Not("the scene's depth cannot be read"); return null; }
        _depthW = dw; _depthH = dh; _drawing = true; _failed = 0;
        return depth;
    }
    bool Not(string why) { _note = why; _drawing = false; if (_failed < Enough) _failed++; return false; }

    void Draw(ID3D11ShaderResourceView depth, Vector4[] d)
    {
        // a deferred context, so that none of the game's own state is touched
        var c = _ctx!;
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList); c.RSSetState(_raster); c.RSSetViewport(0f, 0f, _w, _h); c.OMSetDepthStencilState(_noDepth);
        c.VSSetConstantBuffer(0, _frame); c.PSSetConstantBuffer(0, _frame); c.VSSetConstantBuffer(1, _draw);
        c.PSSetSampler(0, _wrap); c.PSSetSampler(1, _clamp);
        c.PSSetShaderResource(0, _sceneSrv!); c.PSSetShaderResource(1, depth); c.PSSetShaderResource(2, _noiseSrv!); c.PSSetShaderResource(3, _roofSrv!); c.VSSetShaderResource(3, _roofSrv!);

        int next = 1 - _toneNow;
        c.OMSetBlendState(_opaque); c.OMSetRenderTargets(_toneRtv[next]!); c.RSSetViewport(0f, 0f, 2f, 1f);
        c.PSSetShaderResource(5, _toneSrv[_toneNow]!); c.VSSetShader(_vsFull); c.PSSetShader(_psTone); c.Draw(3, 0);
        _toneNow = next;

        c.OMSetRenderTargets(_layerRtv!); c.RSSetViewport(0f, 0f, _w, _h); c.PSSetShaderResource(5, _toneSrv[next]!);
        c.VSSetShader(_vsFull); c.PSSetShader(_psWorld); c.Draw(3, 0);

        // how thick each falls, where Conductor put it
        ReadOnlySpan<float> thick = [d[17].X, d[20].X, d[21].X, d[21].Z, d[21].W, d[28].Z, d[28].W, d[32].X, d[27].X > 0.05f ? 1f : 0f];
        c.OMSetBlendState(_over); c.VSSetShader(_vsMote); c.PSSetShader(_psMote);
        for (int kind = 0; kind < Motes.Length; kind++)
        {
            if (thick[kind] < 0.003f) continue;
            var p = new Vector4(kind, Motes[kind].Each, 0f, 0f);
            c.UpdateSubresource(_draw!, 0u, null, (IntPtr)(&p), 0u, 0u);
            c.Draw((uint)(Motes[kind].Each * 3 * 6), 0);
        }

        c.OMSetRenderTargets(_outRtv!); c.OMSetBlendState(_opaque);
        c.PSSetShaderResource(4, _layerSrv!); c.VSSetShader(_vsFull); c.PSSetShader(_psFinal); c.Draw(3, 0);
        using ID3D11CommandList list = c.FinishCommandList(false);
        _imm!.ExecuteCommandList(list, true);
    }

    // ---- the game's picture ----

    bool Capture()
    {
        using ID3D11Texture2D? back = source.BackBuffer();
        if (back == null) return Not("the game's picture cannot be had");
        Texture2DDescription d = back.Description;
        Format f = d.Format switch
        {
            Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
            Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
            Format.R10G10B10A2_UNorm or Format.R10G10B10A2_Typeless => Format.R10G10B10A2_UNorm,
            _ => Format.Unknown,
        };
        if (f == Format.Unknown) return Not($"the game's picture has a format that is not handled, {d.Format}");
        if (_scene == null || _sceneFormat != f || _sceneW != d.Width || _sceneH != d.Height)
        {
            Drop(ref _sceneSrv); Drop(ref _scene);
            _scene = _device!.CreateTexture2D(new Texture2DDescription(f, d.Width, d.Height, 1, 0, BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.GenerateMips));
            _sceneSrv = _device.CreateShaderResourceView(_scene);
            _sceneFormat = f; _sceneW = d.Width; _sceneH = d.Height;
        }
        if (d.SampleDescription.Count > 1) _imm!.ResolveSubresource(_scene, 0, back, 0, f);
        else _imm!.CopySubresourceRegion(_scene, 0, 0, 0, 0, back, 0);
        _imm!.GenerateMips(_sceneSrv!);
        return true;
    }

    // ---- setting up ----

    bool Prepare(int w, int h)
    {
        if (_device == null && !CreateDevice()) return false;
        if (_w == w && _h == h) return true;
        Drop(ref _layerSrv); Drop(ref _layerRtv); Drop(ref _layer); Drop(ref _outSrv); Drop(ref _outRtv); Drop(ref _out);
        (ID3D11Texture2D, ID3D11RenderTargetView, ID3D11ShaderResourceView) Target(Format f)
        {
            var t = _device!.CreateTexture2D(new Texture2DDescription(f, (uint)w, (uint)h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            return (t, _device.CreateRenderTargetView(t), _device.CreateShaderResourceView(t));
        }
        (_layer, _layerRtv, _layerSrv) = Target(Format.R16G16B16A16_Float);
        (_out, _outRtv, _outSrv) = Target(Format.R8G8B8A8_UNorm);
        _w = w; _h = h;
        return true;
    }

    /// Compiles on a worker, so that the first weather does not hold the game up; false until it is done.
    bool CreateDevice()
    {
        nint borrowed = source.DeviceHandle;
        if (borrowed == 0) return Not("the game's graphics device cannot be had");
        _compiling ??= Task.Run(() =>
        {
            using var stream = typeof(WeatherRenderer).Assembly.GetManifestResourceStream("Weather.hlsl") ?? throw new InvalidOperationException("Weather.hlsl is not embedded.");
            string hlsl = new StreamReader(stream, Encoding.UTF8).ReadToEnd();
            Task<byte[]> Get(string entry, string target) => Task.Run(() => Shaders.Compile(hlsl, entry, target, cacheFolder));
            var all = new[] { Get("VSFull", "vs_5_0"), Get("VSMote", "vs_5_0"), Get("PSTone", "ps_5_0"), Get("PSWorld", "ps_5_0"), Get("PSMote", "ps_5_0"), Get("PSFinal", "ps_5_0"), Noise.Made.Value };
            Task.WaitAll(all);
            return new Compiled(all[0].Result, all[1].Result, all[2].Result, all[3].Result, all[4].Result, all[5].Result, all[6].Result);
        });
        if (!_compiling.IsCompleted) { _note = "compiling shaders"; return false; }
        var ready = _compiling.GetAwaiter().GetResult();

        Guid iid = typeof(ID3D11Device).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(borrowed, in iid, out nint owned));
        var dev = _device = new ID3D11Device(owned);      // from here on Release lets go of it, should any of the rest fail
        _imm = dev.ImmediateContext; _ctx = dev.CreateDeferredContext();
        _vsFull = dev.CreateVertexShader(ready.Full); _vsMote = dev.CreateVertexShader(ready.Mote);
        _psTone = dev.CreatePixelShader(ready.Tone); _psWorld = dev.CreatePixelShader(ready.World); _psMote = dev.CreatePixelShader(ready.PsMote); _psFinal = dev.CreatePixelShader(ready.Final);
        _frame = dev.CreateBuffer(new BufferDescription(Conductor.Vectors * 16, BindFlags.ConstantBuffer)); _draw = dev.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        _wrap = dev.CreateSamplerState(SamplerDescription.LinearWrap); _clamp = dev.CreateSamplerState(SamplerDescription.LinearClamp);
        _over = dev.CreateBlendState(BlendDescription.AlphaBlend);            // premultiplied over
        _opaque = dev.CreateBlendState(BlendDescription.Opaque);
        _raster = dev.CreateRasterizerState(RasterizerDescription.CullNone);
        _noDepth = dev.CreateDepthStencilState(DepthStencilDescription.None);
        _noise = dev.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, Noise.Size, Noise.Size, 1, 1, BindFlags.ShaderResource));
        fixed (byte* p = ready.Noise) _imm.UpdateSubresource(_noise, 0u, null, (IntPtr)p, Noise.Size * 4, 0u);
        _noiseSrv = dev.CreateShaderResourceView(_noise);
        _roof = dev.CreateTexture2D(new Texture2DDescription(Format.R32G32_Float, RoofSide, RoofSide, 1, 1, BindFlags.ShaderResource));
        _roofSrv = dev.CreateShaderResourceView(_roof);
        for (int i = 0; i < 2; i++)
        {
            _tone[i] = dev.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, 2, 1, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            _toneSrv[i] = dev.CreateShaderResourceView(_tone[i]!); _toneRtv[i] = dev.CreateRenderTargetView(_tone[i]!);
            _imm.ClearRenderTargetView(_toneRtv[i]!, new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));
        }
        for (int i = 0; i < _timers.Length; i++) _timers[i] = (dev.CreateQuery(QueryType.TimestampDisjoint), dev.CreateQuery(QueryType.Timestamp), dev.CreateQuery(QueryType.Timestamp), false);
        return true;
    }

    // Reads finished timestamp queries without ever waiting for one.
    void Poll()
    {
        for (int i = 0; i < _timers.Length; i++)
        {
            if (!_timers[i].Pending || !_imm!.GetData(_timers[i].Disjoint, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint d)) continue;
            if (!_imm.GetData(_timers[i].Start, AsyncGetDataFlags.DoNotFlush, out ulong a) || !_imm.GetData(_timers[i].End, AsyncGetDataFlags.DoNotFlush, out ulong z)) continue;
            _timers[i].Pending = false;
            if (!d.Disjoint && d.Frequency > 0) GpuMs = GpuMs * 0.9 + 0.1 * ((z - a) * 1000.0 / d.Frequency);
        }
    }

    static void Drop<T>(ref T? o) where T : class, IDisposable { o?.Dispose(); o = null; }

    void Release()
    {
        for (int i = 0; i < _timers.Length; i++) { _timers[i].Disjoint?.Dispose(); _timers[i].Start?.Dispose(); _timers[i].End?.Dispose(); _timers[i] = default; }
        for (int i = 0; i < 2; i++) { Drop(ref _toneSrv[i]); Drop(ref _toneRtv[i]); Drop(ref _tone[i]); }
        Drop(ref _sceneSrv); Drop(ref _scene); Drop(ref _layerSrv); Drop(ref _layerRtv); Drop(ref _layer); Drop(ref _outSrv); Drop(ref _outRtv); Drop(ref _out);
        Drop(ref _noiseSrv); Drop(ref _noise); Drop(ref _roofSrv); Drop(ref _roof); Drop(ref _frame); Drop(ref _draw); Drop(ref _wrap); Drop(ref _clamp);
        Drop(ref _over); Drop(ref _opaque); Drop(ref _raster); Drop(ref _noDepth); Drop(ref _vsFull); Drop(ref _vsMote); Drop(ref _psTone); Drop(ref _psWorld); Drop(ref _psMote); Drop(ref _psFinal);
        Drop(ref _ctx); _imm = null; Drop(ref _device); _w = _h = 0;
    }

    public void Dispose() => Release();
}

/// FXC, the compiler that comes with Windows. What it makes is kept by a hash of the source, so only the first run pays for it. Its own hash follows it in the file:
/// what a crash or a full disk has damaged is made anew.
public static unsafe class Shaders
{
    public static byte[] Compile(string source, string entry, string target, string? cache)
    {
        string? kept = cache == null ? null : Path.Combine(cache, $"{entry}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry + target + source)))[..24]}.cso");
        if (kept != null && Load(kept) is { } known) return known;
        byte[] src = Encoding.UTF8.GetBytes(source);
        nint code = 0, errors = 0;
        byte[] made;
        try
        {
            int hr;
            fixed (byte* p = src) hr = D3DCompile((nint)p, (nuint)src.Length, 0, 0, 0, entry, target, 1u << 11, 0, out code, out errors);
            if (hr < 0) throw new InvalidOperationException($"HLSL {entry} ({target}): {(errors != 0 ? Encoding.UTF8.GetString(Blob(errors)).TrimEnd('\0', '\r', '\n') : "no diagnostic")} (0x{hr:X8})");
            made = Blob(code);
        }
        finally { if (code != 0) Marshal.Release(code); if (errors != 0) Marshal.Release(errors); }
        if (kept != null) Save(kept, made);
        return made;
    }

    static byte[]? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            byte[] all = File.ReadAllBytes(file); int n = all.Length - SHA256.HashSizeInBytes;
            return n > 0 && SHA256.HashData(all.AsSpan(0, n)).AsSpan().SequenceEqual(all.AsSpan(n)) ? all[..n] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// Written beside its place and then moved there, so that it is never there by half. Without it the next run compiles again, no more.
    static void Save(string file, byte[] made)
    {
        string beside = $"{file}.{Guid.NewGuid():N}.tmp";
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllBytes(beside, [.. made, .. SHA256.HashData(made)]); File.Move(beside, file, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { File.Delete(beside); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
    }

    static byte[] Blob(nint blob)
    {
        void** vt = *(void***)blob;
        var at = ((delegate* unmanaged[Stdcall]<nint, nint>)vt[3])(blob);
        var size = ((delegate* unmanaged[Stdcall]<nint, nuint>)vt[4])(blob);
        return new ReadOnlySpan<byte>((void*)at, (int)size).ToArray();
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    static extern int D3DCompile(nint src, nuint size, nint name, nint defines, nint include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out nint code, out nint errors);
}
