
// ================================================================ Afflict.hlsl
// Compiled as the tail of Fx.hlsl (FxRenderer and gpu_lab/fx_lab.py join the two). Three kinds of pass:
//   Lens   what an eye or a camera lens does to the picture (lids, concussion, liquid on the glass, grades)
//   World  surfaces rebuilt from the game's depth, so stone, tar and rain sit in the world and hide correctly
//   Spark  small things with a place in the world (arcs, motes, chips, vapour, ash), hidden by what is in front

cbuffer FxWorld : register(b1)
{
    float4 VPm[4];       // view-projection rows (row vectors): clip = x*VPm[0] + y*VPm[1] + z*VPm[2] + VPm[3]
    float4 IVPm[4];      // its inverse
    float4 WEye;         // eye, 1 if there is a camera
    float4 WDepth;       // depth image width, height, 1 if it can be read, ground height under the character
    float4 WBody;        // character root, height (0: no character)
    float4 WFwd;         // character forward, capsule count
    float4 CamR;         // camera right, |projection y|
    float4 CamU;         // camera up
    float4 CamF;         // camera forward
    float4 Caps[36];     // the body: (a, ra), (b, rb)
    float4 Past[16];     // view-projection of each history slot
    float4 PastAnchor[4];
};

Texture2D<float>  DepthTex : register(t5);
Texture2D<float4> Hist0    : register(t6);
Texture2D<float4> Hist1    : register(t7);
Texture2D<float4> Hist2    : register(t8);
Texture2D<float4> Hist3    : register(t9);

float4 HistAt(int slot, float2 uv)
{
    float4 c;
    [branch] if (slot == 0) c = Hist0.SampleLevel(Clamp_, uv, 0.0);
    else if (slot == 1) c = Hist1.SampleLevel(Clamp_, uv, 0.0);
    else if (slot == 2) c = Hist2.SampleLevel(Clamp_, uv, 0.0);
    else c = Hist3.SampleLevel(Clamp_, uv, 0.0);
    return c;
}

// ---------------------------------------------------------------- the world from depth

float4 ClipOf(float3 p) { return p.x * VPm[0] + p.y * VPm[1] + p.z * VPm[2] + VPm[3]; }
float2 PxOf(float4 c) { float2 n = c.xy / c.w; return float2((n.x * 0.5 + 0.5) * Screen.x, (0.5 - n.y * 0.5) * Screen.y); }
float3 Unproject(float2 px, float d)
{
    float2 n = float2(px.x * Screen.z * 2.0 - 1.0, 1.0 - px.y * Screen.w * 2.0);
    float4 h = n.x * IVPm[0] + n.y * IVPm[1] + d * IVPm[2] + IVPm[3];
    return h.xyz / h.w;
}
float DepthAt(float2 px)
{
    if (WDepth.z < 0.5) return 0.0;
    int2 size = int2(WDepth.xy);
    int2 t = clamp(int2(px * Screen.zw * WDepth.xy), int2(0, 0), size - 1);
    return DepthTex.Load(int3(t, 0)).r;
}
// the point of the world this pixel shows; false for sky or when depth cannot be read
bool SurfaceAt(float2 px, out float3 p)
{
    float d = DepthAt(px);
    p = float3(0, 0, 0);
    if (d <= 1e-7) return false;
    p = Unproject(px, d);
    return true;
}
float3 RayDir(float2 px) { return normalize(Unproject(px, 0.5) - Unproject(px, 1.0)); }
float3 NormalAt(float2 px, float3 p)
{
    float3 a, b, c, d;
    bool ha = SurfaceAt(px + float2(1.5, 0), a), hb = SurfaceAt(px - float2(1.5, 0), b);
    bool hc = SurfaceAt(px + float2(0, 1.5), c), hd = SurfaceAt(px - float2(0, 1.5), d);
    // the nearer neighbour on each axis, so a silhouette edge does not tilt the normal
    float3 dx = (ha && (!hb || length(a - p) < length(p - b))) ? a - p : p - b;
    float3 dy = (hc && (!hd || length(c - p) < length(p - d))) ? c - p : p - d;
    float3 n = cross(dy, dx);
    float l = length(n);
    n = l > 1e-12 ? n / l : float3(0, 1, 0);
    return dot(n, WEye.xyz - p) < 0.0 ? -n : n;
}
// the key light in world space: the screen-space key, leaned upward as daylight is
float3 KeyWorld() { return normalize(CamR.xyz * KeyDir.x - CamU.xyz * KeyDir.y - CamF.xyz * KeyDir.z + float3(0, 0.55, 0)); }

// ---------------------------------------------------------------- noise in three dimensions

float H31(float3 p) { p = frac(p * 0.3183099 + float3(0.11, 0.17, 0.13)); p *= 17.0; return frac(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float3 H33(float3 p) { return float3(H31(p), H31(p + float3(19.1, 7.3, 3.7)), H31(p + float3(5.9, 31.7, 11.3))); }
float Noise3(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(lerp(H31(i), H31(i + float3(1, 0, 0)), f.x), lerp(H31(i + float3(0, 1, 0)), H31(i + float3(1, 1, 0)), f.x), f.y);
    float b = lerp(lerp(H31(i + float3(0, 0, 1)), H31(i + float3(1, 0, 1)), f.x), lerp(H31(i + float3(0, 1, 1)), H31(i + float3(1, 1, 1)), f.x), f.y);
    return lerp(a, b, f.z);
}
float Fbm3(float3 p) { return Noise3(p) * 0.55 + Noise3(p * 2.13 + 7.1) * 0.29 + Noise3(p * 4.37 + 3.3) * 0.16; }
// nearest distance, gap to the second nearest (0 on a cell wall), and the cell's own number
float3 Voronoi3(float3 x)
{
    float3 i = floor(x), f = frac(x);
    float f1 = 8.0, f2 = 8.0, id = 0.0;
    [loop] for (int k = -1; k <= 1; k++)
    [loop] for (int j = -1; j <= 1; j++)
    [loop] for (int m = -1; m <= 1; m++)
    {
        float3 g = float3(m, j, k);
        float3 r = g + H33(i + g) - f;
        float d = dot(r, r);
        if (d < f1) { f2 = f1; f1 = d; id = H31(i + g + 41.7); }
        else if (d < f2) f2 = d;
    }
    return float3(sqrt(f1), sqrt(f2) - sqrt(f1), id);
}

// signed distance to the character's bulk, and coordinates that ride on the nearest limb (so texture moves with it)
float BodyDist(float3 p, out float3 local)
{
    float best = 1e5;
    local = p;
    int count = int(WFwd.w);
    [loop] for (int i = 0; i < count; i++)
    {
        float4 a = Caps[i * 2], b = Caps[i * 2 + 1];
        float3 pa = p - a.xyz, ba = b.xyz - a.xyz;
        float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5));
        float d = length(pa - ba * h) - lerp(a.w, b.w, h);
        if (d < best)
        {
            best = d;
            float3 ax = normalize(ba + float3(0, 1e-4, 0));
            float3 u = normalize(cross(ax, WFwd.xyz + float3(0, 0.31, 0.013)));
            float3 v = cross(ax, u);
            local = float3(dot(pa, u), dot(pa, v), dot(pa, ax)) + float3(float(i) * 3.17, float(i) * 1.31, float(i) * 2.23);
        }
    }
    return best;
}

// what a wet or glossy surface mirrors: march the reflected ray a little way over the depth, else take the sky from high in the picture
float3 Mirror(float3 p, float3 r)
{
    float t = 0.10;
    float3 s;
    [loop] for (int i = 0; i < 12; i++)
    {
        float4 c = ClipOf(p + r * t);
        if (c.w <= 0.05) break;
        float2 at = PxOf(c);
        if (any(at < 0.0) || any(at > Screen.xy)) break;
        if (SurfaceAt(at, s))
        {
            float behind = c.w - ClipOf(s).w;
            if (behind > 0.02 && behind < 0.25 + t * 0.35) return Scene(at, 1.0);
        }
        t *= 1.42;
    }
    float4 far = ClipOf(p + r * 40.0);
    float2 fp = far.w > 0.05 ? PxOf(far) : float2(Screen.x * 0.5, 0.0);
    fp = clamp(fp, float2(4, 4), Screen.xy - 4.0);
    return lerp(Env(float3(r.x, -r.y, r.z)), Scene(fp, 3.5), 0.65);
}

// ---------------------------------------------------------------- shared plumbing of the two quad passes

struct VA { float4 pos : SV_Position; nointerpolation uint inst : TEXCOORD0; };

VA VSAfflict(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    VA o;
    float4 r = Row(inst, 1);
    float2 q = Quad[id];
    o.pos = ToClip(float2(lerp(r.x, r.z, q.x), lerp(r.y, r.w, q.y * 0.5 + 0.5)));
    o.inst = inst;
    return o;
}

// 1 where the native interface lives and must stay readable (hotbar, chat corner)
float HudKeep(float2 px)
{
    float2 uv = px * Screen.zw;
    float chat = smoothstep(0.70, 0.78, uv.y) * smoothstep(0.30, 0.24, uv.x);
    return max(Hotbar(px), chat * 0.7);
}

// ================================================================ lens and eye

