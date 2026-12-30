
// ================================================================ Tentacle.hlsl
// Compiled as the tail of Fx.hlsl and Afflict.hlsl (FxRenderer joins the three). Real meshes with a depth buffer of their own: a parasite's
// arm, with two rows of cups down its belly and a warty spine of knuckles down its back. The same arm stands in the world (yalms, hidden
// by whatever is in front) or hangs over the screen (pixels, z toward the viewer). FxBatch.Tentacle packs it:
//   header  0 rows, seed, on the screen 1, height of the ground   1 alpha, wetness, agitation, first cup's texel   2 tint, how far it is tinted   3 slime tint, slime
//   rows    from the tip to the root: place, radius | toward the belly, distance from the tip in radii
//   cups    row, side, size in radii, its own number
// Everything on the skin is laid out in (k, phi): distance from the tip in local radii, and angle from the belly line. So it all shrinks toward the tip.

Texture2D<float4> FleshData : register(t11);
Texture2D<float4> FleshTex  : register(t12);   // the finished picture: square root of premultiplied light, coverage

float4 Fl(uint t) { return FleshData.Load(int3(t & 1023, t >> 10, 0)); }

static const uint TubeSectors = 32, CupSectors = 22;
static const float TubeRings = 200.0;
static const float CupAngle = 0.52;            // of each row of cups, from the belly line

struct Arm { float3 p, belly, along; float r, k; };

Arm ArmAt(uint first, float n, float x)
{
    x = clamp(x, 0.0, n - 1.001);
    int i = int(x); float f = x - i;
    uint a = first + 4 + 2 * uint(max(i - 1, 0)), b = first + 4 + 2 * uint(i), c = b + 2, d = first + 4 + 2 * uint(min(i + 2, int(n) - 1));
    float4 pa = Fl(a), pb = Fl(b), pc = Fl(c), pd = Fl(d), bb = Fl(b + 1), bc = Fl(c + 1);
    Arm o;
    float3 m0 = (pc.xyz - pa.xyz) * 0.5, m1 = (pd.xyz - pb.xyz) * 0.5;
    float f2 = f * f, f3 = f2 * f;
    o.p = (2 * f3 - 3 * f2 + 1) * pb.xyz + (f3 - 2 * f2 + f) * m0 + (3 * f2 - 2 * f3) * pc.xyz + (f3 - f2) * m1;
    float3 t = (6 * f2 - 6 * f) * (pb.xyz - pc.xyz) + (3 * f2 - 4 * f + 1) * m0 + (3 * f2 - 2 * f) * m1;
    o.along = normalize(t + float3(0, 1e-7, 0));
    float3 y = lerp(bb.xyz, bc.xyz, f);
    o.belly = normalize(y - o.along * dot(y, o.along) + 1e-6);
    o.r = lerp(pb.w, pc.w, f); o.k = lerp(bb.w, bc.w, f);
    return o;
}

