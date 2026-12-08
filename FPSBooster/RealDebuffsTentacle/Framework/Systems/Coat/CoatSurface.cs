// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Systems/Coat/CoatSurface.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
namespace RealDebuffs.Effects.Framework;

/// One chart point: position, orientation, and screen directions of rising U/V scaled by each 3D step; flow reads their Y as slope.
public struct CoatSurfaceSample
{
    public Vector2 Pos, Du, Dv, Anchor;  // Anchor: where a drop hangs from if one forms here
    public Vector3 Normal;  // the host's shading normal (z toward the viewer)
    public float Side, GravityDown, Radius;  // painter key -1 back..+1 front; how squarely the exposed downhill edge faces down (0 inside); host half-thickness
    public float Z;  // depth of Pos toward the viewer, px (0 on a flat host); with Normal and Radius it fixes the host's axis, which contact is judged on
    public bool Visible, Holds;  // on screen; the host can hold matter here
    public float Slick;  // 0..1, 0 if none: how badly the surface holds liquid (1 = none sticks); supply scales by 1 - Slick, so substrate stays bare where high
    public float Pool;  // -1..1, 0 if none: +1 a groove, -1 a ridge; liquid settles thicker where higher, by the matter's PoolDepth in holds per unit
    public float Source;  // >= 0, only where Sourced: how strongly liquid wells up here against the rest of the chart (0 = none); only ratios matter, total supply stays an even spread's
}

public enum CoatEdge : byte { UStart, UEnd, VStart, VEnd }  // a chart's four sides: the first and last row, the first and last sector

/// A chart side that may touch another's: the host proposes, the coat accepts only on real contact; a Seam is one surface cut in two.
public struct CoatContact { public CoatEdge Edge, OtherEdge; public int OtherId; public bool Seam; }

/// A patch of host surface the coat lies on: U along it (rows), V around or across (sectors), filled by hosts from the geometry they draw.
public sealed class CoatChart
{
    public int ChartId, UCells, VSectors, Live;  // stable id (host-assigned, 1+; 0 is a whole-strand tube); sizes; rows laid this frame
    public bool SeamU, SeamV;  // a ring along U (closed strand); around V (a tube)
    public float Ds;  // mean row length along U
    public float SupplyScale = 1f;  // share of a strand's per-length supply this surface takes when it covers a stretch of strand twice or partly
    public bool Sourced;  // supply map: each sample's Source (written for every cell, every frame) says where liquid wells up; cells with none get none
    public float[] UPos = [], UStep = [];  // per row: arc position and length of the row's cell, px
    public float[] VAngle = [], VStep = [];  // per sector: angle across the host, width of the sector, px
    public CoatSurfaceSample[] S = [];  // UCells * VSectors, row-major: [u * VSectors + v]
    public Vector2 TipP, TipT, HeadP, HeadT;  // a strand's two ends (tubes only): either can be the low one
    public const int MaxContacts = 6;
    public readonly CoatContact[] Contacts = new CoatContact[MaxContacts];
    public int ContactCount;

    /// Proposes that this chart's side touches another chart's; false if the chart has no room for more.
    public bool AddContact(CoatEdge mine, int otherId, CoatEdge theirs, bool seam)
    {
        if (ContactCount >= MaxContacts) return false;
        Contacts[ContactCount++] = new() { Edge = mine, OtherId = otherId, OtherEdge = theirs, Seam = seam };
        return true;
    }

    internal void Begin(int id, int u, int v)
    {
        ChartId = id; UCells = u; VSectors = v; Live = u; SeamU = SeamV = Sourced = false; SupplyScale = 1f; ContactCount = 0;
        if (UPos.Length < u) { UPos = new float[u]; UStep = new float[u]; }
        if (VAngle.Length < v) { VAngle = new float[v]; VStep = new float[v]; }
        if (S.Length < u * v) S = new CoatSurfaceSample[u * v];
    }
}

/// A reusable list of this frame's charts for one stroke: the provider requests and fills them; nothing allocates once warm.
public sealed class CoatCharts
{
    readonly List<CoatChart> _pool = new();
    int _n;
    public int Count => _n;
    public CoatChart this[int i] => _pool[i];
    public int CellsLeft, Share;  // cells the frame may still spend; and this stroke's fair share of the budget: a provider coarsens before it skips
    public int Skipped;  // charts a provider left out for want of cells (diagnostic)

