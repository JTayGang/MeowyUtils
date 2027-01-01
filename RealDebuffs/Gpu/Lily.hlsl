// ================================================================ Lily.hlsl
// Infirmity: healing that comes up as lilies and withers. By style (row 0 x): 0 a lily in the world, 1 a lily on the glass, 2 a stem or a leaf (either), 3 the wound that drinks them.

float LilyLight(float2 px) { return clamp(0.16 + 1.30 * sqrt(max(Luma(Scene(px, 7.0)), 0.0)), 0.22, 1.10); }

// One whorl of three petals round +y, each an arc that bends outward over its length. s: along it 0..1, z: across it, -1..1 at its edges; dry: how wilted this one is.
// No two of them open, or give up, at the same moment.
float Petals(float3 p, float len, float open_, float wilt, float wider, float turn, float seed, out float s, out float z, out float dry)
{
    float a = atan2(p.z, p.x) + turn, r = length(p.xz), id = round(a / 2.0943951); a -= id * 2.0943951; if (id > 1.5) id = -1.0;
    float own = Hash(float2(id * 1.7 + 5.0, seed * 3.1 + turn)), o = clamp(open_ * 1.45 - 0.45 * own, 0.0, 1.08); dry = saturate(wilt * 1.60 - 0.60 * own);
    float bend = lerp(0.30, 1.85, o) * (0.93 + 0.14 * own) + dry * (0.55 + 0.75 * own), wide = len * lerp(0.17, 0.25, o) * wider * (1.0 - 0.55 * dry); len *= 1.0 - 0.10 * dry;
    float R = len / bend, side = r * sin(a); float2 v = float2(r * cos(a) - 0.03 * len - R, p.y);
    float ang = atan2(v.y, -v.x); if (ang < -0.5 * (6.2831853 - bend)) ang += 6.2831853;
    float c = clamp(ang, 0.0, bend); s = c / bend;
    float w = wide * pow(saturate(sin(3.14159 * (0.10 + 0.90 * pow(s, 0.85)))), 0.8) * (1.0 + 0.07 * sin(s * 23.0 + seed + side * 9.0 / len)) + 0.004 * len; z = side / w;
    float off = ang == c ? abs(length(v) - R - 0.35 * side * side / wide - side * s * dry * (own - 0.5) * 1.1 + 0.012 * len * sin(s * 17.0 + seed)) : length(v - float2(-R * cos(c), R * sin(c)));
    float2 q = float2(off - 0.010 * len, abs(side) - w); return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0);
}

// stuff: 0 petal, 1 stamen
float LilySdf(float3 p, float len, float open_, float wilt, float seed, out float s, out float z, out float stuff, out float dry)
{
    float s2, z2, dry2;
    float d = Petals(p, len, open_, wilt, 1.0, 0.0, seed, s, z, dry), e = Petals(p - float3(0, 0.02 * len, 0), len * 0.94, open_ * 0.94, wilt, 1.12, 1.0471976, seed + 2.0, s2, z2, dry2); stuff = 0.0;
    if (e < d) { d = e; s = s2; z = z2; dry = dry2; }
    float a = atan2(p.z, p.x) + 0.5; a -= round(a / 1.0471976) * 1.0471976; float r = length(p.xz); float3 q = float3(r * cos(a), p.y, r * sin(a)), tip = float3(0.05 + 0.24 * open_, 0.66 - 0.16 * wilt, 0.0) * len;
    float h = saturate(dot(q, tip) / dot(tip, tip)), f = min(length(q - tip * h) - 0.008 * len, length((q - tip) * float3(0.55, 1.0, 1.0)) - 0.026 * len);
    if (f < d) { d = f; s = h; z = 0.0; stuff = 1.0; dry = wilt; }
    return d;
}