// angle from the middle of the back, 0 there and pi at the belly
float FromBack(float phi) { return abs(phi - 3.14159265); }
// a run of knuckles down the back, no two alike
float Knuckle(float k, float seed, out float id)
{
    float x = k / 1.22 + 0.16 * sin(k * 0.71 + seed);
    id = floor(x);
    float f = frac(x) - 0.5, h = Hash(float2(id, seed));
    float u = saturate(1.0 - f * f * 4.0);
    return u * (1.5 - 0.5 * u) * (0.78 + 0.34 * h);                                               // round like a vertebra under skin, dipping softly between
}
// the large forms: what the mesh itself is bent to
float Form(float k, float phi, float seed)
{
    float back = FromBack(phi), id, kn = Knuckle(k, seed, id);
    float h = -0.13 * smoothstep(1.0, 0.0, 3.14159265 - back);                                   // the belly is flat
    h += 0.13 * exp(-back * back * 2.6);                                                          // the spine stands up
    float narrow = back / (0.50 + 0.08 * Hash(float2(id, seed + 3.0)));
    h += 0.40 * kn * exp(-narrow * narrow);                                                       // and each bone in it pushes the flesh up
    float id2, rib = Knuckle(k + back * 0.42, seed, id2);                                         // ribs run down from them, forward
    h += 0.065 * (rib - 0.5) * smoothstep(0.15, 0.5, back) * smoothstep(1.75, 0.8, back);
    h += 0.05 * sin(k * 0.83 + phi + seed) * sin(k * 0.37 - phi * 2.0);                           // muscle
    return h;
}
// domes of many sizes: x height, y how near the middle of one, z its number
float3 Warts(float k, float phi, float seed)
{
    const float around = 13.0;
    float2 q = float2(k * around / 6.2831853, phi / 6.2831853 * around), i = floor(q), f = q - i;
    float3 best = 0;
    [loop] for (int y = -1; y <= 1; y++) [loop] for (int x = -1; x <= 1; x++)
    {
        float2 c = i + float2(x, y), w = float2(c.x + seed * 7.0, fmod(c.y + around, around));
        float h1 = Hash(w), h2 = Hash(w + 17.3), h3 = Hash(w + 41.9);
        float rad = 0.15 + 0.45 * h3 * h3, d = length(float2(x, y) + 0.2 + 0.6 * float2(h1, h2) - f) / rad;
        float u = saturate(1.0 - d * d), dome = u * sqrt(u) * rad * step(0.30, h2);          // round, and running out smoothly into the skin
        if (dome > best.x) best = float3(dome, 1.0 - d, h1);
    }
    return best;
}
float WartsWhere(float phi) { float back = FromBack(phi); return smoothstep(1.95, 0.9, back) * (0.55 + 0.45 * smoothstep(1.1, 0.35, back)); }
float Skin(float k, float phi, float seed, float fine)
{
    float h = Form(k, phi, seed) + Warts(k, phi, seed).x * 0.30 * WartsWhere(phi) * fine;
    // creases across the belly side, and pores
    float side = 1.0 - WartsWhere(phi), n = Noise4(float2(phi / 6.2831853 * 2.0, k * 0.11 + seed)).r;
    h += (abs(sin(k * 5.3 + n * 7.0)) - 0.6) * 0.022 * side * fine;
    h += (Noise4(float2(phi / 6.2831853 * 3.0, k * 0.47 + seed)).b - 0.5) * 0.05 * fine;
    return h;
}

struct FV
{
    float4 pos : SV_Position;
    float3 p : TEXCOORD0;                      // world, or screen pixels
    float3 n : TEXCOORD1;
    float3 along : TEXCOORD2;
    float4 s : TEXCOORD3;                      // k, phi, radius | cup: place on its profile, angle, radius of the arm
    float4 o : TEXCOORD4;                      // distance along the view, cup 1, its number, shut 0..1
    nointerpolation uint first : TEXCOORD5;
};

float4 FleshClip(float3 p, float4 h0, out float dist)
{
    [branch] if (h0.z > 0.5) { dist = 0.0; return float4(ToClip(p.xy).xy, 0.5 + p.z / 16384.0, 1.0); }
    float4 c = ClipOf(p);
    dist = c.w;
    return c;
}

FV VSTentacle(uint id : SV_VertexID)
{
    FV o;
    uint first = uint(Misc.z);
    float4 h0 = Fl(first);
    uint ring = id / (TubeSectors + 1), sector = id % (TubeSectors + 1);
    Arm a = ArmAt(first, h0.x, ring / TubeRings * (h0.x - 1.0));
    float phi = sector * 6.2831853 / TubeSectors, cap = sqrt(saturate(1.0 - pow(1.0 - saturate(a.k / 1.3), 2.0)));
    float3 side = cross(a.along, a.belly), n = a.belly * cos(phi) + side * sin(phi);
    o.p = a.p + n * (a.r * cap * (1.0 + Form(a.k, phi, h0.y)));
    o.n = normalize(n - a.along * (1.0 - cap)); o.along = a.along;
    o.s = float4(a.k, phi, a.r, 0); o.o = 0; o.first = first;
    o.pos = FleshClip(o.p, h0, o.o.x);
    return o;
}

static const float2 Cup[11] = { float2(0.66, -0.12), float2(0.72, 0.10), float2(0.84, 0.28), float2(0.97, 0.42), float2(1.02, 0.54), float2(0.96, 0.64),
                                float2(0.84, 0.65), float2(0.72, 0.55), float2(0.58, 0.36), float2(0.32, 0.22), float2(0.0, 0.18) };

