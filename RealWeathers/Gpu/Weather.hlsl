// Three steps, drawn by WeatherRenderer:
//   PSWorld   the game's picture rebuilt with the weather in it: wet or snowed-under ground, cloud, haze, lightning, rainbow (linear HDR)
//   Mote      everything that falls or flies, over that: one capsule each, with a place in the world
//   PSFinal   heat shimmer and drops on the lens, then a straight-alpha picture for ImGui that leaves the game's interface alone
// Colours are linear (gamma 2). The world comes back from the game's depth, reversed Z, 0 for sky.

cbuffer Frame : register(b0)
{
    float4 Screen;       // width, height, 1/width, 1/height
    float4 Misc;         // seconds, ui mask wanted, seconds since the last frame, -
    float4 VPm[4];       // view-projection rows (row vectors)
    float4 IVPm[4];      // its inverse
    float4 Eye;
    float4 DepthInfo;    // depth image width, height, 1 if it can be read
    float4 Body;         // character root, height (0: none)
    float4 CamR;         // camera right, |projection y|
    float4 CamU;
    float4 CamF;
    float4 Sun;          // toward sun or moon, how high the day stands 0..1
    float4 RainP;        // thickness, drop size, fall speed, far curtains
    float4 Carry;        // how far the wind has carried things xz, rain fallen, snow fallen
    float4 WindP;        // xz, gust 0..1, speed
    float4 SnowP;        // thickness, flake size, fall speed, lying snow
    float4 FlyP;         // hail, hail fallen, dust, leaves
    float4 HazeP;        // per yalm, from, low, patchy
    float4 HazeTint;
    float4 CloudP;       // cover, dark
    float4 GradeP;       // dim, drain, warm, strength
    float4 StormP;       // the way it stands xz, brightness, its bolt (0 none)
    float4 GroundP;      // wet, open sky over the camera, lens drops, rainbow
    float4 AirP;         // shimmer, shafts, pollen, fireflies
    float4 PlaceP;       // height of the ground mist lies on, side of the shelter map, height haze thins out from
    float4 Spare[2];
};
cbuffer Draw : register(b1) { float4 MoteP; }   // kind, motes to a box

Texture2D<float4> SceneTex : register(t0);   // the game's picture with mips; its alpha is how much interface covers a pixel
Texture2D<float>  DepthTex : register(t1);
Texture2D<float4> ToneTex  : register(t5);   // one pixel: see PSTone
Texture2D<float4> NoiseTex : register(t2);   // tiles: fBm, fBm, cells, grain
Texture2D<float2> RoofTex  : register(t3);   // ShelterMap.Height: solid, water
Texture2D<float4> LayerTex : register(t4);   // PSWorld and the motes, for PSFinal
SamplerState Wrap   : register(s0);
SamplerState Clamp_ : register(s1);

// ---------------------------------------------------------------- helpers

float3 Lin(float3 c) { return c * c; }
float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
float Max3(float3 c) { return max(c.r, max(c.g, c.b)); }
float4 Noise4(float2 uv) { return NoiseTex.SampleLevel(Wrap, uv, 0.0); }
float3 Scene(float2 px, float lod) { return Lin(SceneTex.SampleLevel(Clamp_, px * Screen.zw, lod).rgb); }
float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float H31(float3 p) { p = frac(p * 0.3183099 + float3(0.11, 0.17, 0.13)); p *= 17.0; return frac(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float Noise3(float3 x)
{
    float3 i = floor(x), f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(lerp(H31(i), H31(i + float3(1, 0, 0)), f.x), lerp(H31(i + float3(0, 1, 0)), H31(i + float3(1, 1, 0)), f.x), f.y);
    float b = lerp(lerp(H31(i + float3(0, 0, 1)), H31(i + float3(1, 0, 1)), f.x), lerp(H31(i + float3(0, 1, 1)), H31(i + float3(1, 1, 1)), f.x), f.y);
    return lerp(a, b, f.z);
}
float Fbm3(float3 p) { return Noise3(p) * 0.55 + Noise3(p * 2.13 + 7.1) * 0.29 + Noise3(p * 4.37 + 3.3) * 0.16; }
// for numbering many things: whole-number arithmetic, which does not run out of digits as the hashes above do (pcg3d)
float3 Lot(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return (v >> 8) / 16777216.0;
}
// an even dither that moves from frame to frame
float Dither(float2 px) { return frac(52.9829189 * frac(dot(px + 5.588238 * floor(frac(Misc.x) * 60.0), float2(0.06711056, 0.00583715)))); }

float4 ClipOf(float3 p) { return p.x * VPm[0] + p.y * VPm[1] + p.z * VPm[2] + VPm[3]; }
float2 PxOf(float4 c) { float2 n = c.xy / c.w; return float2((n.x * 0.5 + 0.5) * Screen.x, (0.5 - n.y * 0.5) * Screen.y); }
float4 ToClip(float2 px) { return float4(px.x * Screen.z * 2.0 - 1.0, 1.0 - px.y * Screen.w * 2.0, 0.0, 1.0); }
float3 Unproject(float2 px, float d)
{
    float2 n = float2(px.x * Screen.z * 2.0 - 1.0, 1.0 - px.y * Screen.w * 2.0);
    float4 h = n.x * IVPm[0] + n.y * IVPm[1] + d * IVPm[2] + IVPm[3];
    return h.xyz / h.w;
}
float DepthAt(float2 px)
{
    int2 size = int2(DepthInfo.xy), t = clamp(int2(px * Screen.zw * DepthInfo.xy), int2(0, 0), size - 1);
    return DepthTex.Load(int3(t, 0)).r;
}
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
    if (!SurfaceAt(px, p)) return 1.0;
    return saturate((ClipOf(p).w - dist) / soft + 1.0);
}
float3 RayDir(float2 px) { return normalize(Unproject(px, 0.5) - Unproject(px, 1.0)); }
float3 NormalAt(float2 px, float3 p, float s)
{
    float3 a, b, c, d;
    bool ha = SurfaceAt(px + float2(s, 0), a), hb = SurfaceAt(px - float2(s, 0), b);
    bool hc = SurfaceAt(px + float2(0, s), c), hd = SurfaceAt(px - float2(0, s), d);
    // the nearer neighbour on each axis, so a silhouette edge does not tilt the normal
    float3 dx = (ha && (!hb || length(a - p) < length(p - b))) ? a - p : p - b;
    float3 dy = (hc && (!hd || length(c - p) < length(p - d))) ? c - p : p - d;
    float3 n = cross(dy, dx);
    float l = length(n);
    n = l > 1e-12 ? n / l : float3(0, 1, 0);
    return dot(n, Eye.xyz - p) < 0.0 ? -n : n;
}

// ---- what stands under a roof ----
float RoofAt(int2 c) { int m = int(PlaceP.y) - 1; return RoofTex.Load(int3(c.x & m, c.y & m, 0)).x; }
float WaterAt(int2 c) { int m = int(PlaceP.y) - 1; return RoofTex.Load(int3(c.x & m, c.y & m, 0)).y; }
// 0 on water and on its bed, which is what the depth shows where water is clear; 1 on what rises out of it. Sand that is level with the water is warmed by it: there snow thins out
// over a few yalms, by how much of the ground around is water. The game's sheet of water runs on under such a beach, a hair above the sand, so its height alone draws no line
float Dry(float3 p)
{
    float2 at = p.xz - 0.5;
    int2 c = int2(floor(p.xz));
    float top = -10000.0, level = -10000.0, wet = 0.0, all = 0.0, deep = 0.0;
    [loop] for (int z = -3; z <= 3; z++) [loop] for (int x = -3; x <= 3; x++)
    {
        int2 i = c + int2(x, z);
        float2 h = RoofTex.Load(int3(i.x & (int(PlaceP.y) - 1), i.y & (int(PlaceP.y) - 1), 0)), away = abs(at - float2(i));
        float d2 = saturate(1.0 - dot(away, away) / 6.25), k = d2 * d2, one = saturate(1.0 - away.x) * saturate(1.0 - away.y);
        all += k;
        if (h.y < p.y - 0.5) continue;
        wet += k; level = max(level, h.y);
        if (one > 0.0) top = max(top, h.y);
        deep += one * (h.x > h.y ? 1.0 : min(h.y - h.x, 1.0));          // under a bridge the bed is not known: deep
    }
    if (wet <= 0.0) return 1.0;
    float ragged = (Noise3(float3(p.xz * 0.9, 21.0)) - 0.5) * 0.34 + (Noise3(float3(p.xz * 3.1, 27.0)) - 0.5) * 0.16;
    float bare = max(smoothstep(0.12, 0.80, wet / all + ragged * saturate(wet / all * 4.0)), smoothstep(0.05, 0.16, max(deep, top - p.y)));
    return 1.0 - bare * (1.0 - smoothstep(0.06, 0.28, p.y - level));      // what stands clear of the water keeps its snow
}
bool Mapped(float2 xz) { return all(abs(xz - Eye.xz) < PlaceP.y * 0.5 - 2.0); }
// 1 under the open sky, 0 under a roof
float Open1(float3 p) { return !Mapped(p.xz) || p.y > RoofAt(int2(floor(p.xz))) - 0.6 ? 1.0 : 0.0; }
float OpenAt(float3 p)
{
    if (!Mapped(p.xz)) return 1.0;
    float2 q = p.xz - 0.5 + (Noise4(p.xz * 0.21).rg - 0.5) * 0.7, f = frac(q);     // the edge of the dry wanders a little, as it does under eaves
    int2 i = int2(floor(q));
    float4 h = float4(RoofAt(i), RoofAt(i + int2(1, 0)), RoofAt(i + int2(0, 1)), RoofAt(i + int2(1, 1)));
    float4 o = saturate((p.y - h + 0.9) * 2.5);
    return smoothstep(0.15, 0.85, lerp(lerp(o.x, o.y, f.x), lerp(o.z, o.w, f.x), f.y));
}

// ---- the light there is ----
// What a sky of this hour gives, the measure for ToneTex: so a remembered sky still grows dark with the evening
float HourLight() { return lerp(0.012, 0.42, smoothstep(0.0, 0.45, Sun.w)); }
// the colour of the sky's light, so that weather is never brighter than the place it is in. It comes from the sky alone (PSTone): no lamp or wall near the camera has a say
float3 SkyTone()
{
    float hour = HourLight();
    // by day weather is darker than the clear sky it covers
    float3 s = ToneTex.Load(int3(0, 0, 0)).rgb * hour * lerp(1.0, 0.55, smoothstep(0.0, 0.3, Sun.w));
    float l = max(Luma(s), 1e-4);
    float3 hue = lerp(float3(1, 1, 1), s / l, 0.38);
    return hue * min(lerp(l, hour, 0.45), 0.62);
}

// what a wet surface mirrors: march the reflected ray a little way over the depth, else take the sky from high in the picture
float3 Mirror(float3 p, float3 r, float3 tone)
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
    return lerp(tone * (1.0 - 0.6 * CloudP.x * CloudP.y), Scene(fp, 3.5), 0.55);
}

