
// ================================================================ Flood.hlsl
// Compiled as the tail of Fx.hlsl, Afflict.hlsl and Tentacle.hlsl (FxRenderer joins them). Water standing and falling in the world, as meshes that share
// the tentacles' depth buffer and data texture: the flood's surface, streams, the crowns they throw up, and drops. Everything is in yalms.
//   header  (Misc2.w is its texel)  0 first cell's place xz, cell size, height the grid counts from   1 alpha, depth of the water, how thick a liquid, opacity
//           2 colour where thin, 3 colour where deep (both linear)
//   stream  a tentacle's layout, so ArmAt reads it: 0 rows, seed, 0, 0   1 alpha, radius   then place, radius | way it moves, moment it left the source
//   crown   place, radius | height, age 0..1, seed        drop  place, radius | way it moves
//   grid    height of the surface, how full the cell is, foam, height of the ground

Texture2D<float4> WaterGrid : register(t13);

static const float WaterSide = 128.0, FloodRings = 191.0, StreamRings = 120.0;
static const uint StreamSectors = 24, CrownSectors = 48, DropSectors = 12;

float4 WaterHead(uint k) { return Fl(uint(Misc2.w) + k); }
float4 GridAt(float2 cell) { return WaterGrid.SampleLevel(Clamp_, (cell + 0.5) / WaterSide, 0.0); }
// smooth to the second derivative, from four taps
float4 GridSmooth(float2 cell)
{
    float2 i = floor(cell), f = cell - i, f2 = f * f, f3 = f2 * f;
    float2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0, w3 = f3 / 6.0, w2 = 1.0 - w0 - w1 - w3;
    float2 a = w0 + w1, b = w2 + w3, p = i - 1.0 + w1 / a, q = i + 1.0 + w3 / b;
    return (GridAt(p) * a.x + GridAt(float2(q.x, p.y)) * b.x) * a.y + (GridAt(float2(p.x, q.y)) * a.x + GridAt(q) * b.x) * b.y;
}
// the small waves the grid is too coarse to carry, -1..1
float Chop(float2 xz)
{
    float t = Misc.x;
    return Noise4(xz * 0.155 + float2(t * 0.050, t * 0.021)).r + Noise4(xz * 0.243 - float2(t * 0.027, t * 0.058)).g - 1.0;
}
float Ripple(float2 xz)
{
    float t = Misc.x;
    return Noise4(xz * 0.61 + float2(-t * 0.090, t * 0.110)).g + Noise4(xz * 0.97 + float2(t * 0.140, -t * 0.060)).r - 1.0;
}

// ---- down a slope ----

// the ground's rise per yalm, over a wide enough step that it changes smoothly
float2 SteepAt(float2 cell, float size)
{
    return float2(GridAt(cell + float2(6, 0)).w - GridAt(cell - float2(6, 0)).w, GridAt(cell + float2(0, 6)).w - GridAt(cell - float2(0, 6)).w) / (12.0 * size);
}
float2 RunOf(float2 rise, float thick)                                             // the current, yalms a second (Flood.LayGround's)
{
    float s = length(rise);
    return s > 0.05 ? -rise / s * min(4.2 * sqrt(s - 0.05), 4.0) * (1.0 - 0.85 * thick) : 0.0;
}
// what moves with the current: two copies that each go a little way with it and start over, one fading in as the other goes out
static const float RunBeat = 0.85;
float3 RunCopy(float2 xz, float2 run, int k)
{
    float ph = frac(Misc.x * RunBeat + k * 0.5 + Noise4(xz * 0.041).r * 1.7);
    return float3(xz - run * (ph - 0.5) / RunBeat + k * 7.3, 1.0 - abs(2.0 * ph - 1.0));
}
// the standing lumps of fast water, -1..1
float Tumble(float2 xz, float2 run)
{
    float3 a = RunCopy(xz, run, 0), b = RunCopy(xz, run, 1);
    float n = (Noise4(a.xy * 0.33).g + Noise4(a.xy * 0.79).r * 0.6) * a.z + (Noise4(b.xy * 0.33).g + Noise4(b.xy * 0.79).r * 0.6) * b.z;
    return (n - 0.8) * 1.6;
}
// froth drawn out along the current, 0..1
float Streaks(float2 xz, float2 run)
{
    float2 along = normalize(run + 1e-5);
    float sum = 0.0;
    [loop] for (int k = 0; k < 2; k++)
    {
        float3 c = RunCopy(xz, run, k);
        [loop] for (int j = 0; j < 9; j++)
        {
            float2 at = c.xy + along * ((j - 4.0) * 0.036);
            sum += (Noise4(at * 0.52).r * 0.28 + Noise4(at * 1.15).g * 0.40 + Noise4(at * 1.7).b * 0.32) * c.z / 9.0;
        }
    }
    return sum;
}

