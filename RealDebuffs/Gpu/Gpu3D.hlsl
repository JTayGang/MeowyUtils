// The one GPU pass: swept tubes, tube-attached cups, revolved solids, one surface model. Batch layout: GpuBatch.cs.
// Space: pixels, x right, y down, z toward the viewer, orthographic like the meshes this replaces. Entry points: VSTube VSCup VSSolid PSMain VSFull PSResolve.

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

// The batch arrives as four 1024-wide float4 textures; element i is texel (i % 1024, i / 1024).
Texture2D<float4> Rows   : register(t0);
Texture2D<float4> Tubes  : register(t1);
Texture2D<float4> Cups   : register(t2);
Texture2D<float4> Solids : register(t3);

float4 Fetch(Texture2D<float4> t, uint i) { return t.Load(int3(i & 1023u, i >> 10, 0)); }

struct V2P
{
    float4 pos : SV_Position;
    float3 n   : TEXCOORD0;   // base normal
    float3 ax  : TEXCOORD1;   // along the tube
    float3 ar  : TEXCOORD2;   // round the tube
    float4 a   : TEXCOORD3;   // kind (0 skin, 1 cup, 2 solid), material, wet, tone
    float4 b   : TEXCOORD4;   // WX, WRing, BumpAmp, phi  | cup: ring, open, -, -
    float4 c   : TEXCOORD5;   // dye, fog, alpha, elevation
    float4 d   : TEXCOORD6;   // bumpWave, oy, radius, arc
};

// ---- hashing and relief: DrawHelpers.Hash01 and StrokeParasite.PapillaHeight (same field; the dome profile is softer, as the GPU can resolve it) ----

float Hash01(uint h)
{
    h ^= h >> 16; h *= 0x7feb352du;
    h ^= h >> 15; h *= 0x846ca68bu;
    h ^= h >> 16;
    return (h & 0xFFFFFFu) * (1.0 / 16777216.0);
}

float Smooth(float t) { t = saturate(t); return t * t * (3.0 - 2.0 * t); }

float2 Micro(float2 p)  // slope of two octaves of value noise: pores and fine wrinkles
{
    float2 g = 0;
    float amp = 1.0;
    [unroll] for (int o = 0; o < 2; o++)
    {
        float2 i = floor(p), f = p - i, w = f * f * (3.0 - 2.0 * f), dw = 6.0 * f * (1.0 - f);
        float a = Hash01((uint)(int)i.x * 73856093u ^ (uint)(int)i.y * 19349663u), b = Hash01((uint)(int)(i.x + 1) * 73856093u ^ (uint)(int)i.y * 19349663u);
        float c = Hash01((uint)(int)i.x * 73856093u ^ (uint)(int)(i.y + 1) * 19349663u), d = Hash01((uint)(int)(i.x + 1) * 73856093u ^ (uint)(int)(i.y + 1) * 19349663u);
        g += amp * float2(dw.x * lerp(b - a, d - c, w.y), dw.y * lerp(c - a, d - b, w.x));
        p = p * 2.3 + 17.0; amp *= 0.5;
    }
    return g;
}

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

// ---- surface model: a per-pixel port of Matcap.Shade (same inputs, same lights, same tone map) ----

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

float3 ToDisplay(float3 lin)
{
    float3 x = 1.0 - exp(-1.55 * max(lin, 0.0));  // soft shoulder, then linear to display
    return pow(x, 1.0 / 2.2);
}