// ---- Sleep: the lids of one's own eyes, seen from behind ----
// d4.w 0: how sleepy eyes see (soft, doubled, dim; goes beneath everything else). 1: the lids and lashes alone (goes over it all).
float4 Drowse(float2 px, float alpha, float upper, float lower, float4 d3, float4 d4)
{
    float unit = Screen.y / 1080.0;
    float2 q = px * Screen.zw - 0.5;
    bool lids = d4.w > 0.5;
    float periph = saturate(length(q * float2(1.5, 1.35)) - 0.12);
    float blur = d3.z, dim = d3.w, halation = d4.z;
    float lod = blur * (0.5 + 3.6 * periph);
    float2 off = d3.xy * (0.55 + periph) * (1.0 - 0.8 * HudKeep(px));   // the interface stays legible
    // the eyes drift apart: two weak images instead of one sharp one
    float3 a = Scene(px + off, lod), b = Scene(px - off, lod + 0.35);
    float3 col = a * 0.56 + b * 0.44;
    // a ring of soft taps: a single very small mip would show as blocks
    float3 wide = 0;
    [loop] for (int i = 0; i < 8; i++)
    {
        float ang = float(i) * 0.7853982 + 0.4;
        wide += Scene(px + float2(cos(ang), sin(ang)) * (frac(float(i) * 0.5) < 0.25 ? 22.0 : 44.0) * unit, 3.2);
    }
    wide /= 8.0;
    col += max(wide - 0.30, 0.0) * halation * float3(1.1, 0.96, 0.82);
    col = lerp(col, Luma(col).xxx * float3(1.02, 0.97, 0.93), 0.35 * dim);
    col *= 1.0 - dim * (0.30 + 0.70 * periph);
    if (!lids) return float4(col * alpha, alpha);

    float x = q.x * 2.0;
    float keep = 1.0 - 0.12 * HudKeep(px);
    float wob = (Noise4(float2(px.x / 900.0 * unit + d4.y, d4.x * 0.02)).r - 0.5) * 14.0 * unit;
    float topY = upper * (0.80 + 0.55 * x * x + 0.06 * x) * Screen.y + wob;   // an almond opening: the lids meet toward the corners
    float botY = Screen.y - lower * (0.70 + 0.75 * x * x) * Screen.y - wob * 0.6;
    float soft = Screen.y * 0.055;
    float lidT = smoothstep(topY + soft, topY - soft * 0.55, px.y);
    float lidB = smoothstep(botY - soft * 1.3, botY + soft * 0.8, px.y);

    // lashes: a fringe hanging from the upper lid, a finger's breadth from the pupil and so hopelessly out of focus
    float lash = 0.0;
    float cell = 21.0 * unit;
    float column = floor(px.x / cell);
    [loop] for (int k = -3; k <= 3; k++)
    {
        float id = column + k;
        float h1 = Hash(float2(id, 7.0)), h2 = Hash(float2(id, 19.0)), h3 = Hash(float2(id, 43.0));
        float base = (id + 0.2 + 0.6 * h1) * cell;
        float bx = (base * Screen.z - 0.5) * 2.0;
        float root = upper * (0.80 + 0.55 * bx * bx + 0.06 * bx) * Screen.y - 8.0 * unit;
        float len = (34.0 + 60.0 * h2) * unit * (0.55 + 0.75 * saturate(upper * 5.0));
        float u = (px.y - root) / len;
        if (u < 0.0 || u > 1.0) continue;
        float curve = base + (bx * 0.9 + (h3 - 0.5) * 0.9) * len * u * u;
        float w = (3.6 * (1.0 - u) + 0.8) * unit;
        float m = smoothstep(w + 4.0 * unit, max(w - 3.0 * unit, 0.0), abs(px.x - curve));
        lash = max(lash, m * (1.0 - u * u) * (0.55 + 0.45 * h1));
    }
    // light comes redly through the thin skin near the edge of the lid
    float3 skinT = float3(0.0030, 0.0011, 0.0009) + float3(0.050, 0.009, 0.005) * exp(-max(topY - px.y, 0.0) / (38.0 * unit));
    float3 skinB = float3(0.0028, 0.0010, 0.0008) + float3(0.030, 0.006, 0.004) * exp(-max(px.y - botY, 0.0) / (30.0 * unit));
    // coverage only: lids lie over whatever is there
    float4 o = float4(skinB, 1.0) * (lidB * keep);
    o = float4(skinT, 1.0) * (lidT * keep) + o * (1.0 - lidT * keep);
    float fringe = lash * 0.62 * saturate(upper * 8.0) * keep;
    o = float4(float3(0.004, 0.002, 0.0016), 1.0) * fringe + o * (1.0 - fringe);
    return o * alpha;
}

// ---- Stun: the eyes knocked out of agreement, the last instant still burned on them ----
float4 Concuss(float2 px, float alpha, float radial, float doubled, float4 d3, float4 d4)
{
    float2 c = Screen.xy * 0.5, q = px - c;
    float r = length(q) / Screen.y;
    float edge = smoothstep(0.08, 0.75, r);
    float keep = 1.0 - 0.8 * HudKeep(px);
    float3 col = 0;
    float spread = radial * 0.075 * edge * keep;
    [loop] for (int i = 0; i < 6; i++)
    {
        float s = (i - 2.0) / 5.0 * spread;
        col += Scene(c + q * (1.0 - s), radial * edge * 2.2);
    }
    col /= 6.0;
    float3 ghost = Scene(px + d3.xy * (0.55 + r), 0.6 + edge);
    col = lerp(col, ghost, doubled * 0.48 * keep);
    // the retinal imprint: what was seen at the moment of the blow, swimming away
    if (d3.z > 0.002)
    {
        float2 uv = (c + q * d3.w + d4.xy) * Screen.zw;
        float3 old = Lin(HistAt(3, uv).rgb);
        col = lerp(col, old * 1.2 + 0.015, d3.z * keep);
    }
    float l = Luma(col);
    float dim = d4.z;
    col = lerp(col, float3(l, l, l) * float3(1.04, 1.0, 0.98), dim * 0.7);
    col *= 1.0 - dim * smoothstep(0.22, 0.95, r) * keep;
    // phosphenes: faint swarming light at the edge of sight
    float4 n = Noise4(px / 620.0 + float2(d4.w * 0.11, -d4.w * 0.09));
    float4 m = Noise4(px / 290.0 - float2(d4.w * 0.21, d4.w * 0.17));
    float ph = smoothstep(0.55, 0.85, n.r * 0.55 + m.g * 0.55) * edge * saturate(radial - 0.15);
    col += ph * float3(0.14, 0.15, 0.30) * 0.30 * keep;
    return float4(col * alpha, alpha);
}

// ---- liquid on the glass: venom, rain water, tar ----

float SMaxH(float a, float b) { float k = 0.16; float h = saturate(0.5 + 0.5 * (a - b) / k); return lerp(b, a, h) + k * h * (1.0 - h) * step(0.001, min(a, b)); }

// thickness of the film at a pixel (0 dry .. 1 deep). kind 0 venom, 1 water, 2 tar.
float LensFilm(float2 px, float age, float leave, float seed, int kind)
{
    float unit = Screen.y / 1080.0;
    float2 q = px * Screen.zw - 0.5;
    float fromMiddle = length(q * float2(1.55, 1.25));
    float h = 0.0;

    // the slick hanging along the top edge, thickest in the corners; liquid gathers into a rounded lip along its lower edge
    if (kind != 1)
    {
        float x = px.x / unit;
        float corner = smoothstep(0.20, 0.52, abs(q.x));
        float edge = (6.0 + 58.0 * Noise3(float3(x / 260.0, seed, 0.3)) + 16.0 * Noise3(float3(x / 74.0, seed, 7.1)) + 80.0 * corner * corner)
                     * unit * saturate(age / 2.2);
        float depth = (edge - px.y) / unit;
        if (depth > 0.0)
            h = saturate(depth / 9.0) * (0.24 + 0.14 * Noise3(float3(x / 190.0, px.y / unit / 70.0 - age * 0.12, seed))
                                         + 0.46 * exp(-pow((depth - 11.0) / 9.0, 2.0)));
    }

    // runners: they creep, pin, creep, let a bead go
    float cell = (kind == 1 ? 170.0 : kind == 2 ? 215.0 : 165.0) * unit;
    float column = floor(px.x / cell);
    [loop] for (int k = -1; k <= 1; k++)
    {
        float id = column + k;
        float h1 = Hash(float2(id, seed + 1.0)), h2 = Hash(float2(id, seed + 2.0)), h3 = Hash(float2(id, seed + 3.0)), h4 = Hash(float2(id, seed + 4.0));
        float cx = (id + 0.28 + 0.44 * h2) * cell;
        float side = saturate(abs(cx * Screen.z - 0.5) * 2.0);
        if (h1 > lerp(0.16, 1.0, side * side) * (kind == 1 ? 0.55 : 1.0)) continue;
        float period = (kind == 2 ? 11.0 : kind == 1 ? 6.0 : 7.5) * (0.75 + 0.6 * h3);
        float delay = h4 * 1.6 + 0.1;
        float since = age - delay;
        if (since <= 0.0) continue;
        float turn = floor(since / period);
        float u = frac(since / period);
        float reach = Screen.y * (0.18 + 0.55 * Hash(float2(id + turn * 7.0, seed + 5.0))) * lerp(0.40, 1.0, side);
        float stick = (floor(u * 4.0) + smoothstep(0.30, 1.0, frac(u * 4.0))) / 4.0;
        float head = (0.14 + 0.86 * stick) * reach;
        float rad = (kind == 2 ? 24.0 : kind == 1 ? 10.0 : 20.0) * unit * (0.7 + 0.6 * h3) * (0.6 + 0.4 * saturate(u * 2.5));
        float along = clamp(px.y, 0.0, head);
        float wob = (sin(along / (47.0 * unit) + h1 * 31.0) * 3.0 + (Noise3(float3(along / (120.0 * unit), h2 * 17.0, seed)) - 0.5) * 30.0) * unit;
        float dx = px.x - (cx + wob);
        float ends = 1.0 - smoothstep(0.84, 1.0, u);
        // the track left behind necks and swells along its length
        float tw = rad * (0.36 + 0.34 * Noise3(float3(along / (38.0 * unit), h4 * 23.0, seed)));
        float track = saturate(1.0 - (dx * dx) / max(tw * tw, 1.0));
        track = sqrt(track) * step(px.y, head) * (0.30 + 0.26 * saturate((px.y - head + 100.0 * unit) / (100.0 * unit))) * ends;
        if (kind == 1) track *= smoothstep(0.30, 0.60, Noise3(float3(along / (34.0 * unit), h2 * 11.0, 3.0))) * 0.7;
        h = SMaxH(h, track);
        float hwob = (sin(head / (47.0 * unit) + h1 * 31.0) * 3.0 + (Noise3(float3(head / (120.0 * unit), h2 * 17.0, seed)) - 0.5) * 30.0) * unit;
        float2 e = float2(px.x - (cx + hwob), px.y - head);
        e.y *= e.y < 0.0 ? 0.50 : 0.92;   // a teardrop: drawn out behind
        float dome = sqrt(saturate(1.0 - dot(e, e) / (rad * rad))) * ends;
        h = SMaxH(h, dome * (kind == 1 ? 0.85 : 1.0));
    }

    // beads that gather where they landed, two sizes
    [loop] for (int layer = 0; layer < 2; layer++)
    {
        float cs = (layer == 0 ? 150.0 : 62.0) * unit * (kind == 2 ? 1.3 : 1.0);
        float2 g = floor(px / cs);
        float h1 = Hash(g + seed + float(layer) * 17.0), h2 = Hash(g * 1.7 + seed + 3.0), h3 = Hash(g * 2.9 + seed + 5.0), h4 = Hash(g * 4.1 + seed + 7.0);
        float2 centre = (g + 0.32 + 0.36 * float2(h2, h3)) * cs;
        float2 cq = centre * Screen.zw - 0.5;
        float away = smoothstep(0.34, 0.80, length(cq * float2(1.55, 1.25)));
        if (h1 > away * (kind == 2 ? 0.20 : layer == 0 ? 0.50 : kind == 1 ? 0.34 : 0.16)) continue;
        float born = h4 * (kind == 1 ? 3.0 : 9.0);
        float grown = saturate((age - born) / 2.5);
        if (kind == 1) grown *= 1.0 - smoothstep(0.85, 1.0, frac((age - born) / (7.0 + 9.0 * h2)));   // rain beads dry and reland
        if (grown <= 0.0) continue;
        float r = cs * (0.10 + 0.20 * h4) * (0.45 + 0.55 * grown) * (kind == 1 ? 0.55 : 1.0);
        float2 e = px - centre;
        float ang = atan2(e.y, e.x);
        r *= 1.0 + 0.13 * sin(ang * 2.0 + h2 * 20.0) + 0.09 * sin(ang * 3.0 + h3 * 20.0);
        float dome = sqrt(saturate(1.0 - dot(e, e) / (r * r)));
        h = max(h, dome * (layer == 0 ? 0.80 : 0.55) * smoothstep(0.0, 0.3, grown));
    }

    // blotches flung onto the glass (tar)
    if (kind == 2)
    {
        float4 n = Noise4(px / (520.0 * unit) + seed);
        float4 m = Noise4(px / (150.0 * unit) - seed);
        float splat = smoothstep(0.70, 0.76, Fbm3(float3(px / (170.0 * unit), seed)) * 0.55 + n.r * 0.45) * smoothstep(0.66, 0.98, fromMiddle) * saturate(age / 0.5);
        h = max(h, splat * (0.60 + 0.40 * sqrt(splat)));
    }
    return h * (1.0 - leave);
}

