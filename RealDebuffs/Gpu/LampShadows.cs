using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RealDebuffs.Gpu;

/// What SunShadows is to the sun, to lamps. Each lamp has a square depth map of its own, drawn anew every frame: a spot one picture, one that shines all round four, in tiles, each with its own camera
/// (RealDebuffs-dev/shadowlab/report_indoors_2026-12-31.txt). The game goes from tile to tile with nothing but a change of viewport, so whoever hooks it calls EndTile before each of those too.
/// Some shine in parallel, as if through a window (report_inn_2026-12-31.txt).
/// A tile into which the game drew nothing still has the camera of the one before bound: it gets nothing of ours either, rather than a shadow in the wrong place.
public sealed unsafe class LampShadows : IDisposable
{
    /// ID3D11DeviceContext::RSSetViewports, by its place in the interface.
    internal const int SetViewportsAt = 44;
    const int Most = 12, Slots = 4, Rows = 22, Out = 5;

    const string Pick = """
        Buffer<float4> All : register(t0); RWBuffer<float4> Cam : register(u0);
        cbuffer Which : register(b0) { uint4 Of[12]; }        // the slots that were bound, how wide the tile is for its height; the slots of the copy before
        float4 At(uint copy, uint slot, uint row) { return All[(copy * 4 + slot) * 22 + row]; }
        bool Camera(uint copy, uint slot, float aspect)
        {
            const float4 last = float4(0, 0, 0, 1); float4 v0 = At(copy, slot, 0), v1 = At(copy, slot, 1), v2 = At(copy, slot, 2);
            if (abs(dot(v0.xyz, v0.xyz) - 1) > 0.01 || abs(dot(v1.xyz, v1.xyz) - 1) > 0.01 || abs(dot(v2.xyz, v2.xyz) - 1) > 0.01) return false;
            [loop] for (uint r = 0; r < 4; r++)
            {
                float4 p = At(copy, slot, 18 + r), have = At(copy, slot, 6 + r), want = p.x * v0 + p.y * v1 + p.z * v2 + p.w * last;
                if (!all(abs(want - have) <= 0.002 * max(1, abs(want)))) return false;
            }
            float x = length(At(copy, slot, 18).xyz), y = length(At(copy, slot, 19).xyz); if (x < 1e-6 || abs(x * aspect / y - 1) > 0.03) return false;      // the player's own is wider than high
            float4 w = At(copy, slot, 21); return all(abs(w - float4(0, 0, -1, 0)) < 0.001) || all(abs(w - last) < 0.001);       // from a point, or in parallel, as through a window
        }
        [numthreads(1, 1, 1)] void CS()
        {
            [loop] for (uint i = 0; i < 12; i++)
            {
                uint4 w = Of[i]; int found = -1;
                [loop] for (uint s = 0; s < 4 && found < 0; s++)
                {
                    if (!(w.x >> s & 1) || !Camera(i + 1, s, asfloat(w.y))) continue;
                    bool old = false;
                    [loop] for (uint t = 0; t < 4 && !old; t++) if (w.z >> t & 1) old = all(At(i + 1, s, 6) == At(i, t, 6)) && all(At(i + 1, s, 7) == At(i, t, 7)) && all(At(i + 1, s, 9) == At(i, t, 9));
                    if (!old) found = int(s);
                }
                [loop] for (uint r = 0; r < 4; r++) Cam[i * 5 + r] = found < 0 ? 0 : At(i + 1, uint(found), 6 + r);
                Cam[i * 5 + 4] = float4(found >= 0, found, 0, 0);
            }
        }
        """;

    sealed class Map
    {
        public ID3D11DepthStencilView View = null!; public ID3D11Buffer Back = null!;
        public bool Pending; public int Asked, Seen; public long At = long.MinValue / 2;
        public readonly int[] AskedTile = new int[Most]; public readonly Dictionary<int, Matrix4x4> Known = [];        // by tile, as the camera was a few frames ago: only to leave out what it cannot see
    }