// n: unit view-space normal. ao scales everything the sky would light. spread widens the highlight where the normal is rough at pixel scale.
float3 Shade(float3 n, Surf s, float ao, float spread)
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
    float3 irr = KeyCol.rgb * (1.30 * dKey) + FillCol.rgb * (0.22 * dFill) + s.amb;
    float3 diffuse = s.albedo * irr * (1.0 - s.metal) * ao;
    if (any(s.scatter))
    {
        float t = dot(n, Key.xyz) / 0.42;
        diffuse += s.scatter * (exp(-t * t) * (0.35 + 0.65 * (1.0 - n.z)) * (1.0 - s.metal));
    }
    float rough = saturate(sqrt(s.rough * s.rough + spread));
    float3 h = normalize(Key.xyz + float3(0, 0, 1));
    float nh = max(0.0, dot(n, h)), vh = max(0.0, h.z);
    float pT = 12.0 + 520.0 * (1.0 - rough) * (1.0 - rough);
    float lobe = pow(nh, pT) * 1.7 + pow(nh, max(3.0, pT * 0.11)) * 0.16;
    float3 spec = (s.f0 + (1.0 - s.f0) * pow(1.0 - vh, 5.0)) * KeyCol.rgb * (lobe * ndlKey);
    float3 r = 2.0 * n.z * n - float3(0, 0, 1);
    float blur = min(0.85, rough * rough * 1.6);
    float3 refl = lerp(Environment(r), float3(0.050, 0.055, 0.068), blur) * s.env;
    float3 envF = s.f0 + (1.0 - s.f0) * (pow(1.0 - n.z, 3.0) * 0.55);
    refl *= envF * (0.55 + 0.45 * s.metal) * ao;
    float3 rim = RimCol.rgb * (0.30 * pow(1.0 - n.z, 2.4) * ndlRim) * (0.25 + 0.75 * s.metal);
    return ToDisplay(diffuse + spec + refl + rim);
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
    float4 h0 = Fetch(Tubes, inst * 4), h1 = Fetch(Tubes, inst * 4 + 1), h2 = Fetch(Tubes, inst * 4 + 2), h3 = Fetch(Tubes, inst * 4 + 3);
    uint start = (uint)h0.x, count = (uint)h0.y, lenSegs = (uint)h1.x, aroundSegs = (uint)h1.y;
    uint cell = vid / 6u;
    if (cell >= lenSegs * aroundSegs) return o;
    uint2 g = Corner(vid % 6u, cell / aroundSegs, cell % aroundSegs);

    RowS r = SampleRows(start, count, (float)g.x / (float)lenSegs * (float)(count - 1));
    float theta = lerp(-HalfTurn, HalfTurn, (float)g.y / (float)aroundSegs);
    float st = sin(theta), ct = cos(theta);
    float2 T = r.T, perp = float2(-T.y, T.x);
    float sa = r.SinA, ca = sqrt(max(0.0, 1.0 - sa * sa));
    float phi = theta + r.Psi, cosPhi = cos(phi), sinPhi = sin(phi);

    float hgt = r.Bump > 0.0 ? PapillaHeight(r.WX, r.WRing, h2.x, cosPhi, sinPhi) : 0.0;
    float rad = r.R + 0.6 * r.Bump * hgt;
    if (Shadow.w > 0.5) rad *= 1.22;
    float3 p = float3(r.P + (perp * st - T * sa * ct) * rad, h1.z + ca * ct * rad);

    float across = st * r.CapW, along = r.CapAx + (r.Lump - sa * ct) * r.CapW, nz = ca * ct * r.CapW;
    o.n  = normalize(float3(perp * across + T * along, nz) + float3(0, 0, 1e-5));
    o.ax = float3(T * ca, sa);
    o.ar = float3(perp * ct + T * sa * st, -ca * st);
    o.a = float4(0, h0.z, r.Wet, r.Tone);
    o.b = float4(r.WX, r.WRing, r.Bump, phi);
    o.c = float4(h2.z, h2.w, h1.w, 0);
    o.d = float4(h2.y, h2.x, rad, r.Arc);
    if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (rad + (p.z - h1.z));
    o.c.w = p.z - h1.z;
    o.pos = ToClip(p);
    return o;
}

// ---- suckers: the cup profile of StrokeParasite (15 rings), wrapped round the skin as BuildCup does ----

static const float CupRho[15]  = { 1.64, 1.40, 1.20, 1.10, 1.00, 0.94, 0.88, 0.80, 0.72, 0.65, 0.60, 0.52, 0.40, 0.24, 0.00 };
static const float CupZ[15]    = { 0.00, 0.00, 0.02, 0.14, 0.34, 0.54, 0.70, 0.80, 0.78, 0.66, 0.48, 0.30, 0.19, 0.15, 0.20 };
static const float CupOpen[15] = { 1.00, 1.00, 0.90, 0.95, 0.98, 1.00, 1.00, 1.06, 1.00, 0.92, 0.76, 0.58, 0.46, 0.42, 0.50 };
static const float SuckerRowAngle = 0.72, SuckerLift = 1.20;
static const uint  CupRings = 14, CupSegs = 32;  // CupSegs is the most; small cups use fewer

float2 CupAt(float f)  // (rho, z) at fractional ring f
{
    uint a = min((uint)f, CupRings - 1), b = a + 1; float t = f - (float)a;
    return float2(lerp(CupRho[a], CupRho[b], t), lerp(CupZ[a], CupZ[b], t));
}

