// The one GPU pass: swept tubes, tube-attached cups, solids (drops, chain links), one surface model. Batch layout: GpuBatch.cs. Entry points: VSTube VSCup VSSolid PSMain VSFull PSResolve.
// Space: pixels, x right, y down, z toward the viewer, orthographic.

#define PI  3.14159265
#define TAU 6.28318531

cbuffer Frame : register(b0)
{
    float4 Screen;                    // W, H, 1/W, 1/H
    float4 Env;                       // time, depth range (px), rain, shadow strength
    float4 Key, Fill, Rim;            // xyz: direction toward the light, view space
    float4 KeyCol, FillCol, RimCol;   // rgb
    float4 Shadow;                    // xy: direction the shadow falls, z: px of offset per px of height, w: 1 in the shadow pass
};

cbuffer Materials : register(b1) { float4 Mat[16 * 4]; }  // per material: (albedo, metal) (F0, rough) (env, ambient, wrap, 0) (scatter, 0)
cbuffer Liquids   : register(b2) { float4 Liq[8 * 3]; }   // per liquid: (thin rgb, opacity) (deep rgb, edge opacity) (gloss, caustic, env, absorb)

// The batch arrives as 1024-wide float4 textures; element i is texel (i % 1024, i / 1024).
Texture2D<float4> Rows   : register(t0);
Texture2D<float4> Tubes  : register(t1);
Texture2D<float4> Cups   : register(t2);
Texture2D<float4> Solids : register(t3);
Texture2D<float4> Film   : register(t4);

float4 Fetch(Texture2D<float4> t, uint i) { return t.Load(int3(i & 1023u, i >> 10, 0)); }

struct V2P
{
    float4 pos : SV_Position;
    float3 n   : TEXCOORD0;   // base normal
    float3 ax  : TEXCOORD1;   // along the tube
    float3 ar  : TEXCOORD2;   // round the tube
    float4 a   : TEXCOORD3;   // kind (0 skin, 1 cup, 2 solid), material, wet, tone
    float4 b   : TEXCOORD4;   // skin: WX, WRing, BumpAmp, phi | cup: ring, open, phi, angle
    float4 c   : TEXCOORD5;   // -, fog, alpha, elevation
    float4 d   : TEXCOORD6;   // bumpWave, oy, radius, arc
    float4 e   : TEXCOORD7;   // film thickness px, seed, diameter, tube
};

// ---- noise ----

float Hash01(uint h)  // DrawHelpers.Hash01
{
    h ^= h >> 16; h *= 0x7feb352du;
    h ^= h >> 15; h *= 0x846ca68bu;
    h ^= h >> 16;
    return (h & 0xFFFFFFu) * (1.0 / 16777216.0);
}

float Smooth(float t) { t = saturate(t); return t * t * (3.0 - 2.0 * t); }
float sq(float x) { return x * x; }

uint Lattice(int x, int y) { return (uint)x * 73856093u ^ (uint)y * 19349663u; }

float VNoise(float2 p)  // value noise, 0..1
{
    float2 i = floor(p), f = p - i, w = f * f * (3.0 - 2.0 * f);
    int x = (int)i.x, y = (int)i.y;
    return lerp(lerp(Hash01(Lattice(x, y)), Hash01(Lattice(x + 1, y)), w.x), lerp(Hash01(Lattice(x, y + 1)), Hash01(Lattice(x + 1, y + 1)), w.x), w.y);
}

float2 Micro(float2 p)  // slope of two octaves of value noise: pores and fine wrinkles
{
    float2 g = 0; float amp = 1.0;
    [unroll] for (int o = 0; o < 2; o++)
    {
        float2 i = floor(p), f = p - i, w = f * f * (3.0 - 2.0 * f), dw = 6.0 * f * (1.0 - f);
        int x = (int)i.x, y = (int)i.y;
        float a = Hash01(Lattice(x, y)), b = Hash01(Lattice(x + 1, y)), c = Hash01(Lattice(x, y + 1)), d = Hash01(Lattice(x + 1, y + 1));
        g += amp * float2(dw.x * lerp(b - a, d - c, w.y), dw.y * lerp(c - a, d - b, w.x));
        p = p * 2.3 + 17.0; amp *= 0.5;
    }
    return g;
}

struct Cells { float f1, f2; float2 d1, d2; float id; };  // nearest two feature points: distances and the vectors to them

Cells Worley(float2 p)
{
    float2 ip = floor(p), fp = p - ip;
    Cells c; c.f1 = c.f2 = 9.0; c.d1 = c.d2 = 0; c.id = 0;
    [unroll] for (int j = -1; j <= 1; j++)
    [unroll] for (int i = -1; i <= 1; i++)
    {
        uint h = Lattice((int)ip.x + i, (int)ip.y + j);
        float2 o = float2(i, j) + float2(Hash01(h), Hash01(h + 17u)) - fp;
        float d = dot(o, o);
        if (d < c.f1) { c.f2 = c.f1; c.d2 = c.d1; c.f1 = d; c.d1 = o; c.id = Hash01(h + 31u); }
        else if (d < c.f2) { c.f2 = d; c.d2 = o; }
    }
    c.f1 = sqrt(c.f1); c.f2 = sqrt(c.f2);
    return c;
}

// ---- relief: StrokeParasite.PapillaHeight, the field the coat simulation reads (same layout, softer dome profile) ----

static const float VentralSmoothCos = 0.21394485;  // cos(SuckerRowAngle + asin(SuckerRadiusFrac) + 0.10)
static const float VentralFadeCos   = 0.55;

float PapillaHeight(float wx, float wring, float oy, float cosPhi, float sinPhi)
{
    float dorsal = Smooth((VentralSmoothCos - cosPhi) / VentralFadeCos);
    if (dorsal <= 0.0) return 0.0;
    float x = wx + cosPhi * wring;
    float y = oy + sinPhi * wring;
    const float pitchAlong = 1.48, pitchAround = 0.62;
    int iy = (int)floor(y / pitchAround);
    float rowShift = (Hash01((uint)iy * 83492791u ^ 0x2C1B3C6Du) - 0.5) * pitchAlong;
    int ix = (int)floor((x - rowShift) / pitchAlong);
    float best = 0.0;
    [unroll] for (int k = -1; k <= 1; k++)
    {
        int cellX = ix + k;
        uint h = (uint)cellX * 73856093u ^ (uint)iy * 19349663u ^ 0x45D9F3Bu;
        float cx = (cellX + 0.5) * pitchAlong + rowShift + (Hash01(h + 11u) - 0.5) * (pitchAlong * 0.32);
        float cy = (iy + 0.5) * pitchAround + (Hash01(h + 17u) - 0.5) * (pitchAround * 0.30);
        float shear = (Hash01(h + 29u) - 0.5) * 0.45;
        float dx = x - cx, dy = y - cy;
        float along = dx + shear * dy, around = dy - shear * dx;
        float halfLength = (0.58 + 0.04 * Hash01(h + 37u)) * 0.80;
        float halfWidth = 0.19 + 0.025 * Hash01(h + 41u);
        float widthTaper = 1.0 - 0.08 * clamp(along / halfLength, -1.0, 1.0);
        float halfSegment = max(0.0, halfLength - halfWidth);
        float endDistance = along - clamp(along, -halfSegment, halfSegment);
        float d2 = endDistance * endDistance + around * around / (widthTaper * widthTaper);
        float radius2 = halfWidth * halfWidth;
        if (d2 >= radius2) continue;
        float t2 = d2 / radius2, dome = (1.0 - t2) * (1.0 - t2);  // zero slope at the rim, rounded crest
        best = max(best, dome * (0.70 + 0.30 * Hash01(h + 53u)));
    }
    return best * dorsal;
}

// ---- colour: the per-effect hue override (DrawHelpers.ComputeColorOverride) and saturation boost ----

