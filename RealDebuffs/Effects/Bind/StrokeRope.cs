using System.Runtime.CompilerServices;

namespace RealDebuffs.Effects.Framework.Materials;

/// Laid rope: three twisted strands round a core; the GPU draws and lights it from the rows Draw packs (lay phase, strand tones), the coat chart reads the same lay.
public sealed class StrokeRope : IStrokeMaterial, ICoatLayeredHost, ICoatSurfaceProvider
{
    public string Name => "stroke.rope";
    public string[] NaturalLanguageWords { get; } = { "rope", "ropes", "cord", "cords", "twine" };

    // size, as fractions of the short side
    const int MaxHairs = 220;   // per rope
    const float MinDiameterFrac = 0.006f, MaxDiameterFrac = 0.045f;

    const float LayLength   = 3.6f;  // distance for a strand to go once round the rope, in diameters
    const float RidgeShape  = 0.10f;  // how far a ridge bulges the silhouette, as a fraction of the radius
    const float RidgeTilt   = 0.62f;  // how hard a ridge tilts the shading normal (before detail scaling)
    const float GrooveDark  = 0.42f;  // how dark the valleys between strands get

    // buffers
    const int MaxRows = 1200, MaxPathPoints = 512;
    const int MaxGpuRows = 500;  // a very long rope gets coarser rows rather than more: the GPU tessellates between them (a tube's length segments top out at 600)
    const float GpuRowFrac = 0.25f;  // body rows every quarter diameter; the ridges and the lay between them are the shader's

    // strand profile (baked): G = height by angle (1 crown, 0 valley), D = its slope
    const int RidgeN = 512;
    static readonly float[] RidgeH = new float[RidgeN];
    static readonly float[] RidgeD = new float[RidgeN];

    static StrokeRope()
    {
        const float k = 0.80f;
        for (int i = 0; i < RidgeN; i++)
        {
            float phi = i / (float)RidgeN * Tau;
            float b = Max(0.03f, 0.5f + 0.5f * Cos(phi));
            RidgeH[i] = Pow(b, k);
            RidgeD[i] = k * Pow(b, k - 1f) * (-0.5f * Sin(phi));
        }
    }

    /// Level of detail: row spacing along the length, and how much lay to show.
    sealed class Tier
    {
        public readonly float StepFrac;  // row spacing, in diameters
        public readonly float Detail;  // scales the ridge tilt

        public Tier(float stepFrac, float detail) { StepFrac = stepFrac; Detail = detail; }
    }

    // Tier by on-screen width: >= 21 px Full, >= 15 Fine, >= 8 Medium, else Coarse.
    static readonly Tier Full   = new(0.21f, 1.00f);
    static readonly Tier Fine   = new(0.21f, 1.00f);
    static readonly Tier Medium = new(0.27f, 0.85f);
    static readonly Tier Coarse = new(0.42f, 0.55f);

    /// One cross-section of the rope: everything the vertices on it share.
    struct Row
    {
        public Vector2 P, T;  // centreline and unit tangent
        public float Arc;
        public float Psi;  // lay phase, in turns
        public float Width;  // radius multiplier: wobble along the length, and the rounded end caps
        public float CapW;  // 1 on the body; the dome's radius factor on a rounded end
        public float CapAxial;  // 0 on the body; how far the normal leans along the rope on a rounded end
        public float Tone0, Tone1, Tone2;  // brightness of each strand here: mottling x its tone x its fibre grain
    }

    readonly Row[] _rows = new Row[MaxRows];
    readonly PathRows _path = new(MaxPathPoints);

    /// Per-rope constants, so the row loop has one thing to be handed.
    struct Look
    {
        public int Material;
        public float Radius, Shape, Tilt, Groove, Fog, Agit;
        public float Grain, GrainRate;  // fibre grain: amplitude, and how fast it varies down a strand (1/px)
        public float GrainOffset;  // per-rope, so two ropes never share a grain
        public float TonePrimary, ToneSecondary, ToneTertiary;  // each strand is a slightly different batch of fibre
        public float Alpha;
    }

    public void Draw(in StrokePrimitive s, in MaterialContext ctx) => DrawCore(in s, in ctx, null, 0f);

    public void DrawWithCoat(in StrokePrimitive s, in MaterialContext ctx, Coat coat, float alpha) => DrawCore(in s, in ctx, coat, alpha);

