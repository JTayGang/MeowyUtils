namespace RealDebuffs.Effects.Framework.Materials;

/// Iron chain: oval links rolled about the strand; the GPU draws them as forged iron (Chain.hlsl), the same as stands in the world, or without the Fx layer
/// as plainer lit rings; the coat chart reads the same pose.
public sealed class StrokeChain : IStrokeMaterial, ICoatLayeredHost, ICoatSurfaceProvider
{
    public string Name => "stroke.chain";
    public string[] NaturalLanguageWords { get; } = { "chain", "chains", "links" };

    const float MinLinkFrac = 0.030f, MaxLinkFrac = 0.110f;
    const int MaxLinks = 200;

    // Link proportions as fractions of outer length L: 5 bar-diameters long, 3.4 wide
    const float BarDiameter = 0.200f, Pitch       = 0.600f, HalfAxis    = 0.400f, HalfLateral = 0.240f;
    const float CapCentre   = HalfAxis - HalfLateral;

    internal sealed class RingTable
    {
        public int M;
        public float[] X = null!, Y = null!, NX = null!, NY = null!;
        public float[] Arc = null!, Frac = null!;  // distance along the ring to each station, in link lengths; and as a fraction of the whole half
    }

    internal static readonly RingTable[] Rings = { null!, null!, BuildRing(2), BuildRing(3), BuildRing(4) };

    static RingTable BuildRing(int k)
    {
        int m = 2 * (k + 1);
        var t = new RingTable
        {
            M = m, X = new float[m], Y = new float[m], NX = new float[m], NY = new float[m],
        };

        for (int q = 0; q <= k; q++)
        {
            float phi = q / (float)k * (PI * 0.5f);
            t.X[q] = CapCentre + HalfLateral * Cos(phi);
            t.Y[q] = HalfLateral * Sin(phi);
            t.NX[q] = Cos(phi); t.NY[q] = Sin(phi);

            int j = k + 1 + q;
            float phi2 = PI * 0.5f + q / (float)k * (PI * 0.5f);
            t.X[j] = -CapCentre + HalfLateral * Cos(phi2);
            t.Y[j] = HalfLateral * Sin(phi2);
            t.NX[j] = Cos(phi2); t.NY[j] = Sin(phi2);
        }

        t.Arc = new float[m]; t.Frac = new float[m];
        for (int i = 1; i < m; i++) t.Arc[i] = t.Arc[i - 1] + Sqrt((t.X[i] - t.X[i - 1]) * (t.X[i] - t.X[i - 1]) + (t.Y[i] - t.Y[i - 1]) * (t.Y[i] - t.Y[i - 1]));
        for (int i = 0; i < m; i++) t.Frac[i] = t.Arc[i] / t.Arc[m - 1];
        return t;
    }

    // Column offsets across the bar (-1..1; the first and last entries repeat the edge columns)
    static readonly float[] Cols7   = { -1f, -1f, -0.62f, 0f, 0.62f, 1f, 1f };
    static readonly float[] Cols5   = { -1f, -1f, 0f, 1f, 1f };
    static readonly float[] Cols7Sq = BuildSq(Cols7);
    static readonly float[] Cols5Sq = BuildSq(Cols5);

    static float[] BuildSq(float[] us)
    {
        var r = new float[us.Length];
        for (int i = 0; i < us.Length; i++)
            r[i] = Sqrt(Max(0f, 1f - us[i] * us[i]));
        return r;
    }

    internal struct Link
    {
        public Vector2 C, T, N;
        public float Cos, Sin, Tone, Rust, Alpha;
        public int   Index;
        public bool  Plus, Minus;  // which halves are laid (a far half too thin to read is not)
        public float Arc, Span;  // where along the strand this link sits and how much of it it covers
    }

    /// One chain stroke's geometry at one moment (links, pose, roll, which halves, LOD), built once a frame; packing and charts read it.
    internal sealed class Snapshot
    {
        public readonly Link[] Links = new Link[MaxLinks];
        public StrandPath? Path; public float Time, Reveal, Width;  // what it was built from: a memo, rebuilt if any of these differ
        public bool Built, Valid;
        public int Count, LinkCount, RingK, Tier, Seed;  // Count: links laid; LinkCount: links the strand has, laid or not
        public float[]?[] Adh = [];  // each link half's adhesion by chart cell, kept while the chart's tier and ring stay
        public int AdhKey = -1;
        public float L, Total, Pitch, VisibleLen, Bar, Feather, Depth, Agit;
        public bool Closed, FullyRevealed;
        public float[] Cols = Cols7, ColsSq = Cols7Sq;
        public int Material = GpuMaterials.BlackIron;
    }

