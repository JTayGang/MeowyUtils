using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Plugin;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RealDebuffs.Gpu;

/// Draws the Fx layer (Fx.hlsl, with Afflict.hlsl appended): the frame's instances into linear HDR targets, then composed against a copy of the game's picture so glass and
/// ice can refract it and fire can add light to it. Two pictures (under the CPU strokes, over everything) that ImGui places with AddImage.
/// Fails soft: any error turns the layer off for the session; GPU-only materials are skipped and the manager reports the fault.
public sealed unsafe class FxRenderer : IDisposable
{
    const int Wide = 1024, FrameBytes = 64;
    const int FireRow = (FxBatch.Buckets * FxBatch.MaxPerBucket * FxBatch.Floats + Wide - 1) / Wide, InstRows = FireRow + 1;

    public readonly FxBatch Batch = new();

    readonly IDalamudPluginInterface _pi;
    ID3D11Device? _device;
    ID3D11DeviceContext? _immediate, _deferred;
    readonly ID3D11VertexShader?[] _vs = new ID3D11VertexShader?[(int)FxPipe.Count];
    readonly ID3D11PixelShader?[] _ps = new ID3D11PixelShader?[(int)FxPipe.Count];
    static readonly int[] Verts = { 6, 6, 6, 24, 36, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6 * 3 * 2200 /* FlurryEach, Afflict.hlsl */, 6, 6 * 3 * 9000 /* DownpourEach */, 6, 6 };
    ID3D11VertexShader? _vsFull;
    ID3D11PixelShader? _psSoftUp, _psBlit, _psCompose, _psSnapshot;
    ID3D11Buffer? _cb, _worldCb;

    // for the passes that need the world: the game's depth, and a few earlier game pictures (half size) with the character marked
    GameDepth? _depth;
    ID3D11ShaderResourceView? _depthSrv;   // owned by _depth
    readonly ID3D11Texture2D?[] _hist = new ID3D11Texture2D?[FxBatch.PastSlots];
    readonly ID3D11RenderTargetView?[] _histRtv = new ID3D11RenderTargetView?[FxBatch.PastSlots];
    readonly ID3D11ShaderResourceView?[] _histSrv = new ID3D11ShaderResourceView?[FxBatch.PastSlots];
    ID3D11SamplerState? _wrap, _clamp;
    ID3D11BlendState? _over, _straight, _opaque;
    ID3D11RasterizerState? _raster;
    ID3D11Texture2D? _inst, _noise, _frostTex, _script;
    ID3D11ShaderResourceView? _instSrv, _noiseSrv, _frostSrv, _scriptSrv;
    FrostBake? _frostBaked;
    readonly int[] _baseOf = new int[FxBatch.Buckets];

    int _w, _h;
    ID3D11Texture2D? _soft, _sharp, _outUnder, _outOver;
    ID3D11RenderTargetView? _softRtv, _sharpRtv, _outUnderRtv, _outOverRtv;
    ID3D11ShaderResourceView? _softSrv, _sharpSrv, _outUnderSrv, _outOverSrv;

    // the captured game picture (with mips), and a second copy with the creature/prop pictures laid into it for the over layer
    ID3D11Texture2D? _scene, _sceneOver;
    ID3D11ShaderResourceView? _sceneSrv, _sceneOverSrv;
    ID3D11RenderTargetView? _sceneOverRtv;
    Format _sceneFormat;
    int _sceneW, _sceneH;

    public string? Error { get; private set; }
    public double GpuMs { get; private set; }
    readonly (ID3D11Query disjoint, ID3D11Query start, ID3D11Query end, bool pending)[] _timers = new (ID3D11Query, ID3D11Query, ID3D11Query, bool)[3];
    int _timer;
    public string CaptureStatus { get; private set; } = "not yet captured";
    /// What the last frame that needed depth found.
    public string DepthStatus => _depth?.Status ?? "Not used yet.";

    public FxRenderer(IDalamudPluginInterface pi) => _pi = pi;

    public ImTextureID Texture(bool over)
    {
        nint p = (over ? _outOverSrv : _outUnderSrv)?.NativePointer ?? 0;
        return Unsafe.As<nint, ImTextureID>(ref p);
    }

    /// Creates or resizes everything for this screen size. False = GPU drawing is unavailable (reason in Error).
    public bool Prepare(int w, int h)
    {
        if (Error != null || w < 64 || h < 64) return false;
        try
        {
            if (_device == null && !CreateDevice()) return false;
            if (_w != w || _h != h) CreateTargets(w, h);
            return true;
        }
        catch (Exception ex) { Fail(ex); return false; }
    }

    void Fail(Exception ex) { Error = ex.GetBaseException().Message; Release(); }