// ---------------------------------------------------------------- lightning

float StormGlow(float3 r, float2 dir)
{
    float2 flat = normalize(r.xz + 1e-5);
    float low = smoothstep(-0.12, 0.10, r.y) * exp(-saturate(r.y) * 1.9);
    float cloud = 0.35 + 1.3 * Noise4(r.xz / (max(r.y, 0.0) + 0.35) * 0.09).r;
    return pow(saturate(dot(flat, dir) * 0.5 + 0.5), 7.0) * low * cloud;
}
float StormBolt(float3 r, float2 dir, float seed)
{
    float2 flat = normalize(r.xz + 1e-5);
    if (seed <= 0.0 || r.y < 0.0 || r.y > 0.42 || dot(flat, dir) < 0.8) return 0.0;
    float off = dir.x * flat.y - dir.y * flat.x, y = r.y;
    float path = (Noise4(float2(y * 0.42, seed)).r - 0.5) * 0.22 + (Noise4(float2(y * 1.9, seed + 0.31)).g - 0.5) * 0.07 + (Noise4(float2(y * 7.0, seed + 0.77)).a - 0.5) * 0.012;
    float fork = path + (0.24 - y) * (0.35 + 0.4 * frac(seed * 7.3)) * (frac(seed * 3.7) < 0.5 ? -1.0 : 1.0) + (Noise4(float2(y * 2.3, seed + 0.63)).r - 0.5) * 0.06;
    float a = abs(off - path), b = abs(off - fork), px = 1.6 / (CamR.w * Screen.y * 0.5);
    float lit = saturate(1.6 - a / px) + exp(-a * 46.0) * 0.16;
    if (y < 0.24) lit += (saturate(1.3 - b / px) * 0.55 + exp(-b * 60.0) * 0.07) * smoothstep(0.05, 0.16, y);
    return lit * smoothstep(0.42, 0.30, y);
}

// ---------------------------------------------------------------- cloud over the game's sky

