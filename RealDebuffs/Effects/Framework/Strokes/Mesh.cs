namespace RealDebuffs.Effects.Framework;

/// Flat translucent geometry authored on the CPU: strips, tents, vertex grids, triangles and radial pools, each vertex with its own colour.
/// Clear, add, then Flush into a GPU batch; nothing here touches the ImGui draw list. Everything becomes paint rows (see GpuBatch.Paint).
internal sealed class MeshBuilder
{
    Vector2[] _pos = new Vector2[4096];
    uint[]    _col = new uint[4096];
    int _vn;
    GpuBatch.PaintRow[] _rows = new GpuBatch.PaintRow[4096];
    int _rn;

    /// For one-off shapes built and flushed in the same call.
    public static readonly MeshBuilder Scratch = new();

    /// Vertices so far: the index the next vertex gets.
    public int Vertices => _vn;

    public void Clear() { _vn = 0; _rn = 0; }

    /// Makes room for this many more vertices, so VertexReserved (no capacity test) is safe.
    public void Reserve(int verts, int indices = 0)
    {
        if (_vn + verts <= _pos.Length) return;
        int n = Math.Max(_pos.Length * 2, _vn + verts);
        Array.Resize(ref _pos, n); Array.Resize(ref _col, n);
    }

    public int VertexReserved(Vector2 p, uint color)
    {
        _pos[_vn] = p; _col[_vn] = color;
        return _vn++;
    }

    void Row(Vector2 p, Vector2 d, float half, float skirt, uint c0, uint c1, bool gap)
    {
        if (_rn == _rows.Length) Array.Resize(ref _rows, _rn * 2);
        _rows[_rn++] = new() { P = p, D = d, Half = half, Skirt = skirt, C0 = c0, C1 = c1, Gap = gap };
    }

    void Segment(Vector2 a, uint ca, Vector2 b, uint cb, bool gap)
    {
        Vector2 d = b - a;
        float len = d.Length();
        Row((a + b) * 0.5f, len > 1e-4f ? d / len : Vector2.UnitX, len * 0.5f, 0f, ca, cb, gap);
    }

    /// One triangle of reserved vertices.
    public void TriReserved(int a, int b, int c)
    {
        Segment(_pos[a], _col[a], _pos[b], _col[b], false);
        Segment(_pos[c], _col[c], _pos[c], _col[c], true);
    }

    /// Stitches rows x cols of reserved vertices (row-major from first) into a sheet: one strip between each pair of rows.
    public void StitchGrid(int first, int rows, int cols)
    {
        for (int i = 0; i + 1 < rows; i++)
        {
            int a = first + i * cols, b = a + cols;
            for (int c = 0; c < cols; c++) Segment(_pos[a + c], _col[a + c], _pos[b + c], _col[b + c], c == cols - 1);
        }
    }

