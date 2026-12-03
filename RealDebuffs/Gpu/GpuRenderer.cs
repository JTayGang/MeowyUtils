using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Plugin;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RealDebuffs.Gpu;

/// Draws a GpuBatch with Gpu3D.hlsl into a private target on the game's device (deferred context, game state restored); ImGui shows it as one image.
internal sealed unsafe class GpuRenderer : IDisposable
{
    const int Samples = 4, Wide = 1024, CupVerts = 32 * 14 * 6, SolidVerts = 16 * 32 * 6;
    const uint FrameBytes = 11 * 16, MaterialBytes = GpuMaterials.Slots * 4 * 16;

    // Native D3D11_QUERY_DATA_TIMESTAMP_DISJOINT layout (UINT64 + 32-bit BOOL), kept local so the query read needs no Vortice wrapper type.
    [StructLayout(LayoutKind.Sequential)]
    struct TimestampDisjointResult
    {
        public ulong Frequency;
        public int Disjoint;
    }

    readonly IDalamudPluginInterface _pi;
    ID3D11Device? _device;
    ID3D11DeviceContext? _immediate, _deferred;
    ID3D11VertexShader? _vsTube, _vsCup, _vsSolid, _vsFull;
    ID3D11PixelShader? _ps, _psResolve;
    readonly ID3D11Texture2D?[] _data = new ID3D11Texture2D?[4];            // rows, tubes, cups, solids
    readonly ID3D11ShaderResourceView?[] _dataSrv = new ID3D11ShaderResourceView?[4];
    static readonly uint[] DataHeight = { 16, 1, 1, 8 };
    ID3D11Buffer? _frameBody, _frameShadow, _materials;
    ID3D11Texture2D? _msaa, _depth, _out;
    ID3D11RenderTargetView? _msaaRtv, _outRtv;
    ID3D11ShaderResourceView? _msaaSrv, _outSrv;
    ID3D11DepthStencilView? _dsv;
    ID3D11BlendState? _alphaBlend, _opaque;
    ID3D11DepthStencilState? _depthOn, _depthOff;
    ID3D11RasterizerState? _raster;
    int _w, _h;
    readonly Vector4[] _materialTable = new Vector4[GpuMaterials.Slots * 4];

    // GPU time of the last finished frame, from timestamp queries (3 in flight so the CPU never waits).
    readonly (ID3D11Query disjoint, ID3D11Query start, ID3D11Query end, bool pending)[] _timers = new (ID3D11Query, ID3D11Query, ID3D11Query, bool)[3];
    int _timer;

    public string? Error { get; private set; }
    public double GpuMs { get; private set; }

    public GpuRenderer(IDalamudPluginInterface pi) { _pi = pi; GpuMaterials.Fill(_materialTable); }

    /// What ImGui should draw, once Prepare has succeeded.
    public ImTextureID Texture
    {
        get { nint p = _outSrv?.NativePointer ?? 0; return Unsafe.As<nint, ImTextureID>(ref p); }
    }

    /// Creates or resizes everything for this screen size. False = stay on the mesh path (the reason is in Error).
    public bool Prepare(int w, int h)
    {
        if (Error != null) return false;
        try
        {
            if (_device == null && !CreateDevice()) return false;
            if (_w != w || _h != h) CreateTargets(w, h);
            return true;
        }
        catch (Exception ex) { Error = ex.GetBaseException().Message; Release(); return false; }
    }