float CloudShape(float2 q)
{
    float2 bend = (Noise4(q * 0.55).rg - 0.5) * 0.16;
    float n = Noise4(q + bend).r * 0.58 + Noise4(q * 2.3 + bend * 1.7 + 0.37).g * 0.27 + Noise4(q * 5.9 - bend + 0.71).r * 0.15;
    return n;
}
float3 Cloud(float3 col, float3 rd, float3 tone)
{
    float cover = CloudP.x, dark = CloudP.y;
    if (cover < 0.004) return col;
    float2 q = rd.xz / (max(rd.y, 0.0) + 0.17) * 0.060 + Carry.xy * 0.00055 + float2(0.0011, 0.0007) * Misc.x;
    float n = CloudShape(q), toward = CloudShape(q + Sun.xz * 0.018);
    float edge = lerp(0.78, 0.10, saturate(cover));
    float body = smoothstep(edge, edge + 0.20, n);
    // thick parts are dark below; what faces the sun is lighter
    float lit = saturate(0.5 + (n - toward) * 3.4), deep = smoothstep(edge + 0.05, edge + 0.55, n);
    float3 slate = lerp(float3(1.0, 1.0, 1.0), float3(0.86, 0.96, 1.10), saturate(dark * 1.3));
    float shade = lerp(1.12, 0.26, dark) * (0.72 + 0.50 * lit) * lerp(1.0, 0.62, deep * (0.35 + 0.65 * dark));
    float3 c = max(tone, 0.004) * slate * shade;
    // the sun behind thin cloud
    float glare = pow(saturate(dot(rd, Sun.xyz)), 24.0) * Sun.w * (1.0 - dark) * (1.0 - 0.7 * deep);
    c += float3(1.0, 0.93, 0.80) * glare * 0.35;
    // seen edge on, near the horizon, the gaps close; what lies below it without a depth (far sea) is under the same cloud
    float a = lerp(body, saturate(cover * 1.15), smoothstep(0.22, 0.0, rd.y)) * smoothstep(0.0, 0.25, cover);
    return lerp(col, c, a);
}

// ---------------------------------------------------------------- the ground

float3 RippleNormal(float2 xz, float rate, float thick, out float ring)
{
    float2 grad = 0;
    ring = 0;
    [loop] for (int layer = 0; layer < 3; layer++)
    {
        float cs = layer == 0 ? 0.21 : layer == 1 ? 0.15 : 0.115;
        float2 s = xz / cs + float(layer) * 0.37;
        float2 g = floor(s);
        float h3 = H31(float3(g, 7.0 + layer)), turn = Misc.x * rate * (0.8 + 0.5 * h3) + h3, n = floor(turn), u = frac(turn);
        if (H31(float3(g, 17.0 + n * 0.7)) > thick) continue;                    // no spot is hit every time
        float2 c = 0.3 + 0.4 * float2(H31(float3(g, 3.0 + n)), H31(float3(g, 5.0 + n)));
        float2 q = (frac(s) - c) * cs;
        float r = length(q), R = u * cs * 0.29 + 0.004;
        float w = 0.005 + 0.007 * u, x = (r - R) / w;
        float env = exp(-x * x) * (1.0 - u) * (1.0 - u);
        grad += q / max(r, 1e-4) * (-2.0 * x * env);
        ring += env;
    }
    return normalize(float3(-grad.x * 0.42, 1.0, -grad.y * 0.42));
}

float SnowHeight(float2 q) { return Noise3(float3(q * 0.42, 1.7)) * 0.62 + Noise3(float3(q * 1.35, 5.1)) * 0.27 + Noise3(float3(q * 4.3, 9.4)) * 0.11; }
// 1 on the character, whom snow and puddles leave alone
float OnBody(float3 p)
{
    if (Body.w <= 0.0) return 0.0;
    float2 q = p.xz - Body.xz;
    return smoothstep(0.75, 0.50, length(q)) * smoothstep(0.04, 0.12, p.y - Body.y) * step(p.y, Body.y + Body.w * 1.35);
}

float3 Wetten(float3 col, float2 px, float3 p, float3 n, float3 rd, float dist, float open, float3 tone, inout float mirror, inout float3 seen)
{
    float wet = GroundP.x * open * smoothstep(60.0, 30.0, dist);
    if (wet < 0.004) return col;
    wet *= 1.0 - OnBody(p);
    float falls = saturate(RainP.x * 1.4) * open;
    float upward = smoothstep(0.72, 0.90, n.y);
    if (upward > 0.0)
    {
        n = normalize(lerp(n, float3(0, 1, 0), smoothstep(0.970, 0.994, n.y)));   // level ground is level: depth is too coarse to say so
        float level = smoothstep(0.93, 0.985, n.y);
        float pooled = smoothstep(0.68 - 0.18 * GroundP.x, 0.78 - 0.18 * GroundP.x, Fbm3(float3(p.xz * 0.55, 4.0))) * level * smoothstep(0.35, 0.9, GroundP.x);
        float ring = 0.0;
        float3 nr = float3(0, 1, 0);
        [branch] if (dist < 20.0 && falls > 0.01) nr = RippleNormal(p.xz, 1.7, falls, ring);
        float close = smoothstep(20.0, 9.0, dist);
        nr = normalize(lerp(float3(0, 1, 0), nr, close));
        float rough = lerp(0.30, 0.10, pooled);
        float3 film = normalize(n + (float3(Noise3(p * 7.0), 0.5, Noise3(p * 7.0 + 4.0)) - 0.5) * rough * 0.5);
        nr = normalize(lerp(film, nr, 0.25 + 0.75 * pooled));
        float fres = 0.04 + 0.96 * pow(1.0 - saturate(dot(nr, -rd)), 4.5);
        float w = upward * wet;
        col *= 1.0 - w * (0.26 + 0.20 * pooled);                                 // wet stone is darker
        float gloss = saturate(fres * (0.42 + 0.95 * pooled)) * w;
        [branch] if (gloss > 0.03) col = lerp(col, Mirror(p, reflect(rd, nr), tone), gloss);
        mirror = gloss; seen = reflect(rd, nr);
        col += ring * close * (0.03 + 0.10 * pooled) * w * tone;
        // the little crowns thrown up where drops land
        [branch] if (falls > 0.01 && dist < 16.0)
        {
            float2 g = floor(p.xz / 0.10);
            float turn = Misc.x * 4.3 + H31(float3(g, 9.0)), k = floor(turn), u = frac(turn);
            float2 at = (g + 0.25 + 0.5 * float2(H31(float3(g, 11.0 + k)), H31(float3(g, 13.0 + k)))) * 0.10;
            float hit = step(H31(float3(g, 21.0 + k)), falls * 0.30);
            col += hit * smoothstep(0.011, 0.002, length(p.xz - at)) * smoothstep(0.30, 0.0, u) * (tone * 0.75 + 0.015) * w * smoothstep(16.0, 8.0, dist);
        }
    }
    float side = wet * (1.0 - upward);
    col *= 1.0 - 0.15 * side;                                                    // walls and plants only darken
    return col;
}