float4 LensLiquid(float2 px, float alpha, int kind, float amount, float3 tint, float4 d3, float4 d4)
{
    float age = d3.x, leave = d3.y, seed = d3.z;
    float unit = Screen.y / 1080.0;
    float e = 2.0 * unit;
    float hs[3] = { 0.0, 0.0, 0.0 };
    [loop] for (int tap = 0; tap < 3; tap++)   // the height and its two neighbours, from one copy of the code
    {
        hs[tap] = LensFilm(px + float2(tap == 1 ? e : 0.0, tap == 2 ? e : 0.0), age, leave, seed, kind);
        if (tap == 0 && hs[0] <= 0.004) break;
    }
    float h = hs[0];
    if (h <= 0.004) return 0;
    float2 g = float2(hs[1] - h, hs[2] - h) / e;
    float3 n = normalize(float3(-g * 19.0 * unit, 1.0));
    float slope = length(n.xy);
    float3 key = normalize(float3(KeyDir.x, KeyDir.y, max(KeyDir.z, 0.35)));
    float2 bend = n.xy * (kind == 1 ? 74.0 : 46.0) * unit;
    float lod = kind == 2 ? 2.5 : kind == 1 ? 0.3 : 0.8 + 2.2 * h;
    float3 behind = Scene(px - bend * (kind == 1 ? 1.0 : 0.8), lod);
    // Beer-Lambert: each colour is swallowed at its own rate with depth
    float3 through = exp(-d4.rgb * (0.15 + h * 1.9));
    float3 body = behind * through + tint * (1.0 - through) * (0.45 + 0.55 * saturate(dot(n, key)));
    // suspended cloud and gas in the thick of it
    if (kind == 0)
    {
        float v = Fbm3(float3(px / (80.0 * unit), age * 0.07));
        body = lerp(body, tint * 0.55, smoothstep(0.52, 0.72, v) * smoothstep(0.25, 0.8, h) * 0.55);
        float2 bc = floor((px + float2(0, age * 7.0 * unit)) / (33.0 * unit));
        if (Hash(bc + seed) > 0.80 && h > 0.45)
        {
            float2 centre = (bc + 0.3 + 0.4 * float2(Hash(bc * 1.3), Hash(bc * 2.7))) * 33.0 * unit - float2(0, age * 7.0 * unit);
            float rr = (2.0 + 6.0 * Hash(bc * 3.9)) * unit;
            float d = length(px - centre);
            float ring = smoothstep(1.4 * unit, 0.0, abs(d - rr));
            body = lerp(body, body * 1.7 + 0.05, ring * 0.75);
            body += smoothstep(2.0 * unit, 0.0, length(px - centre - float2(-0.35, -0.4) * rr)) * 0.5;
        }
    }
    // the dark line where the surface turns away, and the light it gathers on the far side
    body *= 1.0 - (kind == 1 ? 0.62 : 0.48) * smoothstep(0.22, 0.78, slope);
    float2 away = -normalize(key.xy + 1e-4);
    float focus = pow(saturate(dot(n.xy / max(slope, 1e-4), away)), 3.0) * smoothstep(0.10, 0.55, slope) * (1.0 - smoothstep(0.7, 0.95, slope));
    body += (behind + 0.04) * focus * (kind == 2 ? 0.05 : 1.15) * lerp(float3(1, 1, 1), tint * 2.0 + 0.4, kind == 0 ? 0.8 : 0.0);
    float3 halfv = normalize(key + float3(0, 0, 1));
    float spec = pow(saturate(dot(n, halfv)), 120.0) * 3.2 + pow(saturate(dot(n, normalize(float3(0.55, -0.25, 0.78)))), 46.0) * 0.55;
    body += spec * float3(1.0, 0.98, 0.93) * smoothstep(0.03, 0.15, h);
    float cover = smoothstep(0.004, kind == 1 ? 0.07 : 0.05, h) * alpha * amount * (1.0 - 0.72 * HudKeep(px));
    return float4(body * cover, cover);
}

// ---- a grade of the whole picture, more toward the edges ----
float4 Grade(float2 px, float alpha, float desat, float blur, float3 tint, float4 d3, float4 d4)
{
    float2 c = Screen.xy * 0.5, q = (px - c) / c;
    float edge = saturate(length(q) * 0.80 - d4.z);
    float unit = Screen.y / 1080.0;
    float lod = blur * edge * 3.0;
    float3 col = Scene(px, lod);
    if (d4.y > 0.01)   // the weight of it: the outer view hangs a little below itself
        col = col * 0.62 + Scene(px - float2(0, d4.y * edge * unit), lod + 0.5) * 0.38;
    if (d3.w > 0.01)
    {
        float2 split = q * d3.w * edge * unit;
        col.r = lerp(col.r, Scene(px + split, lod).r, 0.8);
        col.b = lerp(col.b, Scene(px - split, lod).b, 0.8);
    }
    float l = Luma(col);
    col = lerp(col, l * tint, saturate(desat * (0.72 + 0.45 * edge)));
    col += d3.x * float3(-0.006, 0.001, 0.016) * (1.0 - saturate(l * 2.0));
    col = col * (1.0 + d3.y * 0.55) / (1.0 + max(col, 0.0) * d3.y);
    col = lerp(col, float3(0.028, 0.030, 0.034), d4.x * (0.5 + 0.5 * edge));
    col *= 1.0 - d3.z * edge * edge;
    float k = alpha * (1.0 - 0.75 * HudKeep(px));
    k *= lerp(1.0, smoothstep(0.02, 0.55, edge), d4.w);   // d4.w 1: the rim only; the middle keeps what earlier passes made of it
    return float4(col * k, k);
}

// ---- Windburn: what the gale does to one's own face and lashes ----
float4 Flush(float2 px, float alpha, float gust, float sand, float3 tint, float4 d3)
{
    float unit = Screen.y / 1080.0;
    float2 q = px * Screen.zw - 0.5;
    float4 n = Noise4(px / (430.0 * unit) + d3.z);
    float4 m = Noise4(px / (90.0 * unit) - d3.z);
    float edge = smoothstep(0.34, 0.72, length(q * float2(1.05, 1.15)) + (n.r - 0.5) * 0.22);
    float k = edge * alpha * (0.22 + 0.18 * gust) * (1.0 - 0.7 * HudKeep(px));
    float3 col = tint * (0.45 + 0.8 * m.g);
    float4 o = float4(col * k, k * 0.86);
    // grit sticking and skating across the view close to the eye, far out of focus
    float2 w = normalize(d3.xy + 1e-4);
    float2 r = float2(dot(px, w), dot(px, float2(-w.y, w.x))) / unit;
    r.x -= Misc.x * 1500.0;
    float2 cell = floor(r / float2(170.0, 26.0));
    float h = Hash(cell + 3.0);
    if (h > 0.86)
    {
        float2 f = r / float2(170.0, 26.0) - cell - float2(0.5, 0.3 + 0.4 * Hash(cell));
        float streak = saturate(1.0 - abs(f.y) * 5.5) * saturate(1.0 - abs(f.x) * 2.1);
        float a = streak * streak * sand * alpha * (0.18 + 0.5 * edge);
        o.rgb = o.rgb * (1.0 - a) + float3(0.34, 0.22, 0.12) * a;
        o.a = o.a + a * (1.0 - o.a);
    }
    return o;
}

// ---- Slow: what was seen a moment ago, lingering at the edge of the eye ----
float4 Stale(float2 px, float alpha, float slotA, float slotB, float4 d3)
{
    float2 uv = px * Screen.zw;
    float2 q = uv - 0.5;
    float edge = smoothstep(0.18, 0.62, length(q * float2(1.1, 1.2)));
    float keep = 1.0 - 0.9 * HudKeep(px);
    float3 a = Lin(HistAt(int(slotA + 0.5), uv).rgb);
    float3 b = Lin(HistAt(int(slotB + 0.5), uv).rgb);
    float wa = d3.x, wb = d3.y;
    float3 col = (a * wa + b * wb) / max(wa + wb, 1e-3);
    col = lerp(col, Luma(col) * float3(1.16, 0.98, 0.74), 0.45);
    float k = saturate(wa + wb) * edge * alpha * keep;
    return float4(col * k, k);
}

