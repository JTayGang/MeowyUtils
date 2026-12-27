namespace RealDebuffs.Effects.Framework;

/// Packs a LiquidField for the GPU's liquid layer (Gpu3D.hlsl, strips): the pool as a height table and a traced-light table, each stream and wet trail as a ribbon, and the bubbles, motes,
/// foam beads, splash sheets and the air under a landing stream as quads. It goes in the batch's own picture, placed where the region draws, so it keeps its place in the draw order.
/// What was per-vertex here (shading, noise, the pool's depth ramp, the waterline's profile) is per-pixel there.
internal static class LiquidDraw
{
    struct Look
    {
        public Liquid L;
        public GpuBatch B;
        public float Alpha, Px, Time, Feather;
        public int Group;
    }

    static readonly Vector3 LiquidWhite = new(0.90f, 0.95f, 0.98f);

    static Vector3 KeyH => Vector3.Normalize(StudioLighting.Key + Vector3.UnitZ);
    static Vector3 FillH => Vector3.Normalize(StudioLighting.Fill + Vector3.UnitZ);

    public static void Draw(ImDrawListPtr dl, LiquidField f, float alpha, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        if (gpu is not { Ready: true } || alpha <= 0.01f || f.Columns < 3) return;
        var b = gpu.Under;
        var k = new Look
        {
            L = f.Liquid, B = b, Alpha = alpha > 1f ? 1f : alpha, Px = f.Px, Time = f.Time,
            Feather = Max(0.8f, ctx.ScreenScale * 0.9f), Group = b.SharedGroup(ColorOverrideParams),
        };
        Sample(f, in k);
        Pool(f, in k);        // what lies under the streams: the body and its light shafts (the shader's layer 0)
        Plunges(f, in k);
        Bubbles(f, in k);
        Motes(f, in k);
        Trails(f, in k);
        for (int i = 0; i < f.Jets.Count; i++) Stream(f.Jets[i], in k);
        Sheets(f, in k);      // and what lies over them: the waterline and foam come with the pool (layer 1), then these
        FoamBubbles(f, in k);
        gpu.PlaceUnderOnce(dl);
    }

    static Vector4 Rgba(in Look k, Vector3 display, float a) => new(display, a * k.Alpha);

    static Vector3 Lit(Vector3 lin) => Matcap.ToDisplay(lin);

    // ---- the light: the key's travel across the screen, and how the water bends it ----

    const float WaterIndex = 1.333f;
    const int Planes = GpuBatch.LuxPlanes;  // depth slices the light is traced to

    // the key light's travel across the screen (y down), its tilt, and how far the water bends it
    static Vector2 AirDirection
    {
        get
        {
            Vector2 d = new(-StudioLighting.Key.X, -StudioLighting.Key.Y);
            float len = d.LengthSquared();
            return len > 1e-4f ? d / Sqrt(len) : Vector2.UnitY;
        }
    }

    static float LightTilt(Vector2 direction)
    {
        float y = Abs(direction.Y) < 0.15f ? (direction.Y < 0f ? -0.15f : 0.15f) : direction.Y;
        return Math.Clamp(direction.X / y, -4f, 4f);
    }

    // Refraction follows the current environment light, so its flat-surface tilt is dynamic too.
    static float FlatTilt(Vector2 airDirection)
    {
        Vector2 t = Refract(0f, airDirection);
        return t.Y > 0.05f ? Math.Clamp(t.X / t.Y, -4f, 4f) : 0f;
    }

    /// The key light after the water bends it, for a surface that falls s px per px to the right (zero if it cannot enter).
    static Vector2 Refract(float s, Vector2 airDirection)
    {
        Vector2 nrm = new Vector2(s, -1f) / Sqrt(1f + s * s);
        float cosI = -Vector2.Dot(nrm, airDirection), eta = 1f / WaterIndex;
        if (cosI <= 0.02f) return default;
        return eta * airDirection + (eta * cosI - Sqrt(1f - eta * eta * (1f - cosI * cosI))) * nrm;
    }

    // ---- the pool ----

    static float[] _y = new float[512], _slope = new float[512];