float3 LieSnow(float3 col, float2 px, float3 p, float3 n, float dist, float open, float dry, float3 tone)
{
    float deep = SnowP.w;
    if (deep < 0.01 || !Mapped(p.xz)) return col;
    if (dry <= 0.0) return col;
    // water the collision does not know: what stands level with nothing solid under it takes no snow
    float ground = RoofAt(int2(floor(p.xz)));
    float solid = n.y > 0.985 ? smoothstep(0.9, 0.45, p.y - ground) : 1.0;
    float2 off = abs(p.xz - Eye.xz) / (PlaceP.y * 0.5);
    float reach = smoothstep(0.96, 0.60, max(off.x, off.y));
    float pixel = dist * 2.0 / (CamR.w * Screen.y);
    float2 q = p.xz;
    float grain = Fbm3(p * 6.0 + 2.0), fine = Noise3(p * 31.0), patch_ = Noise3(float3(q * 0.33, 3.0)) * 0.6 + Noise3(float3(q * 1.7, 7.0)) * 0.4;
    // over a hand's breadth, not blade by blade: snow lies on the grass, not on each leaf of it
    n = normalize(n * 0.35 + NormalAt(px, p, clamp(0.07 / pixel, 1.5, 14.0)));
    // it takes the flats first, then the slopes
    float up = n.y + (grain - 0.5) * 0.34 + (fine - 0.5) * 0.14 * saturate(0.02 / pixel);
    float need = lerp(1.12, 0.40, deep) + (patch_ - 0.5) * 0.60 * (1.15 - deep);
    float snow = smoothstep(need - 0.10, need + 0.16, up) * open * solid * dry * reach * (1.0 - OnBody(p));
    if (snow < 0.004) return col;
    float e = max(0.05, pixel * 2.0), h0 = SnowHeight(q);
    float2 slope = float2(SnowHeight(q + float2(e, 0)) - h0, SnowHeight(q + float2(0, e)) - h0) / e;
    float3 sn = normalize(lerp(n, normalize(float3(-slope.x * 1.9, 1.0, -slope.y * 1.9)), 0.72));
    // the shadows that lay on the ground lie on the snow
    float around = 0.25 * (Luma(Scene(px + float2(9, 4), 4.0)) + Luma(Scene(px + float2(-4, 9), 4.0)) + Luma(Scene(px + float2(-9, -4), 4.0)) + Luma(Scene(px + float2(4, -9), 4.0)));
    float shadow = lerp(1.0, clamp(sqrt(around / max(Luma(Scene(px, 6.5)), 1e-4)), 0.70, 1.15), 0.8);
    float ndl = saturate(dot(sn, Sun.xyz) * 1.1), day = smoothstep(0.0, 0.3, Sun.w) * (1.0 - 0.75 * CloudP.x);
    float3 light = pow(max(tone, 1e-4), 0.62);
    float3 white = light * (float3(0.86, 0.92, 1.0) * (0.72 + 0.28 * sn.y) + float3(1.0, 0.97, 0.92) * 0.40 * ndl * day) * (0.80 + 0.40 * h0) * shadow;
    float glint = step(0.970, frac(H31(floor(p * 70.0)) * 17.0)) * smoothstep(0.012, 0.005, pixel) * day;
    white += light * glint * 0.5;
    return lerp(col, white, saturate(snow) * 0.94);
}

// sand or snow running along the ground in the wind
float Snakes(float3 p, float dist)
{
    float2 w = WindP.xy / max(WindP.w, 0.1);
    float a = dot(p.xz, w), b = dot(p.xz, float2(-w.y, w.x)), run = dot(Carry.xy, w);
    b += sin(a * 1.3 - run * 0.3) * 0.09 + (Noise3(float3(a * 0.7, b * 0.7, 2.0)) - 0.5) * 0.45;
    float s1 = Noise3(float3((a - run * 0.62) * 0.75, b * 7.5, 3.0)), s2 = Noise3(float3((a - run * 0.85) * 1.7, b * 19.0, 9.0));
    float patchy = smoothstep(0.30, 0.62, Noise3(float3((a - run * 0.35) * 0.22, b * 0.5, 13.0)));
    return smoothstep(0.54, 0.80, s1) * (0.45 + 0.85 * smoothstep(0.35, 0.75, s2)) * patchy * smoothstep(42.0, 16.0, dist);
}

// ---------------------------------------------------------------- the air

// how much of it stands between the eye and a distance: marched, so that banks drift through the world and roofs keep it out
float HazeDepth(float3 rd, float dist, float2 px)
{
    float per = HazeP.x, from = HazeP.y, low = HazeP.z, patchy = HazeP.w;
    float end = min(dist, 240.0);
    if (per < 1e-5 || end <= from) return 0.0;
    float sum = 0.0, was = from, j = Dither(px);
    [loop] for (int i = 0; i < 10; i++)
    {
        float k = (i + 1) / 10.0, next = from + (end - from) * k * k, t = lerp(was, next, j);
        float3 p = Eye.xyz + rd * t;
        float over = max(p.y - PlaceP.x, 0.0);
        float2 at = p.xz - Carry.xy * 0.55;
        float n = Noise4(at / 71.0 + p.y * 0.011).r * 0.65 + Noise4(at / 23.0 + 0.4 - p.y * 0.03).g * 0.35;
        // what lies low has no level top: it heaps and sinks, the more so further off, or its edge would be a line ruled across whatever stands there
        float top = 1.0 + saturate((t - 8.0) / 45.0) * (0.2 + 2.0 * smoothstep(0.30, 0.72, n));
        over /= top;
        float d = exp(-max(p.y - PlaceP.z, 0.0) / 26.0) * lerp(1.0, 1.7 * exp(-over * over * 0.42), low);
        d *= lerp(1.0, smoothstep(0.30, 0.70, n) * 2.0, patchy);
        if (t < 60.0) d *= Open1(p);
        sum += d * (next - was);
        was = next;
    }
    return sum * per;
}

// how far a colour outshines the night around it: lamps, windows, crystals
float Shining(float3 c, float3 tone) { return smoothstep(4.0, 18.0, Luma(c) / max(Luma(tone), 0.012)); }

// the light that haze spreads round whatever shines: strongest close by, thinning out over a fifth of the picture.
// Each ring is read from a picture as coarse as the ring is wide, so that no shape and no squares are left in it
float3 Halo(float2 px, float3 tone)
{
    bool masked = Misc.y > 0.5 && SceneTex.SampleLevel(Clamp_, float2(0.5, 0.5), 20.0).a < 0.90;
    float3 sum = 0.0;
    float all_ = 0.0;
    [loop] for (int k = 0; k < 32; k++)
    {
        float f = (k + 0.5) / 32.0, r = Screen.y * (0.008 + 0.21 * f * f), a = k * 2.3999632;
        float2 at = px + float2(cos(a), sin(a)) * r;
        float4 c = SceneTex.SampleLevel(Clamp_, at * Screen.zw, clamp(log2(r * 0.75), 3.0, 6.5));
        float w = f * exp(-3.2 * f);
        all_ += w;
        c.rgb = Lin(c.rgb);
        float shines = Shining(c.rgb, tone);
        if (shines <= 0.0) continue;
        // a lit wall close by has next to no haze before it to light up: it must not colour the weather beyond
        float3 from;
        if (SurfaceAt(clamp(at, 0.0, Screen.xy - 1.0), from)) w *= smoothstep(16.0, 45.0, length(from - Eye.xyz));
        sum += c.rgb * shines * (masked ? saturate(1.0 - c.a * 1.5) : 1.0) * w;     // the interface sheds no light
    }
    return sum / all_;
}

