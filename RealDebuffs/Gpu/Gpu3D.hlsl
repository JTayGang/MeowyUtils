// The one GPU pass: swept tubes, tube-attached cups, solids (drops, chain links), one surface model. Batch layout: GpuBatch.cs. Entry points: VSTube VSCup VSSolid PSMain VSFull PSResolve;
// and the liquid layer (strips, at the end): VSRibbon VSQuad VSStrip PSLiquid.
// The isolated non-MSAA fog-tile pass: VSFog PSFog.
// Space: pixels, x right, y down, z toward the viewer, orthographic.

#define PI  3.14159265
#define TAU 6.28318531

cbuffer Frame : register(b0)
{
    float4 Screen;                    // W, H, 1/W, 1/H
    float4 Env;                       // time, depth range (px), liquid layer (0 under the streams, 1 over them), shadow strength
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
Texture2D<float4> Strips : register(t6);  // the liquid layer: pool tables, quads, ribbons (GpuBatch strips)
Texture2D<float4> FogData : register(t7);  // per-billow fog metadata and palette stops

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

float PapillaCell(float x, float y, int cellX, int iy, float rowShift)
{
    const float pitchAlong = 1.48, pitchAround = 0.62;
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
    if (d2 >= radius2) return 0.0;
    float t2 = d2 / radius2, dome = (1.0 - t2) * (1.0 - t2);
    return dome * (0.70 + 0.30 * Hash01(h + 53u));
}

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
        best = max(best, PapillaCell(x, y, ix + k, iy, rowShift));
    return best * dorsal;
}