    /// Packs the rope for the GPU: its cross-sections with the lay phase and strand tones, the chart's film, and the knot at a struck tip.
    void DrawCore(in StrokePrimitive s, in MaterialContext ctx, Coat? coat, float coatAlpha)
    {
        var gpu = ctx.Gpu;
        float alpha = s.Brightness * ctx.Alpha;
        if (gpu is not { Ready: true } || s.Path.Count < 2 || alpha <= 0.004f) return;
        if (!Setup(in s, ctx.ScreenScale, ctx.ShortSide, ctx.Time, alpha, out _, out Look look, out Cut cut)) return;
        if (gpu.Fx is { } mesh) { Laid(mesh, in s, in cut, alpha, coat); return; }

        var chartCut = cut;  // the chart's rows: the film is sampled where the coat simulation lives
        float px = ctx.ScreenScale, diameter = cut.Diameter;
        cut.BodyRows = Math.Max(1, Math.Min(cut.BodyRows, (int)Ceiling((cut.BodyEnd - cut.BodyStart) / Max(Max(diameter * GpuRowFrac, 3f * px), (cut.BodyEnd - cut.BodyStart) / MaxGpuRows))));
        int n = BuildRows(in cut, in look);
        if (n < 2) return;
        bool closed = cut.Closed;

        var spec = new GpuBatch.TubeSpec
        {
            Z = gpu.TubeCount * GpuBatch.LayerPx, Alpha = alpha, Diameter = diameter, Fog = look.Fog, Agit = look.Agit, Seed = s.Seed & 0xFFFF, Px = px,
            Recolour = ColorOverrideParams, Material = look.Material, Kind = GpuBatch.KindRope, Shape = look.Shape, Tilt = look.Tilt, Groove = look.Groove,
        };

        // the film the coat simulation laid down, if it is thick enough to show anywhere
        int R = 0; bool film = false; Span<float> thick = stackalloc float[0], arc = stackalloc float[0];
        if (coat is { Matter: LiquidMatter lm } && coat.N >= 2 && coat.N <= MaxChartRows && coat.V == Sectors)
        {
            R = coat.N;
            thick = stackalloc float[R * Sectors]; arc = stackalloc float[R];
            if (CoatDraw.FilmThickness(coat, thick) >= 0.25f * lm.Physics.Hold * coat.Px)
            {
                film = true;
                int nb = chartCut.BodyRows + (closed ? 0 : 1);
                for (int r = 0; r < R; r++) arc[r] = chartCut.Arc(CoatDraw.PickRow(r, R, nb, closed));
                var ph = lm.Physics; var lk = lm.Look; float cpx = coat.Px;
                spec.Hold = ph.Hold * cpx; spec.MaxDraw = Min(ph.MaxThick, 2.5f * ph.Hold) * cpx; spec.Dry = ph.WetMin * spec.Hold;  // where the film is thinner than the liquid wets, the fibre shows
                spec.FilmSlot = gpu.Liquid(new(lk.Thin, lk.Opacity), new(lk.Deep, lk.EdgeOpacity), new(lk.Gloss, lk.Caustic, lk.Env, ph.Absorb));
                PushColorOverride(coat.Color); spec.FilmRecolour = ColorOverrideParams; PopColorOverride();
            }
        }

        int tube = gpu.TubeCount;
        if (!gpu.BeginTube(in spec)) return;
        gpu.PlaceOnce();

        Span<float> sectors = stackalloc float[Sectors];
        int rr = 0;
        for (int i = 0; i < n; i++)
        {
            ref readonly Row r = ref _rows[i];
            int row = gpu.RowCount;
            // Psi is minus the lay phase in radians (the shader's body angle is theta + Psi); the strand tones ride in the tone, lump and wx slots
            gpu.AddRow(r.P, look.Radius * r.Width, r.Arc, r.T, 0f, r.CapW, -r.Psi * Tau, 0f, r.Tone0, r.Tone1, r.Tone2, 0f, 0f, r.CapAxial);
            if (!film) continue;
            CoatDraw.RowsAround(arc, ref rr, r.Arc, closed, cut.Total, out int ra, out int rb, out float t);
            for (int k = 0; k < Sectors; k++) sectors[k] = Lerp(thick[ra * Sectors + k], thick[rb * Sectors + k], t);
            gpu.SetFilm(row, sectors);
        }
        gpu.EndTube(Max(3f * px, 0.18f * diameter), Max(2.5f * px, 0.15f * look.Radius), look.Radius * 1.4f);

        // stray hairs standing out of the lay: what tells the eye it is fibre and not plastic (Fx strands, over the tube's edges)
        if (gpu.Fx is { } fx && !film)
        {
            Vector3 fibre = FibreColor(FibreVariant(s.Seed));
            uint pale = DrawHelpers.Tint(DrawHelpers.Pack(Vector3.Min(Vector3.One, fibre * 1.55f)), Saturate(alpha * (1f - look.Fog)), ColorOverrideActive);
            uint dim = DrawHelpers.Tint(DrawHelpers.Pack(fibre * 0.62f), Saturate(alpha * (1f - look.Fog)), ColorOverrideActive);
            float gap = Max(7f * px, diameter * 0.34f), next = gap;
            int hair = 0;
            for (int i = 1; i < n && hair < MaxHairs; i++)
            {
                ref readonly Row a0 = ref _rows[i - 1], a1 = ref _rows[i];
                while (next <= a1.Arc && next > a0.Arc && hair < MaxHairs)
                {
                    float t = (next - a0.Arc) / Max(1e-3f, a1.Arc - a0.Arc);
                    Vector2 at = Vector2.Lerp(a0.P, a1.P, t), dir = a1.P - a0.P;
                    if (dir.LengthSquared() < 1e-4f) break;
                    dir = Vector2.Normalize(dir);
                    int h = s.Seed * 631 + hair * 17;
                    Vector2 side = new Vector2(-dir.Y, dir.X) * (Hash01(h) < 0.5f ? -1f : 1f);
                    float rad = look.Radius * Lerp(a0.Width, a1.Width, t), len = diameter * HashRange(h + 1, 0.18f, 0.62f);
                    // lifting off the yarn it belongs to: mostly along the rope, only a little away from it
                    float sense = Hash01(h + 2) < 0.75f ? 1f : -1f;
                    Vector2 root = at + side * (rad * 0.80f), tip = at + side * (rad + len * HashRange(h + 5, 0.02f, 0.30f)) + dir * (sense * len);
                    uint tone = Hash01(h + 3) < 0.45f ? pale : dim;
                    fx.Segment(FxStrip.Shade, root, tip, 0.25f * px, 0f, tone, tone & 0x60FFFFFFu, 0.8f * px, 1f, h);
                    next += gap * HashRange(h + 4, 0.4f, 1.6f);
                    hair++;
                }
            }
        }

        if (s.TipFlare > 0.001f && !closed && gpu.TubeCount > tube)
        {
            s.Path.SampleAtArc(cut.VisibleLen, out Vector2 tip, out _);
            // The three coil axes: any three non-parallel directions look right, so the basis is turned per rope.
            var q = Quaternion.CreateFromYawPitchRoll(HashRange(s.Seed + 61, 0f, Tau), HashRange(s.Seed + 62, 0f, Tau), HashRange(s.Seed + 63, 0f, Tau));
            gpu.AddFist(new(tip, spec.Z), look.Radius * KnotSize, Vector3.Transform(Vector3.UnitZ, q), Vector3.Transform(Vector3.UnitX, q), look.Material, look.Alpha * Saturate(s.TipFlare), tube);
        }
    }

