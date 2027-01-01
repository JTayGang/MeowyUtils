// ================================================================ Slime.hlsl
// Poison's slime (packed by FxBatch.Gel and FxBatch.Ooze): clear, heavy, and all of it one body wherever it touches.
//   PSGel   in the world: rods and flat pools melted into one solid, met by the ray, looked into as far as whatever is stuck in it
//   PSOoze  on the glass: a film that creeps in from the edges, melted together with the drips and blobs on it
// Their pieces are in FleshData (Tentacle.hlsl's Fl), two float4 each.

// what light is left after some way through it, and the colour it glows with
float3 GelBody(float4 tint) { return Lin(tint.rgb); }
float3 GelLeft(float3 body, float path) { float3 c = body / max(Max3(body), 0.04); return exp(-(0.35 + 3.4 * (1.0 - c)) * path); }

// ---------------------------------------------------------------- in the world

// the solid's distance from p, of the pieces marked in `near`; rods that carry the same number are one string of them
float GelDist(float3 p, uint2 near, int first, float blend, float seed, uniform bool tar, float4 sheet)
{
    float all = 1e3, one = 1e3, was = -1.0;
    [loop] for (int half_ = 0; half_ < 2; half_++)
    {
        uint bits = half_ == 0 ? near.x : near.y;
        [loop] while (bits != 0u)
        {
            uint at = firstbitlow(bits); bits &= bits - 1u;
            int row = first + 2 * (half_ * 32 + int(at));
            float4 a = Fl(row), b = Fl(row + 1);
            float chain = floor(a.w * 0.25), e = b.w < 0.0 ? Ball(p - a.xyz, float3(b.x, b.y, b.x)) : Rod(p, a.xyz, b.xyz, a.w - 4.0 * chain, b.w);
            if (chain == was) one = Melt(one, e, 0.055);
            else { all = Melt(all, one, blend); one = e; was = chain; }
        }
    }
    all = Melt(all, one, blend);
    // tar is one with the sheet it stands in, and far too stiff to quiver
    if (tar) return sheet.z > 0.0 ? Melt(all, (p.y - TarTop(sheet, p.xz)) * 0.9, blend) : all;
    // it is never quite still
    float t = Misc.x;
    return all + 0.0045 * (sin(p.x * 17.0 + t * 1.7 + seed) * sin(p.z * 15.0 - t * 1.3) + 0.7 * sin(p.y * 21.0 - t * 2.1 + seed * 2.0));
}

// gas caught in it, rising: how much of a rim the ray sees, and the spark in it
float2 GelBubbles(float3 p, float3 rd, float path, float seed)
{
    float2 o = 0;
    [loop] for (int layer = 0; layer < 3; layer++)
    {
        float deep = 0.022 + 0.055 * layer; if (deep > path) break;
        float3 q = (p + rd * deep) / 0.075 + float3(seed, -Misc.x * 0.22, layer * 7.0), cell = floor(q), h = H33(cell);
        if (h.x < 0.55) continue;
        float r = 0.07 + 0.17 * h.y * h.y; float3 to = cell + 0.28 + 0.44 * H33(cell + 5.0) - q;
        float off = length(cross(to, rd)) / r;
        o.x += smoothstep(1.0, 0.86, off) * smoothstep(0.45, 0.92, off) * (1.0 - 0.28 * layer);
        o.y += smoothstep(0.30, 0.10, length(cross(to + r * float3(-0.3, 0.5, -0.2), rd)) / r) * (1.0 - 0.3 * layer);
    }
    return saturate(o);
}

