namespace RealDebuffs.Effects.Framework.Materials;

/// A tentacle as lit 3D geometry: tapered tube, sucker belly, ribbed skin, flowing slime
public sealed class StrokeParasite : IStrokeMaterial, ICoatLayeredHost, ICoatSurfaceProvider
{
    public string Name => "stroke.parasite";
    public string[] NaturalLanguageWords { get; } = { "tentacle", "tentacles", "tendril", "tendrils", "parasite", "parasites" };

    // size ---- wide enough for a limb a sixth of the screen thick, narrow enough to be a thread
    const float MinDiameterFrac = 0.012f, MaxDiameterFrac = 0.180f;
    const float TipFrac = 0.075f;  // diameter at the very tip, as a fraction of the base's
    const int   MaxRows = 1000, MaxPathPoints = 512;
    const float BumpHeightFrac = 0.16f, BumpDisplacement = 1.00f;
    // Margin beyond each sucker's outer edge, then relief fades in over the dorsal surface.
    static readonly float VentralSmoothCos = MathF.Cos(SuckerRowAngle + MathF.Asin(SuckerRadiusFrac) + 0.10f);
    const float VentralFadeCos = 0.55f;

    /// Row spacing (in diameters) the relief wave is tuned to at this size; 0 = too small for relief and cups.
    static float ReliefStepFrac(float diameter, float px) => diameter >= 70f * px ? 0.06f : diameter >= 22f * px ? 0.09f : diameter >= 15f * px ? 0.12f : 0f;

    /// Everything about how this particular tentacle looks, resolved once per Draw.
    struct Look
    {
        public float Diameter, Radius, Fog, Agit, Alpha;
        public float Detail;  // 0..1: how much relief is worth having at this size
    }

    /// One cross-section: what the GPU and the coat chart need to know about it.
    struct Row
    {
        public Vector2 P, T;
        public float Arc;
        public float CapW, CapAxial;  // end-cap shaping, as in Rope: width factor and axial normal
        public float Radius;  // half-width in px, all effects included
        public float Psi;  // angle of the belly line from the view axis
        public float SinA, CosA;  // pitch toward (+) or away (-) from the viewer
        public float Tone;  // slow brightness drift along the strand
        public float Wet;  // 0..1 slime coverage
        public float LumpTilt;  // axial normal tilt from the slime lumps
        public float WX, WRing, BumpAmp;  // relief field: along-strand coordinate and ring radius in cell units
        public bool  On;  // on screen: only these rows are shaded
    }

    /// Per-tentacle, per-frame constants a cross-section needs.
    struct RowParams
    {
        public float Total, VisibleLen, Reveal, Growing;
        public bool Closed;
        public float Diameter, Radius, Px, Depth, Time, Twist, Margin, ScreenW, ScreenH;
        public float FieldScale;  // size of the slime patches and highlight breakup, capped in pixels
        public float Ph1, Ph2, Ph3, Psi0, OffA, OffB, OffC, Scroll, WobbleRate, ToneRateA, ToneRateB, PitchRate, TwistRate;
        public float BumpWave, BumpOff;  // papilla pitch/offset; BumpWave 0 = smooth
    }

    RowParams _rp;
    readonly Row[] _rows = new Row[MaxRows];
    readonly PathRows _path = new(MaxPathPoints);

    // The strand's profile: shared by the drawing and by RadiusAt

    static float BaseDiameter(float widthHint, float depth, float shortSide) =>
        Math.Clamp(widthHint, shortSide * MinDiameterFrac, shortSide * MaxDiameterFrac) * (1f - 0.18f * depth);

    /// Radius multiplier at fraction u of full length: thick root, fine tip.
    static float Taper(float u, bool closed) =>
        closed ? 0.92f : Lerp(TipFrac, 1f, Pow(Saturate(1f - u), 0.78f));

    /// <inheritdoc/>
    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
    {
        float total = Max(1f, s.Path.Length);
        float diameter = BaseDiameter(s.WidthHint, Saturate(s.Depth), shortSide);
        return Max(0.5f, 0.5f * diameter * Taper(arc / total, s.Closed));
    }

    Coat? _layerCoat;
    readonly Dictionary<int, Coat> _cupCoats = new();  // the cups' coats this draw, by the cup's place in the list of sites

    /// Any matter: the coat lies on the body, behind near-side suckers and in front of far-side ones.
    public bool Layers(Coat coat) => true;

    /// Charts: the body (chart 1) and one per cup's skirt and rim; the body is the layer, the cups' are read for their film.
    public void DrawWithCoat(in StrokePrimitive s, in MaterialContext ctx, Coat coat, float alpha)
    {
        _layerCoat = coat.ChartId >= CupChartBase ? null : coat; _cupCoats.Clear();
        if (coat.Siblings is { } parts)
            foreach (var c in parts)
            {
                if (c.ChartId == 1) _layerCoat = c;
                else if (c.ChartId >= CupChartBase) _cupCoats[c.ChartId - CupChartBase] = c;
            }
        try { Draw(in s, in ctx); }
        finally { _layerCoat = null; _cupCoats.Clear(); }
    }

    public bool Carries(Coat coat, Coat layered) => coat.Siblings != null && ReferenceEquals(coat.Siblings, layered.Siblings);

    readonly Vector3[] _line = new Vector3[160], _at = new Vector3[ArmShape.Rows], _belly = new Vector3[ArmShape.Rows];
    readonly float[] _thick = new float[ArmShape.Rows], _along = new float[ArmShape.Rows];

    /// The same arm that stands in the world (Tentacle.hlsl), laid out on the screen: its tip is wherever it has been revealed to. A coat on it shows as the slime it is wet with.
    void OnScreen(FxBatch fx, in StrokePrimitive s, in MaterialContext ctx, float alpha)
    {
        float total = Max(1f, s.Path.Length), shown = total * Saturate(s.Reveal), root = 0.5f * BaseDiameter(s.WidthHint, Saturate(s.Depth), ctx.ShortSide), px = ctx.ScreenScale;
        if (shown < root * 0.6f) return;
        int over = 0;
        foreach (var arm in fx.Arms) if (arm.Over == fx.Over) over++;
        float near = over * 380f, seed = Hash01(s.Seed + 5) * Tau;
        int n = _line.Length;
        for (int i = 0; i < n; i++)
        {
            float arc = shown * (1f - i / (n - 1f));
            s.Path.SampleAtArc(arc, out Vector2 p, out _);
            _line[i] = new(p, near + 0.5f * root * Sin(arc / total * 7f + seed + 0.4f * ctx.Time));
        }
        if (ArmShape.Cut(_line, root, total, _at, _thick, _along) == 0) return;
        // seen from the side and a little below, so that the cups and the spine both show; it rolls slowly as it moves
        float hand = Hash01(s.Seed + 9) < 0.5f ? 1f : -1f;
        for (int r = 0; r < _at.Length; r++)
        {
            Vector3 t = _at[Math.Min(_at.Length - 1, r + 1)] - _at[Math.Max(0, r - 1)];
            Vector2 across = new(-t.Y, t.X);
            across = across.LengthSquared() > 1e-6f ? Vector2.Normalize(across) : Vector2.UnitX;
            float a = hand * (1.05f + 0.38f * Sin(0.31f * ctx.Time + seed)) + s.Twist * 0.9f * (1f - r / (_at.Length - 1f));
            _belly[r] = new(across * Sin(a), Cos(a));
        }
        ArmShape.Face(_at, _belly);
        float slimed = 0f; uint slime = 0xFFFFFFFF;
        if (_layerCoat is { Matter: LiquidMatter m } coat)
        {
            float film = 0f, area = 0f;
            for (int c = 0; c < coat.N * coat.V; c++) { film += coat.M[c]; area += coat.A[c]; }
            slimed = Saturate(film / Max(area * m.Physics.Hold * px, 1e-4f)); slime = Pack(m.Look.Deep.X, m.Look.Deep.Y, m.Look.Deep.Z);
            if (coat.Color is { } own) slime = Pack(own.X, own.Y, own.Z);
        }
        uint tint = s.ColorOverride is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        fx.Tentacle(_at, _thick, _belly, true, alpha, 1f, s.Agitation, 0f, tint, s.ColorOverride.HasValue, slime, slimed, s.Seed, 1.2f * px);
        fx.PlaceTentacles();
    }

