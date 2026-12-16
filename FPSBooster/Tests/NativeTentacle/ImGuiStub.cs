// Copied unchanged from the RealDebuffs workpack (harness/ImGuiStub.cs): a software ImGui draw list and rasteriser, so the
// vendored renderer can be run and photographed headless. Changes: the using lines below, and ImDrawListPtr / ImGui are marked
// partial so LabStubs.cs can add the calls TentacleLab makes.
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Numerics;
using RealDebuffs.Effects; using RealDebuffs.Effects.Framework; using RealDebuffs.Effects.Framework.Materials;
using static System.MathF; using static RealDebuffs.Effects.Framework.DrawHelpers;
using System.Runtime.InteropServices;
namespace Dalamud.Bindings.ImGui;

[StructLayout(LayoutKind.Sequential)]
public struct ImDrawVert { public Vector2 Pos; public Vector2 Uv; public uint Col; }

public unsafe struct ImDrawList
{
    public ImDrawVert* VtxWritePtr;
    public ushort* IdxWritePtr;
    public uint VtxCurrentIdx;
}

public unsafe partial struct ImDrawListPtr
{
    public ImDrawList* Handle;
    public ImDrawListPtr(ImDrawList* h) { Handle = h; }
    public void PrimReserve(int idxCount, int vtxCount) { StubDrawList.MeshReserves++; StubDrawList.MeshVtx += vtxCount; StubDrawList.MeshIdx += idxCount; StubDrawList.Reserve(Handle, idxCount, vtxCount); }

    // The primitives below are no-ops in the original stub, which silently hid the vignette and every
    // particle that draws a pip with AddCircleFilled. They are tessellated into the same triangle stream
    // the mesh path uses (no anti-aliasing), so the harness shows what ImGui would.
    public void AddLine(Vector2 a, Vector2 b, uint c, float t = 1f)
    {
        Vector2 d = b - a; float l = d.Length(); if (l < 1e-4f) return;
        Vector2 n = new Vector2(-d.Y, d.X) / l * (Max(1f, t) * 0.5f);
        StubDrawList.Quad(Handle, a + n, c, b + n, c, b - n, c, a - n, c);
    }
    public void AddCircleFilled(Vector2 p, float r, uint c, int segs = 0)
    {
        if (r <= 0f) return;
        int n = segs > 2 ? segs : Math.Clamp((int)(r * 1.6f) + 10, 12, 72);
        Span<ImDrawVert> v = stackalloc ImDrawVert[n + 1];
        Span<ushort> ix = stackalloc ushort[n * 3];
        v[0] = new() { Pos = p, Col = c };
        for (int i = 0; i < n; i++)
        {
            float a = Tau * i / n;
            v[i + 1] = new() { Pos = p + Dir(a) * r, Col = c };
            ix[i * 3] = 0; ix[i * 3 + 1] = (ushort)(i + 1); ix[i * 3 + 2] = (ushort)(i + 1 == n ? 1 : i + 2);
        }
        StubDrawList.Push(Handle, v, ix);
    }
    public void AddRectFilled(Vector2 a, Vector2 b, uint c) => AddRectFilledMultiColor(a, b, c, c, c, c);
    public void AddRectFilledMultiColor(Vector2 a, Vector2 b, uint ul, uint ur, uint br, uint bl) =>
        StubDrawList.Quad(Handle, a, ul, new(b.X, a.Y), ur, b, br, new(a.X, b.Y), bl);
    public void AddConvexPolyFilled(ref Vector2 p, int n, uint c)
    {
        if (n < 3) return;
        Span<ImDrawVert> v = stackalloc ImDrawVert[n];
        Span<ushort> ix = stackalloc ushort[(n - 2) * 3];
        fixed (Vector2* pp = &p) for (int i = 0; i < n; i++) v[i] = new() { Pos = pp[i], Col = c };
        for (int i = 0; i < n - 2; i++) { ix[i * 3] = 0; ix[i * 3 + 1] = (ushort)(i + 1); ix[i * 3 + 2] = (ushort)(i + 2); }
        StubDrawList.Push(Handle, v, ix);
    }
}