struct WV
{
    float4 pos : SV_Position;
    float3 p : TEXCOORD0;
    float3 n : TEXCOORD1;
    float3 t : TEXCOORD2;                      // flood: cell xz | stream: along | crown, drop: unused
    float4 s : TEXCOORD3;                      // stream: moment, phi, radius, how far down 0..1 | crown: height on it, angle, age, seed | drop: radius
    float dist : TEXCOORD4;
};

float PxPerYalm(float dist) { return CamR.w * Screen.y * 0.5 / max(dist, 0.05); }
float2 OnScreen(float3 d) { return float2(dot(d, CamR.xyz), -dot(d, CamU.xyz)); }

// ---- light ----

// what is left of light after so much of this liquid: clear water takes little, blood nearly all
float3 Through(float path, float opacity)
{
    float3 thin = saturate(WaterHead(2).rgb);
    return exp(log(max(thin, 0.02)) * path * lerp(1.25, 26.0, opacity * opacity));
}
float WaterFresnel(float ndv) { return 0.035 + 0.965 * pow(1.0 - ndv, 4.2); }
float3 WaterGlint(float3 N, float3 V, float3 key, float3 light, float rough)
{
    float nh = saturate(dot(N, normalize(key + V)));
    return light * (pow(nh, lerp(900.0, 160.0, rough)) * lerp(5.0, 1.6, rough) + pow(nh, 46.0) * 0.20);
}

// ---- the flood ----

WV VSFlood(uint id : SV_VertexID)
{
    WV o;
    float4 h0 = WaterHead(0);
    uint side = uint(FloodRings) + 1;
    float2 cell = float2(id % side, id / side) / FloodRings * (WaterSide - 1.0);
    float4 g = GridSmooth(cell);
    float2 xz = h0.xy + cell * h0.z;
    float up = Chop(xz) * 0.24 * min(WaterHead(1).y, 0.4) * smoothstep(0.1, 0.7, g.y) * (1.0 - 0.8 * WaterHead(1).z);
    float2 rise = SteepAt(cell, h0.z);
    float froth = smoothstep(0.04, 0.36, length(rise)) * smoothstep(0.1, 0.7, g.y);
    if (froth > 0.0) up += Tumble(xz, RunOf(rise, WaterHead(1).z)) * 0.30 * min(WaterHead(1).y, 0.4) * froth * (1.0 - 0.8 * WaterHead(1).z);
    o.p = float3(xz.x, h0.w + g.x + up, xz.y);
    o.n = float3(0, 1, 0); o.t = float3(cell, 0); o.s = 0;
    o.pos = ClipOf(o.p); o.dist = o.pos.w;
    return o;
}