// The heavy styles have entry points of their own: FXC compiles (and the GPU runs) each far faster than one shader holding all.
float4 PSLiquid(VA i) : SV_Target
{
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2);
    if (Misc.y < 0.5) return 0;
    return LensLiquid(i.pos.xy * Misc.w, a.y, int(a.z + 0.5), a.w, Lin(c.rgb), Row(i.inst, 3), Row(i.inst, 4));
}

float4 PSLens(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4);
    int style = int(a.x + 0.5);
    float alpha = a.y;
    if (Misc.y < 0.5) return 0;
    if (style == 0) return Drowse(px, alpha, a.z, a.w, d3, d4);
    if (style == 1) return Concuss(px, alpha, a.z, a.w, d3, d4);
    if (style == 3) return Grade(px, alpha, a.z, a.w, Lin(c.rgb) / max(Luma(Lin(c.rgb)), 0.05), d3, d4);
    if (style == 4) return Flush(px, alpha, a.z, a.w, Lin(c.rgb), d3);
    return Stale(px, alpha, a.z, a.w, d3);
}

// ================================================================ world passes

// ---- Petrification: the body itself turned to granite, and the ground around the feet ----
float4 Stone(float2 px, float alpha, float front, float crumble, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 p;
    if (!SurfaceAt(px, p) || WBody.w <= 0.0) return 0;
    float3 root = WBody.xyz;
    float tall = WBody.w;
    float above = p.y - root.y;
    float margin = d3.x;
    float3 local;
    float d = BodyDist(p, local) - margin;
    float crustR = d3.y;
    float flat = length(p.xz - root.xz);
    bool ground = above < 0.05 && above > -0.45 && flat < crustR * 1.45;
    bool body = d < 0.035 && above >= 0.022;
    if (!ground && !body) return 0;

    float3 scene = Scene(px, 0.0);
    float lum = Luma(scene);
    float3 n = NormalAt(px, p);
    float3 key = KeyWorld();
    float3 view = normalize(WEye.xyz - p);
    float3 q = body ? local : float3(p.x, p.y * 0.2, p.z);

    // how far the stone has come: up from the feet, and in from the hands
    float ragged = (Fbm3(q * 8.0) - 0.5) * 0.26;
    float hn = above / tall + ragged;
    float grown, band;
    if (body)
    {
        grown = smoothstep(front + 0.012, front - 0.012, hn);
        band = exp(-pow((hn - front) / 0.032, 2.0)) * step(front, 1.25) * step(0.01, front);
        float hands = min(length(p - d4.xyz), length(p - d5.xyz));
        float reach = d3.z + ragged * 0.25;
        grown = max(grown, smoothstep(reach + 0.012, reach - 0.012, hands) * step(0.005, d3.z));
        band = max(band, exp(-pow((hands - reach) / 0.022, 2.0)) * step(0.005, d3.z) * step(front, 1.0));
    }
    else
    {
        float R = crustR * (0.62 + 0.75 * Fbm3(float3(p.xz * 4.2, 3.0)));
        grown = smoothstep(R, R - 0.03, flat);
        band = exp(-pow((flat - R) / 0.03, 2.0)) * 0.6;
    }
    if (max(grown, band) < 0.02) return 0;

    float3 v = Voronoi3(q * (body ? 7.5 : 5.0) + (Fbm3(q * 15.0) - 0.5) * 0.65);
    // as the curse lifts the shell breaks off plate by plate
    if (v.z < crumble * 1.15) return 0;

    // grain finer than a pixel only shimmers: let it fade into the base tone with distance
    float pixel = length(p - WEye.xyz) * 2.0 / (CamR.w * Screen.y);
    float fine = saturate(0.010 / pixel - 0.6), coarse = saturate(0.022 / pixel - 0.6);

    // granite: the original's shading stays underneath, so every fold and buckle survives as carving
    float shade = clamp(pow(max(lum, 0.0), 0.40) * 1.45, 0.34, 1.30);
    float fb = Fbm3(q * 4.5 + 2.0);
    float g1 = Noise3(q * 92.0), g2 = Noise3(q * 55.0 + 5.0), g3 = Noise3(q * 19.0 + 11.0);
    float3 stone = lerp(float3(0.215, 0.218, 0.220), float3(0.420, 0.398, 0.362), smoothstep(0.28, 0.72, fb));
    stone = lerp(stone, float3(0.62, 0.59, 0.54), smoothstep(0.70, 0.82, g1) * fine * 0.65);
    stone = lerp(stone, float3(0.070, 0.066, 0.064), smoothstep(0.70, 0.82, g2) * coarse * 0.60);
    stone = lerp(stone, float3(0.30, 0.215, 0.14), smoothstep(0.58, 0.85, g3) * smoothstep(0.62, 0.35, fb) * 0.55);   // iron staining
    stone *= tint * shade;

    // pitted relief bends the light
    float3 bump = float3(Noise3(q * 34.0 + 3.0), Noise3(q * 34.0 + 17.0), Noise3(q * 34.0 + 29.0)) - 0.5;
    float3 nb = normalize(n + bump * 0.85 * coarse);
    float ndl = saturate(dot(nb, key) * 0.66 + 0.34);
    stone *= 0.45 + 1.02 * ndl;
    stone += pow(saturate(dot(reflect(-view, nb), key)), 18.0) * 0.11 * shade;
    stone += smoothstep(0.82, 0.94, g1) * fine * pow(saturate(dot(reflect(-view, nb), key)), 6.0) * 0.35;   // mica flecks catch

    // fissures: a dark split with a pale lip on the lit side
    float wall = 1.0 - smoothstep(0.035, 0.11, v.y);
    float open_ = smoothstep(0.34, 0.60, Noise3(q * 5.0 + 23.0));
    stone *= 1.0 - 0.82 * wall * open_;
    float lip = smoothstep(0.09, 0.13, v.y) * smoothstep(0.24, 0.15, v.y) * open_;
    stone += lip * 0.12 * ndl * shade;
    stone *= 0.90 + 0.20 * v.z;                    // each plate its own tone
    if (!body) stone *= 0.70;

    // the advancing edge blooms chalky, crusted like salt
    float3 chalk = float3(0.62, 0.60, 0.54) * (0.30 + 0.80 * shade) * (body ? 0.80 + 0.4 * g2 * fine : 0.55);
    stone = lerp(stone, chalk, saturate(band * (0.35 + 1.1 * smoothstep(0.35, 0.7, g3))) * (1.0 - crumble));
    float cover = max(grown, saturate(band * 1.6 - 0.35) * 0.9);
    if (body) cover *= smoothstep(0.035, 0.008, d);
    else cover *= smoothstep(crustR * 1.45, crustR, flat) * (0.86 - 0.30 * smoothstep(0.3, 1.0, flat / max(crustR, 0.01)));
    float k = saturate(cover) * alpha;
    return float4(stone * k, k);
}

// ---- Sludge: a pool of black mire on the floor, and the same muck climbing the boots ----

float TarSwell(float2 xz, float2 centre, float radius, float seed)
{
    float2 q = xz - centre;
    float r = length(q);
    float2 dir = q / max(r, 1e-4);
    float R = radius * (0.70 + 0.62 * Noise3(float3(dir * 1.9 + seed, Misc.x * 0.05)));
    return R - r;
}

float TarHeight(float2 xz, float2 centre, float radius, float seed, float bubbles)
{
    float edge = TarSwell(xz, centre, radius, seed);
    float t = Misc.x;
    float h = smoothstep(-0.008, 0.055, edge) * 0.022;                                     // meniscus: a rounded rim
    h += smoothstep(0.02, 0.12, edge) * (Noise3(float3(xz * 5.5, t * 0.22)) - 0.5) * 0.030;  // slow heave
    h += smoothstep(0.02, 0.10, edge) * (Noise3(float3(xz * 13.0 + 7.0, t * 0.31)) - 0.5) * 0.008;
    if (bubbles > 0.0 && edge > 0.05)
    {
        float2 cell = floor(xz / 0.17);
        [loop] for (int j = 0; j <= 1; j++) [loop] for (int i = 0; i <= 1; i++)
        {
            float2 g = cell + float2(i, j) - step(frac(xz / 0.17), 0.5);
            float h1 = H31(float3(g, seed + 1.0)), h2 = H31(float3(g, seed + 2.0)), h3 = H31(float3(g, seed + 3.0));
            if (h1 > 0.34) continue;
            float u = frac(t / (2.6 + 3.5 * h2) + h3);
            float rb = (0.012 + 0.040 * h1 / 0.34) * sqrt(saturate(u / 0.8));
            float2 at = (g + 0.3 + 0.4 * float2(h2, h3)) * 0.17;
            float dd = length(xz - at) / max(rb, 1e-4);
            float dome = sqrt(saturate(1.0 - dd * dd)) * rb * (u < 0.82 ? 1.0 : 1.0 - (u - 0.82) / 0.05);
            if (u > 0.82) dome = max(dome, 0.0) - exp(-pow((dd - 1.0 - (u - 0.82) * 6.0) * 5.0, 2.0)) * -0.006 * (1.0 - (u - 0.82) / 0.18);   // the ring a burst leaves
            h += max(dome, 0.0) * bubbles;
        }
    }
    return h;
}

float4 TarShade(float2 px, float3 p, float3 n, float wet, float3 tint)
{
    float3 key = KeyWorld();
    float3 view = normalize(WEye.xyz - p);
    float3 r = reflect(-view, n);
    float fres = 0.035 + 0.965 * pow(1.0 - saturate(dot(n, view)), 5.0);
    float3 col = tint * (0.45 + 0.75 * saturate(dot(n, key)));
    col += Mirror(p, r) * float3(0.86, 0.80, 0.70) * (fres * 0.85 + 0.010) * wet;
    float s = saturate(dot(r, key));
    col += (pow(s, 260.0) * 4.0 + pow(s, 30.0) * 0.10) * float3(1.0, 0.97, 0.92) * wet;
    col += pow(saturate(dot(r, normalize(float3(-0.6, 0.5, 0.35)))), 60.0) * float3(0.10, 0.13, 0.17) * wet;
    return float4(col, 1.0);
}