// tar: Sludge's; d4 is then the first row of the sheet it stands in (Tar.hlsl), its third number 0 where there is none
float4 GelPixel(VA i, uniform bool tar)
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5 || WEye.w < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), sheet = tar ? Row(i.inst, 4) : 0.0;
    int first = int(d3.x), count = int(d3.y); float blend = d3.z, seed = a.w;
    float3 rd = RayDir(px), ro = WEye.xyz, sp;
    float limit = 60.0; if (SurfaceAt(px, sp)) limit = length(sp - ro) + 0.004;

    // only the pieces this ray comes near
    uint2 near = 0; float t = 1e4, end = 0.0;
    [loop] for (int k = 0; k < count; k++)
    {
        float4 pa = Fl(first + 2 * k), pb = Fl(first + 2 * k + 1); float3 mid; float r;
        if (pb.w < 0.0) { mid = pa.xyz; r = pb.x; }
        else { mid = (pa.xyz + pb.xyz) * 0.5; r = length(pb.xyz - pa.xyz) * 0.5 + max(pa.w - 4.0 * floor(pa.w * 0.25), pb.w); }
        r += blend + 0.01;
        float3 oc = ro - mid; float b0 = dot(oc, rd), disc = b0 * b0 - dot(oc, oc) + r * r;
        if (disc <= 0.0) continue;
        disc = sqrt(disc);
        // a pool is flat: the slab it lies in as well
        float in_ = -b0 - disc, out_ = -b0 + disc;
        if (pb.w < 0.0) { float up = pa.y + pb.y + blend * 0.5 + 0.01, lift = abs(rd.y) > 1e-4 ? rd.y : 1e-4, s = (up - ro.y) / lift; if (lift < 0.0) in_ = max(in_, s); else out_ = min(out_, s); }
        if (out_ <= in_ || out_ < 0.1 || in_ > limit) continue;
        if (k < 32) near.x |= 1u << uint(k); else near.y |= 1u << uint(k - 32);
        t = min(t, in_); end = max(end, out_);
    }
    if (end <= 0.0) return 0;
    t = max(t, 0.12); end = min(end, limit);
    if (t >= end) return 0;

    float cone = 2.0 / (CamR.w * Screen.y), closest = 1e5, tc = t, d = 0.0; bool hit = false;
    [loop] for (int s0 = 0; s0 < 64; s0++)
    {
        d = GelDist(ro + rd * t, near, first, blend, seed, tar, sheet);
        float w = d / (cone * t);
        if (w < closest) { closest = w; tc = t; }
        if (w < 0.4) { hit = true; break; }
        t += max(d * 0.80, cone * t * 0.4);
        if (t > end) break;
    }
    float cover = hit ? 1.0 : saturate(1.0 - closest) * 0.9;
    if (cover < 0.02) return 0;
    t = tc;
    float3 p = ro + rd * t, n = 0; float eps = max(0.004, cone * t * 1.3);
    [loop] for (int j = 0; j < 4; j++)
    {
        float3 v = j == 0 ? float3(1, -1, -1) : j == 1 ? float3(-1, -1, 1) : j == 2 ? float3(-1, 1, -1) : float3(1, 1, 1);
        n += v * GelDist(p + v * eps, near, first, blend, seed, tar, sheet);
    }
    n = normalize(n);
    // how much of it lies between here and what is in or behind it
    float path = 0.0, at = 0.0, step_ = 0.012;
    [loop] for (int m = 0; m < 10; m++)
    {
        float room = limit - t - at; if (room <= 0.0) break;
        float go = min(step_, room);
        if (GelDist(p + rd * (at + go * 0.5), near, first, blend, seed, tar, sheet) < 0.002) path += go;
        else if (path > 0.02 && at > 0.25) break;
        at += step_; step_ *= 1.42;
    }
    path = max(path, 0.004);
    if (tar)
    {
        // where it is the sheet itself it must look as the sheet does, or its bounds would show
        float stirred = 0.35;
        if (sheet.z > 0.0) { float4 g = TarSmooth((p.xz - sheet.xy) / sheet.z); float is = smoothstep(0.05, 0.0, p.y - TarTop(sheet, p.xz)) * smoothstep(0.1, 0.5, g.y); path = max(path, (g.x - g.w) * is); stirred = lerp(stirred, saturate(g.z), is); seed = lerp(seed, Row(i.inst, 5).x, is); }
        return float4(TarSkin(p, n, -rd, px, path, stirred, c, seed), 1.0) * cover * smoothstep(0.0, 0.010, path + 0.004) * a.y * smoothstep(0.15, 0.7, t);
    }

    // the picture through it, bent as far as it is deep, and never of something that stands before it
    float ndv = saturate(dot(n, -rd)), across = PxPerYalm(t);
    float2 bend = -OnScreen(n) * across * min(path, 0.35) * 0.42, from = clamp(px + bend, 1.0, Screen.xy - 1.0); float3 sq;
    if (SurfaceAt(from, sq) && dot(sq - ro, CamF.xyz) < dot(p - ro, CamF.xyz) - 0.02) from = px;
    float3 behind = Scene(from, min(0.4 + path * 7.0, 4.0));

    float3 body = GelBody(c), amb = Ambient(px), key = KeyWorld(), left = GelLeft(body, path * 6.5);
    float lum = Luma(amb), day = saturate(lum * 2.2), thick = 1.0 - exp(-path * 7.5);
    float3 light = lerp(amb, lum.xxx, 0.4) * (1.05 + 0.45 * n.y) + lum * 1.5 * saturate(dot(n, key) * 0.6 + 0.4);
    // light gets into it: it glows where it is thin, and darkens toward the heart
    float murk = Fbm3(p * 6.0 + float3(seed, -Misc.x * 0.10, seed * 2.0));
    float3 glow = body * light * lerp(1.45, 0.62, saturate(path * 2.6)) * (0.72 + 0.56 * murk);
    float3 col = lerp(behind * left, glow, thick * 0.66);
    col += body * light * 0.75 * pow(saturate(dot(rd, key) * 0.5 + 0.5), 3.0) * exp(-path * 5.0) * thick;
    col += body * 0.012 * (1.0 + 1.2 * murk) * thick;                                    // and a little of its own by night
    float2 gas = GelBubbles(p, rd, path, seed) * smoothstep(9.0, 3.5, t);
    col = lerp(col, col * 0.62, gas.x * 0.5) + (body * 0.6 + 0.4) * (light * 0.55 * gas.x * 0.45 + (lum + 0.02) * gas.y * 1.3);
    // a wet skin, with small ripples in what it mirrors
    float3 nn = normalize(n + 0.10 * (float3(Noise3(p * 24.0 + seed), Noise3(p * 24.0 + 31.0), Noise3(p * 24.0 + 57.0)) - 0.5));
    float fres = 0.035 + 0.965 * pow(1.0 - ndv, 4.6);
    col = lerp(col, Mirror(p, reflect(rd, nn)), fres * 0.80);
    col += WaterGlint(nn, -rd, key, (lerp(amb, lum.xxx, 0.5) * 1.6 + 0.03) * (0.4 + 0.6 * day), 0.35);
    // its edge on the ground is a rounded lip, not a cut
    cover *= smoothstep(0.0, 0.012, path + 0.006 * ndv);
    return float4(col, 1.0) * cover * a.y * smoothstep(0.15, 0.7, t);
}
float4 PSGel(VA i) : SV_Target { return GelPixel(i, false); }
float4 PSPitch(VA i) : SV_Target { return GelPixel(i, true); }