float4 PSFloodMesh(WV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w, cell = i.t.xy;
    float4 h0 = WaterHead(0), h1 = WaterHead(1), g = GridSmooth(cell);
    if (g.y < 0.012 || Misc.y < 0.5) discard;
    float3 there;
    bool ground = SurfaceAt(px, there);
    float beyond = ground ? ClipOf(there).w - i.dist : 1000.0;
    float alpha = h1.x * saturate(beyond / 0.010 + 0.5) * smoothstep(0.25, 0.8, i.dist);
    if (alpha < 0.004) discard;

    float3 V = normalize(WEye.xyz - i.p), key = KeyWorld(), light = max(SnowLight(px), 0.03);
    float thick = h1.z, calm = 1.0 - 0.85 * thick, foot = h0.z * 191.0 / 127.0 * 0.5 + i.dist * 0.0015;
    // the shape: grid, chop, ripples; the last fade out before they are too fine to draw
    float2 e = float2(1.0, 0.0), xz = i.p.xz;
    float2 slope = float2(GridSmooth(cell + e.xy).x - GridSmooth(cell - e.xy).x, GridSmooth(cell + e.yx).x - GridSmooth(cell - e.yx).x) / (2.0 * h0.z);
    float full = smoothstep(0.1, 0.7, g.y), c0 = Chop(xz), r0 = Ripple(xz), fine = smoothstep(18.0, 5.0, i.dist) * calm;
    float2 dc = float2(Chop(xz + float2(0.05, 0)) - c0, Chop(xz + float2(0, 0.05)) - c0) / 0.05, dr = float2(Ripple(xz + float2(0.03, 0)) - r0, Ripple(xz + float2(0, 0.03)) - r0) / 0.03;
    slope += dc * 0.24 * min(h1.y, 0.4) * full * calm + dr * 0.015 * fine * full;
    // on a slope it runs: lumps and streaks that go down with the current
    float2 rise = SteepAt(cell, h0.z), run = RunOf(rise, thick);
    float rapid = smoothstep(0.04, 0.36, length(rise)) * full, streak = 0.0, lump = 0.0;
    [branch] if (rapid > 0.002)
    {
        lump = Tumble(xz, run); streak = saturate((Streaks(xz, run) - 0.45) * 1.9 + 0.45);
        slope += float2(Tumble(xz + float2(0.05, 0), run) - lump, Tumble(xz + float2(0, 0.05), run) - lump) / 0.05 * 0.30 * min(h1.y, 0.4) * rapid * calm;
    }
    float3 N = normalize(float3(-slope.x, 1.0, -slope.y)), level = normalize(float3(-rise.x, 1.0, -rise.y));
    float ndv = saturate(dot(N, V));

    // what lies under it, bent by the slope of the surface
    float path = min(ground ? length(there - i.p) : 3.0, 3.0);
    float2 q = px + OnScreen(N - level) * PxPerYalm(i.dist) * min(path, 0.7) * 0.55;
    float3 bed = there, other;
    if (SurfaceAt(q, other) && ClipOf(other).w > i.dist + 0.01) { bed = other; path = min(length(other - i.p), 3.0); } else q = px;
    float deep = max(i.p.y - bed.y, 0.0);
    float3 col = Scene(q, lerp(0.3, 1.8, saturate(path)));
    // light the waves gather on the bottom: bright where the surface above is domed
    if (ground)
    {
        float2 bc = (bed.xz - h0.xy) / h0.z;
        float lap = GridSmooth(bc + e.xy * 1.5).x + GridSmooth(bc - e.xy * 1.5).x + GridSmooth(bc + e.yx * 1.5).x + GridSmooth(bc - e.yx * 1.5).x - 4.0 * GridSmooth(bc).x;
        float2 w = (Noise4(bed.xz * 0.21 + Misc.x * 0.02).rg - 0.5) * 0.10;
        float web = min(Noise4(bed.xz * 0.117 + w + Misc.x * float2(0.011, 0.007)).b, Noise4(bed.xz * 0.149 - w - Misc.x * float2(0.008, 0.013)).b);
        float lit = pow(saturate(web * 1.7), 4.0) * 1.1 + saturate(-lap * 9.0) * 0.9 - saturate(lap * 7.0) * 0.30;
        col *= 1.0 + lit * smoothstep(0.02, 0.18, deep) * calm * (1.0 - h1.w * h1.w);
    }
    float3 thinCol = WaterHead(2).rgb, deepCol = WaterHead(3).rgb, T = Through(path * 1.15, h1.w);
    float3 body = light * lerp(thinCol * 0.36, deepCol + thinCol * 0.10, smoothstep(0.1, 1.4, path * lerp(1.0, 5.0, h1.w)));
    col = col * T + body * (1.0 - T);
    // light through the crests
    float crest = saturate((g.x - g.w - h1.y * sqrt(saturate(g.y * (2.0 - g.y)))) * 9.0 + c0 * 0.22);
    col += thinCol * light * crest * 0.42 * (0.4 + 0.6 * saturate(dot(N.xz, -key.xz) + 0.5));

    // and what it mirrors
    float3 R = reflect(-V, N); R.y = max(R.y, 0.04); R = normalize(R);
    float fres = WaterFresnel(ndv);
    col = lerp(col, Mirror(i.p, R), saturate(fres * 1.15));
    col += WaterGlint(N, V, key, light, saturate(i.dist / 22.0 + thick * 0.4));

    // foam: where it was churned, and a line where anything stands in it
    float cells = Noise4(xz * 0.42 + slope * 0.05 + Misc.x * 0.006).b, froth = Noise4(xz * 1.3 - Misc.x * 0.010).b * 0.6 + Noise4(xz * 0.33).r * 0.4;
    float touch = ground ? exp(-min(path, beyond * 1.5) / 0.055) * (0.6 + 0.5 * froth) : 0.0;
    float lipFoam = smoothstep(0.55, 0.12, g.y) * 0.42;
    float moving = saturate(rapid * 4.0);                                          // the froth of still water would stand still in the rapids
    cells = lerp(cells, streak, moving); froth = lerp(froth, streak, moving);
    float much = saturate(g.z * lerp(0.62, 0.34, moving) + touch * 0.75 + lipFoam * (0.5 + froth)) * (1.0 - 0.75 * thick);
    float foam = smoothstep(1.02 - much, 1.34 - much, cells * 0.55 + froth * 0.60 + 0.12);
    float torn = lerp(0.62, 0.43, rapid);
    [branch] if (rapid > 0.002)
    {
        // bubbles within the streaks, going down with them: water shows between
        float3 ca = RunCopy(xz, run, 0), cb = RunCopy(xz, run, 1);
        float bubbles = (Noise4(ca.xy * 1.9).b * 0.6 + Noise4(ca.xy * 4.1).b * 0.4) * ca.z + (Noise4(cb.xy * 1.9).b * 0.6 + Noise4(cb.xy * 4.1).b * 0.4) * cb.z;
        float band = smoothstep(torn, torn + 0.34, streak + lump * 0.12) * saturate(rapid * 3.0) * (1.0 - 0.8 * thick);
        foam = max(foam * lerp(1.0, 0.45, moving), smoothstep(1.04 - 0.60 * band, 1.48 - 0.60 * band, bubbles + 0.28) * saturate(band * 4.0) * 0.95);
    }
    float3 white = lerp(float3(0.86, 0.93, 0.96), thinCol * 1.5, saturate(0.15 + h1.w * h1.w * 0.8)) * light * (0.62 + 0.45 * saturate(dot(N, key)));
    col = lerp(col, white, foam * 0.86);

    alpha *= smoothstep(0.012, 0.10, g.y) * saturate(max(deep, i.p.y - (h0.w + g.w)) / 0.012);
    return float4(sqrt(saturate(Shoulder(col))) * alpha, alpha);
}