// d3: centre, radius. d4: climb height, seed, bubbles, coat the body
float4 Tar(float2 px, float alpha, float wet, float3 tint, float4 d3, float4 d4)
{
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float3 centre = d3.xyz;
    float radius = d3.w, seed = d4.y;
    float3 local = 0;
    float body = WBody.w > 0.0 ? BodyDist(p, local) - 0.03 : 1.0;
    float above = p.y - (WBody.w > 0.0 ? WBody.y : centre.y);

    if (d4.w > 0.5 && body < 0.03 && above > 0.015)
    {
        // coating the feet and shins: a ragged tide line with drips running back down it
        float ang = atan2(p.z - WBody.z, p.x - WBody.x);
        float drip = pow(Noise3(float3(ang * 5.5, seed, 1.0)), 3.0);
        float line_ = d4.x * (0.55 + 0.9 * Noise3(float3(p.xz * 13.0, seed))) + drip * d4.x * 0.95;
        float cover = smoothstep(line_ + 0.012, line_ - 0.012, above) * smoothstep(0.03, 0.008, body);
        if (cover > 0.01)
        {
            float3 n = NormalAt(px, p);
            float3 bump = float3(Noise3(local * 26.0), Noise3(local * 26.0 + 9.0), Noise3(local * 26.0 + 19.0)) - 0.5;
            n = normalize(n + bump * 0.55);
            float k = cover * alpha * 0.97;
            return float4(TarShade(px, p, n, wet, tint).rgb * k, k);
        }
    }
    if (body < 0.0 && above > 0.03) return 0;
    if (abs(p.y - centre.y) > 0.30) return 0;
    float edge = TarSwell(p.xz, centre.xz, radius, seed);
    if (edge < -0.10) return 0;
    float3 ground = NormalAt(px, p);
    float flatness = smoothstep(0.45, 0.70, ground.y);
    if (flatness <= 0.0) return 0;
    float e = 0.008;
    float hs[3] = { 0.0, 0.0, 0.0 };
    [loop] for (int tap = 0; tap < 3; tap++)
        hs[tap] = TarHeight(p.xz + float2(tap == 1 ? e : 0.0, tap == 2 ? e : 0.0), centre.xz, radius, seed, d4.z);
    float3 n = normalize(float3(-(hs[1] - hs[0]) / e, 1.0, -(hs[2] - hs[0]) / e));
    float cover = smoothstep(-0.006, 0.006, edge) * flatness;
    float4 o = 0;
    // the floor beside it is stained and shadowed by the lip
    float stain = smoothstep(-0.10, 0.0, edge) * (1.0 - cover) * flatness * 0.45;
    o.a = stain * alpha;
    if (cover > 0.0)
    {
        float thick = smoothstep(0.0, 0.05, edge);
        float3 col = TarShade(px, p, n, wet, tint).rgb;
        float a = lerp(0.78, 0.985, thick) * cover * alpha;
        o = float4(col * a + o.rgb * (1.0 - a), a + o.a * (1.0 - a));
    }
    return o;
}

// ---- Misery: rain that falls through the world, and a world that is wet with it ----

float RainSheet(float3 rd, float surfaceDist, float layer, float2 wind, float speed, float pxAngle)
{
    float radius = layer < 0.5 ? 1.5 : layer < 1.5 ? 3.2 : layer < 2.5 ? 6.4 : layer < 3.5 ? 12.5 : 24.0;
    float flat = length(rd.xz);
    float t = radius / max(flat, 0.08);
    if (t > surfaceDist || flat < 0.08) return 0.0;
    float y = WEye.y + rd.y * t;
    float around = atan2(rd.z, rd.x) / 6.28318531 + 0.5;
    float columns = floor(6.28318531 * radius / (0.085 + 0.022 * layer));
    // the slant: wind carries each drop sideways as it falls, seen along the cylinder
    float2 tangent = float2(-rd.z, rd.x) / flat;
    float slant = dot(wind, tangent) / speed;
    float x = (around + y * slant / (6.28318531 * radius)) * columns;
    float id = floor(x);
    float wrapped = fmod(id + columns * 4.0, columns);
    float h1 = H31(float3(wrapped, layer, 1.0)), h2 = H31(float3(wrapped, layer, 2.0));
    float spacing = 0.9 + 0.8 * h2;
    float v = (y + Misc.x * speed * (0.9 + 0.2 * h1)) / spacing + h1 * 17.0;
    float row = floor(v), f = frac(v);
    float h3 = H31(float3(wrapped, row, layer + 3.0));
    if (h3 > 0.62) return 0.0;
    float at = 0.18 + 0.64 * H31(float3(wrapped, row, layer + 5.0));
    float dx = abs(frac(x) - at) * (6.28318531 * radius / columns);
    float len = (0.20 + 0.30 * h3) / spacing;
    float tail = smoothstep(0.0, len * 0.25, f) * smoothstep(len, len * 0.35, f);
    float pixel = t * pxAngle;
    float width = 0.0013 + 0.0006 * h2;
    float line_ = saturate((width + pixel * 0.7 - dx) / max(pixel, 1e-4)) * saturate(width / pixel * 1.5 + 0.34);
    return line_ * tail;
}

float3 RippleNormal(float2 xz, float rate, out float ring)
{
    float2 grad = 0;
    ring = 0;
    [loop] for (int layer = 0; layer < 2; layer++)
    {
        float cs = layer == 0 ? 0.34 : 0.23;
        float2 g = floor(xz / cs + float(layer) * 0.37);
        float h1 = H31(float3(g, 3.0 + layer)), h2 = H31(float3(g, 5.0 + layer)), h3 = H31(float3(g, 7.0 + layer));
        float2 c = (g - float(layer) * 0.37 + 0.3 + 0.4 * float2(h1, h2)) * cs;
        float u = frac(Misc.x * rate * (0.8 + 0.5 * h3) + h3);
        float2 q = xz - c;
        float r = length(q), R = u * cs * 0.30 + 0.006;
        float w = 0.008 + 0.012 * u;
        float x = (r - R) / w;
        float env = exp(-x * x) * (1.0 - u) * (1.0 - u);
        grad += q / max(r, 1e-4) * (-2.0 * x * env);
        ring += env;
    }
    return normalize(float3(-grad.x * 0.55, 1.0, -grad.y * 0.55));
}

// d3: wind xz, seed, grade. d4: rain density, wetness, fall speed
float4 Rain(float2 px, float alpha, float3 tint, float4 d3, float4 d4)
{
    float3 p;
    bool hit = SurfaceAt(px, p);
    float dist = hit ? length(p - WEye.xyz) : 400.0;
    float3 rd = RayDir(px);
    float grade = d3.w, wet = d4.y;
    float keep = 1.0 - 0.85 * HudKeep(px);
    float3 col = Scene(px, 0.0);

    float upward = 0.0;
    if (hit && dist < 55.0)
    {
        float3 n = NormalAt(px, p);
        upward = smoothstep(0.72, 0.90, n.y);
        float far = smoothstep(55.0, 28.0, dist);
        if (upward > 0.0)
        {
            float pooled = smoothstep(0.50, 0.60, Fbm3(float3(p.xz * 0.55, 4.0)));
            float ring = 0.0;
            float3 nr = float3(0, 1, 0);
            if (dist < 22.0) nr = RippleNormal(p.xz, 1.5, ring);
            nr = normalize(lerp(normalize(n + (float3(Noise3(p * 7.0), 0.5, Noise3(p * 7.0 + 4.0)) - 0.5) * 0.14), nr, 0.35 + 0.65 * pooled));
            float fres = 0.05 + 0.95 * pow(1.0 - saturate(dot(nr, -rd)), 4.0);
            float w = upward * wet * far;
            col *= 1.0 - w * (0.26 + 0.22 * pooled);                           // wet stone is darker
            float gloss = saturate(fres * (0.55 + 0.9 * pooled)) * w;
            [branch] if (gloss > 0.035) col = lerp(col, Mirror(p, reflect(rd, nr)), gloss);
            col += ring * (0.05 + 0.10 * pooled) * w * float3(0.65, 0.75, 0.9);
            // crowns thrown up where drops land
            float2 g = floor(p.xz / 0.11);
            float u = frac(Misc.x * 3.1 + H31(float3(g, 9.0)));
            float2 at = (g + 0.3 + 0.4 * float2(H31(float3(g, 11.0)), H31(float3(g, 13.0)))) * 0.11;
            if (H31(float3(g, floor(Misc.x * 3.1 + H31(float3(g, 9.0))))) > 0.72 && dist < 18.0)
                col += smoothstep(0.016, 0.004, length(p.xz - at)) * smoothstep(0.35, 0.0, u) * 0.40 * w;
        }
        else
        {
            // walls, plants and people: darker, with a running sheen
            float w = wet * far * (1.0 - upward);
            col *= 1.0 - 0.17 * w;
            float3 nn = normalize(n + (float3(Noise3(float3(p.x * 40.0, p.y * 6.0 + Misc.x * 2.0, p.z * 40.0)), 0.5, 0.5) - 0.5) * 0.35);
            col += pow(saturate(dot(reflect(rd, nn), KeyWorld())), 24.0) * 0.20 * w * float3(0.75, 0.85, 1.0);
        }
    }

    // the overcast: colour drains, shadows turn slate, distance closes in
    float l = Luma(col);
    col = lerp(col, l * float3(0.84, 0.95, 1.12), 0.46 * grade);
    col *= 1.0 - (hit ? 0.20 : 0.34) * grade;
    float haze = hit ? 1.0 - exp(-max(dist - 7.0, 0.0) * 0.022) : 0.62;
    col = lerp(col, float3(0.105, 0.132, 0.175) * (0.85 + 0.3 * Noise4(px / 700.0 + float2(Misc.x * 0.012, 0)).r), haze * 0.78 * grade);

    // the rain: five sheets about the eye, each hidden by whatever stands nearer than it
    float pxAngle = length(RayDir(px + float2(1, 0)) - rd);
    float fall = d4.z;
    float acc = 0.0;
    [loop] for (int i = 0; i < 5; i++)
        acc += RainSheet(rd, dist, float(i), d3.xy, fall, pxAngle) * (i == 0 ? 0.42 : i == 1 ? 0.50 : i == 2 ? 0.46 : i == 3 ? 0.38 : 0.28);
    float middle = smoothstep(0.02, 0.30, length((px - Screen.xy * 0.5) / Screen.y));
    float3 drop = lerp(float3(0.34, 0.42, 0.55), Scene(float2(px.x, px.y * 0.4), 5.0) * 1.3 + 0.18, 0.45);
    col += drop * acc * d4.x * (0.55 + 0.45 * middle) * tint;
    float k = alpha * keep;
    return float4(col * k, k);
}

// ---- Windburn: sand skating over the ground, dust on the air, the face rubbed raw ----