float3 RgbToHsv(float3 c)  // hue in degrees
{
    float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b)), d = mx - mn, h = 0;
    if (d > 1e-5) h = mx == c.r ? fmod((c.g - c.b) / d + 6.0, 6.0) : (mx == c.g ? (c.b - c.r) / d + 2.0 : (c.r - c.g) / d + 4.0);
    return float3(h * 60.0, mx > 1e-5 ? d / mx : 0.0, mx);
}

float3 HsvToRgb(float h, float s, float v)
{
    h = fmod(fmod(h, 360.0) + 360.0, 360.0);
    float c = v * s, x = c * (1.0 - abs(fmod(h / 60.0, 2.0) - 1.0)), m = v - c;
    float3 r = h < 60 ? float3(c, x, 0) : h < 120 ? float3(x, c, 0) : h < 180 ? float3(0, c, x) : h < 240 ? float3(0, x, c) : h < 300 ? float3(x, 0, c) : float3(c, 0, x);
    return r + m;
}

float3 Recolour(float3 col, float4 ov, bool boost)  // ov: (hue, saturation, valuePower, valueScale); valueScale 0 = no override
{
    if (ov.w <= 0.0) return col;
    if (boost && ov.y >= 0.05)  // pull a chromatic override's saturation into the base colour, softly (DrawHelpers.BoostSaturation, SoftDye)
    {
        float mx = max(col.r, max(col.g, col.b)), mn = min(col.r, min(col.g, col.b)), have = mx > 1e-4 ? (mx - mn) / mx : 0.0;
        if (have >= 1e-3 && ov.y > have) col = mx - (mx - col) * (saturate(lerp(have, ov.y, 0.4)) / have);
    }
    float3 hsv = RgbToHsv(saturate(col));
    float s = ov.y < 0.05 ? 0.0 : (hsv.y < 0.05 ? ov.y : hsv.y);
    return HsvToRgb(ov.y < 0.05 ? 0.0 : ov.x, s, pow(hsv.z, ov.z) * ov.w);
}

// ---- surface model: per-pixel port of Matcap.Shade (same inputs, lights, tone map) plus studio term, key shadowing and translucency ----

struct Surf { float3 albedo, f0, scatter; float metal, rough, env, amb, wrap; };

Surf LoadSurf(uint id)
{
    float4 a = Mat[id * 4], b = Mat[id * 4 + 1], c = Mat[id * 4 + 2], d = Mat[id * 4 + 3];
    Surf s; s.albedo = a.xyz; s.metal = a.w; s.f0 = b.xyz; s.rough = b.w;
    s.env = c.x; s.amb = c.y; s.wrap = c.z; s.scatter = d.xyz;
    return s;
}

float3 Environment(float3 r)
{
    float up = -r.y;
    float3 e = lerp(float3(0.006, 0.006, 0.008), float3(0.085, 0.100, 0.135), Smooth((up + 0.35) / 1.20));
    float band = up + 0.02;
    e += float3(0.38, 0.25, 0.15) * (exp(-(band * band) / 0.04) * 0.30 * Smooth((r.z + 0.6) / 1.0));
    e += RimCol.rgb * (pow(max(0.0, dot(r, Rim.xyz)), 7.0) * 0.85);
    e += KeyCol.rgb * (pow(max(0.0, dot(r, Key.xyz)), 12.0) * 0.55);
    return e;
}

float3 SoftBoxes(float3 r)  // what a wet surface mirrors in a studio: key softbox, soft dome, rim strip
{
    float3 k = normalize(Key.xyz), u = normalize(cross(k, float3(0, 0, 1)) + 1e-4), v = cross(k, u);
    float3 d = r - k * dot(r, k);
    float key = exp(-(sq(dot(d, u) / 0.30) + sq(dot(d, v) / 0.60))) * smoothstep(0.0, 0.6, dot(r, k));
    float dome = pow(saturate(dot(r, k) * 0.5 + 0.5), 3.0);
    float3 q = normalize(Rim.xyz), qu = normalize(cross(q, float3(0, 0, 1)) + 1e-4), qv = cross(q, qu);
    float3 e = r - q * dot(r, q);
    float rim = exp(-(sq(dot(e, qu) / 0.10) + sq(dot(e, qv) / 0.6))) * smoothstep(0.0, 0.5, dot(r, q));
    float rimDome = pow(saturate(dot(r, q) * 0.5 + 0.5), 3.0);
    return KeyCol.rgb * (key * 1.30 + dome * 0.12) + RimCol.rgb * (rim * 0.60 + rimDome * 0.06);
}

float3 ToDisplay(float3 lin)
{
    float3 x = 1.0 - exp(-1.55 * max(lin, 0.0));  // soft shoulder, then linear to display
    return pow(x, 1.0 / 2.2);
}

float3 ToLinear(float3 disp) { return -log(1.0 - min(pow(max(disp, 0.0), 2.2), 0.999)) / 1.55; }  // the inverse of ToDisplay

// n: unit view-space normal; ao scales sky light; spread widens the highlight where the normal is rough at pixel scale; keyVis = key light arriving (self-shadow); thin = light through the flesh; studio adds the softboxes.
float3 ShadeLin(float3 n, Surf s, float ao, float spread, float keyVis, float thin, float studio)
{
    n.z = max(n.z, 0.0); n = normalize(n + float3(0, 0, 1e-4));
    float ndlKey = max(0.0, dot(n, Key.xyz)), ndlRim = max(0.0, dot(n, Rim.xyz));
    float dKey = ndlKey, dFill = max(0.0, dot(n, Fill.xyz));
    if (s.wrap > 0.0)
    {
        float inv = 1.0 / (1.0 + s.wrap);
        dKey = max(0.0, (dot(n, Key.xyz) + s.wrap) * inv);
        dFill = max(0.0, (dot(n, Fill.xyz) + s.wrap) * inv);
    }
    float3 irr = KeyCol.rgb * (1.30 * dKey * keyVis) + FillCol.rgb * (0.22 * dFill) + s.amb;
    float3 diffuse = s.albedo * irr * (1.0 - s.metal) * ao;
    if (any(s.scatter))
    {
        float t = dot(n, Key.xyz) / 0.42;
        diffuse += s.scatter * (exp(-t * t) * (0.35 + 0.65 * (1.0 - n.z)) * (1.0 - s.metal));
    }
    if (thin > 0.0)  // light that went through: warm, strongest facing away from the key and at the edges
    {
        float through = pow(saturate(dot(n, -Key.xyz) * 0.5 + 0.5), 1.6) * (0.35 + 0.65 * (1.0 - n.z));
        diffuse += thin * through * (s.scatter * 4.0 + s.albedo * 0.7) * KeyCol.rgb * 0.60;
    }
    float rough = saturate(sqrt(s.rough * s.rough + spread));
    float3 h = normalize(Key.xyz + float3(0, 0, 1));
    float nh = max(0.0, dot(n, h)), vh = max(0.0, h.z);
    float pT = 12.0 + 520.0 * (1.0 - rough) * (1.0 - rough);
    float lobe = pow(nh, pT) * 1.7 + pow(nh, max(3.0, pT * 0.11)) * 0.16;
    float3 spec = (s.f0 + (1.0 - s.f0) * pow(1.0 - vh, 5.0)) * KeyCol.rgb * (lobe * ndlKey * keyVis);
    float3 r = 2.0 * n.z * n - float3(0, 0, 1);
    float blur = min(0.85, rough * rough * 1.6);
    float3 mirror = lerp(Environment(r), float3(0.050, 0.055, 0.068), blur);
    mirror += studio * SoftBoxes(r) * (1.0 - blur);
    float3 envF = s.f0 + (1.0 - s.f0) * (pow(1.0 - n.z, 3.0) * 0.55);
    float3 refl = mirror * s.env * envF * (0.55 + 0.45 * s.metal) * ao;
    float3 rim = RimCol.rgb * (0.30 * pow(1.0 - n.z, 2.4) * ndlRim) * (0.25 + 0.75 * s.metal);
    return diffuse + spec + refl + rim;
}

