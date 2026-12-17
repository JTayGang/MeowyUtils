// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Systems/Liquid/LiquidDraw.cs. Everything below the closing marker is byte-identical to the source. ----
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

/// Draws a LiquidField (pool, surface, foam, bubbles, streams) shaded by its liquid's table; the pool half is in LiquidDraw.Pool.cs.
internal static partial class LiquidDraw
{
    const int Half = 8;  // a stream's cross-section: Half + 1 visible vertices, and a soft-edge vertex each side

    struct Look
    {
        public Liquid L;
        public float Alpha, Dye, Px, Time, Feather;
        public bool Over;
        public Vector2 Uv;
    }

    static readonly MeshBuilder Mb = new();

    static readonly float[] HalfSin = HalfTable(false), HalfCos = HalfTable(true);
    static float[] HalfTable(bool cos)
    {
        var t = new float[Half + 1];
        for (int c = 0; c <= Half; c++) { float th = PI * (c / (float)Half - 0.5f); t[c] = cos ? Cos(th) : Sin(th); }
        return t;
    }

    static Vector3 KeyH => Vector3.Normalize(StudioLighting.Key + Vector3.UnitZ);
    static Vector3 FillH => Vector3.Normalize(StudioLighting.Fill + Vector3.UnitZ);

    public static void Draw(ImDrawListPtr dl, LiquidField f, float alpha, in MaterialContext ctx)
    {
        if (alpha <= 0.01f || f.Columns < 3) return;
        var k = new Look
        {
            L = f.Liquid, Alpha = alpha > 1f ? 1f : alpha, Px = f.Px, Time = f.Time,
            Feather = Max(0.8f, ctx.ScreenScale * 0.9f),
            Over = ColorOverrideActive, Dye = ColorOverrideChroma, Uv = MeshDraw.WhiteUv(ctx.Time),
        };
        Sample(f);

        Mb.Clear();
        Body(f, in k);
        Shafts(f, in k);
        Plunges(f, in k);
        Mb.Flush(dl, k.Uv);

        Bubbles(dl, f, in k);
        Motes(dl, f, in k);
        Trails(f, in k);
        for (int i = 0; i < f.Jets.Count; i++) Stream(f.Jets[i], in k);
        Mb.Flush(dl, k.Uv);

        Surface(f, in k);
        Foam(f, in k);
        Sheets(f, in k);
        Mb.Flush(dl, k.Uv);
        FoamBubbles(dl, f, in k);
    }

    static uint Col(in Look k, Vector3 display, float a)
    {
        if (k.Dye > 0f) display = BoostSaturation(display, k.Dye, SoftDye);
        return Tint(Pack(display), a * k.Alpha, k.Over);
    }

    static Vector3 Lit(Vector3 lin) => Matcap.ToDisplay(lin);

    /// Wet streaks left on the lens by running beads: a faint ribbon that follows their path and dries from the old end.
    static void Trails(LiquidField f, in Look k)
    {
        Vector3 wet = Lit(Vector3.Lerp(k.L.Look.Thin, Vector3.One, 0.35f) * (StudioLighting.FillColor * 1.2f + StudioLighting.KeyColor * 0.4f));
        for (int i = 0; i < f.Trails.Length; i++)
        {
            ref readonly var t = ref f.Trails[i];
            int n = t.Count;
            if (t.Fade <= 0.01f || n < 2) continue;
            float aMax = 0.28f * t.Fade * (0.4f + 0.6f * k.L.Look.Opacity);
            Mb.Reserve(n * 3, (n - 1) * 12);
            int v = Mb.Vertices;
            for (int p = 0; p < n; p++)
            {
                Vector2 at = new(t.Pts[p].X, t.Pts[p].Y);
                Vector2 dv = new(t.Pts[Math.Min(p + 1, n - 1)].X - t.Pts[Math.Max(p - 1, 0)].X, t.Pts[Math.Min(p + 1, n - 1)].Y - t.Pts[Math.Max(p - 1, 0)].Y);
                Vector2 d = dv.LengthSquared() > 1e-4f ? Vector2.Normalize(dv) : Vector2.UnitY;
                Vector2 perp = new(-d.Y, d.X);
                float u = p / (float)(n - 1);
                float w = Max(t.Pts[p].Z, 0.7f * k.Px) * (0.45f + 0.55f * u);
                Mb.VertexReserved(at - perp * w, Col(in k, wet, 0f));
                Mb.VertexReserved(at, Col(in k, wet, aMax * Smooth(u * 1.4f)));
                Mb.VertexReserved(at + perp * w, Col(in k, wet, 0f));
            }
            for (int p = 0; p + 1 < n; p++)
            {
                int a0 = v + p * 3, b0 = a0 + 3;
                Mb.QuadReserved(a0, a0 + 1, b0, b0 + 1);
                Mb.QuadReserved(a0 + 1, a0 + 2, b0 + 1, b0 + 2);
            }
        }
    }