// ---- what is in the air ----

// a round body of water of this thickness in front of the scene
float3 WaterBody(float3 N, float3 V, float2 px, float dist, float across, float foam)
{
    float4 h1 = WaterHead(1);
    float3 thinCol = WaterHead(2).rgb, deepCol = WaterHead(3).rgb, light = max(SnowLight(px), 0.03), key = KeyWorld();
    float ndv = saturate(dot(N, V)), path = across * ndv;
    // a lens: the scene behind it, pulled in and turned over toward the rim
    float2 lean = OnScreen(N);
    float small = smoothstep(0.09, 0.02, across);                                  // a drop is mostly highlight and sky
    float bend = min(across * PxPerYalm(dist) * 1.3, Screen.y * 0.16);
    float3 col = Misc.y > 0.5 ? Scene(clamp(px - lean * bend, 0.0, Screen.xy), 0.8) : light * 0.4, T = Through(path * 2.2 + 0.10, h1.w);
    col = col * T + light * lerp(thinCol * 0.42, deepCol, h1.w) * (1.0 - T);
    // the flood it hangs over is not in the picture of the scene: stand in for it, so that spray is not the colour of a dry floor
    col = lerp(col, light * lerp(thinCol * 0.62 + 0.16, thinCol * 0.6, h1.w), 0.62 * small);
    col *= lerp(lerp(0.52, 0.85, small), 1.06 + 0.30 * small, smoothstep(0.05, 0.55, ndv));                          // the dark rim that gives clear water its outline
    col += light * thinCol * 0.55 * pow(saturate(dot(-lean, OnScreen(key)) * 1.1), 3.0) * smoothstep(0.1, 0.5, ndv) * (1.0 - h1.w);   // light gathered on the far side
    float3 sky = Misc.y > 0.5 ? Scene(clamp(px + lean * Screen.y * 0.40, 0.0, Screen.xy), 4.5) : light;
    col = lerp(col, sky * 1.15 + light * 0.10, saturate(WaterFresnel(ndv) * 0.95 + 0.22 * small));
    col += WaterGlint(N, V, key, light, 0.25 + 0.5 * h1.z) * 1.1;
    float3 white = lerp(float3(0.88, 0.94, 0.97), thinCol * 1.5, saturate(0.12 + h1.w * h1.w * 0.85)) * light * (0.60 + 0.5 * saturate(dot(N, key) * 0.5 + 0.5));
    return lerp(col, white, foam * (1.0 - 0.75 * h1.z));
}
float Shown(float2 px, float dist) { return Seen(px, dist, 0.02) * smoothstep(0.35, 1.1, dist); }

// the noise without the kinks between its texels, for what is magnified and lit
float4 NoiseSmooth(float2 uv)
{
    float2 at = uv * 256.0 - 0.5, i = floor(at), f = at - i, f2 = f * f, f3 = f2 * f;
    float2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0, w3 = f3 / 6.0, a = w0 + w1, b = 1.0 - a;
    float2 p = (i - 0.5 + w1 / a) / 256.0, q = (i + 1.5 + w3 / b) / 256.0;
    return (Noise4(p) * a.x + Noise4(float2(q.x, p.y)) * b.x) * a.y + (Noise4(float2(p.x, q.y)) * a.x + Noise4(q) * b.x) * b.y;
}
// ropes and folds that run down a stream with the water in it
float StreamForm(float left, float phi, float seed)
{
    float u = phi / 6.2831853;
    return (NoiseSmooth(float2(u, left * 1.15 + seed)).r - 0.5) * 0.95 + (NoiseSmooth(float2(u + left * 0.7, left * 0.62 + seed * 1.7)).g - 0.5) * 0.75;
}