float3 Shade(float3 n, Surf s, float ao, float spread, float keyVis, float thin, float studio) { return ToDisplay(ShadeLin(n, s, ao, spread, keyVis, thin, studio)); }

// ---- rope: StrokeRope's strand profile, height by angle (1 crown, 0 valley) and its slope; x = 3 phi / tau, three strands per turn ----

float RopeHeight(float x) { return pow(max(0.03, 0.5 + 0.5 * cos(frac(x) * TAU)), 0.80); }

float RopeSlope(float x) { float a = frac(x) * TAU; return 0.80 * pow(max(0.03, 0.5 + 0.5 * cos(a)), -0.20) * (-0.5 * sin(a)); }

// ---- tube rows ----

struct RowS { float2 P, T; float R, Arc, SinA, CapW, Psi, Wet, Tone, Lump, WX, WRing, Bump, CapAx; };

RowS LoadRow(uint i, bool full)
{
    float4 a = Fetch(Rows, i * 4);
    RowS r = (RowS)0; r.P = a.xy; r.R = a.z; r.Arc = a.w;
    if (!full) return r;
    float4 b = Fetch(Rows, i * 4 + 1), c = Fetch(Rows, i * 4 + 2), d = Fetch(Rows, i * 4 + 3);
    r.T = b.xy; r.SinA = b.z; r.CapW = b.w; r.Psi = c.x; r.Wet = c.y; r.Tone = c.z; r.Lump = c.w;
    r.WX = d.x; r.WRing = d.y; r.Bump = d.z; r.CapAx = d.w;
    return r;
}

// f in [0, count-1]: Catmull-Rom for the path, linear for the rest.
RowS SampleRows(uint start, uint count, float f)
{
    uint i1 = min((uint)floor(f), count - 2);
    float t = f - (float)i1;
    uint i0 = i1 > 0 ? i1 - 1 : 0, i2 = i1 + 1, i3 = min(i2 + 1, count - 1);
    RowS b = LoadRow(start + i1, true), c = LoadRow(start + i2, true);
    float2 p0 = LoadRow(start + i0, false).P, p3 = LoadRow(start + i3, false).P;
    float t2 = t * t, t3 = t2 * t;
    RowS r;
    r.P = 0.5 * (2.0 * b.P + (c.P - p0) * t + (2.0 * p0 - 5.0 * b.P + 4.0 * c.P - p3) * t2 + (-p0 + 3.0 * b.P - 3.0 * c.P + p3) * t3);
    r.T = normalize(lerp(b.T, c.T, t));
    r.R = lerp(b.R, c.R, t); r.Arc = lerp(b.Arc, c.Arc, t); r.SinA = lerp(b.SinA, c.SinA, t); r.CapW = lerp(b.CapW, c.CapW, t);
    r.Psi = lerp(b.Psi, c.Psi, t); r.Wet = lerp(b.Wet, c.Wet, t); r.Tone = lerp(b.Tone, c.Tone, t); r.Lump = lerp(b.Lump, c.Lump, t);
    r.WX = lerp(b.WX, c.WX, t); r.WRing = lerp(b.WRing, c.WRing, t); r.Bump = lerp(b.Bump, c.Bump, t); r.CapAx = lerp(b.CapAx, c.CapAx, t);
    return r;
}

float FindRow(uint start, uint count, float arc)  // fractional row index at an arc length
{
    uint lo = 0, hi = count - 1;
    [loop] while (hi - lo > 1) { uint mid = (lo + hi) >> 1; if (Fetch(Rows, (start + mid) * 4).w <= arc) lo = mid; else hi = mid; }
    float a0 = Fetch(Rows, (start + lo) * 4).w, a1 = Fetch(Rows, (start + hi) * 4).w;
    return (float)lo + saturate((arc - a0) / max(a1 - a0, 1e-4));
}

// ---- slime film: thickness in px from the coat chart, thickest where the simulation put the most liquid ----

float FilmCell(uint row, uint k) { return Fetch(Film, row * 3 + (k >> 2))[k & 3u]; }  // k: 0..11

float FilmBody(uint start, uint count, float f, float phi)  // thickness at fractional row f and body angle phi
{
    uint r0 = min((uint)floor(f), count - 2), r1 = r0 + 1; float tr = f - (float)r0;
    float q = frac(phi / TAU) * 12.0; uint k0 = min((uint)q, 11u), k1 = k0 == 11u ? 0u : k0 + 1u; float tq = q - (float)k0;
    float a = lerp(FilmCell(start + r0, k0), FilmCell(start + r0, k1), tq), b = lerp(FilmCell(start + r1, k0), FilmCell(start + r1, k1), tq);
    return lerp(a, b, tr);
}

float FilmOffset(float th, float hold, float maxDraw)  // StrokeRope.FilmOffset: the film bulges the silhouette, then saturates
{
    float knee = min(1.5 * hold, 0.8 * maxDraw);
    if (th <= knee) return th;
    float room = maxDraw - knee;
    return knee + room * (1.0 - exp(-(th - knee) / room));
}

float4 ToClip(float3 p)  // pixels -> clip; nearer is smaller depth
{
    return float4(p.x * Screen.z * 2.0 - 1.0, 1.0 - p.y * Screen.w * 2.0, saturate(0.5 - p.z / (2.0 * Env.y)), 1.0);
}

float4 Cull() { return float4(2, 2, 2, 1); }

uint2 Corner(uint lv, uint i, uint j)  // two triangles per grid cell
{
    uint di = (lv == 1 || lv == 4 || lv == 5) ? 1u : 0u, dj = (lv == 2 || lv == 3 || lv == 5) ? 1u : 0u;
    return uint2(i + di, j + dj);
}

static const float HalfTurn = PI * 0.5 + 0.12;  // the visible half of a tube, with a little margin

V2P VSTube(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    float4 h0 = Fetch(Tubes, inst * 8), h1 = Fetch(Tubes, inst * 8 + 1), h2 = Fetch(Tubes, inst * 8 + 2), h3 = Fetch(Tubes, inst * 8 + 3), h6 = Fetch(Tubes, inst * 8 + 6);
    uint start = (uint)h0.x, count = (uint)h0.y, lenSegs = (uint)h1.x, aroundSegs = (uint)h1.y;
    uint cell = vid / 6u;
    if (cell >= lenSegs * aroundSegs) return o;
    uint2 g = Corner(vid % 6u, cell / aroundSegs, cell % aroundSegs);

    float f = (float)g.x / (float)lenSegs * (float)(count - 1);
    RowS r = SampleRows(start, count, f);
    float theta = lerp(-HalfTurn, HalfTurn, (float)g.y / (float)aroundSegs);
    float st = sin(theta), ct = cos(theta);
    float2 T = r.T, perp = float2(-T.y, T.x);
    float sa = r.SinA, ca = sqrt(max(0.0, 1.0 - sa * sa));
    float phi = theta + r.Psi, cosPhi = cos(phi), sinPhi = sin(phi);

    float4 h7 = Fetch(Tubes, inst * 8 + 7);
    bool rope = h7.x > 0.5 && h7.x < 1.5, horn = h7.x > 1.5 && h7.x < 2.5, paint = h7.x > 2.5;
    // rows of a rope: Psi is minus the lay phase, Tone / Lump / WX the three strands' tones; of a horn: Psi the ridge phase, Wet its emergence, Tone its ridge depth, WX its length fraction;
    // of paint: Psi the lean of its surface, Tone how thick it lies, Lump the inner glow
    if (horn && Shadow.w > 0.5) return o;  // a horn throws no shadow
    float th = h6.x > 0.0 ? FilmBody(start, count, f, phi) : 0.0;
    float hgt = r.Bump > 0.0 && Shadow.w < 0.5 ? PapillaHeight(r.WX, r.WRing, h2.x, cosPhi, sinPhi) : 0.0;
    float body = rope ? r.R * (1.0 + (Shadow.w < 0.5 ? h7.y * (RopeHeight(3.0 * phi / TAU) - 0.5) : 0.0)) : r.R + 0.6 * r.Bump * hgt * (1.0 - 0.4 * Smooth(th / max(1.5 * h6.x, 1e-3)));
    float rad = body + (h6.x > 0.0 ? 0.9 * FilmOffset(th, h6.x, h6.y) : 0.0);
    if (Shadow.w > 0.5) rad *= 1.30;
    float3 p = float3(r.P + (perp * st - T * sa * ct) * rad, h1.z + ca * ct * rad);

    float across = st * r.CapW, along = r.CapAx + ((h7.x > 0.5 ? 0.0 : r.Lump) - sa * ct) * r.CapW, nz = ca * ct * r.CapW;
    o.n  = normalize(float3(perp * across + T * along, nz) + float3(0, 0, 1e-5));
    o.ax = float3(T * ca, sa);
    o.ar = float3(perp * ct + T * sa * st, -ca * st);
    o.a = float4(rope ? 3.0 : (horn ? 4.0 : (paint ? 5.0 : 0.0)), h0.z, r.Wet, r.Tone);
    o.b = rope ? float4(r.Tone, r.Lump, r.WX, phi) : (horn ? float4(r.WX, 0, 0, r.Psi) : (paint ? float4(r.Lump, 0, 0, r.Psi) : float4(r.WX, r.WRing, r.Bump, phi)));
    o.c = float4(0, h2.w, h1.w, p.z - h1.z);
    o.d = rope ? float4(r.CapW, 0, rad, r.Arc) : float4(h2.y, h2.x, rad, r.Arc);
    o.e = float4(th, h3.w, h2.z, (float)inst);
    if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (rad + (p.z - h1.z));
    o.pos = ToClip(p);
    return o;
}