    readonly record struct SnapKey(DebuffKind Owner, int Seed, PrimitiveRole Role);
    readonly Dictionary<SnapKey, Snapshot> _snaps = new();
    readonly List<SnapKey> _dead = new();

    Snapshot? Acquire(in StrokePrimitive s, float shortSide, float px, float time, float screenW, float screenH)
    {
        var key = new SnapKey(s.Owner, s.Seed, s.Role);
        if (!_snaps.TryGetValue(key, out var sn))
        {
            if (_snaps.Count >= 32) Prune(time);
            _snaps[key] = sn = new();
        }
        if (!(sn.Built && sn.Time == time && ReferenceEquals(sn.Path, s.Path) && sn.Reveal == s.Reveal && sn.Width == s.WidthHint))
        {
            sn.Built = true; sn.Time = time; sn.Path = s.Path; sn.Reveal = s.Reveal; sn.Width = s.WidthHint;
            sn.Valid = Build(in s, shortSide, px, time, screenW, screenH, sn);
        }
        return sn.Valid ? sn : null;
    }

    void Prune(float time)
    {
        _dead.Clear();
        foreach (var kv in _snaps) if (time - kv.Value.Time > 2f) _dead.Add(kv.Key);
        foreach (var k in _dead) _snaps.Remove(k);
    }