float3 Bow(float3 rd)
{
    float deg = degrees(acos(clamp(dot(rd, -Sun.xyz), -1.0, 1.0)));
    float x = (deg - 40.4) / 2.0, y = (53.4 - deg) / 3.0;
    float3 c = exp(-pow((x - float3(0.88, 0.55, 0.18)) / float3(0.26, 0.24, 0.26), 2.0));
    float3 c2 = exp(-pow((y - float3(0.88, 0.55, 0.18)) / float3(0.30, 0.28, 0.30), 2.0)) * 0.28;
    return c + c2 + 0.10 * smoothstep(41.0, 30.0, deg);          // it is a little brighter inside the bow
}

float Shafts(float2 px)
{
    float4 c = ClipOf(Eye.xyz + Sun.xyz * 1000.0);
    if (c.w <= 0.0) return 0.0;
    float2 s = PxOf(c), to = s - px;
    float away = length(to) * Screen.w;
    float inView = smoothstep(1.6, 0.6, length((s * Screen.zw - 0.5)));
    if (inView <= 0.0 || away > 1.6) return 0.0;
    to *= min(1.0, 0.9 / max(away, 1e-3));
    float sum = 0.0, j = Dither(px);
    [loop] for (int i = 0; i < 24; i++)
    {
        float2 at = px + to * ((i + j) / 24.0);
        if (any(at < 0.0) || any(at > Screen.xy)) continue;
        float sky = DepthAt(at) <= 1e-7 ? 1.0 : 0.0;
        sum += sky * smoothstep(0.25, 0.85, Luma(Scene(at, 3.0)) + 0.2 * sky);
    }
    return sum / 24.0 * inView * exp(-away * 1.7);
}

struct VF { float4 pos : SV_Position; };
VF VSFull(uint id : SV_VertexID) { VF o; float2 uv = float2((id << 1) & 2, id & 2); o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0); return o; }

// One pixel, kept from frame to frame: the sky's light against HourLight, and 1 once there is any
float4 PSTone(VF i) : SV_Target
{
    float4 was = ToneTex.Load(int3(0, 0, 0));
    bool masked = Misc.y > 0.5 && SceneTex.SampleLevel(Clamp_, float2(0.5, 0.5), 20.0).a < 0.90;
    float3 sum = 0.0;
    float n = 0.0;
    [loop] for (int y = 0; y < 18; y++) [loop] for (int x = 0; x < 32; x++)
    {
        float2 px = (float2(x, y) + 0.5) / float2(32.0, 18.0) * Screen.xy;
        float3 p;
        // wholly sky, and no interface over it; the sea far off has no depth either, but lies below the horizon
        if (RayDir(px).y < 0.02 || SurfaceAt(px, p) || SurfaceAt(px + float2(10, 7), p) || SurfaceAt(px + float2(-10, 7), p) || SurfaceAt(px + float2(0, -12), p)) continue;
        if (masked && SceneTex.SampleLevel(Clamp_, px * Screen.zw, 3.0).a > 0.05) continue;
        sum += log(max(Scene(px, 3.0), 1e-4)); n += 1.0;                          // the mean of logarithms: stars, moon and sun hardly count
    }
    float hour = HourLight(), dt = Misc.z;
    float3 usual = float3(0.90, 1.0, 1.16);
    if (n < 1.0) return was.a < 0.5 ? float4(usual, 0.0) : float4(lerp(was.rgb, usual, saturate(dt / 240.0)), 1.0);     // none in sight: remember, and slowly forget
    float3 now = clamp(exp(sum / n) / hour, 0.05, 8.0);
    return float4(was.a < 0.5 ? now : lerp(was.rgb, now, (1.0 - exp(-dt / 1.8)) * smoothstep(0.0, 12.0, n)), 1.0);
}

float4 PSWorld(VF i) : SV_Target
{
    float2 px = i.pos.xy;
    float3 p, rd = RayDir(px), col = Scene(px, 0.0), tone = SkyTone();
    bool hit = SurfaceAt(px, p);
    float dist = hit ? length(p - Eye.xyz) : 1000.0, open = 1.0, mirror = 0.0;
    float3 n = float3(0, 1, 0), seen = rd;

    if (!hit) col = Cloud(col, rd, tone);
    else if (dist < 80.0 && (GroundP.x > 0.004 || SnowP.w > 0.01 || FlyP.z > 0.01 || SnowP.x * WindP.w > 2.5 || StormP.z > 0.0005))
    {
        n = NormalAt(px, p, 1.5);
        open = OpenAt(p);
        col = Wetten(col, px, p, n, rd, dist, open, tone, mirror, seen);
        float blown = max(FlyP.z, SnowP.x * smoothstep(3.0, 9.0, WindP.w) * 0.7) * smoothstep(2.0, 7.0, WindP.w), dry = 1.0;
        [branch] if (n.y > 0.3 && open > 0.0 && max(SnowP.w, blown) > 0.01 && Mapped(p.xz)) dry = Dry(p);
        col = LieSnow(col, px, p, n, dist, open, dry, tone);
        [branch] if (blown > 0.02 && n.y > 0.7 && open > 0.0)
        {
            float s = Snakes(p, dist) * smoothstep(0.70, 0.92, n.y) * open * dry * blown * (0.35 + 0.85 * WindP.z) * (1.0 - OnBody(p));
            float3 dust = FlyP.z > SnowP.x ? tone * HazeTint.rgb * 0.95 : pow(max(tone, 1e-4), 0.72) * 0.85;
            col = lerp(col, dust, saturate(s * 0.70));
        }
    }

    // the light of the hour under this sky; less of a change for whoever looks out from under a roof
    float inside = lerp(0.45, 1.0, GroundP.y), l = Luma(col);
    col = lerp(col, l * lerp(float3(1, 1, 1), float3(0.90, 0.98, 1.10), saturate(-GradeP.z * 2.0)), GradeP.y * inside);
    // lamps, windows and spells keep their brightness: it is daylight that goes
    col *= 1.0 - GradeP.x * inside * (hit ? 1.0 : 0.35) * smoothstep(1.3, 0.3, l);
    col *= lerp(float3(1, 1, 1), GradeP.z > 0.0 ? float3(1.12, 1.01, 0.82) : float3(0.88, 0.98, 1.13), abs(GradeP.z) * 0.75 * inside);

    // haze takes the colour of the sky, brighter toward the sun, and glows round lamps
    float depth = HazeDepth(rd, dist, px);
    if (RainP.w * RainP.x > 0.01)
    {
        // rain further off than single drops can be told apart: curtains of it, crossing with the wind
        float a = atan2(rd.z, rd.x), lean = dot(WindP.xy, float2(-rd.z, rd.x)) * 0.03;
        float fine = Noise4(float2(a * 5.0 + rd.y * lean * 5.0, rd.y * 0.55 + Misc.x * 0.62)).r * 0.6 + Noise4(float2(a * 11.0 + rd.y * lean * 11.0, rd.y * 0.8 + Misc.x * 0.95)).g * 0.4;
        float broad = smoothstep(0.32, 0.72, Noise4(float2(a * 0.32 + dot(Carry.xy, float2(-rd.z, rd.x)) * 0.0011, 0.3 + Misc.x * 0.003)).r);
        depth += RainP.w * RainP.x * smoothstep(18.0, 80.0, dist) * (0.30 + 0.9 * broad) * (0.45 + 0.9 * fine) * (hit ? 0.75 : 0.55 * smoothstep(0.5, 0.0, rd.y));
    }
    float night = smoothstep(0.35, 0.05, Sun.w);
    // what shines by itself carries further through haze than what is only lit
    float thick = 1.0 - exp(-depth * (hit && night > 0.0 && depth > 0.01 ? 1.0 - 0.45 * night * Shining(Scene(px, 2.0), tone) : 1.0));
    if (!hit) thick *= 1.0 - 0.38 * CloudP.x * smoothstep(0.08, 0.45, rd.y);       // overhead the haze is thin enough to see the cloud's shape
    float toSun = pow(saturate(dot(rd, Sun.xyz)), 6.0) * Sun.w * (1.0 - CloudP.y);
    float3 air = tone * HazeTint.rgb * lerp(1.0, 0.62, CloudP.y * CloudP.x) * (1.0 - 0.5 * GradeP.x) + float3(1.0, 0.86, 0.62) * toSun * 0.16;
    [branch] if (night > 0.0 && depth > 0.01) air += Halo(px, tone) * 0.60 * night * exp(-min(depth, 3.0) * 0.25);
    col = lerp(col, air, saturate(thick) * 0.985);

    [branch] if (GroundP.w > 0.01)
        col += Bow(rd) * GroundP.w * tone * 0.30 * (hit ? smoothstep(25.0, 130.0, dist) * 0.8 : smoothstep(-0.05, 0.02, rd.y));
    [branch] if (AirP.y > 0.01)
        col += Shafts(px) * AirP.y * float3(1.0, 0.88, 0.66) * 0.30;

    [branch] if (StormP.z > 0.0005)
    {
        const float3 pale = float3(0.80, 0.88, 1.0);
        if (hit)
        {
            float facing = saturate(dot(n, normalize(float3(StormP.x, 0.55, StormP.y))));
            col += (col * 5.5 + 0.08) * StormP.z * (0.25 + 0.95 * facing) * exp(-min(dist, 200.0) * 0.012) * lerp(0.15, 1.0, open) * pale;
            col += StormGlow(seen, StormP.xy) * mirror * StormP.z * 6.0 * pale;
        }
        else col += (StormGlow(rd, StormP.xy) * 5.0 + 0.35 + StormBolt(rd, StormP.xy, StormP.w) * 9.0) * StormP.z * pale;
    }
    return float4(max(col, 0.0), 1.0);
}