float2 CupNormal(float f)  // outward normal of the profile as (along rho, along z)
{
    float2 p0 = CupAt(max(f - 0.5, 0.0)), p1 = CupAt(min(f + 0.5, (float)CupRings));
    float2 d = p1 - p0; float len = length(d);
    return f >= (float)CupRings - 0.01 || len < 1e-6 ? float2(0, 1) : float2(d.y, -d.x) / len;
}

V2P VSCup(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    float4 cup = Fetch(Cups, inst);
    uint segs = clamp((uint)(cup.z * 1.4), 16u, CupSegs), cell = vid / 6u;
    if (cell >= CupRings * segs) return o;
    uint ti = (uint)cup.w;
    float4 h0 = Fetch(Tubes, ti * 4), h1 = Fetch(Tubes, ti * 4 + 1);
    uint start = (uint)h0.x, count = (uint)h0.y;
    RowS r = SampleRows(start, count, FindRow(start, count, cup.x));

    uint2 g = Corner(vid % 6u, cell / segs, cell % segs);
    float ring = (float)g.x, ang = (float)g.y / (float)segs * TAU;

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
    float2 prof = CupAt(ring);
    float rho = prof.x * rc, zc = max(prof.y * lift, ring < 2.5 ? 0.35 : 0.0);  // skirt stands 0.35 px off the skin so it wins the depth test
    float x = rho * cos(ang), y = rho * sin(ang);
    float d = y / max(r.R, 1.0), sd = sin(d), cd = cos(d);
    float3 cupRadial = radial * cd + around * sd, cupAround = around * cd - radial * sd;
    float3 p = float3(r.P, h1.z) + axis * x + cupRadial * (r.R + zc);

    float2 pn = CupNormal(ring);
    float3 cupTan = normalize(axis * cos(ang) + cupAround * sin(ang));
    o.n = normalize(cupTan * pn.x + cupRadial * pn.y + axis * r.Lump * saturate(1.0 - ring / 5.0));
    o.ax = axis; o.ar = cupAround;
    o.a = float4(1, h0.z, r.Wet, r.Tone);
    o.b = float4(ring / (float)CupRings, CupOpen[(uint)ring], theta + d + r.Psi, 0);
    float4 h2 = Fetch(Tubes, ti * 4 + 2);
    o.c = float4(h2.z, h2.w, h1.w, p.z - h1.z);
    if (Shadow.w > 0.5) return o;  // cups cast nothing of their own
    o.pos = ToClip(p);
    return o;
}

// ---- solids: spheres (drops, eyes, beads) and tori (chain links) revolved about their axis; profile 0 sphere, 1 ring, 2 oval link ----

V2P VSSolid(uint vid : SV_VertexID, uint inst : SV_InstanceID)
{
    V2P o = (V2P)0; o.pos = Cull();
    float4 s0 = Fetch(Solids, inst * 4), s1 = Fetch(Solids, inst * 4 + 1), s2 = Fetch(Solids, inst * 4 + 2), s3 = Fetch(Solids, inst * 4 + 3);
    const uint rings = 16, segs = 32;
    uint cell = vid / 6u;
    uint2 g = Corner(vid % 6u, cell / segs, cell % segs);
    float3 Z = normalize(s1.xyz), X = normalize(s2.xyz - Z * dot(s2.xyz, Z)), Y = cross(Z, X);
    float ang = (float)g.y / (float)segs * TAU, u = (float)g.x / (float)rings;
    float3 lp, ln;
    if ((uint)s1.w == 0u)  // sphere, squashed along its axis by `stretch`
    {
        float pol = u * PI;
        ln = float3(sin(pol) * cos(ang), sin(pol) * sin(ang), cos(pol));
        lp = ln * float3(1, 1, s3.x);
        ln = normalize(ln * float3(s3.x, s3.x, 1));
    }
    else  // torus: major radius 1, minor radius `stretch`; profile 2 is an oval link, a third longer along its tangent
    {
        float b = u * TAU, m = s3.x, ov = (uint)s1.w == 2u ? 1.35 : 1.0;
        ln = float3(cos(b) * cos(ang), cos(b) * sin(ang), sin(b));
        lp = float3((1 + m * cos(b)) * cos(ang) * ov, (1 + m * cos(b)) * sin(ang), m * sin(b));
        ln = normalize(ln * float3(1.0 / ov, 1, 1));
    }
    float3 p = s0.xyz + (X * lp.x + Y * lp.y + Z * lp.z) * s0.w;
    o.n = normalize(X * ln.x + Y * ln.y + Z * ln.z);
    o.a = float4(2, s2.w, s3.y, s3.z);
    o.c = float4(0, 0, s3.w, p.z - s0.z);
    if (Shadow.w > 0.5) p.xy += Shadow.xy * Shadow.z * (s0.w + (p.z - s0.z));
    o.pos = ToClip(p);
    return o;
}