FV VSCup(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    FV o;
    uint first = uint(Misc.z);
    float4 h0 = Fl(first), h1 = Fl(first + 1), c = Fl(uint(h1.w) + inst);
    uint ring = id / (CupSectors + 1), sector = id % (CupSectors + 1);
    Arm a = ArmAt(first, h0.x, c.x);
    float phi = c.y * CupAngle, ang = sector * 6.2831853 / CupSectors;
    float3 side = cross(a.along, a.belly), n = a.belly * cos(phi) + side * sin(phi), across = cross(a.along, n);
    float cap = sqrt(saturate(1.0 - pow(1.0 - saturate(a.k / 1.3), 2.0)));
    // each opens and closes a little in its own time, and faster when the arm is roused
    float shut = saturate(0.30 + 0.30 * sin(Misc.x * (0.9 + 1.7 * c.w) + c.w * 40.0) + 0.25 * h1.z * sin(Misc.x * 7.0 + a.k));
    float2 q = Cup[ring], q0 = Cup[max(int(ring) - 1, 0)], q1 = Cup[min(ring + 1, 10)];
    q.x *= lerp(1.0, 0.90, shut * (ring > 3 ? 1.0 : 0.3)); q.y *= lerp(0.92, 1.14, shut);
    float R = c.z * a.r, wob = 1.0 + 0.045 * sin(ang * 3.0 + c.w * 30.0) + 0.02 * sin(ang * 7.0 + c.w * 11.0);
    float3 out_ = a.along * cos(ang) + across * sin(ang);
    o.p = a.p + n * (a.r * cap * (0.97 + Form(a.k, phi < 0.0 ? phi + 6.2831853 : phi, h0.y))) + (out_ * q.x * wob + n * q.y * 0.92) * R;
    float2 t = q1 - q0;
    o.n = normalize(out_ * t.y - n * t.x + n * 1e-4); o.along = a.along;
    o.s = float4(ring, ang, a.r, a.k); o.o = float4(0, 1, c.w, shut); o.first = first;
    o.pos = FleshClip(o.p, h0, o.o.x);
    return o;
}

// sRGB-ish picks, squared to linear
static const float3 Hide = float3(0.070, 0.135, 0.034), HideDark = float3(0.014, 0.034, 0.016), Belly = float3(0.330, 0.400, 0.150),
                    Taut = float3(0.190, 0.265, 0.082), Pus = float3(0.560, 0.540, 0.130), Lip = float3(0.500, 0.530, 0.230), Throat = float3(0.060, 0.052, 0.022);

// The light of the place about an arm, from its surroundings at large. SnowLight keeps the detail of what lies behind the pixel,
// which is right for a cover on the ground, but on an arm in front of it that detail slides over the hide and looks like glass.
float3 FleshLight(float2 px)
{
    // a ring of wide taps, so that no edge behind the arm is left in it
    float r = Screen.y * 0.13;
    float3 l = 0.0;
    [unroll] for (int k = 0; k < 6; k++) { float a = k * 1.0471976; l += Scene(clamp(px + r * float2(cos(a), sin(a)), 0.0, Screen.xy), 7.0); }
    l = l / 6.0 * 0.76 + Scene(Screen.xy * float2(0.5, 0.35), 7.0) * 0.24;
    float lum = max(Luma(l), 1e-4);
    return lerp(float3(1, 1, 1), l / lum, 0.10) * min(pow(lum, 0.44) * 1.72, 0.98);
}

