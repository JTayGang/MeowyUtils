
// ================================================================ Chain.hlsl
// Compiled as the tail of Fx.hlsl, Afflict.hlsl, Tentacle.hlsl and Flood.hlsl. Forged iron as meshes, in the tentacles' pass and depth buffer: links, the
// cuffs they end in and the stakes they are made fast to. In the world (yalms) or over the screen (pixels, z toward the viewer). FxBatch.Iron packs it:
//   header  0 pieces, seed, on the screen 1, height of the ground   1 alpha   2 tint, how far it is tinted   3 slime tint
//   pieces  four texels each
//     link    middle, outer length | along, seed | across (in its plane), rust | film, tone
//     cuff    middle, inner radius | the limb's way, width | toward the chain, how far open 0..1 | film, tone, thickness, rust
//     stake   where it meets the ground, radius | its way up, height | any way across, seed | film, tone, how deep, rust
// Every surface is laid out in (s, v): once along it and once round it, both 0..1 and both closed, so that no noise has a seam.

static const uint LinkSectors = 16, CuffSectors = 64, StakeSectors = 24;
static const float LinkRings = 56.0, CuffRings = 28.0;
// a link, in its own outer lengths: radius of the bar, half its axis, half its width, middle of its caps
static const float LkR = 0.100, LkA = 0.400, LkW = 0.245, LkC = 0.155;
static const float LkRound = 2.1594;          // once along the bar

struct IV
{
    float4 pos : SV_Position;
    float3 p : TEXCOORD0;
    float3 n : TEXCOORD1;
    float3 t : TEXCOORD2;                     // the way s runs
    float4 s : TEXCOORD3;                     // s, v, how near an end of the link 0..1, facing in at its hole -1..1
    float4 o : TEXCOORD4;                     // distance along the view, rust, tone, film
    float4 m : TEXCOORD5;                     // lengths of s and v in bar radii, kind, seed
    nointerpolation uint first : TEXCOORD6;
};

// the centre line of a link and the way out of it, s from the middle of the + end
void LinkAt(float s, out float2 c, out float2 n)
{
    float q = 1.5707963 * LkW, d = frac(s) * LkRound, a;
    if (d < q) { a = d / LkW; n = float2(cos(a), sin(a)); c = float2(LkC, 0) + n * LkW; }
    else if (d < q + 2 * LkC) { n = float2(0, 1); c = float2(LkC - (d - q), LkW); }
    else if (d < 3 * q + 2 * LkC) { a = 1.5707963 + (d - q - 2 * LkC) / LkW; n = float2(cos(a), sin(a)); c = float2(-LkC, 0) + n * LkW; }
    else if (d < 3 * q + 4 * LkC) { n = float2(0, -1); c = float2(-LkC + (d - 3 * q - 2 * LkC), -LkW); }
    else { a = 4.7123890 + (d - 3 * q - 4 * LkC) / LkW; n = float2(cos(a), sin(a)); c = float2(LkC, 0) + n * LkW; }
}

// what the smith left: the large unevenness, which the mesh is bent to as well. In bar radii
float Forged(float s, float v, float kind, float seed)
{
    if (kind > 0.5) return 0.0;
    float w = 6.2831853;
    float h = 0.050 * sin(s * w * 2.0 + seed) + 0.035 * sin(s * w * 5.0 + seed * 3.1) + 0.030 * sin(v * w * 2.0 + s * w + seed * 1.7);
    float at = (s - 0.25) / 0.030;            // where the bar was closed and welded
    return h + 0.17 * exp(-at * at) * (0.75 + 0.25 * sin(v * w * 3.0 + seed));
}
float IronSkin(float s, float v, float kind, float seed, float fine)
{
    float2 q = kind < 0.5 ? float2(s * 3.0, v) : kind < 1.5 ? float2(s * 4.0, v * 2.0) : float2(s, v * 2.0);
    float4 a = Noise4(q * float2(0.34, 0.34) * 3.0 + seed * 0.37);
    float h = Forged(s, v, kind, seed) + (a.r - 0.5) * 0.20;                                      // hammered
    float4 b = Noise4(q * 3.0 + seed * 0.71);
    h += (b.g - 0.5) * 0.10 * fine;
    h -= 0.085 * smoothstep(0.56, 0.74, b.r) * fine;                                              // pitted
    h += (Noise4(q * 8.0 + seed).b - 0.5) * 0.045 * fine;                                         // scale
    return h;
}

