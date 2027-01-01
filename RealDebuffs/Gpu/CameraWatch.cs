using Vortice.Direct3D11;

namespace RealDebuffs.Gpu;

/// Reads back the view-projection the game's own shaders draw its picture with, a few frames late and without ever waiting for it, and tells ImageCamera.
/// Where it is bound changes with whatever was drawn last, so it is looked for in every slot.
public sealed unsafe class CameraWatch(ID3D11Device device) : IDisposable
{
    const int Slots = 14, Waiting = 24, From = 6 * 16, Size = 4 * 16;      // rows 6 to 9 of a camera (SunShadows.Pick)
    readonly (ID3D11Buffer? Back, long Image, uint Had, bool Pending)[] _reads = new (ID3D11Buffer?, long, uint, bool)[Waiting];
    readonly ID3D11Buffer[] _bound = new ID3D11Buffer[Slots];
    readonly uint[] _first = new uint[Slots], _many = new uint[Slots];
    readonly List<Matrix4x4> _found = new(Slots);
    int _next;

    /// While what the game drew into its picture is still bound.
    public void Take(ID3D11DeviceContext1 ctx, long image)
    {
        ref var r = ref _reads[_next];
        if (r.Pending) return;
        r.Back ??= device.CreateBuffer(new BufferDescription(Slots * Size, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        ctx.VSGetConstantBuffers1(0, Slots, _bound, _first, _many);
        r.Had = 0;
        for (int i = 0; i < Slots; i++)
        {
            if (_bound[i] is not { } b) continue;
            uint from = _first[i] * 16 + From;
            if (from + Size <= b.Description.ByteWidth && (_many[i] == 0 || _many[i] * 16 >= From + Size))
            {
                ctx.CopySubresourceRegion(r.Back, 0, (uint)(i * Size), 0, 0, b, 0, new Vortice.Mathematics.Box((int)from, 0, 0, (int)from + Size, 1, 1));
                r.Had |= 1u << i;
            }
            b.Dispose(); _bound[i] = null!;
        }
        if (r.Had == 0) return;
        r.Image = image; r.Pending = true; _next = (_next + 1) % Waiting;
    }

    public void Collect(ID3D11DeviceContext ctx)
    {
        for (int i = 0; i < Waiting; i++)
        {
            ref var r = ref _reads[(_next + i) % Waiting];       // the oldest first
            if (!r.Pending) continue;
            if (ctx.Map(r.Back!, 0, MapMode.Read, MapFlags.DoNotWait, out MappedSubresource m).Failure) return;
            _found.Clear();
            for (int s = 0; s < Slots; s++)
            {
                if ((r.Had >> s & 1) == 0) continue;
                var real = Matrix4x4.Transpose(((Matrix4x4*)m.DataPointer)[s]);
                float way = new Vector3(real.M14, real.M24, real.M34).Length();
                if (way is > 0.99f and < 1.01f) _found.Add(real);       // a perspective: w is the distance along the view
            }
            ctx.Unmap(r.Back!, 0); r.Pending = false;
            if (_found.Count > 0) ImageCamera.Measured(r.Image, _found);
        }
    }

    public void Dispose() { foreach (var r in _reads) r.Back?.Dispose(); }
}