// ---- suckers: the outline of StrokeParasite's cups (the coat chart's cells sit on it), with a rounded lip and a central piston ----

static const uint  CupRings = 23, CupSegs = 32;  // GpuBatch.CupRings / CupSegs
static const float CupRho[24]  = { 1.64, 1.20, 1.12, 1.06, 1.01, 0.98, 0.96, 0.95, 0.93, 0.89, 0.84, 0.79, 0.75, 0.72, 0.68, 0.63, 0.58, 0.53, 0.47, 0.40, 0.33, 0.26, 0.14, 0.00 };
static const float CupZ[24]    = { 0.00, 0.02, 0.07, 0.16, 0.28, 0.42, 0.56, 0.68, 0.77, 0.82, 0.84, 0.83, 0.79, 0.74, 0.66, 0.55, 0.45, 0.36, 0.28, 0.21, 0.17, 0.16, 0.22, 0.28 };
static const float CupOpen[24] = { 1.00, 0.90, 0.88, 0.90, 0.95, 0.98, 1.00, 1.00, 1.02, 1.06, 1.08, 1.08, 1.05, 1.02, 0.95, 0.86, 0.78, 0.68, 0.58, 0.50, 0.46, 0.45, 0.52, 0.58 };
static const float CupRow[24]  = { 0.0, 0.0, 0.10, 0.20, 0.30, 0.45, 0.66, 0.85, 1.00, 1.20, 1.45, 1.70, 1.90, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0, 2.0 };  // chart row of each point
static const float CupFilmK[24]= { 0.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.9, 0.7, 0.5, 0.2, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };
static const float SuckerRowAngle = 0.72, SuckerLift = 1.20;

float2 CupPoint(uint r) { return float2(CupRho[r], CupZ[r]); }

float2 CupNormal(uint r)  // outward normal of the outline as (along rho, along z)
{
    float2 d = CupPoint(min(r + 1, CupRings)) - CupPoint(r > 0 ? r - 1 : 0);
    float len = length(d);
    return r == CupRings || len < 1e-6 ? float2(0, 1) : float2(d.y, -d.x) / len;
}

float CupFilm(uint inst, uint ring, float ang)  // film thickness at a point of the cup: chart rows 0..2 by ring, 6 sectors round
{
    float coord = CupRow[ring], q = frac(ang / TAU) * 6.0;
    uint r0 = min((uint)coord, 1u); float tr = coord - (float)r0;
    uint k0 = min((uint)q, 5u), k1 = k0 == 5u ? 0u : k0 + 1u; float tq = q - (float)k0;
    uint c00 = r0 * 6 + k0, c01 = r0 * 6 + k1, c10 = (r0 + 1) * 6 + k0, c11 = (r0 + 1) * 6 + k1;
    float a = lerp(Fetch(Cups, inst * 6 + 1 + (c00 >> 2))[c00 & 3u], Fetch(Cups, inst * 6 + 1 + (c01 >> 2))[c01 & 3u], tq);
    float b = lerp(Fetch(Cups, inst * 6 + 1 + (c10 >> 2))[c10 & 3u], Fetch(Cups, inst * 6 + 1 + (c11 >> 2))[c11 & 3u], tq);
    return lerp(a, b, tr) * CupFilmK[ring];
}

V2P VSCup(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    float4 cup = Fetch(Cups, inst * 6);
    uint segs = clamp((uint)(cup.z * 1.4), 16u, CupSegs), cell = vid / 6u;
    if (cell >= CupRings * segs) return o;
    uint ti = (uint)cup.w;
    float4 h0 = Fetch(Tubes, ti * 8), h1 = Fetch(Tubes, ti * 8 + 1), h2 = Fetch(Tubes, ti * 8 + 2), h3 = Fetch(Tubes, ti * 8 + 3), h6 = Fetch(Tubes, ti * 8 + 6);
    uint start = (uint)h0.x, count = (uint)h0.y;
    RowS r = SampleRows(start, count, FindRow(start, count, cup.x));

    uint2 g = Corner(vid % 6u, cell / segs, cell % segs);
    uint ring = g.x; float ang = (float)g.y / (float)segs * TAU;

    float2 T = r.T, perp = float2(-T.y, T.x);
    float sa = r.SinA, ca = sqrt(max(0.0, 1.0 - sa * sa));
    float theta = cup.y * SuckerRowAngle - r.Psi;
    theta = atan2(sin(theta), cos(theta));
    if (cos(theta) < -0.72) return o;
    float st = sin(theta), ct = cos(theta);
    float3 axis = float3(T * ca, sa);
    float3 radial = float3(perp * st - T * sa * ct, ca * ct);
    float3 around = float3(perp * ct + T * sa * st, -ca * st);

    float rc = cup.z, lift = SuckerLift * rc;
    float th = h6.x > 0.0 ? CupFilm(inst, ring, ang) : 0.0;
    float2 prof = CupPoint(ring);
    float rho = prof.x * rc, zc = max(prof.y * lift, ring < 2 ? 0.35 : 0.0) + (h6.x > 0.0 ? 0.8 * FilmOffset(th, h6.x, h6.y) : 0.0);  // the skirt stands 0.35 px off the skin so it wins the depth test
    float x = rho * cos(ang), y = rho * sin(ang);
    float d = y / max(r.R, 1.0), sd = sin(d), cd = cos(d);
    float3 cupRadial = radial * cd + around * sd, cupAround = around * cd - radial * sd;
    float3 p = float3(r.P, h1.z) + axis * x + cupRadial * (r.R + zc);

    float2 pn = CupNormal(ring);
    float3 cupTan = normalize(axis * cos(ang) + cupAround * sin(ang));
    o.n = normalize(cupTan * pn.x + cupRadial * pn.y + axis * r.Lump * saturate(1.0 - (float)ring / 7.0));
    o.ax = cupTan; o.ar = normalize(cross(o.n, cupTan));
    o.a = float4(1, h0.z, r.Wet, r.Tone);
    o.b = float4((float)ring / (float)CupRings, CupOpen[ring], theta + d + r.Psi, ang);
    o.c = float4(0, h2.w, h1.w, p.z - h1.z);
    o.d = float4(0, 0, rc, r.Arc);
    o.e = float4(th, h3.w, h2.z, (float)ti);
    if (Shadow.w > 0.5) return o;  // cups cast nothing of their own
    o.pos = ToClip(p);
    return o;
}