    // Without the Fx layer, the older look. This packs the body's cross-sections, the cups' places and the coat's film for Gpu3D.hlsl.

    const float GpuRowFrac = 0.25f;  // body rows every quarter diameter; everything finer is the shader's

    public void Draw(in StrokePrimitive s, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        float alpha = s.Brightness * ctx.Alpha;
        if (s.Path.Count < 2 || alpha <= 0.004f) return;
        if (gpu?.Fx is { } fx) { OnScreen(fx, in s, in ctx, alpha); return; }
        if (gpu is not { Ready: true }) return;
        if (!Setup(in s, ctx.ScreenScale, ctx.ShortSide, ctx.Time, alpha, ctx.ScreenW, ctx.ScreenH, out Look look, out RowParams rp, out Cut cut)) return;
        _rp = rp;
        var chartCut = cut;  // the chart's rows: the film is sampled where the coat simulation lives
        cut.BodyRows = Math.Max(1, (int)Ceiling((cut.BodyEnd - cut.BodyStart) / Max(rp.Diameter * GpuRowFrac, 6f * rp.Px)));
        int n = BuildRows(in cut, in look);
        float px = rp.Px;

        var spec = new GpuBatch.TubeSpec
        {
            Z = gpu.TubeCount * GpuBatch.LayerPx, Alpha = alpha, ReliefOy = rp.BumpOff * 0.37f + 5.3f, BumpWave = rp.BumpWave, Diameter = rp.Diameter,
            Fog = look.Fog, Agit = look.Agit, Seed = s.Seed & 0xFFFF, Px = px, Recolour = ColorOverrideParams,
        };
        bool film = false;
        Span<float> thick = stackalloc float[ChartMaxRows * ChartSectors], arc = stackalloc float[ChartMaxRows];
        int R = 0;
        if (_layerCoat is { Matter: LiquidMatter lm } body && body.N >= 2 && body.N <= ChartMaxRows && body.V == ChartSectors)
        {
            R = body.N; float maxTh = 0f;
            for (int c = 0; c < R * ChartSectors; c++) { thick[c] = body.M[c] / body.A[c]; maxTh = Max(maxTh, thick[c]); }
            var ph = lm.Physics; var look2 = lm.Look;
            if (maxTh >= 0.25f * ph.Hold * px)
            {
                film = true;
                int nb = chartCut.BodyRows + (rp.Closed ? 0 : 1);
                for (int r = 0; r < R; r++) arc[r] = chartCut.Arc(CoatDraw.PickRow(r, R, nb, rp.Closed));
                spec.Hold = ph.Hold * px; spec.MaxDraw = Min(ph.MaxThick, 2.5f * ph.Hold) * px; spec.Dry = ph.WetMin * spec.Hold;
                spec.FilmSlot = gpu.Liquid(new(look2.Thin, look2.Opacity), new(look2.Deep, look2.EdgeOpacity), new(look2.Gloss, look2.Caustic, look2.Env, ph.Absorb));
                PushColorOverride(body.Color); spec.FilmRecolour = ColorOverrideParams; PopColorOverride();
            }
        }
        if (!gpu.BeginTube(in spec)) return;
        gpu.PlaceOnce();

        Span<float> sectors = stackalloc float[ChartSectors];
        int rr = 0;
        for (int i = 0; i < n; i++)
        {
            ref readonly Row r = ref _rows[i];
            int row = gpu.RowCount;
            gpu.AddRow(r.P, r.Radius, r.Arc, r.T, r.SinA, r.CapW, r.Psi, r.Wet, r.Tone, r.LumpTilt, r.WX, r.WRing, r.BumpAmp, r.CapAxial);
            if (!film) continue;
            while (rr < R - 2 && r.Arc > arc[rr + 1]) rr++;
            int ra = rr, rb = rr + 1;
            float span = arc[rb] - arc[ra], t = span > 1e-4f ? Saturate((r.Arc - arc[ra]) / span) : 0f;
            if (rp.Closed && r.Arc > arc[R - 1]) { ra = R - 1; rb = 0; span = arc[0] + rp.Total - arc[R - 1]; t = span > 1e-4f ? Saturate((r.Arc - arc[R - 1]) / span) : 0f; }
            for (int k = 0; k < ChartSectors; k++) sectors[k] = Lerp(thick[ra * ChartSectors + k], thick[rb * ChartSectors + k], t);
            gpu.SetFilm(row, sectors);
        }

        if (look.Diameter >= 15f * px)
        {
            var sites = new SuckerSites(_profileN, in rp);
            Span<float> cell = stackalloc float[CupCells];
            int ordinal = -1, cups = 0;
            while (sites.Next(out float u, out int belt) && (cups < MaxCups || (!rp.Closed && belt == 1)))  // an open arm checks the count once per pair
            {
                ordinal++;
                float k = CupScale(in rp, u, out float refR), rc = SuckerRadiusFrac * refR * k;
                if (k < 0.02f || rc < 1f) continue;
                ReadOnlySpan<float> cupFilm = cell[..0];
                if (film && _cupCoats.TryGetValue(ordinal, out Coat? cc) && cc.Matter is LiquidMatter cl && cc.N == CupRows && cc.V == CupSectors)
                {
                    float maxTh = 0f;
                    for (int i = 0; i < CupCells; i++) { cell[i] = cc.M[i] / cc.A[i]; maxTh = Max(maxTh, cell[i]); }
                    if (maxTh >= 0.25f * cl.Physics.Hold * px) cupFilm = cell;
                }
                gpu.AddCup(u * rp.Total, belt == 0 ? 1f : -1f, rc, cupFilm);
                cups++;
            }
        }

        float wave = rp.BumpWave;
        gpu.EndTube(wave > 0f ? Max(3f * px, 0.4f * wave) : 6f * px, wave > 0f ? Max(2.5f * px, 0.25f * wave) : 6f * px, rp.Radius * 1.4f);

        if (s.TipFlare > 0.001f && !rp.Closed)
        {
            s.Path.SampleAtArc(cut.VisibleLen, out Vector2 tip, out _);
            DrawTip(tip, Max(look.Radius * Taper(cut.Reveal, false), 1.6f * px), Saturate(s.TipFlare), in look, in ctx);
        }
    }