    readonly ID3D11Device _dev;
    readonly ID3D11DeviceContext _later;
    readonly ID3D11ComputeShader _pick;
    readonly ID3D11Buffer _all, _cams, _which, _where;
    readonly ID3D11ShaderResourceView _allSrv, _camsSrv;
    readonly ID3D11UnorderedAccessView _camsUav;
    readonly ID3D11RasterizerState _raster;
    readonly ID3D11DepthStencilState _less;
    readonly Dictionary<nint, Map> _maps = [];
    readonly ID3D11Buffer[] _bound = new ID3D11Buffer[Slots];
    readonly uint[] _first = new uint[Slots], _many = new uint[Slots], _had = new uint[Most + 1];
    readonly Viewport[] _tiles = new Viewport[Most];
    int _count, _visits, _drawn, _found, _lastVisits, _lastDrawn, _lastFound;
    long _frame;
    bool _entered, _wasWhole;

    public string Status => $"lamps: {_lastVisits} map(s), {_lastFound} tile(s) with a camera, ours in {_lastDrawn}";
    internal ID3D11Buffer Picked => _cams;

    public LampShadows(ID3D11Device device)
    {
        _dev = device; _later = _dev.CreateDeferredContext(); _pick = _dev.CreateComputeShader(GpuRenderer.Compile(Pick, "CS", "cs_5_0"));
        const int all = (Most + 1) * Slots * Rows, cams = Most * Out;
        _all = _dev.CreateBuffer(new BufferDescription(all * 16, BindFlags.ShaderResource)); _allSrv = _dev.CreateShaderResourceView(_all, new ShaderResourceViewDescription(_all, Format.R32G32B32A32_Float, 0, all));
        _cams = _dev.CreateBuffer(new BufferDescription(cams * 16, BindFlags.ShaderResource | BindFlags.UnorderedAccess)); _camsSrv = _dev.CreateShaderResourceView(_cams, new ShaderResourceViewDescription(_cams, Format.R32G32B32A32_Float, 0, cams));
        _camsUav = _dev.CreateUnorderedAccessView(_cams, new UnorderedAccessViewDescription(_cams, Format.R32G32B32A32_Float, 0, cams));
        _which = _dev.CreateBuffer(new BufferDescription(Most * 16, BindFlags.ConstantBuffer)); _where = _dev.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        _raster = _dev.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { DepthClipEnable = true }); _less = _dev.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.LessEqual));
    }

    /// Once a frame, for the status and to forget what was seen long ago.
    public void Next() { _frame++; _wasWhole = false; (_lastVisits, _lastDrawn, _lastFound) = (_visits, _drawn, _found); _visits = _drawn = _found = 0; }

    uint Copy(ID3D11DeviceContext1 ctx, int copy)
    {
        ctx.VSGetConstantBuffers1(0, Slots, _bound, _first, _many); uint had = 0;
        for (int i = 0; i < Slots; i++)
        {
            if (_bound[i] is not { } b) continue;
            uint from = _first[i] * 16;
            if (from + Rows * 16 <= b.Description.ByteWidth && (_many[i] == 0 || _many[i] >= Rows)) { ctx.CopySubresourceRegion(_all, 0, (uint)((copy * Slots + i) * Rows * 16), 0, 0, b, 0, new Box((int)from, 0, 0, (int)from + Rows * 16, 1, 1)); had |= 1u << i; }
            b.Dispose(); _bound[i] = null!;
        }
        return had;
    }

    /// The game is about to turn to a lamp's map.
    public void Enter(ID3D11DeviceContext1 ctx) { _had[0] = Copy(ctx, 0); _count = 0; _entered = true; }

    /// The game is about to change the viewport, or to leave: what it drew last is still bound.
    public void EndTile(ID3D11DeviceContext1 ctx)
    {
        if (!_entered || _count >= Most) return;
        uint views = 1; Viewport v = default; ctx.RSGetViewports(ref views, &v);
        if (views == 0 || v.Width < 8f || v.Height < 8f) return;
        _tiles[_count] = v; _had[_count + 1] = Copy(ctx, _count + 1); _count++;
    }

    /// Draws the casters into each tile of the map the game is leaving. centre, reach: a ball that all of them are in.
    public void Inject(ID3D11DeviceContext ctx, ID3D11Texture2D texture, SunShadows.Casters casters, Vector3 centre, float reach)
    {
        if (!_entered) return;
        _entered = false; if (_count == 0) return;
        if (!_maps.TryGetValue(texture.NativePointer, out var map))
        {
            if (_maps.Count >= 48) Forget();
            var d = texture.Description; if (d.Width != d.Height || d.ArraySize != 1 || d.Format is not (Format.R16_Typeless or Format.D16_UNorm)) return;
            _maps[texture.NativePointer] = map = new() { View = _dev.CreateDepthStencilView(texture, new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, Format.D16_UNorm)), Back = _dev.CreateBuffer(new BufferDescription(Most * Out * 16, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read)) };
        }
        Collect(ctx, map); _visits++; _found += map.Seen;
        // one light can be drawn into two maps, one straight after the other: where each is a single picture, the second's camera is the same and yet its own
        bool whole = _count == 1 && _tiles[0].Width > texture.Description.Width * 0.9f, again = whole && _wasWhole; _wasWhole = whole;
        var l = _later; uint* w = stackalloc uint[Most * 4]; new Span<uint>(w, Most * 4).Clear();
        for (int i = 0; i < _count; i++) { w[i * 4] = _had[i + 1]; *(float*)(w + i * 4 + 1) = _tiles[i].Width / _tiles[i].Height; w[i * 4 + 2] = again ? 0 : _had[i]; }
        l.UpdateSubresource(_which, 0, null, (nint)w, 0, 0);
        l.CSSetShader(_pick); l.CSSetConstantBuffer(0, _which); l.CSSetShaderResource(0, _allSrv); l.CSSetUnorderedAccessView(0, _camsUav); l.Dispatch(1, 1, 1); l.CSSetUnorderedAccessView(0, null!);
        l.IASetPrimitiveTopology(PrimitiveTopology.TriangleList); l.RSSetState(_raster); l.OMSetDepthStencilState(_less); l.OMSetRenderTargets((ID3D11RenderTargetView)null!, map.View); l.VSSetConstantBuffer(2, _where); l.VSSetShaderResource(15, _camsSrv);
        bool fresh = _frame - map.At < 20;
        for (int i = 0; i < _count; i++)
        {
            if (fresh && map.Known.TryGetValue(Tile(_tiles[i]), out var was) && !Sees(was, centre, reach)) continue;
            w[0] = (uint)(i * Out); l.UpdateSubresource(_where, 0, null, (nint)w, 0, 0); l.RSSetViewports([_tiles[i]]); casters(l, 0); _drawn++;
        }
        if (!map.Pending) { l.CopyResource(map.Back, _cams); map.Pending = true; map.Asked = _count; for (int i = 0; i < _count; i++) map.AskedTile[i] = Tile(_tiles[i]); }
        using var list = l.FinishCommandList(false); ctx.ExecuteCommandList(list, true);
    }

    static int Tile(in Viewport v) => (int)MathF.Round(v.X / v.Width) + 16 * (int)MathF.Round(v.Y / v.Height) + (v.X < 2f && v.Y < 2f && v.Width > 1500f ? 4096 : 0);

    void Collect(ID3D11DeviceContext ctx, Map map)
    {
        if (!map.Pending || ctx.Map(map.Back, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource m).Failure) return;
        var rows = new ReadOnlySpan<Vector4>((void*)m.DataPointer, Most * Out); map.Known.Clear(); map.Seen = 0; map.At = _frame; map.Pending = false;
        for (int i = 0; i < map.Asked; i++) if (rows[i * Out + 4].X > 0.5f) { map.Seen++; map.Known[map.AskedTile[i]] = MemoryMarshal.Cast<Vector4, Matrix4x4>(rows.Slice(i * Out, 4))[0]; }
        ctx.Unmap(map.Back, 0);
    }

    /// Whether a ball is at least partly in a camera's sight; its rows are the matrix's for column vectors.
    internal static bool Sees(in Matrix4x4 m, Vector3 p, float r)
    {
        Vector4 x = new(m.M11, m.M12, m.M13, m.M14), y = new(m.M21, m.M22, m.M23, m.M24), z = new(m.M31, m.M32, m.M33, m.M34), w = new(m.M41, m.M42, m.M43, m.M44), at = new(p, 1f);
        bool In(Vector4 plane) => Vector4.Dot(plane, at) >= -r * new Vector3(plane.X, plane.Y, plane.Z).Length();
        return In(w + x) && In(w - x) && In(w + y) && In(w - y) && In(z) && In(w - z);
    }

    void Forget() { foreach (var m in _maps.Values) { m.View.Dispose(); m.Back.Dispose(); } _maps.Clear(); }

    public void Dispose()
    {
        Forget(); _camsUav.Dispose(); _camsSrv.Dispose(); _cams.Dispose(); _allSrv.Dispose(); _all.Dispose(); _which.Dispose(); _where.Dispose(); _raster.Dispose(); _less.Dispose(); _pick.Dispose(); _later.Dispose();
    }
}