float4 PSTentacle(FV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    uint first = i.first;
    float4 h0 = Fl(first), h1 = Fl(first + 1), h2 = Fl(first + 2), h3 = Fl(first + 3);
    bool screen = h0.z > 0.5;
    float seed = h0.y, alpha = h1.x, dist = i.o.x;
    if (!screen)
    {
        // hidden by what stands in front of it, and gone before it fills the lens
        float3 there;
        if (SurfaceAt(px, there)) alpha *= saturate((ClipOf(there).w - dist) / 0.012 + 1.0);
        alpha *= smoothstep(0.35, 0.9, dist);
    }
    if (alpha < 0.004) discard;

    float3 V = screen ? float3(0, 0, 1) : normalize(WEye.xyz - i.p), key = screen ? normalize(KeyDir.xyz + float3(0, -0.35, 0)) : KeyWorld(), up = screen ? float3(0, -1, 0) : float3(0, 1, 0);
    float3 N0 = normalize(i.n), T = normalize(i.along - N0 * dot(i.along, N0)), B = cross(T, N0), N = N0, albedo;
    float ao = 1.0, wet = h1.y, rough = 0.34, glowThrough = 0.0;
    [branch] if (i.o.y < 0.5)
    {
        float k = i.s.x, phi = i.s.y, w = max(fwidth(k), 0.004), fine = smoothstep(0.55, 0.12, w), e = max(w * 0.7, 0.018);
        float h = Skin(k, phi, seed, fine), hk = (Skin(k + e, phi, seed, fine) - h) / e, hp = (Skin(k, phi + e, seed, fine) - h) / e;
        N = normalize(N0 - T * hk - B * hp / (1.0 + h));
        float back = FromBack(phi), id, kn = Knuckle(k, seed, id);
        float3 wart = Warts(k, phi, seed) * WartsWhere(phi);
        float4 blot = Noise4(float2(phi / 6.2831853, k * 0.045 + seed * 0.3)), grain = Noise4(float2(phi / 6.2831853 * 3.0, k * 0.23 + seed));
        float mottle = smoothstep(0.36, 0.66, blot.r * 0.65 + grain.g * 0.35);
        albedo = lerp(HideDark, Hide, mottle);
        albedo = lerp(albedo, Belly * (0.75 + 0.4 * grain.r), smoothstep(1.75, 2.45, back + (blot.g - 0.5) * 0.9));
        // the hide is drawn taut and pale over each bone, and never broken; warts come to a pale, festering head
        float taut = smoothstep(0.35, 0.95, kn) * smoothstep(0.80, 0.10, back + (grain.r - 0.5) * 0.30);
        albedo = lerp(albedo, Taut * (0.55 + 0.7 * grain.g), taut * 0.62);
        float head = smoothstep(0.35, 0.85, wart.y);
        albedo = lerp(albedo, lerp(Hide * 2.0, Pus, step(0.45, wart.z) * smoothstep(0.55, 0.95, wart.y)), head * 0.80);
        albedo *= lerp(1.0, 0.55, smoothstep(0.22, 0.0, wart.y) * step(0.001, wart.x));
        // dark veins under the paler skin
        float vein = smoothstep(0.055, 0.0, abs(Noise4(float2(phi / 6.2831853 + k * 0.006, k * 0.055 + seed * 1.7)).g - 0.5));
        albedo = lerp(albedo, float3(0.022, 0.060, 0.045), vein * 0.55 * smoothstep(1.0, 1.9, back));
        ao = saturate(0.62 + (h - Form(k, phi, seed)) * 4.0 + 0.55 * (kn - 0.45) * exp(-back * back * 5.0));
        // shade between the cups
        float belly = 3.14159265 - back;
        ao *= lerp(1.0, 0.50, smoothstep(1.05, 0.55, belly));
        rough = lerp(0.34, 0.48, max(taut * 0.4, head)); wet *= lerp(1.0, 0.45, WartsWhere(phi));
        wet *= 0.55 + 0.45 * smoothstep(0.35, 0.65, blot.b + 0.3 * grain.r);
        glowThrough = smoothstep(1.3, 0.2, k * 0.12);
    }
    else
    {
        float ring = i.s.x, ang = i.s.y, h9 = sin(ang * 11.0 + i.o.z * 20.0);
        float inside = smoothstep(6.3, 8.2, ring), lip = smoothstep(2.6, 4.6, ring) * (1.0 - inside);
        N = normalize(N0 + (screen ? float3(0, 0, 0) : float3(0, 0, 0)) + T * h9 * 0.16 * (inside + 0.35 * lip) * sin(ang) - B * h9 * 0.16 * (inside + 0.35 * lip) * cos(ang));
        albedo = lerp(Belly * 0.72, Lip * (0.86 + 0.24 * frac(i.o.z * 7.0)), lip);
        albedo = lerp(albedo, Throat, inside);
        albedo *= 1.0 - 0.22 * saturate(h9) * (1.0 - lip);
        ao = lerp(lerp(0.40, 1.0, smoothstep(0.2, 3.4, ring)), 0.34, smoothstep(7.0, 9.6, ring));
        rough = 0.24; wet = saturate(wet * 1.15);
        glowThrough = 0.5 * lip;
    }

    // a tint takes the hide and the flesh, and leaves the lights and darks where they were
    float lum = Luma(albedo);
    float3 tint = Lin(h2.rgb), hue = tint / max(Luma(tint), 0.04);
    albedo = lerp(albedo, lum * lerp(hue, float3(1, 1, 1), 0.12), h2.w * 0.88);

    if (!screen) ao *= lerp(0.35, 1.0, smoothstep(-0.02, 0.45, i.p.y - h0.w));
    float3 light = Misc.y > 0.5 ? FleshLight(px) : float3(0.55, 0.55, 0.55);
    light = max(light, 0.035);
    float ndl = dot(N, key), ndv = saturate(dot(N, V)), wrap_ = saturate((ndl + 0.30) / 1.30), sky = 0.5 + 0.5 * dot(N, up);
    float3 col = albedo * light * (0.62 * (0.35 + 0.65 * sky) * ao + 1.25 * wrap_ * wrap_ * lerp(ao, 1.0, 0.35));
    // light that has been through it comes out yellow-green, at the edge of the shade and through thin tips
    col += albedo * float3(0.75, 0.95, 0.22) * light * (0.34 * exp(-ndl * ndl * 9.0) + 0.55 * glowThrough * pow(saturate(1.0 - ndv), 2.0));

    // wet: a broad sheen of the skin and a sharp one of the slime over it, which also mirrors the place around
    float3 Hf = normalize(key + V);
    float nh = saturate(dot(normalize(lerp(N, N0, 0.35)), Hf)), nhs = saturate(dot(normalize(lerp(N, N0, 0.45)), Hf));
    rough = min(0.75, rough + 0.8 * saturate(length(fwidth(N)) - 0.10));     // what is too fine to see shines as one
    float a2 = rough * rough * rough * rough, dn = nh * nh * (a2 - 1.0) + 1.0;
    float s1 = min(a2 / (dn * dn), 9.0) * 0.040, s2 = pow(nhs, 340.0) * 2.6;
    float fres = 0.035 + 0.965 * pow(1.0 - ndv, 5.0);
    float3 slime = lerp(float3(1, 1, 1), Lin(h3.rgb) / max(Max3(Lin(h3.rgb)), 0.05), 0.55 * h3.w);
    col += light * (s1 + s2 * wet) * step(0.0, ndl + 0.1) * lerp(ao, 1.0, 0.4) * slime;
    if (Misc.y > 0.5)
    {
        float3 R = reflect(-V, N);
        float2 lean = screen ? R.xy : float2(dot(R, CamR.xyz), -dot(R, CamU.xyz));
        col += Scene(clamp(px + lean * Screen.y * 0.45, 0.0, Screen.xy), 5.0) * fres * wet * ao * 0.95 * slime;
    }
    col = lerp(col, col * slime + light * Lin(h3.rgb) * 0.05, h3.w * 0.6 * wet);
    col = Shoulder(col);
    return float4(sqrt(saturate(col)) * alpha, alpha);
}

