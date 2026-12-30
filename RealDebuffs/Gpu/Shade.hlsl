
// ================================================================ Shade.hlsl
// Hysteria's paper things (packed by FxBatch.Shade*): shadow hands, eyes, the blots hands come out of, scraps, and the torn dark round the screen.
// All are flat: a silhouette worked out per pixel as a distance, filled with ink, and one bright line round the whole of it. They redraw themselves a few times a second, as drawn things do.
//   row 0: kind, alpha, p, q     row 1: the rectangle     row 2: tint, tinted     rows 3-5: by kind
// A hand's outline is in FleshData from texel p on: 4 of header, its arm's points, then five fingers of five points each, the farthest first; (x, y, radius) in pixels, and how far away.

Texture2D<float4> ShadeData : register(t11);
float4 ShadeAt(int k) { return ShadeData.Load(int3(k & 1023, k >> 10, 0)); }

struct Inks { float3 ink, plum, rim, hot; };
Inks InksOf(float4 tint)
{
    Inks k;
    k.ink = Lin(float3(0.060, 0.030, 0.092)); k.plum = Lin(float3(0.29, 0.09, 0.41)); k.rim = Lin(float3(0.74, 0.27, 1.0)); k.hot = Lin(float3(0.95, 0.76, 1.0));
    float3 c = Lin(tint.rgb); c /= max(Max3(c), 0.05);
    k.ink = lerp(k.ink, c * 0.008 + 0.002, tint.a); k.plum = lerp(k.plum, c * 0.13, tint.a); k.rim = lerp(k.rim, c * 0.85 + 0.02, tint.a); k.hot = lerp(k.hot, c * 0.45 + 0.50, tint.a);
    return k;
}

float Beat8(float seed) { return floor(Misc.x * 7.0 + frac(seed) * 7.0); }     // a new drawing seven times a second
float2 Boil(float2 q, float seed) { float b = Beat8(seed); return Noise4(q + float2(Hash(float2(b, seed)), Hash(float2(seed, b + 7.0)))).rg - 0.5; }

// The cel: d is the distance to the outline in pixels, negative inside; n which way out is; wide the line's width; glow how far its light goes; deep how far in the colour comes.
float4 Cel(float d, float2 n, float2 px, float wide, float glow, float deep, Inks k)
{
    if (d > glow) return 0;
    float cover = saturate(0.5 - d), side = saturate(0.5 + 0.5 * dot(n, KeyDir.xy * float2(1.0, 1.0)));
    // a pen's line: thick on the lit side, a hair on the other, never quite even
    float w = wide * (0.30 + 1.00 * side * side) * (0.75 + 0.5 * Noise4(px * 0.0021).g);
    float rim = cover * saturate((d + w) / max(0.35 * w, 0.8) + 0.5), core = cover * saturate((d + w * 0.55) / max(0.3 * w, 0.8) + 0.5) * saturate(side * 2.2 - 0.9);
    float grain = Noise4(px * 0.0039).a - 0.5;
    float3 fill = lerp(k.ink, k.plum, saturate(exp(d / max(deep, 1.0)) * (0.35 + 0.75 * side)) * 0.85) * (1.0 + 0.5 * grain);
    // brushed hatching where the colour runs out
    float h = Noise4(float2(dot(px, float2(0.8, 0.6)) * 0.0011, dot(px, float2(-0.6, 0.8)) * 0.013)).r;
    fill += k.plum * 0.10 * smoothstep(0.50, 0.66, h) * smoothstep(-3.2 * deep, -0.6 * deep, d);
    float3 rgb = lerp(fill, lerp(k.rim, k.hot, core) * 1.05, rim) * cover;
    float x = saturate(max(d, 0.0) / glow), light = (1.0 - x) * (1.0 - x) / (1.0 + 9.0 * x) * (1.0 - cover);
    return float4(rgb + k.rim * light * 0.17 * (0.3 + 0.7 * side), cover + (1.0 - cover) * light * 0.34);
}