// ---- solids: spheres (drops, eyes, beads), tori and chain links; profile 0 sphere, 1 ring, 2 oval ring, 3 link ----

// StrokeChain's link, in link lengths: a stadium centreline (cap radius, cap centre, half axis) swept by a round bar.
static const float LinkHA = 0.40, LinkHL = 0.24, LinkCC = 0.16;
static const float LinkQ = LinkHL * 1.57079633, LinkS = 2.0 * LinkCC, LinkP = 4.0 * LinkQ + 2.0 * LinkS;

void LinkPath(float t, out float2 p, out float2 n)  // t round the loop from the +axis tip, through y > 0 first; p on the centreline, n outward
{
    float d = t * LinkP, a;
    if (d < LinkQ)                       { a = d / LinkHL;                              n = float2(cos(a), sin(a)); p = float2( LinkCC, 0) + n * LinkHL; }
    else if (d < LinkQ + LinkS)          { n = float2(0, 1);                            p = float2(LinkCC - (d - LinkQ), LinkHL); }
    else if (d < 2.0 * LinkQ + LinkS)    { a = 1.57079633 + (d - LinkQ - LinkS) / LinkHL;      n = float2(cos(a), sin(a)); p = float2(-LinkCC, 0) + n * LinkHL; }
    else if (d < 3.0 * LinkQ + LinkS)    { a = PI + (d - 2.0 * LinkQ - LinkS) / LinkHL;        n = float2(cos(a), sin(a)); p = float2(-LinkCC, 0) + n * LinkHL; }
    else if (d < 3.0 * LinkQ + 2.0 * LinkS) { n = float2(0, -1);                        p = float2(-LinkCC + (d - 3.0 * LinkQ - LinkS), -LinkHL); }
    else                                 { a = 4.71238898 + (d - 3.0 * LinkQ - 2.0 * LinkS) / LinkHL; n = float2(cos(a), sin(a)); p = float2( LinkCC, 0) + n * LinkHL; }
}

float LinkCell(uint b, uint k) { return Fetch(Film, b + (k >> 2))[k & 3u]; }

float LinkFilm(uint b, float f, float u)  // a half's film grid (6 along from the +axis tip x 5 across the view-facing half of the bar), bilinear
{
    float fy = saturate(f) * 5.0, fx = saturate(u * 0.5 + 0.5) * 4.0;
    uint y0 = min((uint)fy, 4u), x0 = min((uint)fx, 3u);
    float ty = fy - (float)y0, tx = fx - (float)x0;
    uint k = y0 * 5u + x0;
    return lerp(lerp(LinkCell(b, k), LinkCell(b, k + 1u), tx), lerp(LinkCell(b, k + 5u), LinkCell(b, k + 6u), tx), ty);
}

V2P VSSolid(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    float4 s0 = Fetch(Solids, inst * 6), s1 = Fetch(Solids, inst * 6 + 1), s2 = Fetch(Solids, inst * 6 + 2), s3 = Fetch(Solids, inst * 6 + 3), s4 = Fetch(Solids, inst * 6 + 4);
    const uint rings = 16;
    uint profile = (uint)s1.w, segs = profile == 3u ? 48u : 32u;
    uint cell = vid / 6u;
    if (cell >= rings * segs) return o;
    uint2 g = Corner(vid % 6u, cell / segs, cell % segs);
    float3 Z = normalize(s1.xyz), X = normalize(s2.xyz - Z * dot(s2.xyz, Z)), Y = cross(Z, X);

    if (profile == 3u)  // chain link: stadium centreline, round bar; the film of the half this point is on bulges the bar
    {
        float t = (float)g.y / (float)segs, b = (float)g.x / (float)rings * TAU;
        float2 cp, cn; LinkPath(t, cp, cn);
        float3 ou = X * cn.x + Y * cn.y;                 // outward, in the link's plane
        float3 n3 = ou * cos(b) + Z * sin(b);
        float bar = s3.x * s0.w, th = 0.0;
        float4 hp = 0, h2 = 0, h3 = 0;
        if (s4.x >= 0.0)
        {
            uint grp = (uint)s4.x;
            hp = Fetch(Tubes, grp * 8 + 6); h2 = Fetch(Tubes, grp * 8 + 2); h3 = Fetch(Tubes, grp * 8 + 3);
            if (s4.w >= 0.0 && hp.x > 0.0)
            {
                float oz = ou.z, mz = Z.z, r = sqrt(oz * oz + mz * mz);
                float u = r > 1e-3 ? dot(n3, (Z * oz - ou * mz) / r) : 0.0;   // across the bar, in the frame the chart's columns use
                th = t < 0.5 ? LinkFilm((uint)s4.w, 2.0 * t, u) : LinkFilm((uint)s4.w + 8u, 2.0 - 2.0 * t, u);
                bar += 0.9 * FilmOffset(th, hp.x, hp.y);
            }
        }
        float3 p = s0.xyz + (X * cp.x + Y * cp.y) * s0.w + n3 * bar;
        o.n = n3; o.ax = ou; o.ar = Z;
        o.a = float4(2, s2.w, s3.y, s3.z);
        o.b = float4(cp, (cp.y < 0.0 ? -Y.z : Y.z), 1);  // centreline point, how far this half leans toward the viewer, and the subtype (1 link)
        o.c = float4(h3.x, h2.w, s3.w, p.z - s0.z);
        o.d = float4(s4.y, s4.z, 0, 0);
        o.e = float4(th, h3.w, 0, s4.x);
        if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (s3.x * s0.w * 1.5 + (p.z - s0.z));
        o.pos = ToClip(p);
        return o;
    }

    if (profile == 5u)  // candle: a cylinder up its axis from the foot (rows 0..13), then the melt on top as a disc (row 14 the rim, 15 inside it, 16 the centre)
    {
        float cang = (float)g.y / (float)segs * TAU, v = min((float)g.x, 13.0) / 13.0, rad = g.x <= 14u ? 1.0 : (g.x == 15u ? 0.7 : 0.0);
        float3 side = X * cos(cang) + Y * sin(cang);
        float3 p = s0.xyz + Z * (s3.x * s0.w * v) + side * (s0.w * rad);
        o.n = g.x <= 13u ? side : Z; o.ax = X; o.ar = Z;
        o.a = float4(2, s2.w, s3.y, s3.z);
        o.b = float4(v, rad, g.x >= 14u ? 1.0 : 0.0, 3);
        o.c = float4(0, 0, s3.w, p.z - s0.z);
        o.d = float4(s4.y, s4.z, 0, 0);
        o.e = float4(0, 0, 0, s4.x);
        if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (s0.w + (p.z - s0.z));
        o.pos = ToClip(p);
        return o;
    }

    float ang = (float)g.y / (float)segs * TAU, u = (float)g.x / (float)rings;
    float3 lp, ln;
    if (profile == 0u || profile == 4u)  // sphere (a rope's fist is one, its coils drawn by the pixels), squashed along its axis by `stretch`
    {
        float pol = u * PI;
        ln = float3(sin(pol) * cos(ang), sin(pol) * sin(ang), cos(pol));
        lp = ln * float3(1, 1, s3.x);
        ln = normalize(ln * float3(s3.x, s3.x, 1));
    }
    else  // torus: major radius 1, minor radius `stretch`; profile 2 is an oval ring, a third longer along its tangent
    {
        float b = u * TAU, m = s3.x, ov = profile == 2u ? 1.35 : 1.0;
        ln = float3(cos(b) * cos(ang), cos(b) * sin(ang), sin(b));
        lp = float3((1 + m * cos(b)) * cos(ang) * ov, (1 + m * cos(b)) * sin(ang), m * sin(b));
        ln = normalize(ln * float3(1.0 / ov, 1, 1));
    }
    float3 p = s0.xyz + (X * lp.x + Y * lp.y + Z * lp.z) * s0.w;
    o.n = normalize(X * ln.x + Y * ln.y + Z * ln.z);
    o.a = float4(2, s2.w, s3.y, s3.z);
    o.c = float4(0, 0, s3.w, p.z - s0.z);
    o.e = float4(0, 0, 0, s4.x);
    if (profile == 4u)  // the fist wears its rope's fog and glow; its coil axes are the solid's frame, so the pixels get the object-space normal
    {
        float4 h2 = Fetch(Tubes, (uint)s4.x * 8 + 2), h3 = Fetch(Tubes, (uint)s4.x * 8 + 3);
        o.ax = ln; o.b = float4(0, 0, 0, 2); o.c.x = h3.x; o.c.y = h2.w; o.e.y = h3.w;
    }
    if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (s0.w + (p.z - s0.z));
    o.pos = ToClip(p);
    return o;
}