    /// A vertex grid given whole, (cols+1) x (rows+1) row-major; cells with no visible corner are skipped by the batch.
    public void Grid(int cols, int rows, ReadOnlySpan<Vector2> pos, ReadOnlySpan<uint> col)
    {
        int stride = cols + 1;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < stride; c++)
            {
                int a = r * stride + c, b = a + stride;
                Segment(pos[a], col[a], pos[b], col[b], c == cols);
            }
    }

    /// Soft-edged strip: a solid core (per-point half-width) fading to transparent over feather px.
    public void Ribbon(ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<float> halfWidth, uint color, float feather)
    {
        if (normals.Length < pts.Length || halfWidth.Length < pts.Length || (color >> 24) == 0) return;
        for (int k = 0; k < pts.Length; k++) Cross(pts[k], normals[k], Max(0f, halfWidth[k]), feather, color, k == pts.Length - 1);
    }

    /// Ribbon with a colour (so an alpha) per point, for light that varies along a strand.
    public void Ribbon(ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<float> halfWidth, ReadOnlySpan<uint> colors, float feather)
    {
        if (normals.Length < pts.Length || halfWidth.Length < pts.Length || colors.Length < pts.Length) return;
        for (int k = 0; k < pts.Length; k++) Cross(pts[k], normals[k], Max(0f, halfWidth[k]), feather, colors[k], k == pts.Length - 1);
    }

    /// No core: the colour on the line, falling linearly to nothing reach px either side.
    public void Tent(ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<float> reach, uint color)
    {
        if (normals.Length < pts.Length || reach.Length < pts.Length || (color >> 24) == 0) return;
        for (int k = 0; k < pts.Length; k++) Cross(pts[k], normals[k], 0f, Max(0f, reach[k]), color, k == pts.Length - 1);
    }

    /// Tent with a colour and a reach per point.
    public void Tent(ReadOnlySpan<Vector2> pts, ReadOnlySpan<Vector2> normals, ReadOnlySpan<float> reach, ReadOnlySpan<uint> colors)
    {
        if (normals.Length < pts.Length || reach.Length < pts.Length || colors.Length < pts.Length) return;
        for (int k = 0; k < pts.Length; k++) Cross(pts[k], normals[k], 0f, Max(0f, reach[k]), colors[k], k == pts.Length - 1);
    }

    // normals may be longer than one (mitres), and stretch the core and the skirt alike
    void Cross(Vector2 p, Vector2 normal, float half, float skirt, uint color, bool gap)
    {
        float len = normal.Length();
        Row(p, len > 1e-4f ? normal / len : Vector2.UnitY, half * len, skirt * len, color, color, gap);
    }

    /// A straight line with a soft edge, as ImGui's AddLine drew it.
    public void Line(Vector2 a, Vector2 b, uint color, float width)
    {
        Vector2 d = Dir(b - a);
        Vector2 n = new(-d.Y, d.X);
        float half = Max(0f, width * 0.5f - 0.5f);
        Row(a, n, half, 1f, color, color, false);
        Row(b, n, half, 1f, color, color, true);
    }

    /// A filled circle with a one-pixel soft edge.
    public void Disc(Vector2 centre, float radius, uint color)
    {
        Span<float> rr = stackalloc float[1] { Max(0f, radius - 0.5f) };
        Span<uint> cc = stackalloc uint[1] { color };
        Radial(centre, color, Math.Clamp((int)radius + 8, 8, 24), rr, cc, 0f, 1f, 0, 0f);
        Span<float> edge = stackalloc float[2] { Max(0f, radius - 0.5f), radius + 0.5f };
        Span<uint> ec = stackalloc uint[2] { color, color & 0x00FFFFFFu };
        Rings(centre, Math.Clamp((int)radius + 8, 8, 24), edge, ec, 0f, 1f, 0, 0f);
    }

    /// Soft radial blob: a centre plus one ring per ringRadius (innermost first); irregular wobbles slices.
    public void Radial(Vector2 centre, uint centreCol, int segs, ReadOnlySpan<float> ringRadius, ReadOnlySpan<uint> ringColor,
                       float rotation, float squashY, int seed, float irregular)
    {
        if (ringRadius.Length < 1 || segs < 3) return;
        for (int j = 0; j <= segs; j++)
            Segment(centre, centreCol, Rim(centre, j % segs, segs, ringRadius[0], rotation, squashY, seed, irregular), ringColor[0], j == segs);
        Rings(centre, segs, ringRadius, ringColor, rotation, squashY, seed, irregular);
    }

    void Rings(Vector2 centre, int segs, ReadOnlySpan<float> ringRadius, ReadOnlySpan<uint> ringColor,
               float rotation, float squashY, int seed, float irregular)
    {
        for (int r = 0; r + 1 < ringRadius.Length; r++)
            for (int j = 0; j <= segs; j++)
                Segment(Rim(centre, j % segs, segs, ringRadius[r], rotation, squashY, seed, irregular), ringColor[r],
                        Rim(centre, j % segs, segs, ringRadius[r + 1], rotation, squashY, seed, irregular), ringColor[r + 1], j == segs);
    }

    static Vector2 Rim(Vector2 centre, int j, int segs, float radius, float rotation, float squashY, int seed, float irregular)
    {
        float wob = 1f + irregular * (Hash01(seed + j * 7919) * 2f - 1f) * 0.5f;
        float a = rotation + Tau * j / segs, r = radius * wob;
        return new(centre.X + Cos(a) * r, centre.Y + Sin(a) * r * squashY);
    }

    /// Hands everything collected to the batch, in the order it was added, and clears. A null or unready batch draws nothing.
    public void Flush(GpuBatch? gpu)
    {
        if (gpu is { Ready: true } && _rn > 1)
        {
            gpu.Paint(_rows.AsSpan(0, _rn));
            gpu.PlaceOnce();
        }
        Clear();
    }

    /// Per-point offset of a polyline: normals scaled by 1/cos(half turn) at bends (clamped).
    public static void MiterNormals(ReadOnlySpan<Vector2> pts, Span<Vector2> normals)
    {
        int n = pts.Length;
        Vector2 last = default;
        bool have = false;
        for (int k = 0; k < n; k++)
        {
            Vector2 d0 = k > 0 ? Dir(pts[k] - pts[k - 1]) : default;
            Vector2 d1 = k + 1 < n ? Dir(pts[k + 1] - pts[k]) : default;
            Vector2 t = d0 + d1;
            float tl = t.Length();
            Vector2 tan;
            if (tl > 1e-4f) tan = t / tl;
            else if (d1 != default) tan = d1;
            else if (d0 != default) tan = d0;
            else { normals[k] = have ? last : default; continue; }

            float miter = 1f;
            if (d0 != default && d1 != default)
            {
                float c = Vector2.Dot(tan, d0);
                miter = c > 0.4f ? 1f / c : 2.5f;
            }
            last = new Vector2(-tan.Y, tan.X) * miter;
            normals[k] = last;
            have = true;
        }
        // A degenerate start has no direction yet; give it the first real one.
        if (have)
        {
            int f = 0;
            while (f < n && normals[f] == default) f++;
            for (int k = 0; k < f && k < n; k++) normals[k] = normals[f];
        }
    }

    static Vector2 Dir(Vector2 d)
    {
        float l2 = d.LengthSquared();
        return l2 > 1e-8f ? d / Sqrt(l2) : default;
    }
}