WV VSStream(uint id : SV_VertexID)
{
    WV o;
    uint first = uint(Misc.z), ring = id / (StreamSectors + 1), sector = id % (StreamSectors + 1);
    float4 h0 = Fl(first);
    float down = ring / StreamRings, x = down * (h0.x - 1.0);
    Arm a = ArmAt(first, h0.x, x);
    int row = min(int(x), int(h0.x) - 2);
    float3 way = lerp(Fl(first + 5 + 2 * row).xyz, Fl(first + 7 + 2 * row).xyz, saturate(x - row)), along = normalize(way + float3(0, -1e-4, 0));
    float3 side = normalize(cross(along, float3(0.31, 0.0, 0.95))), other = cross(along, side);
    float phi = sector * 6.2831853 / StreamSectors;
    float3 n = side * cos(phi) + other * sin(phi);
    float r = max(a.r, 0.0);
    o.p = a.p + n * (r * (1.0 + StreamForm(a.k, phi, h0.y) * 0.62));
    o.n = n; o.t = along; o.s = float4(a.k, phi, r, down);
    o.pos = ClipOf(o.p); o.dist = o.pos.w;
    return o;
}

float4 PSStream(WV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    uint first = uint(Misc.z);
    float seed = Fl(first).y, k = i.s.x, phi = i.s.y, r = i.s.z;
    float alpha = Fl(first + 1).x * Shown(px, i.dist) * smoothstep(0.0, 0.10, i.s.w) * smoothstep(0.002, 0.007, r);
    if (alpha < 0.004) discard;
    float3 V = normalize(WEye.xyz - i.p), T = normalize(i.t), N0 = normalize(i.n - T * dot(i.n, T)), B = cross(T, N0);
    if (dot(N0, V) < -0.12) discard;                                               // the far wall would show through the near one, ring by ring
    float speed = 1.5 + 9.8 * i.s.w * 1.05, h = StreamForm(k, phi, seed);
    float hp = (StreamForm(k, phi + 0.16, seed) - h) / 0.16, hk = (StreamForm(k + 0.05, phi, seed) - h) / 0.05;
    float3 N = normalize(N0 - B * hp * 0.80 + T * hk * 0.62 * r / speed);
    if (dot(N, V) < 0.0) N = normalize(N - V * dot(N, V) * 1.05);
    // it takes up air as it falls, in streaks, and most where it is about to land
    float u = phi / 6.2831853, streak = Noise4(float2(u + k * 0.5, k * 1.1 + seed)).b * 0.50 + Noise4(float2(u, k * 1.9 + seed)).g * 0.35 + 0.08;
    float much = saturate(0.16 + 0.34 * i.s.w + 0.45 * smoothstep(0.86, 1.0, i.s.w)) * smoothstep(0.02, 0.09, r);
    float foam = smoothstep(1.0 - much, 1.55 - much, streak + 0.20 + h * 0.30) * 0.80;
    float3 col = WaterBody(N, V, px, i.dist, r * 2.0, foam);
    alpha *= lerp(0.97, 0.86, saturate(dot(N, V)));
    return float4(sqrt(saturate(Shoulder(col))) * alpha, alpha);
}