    readonly Vector3[] _at = new Vector3[MaxPathPoints];
    readonly float[] _thick = new float[MaxPathPoints], _open = new float[MaxPathPoints], _film = new float[MaxPathPoints];

    /// The rope as a mesh with a depth of its own (Rope.hlsl), the same as hangs in the world.
    void Laid(FxBatch fx, in StrokePrimitive s, in Cut cut, float alpha, Coat? coat)
    {
        var path = s.Path; float r = cut.Diameter * 0.5f, z = 0f;
        // ropes that say nothing of their depth lie on one another in the order they are drawn
        if (s.Lift == null) foreach (var q in fx.Cords) if (q.Over == fx.Over) z += 2.4f * r;
        int n = 0; bool any = false;
        uint slime = 0xFFFFFFFF; Span<float> thick = stackalloc float[0]; int R = 0, nb = cut.BodyRows + (cut.Closed ? 0 : 1); float hold = 1f;
        if (coat is { Matter: LiquidMatter lm } && coat.N >= 2 && coat.N <= MaxChartRows && coat.V == Sectors)
        {
            R = coat.N; thick = stackalloc float[R * Sectors]; hold = Max(lm.Physics.Hold * coat.Px, 1e-3f);
            any = CoatDraw.FilmThickness(coat, thick) >= 0.25f * hold;
            slime = coat.Color is { } w ? Pack(w.X, w.Y, w.Z) : Pack(lm.Look.Deep.X, lm.Look.Deep.Y, lm.Look.Deep.Z);
        }
        int row = 0; bool flare = s.TipFlare > 0.001f && !cut.Closed;
        for (int i = 0; i < cut.Pn; i++)
        {
            float arc = path.Arc[i]; Vector2 p = path.Points[i];
            bool last = arc >= cut.VisibleLen && i > 0;
            if (last && path.Arc[i] - path.Arc[i - 1] is > 1e-4f and var gap) { p = Vector2.Lerp(path.Points[i - 1], p, Saturate((cut.VisibleLen - path.Arc[i - 1]) / gap)); arc = cut.VisibleLen; }
            float left = cut.VisibleLen - arc, w = 1f;
            // a loose end is whipped with twine, and closed
            if (flare) { float e = left / cut.Diameter; w = Lerp(1f, 1f + 0.42f * Smooth(Saturate(e / 0.35f)) * (1f - Smooth(Saturate((e - 1.1f) / 0.5f))) - (1f - Smooth(Saturate(e / 0.30f))), Saturate(s.TipFlare)); }
            if (n > 0 && Vector2.DistanceSquared(p, new(_at[n - 1].X, _at[n - 1].Y)) < 0.01f && s.Lift == null) { if (last) break; continue; }
            _at[n] = new(p, z + (s.Lift?[i] ?? 0f)); _thick[n] = r * Max(w, 0.02f); _open[n] = s.Open?[i] ?? 1f; _film[n] = 0f;
            if (any)
            {
                while (row < R - 1 && cut.Arc(CoatDraw.PickRow(row + 1, R, nb, cut.Closed)) < arc) row++;
                float sum = 0f; for (int k = 0; k < Sectors; k++) sum += Min(thick[row * Sectors + k], hold * 1.4f);
                _film[n] = Saturate(sum / (Sectors * hold) * 1.3f);
            }
            n++;
            if (last) break;
        }
        fx.Cord(_at.AsSpan(0, n), _thick.AsSpan(0, n), _open.AsSpan(0, n), _film.AsSpan(0, n), Vector3.UnitZ, true, false, FibreVariant(s.Seed) - 1, alpha, 0f,
                s.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF, s.ColorOverride.HasValue, slime, s.Seed, cut.Closed);
        fx.PlaceMeshes();
    }