    bool CreateDevice()
    {
        nint borrowed = _pi.UiBuilder.DeviceHandle;
        if (borrowed == 0) return false;
        Guid iid = typeof(ID3D11Device).GUID;
        int hr = Marshal.QueryInterface(borrowed, in iid, out nint owned);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        _device = new ID3D11Device(owned);
        _immediate = _device.ImmediateContext;
        _deferred = _device.CreateDeferredContext();

        static string Embedded(string name)
        {
            using var stream = typeof(FxRenderer).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name + " is not embedded.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        string source = Embedded("Fx.hlsl") + "\n" + Embedded("Afflict.hlsl") + "\n" + Embedded("Tentacle.hlsl") + "\n" + Embedded("Flood.hlsl") + "\n" + Embedded("Chain.hlsl") + "\n" + Embedded("Rope.hlsl") + "\n" + Embedded("Shade.hlsl");

        ID3D11VertexShader Vs(string e) => _device.CreateVertexShader(GpuRenderer.Compile(source, e, "vs_5_0"));
        ID3D11PixelShader Ps(string e) => _device.CreatePixelShader(GpuRenderer.Compile(source, e, "ps_5_0"));
        var pipes = new (FxPipe pipe, string vs, string ps)[]
        {
            (FxPipe.Strip, "VSStripFx", "PSStripFx"), (FxPipe.Sprite, "VSSpriteFx", "PSSpriteFx"), (FxPipe.Soft, "VSSpriteFx", "PSSoftFx"),
            (FxPipe.Facet, "VSFacet", "PSFacet"), (FxPipe.Shard, "VSShard", "PSShard"), (FxPipe.Screen, "VSFxScreen", "PSScreenFx"),
            (FxPipe.Fire, "VSFxScreen", "PSFire"), (FxPipe.Frost, "VSFxScreen", "PSFrost"),
            (FxPipe.Lens, "VSAfflict", "PSLens"), (FxPipe.World, "VSAfflict", "PSWorld"), (FxPipe.Spark, "VSSpark", "PSSpark"),
            (FxPipe.Liquid, "VSAfflict", "PSLiquid"), (FxPipe.Stone, "VSAfflict", "PSStone"), (FxPipe.Tar, "VSAfflict", "PSTar"),
            (FxPipe.Rain, "VSAfflict", "PSRain"), (FxPipe.Dust, "VSAfflict", "PSDust"), (FxPipe.Script, "VSScript", "PSScript"),
            (FxPipe.Hex, "VSAfflict", "PSHex"), (FxPipe.Pyre, "VSAfflict", "PSPyre"), (FxPipe.Relic, "VSAfflict", "PSRelic"), (FxPipe.Candle, "VSAfflict", "PSCandle"),
            (FxPipe.Snow, "VSAfflict", "PSSnow"), (FxPipe.Ice, "VSAfflict", "PSIce"), (FxPipe.Flesh, "VSAfflict", "PSFlesh"), (FxPipe.Burrow, "VSAfflict", "PSBurrow"),
            (FxPipe.Flurry, "VSFlurry", "PSFlurry"), (FxPipe.Drench, "VSAfflict", "PSDrench"), (FxPipe.Downpour, "VSDownpour", "PSDownpour"),
            (FxPipe.Shackle, "VSAfflict", "PSShackle"), (FxPipe.Shade, "VSAfflict", "PSShade"),
        };
        foreach (var (pipe, vs, ps) in pipes) { _vs[(int)pipe] = Vs(vs); _ps[(int)pipe] = Ps(ps); }
        _vsFull = Vs("VSFxFull");
        _vsArm = Vs("VSTentacle"); _vsCup = Vs("VSCup"); _psArm = Ps("PSTentacle");
        _vsFlood = Vs("VSFlood"); _psFlood = Ps("PSFloodMesh"); _vsStream = Vs("VSStream"); _psStream = Ps("PSStream");
        _vsCrown = Vs("VSCrown"); _psCrown = Ps("PSCrown"); _vsDroplet = Vs("VSDroplet"); _psDroplet = Ps("PSDroplet");
        _vsIron[0] = Vs("VSLink"); _vsIron[1] = Vs("VSCuff"); _vsIron[2] = Vs("VSStake"); _psIron = Ps("PSIron");
        _vsCord = Vs("VSCord"); _vsFuzz = Vs("VSFuzz"); _psCord = Ps("PSCord");
        _psSoftUp = Ps("PSSoftUp"); _psBlit = Ps("PSBlit"); _psCompose = Ps("PSCompose"); _psSnapshot = Ps("PSSnapshot");

        _cb = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _worldCb = _device.CreateBuffer(new BufferDescription(FxBatch.WorldVectors * 16, BindFlags.ConstantBuffer));
        _depth = new GameDepth();
        _wrap = _device.CreateSamplerState(SamplerDescription.LinearWrap);
        _clamp = _device.CreateSamplerState(SamplerDescription.LinearClamp);
        _over = _device.CreateBlendState(BlendDescription.AlphaBlend);            // premultiplied over
        _straight = _device.CreateBlendState(BlendDescription.NonPremultiplied);
        _opaque = _device.CreateBlendState(BlendDescription.Opaque);
        _raster = _device.CreateRasterizerState(RasterizerDescription.CullNone);

        _inst = _device.CreateTexture2D(Format.R32G32B32A32_Float, Wide, InstRows, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        _instSrv = _device.CreateShaderResourceView(_inst);
        (_noise, _noiseSrv) = Upload(FxNoise.Bake(), FxNoise.Size, FxNoise.Size);
        (_script, _scriptSrv) = Upload(ScriptFont.BakeField(), ScriptFont.FieldW, ScriptFont.FieldH);
        for (int i = 0; i < _timers.Length; i++)
            _timers[i] = (_device.CreateQuery(QueryType.TimestampDisjoint), _device.CreateQuery(QueryType.Timestamp), _device.CreateQuery(QueryType.Timestamp), false);
        return true;
    }

    (ID3D11Texture2D, ID3D11ShaderResourceView) Upload(byte[] pixels, int w, int h)
    {
        var tex = _device!.CreateTexture2D(Format.R8G8B8A8_UNorm, (uint)w, (uint)h, arraySize: 1, mipLevels: 1,
            initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
        fixed (byte* p = pixels) _immediate!.UpdateSubresource(tex, 0u, null, (IntPtr)p, (uint)(w * 4), 0u);
        return (tex, _device.CreateShaderResourceView(tex));
    }

    void CreateTargets(int w, int h)
    {
        ReleaseTargets();
        (ID3D11Texture2D, ID3D11RenderTargetView, ID3D11ShaderResourceView) Target(int tw, int th, Format f)
        {
            var t = _device!.CreateTexture2D(f, (uint)tw, (uint)th, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, usage: ResourceUsage.Default);
            return (t, _device.CreateRenderTargetView(t), _device.CreateShaderResourceView(t));
        }
        (_soft, _softRtv, _softSrv) = Target(w / 2, h / 2, Format.R16G16B16A16_Float);
        (_sharp, _sharpRtv, _sharpSrv) = Target(w, h, Format.R16G16B16A16_Float);
        (_outUnder, _outUnderRtv, _outUnderSrv) = Target(w, h, Format.R8G8B8A8_UNorm);
        (_outOver, _outOverRtv, _outOverSrv) = Target(w, h, Format.R8G8B8A8_UNorm);
        for (int i = 0; i < FxBatch.PastSlots; i++)
        {
            (_hist[i], _histRtv[i], _histSrv[i]) = Target(w / 2, h / 2, Format.R8G8B8A8_UNorm);
            _immediate!.ClearRenderTargetView(_histRtv[i]!, new Color4(0f, 0f, 0f, 0f));
        }
        _w = w; _h = h;
    }

    // ---- tentacles and water: meshes with a depth buffer, drawn four samples to the pixel and laid into their layer as one picture ----

    const int ArmRings = 200, ArmSectors = 32, CupRings = 10, CupSectors = 22;   // Tentacle.hlsl's
    const int FleshIdle = 240;   // frames without any before the targets are given back
    ID3D11VertexShader? _vsArm, _vsCup;
    ID3D11PixelShader? _psArm;
    // Coarser ones for arms that are thin on the screen, using every other vertex.
    static readonly int[] CoarseCup = [0, 2, 4, 5, 7, 8, 10];
    const float FineArm = 46f;
    ID3D11Buffer? _armIndex, _cupIndex, _armCoarse, _cupCoarse;
    ID3D11Texture2D? _fleshData, _fleshMs, _fleshDepth, _flesh;
    ID3D11ShaderResourceView? _fleshDataSrv, _fleshSrv;
    ID3D11RenderTargetView? _fleshRtv;
    ID3D11DepthStencilView? _fleshDsv;
    ID3D11DepthStencilState? _nearer, _noDepth;
    int _fleshIdle;
    // the iron's (Chain.hlsl), made when some is first drawn
    readonly ID3D11VertexShader?[] _vsIron = new ID3D11VertexShader?[3];
    ID3D11PixelShader? _psIron;
    // rope (Rope.hlsl): the same rings, all of them or every third, and every sector or every other; and a stray fibre
    const int CordRings = 360, CordSectors = 16;
    ID3D11VertexShader? _vsCord, _vsFuzz;
    ID3D11PixelShader? _psCord;
    readonly ID3D11Buffer?[] _cordIndex = new ID3D11Buffer?[4];
    static readonly int[] CordQuads = [CordRings * CordSectors, CordRings / 3 * CordSectors, CordRings / 3 * CordSectors / 2, 4];
    readonly ID3D11Buffer?[] _ironIndex = new ID3D11Buffer?[4];     // link, cuff, stake, and a coarser link
    static readonly int[] IronQuads = [56 * 16, 64 * 28, 12 * 24, 28 * 8];
    // the water's (Flood.hlsl), made when some first stands
    const int FloodRings = 191, StreamRings = 120, StreamSectors = 24, CrownRings = 8, CrownSectors = 48, DropRings = 8, DropSectors = 12;   // Flood.hlsl's
    ID3D11VertexShader? _vsFlood, _vsStream, _vsCrown, _vsDroplet;
    ID3D11PixelShader? _psFlood, _psStream, _psCrown, _psDroplet;
    ID3D11Buffer? _floodIndex, _streamIndex, _crownIndex, _dropIndex;
    ID3D11Texture2D? _waterGrid;
    ID3D11ShaderResourceView? _waterGridSrv;

    ID3D11Buffer Grid(int rings, int sectors) => Grid(Enumerable.Range(0, rings + 1).ToArray(), sectors, 1);

    /// Joins the given rings of a mesh that has sectors + 1 vertices to a ring, using every step-th of them.
    ID3D11Buffer Grid(int[] rings, int sectors, int step)
    {
        var at = new ushort[(rings.Length - 1) * (sectors / step) * 6];
        int n = 0;
        for (int r = 0; r < rings.Length - 1; r++)
            for (int s = 0; s < sectors; s += step)
            {
                int a = rings[r] * (sectors + 1) + s, b = rings[r + 1] * (sectors + 1) + s;
                at[n++] = (ushort)a; at[n++] = (ushort)b; at[n++] = (ushort)(a + step); at[n++] = (ushort)(a + step); at[n++] = (ushort)b; at[n++] = (ushort)(b + step);
            }
        var buffer = _device!.CreateBuffer(new BufferDescription((uint)(at.Length * 2), BindFlags.IndexBuffer));
        fixed (ushort* p = at) _immediate!.UpdateSubresource(buffer, 0u, null, (IntPtr)p, 0u, 0u);
        return buffer;
    }

    /// Sends the frame's arms and water up, making what they need on first use; false when there are none.
    bool PrepareFlesh()
    {
        bool meshes = Batch.Arms.Count > 0 || Batch.Irons.Count > 0 || Batch.Cords.Count > 0 || Batch.HasWater;
        if (!meshes)
        {
            if (_flesh != null && ++_fleshIdle > FleshIdle) ReleaseFlesh();
            if (!Batch.Outlines) return false;      // shadow hands keep their outlines there and need none of the targets
        }
        else _fleshIdle = 0;
        if (meshes && _flesh == null)
        {
            const Format picture = Format.R8G8B8A8_UNorm;
            var samples = new SampleDescription(4, 0);
            _fleshMs = _device!.CreateTexture2D(new Texture2DDescription(picture, (uint)_w, (uint)_h, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, 4, 0));
            _fleshDepth = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, (uint)_w, (uint)_h, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, 4, 0));
            _fleshRtv = _device.CreateRenderTargetView(_fleshMs); _fleshDsv = _device.CreateDepthStencilView(_fleshDepth);
            _flesh = _device.CreateTexture2D(new Texture2DDescription(picture, (uint)_w, (uint)_h, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
            _fleshSrv = _device.CreateShaderResourceView(_flesh);
        }
        if (_fleshData == null)
        {
            _fleshData = _device!.CreateTexture2D(Format.R32G32B32A32_Float, Wide, FxBatch.FleshTexels / Wide, arraySize: 1, mipLevels: 1,
                initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _fleshDataSrv = _device.CreateShaderResourceView(_fleshData);
            _armIndex = Grid(ArmRings, ArmSectors); _cupIndex = Grid(CupRings, CupSectors);
            _armCoarse = Grid(Enumerable.Range(0, ArmRings / 2 + 1).Select(i => i * 2).ToArray(), ArmSectors, 2); _cupCoarse = Grid(CoarseCup, CupSectors, 2);
            // the game's depth runs the other way: nearer is greater
            _nearer = _device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Greater));
            _noDepth = _device.CreateDepthStencilState(DepthStencilDescription.None);
        }
        WriteTo(_fleshData, Batch.FleshData, 0, Batch.FleshUsed);
        if (Batch.Irons.Count > 0 && _ironIndex[0] == null)
        {
            _ironIndex[0] = Grid(56, 16); _ironIndex[1] = Grid(64, 28); _ironIndex[2] = Grid(12, 24);
            _ironIndex[3] = Grid(Enumerable.Range(0, 29).Select(i => i * 2).ToArray(), 16, 2);
        }
        if (Batch.Cords.Count > 0 && _cordIndex[0] == null)
        {
            int[] third = Enumerable.Range(0, CordRings / 3 + 1).Select(i => i * 3).ToArray();
            _cordIndex[0] = Grid(CordRings, CordSectors); _cordIndex[1] = Grid(third, CordSectors, 1); _cordIndex[2] = Grid(third, CordSectors, 2); _cordIndex[3] = Grid(4, 1);
        }
        if (Batch.HasWater)
        {
            const int side = FxBatch.WaterSide;
            if (_waterGrid == null)
            {
                _waterGrid = _device!.CreateTexture2D(Format.R32G32B32A32_Float, side, side, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
                _waterGridSrv = _device.CreateShaderResourceView(_waterGrid);
                _floodIndex = Grid(FloodRings, FloodRings); _streamIndex = Grid(StreamRings, StreamSectors); _crownIndex = Grid(CrownRings, CrownSectors); _dropIndex = Grid(DropRings, DropSectors);
            }
            fixed (Vector4* p = Batch.WaterGrid) _immediate!.UpdateSubresource(_waterGrid, 0u, null, (IntPtr)p, side * 16u, 0u);
        }
        return true;
    }

    /// One layer's arms and water, into _flesh. The caller sets its own targets afterwards.
    void DrawFlesh(ID3D11DeviceContext ctx, bool over, float time, Vector3 key, bool scene)
    {
        ctx.PSSetShaderResource(12, null!);
        ctx.OMSetRenderTargets(_fleshRtv!, _fleshDsv);
        ctx.RSSetViewport(0f, 0f, _w, _h);
        ctx.ClearRenderTargetView(_fleshRtv!, new Color4(0f, 0f, 0f, 0f));
        ctx.ClearDepthStencilView(_fleshDsv!, DepthStencilClearFlags.Depth, 0f, 0);
        ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_nearer);
        ctx.VSSetShaderResource(11, _fleshDataSrv!); ctx.PSSetShaderResource(11, _fleshDataSrv!);
        ctx.VSSetShaderResource(1, _noiseSrv!); ctx.VSSetSampler(0, _wrap);
        ctx.PSSetShader(_psArm);
        foreach (var arm in Batch.Arms)
        {
            if (arm.Over != over || arm.Size <= 0f) continue;
            bool fine = arm.Size > FineArm;
            Frame(ctx, time, key, scene, arm.First, Batch.Screen.X / _w);
            ctx.IASetIndexBuffer(fine ? _armIndex : _armCoarse, Format.R16_UInt, 0);
            ctx.VSSetShader(_vsArm); ctx.DrawIndexed((uint)(ArmRings * ArmSectors * 6 / (fine ? 1 : 4)), 0, 0);
            if (arm.Cups == 0) continue;
            ctx.IASetIndexBuffer(fine ? _cupIndex : _cupCoarse, Format.R16_UInt, 0);
            ctx.VSSetShader(_vsCup); ctx.DrawIndexedInstanced((uint)(fine ? CupRings * CupSectors * 6 : (CoarseCup.Length - 1) * CupSectors * 3), (uint)arm.Cups, 0, 0, 0);
        }
        foreach (var iron in Batch.Irons)
        {
            if (iron.Over != over) continue;
            int mesh = iron.Kind == FxBatch.IronKind.Link && !iron.Fine ? 3 : (int)iron.Kind;
            Mesh(_vsIron[(int)iron.Kind], _psIron, _ironIndex[mesh], IronQuads[mesh], iron.First, iron.Count);
        }
        foreach (var cord in Batch.Cords)
        {
            if (cord.Over != over) continue;
            int mesh = cord.Long ? 0 : cord.Round ? 1 : 2;
            Mesh(_vsCord, _psCord, _cordIndex[mesh], CordQuads[mesh], cord.First, 1);
            Mesh(_vsFuzz, _psCord, _cordIndex[3], CordQuads[3], cord.First, cord.Hairs);
        }
        if (Batch.HasWater && Batch.WaterOver == over)
        {
            // clear matter, so each is laid over what is behind it: the flood, what falls into it, then the small things
            ctx.OMSetBlendState(_over);
            ctx.VSSetShaderResource(13, _waterGridSrv!); ctx.PSSetShaderResource(13, _waterGridSrv!); ctx.VSSetSampler(1, _clamp);
            Mesh(_vsFlood, _psFlood, _floodIndex, FloodRings * FloodRings, 0, 1);
            foreach (int first in Batch.Streams) Mesh(_vsStream, _psStream, _streamIndex, StreamRings * StreamSectors, first, 1);
            Mesh(_vsCrown, _psCrown, _crownIndex, CrownRings * CrownSectors, Batch.Crowns.First, Batch.Crowns.Count);
            Mesh(_vsDroplet, _psDroplet, _dropIndex, DropRings * DropSectors, Batch.Droplets.First, Batch.Droplets.Count);
        }
        void Mesh(ID3D11VertexShader? vs, ID3D11PixelShader? ps, ID3D11Buffer? index, int quads, int first, int count)
        {
            if (count == 0) return;
            Frame(ctx, time, key, scene, first, Batch.Screen.X / _w);
            ctx.VSSetShader(vs); ctx.PSSetShader(ps); ctx.IASetIndexBuffer(index, Format.R16_UInt, 0);
            ctx.DrawIndexedInstanced((uint)quads * 6, (uint)count, 0, 0, 0);
        }
        ctx.OMSetDepthStencilState(_noDepth);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
        ctx.ResolveSubresource(_flesh!, 0, _fleshMs!, 0, Format.R8G8B8A8_UNorm);
        ctx.PSSetShaderResource(12, _fleshSrv!);
    }

    void ReleaseFlesh()
    {
        Drop(ref _fleshRtv); Drop(ref _fleshDsv); Drop(ref _fleshSrv); Drop(ref _fleshMs); Drop(ref _fleshDepth); Drop(ref _flesh);
        _fleshIdle = 0;
    }

    // ---- the game's picture ----

    // Copies the swapchain's back buffer (the finished game frame and native UI, before Dalamud draws) into a mipmapped texture.
    bool CaptureScene()
    {
        try
        {
            if (!GameDepth.TryBackBuffer(out var back)) { CaptureStatus = "no back buffer"; return false; }
            using ID3D11Texture2D source = back!;
            Texture2DDescription d = source.Description;
            Format format = d.Format switch
            {
                Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb or Format.R8G8B8A8_Typeless => Format.R8G8B8A8_UNorm,
                Format.B8G8R8A8_UNorm or Format.B8G8R8A8_UNorm_SRgb or Format.B8G8R8A8_Typeless => Format.B8G8R8A8_UNorm,
                Format.R10G10B10A2_UNorm or Format.R10G10B10A2_Typeless => Format.R10G10B10A2_UNorm,
                _ => Format.Unknown,
            };
            if (format == Format.Unknown) { CaptureStatus = $"back buffer format {d.Format} not handled"; return false; }
            if (_scene == null || _sceneFormat != format || _sceneW != (int)d.Width || _sceneH != (int)d.Height)
                CreateScene(format, (int)d.Width, (int)d.Height);
            if (d.SampleDescription.Count > 1) _immediate!.ResolveSubresource(_scene!, 0, source, 0, format);
            else _immediate!.CopySubresourceRegion(_scene!, 0, 0, 0, 0, source, 0);
            _immediate!.GenerateMips(_sceneSrv!);
            CaptureStatus = $"{d.Width}x{d.Height} {d.Format}";
            return true;
        }
        catch (Exception ex) { CaptureStatus = ex.GetBaseException().Message; return false; }
    }

    void CreateScene(Format format, int w, int h)
    {
        ReleaseScene();
        (ID3D11Texture2D, ID3D11ShaderResourceView) Mipped()
        {
            var t = _device!.CreateTexture2D(format, (uint)w, (uint)h, arraySize: 1, mipLevels: 0, initialData: null,
                bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, usage: ResourceUsage.Default, miscFlags: ResourceOptionFlags.GenerateMips);
            return (t, _device.CreateShaderResourceView(t));
        }
        (_scene, _sceneSrv) = Mipped();
        (_sceneOver, _sceneOverSrv) = Mipped();
        _sceneOverRtv = _device!.CreateRenderTargetView(_sceneOver);
        _sceneFormat = format; _sceneW = w; _sceneH = h;
    }

    // ---- drawing ----

    /// Draws the batch into the two pictures. 'beneath' are straight-alpha pictures already placed below the over layer (the creature and prop
    /// renderer's), so that glass and light over them see them.
    public void Render(float time, Vector3 keyLight, ReadOnlySpan<nint> beneath)
    {
        if (_device == null || _outUnder == null || Error != null) return;
        try
        {
            Poll();
            int slot = _timer;
            bool timed = !_timers[slot].pending && _timers[slot].disjoint != null;
            if (timed) { _immediate!.Begin(_timers[slot].disjoint); _immediate.End(_timers[slot].start); }
            Draw(time, keyLight, beneath);
            if (timed) { _immediate!.End(_timers[slot].end); _immediate.End(_timers[slot].disjoint); _timers[slot].pending = true; _timer = (slot + 1) % _timers.Length; }
        }
        catch (Exception ex) { Fail(ex); }
    }

    // Reads finished timestamp queries without ever waiting for one.
    void Poll()
    {
        for (int i = 0; i < _timers.Length; i++)
        {
            if (!_timers[i].pending) continue;
            if (!_immediate!.GetData(_timers[i].disjoint, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint d)) continue;
            if (!_immediate.GetData(_timers[i].start, AsyncGetDataFlags.DoNotFlush, out ulong a) || !_immediate.GetData(_timers[i].end, AsyncGetDataFlags.DoNotFlush, out ulong z)) continue;
            _timers[i].pending = false;
            if (!d.Disjoint && d.Frequency > 0) GpuMs = GpuMs * 0.9 + 0.1 * ((z - a) * 1000.0 / d.Frequency);
        }
    }

    void Draw(float time, Vector3 keyLight, ReadOnlySpan<nint> beneath)
    {
        var b = Batch;
        var imm = _immediate!; var ctx = _deferred!;
        // a picture may already have been placed this frame: an empty layer must be cleared, not left showing the last one
        if (!b.HasContent && b.Snapshot < 0)
        {
            imm.ClearRenderTargetView(_outUnderRtv!, new Color4(0f, 0f, 0f, 0f));
            imm.ClearRenderTargetView(_outOverRtv!, new Color4(0f, 0f, 0f, 0f));
            return;
        }
        bool scene = CaptureScene();

        // the world: camera and body from the batch, the depth image's size from the game
        _depthSrv = null;
        if (b.UsesWorld)
        {
            uint dw = 0, dh = 0;
            if (_depth!.TryDepth(_device!, out var view, out dw, out dh)) _depthSrv = view;
            b.WorldData[9] = new(dw, dh, _depthSrv != null ? 1f : 0f, b.WorldData[9].W);
            fixed (Vector4* p = b.WorldData) imm.UpdateSubresource(_worldCb!, 0u, null, (IntPtr)p, 0u, 0u);
        }

        // every bucket's instances go up once, one after the other
        int[] baseOf = _baseOf;
        int total = 0;
        for (int i = 0; i < FxBatch.Buckets; i++) { baseOf[i] = total; total += b.B[i].Count; }
        int texel = 0;
        for (int i = 0; i < FxBatch.Buckets; i++) { Write(b.B[i].Data, texel, b.B[i].Count * FxBatch.Floats); texel += b.B[i].Count * FxBatch.Floats; }
        Write(b.Fire, FireRow * Wide, FxBatch.TableTexels);

        if (b.Frost is { } frost && !ReferenceEquals(frost, _frostBaked))
        {
            _frostSrv?.Dispose(); _frostTex?.Dispose();
            (_frostTex, _frostSrv) = Upload(frost.Pixels, frost.Width, frost.Height);
            _frostBaked = frost;
        }

        bool flesh = PrepareFlesh();

        // keep this frame's picture, if an effect wants to remember it
        if (scene && (uint)b.Snapshot < FxBatch.PastSlots && _histRtv[b.Snapshot] is { } keep)
        {
            Begin(ctx);
            ctx.PSSetShaderResource(6 + (uint)b.Snapshot, null!);
            ctx.OMSetRenderTargets(keep);
            ctx.RSSetViewport(0f, 0f, _w / 2, _h / 2);
            ctx.OMSetBlendState(_opaque);
            Frame(ctx, time, keyLight, scene, 0, b.Screen.X / (_w / 2));
            ctx.PSSetShaderResource(2, _sceneSrv!);
            ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psSnapshot);
            ctx.Draw(3, 0);
            Execute(ctx, imm);
        }

        Layer(0, b.HasUnder, _outUnderRtv!, _sceneSrv);

        // the over layer's view of the world includes what lies beneath it: the under picture, then the creatures and props
        ID3D11ShaderResourceView? overScene = _sceneSrv;
        if (scene && b.HasOver && (b.HasUnder || !beneath.IsEmpty))
        {
            imm.CopySubresourceRegion(_sceneOver!, 0, 0, 0, 0, _scene!, 0);
            Begin(ctx);
            ctx.OMSetRenderTargets(_sceneOverRtv!);
            ctx.RSSetViewport(0f, 0f, _sceneW, _sceneH);
            ctx.OMSetBlendState(_straight);
            Frame(ctx, time, keyLight, scene, 0, (float)b.Screen.X / Math.Max(1, _sceneW));
            if (b.HasUnder)
            {
                ctx.PSSetShaderResource(4, _outUnderSrv!);
                ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psBlit);
                ctx.Draw(3, 0);
            }
            foreach (nint p in beneath)
            {
                if (p == 0) continue;
                Marshal.AddRef(p);
                using ID3D11ShaderResourceView view = new(p);
                ctx.PSSetShaderResource(4, view);
                ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psBlit);
                ctx.Draw(3, 0);
            }
            Execute(ctx, imm);
            imm.GenerateMips(_sceneOverSrv!);
            overScene = _sceneOverSrv;
        }