IV IronOut(IV o, float4 h0)
{
    o.pos = FleshClip(o.p, h0, o.o.x);
    return o;
}

IV VSLink(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    IV o;
    uint first = uint(Misc.z), at = first + 4 + inst * 4;
    float4 h0 = Fl(first), a = Fl(at), b = Fl(at + 1), c = Fl(at + 2), d = Fl(at + 3);
    uint ring = id / (LinkSectors + 1), sector = id % (LinkSectors + 1);
    float s = ring / LinkRings, v = sector / float(LinkSectors), ang = v * 6.2831853;
    float2 q, n; LinkAt(s, q, n);
    float3 X = b.xyz, Y = c.xyz, Z = cross(X, Y), away = X * n.x + Y * n.y;
    float end = saturate((abs(q.x) - LkC) / LkW);
    float r = LkR * (1.0 + Forged(s, v, 0.0, b.w)) * (1.0 - 0.07 * end * saturate(-cos(ang)));    // worn thin where the next one hangs
    o.n = away * cos(ang) + Z * sin(ang);
    o.p = a.xyz + (X * q.x + Y * q.y + o.n * r) * a.w;
    o.t = X * -n.y + Y * n.x;
    o.s = float4(s, v, end, -cos(ang)); o.o = float4(0, c.w, d.y, d.x); o.m = float4(LkRound / LkR, 6.2831853, 0, b.w); o.first = first;
    return IronOut(o, h0);
}

// a cuff cut across its band: x along the limb -1..1, y out from the skin in thicknesses; rolled edges
float2 Band(float v)
{
    float a = v * 6.2831853, c = cos(a), s = sin(a);
    float2 q = float2(sign(c) * pow(abs(c), 0.40), sign(s) * pow(abs(s), 0.55));
    float lip = smoothstep(0.62, 0.92, abs(q.x)) * saturate(q.y);
    return float2(q.x, q.y * 0.5 + 0.5 + lip * 0.55);
}

IV VSCuff(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    IV o;
    uint first = uint(Misc.z), at = first + 4 + inst * 4;
    float4 h0 = Fl(first), a = Fl(at), b = Fl(at + 1), c = Fl(at + 2), d = Fl(at + 3);
    uint sector = id / 29, ring = id % 29;                                                       // CuffRings + 1 to a sector
    // two halves on a hinge: the first runs round the chain's side, the second round the far one
    bool chainSide = sector <= CuffSectors / 2;
    float turn = chainSide ? -1.5707963 + sector * 3.1415927 / 32.0 : 1.5707963 + (sector - 33.0) * 3.1415927 / 31.0;
    float v = ring / CuffRings;
    float3 X = b.xyz, Y = c.xyz, Z = cross(X, Y);
    float hinge = exp(-pow((abs(turn) - 1.5707963) / 0.16, 2.0)) + exp(-pow((turn - 4.7123890) / 0.16, 2.0));
    float2 q = Band(v), q0 = Band(v - 0.012), q1 = Band(v + 0.012), dq = (q1 - q0) * float2(b.w * 0.5, d.z);
    float2 nq = normalize(float2(dq.y, -dq.x) + 1e-7);                                           // along, out
    float swing = c.w * (chainSide ? 0.62 : -0.62), sw, cw; sincos(swing, sw, cw);
    float2 dir = float2(cos(turn), sin(turn));                                                    // toward the chain, and the hinge's way
    float2 pt = dir * (a.w + q.y * d.z * (1.0 + 0.9 * hinge * step(0.5, q.y)));
    float2 pin = float2(0.0, a.w + d.z);
    pt -= pin; pt = float2(pt.x * cw - pt.y * sw, pt.x * sw + pt.y * cw) + pin;
    float2 out2 = float2(dir.x * cw - dir.y * sw, dir.x * sw + dir.y * cw);
    float3 away = Y * out2.x + Z * out2.y;
    o.p = a.xyz + X * (q.x * b.w * 0.5) + Y * pt.x + Z * pt.y;
    o.n = normalize(X * nq.x + away * nq.y);
    o.t = cross(X, away);
    float s = (turn + 1.5707963) / 6.2831853;
    o.s = float4(s, v, q.x, q.y); o.o = float4(0, d.w, d.y, d.x);
    o.m = float4(6.2831853 * a.w / d.z, 2.0 * b.w / d.z + 2.0, 1, a.w / d.z); o.first = first;
    return IronOut(o, h0);
}