// Evaluates PapillaHeight at wx and wx + 0.05 in one loop, sharing row shift and capsule setup.
void PapillaPair(float wx, float wring, float oy, float cosPhi, float sinPhi, float dorsal, out float h0, out float hs)
{
    float x0 = wx + cosPhi * wring, x1 = x0 + 0.05;
    float y = oy + sinPhi * wring;
    const float pitchAlong = 1.48, pitchAround = 0.62;
    int iy = (int)floor(y / pitchAround);
    float rowShift = (Hash01((uint)iy * 83492791u ^ 0x2C1B3C6Du) - 0.5) * pitchAlong;
    int ix0 = (int)floor((x0 - rowShift) / pitchAlong);
    int ix1 = (int)floor((x1 - rowShift) / pitchAlong);
    float b0 = 0.0, b1 = 0.0;
    [unroll] for (int k = -1; k <= 1; k++)
    {
        int cellX = ix0 + k;
        uint h = (uint)cellX * 73856093u ^ (uint)iy * 19349663u ^ 0x45D9F3Bu;
        float cx = (cellX + 0.5) * pitchAlong + rowShift + (Hash01(h + 11u) - 0.5) * (pitchAlong * 0.32);
        float cy = (iy + 0.5) * pitchAround + (Hash01(h + 17u) - 0.5) * (pitchAround * 0.30);
        float shear = (Hash01(h + 29u) - 0.5) * 0.45;
        float halfLength = (0.58 + 0.04 * Hash01(h + 37u)) * 0.80;
        float halfWidth = 0.19 + 0.025 * Hash01(h + 41u);
        float halfSegment = max(0.0, halfLength - halfWidth);
        float radius2 = halfWidth * halfWidth;
        float dy = y - cy, ampC = -1.0;
        float dx0 = x0 - cx, al0 = dx0 + shear * dy, ar0 = dy - shear * dx0;
        float wt0 = 1.0 - 0.08 * clamp(al0 / halfLength, -1.0, 1.0);
        float ed0 = al0 - clamp(al0, -halfSegment, halfSegment);
        float d20 = ed0 * ed0 + ar0 * ar0 / (wt0 * wt0);
        if (d20 < radius2)
        {
            ampC = 0.70 + 0.30 * Hash01(h + 53u);
            float t2 = d20 / radius2, dome = (1.0 - t2) * (1.0 - t2);
            b0 = max(b0, dome * ampC);
        }
        if (k != -1 || ix1 == ix0)
        {
            float dx1 = x1 - cx, al1 = dx1 + shear * dy, ar1 = dy - shear * dx1;
            float wt1 = 1.0 - 0.08 * clamp(al1 / halfLength, -1.0, 1.0);
            float ed1 = al1 - clamp(al1, -halfSegment, halfSegment);
            float d21 = ed1 * ed1 + ar1 * ar1 / (wt1 * wt1);
            if (d21 < radius2)
            {
                if (ampC < 0.0) ampC = 0.70 + 0.30 * Hash01(h + 53u);
                float t2 = d21 / radius2, dome = (1.0 - t2) * (1.0 - t2);
                b1 = max(b1, dome * ampC);
            }
        }
    }
    if (ix1 > ix0) b1 = max(b1, PapillaCell(x1, y, ix0 + 2, iy, rowShift));
    h0 = b0 * dorsal;
    hs = b1 * dorsal;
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
    if (boost && ov.y >= 0.05)  // pull a chromatic override's saturation into the base colour, softly (DrawHelpers.BoostSaturation / SoftDye)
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

// ---- horn growth rings: the surface climbs slowly toward the tip and steps down (u = frac of the ring phase); the slope is per unit u ----

float RingProfile(float u) { return u < 0.74 ? Smooth(u / 0.74) : 1.0 - Smooth((u - 0.74) / 0.26); }

float RingPhase(float psi) { return psi + 1.9 * sin(psi * 0.37) + 1.0 * sin(psi * 0.13 + 1.7); }            // years of uneven growth: rings crowd and spread
float RingRate(float psi) { return 1.0 + 0.703 * cos(psi * 0.37) + 0.13 * cos(psi * 0.13 + 1.7); }

float RingSlope(float u)
{
    float x = saturate(u / 0.74), y = saturate((u - 0.74) / 0.26);
    return u < 0.74 ? 6.0 * x * (1.0 - x) / 0.74 : -6.0 * y * (1.0 - y) / 0.26;
}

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
    float body = rope ? r.R * (1.0 + (Shadow.w < 0.5 ? h7.y * (RopeHeight(3.0 * phi / TAU) - 0.5) : 0.0))
               : horn ? r.R * (1.0 + 0.065 * r.Tone * (RingProfile(frac(RingPhase(r.Psi) / TAU)) - 0.45))   // growth rings stand out of the silhouette
               : r.R + 0.6 * r.Bump * hgt * (1.0 - 0.4 * Smooth(th / max(1.5 * h6.x, 1e-3)));
    float rad = body + (h6.x > 0.0 ? 0.9 * FilmOffset(th, h6.x, h6.y) : 0.0);
    if (Shadow.w > 0.5) rad *= 1.30;
    float3 p = float3(r.P + (perp * st - T * sa * ct) * rad, h1.z + ca * ct * rad);

    float across = st * r.CapW, along = r.CapAx + ((h7.x > 0.5 ? 0.0 : r.Lump) - sa * ct) * r.CapW, nz = ca * ct * r.CapW;
    o.n  = normalize(float3(perp * across + T * along, nz) + float3(0, 0, 1e-5));
    o.ax = float3(T * ca, sa);
    o.ar = float3(perp * ct + T * sa * st, -ca * st);
    o.a = float4(rope ? 3.0 : (horn ? 4.0 : (paint ? 5.0 : 0.0)), h0.z, r.Wet, r.Tone);
    o.b = rope ? float4(r.Tone, r.Lump, r.WX, phi) : (horn ? float4(r.WX, theta, r.Arc, r.Psi) : (paint ? float4(r.Lump, 0, 0, r.Psi) : float4(r.WX, r.WRing, r.Bump, phi)));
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
    float4 s0 = Fetch(Solids, inst * 8), s1 = Fetch(Solids, inst * 8 + 1), s2 = Fetch(Solids, inst * 8 + 2), s3 = Fetch(Solids, inst * 8 + 3), s4 = Fetch(Solids, inst * 8 + 4);
    const uint rings = 16;
    uint profile = (uint)s1.w, segs = profile == 3u ? 48u : 32u;
    uint cell = vid / 6u;
    if (cell >= rings * segs) return o;
    uint2 g = Corner(vid % 6u, cell / segs, cell % segs);
    float3 Z = normalize(s1.xyz), X = normalize(s2.xyz - Z * dot(s2.xyz, Z)), Y = cross(Z, X);

    if (profile == 6u)  // an eye: one quad, ray-cast by the pixels (EyePixel); no shadow of its own, the pool of dark it sits in is part of it
    {
        if (Shadow.w > 0.5 || vid >= 6u) return o;
        uint style = (uint)(s3.x + 0.5);
        float2 tw = Fetch(Solids, inst * 8 + 7).zw, down = float2(s2.y, s2.x);   // the nerve's direction, and screen-down, in the eye's frame
        float2 mid = style == 10u ? normalize(tw + 1e-5) * 2.2 : style == 8u ? down : float2(0, 0);
        float reach = style == 10u ? 4.5 : style == 8u ? 3.1 : 2.7;
        uint lv = vid % 6u;
        float2 q = float2((lv == 1u || lv == 4u || lv == 5u) ? 1.0 : -1.0, (lv == 2u || lv == 3u || lv == 5u) ? 1.0 : -1.0), lp = mid + q * reach;
        o.pos = ToClip(s0.xyz + (float3(s2.x, s2.y, 0.0) * lp.x + float3(-s2.y, s2.x, 0.0) * lp.y) * s0.w);
        o.n = float3(0, 0, 1);
        o.a = float4(6, s2.w, 0, 0);
        o.b = float4(inst, 0, 0, 0);
        o.d = float4(lp, 0, 0);
        return o;
    }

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

// ---- eyes (Hysteria): one quad per eye whose pixels ray-cast it. Frame: x along the opening, y down, z at the viewer; every length is in w, half the opening's width. ----
// The look of each style mirrors the table that used to live in ParticleEye.LookOf; the palette is HauntColor.Glow's five stops (GpuMaterials.HauntRamp).

static const float3 EyeInk = float3(0.008, 0.010, 0.014), EyeFlesh = float3(0.60, 0.27, 0.27), EyeVein = float3(0.52, 0.16, 0.19),
                    EyeSkinLit = float3(0.55, 0.45, 0.45), EyeSkinShade = float3(0.10, 0.085, 0.10), EyeLidFlesh = float3(0.36, 0.25, 0.26),
                    EyeCaruncle = float3(0.74, 0.40, 0.40), EyeHaze = float3(0.40, 0.52, 0.54);

float3 Ramp(float t)
{
    t = saturate(t);
    float3 c0 = Mat[44].rgb, c1 = Mat[45].rgb, c2 = Mat[46].rgb, c3 = Mat[47].rgb, c4 = Mat[48].rgb;
    if (t < 0.30) return lerp(c0, c1, t / 0.30);
    if (t < 0.55) return lerp(c1, c2, (t - 0.30) / 0.25);
    if (t < 0.78) return lerp(c2, c3, (t - 0.55) / 0.23);
    return lerp(c3, c4, (t - 0.78) / 0.22);
}

void Over(inout float4 acc, float3 c, float a)  // acc is premultiplied
{
    a = saturate(a);
    acc = float4(c * a + acc.rgb * (1.0 - a), a + acc.a * (1.0 - a));
}

struct EyeLook { float sclTone, sclScale, flesh, corner, vein, veins, irisR, pupilR, glow; uint pupil; float3 ring, coll, mid, limb; };

EyeLook LookOf(uint style)
{
    EyeLook L;
    L.sclTone = 0.0; L.sclScale = 1.0; L.flesh = 0.0; L.corner = 0.55; L.vein = 0.28; L.veins = 3.0; L.irisR = 0.33; L.pupilR = 0.36; L.glow = 0.17; L.pupil = 0u;
    L.coll = Ramp(0.60); L.mid = Ramp(0.38); L.limb = Ramp(0.06); L.ring = 0.0;
    if (style == 1u)      { L.sclScale = 0.22; L.corner = 0.18; L.vein = 0.0; L.irisR = 0.42; L.glow = 0.34; L.pupil = 1u; L.coll = Ramp(0.98); L.mid = Ramp(0.80); L.limb = Ramp(0.30); L.ring = L.coll; }
    else if (style == 2u) { L.sclTone = 0.12; L.vein = 0.42; L.irisR = 0.27; L.pupilR = 0.14; L.coll = Ramp(0.52); L.mid = Ramp(0.40); L.limb = Ramp(0.22); L.ring = L.coll; }
    else if (style == 3u) { L.sclTone = -0.04; L.flesh = 0.42; L.vein = 0.58; L.veins = 6.0; L.irisR = 0.30; L.pupilR = 0.46; L.coll = float3(0.86, 0.54, 0.16); L.mid = float3(0.56, 0.24, 0.09); L.limb = float3(0.14, 0.03, 0.02); L.ring = float3(0.92, 0.70, 0.30); }
    else if (style == 4u) { L.sclScale = 0.10; L.corner = 0.0; L.vein = 0.0; L.irisR = 0.30; L.pupilR = 0.64; L.glow = 0.30; L.coll = Ramp(0.95); L.mid = Ramp(0.75); L.limb = Ramp(0.35); L.ring = L.coll; }
    else if (style == 5u) { L.vein = 0.22; L.veins = 2.0; L.irisR = 0.40; L.glow = 0.20; L.pupil = 2u; L.coll = float3(0.96, 0.86, 0.36); L.mid = float3(0.66, 0.54, 0.16); L.limb = float3(0.20, 0.14, 0.04); L.ring = float3(0.98, 0.92, 0.50); }
    else if (style == 6u) { L.sclTone = 0.05; L.vein = 0.20; L.veins = 2.0; L.irisR = 0.38; L.pupilR = 0.16; L.glow = 0.20; L.coll = Ramp(0.85); L.mid = Ramp(0.55); L.limb = Ramp(0.15); }
    else if (style == 7u) { L.irisR = 0.40; L.pupil = 3u; }
    else if (style == 8u) { L.sclTone = -0.02; }
    else if (style == 9u) { L.vein = 0.0; }
    else if (style == 10u) { L.irisR = 0.40; L.vein = 0.50; L.veins = 9.0; L.glow = 0.20; }
    if (all(L.ring == 0.0)) L.ring = lerp(L.coll, float3(0.70, 0.52, 0.30), 0.34);  // cold irises have a warm ring round the pupil
    return L;
}

void EyeLids(float x, float open, out float yu, out float yl)  // the lids at x (-1..1): the upper bulges more than the lower; both sag when shut
{
    float s = max(0.0, 1.0 - x * x), sag = 0.07 * s;
    yu = lerp(sag, -0.58 * pow(s, 0.85) * (1.0 + 0.10 * x), open);
    yl = lerp(sag, 0.34 * s, open);
}

float Band(float d, float hw, float feather) { return 1.0 - smoothstep(hw, hw + max(feather, 1e-4), abs(d)); }  // solid inside hw, fading over `feather`
float Win8(float2 d) { return max(max(abs(d.x), abs(d.y)), (abs(d.x) + abs(d.y)) * 0.7071); }                  // an eight-sided window's metric
float GlintA(float m) { return m < 0.62 ? 1.0 : m < 0.86 ? lerp(1.0, 0.55, (m - 0.62) / 0.24) : lerp(0.55, 0.0, saturate((m - 0.86) / 0.26)); }
float WrapPi(float a) { return a - TAU * floor(a / TAU + 0.5); }

// the iris and pupil of every style, painted on the iris plane: r is the distance from the pupil's centre in iris radii, cv the direction; returns colour and coverage. Shared by the impostor and the mesh.
// under: how near the lid it sits (0 clear .. 1 under it), caustic: light thrown to the far side of the iris, cornea: how lit the dome over it is.
float4 IrisPaint(EyeLook lk, uint style, float r, float2 cv, float time, float pw, float aa, float sz, uint seed, float under, float caustic, float cornea)
{
    float3 c = 0; float4 res = 0;
    float th = atan2(cv.y, cv.x), t2 = time;
    float pr;
    if (lk.pupil == 1u) pr = 1.0 / sqrt(cv.x * cv.x / (0.13 * 0.13) + cv.y * cv.y / (0.92 * 0.92));
    else if (lk.pupil == 2u) pr = 1.0 / pow(pow(abs(cv.x) / 0.86, 4.0) + pow(abs(cv.y) / 0.22, 4.0), 0.25);
    else if (lk.pupil == 3u) pr = 0.04;
    else pr = lk.pupilR + 0.05 * sin(t2 * 1.3);
    float rRuff = pr + 0.05, rRing = max(0.40, rRuff + 0.06), rColl = max(0.56, rRing + 0.06), rBody = max(0.82, rColl + 0.08), rLimb = max(0.96, rBody + 0.05), rEdge = max(1.0, rLimb + 0.03), rOut = rEdge + 0.07;
    float squeeze = saturate((pr - 0.70) / 0.22);
    if (r < rOut)
    {
        float shadeLid = 1.0 - 0.62 * (lk.sclScale < 0.5 ? 0.35 : 1.0) * under * under;
        float fx = 2.4 + 2.8 * Smooth((sz - 14.0) / 30.0), rf = saturate(r / 1.07), nx = Hash01(seed * 7u + 1u) * 60.0, ny = Hash01(seed * 7u + 2u) * 60.0;
        // fibres flow out from the pupil: noise round a circle (so it closes), changing slowly with radius; crypts are the darker pits further out
        float fibre = 0.76 + 0.36 * VNoise(float2(cv.x * fx + nx, cv.y * fx + rf * 1.7 + ny)) + 0.10 * (Hash01(seed * 131u + (uint)(th * 7.0 + 21.0)) - 0.5);
        float crypt = Smooth((VNoise(float2(cv.x * 1.7 + nx * 0.3, cv.y * 1.7 + rf * 2.5 + ny * 0.3)) - 0.65) / 0.175);
        float base = shadeLid * fibre * cornea;
        float3 cRuff = lerp(lk.ring, EyeInk, 0.62) * base, cRing = lk.ring * base * (1.0 + 0.25 * caustic), cColl = lk.coll * base * (1.0 + 0.40 * caustic),
               cBody = lk.mid * base * (1.0 - 0.32 * crypt) * (1.0 + 0.30 * caustic), cLimb = lerp(lk.mid, lk.limb, 0.65) * base * (1.0 - 0.20 * crypt), cEdge = lk.limb * base;
        float3 ic3; float ia = 0.97;
        if (r <= pr) { ic3 = EyeInk; ia = 0.98; }
        else if (r <= rRuff) ic3 = lerp(EyeInk, cRuff, (r - pr) / (rRuff - pr));
        else if (r <= rRing) ic3 = lerp(cRuff, cRing, (r - rRuff) / (rRing - rRuff));
        else if (r <= rColl) ic3 = lerp(cRing, cColl, (r - rRing) / (rColl - rRing));
        else if (r <= rBody) ic3 = lerp(cColl, cBody, (r - rColl) / (rBody - rColl));
        else if (r <= rLimb) ic3 = lerp(cBody, cLimb, (r - rBody) / (rLimb - rBody));
        else if (r <= rEdge) ic3 = lerp(cLimb, cEdge, (r - rLimb) / (rEdge - rLimb));
        else { ic3 = cEdge; ia = 0.97 * (1.0 - (r - rEdge) / (rOut - rEdge)); }
        if (r > pr) ia *= lerp(1.0, 1.0 - squeeze, smoothstep(pr, rRuff, r));
        // a spiral that winds away from the pupil, or three small pupils circling in one iris
        if (style == 6u && r > 0.12 && r < 1.0)
        {
            float tt = (r - 0.16) / 0.80;
            [unroll] for (int arm = 0; arm < 2; arm++)
            {
                float d = abs(WrapPi(th - (t2 * 0.9 + (float)arm * PI + saturate(tt) * TAU * 1.1))) * r * lk.irisR;
                float hw = max(0.3 * pw, lk.irisR * 0.075 * (1.0 - 0.6 * saturate(tt)));
                float cv2 = saturate((hw - d) / aa + 0.5) * 0.78;
                ic3 = lerp(ic3, EyeInk, cv2); ia = max(ia, cv2);
            }
        }
        if (style == 7u)
        {
            [unroll] for (int k = 0; k < 3; k++)
            {
                float ang = t2 * 0.35 + (float)k * TAU / 3.0;
                float d = length(cv * r - float2(cos(ang), sin(ang)) * 0.40) * lk.irisR;
                float cv3 = saturate((0.17 * lk.irisR - d) / aa + 0.5) * 0.98;
                ic3 = lerp(ic3, EyeInk, cv3); ia = max(ia, cv3);
            }
        }
        res = float4(ic3, saturate(ia));
    }
    return res;
}

float4 EyePixel(V2P i, float2 dl)
{
    uint si = (uint)i.b.x * 8u;
    float4 s2 = Fetch(Solids, si + 2), s3 = Fetch(Solids, si + 3), s4 = Fetch(Solids, si + 4), s5 = Fetch(Solids, si + 5), s6 = Fetch(Solids, si + 6), s7 = Fetch(Solids, si + 7);
    uint style = (uint)(s3.x + 0.5), seed = (uint)s4.z;
    float open = s3.y, haze = s3.z, K = s3.w, inner = s4.y, time = s5.w, sz = max(s7.x, 1.0), cr = s2.x, sr = s2.y;
    float2 gz = s5.xy, tw = s7.zw;
    bool orb = style == 10u;
    float2 p = i.d.xy;
    float aa = max(max(dl.x, dl.y), 1e-4) * (1.0 + 2.5 * haze), pw = 1.0 / sz;   // one pixel here; one nominal pixel (at the 1080p scale) in w
    float big = Smooth((sz - 30.0) / 12.0), huge = Smooth((sz - 60.0) / 20.0);
    bool detailed = sz >= 20.0;
    float3 L = normalize(s6.xyz);
    float2 L2 = normalize(L.xy + 1e-5);
    EyeLook lk = LookOf(style);
    float4 acc = 0;

    // ---- the darkness it sits in, and the little light it gives off ----
    {
        float lit = 0.35 + 0.65 * open;
        float rp = orb ? length(p) : length(float2(p.x, p.y / 0.78));
        float r1 = orb ? 0.95 : 0.85, r2 = orb ? 2.0 : 2.1, a0 = orb ? 0.55 : 0.62 * lit, a1 = orb ? 0.40 : 0.46 * lit;
        Over(acc, EyeInk, (rp < r1 ? lerp(a0, a1, rp / r1) : lerp(a1, 0.0, saturate((rp - r1) / (r2 - r1)))) * K);
        float glow = orb ? 0.0 : lk.glow * sqrt(open);
        if (glow > 0.01)
        {
            float g1 = 0.75, g2 = lk.glow > 0.3 ? 2.5 : 1.8, rg = length(float2(p.x, p.y / 0.8)), tg = saturate((rg - g1) / (g2 - g1));
            Over(acc, rg < g1 ? lerp(Ramp(0.55), Ramp(0.42), rg / g1) : lerp(Ramp(0.42), Ramp(0.30), tg), (rg < g1 ? lerp(glow, glow * 0.55, rg / g1) : lerp(glow * 0.55, 0.0, tg)) * K);
        }
    }

    float yu, yl;
    EyeLids(clamp(p.x, -1.0, 1.0), open, yu, yl);
    float rr = length(p);

    // ---- the nerve an orb hangs from: a fleshy cord trailing toward the middle of the screen, shaded as a tube; the ball is drawn over its root ----
    if (orb)
    {
        float2 t = normalize(tw + 1e-5), ac = float2(-t.y, t.x);
        float phase = Hash01(seed + 3u) * TAU, along = dot(p, t) - 0.82;
        float s0 = along / 4.5;
        if (s0 > -0.05 && s0 < 1.0)
        {
            float bd = 1e9, bs = 0.0, lat = 0.0;
            [unroll] for (int k = -2; k <= 2; k++)
            {
                float sk = saturate(s0 + 0.035 * (float)k);
                float wig = sin(sk * 6.0 - time * 3.0 + phase) * 0.30 * pow(sk, 0.8);
                float2 q = t * (0.82 + sk * 4.5) + ac * wig;
                float d = length(p - q);
                if (d < bd) { bd = d; bs = sk; lat = dot(p - q, ac); }
            }
            float half = 0.20 * pow(1.0 - bs, 0.9) + 0.02;
            float cov = saturate((half - bd) / aa + 0.5);
            if (cov > 0.0)
            {
                float u = clamp(lat / max(half, 1e-4), -1.0, 1.0);
                float3 n = float3(ac * u, sqrt(max(0.0, 1.0 - u * u)));
                float3 flesh = lerp(Ramp(0.34), EyeFlesh, 0.5), shadow = lerp(flesh, EyeInk, 0.62), lit = lerp(flesh, Ramp(0.80), 0.38);
                float sh = saturate(0.30 + 0.85 * dot(n, L));
                float3 c = lerp(shadow, flesh, saturate(sh * 1.5)); c = lerp(c, lit, saturate(sh - 0.55) * 1.6);
                float3 hv = normalize(L + float3(0, 0, 1));
                c += Ramp(0.95) * (0.42 * pow(saturate(dot(n, hv)), 28.0) * (1.0 - bs)) * (detailed ? 1.0 : 0.0);
                float fade = pow(1.0 - bs, 1.1);
                Over(acc, lerp(c, EyeHaze, 0.55 * haze), cov * 0.90 * fade * K);
            }
        }
    }

    // ---- the skin round the eye: a mound the lids wrap over, lit from the tunnel's far end; the dark sockets (feral, void) wear none ----
    if (!orb && detailed && lk.sclScale >= 0.5)
    {
        float2 q = float2(p.x / 1.42, (p.y + 0.08) / 0.95);
        float rho = length(q), op = 0.45 + 0.55 * open;
        float sa = rho < 0.6 ? lerp(0.55, 0.52, rho / 0.6) : rho < 0.82 ? lerp(0.52, 0.30, (rho - 0.6) / 0.22) : lerp(0.30, 0.0, saturate((rho - 0.82) / 0.18));
        if (rho < 1.0)
        {
            const float Rl = 1.07, r0 = 0.92, Hh = sqrt(Rl * Rl - r0 * r0);
            float3 ns;
            if (rr < r0) { float H = sqrt(max(Rl * Rl - rr * rr, 1e-3)); ns = normalize(float3(p / H, 1.0)); }
            else { float t = saturate((rr - r0) / (1.55 - r0)); float dH = -1.6 * Hh * pow(1.0 - t, 0.6) / (1.55 - r0); ns = normalize(float3(-dH * p / max(rr, 1e-3), 1.0)); }
            float2 mg = Micro(p * (sz * 0.30) + float2(seed * 3.1, 7.7));   // pores and fine wrinkles tilt the skin's normal
            ns = normalize(ns + float3(mg * (0.05 * Smooth((sz - 24.0) / 30.0)), 0.0));
            float sl = saturate(0.30 + 0.70 * (0.5 + 0.5 * dot(ns, L))) * (p.y > 0.0 ? lerp(1.0, 0.62, saturate(p.y / 0.9)) : 1.0);
            float3 sc = lerp(EyeSkinShade, EyeSkinLit, sl);
            sc = lerp(sc, EyeFlesh * 0.75, 0.30 * saturate(1.0 - rr / 1.25) * open);                                  // the thin skin by the lids runs red
            float crease = Band(p.y - (yu - 0.40 * open - 0.03), 0.016, 0.07) * saturate((yu - p.y) / 0.03) * (1.0 - smoothstep(0.55, 1.05, abs(p.x))), bag = Band(p.y - (yl + 0.30), 0.02, 0.08) * (1.0 - smoothstep(0.55, 1.05, abs(p.x)));
            sc *= 1.0 - 0.38 * crease * saturate(open * 2.0) - 0.24 * bag;                                              // the fold above the upper lid, the bag under the lower
            Over(acc, lerp(sc, EyeHaze, 0.55 * haze), sa * op * K);
        }
    }

    // ---- the ball ----
    float mB = orb ? (rr < 1.0 ? 1.0 : saturate(1.0 - (rr - 1.0) / 0.05)) * 0.97 : (open >= 0.06 ? 1.0 : 0.0) * saturate((p.y - yu) / aa + 0.5) * saturate((yl - p.y) / aa + 0.5) * saturate((1.0 - rr) / aa + 0.5);
    float3 gazeV = normalize(float3(gz, sqrt(max(0.04, 1.0 - dot(gz, gz)))));
    float shutAmt = 1.0 - Smooth(open / 0.30);
    if (mB > 0.002)
    {
        float f = min(rr, 1.0), nz = sqrt(max(0.0, 1.0 - f * f));
        float2 dir = rr > 1e-4 ? p / rr : float2(0, 0);
        float3 P = float3(dir * f, nz);
        float xax = min(abs(p.x), 1.0);
        float v = saturate((p.y - yu) / max(yl - yu, 1e-3));
        float3 c;
        float calpha = 0.97;
        if (orb)
        {
            float ndl = saturate((dot(P, L) + 0.30) / 1.30);
            float tone = 0.16 + 0.70 * pow(ndl, 0.90) + 0.10 * nz + 0.30 * pow(1.0 - nz, 3.0) * saturate(dot(dir, L2) * 1.4);
            float flush = Smooth(ndl * 5.0) * (1.0 - Smooth(ndl * 1.6)) * pow(f, 1.5);
            c = lerp(Ramp(saturate(tone)), EyeFlesh, saturate(0.20 * pow(f, 3.0) + 0.42 * flush));
        }
        else
        {
            float wrapL = saturate((dot(P, L) + 0.30) / 1.30);
            float lit = 0.16 + 0.60 * pow(wrapL, 0.85) + 0.26 * pow(nz, 1.4);
            float lid = 0.66 * pow(1.0 - v, 2.2) * (0.45 + 0.55 * open), under = 0.20 * v * v * v;
            float shLen = 0.07 + 0.34 * saturate(-L.y), castSh = (1.0 - smoothstep(0.0, shLen, p.y - yu)) * saturate(open * 3.0);   // the upper lid's shadow on the ball: long when the light comes from above
            float tone = (lit - lid - under - 0.30 * castSh + lk.sclTone) * lk.sclScale;
            float warm = min(lk.flesh + lk.corner * (p.x * inner > 0.0 ? 1.25 : 0.85) * pow(xax, 2.6) + 0.30 * pow(1.0 - nz, 3.0), 0.95);
            c = lerp(Ramp(saturate(tone)), EyeFlesh, warm);
            float3 hS = normalize(L + float3(0, 0, 1));
            c += Ramp(0.95) * (0.16 * pow(saturate(dot(P, hS)), 70.0) + 0.05 * pow(saturate(dot(P, hS)), 12.0)) * lk.sclScale * (1.0 - 0.7 * castSh);   // a wet sheen on the white
            calpha = (lk.sclScale < 0.5 ? 0.88 : 0.97) * (1.0 - 0.45 * pow(xax, 4.0));
        }

        // veins crawling over the white
        float va = 0.0;
        if (detailed && lk.vein > 0.0)
        {
            if (orb)
            {
                float reachIn = max(0.30, length(gz) + lk.irisR * 1.12);
                if (rr < 0.985 && rr > reachIn)
                {
                    float u = pow(saturate((0.985 - rr) / (0.985 - reachIn)), 1.0 / 0.9), th = atan2(p.y, p.x), Lang = atan2(L2.y, L2.x);
                    float half = max(0.12 * aa, (0.62 * pw + 0.008) * (1.0 - 0.75 * u));
                    [loop] for (uint vi = 0u; vi < 14u; vi++)
                    {
                        uint h = seed * 7u + vi * 13u;
                        float a = TAU * ((float)vi + Hash01(h)) / 14.0, bend = (Hash01(h + 1u) - 0.5) * 1.1, ph = Hash01(h + 2u) * TAU;
                        float ang = a + bend * u * (1.0 - u) * 2.2 + 0.05 * sin(u * 8.0 + ph);
                        float d = abs(WrapPi(th - ang)) * rr;
                        va = max(va, saturate((half - d) / aa + 0.5) * lk.vein * (0.55 + 0.45 * cos(a - Lang)) * (1.0 - 0.6 * u * u));
                    }
                }
            }
            else
            {
                float side = p.x >= 0.0 ? 1.0 : -1.0, ax = abs(p.x);
                int count = big > 0.02 ? (int)lk.veins : min(2, (int)lk.veins);
                [loop] for (int vi = 0; vi < count; vi++)
                {
                    uint h = seed * 11u + (uint)(side + 1.0) * 7u + (uint)vi * 3u;
                    float vf = vi < 2 ? 1.0 : big;
                    float y0 = (Hash01(h) - 0.5) * 0.20 * open;
                    float x3 = gz.x + side * lk.irisR * (1.10 + 0.34 * Hash01(h + 3u));
                    float a3 = side > 0.0 ? min(x3, 0.49) : -max(x3, -0.49);
                    a3 = clamp(a3, 0.0, 0.49);
                    float y1 = y0 * 1.5 + (Hash01(h + 1u) - 0.5) * 0.14 * open, y2 = y0 * 1.8 + (Hash01(h + 2u) - 0.5) * 0.16 * open, y3 = gz.y + (Hash01(h + 4u) - 0.5) * 0.5 * lk.irisR;
                    if (ax > 0.93 || ax < a3) continue;
                    float yv, u;
                    if (ax > 0.72) { float t = (0.93 - ax) / 0.21; yv = lerp(y0, y1, Smooth(t)); u = t * 0.33; }
                    else if (ax > 0.53) { float t = (0.72 - ax) / 0.19; yv = lerp(y1, y2, Smooth(t)); u = 0.33 + t * 0.33; }
                    else { float t = (0.53 - ax) / max(0.53 - a3, 1e-3); yv = lerp(y2, y3, Smooth(t)); u = 0.66 + t * 0.34; }
                    yv += 0.012 * open * sin(u * 9.4 + Hash01(h + 5u) * TAU);
                    float half = max(0.12 * aa, (0.50 * pw + 0.006) * (1.0 - 0.72 * u));
                    va = max(va, saturate((half - abs(p.y - yv)) / aa + 0.5) * lk.vein * open * vf * (1.0 - 0.55 * u * u));
                }
            }
        }
        c = lerp(c, EyeVein, saturate(va));

        // the iris, on the ball: its distance from the gaze axis is a true angle on the sphere, so it foreshortens as the eye turns
        float ndG = dot(P, gazeV);
        float3 Uv = normalize(float3(1, 0, 0) - gazeV * gazeV.x), Vv = cross(gazeV, Uv);
        // the cornea: a dome standing over the iris; the view ray refracts through it (n 1.376), so the iris is magnified and slides as the eye turns
        const float CorR = 0.72, CorApex = 1.07, IrisDepth = 0.84;
        float3 Cc = gazeV * (CorApex - CorR);
        float2 latC = p - Cc.xy;
        float dd = CorR * CorR - dot(latC, latC);
        float3 Pc = float3(p, Cc.z + sqrt(max(dd, 0.0)));
        float3 nCor = (Pc - Cc) / CorR;
        bool dome = dd > 0.0 && dot(Pc, Pc) >= 1.0 && ndG > 0.0;
        float3 Tr = refract(float3(0, 0, -1), nCor, 1.0 / 1.376);
        float3 Xi = Pc + Tr * ((IrisDepth - dot(Pc, gazeV)) / min(dot(Tr, gazeV), -0.2));
        float3 off = dome ? Xi - gazeV * dot(Xi, gazeV) : P - gazeV * ndG;
        float sr3 = length(off), r = sr3 / (lk.irisR * (dome ? 1.07 : 1.0));
        float2 cv = sr3 > 1e-5 ? float2(dot(off, Uv), dot(off, Vv)) / sr3 : float2(1, 0);   // (cos, sin) round the gaze axis
        if (ndG > 0.0 && r < 1.4)
        {
            float under = orb ? saturate(0.5 - p.y / 1.6) : saturate(1.0 - (p.y - yu) / (0.55 * lk.irisR + 0.12));   // how near the top of the eye (the lid, or an orb's own crown) it sits
            float caustic = saturate(-dot(cv, L2));   // light on the far side of the iris from the light, as a lens throws it
            float3 nC = normalize(gazeV + (Uv * cv.x + Vv * cv.y) * (min(r, 1.2) * lk.irisR / 0.8));
            float4 ip = IrisPaint(lk, style, r, cv, time, pw, aa, sz, seed, under, caustic, 0.78 + 0.22 * saturate(dot(nC, L) + 0.3));
            c = lerp(c, ip.rgb, ip.a);   // blends into the white at the rim
        }

        // the wet glints: the lit end of the tunnel as a window, found by reflecting the view ray in the surface it meets (the cornea's dome over the iris, the ball elsewhere), so it bends over the curve
        if (detailed && (orb || open >= 0.35) && nz > 0.05)
        {
            float flick = 0.94 + 0.06 * sin(time * 2.3), gain = 1.0 - 0.5 * haze;
            float3 white = Ramp(1.0), nRf = dome ? nCor : P, rfl = reflect(float3(0, 0, -1), nRf);
            float fres = dome ? 1.0 : 0.55 + 0.45 * pow(1.0 - saturate(nRf.z), 2.0);
            [unroll] for (int g = 0; g < 2; g++)
            {
                float2 at = dome ? (g == 0 ? L.xy * 0.35 + float2(0.0, -0.12) : -L.xy * 0.30 + float2(0.0, 0.10)) : (g == 0 ? L.xy : -L.xy * 0.55);   // the cornea mirrors a window near the view axis; the white mirrors the light itself
                float size = (g == 0 ? 0.20 : 0.10) * (dome ? 1.0 : 2.2), ga = (g == 0 ? 1.0 : 0.30) * gain * flick * (dome ? 1.0 : 0.38) * fres;
                float2 d = (rfl.xy - at) / size; if (g == 0) d.y /= 0.86;
                c = lerp(c, white, GlintA(Win8(d)) * ga);
            }
        }

        // the caruncle: the small pink bump in the inner corner, wet
        if (!orb && detailed && open >= 0.35)
        {
            float x = 0.90 * inner, yu2, yl2; EyeLids(x, open, yu2, yl2);
            float2 cc = float2(x - inner * 0.03, 0.5 * (yu2 + yl2) + 0.01);
            float rc = max(0.06, 0.9 * pw);
            float2 d = (p - cc) / float2(rc, rc * 0.80);
            float dd = length(d);
            if (dd < 1.55)
            {
                float3 nC = normalize(float3(d, sqrt(max(0.05, 1.6 - dd * dd))));
                float3 cc3 = lerp(EyeCaruncle, EyeFlesh, smoothstep(0.0, 1.55, dd)) * (0.55 + 0.45 * saturate(dot(nC, L) + 0.2));
                float a = dd < 1.0 ? lerp(0.92, 0.80, dd) : lerp(0.80, 0.0, (dd - 1.0) / 0.55);
                c = lerp(c, cc3, saturate(a));
            }
        }

        // the lid's soft shadow on the eye, and the tear film along the lower lid
        if (!orb)
        {
            float shw = 0.42 * saturate(1.0 - abs(p.y - yu) / max(0.24 * open, 1e-3)) * (open >= 0.06 ? 1.0 : 0.0);
            c = lerp(c, EyeInk, shw);
            if (detailed)
            {
                float wetLine = Band(yl - 0.018 * open - p.y, 0.011 + 0.35 * pw, 0.5 * pw * (1.0 + 2.5 * haze) + 0.001) * 0.55 * open;
                c = lerp(c, Ramp(0.95), wetLine);
            }
        }
        Over(acc, lerp(c, EyeHaze, 0.55 * haze), calpha * mB * K);
    }

    if (!orb)
    {
        // ---- the lids' own marks: shadow beneath, margin, lashes ----
        float soft = pw * (1.0 + 2.5 * haze), lm = 1.0 - smoothstep(0.90, 1.0, abs(p.x));   // the marks run only along the opening
        if (open >= 0.06 && detailed)
        {
            if (big > 0.02)
            {
                float a = Band(p.y - (yl + 0.045), 0.025, 0.03 + soft) * 0.32 * big * lm;
                Over(acc, lerp(EyeInk, EyeHaze, 0.55 * haze), a * K);
            }
            if (huge > 0.02)
            {
                float a = Band(p.y - (yl + 0.016), 0.016, 0.02 + 0.6 * soft) * 0.38 * huge * lm;
                Over(acc, lerp(EyeLidFlesh, EyeHaze, 0.55 * haze), a * K);
            }
            if (big > 0.02)  // the upper lid's margin: a rounded, wet rim, then the lashes curling off it
            {
                float tm = 0.022 * open + 0.008, um = clamp((p.y - (yu - tm)) / tm, -1.0, 1.0);
                float3 nr = float3(0.0, um, sqrt(max(0.0, 1.0 - um * um)));
                float3 rc = lerp(EyeLidFlesh * 0.30, EyeCaruncle * 0.80, saturate(0.20 + 0.65 * dot(nr, L))) * (1.0 - 0.55 * smoothstep(0.3, 1.0, um));
                rc += Ramp(0.95) * (0.40 * pow(saturate(dot(nr, normalize(L + float3(0, 0, 1)))), 30.0));
                Over(acc, lerp(rc, EyeHaze, 0.55 * haze), Band(p.y - (yu - tm), tm, 0.5 * soft + 0.006) * 0.75 * big * lm * K);
                const float span = 0.88; float fiU = (p.x + span) / (2.0 * span) * 18.0;
                [unroll] for (int dk = -1; dk <= 1; dk++)
                {
                    int li = (int)floor(fiU) + dk;
                    if (li < 0 || li >= 18) continue;
                    uint h = seed * 53u + 211u + (uint)li * 17u;
                    float lx = -span + 2.0 * span * ((float)li + 0.7 * Hash01(h + 1u)) / 18.0, ly0, ly1, lq;
                    EyeLids(lx, open, ly0, lq); EyeLids(lx + 0.03, open, ly1, lq);
                    float2 tn = normalize(float2(0.03, ly1 - ly0)), outw = float2(tn.y, -tn.x);
                    float len = (0.11 + 0.10 * Hash01(h + 2u)) * (1.0 - 0.55 * lx * lx) * open;
                    float2 dirv = normalize(outw + tn * (lx * 0.55 + (Hash01(h + 3u) - 0.5) * 0.35)), cur = float2(-dirv.y, dirv.x) * (lx < 0.0 ? 1.0 : -1.0);
                    float2 ab = dirv * len, ap2 = p - float2(lx, ly0);
                    float tt = saturate(dot(ap2, ab) / max(dot(ab, ab), 1e-6));
                    float d = length(ap2 - ab * tt - cur * (0.35 * len * tt * tt));
                    float hw = max(0.30 * pw, 0.011) * (1.0 - 0.80 * tt);
                    Over(acc, lerp(EyeInk, EyeHaze, 0.55 * haze), saturate((hw - d) / aa + 0.5) * 0.85 * big * K);
                }
            }
            if (huge > 0.02)  // sparse lower lashes
            {
                float span = 0.62; float fi = (p.x + span) / (2.0 * span) * 7.0;
                [unroll] for (int dk = -1; dk <= 1; dk++)
                {
                    int li = (int)floor(fi) + dk;
                    if (li < 0 || li >= 7) continue;
                    uint h = seed * 37u + 101u + (uint)li * 13u;
                    if (Hash01(h) < 0.25) continue;
                    float lx = -span + 2.0 * span * ((float)li + 0.6 * Hash01(h + 1u)) / 7.0;
                    float ly0, ly1, lu; EyeLids(lx, open, lu, ly0); EyeLids(lx + 0.03, open, lu, ly1);
                    float2 tn = normalize(float2(0.03, ly1 - ly0)), outw = float2(-tn.y, tn.x);
                    float len = (0.040 + 0.040 * Hash01(h + 2u)) * (1.0 - 0.55 * lx * lx);
                    float fan = lx * 0.30 + (Hash01(h + 3u) - 0.5) * 0.45;
                    float2 dirv = normalize(outw + tn * fan), root = float2(lx, ly0) - outw * 0.004;
                    float2 ab = dirv * len, ap2 = p - root;
                    float tt = saturate(dot(ap2, ab) / max(dot(ab, ab), 1e-6));
                    float d = length(ap2 - ab * tt);
                    float hw = max(0.25 * pw, 0.010) * (1.0 - 0.85 * tt);
                    Over(acc, lerp(EyeInk, EyeHaze, 0.55 * haze), saturate((hw - d) / aa + 0.5) * 0.45 * min(big, huge) * K);
                }
            }
        }
        if (shutAmt > 0.01)
        {
            // shut: light leaking under a single dark lash line
            float a = saturate(1.0 - abs(p.y - (yu + 0.02)) / 0.16) * 0.30 * shutAmt;
            Over(acc, lerp(Ramp(0.62), EyeHaze, 0.55 * haze), a * K * (1.0 - smoothstep(0.9, 1.0, abs(p.x))));
            float s = max(0.0, 1.0 - p.x * p.x);
            float hw = lerp(0.008, 0.026, s) + 0.8 * pw;
            Over(acc, lerp(EyeInk, EyeHaze, 0.55 * haze), Band(p.y - yu, hw, 0.7 * pw + 0.01) * 0.90 * shutAmt * K * (abs(p.x) < 1.0 ? 1.0 : 0.0));
            if (style == 9u)
            {
                // sewn: the skin gone red round the seam, short pale threads through it
                Over(acc, EyeFlesh, saturate(1.0 - abs(p.y - yu) / 0.13) * 0.30 * K * (1.0 - smoothstep(0.9, 1.0, abs(p.x))));
                uint nst = 5u + (seed & 1u);
                [loop] for (uint k = 0u; k < nst; k++)
                {
                    float x = -0.72 + 1.44 * ((float)k + 0.5 * Hash01(seed + k)) / (float)nst;
                    float seam = 0.07 * max(0.0, 1.0 - x * x), slant = (Hash01(seed + 40u + k) - 0.5) * 0.10;
                    float2 a0 = float2(x - slant, seam - 0.17), a1 = float2(x + slant, seam + 0.19), ab = a1 - a0, ap2 = p - a0;
                    float tt = saturate(dot(ap2, ab) / dot(ab, ab));
                    float2 dv = ap2 - ab * tt;
                    float d = length(dv), hw = max(0.5 * pw, 0.016);
                    float cov = saturate((hw - d) / aa + 0.5);
                    if (cov > 0.0)
                    {
                        float2 nrm = normalize(float2(-ab.y, ab.x));
                        float u = clamp(dot(dv, nrm) / hw, -1.0, 1.0);
                        float3 n = float3(nrm * u, sqrt(max(0.0, 1.0 - u * u)));
                        float3 th = Ramp(0.78) * (0.55 + 0.55 * saturate(dot(n, L)));
                        Over(acc, lerp(th, EyeHaze, 0.55 * haze), cov * 0.88 * K);
                    }
                }
            }
        }

        // ---- a black tear running straight down the screen from the lower lid, with a bead at its end ----
        if (style == 8u && open >= 0.2)
        {
            float sd = (seed & 1u) == 0u ? -0.45 : 0.45, ly0, lu; EyeLids(sd, open, lu, ly0);
            float2 so = float2(sd * cr - ly0 * sr, sd * sr + ly0 * cr);        // the lower lid's point, on screen axes
            float2 sp = float2(p.x * cr - p.y * sr, p.x * sr + p.y * cr);       // this pixel, on screen axes (screen y down)
            float len = 0.7 + 0.9 * frac(time * 0.22), tt = (sp.y - so.y) / len;
            if (tt > -0.05 && tt < 1.12)
            {
                float tc = saturate(tt);
                float xc = so.x + sin(tc * 5.0 + time) * 0.025, half = max(0.5 * pw, 0.085 - 0.045 * tc);
                float2 bead = float2(so.x + sin(5.0 + time) * 0.025, so.y + len);
                float br = max(1.1 * pw, 0.075);
                float dBead = length((sp - bead) / float2(1.0, 1.25)) / br;
                float cov = max(saturate((half - abs(sp.x - xc)) / aa + 0.5) * step(0.0, tt) * step(tt, 1.0), saturate((1.0 - dBead) * br / aa + 0.5));
                if (cov > 0.0)
                {
                    float u = clamp((sp.x - xc) / half, -1.0, 1.0);
                    float3 n = float3(u, 0.0, sqrt(max(0.0, 1.0 - u * u)));
                    float3 Ls = float3(L.x * cr - L.y * sr, L.x * sr + L.y * cr, L.z);   // the light on screen axes
                    float3 hv = normalize(normalize(Ls) + float3(0, 0, 1));
                    float gl = pow(saturate(dot(n, hv)), 30.0) * 0.55;
                    Over(acc, lerp(EyeInk + Ramp(0.95) * gl, EyeHaze, 0.55 * haze), cov * 0.88 * K);
                }
            }
        }
    }

    // a colour override recolours the lot, as it does everything else on the GPU
    float4 ov = s4.x >= 0.0 ? Fetch(Tubes, (uint)s4.x * 8u + 4u) : float4(0, 0, 0, 0);
    float a = saturate(acc.a);
    clip(a - 0.004);   // nothing here: do not write depth over an eye behind
    float3 rgb = a > 1e-4 ? Recolour(acc.rgb / a, ov, true) : float3(0, 0, 0);
    return float4(rgb * a, a);
}

// ---- drops: a surface of revolution about an axis, its radius at each distance along it in closed form (a teardrop, a pendant hanging from its neck, the stub of a thread) ----
// A drop is a record in the solids texture after the solids (GpuBatch.AddDrop) and has its own small grid (VSDrop); its pixels are LiquidMatcap.Shade done per pixel, with the glints.

static const uint DropRows = 16u, DropCols = 9u, DropBaseU = 12288u;   // DropBaseU = MaxSolids * 8
static const float DropMinR = 0.45;                                    // a thread thinner than this still draws as a hairline

float SmoothMax(float a, float b, float k) { float h = max(k - abs(a - b), 0.0) / k; return max(a, b) + h * h * k * 0.25; }

float DropLength(uint mode, float4 sh) { return mode == 0u ? sh.x + sh.y : mode == 1u ? sh.x + sh.y : sh.x; }

float DropRadius(uint mode, float s, float4 sh, float rb)
{
    if (mode == 0u)   // teardrop: a bead of half-length a at distance sc from the tip, a pointed tail drawing out of its back
    {
        float sc = sh.x, a = sh.y, u = (s - sc) / a, sphere = u * u < 1.0 ? rb * sqrt(1.0 - u * u) : 0.0;
        if (s >= sc) return sphere;
        float t = saturate(s / max(sc - a * 0.35, 1e-3)), tailR = rb * 0.92 * pow(t, 1.9) * sh.z;
        return SmoothMax(tailR, sphere, rb * 0.5);
    }
    if (mode == 1u)   // pendant: anchor -> flare -> neck -> bead, blended into one fillet
    {
        float len = sh.x, hb = sh.y, rn = sh.z, rTop = sh.w, fillet = rb * 1.1;
        float flare = lerp(rn, rTop, exp(-4.4 * s / max(len, rb * 2.0)));
        float into = saturate((s - (len - hb * 4.6)) / (hb * 4.6));
        float shoulder = rb * 0.46 * into * into * into * (1.0 - rn / rb);
        float window = saturate((len + 0.35 * hb - s) / (0.7 * hb));
        float neck = (flare + shoulder) * window;
        float u = (s - len) / hb, bead = u * u < 1.0 ? rb * sqrt(1.0 - u * u) : 0.0;
        return SmoothMax(neck, bead, fillet);
    }
    float len = sh.x, rs = sh.y, rTop = sh.z;   // stub: flares from the anchor, rounded off at the free end
    float flare = lerp(rs, rTop, exp(-4.0 * s / len)), cap = sqrt(saturate((len - s) / max(len * 0.3, 0.5)));
    return max(DropMinR * 0.5, flare * cap);
}

float DropS(uint mode, uint row, float4 sh, float rb)   // where along the axis a row of the grid sits: uniform in a tail or neck, clustered by angle over the bead
{
    if (row == DropRows - 1u) return DropLength(mode, sh);
    if (mode == 2u) return sh.x * (float)row / (float)(DropRows - 1u);
    float cosk = cos(PI * ((float)(row - 5u) + 0.5) / 10.0);
    if (mode == 0u) return row < 5u ? (sh.x - sh.y) * (float)row / 5.0 : sh.x - sh.y * cosk;
    float neckEnd = sh.x - sh.y;
    return row < 5u ? (neckEnd > rb * 0.4 ? neckEnd * (0.5 - 0.5 * cos(PI * (float)row / 5.0)) : 0.0) : max(sh.x - sh.y * cosk, 0.0);   // the neck's rows cluster at both ends: the flare and the fillet are where it curves
}

V2P VSDrop(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    if (Shadow.w > 0.5) return o;   // drops cast no shadow
    uint cell = vid / 6u, cols = DropCols - 1u;
    if (cell >= (DropRows - 1u) * cols) return o;
    uint2 g = Corner(vid % 6u, cell / cols, cell % cols);
    uint b = DropBaseU + inst * 8u;
    float4 d0 = Fetch(Solids, b), d1 = Fetch(Solids, b + 1), sh = Fetch(Solids, b + 2), d6 = Fetch(Solids, b + 6), d7 = Fetch(Solids, b + 7);
    uint mode = (uint)(d1.z + 0.5);
    float rb = d0.w, len = DropLength(mode, sh);
    float2 dir = d1.xy, perp = float2(-dir.y, dir.x);

    float s = DropS(mode, g.x, sh, rb);
    float h = max(len * 0.004, 0.02);
    float r0 = g.x == DropRows - 1u ? 0.0 : DropRadius(mode, s, sh, rb);
    float slope = clamp((DropRadius(mode, min(s + h, len), sh, rb) - DropRadius(mode, max(s - h, 0.0), sh, rb)) / (2.0 * h), -8.0, 8.0);
    float rad = max(r0, DropMinR);
    float th = PI * ((float)g.y / (float)(DropCols - 1u) - 0.5), sn = sin(th), cs = cos(th);   // -90 .. +90 degrees across the visible half
    float2 xy = d0.xy + dir * s + perp * (sn * rad);
    float2 nxy = perp * sn - dir * slope;

    o.pos = ToClip(float3(xy, d0.z));
    o.n = normalize(float3(nxy, cs));
    o.a = float4(7, 0, 0, 0);
    o.b = float4(inst, 0, 0, 0);
    o.c = float4(d6.z > 0.0 ? Smooth(s / d6.z) : 1.0, 0, 0, 0);   // fades in from its anchor
    o.d = float4(s - d7.x, sn * rad, 0, 0);                        // along and across, in px, from the bead's centre: where the glints go
    return o;
}

// LiquidMatcap.Shade, per pixel: the body tinted by how much liquid the view ray crosses, the key's hard highlight and a broad sheen, the fill's window, the surround at grazing angles, the caustic crescent
float4 LiquidShade(float3 n, float4 thin, float4 deep, float4 lk, float sheen, float window)
{
    float nz = max(n.z, 0.0), rimness = 1.0 - nz, thick = pow(nz, 0.75);
    float3 body = lerp(thin.rgb, deep.rgb, thick);
    float keyWrap = max(0.0, (dot(n, Key.xyz) + 0.55) / 1.55);
    body *= KeyCol.rgb * (0.28 + 0.85 * keyWrap) + FillCol.rgb * 0.42;
    body *= 1.0 - 0.34 * smoothstep(0.80, 1.0, rimness);
    float opacity = lerp(deep.w, thin.w, thick);

    float3 add = 0;
    float nh = max(0.0, dot(n, normalize(Key.xyz + float3(0, 0, 1))));
    float sharp = 30.0 + 240.0 * lk.x * lk.x;
    add += KeyCol.rgb * (pow(nh, sharp) * 1.5 + pow(nh, 14.0) * sheen);
    float nhf = max(0.0, dot(n, normalize(Fill.xyz + float3(0, 0, 1))));
    add += float3(0.80, 0.92, 1.0) * (pow(nhf, sharp * 0.5) * window);
    float fres = 0.04 + 0.96 * pow(rimness, 4.5);
    add += Environment(n * (2.0 * nz) - float3(0, 0, 1)) * (lk.z * fres * 1.7);
    float rl = sqrt(n.x * n.x + n.y * n.y);
    if (rl > 1e-4)
    {
        float2 away = normalize(-Key.xy + 1e-6);
        float facing = max(0.0, dot(n.xy, away) / rl);
        float crescent = pow(facing, 2.6) * smoothstep(0.28, 0.92, rimness) * (1.0 - 0.35 * smoothstep(0.92, 1.0, rimness));
        add += (thin.rgb * 1.9 + 0.10) * (crescent * lk.y);
    }
    float lum = dot(add, float3(0.30, 0.59, 0.11));
    float alpha = lerp(opacity, 1.0, saturate(lum * 1.5));
    return float4(ToDisplay((body * opacity + add) / max(alpha, 1e-3)), saturate(alpha));
}

float GlintFall(float d, float r0, float r1, float r2, float a0, float a1)   // the radial the glints were: flat to r0, a1 at r1, nothing at r2
{
    return d < r0 ? a0 : d < r1 ? lerp(a0, a1, (d - r0) / (r1 - r0)) : lerp(a1, 0.0, saturate((d - r1) / (r2 - r1)));
}

float4 DropPixel(V2P i)
{
    uint b = DropBaseU + (uint)i.b.x * 8u;
    float4 d0 = Fetch(Solids, b), d1 = Fetch(Solids, b + 1), d3 = Fetch(Solids, b + 3), d4 = Fetch(Solids, b + 4), d5 = Fetch(Solids, b + 5), d6 = Fetch(Solids, b + 6), d7 = Fetch(Solids, b + 7);
    float rb = d0.w, A = d1.w, halfLen = d7.y;
    float4 lit = LiquidShade(normalize(i.n), d3, d4, d5, d5.w, d6.x);
    float4 acc = float4(lit.rgb * lit.a * i.c.x * A, lit.a * i.c.x * A);   // premultiplied

    if (rb >= 1.1)   // the hard glint a pixel cannot hold on a small drop: a bright core in a soft halo for the key, a smaller cool one for the fill
    {
        float2 dir = d1.xy, perp = float2(-dir.y, dir.x), loc = i.d.xy;
        float2 hk = normalize(Key.xyz + float3(0, 0, 1)).xy, hf = normalize(Fill.xyz + float3(0, 0, 1)).xy;
        float g = max(0.75, rb * 0.30);
        float2 kc = float2(dot(hk, dir) * halfLen * 0.93, dot(hk, perp) * rb * 0.93);
        float dk = length(loc - kc);
        float ka = rb < 4.0 ? 0.98 * saturate(1.0 - dk / (g * 1.25)) : GlintFall(dk, g * 0.55, g * 0.95, g * 1.7, 0.98, 0.55);
        Over(acc, float3(1.00, 0.97, 0.88), ka * A);
        if (rb >= 4.0)
        {
            float f = max(0.6, rb * 0.16);
            float2 fc = float2(dot(hf, dir) * halfLen * 0.86, dot(hf, perp) * rb * 0.86);
            Over(acc, float3(0.82, 0.93, 1.00), GlintFall(length(loc - fc), f * 0.6, f * 1.1, f * 1.9, 0.62, 0.30) * A);
        }
    }

    float4 ov = d6.y >= 0.0 ? Fetch(Tubes, (uint)d6.y * 8u + 4u) : float4(0, 0, 0, 0);
    float a = saturate(acc.a);
    clip(a - 0.004);
    float3 rgb = Recolour(acc.rgb / a, ov, true);
    return float4(rgb * a, a);
}

// ---- horn (Doom): keratin built from growth rings, fibres, fissures and pits; lit by the key, the fire beneath, a rim, and the light that passes through its thin tip ----
// Row slots (see StrokeHorn): Psi ring phase, Wet emergence, Tone ring depth, WX length fraction; varyings: b = (f, theta, arc, psi), d.z = radius px, e.y = seed.

static const float3 HornFire = float3(1.00, 0.30, 0.05), HornEmber = float3(1.00, 0.36, 0.06), HornAmber = float3(0.92, 0.34, 0.05);

float HornFibre(float c, float s, float seed) { return 0.65 * VNoise(float2(c / 2.6 + seed, s / 90.0 + seed * 0.37)) + 0.35 * VNoise(float2(c / 1.1 + seed * 2.1, s / 34.0)); }

float3 HornColor(V2P i, float dPsi, float ridgeDepth, uint ti)
{
    float f = saturate(i.b.x), theta = i.b.y, psi = i.b.w, s = i.d.w, rad = max(i.d.z, 3.0);
    float seed = frac(i.e.y * 0.0137) * 40.0, c = theta * rad;                 // c: px round the horn from its crest, s: px along it
    float fireLevel = 0.55 + 0.45 * Fetch(Tubes, ti * 8 + 3).x;
    float3 N = normalize(i.n), A = normalize(i.ax), R = normalize(i.ar), V = float3(0, 0, 1);

    // growth rings: a sawtooth relief with its own slope, a dark groove after each step, and a tone of its own
    float grown = RingPhase(psi), u = frac(grown / TAU), hRing = RingProfile(u), ringId = floor(grown / TAU);
    float ringTone = Hash01((uint)(ringId + 4096.0) * 2654435761u + (uint)seed * 97u);
    float slopeA = rad * 0.075 * ridgeDepth * (0.35 + 1.1 * ringTone) * RingSlope(u) * dPsi * RingRate(psi) / TAU;   // some rings bold, some worn
    float groove = (1.0 - hRing) * (1.0 - hRing);

    // fibres run along the horn: fine streaks across it, fading to polish toward the tip
    float fib = HornFibre(c, s, seed), e = 0.6;
    float polish = Smooth((f - 0.30) / 0.55), tip = Smooth((f - 0.50) / 0.38);
    float slopeR = rad * 0.003 * (1.0 - 0.7 * polish) * (HornFibre(c + e, s, seed) - HornFibre(c - e, s, seed)) / (2.0 * e);

    // fissures: elongated cells, so the cracks run along the horn; the old keratin near the root splits, the tip is sound
    float2 q = float2(c / 34.0 + 0.55 * (VNoise(float2(c / 11.0, s / 70.0) + seed) - 0.5), s / 260.0 + 0.10 * (VNoise(float2(c / 19.0, s / 40.0) + seed * 2.0) - 0.5)) + seed * 3.7;   // warped, so the splits wander
    Cells ck = Worley(q);
    float zone = Smooth((VNoise(float2(c / 40.0, s / 110.0) + seed) - 0.45) / 0.22), wear = Smooth((0.86 - f) / 0.5);
    float cd = ck.f2 - ck.f1, crackOn = zone * wear;
    float crack = (1.0 - smoothstep(0.0, 0.10, cd)) * crackOn, crackCore = (1.0 - smoothstep(0.0, 0.040, cd)) * crackOn;
    float2 g = normalize(ck.d1 / max(ck.f1, 1e-3) - ck.d2 / max(ck.f2, 1e-3) + 1e-4);
    float wall = crack * (1.0 - crack) * 4.0;

    // pits, only where they are big enough not to sparkle
    Cells pc = Worley(float2(c, s) / (rad * 0.18 + 2.0) + seed * 1.3);
    float pit = (1.0 - smoothstep(0.0, 0.22, pc.f1)) * step(0.70, pc.id) * Smooth((rad - 9.0) / 16.0);

    float3 n = N - slopeA * A - slopeR * R - 0.9 * wall * (g.x * R + 0.25 * g.y * A);
    n.z = max(n.z, 0.0); n = normalize(n + float3(0, 0, 1e-4));
    float ao = saturate(1.0 - 0.60 * ridgeDepth * groove - 0.55 * crack - 0.30 * pit);

    // keratin: dark umber with a tone per ring, honey toward the polished tip, sooty in the grooves
    float3 alb = lerp(float3(0.005, 0.0035, 0.003), float3(0.024, 0.012, 0.006), saturate(0.30 + 0.55 * ringTone + 0.35 * (fib - 0.5)));
    alb = lerp(alb, float3(0.120, 0.048, 0.016), 0.55 * tip);
    alb *= 1.0 - 0.55 * ridgeDepth * groove - 0.85 * crack - 0.55 * pit;

    // light: key and fill wrapped, the fire beneath (strongest at the root), a faint ambient
    float dK = saturate((dot(n, Key.xyz) + 0.30) / 1.30), dFill = saturate((dot(n, Fill.xyz) + 0.30) / 1.30);
    float3 Lf = normalize(float3(0.0, 0.92, 0.38));
    float fireAmt = fireLevel * (0.28 + 0.72 * exp(-f * 1.9)), dF = pow(saturate((dot(n, Lf) + 0.30) / 1.30), 1.8);
    float3 col = alb * (KeyCol.rgb * float3(0.62, 0.55, 0.47) * dK + FillCol.rgb * (0.20 * dFill) + HornFire * (1.20 * dF * fireAmt) + 0.008) * ao;
    float rimT = pow(1.0 - n.z, 1.6);
    col += HornAmber * (fireAmt * (0.06 + 0.32 * tip) * (0.25 + 0.75 * saturate(dot(n, Lf) * 0.5 + 0.5)) * (0.4 + 0.6 * rimT)) * ao;   // light through the thin horn

    // sheen: a polished lobe from the key and from the fire, the studio's softboxes mirrored in it, grooves and cracks dull
    float rough = saturate(lerp(0.46, 0.18, polish) + 0.25 * ridgeDepth * groove + 0.30 * crack), gl = (1.0 - rough) * (1.0 - rough);
    float pT = 14.0 + 700.0 * gl;
    float3 hK = normalize(Key.xyz + V), hF = normalize(Lf + V);
    float Fk = 0.14 + 0.86 * pow(1.0 - saturate(hK.z), 5.0);
    float lobe = pow(saturate(dot(n, hK)), pT) * 1.7 + pow(saturate(dot(n, hK)), max(3.0, pT * 0.11)) * 0.16;
    col += KeyCol.rgb * float3(1.0, 0.90, 0.78) * (Fk * lobe * 0.7 * saturate(dot(n, Key.xyz) * 3.0)) * ao;
    col += HornFire * (pow(saturate(dot(n, hF)), pT * 0.5) * 0.85 * fireAmt * (0.10 + 0.90 * (1.0 - rough))) * ao;
    float3 r = 2.0 * n.z * n - V;
    col += (Environment(r) * 0.5 + SoftBoxes(r) * 0.35) * ((0.045 + 0.40 * pow(1.0 - n.z, 4.0)) * gl * 0.38 * ao);
    col += RimCol.rgb * (0.20 * pow(1.0 - n.z, 3.0) * (0.25 + 0.75 * max(0.0, dot(n, Rim.xyz)))) + HornFire * (0.55 * pow(1.0 - n.z, 2.5) * fireAmt * saturate(n.y * 1.5 + 0.4));

    // the fire seen through the splits near the root
    float flick = 0.80 + 0.20 * sin(Env.x * 6.1 + seed + s * 0.05) * sin(Env.x * 2.3 + c * 0.1);
    col += HornEmber * (crackCore * 0.55 * Smooth((0.48 - f) / 0.36) * Smooth((VNoise(float2(c / 13.0, s / 46.0) + seed * 5.0) - 0.45) / 0.30) * fireLevel * flick);
    return ToDisplay(col * lerp(0.42, 1.0, Smooth((f - 0.25) / 0.65)));   // near black at the root, horn-coloured toward the tip
}

float4 PSMain(V2P i) : SV_Target
{
    float alpha = i.c.z;
    if (Shadow.w > 0.5)  // the shadow pass: a soft dark band, strongest where the surface faces the viewer
        return float4(0, 0, 0, Env.w * 0.36 * alpha * pow(Smooth(i.n.z / 1.0), 1.4));

    float2 dsp = fwidth(float2(i.d.w, i.b.w * max(i.d.z, 1.0)));  // skin footprint, taken outside the branches below (gradients need uniform flow)
    float2 dloc = fwidth(i.d.xy);                                 // an eye's footprint, in w
    float dPsi = length(float2(ddx(i.b.w), ddy(i.b.w)));           // a horn's ring phase per px (the rings' own slope)
    if (i.a.x > 6.5) return DropPixel(i);
    if (i.a.x > 5.5) return EyePixel(i, dloc);
    float3 n = normalize(i.n), smoothN = n;
    float kind = i.a.x, wet = i.a.z, tone = i.a.w;
    uint ti = (uint)i.e.w;
    Surf s = LoadSurf((uint)i.a.y);
    float ao = 1.0, spread = 0.0, keyVis = 1.0, thin = 0.0, studio = 0.0;
    float3 pattern = float3(1, 1, 1);
    float3 hornAdd = 0.0, paintCol = 0.0;
    bool paint = false;                                   // a horn's fire-lit underside and rim, added after its keratin is darkened
    bool horn = false;
    float ironSheen = 0.0;   // chain links: how much of the open sky and ground the rubbed metal mirrors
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
            const float dphi = 0.02, cosDphi = 0.99980001, sinDphi = 0.01999867;
            float h0 = 0.0, hs = 0.0;
            if (dorsal > 0.0) PapillaPair(wx, wring, oy, cphi, sphi, dorsal, h0, hs);
            float cpP = cphi * cosDphi - sphi * sinDphi, spP = sphi * cosDphi + cphi * sinDphi;
            float hp = cpP < VentralSmoothCos ? PapillaHeight(wx, wring, oy, cpP, spP) : 0.0;
            tiltS = clamp(0.40 * amp * (hs - h0) / (0.05 * wave), -0.8, 0.8);
            tiltT = clamp(0.40 * amp * (hp - h0) / (dphi * rad), -0.8, 0.8);
            float3 L = normalize(Key.xyz); float ls = dot(L, i.ax), lt = dot(L, i.ar), reach = 0.7 * wave;
            float aL = phi + lt * reach / rad, cpL = cos(aL);
            float hL = cpL < VentralSmoothCos ? PapillaHeight(wx + ls * reach / wave, wring, oy, cpL, sin(aL)) : 0.0;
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
        // forged and weathered iron: hammer marks and pits break up every highlight, and nothing is one even grey
        float2 pit = float2(i.b.x * 5.3 + i.e.y * 0.0131, i.b.y * 3.1 + i.d.y * 2.7);
        float dent = VNoise(pit), grit = VNoise(pit * 3.7 + 11.3), patch_ = VNoise(pit * 0.41 + 5.1);
        n = normalize(n + (ou * (dent - 0.5) + pn * (grit - 0.5)) * 0.34);
        ironSheen = (0.35 + 1.30 * patch_) * (1.0 - rustMask) * (0.55 + 0.9 * cap * max(0.0, outer));
        tone *= 0.82 + 0.26 * patch_ + 0.14 * grit;
        float far = saturate(-i.b.z * 1.6);
        shadeMul = tone * (1.0 - 0.50 * cap * max(0.0, -outer)) * (1.0 - 0.20 * far) * (1.0 + 0.10 * cap * max(0.0, outer) * (1.0 - rustMask));
        shadeAgit = 0.55 * i.c.x; studio = 0.35;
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
        // hemp: each strand is itself twisted from yarns, and each yarn from hairs that catch the light one by one
        float run = i.d.w / max(i.d.z, 1.0);
        float yarn = VNoise(float2(x * 8.0 + run * 2.1, run * 0.30 + float(strand) * 7.3));
        float hair = VNoise(float2(x * 27.0 + run * 9.0, run * 1.7 - x * 3.0));
        n = normalize(n + i.ar * ((yarn - 0.5) * 0.55) + i.ax * ((hair - 0.5) * 0.30));
        shadeMul *= 0.62 + 0.52 * yarn + 0.30 * hair;
        shadeAgit = 0.50 * Fetch(Tubes, ti * 8 + 3).x;
    }
    else if (kind > 3.5 && kind < 4.5)  // ---- horn: keratin of rings, fibres and fissures (HornColor); the row's wet slot is how far it has risen out of the dark ----
    {
        paintCol = HornColor(i, dPsi, tone, ti); paint = true;
        alpha *= wet; wet = 0.0;
    }
    else if (kind > 4.5)  // ---- paint: wet blood, a flattened tube leaning with the paint's unevenness, lit by the key and by the fire below ----
    {
        float uc = -i.ar.z, agit = Fetch(Tubes, ti * 8 + 3).x;  // across the ribbon, -1..1
        float2 t2 = normalize(i.ax.xy), p2 = float2(-t2.y, t2.x);
        // laid on by hand: a thin film, streaked by the brush, pooled in places, with a bead of thicker blood along its torn edge
        float run = i.d.w, off = uc * i.d.z, rim = abs(uc), sd = uc < 0.0 ? 3.7 : 11.3;
        float brush = VNoise(float2(off / 2.6, run / 110.0)), blot = VNoise(float2(off / 17.0 + 5.1, run / 41.0)), torn = VNoise(float2(run / 13.0, sd)) * 0.65 + VNoise(float2(run / 4.5, sd * 2.0)) * 0.35;
        float reach = 0.98 - 0.30 * torn, bead = Smooth((rim - reach + 0.34) / 0.20) * (1.0 - Smooth((rim - reach + 0.10) / 0.10));
        float film = saturate(0.20 + 0.45 * tone + 0.75 * (blot - 0.35) - 0.35 * (brush - 0.5) + 0.35 * bead);
        alpha *= (1.0 - Smooth((rim - reach) / 0.07)) * lerp(0.80, 1.0, film);
        float e2 = 2.0, bx = VNoise(float2((off + e2) / 17.0 + 5.1, run / 41.0)) - blot, by = VNoise(float2(off / 17.0 + 5.1, (run + e2) / 41.0)) - blot;
        float lean = i.b.w * 0.5 + (rim > reach - 0.22 ? sign(uc) * 0.75 * Smooth((rim - reach + 0.22) / 0.20) : 0.0) - bx * 5.0 - (brush - 0.5) * 0.16;
        n = normalize(float3(p2 * lean - t2 * (by * 5.0), 1.0));
        float nz = n.z;
        float3 col = lerp(float3(0.50, 0.030, 0.022), float3(0.17, 0.006, 0.008), film) * (0.62 + 0.55 * saturate(dot(n, Key.xyz)));
        float3 hv = normalize(Key.xyz + float3(0, 0, 1));
        float gloss = pow(saturate(dot(n, hv)), 90.0) * 0.55 + pow(saturate(dot(n, hv)), 14.0) * 0.07;
        col += KeyCol.rgb * float3(1.0, 0.86, 0.80) * gloss * (0.25 + 0.75 * film);
        float below = max(0.0, n.y);
        col += float3(1.00, 0.30, 0.05) * (below * below * 0.55 * (0.55 + 0.45 * agit));
        col += float3(1.00, 0.16, 0.03) * (i.b.x * (0.40 + 0.60 * (1.0 - film)) * 0.6);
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
    if (horn) base = base * base * 1.35;  // the bake is display-space and lifted; a horn is nearly black
    if (shadeMul != 1.0) { base *= shadeMul; base += base * (base * shadeAgit); }
    base += hornAdd;
    if (ironSheen > 0.0)   // metal is what it reflects: a horizon, a sky above it and dim ground below, stronger at grazing angles
    {
        float3 r = 2.0 * n.z * n - float3(0, 0, 1);
        float up = -r.y;
        float3 world = lerp(float3(0.055, 0.042, 0.030), float3(0.16, 0.22, 0.32), smoothstep(-0.25, 0.35, up));
        world += float3(0.55, 0.52, 0.46) * exp(-sq((up - 0.05) / 0.10)) * 0.55 + float3(0.9, 0.92, 0.95) * pow(saturate(dot(r, Key.xyz)), 24.0);
        float f = 0.30 + 0.70 * pow(1.0 - saturate(n.z), 3.0);
        base = ToDisplay(ToLinear(base) + world * f * ironSheen * ao * 0.42);
    }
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

// ---- the liquid layer: ribbons (streams, trails, films, snow banks, filaments), quads (sprites, the air under a stream, splash sheets) and the pool's column strips ----
// Drawn painter's order with no depth, into the picture a region owns; Env.z picks the layer (0: under the streams, 1: over them).

static const uint StripField = 0u, StripSurf = 1024u, StripLux = 2048u, StripQuads = 4096u, StripHeads = 9216u, StripRowAt = 10240u;  // GpuBatch.Strip*

float4 StripAt(uint i) { return Fetch(Strips, i); }
float SNoise(float x, float y) { return VNoise(float2(x, y)) * 2.0 - 1.0; }  // Noise.Value's -1..1: its lattice is not the CPU's, its statistics are
float Soft(float x, float edge) { float x2 = x * x; return lerp(1.0, edge, x2 * x2); }  // CoatDraw.Soft: 1 across the middle, `edge` at the sides
float4 RecolourOf(float g) { return g >= 0.0 ? Fetch(Tubes, (uint)(g + 0.5) * 8u + 4u) : float4(0, 0, 0, 0); }  // a group's colour override

float4 Finish(float4 acc, float group, bool boost)  // premultiplied in; the hue override (with the dye's saturation boost, or without), premultiplied out
{
    float a = saturate(acc.a);
    clip(a - 0.004);
    return float4(Recolour(acc.rgb / a, RecolourOf(group), boost) * a, a);
}

// ribbon: a row pair is four quads, [skirt | left half | right half | skirt]; row layout in GpuBatch.AddRibbonRow
V2P VSRibbon(uint vid : SV_VertexID)
{
    V2P o = (V2P)0; o.pos = Cull();
    if (Shadow.w > 0.5) return o;
    uint cell = vid / 6u, row = cell >> 2, qd = cell & 3u;
    uint rb = StripRowAt + row * 6u;
    float4 a2 = StripAt(rb + 2u), a3 = StripAt(rb + 3u);
    uint id = (uint)(a2.w + 0.5), hb = StripHeads + id * 12u;
    float4 h0 = StripAt(hb), h9 = StripAt(hb + 9u);
    uint row0 = (uint)(h9.x + 0.5), rows = (uint)(h9.y + 0.5);
    bool last = row + 1u >= row0 + rows;
    if (a3.y < 0.5 || (last && h9.z < 0.5)) return o;  // a gap here, or the open end
    uint2 g = Corner(vid % 6u, 0u, qd);                 // g.x: this row or the next, g.y: the column 0..4
    uint rr = g.x == 0u ? row : (last ? row0 : row + 1u), rv = StripRowAt + rr * 6u;
    float4 b0 = StripAt(rv), b1 = StripAt(rv + 1u), b2 = StripAt(rv + 2u), b3 = StripAt(rv + 3u), b4 = StripAt(rv + 4u), b5 = StripAt(rv + 5u);
    float skL = b1.z, skR = b1.z, split = b2.y;
    if (abs(h0.x - 6.0) < 0.5)  // a wound: the lip (a share of the opening, plus a pixel) then a feather; split is where the lip ends in the skirt
    {
        float fe = StripAt(hb + 5u).y, lipL = 0.55 * b1.x + b1.z, lipR = 0.55 * b1.y + b1.z;
        skL = lipL + fe; skR = lipR + fe;
        split = g.y < 2u ? lipL / max(skL, 1e-4) : lipR / max(skR, 1e-4);
    }
    float off = 0.0, xs = 0.0, skirt = 0.0;
    if (g.y == 0u)      { xs = -1.0; off = -(b1.x + skL); skirt = 1.0; }
    else if (g.y == 1u) { xs = -1.0; off = -b1.x; }
    else if (g.y == 3u) { xs = 1.0; off = b1.y; }
    else if (g.y == 4u) { xs = 1.0; off = b1.y + skR; skirt = 1.0; }
    o.pos = ToClip(float3(b0.xy + b0.zw * off, h0.z));
    o.n = float3(b0.zw, b1.w);            // direction across, slope along
    o.a = float4(10, 0, 0, 0);
    o.b = float4(id, 0, 0, 0);
    o.c = float4(b2.z, b3.x, b2.x, split);  // born, froth, opacity, skirt opacity (a wound: where its lip ends)
    o.d = float4(xs, skirt, off, b3.z);   // across (-1..1), skirt (0..1), px across, dark
    o.e = b4; o.ax = b5.xyz;              // a stream's highlight lines, or a glow's two colours
    o.ar = float3(b3.w, 0, 0);            // a stream's glitter gate
    return o;
}

// the wound's palette (Bleeding's BleedColor)
static const float3 BVoid = float3(0.035, 0.000, 0.008), BWallDark = float3(0.15, 0.010, 0.020), BWallLit = float3(0.46, 0.070, 0.070), BLipLit = float3(0.82, 0.33, 0.31), BLipDark = float3(0.42, 0.070, 0.080);
static const float3 BWet = float3(0.42, 0.012, 0.020), BWetHot = float3(0.72, 0.040, 0.050), BSheen = float3(1.00, 0.74, 0.70);

float3 WoundInside(float u, float sD, float sL, float fill, float agit, float sheen, float lightStrength)  // a point in the opening at u (-1..1): dark and deep centrally, lit on the wall facing the light, blood pooled below
{
    float m = abs(u);
    float3 c = lerp(BVoid, BWallDark, pow(m, 1.6));
    if (u * sL < 0.0) c += BWallLit * (0.55 * m * m * lightStrength);
    c = lerp(c, BWallDark * 0.6, 0.6 * smoothstep(0.75, 1.0, m));
    float v = u * sD, blood = Smooth((v - (1.0 - 2.0 * fill)) / 0.8);
    c = lerp(c, lerp(BWet, BWetHot, 0.30 + 0.45 * agit + 0.25 * sheen), 0.92 * blood);
    float band = (v - 0.5) / 0.22;
    return c + BSheen * (0.30 * exp(-band * band) * sheen * blood);
}

float3 WoundLip(float side, float sD, float sL, float fill, float lightStrength)  // a lip: paler on the side the light finds, stained by blood spilling over the lower one
{
    float3 c = lerp((BLipLit + BLipDark) * 0.5, side * sL > 0.0 ? BLipLit : BLipDark, lightStrength);
    return side * sD > 0.0 ? lerp(c, BWet, 0.45 * fill) : c;
}

float4 RibbonPixel(V2P i)
{
    uint hb = StripHeads + (uint)(i.b.x + 0.5) * 12u;
    float4 h0 = StripAt(hb), h1 = StripAt(hb + 1u), h2 = StripAt(hb + 2u), h3 = StripAt(hb + 3u), h4 = StripAt(hb + 4u), h5 = StripAt(hb + 5u), h9 = StripAt(hb + 9u), h10 = StripAt(hb + 10u);
    int style = (int)(h0.x + 0.5);
    float x = i.d.x, skirt = i.d.y, alpha = h0.y, rowA = i.c.z;
    float2 perp = normalize(i.n.xy);
    float cs = sqrt(max(0.0, 1.0 - x * x));
    float4 acc;

    if (style == 0)   // a stream: the liquid lit as a half-cylinder, white water over it, a soft dark halo, then the key and fill highlight lines
    {
        float4 h6 = StripAt(hb + 6u), h7 = StripAt(hb + 7u), h8 = StripAt(hb + 8u);
        float born = i.c.x, gain = i.c.y, seed = h4.y;
        float2 dir = float2(perp.y, -perp.x);
        float3 n = normalize(float3(perp * x - dir * i.n.z, cs) + float3(0, 0, 1e-5));
        float4 lit = LiquidShade(n, h1, h2, h3, h3.w, h4.x);
        float3 col = lit.rgb; float a = lit.a;
        if (gain > 0.01)  // white water: streaks that stretch along the flow, at three scales
        {
            float w = 0.5 + 0.30 * SNoise(x * 2.1 + seed * 0.37, born * 4.0) + 0.22 * SNoise(x * 4.7 - seed * 0.21, born * 11.0) + 0.16 * SNoise(x * 9.3 + seed, born * 27.0);
            float ae = smoothstep(0.38, 0.85, w) * gain;
            col = lerp(col, h5.rgb, ae * 0.85);
            a += (1.0 - a) * ae * 0.70;
            a *= 1.0 - 0.45 * smoothstep(0.82, 0.97, 0.5 + 0.5 * SNoise(x * 3.3 + seed * 0.6, born * 19.0)) * gain;  // gaps in the froth
        }
        if (h5.w > 0.5)
        {
            float sp = smoothstep(0.80, 0.97, 0.5 + 0.5 * SNoise(x * 6.5 + seed * 0.3, born * 33.0 + 3.0)) * i.ar.x * h3.x;
            if (sp > 0.01) { col = lerp(col, h6.rgb, sp * 0.85); a = max(a, 0.55 * sp); }
        }
        a *= rowA;
        col = lerp(col, h7.rgb, skirt); a = lerp(a, i.c.w, skirt);  // the skirt: from the edge's colour to the dark line where the water bends the scene behind it
        acc = float4(col * a * alpha, a * alpha);
        float tk = 1.0 - abs(i.d.z - i.e.x) / max(i.e.y, 1e-3), tf = 1.0 - abs(i.d.z - i.e.w) / max(i.ax.x, 1e-3);
        if (tk > 0.0) Over(acc, h8.rgb, i.e.z * tk * alpha);
        if (tf > 0.0) Over(acc, ToDisplay(float3(0.78, 0.92, 1.0) * 1.2), i.ax.y * tf * alpha);
    }
    else if (style == 6)   // a wound: the opening's colour at x, and beyond its edge the lip (from the opening's colour to the lip's) then a feather
    {
        float sD = i.n.z, sL = i.ar.x, fill = i.c.y, agit = i.d.w, sheen = i.c.x, fade = rowA, ls = h5.x;
        float3 col; float a;
        if (skirt <= 0.0) { col = WoundInside(x, sD, sL, fill, agit, sheen, ls); a = fade; }
        else
        {
            float side = x < 0.0 ? -1.0 : 1.0, split = i.c.w;
            float3 lip = WoundLip(side, sD, sL, fill, ls);
            if (skirt < split) { float t = skirt / max(split, 1e-4); col = lerp(WoundInside(side, sD, sL, fill, agit, sheen, ls), lip, t); a = lerp(fade, 0.85 * fade, t); }
            else { col = lip; a = 0.85 * fade * (1.0 - (skirt - split) / max(1.0 - split, 1e-4)); }
        }
        a *= alpha;
        acc = float4(col * a, a);
    }
    else if (style == 8)   // paint: colour and alpha run from one end of the row to the other, then fade out over the skirt
    {
        float t = saturate(x * 0.5 + 0.5);
        float a = lerp(rowA, i.n.z, t) * alpha * (1.0 - skirt);
        acc = float4(lerp(i.e.xyz, i.ax, t) * a, a);
    }
    else if (style == 7)   // a fibre (a frost crystal): the row's own colour, flat across the body and falling to nothing across the skirt
    {
        float a = rowA * alpha * (skirt > 0.0 ? 1.0 - skirt : 1.0);
        acc = float4(i.e.xyz * a, a);
    }
    else
    {
        float3 n = normalize(float3(perp * x, cs) + float3(0, 0, 1e-5));  // the band's section is a half-cylinder too
        float3 col; float a = rowA * alpha;
        if (style == 1) { float4 lit = LiquidShade(n, h1, h2, h3, h3.w, h4.x); col = lit.rgb * i.d.w; a *= lit.a * Soft(x, h4.z) * (x < 0.0 ? h4.w : 1.0); }
        else if (style == 2) { col = Shade(n, LoadSurf((uint)(h9.w + 0.5)), 1.0, 0.0, 1.0, 0.0, 0.0); a *= Soft(x, h4.z); }
        else if (style == 3) { col = h5.rgb; a *= Soft(x, h4.z); }
        else if (style == 4) { col = h5.rgb; a *= 1.0 - abs(x); }
        else { col = lerp(i.e.xyz, i.ax, x * x); a *= Soft(x, h4.z); }
        acc = float4(col * a, a);
    }
    return Finish(acc, h0.w, h10.x < 0.5);   // a glow or a wound takes the hue but not the saturation boost, as its CPU colours did
}

// quads: one impostor each; record layout in GpuBatch.AddQuad
V2P VSQuad(uint vid : SV_VertexID)
{
    V2P o = (V2P)0; o.pos = Cull();
    if (Shadow.w > 0.5) return o;
    uint q = vid / 6u, qb = StripQuads + q * 8u;
    float4 q0 = StripAt(qb), q1 = StripAt(qb + 1u);
    if (((uint)(q1.x + 0.5) >> 3) != (uint)(Env.z + 0.5)) return o;  // the other layer's
    uint2 g = Corner(vid % 6u, 0u, 0u);
    float2 p = float2(g.y == 0u ? q0.x : q0.z, g.x == 0u ? q0.y : q0.w);
    o.pos = ToClip(float3(p, 0.0));
    o.a = float4(11, 0, 0, 0);
    o.b = float4(q, 0, 0, 0);
    o.d = float4(p, 0, 0);
    return o;
}

float PoolY(float x)  // the surface at x, from the table
{
    float4 f0 = StripAt(0u);
    float u = clamp(x / f0.y, 0.0, f0.x - 1.001); uint k = (uint)u;
    return lerp(StripAt(StripSurf + k).x, StripAt(StripSurf + k + 1u).x, u - (float)k);
}

float4 QuadPixel(V2P i)
{
    uint qb = StripQuads + (uint)(i.b.x + 0.5) * 8u;
    float4 q1 = StripAt(qb + 1u), q2 = StripAt(qb + 2u), q3 = StripAt(qb + 3u), q4 = StripAt(qb + 4u);
    uint kind = (uint)(q1.x + 0.5) & 7u;
    float2 p = i.d.xy;
    float3 col = 0; float a = 0;

    if (kind == 0u)   // a radial gradient: colour at the middle, then at three radii
    {
        float4 q5 = StripAt(qb + 5u), q6 = StripAt(qb + 6u), q7 = StripAt(qb + 7u);
        float d = length(p - q2.xy), r0 = max(q2.z, 1e-3), r1 = max(q2.w, r0 + 1e-3), r2 = max(q3.x, r1 + 1e-3);
        if (d >= r2) discard;
        float4 c = d < r0 ? lerp(q4, q5, d / r0) : d < r1 ? lerp(q5, q6, (d - r0) / (r1 - r0)) : lerp(q6, q7, (d - r1) / (r2 - r1));
        col = c.rgb; a = c.a;
    }
    else if (kind == 1u)   // the air a landing stream drags under: a streaky column that widens, slows and thins with depth
    {
        float reach = q2.w, z = p.y - q2.y;
        if (z <= 0.0 || z >= reach) discard;
        float u = pow(z / reach, 1.0 / 1.2);
        float w = q2.z * (0.8 + 0.9 * u), cx = q2.x + q3.x * reach * 0.5 * (1.0 - exp(-u * 2.5)), qq = (p.x - cx) / w;
        if (abs(qq) >= 1.0) discard;
        float fade = exp(-1.9 * u) * (1.0 - u) * Smooth(z / (3.0 * q3.w));
        float streak = 0.55 + 0.45 * SNoise(qq * 2.6 + q3.z * 0.37, z / (16.0 * q3.w) - q4.w * 1.5);  // bubbles stream down the column
        col = q4.rgb; a = q3.y * fade * pow(1.0 - qq * qq, 1.3) * streak;
    }
    else   // a splash sheet either side of a landing stream: tallest against it, lower and raggeder further out
    {
        float x0 = q2.x, halfW = q2.y, reach = q2.z, height = q2.w, seed = q3.x, px = q3.z;
        float dxp = p.x - x0, side = dxp < 0.0 ? -1.0 : 1.0, ad = abs(dxp) - halfW;
        if (ad < 0.0 || ad > reach) discard;
        float cf = min(ad / reach * 6.0, 5.999); float c0 = floor(cf), fr = cf - c0;
        float yb = 0, h = 0;
        [unroll] for (int k = 0; k < 2; k++)
        {
            float c = c0 + (float)k, u = c / 6.0;
            float yk = PoolY(x0 + side * (halfW + reach * u));
            float hk = height * pow(1.0 - u, 0.9) * (0.75 + 0.25 * SNoise(seed * 0.1 + c * 1.7 + side * 5.0, q4.w * 5.0));
            float wk = k == 0 ? 1.0 - fr : fr;
            yb += yk * wk; h += hk * wk;
        }
        float yA = yb - h - 1.6 * px, yB = yb - h, yC = yb - 0.55 * h, yD = yb + px;
        if (p.y < yA || p.y > yD) discard;
        a = p.y < yB ? lerp(0.0, 0.70, (p.y - yA) / max(yB - yA, 1e-3)) : p.y < yC ? lerp(0.70, 0.30, (p.y - yB) / max(yC - yB, 1e-3)) : lerp(0.30, 0.10, (p.y - yC) / max(yD - yC, 1e-3));
        a *= q3.y; col = q4.rgb;
    }
    return Finish(float4(col * a, a), q1.y, true);
}

// pool: one quad per pair of columns. Layer 0 is what lies under the streams (body, light shafts), layer 1 what lies over them (the waterline, foam).
V2P VSStrip(uint vid : SV_VertexID)
{
    V2P o = (V2P)0; o.pos = Cull();
    if (Shadow.w > 0.5) return o;
    float4 f0 = StripAt(0u), f1 = StripAt(1u);
    uint n = (uint)(f0.x + 0.5), col = vid / 6u;
    if (col + 1u >= n) return o;
    float dx = f0.y, H = f0.z, px = f0.w, time = f1.x;
    bool over = Env.z > 0.5;
    if (over && StripAt(StripField + 11u).x < 0.5) return o;  // no waterline yet: the pool is empty
    uint2 g = Corner(vid % 6u, 0u, 0u);
    float4 s0 = StripAt(StripSurf + col), s1 = StripAt(StripSurf + col + 1u), sj = g.y == 0u ? s0 : s1;
    float top = over ? min(s0.x, s1.x) - 14.0 * px : min(s0.x, s1.x), bot = over ? max(s0.x, s1.x) + 22.0 * px : H;
    float x = (float)(col + g.y) * dx, y = g.x == 0u ? top : bot;
    o.pos = ToClip(float3(x, y, 0.0));
    o.a = float4(over ? 13 : 12, 0, 0, 0);
    o.d = float4(x, y, 0, 0);
    o.c = float4(0, 0, 0, sj.x);   // the surface's y here
    if (over)   // the waterline's look at this column: line colour and opacity, the band under it, and the foam's thickness and opacity
    {
        float4 f7 = StripAt(StripField + 7u), f8 = StripAt(StripField + 8u), f9 = StripAt(StripField + 9u), f10 = StripAt(StripField + 10u);
        float s = sj.y + 0.14 * SNoise(x * 0.55 / px, time * 2.6);  // ripples too fine for the mesh still sparkle
        float glint = exp(-sq((s + 0.30) / 0.20)) + 0.10;
        float lit = clamp(1.0 - f9.w * s - 0.5, 0.0, 1.2);  // a face turned to the light is brighter
        float broken = 0.55 + 0.45 * smoothstep(-0.2, 0.7, SNoise(x * 0.03 / px, time * 0.35));
        float fade = Smooth((H - sj.x) / (30.0 * px)), sheen = f7.w;
        o.b = float4(lerp(f7.rgb, f8.rgb, min(1.0, glint * sheen)), clamp(0.26 + 0.50 * glint * sheen + 0.18 * lit, 0.0, 0.95));
        float th = 0.0, aF = 0.0;
        if (f10.w > 0.5 && sj.z >= 0.02)
        {
            float cell = 0.5 + 0.35 * SNoise(x * 0.035 / px, time * 0.6) + 0.15 * SNoise(x * 0.09 / px, time * 1.3);
            float body = smoothstep(0.04, 0.95, min(sj.z, 1.4) * (0.45 + 0.8 * cell));
            th = (1.4 + 9.0 * body) * px; aF = body * 0.78;
        }
        o.c = float4((0.10 + 0.22 * sheen * lit) * f8.w * broken * fade, th, aF, sj.x);
    }
    return o;
}

float LuxAt(uint plane, float c, float cols)  // the traced light at a (fractional) column of a plane, 1 = the plain key light
{
    float u = clamp(c, 0.0, cols - 1.001); uint k = (uint)u; float fr = u - (float)k;
    uint b = StripLux + (plane >> 2) * 1024u + k, lane = plane & 3u;
    return lerp(StripAt(b)[lane], StripAt(b + 1u)[lane], fr);
}

float4 PoolBody(V2P i)   // layer 0: the water, tinted toward the deep colour as the light is absorbed, with the light shafts the waves focus
{
    float4 f0 = StripAt(0u), f1 = StripAt(1u), f2 = StripAt(2u), f3 = StripAt(3u), f4 = StripAt(4u), f5 = StripAt(5u), f6 = StripAt(6u);
    float x = i.d.x, y = i.d.y, y0 = i.c.w, H = f0.z, px = f0.w, reach = f4.x;
    if (y < y0) discard;
    float z = 1.0 - exp(-(y - y0) / reach), fade = Smooth((H - y0) / (7.0 * px));
    float4 acc;
    { float a = lerp(f2.w, f3.w, z) * fade; acc = float4(lerp(f2.rgb, f3.rgb, z) * a, a); }

    if (f4.y > 0.0)   // shafts: the key light traced through the real surface to eight depth slices; each slice is drawn on the line from the surface (t 0) to the floor (t 1)
    {
        float level = f1.y, dx = f0.y, tilt = f4.z, ext = f4.w, cols = f5.w;
        float t = saturate((y - y0) / max(H - y0, 1e-3)), pf = 7.0 * pow(t, 1.0 / 1.35);
        uint pj = min((uint)pf, 6u); float fr = pf - (float)pj;
        float3 rgb = 0; float a = 0;
        [unroll] for (int k = 0; k < 2; k++)
        {
            uint pl = pj + (uint)k;
            float d = level * pow((float)pl / 7.0, 1.35);
            float lux = LuxAt(pl, (x - d * tilt) / dx + ext, cols);
            float strength = f4.y * exp(-d / (0.9 * reach)) * Smooth(d / (4.0 * px));
            float over = min(max(lux - 1.0, 0.0), 2.5);
            float lift = min(0.32, strength * 0.42 * over / (1.0 + 0.3 * over)), dim = strength * 0.30 * min(max(1.0 - lux, 0.0), 1.0);
            float3 c = lift >= dim ? f5.rgb : f6.rgb; float ca = lift >= dim ? lift : dim;
            float w = k == 0 ? 1.0 - fr : fr;
            rgb += c * w; a += ca * w;
        }
        Over(acc, rgb, a);
    }
    return Finish(acc, f6.w, true);
}

float4 PoolSurface(V2P i)   // layer 1: the waterline (the meniscus, and the silvery band under it) and the foam on it
{
    float4 f0 = StripAt(0u), f9 = StripAt(9u), f10 = StripAt(10u), f6 = StripAt(6u);
    float y = i.d.y, y0 = i.c.w, px = f0.w, dy = (y - y0) / px;
    float3 lc = i.b.rgb, under = f9.rgb, mid = lerp(lc, under, 0.5);
    float aLine = i.b.w, aBand = i.c.x;
    float4 acc = 0;
    if (dy > -3.2 && dy < 14.0)
    {
        float3 c; float a;
        if (dy < -0.5)     { c = lc; a = aLine * (dy + 3.2) / 2.7; }
        else if (dy < 1.0) { float t = (dy + 0.5) / 1.5; c = lerp(lc, mid, t); a = lerp(aLine, aLine * 0.75, t); }
        else if (dy < 2.6) { float t = (dy - 1.0) / 1.6; c = lerp(mid, under, t); a = lerp(aLine * 0.75, aBand, t); }
        else if (dy < 6.5) { float t = (dy - 2.6) / 3.9; c = under; a = lerp(aBand, aBand * 0.45, t); }
        else               { float t = (dy - 6.5) / 7.5; c = under; a = lerp(aBand * 0.45, 0.0, t); }
        a *= StripAt(1u).w;
        acc = float4(c * a, a);
    }
    float th = i.c.y, aF = i.c.z;
    if (th > 0.0)   // foam: ragged patches that sit on the surface and thin out below it
    {
        float u = (y - y0) / th;
        if (u > -1.0 && u < 2.0)
        {
            float a, k = 1.0;
            if (u < -0.55)     a = 0.85 * aF * (u + 1.0) / 0.45;
            else if (u < 0.15) a = lerp(0.85 * aF, aF, (u + 0.55) / 0.70);
            else if (u < 1.10) { float t = (u - 0.15) / 0.95; a = lerp(aF, 0.25 * aF, t); k = lerp(1.0, 0.85, t); }
            else               { a = lerp(0.25 * aF, 0.0, (u - 1.10) / 0.90); k = 0.85; }
            Over(acc, f10.rgb * k, a * StripAt(1u).w);
        }
    }
    return Finish(acc, f6.w, true);
}

float4 PSLiquid(V2P i) : SV_Target
{
    uint k = (uint)(i.a.x + 0.5);
    if (k == 10u) return RibbonPixel(i);
    if (k == 11u) return QuadPixel(i);
    if (k == 12u) return PoolBody(i);   // real branches: ?: runs both sides, and each side may discard
    return PoolSurface(i);
}

// ---- fog tiles: 8x8 atlas of 96x96 non-MSAA curl-advected atmospheric billow sprites ----

#define FOG_TILE_PX     96.0
#define FOG_ATLAS_COLS  8.0
#define FOG_ATLAS_PX    768.0
#define FOG_TILE_PAD    2.0
#define FOG_TILE_FLOATS 7u
#define FOG_PAL_BASE    512u

struct FogV2P
{
    float4 pos                : SV_Position;
    float2 s                  : TEXCOORD0;
    nointerpolation uint slot : TEXCOORD1;
};

static const float2 FogGrad16[16] =
{
    float2( 1.0000000,  0.0000000), float2( 0.9238795,  0.3826834),
    float2( 0.7071068,  0.7071068), float2( 0.3826834,  0.9238795),
    float2( 0.0000000,  1.0000000), float2(-0.3826834,  0.9238795),
    float2(-0.7071068,  0.7071068), float2(-0.9238795,  0.3826834),
    float2(-1.0000000,  0.0000000), float2(-0.9238795, -0.3826834),
    float2(-0.7071068, -0.7071068), float2(-0.3826834, -0.9238795),
    float2( 0.0000000, -1.0000000), float2( 0.3826834, -0.9238795),
    float2( 0.7071068, -0.7071068), float2( 0.9238795, -0.3826834),
};

float FogSmoothRange(float e0, float e1, float x) { return Smooth((x - e0) / max(e1 - e0, 1e-5)); }

uint FogHash(uint h)
{
    h ^= h >> 16; h *= 0x7feb352du;
    h ^= h >> 15; h *= 0x846ca68bu;
    h ^= h >> 16;
    return h;
}

float2 FogG2(int x, int y) { return FogGrad16[FogHash(Lattice(x, y)) & 15u]; }

// 2D simplex noise returning (value in ~[-1, 1], d/dx, d/dy); 100.0 normalizes the (0.5 - r^2)^4 kernel with unit gradients.
float3 FogSimplexGrad(float2 p)
{
    const float K1 = 0.366025404;
    const float K2 = 0.211324865;
    float2 i = floor(p + (p.x + p.y) * K1);
    float2 a = p - i + (i.x + i.y) * K2;
    float m = step(a.y, a.x);
    float2 o = float2(m, 1.0 - m);
    float2 b = a - o + K2;
    float2 c = a - 1.0 + 2.0 * K2;

    float3 h = max(0.5 - float3(dot(a, a), dot(b, b), dot(c, c)), 0.0);
    float3 h2 = h * h;
    float3 h3 = h2 * h;
    float3 h4 = h2 * h2;

    int ix = (int)i.x, iy = (int)i.y;
    int ox = (int)o.x, oy = (int)o.y;
    float2 g0 = FogG2(ix, iy);
    float2 g1 = FogG2(ix + ox, iy + oy);
    float2 g2 = FogG2(ix + 1, iy + 1);

    float3 d = float3(dot(a, g0), dot(b, g1), dot(c, g2));
    float val = dot(h4, d);
    float2 grad = h4.x * g0 - 8.0 * h3.x * d.x * a
                + h4.y * g1 - 8.0 * h3.y * d.y * b
                + h4.z * g2 - 8.0 * h3.z * d.z * c;
    return float3(val, grad) * 100.0;
}

float FogSimplexVal(float2 p)
{
    const float K1 = 0.366025404;
    const float K2 = 0.211324865;
    float2 i = floor(p + (p.x + p.y) * K1);
    float2 a = p - i + (i.x + i.y) * K2;
    float m = step(a.y, a.x);
    float2 o = float2(m, 1.0 - m);
    float2 b = a - o + K2;
    float2 c = a - 1.0 + 2.0 * K2;

    float3 h = max(0.5 - float3(dot(a, a), dot(b, b), dot(c, c)), 0.0);
    float3 h2 = h * h;
    float3 h4 = h2 * h2;

    int ix = (int)i.x, iy = (int)i.y;
    int ox = (int)o.x, oy = (int)o.y;
    float3 d = float3(dot(a, FogG2(ix, iy)), dot(b, FogG2(ix + ox, iy + oy)), dot(c, FogG2(ix + 1, iy + 1)));
    return dot(h4, d) * 100.0;
}

// Softly compressed divergence-free 2D curl from an analytic simplex gradient.
float2 FogSoftCurl(float2 g)
{
    float2 c = float2(g.y, -g.x);
    return c / (3.2 + 0.45 * length(c));
}

float3 FogTintable(float3 c)
{
    float mx = max(c.r, max(c.g, c.b)), cap = mx * 0.84;
    if (c.r <= c.g && c.r <= c.b) c.r = min(c.r, cap);
    else if (c.g <= c.b) c.g = min(c.g, cap);
    else c.b = min(c.b, cap);
    return c;
}

float3 FogRamp(uint pal, float t)
{
    t = saturate(t);
    uint b = FOG_PAL_BASE + pal * 4u;
    float4 s0 = Fetch(FogData, b), s1 = Fetch(FogData, b + 1u), s2 = Fetch(FogData, b + 2u), s3 = Fetch(FogData, b + 3u);
    if (t <= s1.w) return lerp(s0.rgb, s1.rgb, saturate((t - s0.w) / max(s1.w - s0.w, 1e-5)));
    if (t <= s2.w) return lerp(s1.rgb, s2.rgb, saturate((t - s1.w) / max(s2.w - s1.w, 1e-5)));
    return lerp(s2.rgb, s3.rgb, saturate((t - s2.w) / max(s3.w - s2.w, 1e-5)));
}

FogV2P VSFog(uint vid : SV_VertexID)
{
    FogV2P o = (FogV2P)0;
    o.pos = Cull();
    uint slot = vid / 6u, lv = vid % 6u;
    if (slot >= 64u) return o;
    uint col = slot & 7u, row = slot >> 3u;
    uint2 g = Corner(lv, 0u, 0u);
    float gx = (float)g.x, gy = (float)g.y;
    float4 t3 = Fetch(FogData, slot * FOG_TILE_FLOATS + 3u);
    float4 patch = Fetch(FogData, slot * FOG_TILE_FLOATS + 6u);  // parent field bounds: u0, v0, u1, v1
    float2 px = float2((float)col * FOG_TILE_PX + gx * FOG_TILE_PX, (float)row * FOG_TILE_PX + gy * FOG_TILE_PX);
    o.pos = float4(px.x * (2.0 / FOG_ATLAS_PX) - 1.0, 1.0 - px.y * (2.0 / FOG_ATLAS_PX), 0.0, 1.0);

    // AddImageQuad samples only the tile interior [pad, tile-pad]. Map that region exactly to the
    // requested parent-field subrange; the two-pixel border extrapolates the same continuous field
    // so bilinear filtering cannot expose seams between adjacent patches.
    float2 interior = (float2(gx, gy) * FOG_TILE_PX - FOG_TILE_PAD) / (FOG_TILE_PX - 2.0 * FOG_TILE_PAD);
    o.s = lerp(patch.xy, patch.zw, interior) * t3.y;
    o.slot = slot;
    return o;
}

float4 PSFog(FogV2P i) : SV_Target
{
    uint base = i.slot * FOG_TILE_FLOATS;
    float4 t0 = Fetch(FogData, base + 0u);  // ox, oy, freq, seedPhase
    float4 t1 = Fetch(FogData, base + 1u);  // upx, upy, lx, ly
    float4 t2 = Fetch(FogData, base + 2u);  // side, squash, age, alphaScale
    float4 t3 = Fetch(FogData, base + 3u);  // time, ext, irregular, quadPx
    float4 t4 = Fetch(FogData, base + 4u);  // palette, styleId, parentFirstSlot, subdivisionGrid
    float4 ov = Fetch(FogData, base + 5u);  // recolour (hue, sat, valuePower, valueScale)

    float2 oxoy = t0.xy;
    float freq = t0.z;
    float seedPh = t0.w;
    float2 up = t1.xy / max(length(t1.xy), 1e-5);
    float2 right = float2(-up.y, up.x);
    float2 lLocal = t1.zw;
    float side = t2.x;
    float squash = max(t2.y, 0.01);
    float alphaScale = t2.w;
    float time = t3.x;
    float ext = t3.y;
    float irregular = t3.z;
    uint pal = (uint)(t4.x + 0.5);
    bool isCharm = t4.y > 0.5;

    float2 s = i.s;
    float2 sPhys = float2(s.x, s.y * squash);
    float hCoord = dot(sPhys, right);
    float vCoord = dot(sPhys, up);
    float hShifted = isCharm ? hCoord + sin(vCoord * 2.1 + seedPh - time * 0.14) * 0.14 : hCoord;

    float2 anisoM = isCharm ? float2(1.48, 0.64) : float2(0.72, 1.44);
    float macroScale = (isCharm ? 0.92 : 0.88) * freq;
    float midScale = (isCharm ? 1.90 : 1.78) * freq;
    float wispScale = (isCharm ? 3.60 : 3.10) * freq;

    float2 tMacro = isCharm
        ? float2(0.018 * sin(seedPh), -0.052) * time
        : float2(0.026 * cos(seedPh) + 0.012, 0.006 * sin(seedPh)) * time;
    float2 tMid = isCharm
        ? float2(0.014 * sin(seedPh * 1.7), -0.098) * time
        : float2(0.038 * cos(seedPh * 1.3), -0.010) * time;
    float2 tWisp = isCharm
        ? float2(0.022 * cos(seedPh * 2.3), -0.155) * time
        : float2(0.050, 0.014 * sin(seedPh * 2.1)) * time;

    float2 lv = float2(dot(lLocal, right), dot(lLocal, up)) * anisoM;
    float2 lAniso = lv / max(length(lv), 1e-5);

    float2 flow = float2(hShifted, vCoord) * anisoM;
    float2 pMacro = flow * macroScale + oxoy + tMacro;
    float3 g1 = FogSimplexGrad(pMacro);
    float2 curl1 = FogSoftCurl(g1.yz);

    float warp1 = isCharm ? 0.72 : 0.50;
    float riseFan = isCharm ? FogSmoothRange(-0.75, 0.90, vCoord) * 0.28 : 0.0;
    float2 pMid = flow * midScale + oxoy * 1.37 + tMid + curl1 * (warp1 + riseFan);
    float3 g2 = FogSimplexGrad(pMid);
    float2 curl2 = FogSoftCurl(g2.yz);

    float warp2 = isCharm ? 0.48 : 0.30;
    float2 pWisp = flow * wispScale + oxoy * 2.13 + tWisp + curl1 * (warp1 * 0.65) + curl2 * (warp2 + riseFan * 0.5);
    float2 fw = fwidth(pWisp);
    float wispAa = FogSmoothRange(0.85, 2.4, max(fw.x, fw.y));
    float wispFade = 1.0 - 0.65 * wispAa;
    float3 g3 = FogSimplexGrad(pWisp);

    // Cohesive tile-aligned envelope warp (curl vectors mapped from (right, up) into tile-local coords).
    float2 curlScreen = right * curl1.x + up * curl1.y;
    float2 curl2Screen = right * curl2.x + up * curl2.y;
    float2 envWarp = (curlScreen * 0.26 + curl2Screen * (isCharm ? 0.12 : 0.10)) * (0.75 + 0.55 * irregular);
    envWarp.y /= max(squash, 0.35);
    float2 u = s + envWarp;
    float rEnv = length(u);

    float guard = 1.0 - FogSmoothRange(ext - 0.20, ext - 0.01, max(abs(s.x), abs(s.y)));
    float env = (1.0 - FogSmoothRange(isCharm ? 0.24 : 0.22, isCharm ? 1.07 : 1.08, rEnv)) * guard;

    float dMacro = FogSmoothRange(-0.55, 0.65, g1.x);
    float dMid = FogSmoothRange(-0.55, 0.65, g2.x);
    float dWisp = FogSmoothRange(-0.55, 0.65, g3.x);
    float wispRibbon = pow(max(1.0 - abs(g3.x), 1e-6), 1.5) * wispFade;
    float midRibbon = pow(max(1.0 - abs(g2.x), 1e-6), 1.25);

    float edgeBand = FogSmoothRange(0.24, 0.98, rEnv);
    float rawD;
    float wispAdd;
    if (isCharm)
    {
        float body = 0.58 * dMacro + 0.28 * dMid + 0.14 * dWisp * wispFade;
        float curlVeil = (0.55 * midRibbon + 0.45 * wispRibbon) * (0.45 + 0.55 * FogSmoothRange(0.24, 0.88, dMacro + 0.20));
        rawD = FogSmoothRange(0.08, 0.85, body + 0.24 * curlVeil)
             * (1.0 - edgeBand * (0.50 - 0.44 * curlVeil))
             * lerp(0.62, 1.0, FogSmoothRange(0.16, 0.80, dMacro * 0.72 + midRibbon * 0.28));
        wispAdd = curlVeil;
    }
    else
    {
        float body = 0.60 * dMacro + 0.28 * dMid + 0.12 * dWisp * wispFade;
        float mistWisp = (0.48 * dWisp + 0.52 * wispRibbon) * wispFade;
        rawD = FogSmoothRange(0.14, 0.84, body + 0.10 * mistWisp)
             * (1.0 - edgeBand * (0.54 - 0.42 * mistWisp));
        wispAdd = mistWisp;
    }

    float dMacroL = dot(g1.yz, lAniso);
    float dMidL = dot(g2.yz, lAniso);
    float shStep = isCharm ? 0.56 : 0.64;
    float shK = isCharm ? 2.10 : 1.85;
    float shMacro = FogSimplexVal(pMacro + lAniso * shStep);
    float occ = max(0.0, (shMacro - g1.x) * 1.45) + max(0.0, -dMidL) * 0.24 + max(0.0, rawD - 0.22) * 0.30 * (1.0 - max(0.0, dMacroL));
    float shadowVis = exp(-occ * shK);

    float od = rawD * env * (isCharm ? 1.65 : 1.75);
    float trans = exp(-od * (isCharm ? 1.06 : 1.15));
    float thick = (1.0 - trans) * guard;
    float powder = 1.0 - exp(-od * (isCharm ? 2.45 : 2.05));

    float macroPos = dot(u, lLocal);
    float lightGrad = saturate(0.5 + 0.40 * dMacroL + 0.24 * dMidL);
    float edgeScatter = thick * exp(-od * (isCharm ? 0.68 : 0.78)) * (0.35 + 0.65 * saturate(0.5 + 0.5 * macroPos));

    float lit;
    if (isCharm)
    {
        lit = saturate(0.08 + 0.74 * shadowVis * lerp(1.0, 0.40 + 0.90 * powder, 0.52) * (0.32 + 0.68 * lightGrad)
                       + 0.36 * edgeScatter + 0.18 * side * macroPos + 0.16 * wispAdd * (0.28 + 0.72 * shadowVis));
    }
    else
    {
        lit = saturate(0.08 + 0.72 * shadowVis * lerp(1.0, 0.46 + 0.78 * powder, 0.44) * (0.36 + 0.64 * lightGrad)
                       + 0.35 * edgeScatter + 0.16 * side * macroPos + 0.08 * wispAdd * shadowVis);
    }

    float3 col = FogRamp(pal, lit * (0.72 + 0.28 * saturate(thick * 1.8)));
    if (ov.w > 0.0)
    {
        col = Recolour(FogTintable(max(col, float3(1e-4, 1e-4, 1e-4))), ov, false);
    }
    else if (isCharm)
    {
        float peach = clamp(FogSmoothRange(0.60, 0.98, lit) * 0.42 + max(0.0, 1.0 - rawD * 1.35) * 0.14 * saturate(0.5 + 0.5 * macroPos), 0.0, 0.44);
        col = lerp(col, float3(1.00, 0.86, 0.72), peach);
        float plum = clamp((1.0 - lit) * (1.0 - lit) * 0.34, 0.0, 0.26);
        col = lerp(col, float3(0.36, 0.08, 0.28), plum);
    }
    else
    {
        float pearl = FogSmoothRange(0.58, 0.98, lit) * 0.30;
        col = lerp(col, float3(0.97, 0.97, 1.00), pearl);
        float slate = clamp((1.0 - lit) * (1.0 - lit) * 0.38, 0.0, 0.30);
        col = lerp(col, float3(0.34, 0.37, 0.54), slate);
    }

    return float4(col, saturate(alphaScale * thick));
}

// ---- volumetric fog (Amnesia, Charm, Frost): one slab marched through world-space noise, clipped by the game's depth. Entry point PSFogVol (with VSFull) into its own target; straight alpha for ImGui. ----
// World space, yalms, y up. Depth is reversed-Z (larger = nearer) as the game's is; the camera comes from the inverse view-projection (clip = p * VP, so p = clip * inverse).

cbuffer FogVol : register(b3)
{
    float4 FvTarget;                          // w, h, 1/w, 1/h of the fog target
    float4 FvEye;                             // eye xyz, time
    float4 FvRight, FvUp, FvFwd;              // view axes xyz; w of each: depth on (1), depth width, depth height
    float4 FvInv0, FvInv1, FvInv2, FvInv3;    // rows of the inverse view-projection
    float4 FvSlab0;                           // near, far (yalms of view depth), steps, style
    float4 FvSlab1;                           // intensity, sigma per yalm, cover, how far the clearing closes with distance
    float4 FvSlab2;                           // wind xyz (yalms/s), seed
    float4 FvSlab3;                           // envelope in, out, beat, rise (yalms/s)
    float4 FvShadow, FvMid, FvLit, FvPeak;    // palette rgb; w of each: the spiral's strength, arms (signed), winding, turn
    float4 FvRecolour;                        // hue, saturation, valuePower, valueScale (0 = none)
    float4 FvKey;                             // key light, world, toward the light: xyz
    float4 FvScreen;                          // w, h, 1/w, 1/h of the screen
    float4 FvTravel;                          // how far the fog has been carried, world xyz
};
Texture3D<float4> FogNoise : register(t8);
Texture2D<float>  FogDepth : register(t9);
SamplerState      FogSamp  : register(s0);

float3 FvUnproject(float2 ndc, float z)
{
    float4 h = ndc.x * FvInv0 + ndc.y * FvInv1 + z * FvInv2 + FvInv3;
    return h.xyz / h.w;
}

// density 0..1 at a world point; `low` skips the fine erosion (the light's probe only needs the body)
float FvDensity(float3 p, float3 adv, float cover, float seed, float style, float low)
{
    float3 q = (p + adv) * float3(0.105, lerp(0.24, 0.075, style), 0.105) + seed;   // style 0 strata (squashed in y), style 1 tall curls
    float4 w = FogNoise.SampleLevel(FogSamp, q * 0.43 + 0.31, 0.0);                  // the warp
    q += (w.rgb - 0.5) * float3(0.55, 0.28 + 0.30 * style, 0.55);
    float4 n = FogNoise.SampleLevel(FogSamp, q, 0.0);
    float body = 0.62 * n.r + 0.38 * n.g;
    float d = saturate((body - (1.0 - cover)) * 1.7);
    if (low < 0.5 && d > 0.002)
    {
        float4 m = FogNoise.SampleLevel(FogSamp, q * 2.3 + w.a, 0.0);
        d = saturate(d - (1.0 - (0.55 * m.g + 0.45 * m.b)) * (0.20 + 0.12 * style) * (1.0 - 0.5 * d));
    }
    return d;
}

// marbled light and dark folded through the rose fog: a smooth field, pulled about twice by itself, then banded. Taken once a slab, where the slab's middle lies in
// the world, so the bands stay crisp and each slab's swirls slide past the next one's as the camera moves; far slabs swirl broader.
float FvMarble(float3 p, float3 adv, float seed, float time, float dist)
{
    float3 q = (p + adv * 0.8) * float3(1.0, 0.62, 1.0) * 0.150 * pow(3.0 / max(dist, 1.0), 0.75) + seed * 1.3;
    float a = FogNoise.SampleLevel(FogSamp, q + float3(0.0, time * 0.006, 0.0), 0.0).a, b = FogNoise.SampleLevel(FogSamp, q.zxy + 0.37, 0.0).a;
    q += float3(a - 0.5, (b - 0.5) * 0.7, b - a) * 0.62;
    float c = FogNoise.SampleLevel(FogSamp, q.yzx * 1.25 + 0.61, 0.0).a, d = FogNoise.SampleLevel(FogSamp, q * 1.25 + 0.13, 0.0).a;
    q += float3(d - 0.5, (c - 0.5) * 0.7, c - d) * 0.34;
    float n = FogNoise.SampleLevel(FogSamp, q * 0.9 + 0.77, 0.0).a;
    return 0.5 + 0.5 * sin(TAU * (n * 2.2 + a * 0.8));
}

float FvHG(float c, float g) { float g2 = g * g; return (1.0 - g2) / (4.0 * PI * pow(max(1.0 + g2 - 2.0 * g * c, 1e-3), 1.5)); }

float3 FvRamp(float t)
{
    t = saturate(t);
    if (t < 0.40) return lerp(FvShadow.rgb, FvMid.rgb, t / 0.40);
    if (t < 0.75) return lerp(FvMid.rgb, FvLit.rgb, (t - 0.40) / 0.35);
    return lerp(FvLit.rgb, FvPeak.rgb, (t - 0.75) / 0.25);
}

float4 PSFogVol(float4 sp : SV_Position) : SV_Target
{
    float2 uv = sp.xy * FvTarget.zw;
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float3 eye = FvEye.xyz, fwd = FvFwd.xyz;
    float3 dir = normalize(FvUnproject(ndc, 0.5) - eye);
    float cz = max(dot(dir, fwd), 0.2);
    float time = FvEye.w, style = FvSlab0.w, intensity = FvSlab1.x, sigma = FvSlab1.y, cover = FvSlab1.z, closing = FvSlab1.w;
    float near = FvSlab0.x, far = FvSlab0.y;

    float t0 = near / cz, t1 = far / cz, tEnd = t1;
    if (FvRight.w > 0.5)   // the nearest of 2x2 depth texels: fog never spills over what stands in front of it
    {
        int2 dsz = int2(FvUp.w, FvFwd.w), dp = clamp(int2(uv * float2(dsz)), int2(0, 0), dsz - 1);
        float zd = max(max(FogDepth.Load(int3(dp, 0)), FogDepth.Load(int3(min(dp + int2(1, 0), dsz - 1), 0))),
                       max(FogDepth.Load(int3(min(dp + int2(0, 1), dsz - 1), 0)), FogDepth.Load(int3(min(dp + int2(1, 1), dsz - 1), 0))));
        if (zd > 1e-6) tEnd = min(tEnd, dot(FvUnproject(ndc, zd) - eye, dir));
    }
    if (tEnd <= t0) return float4(0, 0, 0, 0);

    float aspect = FvScreen.x * FvScreen.w;
    float rs = length(float2(ndc.x * aspect, ndc.y));
    float time0 = FvEye.w * 0.018 + FvSlab2.w;                     // the clearing's edge is ragged and slowly changes: tongues of fog reach into it, never a round hole
    float rag = FogNoise.SampleLevel(FogSamp, float3(ndc.x * aspect * 0.34, ndc.y * 0.34, time0), 0.0).r - 0.5;
    float fine = FogNoise.SampleLevel(FogSamp, float3(ndc.x * aspect * 0.95 + 0.37, ndc.y * 0.95, time0 * 1.7), 0.0).a - 0.5;
    float env = smoothstep(FvSlab3.x, FvSlab3.y, rs + rag * 1.5 + fine * 0.55);   // thin in the middle so you can still see, banked toward the edges
    // the spiral: arms wound about the middle of the view and twisted a little with distance, so they stand in the fog and pass behind what is nearer
    float spiral = FvShadow.w, spin = 0.0, eye_ = 0.0;
    if (spiral > 0.001)
    {
        spin = FvMid.w * atan2(ndc.y, ndc.x * aspect) + FvLit.w * log(rs + 0.10) - FvPeak.w + (fine + rag) * 0.60;
        eye_ = smoothstep(0.03, 0.24, rs);
    }
    if (env < 0.003 && spiral * eye_ < 0.003 && closing < 0.003) return float4(0, 0, 0, 0);

    float3 adv = -(FvSlab2.xyz * time + FvTravel.xyz) - float3(0, FvSlab3.w * time, 0);
    float seed = FvSlab2.w, steps = clamp(FvSlab0.z, 4.0, 28.0);
    float3 Lw = normalize(FvKey.xyz);
    float cosT = dot(dir, Lw);
    float phase = 0.35 + 1.9 * FvHG(cosT, 0.55) + 0.9 * FvHG(cosT, -0.25);   // forward scatter toward the light, a little back
    float dt = (tEnd - t0) / steps;
    float t = t0 + dt * (0.5 + 0.5 * (frac(52.9829189 * frac(dot(sp.xy, float2(0.06711056, 0.00583715)))) - 0.5));   // half a step of dither: enough against banding, little grain
    float sig = sigma * (1.0 + 0.20 * FvSlab3.z);
    float marble = 0.55, folds = 1.0;
    if (style > 0.5)
    {
        float mid = lerp(near, far, 0.45);
        marble = smoothstep(-0.12, 1.08, FvMarble(eye + dir * mid, adv, seed, time, mid));
        folds = 0.36 + 0.95 * marble;      // the dark folds are thin: the world shows through them
    }
    float T = 1.0; float3 C = 0;
    [loop] for (int i = 0; i < 28; i++)
    {
        if ((float)i >= steps || T < 0.03) break;
        float3 p = eye + dir * t;
        float vz = t * cz, slabW = smoothstep(near, near + 0.18 * (far - near), vz) * (1.0 - smoothstep(far - 0.25 * (far - near), far, vz));
        float body = FvDensity(p, adv, cover, seed, style, 0.0), dens = body * slabW * lerp(env, 1.0, closing * smoothstep(5.0, 21.0, vz));
        if (spiral > 0.001)
        {
            // the arms have soft, torn edges, and between them it is all but clear
            float arm = smoothstep(0.30, 0.92, 0.5 + 0.5 * cos(spin + vz * 0.045) + (body - 0.35) * 0.22);
            dens = dens * lerp(1.0, 0.10 + 1.0 * arm, spiral) + spiral * eye_ * arm * slabW * (0.14 + 0.26 * body);
        }
        dens *= folds;
        if (dens > 0.004)
        {
            float a = 1.0 - exp(-dens * sig * dt);
            float dl = FvDensity(p + Lw * 1.6, adv, cover, seed, style, 1.0);      // the body of the fog between here and the light
            float lightT = exp(-dl * sig * 3.2);
            float powder = 1.0 - exp(-dens * 5.0);
            float strat = style < 0.5 ? 0.5 + 0.5 * sin(p.y * 1.7 + dens * 2.5 + seed * 6.0) : saturate(0.5 + 0.20 * (dens - dl) * 3.0);  // pearl and slate layers; rose lit on the side the light reaches
            float L = 0.20 + 0.27 * style + 0.10 * strat + 0.72 * lightT * saturate(phase * 0.90) * (0.40 + 0.60 * powder);
            L += (marble - 0.55) * 1.25;
            C += T * a * FvRamp(L);
            T *= 1.0 - a;
        }
        t += dt;
    }
    float alpha = (1.0 - T) * intensity;
    float3 rgb = alpha > 1e-4 ? C / max(1.0 - T, 1e-4) : float3(0, 0, 0);
    rgb = Recolour(rgb, FvRecolour, true);
    return float4(rgb, alpha);
}

// ---- eye mesh (Hysteria): a real 3D eye, drawn as triangles and shaded in its own object space, so it can be turned to any angle and set in the world ----
// Object space: x right, y up, +z the way the head faces; the globe has radius 1 and its own gaze rotation. Parts, all generated from SV_VertexID: the globe (its radius follows the cornea's dome),
// the lids and the skin round them (one patch round the opening: a rounded, wet margin, then the lid, then the flare into the face), and the lashes (camera-facing ribbons).
// Instance, 8 float4 at EyeInst[inst * 8 ..]: 0-2 rows of the object-to-pixel affine, 3 (style, open, haze, seed), 4 (gaze yaw, gaze pitch, orb, inner side +-1), 5 (tunnel light in object space, alpha),
// 6 (key light, object space, size px), 7 (view direction toward the viewer in object space, 0).

Texture2D<float4> EyeInst : register(t10);

static const uint EmA = 64, EmB = 48, EsA = 96, EsKRim = 6, EsKT = 30, EmLashN = 52, EmLashSeg = 5;
static const uint EmGlobeVerts = EmA * EmB * 6, EmSkinVerts = EsA * EsKT * 6, EmLashVerts = EmLashN * EmLashSeg * 6, EyeMeshVerts = EmGlobeVerts + EmSkinVerts + EmLashVerts;
static const float EmCorR = 0.72, EmCorApex = 1.07, EmIrisDepth = 0.84, EmRl = 1.056, EmH = 0.026, EmMuC = 1.30;

struct EmOut { float4 pos : SV_Position; float3 po : TEXCOORD0; float3 nm : TEXCOORD1; float4 a : TEXCOORD2; float4 b : TEXCOORD3; nointerpolation float inst : TEXCOORD4; };

float3 EmDir(float mu, float nu) { float cn = cos(nu); return float3(cn * sin(mu), sin(nu), cn * cos(mu)); }

float EmNuUp(float x, float open) { float s = max(0.0, 1.0 - x * x); return lerp(-0.07 * s, 0.62 * pow(s, 0.85) * (1.0 + 0.10 * x), open); }   // the opening's edges as angles, as the impostor's lids
float EmNuLo(float x, float open) { float s = max(0.0, 1.0 - x * x); return -lerp(0.07 * s, 0.36 * s, open); }

float3 EmRot(float3 v, float yaw, float pitch)    // globe frame -> head frame: Ry(yaw) Rx(-pitch)
{
    float cp = cos(pitch), sp = sin(pitch), cy = cos(yaw), sy = sin(yaw);
    v = float3(v.x, v.y * cp + v.z * sp, -v.y * sp + v.z * cp);
    return float3(v.x * cy + v.z * sy, v.y, -v.x * sy + v.z * cy);
}

float3 EmUnrot(float3 v, float yaw, float pitch)  // head frame -> globe frame
{
    float cp = cos(pitch), sp = sin(pitch), cy = cos(yaw), sy = sin(yaw);
    v = float3(v.x * cy - v.z * sy, v.y, v.x * sy + v.z * cy);
    return float3(v.x, v.y * cp - v.z * sp, v.y * sp + v.z * cp);
}

float EmGlobeRadius(float dz)   // along a direction from the centre: the ball, or the cornea's dome where it stands out of it
{
    float c = EmCorApex - EmCorR, cd = c * dz;
    return max(1.0, cd + sqrt(max(cd * cd - c * c + EmCorR * EmCorR, 0.0)));
}

// the opening's edge at an angle round it (0 the right corner, over the top, pi the left, back underneath): the direction there, the way into the opening, its angles
void EmEdge(float ang, float open, out float3 dE, out float3 eIn, out float3 dmu, out float2 mn)
{
    float x = cos(ang);
    bool up = ang < PI;
    float nuE = up ? EmNuUp(x, open) : EmNuLo(x, open), muE = EmMuC * x, cn = cos(nuE);
    dE = EmDir(muE, nuE);
    dmu = float3(cn * cos(muE), 0.0, -cn * sin(muE));
    float3 dnu = float3(-sin(nuE) * sin(muE), cos(nuE), -sin(nuE) * cos(muE)), eV = up ? -dnu : dnu, eH = -(x >= 0.0 ? 1.0 : -1.0) * dmu;
    eIn = normalize(lerp(eV, eH, smoothstep(0.82, 1.0, abs(x))));   // at the corners the lids meet side on
    mn = float2(muE, nuE);
}

float EmBump(float t, float at, float w) { float d = (t - at) / w; return exp(-d * d); }

// the skin patch: a = 0..EsA round the opening, k = 0..EsKT out from it (the rim first, half a torus round the margin, then the lid, then the flare)
float3 EmSkin(float a, float k, float open, out float2 mn)
{
    float ang = TAU * a / (float)EsA, x = cos(ang);
    float3 dE, eIn, dmu; float2 mE;
    EmEdge(ang, open, dE, eIn, dmu, mE);
    float kr = (float)EsKRim, kt = (float)EsKT;
    mn = mE;
    if (k <= kr)
    {
        float rho = PI * (1.0 - k / kr);   // pi against the ball inside, pi/2 the margin, 0 the outer lid
        float h = EmH * lerp(0.15, 1.0, saturate(open * 8.0));   // shut lids press flat
        return dE * (EmRl - h) + h * (cos(rho) * dE + sin(rho) * eIn);
    }
    float t = (k - kr) / (kt - kr), tt = pow(t, 1.35);
    mn = lerp(mE, float2(1.52 * x, 1.05 * sin(ang)), tt);   // the outer edge lies beyond the corners (EmMuC), else the patch folds back on itself there
    float3 pS = EmDir(mn.x, mn.y) * (EmRl * (1.0 - 0.06 * smoothstep(0.25, 1.0, t)));
    float fl = smoothstep(0.15, 1.0, t);   // the lid flares out and falls back into the plane of the face
    float3 q = float3(pS.x * (1.0 + 0.45 * fl * fl), pS.y * (1.0 + 0.45 * fl * fl), lerp(pS.z, 0.26, fl));
    float sa = sin(ang), side = sa * sa * (3.0 - 2.0 * abs(sa));   // fades all the way round to the corners, no notch there
    q.z += side * (sa > 0.0 ? -0.10 * EmBump(t, 0.27, 0.085) + 0.22 * EmBump(t, 0.60, 0.19)                                   // the fold, then the brow
                            : 0.055 * EmBump(t, 0.22, 0.10) - 0.065 * EmBump(t, 0.47, 0.085) + 0.06 * EmBump(t, 0.72, 0.16));   // the bag, its groove, the cheek
    return q;
}

float3 EmSkinNormal(float a, float k, float open)
{
    float2 m; float kt = (float)EsKT;
    float3 pa = EmSkin(a + 0.5, k, open, m) - EmSkin(a - 0.5, k, open, m), pk = EmSkin(a, min(k + 0.5, kt), open, m) - EmSkin(a, max(k - 0.5, 0.0), open, m);
    float3 ra = EmSkin(a + 0.5, 12.0, open, m) - EmSkin(a - 0.5, 12.0, open, m), rk = EmSkin(a, 12.5, open, m) - EmSkin(a, 11.5, open, m), rp = EmSkin(a, 12.0, open, m);
    float sgn = dot(cross(ra, rk), rp) >= 0.0 ? 1.0 : -1.0;          // outward, judged where the skin is plainly a shell
    return normalize(cross(pa, pk) * sgn + 1e-7);
}

EmOut VSEyeMesh(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    EmOut o = (EmOut)0; o.inst = (float)inst;
    float4 A0 = Fetch(EyeInst, inst * 8), A1 = Fetch(EyeInst, inst * 8 + 1), A2 = Fetch(EyeInst, inst * 8 + 2), I3 = Fetch(EyeInst, inst * 8 + 3), I4 = Fetch(EyeInst, inst * 8 + 4), I7 = Fetch(EyeInst, inst * 8 + 7);
    float open = I3.y, yaw = I4.x, pitch = I4.y; bool orb = I4.z > 0.5;
    float3 po, nm; float4 a = 0, b = 0;
    if (vid < EmGlobeVerts)
    {
        uint cell = vid / 6, lv = vid % 6, ci = cell % EmA, cj = cell / EmA; uint2 g = Corner(lv, ci, cj);
        float3 dg = float3(0, 0, 1);
        float th = PI * pow((float)g.y / (float)EmB, 1.4), ph = TAU * (float)g.x / (float)EmA;
        dg = float3(sin(th) * cos(ph), sin(th) * sin(ph), cos(th));
        float3 pg = dg * EmGlobeRadius(dg.z);
        po = EmRot(pg, yaw, pitch); nm = normalize(EmRot(length(pg) > 1.0015 ? (pg - float3(0, 0, EmCorApex - EmCorR)) / EmCorR : dg, yaw, pitch));
        a = float4(0, 0, 0, 0); b = float4(0, 0, 0, 0);
    }
    else if (vid < EmGlobeVerts + EmSkinVerts)
    {
        if (orb) { o.pos = Cull(); return o; }
        uint u = vid - EmGlobeVerts, cell = u / 6, lv = u % 6, ci = cell % EsA, cj = cell / EsA; uint2 g = Corner(lv, ci, cj);
        float2 mn; po = EmSkin((float)g.x, (float)g.y, open, mn); nm = EmSkinNormal((float)g.x, (float)g.y, open);
        float kr = (float)EsKRim;
        a = float4(1, (float)g.x / (float)EsA, (float)g.y, saturate(((float)g.y - kr) / ((float)EsKT - kr))); b = float4(mn, 0, 0);
    }
    else
    {
        if (orb) { o.pos = Cull(); return o; }
        uint u = vid - EmGlobeVerts - EmSkinVerts, cell = u / 6, lv = u % 6, li = cell / EmLashSeg, sg = cell % EmLashSeg; uint2 g = Corner(lv, sg, 0);
        bool upper = li < 36u; uint seed = (uint)Fetch(EyeInst, inst * 8 + 3).w;
        uint hh = seed * 977u + li * 31u + 5u;
        float jit = Hash01(hh + 1u);
        float ang = upper ? PI * (0.07 + 0.86 * ((float)li + jit * 1.3) / 36.0) : PI + PI * (0.14 + 0.72 * ((float)(li - 36u) + jit * 1.2) / 16.0), x = cos(ang);
        float3 dE, eIn, dmu; float2 mn; EmEdge(ang, open, dE, eIn, dmu, mn);
        float3 root = dE * EmRl + eIn * (EmH * 0.9) - dE * EmH;                       // on the margin, at its tip
        float3 eOut = -eIn, dir0 = normalize(eOut * (upper ? 0.55 : 0.75) + dE * (upper ? 0.85 : 0.55) + dmu * x * 0.30);
        float len = (0.12 + 0.14 * Hash01(hh + 2u)) * (1.0 - 0.5 * x * x) * lerp(0.15, 1.0, saturate(open * 3.0)) * (upper ? 1.0 : 0.55);
        float s = (float)g.x / (float)EmLashSeg, s2 = (float)(g.x + 1u) / (float)EmLashSeg;
        float3 curl = dE * 0.62 + dmu * (Hash01(hh + 3u) - 0.5) * 0.55 + float3(0.0, upper ? 0.30 : -0.20, 0.0);
        float3 p0 = root + len * (dir0 * s + curl * s * s), tg = normalize(dir0 + curl * 2.0 * s + 1e-6);
        float3 Vo = normalize(I7.xyz), side = normalize(cross(tg, Vo) + 1e-6);
        float w = 0.012 * (1.0 - 0.85 * s) * (upper ? 1.0 : 0.7), sd = g.y == 0u ? -1.0 : 1.0;
        po = p0 + side * w * sd; nm = Vo;
        a = float4(2, 0, 0, s); b = float4(0, 0, sd, 0);
    }
    float3 w3 = float3(dot(A0.xyz, po) + A0.w, dot(A1.xyz, po) + A1.w, dot(A2.xyz, po) + A2.w);
    o.pos = ToClip(w3); o.po = po; o.nm = nm; o.a = a; o.b = b;
    return o;
}

float EmWin(float3 rf, float3 W, float3 up, float size, float squash)   // a window of light in direction W: 1 inside, soft at the edge
{
    float3 t1 = normalize(cross(up, W)), t2 = cross(W, t1);
    float2 d = float2(dot(rf, t1), dot(rf, t2) / squash) / size;
    return dot(rf, W) > 0.0 ? GlintA(Win8(d)) : 0.0;
}

float4 PSEyeMesh(EmOut i) : SV_Target
{
    uint inst = (uint)(i.inst + 0.5);
    float4 I3 = Fetch(EyeInst, inst * 8 + 3), I4 = Fetch(EyeInst, inst * 8 + 4), I5 = Fetch(EyeInst, inst * 8 + 5), I6 = Fetch(EyeInst, inst * 8 + 6), I7 = Fetch(EyeInst, inst * 8 + 7);
    uint style = (uint)(I3.x + 0.5), seed = (uint)(I3.w + 0.5);
    float open = I3.y, haze = I3.z, yaw = I4.x, pitch = I4.y, inner = I4.w, K = I5.w, scale = I6.w, time = Env.x;
    float3 Lt = normalize(I5.xyz), Lk = normalize(I6.xyz), V = normalize(I7.xyz), up = float3(0, 1, 0);
    EyeLook lk = LookOf(style);
    float3 col = 0; float alpha = 1.0;
    float3 po = i.po, dh = normalize(po);
    float mu = atan2(dh.x, dh.z), nu = asin(clamp(dh.y, -1.0, 1.0)), x = clamp(mu / EmMuC, -1.0, 1.0);
    float nuU = EmNuUp(x, open), nuL = EmNuLo(x, open);

    if (i.a.x < 0.5)  // ---- the globe ----
    {
        float3 pg = EmUnrot(po, yaw, pitch), Lg = EmUnrot(Lt, yaw, pitch), Kg = EmUnrot(Lk, yaw, pitch), Vg = EmUnrot(V, yaw, pitch);
        bool orbG = I4.z > 0.5;
        float mAp = min(min(nuU - nu, nu - nuL), (1.0 - abs(mu / EmMuC)) * 0.6);   // inside the opening: the rest of the globe is behind the lids and the skin
        if (!orbG && (mAp < -0.03 || dh.z < 0.0 || open < 0.04)) discard;   // shut lids hide the globe
        float rp = length(pg);
        bool dome = rp > 1.0015;
        float3 Cc = float3(0, 0, EmCorApex - EmCorR), d = pg / rp, nG = dome ? (pg - Cc) / EmCorR : d;
        float nz = saturate(dot(d, Vg));
        // the lids' shade on the globe: how close it is to the edges, and the shadow the upper lid throws along the light
        float occl = orbG ? 0.0 : saturate(0.82 * exp(-(nuU - nu) / 0.24) + 0.35 * exp(-(nu - nuL) / 0.14) + 0.5 * smoothstep(0.80, 1.0, abs(x)));
        float bq = dot(dh, Lt), cq = 1.0 - EmRl * EmRl, sq = -bq + sqrt(max(bq * bq - cq, 0.0));
        float3 Q = normalize(dh + sq * Lt); float xq = clamp(atan2(Q.x, Q.z) / EmMuC, -1.0, 1.0), nq = asin(clamp(Q.y, -1.0, 1.0));
        float marg = min(min(EmNuUp(xq, open) - nq, nq - EmNuLo(xq, open)), (1.0 - abs(xq)) * 0.5);
        float castSh = orbG ? 0.0 : (1.0 - smoothstep(-0.03, 0.10, marg)) * saturate(dot(dh, Lt) * 4.0 + 1.0);
        float wrapL = saturate((dot(d, Lg) + 0.30) / 1.30);
        float lit = 0.16 + 0.60 * pow(wrapL, 0.85) + 0.26 * pow(nz, 1.4);
        float tone = (lit - 0.60 * occl - 0.30 * castSh + lk.sclTone) * lk.sclScale;
        float warm = min(lk.flesh + lk.corner * (x * inner > 0.0 ? 1.25 : 0.85) * pow(abs(x), 2.6) + 0.30 * pow(1.0 - nz, 3.0), 0.95);
        col = lerp(Ramp(saturate(tone)), EyeFlesh, warm);
        // veins: the edges between cells of a network, drawn near the lids and thinning toward the iris
        float2 vs = d.xy / (1.25 + d.z);
        float2 vw = vs * (1.0 + 0.30 * lk.veins) + (VNoise(vs * 3.1 + (float)seed) - 0.5) * 0.55 + (float)seed * 0.37;   // warped, so the veins wander
        Cells vc = Worley(vw);
        float patch = smoothstep(0.30, 0.70, VNoise(vs * 2.2 + (float)seed * 1.7));   // veins come in patches, thickest near the corners and the rim
        float vein = (1.0 - smoothstep(0.0, 0.045, vc.f2 - vc.f1)) * saturate(lk.vein * patch * (0.35 + 1.1 * length(vs))) + 0.20 * (1.0 - smoothstep(0.0, 0.14, vc.f2 - vc.f1)) * lk.vein * patch;
        col = lerp(col, EyeVein, saturate(vein) * 0.85 * (1.0 - 0.6 * castSh));
        // a wet sheen on the white
        float3 hS = normalize(Lg + Vg);
        col += Ramp(0.95) * (0.16 * pow(saturate(dot(d, hS)), 70.0) + 0.05 * pow(saturate(dot(d, hS)), 12.0)) * lk.sclScale * (1.0 - 0.7 * castSh);
        // the iris, seen through the cornea: the view ray refracts at the dome (n 1.376) and meets the iris plane inside
        float3 Tr = refract(-Vg, nG, 1.0 / 1.376);
        float3 X = pg + Tr * ((EmIrisDepth - pg.z) / min(Tr.z, -0.2));
        float2 ixy = X.xy; float sr3 = length(ixy);
        float2 fw = fwidth(ixy); float pw = max(max(fw.x, fw.y), 1e-4);
        float r = sr3 / (lk.irisR * 1.07); float2 cv = sr3 > 1e-5 ? ixy / sr3 : float2(1, 0);
        float under = saturate(exp(-(nuU - nu) / 0.30)), caustic = saturate(-dot(cv, normalize(Lg.xy + 1e-5)));
        float4 ip = IrisPaint(lk, style, r, cv, time, pw, pw, scale * 2.0, seed, under, caustic, 0.78 + 0.22 * saturate(dot(nG, Lg) + 0.3));
        col = lerp(col, ip.rgb, dome && Vg.z > 0.0 ? ip.a : 0.0);
        // glints: windows of light mirrored in the surface the view ray meets (the dome over the iris, the ball elsewhere), anywhere on it as the eye or the camera turns
        float3 rf = reflect(-Vg, nG), upg = EmUnrot(up, yaw, pitch), perp = normalize(Lg - Vg * dot(Lg, Vg) + 1e-5);
        float flick = 0.94 + 0.06 * sin(time * 2.3), fres = dome ? 1.0 : 0.55 + 0.45 * pow(1.0 - nz, 2.0), gain = (1.0 - 0.5 * haze) * flick * fres * (1.0 - 0.8 * castSh);
        float3 W0 = normalize(Vg + 0.36 * perp + 0.12 * upg), W1 = normalize(Vg - 0.30 * perp - 0.10 * upg), W2 = normalize(Lg), W3 = normalize(Kg);
        float3 white = Ramp(1.0);
        if (dome) { col = lerp(col, white, saturate(EmWin(rf, W0, upg, 0.20, 0.86) * gain + EmWin(rf, W1, upg, 0.10, 1.0) * 0.30 * gain)); }
        else      { col = lerp(col, white, saturate((EmWin(rf, W2, upg, 0.45, 1.0) * 0.38 + EmWin(rf, W3, upg, 0.45, 1.0) * 0.20) * gain)); }
        col = lerp(col, EyeHaze, 0.55 * haze);
    }
    else if (i.a.x < 1.5)  // ---- the lids and the skin ----
    {
        float3 n = normalize(i.nm);
        float tOut = i.a.w, kk = i.a.z, kr = (float)EsKRim;
        float2 mg = Micro(po.xy * (scale * 0.45) + (float)seed * 3.1);   // pores and fine wrinkles tilt the normal
        float3 t1 = normalize(cross(n, float3(0, 1, 0.01))), t2 = cross(n, t1);
        n = normalize(n + (t1 * mg.x + t2 * mg.y) * (0.05 * Smooth((scale * 2.0 - 24.0) / 30.0)));
        float sl = saturate(0.30 + 0.70 * (0.5 + 0.5 * dot(n, Lt))) * lerp(1.0, 0.70, saturate(-i.b.y / 0.9));
        float3 sc = lerp(EyeSkinShade, EyeSkinLit, sl);
        sc = lerp(sc, EyeFlesh * 0.75, 0.30 * (1.0 - smoothstep(0.0, 0.45, tOut)) * open);            // the thin skin by the lids runs red
        sc *= 0.86 + 0.20 * VNoise(po.xy * 7.0 + (float)seed) + 0.10 * VNoise(po.xy * 27.0 - (float)seed);       // mottled, not one tone (in object space, so the flare does not streak it)
        float xx = clamp(i.b.x / EmMuC, -1.0, 1.0), nuUs = EmNuUp(xx, open), nuLs = EmNuLo(xx, open), edgeFade = 1.0 - smoothstep(0.55, 1.05, abs(xx));
        float sa = sin(TAU * i.a.y), side = sa * sa * (3.0 - 2.0 * abs(sa));                              // the relief's own occlusion: the fold, the groove under the bag
        sc *= 1.0 - side * (sa > 0.0 ? 0.36 * EmBump(tOut, 0.27, 0.07) : 0.22 * EmBump(tOut, 0.47, 0.07));
        float3 H = normalize(Lt + V); float spec = 0.04 * pow(saturate(dot(n, H)), 12.0);
        if (kk <= kr)  // the margin: the outer half is lid skin, the inner half is wet, pink and thin
        {
            float inside = saturate((kr * 0.5 - kk) / (kr * 0.5));   // 0 at the tip of the margin .. 1 against the ball
            float lit = saturate(0.20 + 0.65 * dot(n, Lt));
            float mucosa = smoothstep(0.10, 0.65, inside);                                                   // only the inner half is wet flesh: the rest is lid skin
            float3 mc = lerp(EyeLidFlesh, EyeCaruncle, 0.40) * (0.35 + 0.55 * lit);
            sc = lerp(sc * lerp(0.80, 1.0, smoothstep(0.0, 1.0, saturate((kk - kr * 0.5) / (kr * 0.5)))), mc, mucosa * 0.9);
            float lower = saturate(-i.b.y * 5.0 + 0.2);
            spec += 0.30 * pow(saturate(dot(n, H)), 60.0) * (0.20 + 0.80 * lower) * mucosa * saturate(open * 6.0);   // the tear line, mostly along the lower lid
            sc *= 1.0 - 0.45 * smoothstep(0.55, 1.0, inside);                                                // dark where it meets the ball
        }
        if (style == 9u)  // stitched shut: thread across the seam
        {
            float cx = frac(i.b.x * 6.0 + 0.5) - 0.5, slant = (i.b.y + 0.07) * 4.0;
            float thread = Band(cx + slant * 0.30, 0.045, 0.03) * (1.0 - smoothstep(0.16, 0.24, abs(i.b.y + 0.04))) * edgeFade;
            sc = lerp(sc, float3(0.82, 0.80, 0.74), thread * 0.9);
        }
        if (style == 8u)  // weeping: a black tear run from the lower lid down the cheek, with its hanging bead, wet on the surface
        {
            float below = nuLs - i.b.y, tx = i.b.x + 0.46 + 0.035 * sin(below * 9.0), len = 0.50;
            float run = Band(tx, 0.040 * (1.0 - 0.55 * saturate(below / len)), 0.012) * step(-0.02, below) * (1.0 - smoothstep(len - 0.04, len, below));
            float bead = 1.0 - smoothstep(0.048, 0.064, length(float2(tx, (below - len) * 0.85)));
            float wet = max(run, bead);
            sc = lerp(sc, EyeInk, 0.96 * wet);
            float glint = max(0.35 * Band(tx + 0.012, 0.005, 0.008) * run, 0.60 * (1.0 - smoothstep(0.006, 0.018, length(float2(tx + 0.018, below - len + 0.018)))));
            spec = lerp(spec, glint, wet);   // black and wet: a thin line of light down it and a point on the bead
        }
        col = sc + Ramp(0.95) * spec;
        col = lerp(col, EyeHaze, 0.55 * haze);
        alpha = 1.0 - smoothstep(0.64, 1.0, tOut);
    }
    else  // ---- a lash ----
    {
        float across = abs(i.b.z);
        alpha = saturate(1.35 - across * 1.2) * (1.0 - smoothstep(0.80, 1.0, i.a.w));
        col = lerp(EyeInk, EyeHaze, 0.55 * haze) + Ramp(0.9) * 0.10 * pow(1.0 - across, 3.0);
    }
    alpha *= K;
    clip(alpha - 0.004);
    return float4(col * alpha, alpha);
}
