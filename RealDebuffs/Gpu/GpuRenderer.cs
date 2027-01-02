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
    const uint StripHeight = GpuBatch.StripTexels / 1024;
    const int Samples = 4, Wide = 1024, CupVerts = GpuBatch.CupSegs * GpuBatch.CupRings * 6, SolidVerts = 16 * 48 * 6;
    const uint FrameBytes = 11 * 16, MaterialBytes = GpuMaterials.Slots * 4 * 16, LiquidBytes = GpuBatch.MaxFilms * 3 * 16;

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
    ID3D11VertexShader? _vsTube, _vsCup, _vsSolid, _vsDrop, _vsFull, _vsRibbon, _vsQuad, _vsStrip, _vsFog;
    ID3D11PixelShader? _ps, _psResolve, _psLiquid, _psFog;
    // volumetric fog: PSFogVol marches a slab in world space into its own half-resolution target; noise baked on a worker, camera and depth from GameDepth
    ID3D11PixelShader? _psFogVol;
    ID3D11Texture3D? _fogNoise;
    ID3D11ShaderResourceView? _fogNoiseSrv;
    ID3D11SamplerState? _fogSamp;
    ID3D11Buffer? _fogVolCb;
    readonly ID3D11Texture2D?[] _fogSlabTex = new ID3D11Texture2D?[GpuBatch.MaxFogSlabs];
    readonly ID3D11ShaderResourceView?[] _fogSlabSrv = new ID3D11ShaderResourceView?[GpuBatch.MaxFogSlabs];
    readonly ID3D11RenderTargetView?[] _fogSlabRtv = new ID3D11RenderTargetView?[GpuBatch.MaxFogSlabs];
    int _fogSlabW, _fogSlabH;
    float _time;
    Task<byte[]>? _noiseBake;
    readonly GameDepth _gameDepth = new();
    bool _fogVolFailed;
    const float FogVolScale = 0.5f;               // the volume is smooth: it is marched at half resolution and the draw list stretches it
    const uint FogVolBytes = 21 * 16;
    readonly Vector4[] _fogVolBlock = new Vector4[FogVolBytes / 16];
    public string? FogVolError { get; private set; }
    /// What the camera and depth reads found last (for '/realdebuffs gpu').
    public string FogVolStatus => _fogVolFailed ? "stopped: " + FogVolError : _fogNoiseSrv == null ? "baking noise" : _gameDepth.Status;
    /// True if slabs can be marched now (shader and noise are up).
    public bool FogVolAvailable => !_fogVolFailed && _psFogVol != null && _fogNoiseSrv != null && _fogVolCb != null && _fogSamp != null;
    public nint FogSlabView(int slot) => _fogSlabSrv[slot]?.NativePointer ?? 0;

    public ImTextureID FogSlabTexture(int slot)
    {
        nint p = _fogSlabSrv[slot]?.NativePointer ?? 0; return Unsafe.As<nint, ImTextureID>(ref p);
    }
    /// The camera this frame, from the game's matrix (or a screen-locked stand-in when it is unavailable), for the batch.
    public FogCamera CaptureFogCamera(float aspect)
    {
        if (_gameDepth.TryViewProjection(out Matrix4x4 vp) && FogCamera.TryFromViewProjection(vp, out FogCamera cam)) return cam;
        return FogCamera.Screen(aspect);
    }

    ID3D11VertexShader? _vsEyeMesh;                                          // real 3D eyes (VSEyeMesh / PSEyeMesh), their instances in _eyeInst (t10)
    ID3D11PixelShader? _psEyeMesh;
    ID3D11Texture2D? _eyeInst;
    ID3D11ShaderResourceView? _eyeInstSrv;
    const uint EyeMeshVerts = 64 * 48 * 6 + 96 * 30 * 6 + 52 * 5 * 6;          // globe, skin, lashes (see Gpu3D.hlsl)
    public string? EyeMeshError { get; private set; }
    /// True if eye meshes can be drawn (else Hysteria packs its impostors).
    public bool EyeMeshReady => _vsEyeMesh != null && _psEyeMesh != null && _eyeInstSrv != null;
    ID3D11Texture2D? _fogData, _fogAtlas;
    ID3D11ShaderResourceView? _fogDataSrv, _fogAtlasSrv;
    ID3D11ShaderResourceView[]? _fogDataSrvArr;
    ID3D11RenderTargetView? _fogAtlasRtv;
    bool _fogFailed;
    readonly ID3D11Texture2D?[] _data = new ID3D11Texture2D?[5];            // rows, tubes, cups, solids, film
    readonly ID3D11ShaderResourceView?[] _dataSrv = new ID3D11ShaderResourceView?[5];
    static readonly uint[] DataHeight = { 16, 1, 6, 28, 16 };   // the solids' 12 rows, then the drops' 16
    ID3D11Texture2D? _strips;                                                // the liquid layer's tables (t6)
    ID3D11ShaderResourceView? _stripsSrv;
    ID3D11Buffer? _frameBody, _frameShadow, _frameOver, _materials, _liquids;  // _frameOver: the liquid layer that lies over the streams
    ID3D11Texture2D? _msaa, _depth, _out, _outUnder;
    ID3D11RenderTargetView? _msaaRtv, _outRtv, _outUnderRtv;
    ID3D11ShaderResourceView? _msaaSrv, _outSrv, _outUnderSrv;
    ID3D11DepthStencilView? _dsv;
    ID3D11BlendState? _alphaBlend, _opaque;
    ID3D11DepthStencilState? _depthOn, _depthOff;
    ID3D11RasterizerState? _raster;
    int _w, _h, _lw, _lh;  // size of the target, and of the screen it is stretched over
    float _scale = 1f;     // the render scale the budget governor has settled on
    RenderScaleGovernor _governor = new(BudgetMs);
    int _sweepStep = -1, _sweepSeen;  // the scale sweep (see Sweep): which scale it is on, and how many timings came since the last change
    readonly List<double> _sweepMs = new();
    readonly double[] _sweepMedians = new double[SweepScales.Length];
    readonly Vector4[] _materialTable = new Vector4[GpuMaterials.Slots * 4];

    // GPU time of the last finished frame, from timestamp queries (3 in flight so the CPU never waits).
    readonly (ID3D11Query disjoint, ID3D11Query start, ID3D11Query end, bool pending)[] _timers = new (ID3D11Query, ID3D11Query, ID3D11Query, bool)[3];
    int _timer;

    /// GPU milliseconds the pass should stay under; above it the render scale falls (down to half), with headroom it climbs back.
    public const double BudgetMs = 2.0;

    public string? Error { get; private set; }
    public double GpuMs { get; private set; }
    public float Scale => _scale;

    static string? _cacheDir;  // compiled shaders live here, named by a hash of their source, so only the first run pays for the compiler

    public GpuRenderer(IDalamudPluginInterface pi)
    {
        _pi = pi; GpuMaterials.Fill(_materialTable);
        try { _cacheDir = Path.Combine(pi.GetPluginConfigDirectory(), "shaders"); } catch { _cacheDir = null; }
    }

    /// What ImGui should draw, once Prepare has succeeded.
    public ImTextureID Texture
    {
        get { nint p = _outSrv?.NativePointer ?? 0; return Unsafe.As<nint, ImTextureID>(ref p); }
    }

    /// The picture of what a region puts below everything else (Dropsy's water), when the batch has one.
    public ImTextureID TextureUnder
    {
        get { nint p = _outUnderSrv?.NativePointer ?? 0; return Unsafe.As<nint, ImTextureID>(ref p); }
    }

    /// The two pictures as native views, so the Fx layer's glass and light can see what already lies beneath it.
    public nint UnderView => _outUnderSrv?.NativePointer ?? 0;
    public nint MainView => _outSrv?.NativePointer ?? 0;

    public bool FogAvailable => !_fogFailed && _vsFog != null && _psFog != null;
    public string? FogError { get; private set; }
    public ImTextureID FogTexture
    {
        get { nint p = _fogAtlasSrv?.NativePointer ?? 0; return Unsafe.As<nint, ImTextureID>(ref p); }
    }

    /// Creates or resizes everything for this screen size. False = GPU effects are not drawn (the reason is in Error).
    public bool Prepare(int w, int h)
    {
        if (Error != null) return false;
        try
        {
            if (_device == null && !CreateDevice()) return false;
            int rw = Math.Max(64, (int)(w * _scale)), rh = Math.Max(64, (int)(h * _scale));
            if (_w != rw || _h != rh) CreateTargets(rw, rh);
            _lw = w; _lh = h;
            FogVolAvailableNow();   // here, not when fog is drawn: nothing asks for fog until this has said it is ready
            return true;
        }
        catch (Exception ex) { Error = ex.GetBaseException().Message; Release(); return false; }
    }

    /// Draws the batch and leaves the picture in Texture; a batch's under picture (a region's water, which lies below everything else) goes in TextureUnder.
    public void Render(GpuBatch b, StudioLightRig rig, float time)
    {
        if (_device == null || _out == null) return;
        _time = time;
        var imm = _immediate!;
        Poll(imm);
        if (b.HasUnder || b.HasMain)
        {
            Frame(imm, _frameBody!, rig, time, 0f, 0f);
            Frame(imm, _frameShadow!, rig, time, 1f, 0f);
            Frame(imm, _frameOver!, rig, time, 0f, 1f);
            fixed (Vector4* m = _materialTable) imm.UpdateSubresource(_materials!, 0u, null, (IntPtr)m, 0u, 0u);
        }

        int? slot = NextTimer();
        if (slot is int s0) { imm.Begin(_timers[s0].disjoint); imm.End(_timers[s0].start); }
        if (b.HasUnder) RenderPicture(b.Under, _outUnderRtv!, true);
        if (b.HasMain) RenderPicture(b, _outRtv!, false);
        if (b.FogCount > 0 && _fogAtlasRtv != null && _fogData != null && _fogDataSrvArr != null && _vsFog != null && _psFog != null)
            RenderFogAtlas(b);
        if (b.FogSlabCount > 0 && FogVolAvailableNow()) RenderFogSlabs(b);
        if (slot is int s1) { imm.End(_timers[s1].end); imm.End(_timers[s1].disjoint); _timers[s1].pending = true; }
    }

    // One picture: its tables up, the pass recorded and executed at once (the next picture reuses the tables). The under picture has no depth: it is painter's order, as the CPU drew it.
    void RenderPicture(GpuBatch b, ID3D11RenderTargetView target, bool under)
    {
        var imm = _immediate!; var ctx = _deferred!;
        UploadRows(imm, _data[0]!, b.Rows, 0, b.RowCount * 4);
        UploadRows(imm, _data[1]!, b.Tubes, 0, b.TubeCount * 8);
        UploadRows(imm, _data[2]!, b.Cups, 0, b.CupCount * 6);
        UploadRows(imm, _data[3]!, b.Solids, 0, b.SolidCount * GpuBatch.SolidFloats);
        UploadRows(imm, _data[3]!, b.Solids, GpuBatch.DropBase, b.DropCount * GpuBatch.DropFloats);
        UploadRows(imm, _data[4]!, b.Film, 0, b.RowCount * 3);
        UploadRows(imm, _data[4]!, b.Film, GpuBatch.MaxRows * 3, b.LinkFilmCount * 16);
        if (!under && b.EyeMeshCount > 0 && EyeMeshReady) UploadRows(imm, _eyeInst!, b.EyeMeshes, 0, b.EyeMeshCount * GpuBatch.EyeMeshFloats);
        UploadStrips(imm, _strips!, b);
        fixed (Vector4* l = b.Liquids) imm.UpdateSubresource(_liquids!, 0u, null, (IntPtr)l, 0u, 0u);

        int tubeVerts = 0;
        for (int t = 0; t < b.TubeCount; t++) tubeVerts = Math.Max(tubeVerts, (int)(b.Tubes[t * 8 + 1].X * b.Tubes[t * 8 + 1].Y) * 6);

        ctx.ClearRenderTargetView(_msaaRtv!, new Color4(0f, 0f, 0f, 0f));
        if (!under) ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
        ctx.OMSetRenderTargets(_msaaRtv!, under ? null : _dsv);
        ctx.RSSetViewport(0f, 0f, _w, _h);
        ctx.RSSetState(_raster);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShaderResources(0, _dataSrv!);                           // t0-t4: rows, tubes, cups, solids, film
        ctx.VSSetShaderResources(6, new[] { _stripsSrv! });               // t6: the liquid layer
        ctx.PSSetShaderResources(1, new[] { _dataSrv[1]!, _dataSrv[2]!, _dataSrv[3]!, _dataSrv[4]! });  // the pixels read the tube and solid tables too (recolour, film, an eye's record)
        ctx.PSSetShaderResources(6, new[] { _stripsSrv! });
        ctx.PSSetShader(_ps);
        ctx.PSSetConstantBuffer(1, _materials);
        ctx.PSSetConstantBuffer(2, _liquids);
        ctx.OMSetBlendState(_alphaBlend);

        if (!under)
        {
            if (b.TubeCount > 0 || b.SolidCount > 0)  // the shadow first, under everything
            {
                SetFrame(ctx, _frameShadow!); ctx.OMSetDepthStencilState(_depthOff);
                if (b.TubeCount > 0) { ctx.VSSetShader(_vsTube); ctx.DrawInstanced((uint)tubeVerts, (uint)b.TubeCount, 0, 0); }
                if (b.SolidCount > 0) { ctx.VSSetShader(_vsSolid); ctx.DrawInstanced(SolidVerts, (uint)b.SolidCount, 0, 0); }
            }
            SetFrame(ctx, _frameBody!); ctx.OMSetDepthStencilState(_depthOn);
            if (b.TubeCount > 0) { ctx.VSSetShader(_vsTube); ctx.DrawInstanced((uint)tubeVerts, (uint)b.TubeCount, 0, 0); }
            if (b.CupCount > 0) { ctx.VSSetShader(_vsCup); ctx.DrawInstanced(CupVerts, (uint)b.CupCount, 0, 0); }
            if (b.SolidCount > 0) { ctx.VSSetShader(_vsSolid); ctx.DrawInstanced(SolidVerts, (uint)b.SolidCount, 0, 0); }
            if (b.DropCount > 0) { ctx.VSSetShader(_vsDrop); ctx.DrawInstanced(GpuBatch.DropVerts, (uint)b.DropCount, 0, 0); }   // drops have a small grid of their own, and no shadow
            if (b.EyeMeshCount > 0 && EyeMeshReady)   // 3D eyes: their own pixel shader and instance table, depth-tested with everything else
            {
                ctx.VSSetShaderResources(10, new[] { _eyeInstSrv! }); ctx.PSSetShaderResources(10, new[] { _eyeInstSrv! });
                ctx.VSSetShader(_vsEyeMesh); ctx.PSSetShader(_psEyeMesh);
                ctx.DrawInstanced(EyeMeshVerts, (uint)b.EyeMeshCount, 0, 0);
                ctx.PSSetShader(_ps);
            }
            if (b.RibbonRowCount > 0) { ctx.PSSetShader(_psLiquid); ctx.VSSetShader(_vsRibbon); ctx.Draw((uint)b.RibbonRowCount * GpuBatch.RibbonVertsPerRow, 0); }   // a coat's bands, sharing the depth
        }
        else
        {
            ctx.OMSetDepthStencilState(_depthOff); ctx.PSSetShader(_psLiquid);
            for (int layer = 0; layer < 2; layer++)   // layer 0 lies under the streams (the pool, the air, bubbles, trails, the streams), layer 1 over them (the waterline, foam, splashes)
            {
                SetFrame(ctx, layer == 0 ? _frameBody! : _frameOver!);
                if (b.PoolCols > 1) { ctx.VSSetShader(_vsStrip); ctx.Draw((uint)(b.PoolCols - 1) * 6, 0); }
                if (b.QuadCount > 0) { ctx.VSSetShader(_vsQuad); ctx.Draw((uint)b.QuadCount * GpuBatch.QuadVerts, 0); }
                if (layer == 0 && b.RibbonRowCount > 0) { ctx.VSSetShader(_vsRibbon); ctx.Draw((uint)b.RibbonRowCount * GpuBatch.RibbonVertsPerRow, 0); }
            }
        }

        ctx.OMSetRenderTargets(target, null);  // resolve: average the samples, hand ImGui straight alpha
        ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_depthOff);
        ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psResolve);
        ctx.PSUnsetShaderResources(1, 4);
        ctx.PSSetShaderResources(5, new[] { _msaaSrv! });
        ctx.Draw(3, 0);

        ctx.PSUnsetShaderResources(5, 2); ctx.VSUnsetShaderResources(0, 7); ctx.UnsetRenderTargets();
        using ID3D11CommandList list = ctx.FinishCommandList(false);
        imm.ExecuteCommandList(list, true);
    }

    static void SetFrame(ID3D11DeviceContext ctx, ID3D11Buffer frame) { ctx.VSSetConstantBuffer(0, frame); ctx.PSSetConstantBuffer(0, frame); }

    void Frame(ID3D11DeviceContext imm, ID3D11Buffer buffer, StudioLightRig r, float time, float shadowPass, float layer)
    {
        Span<Vector4> f = stackalloc Vector4[11];
        f[0] = new(_lw, _lh, 1f / _lw, 1f / _lh); f[1] = new(time, GpuBatch.DepthRange, layer, r.ShadowStrength);   // z: the liquid layer (0 under the streams, 1 over)
        f[2] = new(r.Key, 0); f[3] = new(r.Fill, 0); f[4] = new(r.Rim, 0);
        f[5] = new(r.KeyColor, 0); f[6] = new(r.FillColor, 0); f[7] = new(r.RimColor, 0);
        f[8] = new(r.ShadowDirection, 0.6f, shadowPass);
        fixed (Vector4* p = f) imm.UpdateSubresource(buffer, 0u, null, (IntPtr)p, 0u, 0u);
    }

    // texelOffset is aligned to a 1024-texel row boundary (all GpuBatch sub-tables are).
    static void UploadRows(ID3D11DeviceContext imm, ID3D11Texture2D tex, Vector4[] src, int texelOffset, int texelCount)
    {
        if (texelCount <= 0) return;
        int startRow = texelOffset / Wide;
        int rows = (texelCount + Wide - 1) / Wide;
        fixed (Vector4* p = src)
            imm.UpdateSubresource(tex, 0u, new Box(0, startRow, 0, Wide, startRow + rows, 1), (IntPtr)(p + startRow * Wide), Wide * 16u, 0u);
    }

    // Upload only table regions referenced by this picture; inactive rows may retain old data but are never indexed.
    static void UploadStrips(ID3D11DeviceContext imm, ID3D11Texture2D tex, GpuBatch b)
    {
        if (b.PoolCols > 0) UploadRows(imm, tex, b.Strips, 0, 4 * Wide);  // field, surface and traced-light tables
        if (b.QuadCount > 0) UploadRows(imm, tex, b.Strips, GpuBatch.StripQuads, b.QuadCount * GpuBatch.QuadFloats);
        if (b.RibbonCount > 0)
        {
            UploadRows(imm, tex, b.Strips, GpuBatch.StripHeads, b.RibbonCount * GpuBatch.HeadFloats);
            UploadRows(imm, tex, b.Strips, GpuBatch.StripRows, b.RibbonRowCount * GpuBatch.RibbonRowFloats);
        }
    }

    // ---- setup ----

    /// Lazily allocates the non-MSAA atlas and float metadata texture; failure disables the atlas path; affected GPU billows are skipped.
    public bool EnsureFogAtlas()
    {
        if (_fogFailed || _device == null || _vsFog == null || _psFog == null) return false;
        if (_fogAtlas != null && _fogAtlasRtv != null && _fogAtlasSrv != null && _fogData != null && _fogDataSrv != null) return true;
        try
        {
            _fogData = _device.CreateTexture2D(Format.R32G32B32A32_Float, (uint)Wide, 1u, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _fogDataSrv = _device.CreateShaderResourceView(_fogData, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
            _fogDataSrvArr = new[] { _fogDataSrv! };
            _fogAtlas = _device.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)GpuBatch.FogAtlasPx, (uint)GpuBatch.FogAtlasPx, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _fogAtlasSrv = _device.CreateShaderResourceView(_fogAtlas, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
            _fogAtlasRtv = _device.CreateRenderTargetView(_fogAtlas, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
            return true;
        }
        catch (Exception ex)
        {
            FogError = ex.GetBaseException().Message;
            Drop(ref _fogAtlasRtv); Drop(ref _fogAtlasSrv); Drop(ref _fogAtlas);
            Drop(ref _fogDataSrv); Drop(ref _fogData); _fogDataSrvArr = null;
            _fogFailed = true;
            return false;
        }
    }

    void RenderFogAtlas(GpuBatch b)
    {
        var imm = _immediate!; var ctx = _deferred!;
        UploadRows(imm, _fogData!, b.FogTiles, 0, Wide);
        ctx.ClearRenderTargetView(_fogAtlasRtv!, new Color4(0f, 0f, 0f, 0f));
        ctx.OMSetRenderTargets(_fogAtlasRtv!, null);
        ctx.RSSetViewport(0f, 0f, GpuBatch.FogAtlasPx, GpuBatch.FogAtlasPx);
        ctx.RSSetState(_raster);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.OMSetBlendState(_opaque);
        ctx.OMSetDepthStencilState(_depthOff);
        ctx.VSSetShader(_vsFog); ctx.PSSetShader(_psFog);
        ctx.VSSetShaderResources(7, _fogDataSrvArr!);
        ctx.PSSetShaderResources(7, _fogDataSrvArr!);
        ctx.Draw((uint)b.FogCount * 6, 0);
        ctx.VSUnsetShaderResources(7, 1); ctx.PSUnsetShaderResources(7, 1); ctx.UnsetRenderTargets();
        using ID3D11CommandList list = ctx.FinishCommandList(false);
        imm.ExecuteCommandList(list, true);
    }

    /// Uploads the noise once its bake has finished; true when slabs can be marched.
    bool FogVolAvailableNow()
    {
        if (_fogVolFailed || _psFogVol == null) return false;
        if (_fogNoiseSrv == null)
        {
            if (_noiseBake is not { IsCompletedSuccessfully: true }) return false;
            try
            {
                byte[] noise = _noiseBake.Result; int n = FogNoise.Size;
                _fogNoise = _device!.CreateTexture3D(new Texture3DDescription(Format.R8G8B8A8_UNorm, (uint)n, (uint)n, (uint)n, 1, BindFlags.ShaderResource, ResourceUsage.Default));
                fixed (byte* p = noise) _immediate!.UpdateSubresource(_fogNoise, 0u, null, (IntPtr)p, (uint)(n * 4), (uint)(n * n * 4));
                _fogNoiseSrv = _device.CreateShaderResourceView(_fogNoise, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture3D, Format.R8G8B8A8_UNorm, 0, 1));
            }
            catch (Exception ex) { FogVolError = ex.GetBaseException().Message; _fogVolFailed = true; Drop(ref _fogNoiseSrv); Drop(ref _fogNoise); return false; }
        }
        return true;
    }

    void EnsureFogSlabTargets()
    {
        int w = Math.Max(64, (int)(_lw * FogVolScale)), h = Math.Max(64, (int)(_lh * FogVolScale));
        if (w == _fogSlabW && h == _fogSlabH && _fogSlabRtv[0] != null) return;
        for (int i = 0; i < _fogSlabTex.Length; i++)
        {
            Drop(ref _fogSlabRtv[i]); Drop(ref _fogSlabSrv[i]); Drop(ref _fogSlabTex[i]);
            _fogSlabTex[i] = _device!.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _fogSlabSrv[i] = _device.CreateShaderResourceView(_fogSlabTex[i]!, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
            _fogSlabRtv[i] = _device.CreateRenderTargetView(_fogSlabTex[i]!, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
        }
        _fogSlabW = w; _fogSlabH = h;
    }

    /// One pass per slab: marches the volume against the game's depth into the slab's own target; each pass is executed before the next slab's constants are written.
    void RenderFogSlabs(GpuBatch b)
    {
        try
        {
            EnsureFogSlabTargets();
            var imm = _immediate!; var ctx = _deferred!;
            ID3D11ShaderResourceView? depth = null; uint dw = 0, dh = 0;
            bool hasDepth = b.FogCam.HasDepth && _gameDepth.TryDepth(_device!, out depth, out dw, out dh);
            FogCamera cam = b.FogCam;
            for (int i = 0; i < b.FogSlabCount; i++)
            {
                FogVolumeParams p = b.FogSlabs[i]!;
                var v = _fogVolBlock;
                v[0] = new(_fogSlabW, _fogSlabH, 1f / _fogSlabW, 1f / _fogSlabH);
                v[1] = new(cam.Eye, _time);
                v[2] = new(cam.Right, hasDepth ? 1f : 0f); v[3] = new(cam.Up, dw); v[4] = new(cam.Forward, dh);
                Matrix4x4 m = cam.InverseViewProjection;
                v[5] = new(m.M11, m.M12, m.M13, m.M14); v[6] = new(m.M21, m.M22, m.M23, m.M24); v[7] = new(m.M31, m.M32, m.M33, m.M34); v[8] = new(m.M41, m.M42, m.M43, m.M44);
                v[9] = new(p.Near, p.Far, p.Steps, p.Style);
                v[10] = new(p.Intensity, p.Sigma, p.Cover, p.Depth);
                v[11] = new(p.Wind, p.Seed);
                v[12] = new(p.EnvIn, p.EnvOut, p.Beat, p.Rise);
                v[13] = new(p.Shadow, p.Spiral); v[14] = new(p.Mid, p.SpiralArms); v[15] = new(p.Lit, p.SpiralWind); v[16] = new(p.Peak, p.SpiralTurn);
                v[17] = p.Recolour;
                v[18] = new(KeyWorld(cam), 0f);
                v[19] = new(_lw, _lh, 1f / _lw, 1f / _lh);
                v[20] = new(p.Travel, 0f);
                fixed (Vector4* f = v) imm.UpdateSubresource(_fogVolCb!, 0u, null, (IntPtr)f, 0u, 0u);

                ctx.ClearRenderTargetView(_fogSlabRtv[i]!, new Color4(0f, 0f, 0f, 0f));
                ctx.OMSetRenderTargets(_fogSlabRtv[i]!, null);
                ctx.RSSetViewport(0f, 0f, _fogSlabW, _fogSlabH);
                ctx.RSSetState(_raster);
                ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_depthOff);
                ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psFogVol);
                ctx.PSSetConstantBuffer(3, _fogVolCb);
                ctx.PSSetShaderResources(8, new[] { _fogNoiseSrv! });
                if (hasDepth) ctx.PSSetShaderResources(9, new[] { depth! });   // left unbound (and unread) when there is no depth
                ctx.PSSetSamplers(0, new[] { _fogSamp! });
                ctx.Draw(3, 0);
                ctx.PSUnsetShaderResources(8, 2); ctx.UnsetRenderTargets();
                using ID3D11CommandList list = ctx.FinishCommandList(false);
                imm.ExecuteCommandList(list, true);
            }
        }
        catch (Exception ex) { FogVolError = ex.GetBaseException().Message; _fogVolFailed = true; }
    }

    /// The key light in the world: the studio key is a view-space direction, the fog's lighting needs it along the camera's axes.
    static Vector3 KeyWorld(in FogCamera c)
    {
        Vector3 k = Vector3.Normalize(new(-0.30f, -0.55f, -0.78f));   // toward the light, view space (x right, y down, z toward the viewer): up and left, at the tunnel's far end
        return Vector3.Normalize(c.Right * k.X - c.Up * k.Y - c.Forward * k.Z);
    }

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
        _vsDrop = _device.CreateVertexShader(Compile(source, "VSDrop", "vs_5_0"));
        _vsFull = _device.CreateVertexShader(Compile(source, "VSFull", "vs_5_0"));
        _vsRibbon = _device.CreateVertexShader(Compile(source, "VSRibbon", "vs_5_0"));
        _vsQuad = _device.CreateVertexShader(Compile(source, "VSQuad", "vs_5_0"));
        _vsStrip = _device.CreateVertexShader(Compile(source, "VSStrip", "vs_5_0"));
        _ps = _device.CreatePixelShader(Compile(source, "PSMain", "ps_5_0"));
        _psResolve = _device.CreatePixelShader(Compile(source, "PSResolve", "ps_5_0"));
        _psLiquid = _device.CreatePixelShader(Compile(source, "PSLiquid", "ps_5_0"));

        try
        {
            _vsFog = _device.CreateVertexShader(Compile(source, "VSFog", "vs_5_0"));
            _psFog = _device.CreatePixelShader(Compile(source, "PSFog", "ps_5_0"));
        }
        catch (Exception ex)
        {
            FogError = ex.GetBaseException().Message;
            Drop(ref _vsFog); Drop(ref _psFog); _fogFailed = true;
        }

        try
        {
            _vsEyeMesh = _device.CreateVertexShader(Compile(source, "VSEyeMesh", "vs_5_0"));
            _psEyeMesh = _device.CreatePixelShader(Compile(source, "PSEyeMesh", "ps_5_0"));
            _eyeInst = _device.CreateTexture2D(Format.R32G32B32A32_Float, (uint)Wide, (uint)((GpuBatch.MaxEyeMeshes * GpuBatch.EyeMeshFloats + Wide - 1) / Wide), arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _eyeInstSrv = _device.CreateShaderResourceView(_eyeInst, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
        catch (Exception ex)
        {
            EyeMeshError = ex.GetBaseException().Message;
            Drop(ref _vsEyeMesh); Drop(ref _psEyeMesh); Drop(ref _eyeInstSrv); Drop(ref _eyeInst);
        }

        try
        {
            _psFogVol = _device.CreatePixelShader(Compile(source, "PSFogVol", "ps_5_0"));
            _fogSamp = _device.CreateSamplerState(SamplerDescription.LinearWrap);
            _fogVolCb = _device.CreateBuffer(new BufferDescription(FogVolBytes, BindFlags.ConstantBuffer));
            _noiseBake = Task.Run(FogNoise.Bake);   // 0.2 s on a worker; the volume switches on when it is done
        }
        catch (Exception ex)
        {
            FogVolError = ex.GetBaseException().Message; _fogVolFailed = true;
            Drop(ref _psFogVol); Drop(ref _fogSamp); Drop(ref _fogVolCb);
        }

        for (int i = 0; i < 5; i++)
        {
            _data[i] = _device.CreateTexture2D(Format.R32G32B32A32_Float, (uint)Wide, DataHeight[i], arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _dataSrv[i] = _device.CreateShaderResourceView(_data[i]!, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
        _strips = _device.CreateTexture2D(Format.R32G32B32A32_Float, (uint)Wide, StripHeight, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _stripsSrv = _device.CreateShaderResourceView(_strips, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        _frameBody = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _frameOver = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _frameShadow = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _materials = _device.CreateBuffer(new BufferDescription(MaterialBytes, BindFlags.ConstantBuffer));
        _liquids = _device.CreateBuffer(new BufferDescription(LiquidBytes, BindFlags.ConstantBuffer));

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
        Drop(ref _msaaRtv); Drop(ref _msaaSrv); Drop(ref _msaa); Drop(ref _dsv); Drop(ref _depth); Drop(ref _outRtv); Drop(ref _outSrv); Drop(ref _out); Drop(ref _outUnderRtv); Drop(ref _outUnderSrv); Drop(ref _outUnder);
        _w = w; _h = h;
        _msaa = _device!.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, Samples, 0));
        _msaaRtv = _device.CreateRenderTargetView(_msaa, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2DMultisampled, Format.R8G8B8A8_UNorm));
        _msaaSrv = _device.CreateShaderResourceView(_msaa, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2DMultisampled, Format.R8G8B8A8_UNorm));
        _depth = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, (uint)w, (uint)h, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, Samples, 0));
        _dsv = _device.CreateDepthStencilView(_depth, new DepthStencilViewDescription(_depth, DepthStencilViewDimension.Texture2DMultisampled));
        _out = _device.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
        _outSrv = _device.CreateShaderResourceView(_out, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        _outRtv = _device.CreateRenderTargetView(_out, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
        _outUnder = _device.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
        _outUnderSrv = _device.CreateShaderResourceView(_outUnder, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
        _outUnderRtv = _device.CreateRenderTargetView(_outUnder, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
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
            if (dj.Disjoint == 0 && dj.Frequency > 0 && e >= s) { GpuMs = (e - s) * 1000d / dj.Frequency; if (_sweepStep >= 0) Sweep(); else Govern(); }
        }
    }

    void Govern() { if (_governor.Update(GpuMs)) _scale = _governor.Scale; }

    // ---- scale sweep: GPU time against render scale tells fixed cost (uploads, vertices, clears) from fill (pixels, which go as scale squared) ----

    static readonly float[] SweepScales = { 1f, 0.85f, 0.72f, 0.61f, 0.5f };
    const int SweepSettle = 20, SweepKeep = 60;  // timings dropped after a change (the target is rebuilt and three are in flight), then timings whose median is kept

    /// Where a running sweep is, or null.
    public string? SweepProgress => _sweepStep >= 0 ? $"sweeping {_sweepStep + 1}/{SweepScales.Length} (scale {_scale:0.00}, keep the effects on screen)" : null;

    /// The last finished sweep, as text, or null.
    public string? SweepReport { get; private set; }

    /// Holds the render scale at each of SweepScales in turn, off the governor, until a median GPU time is read at each. Needs the batch to have content on screen, or no timings arrive.
    public void StartSweep() { _sweepStep = 0; _sweepSeen = 0; _sweepMs.Clear(); SweepReport = null; _scale = SweepScales[0]; _governor.Reset(SweepScales[0], settle: false); }

    void Sweep()
    {
        if (++_sweepSeen <= SweepSettle) return;
        _sweepMs.Add(GpuMs);
        if (_sweepMs.Count < SweepKeep) return;
        _sweepMs.Sort(); _sweepMedians[_sweepStep] = _sweepMs[_sweepMs.Count / 2];
        _sweepMs.Clear(); _sweepSeen = 0;
        if (++_sweepStep < SweepScales.Length) { _scale = SweepScales[_sweepStep]; return; }
        _sweepStep = -1; _scale = 1f; _governor.Reset(1f, settle: true);  // resume after in-flight timestamps and resized targets settle
        SweepReport = Fit();
    }

    string Fit()  // ms = fixed + fill * scale^2, least squares over the medians
    {
        int n = SweepScales.Length; double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (int i = 0; i < n; i++) { double x = SweepScales[i] * SweepScales[i], y = _sweepMedians[i]; sx += x; sy += y; sxx += x * x; sxy += x * y; }
        double fill = (n * sxy - sx * sy) / (n * sxx - sx * sx), fixedMs = (sy - fill * sx) / n, miss = 0;
        for (int i = 0; i < n; i++) miss = Math.Max(miss, Math.Abs(_sweepMedians[i] - (fixedMs + fill * SweepScales[i] * SweepScales[i])));
        string pts = string.Join(", ", SweepScales.Select((sc, i) => $"{sc:0.00}: {_sweepMedians[i]:0.00}"));
        string holds = fixedMs >= BudgetMs ? "; the fixed cost alone is over the budget, so no scale meets it"
            : fill <= 1e-6 || Math.Sqrt((BudgetMs - fixedMs) / fill) >= 1.0 ? "; the budget is met at scale 1.0"
            : $"; the budget is met at scale {Math.Sqrt((BudgetMs - fixedMs) / fill):0.00} and below";
        return $"sweep, median GPU ms at render scale {pts}; fit {fixedMs:0.00} ms fixed + {fill:0.00} ms fill at scale 1.0 (worst miss {miss:0.00}){holds}";
    }

    // ---- shader source ----

    static string ReadShader()
    {
        using var s = typeof(GpuRenderer).Assembly.GetManifestResourceStream("Gpu3D.hlsl") ?? throw new InvalidOperationException("Gpu3D.hlsl is not embedded.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    internal static byte[] Compile(string source, string entry, string target)
    {
        string? cached = null;
        if (_cacheDir != null)
        {
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(entry + target + source)))[..24];
            cached = Path.Combine(_cacheDir, $"{entry}-{key}.cso");
            try { if (File.Exists(cached)) return File.ReadAllBytes(cached); } catch { }
        }
        byte[] bytecode = CompileUncached(source, entry, target);
        if (cached != null) try { Directory.CreateDirectory(_cacheDir!); File.WriteAllBytes(cached, bytecode); } catch { }
        return bytecode;
    }

    static byte[] CompileUncached(string source, string entry, string target)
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
        _sweepStep = -1; _scale = 1f; _governor.Reset(1f, settle: false);
        foreach (var t in _timers) { t.end?.Dispose(); t.start?.Dispose(); t.disjoint?.Dispose(); }
        Array.Clear(_timers);
        Drop(ref _msaaRtv); Drop(ref _msaaSrv); Drop(ref _msaa); Drop(ref _dsv); Drop(ref _depth); Drop(ref _outRtv); Drop(ref _outSrv); Drop(ref _out); Drop(ref _outUnderRtv); Drop(ref _outUnderSrv); Drop(ref _outUnder);
        Drop(ref _alphaBlend); Drop(ref _opaque); Drop(ref _depthOn); Drop(ref _depthOff); Drop(ref _raster);
        Drop(ref _frameBody); Drop(ref _frameShadow); Drop(ref _frameOver); Drop(ref _materials); Drop(ref _liquids);
        Drop(ref _fogAtlasRtv); Drop(ref _fogAtlasSrv); Drop(ref _fogAtlas);
        Drop(ref _fogDataSrv); Drop(ref _fogData); _fogDataSrvArr = null;
        Drop(ref _vsFog); Drop(ref _psFog); _fogFailed = false; FogError = null;
        Drop(ref _vsTube); Drop(ref _vsCup); Drop(ref _vsSolid); Drop(ref _vsDrop); Drop(ref _vsFull); Drop(ref _ps); Drop(ref _psResolve); Drop(ref _vsRibbon); Drop(ref _vsQuad); Drop(ref _vsStrip); Drop(ref _psLiquid); Drop(ref _stripsSrv); Drop(ref _strips); Drop(ref _vsEyeMesh); Drop(ref _psEyeMesh); Drop(ref _eyeInstSrv); Drop(ref _eyeInst); Drop(ref _psFogVol); Drop(ref _fogSamp); Drop(ref _fogVolCb); Drop(ref _fogNoiseSrv); Drop(ref _fogNoise); for (int i = 0; i < _fogSlabTex.Length; i++) { Drop(ref _fogSlabRtv[i]); Drop(ref _fogSlabSrv[i]); Drop(ref _fogSlabTex[i]); } _gameDepth.Dispose();
        for (int i = 0; i < 5; i++) { Drop(ref _dataSrv[i]); Drop(ref _data[i]); }
        Drop(ref _deferred); Drop(ref _device); _immediate = null; _w = _h = 0;
    }

    static void Drop<T>(ref T? x) where T : class, IDisposable { x?.Dispose(); x = null; }

    public void Dispose() => Release();
}