        Layer(1, b.HasOver, _outOverRtv!, overScene);

        void Layer(int layer, bool used, ID3D11RenderTargetView output, ID3D11ShaderResourceView? world)
        {
            var clear = new Color4(0f, 0f, 0f, 0f);
            if (!used) { imm.ClearRenderTargetView(output, clear); return; }
            var back = b.B[layer * 3]; var soft = b.B[layer * 3 + 1]; var sharp = b.B[layer * 3 + 2];
            Begin(ctx);
            ctx.PSSetShaderResource(2, (scene ? world : null)!);
            if (flesh)
            {
                ctx.PSSetShaderResource(11, _fleshDataSrv!);   // the burrows read the arms for their shadows
                bool any = b.HasWater && b.WaterOver == (layer == 1);
                foreach (var arm in b.Arms) any |= arm.Over == (layer == 1);
                foreach (var iron in b.Irons) any |= iron.Over == (layer == 1);
                foreach (var cord in b.Cords) any |= cord.Over == (layer == 1);
                if (any) DrawFlesh(ctx, layer == 1, time, keyLight, scene);
            }
            if (soft.Count > 0)
            {
                ctx.OMSetRenderTargets(_softRtv!);
                ctx.RSSetViewport(0f, 0f, _w / 2, _h / 2);
                ctx.ClearRenderTargetView(_softRtv!, clear);
                ctx.OMSetBlendState(_over);
                Bucket(soft, baseOf[layer * 3 + 1], b.Screen.X / (_w / 2));
            }
            ctx.OMSetRenderTargets(_sharpRtv!);
            ctx.RSSetViewport(0f, 0f, _w, _h);
            ctx.ClearRenderTargetView(_sharpRtv!, clear);
            ctx.OMSetBlendState(_over);
            float full = b.Screen.X / _w;
            Bucket(back, baseOf[layer * 3], full);
            if (soft.Count > 0)
            {
                Frame(ctx, time, keyLight, scene, 0, full);
                ctx.PSSetShaderResource(4, _softSrv!);
                ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psSoftUp);
                ctx.Draw(3, 0);
                ctx.PSSetShaderResource(4, null!);
            }
            Bucket(sharp, baseOf[layer * 3 + 2], full);