    // streams

    static void Stream(LiquidJet j, in Look k)
    {
        int rows = j.Rows;
        if (rows < 2) return;
        var lm = k.L.Matcap; var ph = k.L.Phys;
        float px = k.Px, seed = j.Seed;
        int stride = Half + 3;

        Mb.Reserve(rows * (stride + 6), (rows - 1) * ((stride - 1) + 4) * 6);
        int first = Mb.Vertices;
        Vector3 foam = Lit(Vector3.Lerp(new(0.90f, 0.95f, 0.98f), k.L.Look.Thin * 1.6f, 0.35f + 0.5f * ph.Viscosity) * (StudioLighting.FillColor * 1.4f + StudioLighting.KeyColor * 0.6f));
        Vector3 spark = Lit(StudioLighting.KeyColor * 2.4f);
        Vector3 shade = Lit(k.L.Look.Deep * 0.45f);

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
            uint halo = Col(in k, shade, 0.34f * tail * Smooth(rad / (3f * px)));  // the dark line where the water bends the scene behind it

            for (int c = 0; c <= Half; c++)
            {
                float sn = HalfSin[c], cs = HalfCos[c];
                Vector2 nxy = perp * sn - d * slope;
                Vector3 nrm = Vector3.Normalize(new(nxy.X, nxy.Y, cs));
                Vector4 lit = lm.Sample(nrm.X, nrm.Y);
                Vector3 col = new(lit.X, lit.Y, lit.Z);
                float a = lit.W;
                if (gain > 0.01f)
                {
                    // white water: streaks that stretch along the flow, at three scales
                    float w = 0.5f + 0.30f * Noise.Value(sn * 2.1f + seed * 0.37f, born * 4f) + 0.22f * Noise.Value(sn * 4.7f - seed * 0.21f, born * 11f) + 0.16f * Noise.Value(sn * 9.3f + seed, born * 27f);
                    float ae = Smooth(0.38f, 0.85f, w) * gain;
                    col = Vector3.Lerp(col, foam, ae * 0.85f);
                    a += (1f - a) * ae * 0.70f;
                    a *= 1f - 0.45f * Smooth(0.82f, 0.97f, 0.5f + 0.5f * Noise.Value(sn * 3.3f + seed * 0.6f, born * 19f)) * gain;  // gaps in the froth
                }
                float sp = ph.Foam > 0f ? Smooth(0.80f, 0.97f, 0.5f + 0.5f * Noise.Value(sn * 6.5f + seed * 0.3f, born * 33f + 3f)) * Min(1f, rad / (2.5f * px)) * k.L.Look.Gloss : 0f;
                if (sp > 0.01f) { col = Vector3.Lerp(col, spark, sp * 0.85f); a = Max(a, 0.55f * sp); }
                Vector2 at = p + perp * (sn * rad * (sn < 0f ? eL : eR));
                Mb.VertexReserved(at, Col(in k, col, a * tail));
            }
            float edge = rad * Max(eL, eR) + k.Feather;
            Vector2 el = p - perp * edge, er = p + perp * edge;
            Mb.VertexReserved(el, halo);
            Mb.VertexReserved(er, halo);
        }

        for (int i = 0; i + 1 < rows; i++)
        {
            if (j.Born[i] - j.Born[i + 1] > j.GapTime) continue;  // the flow was off here: no water between these rows
            int a = first + i * stride, b = a + stride;
            for (int c = 0; c < Half; c++) Mb.QuadReserved(a + c, a + c + 1, b + c, b + c + 1);
            Mb.QuadReserved(a + Half + 1, a, b + Half + 1, b);  // left skirt
            Mb.QuadReserved(a + Half, a + Half + 2, b + Half, b + Half + 2);  // right skirt
        }