// a sheet thrown up in a ring, breaking into fingers along its rim
WV VSCrown(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    WV o;
    uint first = uint(Misc.z) + inst * 2, ring = id / (CrownSectors + 1), sector = id % (CrownSectors + 1);
    float4 a = Fl(first), b = Fl(first + 1);
    float up = ring / 8.0, ang = (sector % CrownSectors) * 6.2831853 / CrownSectors, age = b.y;
    float fingers = 0.62 + 0.75 * pow(Noise4(float2(ang / 6.2831853, b.z)).g, 1.4) + 0.16 * sin(ang * 8.0 + b.z * 40.0);
    float rise = sin(saturate(age * 1.08) * 3.14159265), tall = b.x * fingers * rise, wide = a.w * (0.85 + 1.35 * sqrt(age));
    float2 dir = float2(cos(ang), sin(ang));
    float rad = wide + tall * up * up * 0.75;
    o.p = a.xyz + float3(dir.x * rad, tall * up - 0.03, dir.y * rad);
    o.n = normalize(float3(dir.x, -1.5 * up, dir.y)); o.t = 0; o.s = float4(up, ang, age, b.z);
    o.pos = ClipOf(o.p); o.dist = o.pos.w;
    return o;
}
float4 PSCrown(WV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float up = i.s.x, age = i.s.z;
    float holes = Noise4(float2(i.s.y / 6.2831853, up * 0.12 + i.s.w + age * 0.1)).r;
    float alpha = WaterHead(1).x * Shown(px, i.dist) * (1.0 - smoothstep(0.55, 1.0, age)) * (1.0 - smoothstep(0.45, 1.0, up * (0.55 + 0.75 * age) + holes * 0.38));
    if (alpha < 0.01) discard;
    float3 V = normalize(WEye.xyz - i.p), N = normalize(i.n);
    if (dot(N, V) < 0.0) N = -N;
    N = normalize(N + (Noise4(float2(i.s.y / 6.2831853, up * 0.15 + i.s.w)).rgg - 0.5) * 0.9);
    float3 col = WaterBody(N, V, px, i.dist, 0.05, saturate(0.10 + 0.40 * smoothstep(0.35, 0.9, up) * holes + 0.15 * age));
    alpha *= lerp(0.92, 0.62, saturate(dot(N, V)));
    return float4(sqrt(saturate(Shoulder(col))) * alpha, alpha);
}

WV VSDroplet(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    WV o;
    uint first = uint(Misc.z) + inst * 2, ring = id / (DropSectors + 1), sector = id % (DropSectors + 1);
    float4 a = Fl(first), b = Fl(first + 1);
    float dist = max(ClipOf(a.xyz).w, 0.05), speed = length(b.xyz), r = max(a.w, 0.9 / PxPerYalm(dist));
    float3 along = speed > 0.01 ? b.xyz / speed : float3(0, -1, 0), side = normalize(cross(along, float3(0.31, 0.02, 0.95))), other = cross(along, side);
    float th = ring / 8.0 * 3.14159265, ph = sector * 6.2831853 / DropSectors, stretch = 1.0 + min(speed * 0.11, 1.1), wob = 1.0 + 0.14 * sin(Misc.x * 23.0 + inst * 2.4);
    float c = cos(th), s = sin(th);
    float3 n = side * (s * cos(ph)) + other * (s * sin(ph));
    float tail = c < 0.0 ? 1.0 + 0.5 * (stretch - 1.0) : 1.0;                      // round in front, drawn out behind
    o.p = a.xyz + (n * wob + along * (c * stretch * tail / wob)) * r;
    o.n = normalize(n / wob + along * (c / (stretch * tail))); o.t = 0; o.s = float4(r, 0, 0, 0);
    o.pos = ClipOf(o.p); o.dist = o.pos.w;
    return o;
}
float4 PSDroplet(WV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float alpha = WaterHead(1).x * Shown(px, i.dist);
    if (alpha < 0.01) discard;
    float3 col = WaterBody(normalize(i.n), normalize(WEye.xyz - i.p), px, i.dist, i.s.x * 2.0, 0.14);
    alpha *= 0.82;
    return float4(sqrt(saturate(Shoulder(col))) * alpha, alpha);
}

// ---- on the glass: the player is drenched ----
// 0 alpha, how wet 0..1, how thick a liquid, opacity   2 colour where thin (linear)   3 age, seed   4, 5 a douse: seconds since it came, strength, seed

// a bucketful down the glass: a ragged front with a fat lip, and behind it a sheet that thins into ropes. p in pixels of a 1080 line screen
float Douse(float2 p, float4 d, float ropes)
{
    if (d.x < 0.0 || d.x > 5.0) return 0.0;
    float fingers = Noise4(float2(p.x / 1500.0 + d.z, d.z * 3.1)).r * 0.75 + Noise4(float2(p.x / 460.0 - d.z, d.z)).g * 0.25;
    float front = d.x * (700.0 + 1500.0 * fingers) + d.x * d.x * 260.0 - 60.0, behind = front - p.y;
    if (behind < 0.0) return 0.0;
    float gone = behind / 1500.0 + d.x * 0.16, thin = saturate(gone * 1.15);
    float sheet = smoothstep(thin * 0.80, thin * 0.80 + 0.30, ropes + 0.16) * exp(-gone * 1.5) * 0.62;
    // it comes down in rolls, or a clear sheet would show nothing
    float roll = Noise4(float2(p.x / 1300.0 + d.z, behind / 1500.0 + d.z)).g * 0.6 + Noise4(float2(p.x / 520.0 - d.z, behind / 640.0)).r * 0.4;
    sheet *= 0.25 + 1.6 * smoothstep(0.28, 0.72, roll);
    float lip = exp(-pow((behind - 30.0) / 34.0, 2.0)) * 0.80 * saturate(1.8 - d.x);
    return max(sheet, lip) * smoothstep(0.0, 14.0, behind) * d.y;
}