float4 Over_(float4 under, float4 over) { return over + under * (1.0 - over.a); }

float Meld(float a, float b, float k) { float h = max(k - abs(a - b), 0.0) / max(k, 1e-3); return min(a, b) - h * h * k * 0.25; }

// ---------------------------------------------------------------- eyes

// An eye drawn with a brush: q in half its width, x along it, y down; aa: a pixel in those units.
float4 InkEye(float2 q, float open, float2 gaze, float style, float seed, float aa, Inks k, float beat)
{
    q += Boil(q * 0.09, seed) * 0.045;
    float2 e = q; e.y += 0.15 * e.x;                                  // the outer corner is drawn up
    float in_ = saturate(1.0 - e.x * e.x), top = -open * 0.66 * pow(in_, 0.70) * (1.0 + 0.22 * e.x) - 0.02, low = open * 0.36 * pow(in_, 0.95);
    float past = max(abs(e.x) - 1.0, 0.0);
    float steep = 1.0 / sqrt(1.0 + 0.9 * e.x * e.x);
    float lens = max(max(top - e.y, e.y - low) * steep, past);       // the opening
    // the lids round it: heavy above, with the points of the lashes, thin below; and a stroke that runs on past each corner
    float teeth = abs(frac(e.x * 3.1 + 0.15 + 0.12 * sin(seed * 9.0)) * 2.0 - 1.0), lash = pow(teeth, 3.0) * 0.30 * saturate(1.2 - abs(e.x)) * (0.55 + 0.45 * sin(seed * 17.0 + floor(e.x * 3.1 + 0.15) * 2.3));
    float heavy = 0.17 + 0.05 * e.x + lash, thin = 0.085 + 0.12 * pow(saturate(abs(frac(e.x * 2.3 + seed) * 2.0 - 1.0)), 5.0);
    float shell = max(max(top - heavy - e.y, e.y - low - thin) * steep, past - 0.02);
    float2 tail = e - float2(0.92, -0.06); float2 td = normalize(float2(1.0, -0.50)); float along = dot(tail, td);
    shell = min(shell, max(abs(dot(tail, float2(-td.y, td.x))) - 0.13 * saturate(1.0 - along / 0.62), max(-along - 0.1, along - 0.62)));
    tail = e - float2(-0.94, 0.02); td = normalize(float2(-1.0, 0.42)); along = dot(tail, td);
    shell = min(shell, max(abs(dot(tail, float2(-td.y, td.x))) - 0.10 * saturate(1.0 - along / 0.40), max(-along - 0.1, along - 0.40)));
    // ink running down out of it
    [unroll] for (int i = 0; i < 3; i++)
    {
        float x = lerp(-0.62, 0.66, frac(seed * 3.7 + i * 0.37)), len = 0.20 + 0.75 * frac(seed * 7.9 + i * 0.61) * (0.6 + 0.4 * sin(Misc.x * 0.35 + i + seed * 5.0));
        float y0 = open * 0.30 * (1.0 - x * x); float2 r = e - float2(x, y0);
        float w = lerp(0.060, 0.030, saturate(r.y / len)) + 0.022 * smoothstep(0.09, 0.0, abs(r.y - len + 0.05));
        shell = Meld(shell, length(float2(r.x, r.y - clamp(r.y, 0.0, len))) - w, 0.12);
    }
    float4 c = Cel(shell / aa, normalize(q + 1e-4), q / aa, max(0.034 / aa, 1.1), 0.34 / aa, 0.10 / aa, k);
    float hole = saturate(0.5 - lens / aa);
    if (hole <= 0.0) return c;

    // what looks out
    float2 at = e - float2(gaze.x * 0.42, (top + low) * 0.42 + gaze.y * 0.16); float r = length(at), th = atan2(at.y, at.x);
    float big = 0.43, ir = saturate(0.5 - (r - big) / aa);
    bool dark = style == 1.0 || style == 3.0;
    float3 white = lerp(k.hot * 0.92, k.rim * 0.75, saturate(abs(e.x) * 0.55)), pit = k.ink * 0.7;
    float3 col = dark ? pit : style == 2.0 ? lerp(k.hot, k.rim, saturate(r * 0.9)) * (1.0 + 0.25 * beat) : white;
    float ringd = abs(r - big * 0.86) - 0.055, slit = max(abs(at.x) - 0.105 * sqrt(saturate(1.0 - at.y * at.y / 0.17)), abs(at.y) - 0.41);
    if (style == 0.0)            // a pale eye, a banded iris, a slit
    {
        float3 iris = lerp(k.rim, k.plum, smoothstep(-0.10, 0.16, -at.y + 0.02)) * (0.80 + 0.35 * step(0.5, frac(th * 2.55 + r * 2.0)) * step(0.20, r));
        col = lerp(col, iris, ir); col = lerp(col, pit, saturate(0.5 - ringd / aa)); col = lerp(col, pit, saturate(0.5 - slit / aa));
    }
    else if (style == 1.0)       // black, with a burning ring
    {
        col = lerp(col, k.rim * (1.0 + 0.3 * beat), saturate(0.5 - (abs(r - 0.29) - 0.075) / aa)); col = lerp(col, k.hot * 1.1, saturate(0.5 - (abs(r - 0.29) - 0.028) / aa));
        col = lerp(col, k.hot, saturate(0.5 - (r - 0.075) / aa));
    }
    else if (style == 2.0) col = lerp(col, pit, saturate(0.5 - max(abs(at.x) - 0.055 * saturate(1.0 - abs(at.y) / 0.42), abs(at.y) - 0.42) / aa));      // nothing but light and a cut in it
    else if (style == 3.0)       // it winds in on itself
    {
        float s = abs(frac(r * 5.2 - th / 6.2832 - Misc.x * 0.35) - 0.5) / 5.2 * 2.0;
        col = lerp(col, lerp(k.hot, k.rim, saturate(r * 1.7)), saturate(0.5 - (0.058 - s * 0.5) / aa) * saturate(0.5 - (r - 0.56) / aa));
    }
    else                         // scratched out: a cross for a pupil
    {
        col = lerp(col, k.rim, ir); col = lerp(col, pit, saturate(0.5 - ringd / aa));
        float2 x = Rot(at, 0.785 + 0.1 * sin(seed)); float cross_ = min(max(abs(x.x) - 0.05, abs(x.y) - 0.30), max(abs(x.y) - 0.05, abs(x.x) - 0.30));
        col = lerp(col, pit, saturate(0.5 - cross_ / aa));
    }
    // a hard-edged shadow under the lid, and two cut-out lights
    col *= lerp(1.0, 0.42, saturate(0.5 - (e.y - top - 0.14 * open) / aa) * (style == 2.0 ? 0.3 : 1.0));
    float2 g = at - float2(-0.15, -0.17); col = lerp(col, float3(1, 1, 1) * 1.05, saturate(0.5 - (length(g * float2(1.0, 0.75)) - 0.075) / aa) * saturate(open * 2.0 - 0.6) * (dark ? 0.0 : 1.0));
    c.rgb = lerp(c.rgb, col, hole); c.a = lerp(c.a, 1.0, hole);
    return c;
}