public unsafe static class StubDrawList
{
    public static ImDrawVert[] Vtx = new ImDrawVert[4_000_000];
    public static ushort[] Idx = new ushort[12_000_000];
    public static int VtxCount, IdxCount, Reserves;
    public static int MeshVtx, MeshIdx, MeshReserves;  // the PrimReserve path only (MeshDraw); the rest comes from the Add* helpers
    public static List<(int vs, int ix, int vc, int ic)> Batches = new();
    static ImDrawVert* vtxBase; static ushort* idxBase;
    static GCHandle hv, hi;
    public static void Init()
    {
        hv = GCHandle.Alloc(Vtx, GCHandleType.Pinned); hi = GCHandle.Alloc(Idx, GCHandleType.Pinned);
        vtxBase = (ImDrawVert*)hv.AddrOfPinnedObject(); idxBase = (ushort*)hi.AddrOfPinnedObject();
    }
    public static void Reset(ImDrawList* h)
    {
        VtxCount = 0; IdxCount = 0; Reserves = 0; MeshVtx = 0; MeshIdx = 0; MeshReserves = 0; Batches.Clear();
        h->VtxWritePtr = vtxBase; h->IdxWritePtr = idxBase; h->VtxCurrentIdx = 0;
    }
    /// Appends a small batch of triangles (indices local to it) the way the mesh path does.
    public static void Push(ImDrawList* h, ReadOnlySpan<ImDrawVert> v, ReadOnlySpan<ushort> ix)
    {
        Reserve(h, ix.Length, v.Length);
        ImDrawVert* pv = h->VtxWritePtr; ushort* pi = h->IdxWritePtr;
        for (int i = 0; i < v.Length; i++) pv[i] = v[i];
        for (int i = 0; i < ix.Length; i++) pi[i] = ix[i];
        h->VtxWritePtr = pv + v.Length; h->IdxWritePtr = pi + ix.Length; h->VtxCurrentIdx = (uint)v.Length;
    }
    public static void Quad(ImDrawList* h, Vector2 a, uint ca, Vector2 b, uint cb, Vector2 c, uint cc, Vector2 d, uint cd)
    {
        Span<ImDrawVert> v = stackalloc ImDrawVert[4];
        v[0] = new() { Pos = a, Col = ca }; v[1] = new() { Pos = b, Col = cb };
        v[2] = new() { Pos = c, Col = cc }; v[3] = new() { Pos = d, Col = cd };
        ReadOnlySpan<ushort> ix = stackalloc ushort[6] { 0, 1, 2, 0, 2, 3 };
        Push(h, v, ix);
    }
    public static void Reserve(ImDrawList* h, int idx, int vtx)
    {
        // Real ImGui: advances nothing here; callers advance write pointers themselves after writing.
        Reserves++; VtxCount += vtx; IdxCount += idx;
        Batches.Add(((int)(h->VtxWritePtr - vtxBase), (int)(h->IdxWritePtr - idxBase), vtx, idx));
        h->VtxCurrentIdx = 0;   // indices are batch-local, so a 16-bit index never wraps
        // Cheap guard so the stub never overruns.
        if (VtxCount > Vtx.Length - 100000 || IdxCount > Idx.Length - 400000) { Reset(h); Batches.Add((0, 0, vtx, idx)); VtxCount = vtx; IdxCount = idx; }
    }
}

public class ImFontAtlasStub { public Vector2 TexUvScale = new(1f / 512f, 1f / 512f); }
public class ImGuiIOStub { public ImFontAtlasStub Fonts = new(); }
public static partial class ImGui
{
    public static Vector2 GetFontTexUvWhitePixel() => new(0.01f, 0.01f);
    public static ImGuiIOStub GetIO() => new();
}