    /// How a rope is cut into cross-sections and how its lay runs: everything drawing and the chart share.
    struct Cut
    {
        public StrandPath Path;
        public int Pn, BodyRows;
        public bool Closed, DomeStart, DomeEnd;
        public float Total, VisibleLen, Diameter, Px, Depth, Cap, BodyStart, BodyEnd;
        public float LayRate, WobbleRate, ToneRateA, ToneRateB;  // per pixel of arc
        public float GrainPeriod, AgitRate;  // closed ropes only (0 = open): the grain's period, and a whole-cycle rate for agitation
        public float Psi0, Ph1, Ph2, Ph3, Agit, Time, Twist;

        /// Arc of body row i, 0..BodyRows.
        public readonly float Arc(int i) => BodyStart + (BodyEnd - BodyStart) * i / BodyRows;
    }

    /// Stable material choice shared by the rope surface and every fibre it sheds: 1 hemp, 2 manila, 3 tarred (0 remains the generic fibre palette).
    public static int FibreVariant(int seed)
    {
        float pick = Hash01(seed + 41);
        return pick < 0.55f ? 1 : (pick < 0.85f ? 2 : 3);
    }

    /// Base fibre colour in linear RGB. ParticleFibre derives its lit, dull and glint tones from this palette.
    public static Vector3 FibreColor(int variant) => variant switch
    {
        2 => SurfacePresets.Manila.Albedo,
        3 => SurfacePresets.Tarred.Albedo,
        _ => SurfacePresets.Hemp.Albedo,
    };

