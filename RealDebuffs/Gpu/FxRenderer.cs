using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Plugin;
using Vortice.Direct3D;
using RealDebuffs.Effects.Framework.Anatomy;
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
    /// Vertices to an instance; a quad unless it says otherwise.
    static int VertsOf(FxPipe p) => p switch { FxPipe.Facet => 24, FxPipe.Shard => 36, FxPipe.Flurry => 6 * 3 * 2200 /* FlurryEach, Afflict.hlsl */, FxPipe.Downpour => 6 * 3 * 9000 /* DownpourEach */, _ => 6 };
    ID3D11VertexShader? _vsFull;
    ID3D11PixelShader? _psSoftUp, _psBlit, _psCompose, _psSnapshot, _psClear;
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
        string source = Embedded("Fx.hlsl") + "\n" + Embedded("Afflict.hlsl") + "\n" + Embedded("Tentacle.hlsl") + "\n" + Embedded("Flood.hlsl") + "\n" + Embedded("Chain.hlsl") + "\n" + Embedded("Rope.hlsl") + "\n" + Embedded("Shade.hlsl") + "\n" + Embedded("Tar.hlsl") + "\n" + Embedded("Slime.hlsl") + "\n" + Embedded("Shatter.hlsl") + "\n" + Embedded("Stone.hlsl") + "\n" + Embedded("Volt.hlsl") + "\n" + Embedded("Gale.hlsl") + "\n" + Embedded("Worn.hlsl") + "\n" + Embedded("Lily.hlsl") + "\n" + Embedded("Curse.hlsl") + "\n" + Embedded("Cloth.hlsl") + "\n" + Embedded("Hotbar.hlsl") + "\n" + Embedded("Spirit.hlsl");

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
            (FxPipe.Gel, "VSAfflict", "PSGel"), (FxPipe.Ooze, "VSAfflict", "PSOoze"), (FxPipe.Pitch, "VSAfflict", "PSPitch"), (FxPipe.Shatter, "VSAfflict", "PSShatter"),
            (FxPipe.Bolt, "VSAfflict", "PSBolt"), (FxPipe.Gale, "VSAfflict", "PSGale"), (FxPipe.Lily, "VSAfflict", "PSLily"), (FxPipe.Curse, "VSAfflict", "PSCurse"),
            (FxPipe.Veil, "VSAfflict", "PSVeil"), (FxPipe.Slot, "VSAfflict", "PSSlot"), (FxPipe.Spirit, "VSAfflict", "PSSpirit"),
        };
        foreach (var (pipe, vs, ps) in pipes) { _vs[(int)pipe] = Vs(vs); _ps[(int)pipe] = Ps(ps); }
        _vsFull = Vs("VSFxFull");
        _vsArm = Vs("VSTentacle"); _vsCup = Vs("VSCup"); _psArm = Ps("PSTentacle");
        _vsTar = Vs("VSTar"); _psTar = Ps("PSTarMesh");
        _vsFlood = Vs("VSFlood"); _psFlood = Ps("PSFloodMesh"); _vsStream = Vs("VSStream"); _psStream = Ps("PSStream");
        _vsCrown = Vs("VSCrown"); _psCrown = Ps("PSCrown"); _vsDroplet = Vs("VSDroplet"); _psDroplet = Ps("PSDroplet");
        _vsIron[0] = Vs("VSLink"); _vsIron[1] = Vs("VSCuff"); _vsIron[2] = Vs("VSStake"); _psIron = Ps("PSIron");
        _vsCord = Vs("VSCord"); _vsFuzz = Vs("VSFuzz"); _psCord = Ps("PSCord");
        _vsWorn = Vs("VSWorn"); _psWorn = Ps("PSWorn");
        _vsCloth = Vs("VSCloth"); _vsRibbon = Vs("VSRibbon"); _psCloth = Ps("PSCloth");
        string casting = "#define CASTING 1\n" + source + "\n" + Embedded("Cast.hlsl");
        for (int i = 0; i < _vsCast.Length; i++) _vsCast[i] = _device.CreateVertexShader(GpuRenderer.Compile(casting, "VSCast" + (CastMesh)i, "vs_5_0"));
        _psCast = _device.CreatePixelShader(GpuRenderer.Compile(casting, "PSCast", "ps_5_0"));
        _psSoftUp = Ps("PSSoftUp"); _psBlit = Ps("PSBlit"); _psCompose = Ps("PSCompose"); _psSnapshot = Ps("PSSnapshot"); _psClear = Ps("PSClear");

        _cb = _device.CreateBuffer(new BufferDescription(FrameBytes, BindFlags.ConstantBuffer));
        _worldCb = _device.CreateBuffer(new BufferDescription(FxBatch.WorldVectors * 16, BindFlags.ConstantBuffer));
        _depth = new GameDepth();
        _wrap = _device.CreateSamplerState(SamplerDescription.LinearWrap);
        _clamp = _device.CreateSamplerState(SamplerDescription.LinearClamp);
        _over = _device.CreateBlendState(BlendDescription.AlphaBlend);            // premultiplied over
        _straight = _device.CreateBlendState(BlendDescription.NonPremultiplied);
        _opaque = _device.CreateBlendState(BlendDescription.Opaque);
        _less = _device.CreateBlendState(new BlendDescription(Blend.Zero, Blend.InverseSourceAlpha));      // premultiplied: all of it goes
        var fade = new BlendDescription(Blend.Zero, Blend.InverseSourceAlpha); fade.RenderTarget[0].RenderTargetWriteMask = ColorWriteEnable.Alpha;
        _lessAlpha = _device.CreateBlendState(fade);      // straight alpha: the colour stays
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
    // cloth (Cloth.hlsl): a sheet over the screen, which has a picture of its own, and strips in the world
    const int SheetRings = 110, SheetSectors = 180, StripRings = 72, StripSectors = 10;
    ID3D11VertexShader? _vsCloth, _vsRibbon;
    ID3D11PixelShader? _psCloth;
    ID3D11Buffer? _sheetIndex, _stripIndex;
    ID3D11Texture2D? _veil;
    ID3D11ShaderResourceView? _veilSrv;
    // the water's (Flood.hlsl), made when some first stands
    const int FloodRings = 191, StreamRings = 120, StreamSectors = 24, CrownRings = 8, CrownSectors = 48, DropRings = 8, DropSectors = 12;   // Flood.hlsl's
    ID3D11VertexShader? _vsFlood, _vsStream, _vsCrown, _vsDroplet;
    ID3D11PixelShader? _psFlood, _psStream, _psCrown, _psDroplet;
    ID3D11Buffer? _floodIndex, _streamIndex, _crownIndex, _dropIndex;
    ID3D11Texture2D? _waterGrid;
    ID3D11ShaderResourceView? _waterGridSrv;
    // the tar's (Tar.hlsl), a sheet of the same size
    ID3D11VertexShader? _vsTar;
    ID3D11PixelShader? _psTar;
    ID3D11Texture2D? _tarGrid;
    ID3D11ShaderResourceView? _tarGridSrv;

    // ---- the same meshes as the sun sees them, drawn into the game's shadow maps in the frame after (Cast.hlsl, SunShadows.cs, ShadowCaster.cs) ----

    enum CastMesh : byte { Arm, Cup, Link, Cuff, Stake, Cord, Shape }
    readonly record struct Caster(CastMesh Mesh, int First, int Count, bool Faint, int Index);
    readonly ID3D11VertexShader?[] _vsCast = new ID3D11VertexShader?[7];
    ID3D11PixelShader? _psCast;
    // stand-ins for what has no mesh (FxShapes.cs, Cast.hlsl)
    const int ShapeRings = 9, ShapeSectors = 8, ShapeRows = FxBatch.MostShapes * FxBatch.ShapeTexels / Wide;
    ID3D11Texture2D? _shapes;
    ID3D11ShaderResourceView? _shapesSrv;
    ID3D11Buffer? _shapeIndex;
    readonly Vector4[] _shapeData = new Vector4[ShapeRows * Wide];
    readonly List<Caster> _casters = new(48);
    float _castTime;
    volatile int _castAge = 99;

    /// Whether the last frame had anything in the world, solid or not: also the camera that it is laid over the game's picture with is measured where the shadows are cast (ImageCamera). Run out after a few frames of the game without a new picture of ours, so that a shadow never outlives what casts it.
    public bool HasCasters => _worldly && _castAge <= 3;
    volatile bool _worldly;
    public void CastDone() => _castAge++;
    /// Whether any of it casts a shadow, and a ball that all of that is in.
    public bool HasSolid => _solid && _castAge <= 3;
    volatile bool _solid;
    public (Vector3 Centre, float Reach) CastBounds { get; private set; }

    /// Which step's body the picture shows is measured with the depth that is read here (BodyAge).
    internal BodyAge? Age;
    DepthProbe? _probe;

    /// Remembers what this frame drew in the world; FleshData stays on the GPU until the next.
    void KeepCasters(float time)
    {
        _casters.Clear(); _castTime = time; _castAge = 0; _worldly = Batch.Shadows && Batch.UsesWorld;
        if (!Batch.Shadows) return;
        int solid = Batch.Solid.Count, fine = Batch.Fine.Count;
        if (solid + fine > 0)
        {
            if (_shapes == null)
            {
                _shapes = _device!.CreateTexture2D(Format.R32G32B32A32_Float, Wide, ShapeRows, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
                _shapesSrv = _device.CreateShaderResourceView(_shapes); _shapeIndex = Grid(ShapeRings, ShapeSectors);
            }
            Batch.Solid.CopyTo(_shapeData); Batch.Fine.CopyTo(_shapeData, solid); WriteTo(_shapes, _shapeData, 0, solid + fine);
            if (solid > 0) _casters.Add(new(CastMesh.Shape, 0, solid / FxBatch.ShapeTexels, true, 0));
            if (fine > 0) _casters.Add(new(CastMesh.Shape, solid, fine / FxBatch.ShapeTexels, true, 1));
        }
        if (_fleshData == null || Batch.FleshUsed == 0) return;
        foreach (var arm in Batch.Arms) { Add(CastMesh.Arm, arm.First, 1, 0); if (arm.Cups > 0) Add(CastMesh.Cup, arm.First, arm.Cups, 0); }
        foreach (var iron in Batch.Irons) Add((CastMesh)((int)CastMesh.Link + (int)iron.Kind), iron.First, iron.Count, iron.Kind == FxBatch.IronKind.Link ? 3 : (int)iron.Kind);
        foreach (var cord in Batch.Cords) Add(CastMesh.Cord, cord.First, 1, cord.Long ? 0 : 2);
        void Add(CastMesh mesh, int first, int count, int index)
        {
            float alpha = Batch.FleshData[first + 1].X;
            if (count <= 0 || Batch.FleshData[first].Z > 0.5f || alpha < 0.04f) return;       // Z: hangs over the screen
            _casters.Add(new(mesh, first, count, alpha < 0.97f, index));
        }
    }

    /// The ball round all that casts. Irons and crystals are noted by their middles or feet, hence a yalm to spare.
    (Vector3, float) Around()
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        void Take(Vector4 p) { var at = new Vector3(p.X, p.Y, p.Z); lo = Vector3.Min(lo, at); hi = Vector3.Max(hi, at); }
        var data = Batch.FleshData; if (!_solid) return default;
        foreach (var list in (List<Vector4>[])[Batch.Solid, Batch.Fine]) for (int i = 0; i < list.Count; i += FxBatch.ShapeTexels) { Take(list[i]); if (list[i + 3].Y > 0.5f) Take(list[i] + new Vector4(0f, list[i].W, 0f, 0f)); else Take(list[i + 1]); }
        foreach (var c in _casters)
        {
            if (c.Mesh is CastMesh.Cup or CastMesh.Shape) continue;
            int stride = c.Mesh == CastMesh.Arm ? 2 : c.Mesh == CastMesh.Cord ? 3 : 4, n = stride == 4 ? c.Count : (int)data[c.First].X;
            for (int i = 0; i < n; i++) Take(data[c.First + 4 + stride * i]);
        }
        return lo.X > hi.X ? default : ((lo + hi) * 0.5f, Vector3.Distance(lo, hi) * 0.5f + 1f);
    }

    /// Draws them into one cascade, or one tile of a lamp's map (SunShadows.Casters).
    public void Cast(ID3D11DeviceContext ctx, int cascade)
    {
        ctx.VSSetConstantBuffer(0, _cb); ctx.VSSetConstantBuffer(1, _worldCb);
        ctx.VSSetShaderResource(1, _noiseSrv!); ctx.VSSetSampler(0, _wrap); ctx.VSSetSampler(1, _clamp);
        foreach (var c in _casters)
        {
            bool shape = c.Mesh == CastMesh.Shape;
            if ((c.Mesh == CastMesh.Cup || shape && c.Index == 1) && cascade > 0 || shape && cascade > 3) continue;       // too small for the wider ones
            var (index, quads) = c.Mesh switch
            {
                CastMesh.Arm => (_armCoarse, ArmRings * ArmSectors / 4), CastMesh.Cup => (_cupCoarse, (CoarseCup.Length - 1) * CupSectors / 2),
                CastMesh.Cord => (_cordIndex[c.Index], CordQuads[c.Index]), CastMesh.Shape => (_shapeIndex, ShapeRings * ShapeSectors), _ => (_ironIndex[c.Index], IronQuads[c.Index]),
            };
            if (index == null) continue;
            Frame(ctx, _castTime, default, false, c.First, 1f); ctx.VSSetShaderResource(11, (shape ? _shapesSrv : _fleshDataSrv)!);
            ctx.VSSetShader(_vsCast[(int)c.Mesh]); ctx.PSSetShader(c.Faint ? _psCast : null); ctx.IASetIndexBuffer(index, Format.R16_UInt, 0);
            ctx.DrawIndexedInstanced((uint)quads * 6, (uint)c.Count, 0, 0, 0);
        }
    }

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
        bool meshes = Batch.Arms.Count > 0 || Batch.Irons.Count > 0 || Batch.Cords.Count > 0 || Batch.Cloths.Count > 0 || Batch.HasWater || Batch.HasTar;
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
        if (Batch.Cloths.Count > 0)
        {
            _sheetIndex ??= Grid(SheetRings, SheetSectors); _stripIndex ??= Grid(StripRings, StripSectors);
            if (_veil == null && Batch.Cloths.Exists(static c => c.Screen))
            {
                _veil = _device!.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)_w, (uint)_h, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
                _veilSrv = _device.CreateShaderResourceView(_veil);
            }
        }
        if (Batch.HasWater)
        {
            const int side = FxBatch.WaterSide;
            if (_waterGrid == null)
            {
                _waterGrid = _device!.CreateTexture2D(Format.R32G32B32A32_Float, side, side, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
                _waterGridSrv = _device.CreateShaderResourceView(_waterGrid);
                _floodIndex ??= Grid(FloodRings, FloodRings); _streamIndex = Grid(StreamRings, StreamSectors); _crownIndex = Grid(CrownRings, CrownSectors); _dropIndex = Grid(DropRings, DropSectors);
            }
            fixed (Vector4* p = Batch.WaterGrid) _immediate!.UpdateSubresource(_waterGrid, 0u, null, (IntPtr)p, side * 16u, 0u);
        }
        if (Batch.HasTar)
        {
            const int side = FxBatch.WaterSide;
            if (_tarGrid == null)
            {
                _tarGrid = _device!.CreateTexture2D(Format.R32G32B32A32_Float, side, side, arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
                _tarGridSrv = _device.CreateShaderResourceView(_tarGrid);
                _floodIndex ??= Grid(FloodRings, FloodRings);
            }
            fixed (Vector4* p = Batch.TarGrid) _immediate!.UpdateSubresource(_tarGrid, 0u, null, (IntPtr)p, side * 16u, 0u);
        }
        return true;
    }

    /// The sheets of cloth that hang over the screen in this layer, into _veil; before DrawFlesh, whose targets it borrows.
    void DrawVeil(ID3D11DeviceContext ctx, bool over, float time, Vector3 key, bool scene)
    {
        ctx.PSSetShaderResource(16, null!);
        ctx.OMSetRenderTargets(_fleshRtv!, _fleshDsv);
        ctx.RSSetViewport(0f, 0f, _w, _h);
        ctx.ClearRenderTargetView(_fleshRtv!, new Color4(0f, 0f, 0f, 0f)); ctx.ClearDepthStencilView(_fleshDsv!, DepthStencilClearFlags.Depth, 0f, 0);
        ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_nearer);
        ctx.VSSetShaderResource(11, _fleshDataSrv!); ctx.PSSetShaderResource(11, _fleshDataSrv!);
        ctx.VSSetShader(_vsCloth); ctx.PSSetShader(_psCloth); ctx.IASetIndexBuffer(_sheetIndex, Format.R16_UInt, 0);
        foreach (var cloth in Batch.Cloths)
        {
            if (cloth.Over != over || !cloth.Screen) continue;
            Frame(ctx, time, key, scene, cloth.First, Batch.Screen.X / _w);
            ctx.DrawIndexed(SheetRings * SheetSectors * 6, 0, 0);
        }
        ctx.OMSetDepthStencilState(_noDepth);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
        ctx.ResolveSubresource(_veil!, 0, _fleshMs!, 0, Format.R8G8B8A8_UNorm);
        ctx.PSSetShaderResource(16, _veilSrv!);
    }

    // ---- the character's own skin, as a picture of where on the body every pixel is (Worn.hlsl) ----

    ID3D11VertexShader? _vsWorn; ID3D11PixelShader? _psWorn;
    WornMesh? _wornMesh; ID3D11Buffer? _wornVerts, _wornIndex, _wornBones; ID3D11ShaderResourceView? _wornVertsSrv, _wornBonesSrv, _wornSrv;
    ID3D11Texture2D? _worn, _wornDepth; ID3D11RenderTargetView? _wornRtv; ID3D11DepthStencilView? _wornDsv; int _wornIdle; Vector4[] _wornRows = [];

    void DrawWorn(ID3D11DeviceContext imm, float time, Vector3 key, bool scene)
    {
        if (Batch.Worn is not { } pose || !scene) { if (_worn != null && ++_wornIdle > FleshIdle) ReleaseWorn(); return; }
        _wornIdle = 0; var mesh = pose.Mesh;
        if (_worn == null)
        {
            _worn = _device!.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_UNorm, (uint)_w, (uint)_h, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
            _wornDepth = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, (uint)_w, (uint)_h, 1, 1, BindFlags.DepthStencil));
            _wornSrv = _device.CreateShaderResourceView(_worn); _wornRtv = _device.CreateRenderTargetView(_worn); _wornDsv = _device.CreateDepthStencilView(_wornDepth);
        }
        if (_wornMesh != mesh)
        {
            Drop(ref _wornVertsSrv); Drop(ref _wornVerts); Drop(ref _wornIndex); Drop(ref _wornBonesSrv); Drop(ref _wornBones);
            _wornVerts = _device!.CreateBuffer(new BufferDescription((uint)mesh.Vertices.Length * 16, BindFlags.ShaderResource)); _wornVertsSrv = _device.CreateShaderResourceView(_wornVerts, new ShaderResourceViewDescription(_wornVerts, Format.R32G32B32A32_Float, 0, (uint)mesh.Vertices.Length));
            _wornIndex = _device.CreateBuffer(new BufferDescription((uint)mesh.Triangles.Length * 4, BindFlags.IndexBuffer));
            _wornRows = new Vector4[mesh.Bones.Length * 3]; _wornBones = _device.CreateBuffer(new BufferDescription((uint)_wornRows.Length * 16, BindFlags.ShaderResource)); _wornBonesSrv = _device.CreateShaderResourceView(_wornBones, new ShaderResourceViewDescription(_wornBones, Format.R32G32B32A32_Float, 0, (uint)_wornRows.Length));
            fixed (Vector4* p = mesh.Vertices) imm.UpdateSubresource(_wornVerts, 0u, null, (IntPtr)p, 0u, 0u);
            fixed (int* p = mesh.Triangles) imm.UpdateSubresource(_wornIndex, 0u, null, (IntPtr)p, 0u, 0u);
            _wornMesh = mesh;
        }
        for (int i = 0; i < pose.Bones.Length; i++) { var m = pose.Bones[i]; _wornRows[i * 3] = new(m.M11, m.M21, m.M31, m.M41); _wornRows[i * 3 + 1] = new(m.M12, m.M22, m.M32, m.M42); _wornRows[i * 3 + 2] = new(m.M13, m.M23, m.M33, m.M43); }
        fixed (Vector4* p = _wornRows) imm.UpdateSubresource(_wornBones!, 0u, null, (IntPtr)p, 0u, 0u);
        var ctx = _deferred!; Begin(ctx);
        ctx.OMSetRenderTargets(_wornRtv!, _wornDsv); ctx.RSSetViewport(0f, 0f, _w, _h);
        ctx.ClearRenderTargetView(_wornRtv!, new Color4(0f, 0f, 0f, 0f)); ctx.ClearDepthStencilView(_wornDsv!, DepthStencilClearFlags.Depth, 0f, 0);
        ctx.OMSetBlendState(_opaque); ctx.OMSetDepthStencilState(_nearer);
        ctx.VSSetShaderResource(18, _wornVertsSrv!); ctx.VSSetShaderResource(19, _wornBonesSrv!);
        Frame(ctx, time, key, scene, 0, Batch.Screen.X / _w);
        ctx.VSSetShader(_vsWorn); ctx.PSSetShader(_psWorn); ctx.IASetIndexBuffer(_wornIndex, Format.R32_UInt, 0);
        ctx.DrawIndexed((uint)mesh.Triangles.Length, 0, 0);
        Execute(ctx, imm);
    }

    void ReleaseWorn() { Drop(ref _wornRtv); Drop(ref _wornDsv); Drop(ref _wornSrv); Drop(ref _wornDepth); Drop(ref _worn); Drop(ref _wornVertsSrv); Drop(ref _wornVerts); Drop(ref _wornIndex); Drop(ref _wornBonesSrv); Drop(ref _wornBones); _wornMesh = null; _wornIdle = 0; }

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
        foreach (var cloth in Batch.Cloths)
            if (cloth.Over == over && !cloth.Screen) Mesh(_vsRibbon, _psCloth, _stripIndex, StripRings * StripSectors, cloth.First, 1);
        if (Batch.HasTar && Batch.TarOver == over)
        {
            ctx.OMSetBlendState(_over);
            ctx.VSSetShaderResource(14, _tarGridSrv!); ctx.PSSetShaderResource(14, _tarGridSrv!); ctx.VSSetSampler(1, _clamp);
            Mesh(_vsTar, _psTar, _floodIndex, FloodRings * FloodRings, Batch.TarFirst, 1);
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
        Drop(ref _fleshRtv); Drop(ref _fleshDsv); Drop(ref _fleshSrv); Drop(ref _fleshMs); Drop(ref _fleshDepth); Drop(ref _flesh); Drop(ref _veilSrv); Drop(ref _veil);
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

    /// 0..1: how far everything stays behind the game's interface (hotbars, chat, names). The covers of hotbar icons lie on it all the same.
    public float KeepClear;
    ID3D11BlendState? _less, _lessAlpha;

    // Takes out of the picture that is bound what the interface lies over.
    void ClearInterface(ID3D11DeviceContext ctx, float time, bool scene, bool straight, int wide = 0)
    {
        if (!scene || KeepClear <= 0f) return;
        Frame(ctx, time, default, scene, 0, wide > 0 ? (float)_sceneW / wide : 1f, KeepClear);
        ctx.PSSetShaderResource(2, _sceneSrv!);
        ctx.OMSetBlendState(straight ? _lessAlpha : _less);
        ctx.VSSetShader(_vsFull); ctx.PSSetShader(_psClear);
        ctx.Draw(3, 0);
    }

    /// Draws the batch into the two pictures. 'beneath' are straight-alpha pictures already placed below the over layer (the creature and prop
    /// renderer's), so that glass and light over them see them; 'fog' are others that are laid down by themselves.
    public void Render(float time, Vector3 keyLight, ReadOnlySpan<nint> beneath, ReadOnlySpan<nint> fog)
    {
        if (_device == null || _outUnder == null || Error != null) return;
        try
        {
            Poll();
            int slot = _timer;
            bool timed = !_timers[slot].pending && _timers[slot].disjoint != null;
            if (timed) { _immediate!.Begin(_timers[slot].disjoint); _immediate.End(_timers[slot].start); }
            Draw(time, keyLight, beneath, fog);
            KeepCasters(time);
            _solid = _casters.Count > 0; CastBounds = Around();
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

    void Draw(float time, Vector3 keyLight, ReadOnlySpan<nint> beneath, ReadOnlySpan<nint> fog)
    {
        var b = Batch;
        var imm = _immediate!; var ctx = _deferred!;
        // a picture may already have been placed this frame: an empty layer must be cleared, not left showing the last one
        bool nothing = !b.HasContent && b.Snapshot < 0, others = KeepClear > 0f && (!beneath.IsEmpty || !fog.IsEmpty);
        bool scene = (!nothing || others) && CaptureScene();
        if (others && scene) { foreach (nint p in beneath) Behind(p); foreach (nint p in fog) Behind(p); }

        void Behind(nint p)
        {
            if (p == 0) return;
            Marshal.AddRef(p);
            using ID3D11ShaderResourceView view = new(p); using ID3D11Resource resource = view.Resource; using var picture = resource.QueryInterface<ID3D11Texture2D>();
            using ID3D11RenderTargetView target = _device!.CreateRenderTargetView(picture);
            var size = picture.Description;
            Begin(ctx);
            ctx.OMSetRenderTargets(target); ctx.RSSetViewport(0f, 0f, size.Width, size.Height);
            ClearInterface(ctx, time, scene, straight: true, (int)size.Width);
            Execute(ctx, imm);
        }

        if (nothing)
        {
            imm.ClearRenderTargetView(_outUnderRtv!, new Color4(0f, 0f, 0f, 0f));
            imm.ClearRenderTargetView(_outOverRtv!, new Color4(0f, 0f, 0f, 0f));
            return;
        }

        // the world: camera and body from the batch, the depth image's size from the game
        _depthSrv = null;
        if (b.UsesWorld)
        {
            uint dw = 0, dh = 0;
            if (_depth!.TryDepth(_device!, out var view, out dw, out dh)) _depthSrv = view;
            if (Age != null && _depthSrv != null) { _probe ??= new(_device!); _probe.Collect(imm, Age); _probe.Take(ctx, Age, _depthSrv, dw, dh); }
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

        bool flesh = PrepareFlesh(); DrawWorn(imm, time, keyLight, scene);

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

        bool cleared = false;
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
                ctx.PSSetShaderResource(11, _fleshDataSrv!); if (b.Worn != null && scene) ctx.PSSetShaderResource(17, _wornSrv!);
                if (b.HasTar) ctx.PSSetShaderResource(14, _tarGridSrv!);      // what stands in the tar is melted into it
                bool any = b.HasWater && b.WaterOver == (layer == 1) || b.HasTar && b.TarOver == (layer == 1);
                foreach (var arm in b.Arms) any |= arm.Over == (layer == 1);
                foreach (var iron in b.Irons) any |= iron.Over == (layer == 1);
                foreach (var cord in b.Cords) any |= cord.Over == (layer == 1);
                bool veil = false;
                foreach (var cloth in b.Cloths) if (cloth.Over == (layer == 1)) { any |= !cloth.Screen; veil |= cloth.Screen; }
                if (veil) DrawVeil(ctx, layer == 1, time, keyLight, scene);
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
            cleared = false; Bucket(sharp, baseOf[layer * 3 + 2], full);
            if (!cleared) ClearInterface(ctx, time, scene, straight: false);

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
                if (run.Pipe == FxPipe.Slot && !cleared) { cleared = true; ClearInterface(ctx, time, scene, straight: false); ctx.OMSetBlendState(_over); }      // they come last
                Frame(ctx, time, keyLight, scene, first + run.First, layoutPerTarget);
                ctx.VSSetShader(_vs[pipe]);
                ctx.PSSetShader(_ps[pipe]);
                ctx.DrawInstanced((uint)VertsOf(run.Pipe), (uint)run.Count, 0, 0);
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

    void Frame(ID3D11DeviceContext ctx, float time, Vector3 key, bool scene, int first, float layoutPerTarget, float strength = 1f)
    {
        var b = Batch;
        float fw = b.Frost?.Width ?? 1, fh = b.Frost?.Height ?? 1;
        Vector4* f = stackalloc Vector4[4];
        f[0] = new(b.Screen.X, b.Screen.Y, 1f / b.Screen.X, 1f / b.Screen.Y);
        f[1] = new(time, scene ? 1f : 0f, first, layoutPerTarget);
        f[2] = new(key, strength);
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
        ReleaseFlesh(); ReleaseWorn();
        Drop(ref _softRtv); Drop(ref _softSrv); Drop(ref _soft); Drop(ref _sharpRtv); Drop(ref _sharpSrv); Drop(ref _sharp);
        Drop(ref _outUnderRtv); Drop(ref _outUnderSrv); Drop(ref _outUnder); Drop(ref _outOverRtv); Drop(ref _outOverSrv); Drop(ref _outOver);
        for (int i = 0; i < FxBatch.PastSlots; i++) { Drop(ref _histRtv[i]); Drop(ref _histSrv[i]); Drop(ref _hist[i]); }
        _w = _h = 0;
    }

    void Release()
    {
        ReleaseTargets(); ReleaseScene();
        _casters.Clear(); for (int i = 0; i < _vsCast.Length; i++) Drop(ref _vsCast[i]); Drop(ref _psCast); Drop(ref _shapesSrv); Drop(ref _shapes); Drop(ref _shapeIndex);
        Drop(ref _vsArm); Drop(ref _vsCup); Drop(ref _psArm); Drop(ref _armIndex); Drop(ref _cupIndex); Drop(ref _armCoarse); Drop(ref _cupCoarse); Drop(ref _fleshDataSrv); Drop(ref _fleshData); Drop(ref _nearer); Drop(ref _noDepth);
        for (int i = 0; i < _vsIron.Length; i++) Drop(ref _vsIron[i]);
        for (int i = 0; i < _ironIndex.Length; i++) Drop(ref _ironIndex[i]);
        Drop(ref _psIron); Drop(ref _vsCord); Drop(ref _vsFuzz); Drop(ref _psCord); Drop(ref _vsWorn); Drop(ref _psWorn); Drop(ref _vsCloth); Drop(ref _vsRibbon); Drop(ref _psCloth); Drop(ref _sheetIndex); Drop(ref _stripIndex);
        for (int i = 0; i < _cordIndex.Length; i++) Drop(ref _cordIndex[i]);
        Drop(ref _vsFlood); Drop(ref _psFlood); Drop(ref _vsStream); Drop(ref _psStream); Drop(ref _vsCrown); Drop(ref _psCrown); Drop(ref _vsDroplet); Drop(ref _psDroplet);
        Drop(ref _floodIndex); Drop(ref _streamIndex); Drop(ref _crownIndex); Drop(ref _dropIndex); Drop(ref _waterGridSrv); Drop(ref _waterGrid);
        Drop(ref _vsTar); Drop(ref _psTar); Drop(ref _tarGridSrv); Drop(ref _tarGrid);
        for (int i = 0; i < _vs.Length; i++) { Drop(ref _vs[i]); Drop(ref _ps[i]); }
        Drop(ref _vsFull); Drop(ref _psSoftUp); Drop(ref _psBlit); Drop(ref _psCompose); Drop(ref _psSnapshot); Drop(ref _psClear); Drop(ref _less); Drop(ref _lessAlpha);
        _depth?.Dispose(); _depth = null; _depthSrv = null; _probe?.Dispose(); _probe = null;
        Drop(ref _worldCb);
        Drop(ref _cb); Drop(ref _wrap); Drop(ref _clamp); Drop(ref _over); Drop(ref _straight); Drop(ref _opaque); Drop(ref _raster);
        Drop(ref _instSrv); Drop(ref _inst); Drop(ref _noiseSrv); Drop(ref _noise); Drop(ref _frostSrv); Drop(ref _frostTex); _frostBaked = null;
        for (int i = 0; i < _timers.Length; i++) { _timers[i].disjoint?.Dispose(); _timers[i].start?.Dispose(); _timers[i].end?.Dispose(); _timers[i] = default; }
        Drop(ref _deferred); _immediate = null; Drop(ref _device);
    }

    public void Dispose() => Release();
}