// the air it carries: white at the front, and in streaks behind it
float DouseFroth(float2 p, float4 d)
{
    if (d.x < 0.0 || d.x > 2.5) return 0.0;
    float fingers = Noise4(float2(p.x / 1500.0 + d.z, d.z * 3.1)).r * 0.75 + Noise4(float2(p.x / 460.0 - d.z, d.z)).g * 0.25;
    float behind = d.x * (700.0 + 1500.0 * fingers) + d.x * d.x * 260.0 - 60.0 - p.y;
    float streak = Noise4(float2(p.x / 210.0, behind / 1500.0 + d.z)).g * 0.6 + Noise4(p / 330.0 + float2(0.0, -d.x * 1.5)).b * 0.4;
    return smoothstep(0.0, 18.0, behind) * exp(-max(behind, 0.0) / 210.0) * smoothstep(0.38, 0.66, streak) * d.y * saturate(1.8 - d.x);
}

float DrenchFilm(float2 px, float wet, float age, float seed, float slow, float4 d4, float4 d5)
{
    float2 p = px * 1080.0 * Screen.w, mid = (px * Screen.zw - 0.5) * float2(1.15, 1.0);
    float away = smoothstep(0.10, 0.56, length(mid)), wide = Screen.x * 1080.0 * Screen.w, h = 0.0;
    // ropes of running water: noise drawn out down the glass, that slides
    float bend = (Noise4(p / 1900.0 + seed).g - 0.5) * 0.10;
    float ropes = Noise4(float2(p.x / 620.0 + bend + seed, p.y / 5200.0 - age * 0.085 * slow)).r * 0.62 + Noise4(float2(p.x / 270.0 + bend * 2.0 - seed, p.y / 3100.0 - age * 0.13 * slow)).g * 0.38;
    float swell = Noise4(float2(p.x / 700.0 + seed, p.y / 900.0 - age * 0.30 * slow)).g;
    // the standing film: nearly all of the rim, only threads in the middle
    float open = lerp(0.70, 0.40, away * wet);
    h = smoothstep(open, open + 0.22, ropes) * (0.20 + 0.34 * swell) * lerp(0.55, 1.0, away) * wet;
    h = max(h, max(Douse(p, d4, ropes), Douse(p, d5, ropes)) * lerp(0.75, 1.0, away));

    // rivulets: a fat head that sticks and slips, and the track it leaves
    float column = floor(p.x / 96.0);
    [loop] for (int k = -1; k <= 1; k++)
    {
        float id = column + k, h1 = Hash(float2(id, seed + 1.0)), h2 = Hash(float2(id, seed + 2.0)), h3 = Hash(float2(id, seed + 3.0));
        float side = saturate(abs(id * 96.0 / wide - 0.5) * 2.0);
        if (h1 > lerp(0.22, 0.95, side) * wet) continue;
        float period = lerp(2.6, 6.0, h3) / slow, since = age / period + h2 * 5.0, turn = floor(since), u = since - turn;
        float r4 = Hash(float2(id + turn * 7.0, seed + 5.0)), rad = lerp(7.0, 15.0, r4 * r4);
        float stick = (floor(u * 3.0) + smoothstep(0.25, 1.0, frac(u * 3.0))) / 3.0, from = r4 * 420.0 - 120.0, head = from + stick * (1240.0 - from);
        float x0 = (id + 0.25 + 0.5 * frac(h2 * 7.7 + turn * 0.37)) * 96.0;
        float at = min(p.y, head), wob = (Noise4(float2(at / 1300.0 + h1, id * 0.137 + turn * 0.21)).r - 0.5) * 90.0;
        float dx = p.x - x0 - wob, tail = saturate((p.y - from) / 160.0) * step(p.y, head) * (1.0 - smoothstep(420.0, 900.0, head - p.y));
        float tw = rad * (0.42 + 0.30 * Noise4(float2(p.y / 420.0, h1 + turn * 0.3)).g);
        h = SMaxH(h, sqrt(saturate(1.0 - dx * dx / (tw * tw))) * 0.42 * tail);
        float2 e = float2(dx, p.y - head); e.y *= e.y < 0.0 ? 0.45 : 0.95;
        h = SMaxH(h, sqrt(saturate(1.0 - dot(e, e) / (rad * rad))) * 0.95);
    }

    // standing drops, three sizes; the running water has swept them up where it is, and a douse washes them all away for a moment
    float washed = 1.0;
    if (d4.x >= 0.0) washed *= 1.0 - d4.y * exp(-max(d4.x - 0.7, 0.0) * 1.1) * step(0.25, d4.x);
    if (d5.x >= 0.0) washed *= 1.0 - d5.y * exp(-max(d5.x - 0.7, 0.0) * 1.1) * step(0.25, d5.x);
    [loop] for (int layer = 0; layer < 3; layer++)
    {
        float cs = layer == 0 ? 92.0 : layer == 1 ? 44.0 : 21.0;
        float2 g = floor(p / cs + layer * 0.37), q = p / cs + layer * 0.37 - g;
        float h1 = Hash(g + seed + layer * 17.0), h2 = Hash(g * 1.7 + seed + 3.0), h3 = Hash(g * 2.9 + seed + 5.0), h4 = Hash(g * 4.1 + seed + 7.0);
        if (h1 > lerp(layer == 0 ? 0.03 : 0.12, layer == 0 ? 0.58 : 0.78, away) * wet) continue;
        float life = 6.0 + 8.0 * h2, u = frac(age / life + h3), full = smoothstep(0.0, 0.12, u) * (1.0 - smoothstep(0.90, 1.0, u)) * washed;
        float r = (0.09 + 0.17 * h4 * h4 + 0.03 * h4) * (0.35 + 0.65 * full);
        float2 e = q - (0.28 + 0.44 * float2(h2, h3)); e.y *= 0.88; e.x *= 1.0 - 0.22 * clamp(e.y / r, -1.0, 1.0);
        float a = atan2(e.y, e.x); r *= 1.0 + 0.10 * sin(a * 2.0 + h2 * 20.0) + 0.07 * sin(a * 3.0 + h3 * 20.0);
        h = max(h, sqrt(saturate(1.0 - dot(e, e) / (r * r))) * (layer == 0 ? 0.90 : layer == 1 ? 0.62 : 0.40) * smoothstep(0.02, 0.3, full));
    }
    return h;
}

