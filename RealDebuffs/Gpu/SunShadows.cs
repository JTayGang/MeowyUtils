using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace RealDebuffs.Gpu;

/// Puts meshes of ours into the game's own sun shadow maps, so that the game itself casts their shadows: on the ground, on walls, on characters, as soft as its own.
/// The game draws its cascades one under another into one depth texture. Enter is called before the first, EndCascade at the end of each, while everything that drew it is still bound, and Inject when the game
/// leaves the texture, before anything has read it. Which of the bound constants hold the sun's camera changes with whatever was drawn last, and others are left over from before; so all of them are copied, and a
/// compute shader picks the right ones anew for every cascade of every frame. Nothing is waited for, so it cannot lag.
/// No state of the game's is changed: what we draw goes through a command list that puts everything back. Knows nothing of Dalamud or the game's structs. Tried out in RealDebuffs-dev/shadowlab.
public sealed unsafe class SunShadows : IDisposable
{
    const int MostCascades = 8, Slots = 14, Rows = 22, Copies = MostCascades + 1, Out = 5;

    /// Draws the casters into one cascade; targets, viewport, the sun's camera (t15, b2) and the raster and depth states are set.
    public delegate void Casters(ID3D11DeviceContext ctx, int cascade);

    // A camera in the game's constants (22 rows of 26, then last frame's camera laid out the same): 0 view, 3 its inverse, 6 view-projection, 10 its inverse, 14 the projection's inverse, 18 the projection.
    // It is known by its parts agreeing with one another; the sun's by having no perspective; this cascade's by not having been there yet when the one before it ended.
    const string Pick = """
        Buffer<float4> All : register(t0), Last : register(t1); RWBuffer<float4> Sun : register(u0);
        cbuffer Which : register(b0) { uint4 Of[8]; }        // copy, the slots that were bound in it (and << 16 those bound anew since the one before); the copy before that, its slots
        float4 At(uint copy, uint slot, uint row) { return All[(copy * 14 + slot) * 22 + row]; }
        bool Camera(uint copy, uint slot)
        {
            const float4 last = float4(0, 0, 0, 1);
            if (any(abs(At(copy, slot, 9) - last) > 0.0001) || any(abs(At(copy, slot, 21) - last) > 0.0001)) return false;
            float4 v0 = At(copy, slot, 0), v1 = At(copy, slot, 1), v2 = At(copy, slot, 2);
            if (abs(dot(v0.xyz, v0.xyz) - 1) > 0.01 || abs(dot(v1.xyz, v1.xyz) - 1) > 0.01 || abs(dot(v2.xyz, v2.xyz) - 1) > 0.01) return false;
            [loop] for (uint r = 0; r < 3; r++)
            {
                float4 p = At(copy, slot, 18 + r), have = At(copy, slot, 6 + r), want = p.x * v0 + p.y * v1 + p.z * v2 + p.w * last;
                if (dot(have.xyz, have.xyz) < 1e-12 || !all(abs(want - have) <= 0.002 * max(1, abs(want)))) return false;
            }
            return true;
        }
        bool Same(uint copy, uint slot, uint copy2, uint slot2) { return all(At(copy, slot, 6) == At(copy2, slot2, 6)) && all(At(copy, slot, 7) == At(copy2, slot2, 7)) && all(At(copy, slot, 8) == At(copy2, slot2, 8)); }
        bool Kept(uint copy, uint slot, uint i) { return Last[i * 5 + 4].x > 0.5 && all(At(copy, slot, 6) == Last[i * 5]) && all(At(copy, slot, 7) == Last[i * 5 + 1]) && all(At(copy, slot, 8) == Last[i * 5 + 2]); }
        // While nothing moves, last frame's are the same as this one's, and the right one can look old. Then one that was bound anew will do, if no cascade before has it; and failing that last frame's own,
        // if it is there or others have been found, and nothing says that the sun's cameras have moved.
        [numthreads(1, 1, 1)] void CS()
        {
            int found[8]; bool there[8]; bool still = true; uint some = 0, i, r;
            [loop] for (i = 0; i < 8; i++)
            {
                uint4 w = Of[i]; found[i] = -1; there[i] = false; int anew = -1;
                [loop] for (uint s = 0; s < 14 && found[i] < 0; s++)
                {
                    if (!(w.y >> s & 1) || !Camera(w.x, s)) continue;
                    bool old = false;
                    [loop] for (uint t = 0; t < 14 && !old; t++)
                        if (w.w >> t & 1) old = Same(w.x, s, w.z, t);
                    if (!old) { found[i] = int(s); continue; }
                    if (Kept(w.x, s, i)) there[i] = true;
                    if (!(w.y >> (s + 16) & 1)) continue;
                    bool taken = false;
                    [loop] for (uint e = 0; e < i && !taken; e++) if (found[e] >= 0) taken = Same(w.x, s, Of[e].x, uint(found[e]));
                    if (!taken) anew = int(s);
                }
                if (found[i] < 0) found[i] = anew;
                if (found[i] < 0) continue;
                some++;
                [loop] for (uint q = 0; q < 3; q++) if (any(abs(At(w.x, uint(found[i]), 6 + q) - Last[i * 5 + q]) > 0.0001)) still = false;
            }
            [loop] for (i = 0; i < 8; i++)
            {
                bool keep = found[i] < 0 && (Of[i].y == 0 || still && (some > 0 || there[i]));
                [loop] for (r = 0; r < 4; r++) Sun[i * 5 + r] = keep ? Last[i * 5 + r] : found[i] < 0 ? 0 : At(Of[i].x, uint(found[i]), 6 + r);
                Sun[i * 5 + 4] = keep ? Last[i * 5 + 4] : float4(found[i] >= 0, found[i], 0, 0);
            }
        }
        """;