float DustSheet(float3 rd, float surfaceDist, float layer, float3 wind, float speed, float pxAngle)
{
    float radius = layer < 0.5 ? 1.7 : layer < 1.5 ? 3.8 : layer < 2.5 ? 8.0 : 17.0;
    float flat = length(rd.xz);
    float t = radius / max(flat, 0.08);
    if (t > surfaceDist || flat < 0.08) return 0.0;
    float y = WEye.y + rd.y * t;
    float around = atan2(rd.z, rd.x) / 6.28318531 + 0.5;
    float circle = 6.28318531 * radius;
    float along = dot(wind.xz, float2(-rd.z, rd.x) / flat);   // how much of the wind crosses the view here
    float sgn = along < 0.0 ? -1.0 : 1.0;
    float rowH = 0.055 + 0.030 * layer;
    float wob = sin(around * circle * 1.7 + layer * 2.0 + Misc.x * 2.3) * 0.07;
    float row = floor((y + wob) / rowH);
    float h1 = H31(float3(row, layer, 7.0)), h2 = H31(float3(row, layer, 11.0));
    float cellL = 0.55 + 0.9 * h1;
    float u = (around * circle - Misc.x * speed * along * (0.7 + 0.6 * h2)) / cellL + h2 * 31.0;
    float cellIndex = floor(u), f = frac(u);
    float h3 = H31(float3(row, fmod(cellIndex, 512.0), layer + 2.0));
    if (h3 > 0.40) return 0.0;
    float len = clamp((0.13 + 0.34 * abs(along)) / cellL, 0.06, 0.75);
    float head = sgn > 0.0 ? f : 1.0 - f;
    float tail = smoothstep(0.0, len, head) * smoothstep(len + 0.02, len, head);
    float dy = abs(frac((y + wob) / rowH) - (0.25 + 0.5 * h3 / 0.4)) * rowH;
    float pixel = t * pxAngle;
    float width = 0.0018 + 0.0022 * H31(float3(row, cellIndex, 5.0));
    float line_ = saturate((width + pixel * 0.7 - dy) / max(pixel, 1e-4)) * saturate(width / pixel + 0.30);
    return line_ * tail;
}

// d3: wind xz, gust, haze. d4: grain density, skin flush
float4 Dust(float2 px, float alpha, float3 tint, float4 d3, float4 d4)
{
    float3 p;
    bool hit = SurfaceAt(px, p);
    float dist = hit ? length(p - WEye.xyz) : 400.0;
    float3 rd = RayDir(px);
    float3 wind = normalize(float3(d3.x, 0.0, d3.y));
    float gust = d3.z;
    float keep = 1.0 - 0.85 * HudKeep(px);
    float3 col = Scene(px, 0.0);
    float t = Misc.x;

    if (hit && dist < 40.0)
    {
        float3 n = NormalAt(px, p);
        float up = smoothstep(0.70, 0.92, n.y);
        if (up > 0.0)
        {
            // saltation: thin snakes of sand running along the floor
            float a = dot(p.xz, wind.xz), b = dot(p.xz, float2(-wind.z, wind.x));
            b += sin(a * 2.1 - t * 2.6) * 0.07 + (Noise3(float3(a * 0.7, b * 0.7, 2.0)) - 0.5) * 0.45;
            float s1 = Noise3(float3((a - t * 5.6) * 0.75, b * 8.5, 3.0));
            float s2 = Noise3(float3((a - t * 7.4) * 1.7, b * 21.0, 9.0));
            float snake = smoothstep(0.54, 0.80, s1) * (0.45 + 0.85 * smoothstep(0.35, 0.75, s2));
            float patchy = smoothstep(0.30, 0.62, Noise3(float3((a - t * 3.1) * 0.22, b * 0.5, 13.0)));
            float w = snake * patchy * up * (0.30 + 0.85 * gust) * smoothstep(40.0, 18.0, dist);
            col = lerp(col, tint * (0.85 + 0.5 * s2), saturate(w * 0.80));
        }
        if (WBody.w > 0.0 && d4.y > 0.0)
        {
            // the wind rubs exposed skin raw: warm-toned pixels about the head turn red
            float3 local;
            if (BodyDist(p, local) < 0.02 && p.y > WBody.y + WBody.w * 0.80)
            {
                float3 c = sqrt(max(col, 0.0));
                float skin = smoothstep(0.04, 0.12, c.r - c.b) * smoothstep(0.0, 0.05, c.r - c.g) * smoothstep(0.24, 0.40, c.r) * smoothstep(0.42, 0.30, c.r - c.b);
                col *= lerp(float3(1, 1, 1), float3(1.14, 0.64, 0.58), skin * d4.y);
            }
        }
    }

    // dust in the air, thickening with distance and rolling with the gust
    float roll = Fbm3(float3(rd.x * 3.0 - t * 0.55 * wind.x, rd.y * 6.0, rd.z * 3.0 - t * 0.55 * wind.z));
    float haze = (hit ? 1.0 - exp(-max(dist - 4.0, 0.0) * (0.010 + 0.030 * gust)) : 0.42 * gust + 0.10) * (0.55 + 0.9 * roll) * d3.w;
    col = lerp(col, tint * (0.55 + 0.35 * roll), saturate(haze) * 0.78);

    float pxAngle = length(RayDir(px + float2(1, 0)) - rd);
    float acc = 0.0;
    [loop] for (int i = 0; i < 4; i++)
        acc += DustSheet(rd, dist, float(i), wind, 9.0, pxAngle) * (i == 0 ? 0.90 : i == 1 ? 0.82 : i == 2 ? 0.66 : 0.50);
    float middle = smoothstep(0.03, 0.34, length((px - Screen.xy * 0.5) / Screen.y));
    float grain = saturate(acc * d4.x * (0.30 + 0.90 * gust)) * (0.45 + 0.55 * middle);
    col = lerp(col, tint * 1.05 + 0.025, grain);
    float k = alpha * keep;
    return float4(col * k, k);
}

// ---- Electrocution: an arc is a lamp; what is near it is lit by it ----
float4 ArcLight(float2 px, float alpha, float intensity, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float3 n = NormalAt(px, p);
    float sum = 0.0;
    float4 lamps[3] = { d3, d4, d5 };
    [loop] for (int i = 0; i < 3; i++)
    {
        float3 l = lamps[i].xyz - p;
        float d2 = dot(l, l);
        float facing = saturate(dot(n, l / sqrt(max(d2, 1e-5))) * 0.65 + 0.42);
        sum += lamps[i].w * facing / (1.0 + d2 * 3.5) * smoothstep(9.0, 1.0, d2);
    }
    if (sum < 0.003) return 0;
    float3 albedo = pow(max(Scene(px, 0.0), 0.0), 0.55) * 0.75 + 0.05;   // lifted, so a night scene still catches the light
    return float4(tint * albedo * sum * intensity * alpha * (1.0 - HudKeep(px)), 0.0);
}

// ---- Electrocution: where it earthed, the floor is left charred and faintly glowing ----
float4 Scorch(float2 px, float alpha, float heat, float radius, float3 tint, float4 d3)
{
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    if (abs(p.y - d3.y) > 0.22) return 0;
    float2 q = p.xz - d3.xz;
    float r = length(q) / radius;
    if (r > 1.4) return 0;
    float3 v = Voronoi3(float3(q * 14.0 + (Fbm3(float3(q * 21.0, 1.0)) - 0.5) * 1.6, d3.w));
    float ragged = Fbm3(float3(q * 9.0, d3.w));
    float burnt = smoothstep(1.15, 0.35, r + (ragged - 0.5) * 0.9);
    float branch = pow(saturate(1.0 - abs(Noise3(float3(atan2(q.y, q.x) * 3.2, r * 2.2, d3.w)) - 0.5) * 9.0), 2.0) * smoothstep(1.4, 0.5, r);
    float char_ = saturate(burnt * 0.85 + branch * 0.6);
    float ember = (1.0 - smoothstep(0.01, 0.075, v.y)) * burnt * heat * smoothstep(0.42, 0.72, Noise3(float3(q * 23.0, d3.w + Misc.x * 0.7))) * 0.8
                + branch * heat * 0.55;
    float k = char_ * alpha * 0.82;
    float3 col = float3(0.006, 0.005, 0.005) * k + tint * ember * alpha * 0.9;
    return float4(col, k);
}

// ---- Infirmity: the healing meets a skin it cannot pass ----
// d3: centre, radius x. d4: where it struck (unit, from the centre), radius y. d5: greyness, time since the strike, strength of the film
float4 Membrane(float2 px, float alpha, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 rd = RayDir(px);
    float3 radii = float3(d3.w, d4.w, d3.w);
    float3 o = (WEye.xyz - d3.xyz) / radii, d = rd / radii;
    float a = dot(d, d), b = dot(o, d), c = dot(o, o) - 1.0;
    float disc = b * b - a * c;
    if (disc <= 0.0) return 0;
    float3 p;
    float dist = SurfaceAt(px, p) ? length(p - WEye.xyz) : 1e5;
    float grey = d5.x, since = d5.y, strength = d5.z;
    float3 glow = 0;
    float2 bend = 0;
    float shown = 0.0;
    [loop] for (int face = 0; face < 2; face++)
    {
        float t = (-b + (face == 0 ? sqrt(disc) : -sqrt(disc))) / a;   // far side first
        if (t <= 0.0 || t > dist) continue;
        float3 at = o + d * t;                                    // on the unit sphere
        float3 n = normalize(at / radii);
        float rim = pow(1.0 - saturate(abs(dot(n, rd))), 2.6);
        float angle = acos(clamp(dot(normalize(at), normalize(d4.xyz)), -1.0, 1.0));
        float wave = 0.0;
        if (since >= 0.0)
        {
            float x = (angle - since * 3.6) / 0.16;
            wave = exp(-x * x) * exp(-since * 1.6);
            wave += exp(-pow((angle - since * 2.1 + 0.25) / 0.11, 2.0)) * exp(-since * 2.4) * 0.55;
        }
        // a film's colours drift as it thins and drains
        float thick = Noise3(at * 2.4 + float3(0, -Misc.x * 0.18, 0)) * 1.3 + at.y * 0.55 + wave * 0.9;
        float3 iris = 0.5 + 0.5 * cos(6.28318531 * (thick * 1.35 + float3(0.0, 0.33, 0.67)));
        float3 film = lerp(float3(1.0, 0.93, 0.80), iris, 0.55);
        film = lerp(film, Luma(film).xxx * 0.62, grey);
        float side = face == 0 ? 0.45 : 1.0;
        float light = rim * 0.55 + wave * 0.85 + exp(-angle * angle * 7.0) * exp(-max(since, 0.0) * 3.0) * step(0.0, since) * 0.9;
        float3 key = KeyWorld();
        float spec = pow(saturate(dot(reflect(rd, n), key)), 90.0) * 1.6;
        glow += (film * light * tint + spec * float3(1.0, 0.97, 0.92)) * side * strength;
        float2 ns = float2(dot(n, CamR.xyz), -dot(n, CamU.xyz));
        bend += ns * (wave * 16.0 + rim * 3.0) * side;
        shown = max(shown, saturate(wave * 0.9 + rim * 0.35) * strength);
    }
    float unit = Screen.y / 1080.0;
    float3 seen = Scene(px - bend * unit * strength, 0.0);
    float k = shown * alpha;
    return float4(seen * k + glow * alpha, k);
}