    // Cross-sections

    /// How a tentacle is cut into cross-sections: everything drawing and the coat chart share.
    struct Cut
    {
        public StrandPath Path;
        public int Pn, BodyRows;
        public bool Closed, DomeStart, DomeEnd;
        public float Total, VisibleLen, Reveal, CapStart, CapEnd, BodyStart, BodyEnd;

        /// Arc of body row i, 0..BodyRows.
        public readonly float Arc(int i) => BodyStart + (BodyEnd - BodyStart) * i / BodyRows;
    }

    /// This tentacle's size, detail, look, row parameters and cut, for drawing and the chart alike (false = nothing to show).
    bool Setup(in StrokePrimitive s, float px, float shortSide, float time, float alpha, float screenW, float screenH,
               out Look look, out RowParams rp, out Cut cut)
    {
        look = default; rp = default; cut = default;
        var path = s.Path;
        float reveal = Saturate(s.Reveal);
        if (reveal <= 0.001f) return false;

        float depth = Saturate(s.Depth);
        float agit = Saturate(s.Agitation);
        bool closed = s.Closed;
        int seed = s.Seed;

        float diameter = BaseDiameter(s.WidthHint, depth, shortSide);
        float radius = diameter * 0.5f;
        float total = path.Length;
        float visibleLen = total * reveal;
        if (visibleLen < diameter * 0.8f) return false;

        float stepFrac = ReliefStepFrac(diameter, px);

        look = new Look
        {
            Diameter = diameter,
            Radius = radius,
            Fog = 0.55f * depth,
            Agit = agit,
            Alpha = alpha,
            Detail = Math.Clamp(diameter / (22f * px), 0.4f, 1f),
        };

        int pn = Math.Min(path.Count, MaxPathPoints);
        _path.Prepare(path, pn, closed);

        // Rows are cut finely enough for the coat chart to read the relief; the GPU recuts them coarser
        float step = Math.Clamp(diameter * (stepFrac > 0f ? stepFrac : 0.32f), 3.5f * px, 7.5f * px);

        // how this tentacle moves and looks, reseeded from its seed
        path.SampleAtArc(0f, out Vector2 basePos, out _);
        path.SampleAtArc(total, out Vector2 tipPos, out _);
        float flowSign = closed || tipPos.Y >= basePos.Y ? 1f : -1f;  // slime runs down the screen: toward whichever end is lower

        // Closed loops keep every periodic term to a whole number of cycles, so the seam cannot be found.
        float Rate(float wavelength) => closed ? Max(1f, Round(total / wavelength)) / total : 1f / wavelength;

        rp = new()
        {
            Total = total, VisibleLen = visibleLen, Reveal = reveal, Closed = closed,
            Growing = 1f - Smooth((reveal - 0.90f) / 0.10f),  // the front of a growing tentacle is drawn out to a point
            Diameter = diameter, Radius = radius, Px = px, Depth = depth, Time = time, Twist = s.Twist,
            Margin = diameter * 1.6f, ScreenW = screenW, ScreenH = screenH,
            FieldScale = Min(diameter, 70f * px),
            Ph1 = HashRange(seed + 81, 0f, Tau),
            Ph2 = HashRange(seed + 82, 0f, Tau),
            Ph3 = HashRange(seed + 83, 0f, Tau),
            Psi0 = HashRange(seed + 84, 0f, Tau),
            OffA = HashRange(seed + 85, 0f, 400f),
            OffB = HashRange(seed + 86, 0f, 400f),
            OffC = HashRange(seed + 87, 0f, 400f),
            Scroll = flowSign * (time + s.Phase * 3.1f) * 24f * px,
            WobbleRate = Rate(diameter * 6.4f), ToneRateA = Rate(diameter * 4.3f), ToneRateB = Rate(diameter * 9.1f),
            PitchRate = Rate(diameter * 13f), TwistRate = Rate(diameter * 40f),
            // Surface relief.
            BumpWave = (!closed && stepFrac > 0f) ? Max(2.60f * step, 0.10f * diameter) : 0f,
            BumpOff = HashRange(seed + 91, 0f, 200f),
        };

        // Open: the far end is always a dome (a growing tip shows); the near end is flush if told to be.
        float capEnd = closed ? 0f : radius * Taper(reveal, false);
        float capStart = closed ? 0f : radius;
        bool domeStart = !closed && !s.FlushStart;
        bool domeEnd = !closed;

        float bodyStart = domeStart ? capStart : 0f;
        float bodyEnd = domeEnd ? visibleLen - capEnd : visibleLen;
        step = Max(step, (bodyEnd - bodyStart) / (MaxRows - 16));
        cut = new Cut
        {
            Path = path, Pn = pn, Closed = closed, DomeStart = domeStart, DomeEnd = domeEnd,
            Total = total, VisibleLen = visibleLen, Reveal = reveal, CapStart = capStart, CapEnd = capEnd,
            BodyStart = bodyStart, BodyEnd = bodyEnd,
            BodyRows = Math.Max(1, (int)Ceiling((bodyEnd - bodyStart) / step)),
        };
        return true;
    }

    int _bodyFirst, _bodyEnd;  // the body's rows in _rows, as BuildRows laid them

    int BuildRows(in Cut c, in Look look)
    {
        var path = c.Path;
        int count = 0, seg = 0;
        if (c.DomeStart)
            for (int i = 0; i < PathRows.DomeT.Length - 1; i++)
                AddRow(path, c.Pn, ref seg, ref count, c.CapStart * (1f - PathRows.DomeT[i]), -1f, PathRows.DomeT[i]);

        _bodyFirst = count;
        for (int i = 0; i <= c.BodyRows; i++)
            AddRow(path, c.Pn, ref seg, ref count, c.Arc(i), 0f, 0f);
        _bodyEnd = count;

        if (c.DomeEnd)
            for (int i = PathRows.DomeT.Length - 2; i >= 0; i--)
                AddRow(path, c.Pn, ref seg, ref count, c.VisibleLen - c.CapEnd * (1f - PathRows.DomeT[i]), +1f, PathRows.DomeT[i]);

        for (int i = 0; i < count; i++) FillRow(ref _rows[i], in _rp, in look);
        return count;
    }

    // Coat chart

    const int ChartSectors = 12, ChartMaxRows = Framework.Coat.MaxCells / ChartSectors;
    const float ChartRowStep = 0.6f;  // chart rows are no closer than this many diameters
    readonly Dictionary<int, int> _chartRows = new();