    internal void Clear() { _n = 0; }

    /// A chart of u x v cells, or null if there is no room for it this frame.
    public CoatChart? Add(int chartId, int u, int v)
    {
        if (u * v > CellsLeft) { Skipped++; return null; }
        CellsLeft -= u * v;
        if (_n == _pool.Count) _pool.Add(new());
        var c = _pool[_n++];
        c.Begin(chartId, u, v);
        return c;
    }
}

public readonly struct CoatBuildContext
{
    public readonly Vector2 Screen;
    public readonly float ShortSide, Px, Time;
    public readonly float Viscosity;  // the liquid's, 0 water to 1 slime; 0 for matter that is not a liquid
    public CoatBuildContext(Vector2 screen, float shortSide, float px, float time, float viscosity = 0f) { Screen = screen; ShortSide = shortSide; Px = px; Time = time; Viscosity = viscosity; }
}

/// A stroke material that lays its coat on the geometry it draws; without it a stroke is coated as a tube along its path.
public interface ICoatSurfaceProvider : IStrokeMaterial
{
    /// True if this host builds charts for that matter (others fall back to the tube).
    bool Charts(CoatMatter matter);

    /// Once a frame, before the host draws: fills the charts from the host's own geometry snapshot.
    void BuildCoatSurfaces(in StrokePrimitive stroke, in CoatBuildContext ctx, CoatCharts charts);
}

/// The fallback chart (one sector round the strand, cut from the path's raw samples) and the setup steps hosts share for tube charts.
internal static class TubeChart
{
    internal const int MaxU = 192;

    /// Row count for a tube chart: want, unless last frame's count (kept per seed in memo) is within a fifth and still fits cap.
    internal static int HoldRows(Dictionary<int, int> memo, int seed, int want, int cap)
    {
        memo.TryGetValue(seed, out int last);
        int rows = last >= 2 && last <= cap && want <= last * 5 / 4 && want >= last * 4 / 5 ? last : want;
        if (memo.Count > 64) memo.Clear();
        memo[seed] = rows;
        return rows;
    }

    /// Row steps from UPos by centred differences (a closed chart wraps by total), Ds as their mean; returns the summed length.
    internal static float FillSteps(CoatChart ch, int rows, bool closed, float total)
    {
        float len = 0f;
        for (int r = 0; r < rows; r++)
        {
            float prev = r > 0 ? ch.UPos[r - 1] : (closed ? ch.UPos[rows - 1] - total : ch.UPos[0]);
            float next = r < rows - 1 ? ch.UPos[r + 1] : (closed ? ch.UPos[0] + total : ch.UPos[r]);
            ch.UStep[r] = 0.5f * (next - prev); len += ch.UStep[r];
        }
        ch.Ds = len / rows;
        return len;
    }

    /// Sectors evenly round a tube of the given radius.
    internal static void FillSectors(CoatChart ch, int sectors, float radius)
    {
        for (int v = 0; v < sectors; v++) { ch.VAngle[v] = Tau * v / sectors; ch.VStep[v] = radius * Tau / sectors; }
    }