    /// Lays out a strand's links: placement, roll and which halves count; false if there is nothing to draw.
    bool Build(in StrokePrimitive s, float shortSide, float px, float time, float screenW, float screenH, Snapshot sn)
    {
        var path = s.Path;
        if (path.Count < 2) return false;

        float reveal = Saturate(s.Reveal);
        if (reveal <= 0.001f) return false;

        float total = path.Length;
        float L = Math.Clamp(s.WidthHint, shortSide * MinLinkFrac, shortSide * MaxLinkFrac);
        if (total < L) return false;

        float depth = Saturate(s.Depth);
        float agit = Saturate(s.Agitation);
        int seed = s.Seed;

        // Bar width is fixed per chain; the LOD tier and far-half cull both key off it.
        float bar = L * BarDiameter;
        bool smallBar = bar < 9.5f * px;

        float pick = Hash01(seed + 41);
        int material = pick < 0.44f ? GpuMaterials.BlackIron : (pick < 0.76f ? GpuMaterials.WornSteel : GpuMaterials.AgedIron);
        float rustLevel = Pow(Hash01(seed + 42), 1.7f) * 0.85f;
        float twistBase = HashRange(seed + 43, -0.75f, 0.75f);
        float twistAmp  = HashRange(seed + 44, 0.30f, 1.05f);
        float twistFreq = HashRange(seed + 45, 0.55f, 1.15f);

        float pitch = L * Pitch;
        bool closed = s.Closed;
        int count;
        float firstCentre;
        if (closed)
        {
            // Even link count so alternation and seam both close.
            int n = Math.Max(4, 2 * (int)Round(total / (2f * pitch)));
            pitch = total / n;
            count = Math.Min(n, MaxLinks);
            firstCentre = 0f;
        }
        else
        {
            firstCentre = L * 0.5f + (s.FlushStart ? 0f : -2f * pitch);
            float spanEnd = reveal >= 1f ? total + L : total * reveal;
            count = Math.Clamp((int)((spanEnd - firstCentre) / pitch) + 2, 0, MaxLinks);
        }
        if (count <= 0) return false;

        float visibleLen = total * reveal;
        bool fullyRevealed = reveal >= 1f;

        int linkCount = 0;
        float margin = L * 1.2f;
        for (int i = 0; i < count; i++)
        {
            float sc = firstCentre + i * pitch;
            float tipFrac = 1f;
            if (!closed && !fullyRevealed)
            {
                tipFrac = (visibleLen - (sc - L * 0.5f)) / L;
                if (tipFrac <= 0f) break;
                tipFrac = Min(1f, tipFrac);
            }

            Vector2 a = SampleWrapped(path, sc - pitch * 0.5f, total, closed);
            Vector2 b = SampleWrapped(path, sc + pitch * 0.5f, total, closed);
            Vector2 chord = b - a;
            float cl = chord.Length();
            if (cl < 1e-3f) continue;

            Vector2 c = (a + b) * 0.5f;
            if (c.X < -margin || c.Y < -margin || c.X > screenW + margin || c.Y > screenH + margin) continue;

            Vector2 T = chord / cl;
            int idx = i;

            // Twist along the strand + sway + agitation + the quarter-turn interlocking forces.
            float twist = twistBase
                        + twistAmp * Noise.Value(sc / (L * 5.5f) * twistFreq + seed * 0.00137f, 7.3f + time * 0.045f)
                        + 0.16f * Sin(time * 0.55f + s.Phase + sc * 0.0031f)
                        + agit * 0.30f * Sin(time * 21f + idx * 1.9f);
            float roll = twist + ((idx & 1) == 0 ? 0f : PI * 0.5f);

            float cs = Cos(roll), sn2 = Sin(roll);
            int ls = unchecked(seed + idx * 7919);

            ref Link lk = ref sn.Links[linkCount++];
            lk.C = c; lk.T = T; lk.N = new(-T.Y, T.X);
            lk.Cos = cs; lk.Sin = sn2;
            lk.Tone = HashRange(ls + 3, 0.86f, 1.10f);
            lk.Rust = Saturate(rustLevel * HashRange(ls + 5, 0.25f, 1.45f));
            lk.Alpha = tipFrac;
            lk.Index = idx;
            lk.Arc = sc; lk.Span = pitch;

            lk.Plus = lk.Minus = true;

            // The far half is not laid when it is too thin to read.
            if (Abs(cs) < 0.06f || (smallBar && Abs(cs) < 0.55f))
            {
                if (sn2 >= 0f) lk.Minus = false; else lk.Plus = false;
            }
        }

        sn.Count = linkCount; sn.LinkCount = count; sn.L = L; sn.Total = total; sn.Pitch = pitch; sn.VisibleLen = visibleLen; sn.Bar = bar;
        sn.Depth = depth; sn.Agit = agit; sn.Closed = closed; sn.FullyRevealed = fullyRevealed; sn.Seed = seed; sn.Material = material;
        sn.RingK = bar < 9.5f * px ? 2 : (bar < 14.5f * px ? 3 : 4);
        sn.Cols = smallBar ? Cols5 : Cols7; sn.ColsSq = smallBar ? Cols5Sq : Cols7Sq;
        sn.Feather = (1.0f + 2.4f * depth) * px;
        return true;
    }

    const int HalfCells = GpuBatch.LinkFilmRows * GpuBatch.LinkFilmCols;

    /// Packs every link for the GPU (its pose, tone, rust and the film of both halves); the shader draws the lit rings.
    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        float alpha = s.Brightness * ctx.Alpha;
        if (gpu?.Fx is { } fx) { if (s.Path.Count >= 2 && alpha > 0.004f) Forged(fx, in s, in ctx, alpha); return; }
        if (gpu is not { Ready: true } || s.Path.Count < 2 || alpha <= 0.004f) return;
        var sn = Acquire(in s, ctx.ShortSide, ctx.ScreenScale, ctx.Time, ctx.ScreenW, ctx.ScreenH);
        if (sn == null) return;

        var spec = new GpuBatch.TubeSpec { Z = gpu.TubeCount * GpuBatch.LayerPx, Fog = 0.55f * sn.Depth, Agit = sn.Agit, Seed = sn.Seed & 0xFFFF, Px = ctx.ScreenScale, Recolour = ColorOverrideParams };
        bool film = false;
        if (_coatOn && _sib != null)
            foreach (var c in _sib)
                if (c.Matter is LiquidMatter lm)
                {
                    var ph = lm.Physics; var look = lm.Look; float px = c.Px;
                    film = true; spec.Hold = ph.Hold * px; spec.MaxDraw = Min(ph.MaxThick, 2.5f * ph.Hold) * px; spec.Dry = ph.WetMin * spec.Hold;
                    spec.FilmSlot = gpu.Liquid(new(look.Thin, look.Opacity), new(look.Deep, look.EdgeOpacity), new(look.Gloss, look.Caustic, look.Env, ph.Absorb));
                    PushColorOverride(c.Color); spec.FilmRecolour = ColorOverrideParams; PopColorOverride();
                    break;
                }
        int group = gpu.BeginGroup(in spec);
        if (group < 0) return;
        gpu.PlaceOnce();