float4 PSDrench(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    if (Misc.y < 0.5) return 0;
    float unit = Screen.y / 1080.0, e = 1.6 * unit, slow = lerp(1.0, 0.18, a.z), hs[3] = { 0.0, 0.0, 0.0 };
    [loop] for (int tap = 0; tap < 3; tap++)
        hs[tap] = DrenchFilm(px + float2(tap == 1 ? e : 0.0, tap == 2 ? e : 0.0), a.y, d3.x, d3.y, slow, d4, d5);
    float h = hs[0], cover = smoothstep(0.004, 0.09, h) * a.x;
    if (cover < 0.004) return 0;
    float3 n = normalize(float3(-float2(hs[1] - h, hs[2] - h) / e * 15.0 * unit, 1.0)), key = normalize(float3(KeyDir.xy, max(KeyDir.z, 0.35)));
    float bent = length(n.xy);
    // it bends what is behind it, and blurs it a little where it is deep
    float3 behind = Scene(clamp(px - n.xy * 88.0 * unit, 0.0, Screen.xy), 0.4 + 1.5 * h);
    float3 thin = max(c.rgb, 0.02), T = exp(log(thin) * h * lerp(0.42, 7.0, a.w * a.w)), light = max(Ambient(px), 0.02);
    float3 col = behind * T + light * thin * 0.55 * (1.0 - T);
    col *= 1.0 - 0.55 * smoothstep(0.25, 0.85, bent);                                 // the dark line where the surface turns away
    float focus = pow(saturate(dot(n.xy / max(bent, 1e-4), -normalize(key.xy + 1e-4))), 3.0) * smoothstep(0.10, 0.50, bent) * (1.0 - smoothstep(0.70, 0.95, bent));
    col += (behind * 0.8 + light * 0.25) * focus * (1.0 - a.w * 0.7);
    float glint = pow(saturate(dot(n, normalize(key + float3(0, 0, 1)))), 110.0) * 2.2 * smoothstep(0.08, 0.3, bent) + pow(saturate(dot(n, normalize(float3(0.55, -0.25, 0.78)))), 40.0) * 0.35;
    col += glint * (light * 0.9 + 0.12) * smoothstep(0.03, 0.15, h);
    float2 p = px * 1080.0 * Screen.w;
    float froth = max(DouseFroth(p, d4), DouseFroth(p, d5)) * 0.55 * (1.0 - 0.75 * a.z);
    col = lerp(col, lerp(float3(0.86, 0.93, 0.96), thin * 1.4, saturate(0.15 + a.w * a.w)) * light * 1.1, froth);
    return float4(col * cover, cover);
}
