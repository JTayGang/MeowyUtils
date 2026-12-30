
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
float Seen(float2 px, float dist, float soft)
{
    float3 p;
    if (dist <= 0.0 || !SurfaceAt(px, p)) return 1.0;
    return saturate((ClipOf(p).w - dist) / soft + 1.0);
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

// ================================================================ lens and eye

// ---- Sleep: sight going soft, and one's own eyelids ----
// d4.w 0: the blur (beneath everything else). d3: slip of the two eyes xy, blur radius in pixels. 1: the lids (over it all). open: half the gap at the middle, in half screen heights; below 0 is shut
float4 Drowse(float2 px, float alpha, float open, float3 tint, float4 d3, float4 d4)
{
    float2 q = px * Screen.zw * 2.0 - 1.0;
    float unit = Screen.y / 1080.0;
    if (d4.w < 0.5)
    {
        float R = d3.z * (0.65 + 0.55 * saturate(length(q)));
        float lod = log2(max(R * 0.55, 1.0));
        float3 col = 0;
        [loop] for (int i = 0; i < 20; i++)     // an even disc of taps, like a lens out of focus; a small mip alone would show its blocks
        {
            float ang = float(i) * 2.3999632, rad = sqrt((float(i) + 0.5) / 20.0) * R;
            col += Scene(px + float2(cos(ang), sin(ang)) * rad + d3.xy * ((i & 1) == 0 ? 1.0 : -1.0), lod);
        }
        return float4(col / 20.0 * alpha, alpha);
    }
    // two lids meeting a little below the middle, arched so they close from the corners in
    float t = d4.x;
    float fuzz = (Noise4(float2(q.x * 0.55 + d4.y, q.y * 0.30 + t * 0.02)).r - 0.5) * 0.10 + (Noise4(px / (210.0 * unit) + d4.y).g - 0.5) * 0.035;
    float gap = open * (1.0 - 0.42 * q.x * q.x) - 0.10 * q.x * q.x;
    float d = abs(q.y - 0.20 * (1.0 - saturate(open)) - 0.05 * q.x * q.x) - gap + fuzz;
    float soft = 0.13 + 0.09 * saturate(open);
    float lid = smoothstep(-soft, soft * 0.55, d);
    return float4(tint * lid, lid) * alpha;
}

// ---- Stun: the eyes knocked out of agreement, the last instant still burned on them ----
float4 Concuss(float2 px, float alpha, float radial, float doubled, float4 d3, float4 d4)
{
    float2 c = Screen.xy * 0.5, q = px - c;
    float r = length(q) / Screen.y;
    float edge = smoothstep(0.08, 0.75, r);
    float3 col = 0;
    float spread = radial * 0.075 * edge;
    [loop] for (int i = 0; i < 6; i++)
    {
        float s = (i - 2.0) / 5.0 * spread;
        col += Scene(c + q * (1.0 - s), radial * edge * 2.2);
    }
    col /= 6.0;
    float3 ghost = Scene(px + d3.xy * (0.55 + r), 0.6 + edge);
    col = lerp(col, ghost, doubled * 0.48);
    // the retinal imprint: what was seen at the moment of the blow, swimming away
    if (d3.z > 0.002)
    {
        float2 uv = (c + q * d3.w + d4.xy) * Screen.zw;
        float3 old = Lin(HistAt(3, uv).rgb);
        col = lerp(col, old * 1.2 + 0.015, d3.z);
    }
    float l = Luma(col);
    float dim = d4.z;
    col = lerp(col, float3(l, l, l) * float3(1.04, 1.0, 0.98), dim * 0.7);
    col *= 1.0 - dim * smoothstep(0.22, 0.95, r);
    // phosphenes: faint swarming light at the edge of sight
    float4 n = Noise4(px / 620.0 + float2(d4.w * 0.11, -d4.w * 0.09));
    float4 m = Noise4(px / 290.0 - float2(d4.w * 0.21, d4.w * 0.17));
    float ph = smoothstep(0.55, 0.85, n.r * 0.55 + m.g * 0.55) * edge * saturate(radial - 0.15);
    col += ph * float3(0.14, 0.15, 0.30) * 0.30;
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
    float cover = smoothstep(0.004, kind == 1 ? 0.07 : 0.05, h) * alpha * amount;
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
    float k = alpha;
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
    float k = edge * alpha * (0.22 + 0.18 * gust);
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
    float3 a = Lin(HistAt(int(slotA + 0.5), uv).rgb);
    float3 b = Lin(HistAt(int(slotB + 0.5), uv).rgb);
    float wa = d3.x, wb = d3.y;
    float3 col = (a * wa + b * wb) / max(wa + wb, 1e-3);
    col = lerp(col, Luma(col) * float3(1.16, 0.98, 0.74), 0.45);
    float k = saturate(wa + wb) * edge * alpha;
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
    if (style == 0) return Drowse(px, alpha, a.z, Lin(c.rgb), d3, d4);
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

// lightning far off behind the clouds: how bright the sky is that way, from where it stands (dir, in xz)
float StormGlow(float3 r, float2 dir)
{
    float2 flat = normalize(r.xz + 1e-5);
    float low = smoothstep(-0.12, 0.10, r.y) * exp(-saturate(r.y) * 1.9);
    float cloud = 0.35 + 1.3 * Noise4(r.xz / (max(r.y, 0.0) + 0.35) * 0.09).r;
    return pow(saturate(dot(flat, dir) * 0.5 + 0.5), 7.0) * low * cloud;
}
// now and then the bolt itself, thin and distant, forking once
float StormBolt(float3 r, float2 dir, float seed)
{
    float2 flat = normalize(r.xz + 1e-5);
    if (seed <= 0.0 || r.y < 0.0 || r.y > 0.42 || dot(flat, dir) < 0.8) return 0.0;
    float off = dir.x * flat.y - dir.y * flat.x, y = r.y;
    float path = (Noise4(float2(y * 0.42, seed)).r - 0.5) * 0.22 + (Noise4(float2(y * 1.9, seed + 0.31)).g - 0.5) * 0.07;
    float fork = path + (0.24 - y) * (0.35 + 0.4 * frac(seed * 7.3)) * (frac(seed * 3.7) < 0.5 ? -1.0 : 1.0) + (Noise4(float2(y * 2.3, seed + 0.63)).r - 0.5) * 0.06;
    float a = abs(off - path), b = abs(off - fork), px = 1.6 / (CamR.w * Screen.y * 0.5);
    float lit = saturate(1.6 - a / px) + exp(-a * 46.0) * 0.16;
    if (y < 0.24) lit += (saturate(1.3 - b / px) * 0.55 + exp(-b * 60.0) * 0.07) * smoothstep(0.05, 0.16, y);
    return lit * smoothstep(0.42, 0.30, y);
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

// What the rain does to the world; the drops themselves are VSDownpour's. d3.w grade. d4.y wetness. d5: lightning: the way it stands xz, how bright, its bolt (0 none)
float4 Rain(float2 px, float alpha, float4 d3, float4 d4, float4 d5)
{
    float3 p;
    bool hit = SurfaceAt(px, p);
    float dist = hit ? length(p - WEye.xyz) : 400.0;
    float3 rd = RayDir(px);
    float grade = d3.w, wet = d4.y;
    float3 col = Scene(px, 0.0);

    float upward = 0.0, mirror = 0.0;
    float3 n = float3(0, 1, 0), seen = rd;
    if (hit && dist < 55.0)
    {
        n = NormalAt(px, p);
        n = normalize(lerp(n, float3(0, 1, 0), smoothstep(0.970, 0.994, n.y)));       // level ground is level: depth is too coarse to say so, line by line
        upward = smoothstep(0.72, 0.90, n.y);
        float far = smoothstep(55.0, 28.0, dist);
        // the character is soaked by the game itself (EffectScene.Soaked): nothing is painted on them
        [branch] if (WBody.w > 0.0 && length(p - WBody.xyz - float3(0, WBody.w * 0.5, 0)) < WBody.w * 0.95)
        {
            float3 local;
            wet *= smoothstep(0.03, 0.08, p.y < WBody.y + 0.04 ? 1.0 : BodyDist(p, local));
        }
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
            mirror = gloss; seen = reflect(rd, nr);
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

    [branch] if (d5.z > 0.0005)
    {
        const float3 pale = float3(0.80, 0.88, 1.0);
        if (hit)
        {
            float facing = saturate(dot(n, normalize(float3(d5.x, 0.55, d5.y)))), near = exp(-dist * 0.012);
            col += (col * 5.5 + 0.10) * d5.z * (0.25 + 0.95 * facing) * near * pale;
            col += StormGlow(seen, d5.xy) * mirror * d5.z * 6.0 * pale;
        }
        else col += (StormGlow(rd, d5.xy) * 5.0 + 0.35 + StormBolt(rd, d5.xy, d5.w) * 9.0) * d5.z * pale;
    }
    float k = alpha;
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
    float k = alpha;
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
    return float4(tint * albedo * sum * intensity * alpha, 0.0);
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
    return Rain(i.pos.xy * Misc.w, Row(i.inst, 0).y, Row(i.inst, 3), Row(i.inst, 4), Row(i.inst, 5));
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
    else if (style == 6)   // spatter: a hair of water in flight from a to b, with no glow about it
    {
        float m = saturate(r - length(q) + 0.5) * smoothstep(0.0, 0.7, h) * alpha;
        m *= lerp(0.45, 1.0, saturate(Luma(Scene(px, 6.0)) * 5.0));
        o = float4(col * intensity, 0.35) * m;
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

// ================================================================ Doom: hell under the floor
// Hex    the circle burnt into the ground with its firelight (style 0), and the torn earth round each thing that came up (style 1)
// Pyre   the fire standing on the circle and along the star, as sheets in the world
// Relic  a horn or a horned skull, marched as a solid against the game's depth

float2 Turn2(float a) { return float2(cos(a), sin(a)); }
// yalms a pixel covers at a point
float PixelAt(float3 p) { return length(p - WEye.xyz) * 2.0 / (CamR.w * Screen.y); }
float3 Hot(float t, float3 tint, float tinted) { return Retint(FireRamp(saturate(t)), tint, tinted); }
// how bright the scene is, so that what stands in it is lit like it
float3 Ambient(float2 px) { return Scene(clamp(px, 0.0, Screen.xy), 6.0) * 0.6 + Scene(Screen.xy * float2(0.5, 0.35), 7.0) * 0.4; }

float SegDist(float2 p, float2 a, float2 b, float upTo) { float2 ab = b - a; float h = clamp(dot(p - a, ab) / dot(ab, ab), 0.0, upTo); return length(p - a - ab * h); }

// one mark of the infernal script; g runs -1..1 over it. The distance to its strokes, in the same units
float RuneDist(float2 g, float pick)
{
    if (any(abs(g) > 1.15)) return 1.0;
    float cell = 34.0 + floor(pick * 12.99);
    float2 at = g * 1.25 + float2(0.65, -0.45);
    float2 uv = (float2(fmod(cell, ScCells.x), floor(cell / ScCells.x)) + (at - ScMin) / ScSize) / ScCells;
    return (1.0 - ScriptTex.SampleLevel(Clamp_, uv, 0.0).r) * 0.65 / 1.25;
}

// d3 centre, radius. d4 how much of the rings and of the star is drawn, heat, the star's turn. d5 slope of the ground x z, star n, k. charge: where the run of light is on the runes, 0..1, below 0 none
float4 HexCircle(float2 px, float alpha, float charge, float seed, float4 c, float4 d3, float4 d4, float4 d5)
{
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float2 q = p.xz - d3.xz;
    float R = d3.w, r = length(q), heat = d4.z, floorY = d3.y + dot(q, d5.xy), up = p.y - floorY;
    if (r > R * 3.0 || abs(up) > R * 1.8) return 0;
    float3 n = NormalAt(px, p), scene = Scene(px, 0.0);
    float4 o = 0;

    // firelight on everything near, the character too
    float2 way = q / max(r, 1e-3);
    float3 lamp = float3(d3.x + way.x * R, floorY + 0.28, d3.z + way.y * R) - p;
    float d2 = dot(lamp, lamp);
    float flick = 0.80 + 0.40 * Noise4(float2(Misc.x * 0.55, seed)).r;
    float lit = heat * flick * saturate(dot(n, lamp / sqrt(max(d2, 1e-4))) * 0.70 + 0.32) / (1.0 + d2 * 2.4) * smoothstep(R * 3.0, R * 1.3, r);
    o.rgb = Hot(0.62, c.rgb, c.a) * (pow(max(scene, 0.0), 0.55) * 0.55 + 0.03) * lit * 0.75;

    // the floor alone from here
    float3 local;
    bool onFloor = abs(up) < 0.12 + 0.06 * r && r < R * 1.95 && n.y > 0.35;
    if (onFloor && WBody.w > 0.0 && up > 0.02 && BodyDist(p, local) < 0.05) onFloor = false;
    if (!onFloor) return o * alpha;
    float foot = PixelAt(p) / max(dot(n, normalize(WEye.xyz - p)), 0.12);

    float4 wob = Noise4(q * 0.33 + seed), fine = Noise4(q * 1.7 + seed), coal = Noise4(q * 2.6 + float2(seed, -Misc.x * 0.05));
    float2 h = q + (wob.rg - 0.5) * 0.10 + (fine.rg - 0.5) * 0.035;       // burnt by hand, not by compass
    float hr = length(h), ang = frac((atan2(h.y, h.x) - d4.w) / 6.2831853);
    float line_ = 9.0;
    if (ang < d4.x) line_ = min(abs(hr - R), min(abs(hr - R * 1.24), abs(hr - R * 1.52)) * 1.35);
    int count = int(d5.z);
    [loop] for (int j = 0; j < count; j++)
    {
        float drawn = saturate(d4.y * count - j);
        if (drawn <= 0.0) break;
        float a0 = d4.w + 6.2831853 * fmod(j * d5.w, d5.z) / d5.z, a1 = d4.w + 6.2831853 * fmod((j + 1) * d5.w, d5.z) / d5.z;
        line_ = min(line_, SegDist(h, Turn2(a0) * R, Turn2(a1) * R, drawn));
    }
    // the marks between the outer rings
    float marks = 20.0, slot = floor(ang * marks), mid = R * 1.38, arc = 6.2831853 * mid / marks;
    float2 g = float2((frac(ang * marks) - 0.5) * arc, mid - hr) / (R * 0.092);
    float rune = slot + 0.8 < d4.x * marks ? RuneDist(g, Hash(float2(slot, floor(seed * 7.0)))) * R * 0.092 : 9.0;
    float away = abs(slot / marks - charge); away = min(away, 1.0 - away);
    float run = charge >= 0.0 ? exp(-away * away * 160.0) : 0.0;

    float w = 0.020 + 0.014 * fine.b, ww = w + foot;
    float core = smoothstep(ww, w * 0.25, line_) * (w / ww * 0.5 + 0.5), mark = smoothstep(0.016 + foot, 0.004, rune) * 0.9;
    float near = min(line_, rune * 1.6);
    float char_ = smoothstep(0.19 + 0.10 * (fine.r - 0.5), 0.02, near);
    // the ground inside dries, darkens and splits
    float bed = smoothstep(R * 1.75, R * 1.35, r + (wob.b - 0.5) * 0.5) * d4.x;
    float3 v = Voronoi3(float3(h * 2.1 + (fine.rg - 0.5) * 0.35, seed));
    float split_ = (1.0 - smoothstep(0.012 + foot, 0.05 + foot, v.y)) * bed * smoothstep(0.42, 0.62, wob.a * 0.4 + coal.r * 0.6) * saturate(heat);
    float k = saturate(max(char_ * 0.92, bed * (0.34 + 0.25 * (1.0 - fine.g))) + split_ * 0.6);

    float temp = 0.48 + 0.55 * (coal.r - 0.35) + 0.22 * heat;
    float3 glow = Hot(temp, c.rgb, c.a) * core * (0.55 + 0.75 * heat) + Hot(temp + 0.45 * run, c.rgb, c.a) * mark * (0.60 + 0.35 * heat + 1.2 * run)
                + Hot(0.30 + 0.35 * coal.r, c.rgb, c.a) * split_ * 0.85
                + Hot(0.32, c.rgb, c.a) * exp(-near * 13.0) * (0.16 + 0.22 * heat);
    o.rgb = o.rgb * (1.0 - k) + float3(0.008, 0.005, 0.004) * k + glow;
    o.a = k;
    return o * alpha;
}

// d3 centre, reach. d4 heat, how far it has opened
float4 HexRift(float2 px, float alpha, float seed, float4 c, float4 d3, float4 d4)
{
    float3 p;
    if (!SurfaceAt(px, p)) return 0;
    float2 q = p.xz - d3.xz;
    float r = length(q) / d3.w;
    if (r > 1.25 || abs(p.y - d3.y) > 0.14 + 0.35 * r * d3.w) return 0;
    float3 n = NormalAt(px, p), local;
    if (n.y < 0.30 || (WBody.w > 0.0 && p.y > WBody.y + 0.03 && BodyDist(p, local) < 0.05)) return 0;
    float foot = PixelAt(p) / max(dot(n, normalize(WEye.xyz - p)), 0.12);
    float4 fine = Noise4(q * 1.9 + seed);
    float open = d4.y, reach = r + (fine.r - 0.5) * 0.45;
    float3 v = Voronoi3(float3(q * 3.4 + (fine.rg - 0.5) * 0.5, seed));
    float w = 0.075 * saturate(1.05 * open - reach);
    float crack = (1.0 - smoothstep(w * 0.45, w + 0.012 + foot * 2.0, v.y)) * step(0.002, w);
    float loose = smoothstep(0.75 * open + 0.02, 0.10, reach) * open;
    float shade = smoothstep(0.62, 0.12, r) * open;
    float k = saturate(crack * 0.92 + loose * (0.35 + 0.35 * fine.g) + shade * 0.45);
    float3 dirt = Scene(px, 1.0) * float3(0.42, 0.33, 0.27) * (0.5 + 0.8 * v.z);
    float hot = d4.x * (0.65 + 0.7 * Noise4(q * 0.9 + float2(seed, Misc.x * 0.09)).r);
    float3 col = dirt * k * (1.0 - crack) * (1.0 - 0.6 * shade);
    col += Hot(0.75 - 0.55 * saturate(reach), c.rgb, c.a) * crack * hot * smoothstep(1.0, 0.2, reach) * 1.1;
    col += Hot(0.40, c.rgb, c.a) * exp(-r * r * 6.0) * hot * open * 0.14;
    return float4(col, k) * alpha;
}

float4 PSHex(VA i) : SV_Target
{
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    if (a.x < 0.5) return HexCircle(px, a.y, a.z, a.w, c, d3, d4, d5);
    return HexRift(px, a.y, a.w, c, d3, d4);
}

// ---------------------------------------------------------------- the fire on it

// what burns where a ray meets one upright sheet: along is the way along its foot, h the height above the ground, both in yalms, H a flame's height
float4 Sheet(float along, float h, float H, float tall, float face, float seed, float3 tint, float tinted)
{
    float u = h / H, t = Misc.x;
    if (u < -0.04 || u > 1.9) return 0;
    float a = along / H * 135.0 + seed * 97.0, y = h / H * 135.0;          // y up, so that taking time from it lifts the fire
    float4 w = Noise4(float2(a / 620.0, y / 520.0 - t * 0.55));
    a += (w.r - 0.5) * 120.0 * saturate(u * 1.5 + 0.2);
    float4 n1 = Noise4(float2(a / 330.0, y / 560.0 - t * 0.80));
    float4 n2 = Noise4(float2(a / 140.0 + 0.37, (y + (w.g - 0.5) * 60.0) / 250.0 - t * 1.55));
    float4 n3 = Noise4(float2(a / 57.0 + 0.71, (y + (w.g - 0.5) * 60.0) / 105.0 - t * 2.90));
    tall *= 0.70 + 0.75 * n1.g;
    float dens = 0.90 - 0.86 * max(u, 0.0) / max(tall, 0.12) + ((n1.r - 0.5) * 1.35 + (n2.g - 0.5) * 0.95 + (n3.r - 0.5) * 0.42) * (0.40 + saturate(u));
    if (dens <= 0.0) return 0;
    return FlameBody(dens, max(u, 0.0), 1.0, n2, n3, tint, tinted) * smoothstep(-0.04, 0.05, u) * face;
}

// d3 centre, radius. d4 flame height, how far the fire has spread 0..1, the star's turn, seed. d5 slope x z, star n, k
float4 PSPyre(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float R = d3.w, H = d4.x, spread = d4.y, turn = d4.z, seed = d4.w;
    float3 rd = RayDir(px), ro = WEye.xyz - d3.xyz, sp;
    float dist = SurfaceAt(px, sp) ? length(sp - WEye.xyz) : 1e5;
    ro.y -= dot(ro.xz, d5.xy); rd.y -= dot(rd.xz, d5.xy);                 // the ground's slope, sheared away
    float4 o = 0;

    // the star, low flames along each of its lines
    int count = int(d5.z);
    [loop] for (int j = 0; j < count; j++)
    {
        float a0 = turn + 6.2831853 * fmod(j * d5.w, d5.z) / d5.z, a1 = turn + 6.2831853 * fmod((j + 1) * d5.w, d5.z) / d5.z;
        float2 A = Turn2(a0) * R, B = Turn2(a1) * R, ab = B - A;
        float len = length(ab); ab /= len;
        float2 nrm = float2(-ab.y, ab.x);
        float dn = dot(rd.xz, nrm);
        if (abs(dn) < 1e-3) continue;
        float t = dot(A - ro.xz, nrm) / dn;
        if (t < 0.15) continue;
        float along = dot(ro.xz + rd.xz * t - A, ab);
        if (along < 0.0 || along > len) continue;
        float tall = smoothstep(0.02, 0.22, min(along, len - along)) * smoothstep(0.0, 0.15, spread * 1.2 - along / len);
        if (tall < 0.02) continue;
        float4 s = Sheet(along + j * 7.3, ro.y + rd.y * t, H * 0.34, tall, saturate(abs(dn) / length(rd.xz) * 4.0), seed + j * 0.31, c.rgb, c.a);
        s *= saturate((dist - t) / 0.06 + 1.0) * 0.75;
        o = s + o * (1.0 - s.a);
    }
    // the ring: two skins, each met on the far side and then the near one
    float aa = dot(rd.xz, rd.xz), bb = dot(ro.xz, rd.xz);
    [loop] for (int k = 0; k < 4; k++)
    {
        float rr = R + ((k & 1) == 0 ? -0.035 : 0.035);
        float disc = bb * bb - aa * (dot(ro.xz, ro.xz) - rr * rr);
        if (disc <= 0.0) continue;
        float t = (-bb + (k < 2 ? sqrt(disc) : -sqrt(disc))) / aa;
        if (t < 0.15) continue;
        float2 at = ro.xz + rd.xz * t;
        float ang = frac((atan2(at.y, at.x) - turn) / 6.2831853);
        float gap = abs(frac(ang * d5.z + 0.5) - 0.5) / d5.z * 6.2831853 * R;        // yalms to the nearest candle
        float tall = (0.25 + 0.75 * smoothstep(0.10, 0.42, gap)) * smoothstep(0.0, 0.12, spread * 1.12 - abs(frac(ang + 0.5) - 0.5) * 2.0);
        if (tall < 0.02) continue;
        float4 s = Sheet(ang * 6.2831853 * R, ro.y + rd.y * t, H, tall, smoothstep(0.02, 0.34, abs(dot(at, rd.xz)) / (rr * sqrt(aa))), seed + (k & 1) * 0.47, c.rgb, c.a);
        s *= saturate((dist - t) / 0.06 + 1.0) * 0.80;
        o = s + o * (1.0 - s.a);
    }
    return o * a.y;
}

// ---------------------------------------------------------------- what comes up through it

float Melt(float a, float b, float k) { float h = saturate(0.5 + 0.5 * (b - a) / k); return lerp(b, a, h) - k * h * (1.0 - h); }
float Ball(float3 p, float3 r) { float k0 = length(p / r), k1 = length(p / (r * r)); return k0 * (k0 - 1.0) / max(k1, 1e-4); }
float Rod(float3 p, float3 a, float3 b, float ra, float rb) { float3 pa = p - a, ba = b - a; float h = saturate(dot(pa, ba) / dot(ba, ba)); return length(pa - ba * h) - lerp(ra, rb, h); }

// a horn along an arc of radius 1: m is where the point is from the arc's centre (x back toward the root, y up), side is off its plane. It
// has come up by grow of its length, sliding along its own curve. at: how far along the horn, 0 root .. 1 tip
float HornDist(float2 m, float side, float span, float r0, float grow, float seed, out float at)
{
    float below = (1.0 - grow) * span, a = atan2(m.y, m.x) + below, half_ = 3.14159265 - span * 0.5;
    if (a > span + half_) a -= 6.2831853;
    if (a < -half_) a += 6.2831853;
    at = saturate(a / span);
    float2 c = Turn2(at * span - below);
    float r = r0 * pow(1.0 - at, 0.92) + 0.003;
    float ring = sin(at * (46.0 + 40.0 * at) + seed * 9.0 + 0.8 * sin(at * 13.0 + seed * 5.0));
    r *= 1.0 + 0.050 * (ring > 0.0 ? ring : ring * 0.4) * smoothstep(0.95, 0.65, at);
    return length(float3(m - c, side - 0.16 * sin(at * 2.4) * (frac(seed * 5.3) > 0.5 ? 1.0 : -1.0))) - r;
}

static float Earth;    // how much of the heaped earth is still there: a skull that has flown leaves none under it
// d.x type 0 horn, 1 skull; y span; z root radius; w seed. what: 0 horn, 1 bone, 2 earth. at: along the horn
float RelicDist(float3 q, float4 d, float grow, out float what, out float at)
{
    float best;
    if (d.x < 0.5)
    {
        best = HornDist(float2(1.0 - q.z, q.y), q.x, d.y, d.z, grow, d.w, at);
        what = 0.0;
    }
    else
    {
        // an ox's skull, crown up and snout in the ground; one tall, seen from +z
        float3 s = q; s.y += 1.02 * (1.0 - grow);
        float x = abs(s.x);
        float3 m = float3(x, s.y, s.z);
        float b = Ball(m - float3(0.0, 0.83, -0.05), float3(0.215, 0.165, 0.185));                                         // braincase
        b = Melt(b, Rod(float3(m.x * 0.88, m.yz), float3(0.0, 0.70, 0.0), float3(0.0, 0.16, 0.05), 0.158, 0.082), 0.07);      // the long face
        b = Melt(b, Rod(m, float3(0.190, 0.68, 0.055), float3(0.10, 0.36, 0.085), 0.098, 0.036), 0.05);                      // cheek
        b = Melt(b, Rod(m, float3(0.05, 0.875, 0.045), float3(0.225, 0.905, -0.03), 0.055, 0.062), 0.05);                      // the poll, out to the horns
        b = Melt(b, Rod(m, float3(0.110, 0.745, 0.120), float3(0.235, 0.755, 0.060), 0.036, 0.034), 0.035);                    // brow over the eye
        b = Melt(b, Rod(m, float3(0.048, 0.20, 0.095), float3(0.030, 0.0, 0.085), 0.036, 0.020), 0.03);                        // the two prongs of the snout
        b = -Melt(-b, Ball(m - float3(0.176, 0.655, 0.125), float3(0.060, 0.066, 0.125)), 0.010);                              // eye
        b = -Melt(-b, Ball(m - float3(0.030, 0.235, 0.150), float3(0.044, 0.125, 0.095)), 0.012);                              // nose, open to the bone
        b = -Melt(-b, Ball(m - float3(0.225, 0.52, 0.03), float3(0.035, 0.10, 0.07)), 0.03);                                   // hollow behind the cheek
        b = Melt(b, Rod(m, float3(0.012, 0.44, 0.128), float3(0.010, 0.285, 0.142), 0.020, 0.007), 0.012);                     // nasal bones over it
        // horns out of the poll: outward, down a little, then up and forward
        float3 h = m - float3(0.235, 0.905, -0.03);
        float2 dir = Turn2(-0.16), pl = float2(dot(h.xy, float2(dir.x, dir.y)), dot(h.xy, float2(-dir.y, dir.x)));
        float hd = HornDist(float2(0.52 - pl.y, pl.x) / 0.52, (h.z - 0.10 * pl.x) / 0.52, d.y, 0.150, 1.0, d.w, at) * 0.52;
        what = hd < b ? 0.0 : 1.0;
        best = min(b, hd);
    }
    // earth heaved up round it
    float r = length(q.xz);
    if (Earth > 0.01 && q.y < 0.30 && r < 0.62)
    {
        float4 n = Noise4(q.xz * 0.36 + d.w), f = Noise4(q.xz * 0.95 + d.w);
        float hgt = smoothstep(0.58, 0.16, r) * (0.015 + 0.12 * n.r + 0.055 * f.b) * saturate(grow * 2.5) * Earth - 0.012 - 0.05 * (1.0 - Earth);
        float e = (q.y - hgt) * 0.55;
        if (e < best) { best = e; what = 2.0; }
    }
    return best;
}

// d3 foot, scale. d4 the way it faces (radians), lean, grown, heat of the rift. d5 type + half the earth left, span, root radius, seed.
// a: the way to the fire (radians), alpha, the light in the sockets, how strongly the fire reaches it
float4 PSRelic(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    Earth = saturate(frac(d5.x) * 2.5); d5.x = floor(d5.x);
    float S = d3.w, grow = d4.z, heat = d4.w;
    // its own axes: z the way it faces, leaning about x (skull: back) or z (horn: to the side)
    float sy = sin(d4.x), cy = cos(d4.x), sl = sin(d4.y), cl = cos(d4.y);
    float3 Z = float3(sy, 0, cy), X = float3(cy, 0, -sy), Y = float3(0, 1, 0);
    if (d5.x < 0.5) { float3 x2 = X * cl + Y * sl; Y = Y * cl - X * sl; X = x2; }
    else { float3 z2 = Z * cl + Y * sl; Y = Y * cl - Z * sl; Z = z2; }
    float3 rw = RayDir(px), e = (WEye.xyz - d3.xyz) / S;
    float3 ro = float3(dot(e, X), dot(e, Y), dot(e, Z)), rd = float3(dot(rw, X), dot(rw, Y), dot(rw, Z));
    float3 mid = d5.x < 0.5 ? float3(0, 0.5, 0.62) : float3(0, 0.55, 0);
    float rad = d5.x < 0.5 ? 1.12 : 1.22;
    float3 oc = ro - mid;
    float b = dot(oc, rd), disc = b * b - dot(oc, oc) + rad * rad;
    if (disc <= 0.0) return 0;
    float3 sp;
    float t = max(-b - sqrt(disc), 0.05), end = -b + sqrt(disc);
    if (SurfaceAt(px, sp)) end = min(end, length(sp - WEye.xyz) / S + 0.01);
    if (t >= end) return 0;

    float cone = 2.0 / (CamR.w * Screen.y), what = 0.0, at = 0.0, closest = 1e5, tc = t, d;
    bool hit = false;
    [loop] for (int s = 0; s < 72; s++)
    {
        d = RelicDist(ro + rd * t, d5, grow, what, at);
        float w = d / (cone * t);
        if (w < closest) { closest = w; tc = t; }
        if (w < 0.35) { hit = true; break; }
        t += max(d * 0.78, cone * t * 0.3);
        if (t > end) break;
    }
    float cover = hit ? 1.0 : saturate(1.0 - closest) * 0.9;
    if (cover < 0.02) return 0;
    t = tc;
    float3 q = ro + rd * t;
    if (q.y * S < -0.05) return 0;
    if (what > 1.5) cover *= smoothstep(0.56, 0.34, length(q.xz) + (Noise4(q.xz * 1.1 + d5.w).g - 0.5) * 0.22);

    float eps = max(0.0035, cone * t * 1.2), w0, a0;
    float3 n = 0;
    [loop] for (int k = 0; k < 4; k++)
    {
        float3 v = k == 0 ? float3(1, -1, -1) : k == 1 ? float3(-1, -1, 1) : k == 2 ? float3(-1, 1, -1) : float3(1, 1, 1);
        n += v * RelicDist(q + v * eps, d5, grow, w0, a0);
    }
    n = normalize(n);
    d = RelicDist(q, d5, grow, what, at);
    float ao = 1.0, falloff = 1.0;
    [loop] for (int m = 1; m <= 3; m++)
    {
        float h = 0.045 * m;
        ao -= saturate(h - RelicDist(q + n * h, d5, grow, w0, a0)) * 5.0 * falloff; falloff *= 0.6;
    }
    ao = saturate(ao);
    if (what > 0.5 && what < 1.5)                                          // the hollows are deeper than a few steps can tell
    {
        float3 h = q; h.y += 1.02 * (1.0 - grow); h.x = abs(h.x);
        ao *= smoothstep(0.80, 1.22, length((h - float3(0.182, 0.655, 0.045)) / float3(0.066, 0.070, 0.115))) * smoothstep(0.55, 1.05, length((h - float3(0.030, 0.235, 0.09)) / float3(0.050, 0.125, 0.055))) * 0.92 + 0.08;
    }

    float3 p = WEye.xyz + rw * t * S, nw = n.x * X + n.y * Y + n.z * Z;
    float3 r = q; if (d5.x > 0.5) r.y += 1.02 * (1.0 - grow);              // markings ride up with it
    float fb = Fbm3(r * 7.0 + d5.w * 13.0), gr = Fbm3(r * float3(38.0, 13.0, 38.0) + d5.w * 5.0), above = max(p.y - d3.y, 0.0);
    float3 alb; float gloss = 0.0;
    if (what < 0.5)
    {
        float ring = sin(at * (46.0 + 40.0 * at) + d5.w * 9.0 + 0.8 * sin(at * 13.0 + d5.w * 5.0));
        alb = lerp(float3(0.030, 0.022, 0.017), float3(0.30, 0.205, 0.115), smoothstep(0.30, 0.95, at + (gr - 0.5) * 0.35));
        alb = lerp(alb, float3(0.035, 0.022, 0.016), smoothstep(0.90, 1.0, at) * 0.7);
        alb *= (0.70 + 0.65 * gr) * (0.80 + 0.28 * ring * smoothstep(0.95, 0.65, at));
        gloss = 0.35 * (1.0 - 0.6 * gr);
    }
    else if (what < 1.5)
    {
        alb = lerp(float3(0.56, 0.47, 0.34), float3(0.25, 0.165, 0.095), smoothstep(0.36, 0.72, fb));
        alb *= 0.72 + 0.50 * gr;
        float crack = 1.0 - smoothstep(0.0, 0.020, abs(Noise3(r * 6.5 + d5.w * 3.0) - 0.5)) ;
        float seam = 1.0 - smoothstep(0.003, 0.010, abs(r.x + (gr - 0.5) * 0.02));
        alb *= 1.0 - 0.45 * max(crack * smoothstep(0.40, 0.62, fb), seam * step(0.45, r.y));
        alb = lerp(alb, float3(0.10, 0.065, 0.04), smoothstep(0.42, 0.05, above / S + (fb - 0.5) * 0.3) * 0.75);   // earth still on it
        gloss = 0.08;
    }
    else
        alb = lerp(float3(0.040, 0.030, 0.024), float3(0.115, 0.088, 0.066), gr) * (0.6 + 0.7 * fb);

    float3 amb = Ambient(px), key = KeyWorld();
    float day = saturate(Luma(amb) * 2.2);
    float3 col = alb * amb * (0.75 + 0.45 * nw.y) * ao * 1.7 + alb * saturate(dot(nw, key)) * ao * (0.05 + 1.3 * day);
    // the circle's fire on the side that faces it, the glow of the rift from below
    float3 f = normalize(float3(sin(a.x), -0.12 - 0.25 * (p.y - d3.y), cos(a.x)));
    float flick = 0.8 + 0.4 * Noise4(float2(Misc.x * 0.55, d5.w)).r;
    float3 fire = Hot(0.66, c.rgb, c.a), hot = Hot(0.42, c.rgb, c.a);
    fire = lerp(fire, Luma(fire).xxx, 0.22);
    col += alb * fire * a.w * flick * saturate(dot(nw, f) * 0.75 + 0.25) * (0.06 + 0.94 * ao);
    col += (alb * 1.3 + 0.004) * hot * heat * exp(-above * 4.5) * saturate(0.62 - 0.5 * nw.y) * ao * Earth;
    float3 refl = reflect(rw, nw);
    col += gloss * (fire * min(a.w, 1.5) * flick * pow(saturate(dot(refl, f)), 14.0) * 0.35 + (amb + 0.02) * pow(saturate(dot(refl, key)), 22.0) * 2.0);
    if (d5.x > 0.5 && a.z > 0.0)
    {
        float es = length((float3(abs(r.x), r.yz) - float3(0.176, 0.655, 0.020)) / float3(1.0, 1.0, 1.6));
        float ember = exp(-es * es * 1500.0) * 2.4 + exp(-es * 34.0) * 0.16;
        col += Hot(0.34 + 0.55 * exp(-es * 30.0), c.rgb, c.a) * ember * a.z * flick;
    }
    return float4(col, 1.0) * cover * a.y;
}

// ---------------------------------------------------------------- the candles on it

// a candle in its own radii, y up from the foot: the pillar with its melted rim and cup, the runs down its side, the old wax it stands in
float WaxDist(float3 p, float H, float seed)
{
    float r = length(p.xz), w = 1.0 + 0.06 * sin(p.y * 0.9 + seed * 5.0) + 0.24 * exp(-max(p.y, 0.0) * 1.8);
    float top = H + 0.22 * sin(p.x * 1.7 + seed * 3.0) * cos(p.z * 1.4 + seed * 7.0);
    float2 e = float2(r - w + 0.16, abs(p.y - top * 0.5) - top * 0.5 + 0.16);
    float d = min(max(e.x, e.y), 0.0) + length(max(e, 0.0)) - 0.16;
    d = -Melt(-d, Ball(p - float3(0.0, top + 0.30, 0.0), float3(0.86, 0.62, 0.86)), 0.10);
    [unroll] for (int k = 0; k < 6; k++)
    {
        float2 h = float2(Hash(float2(seed, k + 3.0)), Hash(float2(seed * 1.7 + 5.0, k)));
        float2 at = Turn2((k + 0.7 * h.x) * 1.0472) * 0.99;
        float end = top - H * (0.10 + 0.72 * h.y * h.y);
        d = Melt(d, Rod(p, float3(at.x, top - 0.16, at.y), float3(at.x * 1.03, end, at.y * 1.03), 0.10, 0.10 + 0.13 * h.x), 0.12);
    }
    return Melt(d, Ball(p, float3(1.75 + 0.2 * sin(seed * 9.0), 0.26, 1.65 + 0.2 * cos(seed * 4.0))), 0.18);
}

// d3 foot, radius. d4 height in radii, burning 0..1, flicker, the light of the fire round it. d5 how the flame leans x z, seed
float4 PSCandle(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float R = d3.w, H = d4.x, burn = d4.y, flick = d4.z, seed = d5.z, cone = 2.0 / (CamR.w * Screen.y);
    float3 rd = RayDir(px), ro = (WEye.xyz - d3.xyz) / R, tint = Lin(c.rgb), sp;
    float far = 1e5;
    float4 o = 0;
    if (SurfaceAt(px, sp))
    {
        far = length(sp - WEye.xyz) / R;
        float3 g = (sp - d3.xyz) / R;                                         // its shadow, where it meets the floor
        o.a = 0.50 * smoothstep(2.6, 1.0, length(g.xz)) * smoothstep(0.9, 0.2, abs(g.y));
    }
    float3 wax = lerp(float3(0.74, 0.60, 0.40), tint, 0.75 * c.a), melt = lerp(float3(1.0, 0.46, 0.12), tint, 0.8 * c.a);
    float glow = burn * (0.86 + 0.14 * flick), stop = far;

    float3 oc = ro - float3(0.0, H * 0.5, 0.0);
    float rad = H * 0.5 + 1.6, b = dot(oc, rd), disc = b * b - dot(oc, oc) + rad * rad;
    if (disc > 0.0)
    {
        float t = max(-b - sqrt(disc), 0.5), end = min(-b + sqrt(disc), far + 0.15), closest = 1e5, tc = t;
        bool hit = false;
        [loop] for (int s = 0; s < 48 && t < end; s++)
        {
            float d = WaxDist(ro + rd * t, H, seed), w = d / (cone * t);
            if (w < closest) { closest = w; tc = t; }
            if (w < 0.35) { hit = true; break; }
            t += max(d * 0.85, cone * t * 0.3);
        }
        float cover = hit ? 1.0 : saturate(1.0 - closest) * 0.9;
        if (cover > 0.02)
        {
            float3 q = ro + rd * tc, n = 0;
            float eps = max(0.03, cone * tc);
            [loop] for (int k = 0; k < 4; k++)
            {
                float3 v = k == 0 ? float3(1, -1, -1) : k == 1 ? float3(-1, -1, 1) : k == 2 ? float3(-1, 1, -1) : float3(1, 1, 1);
                n += v * WaxDist(q + v * eps, H, seed);
            }
            n = normalize(n);
            float ao = saturate(0.35 + WaxDist(q + n * 0.5, H, seed) * 1.3), under = max(H - q.y, 0.0), r = length(q.xz);
            float3 amb = Ambient(px), key = KeyWorld();
            float facing = saturate(dot(n, -rd));
            float3 col = wax * ((amb * 1.5 + 0.055) * (0.75 + 0.35 * n.y) + saturate(dot(n, key) * 0.8 + 0.2) * (0.05 + 1.1 * saturate(Luma(amb) * 2.2))) * ao;
            col += wax * Hot(0.62, c.rgb, c.a) * d4.w * exp(-max(q.y, 0.0) / 2.6) * (0.45 - 0.25 * n.y) * ao;       // the fire round its foot
            col += melt * glow * exp(-under / 2.3) * (0.30 + 0.60 * facing) * smoothstep(1.9, 1.0, r);               // its own flame, through the wax
            float cup = smoothstep(0.90, 0.55, r) * smoothstep(0.9, 0.3, under) * smoothstep(0.2, 0.7, n.y);
            col = lerp(col, lerp(wax * (0.10 + amb), melt * 0.35 + float3(1.0, 0.62, 0.24) * 1.15 * (1.0 - 0.6 * c.a), glow), cup);    // the melt, brimming with light
            col += pow(saturate(dot(reflect(rd, n), key)), 30.0) * 0.25 * (amb + 0.05);
            o = lerp(o, float4(col, 1.0), cover);
            if (cover > 0.5) stop = min(stop, tc);
        }
    }

    // the wick, curled over
    float side = frac(seed * 3.7) * 6.2831853;
    float3 w0 = float3(0.0, H - 0.35, 0.0), w1 = float3(Turn2(side).x * 0.16, H + 0.72, Turn2(side).y * 0.16), axis = w1 - w0, wr = ro - w0;
    float aa = dot(axis, axis), ab = dot(axis, rd), ar = dot(axis, wr), br = dot(rd, wr), den = max(aa - ab * ab, 1e-4);
    float along = saturate((ar - ab * br) / den), tw = dot(w0 + axis * along - ro, rd), fat = max(0.10, cone * tw * 0.6);
    float wick = smoothstep(1.0, 0.6, length(ro + rd * tw - w0 - axis * along) / fat) * step(tw, stop + 0.1);
    o = lerp(o, float4(lerp(float3(0.012, 0.009, 0.008), float3(1.6, 0.30, 0.04), smoothstep(0.6, 1.0, along) * saturate(0.3 + burn)), 1.0), wick);
    if (burn < 0.01) return o * a.y;

    // the flame, round about its axis: a tall drop, clear and blue at its root, white-gold above, orange only at its skin
    float tall = (4.7 + 0.5 * flick) * burn, base = H + 0.15;
    float3 mid = float3(d5.x * 0.3, base + tall * 0.45, d5.y * 0.3);
    float tm = dot(mid - ro, rd), span = tall * 0.62 + 1.0, best = -1.0, bt = tm, bh = 0.0;
    [loop] for (int m = 0; m < 26; m++)
    {
        float step_ = m < 17 ? span / 8.0 : span / 36.0;
        float t = m < 17 ? tm - span + m * step_ : bt + ((m & 1) == 0 ? 1.0 : -1.0) * step_ * (1.0 + (m - 17) / 2);
        float3 q = ro + rd * t;
        float h = (q.y - base) / tall;
        if (h <= 0.0 || h >= 1.0) continue;
        float2 off = q.xz - d5.xy * h * h - Turn2(side) * 0.10 * sin(h * 5.0 - Misc.x * 9.0 + seed * 7.0) * h;
        float v = 1.0 - length(off) / (1.42 * sqrt(burn) * pow(h, 0.42) * pow(1.0 - h, 0.80) + 1e-3);
        if (v > best) { best = v; bh = h; if (m < 17) bt = t; }
    }
    if (best > 0.0 && bt < stop + 0.3)
    {
        float edge = smoothstep(0.0, 0.42, best) * smoothstep(0.0, 0.05, bh), heart = smoothstep(0.10, 0.80, best);
        float3 fl = lerp(float3(1.0, 0.24, 0.02), float3(1.0, 0.66, 0.20), smoothstep(0.0, 0.40, best));
        fl = lerp(fl, float3(1.0, 0.90, 0.58), heart * smoothstep(0.10, 0.34, bh) * (1.0 - 0.55 * bh));
        fl = Retint(fl, c.rgb, c.a);
        float gas = smoothstep(0.30, 0.04, bh);
        float lum = edge * (1.0 - 0.72 * gas * heart) * lerp(1.55, 0.95, bh);
        o = float4(fl * lum, lum * 0.72) + o * (1.0 - saturate(lum * 0.80));
        o.rgb += float3(0.03, 0.13, 0.65) * gas * edge * (1.0 - heart) * (1.0 - c.a);
    }
    // the air round it
    float air = length((ro + rd * tm - mid) / float3(1.0, 1.25, 1.0));
    o.rgb += melt * exp(-air * air * 0.22) * smoothstep(4.6, 2.5, air) * 0.34 * glow * step(tm, far + 0.5);
    return o * a.y;
}

// ================================================================ Frost: the world snowed under, and ice breaking out of it
// Snow  the cover on everything that faces up, rime on what faces the wind, flakes in the distance
// Ice   a cluster of crystals, each a convex solid met exactly by the ray, so its facets are true and its thickness known

// how bright fallen snow is here: white, in whatever light the place has
float3 SnowLight(float2 px)
{
    float3 near = Scene(px, 5.0), l = near * 0.40 + Ambient(px) * 0.60;
    float lum = max(Luma(l), 1e-4), sun = clamp(Luma(Scene(px, 3.0)) / max(Luma(near), 1e-4), 0.30, 1.8);
    return lerp(float3(1, 1, 1), l / lum, 0.10) * min(pow(lum, 0.44) * 1.72, 0.98) * lerp(1.0, sqrt(sun), 0.50);    // the shadows that lay on the ground lie on the snow
}

float SnowHeight(float2 q) { return Noise3(float3(q * 0.42, 1.7)) * 0.62 + Noise3(float3(q * 1.35, 5.1)) * 0.27 + Noise3(float3(q * 4.3, 9.4)) * 0.11; }


// d3 wind xz, gust, seed. d4 how deep it lies 0..1, how far out from the origin it has come, rime on the character, flakes. d5 origin, how far it has thawed
float4 PSSnow(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float3 p, rd = RayDir(px), tint = lerp(float3(1, 1, 1), Lin(c.rgb) / max(Luma(Lin(c.rgb)), 0.05), 0.55 * c.a);
    bool hit = SurfaceAt(px, p);
    float dist = hit ? length(p - WEye.xyz) : 400.0;
    float3 col = Scene(px, 0.0), light = SnowLight(px), wind = float3(d3.x, 0.0, d3.y);
    float gone = 0.0;                                                          // how much of the pixel is snow

    // the cold drains the colour from what is still bare
    float come = hit ? smoothstep(d4.y, d4.y - 4.0, length(p - d5.xyz)) : saturate(d4.y / 40.0);
    float l0 = Luma(col);
    col = lerp(col, l0 * float3(0.88, 0.98, 1.14), 0.30 * come * d4.x);

    if (hit && dist < 400.0 && come > 0.001)
    {
        float3 n = NormalAt(px, p), local = p;
        float2 q = p.xz + d3.w;
        float body = 1e5, pixel = PixelAt(p);
        if (WBody.w > 0.0 && length(p - WBody.xyz - float3(0, WBody.w * 0.5, 0)) < WBody.w * 1.1) body = BodyDist(p, local);
        bool self = body < 0.06 && p.y > WBody.y + 0.03;
        float patch_ = Noise3(float3(q * 0.33, 3.0)) * 0.6 + Noise3(float3(q * 1.7, 7.0)) * 0.4;
        float3 g = self ? local : p;
        float grain = Fbm3(g * 6.0 + 2.0), fine = Noise3(g * 31.0);
        if (self)
        {
            // on the character: a dusting on hair and shoulders, rime over the rest
            // (by the shape of the limb over a hand's breadth: hair's own normals only glitter, and a sharp test draws the limb's outline)
            float3 lx; float e = 0.12, up = smoothstep(0.35, 1.0, (BodyDist(p + float3(0, e, 0), lx) - body) / e + (grain - 0.5) * 0.9);
            float w = d4.z * (0.30 * up + 0.10) * smoothstep(0.30, 0.70, grain);
            col = lerp(col, light * tint * float3(0.84, 0.91, 1.0) * 0.95, saturate(w));
        }
        else
        {
            // it takes the flats first, then the slopes; grass and gravel vanish under it before the ground is even
            float up = n.y + (grain - 0.5) * 0.34 + (fine - 0.5) * 0.14 * saturate(0.02 / pixel);
            float need = lerp(0.98, 0.46, d4.x) + (patch_ - 0.5) * 0.55 * (1.15 - d4.x);
            float snow = smoothstep(need - 0.10, need + 0.16, up) * come;
            float trod = WBody.w > 0.0 ? smoothstep(0.10, 0.30, body) : 1.0;
            snow *= 0.35 + 0.65 * trod;
            // it melts from the thinnest places outward, all through the thaw: a.z of the ground is bare
            if (a.z > 0.001)
            {
                float m = clamp(a.z, 0.002, 0.998), bare = 0.5 + 0.085 * log(m / (1.0 - m)), thick = patch_ + (grain - 0.5) * 0.22 + (fine - 0.5) * 0.06;
                snow *= smoothstep(bare - 0.045, bare + 0.045, thick);
            }
            // hair and tail that hang clear of the limbs are still the character: no more than a breath of white
            float own = WBody.w > 0.0 ? smoothstep(0.95, 0.70, body) * smoothstep(0.05, 0.14, p.y - WBody.y) : 0.0;
            snow *= 1.0 - own;
            // rime on what stands in the wind
            float rime = come * d4.x * (1.0 - snow) * saturate(0.30 + 0.70 * dot(n, -wind)) * smoothstep(0.38, 0.85, grain * 0.75 + patch_ * 0.35) * 0.45 * (1.0 - own) * (1.0 - a.z);

            // soft drifts, shaped by the wind, rather than the shape of the grass
            float e = max(0.05, pixel * 2.0), h0 = SnowHeight(q);
            float2 slope = float2(SnowHeight(q + float2(e, 0)) - h0, SnowHeight(q + float2(0, e)) - h0) / e;
            float along = dot(q, wind.xz), across = dot(q, float2(-wind.z, wind.x));
            float ripple = sin(along * 17.0 + Noise3(float3(q * 1.1, 2.0)) * 9.0) * smoothstep(0.045, 0.012, pixel);
            float3 drift = normalize(float3(-slope.x * 1.9, 1.0, -slope.y * 1.9) + wind * ripple * 0.10);
            float3 sn = normalize(lerp(n, drift, 0.72)), key = KeyWorld();
            float ndl = saturate(dot(sn, key) * 1.15 - 0.05), fill = 0.5 + 0.5 * sn.y;
            float3 white = tint * light * (float3(0.62, 0.74, 0.92) * 0.52 * fill + float3(1.00, 0.98, 0.94) * 0.74 * ndl) * (0.74 + 0.48 * h0);
            white *= lerp(float3(0.62, 0.72, 0.88), float3(1, 1, 1), trod);
            // single crystals that happen to face the eye
            float3 cell = floor(p * 70.0);
            float hs = H31(cell), flash = smoothstep(0.90, 1.0, sin(hs * 91.0 + dot(rd, float3(37.0, 53.0, 41.0)) + Misc.x * 0.4));
            white += light * step(0.965, frac(hs * 17.0)) * flash * smoothstep(0.016, 0.006, pixel) * 1.1;
            // spindrift running over it
            float b2 = across + sin(along * 1.3 - Misc.x * 1.9) * 0.09;
            float snake = smoothstep(0.56, 0.82, Noise3(float3((along - Misc.x * 3.4) * 0.6, b2 * 6.5, 3.0))) * smoothstep(0.32, 0.65, Noise3(float3((along - Misc.x * 2.0) * 0.2, b2 * 0.45, 13.0)));
            white += light * snake * d3.z * 0.16 * smoothstep(45.0, 15.0, dist);
            // bare patches between are glazed
            float glaze = (1.0 - snow) * come * d4.x * smoothstep(0.75, 0.95, n.y) * smoothstep(18.0, 9.0, dist);
            col = lerp(col, col * float3(0.70, 0.85, 1.0) + light * 0.06, glaze * 0.7 * (1.0 - d5.w));
            // where it has thawed the ground is wet, with the sky in the puddles
            if (d5.w > 0.001)
            {
                float flatness = smoothstep(0.80, 0.96, n.y) * (1.0 - own), wet = (1.0 - snow) * come * flatness * d5.w * smoothstep(0.62, 0.34, patch_ + (grain - 0.5) * 0.30);
                float graze = pow(1.0 - saturate(-dot(rd, float3(0, 1, 0))), 4.0);
                col = lerp(col, col * float3(0.52, 0.56, 0.62) + Ambient(px) * (0.05 + 0.55 * graze), wet * 0.85);
                white = lerp(white, white * float3(0.80, 0.88, 0.96), d5.w * smoothstep(0.75, 0.25, snow));   // slush at the rims
            }
            col = lerp(col, white * 0.92, saturate(max(snow, rime)));
        }
    }
    return float4(col * a.y, a.y);
}

// Falling snow, further off than the flakes that are things of their own: three boxes of air about the eye, each full of flakes that have a
// place in the world and wrap round as the eye moves through them. A flake is a point turned to the viewer, so it is round wherever one looks.
// d3 wind xz, gust, seed. d4 how thick it falls
static const uint FlurryEach = 2200;
VS2 VSFlurry(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    VS2 o;
    o.pos = float4(2, 2, 2, 1); o.a = o.b = o.c = o.d = 0;
    float4 A = Row(inst, 0), C = Row(inst, 2), D = Row(inst, 3), E = Row(inst, 4);
    uint n = id / 6, box = n / FlurryEach;
    float2 q = Quad[id % 6] * float2(2, 1) - float2(1, 0);
    float3 h = float3(H31(float3(n, D.w, 1.0)), H31(float3(n, D.w, 5.0)), H31(float3(n, D.w, 9.0)));
    float hs = frac(h.x * 57.3 + h.y * 31.7), hp = frac(h.z * 91.1 + h.x * 13.9) * 6.2831853;
    if (h.y * 0.999 > E.x || WEye.w < 0.5) return o;                           // the fall thickens flake by flake
    float3 span = box == 0 ? float3(16, 11, 16) : box == 1 ? float3(30, 18, 30) : float3(54, 30, 54);
    float t = Misc.x, sway = t * (0.7 + 0.9 * hs) + hp;
    float3 at = frac(h.yzx * 7.31 + h) * span + float3(D.x, 0, D.y) * ((0.8 + 0.7 * hs) * t) + float3(0.14 * sin(sway), -(0.75 + 0.55 * h.z) * t, 0.14 * cos(sway * 0.83));
    float3 rel = at - WEye.xyz;
    rel -= span * floor(rel / span + 0.5);
    float3 e = abs(rel) / span * 2.0;
    float4 c = ClipOf(WEye.xyz + rel);
    if (c.w < 1.5) return o;
    float edge = saturate((1.0 - max(e.x, max(e.y, e.z))) * 5.0), near = smoothstep(2.5, 4.5, c.w);
    float r = (0.010 + 0.012 * hs) * CamR.w * Screen.y * 0.5 / c.w, drawn = max(r, 0.75);
    float fade = edge * near * min(1.0, r * r / (drawn * drawn) + 0.25);
    float2 px = PxOf(c);
    if (fade < 0.01) return o;
    float reach = drawn + 1.0;
    o.pos = ToClip(px + q * reach);
    o.a = float4(q * reach, drawn, c.w);
    o.b = float4(fade * A.y * 0.75, px, 0);
    o.c = C;
    return o;
}
float4 PSFlurry(VS2 i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float m = saturate((i.a.z - length(i.a.xy)) + 0.5) * i.b.x;
    float3 sp;
    if (SurfaceAt(px, sp)) m *= saturate((ClipOf(sp).w - i.a.w) * 12.0 + 1.0);
    if (m < 0.004) discard;
    float3 tint = lerp(float3(1, 1, 1), Lin(i.c.rgb) / max(Luma(Lin(i.c.rgb)), 0.05), 0.55 * i.c.a);
    float3 col = Shoulder(SnowLight(px) * tint * 1.05 + 0.02);
    return float4(col * m, m);
}

// Falling rain: three boxes of air about the eye, as the flurry's. A drop has a place in the world and falls along one line, and what is drawn is the
// piece of that line it covers while the eye takes it in: so it leans and shortens as a real one does, wherever one looks.
// d3 wind xz, fall speed, seed. d4 how thick it falls, seconds, lightning. d5 how far the wind has carried it xz
static const uint DownpourEach = 9000;
VS2 VSDownpour(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    VS2 o;
    o.pos = float4(2, 2, 2, 1); o.a = o.b = o.c = o.d = 0;
    float4 A = Row(inst, 0), D = Row(inst, 3), E = Row(inst, 4), F = Row(inst, 5);
    uint n = id / 6, box = n / DownpourEach;
    float2 q = Quad[id % 6];
    float3 h = float3(H31(float3(n, D.w, 1.0)), H31(float3(n, D.w, 5.0)), H31(float3(n, D.w, 9.0)));
    float hs = frac(h.x * 57.3 + h.y * 31.7), hl = frac(h.z * 91.1 + h.x * 13.9);
    if (h.y * 0.999 > E.x || WEye.w < 0.5) return o;
    float3 span = box == 0 ? float3(11, 9, 11) : box == 1 ? float3(24, 16, 24) : float3(50, 28, 50);
    // no two fall quite alike: each has a pace and a slant of its own, and keeps them
    float pace = 0.90 + 0.20 * hs;
    float2 own = (float2(frac(h.x * 83.7 + h.z * 19.3), frac(h.y * 67.9 + h.x * 41.1)) - 0.5) * 2.6;
    float3 way = float3(D.x + own.x, -D.z, D.y + own.y) * pace, gone = float3(F.x + own.x * E.y, -D.z * E.y, F.y + own.y * E.y) * pace;
    float3 rel = frac(h.yzx * 7.31 + h) * span + gone - WEye.xyz;
    rel -= span * floor(rel / span + 0.5);
    float3 e = abs(rel) / span * 2.0;
    float4 c0 = ClipOf(WEye.xyz + rel), c1 = ClipOf(WEye.xyz + rel - way * (0.026 + 0.022 * hl));   // where it is, and where it was
    float w = min(c0.w, c1.w);
    if (w < 0.6) return o;
    float2 p0 = PxOf(c0), p1 = PxOf(c1), along = p1 - p0;
    float len = length(along), most = Screen.y * 0.20;                          // one that falls past the eye is not a bar across the screen
    along = len > 0.01 ? along / len : float2(0, -1);
    len = min(len, most);
    float r = (0.0011 + 0.0007 * h.z) * CamR.w * Screen.y * 0.5 / c0.w, drawn = max(r, 0.55 * Misc.w);
    float fade = saturate((1.0 - max(e.x, max(e.y, e.z))) * 5.0) * smoothstep(0.7, 2.0, w) * saturate(r / drawn + 0.16);
    if (fade < 0.01) return o;
    float reach = drawn + 1.0, at = lerp(-reach, len + reach, q.x);
    o.pos = ToClip(p0 + along * at + float2(-along.y, along.x) * (q.y * reach));
    o.a = float4(q.y * reach, at, len, drawn);
    o.b = float4(fade * A.y, c0.w, c1.w, E.z);
    o.c = Row(inst, 2);
    return o;
}
float4 PSDownpour(VS2 i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float u = saturate(i.a.y / max(i.a.z, 1.0)), over = i.a.y - clamp(i.a.y, 0.0, i.a.z);
    float m = saturate(i.a.w - length(float2(i.a.x, over)) + 0.5) * smoothstep(1.0, 0.55, u) * smoothstep(-0.02, 0.12, u) * i.b.x;
    m *= Seen(px, lerp(i.b.y, i.b.z, u), 0.06) * (0.60 + 0.40 * smoothstep(0.02, 0.30, length((px - Screen.xy * 0.5) / Screen.y)));
    if (m < 0.003) discard;
    float3 col = lerp(float3(0.34, 0.42, 0.55), Scene(float2(px.x, px.y * 0.4), 5.0) * 1.3 + 0.18, 0.45) * Lin(i.c.rgb) * (1.0 + i.b.w * 5.0);
    col *= lerp(0.50, 1.0, saturate(Luma(Ambient(px)) * 5.0));                 // less of it shows in the dark
    return float4(col * m * 0.40, m * 0.10);
}

// d3 foot, height of its tallest crystal. d4 how far it has come up, how many, snow on it, sideways shake. d5 lean x z, spread, seed. a.z: light running through it
float4 PSIce(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float S = d3.w, seed = d5.w, cone = 2.0 / (CamR.w * Screen.y), limit = 1e5;
    float3 rd = RayDir(px), ro = (WEye.xyz - d3.xyz) / S, sp;
    if (SurfaceAt(px, sp)) limit = length(sp - WEye.xyz) / S;

    float bestT = 1e5, cover = 0.0, deep = 0.0, bestOut = 0.0, edge = 0.0, backEdge = 0.0, bestLen = 1.0, bestId = 0.0;
    float3 n1 = float3(0, 1, 0), n2 = float3(0, 1, 0), bestO = 0, bestY = float3(0, 1, 0);
    int count = int(d4.y);
    [loop] for (int s = 0; s < count; s++)
    {
        float4 h = float4(Hash(float2(seed, s + 1.0)), Hash(float2(seed + 3.7, s + 5.0)), Hash(float2(seed + 9.1, s + 11.0)), Hash(float2(seed + 5.3, s + 17.0)));
        float turn = 2.39996 * s + h.x * 1.1 + seed, tilt = s == 0 ? 0.08 : (0.22 + 0.62 * h.y) * d5.z;
        float3 Y = normalize(float3(cos(turn) * sin(tilt) + d5.x * 0.34, cos(tilt), sin(turn) * sin(tilt) + d5.y * 0.34));
        float L = s == 0 ? 1.0 : 0.26 + 0.52 * h.z, r = s == 0 ? 0.125 : 0.045 + 0.075 * h.z * (0.6 + 0.6 * h.w);
        float up = saturate(d4.x * 1.45 - 0.45 * (s / (float)count));
        float3 o = float3(cos(turn), 0, sin(turn)) * (s == 0 ? 0.0 : 0.05 + 0.13 * h.w) * d5.z - Y * (L * (1.0 - up) + 0.06);
        if (up < 0.02) continue;
        // far from the ray: skip its planes
        float3 oc = ro - o, cr = cross(rd, Y);
        if (abs(dot(oc, cr)) > r * 1.6 * length(cr) + 0.01) continue;
        float3 X = normalize(cross(Y, float3(0.31, 0.2, 0.93))), Z = cross(X, Y);
        float3 q = float3(dot(oc, X), dot(oc, Y), dot(oc, Z)), v = float3(dot(rd, X), dot(rd, Y), dot(rd, Z));
        float t0 = 0.02, t1 = limit, e0 = -1e5, e1 = 1e5;
        float3 m0 = -v, m1 = v;
        [loop] for (int k = 0; k < 13; k++)
        {
            float3 m; float off;
            if (k < 6) { float2 w = Turn2((k + 0.22 * h.w) * 1.0471976); m = float3(w.x, 0.05 + 0.05 * h.y, w.y); off = r * (0.82 + 0.34 * frac(h.x * 13.0 + k * 0.377)); }
            else if (k < 12) { float2 w = Turn2((k + 0.5) * 1.0471976); float s2 = frac(h.z * 11.0 + k * 0.618); m = normalize(float3(w.x, 0.34 + 0.75 * s2 * s2, w.y)); off = m.y * L * (0.93 + 0.07 * frac(h.w * 7.0 + k * 0.41)); }
            else { m = float3(0, -1, 0); off = 0.25; }
            float den = dot(m, v), num = off - dot(m, q);
            if (abs(den) < 1e-5) { if (num < 0.0) t1 = -1.0; continue; }
            float t = num / den;
            if (den < 0.0) { if (t > t0) { e0 = t0; t0 = t; m0 = m; } else e0 = max(e0, t); }
            else           { if (t < t1) { e1 = t1; t1 = t; m1 = m; } else e1 = min(e1, t); }
        }
        float gap = t1 - t0;
        if (gap <= 0.0) continue;
        float cov = saturate(gap / (cone * t0 * 2.2));
        cover = max(cover, cov); deep += gap;
        if (t0 < bestT && (cov > 0.5 || bestT > 1e4))
        {
            bestT = t0; bestOut = t1; bestLen = L; bestId = s; bestO = o; bestY = Y;
            n1 = normalize(m0.x * X + m0.y * Y + m0.z * Z); n2 = normalize(m1.x * X + m1.y * Y + m1.z * Z);
            float wide = 0.012 + cone * t0 * 1.5;
            edge = smoothstep(wide, wide * 0.2, t0 - e0); backEdge = smoothstep(wide * 1.6, wide * 0.3, e1 - t1);
        }
    }
    if (cover < 0.01) return 0;

    float3 q = ro + rd * bestT, p = d3.xyz + q * S, key = KeyWorld(), tint = lerp(float3(1, 1, 1), Lin(c.rgb) / max(Luma(Lin(c.rgb)), 0.05), 0.75 * c.a);
    float thick = (bestOut - bestT) * S, high = saturate(dot(q - bestO, bestY) / bestLen);
    float3 light = SnowLight(px), r3 = q * float3(8.0, 3.0, 8.0) + seed * 3.0 + bestId * 2.7;

    // what lies behind, bent by the face it is seen through and the one it leaves by; never what stands in front
    float3 bent = refract(rd, n1, 0.77); bent = normalize(bent + (n2 - rd * dot(n2, rd)) * 0.22);
    float4 cp = ClipOf(p + bent * (thick + 0.9));
    float2 bp = cp.w > 0.1 ? clamp(PxOf(cp), 2.0, Screen.xy - 2.0) : px;
    if (SurfaceAt(bp, sp) && length(sp - WEye.xyz) < bestT * S * 0.97) bp = px;
    float2 split_ = (bp - px) * 0.045;
    float lod = 0.6 + 2.4 * saturate(thick * 1.6);
    float3 behind = float3(Scene(bp - split_, lod).r, Scene(bp, lod).g, Scene(bp + split_, lod).b);
    behind *= exp(-deep * S * float3(1.9, 0.62, 0.28));

    // the clouded heart, whiter toward the root, and the flaws inside
    float cloud = Fbm3(r3), flaw = 1.0 - smoothstep(0.0, 0.022, abs(Noise3(r3 * 0.9 + 11.0) - 0.5));
    float milk = saturate((smoothstep(0.30, 0.68, cloud) * 0.80 + 0.24) * lerp(1.0, 0.38, high) + flaw * 0.35) * (1.0 - exp(-thick * 12.0));
    float3 ice = tint * light * lerp(float3(0.36, 0.60, 0.84), float3(0.86, 0.95, 1.0), cloud * 0.6 + 0.3 * high) * (0.62 + 0.30 * n1.y + 0.35 * saturate(dot(n1, key)));
    float3 col = lerp(behind * lerp(float3(1, 1, 1), tint, 0.5), ice, milk * 0.85) + tint * light * float3(0.03, 0.09, 0.15) * (1.0 - exp(-deep * S * 2.0));

    // faces: sky in the grazing ones, a flash where one catches the light, a bright line along every edge
    float facing = saturate(dot(n1, -rd)), fres = 0.04 + 0.96 * pow(1.0 - facing, 4.0);
    float3 refl = reflect(rd, n1);
    float3 sky = Scene(float2(px.x + dot(refl, CamR.xyz) * Screen.y * 0.4, Screen.y * (0.45 - 0.40 * refl.y)), 5.0) * 1.15 + light * 0.10;
    col = lerp(col, sky, fres * 0.65);
    float spec = pow(saturate(dot(refl, key)), 26.0);
    col += light * tint * (spec * 1.5 + edge * (0.26 + 0.35 * facing) + backEdge * 0.12 * (1.0 - milk));
    col += tint * float3(0.55, 0.85, 1.0) * light * a.z * (0.3 + flaw) * exp(-pow((high - 1.2 + 1.4 * a.z) * 4.0, 2.0));

    // snow lodged on it and piled about the root
    float grain = Noise3(p * 14.0), dust = smoothstep(0.42, 0.72, n1.y + (grain - 0.5) * 0.5) * d4.z * 0.85;
    float root = smoothstep(0.24, 0.02, (p.y - d3.y) / S + (cloud - 0.5) * 0.22) * d4.z;
    col = lerp(col, tint * light * float3(0.86, 0.92, 1.0) * (0.70 + 0.32 * saturate(dot(n1, key)) + 0.12 * grain), saturate(max(dust, root * 0.92)));
    return float4(col, 1.0) * cover * a.y;
}