// ---------------------------------------------------------------- on the glass

float OozeDist(float2 px, float4 d0, float4 d3, float4 d4)
{
    float unit = d4.y, blend = d4.x, close = d0.z, seed = d0.w, age = d3.w; int first = int(d0.x);
    float2 u = px / unit, size = Screen.xy / unit;
    // how far in it has come along each edge: heavy above and in the corners, a low swell below
    float2 q = abs(px * Screen.zw - 0.5) * 2.0; float corner = q.x * q.x * q.x * q.y * q.y;
    float slow = age * 0.055, ty = Noise3(float3(u.x / 205.0, slow, seed)) * 0.72 + Noise3(float3(u.x / 70.0, slow * 1.7, seed + 9.0)) * 0.28;
    float by = Noise3(float3(u.x / 260.0, slow, seed + 21.0)), lx = Noise3(float3(u.y / 190.0, slow, seed + 33.0)), rx = Noise3(float3(u.y / 190.0, slow, seed + 47.0));
    float edge = 78.0 * corner;
    float d = u.y - (9.0 + 56.0 * ty + edge) * close;
    d = Melt(d, u.x - (4.0 + 44.0 * lx + edge) * close, 60.0); d = Melt(d, size.x - u.x - (4.0 + 44.0 * rx + edge) * close, 60.0);
    d = Melt(d, size.y - u.y - (2.0 + 34.0 * by + edge * 0.7) * close, 60.0) * unit;
    [loop] for (int word = 0; word < 3; word++)
    {
        uint bits = uint(word == 0 ? d3.x : word == 1 ? d3.y : d3.z);
        [loop] while (bits != 0u)
        {
            uint at = firstbitlow(bits); bits &= bits - 1u;
            int row = first + 2 * (word * 24 + int(at)); float4 a = Fl(row), b = Fl(row + 1);
            float2 pa = px - a.xy, ba = b.xy - a.xy; float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-3));
            d = Melt(d, length(pa - ba * h) - lerp(a.z, b.z, h * h * (3.0 - 2.0 * h)), blend);
        }
    }
    return d;
}