    /// This rope's character, detail and cut, for drawing and the chart alike (false = nothing to show).
    bool Setup(in StrokePrimitive s, float px, float shortSide, float time, float alpha,
                       out Tier tier, out Look look, out Cut cut)
    {
        tier = Full; look = default; cut = default;
        var path = s.Path;
        float reveal = Saturate(s.Reveal);
        if (reveal <= 0.001f) return false;

        float depth = Saturate(s.Depth);
        float agit = Saturate(s.Agitation);
        bool closed = s.Closed;
        int seed = s.Seed;

        float diameter = Math.Clamp(s.WidthHint, shortSide * MinDiameterFrac, shortSide * MaxDiameterFrac)
                         * (1f - 0.18f * depth);
        float radius = diameter * 0.5f;

        float total = path.Length;
        float visibleLen = total * reveal;
        if (visibleLen < diameter) return false;

        // level of detail, by how many pixels the rope is wide
        tier = diameter >= 21f * px ? Full : (diameter >= 15f * px ? Fine : (diameter >= 8f * px ? Medium : Coarse));

        // this rope's own character, reseeded from the stroke's seed
        int fibreVariant = FibreVariant(seed);
        int material = fibreVariant switch
        {
            2 => GpuMaterials.Manila,
            3 => GpuMaterials.Tarred,
            _ => GpuMaterials.Hemp,
        };
        float layLen = diameter * LayLength * HashRange(seed + 43, 0.92f, 1.08f);
        float psi0 = Hash01(seed + 44);
        float ph1 = HashRange(seed + 45, 0f, Tau);
        float ph2 = HashRange(seed + 46, 0f, Tau);
        float ph3 = HashRange(seed + 47, 0f, Tau);

        float detail = tier.Detail * Math.Clamp(diameter / (16f * px), 0.5f, 1f);

        look = new()
        {
            Material = material,
            Radius = radius,
            Shape = RidgeShape * detail,
            Tilt = RidgeTilt * detail,
            Groove = GrooveDark * (0.7f + 0.3f * detail) * (1f - 0.35f * depth),
            Fog = 0.55f * depth,
            Grain = 0.10f * detail,
            GrainRate = 1f / (diameter * 1.9f),
            GrainOffset = HashRange(seed + 48, 0f, 200f),
            TonePrimary = 1f,
            ToneSecondary = HashRange(seed + 49, 0.90f, 0.97f),
            ToneTertiary = HashRange(seed + 50, 1.02f, 1.08f),
            Agit = agit,
            Alpha = alpha,
        };

        // the cut: spacing, ends, and the periodic terms of the lay
        int pn = Math.Min(path.Count, MaxPathPoints);
        _path.Prepare(path, pn, closed);

        float step = Max(diameter * tier.StepFrac, 1.5f * px);

        // Closed ropes lay a whole number of turns and keep every periodic term to whole cycles, so the seam is invisible.
        float turns = closed ? Max(2f, Round(total / layLen)) : 0f;

        // End finishes: closed has none; open always domes the far end, and the near end unless FlushStart.
        float cap = closed ? 0f : radius;
        bool domeStart = !closed && !s.FlushStart;
        bool domeEnd = !closed;

        // Body spacing, widened if the rope is so long it would overflow the buffer.
        float bodyStart = domeStart ? cap : 0f;
        float bodyEnd = domeEnd ? visibleLen - cap : visibleLen;
        step = Max(step, (bodyEnd - bodyStart) / (MaxRows - 16));

        cut = new()
        {
            Path = path, Pn = pn, Closed = closed, DomeStart = domeStart, DomeEnd = domeEnd,
            Total = total, VisibleLen = visibleLen, Diameter = diameter, Px = px, Depth = depth, Cap = cap,
            BodyStart = bodyStart, BodyEnd = bodyEnd,
            BodyRows = Math.Max(1, (int)Ceiling((bodyEnd - bodyStart) / step)),
            LayRate = closed ? turns / total : 1f / layLen,
            WobbleRate = closed ? Max(1f, Round(total / (diameter * 6.1f))) / total : 1f / (diameter * 6.1f),
            ToneRateA = closed ? Max(1f, Round(total / (diameter * 3.1f))) / total : 1f / (diameter * 3.1f),
            ToneRateB = closed ? Max(1f, Round(total / (diameter * 1.7f))) / total : 1f / (diameter * 1.7f),
            GrainPeriod = closed ? total * look.GrainRate : 0f,
            AgitRate = closed ? Tau * Max(1f, Round(total * 2.1f / diameter / Tau)) / total : 0f,
            Psi0 = psi0, Ph1 = ph1, Ph2 = ph2, Ph3 = ph3, Agit = agit, Time = time, Twist = s.Twist / Tau,
        };
        return true;
    }

    /// Cuts the path into the cross-sections the rope is drawn with (count; 0 = none).
    int Prepare(in StrokePrimitive s, float px, float shortSide, float time, float alpha,
                        out Tier tier, out Look look, out float visibleLen, out float diameter)
    {
        visibleLen = 0f; diameter = 0f;
        if (!Setup(in s, px, shortSide, time, alpha, out tier, out look, out Cut cut)) return 0;
        visibleLen = cut.VisibleLen; diameter = cut.Diameter;
        return BuildRows(in cut, in look);
    }

    // ---- coat: one chart over the whole rope, cut from the drawn cross-sections and surface function

    // Always 12 sectors (a multiple of six: three strands, alternating crowns/valleys), so MaxCells gives 48 rows and re-cuts keep the count.
    const int Sectors = 12, MaxChartRows = Coat.MaxCells / Sectors;
    const float RowStep = 0.6f;  // diameters per chart row, at the finest

    readonly Dictionary<int, int> _rowsPrev = new();  // by seed: last frame's row count, so a length wobbling by a row doesn't re-cut the film every frame

    public bool Charts(CoatMatter matter) => matter is LiquidMatter;

