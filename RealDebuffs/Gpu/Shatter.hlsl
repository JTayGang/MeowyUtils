// ================================================================ Shatter.hlsl
// Vulnerability in the world (packed by FxBatch.Shatter): the sky turns out to be a pane of red glass, and it has been struck. Pieces are missing out of it.
// Each blow is a web: spokes and plates about the place that was struck, the plates small in the middle and larger outward, each one tilted a little by itself.
//   blows (FleshData's Fl), two float4 each: the way to it, how far it reaches (radians) | seconds since, seed
// Lengths are in yalms on a sky that stands SkyFar off.

float2 Hash2(float2 p) { return float2(Hash(p + 3.7), Hash(p * 1.31 + 17.3)); }

// a line that runs straight, turns sharply and runs straight again, 0..1
float Kinks(float x, float2 id) { float i = floor(x); return lerp(Hash(float2(i, id.x) + id.y), Hash(float2(i + 1.0, id.x) + id.y), x - i); }

struct Web { float edge; float id; float2 tilt; float pair; float far; float solid; };       // yalms to the nearest crack; the plate's number, its tilt; the number of that crack; how far out its middle is; yalms to the nearest plate that is still there

// which plates have fallen out: the middle of a web first, wider the worse it is, and a few elsewhere
static float HoleR = 0.0, HoleOdds = 0.0, HoleAge = 0.0, HoleFront = 0.0, HoleReach = 1.0;
float Gone(float id, float far, float seed)
{
    float when = 0.4 + 5.0 * Hash(float2(id * 91.0, seed)), some = step(frac(id * 13.7), HoleOdds * (1.15 - far / HoleReach)) * step(far, HoleFront * 0.40) * smoothstep(when, when + 0.35, HoleAge);
    return max(some, smoothstep(0.0, 0.02 * HoleR + 0.001, HoleR * (0.62 + 0.76 * frac(id * 5.9)) - far) * smoothstep(0.2, 0.7, HoleAge));
}

// the plates: Voronoi's, in a plane of angle and the logarithm of distance, so that it goes round without a seam
Web Plates(float turn, float r, float around, float seed)
{
    float2 q = float2(turn * around, log2(r / 0.25 + 1.0) * around * 0.150), base = floor(q), f = q - base, best = 0, to = 0; float d0 = 9.0;
    [loop] for (int j = -1; j <= 1; j++) [loop] for (int i = -1; i <= 1; i++)
    {
        float2 g = float2(i, j), c = base + g; c.x -= around * floor(c.x / around);
        float2 v = g + 0.12 + 0.76 * Hash2(c + seed) - f; float d = dot(v, v);
        if (d < d0) { d0 = d; to = v; best = g; }
    }
    float2 own = base + best; own.x -= around * floor(own.x / around);
    Web w; w.edge = 9.0; w.solid = 9.0; w.pair = 0.0; w.far = 0.25 * (exp2((q.y + to.y) / (around * 0.150)) - 1.0); w.id = Hash(own + seed * 1.7); w.tilt = Hash2(own * 1.9 + seed + 5.0) - 0.5;
    [loop] for (int m = -2; m <= 2; m++) [loop] for (int k = -2; k <= 2; k++)
    {
        if (abs(k) + abs(m) > 3) continue;                       // the corners are never next to it
        float2 g = best + float2(k, m), c = base + g; c.x -= around * floor(c.x / around);
        float2 v = g + 0.12 + 0.76 * Hash2(c + seed) - f, off = v - to;
        if (dot(off, off) < 1e-5) continue;
        float e = dot(0.5 * (to + v), normalize(off));
        float other = Hash(c + seed * 1.7); if (e < w.edge) { w.edge = e; w.pair = frac(w.id + other); }
        if (HoleR + HoleOdds > 0.0 && e < w.solid && Gone(other, 0.25 * (exp2((c.y + 0.12 + 0.76 * Hash2(c + seed).y) / (around * 0.150)) - 1.0), seed) < 0.5) w.solid = e;
    }
    w.edge *= 6.2831853 * (r + 0.06) / around; w.solid *= 6.2831853 * (r + 0.06) / around;
    return w;
}
// the long cracks that run out from where it was struck, each to its own length: distance to the nearest, and how far along that one this is
float2 Spokes(float turn, float r, float reach, float seed)
{
    const float n = 11.0; float d = 9.0, along = 1.0, k0 = floor(turn * n);
    [loop] for (int k = -1; k <= 1; k++)
    {
        float id = k0 + k; id -= n * floor(id / n); float h = Hash(float2(id, seed + 2.0));
        float at = (k0 + k + 0.2 + 0.6 * h) / n + (Kinks(r * 0.9, float2(id * 7.0, seed)) - 0.5) * 0.040 + (Kinks(r * 3.7, float2(id * 9.0, seed + 4.0)) - 0.5) * 0.034 / (1.0 + r);
        float e = abs(turn - at) * 6.2831853 * r; if (e < d) { d = e; along = r / (reach * (0.62 + 0.48 * Hash(float2(id, seed + 9.0)))); }
    }
    return float2(d, along);
}