// ---------------------------------------------------------------- what falls and flies

// Three boxes of air about the eye, each full of motes that have a place in the world and wrap round as the eye moves through them. What is drawn is
// the piece of its path a mote covers while the eye takes it in, so it leans, shortens and blurs as a real one does, wherever one looks.
struct VM
{
    float4 pos : SV_Position;
    float4 a : TEXCOORD0;                    // across, along (px), length, radius
    float4 b : TEXCOORD1;                    // opacity, view distance at either end, its own number
    nointerpolation float4 c : TEXCOORD2;    // kind, turn, squash, glow
};
static const float2 Quad[6] = { float2(0, -1), float2(1, -1), float2(1, 1), float2(0, -1), float2(1, 1), float2(0, 1) };

VM VSMote(uint id : SV_VertexID)
{
    VM o;
    o.pos = float4(2, 2, 2, 1); o.a = o.b = o.c = 0;
    int kind = int(MoteP.x + 0.5);           // 0 rain, 1 snow, 2 hail, 3 dust, 4 leaves, 5 pollen, 6 fireflies
    uint n = id / 6, each = uint(MoteP.y), box = n / each;
    float2 q = Quad[id % 6];
    float3 h = Lot(uint3(n, kind, 1)), g = Lot(uint3(n, kind, 2)), place = Lot(uint3(n, kind, 3));
    float hs = g.x, hl = g.y;
    float thick = kind == 0 ? RainP.x : kind == 1 ? SnowP.x : kind == 2 ? FlyP.x : kind == 3 ? FlyP.z : kind == 4 ? FlyP.w : kind == 5 ? AirP.z : AirP.w;
    if (kind == 6) thick *= box == 0 ? 0.35 : box == 1 ? 0.5 : 1.0;   // the far box is wide and needs them all; close by, fewer will do
    if (h.y * 0.999 > thick) return o;       // it thickens mote by mote

    float3 span = box == 0 ? float3(11, 9, 11) : box == 1 ? float3(24, 16, 24) : float3(50, 28, 50);
    if (kind == 1) span = box == 0 ? float3(13, 10, 13) : box == 1 ? float3(28, 18, 28) : float3(56, 30, 56);
    if (kind == 3 || kind == 5) span = box == 0 ? float3(8, 6, 8) : box == 1 ? float3(16, 10, 16) : float3(32, 14, 32);
    if (kind == 4) span = box == 0 ? float3(16, 9, 16) : box == 1 ? float3(30, 14, 30) : float3(48, 18, 48);
    if (kind == 6) span = box == 0 ? float3(16, 9, 16) : box == 1 ? float3(36, 14, 36) : float3(80, 18, 80);

    // no two move quite alike: each has a pace and a way of its own, and keeps them
    float pace = 0.88 + 0.24 * hs, t = Misc.x, phase = hl * 6.2831853;
    float2 own = float2(h.x, g.z) - 0.5;
    float3 way, gone, sway = 0;
    float r, seen;                           // radius, how long the eye takes it in
    if (kind == 0) { own *= 2.6; way = float3(WindP.x + own.x, -RainP.z, WindP.y + own.y) * pace; gone = float3(Carry.x + own.x * t, -Carry.z, Carry.y + own.y * t) * pace; r = (0.0010 + 0.0007 * h.z) * RainP.y; seen = 0.024 + 0.020 * hl; }
    else if (kind == 1)
    {
        own *= 0.8; way = float3(WindP.x + own.x, -SnowP.z, WindP.y + own.y) * pace; gone = float3(Carry.x + own.x * t, -Carry.w, Carry.y + own.y * t) * pace;
        float s = t * (0.7 + 0.9 * hs) + phase; sway = float3(sin(s), 0.3 * sin(s * 1.7), cos(s * 0.83)) * 0.16;
        r = (0.0065 + 0.0085 * h.z * h.z) * SnowP.y; seen = 0.014;
    }
    else if (kind == 2) { own *= 2.0; way = float3(WindP.x * 0.7 + own.x, -15.0, WindP.y * 0.7 + own.y) * pace; gone = float3(Carry.x * 0.7 + own.x * t, -FlyP.y, Carry.y * 0.7 + own.y * t) * pace; r = 0.0045 + 0.0055 * h.z * h.z; seen = 0.007; }
    else if (kind == 3) { own *= 1.6; way = float3(WindP.x * 1.05 + own.x, (hs - 0.6) * 0.9, WindP.y * 1.05 + own.y) * pace; gone = float3(Carry.x * 1.05 + own.x * t, (hs - 0.6) * 0.9 * t, Carry.y * 1.05 + own.y * t) * pace; r = 0.0011 + 0.0016 * h.z * h.z; seen = 0.022; }
    else if (kind == 4)
    {
        own *= 1.2; way = float3(WindP.x * 0.9 + own.x, -0.55, WindP.y * 0.9 + own.y) * pace; gone = float3(Carry.x * 0.9 + own.x * t, -0.55 * t, Carry.y * 0.9 + own.y * t) * pace;
        float s = t * (1.3 + 1.5 * hs) + phase; sway = float3(sin(s), 0.8 * sin(s * 1.31 + 1.0), cos(s * 0.77)) * 0.45;
        r = 0.030 + 0.030 * h.z; seen = 0.0;
    }
    else
    {
        own *= 0.35; float drift = kind == 5 ? 0.45 : 0.05; way = 0; gone = float3(Carry.x * drift + own.x * t, kind == 5 ? 0.05 * sin(phase) * t : 0.0, Carry.y * drift + own.y * t);
        float s = t * (0.25 + 0.35 * hs) + phase; sway = float3(sin(s) + 0.5 * sin(s * 2.3), 0.7 * sin(s * 1.37 + 2.0), cos(s * 0.81) + 0.5 * cos(s * 1.9)) * (kind == 5 ? 0.35 : 0.8);
        r = kind == 5 ? 0.0038 + 0.0060 * h.z * h.z : 0.010; seen = 0.0;
    }

    float3 rel = place * span + gone + sway - Eye.xyz;
    rel -= span * floor(rel / span + 0.5);
    float settled = 1.0;
    if (kind == 6)
    {
        // fireflies keep to the grass, or the water, wherever they are over it; none where it breaks off, at a ledge or the rim of a roof
        float2 on = Eye.xz + rel.xz - 0.5, f = frac(on);
        int2 i = int2(floor(on));
        float4 g = float4(max(RoofAt(i), WaterAt(i)), max(RoofAt(i + int2(1, 0)), WaterAt(i + int2(1, 0))), max(RoofAt(i + int2(0, 1)), WaterAt(i + int2(0, 1))), max(RoofAt(i + int2(1, 1)), WaterAt(i + int2(1, 1))));
        float low = min(min(g.x, g.y), min(g.z, g.w)), high = max(max(g.x, g.y), max(g.z, g.w));
        settled = smoothstep(1.8, 0.9, high - low);
        if (low < -9999.0 || settled <= 0.0) return o;
        rel.y = lerp(lerp(g.x, g.y, f.x), lerp(g.z, g.w, f.x), f.y) + 0.35 + 2.1 * h.z + sway.y * 0.5 - Eye.y;
    }
    float3 at = Eye.xyz + rel, e = abs(rel) / span * 2.0;
    if (Mapped(at.xz) && at.y < RoofAt(int2(floor(at.xz)))) return o;              // under a roof
    float4 c0 = ClipOf(at), c1 = ClipOf(at - way * seen);                          // where it is, and where it was
    float w = min(c0.w, c1.w);
    if (w < 0.6) return o;
    float2 p0 = PxOf(c0), p1 = PxOf(c1), along = p1 - p0;
    float len = length(along);
    along = len > 0.01 ? along / len : float2(0, -1);
    len = min(len, Screen.y * 0.20);                                               // one that passes the eye is not a bar across the screen
    float size = r * CamR.w * Screen.y * 0.5 / c0.w, drawn = max(size, kind == 0 || kind == 3 ? 0.55 : 0.75);
    float edge = saturate((1.0 - max(e.x, kind == 6 ? e.z : max(e.y, e.z))) * 5.0);
    float fade = edge * smoothstep(0.7, kind == 1 || kind == 4 ? 3.4 : kind == 0 ? 4.0 : 2.0, w);
    fade *= kind == 0 || kind == 3 ? saturate(size / drawn + (kind == 0 ? 0.24 : 0.16)) : min(1.0, size * size / (drawn * drawn) + 0.22);
    if (kind == 1 || kind == 2) fade *= lerp(1.0, 0.45, saturate(len / (drawn * 14.0)));   // the longer the blur, the thinner it is spread
    if (kind == 3) fade *= exp(-max(at.y - PlaceP.x, 0.0) * 0.30) * (0.35 + 0.65 * WindP.z);
    float glow = 1.0;
    if (kind == 6) { float beat = frac(t * (0.16 + 0.14 * hs) + hl); glow = smoothstep(0.0, 0.10, beat) * smoothstep(0.42, 0.14, beat); fade = edge * smoothstep(0.7, 2.0, w) * glow * settled; drawn = max(size * 5.0, 4.2 * Screen.y / 1440.0 + 0.6); }
    if (fade < 0.01) return o;
    float reach = drawn + 1.0, on = lerp(-reach, len + reach, q.x);
    o.pos = ToClip(p0 + along * on + float2(-along.y, along.x) * (q.y * reach));
    o.a = float4(q.y * reach, on, len, drawn);
    o.b = float4(fade, c0.w, c1.w, hs);
    float spin = t * (2.0 + 5.0 * hl) * (hs < 0.5 ? -1.0 : 1.0) + phase;
    o.c = float4(kind, spin, 0.25 + 0.75 * abs(cos(spin * 0.63 + phase)), glow);
    return o;
}