// ---- Pacification: ribbons of woven silk wound about the arm ----
// d3: elbow, arm radius. d4: hand, cinch 0..1. d5: wound 0..1, seed, light drawn in
float4 Bands(float2 px, float alpha, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 a = d3.xyz, b = d4.xyz;
    float3 axis = b - a;
    float len = length(axis);
    if (len < 0.05) return 0;
    axis /= len;
    float radius = d3.w * lerp(1.85, 1.10, d4.w);
    float3 rd = RayDir(px);
    float3 oc = WEye.xyz - a;
    float3 dp = rd - axis * dot(rd, axis), op = oc - axis * dot(oc, axis);
    float A = dot(dp, dp), B = dot(dp, op), C = dot(op, op) - radius * radius;
    float disc = B * B - A * C;
    // a soft pale glow gathering round the arm
    float3 p;
    float dist = SurfaceAt(px, p) ? length(p - WEye.xyz) : 1e5;
    float4 o = 0;
    if (disc > 0.0 && A > 1e-6)
    {
        float3 u = normalize(cross(axis, float3(0.13, 1.0, 0.07)));
        float3 v = cross(axis, u);
        float3 key = KeyWorld();
        [loop] for (int face = 0; face < 2; face++)
        {
            float t = (-B + (face == 0 ? sqrt(disc) : -sqrt(disc))) / A;   // behind the arm first
            if (t <= 0.0 || t > dist + 0.012) continue;
            float3 h = oc + rd * t;
            float s = dot(h, axis) / len;                              // 0 at the elbow, 1 at the wrist
            if (s < 0.30 || s > 1.04) continue;
            float3 radial = (h - axis * dot(h, axis)) / radius;
            float ang = atan2(dot(radial, v), dot(radial, u)) / 6.28318531;
            float unwound = 1.0 - d5.x * 0.74;                          // winds on from the wrist upward
            float winding = smoothstep(unwound - 0.04, unwound + 0.02, s) * smoothstep(1.03, 0.98, s);
            if (winding <= 0.0) continue;
            float cover = 0.0, across = 0.0;
            float3 along = 0;
            [loop] for (int r = 0; r < 2; r++)
            {
                float dir = r == 0 ? 1.0 : -1.0;
                float phase = frac(ang * dir + s * len / 0.092 + d5.y + float(r) * 0.5);
                float w = 0.36;
                float x = (phase - 0.5) / (w * 0.5);
                float aa = 0.10;
                float m = smoothstep(1.0 + aa, 1.0 - aa, abs(x)) * (r == 0 ? 1.0 : smoothstep(0.62, 0.70, s));
                if (m > cover)
                {
                    cover = m; across = x;
                    float3 around = cross(axis, radial) * dir * 6.28318531 * radius;
                    along = normalize(around - axis * 0.092);
                }
            }
            if (cover <= 0.0) continue;
            float3 n = normalize(radial + cross(along, radial) * across * 0.45);
            if (dot(n, rd) > 0.0) n = -n;
            float weave = sin(across * 21.0) * 0.5 + 0.5;
            float cross_ = sin((s * len * 900.0) + across * 5.0) * 0.5 + 0.5;
            float3 silk = tint * (0.30 + 0.55 * saturate(dot(n, key) * 0.6 + 0.45)) * (0.80 + 0.22 * weave + 0.10 * cross_);
            float3 halfv = normalize(key - rd);
            float th = dot(along, halfv);
            float sheen = pow(saturate(1.0 - th * th), 30.0) * saturate(dot(n, key) * 0.5 + 0.6);
            silk += sheen * float3(0.75, 0.68, 0.72) * (0.55 + 0.45 * weave);
            silk += pow(1.0 - saturate(abs(dot(n, rd))), 3.0) * tint * 0.55;
            float selvedge = smoothstep(0.70, 0.88, abs(across));
            silk = lerp(silk, silk * 1.45 + float3(0.10, 0.08, 0.04), selvedge);
            silk += d5.z * float3(0.55, 0.42, 0.62) * exp(-pow((s - frac(Misc.x * 0.33) * 0.75 - 0.3) / 0.05, 2.0));   // the arm's strength being drawn off
            float alphaHere = cover * winding * (face == 0 ? 0.92 : 0.97);
            o = float4(silk * alphaHere + o.rgb * (1.0 - alphaHere), alphaHere + o.a * (1.0 - alphaHere));
        }
    }
    float3 ab = b - a;
    float closest = 1e5;
    {
        float3 w0 = WEye.xyz - (a + ab * 0.66);
        float along_ = max(-dot(w0, rd), 0.0);
        float3 q = w0 + rd * along_;
        if (along_ < dist + 0.15) closest = length(q);
    }
    float halo = exp(-closest * closest / (radius * radius * 3.2)) * 0.10 * d5.x;
    o.rgb += tint * halo * (1.0 - o.a * 0.7);
    return o * alpha;
}

// ---- Pacification: a paper seal hung from the wrist ----
// d3: top of the paper, half width. d4: down direction, length. d5: seed
float4 SealTag(float2 px, float alpha, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 top = d3.xyz, down = normalize(d4.xyz);
    float3 side = normalize(cross(down, CamF.xyz));
    float3 n = cross(side, down);
    float3 rd = RayDir(px);
    float denom = dot(rd, n);
    if (abs(denom) < 1e-5) return 0;
    float t = dot(top - WEye.xyz, n) / denom;
    if (t <= 0.0) return 0;
    float3 p;
    if (SurfaceAt(px, p) && length(p - WEye.xyz) < t - 0.02) return 0;
    float3 h = WEye.xyz + rd * t - top;
    float v = dot(h, down) / d4.w;
    float u = dot(h, side) / d3.w + sin(v * 4.6 - Misc.x * 3.1 + d5.x) * 0.22 * v;
    float aa = t * length(RayDir(px + float2(1, 0)) - rd) / d3.w;
    float edge = min(1.0 - abs(u), min(v, 1.0 - v) * d4.w / d3.w);
    float cover = smoothstep(-aa, aa, edge + (Noise3(float3(u * 9.0, v * 24.0, d5.x)) - 0.5) * 0.035);
    if (cover <= 0.0) return 0;
    float fibre = Noise3(float3(u * 14.0, v * 70.0, 2.0)) * 0.55 + Noise3(float3(u * 60.0, v * 17.0, 5.0)) * 0.45;
    float3 paper = float3(0.62, 0.52, 0.34) * (0.82 + 0.34 * fibre) * (0.86 + 0.20 * smoothstep(0.0, 0.25, edge));
    float fold = 0.80 + 0.28 * sin(v * 4.6 - Misc.x * 3.1 + d5.x + 1.2) * v + 0.06 * sign(u);
    paper *= fold;
    // an invented seal: a double ring, a spine and three bars, in cinnabar ink
    float2 q = float2(u, (v - 0.36) * d4.w / d3.w);
    float ring = min(abs(length(q) - 0.62), abs(length(q) - 0.46) + 0.035);
    float spine = max(abs(u) - 0.02, max(0.14 - v, v - 0.88));
    float ink = smoothstep(0.075, 0.03, ring) + smoothstep(0.045 + aa, 0.02, spine);
    [loop] for (int k = 0; k < 3; k++)
    {
        float yy = 0.62 + 0.095 * float(k);
        float bar = max(abs(v - yy - 0.012 * sin(u * 6.0 + float(k))) * d4.w / d3.w - 0.035, abs(u) - (0.52 - 0.09 * float(k)));
        ink += smoothstep(aa + 0.01, -aa, bar);
    }
    ink += smoothstep(aa, -aa, max(abs(v - 0.055) * d4.w / d3.w - 0.07, abs(u) - 0.66));
    ink = saturate(ink * (0.7 + 0.6 * Noise3(float3(u * 31.0, v * 90.0, 8.0))));
    paper = lerp(paper, float3(0.20, 0.014, 0.008) * fold, ink * 0.92);
    paper += tint * 0.04;
    float a = cover * alpha * 0.97;
    return float4(paper * a, a);
}

// ---- Slow: where one was a moment ago, one still is ----
// d3: the point the old picture stood at, slot. d4: how far you have moved since (0..1), how old the memory is
float4 Echo(float2 px, float alpha, float3 tint, float4 d3, float4 d4)
{
    int slot = int(d3.w + 0.5);
    float3 rd = RayDir(px);
    float depthAlong = dot(rd, CamF.xyz);
    if (depthAlong < 0.1) return 0;
    float t = dot(d3.xyz - WEye.xyz, CamF.xyz) / depthAlong;
    if (t <= 0.0) return 0;
    float3 X = WEye.xyz + rd * t;
    float3 p;
    bool hit = SurfaceAt(px, p);
    if (hit && length(p - WEye.xyz) < t - 0.45) return 0;   // something stands in front of the memory
    float4 oc = X.x * Past[slot * 4] + X.y * Past[slot * 4 + 1] + X.z * Past[slot * 4 + 2] + Past[slot * 4 + 3];
    if (oc.w <= 0.05) return 0;
    float2 uv = float2(oc.x / oc.w * 0.5 + 0.5, 0.5 - oc.y / oc.w * 0.5);
    // standing still the memories would lie exactly on you: let each slip sideways out of you and back, the older the further
    float still = 1.0 - d4.x;
    uv.x += sin(Misc.x * 1.35 - d4.y * 5.0) * still * (0.008 + 0.030 * d4.y);
    uv.y += still * d4.y * 0.012;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0;
    float4 s = HistAt(slot, uv);
    float2 e = float2(5.0, 5.0) * Screen.zw;
    float around = (HistAt(slot, uv + float2(e.x, 0)).a + HistAt(slot, uv - float2(e.x, 0)).a
                  + HistAt(slot, uv + float2(0, e.y)).a + HistAt(slot, uv - float2(0, e.y)).a) * 0.25;
    float mask = s.a;
    float rim = saturate(abs(mask - around) * 1.7);
    if (mask < 0.01 && rim < 0.01) return 0;
    float3 old = Lin(s.rgb);
    float3 col = lerp(old, Luma(old) * tint * 1.5 + tint * 0.05, 0.55);
    float k = mask * alpha;
    float3 glow = tint * rim * alpha * (0.22 + 0.65 * d4.x);
    return float4(col * k + glow, k);
}