// ---------------------------------------------------------------- hands

float4 ShadeHand(float2 px, float4 d0, float4 d2, float4 d3, Inks k)
{
    int first = int(d0.z), lo = int(d3.x), hi = int(d3.y);
    float4 h0 = ShadeAt(first), h1 = ShadeAt(first + 1), h2 = ShadeAt(first + 2), h3 = ShadeAt(first + 3);
    float unit = h0.w, seed = h0.z, glow = h1.x;                          // a hand's length in pixels; its number
    float2 p = px + Boil(px / (unit * 7.0), seed) * unit * 0.050;
    float best = 1e5, far = 0.0, body = 1e5; float2 out_ = 0;
    float4 a = ShadeAt(first + 4 + lo);
    [loop] for (int i = lo; i < hi; i++)
    {
        float4 b = ShadeAt(first + 5 + i); float2 pa = p - a.xy, ba = b.xy - a.xy;
        float t = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-3)); float2 v = pa - ba * t; float d = length(v) - lerp(a.z, b.z, t);
        if (d < body) { body = d; far = lerp(a.w, b.w, t); out_ = v; }
        a = b;
    }
    best = body;
    float lines = 0.0, tips = 0.0;
    if (d3.z > 0.5)
    {
        int at = first + 4 + int(h0.x); float all = 1e5, front = 0.0; bool on = false;
        [loop] for (int f = 0; f < 5; f++)
        {
            float df = 1e5, w = 0.0, s = 0.0; float2 v0 = 0;
            float4 u = ShadeAt(at + f * 5);
            [loop] for (int j = 0; j < 4; j++)
            {
                float4 b = ShadeAt(at + f * 5 + j + 1); float2 pa = p - u.xy, ba = b.xy - u.xy;
                float t = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-3)); float2 v = pa - ba * t; float d = length(v) - lerp(u.z, b.z, t);
                if (d < df) { df = d; w = lerp(u.w, b.w, t); s = j + t; v0 = v; }
                u = b;
            }
            if (df < all && !on) { out_ = df < best ? v0 : out_; if (df < best) far = w; }
            // where one finger lies over another, its edge is drawn
            float inside = saturate(0.5 - df), edge = saturate((df + h1.y * 1.1) / 1.2 + 0.5) * inside * smoothstep(0.75, 1.5, s);
            lines = lerp(lines, edge, inside); tips = lerp(tips, smoothstep(2.6, 4.0, s), inside);
            if (df < 0.0) { far = w; on = true; }
            all = Meld(all, df, unit * 0.075 * saturate(1.8 - s));
        }
        best = Meld(best, all, unit * 0.10);
    }
    if (best > glow) return 0;
    float seen = h0.y > 0.5 ? 1.0 : Seen(px, far - h1.z, 0.03);
    if (seen <= 0.0) return 0;
    float2 n = out_ / max(length(out_), 1e-3);
    float4 c = Cel(best, n, px, h1.y, glow, unit * 0.034, k);
    float in_ = saturate(-best / h1.y - 0.6);
    c.rgb = lerp(c.rgb, k.rim * 0.62, saturate(lines) * in_ * 0.75) + k.plum * tips * 0.30 * in_ * c.a;
    // an eye in the palm
    if (h2.w > 0.02 && h2.z > 2.5)
    {
        float2 q = Rot(px - h2.xy, -h3.z) / h2.z;
        if (all(abs(q) < float2(1.7, 1.4))) c = Over_(c, InkEye(q, h2.w, h3.xy, h3.w, seed, 1.0 / h2.z, k, 0.0) * saturate(-best / 2.0 + 1.0));
    }
    return c * seen * d0.y;
}