float4 PSMote(VM i) : SV_Target
{
    float2 px = i.pos.xy;
    int kind = int(i.c.x + 0.5);
    float u = saturate(i.a.y / max(i.a.z, 1.0)), over = i.a.y - clamp(i.a.y, 0.0, i.a.z);
    float2 q = float2(i.a.x, over);
    float m = saturate(i.a.w - length(q) + 0.5) * i.b.x;
    float3 tone = SkyTone();
    if (kind == 0) m *= smoothstep(1.0, 0.55, u) * smoothstep(-0.02, 0.12, u) * (0.60 + 0.40 * smoothstep(0.02, 0.30, length((px - Screen.xy * 0.5) * Screen.w)));
    else if (kind == 1) { float x = length(q) / i.a.w; m *= smoothstep(1.05, 0.25, x * (0.85 + 0.3 * i.b.w)); }
    else if (kind == 4)
    {
        // a leaf: an almond that turns, and shows its edge now and then
        float s = sin(i.c.y), c = cos(i.c.y);
        float2 k = float2(c * q.x - s * q.y, s * q.x + c * q.y) / i.a.w;
        k.y /= i.c.z;
        float half_ = 0.46 * (1.0 - k.x * k.x);
        m = i.b.x * saturate((half_ - abs(k.y)) * i.a.w * i.c.z + 0.5) * step(abs(k.x), 1.0);
    }
    else if (kind >= 5) m = i.b.x * exp(-dot(q, q) / (i.a.w * i.a.w) * (kind == 6 ? 9.0 : 2.6));
    m *= Seen(px, lerp(i.b.y, i.b.z, u), 0.06);
    if (m < 0.003) discard;

    float flash = 1.0 + StormP.z * 5.0;
    if (kind == 0)
    {
        // a drop is a lens: it shows the sky from behind whatever it falls before
        // a drop shows what is behind and above it, but a lamp on a wall close by does not light the rain beyond
        float3 back = Scene(float2(px.x, px.y * 0.4), 5.0);
        back *= min(1.0, 3.0 * Luma(tone) / max(Luma(back), 1e-4));
        float3 col = lerp(tone * float3(0.92, 1.0, 1.10), back * 1.1, 0.40) * 1.35 + 0.05 * saturate(Luma(tone) * 6.0) + 0.006;
        return float4(col * flash * m * 0.34, m * 0.12);
    }
    if (kind == 1) return float4(min(pow(max(tone, 1e-4), 0.62) * 1.05 * flash, 0.97) * m, m) * 0.90;
    if (kind == 2) return float4(min(pow(max(tone, 1e-4), 0.70) * 0.95 * flash, 0.95) * m, m) * 0.80;
    if (kind == 3) return float4(tone * HazeTint.rgb * 1.35 * m, m) * 0.65;
    if (kind == 4)
    {
        float3 leaf = i.b.w < 0.4 ? float3(0.20, 0.25, 0.06) : i.b.w < 0.75 ? float3(0.38, 0.24, 0.06) : float3(0.34, 0.12, 0.04);
        return float4(leaf * (tone * 1.9 + 0.004) * (0.6 + 0.6 * i.c.z) * m, m);
    }
    if (kind == 5)
    {
        // seen best against the light
        float lit = 0.25 + 0.9 * pow(saturate(dot(RayDir(px), Sun.xyz) * 0.5 + 0.5), 5.0);
        return float4(float3(1.0, 0.93, 0.74) * (Luma(tone) * 1.5 + 0.02) * lit, 0.25) * m;
    }
    float core = exp(-dot(q, q) / (i.a.w * i.a.w) * 60.0);
    return float4((float3(0.55, 0.80, 0.12) * 0.55 + float3(1.0, 1.0, 0.55) * core * 1.6) * m, 0.0);
}