    /// Draws the batch and leaves the picture in Texture.
    public void Render(GpuBatch b, StudioLightRig rig, float time)
    {
        if (_device == null || _out == null) return;
        var imm = _immediate!; var ctx = _deferred!;
        Poll(imm);

        for (int i = 0; i < 4; i++) Upload(imm, _data[i]!, i switch { 0 => b.Rows, 1 => b.Tubes, 2 => b.Cups, _ => b.Solids });
        Frame(imm, _frameBody!, rig, time, 0f);
        Frame(imm, _frameShadow!, rig, time, 1f);
        fixed (Vector4* m = _materialTable) imm.UpdateSubresource(_materials!, 0u, null, (IntPtr)m, 0u, 0u);

        int tubeVerts = 0;
        for (int t = 0; t < b.TubeCount; t++) tubeVerts = Math.Max(tubeVerts, (int)(b.Tubes[t * 4 + 1].X * b.Tubes[t * 4 + 1].Y) * 6);

        ctx.ClearRenderTargetView(_msaaRtv!, new Color4(0f, 0f, 0f, 0f));
        ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
        ctx.OMSetRenderTargets(_msaaRtv!, _dsv);
        ctx.RSSetViewport(0f, 0f, _w, _h);
        ctx.RSSetState(_raster);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShaderResources(0, _dataSrv!);
        ctx.PSSetShader(_ps);
        ctx.PSSetConstantBuffer(1, _materials);
        ctx.OMSetBlendState(_alphaBlend);

        if (b.TubeCount > 0)  // the shadow first, under everything
        {
            SetFrame(ctx, _frameShadow!); ctx.OMSetDepthStencilState(_depthOff);
            ctx.VSSetShader(_vsTube); ctx.DrawInstanced((uint)tubeVerts, (uint)b.TubeCount, 0, 0);
        }
        SetFrame(ctx, _frameBody!); ctx.OMSetDepthStencilState(_depthOn);
        if (b.TubeCount > 0) { ctx.VSSetShader(_vsTube); ctx.DrawInstanced((uint)tubeVerts, (uint)b.TubeCount, 0, 0); }
        if (b.CupCount > 0) { ctx.VSSetShader(_vsCup); ctx.DrawInstanced(CupVerts, (uint)b.CupCount, 0, 0); }
        if (b.SolidCount > 0) { ctx.VSSetShader(_vsSolid); ctx.DrawInstanced(SolidVerts, (uint)b.SolidCount, 0, 0); }

        ctx.OMSetRenderTargets(_outRtv!, null);  // resolve: average the samples, hand ImGui straight alpha
        ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_depthOff);
        ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psResolve);
        ctx.PSSetShaderResources(4, new[] { _msaaSrv! });
        ctx.Draw(3, 0);

        ctx.PSUnsetShaderResources(4, 1); ctx.VSUnsetShaderResources(0, 4); ctx.UnsetRenderTargets();
        using ID3D11CommandList list = ctx.FinishCommandList(false);

        if (NextTimer() is int k)
        {
            imm.Begin(_timers[k].disjoint); imm.End(_timers[k].start);
            imm.ExecuteCommandList(list, true);
            imm.End(_timers[k].end); imm.End(_timers[k].disjoint);
            _timers[k].pending = true;
        }
        else imm.ExecuteCommandList(list, true);
    }

    static void SetFrame(ID3D11DeviceContext ctx, ID3D11Buffer frame) { ctx.VSSetConstantBuffer(0, frame); ctx.PSSetConstantBuffer(0, frame); }

    void Frame(ID3D11DeviceContext imm, ID3D11Buffer buffer, StudioLightRig r, float time, float shadowPass)
    {
        Span<Vector4> f = stackalloc Vector4[11];
        f[0] = new(_w, _h, 1f / _w, 1f / _h); f[1] = new(time, GpuBatch.DepthRange, 0f, r.ShadowStrength);
        f[2] = new(r.Key, 0); f[3] = new(r.Fill, 0); f[4] = new(r.Rim, 0);
        f[5] = new(r.KeyColor, 0); f[6] = new(r.FillColor, 0); f[7] = new(r.RimColor, 0);
        f[8] = new(r.ShadowDirection, 0.6f, shadowPass);
        fixed (Vector4* p = f) imm.UpdateSubresource(buffer, 0u, null, (IntPtr)p, 0u, 0u);
    }

    static void Upload(ID3D11DeviceContext imm, ID3D11Texture2D tex, Vector4[] src)
    {
        fixed (Vector4* p = src) imm.UpdateSubresource(tex, 0u, null, (IntPtr)p, Wide * 16u, 0u);
    }

    // ---- setup ----

    bool CreateDevice()
    {
        nint borrowed = _pi.UiBuilder.DeviceHandle;
        if (borrowed == 0) return false;  // not exposed yet; try again next frame
        Guid iid = typeof(ID3D11Device).GUID;
        int hr = Marshal.QueryInterface(borrowed, in iid, out nint owned);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        _device = new ID3D11Device(owned);
        _immediate = _device.ImmediateContext;
        _deferred = _device.CreateDeferredContext();

        string source = ReadShader();
        _vsTube = _device.CreateVertexShader(Compile(source, "VSTube", "vs_5_0"));
        _vsCup = _device.CreateVertexShader(Compile(source, "VSCup", "vs_5_0"));
        _vsSolid = _device.CreateVertexShader(Compile(source, "VSSolid", "vs_5_0"));
        _vsFull = _device.CreateVertexShader(Compile(source, "VSFull", "vs_5_0"));
        _ps = _device.CreatePixelShader(Compile(source, "PSMain", "ps_5_0"));
        _psResolve = _device.CreatePixelShader(Compile(source, "PSResolve", "ps_5_0"));

        for (int i = 0; i < 4; i++)
        {
            _data[i] = _device.CreateTexture2D(Format.R32G32B32A32_Float, (uint)Wide, DataHeight[i], arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _dataSrv[i] = _device.CreateShaderResourceView(_data[i]!, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
        _frameBody = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _frameShadow = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _materials = _device.CreateBuffer(new BufferDescription(MaterialBytes, BindFlags.ConstantBuffer));

        _alphaBlend = _device.CreateBlendState(BlendDescription.AlphaBlend);  // premultiplied over
        _opaque = _device.CreateBlendState(BlendDescription.Opaque);
        DepthStencilDescription d = DepthStencilDescription.Default;
        d.DepthFunc = ComparisonFunction.LessEqual; _depthOn = _device.CreateDepthStencilState(d);
        d.DepthEnable = false; _depthOff = _device.CreateDepthStencilState(d);
        _raster = _device.CreateRasterizerState(RasterizerDescription.CullNone);

        try { for (int i = 0; i < _timers.Length; i++) _timers[i] = (_device.CreateQuery(QueryType.TimestampDisjoint), _device.CreateQuery(QueryType.Timestamp), _device.CreateQuery(QueryType.Timestamp), false); }
        catch { Array.Clear(_timers); }  // no timing, still draws
        return true;
    }

    void CreateTargets(int w, int h)
    {
        Drop(ref _msaaRtv); Drop(ref _msaaSrv); Drop(ref _msaa); Drop(ref _dsv); Drop(ref _depth); Drop(ref _outRtv); Drop(ref _outSrv); Drop(ref _out);
        _w = w; _h = h;
        _msaa = _device!.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, Samples, 0));
        _msaaRtv = _device.CreateRenderTargetView(_msaa, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2DMultisampled, Format.R8G8B8A8_UNorm));
        _msaaSrv = _device.CreateShaderResourceView(_msaa, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2DMultisampled, Format.R8G8B8A8_UNorm));
        _depth = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, (uint)w, (uint)h, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, Samples, 0));
        _dsv = _device.CreateDepthStencilView(_depth, new DepthStencilViewDescription(_depth, DepthStencilViewDimension.Texture2DMultisampled));
        _out = _device.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
        _outSrv = _device.CreateShaderResourceView(_out, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        _outRtv = _device.CreateRenderTargetView(_out, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
    }

    // ---- timing ----

    int? NextTimer()
    {
        if (_timers[0].disjoint == null) return null;
        for (int i = 0; i < _timers.Length; i++)
        {
            int k = (_timer + i) % _timers.Length;
            if (_timers[k].pending) continue;
            _timer = (k + 1) % _timers.Length; return k;
        }
        return null;  // all still in flight: skip this frame's timing rather than stall
    }

    void Poll(ID3D11DeviceContext imm)
    {
        for (int k = 0; k < _timers.Length; k++)
        {
            if (_timers[k].disjoint == null || !_timers[k].pending) continue;
            if (!imm.GetData(_timers[k].disjoint, AsyncGetDataFlags.DoNotFlush, out TimestampDisjointResult dj)) continue;
            if (!imm.GetData(_timers[k].start, AsyncGetDataFlags.DoNotFlush, out ulong s)) continue;
            if (!imm.GetData(_timers[k].end, AsyncGetDataFlags.DoNotFlush, out ulong e)) continue;
            _timers[k].pending = false;
            if (dj.Disjoint == 0 && dj.Frequency > 0 && e >= s) GpuMs = (e - s) * 1000d / dj.Frequency;
        }
    }


    static string ReadShader()
    {
        using var s = typeof(GpuRenderer).Assembly.GetManifestResourceStream("Gpu3D.hlsl") ?? throw new InvalidOperationException("Gpu3D.hlsl is not embedded.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static byte[] Compile(string source, string entry, string target)
    {
        byte[] src = Encoding.UTF8.GetBytes(source);
        IntPtr code = 0, errors = 0;
        try
        {
            int hr;
            fixed (byte* p = src) hr = D3DCompile((IntPtr)p, (nuint)src.Length, 0, 0, 0, entry, target, 1u << 11, 0, out code, out errors);
            if (hr < 0)
                throw new InvalidOperationException($"HLSL {entry} ({target}): {(errors != 0 ? Encoding.UTF8.GetString(BlobBytes(errors)).TrimEnd('\0', '\r', '\n') : "no diagnostic")} (0x{hr:X8})");
            return BlobBytes(code);
        }
        finally { if (code != 0) Marshal.Release(code); if (errors != 0) Marshal.Release(errors); }
    }

    static byte[] BlobBytes(IntPtr blob)  // ID3DBlob: slot 3 = GetBufferPointer, slot 4 = GetBufferSize
    {
        void** vtable = *(void***)blob;
        IntPtr data = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtable[3])(blob);
        nuint size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)vtable[4])(blob);
        byte[] bytes = new byte[checked((int)size)];
        Marshal.Copy(data, bytes, 0, bytes.Length);
        return bytes;
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    static extern int D3DCompile(IntPtr src, nuint size, IntPtr name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    // ---- teardown ----

    void Release()
    {
        foreach (var t in _timers) { t.end?.Dispose(); t.start?.Dispose(); t.disjoint?.Dispose(); }
        Array.Clear(_timers);
        Drop(ref _msaaRtv); Drop(ref _msaaSrv); Drop(ref _msaa); Drop(ref _dsv); Drop(ref _depth); Drop(ref _outRtv); Drop(ref _outSrv); Drop(ref _out);
        Drop(ref _alphaBlend); Drop(ref _opaque); Drop(ref _depthOn); Drop(ref _depthOff); Drop(ref _raster);
        Drop(ref _frameBody); Drop(ref _frameShadow); Drop(ref _materials);
        Drop(ref _vsTube); Drop(ref _vsCup); Drop(ref _vsSolid); Drop(ref _vsFull); Drop(ref _ps); Drop(ref _psResolve);
        for (int i = 0; i < 4; i++) { Drop(ref _dataSrv[i]); Drop(ref _data[i]); }
        Drop(ref _deferred); Drop(ref _device); _immediate = null; _w = _h = 0;
    }

    static void Drop<T>(ref T? x) where T : class, IDisposable { x?.Dispose(); x = null; }

    public void Dispose() => Release();
}