float4 PSOoze(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    if (Misc.y < 0.5) return 0;
    float4 d0 = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4);
    float unit = d4.y, d = OozeDist(px, d0, d3, d4), aa = max(unit, 0.75), e = 1.5 * unit;
    if (d > aa) return 0;
    float2 g = float2(OozeDist(px + float2(e, 0), d0, d3, d4), OozeDist(px + float2(0, e), d0, d3, d4)) - d; g /= e;
    float gl = length(g); g *= min(1.0, 1.0 / max(gl, 1e-3));
    // a rounded lip, and behind it a surface that still rolls
    float x = saturate(-d / (34.0 * unit)), side = 1.0 - x, high = sqrt(saturate(1.0 - side * side)), seed = d0.w, age = d3.w;
    float2 u = px / unit; float3 roll = float3(u / 95.0 + float2(0, -age * 0.05), age * 0.07 + seed);
    float r0 = Noise3(roll); float2 swell = float2(Noise3(roll + float3(0.12, 0, 0)), Noise3(roll + float3(0, 0.12, 0))) - r0;
    float3 n = normalize(float3(g * side * 0.98 - swell * 1.5 * x, max(high, 0.16)));
    float path = high * (0.5 + 0.55 * r0) * (0.7 + 0.5 * smoothstep(0.0, 130.0 * unit, -d));

    float3 body = GelBody(c), behind = Scene(clamp(px - n.xy * 58.0 * unit * (0.35 + 0.65 * high), 1.0, Screen.xy - 1.0), 0.6 + 2.6 * high), amb = Ambient(px);
    float lum = Luma(amb); float3 light = lerp(amb, lum.xxx, 0.4) * 1.25 + 0.012, key = normalize(float3(KeyDir.xy, max(KeyDir.z, 0.35)));
    [branch] if (d4.z > 0.5) { float shut = saturate(0.5 - d / aa) * d0.y; return float4(TarGlass(behind, path, n, light, key, lum, c) * shut, shut); }
    float murk = Fbm3(float3(u / 85.0 + float2(0, -age * 0.03), age * 0.05 + seed));
    float3 col = lerp(behind * GelLeft(body, path * 0.95), body * light * (0.55 + 0.75 * saturate(dot(n, key))) * (0.70 + 0.60 * murk), 0.22 + 0.40 * path);
    // light gathers at the side away from the key, and the lip turns dark on the other
    float slope = length(n.xy), away = saturate(dot(n.xy / max(slope, 1e-3), -normalize(key.xy + 1e-4)));
    col += (behind * 0.55 + light * 0.5) * body * 1.7 * pow(away, 2.0) * smoothstep(0.25, 0.75, slope);
    col *= 1.0 - 0.42 * smoothstep(0.55, 0.98, slope) * (1.0 - 0.7 * away);
    // gas, creeping up
    [loop] for (int layer = 0; layer < 2; layer++)
    {
        float cs = layer == 0 ? 64.0 : 27.0; float2 q = u / cs + float2(seed, age * (layer == 0 ? 0.10 : 0.16)), cell = floor(q);
        float h1 = Hash(cell + seed + layer * 13.0), h2 = Hash(cell * 1.7 + 3.0), h3 = Hash(cell * 2.3 + 11.0);
        if (h1 < 0.72) continue;
        float r = 0.07 + 0.15 * h2; float2 to = q - cell - 0.28 - 0.44 * float2(h2, h3); float off = length(to) / r, in_ = smoothstep(0.35, 0.8, x);
        col = lerp(col, col * 0.68, smoothstep(1.05, 0.9, off) * smoothstep(0.55, 0.95, off) * in_);
        col += (light * 0.9 + 0.01) * (body * 0.5 + 0.5) * smoothstep(0.42, 0.12, length(to / r + float2(0.38, 0.42))) * in_;
    }
    float3 hv = normalize(key + float3(0, 0, 1)); float bright = lum * 2.2 + 0.05;
    col += bright * (pow(saturate(dot(n, hv)), 150.0) * 2.0 + pow(saturate(dot(n, normalize(float3(0.55, -0.25, 0.78)))), 60.0) * 0.30);
    col = lerp(col, Env(reflect(float3(0, 0, -1), n)) * (0.25 + lum * 1.4), 0.03 + 0.42 * pow(1.0 - saturate(n.z), 4.0));
    float cover = saturate(0.5 - d / aa) * d0.y;
    return float4(col * cover, cover);
}