        Highlights(j, in k);
    }

    /// Hard highlight lines (key and fill) that per-vertex shading cannot hold; they break up where the water is rough.
    static void Highlights(LiquidJet j, in Look k)
    {
        int rows = j.Rows;
        float px = k.Px;
        Vector3 white = Lit(StudioLighting.KeyColor * 2.2f);
        Vector3 cool = Lit(new Vector3(0.78f, 0.92f, 1f) * 1.2f);
        float gloss = k.L.Look.Gloss, rough = k.L.Phys.Churn * j.Churn;

        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 h = pass == 0 ? KeyH : FillH;
            Vector3 colr = pass == 0 ? white : cool;
            float strength = pass == 0 ? 0.92f : 0.42f * k.L.Look.Window / 0.55f;
            int first = Mb.Vertices;
            Mb.Reserve(rows * 3, (rows - 1) * 12);
            for (int i = 0; i < rows; i++)
            {
                Vector2 p = j.Path[i];
                int i0 = i > 0 ? i - 1 : i, i1 = i < rows - 1 ? i + 1 : i;
                Vector2 dv = j.Path[i1] - j.Path[i0];
                float len = dv.Length();
                Vector2 d = len > 1e-3f ? dv / len : Vector2.UnitY;
                Vector2 perp = new(-d.Y, d.X);
                float rad = j.Rad[i];

                float ax = Vector2.Dot(perp, new(h.X, h.Y));
                float u = ax / Sqrt(ax * ax + h.Z * h.Z);
                float n = Noise.Value(j.Born[i] * 14f + j.Seed + pass * 7f, k.Time * 2.3f);
                float shimmer = 1f - rough * (1f - Smooth(-0.35f, 0.55f, n));  // dashes and gaps, more of them the rougher it runs
                float a = strength * shimmer * (0.4f + 0.6f * gloss) * Smooth(rad / (2.2f * px));
                float w = Max(0.8f * px, rad * (pass == 0 ? 0.09f : 0.12f)) * (0.75f + 0.5f * (0.5f + 0.5f * n));
                Vector2 c = p + perp * (u * rad * 0.9f + rough * 0.06f * rad * n);
                Mb.VertexReserved(c - perp * w, Col(in k, colr, 0f));
                Mb.VertexReserved(c, Col(in k, colr, a));
                Mb.VertexReserved(c + perp * w, Col(in k, colr, 0f));
            }
            for (int i = 0; i + 1 < rows; i++)
            {
                if (j.Born[i] - j.Born[i + 1] > j.GapTime) continue;
                int a0 = first + i * 3, b0 = a0 + 3;
                Mb.QuadReserved(a0, a0 + 1, b0, b0 + 1);
                Mb.QuadReserved(a0 + 1, a0 + 2, b0 + 1, b0 + 2);
            }
        }
    }

    // The pool: body, surface, foam, bubbles and light shafts

    const float WaterIndex = 1.333f;
    const int Planes = 8;  // depth slices the light is traced to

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

    static float[] _y = new float[512], _slope = new float[512];

    /// Surface height and slope at every column.
    static void Sample(LiquidField f)
    {
        int n = f.Columns;
        if (_y.Length < n) { _y = new float[n]; _slope = new float[n]; }
        for (int i = 0; i < n; i++) _y[i] = f.SurfaceY(i * f.Spacing);
        for (int i = 0; i < n; i++)
        {
            int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, n - 1);
            _slope[i] = (_y[b] - _y[a]) / (f.Spacing * (b - a));
        }
    }

    static float SurfaceAt(float x, LiquidField f)
    {
        float u = Math.Clamp(x / f.Spacing, 0f, f.Columns - 1.001f);
        int i = (int)u;
        return Lerp(_y[i], _y[i + 1], (u - i));
    }

    /// The key light after the water bends it, for a surface that falls s px per px to the right (zero if it cannot enter).
    static Vector2 Refract(float s, Vector2 airDirection)
    {
        Vector2 nrm = new Vector2(s, -1f) / Sqrt(1f + s * s);
        float cosI = -Vector2.Dot(nrm, airDirection), eta = 1f / WaterIndex;
        if (cosI <= 0.02f) return default;
        return eta * airDirection + (eta * cosI - Sqrt(1f - eta * eta * (1f - cosI * cosI))) * nrm;
    }

    // the pool

    static void Body(LiquidField f, in Look k)
    {
        var look = k.L.Look; var ph = k.L.Phys;
        int n = f.Columns; float dx = f.Spacing, px = k.Px, H = f.Size.Y;
        const int R = 8;
        ReadOnlySpan<float> rows = [0f, 3f, 9f, 20f, 38f, 64f, 100f, 1e5f];

        // light is absorbed with depth, so the tint closes on the deep colour exponentially
        float reach = Lerp(80f, 30f, look.Opacity) * px;
        Vector3 skin = Lit(look.Thin * (StudioLighting.FillColor * 1.1f + StudioLighting.KeyColor * 0.30f + new Vector3(0.05f)));
        Vector3 deep = Lit(look.Deep * 0.9f);
        float aTop = 0.12f + 0.50f * ph.Viscosity, aDeep = look.Opacity;

        Span<float> zr = stackalloc float[R];
        for (int r = 0; r < R; r++) zr[r] = 1f - Exp(-rows[r] * px / reach);

        Mb.Reserve(n * R, (n - 1) * (R - 1) * 6);
        int first = Mb.Vertices;
        for (int i = 0; i < n; i++)
        {
            float y0 = _y[i], x = i * dx, fade = Smooth((H - y0) / (7f * px));
            for (int r = 0; r < R; r++)
            {
                float y = y0 + rows[r] * px, z = zr[r];
                if (y > H) { y = H; z = 1f - Exp(-(H - y0) / reach); }
                Mb.VertexReserved(new(x, y), Col(in k, Vector3.Lerp(skin, deep, z), Lerp(aTop, aDeep, z) * fade));
            }
        }
        Mb.StitchGrid(first, n, R);
    }

    // light shafts: the key light is traced through the real surface to a few depth slices, so waves focus bright filaments and starve gaps

    static float[] _lux = new float[Planes * 800], _rayX = new float[800], _rayQ = new float[800], _rayW = new float[800], _rayE = new float[800], _row = new float[800];
    static readonly float[] PlaneD = new float[Planes];
    static int _luxCols, _luxExt;
    static float _luxRest, _luxLevel, _luxReach, _luxWaterTilt;
    static bool _luxOn;

    static void Shafts(LiquidField f, in Look k)
    {
        _luxOn = false;
        var look = k.L.Look;
        float gain = look.Caustic * 0.20f * (1f - 0.8f * k.L.Phys.Viscosity);
        float px = k.Px, level = f.Level;
        if (gain < 0.02f || level < 10f * px) return;

        int n = f.Columns; float dx = f.Spacing, W = f.Size.X, rest = f.Size.Y - level;
        Vector2 airDirection = AirDirection;
        float airTilt = LightTilt(airDirection);
        float waterTilt = FlatTilt(airDirection);
        int ext = (int)Ceiling(level * Abs(waterTilt) / dx) + 2, cols = n + 2 * ext;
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
        }
        _luxCols = cols; _luxExt = ext; _luxRest = rest; _luxLevel = level; _luxWaterTilt = waterTilt;
        _luxReach = Lerp(80f, 30f, look.Opacity) * px;
        _luxOn = true;

        Vector3 glow = Lit(Vector3.Lerp(look.Thin, Vector3.One, 0.55f) * StudioLighting.KeyColor * 1.3f);
        Vector3 shade = Lit(look.Deep * 0.5f);
        int lo = Math.Max(1, ext - (int)Ceiling(level * Abs(waterTilt) / dx) - 1), hi = Math.Min(cols - 2, ext + n), span = (hi - lo) / 2 + 2;  // every second bin: the light is soft enough
        Mb.Reserve(Planes * span, (span - 1) * (Planes - 1) * 6);
        int first = Mb.Vertices;
        for (int j = 0; j < Planes; j++)
        {
            float d = PlaneD[j], sink = 1f - d / level;
            float strength = gain * Exp(-d / (0.9f * _luxReach)) * Smooth(d / (4f * px));
            for (int q = 0; q < span; q++)
            {
                int c = Math.Min(lo + 2 * q, cols - 2);
                float x = (c - ext) * dx + d * waterTilt, lux = _lux[j * cols + c];
                float over = Min(Max(lux - 1f, 0f), 2.5f);
                float lift = Min(0.32f, strength * 0.42f * over / (1f + 0.3f * over));
                float dim = strength * 0.30f * Min(Max(1f - lux, 0f), 1f);
                Mb.VertexReserved(new(x, rest + d + (SurfaceAt(x, f) - rest) * sink), lift >= dim ? Col(in k, glow, lift) : Col(in k, shade, dim));
            }
        }
        Mb.StitchGrid(first, Planes, span);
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

    /// Air dragged under where a stream lands: a streaky white column that widens, slows and thins with depth.
    static void Plunges(LiquidField f, in Look k)
    {
        var ph = k.L.Phys;
        if (ph.Bubbles <= 0.05f || f.Level < 6f * k.Px) return;
        const int Rz = 14, Cx = 7;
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

            Mb.Reserve(Rz * Cx, (Rz - 1) * (Cx - 1) * 6);
            int first = Mb.Vertices;
            for (int r = 0; r < Rz; r++)
            {
                float u = r / (Rz - 1f), z = reach * Pow(u, 1.2f);
                float w = w0 * (0.8f + 0.9f * u), cx = j.Hit.X + lean * reach * 0.5f * (1f - Exp(-u * 2.5f));
                float fade = Exp(-1.9f * u) * (1f - u) * Smooth(z / (3f * px));
                for (int c = 0; c < Cx; c++)
                {
                    float q = c / (Cx - 1f) * 2f - 1f;
                    float streak = 0.55f + 0.45f * Noise.Value(q * 2.6f + j.Seed * 0.37f, z / (16f * px) - k.Time * 1.5f);  // bubbles stream down the column
                    float a = strength * fade * Pow(1f - q * q, 1.3f) * streak;
                    Mb.VertexReserved(new(cx + q * w, j.Hit.Y + z), Col(in k, milk, a));
                }
            }
            Mb.StitchGrid(first, Rz, Cx);
        }
    }

    // bubbles carried under

    static void Bubbles(ImDrawListPtr dl, LiquidField f, in Look k)
    {
        if (f.BubbleCount == 0) return;
        Span<float> rr = stackalloc float[3];
        Span<uint> cc = stackalloc uint[3];
        Vector3 rim = Lit(Vector3.Lerp(new(0.8f, 0.92f, 1f), k.L.Look.Thin, 0.35f) * 1.1f);
        Vector3 core = Lit(k.L.Look.Deep * 0.5f);
        for (int i = 0; i < f.BubbleCount; i++)
        {
            ref readonly var b = ref f.Bubbles[i];
            float r = b.R, a = Smooth(b.Age / 0.12f) * (0.55f + 0.45f * k.L.Phys.Bubbles);

            // an air bubble is nearly clear in the middle, with a bright rim where light is totally reflected inside it
            rr[0] = r * 0.70f; rr[1] = r * 0.98f; rr[2] = r * 1.20f;
            cc[0] = Col(in k, core, 0.10f * a); cc[1] = Col(in k, rim, 0.62f * a); cc[2] = Col(in k, rim, 0f);
            MeshDraw.Radial(dl, b.P, k.Uv, Col(in k, core, 0.04f * a), 10, rr, cc, 0f, 1f, 0, 0f);

            if (r < 1.4f * k.Px) continue;
            rr[0] = r * 0.14f; rr[1] = r * 0.28f; rr[2] = r * 0.42f;
            cc[0] = Col(in k, Vector3.One, 0.95f * a); cc[1] = Col(in k, Vector3.One, 0.40f * a); cc[2] = Col(in k, Vector3.One, 0f);
            MeshDraw.Radial(dl, b.P + new Vector2(-0.38f, -0.40f) * r, k.Uv, Col(in k, Vector3.One, 0.98f * a), 6, rr, cc, 0f, 1f, 0, 0f);  // the key light
            if (r < 2.2f * k.Px) continue;
            rr[0] = r * 0.10f; rr[1] = r * 0.22f; rr[2] = r * 0.32f;
            cc[0] = Col(in k, rim, 0.45f * a); cc[1] = Col(in k, rim, 0.18f * a); cc[2] = Col(in k, rim, 0f);
            MeshDraw.Radial(dl, b.P + new Vector2(0.40f, 0.42f) * r, k.Uv, Col(in k, rim, 0.5f * a), 6, rr, cc, 0f, 1f, 0, 0f);  // the fill, faint, on the far side
        }
    }

    /// Specks hanging in clear water: they drift on a slow current, and flash as they cross a shaft of light.
    static void Motes(ImDrawListPtr dl, LiquidField f, in Look k)
    {
        var look = k.L.Look;
        float clear = (1f - look.Opacity) * (1f - k.L.Phys.Viscosity), px = k.Px, level = f.Level, W = f.Size.X;
        if (clear < 0.1f || level < 24f * px) return;
        int count = (int)(W / (62f * px) * Math.Clamp(level / (120f * px), 0.3f, 1f));
        Span<float> rr = stackalloc float[2];
        Span<uint> cc = stackalloc uint[2];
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
            rr[0] = r * 0.5f; rr[1] = r;
            cc[0] = Col(in k, dust, a * 0.5f); cc[1] = Col(in k, dust, 0f);
            MeshDraw.Radial(dl, new(x, y), k.Uv, Col(in k, dust, a), 6, rr, cc, 0f, 1f, 0, 0f);
        }
    }

    // the waterline: the meniscus, and under it the silvery band where the surface mirrors the water from below

    static void Surface(LiquidField f, in Look k)
    {
        var look = k.L.Look; var ph = k.L.Phys;
        int n = f.Columns; float dx = f.Spacing, px = k.Px;
        if (f.Level < 0.5f * px) return;
        float airTilt = LightTilt(AirDirection);

        Vector3 sky = Lit(look.Thin * 1.15f + Matcap.EnvAverage * 2f);
        Vector3 key = Lit(StudioLighting.KeyColor * (0.9f + look.Gloss * 0.7f));
        Vector3 under = Lit(Vector3.Lerp(look.Thin, Vector3.One, 0.40f) * (StudioLighting.FillColor * 1.3f + StudioLighting.KeyColor * 0.5f));
        float sheen = 0.45f + 0.5f * look.Gloss, clear = 1f - 0.6f * ph.Viscosity;

        const int R = 6;
        Mb.Reserve(n * R, (n - 1) * (R - 1) * 6);
        int first = Mb.Vertices;
        for (int i = 0; i < n; i++)
        {
            float x = i * dx, y0 = _y[i];
            float micro = 0.14f * Noise.Value(x * 0.55f / px, k.Time * 2.6f);  // ripples too fine for the mesh still sparkle
            float s = _slope[i] + micro;
            float glint = Exp(-Pow((s + 0.30f) / 0.20f, 2f)) + 0.10f;
            float lit = Math.Clamp((1f - airTilt * s - 0.5f) / 1.0f, 0f, 1.2f);  // a face turned to the light is brighter
            float broken = 0.55f + 0.45f * Smooth(-0.2f, 0.7f, Noise.Value(x * 0.03f / px, k.Time * 0.35f));
            float fade = Smooth((f.Size.Y - y0) / (30f * px));

            Vector3 line = Vector3.Lerp(sky, key, Min(1f, glint * sheen));
            float aLine = Math.Clamp(0.26f + 0.50f * glint * sheen + 0.18f * lit, 0f, 0.95f);
            float aBand = (0.10f + 0.22f * sheen * lit) * clear * broken * fade;

            Mb.VertexReserved(new(x, y0 - 3.2f * px), Col(in k, line, 0f));
            Mb.VertexReserved(new(x, y0 - 0.5f * px), Col(in k, line, aLine));
            Mb.VertexReserved(new(x, y0 + 1.0f * px), Col(in k, Vector3.Lerp(line, under, 0.5f), aLine * 0.75f));
            Mb.VertexReserved(new(x, y0 + 2.6f * px), Col(in k, under, aBand));
            Mb.VertexReserved(new(x, y0 + 6.5f * px), Col(in k, under, aBand * 0.45f));
            Mb.VertexReserved(new(x, y0 + 14f * px), Col(in k, under, 0f));
        }
        Mb.StitchGrid(first, n, R);
    }

    /// Foam: ragged patches that sit on the surface and thin out below it, never an even glow.
    static void Foam(LiquidField f, in Look k)
    {
        var look = k.L.Look; var ph = k.L.Phys;
        if (ph.Foam <= 0.01f || f.Level < 0.5f * k.Px) return;
        int n = f.Columns; float dx = f.Spacing, px = k.Px;
        Vector3 white = Lit(Vector3.Lerp(new(0.90f, 0.95f, 0.98f), look.Thin * 1.6f, Min(0.95f, 0.30f + 1.1f * ph.Viscosity)) * (StudioLighting.FillColor * 1.3f + StudioLighting.KeyColor * 0.55f));

        const int R = 5;
        Mb.Reserve(n * R, (n - 1) * (R - 1) * 6);
        int first = Mb.Vertices;
        for (int i = 0; i < n; i++)
        {
            float x = i * dx, y0 = _y[i];
            if (f.Foam[i] < 0.02f)
            {
                for (int r = 0; r < R; r++) Mb.VertexReserved(new(x, y0), Col(in k, white, 0f));
                continue;
            }
            float cell = 0.5f + 0.35f * Noise.Value(x * 0.035f / px, k.Time * 0.6f) + 0.15f * Noise.Value(x * 0.09f / px, k.Time * 1.3f);
            float body = Smooth(0.04f, 0.95f, Min(f.Foam[i], 1.4f) * (0.45f + 0.8f * cell));
            float th = (1.4f + 9f * body) * px, a = body * 0.78f;
            Mb.VertexReserved(new(x, y0 - th), Col(in k, white, 0f));
            Mb.VertexReserved(new(x, y0 - th * 0.55f), Col(in k, white, a * 0.85f));
            Mb.VertexReserved(new(x, y0 + th * 0.15f), Col(in k, white, a));
            Mb.VertexReserved(new(x, y0 + th * 1.10f), Col(in k, white * 0.85f, a * 0.25f));
            Mb.VertexReserved(new(x, y0 + th * 2.00f), Col(in k, white * 0.85f, 0f));
        }
        Mb.StitchGrid(first, n, R);
    }

    /// Beads of air riding on thick foam: each one forms, lasts a moment and pops, at its own time.
    static void FoamBubbles(ImDrawListPtr dl, LiquidField f, in Look k)
    {
        float px = k.Px; int n = f.Columns;
        Span<float> rr = stackalloc float[3];
        Span<uint> cc = stackalloc uint[3];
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
                rr[0] = r * 0.7f; rr[1] = r; rr[2] = r * 1.25f;
                cc[0] = Col(in k, rim, 0.10f * env); cc[1] = Col(in k, rim, 0.55f * env); cc[2] = Col(in k, rim, 0f);
                MeshDraw.Radial(dl, at, k.Uv, Col(in k, rim, 0.03f * env), 8, rr, cc, 0f, 1f, 0, 0f);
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
        const int M = 7;
        float px = k.Px;
        for (int side = -1; side <= 1; side += 2)
        {
            Mb.Reserve(M * 4, (M - 1) * 3 * 6);
            int first = Mb.Vertices;
            for (int c = 0; c < M; c++)
            {
                float u = c / (float)(M - 1);
                float xx = x + side * (halfW + reach * u), yb = f.SurfaceY(xx);
                float h = height * Pow(1f - u, 0.9f) * (0.75f + 0.25f * Noise.Value(seed * 0.1f + c * 1.7f + side * 5f, k.Time * 5f));
                Mb.VertexReserved(new(xx, yb + px), Col(in k, col, 0.10f * alpha));
                Mb.VertexReserved(new(xx, yb - h * 0.55f), Col(in k, col, 0.30f * alpha));
                Mb.VertexReserved(new(xx, yb - h), Col(in k, col, 0.70f * alpha));
                Mb.VertexReserved(new(xx, yb - h - 1.6f * px), Col(in k, col, 0f));
            }
            for (int c = 0; c + 1 < M; c++)
                for (int r = 0; r < 3; r++) { int a = first + c * 4 + r, b = a + 4; Mb.QuadReserved(a, a + 1, b, b + 1); }
        }
    }
}