        Span<float> grid = stackalloc float[GpuBatch.LinkFilmCells];
        for (int i = 0; i < sn.Count; i++)
        {
            ref readonly Link lk = ref sn.Links[i];
            bool any = false;
            if (film)
            {
                grid.Clear();
                bool a = FilmGrid(_byId[1 + lk.Index * 2], sn, grid[..HalfCells]), b = FilmGrid(_byId[2 + lk.Index * 2], sn, grid[HalfCells..]);
                any = a || b;
            }
            ReadOnlySpan<float> cells = any ? grid : default;
            Vector3 along = new(lk.T.X, lk.T.Y, 0f), across = new(lk.N.X * lk.Cos, lk.N.Y * lk.Cos, lk.Sin);  // the link's plane: its long axis and the way it is rolled
            gpu.AddLink(new(lk.C.X, lk.C.Y, spec.Z), sn.L, Vector3.Cross(along, across), along, sn.Material, BarDiameter * 0.5f, lk.Tone, alpha * lk.Alpha, lk.Rust, lk.Index, group, cells);
        }

        if (s.TipFlare > 0.001f && !sn.Closed)
        {
            float tipS = sn.FullyRevealed ? sn.Total : sn.VisibleLen;
            s.Path.SampleAtArc(tipS, out Vector2 tip, out _);
            StrandShading.DrawFlare(tip, sn.Bar, Saturate(s.TipFlare) * alpha, ctx);
        }
    }

    readonly Vector4[] _forged = new Vector4[MaxLinks * 4];

    /// The chain as solid links over the screen. At this size Chain.hlsl's links bear on each other.
    void Forged(FxBatch fx, in StrokePrimitive s, in MaterialContext ctx, float alpha)
    {
        const float Larger = 1.00f;
        var sn = Acquire(in s, ctx.ShortSide, ctx.ScreenScale, ctx.Time, ctx.ScreenW, ctx.ScreenH);
        if (sn == null) return;
        LiquidMatter? liquid = null; Vector4? own = null; float hold = 1f;
        if (_coatOn && _sib != null)
            foreach (var c in _sib) if (c.Matter is LiquidMatter lm) { liquid = lm; own = c.Color; hold = lm.Physics.Hold * c.Px; break; }
        int over = 0;
        foreach (var q in fx.Irons) if (q.Over == fx.Over && q.Kind == FxBatch.IronKind.Link) over++;
        float z = over * 380f;
        Span<float> grid = stackalloc float[HalfCells];
        int n = 0;
        for (int i = 0; i < sn.Count; i++)
        {
            ref readonly Link lk = ref sn.Links[i];
            if (lk.Alpha < 0.5f) continue;
            float film = 0f;
            if (liquid != null)
                for (int h = 1; h <= 2; h++)
                {
                    grid.Clear();
                    if (!FilmGrid(_byId[h + lk.Index * 2], sn, grid)) continue;
                    float sum = 0f; foreach (float g in grid) sum += g;
                    film = Max(film, Saturate(sum / (HalfCells * Max(hold, 1e-3f))));
                }
            int at = n++ * 4;
            _forged[at] = new(lk.C, z, sn.L * Larger); _forged[at + 1] = new(lk.T, 0f, Hash01(sn.Seed + lk.Index * 7919) * 40f);
            _forged[at + 2] = new(lk.N * lk.Cos, lk.Sin, 0.32f + 0.42f * lk.Rust); _forged[at + 3] = new(film, lk.Tone * 1.02f, 0f, 0f);
        }
        uint slime = own is { } w ? Pack(w.X, w.Y, w.Z) : liquid != null ? Pack(liquid.Look.Deep.X, liquid.Look.Deep.Y, liquid.Look.Deep.Z) : 0xFFFFFFFF;
        fx.Iron(FxBatch.IronKind.Link, _forged.AsSpan(0, n * 4), true, alpha, 0f, sn.L, s.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF, s.ColorOverride.HasValue, slime, sn.Seed);
        fx.PlaceMeshes();
    }

    /// A link half's chart resampled to the GPU's grid (rows along the half from its +T tip, columns across the bar's view-facing half); false if there is no film to show.
    bool FilmGrid(Coat? coat, Snapshot sn, Span<float> grid)
    {
        if (coat == null || coat.Matter is not LiquidMatter lm) return false;
        int R = coat.N, Vn = coat.V;
        if (R < 2 || Vn < 2 || R * Vn > 64) return false;
        Span<float> thick = stackalloc float[R * Vn];
        if (CoatDraw.FilmThickness(coat, thick) < 0.25f * lm.Physics.Hold * coat.Px) return false;

        var ring = Rings[sn.RingK];  // where the chart's rows and sectors sit along the ring and across the bar
        Span<int> st = stackalloc int[R], ct = stackalloc int[Vn];
        PickRows(ring.M, R, st); PickCols(sn.Cols.Length - 2, Vn, ct);
        Span<float> fr = stackalloc float[R], uc = stackalloc float[Vn];
        for (int r = 0; r < R; r++) fr[r] = ring.Frac[st[r]];
        for (int v = 0; v < Vn; v++) uc[v] = sn.Cols[1 + ct[v]];

        for (int gr = 0; gr < GpuBatch.LinkFilmRows; gr++)
        {
            float f = gr / (GpuBatch.LinkFilmRows - 1f);
            int r0 = 0; while (r0 < R - 2 && f > fr[r0 + 1]) r0++;
            float tr = fr[r0 + 1] > fr[r0] ? Saturate((f - fr[r0]) / (fr[r0 + 1] - fr[r0])) : 0f;
            for (int gc = 0; gc < GpuBatch.LinkFilmCols; gc++)
            {
                float u = -1f + 2f * gc / (GpuBatch.LinkFilmCols - 1f);
                int v0 = 0; while (v0 < Vn - 2 && u > uc[v0 + 1]) v0++;
                float tv = uc[v0 + 1] > uc[v0] ? Saturate((u - uc[v0]) / (uc[v0 + 1] - uc[v0])) : 0f;
                grid[gr * GpuBatch.LinkFilmCols + gc] = Lerp(Lerp(thick[r0 * Vn + v0], thick[r0 * Vn + v0 + 1], tv), Lerp(thick[(r0 + 1) * Vn + v0], thick[(r0 + 1) * Vn + v0 + 1], tv), tr);
            }
        }
        return true;
    }

    /// One station of a link half's ring: bar centre on screen, outward direction, cross-section frame; body, charts and film read it.
    internal static void Station(in Link lk, int h, RingTable ring, int j, float L, ref Vector3 prevN, ref Vector3 prevT,
                                out Vector2 pos2, out Vector3 o, out Vector3 nStar, out Vector3 tStar)
    {
        float cos = lk.Cos, sin = lk.Sin;
        float x = ring.X[j] * L;
        float y = h * ring.Y[j] * L;
        float nx = ring.NX[j];
        float ny = h * ring.NY[j];

        pos2 = lk.C + lk.T * x + lk.N * (y * cos);

        o = new(lk.T.X * nx + lk.N.X * (ny * cos), lk.T.Y * nx + lk.N.Y * (ny * cos), ny * sin);
        Vector3 m = new(-lk.N.X * sin, -lk.N.Y * sin, cos);

        float oz = o.Z, mz = m.Z;
        float r = Sqrt(oz * oz + mz * mz);
        if (r > 1e-3f)
        {
            nStar = (o * oz + m * mz) / r;
            tStar = (m * oz - o * mz) / r;
            prevN = nStar; prevT = tStar;
        }
        else { nStar = prevN; tStar = prevT; }
    }

    // ---- the coat: one chart per drawn link half, cut from the same stations the half is drawn from

    // rows x sectors a half's chart may have, finest first; a crowded frame takes a coarser one before skipping any link
    static readonly (int rows, int sectors)[] Ladder = { (6, 5), (5, 5), (5, 3), (4, 3), (3, 3), (3, 2), (2, 2) };

    public bool Charts(CoatMatter matter) => matter is LiquidMatter;

    // which stations / columns of the ring a chart of r rows / v sectors sits on: always both ends
    static void PickRows(int stations, int rows, Span<int> st) { for (int r = 0; r < rows; r++) st[r] = (int)Round(r * (stations - 1f) / (rows - 1f)); }
    static void PickCols(int columns, int sectors, Span<int> ct) { for (int s = 0; s < sectors; s++) ct[s] = (int)Round(s * (columns - 1f) / (sectors - 1f)); }

    public void BuildCoatSurfaces(in StrokePrimitive s, in CoatBuildContext ctx, CoatCharts charts)
    {
        int sw = (int)ctx.Screen.X, sh = (int)ctx.Screen.Y;
        var sn = Acquire(in s, sw < sh ? sw : sh, ctx.Px, ctx.Time, sw, sh);
        if (sn == null) return;

        int halves = 0;
        for (int i = 0; i < sn.Count; i++) { if (sn.Links[i].Plus) halves++; if (sn.Links[i].Minus) halves++; }
        if (halves == 0) return;

        var ring = Rings[sn.RingK];
        int M = ring.M, nc = sn.Cols.Length - 2;

        // the finest tier this stroke's cell share affords; it refines only with room to spare, so it doesn't flicker
        int want = Ladder.Length - 1;
        for (int t = 0; t < Ladder.Length; t++)
            if (Ladder[t].rows <= M && Ladder[t].sectors <= nc && Ladder[t].rows * Ladder[t].sectors * halves <= charts.Share) { want = t; break; }
        bool fits = Ladder[sn.Tier].rows <= M && Ladder[sn.Tier].sectors <= nc;
        if (!fits || want > sn.Tier || Ladder[want].rows * Ladder[want].sectors * halves * 1.3f <= charts.Share) sn.Tier = want;
        var (R, Vn) = Ladder[sn.Tier];
        int adhKey = sn.Tier * 16 + sn.RingK;
        float clump = Clump(ctx.Viscosity);
        if (sn.AdhKey != adhKey || sn.Adh.Length != sn.LinkCount * 2) { sn.Adh = new float[sn.LinkCount * 2][]; sn.AdhKey = adhKey; }

        Span<int> st = stackalloc int[R], ct = stackalloc int[Vn];
        PickRows(M, R, st); PickCols(nc, Vn, ct);
        Span<float> along = stackalloc float[R], across = stackalloc float[Vn];
        Span<Vector2> p2 = stackalloc Vector2[M];
        Span<Vector3> ns = stackalloc Vector3[M], ts = stackalloc Vector3[M];
        float half = sn.L * BarDiameter * 0.5f;
        for (int i = 0; i < sn.Count * 2; i++) _laid[i] = null;

        for (int i = 0; i < sn.Count; i++)
        {
            ref readonly Link lk = ref sn.Links[i];
            for (int h = 1; h >= -1; h -= 2)
            {
                if (!(h > 0 ? lk.Plus : lk.Minus)) continue;
                var ch = charts.Add(1 + lk.Index * 2 + (h > 0 ? 0 : 1), R, Vn);
                if (ch == null) continue;
                _laid[i * 2 + (h > 0 ? 0 : 1)] = ch;

                Vector3 prevN = Vector3.UnitZ, prevT = Vector3.UnitX;
                for (int j = 0; j < M; j++) Station(in lk, h, ring, j, sn.L, ref prevN, ref prevT, out p2[j], out _, out ns[j], out ts[j]);

                float zHalf = h > 0 ? lk.Sin : -lk.Sin;
                ch.Live = R;
                for (int r = 0; r < R; r++) ch.UPos[r] = ring.Arc[st[r]] * sn.L;
                float len = TubeChart.FillSteps(ch, R, false, 0f);
                ch.SupplyScale = sn.Pitch * 0.5f / Max(len, 1e-3f);  // both halves together carry what the strand would along one pitch
                for (int v = 0; v < Vn; v++)
                {
                    float th = Asin(sn.Cols[1 + ct[v]]);
                    float lo = v > 0 ? 0.5f * (th + Asin(sn.Cols[ct[v - 1] + 1])) : -PI * 0.5f;
                    float hi = v < Vn - 1 ? 0.5f * (th + Asin(sn.Cols[ct[v + 1] + 1])) : PI * 0.5f;
                    ch.VAngle[v] = th; ch.VStep[v] = Max(0.25f, (hi - lo) * half);
                    across[v] = (th + PI * 0.5f) / (PI * 0.5f);  // two lattice cells across the half of the bar the camera sees
                }
                // patches of the bar that hold liquid badly, fixed to this link half, two bar diameters long; made once, then kept
                int slot = lk.Index * 2 + (h > 0 ? 0 : 1);
                float[]? kept = slot < sn.Adh.Length ? sn.Adh[slot] : null;
                if (kept == null)
                {
                    for (int r = 0; r < R; r++) along[r] = ring.Arc[st[r]];
                    kept = new float[R * Vn];
                    CoatAdhesion.Field(sn.Seed * 31 + slot, along, BarDiameter * 2f, across, 0, kept);
                    if (slot < sn.Adh.Length) sn.Adh[slot] = kept;
                }

                for (int r = 0; r < R; r++)
                    for (int v = 0; v < Vn; v++)
                    {
                        int j = st[r], col = 1 + ct[v];
                        float u = sn.Cols[col], sq = sn.ColsSq[col];
                        Vector3 n = ts[j] * u + ns[j] * sq;
                        ref var q = ref ch.S[r * Vn + v];
                        q.Pos = p2[j] + new Vector2(n.X, n.Y) * half;  // where the bar's visible edge column sits on screen
                        q.Normal = n; q.Side = Math.Clamp(zHalf, -1f, 1f); q.Radius = half; q.Visible = true; q.Holds = true;
                        q.Z = h * ring.Y[j] * sn.L * lk.Sin + n.Z * half;  // the bar's own depth at that station (its plane is rolled by Sin), then out along the normal
                        float hold = kept[r * Vn + v];
                        q.Pool = CoatAdhesion.Potential(hold, clump); q.Slick = CoatAdhesion.Slick(hold);
                    }

                for (int r = 0; r < R; r++)
                    for (int v = 0; v < Vn; v++)
                    {
                        ref var q = ref ch.S[r * Vn + v];
                        Vector2 du = ch.S[Math.Min(r + 1, R - 1) * Vn + v].Pos - ch.S[Math.Max(r - 1, 0) * Vn + v].Pos;
                        Vector2 dv = ch.S[r * Vn + Math.Min(v + 1, Vn - 1)].Pos - ch.S[r * Vn + Math.Max(v - 1, 0)].Pos;
                        q.Du = du.LengthSquared() > 1e-6f ? Vector2.Normalize(du) : Vector2.UnitX;
                        q.Dv = dv.LengthSquared() > 1e-6f ? Vector2.Normalize(dv) : new Vector2(-q.Du.Y, q.Du.X);  // an edge-on link has no across: take the side of the along

                        // one downhill rule: the edge of the chart that faces most squarely down is where a drop hangs
                        float best = 0f; Vector2 outw = default;
                        void Edge(bool on, Vector2 o) { if (on && o.Y > best) { best = o.Y; outw = o; } }
                        Edge(v == 0, -q.Dv); Edge(v == Vn - 1, q.Dv); Edge(r == 0, -q.Du); Edge(r == R - 1, q.Du);
                        q.GravityDown = best; q.Anchor = q.Pos;
                    }
            }
        }

        // the chain proposes contacts: a link's halves share both tips (one bar cut in two), its +T tip hooks the next link's -T tip; the coat confirms
        for (int i = 0; i < sn.Count; i++)
        {
            CoatChart? a = _laid[i * 2], b = _laid[i * 2 + 1];
            if (a != null && b != null) { a.AddContact(CoatEdge.UStart, b.ChartId, CoatEdge.UStart, true); a.AddContact(CoatEdge.UEnd, b.ChartId, CoatEdge.UEnd, true); }
            int nx = i + 1 < sn.Count && sn.Links[i + 1].Index == sn.Links[i].Index + 1 ? i + 1
                   : (sn.Closed && i == sn.Count - 1 && sn.Links[i].Index == sn.LinkCount - 1 && sn.Links[0].Index == 0 ? 0 : -1);
            if (nx < 0 || nx == i) continue;
            for (int x = 0; x < 2; x++)
                for (int y = 0; y < 2; y++)
                {
                    CoatChart? from = _laid[i * 2 + x], to = _laid[nx * 2 + y];
                    if (from != null && to != null) from.AddContact(CoatEdge.UStart, to.ChartId, CoatEdge.UEnd, false);
                }
        }
    }

    /// Steel clumps liquid more than fibre does: the swing of a chain film's adhesion potential, calibrated so a chain shows a little more bare steel than a rope shows fibre.
    static float Clump(float viscosity) => LiquidPhysics.At(viscosity, 1.85f, 1.8f, 2.4f);

    readonly CoatChart?[] _laid = new CoatChart?[2 * MaxLinks];  // this frame's charts by link slot and half
    readonly Coat?[] _byId = new Coat?[2 * MaxLinks + 2];
    List<Coat>? _sib;
    float _coatAlpha;
    bool _coatOn;

    /// Liquid only: a film on each link's own bar; other matters keep the generic band.
    public bool Layers(Coat coat) => coat.Matter is LiquidMatter && coat.Siblings != null;

    public void DrawWithCoat(in StrokePrimitive s, in MaterialContext ctx, Coat coat, float alpha)
    {
        _coatAlpha = alpha; _sib = coat.Siblings;
        if (_sib != null) foreach (var c in _sib) if ((uint)c.ChartId < (uint)_byId.Length) _byId[c.ChartId] = c;
        _coatOn = true;
        try { Draw(in s, in ctx); }
        finally
        {
            _coatOn = false;
            if (_sib != null) foreach (var c in _sib) if ((uint)c.ChartId < (uint)_byId.Length) _byId[c.ChartId] = null;
            _sib = null;
        }
    }

    static Vector2 SampleWrapped(StrandPath path, float s, float total, bool closed)
    {
        if (closed && total > 1e-3f) { s %= total; if (s < 0f) s += total; }
        path.SampleAtArc(s, out Vector2 p, out _);
        return p;
    }

    /// A link's lateral half-extent: ellipse half-width plus half the bar, so flowing particles ride the surface.
    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
        => (HalfLateral + BarDiameter * 0.5f) * Math.Clamp(s.WidthHint, shortSide * MinLinkFrac, shortSide * MaxLinkFrac);

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Rust flakes dropping; dust sifting more slowly. Sparse on purpose.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Flake,
            DensityPer100px: 0.30f,
            SpeedMin: 4f, SpeedMax: 26f,
            LifespanMin: 1.1f, LifespanMax: 2.2f,
            SizeMin: 1.3f, SizeMax: 2.8f,
            SpreadRadians: 0.9f,
            BiasVelocity: new Vector2(0f, 12f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 560f)),
        new(Role: PrimitiveRole.Dust,
            DensityPer100px: 0.10f,
            SpeedMin: 3f, SpeedMax: 14f,
            LifespanMin: 2.0f, LifespanMax: 3.6f,
            SizeMin: 5f, SizeMax: 10f,
            SpreadRadians: 1.2f,
            BiasVelocity: new Vector2(0f, 5f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 18f)),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// Sparks, scale, and a puff of dust on impact.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Spark, CountMin: 16, CountMax: 28,
            SpeedMin: 420f, SpeedMax: 1400f, LifespanMin: 0.30f, LifespanMax: 0.78f,
            SizeMin: 1.6f, SizeMax: 3.8f, ConeRadians: 1.0f, Gravity: new Vector2(0f, 2600f)),
        new(Role: PrimitiveRole.Flake, CountMin: 12, CountMax: 22,
            SpeedMin: 110f, SpeedMax: 460f, LifespanMin: 0.9f, LifespanMax: 1.9f,
            SizeMin: 1.6f, SizeMax: 3.6f, ConeRadians: 1.35f, Gravity: new Vector2(0f, 900f)),
        new(Role: PrimitiveRole.Dust, CountMin: 3, CountMax: 5,
            SpeedMin: 35f, SpeedMax: 150f, LifespanMin: 0.9f, LifespanMax: 1.7f,
            SizeMin: 16f, SizeMax: 30f, ConeRadians: 1.5f, Gravity: new Vector2(0f, -14f)),
    };
}