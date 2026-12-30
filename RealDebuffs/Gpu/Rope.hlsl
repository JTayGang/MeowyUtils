// ================================================================ Rope.hlsl
// Compiled as the tail of Fx.hlsl, Afflict.hlsl, Tentacle.hlsl, Flood.hlsl and Chain.hlsl. Laid rope, and the bent poles it hangs from, as meshes in the tentacles'
// pass and depth buffer; so ropes really go over, under and round one another. In the world (yalms) or over the screen (pixels, z toward the viewer).
// FxBatch.Cord packs it:
//   header  0 points, seed, on the screen 1, height of the ground   1 alpha, kind (0 rope, 1 wood), which fibre 0..2, length in diameters   2 tint, how far it is tinted   3 slime tint
//   points  three texels each
//     where, radius | which way its side faces (carried along without twisting), diameters from the start | how open to the light 0..1, film, 0, 0
// Three strands to a rope, laid right-handed; the yarns in them run back the other way, which leaves the fibres lying along the rope.

static const float CordRings = 360.0, CordSectors = 16.0;
static const float Lay = 3.5;                 // diameters for a strand to go once round

struct RV
{
    float4 pos : SV_Position;
    float3 p : TEXCOORD0;
    float3 n : TEXCOORD1;
    float3 t : TEXCOORD2;
    float4 s : TEXCOORD3;                     // diameters along, turns round, open to the light, film
    float4 o : TEXCOORD4;                     // distance along the view, radius, hair 1, tone
    nointerpolation uint first : TEXCOORD5;
};

struct Cut { float3 p, t, y, z; float r, k, open, film; };
Cut CutAt(uint first, float n, float x)
{
    x = clamp(x, 0.0, n - 1.0);
    float i = min(floor(x), n - 2.0), f = x - i;
    uint b = first + 4 + uint(i) * 3, a = i > 0.5 ? b - 3 : b, c = b + 3, d = i < n - 2.5 ? c + 3 : c;
    float4 A = Fl(a), B = Fl(b), C = Fl(c), D = Fl(d);
    Cut o;
    float f2 = f * f, f3 = f2 * f;
    o.p = 0.5 * (2.0 * B.xyz + (C.xyz - A.xyz) * f + (2.0 * A.xyz - 5.0 * B.xyz + 4.0 * C.xyz - D.xyz) * f2 + (3.0 * B.xyz - A.xyz - 3.0 * C.xyz + D.xyz) * f3);
    float3 t = (C.xyz - A.xyz) + 2.0 * (2.0 * A.xyz - 5.0 * B.xyz + 4.0 * C.xyz - D.xyz) * f + 3.0 * (3.0 * B.xyz - A.xyz - 3.0 * C.xyz + D.xyz) * f2;
    o.t = dot(t, t) > 1e-12 ? normalize(t) : float3(1, 0, 0);
    o.r = lerp(B.w, C.w, f);
    float4 b1 = Fl(b + 1), c1 = Fl(c + 1), b2 = Fl(b + 2), c2 = Fl(c + 2);
    float3 y = lerp(b1.xyz, c1.xyz, f); y -= o.t * dot(y, o.t);
    o.y = normalize(y + 1e-6); o.z = cross(o.t, o.y);
    o.k = lerp(b1.w, c1.w, f); o.open = lerp(b2.x, c2.x, f); o.film = lerp(b2.y, c2.y, f);
    return o;
}

// across the strands: 0 in the groove, 1 on the crown; and how far through its strand, -1..1
float Strand(float k, float v, out float over, out float which)
{
    float x = (v - k / Lay) * 3.0;
    which = floor(x); over = (x - which) * 2.0 - 1.0; which -= 3.0 * floor(which / 3.0);
    return sqrt(max(1.0 - over * over * 0.97, 0.0));
}
float CordSkin(float k, float v, float kind, float seed, float fine)
{
    if (kind > 0.5)
    {
        // a pole with the bark half off it: long ridges, knots
        float4 a = Noise4(float2(v * 2.0, k * 0.11) + seed * 0.37), b = Noise4(float2(v * 6.0, k * 0.23) + seed * 0.61);
        return (a.r - 0.5) * 0.34 + (b.g - 0.5) * 0.20 * fine;
    }
    float over, which, c = Strand(k, v, over, which);
    float h = c * 0.46;
    // the yarns, some eight to a strand, and the fibres in them
    float4 a = Noise4(float2(v * 5.0 + which * 0.31, k * 0.16) + seed * 0.43);
    float yarn = v * 24.0 + (a.r - 0.5) * 1.6;
    h += (abs(frac(yarn) - 0.5) * -0.16 + 0.06) * fine;
    h += (Noise4(float2(v * 12.0, k * 0.55) + seed * 0.7).g - 0.5) * 0.13 * fine;
    return h;
}