    /// Liquid only: a film on the rope's own surface, between the body and the knot; other matters keep the generic band.
    public bool Layers(Coat coat) => coat.Matter is LiquidMatter && coat.Siblings != null && coat.V > 1;


    /// Lay-frame chart: U along the rope, V angle phi, seen at theta = phi + tau * Psi so cells turn with the strands under twist.
    public void BuildCoatSurfaces(in StrokePrimitive s, in CoatBuildContext ctx, CoatCharts charts)
    {
        if (s.Path.Count < 2) return;
        if (!Setup(in s, ctx.Px, ctx.ShortSide, ctx.Time, 1f, out _, out Look look, out Cut cut)) return;

        bool closed = cut.Closed;
        float total = cut.Total, diameter = cut.Diameter;
        int nb = cut.BodyRows + (closed ? 0 : 1);  // distinct body rows
        if (nb < 2) return;
        float bodyLen = closed ? total : cut.Arc(cut.BodyRows) - cut.Arc(0);

        // rows the cell share affords, no finer than RowStep; a count within a fifth of last frame's is kept
        int V = Sectors, cap = Math.Min(Math.Min(MaxChartRows, charts.Share / V), nb);
        if (cap < 2) return;
        int want = Math.Clamp((int)Round(bodyLen / (RowStep * diameter)) + (closed ? 0 : 1), 2, cap);
        int R = TubeChart.HoldRows(_rowsPrev, s.Seed, want, cap);
        var ch = charts.Add(1, R, V);
        if (ch == null) return;
        ch.SeamU = closed; ch.SeamV = true; ch.Live = R; ch.SupplyScale = 1f;

        // only the R body rows the chart sits on, laid exactly as the drawn ones are (same arcs, sampler and Lay)
        Span<Row> rows = stackalloc Row[R];
        Span<Vector2> axis = stackalloc Vector2[R];
        int seg = 0;
        for (int r = 0; r < R; r++)
        {
            ref Row row = ref rows[r];
            row = default;
            row.Arc = cut.Arc(CoatDraw.PickRow(r, R, nb, closed));
            _path.SampleAt(cut.Path, cut.Pn, ref seg, row.Arc, out row.P, out row.T);
            PathRows.Cap(0f, 0f, out row.CapW, out row.CapAxial);
            Lay(ref row, in cut);
            ch.UPos[r] = row.Arc; axis[r] = row.T;
        }
        TubeChart.FillSteps(ch, R, closed, total);
        TubeChart.FillSectors(ch, V, look.Radius);

        Span<float> adh = stackalloc float[R * V], round = stackalloc float[V];
        for (int k = 0; k < V; k++) round[k] = k * (4f / Sectors);  // four lattice cells round the rope, wrapping
        CoatAdhesion.Field(s.Seed, ch.UPos.AsSpan(0, R), look.Radius * 6f, round, 4, adh);
        float margin = 20f * ctx.Px;
        for (int r = 0; r < R; r++)
        {
            ref readonly Row row = ref rows[r];
            var f = new Frame(in row, in look);
            for (int v = 0; v < V; v++)
            {
                float phi = (float)v / V;  // body angle, in turns
                float theta = Tau * (phi + row.Psi);
                float sn = Sin(theta), cs = Cos(theta);
                ref var q = ref ch.S[r * V + v];
                Column(in f, 3f * phi + f.Psi3, sn, cs, out q.Pos, out float nx, out float ny, out float nz, out float g, out _);
                q.Normal = new(nx, ny, nz);
                q.Side = Math.Clamp(cs, -1f, 1f);
                q.Radius = f.Rad;
                q.Z = cs * f.Rad * (1f + f.Shape * (g - 0.5f));  // the surface point's depth, as its screen offset is sin theta
                float m = f.Rad + margin;
                q.Visible = ctx.Screen.X <= 0f || (q.Pos.X > -m && q.Pos.X < ctx.Screen.X + m && q.Pos.Y > -m && q.Pos.Y < ctx.Screen.Y + m);
                q.Holds = true;
                q.Anchor = q.Pos;
                // strand height turned over: a groove (0) pools, a crown (1) sheds; patchy fibre sheds into fibre that holds liquid well
                float hold = adh[r * V + v];
                q.Pool = 1f - 2f * g + CoatAdhesion.Potential(hold);
                q.Slick = CoatAdhesion.Slick(hold);
            }
        }

        CoatDraw.Slopes(ch, R, V, closed, axis);
    }

    /// CPU reference for the GPU film silhouette profile; kept in sync by the coat regression harness.
    internal static float FilmOffset(float th, float hold, float maxDraw)
    {
        float knee = Min(1.5f * hold, 0.8f * maxDraw);
        if (th <= knee) return th;
        float room = maxDraw - knee;
        return knee + room * (1f - Exp(-(th - knee) / room));
    }