// ---------------------------------------------------------------- the blot on the ground

float4 ShadeBlot(float2 px, float4 d0, float4 d3, float4 d4, float4 d5, Inks k)
{
    float3 p; if (!SurfaceAt(px, p)) return 0;
    float up = abs(p.y - d3.y); if (up > 0.30 || NormalAt(px, p).y < 0.5) return 0;
    float seed = d0.w, open = d0.z, reach = d3.w, pixel = PixelAt(p) / max(abs(normalize(WEye.xyz - p).y), 0.16);
    float2 q = (p.xz - d3.xz) / reach; q += Boil(q * 0.05, seed) * 0.10;
    float r = length(q); if (r > 2.2) return 0;
    float2 dir = q / max(r, 1e-3);
    // a splash: a round middle, tongues of different lengths, and drops that flew farther
    float a = Noise4(dir * 0.085 + seed * 0.37).r, b = Noise4(dir * 0.34 + seed * 0.71).g;
    float edge = open * (0.52 + 0.34 * a + 1.15 * pow(saturate(b * 1.35 - 0.22), 4.0));
    float d = (r - edge) * 0.62;
    [unroll] for (int i = 0; i < 6; i++)
    {
        float t = 6.2832 * (i + 0.8 * frac(seed * 5.3 + i * 0.37)) / 6.0, far = open * (0.98 + 0.42 * frac(seed * 2.9 + i * 0.71));
        d = min(d, length((q - float2(cos(t), sin(t)) * far) * float2(1.0, 1.0)) - open * (0.035 + 0.06 * frac(seed * 9.1 + i * 0.43)));
    }
    float size = reach / pixel;                                        // pixels to the unit
    float4 c = Cel(d * size, dir, px, max(0.030 * size, 1.0), 0.42 * size, 0.09 * size, k);
    if (d4.x > 0.02)
    {
        float2 e = Rot(q, d4.w) / 0.58;
        c = Over_(c, InkEye(e, d4.x, d4.yz, d5.x, seed, 1.0 / max(size * 0.58, 1.0), k, 0.0));
    }
    // it lies under whoever is there, their hair and hems too
    float own = 0.0;
    if (WBody.w > 0.0)
    {
        float3 local; float body = BodyDist(p, local), over = p.y - max(d3.y, WBody.y);
        own = max(smoothstep(0.11, 0.06, body) * smoothstep(0.012, 0.035, over), max(smoothstep(0.24, 0.16, body) * smoothstep(0.02, 0.05, over), smoothstep(0.60, 0.35, body) * smoothstep(0.06, 0.11, over)));
    }
    return c * d0.y * (1.0 - own) * (1.0 - smoothstep(0.18, 0.30, up));
}