// from the top down: how thick, how high. A head beaten broad, then the shaft
static const float2 Stake[13] = { float2(0.0, 1.0), float2(0.95, 1.0), float2(1.42, 0.985), float2(1.62, 0.95), float2(1.60, 0.90), float2(1.34, 0.865), float2(1.0, 0.84),
                                  float2(0.95, 0.70), float2(0.97, 0.50), float2(0.98, 0.25), float2(0.96, 0.0), float2(0.88, -0.30), float2(0.10, -1.0) };

IV VSStake(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    IV o;
    uint first = uint(Misc.z), at = first + 4 + inst * 4;
    float4 h0 = Fl(first), a = Fl(at), b = Fl(at + 1), c = Fl(at + 2), d = Fl(at + 3);
    uint ring = id / (StakeSectors + 1), sector = id % (StakeSectors + 1);
    float v = sector / float(StakeSectors), ang = v * 6.2831853;
    float2 q = Stake[ring], q0 = Stake[max(int(ring) - 1, 0)], q1 = Stake[min(ring + 1, 12)];
    float3 X = b.xyz, Y = c.xyz, Z = cross(X, Y), away = Y * cos(ang) + Z * sin(ang);
    // a square bar with its corners beaten off; the head has spread unevenly
    float sq = 1.0 + 0.10 * cos(ang * 4.0), ragged = 1.0 + 0.10 * sin(ang * 3.0 + c.w) + 0.06 * sin(ang * 7.0 + c.w * 2.0);
    float r = a.w * q.x * lerp(sq, ragged, smoothstep(0.80, 0.90, q.y));
    float low = d.z;
    float2 dq = (q1 - q0) * float2(a.w, q.y < 0.0 ? low : b.w);
    o.p = a.xyz + X * (q.y < 0.0 ? q.y * low : q.y * b.w) + away * r;
    o.n = normalize(away * -dq.y + X * dq.x + X * (ring < 2 ? 1.0 : 0.0) + 1e-5);
    o.t = X;
    o.s = float4(q.y * 0.5, v, q.y, 0); o.o = float4(0, d.w, d.y, d.x); o.m = float4(2.0 * b.w / a.w, 6.2831853, 2, c.w); o.first = first;
    return IronOut(o, h0);
}

static const float3 Scaled = float3(0.150, 0.148, 0.152), Bare = float3(0.560, 0.540, 0.505), RustDark = float3(0.040, 0.019, 0.012), Rusty = float3(0.125, 0.050, 0.020), RustPale = float3(0.230, 0.112, 0.046);