    /// Lays one chart along the path: even arc-step rows with ends, tangent and side; prevU stops the row count flickering.
    internal static void Build(CoatChart ch, in StrokePrimitive s, IStrokeMaterial? mat, in CoatBuildContext ctx)
    {
        var path = s.Path;
        float len = path.Length, px = ctx.Px;
        int want = Math.Clamp((int)(len / (10f * px)), 10, MaxU), prev = ch.UCells;
        int n = prev == 0 || (want <= prev * 5 / 4 && want >= prev * 4 / 5) ? (prev == 0 ? want : prev) : want;
        ch.Begin(0, n, 1);
        ch.SeamU = s.Closed;
        float ds = len / n;
        ch.Ds = ds;
        float vis = len * s.Reveal;
        int live = Math.Clamp((int)(vis / ds + 0.5f), 0, n);
        ch.Live = live;
        ch.VAngle[0] = 0f; ch.VStep[0] = 1f;

        for (int i = 0; i < n; i++) { ch.UPos[i] = (i + 0.5f) * ds; ch.UStep[i] = ds; }
        for (int i = 0; i < live; i++)
        {
            ref var c = ref ch.S[i];
            path.SampleAtArc((i + 0.5f) * ds, out c.Pos, out c.Du);
        }

        Vector2 prevSide = default;
        for (int i = 0; i < live; i++)
        {
            ref var c = ref ch.S[i];
            Vector2 n2 = new(-c.Du.Y, c.Du.X);
            if (i == 0 ? n2.Y < 0f : Vector2.Dot(n2, prevSide) < 0f) n2 = -n2;  // a side that never flips along the strand, so strips never twist
            c.Dv = prevSide = n2;
            Vector2 under = n2.Y >= 0f ? n2 : -n2;  // the underside faces the floor
            c.Normal = new(under.X, under.Y, 0f);
            c.GravityDown = Abs(n2.Y);
            c.Radius = mat?.RadiusAt(in s, (i + 0.5f) * ds, ctx.ShortSide) ?? Max(1f, s.WidthHint * 0.5f);
            float m = c.Radius + 20f * px;
            c.Holds = mat?.CanDripAt(in s, (i + 0.5f) * ds, ctx.ShortSide) ?? true;
            c.Visible = ctx.Screen.X <= 0f || (c.Pos.X > -m && c.Pos.X < ctx.Screen.X + m && c.Pos.Y > -m && c.Pos.Y < ctx.Screen.Y + m);
            c.Anchor = c.Pos + under * (c.Radius * 0.78f);
        }
        path.SampleAtArc(vis, out ch.TipP, out ch.TipT);
        path.SampleAtArc(0f, out ch.HeadP, out ch.HeadT);
    }
}

/// One band of film along a coat: where it lies across the strand and what colour each point is.
internal interface IBand
{
    /// For cell i: side (+1 underside, -1 upper), where the band starts and ends in px from the strand's centre, and how strongly it shows (0..1).
    float Extent(Coat c, int i, out float uIn, out float uOut, out float sign);

    /// Colour at x across the band (-1 inner edge .. 1 outer edge); dir is the screen direction of the side.
    uint Color(Coat c, int i, float x, Vector2 dir, float show);

    /// True for a band that spans the strand: it takes the side that varies smoothly, not the underside.
    bool Continuous => false;
}

internal static class CoatDraw
{
    const int Cols = 7;
    internal static readonly MeshBuilder Mb = new();