RV VSCord(uint id : SV_VertexID)
{
    RV o;
    uint first = uint(Misc.z);
    float4 h0 = Fl(first), h1 = Fl(first + 1);
    float ring = floor(id / (CordSectors + 1.0)), sector = id - ring * (CordSectors + 1.0), v = sector / CordSectors;
    Cut c = CutAt(first, h0.x, ring / CordRings * (h0.x - 1.0));
    float ang = v * 6.2831853, sn, cs; sincos(ang, sn, cs);
    float3 away = c.y * cs + c.z * sn;
    float over, which, bulge = h1.y > 0.5 ? CordSkin(c.k, v, 1.0, h0.y, 0.0) * 0.5 : (Strand(c.k, v, over, which) - 0.70) * 0.46;
    o.n = away; o.t = c.t; o.p = c.p + away * c.r * (1.0 + bulge);
    o.s = float4(c.k, v, c.open, c.film); o.o = float4(0, c.r, 0, 1); o.first = first;
    o.pos = FleshClip(o.p, h0, o.o.x);
    return o;
}

// stray fibres standing out of the lay
RV VSFuzz(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    RV o;
    uint first = uint(Misc.z);
    float4 h0 = Fl(first), h1 = Fl(first + 1);
    float along = floor(id * 0.5) / 4.0, edge = (id & 1) ? 1.0 : -1.0, i = inst;
    float a = Hash(float2(i, h0.y)), b = Hash(float2(i, h0.y + 3.1)), d = Hash(float2(i, h0.y + 7.7)), e = Hash(float2(i, h0.y + 11.3));
    Cut c = CutAt(first, h0.x, a * (h0.x - 1.0));
    float sn, cs; sincos(b * 6.2831853, sn, cs);
    float3 away = c.y * cs + c.z * sn, round_ = cross(c.t, away);
    float len = c.r * lerp(0.5, 1.9, d * d), sense = e < 0.3 ? -1.0 : 1.0;
    float3 dir = normalize(c.t * sense + away * lerp(0.10, 0.75, e) + round_ * (frac(e * 7.0) - 0.5) * 0.9);
    float3 p = c.p + away * c.r * 0.96 + dir * len * along + (away * (frac(d * 5.0) - 0.35) - c.t * sense * 0.3) * (len * along * along * 0.55);
    float3 V = h0.z > 0.5 ? float3(0, 0, 1) : normalize(WEye.xyz - p);
    // no thinner than the screen can show
    float px = h0.z > 0.5 ? Misc.w : abs(ClipOf(p).w) * 2.0 / (Screen.y * max(CamR.w, 0.5));
    float wide = max(c.r * 0.022, px * 0.45) * (1.0 - 0.75 * along);
    p += normalize(cross(dir, V) + 1e-6) * wide * edge;
    o.n = normalize(away + V * 0.5); o.t = dir; o.p = p;
    o.s = float4(c.k, b, c.open, c.film); o.o = float4(0, c.r, 1, lerp(0.55, 1.55, frac(a * 91.0))); o.first = first;
    o.pos = FleshClip(o.p, h0, o.o.x);
    return o;
}

static const float3 Fibres[3] = { float3(0.300, 0.205, 0.108), float3(0.420, 0.315, 0.170), float3(0.150, 0.098, 0.056) };