// ---- pixels ----

static const float3 DorsalTint = float3(0.62, 0.78, 0.58), VentralTint = float3(1.16, 1.12, 0.84);
static const float3 DepthFog = float3(0.105, 0.125, 0.165);
static const uint   WetCoat = 1, RustSlot = 9;  // material slots: the clear gloss, rust
static const float  CoatF0 = 0.26, CoatStudio = 4.0;  // how wet it reads: coat reflectance, mirrored studio brightness (higher = glossier, too high = a veil)

// Wet blood, StrokeBlood's look: soft wrapped light from deep through mid to lit, ruby where thin at the rim, a dim sheen, the surround at grazing angles, and the key's and fill's hard glints
float3 PaintShade(float3 n)
{
    float nz = n.z, diff = pow(saturate((dot(n, Key.xyz) + 0.35) / 1.35), 1.25);
    float3 deep = float3(0.060, 0.000, 0.008), mid = float3(0.43, 0.018, 0.030), lit = float3(0.80, 0.085, 0.070);
    float3 body = diff < 0.5 ? lerp(deep, mid, diff * 2.0) : lerp(mid, lit, (diff - 0.5) * 2.0);
    body += float3(0.34, 0.022, 0.026) * (pow(1.0 - nz, 2.3) * (0.35 + 0.65 * diff));
    body *= 0.78 + 0.22 * nz;
    float nhKey = max(0.0, dot(n, normalize(Key.xyz + float3(0, 0, 1)))), nhFill = max(0.0, dot(n, normalize(Fill.xyz + float3(0, 0, 1))));
    body += KeyCol.rgb * (pow(nhKey, 22.0) * 0.13);
    body += float3(0.20, 0.10, 0.09) * (0.03 + 0.97 * pow(1.0 - nz, 5.0));
    body = lerp(body, float3(1.00, 0.93, 0.84), saturate(pow(nhKey, 42.0) * 1.04));
    return lerp(body, float3(0.80, 0.88, 1.00), saturate(pow(nhFill, 42.0) * 0.30));
}