    const float KnotSize = 1.75f;  // the fist's radius, in rope radii

    // cross-sections

#if REALDEBUFFS_PROFILE
    internal static long RowBuilds;  // full row cuts made (harness builds only): one per drawn rope per frame, none by the chart
#endif

    int BuildRows(in Cut c, in Look look)
    {
#if REALDEBUFFS_PROFILE
        RowBuilds++;
#endif
        var path = c.Path;
        int count = 0;
        int seg = 0;

        if (c.DomeStart)
        {
            // Tip first. t is how far up the dome: 1 at the very end, 0 where it meets the body.
            for (int i = 0; i < PathRows.DomeT.Length - 1; i++)
                AddRow(path, c.Pn, ref seg, ref count, c.Cap * (1f - PathRows.DomeT[i]), -1f, PathRows.DomeT[i]);
        }

        // The body; a closed loop's last row lands on its first (same position and lay) so the seam closes.
        _bodyFirst = count;
        for (int i = 0; i <= c.BodyRows; i++)
            AddRow(path, c.Pn, ref seg, ref count, c.Arc(i), 0f, 0f);
        _bodyEnd = count;

        if (c.DomeEnd)
        {
            for (int i = PathRows.DomeT.Length - 2; i >= 0; i--)
                AddRow(path, c.Pn, ref seg, ref count, c.VisibleLen - c.Cap * (1f - PathRows.DomeT[i]), +1f, PathRows.DomeT[i]);
        }

        // per-row lay and shading inputs
        for (int i = 0; i < count; i++)
        {
            ref Row r = ref _rows[i];
            float sArc = r.Arc;

            Lay(ref r, in c);

            float tone = 1f + 0.075f * Sin(Tau * sArc * c.ToneRateA + c.Ph3)
                            + 0.055f * Sin(Tau * sArc * c.ToneRateB + c.Ph1 * 1.7f);

            // Fibre grain streaks vary slowly along a strand, so one sample per strand per cross-section suffices.
            float along = sArc * look.GrainRate;
            r.Tone0 = tone * look.TonePrimary   * Grain(in look, 0, along, c.GrainPeriod);
            r.Tone1 = tone * look.ToneSecondary * Grain(in look, 1, along, c.GrainPeriod);
            r.Tone2 = tone * look.ToneTertiary  * Grain(in look, 2, along, c.GrainPeriod);

        }
        return count;
    }

#if REALDEBUFFS_PROFILE
    /// Harness: distance from a closed rope's last body row to its first as drawn; all zero when the seam can't be seen.
    internal bool SeamGap(in StrokePrimitive s, float px, float shortSide, float time,
                          out float psi, out float width, out float tone, out float pos)
    {
        psi = width = tone = pos = 0f;
        if (!s.Closed || Prepare(in s, px, shortSide, time, 1f, out _, out _, out _, out _) < 2) return false;
        ref Row a = ref _rows[_bodyFirst]; ref Row b = ref _rows[_bodyEnd - 1];
        float dp = b.Psi - a.Psi;
        psi = Abs(dp - Round(dp));  // whole turns are no gap
        width = Abs(b.Width - a.Width);
        tone = Max(Abs(b.Tone0 - a.Tone0), Max(Abs(b.Tone1 - a.Tone1), Abs(b.Tone2 - a.Tone2)));
        pos = (b.P - a.P).Length();
        return true;
    }
#endif

    /// The lay phase and width of a cross-section at its arc: what the coat's chart reads as well as the drawing.
    static void Lay(ref Row r, in Cut c)
    {
        float sArc = r.Arc;
        float psi = c.Psi0 + sArc * c.LayRate;
        if (!c.Closed) psi += 0.035f * Sin(Tau * sArc / (c.Diameter * 7.3f) + c.Ph1);  // a lay that isn't machine-perfect
        if (c.Agit > 0.01f) psi += c.Agit * 0.025f * Sin(c.Time * 19f + (c.Closed ? sArc * c.AgitRate : sArc / c.Diameter * 2.1f));
        // Twist: the whole rope turning about its axis. Fixed at both ends, it turns most in the middle.
        if (c.Twist != 0f) psi += c.Twist * (c.Closed ? 1f : Sin(PI * sArc / c.Total));
        r.Psi = psi;

        float wobble = 1f + 0.035f * Sin(Tau * sArc * c.WobbleRate + c.Ph2);
        r.Width = wobble * r.CapW;
    }