    /// Lays a band of vertices along the cells and stitches them into one lit strip.
    public static void Band<T>(ImDrawListPtr dl, Coat c, ref T band, in MaterialContext ctx) where T : struct, IBand
    {
        int n = c.Live;
        if (n < 2) return;
        bool wrap = c.Closed && n == c.N;
        Span<Vector2> sp = stackalloc Vector2[TubeChart.MaxU], ssd = stackalloc Vector2[TubeChart.MaxU], snm = stackalloc Vector2[TubeChart.MaxU];
        Interpolate(c, n, wrap, sp, ssd, snm);
        Mb.Reserve(n * Cols, (n + 1) * Cols * 6);
        int first = Mb.Vertices;
        for (int i = 0; i < n; i++)
        {
            float show = band.Extent(c, i, out float uIn, out float uOut, out float sign);
            Vector2 d = (band.Continuous ? ssd[i] : snm[i]) * sign;
            for (int j = 0; j < Cols; j++)
            {
                float x = -1f + 2f * j / (Cols - 1);
                Mb.VertexReserved(sp[i] + d * (uIn + (uOut - uIn) * (x + 1f) * 0.5f), band.Color(c, i, x, d, show));
            }
        }
        Mb.StitchGrid(first, n, Cols);
        if (wrap)
            for (int j = 0; j + 1 < Cols; j++)
                Mb.QuadReserved(first + (n - 1) * Cols + j, first + (n - 1) * Cols + j + 1, first + j, first + j + 1);
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));
    }

    /// Smooths the drawn strand (positions, then side and underside) so bands don't show polyline corners; the simulation keeps the host's samples.
    internal static void Interpolate(Coat c, int n, bool wrap, Span<Vector2> p, Span<Vector2> sd, Span<Vector2> nm)
    {
        for (int i = 0; i < n; i++) p[i] = c.P[i];
        if (n >= 3)
        {
            Span<Vector2> tmp = stackalloc Vector2[TubeChart.MaxU];
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    int a = i > 0 ? i - 1 : (wrap ? n - 1 : 0), b = i < n - 1 ? i + 1 : (wrap ? 0 : n - 1);
                    tmp[i] = (p[a] + 2f * p[i] + p[b]) * 0.25f;
                }
                if (!wrap) { tmp[0] = p[0]; tmp[n - 1] = p[n - 1]; }
                for (int i = 0; i < n; i++) p[i] = tmp[i];
            }
        }
        Vector2 prev = default;
        for (int i = 0; i < n; i++)
        {
            Vector2 t = c.T[i];
            if (n >= 3)
            {
                int a = i > 0 ? i - 1 : (wrap ? n - 1 : 0), b = i < n - 1 ? i + 1 : (wrap ? 0 : n - 1);
                Vector2 dd = p[b] - p[a];
                if (dd.LengthSquared() > 1e-6f) t = Vector2.Normalize(dd);
            }
            Vector2 s = new(-t.Y, t.X);
            if (i == 0 ? s.Y < 0f : Vector2.Dot(s, prev) < 0f) s = -s;  // a side that never flips along the strand, so strips never twist
            sd[i] = prev = s;
            nm[i] = s.Y >= 0f ? s : -s;
        }
    }

    /// A lit colour and opacity as a vertex colour, recoloured when the effect carries a colour override.
    public static uint Pack(Vector3 rgb, float alpha)
    {
        float dye = ColorOverrideChroma;
        if (dye > 0f) rgb = BoostSaturation(rgb, dye, SoftDye);
        return Tint(DrawHelpers.Pack(rgb), alpha, ColorOverrideActive);
    }

    /// 1 across the middle of a band falling to `edge` at its sides.
    public static float Soft(float x, float edge)
    {
        float x2 = x * x;
        return Lerp(1f, edge, x2 * x2);
    }

    /// Film thickness per cell (mass over area) into thick, whose length is the cell count; returns the thickest.
    internal static float FilmThickness(Coat coat, Span<float> thick)
    {
        float max = 0f;
        for (int c = 0; c < thick.Length; c++) { thick[c] = coat.M[c] / coat.A[c]; max = Max(max, thick[c]); }
        return max;
    }

    /// The chart rows (ra, rb) a cross-section at arc lies between, and how far along (t, 0..1); rr only moves forward. A closed chart's last span wraps to row 0.
    internal static void RowsAround(ReadOnlySpan<float> rowArc, ref int rr, float arc, bool closed, float total, out int ra, out int rb, out float t)
    {
        int R = rowArc.Length;
        while (rr < R - 2 && arc > rowArc[rr + 1]) rr++;
        ra = rr; rb = rr + 1;
        float span = rowArc[rb] - rowArc[ra];
        t = span > 1e-4f ? Saturate((arc - rowArc[ra]) / span) : 0f;
        if (closed && arc > rowArc[R - 1])
        {
            ra = R - 1; rb = 0;
            span = rowArc[0] + total - rowArc[R - 1];
            t = span > 1e-4f ? Saturate((arc - rowArc[R - 1]) / span) : 0f;
        }
    }

    /// The strand row the chart's r-th of `rows` rows sits on, among `bodyRows` distinct body rows.
    internal static int PickRow(int r, int rows, int bodyRows, bool closed)
        => closed ? (int)((long)r * bodyRows / rows) : (rows == 1 ? 0 : (int)Round(r * (bodyRows - 1f) / (rows - 1f)));

    /// Du, Dv and GravityDown of every cell of a tube chart whose positions, normals and depths are set. Du and Dv are the screen direction of rising U and V scaled by the true 3D step, so flow sees the true slope (0 at the silhouette). A drop hangs where the surface faces down; an open strand's end that points down is the chart's downhill edge. axis: each row's screen tangent, for rows whose neighbours coincide.
    internal static void Slopes(CoatChart ch, int R, int V, bool closed, ReadOnlySpan<Vector2> axis)
    {
        for (int r = 0; r < R; r++)
            for (int v = 0; v < V; v++)
            {
                ref var q = ref ch.S[r * V + v];
                int rp = r > 0 ? r - 1 : (closed ? R - 1 : r), rn = r < R - 1 ? r + 1 : (closed ? 0 : r);
                int vp = v > 0 ? v - 1 : V - 1, vn = v < V - 1 ? v + 1 : 0;
                q.Du = Slope(in ch.S[rp * V + v], in ch.S[rn * V + v], axis[r]);
                q.Dv = Slope(in ch.S[r * V + vp], in ch.S[r * V + vn], default);

                float best = Max(0f, q.Normal.Y);
                if (!closed) { if (r == 0 && -q.Du.Y > best) best = -q.Du.Y; if (r == R - 1 && q.Du.Y > best) best = q.Du.Y; }
                q.GravityDown = best;
            }
    }

    static Vector2 Slope(in CoatSurfaceSample a, in CoatSurfaceSample b, Vector2 fallback)
    {
        Vector2 d = b.Pos - a.Pos;
        float dz = b.Z - a.Z, len = Sqrt(d.X * d.X + d.Y * d.Y + dz * dz);
        return len > 1e-4f ? d / len : fallback;
    }
}