// ---- the life gone out of the character: their colours, not the world's ----
float4 Pallor(float2 px, float alpha, float amount, float3 tint, float4 d3)
{
    float3 p;
    if (WBody.w <= 0.0 || !SurfaceAt(px, p)) return 0;
    float3 local;
    float d = BodyDist(p, local) - 0.035;
    if (d > 0.03 || p.y < WBody.y + 0.02) return 0;
    float3 col = Scene(px, 0.0);
    float l = Luma(col);
    float3 pale = l * tint + tint * 0.012;
    float blotch = 0.72 + 0.56 * Fbm3(local * 9.0 + float3(0, -Misc.x * d3.x, 0));
    col = lerp(col, pale, saturate(amount * blotch)) * (1.0 - 0.16 * amount);
    float k = alpha * smoothstep(0.03, -0.01, d);
    return float4(col * k, k);
}

float4 PSStone(VA i) : SV_Target
{
    float4 a = Row(i.inst, 0);
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    return Stone(i.pos.xy * Misc.w, a.y, a.z, a.w, Lin(Row(i.inst, 2).rgb) * 1.9, Row(i.inst, 3), Row(i.inst, 4), Row(i.inst, 5));
}
float4 PSTar(VA i) : SV_Target
{
    float4 a = Row(i.inst, 0);
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    return Tar(i.pos.xy * Misc.w, a.y, a.w, Lin(Row(i.inst, 2).rgb), Row(i.inst, 3), Row(i.inst, 4));
}
float4 PSRain(VA i) : SV_Target
{
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    return Rain(i.pos.xy * Misc.w, Row(i.inst, 0).y, Lin(Row(i.inst, 2).rgb), Row(i.inst, 3), Row(i.inst, 4));
}
float4 PSDust(VA i) : SV_Target
{
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    return Dust(i.pos.xy * Misc.w, Row(i.inst, 0).y, Lin(Row(i.inst, 2).rgb), Row(i.inst, 3), Row(i.inst, 4));
}

float4 PSWorld(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    int style = int(a.x + 0.5);
    float alpha = a.y;
    float3 tint = Lin(c.rgb);
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    if (style == 4) return ArcLight(px, alpha, a.z, tint, d3, d4, d5);
    if (style == 5) return Scorch(px, alpha, a.z, a.w, tint, d3);
    if (style == 6) return Membrane(px, alpha, tint * 1.5, d3, d4, d5);
    if (style == 7) return Bands(px, alpha, tint, d3, d4, d5);
    if (style == 8) return SealTag(px, alpha, tint, d3, d4, d5);
    if (style == 9) return Echo(px, alpha, tint, d3, d4);
    return Pallor(px, alpha, a.z, tint / max(Luma(tint), 0.05), d3);
}

// ---------------------------------------------------------------- the frame history: the game's picture, the character marked in alpha
float4 PSSnapshot(float4 pos : SV_Position) : SV_Target
{
    float2 px = pos.xy * Misc.w;
    float3 raw = SceneTex.SampleLevel(Clamp_, px * Screen.zw, 1.0).rgb;
    float mask = 0.0;
    float3 p;
    if (WBody.w > 0.0 && SurfaceAt(px, p))
    {
        float3 local;
        mask = smoothstep(0.075, 0.035, BodyDist(p, local)) * smoothstep(0.02, 0.06, p.y - WBody.y);
    }
    return float4(raw, mask);
}

// ================================================================ sparks

struct VS2
{
    float4 pos : SV_Position;
    float4 a : TEXCOORD0;   // along, across (px), segment length, halo reach factor
    float4 b : TEXCOORD1;   // radius a, radius b (px), view distance a, view distance b
    float4 c : TEXCOORD2;   // colour
    float4 d : TEXCOORD3;   // style, intensity, seed, softness
};

VS2 VSSpark(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    VS2 o;
    float4 A = Row(inst, 0), B = Row(inst, 1), C = Row(inst, 2), D = Row(inst, 3), E = Row(inst, 4);
    float4 ca = ClipOf(A.xyz), cb = ClipOf(B.xyz);
    o.a = o.b = o.c = o.d = 0;
    if (ca.w < 0.12 || cb.w < 0.12) { o.pos = float4(2, 2, 2, 1); return o; }
    float2 pa = PxOf(ca), pb = PxOf(cb);
    float ppm = CamR.w * Screen.y * 0.5;
    float ra = max(A.w * ppm / ca.w, D.w), rb = max(B.w * ppm / cb.w, D.w);
    float glow = max(E.y, 1.0);
    float reach = max(ra, rb) * glow + 1.5;
    float2 dir = pb - pa;
    float len = length(dir);
    float2 t = len > 0.01 ? dir / len : float2(1, 0), n = float2(-t.y, t.x);
    float2 q = Quad[id];
    float along = lerp(-reach, len + reach, q.x), across = q.y * reach;
    o.pos = ToClip(pa + t * along + n * across);
    o.a = float4(along, across, len, glow);
    o.b = float4(ra, rb, ca.w, cb.w);
    o.c = C;
    o.d = float4(D.x, D.y, D.z, E.x);
    return o;
}

float4 PSSpark(VS2 i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    int style = int(i.d.x + 0.5);
    float len = i.a.z;
    float h = len > 0.01 ? saturate(i.a.x / len) : 0.0;
    float2 q = float2(i.a.x - h * len, i.a.y);
    float r = lerp(i.b.x, i.b.y, h);
    float x = length(q) / max(r, 0.3);
    float seed = i.d.z, intensity = i.d.y;
    float3 col = Lin(i.c.rgb);
    float alpha = i.c.a;
    float4 o = 0;
    if (style == 0)        // an arc: white-hot thread, coloured sheath, faint air glow
    {
        float core = saturate(1.35 - x * 1.35);
        float sheath = exp(-x * x * 0.55);
        float halo = exp(-x * x / (i.a.w * i.a.w) * 5.0);
        float3 rgb = lerp(col, float3(1.0, 0.98, 1.0), core) * core * 2.6 + col * (sheath * 0.85 + halo * 0.22);
        o = float4(rgb * intensity * alpha, core * 0.55 * alpha);
    }
    else if (style == 1)   // a mote of light
    {
        float g = exp(-x * x * 2.6) + exp(-x * x * 0.45) * 0.30;
        float3 rgb = lerp(col, float3(1, 1, 1), exp(-x * x * 9.0) * 0.6) * g * intensity;
        o = float4(rgb * alpha, saturate(g) * alpha * 0.30);
    }
    else if (style == 2)   // a chip of stone: angular, lit on one face
    {
        float ang = atan2(q.y, q.x);
        float edge = 0.62 + 0.55 * Noise4(float2(ang * 0.33 + seed, seed * 3.0)).g;
        float m = saturate((edge - x) * r * 0.7);
        float facet = Noise4(float2(q.x / max(r, 1.0) * 0.45 + seed, q.y / max(r, 1.0) * 0.45)).b;
        float lit = 0.30 + 1.05 * saturate(facet * 1.4 - q.y / max(r, 1.0) * 0.35);
        o = float4(col * lit, 1.0) * m * alpha;
    }
    else if (style == 3)   // breath, smoke, dust: a soft ragged puff
    {
        float2 uv = q / max(r, 1.0);
        float4 n = Noise4(uv * 0.30 + float2(seed, seed * 1.7 - Misc.x * 0.05));
        float4 m = Noise4(uv * 0.85 - float2(seed * 2.0, Misc.x * 0.09));
        float dens = saturate((1.0 - x) * 1.25 + (n.r - 0.55) * 1.5 + (m.g - 0.5) * 0.6) * saturate(1.0 - x * x);
        float a = smoothstep(0.0, 0.9, dens) * alpha;
        o = float4(col * (0.70 + 0.55 * n.g) * intensity * a, a);
    }
    else if (style == 4)   // a wet strand or clot: round, glossy, dark
    {
        float m = saturate((1.0 - x) * r + 0.5);
        float side = clamp(q.y / max(r, 0.5), -1.0, 1.0);
        float z = sqrt(saturate(1.0 - side * side));
        float3 n = normalize(float3(q.x / max(r, 0.5) * 0.6, side, z + 0.05));
        float3 key = normalize(float3(KeyDir.x, KeyDir.y, max(KeyDir.z, 0.3)));
        float spec = pow(saturate(dot(reflect(float3(0, 0, -1), n), key)), 30.0) * 1.1;
        float fres = pow(1.0 - z, 3.0);
        float a = m * alpha;
        o = float4((col * (0.35 + 0.65 * saturate(dot(n, key))) + spec * intensity + fres * 0.09) * a, a);
    }
    else                   // ash: a thin flake that turns as it drifts
    {
        float spin = Misc.x * (1.5 + frac(seed * 7.0) * 3.0) + seed * 11.0;
        float2 uv = Rot(q, spin) / max(r, 0.5);
        uv.y /= 0.22 + 0.55 * abs(sin(spin * 0.7));
        float ang = atan2(uv.y, uv.x);
        float edge = 0.60 + 0.60 * Noise4(float2(ang * 0.41 + seed, seed)).r;
        float m = saturate((edge - length(uv)) * r * 0.55);
        float lit = 0.55 + 0.45 * abs(cos(spin * 0.7));
        o = float4(col * lit * intensity, 1.0) * m * alpha;
    }
    float3 sp;
    if (SurfaceAt(px, sp))
    {
        float w = lerp(i.b.z, i.b.w, h);
        float vis = saturate((ClipOf(sp).w - w) / max(i.d.w, 0.001) + 1.0);
        o *= vis;
    }
    return o;
}