float3 ShatterRed(float x, float4 tint)        // its light, dim to hot (VulnerabilityColor.Crack), or the player's colour
{
    float3 own = Lin(tint.rgb), c = x < 0.5 ? lerp(float3(0.075, 0.002, 0.004), float3(0.62, 0.020, 0.028), x * 2.0) : lerp(float3(0.62, 0.020, 0.028), float3(1.0, 0.62, 0.55), x * 2.0 - 1.0);
    return tint.w > 0.5 ? (x < 0.5 ? own * x * 1.6 : lerp(own * 0.8, 0.45 + own * 0.6, x * 2.0 - 1.0)) : c;
}

// What is behind the sky: a black depth that turns slowly, red far down in it, and at the worst something that has noticed.
// at: yalms from where it was struck; size: how wide it is open there; wake 0..1: how far the eye is open
float3 Beyond(float2 at, float size, float wake, float seed, float4 tint)
{
    float r = length(at), lr = log2(r + 0.5), turn = atan2(at.y, at.x) + lr * 1.15 - Misc.x * 0.022; float3 q = float3(cos(turn) * 1.5, sin(turn) * 1.5, lr * 1.25 + Misc.x * 0.035 + seed);
    float cloud = smoothstep(0.34, 0.80, Fbm3(q)), deep = Fbm3(q * 2.3 + 11.0), vein = exp(-abs(deep - 0.5) * 34.0) * smoothstep(0.1, 0.7, cloud);
    float3 c = ShatterRed(0.03 + 0.40 * cloud * cloud, tint) * (0.03 + 0.62 * cloud * cloud) + ShatterRed(0.52, tint) * vein * 0.16;
    c *= smoothstep(-0.2, 1.1, r / max(size, 0.3)) * 0.85 + 0.15;
    [branch] if (wake > 0.01)
    {
        float shut = frac(Misc.x / 13.0 + seed) * 13.0, blink = 1.0 - smoothstep(0.0, 0.5, shut) * smoothstep(1.5, 0.7, shut) * 0.94;
        float2 p = at / (size * 0.98); p.y += 0.05 * p.x; float lid = 0.56 * wake * blink * (1.0 - p.x * p.x) - abs(p.y) + (Noise3(float3(p * 7.0, seed)) - 0.5) * 0.030;
        float t = Misc.x * 0.21 + seed; float2 look = float2(sin(t) + 0.5 * sin(t * 2.3 + 1.0), 0.45 * sin(t * 1.4 + 2.0)) * 0.11, g = p - look; float gr = length(g), ga = atan2(g.y, g.x);
        float fibre = Noise3(float3(cos(ga) * 9.0, sin(ga) * 9.0, gr * 5.0 + seed)) * 0.6 + Noise3(float3(cos(ga) * 21.0, sin(ga) * 21.0, gr * 3.0)) * 0.4;
        float iris = smoothstep(0.40, 0.36, gr), slit = smoothstep(0.0, 0.025, length(g * float2(1.0 / (0.075 + 0.018 * sin(Misc.x * 0.9)), 1.0 / 0.33)) * 0.075 - 0.075);
        float3 ball = ShatterRed(0.10 + 0.20 * Noise3(float3(p * 5.0, 3.0)), tint) * 0.16 + ShatterRed(0.45, tint) * exp(-abs(Noise3(float3(p * 6.0, seed + 5.0)) - 0.5) * 38.0) * 0.10;
        float3 ring = ShatterRed(lerp(0.74, 0.34, smoothstep(0.08, 0.38, gr)) + 0.16 * (fibre - 0.5), tint) * (0.25 + 1.15 * fibre * fibre) * smoothstep(0.42, 0.30, gr);
        ball = lerp(ball, ring, iris) * lerp(1.0, slit, iris);
        ball *= smoothstep(0.0, 0.16, lid) * 0.8 + 0.2;                                           // the lid's shade on it
        c = lerp(c * (1.0 - 0.7 * wake * exp(-max(-lid, 0.0) * 7.0)), ball, smoothstep(0.0, 0.018, lid));
        c += ShatterRed(0.40, tint) * exp(-abs(lid) * 60.0) * 0.10 * wake;
    }
    return c;
}

// the sky's glass stands so many yalms off, for the size of its plates and cracks
static const float SkyFar = 11.0;