float4 PSCord(RV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 h0 = Fl(i.first), h1 = Fl(i.first + 1), h2 = Fl(i.first + 2), h3 = Fl(i.first + 3);
    bool screen = h0.z > 0.5; float alpha = h1.x, dist = i.o.x, kind = h1.y, seed = h0.y;
    if (!screen)
    {
        float3 there;
        if (SurfaceAt(px, there)) alpha *= saturate((ClipOf(there).w - dist) / 0.012 + 1.0);
        alpha *= smoothstep(0.35, 0.9, dist);
    }
    if (alpha < 0.004) discard;
    float3 V = screen ? float3(0, 0, 1) : normalize(WEye.xyz - i.p), key = screen ? normalize(KeyDir.xyz + float3(0, -0.35, 0)) : KeyWorld(), up = screen ? float3(0, -1, 0) : float3(0, 1, 0);
    float k = i.s.x, v = i.s.y;
    float3 N = normalize(i.n), T = normalize(i.t - N * dot(i.t, N)), B = cross(N, T);
    float3 light = max(Misc.y > 0.5 ? FleshLight(px) : float3(0.55, 0.55, 0.55), 0.035);
    float open = saturate(i.s.z), groove = 1.0, fuzz = 0.0;
    float3 base; float gloss = 0.05;
    float4 g = Noise4(float2(v * 1.0, k * 0.045) + seed * 0.21), g2 = Noise4(float2(v * 7.0, k * 0.35) + seed * 0.57);
    if (i.o.z > 0.5) base = Fibres[int(h1.z)] * 1.25 * i.o.w;
    else
    {
        float wide = max(length(fwidth(float2(k * 2.0, v * 6.2831853))), 1e-4), fine = smoothstep(0.55, 0.09, wide), e = clamp(wide * 0.8, 0.02, 0.25);
        float h = CordSkin(k, v, kind, seed, fine);
        float hs = (CordSkin(k + e * 0.5, v, kind, seed, fine) - h) / e, hv = (CordSkin(k, v + e / 6.2831853, kind, seed, fine) - h) / e;
        float far = smoothstep(1.5, 0.35, wide);
        N = normalize(N - (T * clamp(hs, -2.0, 2.0) + B * clamp(hv, -2.0, 2.0)) * far * (screen || kind > 0.5 ? 1.0 : 0.9));
        if (kind > 0.5)
        {
            base = lerp(float3(0.115, 0.078, 0.050), float3(0.250, 0.185, 0.122), smoothstep(0.35, 0.68, g.g * 0.6 + g2.r * 0.4));
            groove = 0.62 + 0.38 * smoothstep(-0.10, 0.10, h);
        }
        else
        {
            float over, which, c = Strand(k, v, over, which);
            groove = lerp(1.0, lerp(0.16, 1.0, smoothstep(0.10, 0.85, c)), far);
            float grime = smoothstep(0.42, 0.70, g.r * 0.6 + g.b * 0.4);
            base = Fibres[int(h1.z)] * (0.80 + 0.40 * g2.g) * (0.92 + 0.16 * Hash(float2(which, seed)));
            base *= lerp(1.0, 0.55, grime * 0.7) * lerp(float3(0.78, 0.70, 0.62), float3(1, 1, 1), smoothstep(0.2, 0.9, c));   // dirt stays in the lay
            base = lerp(base, base * 1.35 + 0.02, smoothstep(0.62, 0.80, g2.b) * c * fine * 0.7);                                // bleached fibres
            gloss = 0.07; fuzz = 0.55;
        }
    }
    float3 tint = Lin(h2.rgb), hue = lerp(tint / max(Luma(tint), 0.04), float3(1, 1, 1), 0.20);      // dyed: a little duller and a good deal darker than the colour asked for
    base = lerp(base, Luma(base) * hue * 0.62, h2.w * 0.92);

    float ao = groove * lerp(0.22, 1.0, open);
    if (!screen) ao *= lerp(0.55, 1.0, smoothstep(0.0, 0.18, i.p.y - h0.w));
    float ndl = dot(N, key), ndv = saturate(dot(N, V)), sky = 0.5 + 0.5 * dot(N, up), wrap = saturate((ndl + 0.22) / 1.22);
    float3 col = base * light * (0.95 * (0.30 + 0.70 * sky) * ao + 1.75 * wrap * wrap * lerp(ao, 1.0, 0.25) * lerp(0.35, 1.0, open));
    // the down on it catches the light at its edge; and the fibres shine a little along their length
    col += base * light * fuzz * pow(1.0 - ndv, 3.0) * (0.35 + 0.65 * sky) * ao;
    float3 H = normalize(key + V); float th = dot(T, H);
    col += light * lerp(base, float3(1, 1, 1), 0.25) * gloss * pow(sqrt(saturate(1.0 - th * th)), 26.0) * saturate(ndl + 0.2) * ao * 2.2;

    float film = saturate(i.s.w) * smoothstep(0.20, 0.60, 0.30 + 0.55 * saturate(i.s.w) + (g.g - 0.5) * 0.8);
    if (film > 0.0)
    {
        float3 slime = Lin(h3.rgb), Nw = normalize(lerp(N, normalize(i.n), 0.7));
        float shine = pow(saturate(dot(Nw, H)), 220.0) * 2.2 + pow(1.0 - saturate(dot(Nw, V)), 4.0) * 0.30;
        col = lerp(col, lerp(col * lerp(float3(1, 1, 1), slime * 1.6, 0.8), slime * light * (0.35 + 0.65 * wrap) * ao, 0.60) + light * shine * 0.6, film * 0.92);
    }
    col = Shoulder(max(col, 0.0));
    return float4(sqrt(saturate(col)) * alpha, alpha);
}
