using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static SkyrimCompass.Gfx;

namespace SkyrimCompass;

// Shared draw + math helpers.
internal static class Gfx
{
    public static Vector2 V(float x, float y) => new(x, y);
    public static uint C(Vector4 v)
    {
        static uint Ch(float f) => (uint)(Math.Clamp(f, 0f, 1f) * 255f + 0.5f);
        return Ch(v.X) | (Ch(v.Y) << 8) | (Ch(v.Z) << 16) | (Ch(v.W) << 24);
    }
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    public static float SmoothStep(float x) => x * x * (3f - 2f * x);
    public static float Frac(float x) => x - MathF.Floor(x);
    // 1 at or below lo, 0 at or above hi, smooth in between.
    public static float FadeOut(float x, float lo, float hi) =>
        x <= lo ? 1f : x >= hi ? 0f : 1f - SmoothStep((x - lo) / (hi - lo));
    public static float Normalize(float a) { a %= 360f; return a < 0f ? a + 360f : a; }

    public static float Delta(float from, float to)
    {
        float d = to - from;
        if (d > 180f) d -= 360f;
        else if (d < -180f) d += 360f;
        return d;
    }

    public static uint WithAlpha(uint col, float mul)
    {
        uint a = (uint)(((col >> 24) & 0xFFu) * Math.Clamp(mul, 0f, 1f));
        return (col & 0x00FFFFFFu) | (a << 24);
    }

    public static uint Brighten(uint col, uint add)
    {
        uint r = Math.Min(255u, (col & 0xFFu) + add);
        uint g = Math.Min(255u, ((col >> 8) & 0xFFu) + add);
        uint b = Math.Min(255u, ((col >> 16) & 0xFFu) + add);
        return (col & 0xFF000000u) | (b << 16) | (g << 8) | r;
    }

    // Below 1 darkens, above 1 moves toward white (which keeps the hue, unlike scaling past full brightness).
    public static uint Shade(uint col, float light)
    {
        float mul = MathF.Min(light, 1f), add = light > 1f ? light - 1f : 0f;
        uint Ch(int shift) { float c = ((col >> shift) & 0xFFu) * mul; return (uint)MathF.Min(255f, c + (255f - c) * add) << shift; }
        return Ch(0) | Ch(8) | Ch(16) | (col & 0xFF000000u);
    }

    public static uint MixColor(uint a, uint b, float t)
    {
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        uint Ch(int shift) => (uint)Lerp((a >> shift) & 0xFFu, (b >> shift) & 0xFFu, t) << shift;
        return Ch(0) | Ch(8) | Ch(16) | Ch(24);
    }

    public static void PushUnclip(ImDrawListPtr dl) => dl.PushClipRect(Vector2.Zero, ImGui.GetIO().DisplaySize, false);
    public static void PopUnclip(ImDrawListPtr dl) => dl.PopClipRect();

    public static float LensEdgeAlpha(float d, float linearHalf, float extHalf)
    {
        float absD = MathF.Abs(d);
        if (absD <= linearHalf) return 1f;
        return 1f - SmoothStep(MathF.Min(1f, (absD - linearHalf) / (extHalf - linearHalf)));
    }

    // Degrees from view center -> pixels from bar center, squeezed toward the edges by lens.
    public static float Project(float d, float halfVis, float halfW, float lens)
    {
        float ext = halfVis * lens;
        float absD = MathF.Min(MathF.Abs(d), ext);
        float u = absD / ext;
        return (d >= 0f ? 1f : -1f) * halfW * (1f - MathF.Pow(1f - u, lens));
    }

    public static bool TryBearing(Vector3 target, Vector3 origin, float heading,
        float maxSq, float extHalf, out float dist, out float delta)
    {
        float dx = target.X - origin.X, dy = target.Y - origin.Y, dz = target.Z - origin.Z;
        float dsq = dx * dx + dy * dy + dz * dz;
        dist = 0f; delta = 0f;
        // Invalid object/camera coordinates otherwise pass both comparisons with NaN and
        // propagate NaN into the draw list. Reject non-finite geometry before projection.
        if (!float.IsFinite(dsq) || !float.IsFinite(heading) || dsq > maxSq || dsq < 0.25f) return false;
        float bearing = Normalize(MathF.Atan2(dx, -dz) * (180f / MathF.PI));
        delta = Delta(heading, bearing);
        if (MathF.Abs(delta) > extHalf) return false;
        dist = MathF.Sqrt(dsq);
        return true;
    }

    public static void DrawDiamond(ImDrawListPtr dl, float cx, float cy, float hw, float hh, uint col) =>
        dl.AddQuadFilled(V(cx, cy - hh), V(cx + hw, cy), V(cx, cy + hh), V(cx - hw, cy), col);

    public static unsafe void Stroke(ImDrawListPtr dl, ReadOnlySpan<Vector2> pts, uint col, float thickness)
    {
        fixed (Vector2* p = pts) dl.AddPolyline(p, pts.Length, col, ImDrawFlags.None, thickness);
    }

    // Uses whatever font is currently pushed. Four diagonal copies already cover every side of a glyph.
    public static void ShadowText(ImDrawListPtr dl, float size, Vector2 pos, uint col, uint shadow, string text)
    {
        var font = ImGui.GetFont();
        dl.AddText(font, size, pos + V(-1f, -1f), shadow, text);
        dl.AddText(font, size, pos + V(1f, -1f), shadow, text);
        dl.AddText(font, size, pos + V(-1f, 1f), shadow, text);
        dl.AddText(font, size, pos + V(1f, 1f), shadow, text);
        dl.AddText(font, size, pos, col, text);
    }