    /// Brightness multiplier from one strand's fibre grain along its length; a closed rope blends toward the grain a period back, so the seam meets.
    static float Grain(in Look look, int strand, float along, float period)
    {
        float x = strand * 11.7f + look.GrainOffset;
        float n = Noise.Value(x, along);
        if (period > 0f) n += (Noise.Value(x, along - period) - n) * (along / period);
        return 1f + look.Grain * 2f * (n - 0.5f);
    }


    int _bodyFirst, _bodyEnd;  // the body's rows among _rows: [first, end); a closed rope's last body row is its first again

    void AddRow(StrandPath path, int pn, ref int seg, ref int count, float s, float endSign, float domeT)
    {
        if (count >= MaxRows) return;
        _path.SampleAt(path, pn, ref seg, s, out Vector2 p, out Vector2 t);

        ref Row r = ref _rows[count];
        r.Arc = s;
        r.P = p; r.T = t;
        PathRows.Cap(endSign, domeT, out r.CapW, out r.CapAxial);
        count++;
    }


    /// What every point of one cross-section shares: the frame its surface is cut in.
    readonly struct Frame
    {
        public readonly Vector2 P, T, Perp;
        public readonly float Rad, Psi3, CapW, CapAxial, TiltAround, TiltAlong, Shape;

        public Frame(in Row row, in Look look)
        {
            P = row.P; T = row.T; Perp = new(-row.T.Y, row.T.X);
            Rad = look.Radius * row.Width; Psi3 = 3f * row.Psi; CapW = row.CapW; CapAxial = row.CapAxial;
            Shape = look.Shape;
            // Tilting the normal along the rope turns round ridges diagonal; relative to the tilt round it
            TiltAround = look.Tilt; TiltAlong = look.Tilt * (PI / LayLength);
        }
    }

    /// Rope surface at one angle: position, unit normal (z to viewer), strand height (1 crown, 0 valley), turn; u = sin, co = cos theta, turns3 = 3 theta/tau.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Column(in Frame f, float turns3, float u, float co, out Vector2 pos, out float nx, out float ny, out float nz, out float g, out float fl)
    {
        float x = turns3 - f.Psi3;
        fl = Floor(x);
        float fr = x - fl;
        int li = (int)(fr * RidgeN) & (RidgeN - 1);
        g = RidgeH[li];
        float gd = RidgeD[li];

        // Position: the silhouette is pushed in and out by the strand passing beneath it.
        pos = f.P + f.Perp * (u * (f.Rad * (1f + f.Shape * (g - 0.5f))));

        // Normal: r (the cylinder's) + tilt around (theta-hat) + tilt along (the tangent).
        float tAround = -f.TiltAround * gd;
        float tAlong = f.TiltAlong * gd;
        float a = (u + tAround * co) * f.CapW;
        nx = f.Perp.X * a + f.T.X * (tAlong + f.CapAxial);
        ny = f.Perp.Y * a + f.T.Y * (tAlong + f.CapAxial);
        nz = (co - tAround * u) * f.CapW;
        float inv = 1f / Sqrt(nx * nx + ny * ny + nz * nz + 1e-6f);
        nx *= inv; ny *= inv; nz *= inv;
    }

    // what a rope sheds, and what happens when it is hit

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Fibres working loose and a little dust sifting. Sparse on purpose.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Fibre,
            DensityPer100px: 0.25f,
            SpeedMin: 3f, SpeedMax: 14f,
            LifespanMin: 1.4f, LifespanMax: 2.8f,
            SizeMin: 7f, SizeMax: 14f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, 5f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 14f)),
        new(Role: PrimitiveRole.Dust,
            DensityPer100px: 0.07f,
            SpeedMin: 3f, SpeedMax: 14f,
            LifespanMin: 2.0f, LifespanMax: 3.6f,
            SizeMin: 5f, SizeMax: 10f,
            SpreadRadians: 1.2f,
            BiasVelocity: new Vector2(0f, 5f),
            PrimaryDirection: new Vector2(0f, 1f),
            Gravity: new Vector2(0f, 18f)),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// No sparks: a puff of dust and a spray of fibres.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Fibre, CountMin: 7, CountMax: 13,
            SpeedMin: 70f, SpeedMax: 280f, LifespanMin: 0.9f, LifespanMax: 1.9f,
            SizeMin: 8f, SizeMax: 17f, ConeRadians: 1.3f, Gravity: new Vector2(0f, 110f)),
        new(Role: PrimitiveRole.Dust, CountMin: 2, CountMax: 4,
            SpeedMin: 30f, SpeedMax: 130f, LifespanMin: 0.9f, LifespanMax: 1.7f,
            SizeMin: 14f, SizeMax: 26f, ConeRadians: 1.5f, Gravity: new Vector2(0f, -14f)),
    };
}