// ---------------------------------------------------------------- the lens, and out

// drops on the glass: each a small round lens that holds the picture behind it upside down. xy: where to look instead, z: its rim, w: its light
float4 LensDrops(float2 px, float amount)
{
    float unit = Screen.y / 1080.0;
    float4 o = float4(px, 0.0, 0.0);
    float middle = smoothstep(0.10, 0.60, length((px - Screen.xy * 0.5) * Screen.w));   // the middle of the view stays clear
    [loop] for (int layer = 0; layer < 2; layer++)
    {
        float cs = (layer == 0 ? 118.0 : 47.0) * unit;
        float2 g = floor(px / cs);
        float h = Hash(g + layer * 17.0), life = (layer == 0 ? 9.0 : 6.0) * (0.7 + 0.8 * Hash(g + 5.3)), turn = Misc.x / life + h, n = floor(turn), age = frac(turn);
        if (Hash(g * 1.3 + n * 7.7 + layer) > amount * (0.10 + 0.55 * middle)) continue;
        float r = (layer == 0 ? 5.5 : 2.4) * unit * (0.6 + 0.9 * Hash(g + n + 2.1)) * smoothstep(1.0, 0.72, age);
        float2 c = (g + 0.25 + 0.5 * float2(Hash(g * 2.1 + n), Hash(g * 3.7 + n))) * cs;
        // the heavy ones let go near the end and run
        if (layer == 0) c.y += smoothstep(0.60, 1.0, age) * step(0.55, Hash(g + n * 3.1)) * cs * 0.24;
        float2 e = (px - c) / max(r, 0.01);
        e.x *= 1.0 + 0.12 * sin(e.y * 2.0 + h * 20.0); e.y *= e.y < 0.0 ? 0.80 : 1.05;    // hanging, a little fuller below
        float d = length(e);
        if (d >= 1.0 || r < 0.6) continue;
        float cover = saturate((1.0 - d) * r);
        o.xy = lerp(px, c - e * r * 7.5, cover);
        o.z = smoothstep(0.55, 1.0, d) * cover;
        o.w = smoothstep(0.42, 0.10, length(e - float2(-0.28, -0.42))) * cover;
    }
    return o;
}

float3 Shoulder(float3 x) { return x < 0.8 ? x : 0.8 + 0.2 * (1.0 - exp(-(x - 0.8) / 0.2)); }

float4 PSFinal(VF i) : SV_Target
{
    float2 px = i.pos.xy, at = px;
    float4 was = SceneTex.Load(int3(int2(px), 0));
    // the game leaves how much interface covers a pixel in the alpha of its picture. If all of it is covered, it holds something else and says nothing
    float ui = Misc.y > 0.5 && SceneTex.SampleLevel(Clamp_, float2(0.5, 0.5), 20.0).a < 0.90 ? was.a : 0.0;
    if (ui > 0.995) return 0;

    [branch] if (AirP.x > 0.01)
    {
        // heat rising: strongest low over ground some way off
        float3 p;
        bool hit = SurfaceAt(px, p);
        float dist = hit ? length(p - Eye.xyz) : 200.0;
        float over = hit ? p.y - PlaceP.x : (RayDir(px).y * 60.0);
        float k = AirP.x * smoothstep(9.0, 50.0, dist) * exp(-max(over, 0.0) * 0.16) * GroundP.y;
        float2 s = px / Screen.y;
        float2 bend = Noise4(float2(s.x * 2.6, s.y * 5.2 + Misc.x * 0.16)).rg + Noise4(float2(s.x * 6.1 + 0.3, s.y * 11.0 + Misc.x * 0.31)).gr * 0.5 - 0.75;
        at += bend * float2(0.0042, 0.0062) * Screen.y * k;
    }
    float4 drop = float4(at, 0, 0);
    [branch] if (GroundP.z > 0.01) { drop = LensDrops(px, GroundP.z); if (any(drop.xy != px)) at = drop.xy; }

    // inside a drop the picture is crushed together, so it is read a little soft
    float3 lit = all(at == px) ? LayerTex.Load(int3(int2(px), 0)).rgb : LayerTex.SampleLevel(Clamp_, at * Screen.zw, 0.0).rgb;
    lit = lit * (1.0 - 0.55 * drop.z) + drop.w * (SkyTone() * 0.7 + 0.01);

    float3 d = was.rgb;
    float3 r = sqrt(saturate(Shoulder(max(lit, 0.0))));
    // a pixel the weather did not touch stays exactly itself
    // (the layer's half floats round it a little, which is not a touch)
    float touched = saturate((Max3(abs(Lin(d) - lit)) - 0.0012 * Max3(lit)) * 400.0);
    r = lerp(d, r, touched);
    r += (Dither(px) - 0.5) / 255.0 * touched;                                    // haze is smooth enough to show its steps
    // the least alpha that can express the change keeps whatever else lies under this picture as intact as possible
    float3 need = r > d ? (r - d) / max(1.0 - d, 1e-3) : (d - r) / max(d, 1e-3);
    float a = saturate(Max3(need));
    if (a < 0.002) return 0;
    return float4(saturate(d + (r - d) / a), a * (1.0 - ui));
}