/// Smooth tangents and a forward-only sampler along a path, for tube materials that lay rows of vertices.
internal sealed class PathRows
{
    /// Fraction up the dome for each end-cap row, tip last. 0 is where the cap meets the body.
    public static readonly float[] DomeT = { 1.0f, 0.95f, 0.80f, 0.50f, 0.0f };

    readonly Vector2[] _tan;

    public PathRows(int maxPoints) => _tan = new Vector2[maxPoints];

    /// Smooth tangent at every path point; rows interpolate them so a coarse path shades without facets.
    public void Prepare(StrandPath path, int pn, bool closed)
    {
        var pts = path.Points;
        Vector2 last = new(0f, -1f);
        for (int i = 0; i < pn; i++)
        {
            Vector2 a = pts[i > 0 ? i - 1 : (closed ? pn - 2 : 0)];
            Vector2 b = pts[i < pn - 1 ? i + 1 : (closed ? 1 : pn - 1)];
            Vector2 d = b - a;
            float len = d.Length();
            if (len > 1e-4f) last = d / len;
            _tan[i] = last;
        }
    }

    /// Position and direction at arc length s, advancing a cursor (s only ever increases).
    public void SampleAt(StrandPath path, int pn, ref int seg, float s, out Vector2 p, out Vector2 t)
    {
        var arc = path.Arc;
        var pts = path.Points;
        while (seg < pn - 2 && arc[seg + 1] < s) seg++;

        float span = arc[seg + 1] - arc[seg];
        float f = span > 1e-5f ? Saturate((s - arc[seg]) / span) : 0f;
        p = Vector2.Lerp(pts[seg], pts[seg + 1], f);

        Vector2 d = Vector2.Lerp(_tan[seg], _tan[seg + 1], f);
        float len = d.Length();
        t = len > 1e-4f ? d / len : _tan[seg];
    }

    /// Shaping of a row on a rounded end: width factor and how far the normal leans along the strand.
    public static void Cap(float endSign, float domeT, out float capW, out float capAxial)
    {
        if (endSign == 0f) { capW = 1f; capAxial = 0f; return; }
        capW = Sqrt(Max(0f, 1f - domeT * domeT));
        capAxial = endSign * domeT;
    }
}