    /// Surface height and slope at every column, into the batch's table (with the foam, which the waterline carries).
    static void Sample(LiquidField f, in Look k)
    {
        int n = f.Columns;
        if (_y.Length < n) { _y = new float[n]; _slope = new float[n]; }
        for (int i = 0; i < n; i++) _y[i] = f.SurfaceY(i * f.Spacing);
        for (int i = 0; i < n; i++)
        {
            int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, n - 1);
            _slope[i] = (_y[b] - _y[a]) / (f.Spacing * (b - a));
        }
        var t = k.B.PoolSurface(n);
        for (int i = 0; i < t.Length; i++) t[i] = new(_y[i], _slope[i], f.Foam[i], 0f);
    }

    static float SurfaceAt(float x, LiquidField f)
    {
        float u = Math.Clamp(x / f.Spacing, 0f, f.Columns - 1.001f);
        int i = (int)u;
        return Lerp(_y[i], _y[i + 1], (u - i));
    }

    static float[] _lux = new float[Planes * 800], _rayX = new float[800], _rayQ = new float[800], _rayW = new float[800], _rayE = new float[800], _row = new float[800];
    static readonly float[] PlaneD = new float[Planes];
    static int _luxCols, _luxExt;
    static float _luxRest, _luxLevel, _luxWaterTilt;
    static bool _luxOn;

    /// The pool's header, then its light shafts: the key light is traced through the real surface to a few depth slices, so waves focus bright filaments and starve gaps.
    static void Pool(LiquidField f, in Look k)
    {
        var b = k.B; var look = k.L.Look; var ph = k.L.Phys;
        int n = f.Columns; float dx = f.Spacing, px = k.Px, H = f.Size.Y, level = f.Level, rest = H - level;
        float reach = Lerp(80f, 30f, look.Opacity) * px;
        Vector2 airDirection = AirDirection;
        float airTilt = LightTilt(airDirection), waterTilt = FlatTilt(airDirection);
        bool surf = level >= 0.5f * px;

        float gain = look.Caustic * 0.20f * (1f - 0.8f * ph.Viscosity);
        int ext = (int)Ceiling(level * Abs(waterTilt) / dx) + 2, cols = n + 2 * ext;
        _luxOn = false;
        if (gain >= 0.02f && level >= 10f * px && cols <= 1024) Trace(f, in k, ext, cols, airDirection, airTilt, waterTilt, rest, level, reach);
        else gain = 0f;

        Vector3 skin = Lit(look.Thin * (StudioLighting.FillColor * 1.1f + StudioLighting.KeyColor * 0.30f + new Vector3(0.05f)));
        Vector3 deep = Lit(look.Deep * 0.9f);
        Vector3 glow = Lit(Vector3.Lerp(look.Thin, Vector3.One, 0.55f) * StudioLighting.KeyColor * 1.3f), shade = Lit(look.Deep * 0.5f);
        Vector3 sky = Lit(look.Thin * 1.15f + Matcap.EnvAverage * 2f);
        Vector3 key = Lit(StudioLighting.KeyColor * (0.9f + look.Gloss * 0.7f));
        Vector3 under = Lit(Vector3.Lerp(look.Thin, Vector3.One, 0.40f) * (StudioLighting.FillColor * 1.3f + StudioLighting.KeyColor * 0.5f));
        Vector3 white = Lit(Vector3.Lerp(LiquidWhite, look.Thin * 1.6f, Min(0.95f, 0.30f + 1.1f * ph.Viscosity)) * (StudioLighting.FillColor * 1.3f + StudioLighting.KeyColor * 0.55f));
        float sheen = 0.45f + 0.5f * look.Gloss;

        b.SetField(0, new(b.PoolCols, dx, H, px));
        b.SetField(1, new(k.Time, level, rest, k.Alpha));
        b.SetField(2, new(skin, 0.12f + 0.50f * ph.Viscosity));
        b.SetField(3, new(deep, look.Opacity));
        b.SetField(4, new(reach, gain, waterTilt, ext));
        b.SetField(5, new(glow, cols));
        b.SetField(6, new(shade, k.Group));
        b.SetField(7, new(sky, sheen));
        b.SetField(8, new(key, 1f - 0.6f * ph.Viscosity));
        b.SetField(9, new(under, airTilt));
        b.SetField(10, new(white, ph.Foam > 0.01f && surf ? 1f : 0f));
        b.SetField(11, new(surf ? 1f : 0f, 0f, 0f, 0f));
    }

    static void Trace(LiquidField f, in Look k, int ext, int cols, Vector2 airDirection, float airTilt, float waterTilt, float rest, float level, float reach)
    {
        int n = f.Columns; float dx = f.Spacing, W = f.Size.X;
        if (_rayX.Length < cols)
        {
            int m = cols + 64;
            _rayX = new float[m]; _rayQ = new float[m]; _rayW = new float[m]; _rayE = new float[m]; _row = new float[m];
        }
        if (_lux.Length < Planes * cols) _lux = new float[Planes * (cols + 64)];
        Array.Clear(_lux, 0, Planes * cols);

        // each ray: where it enters, which way it is bent, and how much light the tilted surface takes in
        for (int e = 0; e < cols; e++) _rayE[e] = SurfaceAt(Math.Clamp((e - ext) * dx, 0f, W), f) - rest;
        for (int e = 0; e < cols; e++)
        {
            float s = (_rayE[Math.Min(e + 1, cols - 1)] - _rayE[Math.Max(e - 1, 0)]) / (dx * (Math.Min(e + 1, cols - 1) - Math.Max(e - 1, 0)));
            Vector2 t = Refract(s, airDirection);
            _rayX[e] = (e - ext) * dx;
            _rayQ[e] = t.Y > 0.05f ? t.X / t.Y : 0f;
            _rayW[e] = t.Y > 0.05f ? Max(0f, 1f - airTilt * s) : 0f;
        }

        for (int j = 0; j < Planes; j++)
        {
            float d = level * Pow(j / (Planes - 1f), 1.35f);
            PlaneD[j] = d;
            int o = j * cols;
            for (int e = 0; e < cols; e++)
            {
                float b = (_rayX[e] + d * (_rayQ[e] - waterTilt) - _rayE[e] * _rayQ[e]) / dx + ext, w = _rayW[e];
                int c = (int)Floor(b);
                if (c < 0 || c + 1 >= cols) continue;
                float fr = b - c;
                _lux[o + c] += w * (1f - fr); _lux[o + c + 1] += w * fr;
            }
            for (int pass = 0; pass < 2; pass++)  // soften: the rays are only so dense, and real shafts are not razors
            {
                for (int c = 0; c < cols; c++) _row[c] = _lux[o + c];
                for (int c = 1; c + 1 < cols; c++) _lux[o + c] = 0.25f * (_row[c - 1] + _row[c + 1]) + 0.5f * _row[c];
            }
            for (int c = 0; c < cols; c++) k.B.SetLux(j, c, _lux[o + c]);
        }
        (_luxCols, _luxExt, _luxRest, _luxLevel, _luxWaterTilt) = (cols, ext, rest, level, waterTilt);
        _luxOn = true;
    }

    /// How much more (or less) than the plain key light reaches a point in the water; 1 when the shafts are off.
    static float LightAt(float x, float y, float dx)
    {
        float d = y - _luxRest;
        if (!_luxOn || d <= 0f || d >= _luxLevel) return 1f;
        int j = 0;
        while (j + 2 < Planes && PlaneD[j + 1] < d) j++;
        float tj = Saturate((d - PlaneD[j]) / Max(PlaneD[j + 1] - PlaneD[j], 1e-3f));
        float b = Math.Clamp((x - d * _luxWaterTilt) / dx + _luxExt, 0f, _luxCols - 1.001f);
        int c = (int)b; float fr = b - c;
        float a = _lux[j * _luxCols + c] * (1f - fr) + _lux[j * _luxCols + c + 1] * fr;
        float z = _lux[(j + 1) * _luxCols + c] * (1f - fr) + _lux[(j + 1) * _luxCols + c + 1] * fr;
        return Lerp(a, z, tj);
    }

    // ---- quads ----

    /// Air dragged under where a stream lands: a streaky white column that widens, slows and thins with depth.
    static void Plunges(LiquidField f, in Look k)
    {
        var ph = k.L.Phys;
        if (ph.Bubbles <= 0.05f || f.Level < 6f * k.Px) return;
        float px = k.Px;
        Vector3 milk = Lit(Vector3.Lerp(new(0.85f, 0.93f, 1f), k.L.Look.Thin * 1.5f, 0.3f + 0.6f * ph.Viscosity) * (StudioLighting.FillColor * 1.2f + StudioLighting.KeyColor * 0.4f));
        for (int i = 0; i < f.Jets.Count; i++)
        {
            var j = f.Jets[i];
            if (!j.Wet) continue;
            float w0 = j.HitR * 1.25f + 6f * px;
            float reach = Min(f.Size.Y - j.Hit.Y, j.HitR * 3.2f + 42f * px);
            if (reach < 8f * px) continue;
            float strength = Math.Clamp(j.HitR / (12f * px), 0.3f, 1f) * 0.42f * ph.Bubbles;
            Vector2 v = j.PathV[Math.Max(j.Rows - 1, 0)];
            float lean = v.Y > 1f ? Math.Clamp(v.X / v.Y, -0.8f, 0.8f) : 0f;
            float wide = 1.7f * w0 + Abs(lean) * reach * 0.5f + 1f;
            int q = k.B.AddQuad(GpuBatch.QuadPlunge, 0, k.Group, new(j.Hit.X - wide, j.Hit.Y), new(j.Hit.X + wide, j.Hit.Y + reach));
            if (q < 0) return;
            k.B.Strips[q + 2] = new(j.Hit.X, j.Hit.Y, w0, reach);
            k.B.Strips[q + 3] = new(lean, strength * k.Alpha, j.Seed, px);
            k.B.Strips[q + 4] = new(milk, k.Time);
        }
    }

    // bubbles carried under
    static void Bubbles(LiquidField f, in Look k)
    {
        if (f.BubbleCount == 0) return;
        Vector3 rim = Lit(Vector3.Lerp(new(0.8f, 0.92f, 1f), k.L.Look.Thin, 0.35f) * 1.1f);
        Vector3 core = Lit(k.L.Look.Deep * 0.5f);
        var b = k.B; int g = k.Group; var white = Vector3.One;
        for (int i = 0; i < f.BubbleCount; i++)
        {
            ref readonly var bu = ref f.Bubbles[i];
            float r = bu.R, a = Smooth(bu.Age / 0.12f) * (0.55f + 0.45f * k.L.Phys.Bubbles);

            // an air bubble is nearly clear in the middle, with a bright rim where light is totally reflected inside it
            b.AddRadial(0, g, bu.P, r * 0.70f, r * 0.98f, r * 1.20f, Rgba(in k, core, 0.04f * a), Rgba(in k, core, 0.10f * a), Rgba(in k, rim, 0.62f * a), Rgba(in k, rim, 0f));
            if (r < 1.4f * k.Px) continue;
            b.AddRadial(0, g, bu.P + new Vector2(-0.38f, -0.40f) * r, r * 0.14f, r * 0.28f, r * 0.42f, Rgba(in k, white, 0.98f * a), Rgba(in k, white, 0.95f * a), Rgba(in k, white, 0.40f * a), Rgba(in k, white, 0f));  // the key light
            if (r < 2.2f * k.Px) continue;
            b.AddRadial(0, g, bu.P + new Vector2(0.40f, 0.42f) * r, r * 0.10f, r * 0.22f, r * 0.32f, Rgba(in k, rim, 0.5f * a), Rgba(in k, rim, 0.45f * a), Rgba(in k, rim, 0.18f * a), Rgba(in k, rim, 0f));  // the fill, faint, on the far side
        }
    }

    /// Specks hanging in clear water: they drift on a slow current, and flash as they cross a shaft of light.
    static void Motes(LiquidField f, in Look k)
    {
        var look = k.L.Look;
        float clear = (1f - look.Opacity) * (1f - k.L.Phys.Viscosity), px = k.Px, level = f.Level, W = f.Size.X;
        if (clear < 0.1f || level < 24f * px) return;
        int count = (int)(W / (62f * px) * Math.Clamp(level / (120f * px), 0.3f, 1f));
        Vector3 dust = Lit(Vector3.Lerp(look.Thin, Vector3.One, 0.6f) * (StudioLighting.FillColor * 1.2f + StudioLighting.KeyColor * 0.9f));
        for (int i = 0; i < count; i++)
        {
            int h = i * 131 + 17;
            float t = k.Time, p = Hash01(h + 2) * Tau;
            float x = Wrap(Hash01(h) * W + t * (5f + 9f * Hash01(h + 3)) * px + 30f * px * Sin(t * 0.11f + p), W);
            float s = SurfaceAt(x, f), depth = f.Size.Y - s;
            float d = 0.10f + 0.84f * Hash01(h + 1);
            float y = s + depth * d + 4f * px * Sin(t * 0.37f + p);
            float lit = Math.Clamp(LightAt(x, y, f.Spacing) - 0.4f, 0f, 1.6f) / 1.6f;
            float a = clear * (0.10f + 0.36f * lit) * Smooth(d / 0.14f) * Smooth(depth / (30f * px));
            float r = (0.7f + 1.1f * Hash01(h + 4)) * px * (0.8f + 0.5f * lit);
            k.B.AddRadial(0, k.Group, new(x, y), r * 0.5f, r, r * 1.0001f, Rgba(in k, dust, a), Rgba(in k, dust, a * 0.5f), Rgba(in k, dust, 0f), Rgba(in k, dust, 0f));
        }
    }

    /// Beads of air riding on thick foam: each one forms, lasts a moment and pops, at its own time.
    static void FoamBubbles(LiquidField f, in Look k)
    {
        float px = k.Px; int n = f.Columns;
        Vector3 rim = Lit(Vector3.Lerp(new(0.8f, 0.9f, 1f), k.L.Look.Thin, 0.4f) * 0.9f);
        int drawn = 0;
        for (int i = 1; i < n - 1 && drawn < 110; i++)
        {
            float amt = f.Foam[i];
            if (amt < 0.25f) continue;
            for (int s = 0; s < 2; s++)
            {
                int h = i * 91 + s * 577;
                float life = HashRange(h + 1, 0.8f, 1.7f), u = k.Time / life + Hash01(h + 2);
                int cycle = (int)u;
                float born = u - cycle;
                if (Hash01(h + cycle * 31) > amt * 0.8f) continue;
                float env = Sqrt(Sin(PI * born));
                float r = HashRange(h + cycle * 17, 0.9f, 2.6f) * px;
                var at = new Vector2(i * f.Spacing + HashRange(h + cycle * 29, -3.5f, 3.5f) * px, _y[i] - r * 0.3f - Hash01(h + cycle * 7) * 4f * px);
                k.B.AddRadial(1, k.Group, at, r * 0.7f, r, r * 1.25f, Rgba(in k, rim, 0.03f * env), Rgba(in k, rim, 0.10f * env), Rgba(in k, rim, 0.55f * env), Rgba(in k, rim, 0f));
                drawn++;
            }
        }
    }

    /// Water thrown up round a landing stream or a big drop: a thin bright-edged sheet that rises and falls back.
    static void Sheets(LiquidField f, in Look k)
    {
        var look = k.L.Look; var ph = k.L.Phys;
        if (f.Level < 0.5f * k.Px || ph.Splash <= 0.02f) return;
        float px = k.Px, amp = 0.25f + 0.75f * ph.Splash;
        Vector3 wet = Lit(Vector3.Lerp(new(0.88f, 0.95f, 1f), look.Thin * 1.6f, Min(0.9f, 0.2f + 1.1f * ph.Viscosity)) * (StudioLighting.FillColor * 1.4f + StudioLighting.KeyColor * 0.6f));

        for (int i = 0; i < f.Jets.Count; i++)
        {
            var j = f.Jets[i];
            if (!j.Wet) continue;
            float strength = Math.Clamp(j.HitR / (10f * px), 0.25f, 1.2f);
            float height = (j.HitR * 1.05f + 8f * px) * (0.8f + 0.4f * Noise.Value(k.Time * 4f + j.Seed, 1.3f)) * amp;
            Sheet(f, in k, j.Hit.X, j.HitR * 0.95f, j.HitR * 1.6f + 10f * px, height, j.Seed, 0.9f * strength, wet);
        }
        for (int i = 0; i < f.CrownCount; i++)
        {
            ref readonly var c = ref f.Crowns[i];
            float u = c.Age / c.Life, env = Pow(Sin(PI * u), 0.8f);
            Sheet(f, in k, c.X, c.R * 0.8f, c.R * (1.6f + 2.2f * u), c.Height * env * amp, c.Seed, 0.9f * env, wet);
        }
    }

    // one sheet either side of x: tallest against the stream, lower and raggeder further out
    static void Sheet(LiquidField f, in Look k, float x, float halfW, float reach, float height, int seed, float alpha, Vector3 col)
    {
        if (height < 0.8f * k.Px || alpha < 0.02f) return;
        float px = k.Px, x0 = x - halfW - reach, x1 = x + halfW + reach, lo = float.MaxValue, hi = float.MinValue;
        int a = Math.Clamp((int)(x0 / f.Spacing), 0, f.Columns - 1), z = Math.Clamp((int)(x1 / f.Spacing) + 1, 0, f.Columns - 1);
        for (int i = a; i <= z; i++) { lo = Min(lo, _y[i]); hi = Max(hi, _y[i]); }
        int q = k.B.AddQuad(GpuBatch.QuadSheet, 1, k.Group, new(x0, lo - height - 2f * px), new(x1, hi + 2f * px));
        if (q < 0) return;
        k.B.Strips[q + 2] = new(x, halfW, reach, height);
        k.B.Strips[q + 3] = new(seed, alpha * k.Alpha, px, 0f);
        k.B.Strips[q + 4] = new(col, k.Time);
    }

    // ---- ribbons ----

    /// Wet streaks left on the lens by running beads: a faint ribbon that follows their path and dries from the old end.
    static void Trails(LiquidField f, in Look k)
    {
        Vector3 wet = Lit(Vector3.Lerp(k.L.Look.Thin, Vector3.One, 0.35f) * (StudioLighting.FillColor * 1.2f + StudioLighting.KeyColor * 0.4f));
        var b = k.B;
        for (int i = 0; i < f.Trails.Length; i++)
        {
            ref readonly var t = ref f.Trails[i];
            int n = t.Count;
            if (t.Fade <= 0.01f || n < 2) continue;
            float aMax = 0.28f * t.Fade * (0.4f + 0.6f * k.L.Look.Opacity);
            if (!b.BeginRibbon(new GpuBatch.RibbonSpec { Style = GpuBatch.RibbonTrail, Group = k.Group, Alpha = k.Alpha, A = new(wet, 0f) })) return;
            for (int p = 0; p < n; p++)
            {
                Vector2 dv = new(t.Pts[Math.Min(p + 1, n - 1)].X - t.Pts[Math.Max(p - 1, 0)].X, t.Pts[Math.Min(p + 1, n - 1)].Y - t.Pts[Math.Max(p - 1, 0)].Y);
                Vector2 d = dv.LengthSquared() > 1e-4f ? Vector2.Normalize(dv) : Vector2.UnitY;
                float u = p / (float)(n - 1);
                float w = Max(t.Pts[p].Z, 0.7f * k.Px) * (0.45f + 0.55f * u);
                b.AddRibbonRow(new GpuBatch.RibbonRow { P = new(t.Pts[p].X, t.Pts[p].Y), D = new(-d.Y, d.X), Wl = w, Wr = w, Alpha = aMax * Smooth(u * 1.4f) });
            }
            b.EndRibbon();
        }
    }

    // streams

    static void Stream(LiquidJet j, in Look k)
    {
        int rows = j.Rows;
        if (rows < 2) return;
        var ph = k.L.Phys; var look = k.L.Look; var b = k.B;
        float px = k.Px, seed = j.Seed, gloss = look.Gloss, rough = ph.Churn * j.Churn;
        Vector3 foam = Lit(Vector3.Lerp(LiquidWhite, look.Thin * 1.6f, 0.35f + 0.5f * ph.Viscosity) * (StudioLighting.FillColor * 1.4f + StudioLighting.KeyColor * 0.6f));
        Vector3 spark = Lit(StudioLighting.KeyColor * 2.4f), shade = Lit(look.Deep * 0.45f), white = Lit(StudioLighting.KeyColor * 2.2f);
        if (!b.BeginRibbon(new GpuBatch.RibbonSpec
        {
            Style = GpuBatch.RibbonStream, Group = k.Group, Alpha = k.Alpha, Seed = seed, Liquid = look,
            A = new(foam, ph.Foam > 0f ? 1f : 0f), B = new(spark, px), C = new(shade, rough), D = new(white, 0.42f * look.Window / 0.55f),
        })) return;

        for (int i = 0; i < rows; i++)
        {
            Vector2 p = j.Path[i];
            int i0 = i > 0 ? i - 1 : i, i1 = i < rows - 1 ? i + 1 : i;
            Vector2 dv = j.Path[i1] - j.Path[i0];
            float len = dv.Length();
            Vector2 d = len > 1e-3f ? dv / len : Vector2.UnitY;
            Vector2 perp = new(-d.Y, d.X);
            float rad = Max(j.Rad[i], 0.45f), born = j.Born[i];
            float slope = len > 1e-3f ? Math.Clamp((j.Rad[i1] - j.Rad[i0]) / len, -3f, 3f) : 0f;
            float age = Max(k.Time - born, 0f);

            // how rough the water is: fast, thick and churning is ragged and white; slow and thin runs clear
            float turb = j.Churn * ph.Churn * Smooth(rad / (3f * px)) * (0.35f + 0.65f * Min(1f, j.PathV[i].Length() / (900f * px)));
            float gain = ph.Foam * Smooth(age / 0.25f) * Smooth(rad / (4f * px)) * (0.25f + 0.75f * turb);
            float tail = Smooth(j.Rad[i] / (1.3f * px));

            // the two edges are not the same: noise fixed to the parcel, so it stretches as the stream speeds up
            float eL = Math.Clamp(1f + 0.24f * turb * (Noise.Value(born * 7f + seed, 0.37f) + 0.35f * Noise.Value(born * 17f + seed, 2.9f)), 0.6f, 1.5f);
            float eR = Math.Clamp(1f + 0.24f * turb * (Noise.Value(born * 7f + seed + 40f, 1.7f) + 0.35f * Noise.Value(born * 17f + seed + 9f, 4.1f)), 0.6f, 1.5f);

            var row = new GpuBatch.RibbonRow
            {
                P = p, D = perp, Wl = rad * eL, Wr = rad * eR, Skirt = k.Feather, Slope = slope,
                Alpha = tail, Halo = 0.34f * tail * Smooth(rad / (3f * px)),  // the dark line where the water bends the scene behind it
                Born = born, Gain = gain, Gate = Min(1f, rad / (2.5f * px)),
                Gap = i + 1 < rows && j.Born[i] - j.Born[i + 1] > j.GapTime,   // the flow was off here: no water between these rows
            };
            Highlights(j, i, perp, in k, rough, gloss, ref row);
            b.AddRibbonRow(row);
        }
        b.EndRibbon();
    }

    /// Hard highlight lines (key and fill) that shading alone cannot hold; they break up where the water is rough.
    static void Highlights(LiquidJet j, int i, Vector2 perp, in Look k, float rough, float gloss, ref GpuBatch.RibbonRow row)
    {
        float px = k.Px, rad = j.Rad[i];
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 h = pass == 0 ? KeyH : FillH;
            float strength = pass == 0 ? 0.92f : 0.42f * k.L.Look.Window / 0.55f;
            float ax = Vector2.Dot(perp, new(h.X, h.Y));
            float u = ax / Sqrt(ax * ax + h.Z * h.Z);
            float n = Noise.Value(j.Born[i] * 14f + j.Seed + pass * 7f, k.Time * 2.3f);
            float shimmer = 1f - rough * (1f - Smooth(-0.35f, 0.55f, n));  // dashes and gaps, more of them the rougher it runs
            float a = strength * shimmer * (0.4f + 0.6f * gloss) * Smooth(rad / (2.2f * px));
            float w = Max(0.8f * px, rad * (pass == 0 ? 0.09f : 0.12f)) * (0.75f + 0.5f * (0.5f + 0.5f * n));
            var line = new Vector3(u * rad * 0.9f + rough * 0.06f * rad * n, w, a);
            if (pass == 0) row.Key = line; else row.Fill = line;
        }
    }
}