            ctx.OMSetRenderTargets(output);
            ctx.OMSetBlendState(_opaque);
            Frame(ctx, time, keyLight, scene, 0, full);
            ctx.PSSetShaderResource(4, _sharpSrv!);
            ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psCompose);
            ctx.Draw(3, 0);
            ctx.PSSetShaderResource(4, null!);
            Execute(ctx, imm);
        }

        void Bucket(FxBatch.Bucket bucket, int first, float layoutPerTarget)
        {
            foreach (var run in bucket.Runs)
            {
                int pipe = (int)run.Pipe;
                Frame(ctx, time, keyLight, scene, first + run.First, layoutPerTarget);
                ctx.VSSetShader(_vs[pipe]);
                ctx.PSSetShader(_ps[pipe]);
                ctx.DrawInstanced((uint)Verts[pipe], (uint)run.Count, 0, 0);
            }
        }
    }

    void Begin(ID3D11DeviceContext ctx)
    {
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.RSSetState(_raster);
        ctx.VSSetConstantBuffer(0, _cb);
        ctx.PSSetConstantBuffer(0, _cb);
        ctx.VSSetShaderResource(0, _instSrv!);
        ctx.PSSetShaderResource(0, _instSrv!);
        ctx.PSSetShaderResource(1, _noiseSrv!);
        ctx.PSSetShaderResource(3, _frostSrv!);
        ctx.PSSetSampler(0, _wrap);
        ctx.PSSetSampler(1, _clamp);
        ctx.VSSetConstantBuffer(1, _worldCb);
        ctx.PSSetConstantBuffer(1, _worldCb);
        ctx.PSSetShaderResource(5, _depthSrv!);
        ctx.PSSetShaderResource(10, _scriptSrv!);
        for (int i = 0; i < FxBatch.PastSlots; i++) ctx.PSSetShaderResource(6 + (uint)i, _histSrv[i]!);
    }

    static void Execute(ID3D11DeviceContext ctx, ID3D11DeviceContext imm)
    {
        using ID3D11CommandList list = ctx.FinishCommandList(false);
        imm.ExecuteCommandList(list, true);
    }

    void Frame(ID3D11DeviceContext ctx, float time, Vector3 key, bool scene, int first, float layoutPerTarget)
    {
        var b = Batch;
        float fw = b.Frost?.Width ?? 1, fh = b.Frost?.Height ?? 1;
        Vector4* f = stackalloc Vector4[4];
        f[0] = new(b.Screen.X, b.Screen.Y, 1f / b.Screen.X, 1f / b.Screen.Y);
        f[1] = new(time, scene ? 1f : 0f, first, layoutPerTarget);
        f[2] = new(key, 1f);
        f[3] = new(FireRow, 1.5f / fw, 1.5f / fh, b.WaterFirst);
        ctx.UpdateSubresource(_cb!, 0u, null, (IntPtr)f, 0u, 0u);
    }

    // Writes 'count' texels of data at texel 'at' of the instance texture, a row piece at a time.
    void Write(Vector4[] data, int at, int count) => WriteTo(_inst!, data, at, count);
    void WriteTo(ID3D11Texture2D into, Vector4[] data, int at, int count)
    {
        int done = 0;
        fixed (Vector4* p = data)
            while (done < count)
            {
                int x = (at + done) % Wide, y = (at + done) / Wide, n = Math.Min(Wide - x, count - done);
                var box = new Box(x, y, 0, x + n, y + 1, 1);
                _immediate!.UpdateSubresource(into, 0u, box, (IntPtr)(p + done), (uint)(n * 16), 0u);
                done += n;
            }
    }

    // ---- teardown ----

    static void Drop<T>(ref T? o) where T : class, IDisposable { o?.Dispose(); o = null; }

    void ReleaseScene()
    {
        Drop(ref _sceneOverRtv); Drop(ref _sceneOverSrv); Drop(ref _sceneOver); Drop(ref _sceneSrv); Drop(ref _scene);
    }

    void ReleaseTargets()
    {
        ReleaseFlesh();
        Drop(ref _softRtv); Drop(ref _softSrv); Drop(ref _soft); Drop(ref _sharpRtv); Drop(ref _sharpSrv); Drop(ref _sharp);
        Drop(ref _outUnderRtv); Drop(ref _outUnderSrv); Drop(ref _outUnder); Drop(ref _outOverRtv); Drop(ref _outOverSrv); Drop(ref _outOver);
        for (int i = 0; i < FxBatch.PastSlots; i++) { Drop(ref _histRtv[i]); Drop(ref _histSrv[i]); Drop(ref _hist[i]); }
        _w = _h = 0;
    }

    void Release()
    {
        ReleaseTargets(); ReleaseScene();
        Drop(ref _vsArm); Drop(ref _vsCup); Drop(ref _psArm); Drop(ref _armIndex); Drop(ref _cupIndex); Drop(ref _armCoarse); Drop(ref _cupCoarse); Drop(ref _fleshDataSrv); Drop(ref _fleshData); Drop(ref _nearer); Drop(ref _noDepth);
        for (int i = 0; i < _vsIron.Length; i++) Drop(ref _vsIron[i]);
        for (int i = 0; i < _ironIndex.Length; i++) Drop(ref _ironIndex[i]);
        Drop(ref _psIron); Drop(ref _vsCord); Drop(ref _vsFuzz); Drop(ref _psCord);
        for (int i = 0; i < _cordIndex.Length; i++) Drop(ref _cordIndex[i]);
        Drop(ref _vsFlood); Drop(ref _psFlood); Drop(ref _vsStream); Drop(ref _psStream); Drop(ref _vsCrown); Drop(ref _psCrown); Drop(ref _vsDroplet); Drop(ref _psDroplet);
        Drop(ref _floodIndex); Drop(ref _streamIndex); Drop(ref _crownIndex); Drop(ref _dropIndex); Drop(ref _waterGridSrv); Drop(ref _waterGrid);
        for (int i = 0; i < _vs.Length; i++) { Drop(ref _vs[i]); Drop(ref _ps[i]); }
        Drop(ref _vsFull); Drop(ref _psSoftUp); Drop(ref _psBlit); Drop(ref _psCompose); Drop(ref _psSnapshot);
        _depth?.Dispose(); _depth = null; _depthSrv = null;
        Drop(ref _worldCb);
        Drop(ref _cb); Drop(ref _wrap); Drop(ref _clamp); Drop(ref _over); Drop(ref _straight); Drop(ref _opaque); Drop(ref _raster);
        Drop(ref _instSrv); Drop(ref _inst); Drop(ref _noiseSrv); Drop(ref _noise); Drop(ref _frostSrv); Drop(ref _frostTex); _frostBaked = null;
        for (int i = 0; i < _timers.Length; i++) { _timers[i].disjoint?.Dispose(); _timers[i].start?.Dispose(); _timers[i].end?.Dispose(); _timers[i] = default; }
        Drop(ref _deferred); _immediate = null; Drop(ref _device);
    }

    public void Dispose() => Release();
}