// row 0: -, alpha, length of a petal, how much it glows   3: where the petals spring from, how open   4: the way it faces, how wilted   5: turn, seed, how much of it is gone, how far back it stands
float4 Lily(float2 px, float a, float len, float glow, bool glass, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 o, d; float far = 1e5, pixel, unit;
    if (glass) { o = float3(px.x - d3.x, d3.y - px.y, 3.0 * len); d = float3(0, 0, -1); }
    else { float3 sp; o = WEye.xyz - d3.xyz; d = RayDir(px); if (SurfaceAt(px, sp)) far = length(sp - WEye.xyz); }
    float b = dot(o, d), R = 1.12 * len, disc = b * b - dot(o, o) + R * R; if (disc <= 0.0) return 0;
    disc = sqrt(disc); float t = max(-b - disc, 0.05), end = min(-b + disc, far + 0.01); if (t >= end) return 0;
    pixel = glass ? 1.0 : 2.0 * max(-b, 0.1) / (CamR.w * Screen.y);
    float3 y = d4.xyz, x = normalize(cross(y, abs(y.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), zz = cross(x, y); float cs = cos(d5.x), sn = sin(d5.x); float3 X = x * cs + zz * sn, Z = zz * cs - x * sn;
    float3 lo = float3(dot(o, X), dot(o, y), dot(o, Z)), ld = float3(dot(d, X), dot(d, y), dot(d, Z));
    float s, z, stuff, dry, near = 1e5, at = t;
    [loop] for (int i = 0; i < 40; i++)
    {
        float e = LilySdf(lo + ld * t, len, d3.w, d4.w, d5.y, s, z, stuff, dry); if (e < near) { near = e; at = t; }
        if (e < pixel * 0.15) break;
        t += max(e * 0.62, pixel * 0.4); if (t > end) break;
    }
    float cover = saturate(1.15 - near / pixel); if (cover <= 0.0) return 0;
    float3 p = lo + ld * at; LilySdf(p, len, d3.w, d4.w, d5.y, s, z, stuff, dry);
    float n1 = saturate((Noise4(float2(s * 0.30 + d5.y * 0.37, z * 0.12 + d5.y * 0.21)).r - 0.28) / 0.44), n2 = saturate((Noise4(p.xz / len * 0.45 + d5.y * 0.13 + p.y / len * 0.3).g - 0.28) / 0.44);
    // it crumbles away in flakes
    float left = lerp(n2, n1, 0.4) + 0.12 - d5.z * 1.25; if (left < 0.0) return 0;
    float h = max(0.006 * len, pixel * 0.5), s1, z1, u1; float2 k = float2(1, -1); float w1;
    float3 n = normalize(k.xyy * LilySdf(p + k.xyy * h, len, d3.w, d4.w, d5.y, s1, z1, u1, w1) + k.yyx * LilySdf(p + k.yyx * h, len, d3.w, d4.w, d5.y, s1, z1, u1, w1) + k.yxy * LilySdf(p + k.yxy * h, len, d3.w, d4.w, d5.y, s1, z1, u1, w1) + k.xxx * LilySdf(p + k.xxx * h, len, d3.w, d4.w, d5.y, s1, z1, u1, w1));
    float3 key = glass ? normalize(float3(-0.45, 0.75, 0.55)) : KeyWorld(); key = float3(dot(key, X), dot(key, y), dot(key, Z));
    float lit = LilyLight(px), lam = dot(n, key), l = 0.50 + 0.36 * lam + 0.20 * saturate(-lam) + 0.16 * pow(1.0 - saturate(abs(dot(n, ld))), 2.0);
    // alive: white, green in the throat, gold in the stamens, and lit from in there
    float3 heal = float3(0.70, 1.0, 0.46), live = stuff > 0.5 ? lerp(float3(0.62, 0.86, 0.36), float3(1.0, 0.62, 0.12), smoothstep(0.8, 0.95, s)) : lerp(float3(0.92, 0.94, 0.88), float3(0.52, 0.74, 0.22), exp(-s * 5.5));
    if (stuff < 0.5) live *= 1.0 - 0.16 * exp(-z * z / 0.006) - 0.05 * (0.5 + 0.5 * cos(z * 26.0)) * smoothstep(0.0, 0.3, s);
    // the blight comes in from the tips, with a burning edge
    float front = (stuff > 0.5 ? 0.45 : 1.0 - s) * 0.75 + 0.30 * n1, eat = dry * 1.30 - front, dead = smoothstep(-0.02, 0.10, eat), burn = exp(-eat * eat / 0.0035) * smoothstep(0.0, 0.06, dry) * smoothstep(1.0, 0.85, dry);
    // it yellows and goes thin before it blackens
    live *= lerp(1.0, float3(0.80, 0.62, 0.34), 0.75 * smoothstep(-0.55, 0.0, eat) * smoothstep(0.0, 0.15, dry));
    float3 husk = lerp(float3(0.075, 0.050, 0.085), float3(0.20, 0.165, 0.17), n2 * n1) * (1.0 - 0.35 * exp(-z * z / 0.01)), col = lerp(live, husk, dead) * l * lit;
    col += heal * glow * (1.0 - dead) * (0.16 + 0.95 * exp(-s * 2.6)) + tint * burn * 0.85 + tint * exp(-left / 0.035) * step(0.01, d5.z) * 0.9;
    col = lerp(col, Luma(col) * float3(0.62, 0.72, 0.66), 0.45 * d5.w) * (1.0 - 0.42 * d5.w);
    return float4(col, 1.0) * (cover * a);
}

// row 0: -, alpha, half its width (px), 0 stem, 1 leaf, and a part of 1 more for how far back it stands   3: from, bend (px)   4: to (px), depth there and at its foot (0: on the glass)   5: grown, withered, seed, gone
float4 Blade(float2 px, float a, float half_, float leaf, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float back = frac(leaf); leaf = floor(leaf); float best = 1e9, s = 0.0, cross_ = 0.0; float2 was = d3.xy;
    [loop] for (int i = 1; i <= 12; i++)
    {
        float u = i / 12.0 * d5.x; float2 p = lerp(lerp(d3.xy, d3.zw, u), lerp(d3.zw, d4.xy, u), u), g = p - was, r = px - was; float h = saturate(dot(r, g) / max(dot(g, g), 1e-4)); float2 q = r - g * h; float e = dot(q, q);
        if (e < best) { best = e; s = (i - 1 + h) / 12.0; cross_ = g.x * r.y - g.y * r.x; }
        was = p;
    }
    float w = half_ * (leaf > 0.5 ? pow(saturate(sin(3.14159 * (0.06 + 0.94 * pow(s, 0.8)))), 0.8) : lerp(1.25, 0.75, s)) * (1.0 - 0.35 * d5.y), dist = sqrt(best), cover = saturate(w - dist + 0.5) * saturate(w * 1.6); if (cover <= 0.0) return 0;
    if (d4.w > 0.0) { float3 sp; if (SurfaceAt(px, sp)) cover *= smoothstep(-0.06, 0.0, ClipOf(sp).w - lerp(d4.w, d4.z, s * d5.x)); }
    float n = saturate((Noise4(float2(s * 0.5 + d5.z * 0.31, d5.z * 0.7)).r - 0.28) / 0.44), left = n + 0.1 - d5.w * 1.2; if (left < 0.0 || cover <= 0.0) return 0;
    float across = sign(cross_) * dist / max(w, 0.5), l = leaf > 0.5 ? 0.80 + 0.20 * across - 0.30 * exp(-across * across / 0.02) : 0.55 + 0.45 * sqrt(saturate(1.0 - across * across)) - 0.2 * across;
    float eat = d5.y * 1.3 - (1.0 - s) * 0.85 - 0.2 * n, dead = smoothstep(-0.02, 0.12, eat), burn = exp(-eat * eat / 0.004) * step(0.01, d5.y) * smoothstep(1.0, 0.85, d5.y);
    float3 col = lerp(lerp(float3(0.10, 0.24, 0.07), float3(0.30, 0.50, 0.16), 0.35 + 0.5 * s), float3(0.085, 0.060, 0.075), dead) * l * LilyLight(px) + tint * burn * 0.5; col = lerp(col, Luma(col) * float3(0.62, 0.72, 0.66), 0.45 * back) * (1.0 - 0.42 * back);
    return float4(col, 1.0) * (cover * a);
}

// row 0: -, alpha, how hard it drinks, seconds   3: its middle, how open   4: along the gashes, how far they reach   5: from one to the next, seed
float4 Gash(float2 px, float a, float drink, float age, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float3 p, local; if (WBody.w <= 0.0 || !SurfaceAt(px, p)) return 0;
    float3 r = p - d3.xyz; float reach = d4.w; if (dot(r, r) > reach * reach * 4.0) return 0;
    float on = smoothstep(0.075, 0.035, BodyDist(p, local)); if (on <= 0.0) return 0;
    float along = dot(r, d4.xyz) / reach, y = dot(r, d5.xyz) / reach + 0.10 * along * along, light = 0.0, dark = 0.0, soft = 2.0 * length(p - WEye.xyz) / (CamR.w * Screen.y) / reach;
    float rag = Noise4(float2(along * 0.35 + d5.w, y * 0.2)).g - 0.5, torn = Noise4(float2(along * 1.6 + d5.w, y * 1.3)).r - 0.5;
    [loop] for (int i = -1; i <= 1; i++)
    {
        float x = along * (1.0 + 0.30 * abs(i)) + 0.22 * i, w = 0.105 * d3.w * pow(saturate(1.0 - x * x), 1.3) * (1.0 + 0.25 * drink) * (i == 0 ? 1.25 : 0.8), e = abs(y - i * 0.46 + rag * 0.22) - w + torn * 0.10 * saturate(w / 0.05);
        if (w < 0.004) continue;
        dark = max(dark, smoothstep(soft, -soft - 0.01, e)); float thin = saturate(w / 0.05); light += thin * (0.75 * exp(-pow(e / (0.013 + soft), 2.0)) + (0.10 + 0.24 * drink) * exp(-abs(e) / (e < 0.0 ? 0.012 : 0.06)));
    }
    // embers crawl in it
    float crawl = 0.22 + 1.15 * smoothstep(0.42, 0.66, Noise4(float2(along * 0.9 - age * 0.06, y * 0.9 + d5.w)).r);
    // the flesh round it loses its colour
    float pale = exp(-(along * along + y * y) * 0.9) * 0.55 * d3.w; float3 seen = Scene(px, 0.0), drained = lerp(seen, Luma(seen).xxx * 0.62, 1.0);
    float k = saturate(max(dark * 0.97, pale)) * on; float3 col = lerp(drained, tint * 0.02, dark) * k + tint * light * crawl * (0.50 + 0.80 * drink) * on * d3.w;
    return float4(col, k) * a;
}

float4 PSLily(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; float4 a = Row(i.inst, 0), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5); float3 tint = Lin(Row(i.inst, 2).rgb); int style = int(a.x + 0.5);
    if (Misc.y < 0.5) return 0;
    if (style == 1) return Lily(px, a.y, a.z, a.w, true, tint, d3, d4, d5);
    if (style == 2) return Blade(px, a.y, a.z, a.w, tint, d3, d4, d5);
    if (WEye.w < 0.5) return 0;
    if (style == 0) return Lily(px, a.y, a.z, a.w, false, tint, d3, d4, d5);
    return Gash(px, a.y, a.z, a.w, tint, d3, d4, d5);
}