    /// Height of one raised papilla (0..1), also read by the coat surface: a rounded capsule with a valley round it.
    static float PapillaHeight(in Row r, float oy, float cosPhi, float sinPhi)
    {
        float dorsal = Smooth((VentralSmoothCos - cosPhi) / VentralFadeCos);
        if (dorsal <= 0f) return 0f;  // the sucker-bearing underbelly is genuinely smooth

        float x = r.WX + cosPhi * r.WRing;
        float y = oy + sinPhi * r.WRing;

        // A jittered cell field: a random phase per row (no brick offset) and per-cell drift to break up columns.
        const float pitchAlong = 1.48f;
        const float pitchAround = 0.62f;
        int iy = (int)Floor(y / pitchAround);
        int rowSeed = unchecked(iy * 83492791 ^ 0x2C1B3C6D);
        float rowShift = (Hash01(rowSeed) - 0.5f) * pitchAlong;
        int ix = (int)Floor((x - rowShift) / pitchAlong);

        float best = 0f;
        // Row phase and drift are bounded so three axial candidates cover every capsule reaching a sample.
        for (int dxCell = -1; dxCell <= 1; dxCell++)
        {
            int cellX = ix + dxCell;
            int h = unchecked(cellX * 73856093 ^ iy * 19349663 ^ 0x45D9F3B);
            float cx = (cellX + 0.5f) * pitchAlong + rowShift
                     + (Hash01(unchecked(h + 11)) - 0.5f) * (pitchAlong * 0.32f);
            float cy = (iy + 0.5f) * pitchAround
                     + (Hash01(unchecked(h + 17)) - 0.5f) * (pitchAround * 0.30f);
            float shear = (Hash01(unchecked(h + 29)) - 0.5f) * 0.45f;
            float dx = x - cx, dy = y - cy;
            float along = dx + shear * dy;
            float around = dy - shear * dx;

            // Axial length cut 20% (width and height unchanged): rounded ends keep each cord distinct.
            float halfLength = (0.58f + 0.04f * Hash01(unchecked(h + 37))) * 0.80f;
            float halfWidth = 0.19f + 0.025f * Hash01(unchecked(h + 41));
            float widthTaper = 1f - 0.08f * Math.Clamp(along / halfLength, -1f, 1f);
            float halfSegment = Max(0f, halfLength - halfWidth);
            float endDistance = along - Math.Clamp(along, -halfSegment, halfSegment);
            float d2 = endDistance * endDistance + around * around / (widthTaper * widthTaper);
            float radius2 = halfWidth * halfWidth;
            if (d2 >= radius2) continue;

            float edge = 1f - Sqrt(d2 / radius2);
            float dome = edge * edge * (3f - 2f * edge);
            float height = dome * (0.90f + 0.10f * Hash01(unchecked(h + 53)));
            best = Max(best, height);
        }

        // Relief stops before the outer edge of either sucker row and fades over the shoulder.
        return best * dorsal;
    }

    public bool Charts(CoatMatter matter) => matter is LiquidMatter;

    /// Body-frame chart: U along the tentacle, V the body angle phi from the belly line, seen at theta = phi - Psi; rows come from the same Setup and FillRow as drawing.
    // Limit: a cell's area ignores the row's radius, so a thin tip holds as much per cell as the root.
    public void BuildCoatSurfaces(in StrokePrimitive s, in CoatBuildContext ctx, CoatCharts charts)
    {
        if (s.Path.Count < 2) return;
        if (!Setup(in s, ctx.Px, ctx.ShortSide, ctx.Time, 1f, 1e9f, 1e9f, out Look look, out RowParams rp, out Cut cut)) return;
        rp.Margin = 1e9f;  // every chart row is cut whole, on screen or not

        bool closed = cut.Closed;
        float total = cut.Total, diameter = look.Diameter;
        int nb = cut.BodyRows + (closed ? 0 : 1);  // distinct body rows
        if (nb < 2) return;
        float bodyLen = closed ? total : cut.Arc(cut.BodyRows) - cut.Arc(0);

        // rows the share affords after the cups', no finer than ChartRowStep; a count within a fifth of last frame's is kept
        int V = ChartSectors, cupCells = Math.Min(CupChartWish(in rp, ctx.Px), charts.Share * 2 / 5), cap = Math.Min(Math.Min(ChartMaxRows, (charts.Share - cupCells) / V), nb);
        if (cap < 2) return;
        int want = Math.Clamp((int)Round(bodyLen / (ChartRowStep * diameter)) + (closed ? 0 : 1), 2, cap);
        int R = TubeChart.HoldRows(_chartRows, s.Seed, want, cap);
        var ch = charts.Add(1, R, V);
        if (ch == null) return;
        ch.SeamU = closed; ch.SeamV = true; ch.Live = R; ch.SupplyScale = 1f; ch.Sourced = true;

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
            FillRow(ref row, in rp, in look);
            ch.UPos[r] = row.Arc; axis[r] = row.T;
        }
        TubeChart.FillSteps(ch, R, closed, total);
        TubeChart.FillSectors(ch, V, look.Radius);

