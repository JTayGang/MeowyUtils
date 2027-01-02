using RealDebuffs.Effects.Framework.Anatomy;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace RealDebuffs.Gpu;

/// How many steps behind the picture's camera the body in it is. The game poses its characters at another moment than it sets its camera, and which step's limbs the picture shows is nowhere to be read; but it can be seen:
/// a limb where the picture has it is as near to the eye a little to its one side as a little to its other, and one that has swung on is not. So while limbs swing across the view, the last few steps' are held
/// against the game's depth, and the one that fits best over many frames is taken. Robes and whatever else hides a limb look the same to all of them and decide nothing.
internal sealed class BodyAge
{
    public const int Ages = 4, Most = Ages * Limbs * Along * 3;
    const int Limbs = 4, Along = 3, Slots = 6;
    const float Miss = 0.12f;
    static readonly (Joint From, Joint To)[] Of = [(Joint.KneeL, Joint.FootL), (Joint.KneeR, Joint.FootR), (Joint.ElbowL, Joint.HandL), (Joint.ElbowR, Joint.HandR)];

    sealed class Look { public Matrix4x4 Back; public Vector3 Eye; public readonly Vector4[] Points = new Vector4[Most]; public readonly bool[] Tells = new bool[Limbs]; public readonly float[] Away = new float[Ages * Limbs * Along]; public bool Out; }
    readonly Look[] _looks = Enumerable.Range(0, Slots).Select(_ => new Look()).ToArray();
    readonly double[] _off = new double[Ages];
    double _weight;
    int _asked = -1, _seen;

    public int Age { get; private set; }
    public string Status => _weight < 1 ? "not measured" : $"{Age} step(s) behind the camera, {_seen} looks, off by {string.Join("/", _off.Select(o => $"{o / _weight * 1000:0.0}"))} mm";

    /// This frame's picture and the body of the steps before its camera's, newest first. Nothing is asked when any is missing or the limbs are still.
    public void Ask(in Matrix4x4 view, Vector3 eye, ReadOnlySpan<BodyPose?> bodies)
    {
        _asked = -1; for (int i = 0; i < Ages; i++) if (bodies[i] == null) return;
        int slot = Array.FindIndex(_looks, l => !l.Out); if (slot < 0 || !Matrix4x4.Invert(view, out var back)) return;
        var look = _looks[slot]; look.Back = back; look.Eye = eye; bool any = false; int n = 0, at = 0; float scale = bodies[0]!.Scale;
        for (int l = 0; l < Limbs; l++)
        {
            Vector3 Mid(BodyPose b) => (b[Of[l].From] + b[Of[l].To] * 2f) / 3f;
            look.Tells[l] = false; Vector3 now = Mid(bodies[0]!), across = Side(bodies[0]!, l, now);
            float step = Abs(Vector3.Dot(Mid(bodies[1]!) - now, across)); any |= look.Tells[l] = step > 0.008f * scale && step < 0.25f;
        }
        if (!any) return;
        for (int a = 0; a < Ages; a++) for (int l = 0; l < Limbs; l++) for (int k = 0; k < Along; k++)
        {
            var b = bodies[a]!; Vector3 p = Vector3.Lerp(b[Of[l].From], b[Of[l].To], 0.35f + 0.22f * k), side = Side(b, l, p) * (0.035f * scale); look.Away[at++] = Vector3.Distance(p, eye);
            for (int s = -1; s <= 1; s++) { var c = Vector4.Transform(new Vector4(p + side * s, 1f), view); look.Points[n++] = c.W > 0.05f ? new(c.X / c.W * 0.5f + 0.5f, 0.5f - c.Y / c.W * 0.5f, 0f, 0f) : new(-1f); }
        }
        _asked = slot;
        Vector3 Side(BodyPose b, int l, Vector3 p) { var c = Vector3.Cross(b[Of[l].To] - b[Of[l].From], p - eye); return c.LengthSquared() > 1e-8f ? Vector3.Normalize(c) : Vector3.UnitY; }
    }

    /// The points whose depth is wanted now (parts of the picture), and the number to answer with; -1: none.
    public int Take(out Vector4[] points) { int slot = _asked; _asked = -1; points = slot < 0 ? [] : _looks[slot].Points; if (slot >= 0) _looks[slot].Out = true; return slot; }

    public void Answer(int slot, ReadOnlySpan<float> depth)
    {
        var look = _looks[slot]; look.Out = false; if (depth.IsEmpty) return; Span<double> off = stackalloc double[Ages]; off.Clear(); int told = 0;
        for (int l = 0; l < Limbs; l++)
        {
            if (!look.Tells[l]) continue;
            // one that no step fits is hidden
            Span<double> each = stackalloc double[Ages]; each.Clear(); double least = double.MaxValue;
            for (int a = 0; a < Ages; a++)
            {
                for (int k = 0; k < Along; k++)
                {
                    int i = (a * Limbs + l) * Along + k; float one = Away(look, depth, i * 3), mid = Away(look, depth, i * 3 + 1), other = Away(look, depth, i * 3 + 2);
                    each[a] += Abs(mid - look.Away[i]) > 0.25f ? Miss : Min(Abs(one - other), Miss);
                }
                each[a] /= Along; least = Math.Min(least, each[a]);
            }
            if (least > Miss * 0.6) continue;
            told++; for (int a = 0; a < Ages; a++) off[a] += each[a];
        }
        if (told == 0) return;
        _seen++; const double keep = 0.99; _weight = _weight * keep + told; int best = 0;
        for (int a = 0; a < Ages; a++) { _off[a] = _off[a] * keep + off[a]; if (_off[a] < _off[best]) best = a; }
        if (_weight > 50 && best != Age && _off[best] < _off[Age] * 0.7 && (_off[Age] - _off[best]) / _weight > 0.003) Age = best;
    }