// ---- pixels ----

static const float3 DorsalTint = float3(0.72, 0.80, 0.70), VentralTint = float3(1.22, 1.14, 0.92), CupTint = float3(1.00, 0.78, 0.84);
static const float3 DepthFog = float3(0.105, 0.125, 0.165);
static const uint   WetCoat = 1;  // material slot of the clear gloss

float4 PSMain(V2P i) : SV_Target
{
    float alpha = i.c.z;
    if (Shadow.w > 0.5)  // the shadow pass: a soft dark band, strongest where the surface faces the viewer
        return float4(0, 0, 0, Env.w * 0.42 * alpha * Smooth(i.n.z / 0.9));

    float3 n = normalize(i.n);
    float kind = i.a.x, wet = i.a.z, tone = i.a.w, ao = 1.0, spread = 0.0;
    Surf flesh = LoadSurf((uint)i.a.y);

    float3 tint = float3(1, 1, 1);
    if (kind < 0.5)
    {
        float amp = i.b.z;
        if (amp > 0.0)  // relief: height slopes along and round the tube, taken from the field itself
        {
            float oy = i.d.y, wave = i.d.x, phi = i.b.w, rad = max(i.d.z, 1.0);
            const float dphi = 0.02;
            float h0 = PapillaHeight(i.b.x, i.b.y, oy, cos(phi), sin(phi));
            float hs = PapillaHeight(i.b.x + 0.05, i.b.y, oy, cos(phi), sin(phi));
            float hp = PapillaHeight(i.b.x, i.b.y, oy, cos(phi + dphi), sin(phi + dphi));
            float tiltS = clamp(0.5 * amp * (hs - h0) / (0.05 * wave), -0.9, 0.9);
            float tiltT = clamp(0.5 * amp * (hp - h0) / (dphi * rad), -0.9, 0.9);
            float dorsal = Smooth((VentralSmoothCos - cos(phi)) / VentralFadeCos);
            float2 mu = Micro(float2(i.d.w, phi * rad) / 2.6) * 0.045 * (1.0 - 0.6 * h0) * dorsal;
            n = normalize(n - (tiltS + mu.x) * i.ax - (tiltT + mu.y) * i.ar);
            ao = lerp(0.80, 1.0, Smooth(h0 / 0.8));  // valleys between the papillae sit in their own shade
            spread = (abs(tiltS) + abs(tiltT)) * 0.02;
        }
        tint = lerp(DorsalTint, VentralTint, Smooth((cos(i.b.w) + 0.2)));
    }
    if (kind > 0.5 && kind < 1.5)  // cup: the skirt takes the skin's colour at its foot, the cavity is pinker and darker
    {
        float fr = i.b.x * (float)CupRings;
        ao = i.b.y;
        float3 skin = lerp(DorsalTint, VentralTint, Smooth(cos(i.b.z) + 0.2));
        tint = lerp(skin, VentralTint * 1.04, Smooth((fr - 2.0) / 3.0)) * lerp(float3(1, 1, 1), CupTint, Smooth(fr - 9.5));
        ao *= 1.0 - 0.70 * Smooth(1.0 - abs(fr - 2.2) / 2.4) * Smooth(n.z / 0.45);  // contact shadow: none at the skirt's edge, darkest at the lip's foot
    }

    float3 smoothN = normalize(i.n);
    float3 col = Shade(n, flesh, ao, spread) * tint * tone;
    if (kind < 2.5)  // the slime coat: a clear gloss over the flesh, thicker and shinier on the underside
    {
        float3 gloss = Shade(normalize(lerp(n, smoothN, 0.65)), LoadSurf(WetCoat), 1.0, 0.0);
        float w = wet * (0.80 + 0.20 * n.y);
        col = col * (1.0 - 0.10 * w);
        col = col + gloss * w - col * gloss * w;
    }
    col = lerp(col, DepthFog, i.c.y);
    return float4(col * alpha, alpha);  // premultiplied; the resolve turns it into straight alpha for ImGui
}

// ---- resolve: average the premultiplied samples, hand ImGui straight alpha ----

Texture2DMS<float4, 4> Scene : register(t4);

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