/// How well each patch of a host's surface holds liquid: smooth lattice noise in the surface's own coordinates, so a patch moves with it.
internal static class CoatAdhesion
{
    /// How far a patch's adhesion tips the film's levelling, in the host's groove units (a rope groove is 1): liquid drains from poor patches into good ones.
    const float PoolSwing = 1.6f;

    /// The levelling potential for adhesion a (0..1): the worst and best patches swing it by +-PoolSwing, times scale for a surface that clumps liquid more.
    internal static float Potential(float a, float scale = 1f) => PoolSwing * scale * Math.Clamp((a - 0.5f) * 2.4f, -1f, 1f);

    /// How much of the liquid arriving here the surface refuses, for adhesion a: the worst third takes little.
    internal static float Slick(float a) => Smooth((0.42f - a) / 0.22f);

    /// The adhesion (0..1) of every cell (row-major, rows x v.Length). u: each row's distance along the surface, ascending; patchU: px per lattice cell along it. v: each column's place across, in lattice cells; wrap: the lattice's period across (0 = none; v must be >= 0).
    internal static void Field(int seed, ReadOnlySpan<float> u, float patchU, ReadOnlySpan<float> v, int wrap, Span<float> field)
    {
        int cols = v.Length;
        float vmax = 0f;
        for (int k = 0; k < cols; k++) vmax = Max(vmax, v[k]);
        int nj = wrap > 0 ? wrap : (int)vmax + 2;
        Span<float> lat = stackalloc float[2 * nj], fv = stackalloc float[cols];  // lattice values at column i (0..nj-1) and i + 1 (nj..2nj-1)
        for (int k = 0; k < cols; k++) fv[k] = Smooth(v[k] - (int)v[k]);
        int cached = int.MinValue;
        for (int r = 0; r < u.Length; r++)
        {
            float x = u[r] / patchU;
            int i = (int)Floor(x);
            if (i != cached)
            {
                if (i == cached + 1) for (int j = 0; j < nj; j++) lat[j] = lat[nj + j];
                else for (int j = 0; j < nj; j++) lat[j] = Hash01(seed * 3 + 211 + i * 73 + j * 1013);
                for (int j = 0; j < nj; j++) lat[nj + j] = Hash01(seed * 3 + 211 + (i + 1) * 73 + j * 1013);
                cached = i;
            }
            float fu = Smooth(x - i);
            for (int k = 0; k < cols; k++)
            {
                int j = (int)v[k], j1 = wrap > 0 ? (j + 1) % wrap : j + 1;
                field[r * cols + k] = Lerp(Lerp(lat[j], lat[nj + j], fu), Lerp(lat[j1], lat[nj + j1], fu), fv[k]);
            }
        }
    }
}