    static float Away(Look look, ReadOnlySpan<float> depth, int i)
    {
        var p = look.Points[i]; float d = depth[i]; if (p.X < 0f || p.X > 1f || p.Y < 0f || p.Y > 1f || !(d > 0f)) return 1e4f;
        var at = Vector4.Transform(new Vector4(p.X * 2f - 1f, 1f - p.Y * 2f, d, 1f), look.Back); return Vector3.Distance(new Vector3(at.X, at.Y, at.Z) / at.W, look.Eye);
    }
}

/// The character as each of the last steps left them, by the numbers ImageCamera gives the steps; the one that is being made, and not noted yet, is Latest + 1.
internal sealed class BodyTrail
{
    public sealed class Entry { public long Step; public nint Who; public readonly BodyPose Body = new(); public readonly List<Vector4> Loose = new(); public bool HasLoose; public Effects.Framework.Anatomy.WornPose? Worn; public bool HasWorn; }
    const int Kept = 32;
    readonly Entry?[] _entries = new Entry?[Kept];
    readonly BodyPose?[] _lately = new BodyPose?[BodyAge.Ages];

    public Entry Put(long step, nint who, BodyPose body)
    {
        var e = _entries[step % Kept] ??= new();
        e.Step = step; e.Who = who; e.Body.CopyFrom(body); e.Loose.Clear(); e.HasLoose = e.HasWorn = false; return e;
    }

    public Entry? At(long step, nint who) => step > 0 && _entries[step % Kept] is { } e && e.Step == step && e.Who == who ? e : null;

    /// The one that a picture shows whose camera is that step's; null when it was not kept.
    public Entry? Shown(in Matrix4x4 view, Vector3 eye, long step, nint who, BodyAge age)
    {
        for (int a = 0; a < BodyAge.Ages; a++) _lately[a] = At(step - a, who)?.Body;
        age.Ask(view, eye, _lately);
        return At(step - age.Age, who);
    }
}

/// Reads a few points of the game's depth back, some frames after and without waiting.
internal sealed unsafe class DepthProbe : IDisposable
{
    const int Waiting = 6;
    const string Hlsl = """
        cbuffer P : register(b0) { float4 Size; float4 Points[144]; } Texture2D<float> Depth : register(t0); RWBuffer<float> Out : register(u0);
        [numthreads(16, 1, 1)] void CS(uint3 id : SV_DispatchThreadID) { float2 p = Points[id.x].xy; Out[id.x] = any(p < 0) || any(p > 1) ? 0 : Depth.Load(int3(p * Size.xy, 0)); }
        """;
    readonly ID3D11ComputeShader _cs; readonly ID3D11Buffer _points, _out; readonly ID3D11UnorderedAccessView _uav; readonly (ID3D11Buffer Back, int Tag)[] _reads = new (ID3D11Buffer, int)[Waiting]; int _next;

    public DepthProbe(ID3D11Device dev)
    {
        _cs = dev.CreateComputeShader(GpuRenderer.Compile(Hlsl, "CS", "cs_5_0")); _points = dev.CreateBuffer(new BufferDescription((BodyAge.Most + 1) * 16, BindFlags.ConstantBuffer)); _out = dev.CreateBuffer(new BufferDescription(BodyAge.Most * 4, BindFlags.UnorderedAccess | BindFlags.ShaderResource));
        _uav = dev.CreateUnorderedAccessView(_out, new UnorderedAccessViewDescription(_out, Format.R32_Float, 0, BodyAge.Most)); for (int i = 0; i < Waiting; i++) _reads[i] = (dev.CreateBuffer(new BufferDescription(BodyAge.Most * 4, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read)), -1);
    }

    /// ctx: one whose list is executed right away.
    public void Take(ID3D11DeviceContext ctx, BodyAge age, ID3D11ShaderResourceView depth, uint width, uint height)
    {
        if (_reads[_next].Tag >= 0) return; int tag = age.Take(out var points); if (tag < 0) return;
        Vector4* p = stackalloc Vector4[BodyAge.Most + 1]; p[0] = new(width, height, 0f, 0f); points.CopyTo(new Span<Vector4>(p + 1, BodyAge.Most)); ctx.UpdateSubresource(_points, 0, null, (nint)p, 0, 0);
        ctx.CSSetShader(_cs); ctx.CSSetConstantBuffer(0, _points); ctx.CSSetShaderResource(0, depth); ctx.CSSetUnorderedAccessView(0, _uav); ctx.Dispatch(BodyAge.Most / 16, 1, 1); ctx.CSSetUnorderedAccessView(0, null!); ctx.CSSetShaderResource(0, null!);
        ctx.CopyResource(_reads[_next].Back, _out); _reads[_next].Tag = tag; _next = (_next + 1) % Waiting;
    }

    public void Collect(ID3D11DeviceContext immediate, BodyAge age)
    {
        for (int i = 0; i < Waiting; i++)
        {
            ref var r = ref _reads[(_next + i) % Waiting]; if (r.Tag < 0) continue;
            if (immediate.Map(r.Back, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out MappedSubresource m).Failure) return;
            age.Answer(r.Tag, new((void*)m.DataPointer, BodyAge.Most)); immediate.Unmap(r.Back, 0); r.Tag = -1;
        }
    }

    public void Dispose() { foreach (var r in _reads) r.Back.Dispose(); _uav.Dispose(); _out.Dispose(); _points.Dispose(); _cs.Dispose(); }
}
