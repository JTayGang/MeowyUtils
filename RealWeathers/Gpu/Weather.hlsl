// Three steps, drawn by WeatherRenderer:
//   PSWorld   the game's picture rebuilt with the weather in it: wet or snowed-under ground, cloud, haze, lightning, rainbow (linear HDR)
//   Mote      everything that falls or flies, over that: one capsule each, with a place in the world
//   PSFinal   heat shimmer and drops on the lens, then a straight-alpha picture for ImGui that leaves the game's interface alone
// Colours are linear (gamma 2). The world comes back from the game's depth, reversed Z, 0 for sky.

cbuffer Frame : register(b0)
{
    float4 Screen;       // width, height, 1/width, 1/height
    float4 Misc;         // seconds, ui mask wanted, seconds since the last frame, how high the character's knees are
    float4 VPm[4];       // view-projection rows (row vectors)
    float4 IVPm[4];      // its inverse
    float4 Eye;
    float4 DepthInfo;    // depth image width, height, 1 if it can be read, how many Others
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
    float4 CloudP;       // cover, dark, hanging pouches, 1 if the bolt runs through the cloud
    float4 GradeP;       // dim, drain, warm, strength
    float4 StormP;       // the way it stands xz, brightness, its bolt (0 none)
    float4 GroundP;      // wet, open sky over the camera, lens drops, rainbow
    float4 AirP;         // shimmer, shafts, pollen, fireflies
    float4 PlaceP;       // height of the ground mist lies on, side of the shelter map, height haze thins out from
    float4 NightP;       // northern lights, a clock for drips, ring of ice light, shadows of cloud
    float4 WhirlP;       // whirl of dust: where it stands xz, how much of it, how wide
    float4 MoreP;        // petals, a number of this weather's own, how much of the sun the cloud hides, light of the hour 0..1
    float4 Tail[6];      // the character's tail from root to tip, w its thickness; all 0 without one
    float4 Lane[2];      // two ways for what runs along the ground: the way xz, how far it has run, how much of it shows
    float4 Others[12];   // where other players stand, w how high their knees are
};
cbuffer Draw : register(b1) { float4 MoteP; }   // kind, motes to a box

Texture2D<float4> SceneTex : register(t0);   // the game's picture with mips; its alpha is how much interface covers a pixel
Texture2D<float>  DepthTex : register(t1);
Texture2D<float4> ToneTex  : register(t5);   // two pixels: see PSTone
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
// the same without the squares of the map: between the four round a point, steep where the point is under the roof by a hand or two
float OpenTap(float3 p)
{
    float2 q = p.xz - 0.5, f = frac(q);
    float4 o = saturate((p.y - RoofTex.GatherRed(Wrap, (floor(q) + 1.0) / PlaceP.y) + 0.9) * 2.5);      // (0,1) (1,1) (1,0) (0,0)
    return lerp(lerp(o.w, o.z, f.x), lerp(o.x, o.y, f.x), f.y);
}
// how freely the air of the open gets to a point, over some yalms about it. Well under a roof 0; the mist thins out before its edge, rather than run in.
// It looks to one side only, another at every step of a ray (turn, 0..1): the ray as a whole has looked all round. warp: noise, by which the edge wanders
float Aired(float3 p, float turn, float2 warp)
{
    if (!Mapped(p.xz)) return 1.0;
    float2 way;
    sincos(turn * 6.2832, way.x, way.y);
    p.xz += (warp - 0.5) * 3.0 + way * (0.4 + 1.5 * frac(turn * 2.618));
    return OpenTap(p);
}
float OpenAt(float3 p)
{
    if (!Mapped(p.xz)) return 1.0;
    // the edge of the dry wanders, and frays: some is blown in, as it is under eaves
    float3 c = p + float3(Noise4(p.xz * 0.21).rg - 0.5, 0.0).xzy * 0.7;
    float2 r = float2(0.50, 0.22);
    float o = 0.25 * (OpenTap(c + float3(r.x, 0, r.y)) + OpenTap(c + float3(-r.y, 0, r.x)) + OpenTap(c - float3(r.x, 0, r.y)) + OpenTap(c + float3(r.y, 0, -r.x)));
    float fray = (Noise3(float3(p.xz * 2.3, 33.0)) - 0.5) * 0.5 + (Noise3(float3(p.xz * 7.1, 37.0)) - 0.5) * 0.3;
    return smoothstep(0.32, 0.95, o + fray * 4.0 * o * (1.0 - o));
}