// the finished meshes, laid into the layer
float4 PSFlesh(VA i) : SV_Target
{
    float4 c = FleshTex.Load(int3(int2(i.pos.xy), 0));
    if (c.a <= 0.002) discard;
    float3 s = c.rgb / c.a;
    float a = c.a * Row(i.inst, 0).y;
    return float4(s * s * a, a);
}

// Ground an arm has come up through: a wet hole with torn sods round it, and the rot creeping out from it. The arms' own shadows lie here too.
// d3 foot, reach. d4 how open, how far the rot has crept, seed, arms. d5 each arm's first texel
float4 PSBurrow(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float3 d = p - d3.xyz;
    if (abs(d.y) > 0.7 || length(d.xz) > d3.w * 3.2) return 0;
    float3 lx, n = NormalAt(px, p);
    float own = 0.0;
    if (WBody.w > 0.0) own = smoothstep(0.10, 0.02, BodyDist(p, lx)) * smoothstep(0.03, 0.08, p.y - WBody.y);
    float level = smoothstep(0.70, 0.30, abs(d.y)) * smoothstep(0.35, 0.75, n.y) * (1.0 - own) * a.y;
    if (level < 0.003) return 0;

    // shadows of the arms, softer the higher they are
    float shade = 0.0;
    int arms = int(d4.w);
    [loop] for (int m = 0; m < arms; m++)
    {
        uint first = uint(d5[m]); float4 h0 = Fl(first); int rows = int(h0.x);
        float s = 0.0;
        [loop] for (int r = 1; r < rows; r += 4)
        {
            float4 q = Fl(first + 4 + 2 * r);
            float up = max(q.y - p.y, 0.0), wide = q.w * 1.25 + 0.05 + up * 0.38;
            float2 off = q.xz - p.xz;
            s = max(s, exp(-dot(off, off) / (wide * wide)) * q.w / wide * exp(-up * 0.9));
        }
        shade = 1.0 - (1.0 - shade) * (1.0 - s * 0.85 * Fl(first + 1).x);
    }

    shade *= smoothstep(3.2, 2.2, length(d.xz) / d3.w);      // running out before the piece of ground that is drawn does

    float2 q2 = p.xz + d4.z;
    float rag = Fbm3(float3(q2 * 5.5, 3.0));
    float rr = length(d.xz) / d3.w + (rag - 0.5) * 0.55, open = max(d4.x, 0.05), there = step(0.02, d4.x);
    float hole = smoothstep(0.62, 0.40, rr / open) * there, torn = smoothstep(1.35, 0.75, rr / open) * there;
    // Laid over the ground as thinly as each thing covers it, and never as a copy of the ground: that would show as a disc.
    float4 lay = float4(0, 0, 0, shade * 0.80);
    // damp earth round the rim, and cracks that run out from it, each to its own length, thinning to nothing
    float damp = smoothstep(2.1, 0.7, rr + (rag - 0.5) * 1.2) * d4.y * 0.34;
    lay = float4(lay.rgb * (1.0 - damp), damp + lay.a * (1.0 - damp));
    float3 light = SnowLight(px), key = KeyWorld(), V = normalize(WEye.xyz - p);
    float ang = atan2(d.z, d.x), bend = (Fbm3(float3(q2 * 4.0, 5.0)) - 0.5) * 1.5, turn = ang + bend * smoothstep(0.5, 2.5, rr);
    float around = turn / 6.2831853 * 9.0, ray = floor(around), h1 = Hash(float2(fmod(ray + 18.0, 9.0), d4.z)), h2 = Hash(float2(fmod(ray + 18.0, 9.0), d4.z + 5.0));
    float len = lerp(1.2, 2.9, h1) * d4.y, off = abs(frac(around) - 0.3 - 0.4 * h2) / 9.0 * 6.2831853 * rr;      // sideways from the crack, in reaches
    float wide = 0.075 * saturate(1.0 - rr / max(len, 0.01)) * step(0.2, h2 + h1), soft = 0.02 + fwidth(rr) * 0.7;
    float crack = smoothstep(wide + soft, max(wide - soft, 0.0), off) * saturate(wide / 0.02);
    lay = lerp(lay, float4(float3(0.016, 0.014, 0.010) * light, 1.0), crack * 0.88);
    [branch] if (torn > 0.0)
    {
        float e = 0.012, fineN = Fbm3(float3(q2 * 23.0, 8.0));
        float2 g = float2(Fbm3(float3((q2 + float2(e, 0)) * 5.5, 3.0)) - rag, Fbm3(float3((q2 + float2(0, e)) * 5.5, 3.0)) - rag) / e;
        float3 sod = normalize(float3(-g.x * 0.42, 1.0, -g.y * 0.42) + (fineN - 0.5) * 0.7);
        float3 earth = float3(0.105, 0.066, 0.045) * light * (0.35 + 1.0 * saturate(dot(sod, key))) * (0.5 + fineN);
        // wet with what came up through it
        float3 slick = lerp(float3(0.30, 0.36, 0.16), Lin(c.rgb) / max(Max3(Lin(c.rgb)), 0.05) * 0.4, c.a);
        float gloss = pow(saturate(dot(normalize(sod + float3(0, 0.6, 0)), normalize(key + V))), 60.0) * 0.5 + pow(1.0 - saturate(V.y), 4.0) * 0.06;
        earth = (earth + slick * light * gloss) * (1.0 - shade * 0.80);
        lay = lerp(lay, float4(earth, 1.0), torn * smoothstep(0.30, 0.55, fineN + torn * 0.45) * 0.92);
    }
    lay = lerp(lay, float4(0.012, 0.007, 0.009, 1.0), hole);
    return lay * level;
}