float4 PSMain(V2P i) : SV_Target
{
    float alpha = i.c.z;
    if (Shadow.w > 0.5)  // the shadow pass: a soft dark band, strongest where the surface faces the viewer
        return float4(0, 0, 0, Env.w * 0.36 * alpha * pow(Smooth(i.n.z / 1.0), 1.4));

    float2 dsp = fwidth(float2(i.d.w, i.b.w * max(i.d.z, 1.0)));  // skin footprint, taken outside the branches below (gradients need uniform flow)
    float3 n = normalize(i.n), smoothN = n;
    float kind = i.a.x, wet = i.a.z, tone = i.a.w;
    uint ti = (uint)i.e.w;
    Surf s = LoadSurf((uint)i.a.y);
    float ao = 1.0, spread = 0.0, keyVis = 1.0, thin = 0.0, studio = 0.0;
    float3 pattern = float3(1, 1, 1);
    float3 hornAdd = 0.0, paintCol = 0.0, candleUnder = 0.0, candleAdd = 0.0;
    float3 candleK = float3(1, 1, 0);                      // a candle's body: shade, streaking, melt
    bool candle = false;
    bool paint = false;                                   // a horn's fire-lit underside and rim, added after its keratin is darkened
    bool horn = false;
    float rustMask = 0.0, shadeMul = 1.0, shadeAgit = 0.0;  // chain links, rope, fist: rust patches, a brightness factor, the swing's glow
    bool grouped = kind < 1.5 || i.e.w >= 0.0;           // carries a recolour and may carry a film

    if (kind < 0.5)  // ---- skin ----
    {
        float amp = i.b.z, phi = i.b.w, rad = max(i.d.z, 1.0), D = max(i.e.z, 8.0), seed = i.e.y;
        float cphi = cos(phi), sphi = sin(phi);
        float dorsal = Smooth((VentralSmoothCos - cphi) / VentralFadeCos), belly = Smooth(cphi + 0.2);
        float2 sp = float2(i.d.w + seed * 91.7, phi * rad + seed * 37.3);          // px along the skin, px round it
        float foot = max(max(dsp.x, dsp.y), 0.35);                                 // how much skin one pixel covers: detail finer than this fades out
        float tiltS = 0.0, tiltT = 0.0;
        studio = 0.30; s.env *= 0.55;

        if (amp > 0.0)  // the ribs: slopes of the papilla field, and the shade they throw toward the key light
        {
            float oy = i.d.y, wave = i.d.x, wx = i.b.x, wring = i.b.y;
            const float dphi = 0.02;
            float h0 = PapillaHeight(wx, wring, oy, cphi, sphi);
            float hs = PapillaHeight(wx + 0.05, wring, oy, cphi, sphi);
            float hp = PapillaHeight(wx, wring, oy, cos(phi + dphi), sin(phi + dphi));
            tiltS = clamp(0.40 * amp * (hs - h0) / (0.05 * wave), -0.8, 0.8);
            tiltT = clamp(0.40 * amp * (hp - h0) / (dphi * rad), -0.8, 0.8);
            float3 L = normalize(Key.xyz); float ls = dot(L, i.ax), lt = dot(L, i.ar), reach = 0.7 * wave;
            float hL = PapillaHeight(wx + ls * reach / wave, wring, oy, cos(phi + lt * reach / rad), sin(phi + lt * reach / rad));
            float horiz = reach * length(float2(ls, lt)) + 1e-3;
            keyVis = 1.0 - 0.85 * Smooth(((hL - h0) * amp - 0.35 * horiz) / (0.5 * amp + 0.5));
            ao = lerp(0.74, 1.0, Smooth(h0 / 0.8));
            pattern *= lerp(0.88, 1.10, Smooth(h0 / 0.6));                         // crests lighter where the skin is stretched, valleys deeper
        }

        // wrinkle network (the belly's texture, only a trace on the back), warped so it is not a lattice, and pores
        float wl = clamp(0.15 * D, 8.0, 30.0), wLod = saturate((wl / foot - 2.0) / 3.0);
        if (wLod > 0.0)
        {
            float2 warp = (float2(VNoise(sp / (1.7 * wl)), VNoise(sp / (1.7 * wl) + 9.1)) - 0.5) * 1.3;
            Cells wc = Worley(sp / wl + warp);
            float e = wc.f2 - wc.f1, ridge = Smooth(e / 0.50), cellH = 0.55 + 0.9 * wc.id;
            float2 grad = (wc.d1 / max(wc.f1, 1e-3) - wc.d2 / max(wc.f2, 1e-3)) * (ridge > 0.0 && ridge < 1.0 ? 6.0 * ridge * (1.0 - ridge) / 0.50 : 0.0) * cellH;
            float k = wLod * lerp(0.16, 0.035, dorsal);
            tiltS += k * grad.x; tiltT += k * grad.y;
            float vein = 1.0 - Smooth(e / 0.14);
            pattern *= lerp(float3(1, 1, 1), float3(0.88, 0.78, 0.64), vein * 0.28 * (1.0 - 0.8 * dorsal) * wLod);  // veins show faintly through the thin belly skin
        }
        float pl = max(2.6, 0.035 * D), pLod = saturate((pl / foot - 1.6) / 2.4);
        if (pLod > 0.0) { float2 mu = Micro(sp / pl) * 0.05 * pLod; tiltS += mu.x; tiltT += mu.y; }

        // colour: blotches, chromatophore spots, a paler belly
        float blotch = VNoise(sp / (0.60 * D)) * 0.65 + VNoise(sp / (0.20 * D) + 3.1) * 0.35;
        pattern *= lerp(float3(0.74, 0.80, 0.70), float3(1.20, 1.18, 1.06), blotch);
        float spotSize = clamp(0.045 * D, 3.0, 12.0), sLod = saturate((spotSize / foot - 1.5) / 2.0);
        if (sLod > 0.0)
        {
            Cells sc = Worley(sp / spotSize + 7.3);
            float r0 = lerp(0.12, 0.30, sc.id), spot = (1.0 - Smooth((sc.f1 - 0.55 * r0) / (0.45 * r0))) * step(0.30, sc.id) * lerp(0.35, 1.0, dorsal) * sLod;
            pattern *= lerp(float3(1, 1, 1), float3(0.42, 0.52, 0.34), spot * 0.85);
        }
        s.albedo *= lerp(DorsalTint, VentralTint, belly) * tone * pattern;

        float wetBreak = lerp(0.72, 1.0, VNoise(sp / (0.24 * D) + 5.0));          // the coat is patchy: gloss where it pooled, satin where it thinned
        wet *= wetBreak;
        thin = Smooth((0.55 - rad / (0.5 * D)) / 0.45);                             // tapering flesh lets light through
        n = normalize(n - tiltS * i.ax - tiltT * i.ar);
        spread = (abs(tiltS) + abs(tiltT)) * 0.05;
    }
    else if (kind < 1.5)  // ---- cup ----
    {
        float fr = i.b.x * (float)CupRings, ang = i.b.w, phi = i.b.z, rc = max(i.d.z, 1.0), seed = i.e.y;
        float wall = Smooth((fr - 1.0) / 6.0), lip = Smooth((fr - 7.5) / 1.5) * (1.0 - Smooth((fr - 13.0) / 2.0)), inner = Smooth((fr - 13.5) / 3.0), floorW = Smooth((fr - 18.0) / 3.0);
        float3 skin = lerp(DorsalTint, VentralTint, Smooth(cos(phi) + 0.2));
        float3 tint = lerp(skin, VentralTint * 1.04, wall);
        tint *= lerp(float3(1, 1, 1), float3(1.16, 1.14, 0.94), lip);                         // a pale, fleshy lip
        tint *= lerp(float3(1, 1, 1), float3(0.80, 0.80, 0.52), inner);                       // an olive hollow
        float lod = saturate((rc * 0.35) / 2.0 - 0.3);
        float ridges = inner * (1.0 - floorW) * lod;                                          // muscle ridges radiating down the funnel
        float tiltT = 0.34 * ridges * cos(ang * 22.0 + seed) * (1.0 + 0.3 * sin(ang * 5.0)), tiltS = 0.0;
        pattern *= 1.0 - 0.20 * ridges * (0.5 + 0.5 * sin(ang * 22.0 + seed));
        float2 mu = Micro(float2(ang * 6.0, fr * 1.7) + seed) * 0.07 * lod; tiltT += mu.x; tiltS += mu.y;
        ao = i.b.y * (1.0 - 0.70 * Smooth(1.0 - abs(fr - 1.5) / 2.2) * Smooth(n.z / 0.45));  // contact shadow: none at the skirt's edge, darkest at the lip's foot
        s.albedo *= tint * tone * pattern;
        thin = lip * 0.8;
        studio = 1.0;
        n = normalize(n - tiltS * i.ax - tiltT * i.ar);
        wet = max(wet, 0.55 + 0.25 * lip);
        spread = (abs(tiltS) + abs(tiltT)) * 0.02;
    }

    else if (kind < 2.5 && i.b.w > 0.5 && i.b.w < 1.5)  // ---- chain link: the bar's rust, the dark where the next link bears, the bright where it is rubbed ----
    {
        float3 ou = normalize(i.ax), pn = normalize(i.ar);
        float cap = Smooth((abs(i.b.x) / LinkHA - 0.55) / 0.45), outer = dot(n, ou), rust = i.d.x;
        if (rust > 0.10)
        {
            float oz = ou.z, mz = pn.z, r = sqrt(oz * oz + mz * mz);
            float u = r > 1e-3 ? dot(n, (pn * oz - ou * mz) / r) : 0.0;
            float nx = i.d.y * 1.713 + i.b.x * 3.4, ny = (i.b.y < 0.0 ? -4.1 : 4.1) + i.b.y * 3.4 + i.e.y * 0.0007;
            float rm = lerp(VNoise(float2(nx - 0.9, ny)), VNoise(float2(nx + 0.9, ny)), u * 0.5 + 0.5) + (rust - 0.5) * 0.95;
            rustMask = Smooth((rm - 0.56) / 0.24) * (1.0 - 0.85 * cap) * 0.85;
        }
        float far = saturate(-i.b.z * 1.6);
        shadeMul = tone * (1.0 - 0.50 * cap * max(0.0, -outer)) * (1.0 - 0.20 * far) * (1.0 + 0.10 * cap * max(0.0, outer) * (1.0 - rustMask));
        shadeAgit = 0.55 * i.c.x; studio = 0.35;
    }
    else if (kind < 2.5 && i.b.w > 2.5)  // ---- candle: wax lit by the key, the fire's glow below and its own flame; the top a pool of melt ----
    {
        float v = i.b.x, glow = wet, hr = i.d.x;
        wet = 0.0;
        if (i.b.z < 0.5)
        {
            float uc = clamp(dot(n, normalize(i.ax)), -1.0, 1.0), ny = -0.10 - 0.05 * (1.0 - v), ux = uc * 0.96;
            n = float3(ux, ny, sqrt(max(0.0, 1.0 - ux * ux - ny * ny)));   // a cylinder facing the viewer, seen from a little above
            float streak = VNoise(float2(uc * 3.1 + i.d.y * 0.37, v * 1.7 + 2.3));   // wax set in runs and thin places
            float flame = glow * exp(-(1.0 - v) * hr / 5.5);               // the flame lights the top of its own candle most
            candleK = float3(0.55 + 0.45 * pow(v, 0.7), 0.94 + 0.10 * streak, glow * Smooth((v - 0.70) / 0.30));
            candleUnder = float3(1.00, 0.30, 0.05) * (0.26 * pow(1.0 - v, 1.6));
            candleAdd = float3(1.00, 0.50, 0.15) * (flame * 0.50 * (0.55 + 0.45 * sqrt(max(0.0, 1.0 - uc * uc))));
            candle = true;
        }
        else
        {
            float3 pool = lerp(float3(0.86, 0.78, 0.60), float3(1.00, 0.72, 0.34), glow * 0.9), rim = Shade(normalize(float3(0, -0.35, 0.937)), s, 1.0, 0.0, 1.0, 0.0, 0.0) * 1.05;
            float r = i.b.y;
            paintCol = r < 0.70 ? lerp(pool * (1.0 + 0.25 * glow), pool, r / 0.70) : lerp(pool, rim, (r - 0.70) / 0.32);
            paint = true;
        }
    }
    else if (kind < 2.5 && i.b.w > 1.5)  // ---- a rope's fist: three coils, the higher one on top where they cross ----
    {
        float3 ln = normalize(i.ax);
        float3 lat = asin(clamp(ln, -1.0, 1.0));
        float3 coil = 0.5 + 0.5 * cos(4.0 * lat);
        float h = max(coil.x, max(coil.y, coil.z));
        shadeMul = tone * (0.42 + 0.72 * h * h); shadeAgit = 0.50 * i.c.x;
    }
    else if (kind > 2.5 && kind < 3.5)  // ---- rope: three strands laid round a core; ridges tilt the normal, valleys are shaded by the strands either side ----
    {
        float4 rp = Fetch(Tubes, ti * 8 + 7);  // (kind, shape, tilt, groove)
        float x = 3.0 * i.b.w / TAU, g = RopeHeight(x), gd = RopeSlope(x);
        float tAround = -rp.z * gd, tAlong = rp.z * (PI / 3.6) * gd;  // 3.6: the lay's length in diameters (StrokeRope.LayLength)
        n = normalize(n + i.d.x * tAround * i.ar + tAlong * i.ax);
        int strand = ((int)floor(x) % 3 + 3) % 3;
        float vg = 1.0 - g;
        shadeMul = (1.0 - rp.w * vg * vg) * (strand == 0 ? i.b.x : (strand == 1 ? i.b.y : i.b.z));
        shadeAgit = 0.50 * Fetch(Tubes, ti * 8 + 3).x;
    }
    else if (kind > 3.5 && kind < 4.5)  // ---- horn: near-black keratin, growth ridges crowding toward the tip, lit from the fire beneath ----
    {
        float f = i.b.x, ridge = 0.5 + 0.5 * sin(i.b.w), fire = 0.55 + 0.45 * Fetch(Tubes, ti * 8 + 3).x;
        float2 t2 = normalize(i.ax.xy), p2 = float2(-t2.y, t2.x);
        float w = -0.95 * i.ar.z, nz = sqrt(max(0.0, 1.0 - w * w));
        n = normalize(float3(p2 * w + t2 * (cos(i.b.w) * 0.46 * tone * nz), nz));  // across the horn, tilted along it by the ridge
        float below = max(0.0, n.y), rim = pow(1.0 - nz, 3.0);
        hornAdd = float3(1.00, 0.30, 0.05) * (pow(below, 1.4) * 0.75 * fire + 0.20 * fire * exp(-f * 3.2))
                + float3(1.00, 0.22, 0.04) * (rim * (0.42 + 0.70 * fire) * (0.50 + 0.50 * (1.0 - f)));
        shadeMul = 0.55 + 0.65 * ridge;
        alpha *= wet; wet = 0.0;  // the row's wet slot is how far the horn has risen out of the dark
        horn = true;
    }
    else if (kind > 4.5)  // ---- paint: wet blood, a flattened tube leaning with the paint's unevenness, lit by the key and by the fire below ----
    {
        float uc = -i.ar.z, agit = Fetch(Tubes, ti * 8 + 3).x;  // across the ribbon, -1..1
        float2 t2 = normalize(i.ax.xy), p2 = float2(-t2.y, t2.x);
        float w = clamp(uc * 0.93 + i.b.w, -0.985, 0.985), nz = sqrt(1.0 - w * w);
        n = float3(p2 * w, nz);
        float3 col = PaintShade(n);
        col *= 1.10 - 0.30 * tone;                                   // thin patches read brighter red, pooled ones nearly black
        col *= 1.0 - 0.22 * Smooth((abs(uc) - 0.80) / 0.20);          // the edge is a darker bead
        float below = max(0.0, n.y);
        col += float3(1.00, 0.30, 0.05) * (below * below * 0.34 * (0.55 + 0.45 * agit));
        col += float3(1.00, 0.16, 0.03) * (i.b.x * (0.55 + 0.45 * (1.0 - tone)) * (0.45 + 0.55 * (1.0 - nz)));
        paintCol = col; paint = true; wet = 0.0;
    }

    // the slime film the coat simulation laid down: where it is, how thick, what colour
    float cover = 0.0, soft = Smooth(i.n.z / 0.6), thick01 = 0.0, opacity = 0.0;
    float3 liquid = 0, nf = n;
    float4 ov = 0;
    if (grouped)
    {
        ov = Fetch(Tubes, ti * 8 + 4);
        float4 hp = Fetch(Tubes, ti * 8 + 6);
        float th = i.e.x;
        if (hp.x > 0.0 && th > 0.0)
        {
            uint slot = (uint)Fetch(Tubes, ti * 8).w;
            float4 L0 = Liq[slot * 3], L1 = Liq[slot * 3 + 1], L2 = Liq[slot * 3 + 2];
            float hold = hp.x, dry = hp.z, px = max(hp.w, 1e-3);
            cover = Smooth((th - dry) / (0.35 * hold));
            thick01 = Smooth(th / (1.6 * hold));
            opacity = lerp(L1.w, L0.w, thick01);
            liquid = Recolour(lerp(L0.rgb, L1.rgb, Smooth(th / (1.8 * hold))), Fetch(Tubes, ti * 8 + 5), false) * (0.5 + 0.5 * exp(-L2.w * th / px));
            nf = normalize(lerp(n, smoothN, 0.45 * cover));
            wet = lerp(wet, 1.0, 0.7 * cover);
        }
    }

    float3 base = paint ? paintCol : Shade(n, s, ao, spread, keyVis, thin, studio);
    if (rustMask > 0.01) base = lerp(base, Shade(n, LoadSurf(RustSlot), ao, spread, keyVis, thin, studio), rustMask);
    if (candle) { base = base * base * 1.05 * float3(1.00, 0.86, 0.70); base = (base * candleK.x + candleUnder) * candleK.y + candleAdd; base = lerp(base, float3(1.00, 0.70, 0.32), candleK.z * 0.55); }
    if (horn) base = base * base * 1.35;  // the bake is display-space and lifted; a horn is nearly black
    if (shadeMul != 1.0) { base *= shadeMul; base += base * (base * shadeAgit); }
    base += hornAdd;
    float3 col = Recolour(base, ov, true);
    if (cover > 0.0)  // thin slime glazes the skin (it shows through, tinted); thick slime stands on it, nearly opaque
    {
        Surf sd = s; sd.albedo = liquid; sd.env = 0.0; sd.f0 = 0.0;
        float3 bead = Shade(nf, sd, ao, 0.0, keyVis, 0.0, 0.0);
        float3 glaze = col * lerp(float3(1, 1, 1), liquid * 1.8 + 0.25, 0.55);
        col = lerp(col, lerp(glaze, bead, thick01 * thick01), cover * soft * lerp(0.55, opacity, thick01));
    }
    if (kind < 2.5 && wet > 0.001)  // the wet coat: a clear reflective layer added in linear light, brightening highlights and leaving shadows alone
    {
        Surf coat = LoadSurf(WetCoat); coat.albedo = 0; coat.scatter = 0; coat.amb = 0; coat.wrap = 0; coat.f0 = CoatF0;
        float3 gloss = ShadeLin(normalize(lerp(n, smoothN, 0.40 + 0.2 * cover)), coat, 1.0, 0.0, 1.0, 0.0, CoatStudio);
        float w = wet * (0.80 + 0.20 * n.y);
        col = ToDisplay(ToLinear(col) + gloss * w);
    }
    col = lerp(col, DepthFog, i.c.y);
    return float4(col * alpha, alpha);  // premultiplied; the resolve turns it into straight alpha for ImGui
}

// ---- resolve: average the premultiplied samples, hand ImGui straight alpha ----

Texture2DMS<float4, 4> Scene : register(t5);

float4 VSFull(uint vid : SV_VertexID) : SV_Position
{
    return float4((vid << 1) & 2, vid & 2, 0, 0) * float4(2, -2, 0, 0) + float4(-1, 1, 0, 1);
}

float4 PSResolve(float4 p : SV_Position) : SV_Target
{
    float4 sum = 0;
    [unroll] for (int s = 0; s < 4; s++) sum += Scene.Load(int2(p.xy), s);
    sum *= 0.25;
    return sum.a > 1e-4 ? float4(sum.rgb / sum.a, sum.a) : 0;
}