// ---- the light there is ----
// What a sky of this hour gives, the measure for ToneTex: so a remembered sky still grows dark with the evening
float HourLight() { return lerp(0.012, 0.42, MoreP.w); }
// the colour of the sky's light, so that weather is never brighter than the place it is in. It comes from the sky alone (PSTone): no lamp or wall near the camera has a say
float3 SkyTone()
{
    float hour = HourLight();
    // by day weather is darker than the clear sky it covers
    float3 s = ToneTex.Load(int3(0, 0, 0)).rgb * hour * lerp(1.0, 0.55, smoothstep(0.0, 0.7, MoreP.w));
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

// one that stays in the cloud: a crooked line along it with arms, some of it hidden in the cloud
float StormCrawl(float3 r, float2 dir, float seed)
{
    float2 flat = normalize(r.xz + 1e-5);
    if (seed <= 0.0 || r.y < 0.04 || r.y > 0.75 || dot(flat, dir) < 0.35) return 0.0;
    float x = dir.x * flat.y - dir.y * flat.x, px = 1.5 / (CamR.w * Screen.y * 0.5), sum = 0.0;
    [loop] for (int k = 0; k < 3; k++)
    {
        float s = frac(seed * (3.1 + k * 2.3) + k * 0.37), tilt = (s - 0.5) * (k == 0 ? 0.25 : 1.1), at = (frac(s * 7.7) - 0.5) * (k == 0 ? 0.0 : 0.7);
        float y = 0.15 + 0.16 * frac(seed * 5.3) + tilt * (x - at) + (Noise4(float2(x * 0.45, s)).r - 0.5) * 0.24 + (Noise4(float2(x * 2.1, s + 0.3)).g - 0.5) * 0.08 + (Noise4(float2(x * 8.0, s + 0.6)).a - 0.5) * 0.008;
        float span = k == 0 ? smoothstep(0.85, 0.55, abs(x)) : step(0.0, (x - at) * (s < 0.5 ? -1.0 : 1.0)) * smoothstep(0.42, 0.05, abs(x - at));
        float d = abs(r.y - y), hid = smoothstep(0.34, 0.56, Noise4(float2(x * 1.3 + s, r.y * 1.9 + seed)).r);
        sum += (saturate(1.5 - d / px) * lerp(0.25, 1.0, hid) + exp(-d * 30.0) * 0.20) * span * (k == 0 ? 1.0 : 0.55);
    }
    return sum;
}

// ---------------------------------------------------------------- what a clear sky may show

// curtains of light, read off at heights one above another: green where they are lowest, violet at the top
float3 Aurora(float3 rd, float2 px)
{
    if (rd.y < 0.03) return 0.0;
    float3 sum = 0.0;
    float j = Dither(px), t = Misc.x, past = 0.0;
    [loop] for (int i = 0; i < 18; i++)
    {
        float k = (i + j) / 18.0;
        float2 p = rd.xz / (rd.y + 0.16) * (0.80 + 0.62 * k) * 0.30 + MoreP.y * 7.0;
        float2 bend = (Noise4(p * 0.55 + float2(t * 0.0011, -t * 0.0007)).rg - 0.5) * 0.42 + (Noise4(p * 1.9 - float2(t * 0.0030, 0.0)).gr - 0.5) * 0.07;
        float n = Noise4(p * float2(0.75, 0.42) + bend + float2(t * 0.0016, 0.0)).r, line_ = 1.0 - saturate(abs(n - 0.5) * 9.0);
        float rays = 0.15 + 1.9 * pow(Noise4((rd.xz / (rd.y + 0.16) * 0.30 + bend * 0.5) * 7.0 + float2(t * 0.012, t * 0.004)).g, 1.6);       // the folds of the curtain flicker along it
        float body = line_ * line_ * rays * exp(-k * 2.3) * smoothstep(0.0, 0.10, k);
        past = lerp(past, body, 0.55);
        sum += past * lerp(lerp(float3(0.10, 1.0, 0.42), float3(0.14, 0.75, 0.80), smoothstep(0.15, 0.5, k)), float3(0.62, 0.22, 0.95), smoothstep(0.40, 0.95, k));
    }
    float swell = 0.55 + 0.75 * Noise4(float2(t * 0.0045, MoreP.y)).r, part = smoothstep(0.34, 0.60, Noise4(rd.xz * 0.30 + float2(t * 0.0009, MoreP.y)).g);
    return sum / 18.0 * swell * (0.25 + 0.75 * part) * smoothstep(0.03, 0.22, rd.y) * 1.15;
}
// light bent by ice high in the air: 22 degrees from sun or moon, red within, and a bright spot at either side when the light stands low
float3 IceRing(float3 rd)
{
    float deg = degrees(acos(clamp(dot(rd, Sun.xyz), -1.0, 1.0)));
    if (deg > 40.0) return 0.0;
    float3 x = (deg - float3(21.7, 22.1, 22.6)), ring = exp(-pow(max(-x, 0.0) * 1.7, 2.0)) * exp(-max(x, 0.0) * 0.38);
    float uneven = 0.55 + 0.9 * Noise4(rd.xz * 0.35 + Misc.x * 0.0006).r;
    float level = (asin(clamp(rd.y, -1.0, 1.0)) - asin(clamp(Sun.y, -1.0, 1.0))) * 57.3, low = smoothstep(0.80, 0.35, Sun.y);
    float3 dogs = exp(-pow(max(-x, 0.0) * 1.3, 2.0)) * exp(-max(x, 0.0) * 0.28) * exp(-level * level * 0.22) * 2.6 * low * uneven;
    return (ring * 0.55 * uneven + dogs) * smoothstep(0.0, 0.05, rd.y);
}

// ---------------------------------------------------------------- cloud over the game's sky

float CloudShape(float2 q)
{
    float2 bend = (Noise4(q * 0.55).rg - 0.5) * 0.16;
    float n = Noise4(q + bend).r * 0.58 + Noise4(q * 2.3 + bend * 1.7 + 0.37).g * 0.27 + Noise4(q * 5.9 - bend + 0.71).r * 0.15;
    n += (Noise4(q * 14.3 + bend * 3.0 + 0.11).g - 0.5) * 0.085 + (Noise4(q * 33.0 + 0.57).r - 0.5) * 0.035;
    return n;
}
// 1 at sharp folds, 0 in the round middles: what makes cloud look heaped and not smeared
float Folds(float2 q) { float4 n = Noise4(q); float a = abs(n.r * 2.0 - 1.0), b = abs(Noise4(q * 2.1 + 0.19).g * 2.0 - 1.0); return 1.0 - saturate(a * 1.5 + b * 0.75); }
float3 Cloud(float3 col, float3 rd, float3 tone)
{
    float cover = CloudP.x, dark = CloudP.y;
    if (cover < 0.004) return col;
    float2 q = rd.xz / (max(rd.y, 0.0) + 0.17) * 0.060 + Carry.xy * 0.00055 + float2(0.0011, 0.0007) * Misc.x;
    float n = CloudShape(q), toward = CloudShape(q + Sun.xz * 0.018);
    float edge = lerp(0.78, 0.10, saturate(cover));
    float body = smoothstep(edge, edge + 0.15, n);
    // thick parts are dark below; what faces the sun is lighter
    float lit = saturate(0.5 + (n - toward) * 3.4), deep = smoothstep(edge + 0.05, edge + 0.55, n);
    float3 slate = lerp(float3(1.0, 1.0, 1.0), float3(0.86, 0.96, 1.10), saturate(dark * 1.3));
    float shade = lerp(1.12, 0.26, dark) * (0.72 + 0.50 * lit) * lerp(1.0, 0.62, deep * (0.35 + 0.65 * dark));
    // folds of heaped cloud, the finer the thinner it is; lost toward the horizon, where they run together
    float high = smoothstep(0.03, 0.30, rd.y), fold = Folds(q * 1.35 + (n - 0.5) * 0.30), heavy = saturate(dark * 1.25);
    shade *= lerp(1.0, 1.10 - 0.42 * fold, high * (0.35 + 0.55 * heavy) * (1.0 - 0.6 * CloudP.z));
    [branch] if (CloudP.z > 0.01)
    {
        // pouches hanging from the underside, lit from the side where the light still comes in
        float2 m = q * 8.5 + (Noise4(q * 2.3).rg - 0.5) * 0.22, side = Sun.xz / max(length(Sun.xz), 1e-3) * 0.012;
        float pouch = 1.0 - Noise4(m * 0.42).b, lean = pouch - (1.0 - Noise4((m + side * 3.0) * 0.42).b);
        float where_ = smoothstep(0.30, 0.62, Noise4(q * 0.9 + 0.53).g);
        shade *= 1.0 + CloudP.z * high * where_ * ((pouch - 0.62) * 0.80 + lean * 1.1);
    }
    // under a storm the one light strip lies along the horizon, where its edge is
    shade *= 1.0 + 0.55 * heavy * smoothstep(0.16, 0.02, rd.y) * cover;
    float3 c = max(tone, 0.004) * slate * shade;
    // torn rags below the cloud, faster than it, when it blows
    float rag = smoothstep(2.0, 8.0, WindP.w) * heavy;
    [branch] if (rag > 0.01)
    {
        float2 r = rd.xz / (max(rd.y, 0.0) + 0.22) * 0.115 + Carry.xy * 0.0016;
        float t = Noise4(r + (Noise4(r * 1.9).gr - 0.5) * 0.13).r * 0.66 + Noise4(r * 3.7 + 0.2).g * 0.34;
        c *= 1.0 - 0.42 * rag * smoothstep(0.52, 0.74, t) * smoothstep(0.02, 0.14, rd.y);
    }
    // no sky is darker than the haze at its foot, which has its light from that sky
    float3 far = ToneTex.Load(int3(1, 0, 0)).rgb;
    c = lerp(c, far, smoothstep(0.30, 0.01, rd.y) * smoothstep(1.05, 0.80, Luma(c) / max(Luma(far), 1e-4)));
    // the sun behind thin cloud
    float glare = pow(saturate(dot(rd, Sun.xyz)), 24.0) * Sun.w * (1.0 - dark) * (1.0 - 0.7 * deep);
    c += float3(1.0, 0.93, 0.80) * glare * 0.35;
    // seen edge on, near the horizon, the gaps close; what lies below it without a depth (far sea) is under the same cloud
    float a = lerp(body, saturate(cover * 1.15), smoothstep(0.22, 0.0, rd.y)) * smoothstep(0.0, 0.25, cover);
    return lerp(col, c, a);
}

// Under cloud the sea must not glitter as if the sun were out, and sea and sky run together in the mist far off, as neither sun nor edge is sharp there
float3 Overcast(float3 col, float3 rd, float dist, float3 tone)
{
    float hidden = MoreP.z;
    [branch] if (hidden > 0.01 && rd.y < 0.0 && dist > 30.0)
    {
        float l = Luma(col), most = Luma(tone) * 0.80, under = smoothstep(0.55, 0.93, dot(normalize(rd.xz + 1e-5), normalize(Sun.xz + 1e-5)));
        if (l > most) col *= lerp(1.0, (most + (l - most) * 0.15) / l, saturate(hidden * 1.5) * under * smoothstep(30.0, 90.0, dist) * smoothstep(0.0, 0.25, Sun.w));
    }
    float mist = 0.60 * smoothstep(0.15, 0.60, CloudP.x) * exp(-abs(rd.y) * 26.0) * smoothstep(250.0, 900.0, dist);
    return lerp(col, ToneTex.Load(int3(1, 0, 0)).rgb, mist);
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
// 1 on the character from the knees up, whom snow and puddles leave alone, and on their tail, however low it hangs. Below the knee they take snow as the ground does, which may rise beside them
// other players, by where they stand alone
float OnOthers(float3 p)
{
    float on = 0.0; int many = (int)DepthInfo.w;
    [loop] for (int i = 0; i < many; i++)
    {
        float3 d = p - Others[i].xyz; float r2 = dot(d.xz, d.xz);
        on = max(on, smoothstep(0.50, 0.25, r2) * smoothstep(Others[i].w - 0.08, Others[i].w + 0.05, d.y) * step(d.y, 2.4));
    }
    return on;
}
float OnBody(float3 p)
{
    float others = DepthInfo.w > 0.5 ? OnOthers(p) : 0.0;
    if (Body.w <= 0.0) return others;
    float r = length(p.xz - Body.xz), y = p.y - Body.y;
    if (r > 2.5) return others;
    float on = smoothstep(0.75, 0.50, r) * smoothstep(Misc.w - 0.08, Misc.w + 0.05, y) * step(y, Body.w * 1.35);
    [branch] if (Tail[0].w > 0.0) [loop] for (int i = 0; i < 5; i++)
    {
        float4 a = Tail[i], ab = Tail[i + 1] - a;
        float4 c = a + ab * saturate(dot(p - a.xyz, ab.xyz) / max(dot(ab.xyz, ab.xyz), 1e-6));
        // not the ground it hangs over: its own underside faces down and takes no snow anyway
        on = max(on, smoothstep(1.5, 1.0, length(p - c.xyz) / c.w) * smoothstep(-0.8, -0.5, (p.y - c.y) / c.w));
    }
    return max(on, others);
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
    [branch] if (side > 0.02 && falls > 0.01 && dist < 22.0 && abs(n.y) < 0.5)
    {
        // water runs down walls in crooked threads
        float2 flat = normalize(float2(-n.z, n.x) + 1e-5);
        float u = dot(p.xz, flat), run = (Noise3(float3(u * 3.0, p.y * 1.3, 2.0)) - 0.5) * 0.16;
        float thread = smoothstep(0.66, 0.86, Noise3(float3((u + run) * 17.0, p.y * 0.35 + Misc.x * 0.22, 6.0))), bead = Noise3(float3((u + run) * 17.0, p.y * 5.0 + Misc.x * 3.4, 8.0));
        float k = thread * side * falls * smoothstep(22.0, 8.0, dist);
        col = col * (1.0 - 0.22 * k) + tone * 0.13 * k * smoothstep(0.55, 0.85, bead);
    }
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
float Snake(float3 p, float4 lane)
{
    float2 w = lane.xy;
    float a = dot(p.xz, w), b = dot(p.xz, float2(-w.y, w.x)), run = lane.z;
    b += sin(a * 1.3 - run * 0.3) * 0.09 + (Noise3(float3(a * 0.7, b * 0.7, 2.0)) - 0.5) * 0.45;
    float s1 = Noise3(float3((a - run * 0.62) * 0.75, b * 7.5, 3.0)), s2 = Noise3(float3((a - run * 0.85) * 1.7, b * 19.0, 9.0));
    float patchy = smoothstep(0.30, 0.62, Noise3(float3((a - run * 0.35) * 0.22, b * 0.5, 13.0)));
    return smoothstep(0.54, 0.80, s1) * (0.45 + 0.85 * smoothstep(0.35, 0.75, s2)) * patchy;
}
float Snakes(float3 p, float dist)
{
    float near = smoothstep(42.0, 16.0, dist), sum = 0.0;
    [branch] if (near > 0.0) { sum = Snake(p, Lane[0]) * Lane[0].w + Snake(p, Lane[1]) * Lane[1].w; }
    return sum * near;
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
        float2 broad = Noise4(at / 71.0 + p.y * 0.011).rg;
        float n = broad.r * 0.65 + Noise4(at / 23.0 + 0.4 - p.y * 0.03).g * 0.35;
        // what lies low has no level top: it heaps and sinks, the more so further off, or its edge would be a line ruled across whatever stands there
        float top = 1.0 + saturate((t - 8.0) / 45.0) * (0.2 + 2.0 * smoothstep(0.30, 0.72, n));
        over /= top;
        float d = exp(-max(p.y - PlaceP.z, 0.0) / 26.0) * lerp(1.0, 1.7 * exp(-over * over * 0.42), low);
        d *= lerp(1.0, smoothstep(0.30, 0.70, n) * 2.0, patchy);
        if (t < 60.0) d *= Aired(p, frac(j + i * 0.618), broad);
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

// a whirl of dust: how much of it a look passes through. A column that leans and widens upward, with streaks winding round it
float WhirlAt(float3 rd, float dist)
{
    float2 flat = rd.xz, to = WhirlP.xy - Eye.xz;
    float l2 = max(dot(flat, flat), 1e-4), base = PlaceP.x, sum = 0.0;
    float mid = dot(to, flat) / l2;                                 // where the look passes nearest to it
    if (mid < 1.0) return 0.0;
    float j = Hash(flat) - 0.5;
    [loop] for (int i = -3; i <= 3; i++)
    {
        float t = mid + (i + j) * WhirlP.w * 0.42 / sqrt(l2);
        if (t > dist) continue;
        float3 p = Eye.xyz + rd * t;
        float y = p.y - base, top = 9.0 + 5.0 * WhirlP.w;
        if (y < -0.3 || y > top) continue;
        float2 c = WhirlP.xy + float2(sin(y * 0.45 - Misc.x * 1.1), cos(y * 0.37 - Misc.x * 0.9)) * 0.10 * y + WindP.xy * 0.035 * y;
        float2 q = p.xz - c;
        float r = length(q), wide = WhirlP.w * (0.45 + 0.16 * y + 1.1 * exp(-y * 1.6)), a = atan2(q.y, q.x) / 6.2831853;
        // it winds round faster below than above; both ends of the turn meet because the noise tiles
        float turn = a + y * 0.11 - Misc.x * 0.55, streak = Noise4(float2(turn, y * 0.16 - Misc.x * 0.13)).r * 0.6 + Noise4(float2(turn * 3.0 + 0.3, y * 0.45 - Misc.x * 0.30)).g * 0.4;
        float wall = exp(-pow((r - wide * 0.55) / (wide * 0.50), 2.0));       // thinner down the middle
        sum += wall * (0.35 + 0.85 * smoothstep(0.30, 0.75, streak)) * exp(-max(y, 0.0) * 2.6 / top) * smoothstep(top, top * 0.45, y) * smoothstep(-0.3, 0.2, y);
    }
    return (1.0 - exp(-sum * 0.34)) * WhirlP.z * smoothstep(1.5, 5.0, mid);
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

// What is far off fades into this: the colour of the farthest things in the picture, else of the sky at its foot
float4 FarTone(float4 was)
{
    bool masked = Misc.y > 0.5 && SceneTex.SampleLevel(Clamp_, float2(0.5, 0.5), 20.0).a < 0.90;
    float4 land = 0.0, sky = 0.0;
    float wide = length(CamF.xz) > 0.05 ? 1.0 : 0.0;
    float3 ahead = normalize(float3(CamF.x, 0.0, CamF.z) + float3(0, 1e-4, 0)), side = float3(CamR.x, 0.0, CamR.z);
    [loop] for (int x = 0; x < 32; x++) [loop] for (int y = 0; y < 12; y++)
    {
        float3 d = ahead + side * ((x + 0.5) / 16.0 - 1.0) * 1.6 + float3(0, lerp(-0.09, 0.06, (y + 0.5) / 12.0), 0), p;
        float4 clip = ClipOf(Eye.xyz + d * 1000.0);
        if (clip.w <= 0.05) continue;
        float2 px = PxOf(clip);
        if (any(px < 4.0) || any(px > Screen.xy - 4.0)) continue;
        if (masked && SceneTex.SampleLevel(Clamp_, px * Screen.zw, 2.0).a > 0.05) continue;
        float3 c = log(max(Scene(px, 1.0), 1e-4));
        if (SurfaceAt(px, p)) { float w = smoothstep(150.0, 900.0, length(p - Eye.xyz)); land += float4(c, 1.0) * w * w; }
        else sky += float4(c, 1.0);
    }
    float4 sum = (land.w > 1.0 ? land : sky) * wide;
    if (sum.w < 1.0) return was.a > 0.5 ? was : float4(SkyTone(), 0.0);
    float3 now = exp(sum.rgb / sum.w);
    return float4(was.a < 0.5 ? now : lerp(was.rgb, now, 1.0 - exp(-Misc.z / 0.35)), 1.0);
}

// Two pixels, kept from frame to frame. The second is FarTone; the first the sky's light against HourLight, and 1 once there is any
float4 PSTone(VF i) : SV_Target
{
    if (i.pos.x > 1.0) return FarTone(ToneTex.Load(int3(1, 0, 0)));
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

    if (!hit)
    {
        [branch] if (NightP.x > 0.004) col += Aurora(rd, px) * NightP.x * 1.5;
        col = Cloud(col, rd, tone);
        [branch] if (NightP.z > 0.004) col += IceRing(rd) * NightP.z * (tone * 0.60 + 0.002) * (1.0 - 0.7 * CloudP.x * CloudP.y);
    }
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

    // the shadows of the clouds cross the land with the wind
    [branch] if (hit && NightP.w > 0.01)
    {
        float2 at = p.xz + Sun.xz * ((260.0 - (p.y - PlaceP.x)) / max(Sun.y, 0.25));
        float2 q = (at - Carry.xy * 1.15) / 520.0 + MoreP.y;
        float s = Noise4(q + (Noise4(q * 2.3).rg - 0.5) * 0.10).r * 0.72 + Noise4(q * 3.1 + 0.4).g * 0.28;
        // far off they are lost in the air, or sea and land would end in a dark line against the sky
        col *= 1.0 - NightP.w * 0.52 * smoothstep(900.0, 200.0, dist) * smoothstep(0.43, 0.60, s) * float3(1.0, 0.95, 0.86);
    }

    // the light of the hour under this sky; less of a change for whoever looks out from under a roof
    float inside = lerp(0.45, 1.0, GroundP.y), l = Luma(col);
    col = lerp(col, l * lerp(float3(1, 1, 1), float3(0.90, 0.98, 1.10), saturate(-GradeP.z * 2.0)), GradeP.y * inside);
    // lamps, windows and spells keep their brightness: it is daylight that goes
    col *= 1.0 - GradeP.x * inside * (hit ? 1.0 : 0.35) * smoothstep(1.3, 0.3, l);
    col *= lerp(float3(1, 1, 1), GradeP.z > 0.0 ? float3(1.12, 1.01, 0.82) : float3(0.88, 0.98, 1.13), abs(GradeP.z) * 0.75 * inside);

    // hard rain smokes on the ground, and the gusts drive the spray along in sheets
    [branch] if (hit && RainP.x > 0.35 && dist > 3.0 && dist < 120.0)
    {
        float2 g = p.xz - Carry.xy * 0.8;
        float sheet = Noise3(float3(g * 0.16, 5.0)) * 0.6 + Noise3(float3(g * 0.55, 8.0)) * 0.4;
        float mist = smoothstep(0.35, 1.0, RainP.x) * exp(-max(p.y - PlaceP.x, 0.0) * 1.4) * smoothstep(3.0, 22.0, dist) * (0.05 + 0.30 * smoothstep(0.42, 0.72, sheet) * (0.4 + 0.6 * WindP.z));
        col = lerp(col, tone * 0.95, mist * OpenAt(p));
    }
    // over baking ground the far flats give back the sky, as if water lay there
    [branch] if (hit && AirP.x > 0.3 && dist > 22.0 && rd.y < 0.0 && rd.y > -0.12)
    {
        float3 m = NormalAt(px, p, 2.0);
        float pool = smoothstep(0.35, 0.62, Noise3(float3(p.xz * float2(0.045, 0.045), 3.0)) + 0.05 * sin(Misc.x * 1.7 + p.x * 0.6));
        float k = smoothstep(0.3, 1.0, AirP.x) * smoothstep(0.975, 0.995, m.y) * smoothstep(0.115, 0.045, -rd.y) * smoothstep(22.0, 45.0, dist) * pool;
        [branch] if (k > 0.01) { float2 up = PxOf(ClipOf(Eye.xyz + float3(rd.x, abs(rd.y) * 1.6 + 0.02, rd.z) * 200.0)); col = lerp(col, Scene(clamp(up, 4.0, Screen.xy - 4.0), 2.0), k * 0.8); }
    }

    col = Overcast(col, rd, dist, tone);
    // haze takes the colour of the sky, brighter toward the sun, and glows round lamps
    float depth = HazeDepth(rd, dist, px);
    if (RainP.w * RainP.x > 0.01)
    {
        // rain further off than single drops can be told apart: curtains of it, crossing with the wind
        float a = atan2(rd.z, rd.x), lean = dot(WindP.xy, float2(-rd.z, rd.x)) * 0.03;
        float fine = Noise4(float2(a * 5.0 + rd.y * lean * 5.0, rd.y * 0.55 + Misc.x * 0.62)).r * 0.6 + Noise4(float2(a * 11.0 + rd.y * lean * 11.0, rd.y * 0.8 + Misc.x * 0.95)).g * 0.4;
        float broad = smoothstep(0.32, 0.72, Noise4((normalize(rd.xz + 1e-5) * 290.0 - Carry.xy) * 0.0011 + float2(0.0, Misc.x * 0.003)).r);
        depth += RainP.w * RainP.x * smoothstep(18.0, 80.0, dist) * (0.30 + 0.9 * broad) * (0.45 + 0.9 * fine) * (hit ? 0.75 : 0.55 * smoothstep(0.5, 0.0, rd.y));
    }
    float night = smoothstep(0.60, 0.15, MoreP.w);
    // what shines by itself carries further through haze than what is only lit
    float thick = 1.0 - exp(-depth * (hit && night > 0.0 && depth > 0.01 ? 1.0 - 0.45 * night * Shining(Scene(px, 2.0), tone) : 1.0));
    if (!hit) thick *= 1.0 - 0.38 * CloudP.x * smoothstep(0.08, 0.45, rd.y);       // overhead the haze is thin enough to see the cloud's shape
    float toSun = pow(saturate(dot(rd, Sun.xyz)), 6.0) * Sun.w * (1.0 - CloudP.y);
    float3 air = tone * HazeTint.rgb * lerp(1.0, 0.62, CloudP.y * CloudP.x) * (1.0 - 0.5 * GradeP.x) + float3(1.0, 0.86, 0.62) * toSun * 0.16;
    [branch] if (night > 0.0 && depth > 0.01) air += Halo(px, tone) * 0.60 * night * exp(-min(depth, 3.0) * 0.25);
    col = lerp(col, air, saturate(thick) * 0.985);

    [branch] if (WhirlP.z > 0.01) { float w = WhirlAt(rd, hit ? dist : 400.0); col = lerp(col, tone * HazeTint.rgb * HazeTint.rgb * 0.92, w); }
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
        else col += (StormGlow(rd, StormP.xy) * 5.0 + 0.35 + (CloudP.w > 0.5 ? StormCrawl(rd, StormP.xy, StormP.w) : StormBolt(rd, StormP.xy, StormP.w)) * 9.0) * StormP.z * pale;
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

// Water off the edge of a roof. Each of these belongs to a square yalm near by, and falls only where that is a roof with open air beside it
VM Eaves(uint n, uint each, float2 q, float thick, float3 h, float3 g)
{
    VM o;
    o.pos = float4(2, 2, 2, 1); o.a = o.b = o.c = 0;
    if (n >= 48u * 48u * 6u) return o;
    int2 cell = int2(floor(Eye.xz)) + int2(int(n % 48u) - 24, int(n / 48u % 48u) - 24);
    uint3 of = uint3(asuint(cell.x), asuint(cell.y), n / 2304u);              // it stays with its roof when the eye moves on
    h = Lot(of); g = Lot(of + uint3(0u, 0u, 50u));
    int2 side = h.x < 0.25 ? int2(1, 0) : h.x < 0.5 ? int2(-1, 0) : h.x < 0.75 ? int2(0, 1) : int2(0, -1);
    float top = RoofAt(cell), low = RoofAt(cell + side), drop = top - low;
    if (top < -9000.0 || low < -9000.0 || drop < 2.0 || drop > 14.0) return o;
    float turn = NightP.y * (0.5 + 0.5 * g.x) + g.y, k = floor(turn), age = frac(turn) * 1.1;
    float3 l = Lot(uint3(of.x ^ uint(k), of.y, of.z + 9u));
    if (l.x > thick) return o;
    float y = 4.9 * age * age, v = 9.8 * age;
    if (y > drop) return o;
    float2 along = float2(abs(side.y), abs(side.x));
    float3 at = float3(0, top - 0.25 - y, 0);
    at.xz = float2(cell) + 0.5 + float2(side) * 0.56 + along * (frac(g.z + l.y * 0.05) - 0.5) + WindP.xy * 0.02 * age * age;
    float4 c0 = ClipOf(at), c1 = ClipOf(at + float3(0, v * 0.022 + 0.01, 0));
    if (min(c0.w, c1.w) < 0.8) return o;
    float2 p0 = PxOf(c0), way = PxOf(c1) - p0;
    float len = length(way), size = 0.0032 * CamR.w * Screen.y * 0.5 / c0.w, drawn = max(size, 0.7), fade = smoothstep(24.0, 16.0, c0.w) * smoothstep(0.8, 2.5, c0.w) * saturate(size / drawn + 0.3) * 1.5;
    way = len > 0.01 ? way / len : float2(0, -1);
    len = min(len, Screen.y * 0.2);
    float reach = drawn + 1.0, on = lerp(-reach, len + reach, q.x);
    o.pos = ToClip(p0 + way * on + float2(-way.y, way.x) * (q.y * reach));
    o.a = float4(q.y * reach, on, len, drawn); o.b = float4(fade, c0.w, c1.w, h.z); o.c = float4(0, 0, 1, 1);
    return o;
}

VM VSMote(uint id : SV_VertexID)
{
    VM o;
    o.pos = float4(2, 2, 2, 1); o.a = o.b = o.c = 0;
    int kind = int(MoteP.x + 0.5);           // 0 rain, 1 snow, 2 hail, 3 dust, 4 leaves, 5 pollen, 6 fireflies, 7 petals, 8 drops off the eaves
    uint n = id / 6, each = uint(MoteP.y), box = n / each;
    float2 q = Quad[id % 6];
    float3 h = Lot(uint3(n, kind, 1)), g = Lot(uint3(n, kind, 2)), place = Lot(uint3(n, kind, 3));
    float hs = g.x, hl = g.y;
    float thick = kind == 0 ? RainP.x : kind == 1 ? SnowP.x : kind == 2 ? FlyP.x : kind == 3 ? FlyP.z : kind == 4 ? FlyP.w : kind == 5 ? AirP.z : kind == 6 ? AirP.w : kind == 7 ? MoreP.x : saturate(GroundP.x * 0.25 + RainP.x * 1.1) * smoothstep(0.05, 0.4, GroundP.x);
    if (kind == 6) thick *= box == 0 ? 0.35 : box == 1 ? 0.5 : 1.0;   // the far box is wide and needs them all; close by, fewer will do
    if (h.y * 0.999 > thick) return o;       // it thickens mote by mote

    float3 span = box == 0 ? float3(11, 9, 11) : box == 1 ? float3(24, 16, 24) : float3(50, 28, 50);
    if (kind == 1) span = box == 0 ? float3(13, 10, 13) : box == 1 ? float3(28, 18, 28) : float3(56, 30, 56);
    if (kind == 3 || kind == 5) span = box == 0 ? float3(8, 6, 8) : box == 1 ? float3(16, 10, 16) : float3(32, 14, 32);
    if (kind == 8) return Eaves(n, each, q, thick, h, g);
    if (kind == 4 || kind == 7) span = box == 0 ? float3(16, 9, 16) : box == 1 ? float3(30, 14, 30) : float3(48, 18, 48);
    if (kind == 6) span = box == 0 ? float3(16, 9, 16) : box == 1 ? float3(36, 14, 36) : float3(80, 18, 80);

    // no two move quite alike: each has a pace and a way of its own, and keeps them
    float pace = 0.88 + 0.24 * hs, t = Misc.x, phase = hl * 6.2831853;
    float2 own = float2(h.x, g.z) - 0.5;
    float3 way, gone, sway = 0;
    float r, seen;                           // radius, how long the eye takes it in
    // big drops outrun small ones, and there are many small ones to each big one
    if (kind == 0) pace = 0.80 + 0.36 * sqrt(h.z) + 0.06 * hs;
    if (kind == 0) { own *= 2.6; way = float3(WindP.x + own.x, -RainP.z, WindP.y + own.y) * pace; gone = float3(Carry.x + own.x * t, -Carry.z, Carry.y + own.y * t) * pace; r = (0.0009 + 0.0005 * h.z + 0.0008 * h.z * h.z * h.z * h.z) * RainP.y; seen = 0.024 + 0.020 * hl; }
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
    else if (kind == 7)
    {
        // a petal is all sail: it slips from side to side as it comes down
        own *= 0.9; float falls = 0.42 + 0.25 * hs; way = 0; gone = float3(Carry.x * 0.82 + own.x * t, -falls * t, Carry.y * 0.82 + own.y * t) * pace;
        float s = t * (1.1 + 0.9 * hs) + phase; sway = float3(sin(s) + 0.4 * sin(s * 2.1), 0.45 * abs(cos(s)), cos(s * 0.71)) * 0.30;
        r = 0.016 + 0.014 * h.z; seen = 0.0;
    }
    else
    {
        own *= 0.35; float drift = kind == 5 ? 0.45 : 0.05; way = 0; gone = float3(Carry.x * drift + own.x * t, kind == 5 ? 0.05 * sin(phase) * t : 0.0, Carry.y * drift + own.y * t);
        float s = t * (0.25 + 0.35 * hs) + phase; sway = float3(sin(s) + 0.5 * sin(s * 2.3), 0.7 * sin(s * 1.37 + 2.0), cos(s * 0.81) + 0.5 * cos(s * 1.9)) * (kind == 5 ? 0.35 : 0.8);
        r = kind == 5 ? 0.0046 + 0.0078 * h.z * h.z : 0.010; seen = 0.0;
    }

    float3 rel = place * span + gone + sway - Eye.xyz;
    rel -= span * floor(rel / span + 0.5);
    float settled = 1.0;
    if (kind <= 3)
    {
        // it comes down in veils that travel with the wind, thicker here and thinner there
        float2 f = Eye.xz + rel.xz - Carry.xy * 0.9;
        float veil = Noise3(float3(f * 0.075, 1.0 + kind)) * 0.65 + Noise3(float3(f * 0.21, 4.0)) * 0.35, here = thick * lerp(1.0, smoothstep(0.22, 0.66, veil) * 1.25, 0.35 + 0.45 * WindP.z);
        settled = saturate((here - h.y * 0.999) * 9.0 + 0.02);
        if (settled < 0.03) return o;
    }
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
    float fade = edge * settled * smoothstep(0.7, kind == 1 || kind == 4 || kind == 7 ? 3.4 : kind == 0 ? 4.0 : 2.0, w);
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
    else if (kind == 4 || kind == 7)
    {
        // a leaf: an almond that turns, and shows its edge now and then
        float s = sin(i.c.y), c = cos(i.c.y);
        float2 k = float2(c * q.x - s * q.y, s * q.x + c * q.y) / i.a.w;
        k.y /= i.c.z;
        float half_ = kind == 7 ? 0.62 * sqrt(saturate(1.0 - k.x * k.x)) * (0.80 + 0.30 * k.x) : 0.46 * (1.0 - k.x * k.x);      // a petal is round, and narrow where it grew
        m = i.b.x * saturate((half_ - abs(k.y)) * i.a.w * i.c.z + 0.5) * step(abs(k.x), 1.0);
    }
    else if (kind == 5 || kind == 6) m = i.b.x * exp(-dot(q, q) / (i.a.w * i.a.w) * (kind == 6 ? 9.0 : 2.6));
    m *= Seen(px, lerp(i.b.y, i.b.z, u), 0.06);
    if (m < 0.003) discard;

    float flash = 1.0 + StormP.z * 5.0;
    if (kind == 0)
    {
        // a drop is a lens: it shows the sky from behind whatever it falls before
        // a drop shows what is behind and above it, but a lamp on a wall close by does not light the rain beyond
        float3 back = Scene(float2(px.x, px.y * 0.4), 5.0);
        back *= min(1.0, 3.0 * Luma(tone) / max(Luma(back), 1e-4));
        // at night it is lamplight that shows rain: only its brightness counts, not its colour
        float lamp = min(Luma(Scene(px, 5.0)), 0.30) * smoothstep(0.30, 0.0, Sun.w);
        back += lamp * float3(0.95, 1.0, 1.06) * 0.9;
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
    if (kind == 7)
    {
        float3 petal = lerp(float3(0.88, 0.50, 0.60), float3(0.95, 0.80, 0.84), i.b.w);
        float through = 1.0 + 0.5 * pow(saturate(dot(RayDir(px), Sun.xyz) * 0.5 + 0.5), 4.0) * Sun.w;       // light shines through it
        return float4(min(petal * (tone * 1.55 + 0.004) * (0.70 + 0.45 * i.c.z) * through, 0.95) * m, m) * 0.95;
    }
    if (kind == 5)
    {
        // seen best against the light
        float lit = 0.25 + 0.9 * pow(saturate(dot(RayDir(px), Sun.xyz) * 0.5 + 0.5), 5.0);
        return float4(float3(1.0, 0.93, 0.74) * (Luma(tone) * 2.1 + 0.02) * lit, 0.25) * m;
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