// ---------------------------------------------------------------- the dark standing off in the distance

// d3: clear for so far round the character, how far on it is thick, how thick at most
float4 ShadeFog(float2 px, float4 d0, float4 d3, Inks k)
{
    float3 p; float amount = 1.0;
    if (SurfaceAt(px, p))
    {
        float3 from = WBody.w > 0.0 ? WBody.xyz : WEye.xyz; float away = length(p.xz - from.xz), up = p.y - from.y;
        // it drifts, lies thicker along the ground, and never quite evenly
        float drift = Fbm3(float3(p.xz * 0.16 + Misc.x * float2(0.05, 0.03), Misc.x * 0.06 + d0.w)) - 0.5;
        float t = max(away + drift * 5.0 - d3.x, 0.0) / d3.y;
        amount = (1.0 - exp(-t * t * 1.6 - t * 0.5)) * lerp(1.0, 0.86, saturate(up / 6.0));
    }
    float a = saturate(0.10 + (d3.z - 0.10) * amount) * d0.y;
    if (WBody.w > 0.0 && amount < 0.02) a *= amount / 0.02 * 0.5 + 0.5;
    return float4(lerp(k.ink * 0.35, k.ink * 0.9 + k.plum * 0.035, amount) * a, a);
}

// ---------------------------------------------------------------- the torn dark round the screen