    struct Cascade { public Viewport View; public bool Fresh; public uint Bound, BoundBefore; public int Before; }

    readonly ID3D11Device _dev;
    readonly ID3D11DeviceContext _later;
    readonly ID3D11ComputeShader _pick;
    readonly ID3D11Buffer _all, _suns, _before, _back, _which, _where;
    readonly ID3D11ShaderResourceView _allSrv, _sunsSrv, _beforeSrv;
    readonly ID3D11UnorderedAccessView _sunsUav;
    readonly Cascade[] _cascades = new Cascade[MostCascades];
    readonly ID3D11Buffer[] _bound = new ID3D11Buffer[Slots];
    readonly uint[] _first = new uint[Slots], _many = new uint[Slots];
    readonly (nint Buffer, uint First)[] _held = new (nint, uint)[Slots];       // only told apart, never followed
    readonly float[] _seen = new float[MostCascades * Out * 4];
    ID3D11RasterizerState? _raster;
    ID3D11DepthStencilState? _depth;
    ID3D11DepthStencilView? _dsv;
    nint _dsvOf;
    int _last = -1, _asked;
    uint _lastBound, _askedOf;
    bool _entered, _reading;

    /// Of the cascades last looked into (a few frames ago), how many had a sun's camera and how many there were.
    public int Found { get; private set; }
    /// What was picked, five rows a cascade (the viewer's test reads it).
    internal ID3D11Buffer Picked => _suns;
    public string Status { get; private set; } = "looking for the sun's camera";