// d0: alpha, how open the cracks are 0..1, how strongly they glow   d3: first blow in FleshData, how many, how much of the sky has fallen out 0..1, how badly it is broken 0..1
float4 PSShatter(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5 || WDepth.z < 0.5) return 0;
    float4 a = Row(i.inst, 0), tint = Row(i.inst, 2), d3 = Row(i.inst, 3);
    float open = a.z, glow = a.w; int first = int(d3.x), count = int(d3.y);
    float3 p, ro = WEye.xyz, rd = RayDir(px);
    if (rd.y < -0.03 || SurfaceAt(px, p)) return 0;

    // a crack ends at the first one it meets: each place belongs to the blow it is nearest to, for the reach of each
    float rel = 9.0, r = 0.0, turn = 0.0, reach = 1.0, age = 0.0, seed = 0.0, mine = 0.0;
    [loop] for (int k = 0; k < count; k++)
    {
        float4 b0 = Fl(first + 2 * k), b1 = Fl(first + 2 * k + 1);
        float3 side = normalize(cross(b0.xyz, float3(0, 1, 0))), up = cross(side, b0.xyz);
        float r1 = acos(clamp(dot(rd, b0.xyz), -1.0, 1.0)) * SkyFar, reach1 = b0.w * SkyFar, t1 = atan2(dot(rd, up), dot(rd, side));
        if (r1 / reach1 < rel) { rel = r1 / reach1; r = r1; turn = t1 / 6.2831853 + 0.5; reach = reach1; age = b1.x; seed = b1.y; mine = b1.z; }
    }
    float across = CamR.w * Screen.y * 0.5 / SkyFar, unit = Screen.y / 1080.0;
    float front = reach * (1.0 - exp(-age * 6.5)) * open;
    if (r > front * 1.12) return 0;

    float jag = (Noise3(rd * 150.0) - 0.5) * 0.007, bite = 1.0 / across;                     // a pixel, in yalms
    HoleR = min(reach * 0.28, 3.3) * smoothstep(0.42, 0.95, d3.w) * open * (1.0 - exp(-age * 2.0)); HoleOdds = d3.z * open; HoleAge = age; HoleFront = front; HoleReach = reach;
    Web big = Plates(turn, r, 13.0, seed); float2 spoke = Spokes(turn, r, reach, seed);
    // each crack has come as far as its own number says
    float upTo = front * (0.50 + 0.50 * big.pair), there = smoothstep(upTo, upTo * 0.90, r), out_ = saturate(1.0 - rel);
    float bad = saturate(d3.w * 1.25), wide = (0.004 + 0.015 * out_ * out_ + 0.007 * d3.w) * open * lerp(0.42, 1.7, bad);       // hairlines at first
    float e0 = max(big.edge + jag, 0.0), w0 = wide * there * (0.45 + 0.75 * big.pair);
    float ran = smoothstep(1.0, 0.86, spoke.y) * smoothstep(front, front * 0.92, r), e1 = max(spoke.x + jag * 0.6, 0.0), w1 = wide * 1.35 * ran * (1.15 - 0.8 * saturate(spoke.y)) * lerp(0.22, 1.0, smoothstep(0.05, 0.95, r));
    float gone = Gone(big.id, big.far, seed), hole = HoleR; HoleR = HoleOdds = 0.0;                          // the finer web has no holes
    // splinters: a finer web, in some of the plates near the middle
    float w2 = 0.0, e2 = 9.0;
    [branch] if (r < front * 0.62 && frac(big.id * 7.13) < 0.30 + 0.45 * d3.w)
    {
        Web fine = Plates(turn, r, 31.0, seed + 40.0); e2 = fine.edge; w2 = wide * 0.30 * smoothstep(front * 0.62, front * 0.45, r) * step(0.35, fine.pair);
    }
    float cover = max(max(saturate((w0 - e0) / bite + 0.5) * saturate(w0 / bite * 2.0), saturate((w1 - e1) / bite + 0.5) * saturate(w1 / bite * 2.0)), saturate((w2 - e2) / bite + 0.5) * saturate(w2 / bite * 2.0) * 0.7);
    float close = min(w0 > 0.0005 ? e0 : 9.0, min(w1 > 0.0005 ? e1 : 9.0, w2 > 0.0005 ? e2 + 0.03 : 9.0));

    // the plates: each shows the picture a little out of its place, as broken glass does
    float set = there * open, foot = 1.0 - 0.75 * smoothstep(0.78, 0.92, px.y * Screen.w);        // hotbars stand at the foot of the screen
    float2 off = big.tilt * set * lerp(45.0, 110.0, bad) * unit * (0.5 + 0.5 * out_) * foot;
    float2 from = clamp(px + off, 1.0, Screen.xy - 1.0); float3 q;
    if (SurfaceAt(from, q)) from = px;
    // and its colours a little apart. Clear glass: the sky keeps its own colour
    float2 apart = off * 0.07; float3 col = Scene(from, 0.0), q1, q2; if (!SurfaceAt(from + apart, q1) && !SurfaceAt(from - apart, q2)) { col.r = Scene(from + apart, 0.0).r; col.b = Scene(from - apart, 0.0).b; }
    float3 amb = Ambient(px); float lum = Luma(amb), key = saturate(dot(normalize(float3(big.tilt * 2.2, 0.8)), normalize(float3(KeyDir.xy, max(KeyDir.z, 0.35)))));
    col *= 1.0 + set * ((big.id - 0.5) * 0.10 + (key - 0.62) * 0.08);
    float sheen = pow(saturate(1.0 - abs(dot(big.tilt * 2.0, normalize(float2(0.6, 0.8))) - sin(Misc.x * 0.23 + big.id * 6.28) * 0.9) * 3.0), 2.0);
    col += set * sheen * amb * 0.07;

    // each ground off along its edge: one side takes the light, the other loses it
    float3 stain = tint.w > 0.5 ? lerp(1.0.xxx, Lin(tint.rgb) * 0.9 + 0.1, 0.55) : float3(1.02, 0.60, 0.58);
    float bevel = smoothstep(0.050, 0.030, e0) * smoothstep(0.0, 1.5, 0.050 / bite) * set;
    col *= 1.0 + bevel * (frac(big.id * 3.1 + big.pair) - 0.45) * 0.85; col += bevel * step(0.72, frac(big.id * 9.7 + big.pair * 3.0)) * lum * 0.16;

    // a piece has fallen out: behind it there is something red, and a long way off
    float solid = big.solid;
    [branch] if (gone > 0.0)
    {
        float ang = (turn - 0.5) * 6.2831853; float3 deep = Beyond(float2(-cos(ang), sin(ang)) * r, max(hole, 0.8), mine * smoothstep(0.68, 0.92, d3.w) * smoothstep(1.0, 4.0, age) * open, seed, tint) * (0.40 + 0.60 * saturate(lum * 3.0));
        deep *= lerp(0.25, 1.0, smoothstep(0.02, 0.34, solid));                                       // the glass about it throws its shade
        float thick = smoothstep(0.075, 0.055, solid + jag), rim = exp(-abs(solid - 0.066) / 0.009) + exp(-solid / 0.010);     // and has a thickness, with light in it
        deep = lerp(deep, ShatterRed(0.62, tint) * (0.05 + 0.30 * lum) + amb * 0.35 * key, thick) + ShatterRed(0.90, tint) * rim * (0.06 + 0.9 * lum) * (0.35 + 0.65 * key);
        deep += max(Scene(px, 0.0) - Scene(px, 4.0), 0.0) * 0.6 * smoothstep(0.80, 0.92, px.y * Screen.w);      // hotbars, where someone looks up
        col = lerp(col, deep, gone);
    }

    // light from within, on both sides of a crack
    float heat = saturate(0.30 + 0.55 * out_), dark = 0.30 + 0.70 * saturate(lum * 3.0);
    col += ShatterRed(0.45, tint) * exp(-close / lerp(0.010, 0.018 + 0.040 * out_, bad)) * lerp(0.07, 0.15, bad) * glow * heat * dark * open * (1.0 - gone);
    // and the crack: pale where its wall catches the light, dark red below
    [branch] if (cover > 0.002)
    {
        float mid = saturate(1.0 - min(e0 / max(w0, 1e-4), e1 / max(w1, 1e-4)));                             // 1 in the middle of it
        float3 in_ = lerp(ShatterRed(0.97, tint) * (0.12 + 1.50 * lum + 0.08 * glow), ShatterRed(0.06 + 0.20 * heat * glow, tint) * (0.35 + 0.45 * glow) * dark, smoothstep(0.05, 0.45, mid + (0.5 - big.pair) * 0.9));
        col = lerp(col, in_, cover * (1.0 - gone));
    }
    // right where it was struck the glass is crushed white
    [branch] if (r < 0.60)
    {
    float grit = Noise3(rd * 170.0) * 0.6 + Noise3(rd * 390.0) * 0.4, crushed = smoothstep(0.42, 0.04, r / lerp(0.30, 1.0, bad) + (Noise3(rd * 60.0) - 0.5) * 0.30) * smoothstep(0.34, 0.62, grit) * open * (1.0 - gone);
    col = lerp(col, lerp(1.0.xxx, stain, 0.35) * (0.10 + 1.7 * lum) * (0.55 + 0.75 * grit), crushed * 0.80);
    }
    return float4(col, 1.0) * saturate(max(there, ran)) * a.y;
}