float4 ShadeBorder(float2 px, float4 d0, float4 d3, Inks k)
{
    float seed = d0.w, H = Screen.y; float2 c = px - Screen.xy * 0.5, half_ = Screen.xy * 0.5;
    float2 inn = half_ - abs(c); float edge = min(inn.x, inn.y);
    { float r = H * 0.30; float2 q = max(r - inn, 0.0); if (max(q.x, q.y) > 0.0) edge = min(edge, r - length(q)); }        // round in the corners
    if (edge > H * 0.40) return 0;
    float2 far = c / half_; float low = 1.0 - 0.62 * smoothstep(0.35, 0.85, far.y) * smoothstep(0.96, 0.62, abs(far.x));       // shallow along the bottom, where the hotbars are
    float4 o = 0;
    // three sheets, the farthest in the lowest, each with its own torn edge and the shadow it casts on the one below
    [unroll] for (int i = 0; i < 3; i++)
    {
        float s = seed + i * 3.17; float2 way = normalize(c / half_ + 1e-4);
        float a = Noise4(way * 0.21 + s * 0.13 + Misc.x * 0.0012 * (i - 1.0)).r, b = Noise4(way * (0.75 + 0.2 * i) + s * 0.29).g, t = Noise4(px / H * 0.55 + s + Hash(float2(Beat8(s), i)) * 0.012).r;
        float spike = pow(saturate(b * 1.45 - 0.30), 3.0);
        float deep = H * (d0.z * (0.066 - 0.027 * i + (0.060 - 0.012 * i) * (a - 0.42) + 0.030 * (t - 0.5)) + min(d0.z, 1.2) * (0.105 - 0.030 * i) * spike / (1.0 + spike)) * low * (1.0 + 0.06 * d3.x);
        float d = (edge - deep) * 0.75;
        float shadow = 0.50 * exp(-max(d, 0.0) / (H * 0.030)) * (d < H * 0.12 ? 1.0 : 0.0);
        o = Over_(o, float4(0, 0, 0, shadow));
        float cover = saturate(0.5 - d), grain = Noise4(px * 0.0037 + i * 0.3).a - 0.5, w = H * 0.0016 * (0.4 + 1.3 * a);
        float3 paper = (i == 0 ? k.ink * 2.6 + k.plum * 0.05 : i == 1 ? k.ink * 1.25 : k.ink * 0.35) * (1.0 + 0.7 * grain) + k.plum * 0.10 * exp(d / (H * 0.02));
        float line_ = saturate((d + w) / max(0.4 * w, 0.8) + 0.5) * (0.30 + 0.25 * d3.x) * (i == 0 ? 1.0 : 0.75);
        o = Over_(o, float4(lerp(paper, k.rim, line_), 1.0) * cover);
    }
    return o * d0.y;
}

// ---------------------------------------------------------------- scraps

float4 ShadeScrap(float2 px, float4 d0, float4 d3, float4 d4, Inks k)
{
    float2 q = Rot(px - d3.xy, -d3.w) / d3.z; float seed = d0.w;
    q.x /= max(abs(d4.y), 0.12);                                      // it turns over as it goes
    float d = -1e5;
    [unroll] for (int i = 0; i < 4; i++) { float t = 1.5708 * (i + 0.7 * frac(seed * 4.1 + i * 0.37)); d = max(d, dot(q, float2(cos(t), sin(t))) - (0.45 + 0.45 * frac(seed * 7.3 + i * 0.53))); }
    float seen = d4.x > 0.0 ? Seen(px, d4.x, 0.05) : 1.0;
    float4 c = Cel(d * d3.z * max(abs(d4.y), 0.4), normalize(q + 1e-4), px, max(d3.z * 0.10, 0.8), d3.z * 0.9, d3.z * 0.3, k);
    return c * seen * d0.y;
}

float4 PSShade(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 d0 = Row(i.inst, 0), d2 = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    Inks k = InksOf(d2);
    int kind = int(d0.x + 0.5);
    float4 c = 0;
    [branch] if (kind == 0) c = ShadeHand(px, d0, d2, d3, k);
    else if (kind == 1) c = ShadeBlot(px, d0, d3, d4, d5, k);
    else if (kind == 2)
    {
        float2 q = Rot(px - d3.xy, -d3.w) / d3.z; if (d5.z > 0.5) q.x = -q.x;
        float seen = d5.x > 0.0 ? Seen(px, d5.x, 0.08) : 1.0;
        if (seen > 0.0) c = InkEye(q, d4.x, float2(d5.z > 0.5 ? -d4.y : d4.y, d4.z), d4.w, d0.w, 1.0 / d3.z, k, d5.y) * seen * d0.y;
    }
    else if (kind == 3) c = ShadeBorder(px, d0, d3, k);
    else if (kind == 5) c = ShadeFog(px, d0, d3, k);
    else c = ShadeScrap(px, d0, d3, d4, k);
    return c;
}