    public SunShadows(ID3D11Device device)
    {
        _dev = device; _later = _dev.CreateDeferredContext();
        _pick = _dev.CreateComputeShader(GpuRenderer.Compile(Pick, "CS", "cs_5_0"));
        const int all = Copies * Slots * Rows, suns = MostCascades * Out;
        _all = _dev.CreateBuffer(new BufferDescription(all * 16, BindFlags.ShaderResource));
        _allSrv = _dev.CreateShaderResourceView(_all, new ShaderResourceViewDescription(_all, Format.R32G32B32A32_Float, 0, all));
        _suns = _dev.CreateBuffer(new BufferDescription(suns * 16, BindFlags.ShaderResource | BindFlags.UnorderedAccess));
        _sunsSrv = _dev.CreateShaderResourceView(_suns, new ShaderResourceViewDescription(_suns, Format.R32G32B32A32_Float, 0, suns));
        _sunsUav = _dev.CreateUnorderedAccessView(_suns, new UnorderedAccessViewDescription(_suns, Format.R32G32B32A32_Float, 0, suns));
        _before = _dev.CreateBuffer(new BufferDescription(suns * 16, BindFlags.ShaderResource));
        _beforeSrv = _dev.CreateShaderResourceView(_before, new ShaderResourceViewDescription(_before, Format.R32G32B32A32_Float, 0, suns));
        _back = _dev.CreateBuffer(new BufferDescription(suns * 16, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        _which = _dev.CreateBuffer(new BufferDescription(MostCascades * 16, BindFlags.ConstantBuffer));
        _where = _dev.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
    }

    /// Copies the head of every constant buffer the vertex shader has; which slots had one of a camera's size, and << 16 which of them were bound since the last copy.
    uint Copy(ID3D11DeviceContext1 ctx, int copy)
    {
        ctx.VSGetConstantBuffers1(0, Slots, _bound, _first, _many);
        uint had = 0;
        for (int i = 0; i < Slots; i++)
        {
            var was = _held[i]; _held[i] = (_bound[i]?.NativePointer ?? 0, _first[i]);
            if (_bound[i] is not { } b) continue;
            // never past the end of the buffer, whatever was said when it was bound
            uint from = _first[i] * 16;
            if (from + Rows * 16 <= b.Description.ByteWidth && (_many[i] == 0 || _many[i] >= Rows))
            {
                ctx.CopySubresourceRegion(_all, 0, (uint)((copy * Slots + i) * Rows * 16), 0, 0, b, 0, new Box((int)from, 0, 0, (int)from + Rows * 16, 1, 1));
                had |= 1u << i; if (was != _held[i]) had |= 1u << i + 16;
            }
            b.Dispose(); _bound[i] = null!;
        }
        return had;
    }

    /// The game is about to turn to its shadow maps: what is bound now is left over from before.
    public void Enter(ID3D11DeviceContext1 ctx)
    {
        for (int i = 0; i < MostCascades; i++) _cascades[i].Fresh = false;
        _lastBound = Copy(ctx, 0); _last = -1; _entered = true;
    }

    /// The cascade that has just been drawn: which it is, and a copy of the constants its shaders had. Leaves the context as it is. Its number, or -1.
    public int EndCascade(ID3D11DeviceContext1 ctx, int atlasWidth)
    {
        uint views = 1; Viewport v = default; ctx.RSGetViewports(ref views, &v);
        if (!_entered || views == 0 || v.Width <= 1f || v.Height <= 1f || v.Height > v.Width * 1.05f || v.Width > atlasWidth) return -1;      // a clear covers all of it
        int at = (int)MathF.Round(v.Y / v.Height);
        if (at is < 0 or >= MostCascades) return -1;
        if (_raster == null) TakeState(ctx);
        ref var c = ref _cascades[at];
        // one that the game comes back to straight away is still the same
        if (at != _last) { c.Before = _last + 1; c.BoundBefore = _lastBound; }
        c.View = v; c.Fresh = true; c.Bound = _lastBound = Copy(ctx, at + 1); _last = at;
        return at;
    }

    /// Draws the casters into every cascade of this frame that the game drew something into; how many that lately were. atlas: the depth texture.
    public int Inject(ID3D11DeviceContext ctx, ID3D11Texture2D atlas, Casters casters)
    {
        Collect(ctx);
        if (!_entered) return 0;
        _entered = false;
        if (_dsvOf != atlas.NativePointer)
        {
            _dsv?.Dispose(); _dsvOf = 0;
            Format f = atlas.Description.Format switch { Format.R16_Typeless => Format.D16_UNorm, Format.R32_Typeless => Format.D32_Float, Format.R24G8_Typeless => Format.D24_UNorm_S8_UInt, var other => other };
            _dsv = _dev.CreateDepthStencilView(atlas, new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, f)); _dsvOf = atlas.NativePointer;
        }
        var later = _later; int cascades = 0;
        uint* w = stackalloc uint[MostCascades * 4];
        for (int i = 0; i < MostCascades; i++)
        {
            ref var c = ref _cascades[i];
            w[i * 4] = (uint)i + 1; w[i * 4 + 1] = c.Fresh ? c.Bound : 0; w[i * 4 + 2] = (uint)c.Before; w[i * 4 + 3] = c.BoundBefore & 0xFFFF;
            if (c.Fresh) cascades++;
        }
        later.UpdateSubresource(_which, 0, null, (nint)w, 0, 0);
        later.CopyResource(_before, _suns);
        later.CSSetShader(_pick); later.CSSetConstantBuffer(0, _which); later.CSSetShaderResource(0, _allSrv); later.CSSetShaderResource(1, _beforeSrv); later.CSSetUnorderedAccessView(0, _sunsUav);
        later.Dispatch(1, 1, 1);
        later.CSSetUnorderedAccessView(0, null!);
        later.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        later.RSSetState(_raster); later.OMSetDepthStencilState(_depth); later.OMSetRenderTargets((ID3D11RenderTargetView)null!, _dsv!);
        later.VSSetConstantBuffer(2, _where); later.VSSetShaderResource(15, _sunsSrv);
        for (int i = 0; i < MostCascades; i++)
        {
            if (!_cascades[i].Fresh) continue;
            w[0] = (uint)(i * Out); later.UpdateSubresource(_where, 0, null, (nint)w, 0, 0);
            later.RSSetViewports([_cascades[i].View]);
            casters(later, i);
        }
        if (!_reading) { later.CopyResource(_back, _suns); _reading = true; _asked = cascades; _askedOf = 0; for (int i = 0; i < MostCascades; i++) if (_cascades[i].Fresh) _askedOf |= 1u << i; }
        using var list = later.FinishCommandList(false);
        ctx.ExecuteCommandList(list, true);
        return Found;
    }

    /// How many were found some frames ago, once the GPU says; never waits for it.
    void Collect(ID3D11DeviceContext ctx)
    {
        if (!_reading || ctx.Map(_back, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource m).Failure) return;
        new ReadOnlySpan<float>((void*)m.DataPointer, _seen.Length).CopyTo(_seen); ctx.Unmap(_back, 0); _reading = false;
        int found = 0; string slots = "";
        for (int i = 0; i < MostCascades; i++) if ((_askedOf >> i & 1) != 0 && _seen[(i * Out + 4) * 4] > 0.5f) { found++; slots += $" {i}:{_seen[(i * Out + 4) * 4 + 1]:0}"; }
        Found = found; Status = $"the sun's camera in {found} of {_asked} cascades (constants{slots})";
    }

    /// How ours are drawn: both sides of every triangle, compared the way the game compares. Without the game's bias (about 4 cm in the nearest cascade, 13 in the next): that keeps a thing from shading itself,
    /// which ours cannot, as the game never lights them; a rope on the ground would lose its shadow to it. And what is nearer the sun than the cascade begins still casts, instead of being cut off.
    void TakeState(ID3D11DeviceContext ctx)
    {
        ctx.OMGetDepthStencilState(out var ds, out _);
        var func = ds != null && ds.Description.DepthEnable && ds.Description.DepthFunc is ComparisonFunction.Greater or ComparisonFunction.GreaterEqual ? ComparisonFunction.GreaterEqual : ComparisonFunction.LessEqual;
        ds?.Dispose();
        _depth = _dev.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, func));
        _raster = _dev.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { DepthClipEnable = false });
    }

    public void Dispose()
    {
        _dsv?.Dispose(); _raster?.Dispose(); _depth?.Dispose(); _allSrv.Dispose(); _all.Dispose(); _sunsUav.Dispose(); _sunsSrv.Dispose(); _suns.Dispose(); _beforeSrv.Dispose(); _before.Dispose();
        _back.Dispose(); _which.Dispose(); _where.Dispose(); _pick.Dispose(); _later.Dispose();
    }
}