public static unsafe class Raster
{
    /// A stand-in for the game scene behind the effect. dark = the original; dusk / day / grey stress contrast on lighter scenes.
    static void Backdrop(float[] rgb, int W, int H, int cx, int cy, int cw, int ch, string bg)
    {
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                float u = (cx + x) / (float)W, v = (cy + y) / (float)H;
                float n = 0.5f + 0.5f * Sin((cx + x) * 0.013f) * Sin((cy + y) * 0.017f);
                float r, g, b;
                switch (bg)
                {
                    case "day":
                    {
                        float hz = 0.56f + 0.03f * Sin(u * 9f) + 0.02f * Sin(u * 23f);
                        if (v < hz)
                        {
                            float k = v / hz;
                            r = 0.46f + 0.40f * k; g = 0.64f + 0.26f * k; b = 0.92f + 0.05f * k;
                            float cl = Max(0f, Sin(u * 7f + 1.3f) * Sin(v * 19f + u * 3f) - 0.15f);
                            r += cl * 0.5f; g += cl * 0.5f; b += cl * 0.4f;
                        }
                        else
                        {
                            float k = (v - hz) / (1f - hz);
                            r = 0.40f - 0.18f * k + 0.05f * n; g = 0.50f - 0.20f * k + 0.05f * n; b = 0.30f - 0.14f * k;
                        }
                        break;
                    }
                    case "dusk":
                    {
                        float hz = 0.52f + 0.04f * Sin(u * 6f + 0.7f);
                        if (v < hz) { float k = v / hz; r = 0.16f + 0.40f * k * k; g = 0.20f + 0.22f * k * k; b = 0.34f + 0.12f * k; }
                        else { float k = (v - hz) / (1f - hz); r = 0.16f - 0.08f * k + 0.03f * n; g = 0.15f - 0.07f * k + 0.03f * n; b = 0.14f - 0.06f * k; }
                        break;
                    }
                    case "grey": r = g = b = 0.5f; break;
                    default:
                    {
                        float bb = 0.10f + 0.07f * v + 0.03f * n;
                        r = bb * 0.95f; g = bb; b = bb * 1.1f;
                        break;
                    }
                }
                int i = (y * cw + x) * 3; rgb[i] = r; rgb[i + 1] = g; rgb[i + 2] = b;
            }
    }

    /// The recorded draw list over the backdrop, as rgb floats 0..1 for the crop.
    public static float[] Render(int W, int H, int cx, int cy, int cw, int ch, string bg = "dark")
    {
        float[] rgb = new float[cw * ch * 3];
        Backdrop(rgb, W, H, cx, cy, cw, ch, bg);
        foreach (var (vs, ixs, vc, ic) in StubDrawList.Batches)
        {
            for (int t = 0; t + 2 < ic; t += 3)
            {
                var v0 = StubDrawList.Vtx[vs + StubDrawList.Idx[ixs + t]];
                var v1 = StubDrawList.Vtx[vs + StubDrawList.Idx[ixs + t + 1]];
                var v2 = StubDrawList.Vtx[vs + StubDrawList.Idx[ixs + t + 2]];
                Tri(rgb, cw, ch, cx, cy, v0, v1, v2);
            }
        }
        return rgb;
    }

    public static void Save(string path, int W, int H, int cx, int cy, int cw, int ch, int upscale = 1, string bg = "dark")
    {
        float[] rgb = Render(W, H, cx, cy, cw, ch, bg);
        int ow = cw * upscale, oh = ch * upscale;
        using var fs = File.Create(path);
        var hdr = System.Text.Encoding.ASCII.GetBytes($"P6\n{ow} {oh}\n255\n"); fs.Write(hdr);
        var row = new byte[ow * 3];
        for (int y = 0; y < oh; y++)
        {
            for (int x = 0; x < ow; x++)
            {
                int i = ((y / upscale) * cw + (x / upscale)) * 3;
                for (int k = 0; k < 3; k++) row[x * 3 + k] = (byte)Math.Clamp((int)(rgb[i + k] * 255f + 0.5f), 0, 255);
            }
            fs.Write(row);
        }
    }

    static void Tri(float[] rgb, int cw, int ch, int cx, int cy, ImDrawVert a, ImDrawVert b, ImDrawVert c)
    {
        float ax = a.Pos.X - cx, ay = a.Pos.Y - cy, bx = b.Pos.X - cx, by = b.Pos.Y - cy, qx = c.Pos.X - cx, qy = c.Pos.Y - cy;
        float area = (bx - ax) * (qy - ay) - (by - ay) * (qx - ax);
        if (Abs(area) < 1e-6f) return;
        int x0 = Math.Max(0, (int)Floor(Min(ax, Min(bx, qx)))), x1 = Math.Min(cw - 1, (int)Ceiling(Max(ax, Max(bx, qx))));
        int y0 = Math.Max(0, (int)Floor(Min(ay, Min(by, qy)))), y1 = Math.Min(ch - 1, (int)Ceiling(Max(ay, Max(by, qy))));
        if (x0 > x1 || y0 > y1) return;
        float inv = 1f / area;
        Span<float> ca = stackalloc float[4], cb = stackalloc float[4], cc = stackalloc float[4];
        Unpack(a.Col, ca); Unpack(b.Col, cb); Unpack(c.Col, cc);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float w0 = ((bx - px) * (qy - py) - (by - py) * (qx - px)) * inv;
                float w1 = ((qx - px) * (ay - py) - (qy - py) * (ax - px)) * inv;
                float w2 = 1f - w0 - w1;
                if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                float al = ca[3] * w0 + cb[3] * w1 + cc[3] * w2;
                if (al <= 0f) continue;
                int i = (y * cw + x) * 3;
                for (int k = 0; k < 3; k++)
                {
                    float s = ca[k] * w0 + cb[k] * w1 + cc[k] * w2;
                    rgb[i + k] = rgb[i + k] * (1f - al) + s * al;
                }
            }
    }
    static void Unpack(uint c, Span<float> o) { o[0] = (c & 255) / 255f; o[1] = ((c >> 8) & 255) / 255f; o[2] = ((c >> 16) & 255) / 255f; o[3] = (c >> 24) / 255f; }
}