        Span<float> adh = stackalloc float[R * V], round = stackalloc float[V];
        for (int k = 0; k < V; k++) round[k] = k * (4f / V);  // four lattice cells round the tentacle, wrapping
        CoatAdhesion.Field(s.Seed, ch.UPos.AsSpan(0, R), look.Radius * 6f, round, 4, adh);
        float oy = rp.BumpOff * 0.37f + 5.3f, margin = 20f * ctx.Px;
        bool papillae = rp.BumpWave > 0f && look.Detail > 0.45f;  // BuildBumps' own condition
        for (int r = 0; r < R; r++)
        {
            ref readonly Row row = ref rows[r];
            Vector2 t = row.T, perp = new(-t.Y, t.X);
            for (int v = 0; v < V; v++)
            {
                float phi = Tau * v / V;  // body angle from the belly line
                (float sn, float cs) = SinCos(phi - row.Psi);
                ref var q = ref ch.S[r * V + v];
                float bumpOffset = papillae && row.BumpAmp > 0f
                    ? row.BumpAmp * PapillaHeight(in row, oy, Cos(phi), Sin(phi)) * BumpDisplacement : 0f;
                q.Pos = row.P + perp * (sn * (row.Radius + bumpOffset));
                float across = sn * row.CapW, along = row.CapAxial + (row.LumpTilt - row.SinA * cs) * row.CapW;
                float nx = perp.X * across + t.X * along, ny = perp.Y * across + t.Y * along, nz = row.CosA * cs * row.CapW;
                float inv = 1f / Sqrt(nx * nx + ny * ny + nz * nz + 1e-6f);
                q.Normal = new(nx * inv, ny * inv, nz * inv);
                q.Side = Math.Clamp(cs, -1f, 1f);
                q.Radius = row.Radius + bumpOffset;
                q.Z = cs * (row.Radius + bumpOffset) * row.CosA;
                float m = row.Radius + margin;
                q.Visible = ctx.Screen.X <= 0f || (q.Pos.X > -m && q.Pos.X < ctx.Screen.X + m && q.Pos.Y > -m && q.Pos.Y < ctx.Screen.Y + m);
                q.Holds = true;
                q.Anchor = q.Pos;
                // Raised papillae shed slightly while the small gaps between them retain the liquid coat.
                float hold = adh[r * V + v];
                float poolRelief = papillae && row.BumpAmp > 0f ? 1f - 2f * PapillaHeight(in row, oy, Cos(phi), Sin(phi)) : 0f;
                q.Pool = poolRelief + CoatAdhesion.Potential(hold);
                q.Slick = CoatAdhesion.Slick(hold);
            }
        }
        SupplyMap(in rp, ch, R, V, s.Seed, stackalloc float[R * V]);
        CoatDraw.Slopes(ch, R, V, closed, axis);
        BuildCupCharts(in s, in ctx, in rp, in look, charts, R * V);
    }

    // Cup charts: a small chart on each cup's skirt and rim; the cavity keeps the generic gloss
    const int CupChartBase = 2;  // chart ids: 1 is the body, a cup is this plus its place in the list of sites
    internal const int CupRows = 3, CupSectors = 6, CupCells = CupRows * CupSectors;
    static readonly int[] CupChartRing = { 2, 5, 6 };  // the built rings the rows sit on: the skirt's foot, the skirt, the crest, the rim inside it
    static readonly float[] CupRowPool = { 0.8f, -1f, 0.6f };  // the foot is a fillet (pools), the crest a ridge (sheds), the rim inside it slopes to the cavity
    const float CupChartMinRc = 12f;  // cups smaller than this many px of radius keep the generic gloss: a film on them is too small to see
    const float CupSupply = 0.4f;  // a cup chart's supply, against a strand's

    /// Cells the cups of this tentacle could use (a chart each): what the body leaves out of its share.
    int CupChartWish(in RowParams rp, float px)
    {
        int n = 0;
        var sites = new SuckerSites(_profileN, in rp);
        while (n < MaxCups && sites.Next(out float u, out _))
        {
            float k = CupScale(in rp, u, out float refR);
            if (k >= 0.02f && SuckerRadiusFrac * refR * k >= CupChartMinRc * px) n++;
        }
        return n * CupCells;
    }

    /// One chart per on-screen cup big enough to matter, largest first, while the stroke's share lasts.
    void BuildCupCharts(in StrokePrimitive s, in CoatBuildContext ctx, in RowParams rp, in Look look, CoatCharts charts, int bodyCells)
    {
        int room = Math.Min(charts.Share - bodyCells, charts.CellsLeft);
        if (room < CupCells) return;
        var path = s.Path;
        int pn = Math.Min(path.Count, MaxPathPoints);
        float px = ctx.Px;
        Span<float> uPos = stackalloc float[CupRows], adh = stackalloc float[CupCells], round = stackalloc float[CupSectors];
        Span<Vector2> axis = stackalloc Vector2[CupRows];
        for (int k = 0; k < CupSectors; k++) round[k] = k * (3f / CupSectors);  // three lattice cells round the cup, wrapping

        var sites = new SuckerSites(_profileN, in rp);
        int ordinal = -1;
        while (room >= CupCells && sites.Next(out float u, out int belt))
        {
            ordinal++;
            // size and screen first: the skin under a cup costs far more than either
            float k0 = CupScale(in rp, u, out float refR), rc0 = SuckerRadiusFrac * refR * k0;
            if (k0 < 0.02f || rc0 < CupChartMinRc * px) continue;
            SampleAtFree(path, pn, u * rp.Total, out Vector2 at, out _);
            float m = 3f * rc0;
            if (ctx.Screen.X > 0f && (at.X < -m || at.X > ctx.Screen.X + m || at.Y < -m || at.Y > ctx.Screen.Y + m)) continue;
            if (!CupAt(u, belt, in rp, path, pn, in look, out Row row, out float theta, out float rc, out _)) continue;
            var ch = charts.Add(CupChartBase + ordinal, CupRows, CupSectors);
            if (ch == null) return;
            room -= CupCells;

            var f = new CupFrame(in row, theta, rc);
            ch.SeamU = false; ch.SeamV = true; ch.Live = CupRows; ch.SupplyScale = CupSupply; ch.Sourced = true;
            float rhoSum = 0f;
            for (int r = 0; r < CupRows; r++)
            {
                int ring = CupChartRing[r];
                if (r > 0)
                {
                    int pr = CupChartRing[r - 1];
                    float dr = (CupRho[ring] - CupRho[pr]) * rc, dz = (CupZ[ring] - CupZ[pr]) * f.Lift;
                    uPos[r] = uPos[r - 1] + Sqrt(dr * dr + dz * dz);  // the true step along the profile
                }
                else uPos[0] = 0f;
                ch.UPos[r] = uPos[r]; rhoSum += CupRho[ring] * rc;
            }
            TubeChart.FillSteps(ch, CupRows, false, 0f);
            TubeChart.FillSectors(ch, CupSectors, rhoSum / CupRows);
            CoatAdhesion.Field(unchecked(s.Seed * 53 + ordinal * 7919), uPos, rc * 1.3f, round, 3, adh);

            for (int r = 0; r < CupRows; r++)
            {
                int ring = CupChartRing[r];
                float rho = CupRho[ring] * rc, z = CupZ[ring] * f.Lift;
                (float nR, float nZ) = CupNormal[ring];
                axis[r] = f.T;
                for (int v = 0; v < CupSectors; v++)
                {
                    (float sn, float cs) = SinCos(Tau * v / CupSectors);
                    f.Turn(rho * sn, out Vector3 ncyl, out Vector3 around, out float cT, out _, out _);
                    Vector3 pos = f.Origin + f.Axial * (rho * cs) + ncyl * (f.Skin + z);
                    ref var q = ref ch.S[r * CupSectors + v];
                    q.Pos = new(pos.X, pos.Y);
                    q.Normal = (f.Axial * cs + around * sn) * nR + ncyl * nZ;
                    q.Side = Math.Clamp(cT, -1f, 1f);
                    q.Radius = 0.4f * rc;
                    q.Z = pos.Z;
                    q.Visible = Cos(theta) >= -0.5f;  // a cup well round the back is frozen, not hidden by the body's depth test
                    q.Holds = true;
                    q.Anchor = q.Pos;
                    float hold = adh[r * CupSectors + v];
                    q.Pool = CupRowPool[r] + CoatAdhesion.Potential(hold);
                    q.Slick = CoatAdhesion.Slick(hold);
                    q.Source = r == 0 ? 1f : 0f;  // liquid wells up round the cup's foot, where the skirt meets the skin
                }
            }
            CoatDraw.Slopes(ch, CupRows, CupSectors, false, axis);
        }
    }

    // Supply map: where liquid wells up
    const float SuckerSource = 1f, GlandSource = 2f;  // strength of a sucker's base and of a gland (only ratios matter: the coat fixes the chart's total supply)
    const float GlandSpacing = 2.4f;  // diameters of arm per gland
    const float SkinShare = 0.15f;  // share of supply weeping evenly from all the skin so the back is never dry (0 = sources only)
    const int MaxGlands = 64, MaxSources = 512;

    /// Liquid wells up at every sucker's base (the list the cups come from) and at scattered glands, spread over nearby cells.
    void SupplyMap(in RowParams rp, CoatChart ch, int R, int V, int seed, Span<float> w)
    {
        w.Clear();
        float total = rp.Total;
        int count = 0;
        float given = 0f;  // strength handed out to sites so far
        var sites = new SuckerSites(_profileN, in rp);
        while (count < MaxSources && sites.Next(out float u, out int belt))
        {
            float k = CupScale(in rp, u, out _);
            if (k < 0.02f) continue;
            count++; given += SuckerSource * k;
            Splat(ch, R, V, rp.Closed, total, u * total, belt == 0 ? SuckerRowAngle : -SuckerRowAngle, SuckerSource * k, w);
        }

        // glands have fixed places in arm coordinates, so they appear one by one as it grows
        int glands = Math.Clamp((int)Round(total / (GlandSpacing * rp.Diameter)), 2, MaxGlands);
        for (int j = 0; j < glands; j++)
        {
            float u = (j + 0.15f + 0.7f * Hash01(seed * 131 + j * 17 + 5)) / glands;
            float k = CupScale(in rp, u, out _);
            if (k < 0.02f) continue;
            given += GlandSource * k;
            Splat(ch, R, V, rp.Closed, total, u * total, Hash01(seed * 977 + j * 31 + 11) * Tau, GlandSource * k, w);
        }

        float weep = given > 0f ? SkinShare / (1f - SkinShare) * given / (R * V) : 1f;  // each cell's own: SkinShare of the whole
        for (int r = 0; r < R; r++)
            for (int v = 0; v < V; v++) ch.S[r * V + v].Source = (w[r * V + v] + weep) / ch.UStep[r];  // strength per area: rows are not all one length
    }

    /// Spreads strength at arc and angle phi over the two rows and two sectors enclosing it, so none is lost.
    static void Splat(CoatChart ch, int R, int V, bool closed, float total, float arc, float phi, float strength, Span<float> w)
    {
        float first = ch.UPos[0], last = ch.UPos[R - 1];
        int ra, rb; float t;
        if (closed)
        {
            float gap = first + total - last;  // from the last row round to the first
            arc = first + (arc - first - total * Floor((arc - first) / total));
            if (arc >= last) { ra = R - 1; rb = 0; t = (arc - last) / gap; }
            else { (ra, rb, t) = Between(ch, R, arc); }
        }
        else (ra, rb, t) = Between(ch, R, Math.Clamp(arc, first, last));

        float q = phi / (Tau / V);
        q -= Floor(q / V) * V;
        int v0 = Math.Min((int)q, V - 1), v1 = v0 + 1 == V ? 0 : v0 + 1;
        float f = q - v0, a = Smooth(1f - t) * strength, b = Smooth(t) * strength, fa = Smooth(1f - f), fb = Smooth(f);
        w[ra * V + v0] += a * fa; w[ra * V + v1] += a * fb;
        w[rb * V + v0] += b * fa; w[rb * V + v1] += b * fb;
    }

    /// Chart rows either side of arc (clamped) and how far between them it lies, 0..1.
    static (int, int, float) Between(CoatChart ch, int R, float arc)
    {
        int lo = 0, hi = R - 1;
        while (hi - lo > 1) { int mid = (lo + hi) >> 1; if (ch.UPos[mid] <= arc) lo = mid; else hi = mid; }
        float span = ch.UPos[hi] - ch.UPos[lo];
        return (lo, hi, span > 1e-4f ? Saturate((arc - ch.UPos[lo]) / span) : 0f);
    }

    /// Per cross-section state: width, belly line, wetness, highlights, skin coordinates.
    static void FillRow(ref Row r, in RowParams p, in Look look)
    {
        float sArc = r.Arc;
        bool closed = p.Closed;
        float total = p.Total, time = p.Time, fs = p.FieldScale;

        Vector2 c = r.P;
        // Margin on every side: a tube centred past the bottom or right border can still reach the screen.
        r.On = c.X > -p.Margin && c.Y > -p.Margin && c.X < p.ScreenW + p.Margin && c.Y < p.ScreenH + p.Margin;
        float u = total > 1f ? sArc / total : 0f;
        if (!r.On)
        {
            // Unseen, but the body shades in whole chunks and this row can sit beside a seen one.
            r.Radius = p.Radius * Taper(u, closed) * r.CapW;
            r.SinA = 0f; r.CosA = 1f; r.Psi = 0f; r.Tone = 1f; r.Wet = 0f; r.LumpTilt = 0f;
            r.WX = r.WRing = r.BumpAmp = 0f;
            return;
        }

        // width: taper, a slow muscular swell, slime lumps and perspective; Agitation adds a faster wave.
        float swellPhase = Tau * sArc * p.WobbleRate + p.Ph1;
        float swell = 1f + 0.045f * Sin(swellPhase - time * 1.7f)
                         + 0.030f * look.Agit * Sin(swellPhase - time * 4.7f);

        float lumpField = Smooth((Field(sArc, total, closed, fs * 2.4f, p.OffA, p.Scroll * 0.8f) - 0.46f) / 0.28f);
        float wetField  = 0.55f + 0.45f * Smooth((Field(sArc, total, closed, fs * 3.3f, p.OffB, p.Scroll) - 0.34f) / 0.34f);
        float lump = lumpField * wetField;

        float pitch = (0.40f + 0.22f * look.Agit) * Sin(Tau * sArc * p.PitchRate + p.Ph2 + 0.55f * time);
        r.SinA = Sin(pitch); r.CosA = Cos(pitch);
        float perspective = 1f + 0.18f * r.SinA;

        float tipThin = 1f;
        if (p.Growing > 0.001f && !closed)
        {
            float fromTip = (p.VisibleLen - sArc) / Max(1f, p.Radius * 4.5f);
            tipThin = 1f - 0.5f * p.Growing * (1f - Smooth(fromTip));
        }

        r.Radius = p.Radius * Taper(u, closed) * swell * (1f + 0.16f * lump) * perspective * tipThin * r.CapW;
        r.Wet = wetField;

        // Lump gradient tilts the normal along the tube so a lump shades as a bulge, not a stripe.
        float h = fs * 0.6f;
        float lumpAhead = Smooth((Field(sArc + h, total, closed, fs * 2.4f, p.OffA, p.Scroll * 0.8f) - 0.46f) / 0.28f);
        float lumpBehind = Smooth((Field(sArc - h, total, closed, fs * 2.4f, p.OffA, p.Scroll * 0.8f) - 0.46f) / 0.28f);
        r.LumpTilt = -(lumpAhead - lumpBehind) * 0.85f * wetField;

        // the belly line: turns slowly down the strand, drifts with time, and follows Twist
        float psi = p.Psi0 + Tau * sArc * p.TwistRate + 0.45f * Sin(0.31f * time + p.Ph3);
        if (p.Twist != 0f) psi += p.Twist * (closed ? 1f : Sin(PI * u));
        if (look.Agit > 0.01f) psi += look.Agit * 0.05f * Sin(time * 17f + Tau * sArc * p.ToneRateA * 0.5f);
        r.Psi = psi;

        r.Tone = 1f + 0.07f * Sin(Tau * sArc * p.ToneRateA + p.Ph3) + 0.04f * Sin(Tau * sArc * p.ToneRateB + p.Ph1);

        // relief: the papilla field, in cell units (the shader draws it; the coat chart reads it)
        if (p.BumpWave > 0f && look.Detail > 0.45f)
        {
            float gate = r.CapW * r.CapW;
            // Staggered axial capsules: the field the shader draws as ribs and the coat chart reads as pools
            r.WX = sArc / p.BumpWave + p.BumpOff;
            r.WRing = 0.5f * p.Diameter * Taper(u, false) / p.BumpWave;  // the static radius, so the pattern does not breathe with the swell
            r.BumpAmp = BumpHeightFrac * r.Radius * gate;

        }
        else
        {
            r.WX = r.WRing = r.BumpAmp = 0f;
        }

    }

    /// A slow 0..1 field along the strand scrolling at scroll px (slime creeping downhill).
    static float Field(float sArc, float total, bool closed, float scale, float offset, float scroll)
    {
        float s = sArc - scroll;
        if (!closed) return Noise.Value(s / scale + offset, offset * 0.37f);
        float a = Tau * s / total;
        float rr = total / (Tau * scale);
        return Noise.Value(rr * Cos(a) + offset, rr * Sin(a) + offset * 0.37f);
    }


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

    /// Samples the strand at any arc length by search, so a sucker is evaluated exactly where it belongs.
    void SampleAtFree(StrandPath path, int pn, float s, out Vector2 p, out Vector2 t)
    {
        var arc = path.Arc;
        int lo = 0, hi = pn - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (arc[mid] <= s) lo = mid; else hi = mid - 1;
        }
        int seg = lo;
        _path.SampleAt(path, pn, ref seg, s, out p, out t);
    }

    // Suckers: real geometry, placed in material coordinates

    // Spacing and size go together.
    const float SuckerRadiusFrac = 0.51f;  // cup radius, in tube radii (of the static profile)
    const float SuckerRowAngle   = 0.72f;  // each row sits this far (rad) either side of the belly line
    const float SuckerPitch      = 0.884f;  // spacing along a row, in tube diameters

    // Toward the tip the cups are tiny and a tentacle's point reads as a point whatever is on it
    const float TipThinStart = 0.50f;  // fraction of the arm at which cups start to thin out
    const float TipThinExtra = 1.00f;  // extra tip spacing: 1.0 = twice the spacing there, 0 = off
    const float SuckerFirst      = 1.35f;  // the first cup, in pitches from the root
    const float SuckerLift       = 1.20f;  // how tall a cup stands, in cup radii
    const int   MaxCups          = 96;
    const int   ProfileSteps     = 96;  // resolution of the table that places cups along the taper

    // The cup is a surface of revolution about the skin's normal.
    static readonly float[] CupRhoFull    = { 1.64f, 1.40f, 1.20f, 1.10f, 1.00f, 0.94f, 0.88f, 0.80f, 0.72f, 0.65f, 0.60f, 0.52f, 0.40f, 0.24f, 0.00f };
    static readonly float[] CupZFull      = { 0.00f, 0.00f, 0.02f, 0.14f, 0.34f, 0.54f, 0.70f, 0.80f, 0.78f, 0.66f, 0.48f, 0.30f, 0.19f, 0.15f, 0.20f };
    static readonly float[] CupAlphaFull  = { 0.00f, 0.42f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f, 1.00f };
    // Sky openness per ring: the skirt sits in its own contact shadow, the cavity deep in the cup.
    static readonly float[] CupOpenFull   = { 1.00f, 1.00f, 0.90f, 0.95f, 0.98f, 1.00f, 1.00f, 1.06f, 1.00f, 0.92f, 0.76f, 0.58f, 0.46f, 0.42f, 0.50f };

    /// Which of the full profile's rings are built.
    static readonly int[] CupRings = { 0, 1, 2, 4, 5, 7, 8, 10, 11, 14 };

    static float[] PickRings(float[] full) { var t = new float[CupRings.Length]; for (int i = 0; i < t.Length; i++) t[i] = full[CupRings[i]]; return t; }
    static readonly float[] CupRho = PickRings(CupRhoFull), CupZ = PickRings(CupZFull), CupAlpha = PickRings(CupAlphaFull), CupOpen = PickRings(CupOpenFull);

    /// The profile's outward normal at each ring, as (along rho, along z).
    static readonly (float Rho, float Z)[] CupNormal = ProfileNormals();

    static (float, float)[] NormalsOf(float[] rho, float[] z)
    {
        int n = rho.Length;
        var normals = new (float, float)[n];
        for (int j = 0; j < n; j++)
        {
            int a = Math.Max(0, j - 1), b = Math.Min(n - 1, j + 1);
            float dRho = rho[b] - rho[a], dZ = z[b] - z[a];
            float len = Sqrt(dRho * dRho + dZ * dZ);
            // The profile runs inward over the top of the solid, so its outward normal is (dz, -drho).
            normals[j] = len > 1e-6f ? (dZ / len, -dRho / len) : (0f, 1f);
        }
        normals[n - 1] = (0f, 1f);  // the axis: straight out
        return normals;
    }

    static (float, float)[] ProfileNormals()
    {
        var normals = NormalsOf(CupRhoFull, CupZFull);
        var picked = new (float, float)[CupRings.Length];
        for (int i = 0; i < picked.Length; i++) picked[i] = normals[CupRings[i]];
        return picked;
    }

    readonly float[] _profileN = new float[ProfileSteps + 1];

    /// n(u) for an open arm: cups that fit before fraction u as they shrink with the taper (scaleN: cups per row untapered).
    static void FillProfile(float[] table, float scaleN)
    {
        table[0] = 0f;
        for (int i = 0; i < ProfileSteps; i++)
        {
            float uMid = (i + 0.5f) / ProfileSteps;
            float openUp = 1f + TipThinExtra * Smooth((uMid - TipThinStart) / (1f - TipThinStart));
            table[i + 1] = table[i] + scaleN / (ProfileSteps * Taper(uMid, false) * openUp);
        }
    }

    static float UFromN(float[] table, float n)
    {
        int lo = 0, hi = ProfileSteps;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (table[mid] <= n) lo = mid; else hi = mid;
        }
        float span = table[hi] - table[lo];
        float f = span > 1e-6f ? (n - table[lo]) / span : 0f;
        return (lo + f) / ProfileSteps;
    }

    /// The suckers' places in order, each a fraction of the arm and its belt (0 or 1); drawing and the supply map walk this list.
    ref struct SuckerSites
    {
        readonly float[] _table;
        readonly float _total, _visible, _nTotal;
        readonly int _round;  // cups round a closed loop (a whole number, so the pattern closes on itself); 0 for an open arm
        int _m, _r;

        public SuckerSites(float[] table, in RowParams p)
        {
            _table = table; _total = p.Total; _visible = p.VisibleLen; _m = _r = 0;
            float scaleN = p.Total / (SuckerPitch * p.Diameter);  // cups per row along the whole arm, if it did not taper
            _round = p.Closed ? Math.Max(6, (int)Round(scaleN / Taper(0f, true))) : 0;
            if (_round == 0) FillProfile(table, scaleN);
            _nTotal = _round == 0 ? table[ProfileSteps] : 0f;
        }

        public bool Next(out float u, out int belt)
        {
            u = 0f; belt = _r;
            if (_round > 0)
            {
                if (_m >= _round) return false;
                u = (_m + 0.5f * _r) / _round;
            }
            else
            {
                float n = SuckerFirst + _m + 0.5f * _r;  // the second row sits half a pitch behind the first
                if (n >= _nTotal - 0.6f) return false;
                u = UFromN(_table, n);
                if (u * _total > _visible) return false;  // beyond the growing tip; later ones are further still
            }
            if (++_r == 2) { _r = 0; _m++; }
            return true;
        }
    }

    /// How much of a full cup fits at fraction u (0 past the growing tip or where the arm thins out); refR is the static radius there.
    static float CupScale(in RowParams p, float u, out float refR)
    {
        refR = 0.5f * p.Diameter * Taper(u, p.Closed);
        float grow = p.Closed ? 1f : Smooth((p.VisibleLen - u * p.Total) / (1.7f * refR + 1f));
        float small = Smooth((2f * refR - 6f * p.Px) / (7f * p.Px));  // fades out smoothly as the arm thins to nothing
        return grow * small;
    }

    /// The cup at fraction u in belt rowIndex (0 or 1), if one shows: size k, radius rc, the skin under it, where round the tube it sits.
    bool CupAt(float u, int rowIndex, in RowParams p, StrandPath path, int pn, in Look look, out Row row, out float theta, out float rc, out float k)
    {
        row = default; theta = 0f; rc = 0f;
        float sArc = u * p.Total;

        // Size comes from the static profile, so a cup doesn't pulse with the swell.
        k = CupScale(in p, u, out float refR);
        if (k < 0.02f) return false;
        rc = SuckerRadiusFrac * refR * k;
        if (rc < 1f) return false;

        row.Arc = sArc; row.CapW = 1f; row.CapAxial = 0f;
        SampleAtFree(path, pn, sArc, out row.P, out row.T);
        FillRow(ref row, in p, in look);
        if (!row.On || row.Radius < 1f) return false;

        // Angle round the tube from the view axis; well behind the silhouette it is hidden.
        float belt = rowIndex == 0 ? +SuckerRowAngle : -SuckerRowAngle;
        theta = WrapAngle(belt - row.Psi);
        return Cos(theta) >= -0.72f;
    }

    /// What one cup's vertices share: the tube's frame at the cup and where round it the cup sits.
    readonly struct CupFrame
    {
        public readonly Vector3 Origin, Axial;
        public readonly Vector2 T, Perp;
        public readonly float Sa, Ca, Skin, InvSkin, STh, CTh, Lift;

        public CupFrame(in Row row, float theta, float rc)
        {
            T = row.T; Perp = new(-T.Y, T.X);
            Sa = row.SinA; Ca = row.CosA; Skin = row.Radius; Lift = SuckerLift * rc;  // Skin: sucker rows sit in the deliberately smooth ventral zone
            Axial = new(T.X * Ca, T.Y * Ca, Sa);  // the tube's axis direction in view space
            Origin = new(row.P.X, row.P.Y, 0f);
            (STh, CTh) = SinCos(theta);
            InvSkin = 1f / Skin;
        }

        /// A vertex's part that depends on its offset y (px) round the tube: normal (ncyl), round direction, cosine cT, turn d as sD, cD (y turns the radial direction by y/R).
        public void Turn(float y, out Vector3 ncyl, out Vector3 round, out float cT, out float sD, out float cD)
        {
            float d = y * InvSkin;
            if (Abs(d) <= 1.2f)
            {
                // Taylor series to d^9 and d^10: good to ~2e-7 for |d| <= 1.2, the range of any cup on a tube.
                float d2 = d * d;
                sD = d * (1f + d2 * (-1f / 6f + d2 * (1f / 120f + d2 * (-1f / 5040f + d2 * (1f / 362880f)))));
                cD = 1f + d2 * (-0.5f + d2 * (1f / 24f + d2 * (-1f / 720f + d2 * (1f / 40320f + d2 * (-1f / 3628800f)))));
            }
            else (sD, cD) = SinCos(d);
            float sT = STh * cD + CTh * sD;
            cT = CTh * cD - STh * sD;
            ncyl = new(Perp.X * sT - T.X * Sa * cT, Perp.Y * sT - T.Y * Sa * cT, Ca * cT);
            round = new(Perp.X * cT + T.X * Sa * sT, Perp.Y * cT + T.Y * Sa * sT, -Ca * sT);
        }
    }

    static float WrapAngle(float a)
    {
        a %= Tau;
        if (a > PI) a -= Tau;
        else if (a < -PI) a += Tau;
        return a;
    }

    // Tip

    static readonly uint TipSlime = Pack(0.82f, 0.95f, 0.55f);

    static void DrawTip(Vector2 tip, float bar, float k, in Look look, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        // A slime bead on a still-reaching tentacle tip: a hard pinprick glint and the faintest sheen.
        uint halo = WithAlpha(TipSlime, 0.11f * k * look.Alpha);
        uint clear = WithAlpha(TipSlime, 0f);
        uint pip = WithAlpha(Pack(1.00f, 1.00f, 0.92f), 0.90f * k * look.Alpha);
        Span<float> rr = stackalloc float[2] { bar * 0.9f, bar * 2.3f };
        Span<uint> cc = stackalloc uint[2] { halo, clear };
        MeshBuilder.Scratch.Radial(tip, pip, 10, rr, cc, 0f, 1f, 0, 0f);
        MeshBuilder.Scratch.Flush(ctx.Gpu);
    }

    // What a tentacle sheds, and what happens when it is hit

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Thick slime that runs, pools and hangs in long strings; the matter is whatever the Goop slot holds.
    static readonly StrokeEmission[] Shed =
    {
        StrokeEmission.Coated(PrimitiveRole.Goop, supply: 1.3f, clump: 0.7f),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// A splatter of slime flung off the point of impact.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Goop, CountMin: 4, CountMax: 7,
            SpeedMin: 150f, SpeedMax: 470f, LifespanMin: 1.3f, LifespanMax: 2.0f,
            SizeMin: 2.8f, SizeMax: 5.8f, ConeRadians: 1.25f, Gravity: new Vector2(0f, 1500f)),
    };
}