    // Outlined diamond with an inner outline and a center gem; on both sides of the target name.
    public static void DrawGem(ImDrawListPtr dl, float cx, float cy, float hw, float hh, uint edge)
    {
        dl.AddQuad(V(cx, cy - hh), V(cx + hw, cy), V(cx, cy + hh), V(cx - hw, cy), edge, 1.5f);
        const float s = 0.58f;
        dl.AddQuad(V(cx, cy - hh * s), V(cx + hw * s, cy), V(cx, cy + hh * s), V(cx - hw * s, cy), WithAlpha(edge, 0.6f), 1f);
        float g = MathF.Max(1.6f, hw * 0.2f);
        DrawDiamond(dl, cx, cy, g, g * 1.35f, Brighten(edge, 60u));
    }

    public static float PulseIntensity(float t) =>
        (0.75f + 0.25f * MathF.Sin(t * 0.79f)) * (0.92f + 0.08f * MathF.Sin(t * 3.23f + 1.17f));

    // Holds a value briefly after it drops so it can wipe out instead of vanishing.
    public static float UpdateFadeOut(ref float tracked, ref float frozen, ref float start,
        float real, bool trigger, bool extResync, bool resyncIfExceeds, float now, float dur, out float wipe)
    {
        if (start < 0f)
        {
            if (trigger) { frozen = tracked; start = now; }
            else tracked = real;
        }
        if (start >= 0f)
        {
            float elapsed = now - start;
            if (extResync || (resyncIfExceeds && real > frozen) || elapsed >= dur)
            { start = -1f; tracked = real; wipe = 0f; return tracked; }
            wipe = elapsed / dur;
            return frozen;
        }
        wipe = 0f;
        return tracked;
    }
}

// Per-vertex-colored meshes: one draw-list call per shape, with soft edges and gradients that stacked AddLine calls can't give.
internal static unsafe class Mesh
{
    // Reserves a cols x rows grid of connected quads. The caller must fill every vertex (index = col * rows + row)
    // before drawing anything else. Uv is filled in by Set.
    public static Grid Reserve(ImDrawListPtr dl, int cols, int rows)
    {
        int vtx = cols * rows, idx = (cols - 1) * (rows - 1) * 6;
        // Dalamud keeps the white pixel in its own texture; ImGui's shape functions switch to it the same way.
        dl.PushTextureID(ImGui.GetFontTexIdWhitePixel());
        dl.PrimReserve(idx, vtx);
        var h = dl.Handle;
        uint b = h->VtxCurrentIdx;
        ushort* ix = h->IdxWritePtr;
        for (int c = 0; c < cols - 1; c++)
            for (int r = 0; r < rows - 1; r++)
            {
                uint a = b + (uint)(c * rows + r), n = a + (uint)rows;
                *ix++ = (ushort)a; *ix++ = (ushort)n; *ix++ = (ushort)(n + 1);
                *ix++ = (ushort)a; *ix++ = (ushort)(n + 1); *ix++ = (ushort)(a + 1);
            }
        var grid = new Grid(h->VtxWritePtr, vtx, rows, ImGui.GetFontTexUvWhitePixel());
        h->IdxWritePtr = ix;
        h->VtxWritePtr += vtx;
        h->VtxCurrentIdx += (uint)vtx;
        dl.PopTextureID();
        return grid;
    }

    public readonly ref struct Grid(ImDrawVert* vtx, int count, int rows, Vector2 uv)
    {
        private readonly Span<ImDrawVert> _v = new(vtx, count);
        public void Set(int col, int row, Vector2 pos, uint color) =>
            _v[col * rows + row] = new ImDrawVert { Pos = pos, Uv = uv, Col = color };
    }

    // A smooth line with a bright core and a glow that falls off to nothing; colors carry the alpha per point.
    // Points and normals are relative to origin, and flip mirrors them, so one computed curve can be drawn in several places.
    public static void GlowLine(ImDrawListPtr dl, ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<uint> cols,
        Vector2 origin, Vector2 flip, float core, float glow, float glowAlpha, uint coreBoost)
    {
        var g = Reserve(dl, pts.Length, 5);
        for (int i = 0; i < pts.Length; i++)
        {
            Vector2 p = origin + pts[i] * flip, n = normals[i] * flip;
            uint c = cols[i], halo = WithAlpha(c, glowAlpha), none = c & 0x00FFFFFFu;
            g.Set(i, 0, p - n * glow, none);
            g.Set(i, 1, p - n * core, halo);
            g.Set(i, 2, p, Brighten(c, coreBoost));
            g.Set(i, 3, p + n * core, halo);
            g.Set(i, 4, p + n * glow, none);
        }
    }

    // The same curve as a soft black smudge, to keep a glow readable over bright scenery.
    public static void SoftShadow(ImDrawListPtr dl, ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<uint> cols,
        Vector2 origin, Vector2 flip, float radius, float alpha)
    {
        var g = Reserve(dl, pts.Length, 3);
        for (int i = 0; i < pts.Length; i++)
        {
            Vector2 p = origin + pts[i] * flip, n = normals[i] * flip * radius;
            g.Set(i, 0, p - n, 0u);
            g.Set(i, 1, p, WithAlpha(cols[i] & 0xFF000000u, alpha));
            g.Set(i, 2, p + n, 0u);
        }
    }

    public static void Normals(ReadOnlySpan<Vector2> pts, Span<Vector2> normals)
    {
        for (int i = 0; i < pts.Length; i++)
        {
            Vector2 d = pts[Math.Min(i + 1, pts.Length - 1)] - pts[Math.Max(i - 1, 0)];
            float len = d.Length();
            normals[i] = len < 1e-4f ? Vector2.UnitY : new Vector2(-d.Y, d.X) / len;
        }
    }
}