float4 PSIron(IV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 h0 = Fl(i.first), h1 = Fl(i.first + 1), h2 = Fl(i.first + 2), h3 = Fl(i.first + 3);
    bool screen = h0.z > 0.5;
    float alpha = h1.x, dist = i.o.x, kind = round(i.m.z), seed = i.m.w;
    if (!screen)
    {
        float3 there;
        if (SurfaceAt(px, there)) alpha *= saturate((ClipOf(there).w - dist) / 0.012 + 1.0);
        alpha *= smoothstep(0.35, 0.9, dist);
    }
    if (alpha < 0.004) discard;

    float3 V = screen ? float3(0, 0, 1) : normalize(WEye.xyz - i.p), key = screen ? normalize(KeyDir.xyz + float3(0, -0.35, 0)) : KeyWorld(), up = screen ? float3(0, -1, 0) : float3(0, 1, 0);
    float3 N0 = normalize(i.n), T = normalize(i.t - N0 * dot(i.t, N0)), B = cross(N0, T);
    float s = i.s.x, v = i.s.y;
    // how much of a bar radius a pixel spans: what is finer than that is left out
    float wide = max(length(fwidth(float2(s * i.m.x, v * i.m.y))), 1e-4);
    float fine = smoothstep(0.50, 0.08, wide), e = clamp(wide * 0.8, 0.03, 0.25);
    float es = e / i.m.x, ev = e / i.m.y;
    float h = IronSkin(s, v, kind, seed, fine), hs = (IronSkin(s + es, v, kind, seed, fine) - h) / e, hv = (IronSkin(s, v + ev, kind, seed, fine) - h) / e;

    float ao = 1.0, wear = 0.0, groove = 0.0;
    float4 g1 = Noise4((kind < 0.5 ? float2(s * 2.0, v) : float2(s * 3.0, v)) + seed * 0.53), g2 = Noise4((kind < 0.5 ? float2(s * 7.0, v * 3.0) : float2(s * 9.0, v * 4.0)) + seed * 0.29);
    [branch] if (kind < 0.5)
    {
        // where the next link bears it is rubbed bright, and dark right under it
        float in_ = i.s.w, bear = smoothstep(0.25, 0.85, i.s.z) * smoothstep(-0.35, 0.55, in_);
        wear = bear * smoothstep(0.20, 0.55, g2.r * 0.5 + g1.g * 0.5 + bear * 0.25);
        wear = max(wear, 0.55 * smoothstep(0.35, 0.95, -in_) * smoothstep(0.52, 0.72, g1.b + h * 0.6));       // and on the outside, from being dragged
        ao = 1.0 - 0.62 * smoothstep(0.55, 1.0, i.s.z) * smoothstep(0.10, 0.95, in_) - 0.22 * smoothstep(0.0, 1.0, in_);
    }
    else if (kind < 1.5)
    {
        // the seam at the hinge and the clasp, and two rivets by each
        float side = abs(frac(s * 2.0 + 0.5) - 0.5) * 0.5 * i.m.x, outer = step(0.6, i.s.w);
        groove = smoothstep(0.16, 0.05, side) * outer;
        float2 r = float2(side - 1.5, (abs(i.s.z) - 0.42) * 2.6);
        float rd = length(r), dome = saturate(1.0 - rd * rd / 0.42) * outer;
        if (dome > 0.0) { float sg = (frac(s * 2.0 + 0.5) > 0.5 ? 1.0 : -1.0); hs += -1.5 * r.x * sg * step(rd, 0.65); N0 = normalize(N0 - T * (-r.x * sg * 1.1) * step(rd, 0.65)); }
        wear = max(0.75 * dome * dome, 0.45 * smoothstep(0.75, 0.95, abs(i.s.z)) * outer * smoothstep(0.42, 0.68, g1.g + h));
        ao = (1.0 - 0.55 * (smoothstep(0.62, 0.85, rd) * smoothstep(1.15, 0.80, rd)) * outer) * lerp(0.35, 1.0, smoothstep(0.0, 0.6, i.s.w)) * (1.0 - 0.75 * groove);
    }
    else
    {
        wear = 0.6 * smoothstep(0.88, 0.99, i.s.z) * smoothstep(0.40, 0.70, g1.g + h);           // the head, from the hammer
        ao = lerp(0.35, 1.0, smoothstep(0.0, 0.35, i.s.z));
    }
    float3 N = normalize(N0 - T * hs - B * hv);

    // rust sits in the hollows and on what is never rubbed
    float hollow = saturate(0.5 - h * 2.6), r0 = g1.r * 0.55 + g2.g * 0.30 + hollow * 0.42 + (i.o.y - 0.5) * 0.45;
    float rust = smoothstep(0.62, 0.86, r0 + 0.10 * (1.0 - ao)) * 0.92 * (1.0 - 0.92 * wear);
    float3 rustCol = lerp(RustDark, Rusty, smoothstep(0.30, 0.62, g2.r)); rustCol = lerp(rustCol, RustPale, smoothstep(0.60, 0.80, g2.b) * 0.6);
    float3 metal = lerp(Scaled * (0.72 + 0.55 * g1.a), Bare, wear) * i.o.z;

    // a tint takes the hue and leaves the lights and darks where they were
    float3 tint = Lin(h2.rgb), hue = lerp(tint / max(Luma(tint), 0.04), float3(1, 1, 1), 0.10);
    metal = lerp(metal, Luma(metal) * hue, h2.w * 0.90); rustCol = lerp(rustCol, Luma(rustCol) * hue * 1.2, h2.w * 0.90);

    float rough = lerp(lerp(0.36 + 0.14 * g2.a, 0.21, wear), 0.80, rust);
    rough = min(0.9, rough + 0.6 * saturate(length(fwidth(N)) - 0.12));                           // what is too fine to see shines as one
    float3 F0 = lerp(metal, float3(0.035, 0.032, 0.030), rust), diffuse = rustCol * rust + metal * 0.10 * (1.0 - rust);

    if (!screen) ao *= lerp(0.45, 1.0, smoothstep(-0.02, 0.22, i.p.y - h0.w));
    float cav = lerp(1.0, saturate(1.15 - hollow * 0.75), fine);
    float3 light = max(Misc.y > 0.5 ? FleshLight(px) : float3(0.55, 0.55, 0.55), 0.035);
    float ndl = dot(N, key), ndv = saturate(dot(N, V)), sky = 0.5 + 0.5 * dot(N, up);
    float3 H = normalize(key + V);
    float nh = saturate(dot(N, H)), lh = saturate(dot(key, H)), nl = saturate(ndl);
    float a2 = rough * rough * rough * rough, dn = nh * nh * (a2 - 1.0) + 1.0;
    float3 F = F0 + (1.0 - F0) * pow(1.0 - lh, 5.0);
    float3 col = diffuse * light * (0.75 * (0.30 + 0.70 * sky) * ao + 1.55 * nl) * cav;
    col += light * F * min(a2 / (dn * dn) / (4.0 * max(lh * lh, 0.12) * (rough + 0.5)), 7.0) * nl * 1.7 * lerp(ao, 1.0, 0.35);
    // the place mirrored in it: bright above, dark below, and what the picture has that way
    float3 R = reflect(-V, N), Fv = F0 + (max(1.0 - rough, F0) - F0) * pow(1.0 - ndv, 5.0);
    float ru = dot(R, up);
    float3 env = light * lerp(0.10, 1.05, smoothstep(-0.45 - rough * 0.4, 0.55 + rough * 0.5, ru));
    if (Misc.y > 0.5)
    {
        float2 lean = screen ? R.xy : float2(dot(R, CamR.xyz), -dot(R, CamU.xyz));
        env = env * 0.55 + Scene(clamp(px + lean * Screen.y * 0.40, 0.0, Screen.xy), 5.0 + rough * 2.0) * 0.75;
    }
    col += env * Fv * (1.0 - 0.45 * rough) * ao * cav * 1.50;

    // wet with whatever runs down it
    float film = saturate(i.o.w) * smoothstep(0.25, 0.65, 0.35 + 0.5 * saturate(i.o.w) + (g1.g - 0.5) * 0.9);
    if (film > 0.0)
    {
        float3 slime = Lin(h3.rgb), Nw = normalize(lerp(N, N0, 0.75));
        float gloss = pow(saturate(dot(Nw, H)), 260.0) * 2.4 + pow(1.0 - saturate(dot(Nw, V)), 4.0) * 0.30;
        float3 wet = lerp(col * lerp(float3(1, 1, 1), slime * 1.6, 0.75), slime * light * (0.35 + 0.65 * saturate(ndl * 0.6 + 0.4)) * ao, 0.55) + light * gloss * 0.6;
        col = lerp(col, wet, film * 0.90);
    }
    col = Shoulder(max(col, 0.0));
    return float4(sqrt(saturate(col)) * alpha, alpha);
}

// The ground about a stake: broken where it went in, and dark under the chain, more so the nearer the chain lies.
// d3 foot, reach. d4 how broken 0..1, seed, the chain's first point in FleshData, how many. d5 half the chain's width
float4 PSShackle(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float4 a = Row(i.inst, 0), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float shade = 0.0;
    int n = int(d4.w); uint at = uint(d4.z);
    float3 q0 = Fl(at).xyz;
    [loop] for (int k = 1; k < n; k++)
    {
        float3 q1 = Fl(at + k).xyz, ba = q1 - q0;
        float t = saturate(dot(p.xz - q0.xz, ba.xz) / max(dot(ba.xz, ba.xz), 1e-6)), high = lerp(q0.y, q1.y, t) - p.y;
        if (high > -0.15)
        {
            float2 off = p.xz - q0.xz - ba.xz * t;
            float w = d5.x * 1.15 + max(high, 0.0) * 0.42;
            shade = max(shade, exp(-dot(off, off) / (w * w)) * saturate(d5.x * 1.15 / w) * exp(-max(high, 0.0) * 1.1));
        }
        q0 = q1;
    }
    float3 d = p - d3.xyz;
    float rr = length(d.xz) / d3.w;
    bool byIt = rr < 3.0 && abs(d.y) < 0.5 && d4.x > 0.01;
    if (shade < 0.004 && !byIt) return 0;
    float3 lx, nrm = NormalAt(px, p);
    float own = 0.0;
    if (WBody.w > 0.0) own = smoothstep(0.10, 0.02, BodyDist(p, lx)) * smoothstep(0.03, 0.08, p.y - WBody.y);
    float level = smoothstep(0.35, 0.75, nrm.y) * (1.0 - own) * a.y;
    if (level < 0.003) return 0;
    float4 lay = float4(0, 0, 0, shade * 0.78);
    [branch] if (byIt)
    {
        float2 q = p.xz + d4.y;
        float rag = Fbm3(float3(q * 7.0, 3.0)), fineN = Fbm3(float3(q * 29.0, 8.0));
        float3 light = SnowLight(px), key = KeyWorld();
        // cracks run out from it, each to its own length
        float ang = atan2(d.z, d.x), turn = ang + (Fbm3(float3(q * 6.0, 5.0)) - 0.5) * 1.6 * smoothstep(0.4, 2.2, rr);
        float around = turn / 6.2831853 * 8.0, ray = fmod(floor(around) + 16.0, 8.0), c1 = Hash(float2(ray, d4.y)), c2 = Hash(float2(ray, d4.y + 5.0));
        float len = lerp(1.1, 2.7, c1) * d4.x, off = abs(frac(around) - 0.3 - 0.4 * c2) / 8.0 * 6.2831853 * rr;
        float w = 0.085 * saturate(1.0 - rr / max(len, 0.01)), soft = 0.02 + fwidth(rr) * 0.7;
        float crack = smoothstep(w + soft, max(w - soft, 0.0), off) * saturate(w / 0.02);
        lay = lerp(lay, float4(float3(0.016, 0.014, 0.012) * light, 1.0), crack * 0.88);
        // earth and splinters heaved up round it
        float heap = smoothstep(1.05, 0.45, rr / max(d4.x, 0.05) + (rag - 0.5) * 0.9);
        float3 sod = normalize(float3((rag - 0.5) * 1.6, 1.0, (fineN - 0.5) * 1.6));
        float3 earth = float3(0.120, 0.090, 0.066) * light * (0.30 + 1.0 * saturate(dot(sod, key))) * (0.45 + 1.1 * fineN) * (1.0 - shade * 0.7);
        lay = lerp(lay, float4(earth, 1.0), heap * smoothstep(0.38, 0.56, fineN + heap * 0.30) * 0.92);
        lay = lerp(lay, float4(0.010, 0.008, 0.007, 1.0), smoothstep(0.30, 0.18, rr) * 0.9);
    }
    return lay * level;
}
