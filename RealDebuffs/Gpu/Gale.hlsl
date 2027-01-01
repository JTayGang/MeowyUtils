// ================================================================ Gale.hlsl
// Windburn: a storm of Garuda's. By style (row 0 x): 0 the cyclone round the character, 1 a crescent of cutting wind, with the line it leaves on what it went through, 2 a feather,
// 3 the wind streaming past the border of the glass, 4 a cut in the glass.

// wind is only seen by what light falls on it: it is dimmer where the picture is
float GaleLight(float2 px) { return clamp(0.20 + 1.35 * sqrt(max(Luma(Scene(px, 7.0)), 0.0)), 0.26, 1.15); }
float3 GaleTint(float3 tint, float white) { return lerp(tint, 0.25 + 0.75 * max(tint, 0.85), white); }

// row 0: -, alpha, gust, turns so far   3: foot, radius there   4: lean x z (a yalm up), height, seed
float4 Cyclone(float2 px, float a, float gust, float turns, float3 tint, float4 d3, float4 d4)
{
    float3 rd = RayDir(px), sp; float far = SurfaceAt(px, sp) ? length(sp - WEye.xyz) : 1e4;
    // leaning over is a shear, which leaves cones cones
    float3 o = WEye.xyz - d3.xyz, d = rd; o.xz -= d4.xy * o.y; d.xz -= d4.xy * d.y;
    const float Flare = 0.23; float H = d4.z, light = 0.0; float2 push = 0;
    [loop] for (int k = 0; k < 4; k++)
    {
        float r0 = d3.w * (0.70 + 0.26 * k), R = r0 + Flare * o.y, A = d.x * d.x + d.z * d.z - Flare * Flare * d.y * d.y, B = o.x * d.x + o.z * d.z - Flare * d.y * R, C = o.x * o.x + o.z * o.z - R * R, D = B * B - A * C;
        if (D <= 0.0 || abs(A) < 1e-5) continue;
        D = sqrt(D);
        [loop] for (int s = 0; s < 2; s++)
        {
            float t = (-B + (s == 0 ? -D : D)) / A; if (t < 0.1) continue;
            float3 p = o + d * t; float r = r0 + Flare * p.y; if (p.y < 0.0 || p.y > H || r <= 0.0) continue;
            float hid = saturate((far - t) / 0.22 + 0.25); if (hid <= 0.0) continue;
            // round it whole numbers of the noise, so that it closes; the streaks climb as they go round
            float ang = atan2(p.z, p.x) / 6.2831853, run = turns * (1.30 - 0.17 * k), v = p.y * 0.21 + d4.w + k * 0.37;
            float broad = Noise4(float2(ang * 2.0 - run, v * 0.8 - ang)).r, fine = Noise4(float2(ang - run * 0.62, v * 3.1 - ang * 2.0)).g;
            float hair = Noise4(float2(ang * 2.0 - run * 1.1, v * 7.5 - ang * 4.0)).r;
            // gusts, and only in them the fine lines that show which way it goes
            float gusts = smoothstep(0.47, 0.70, broad), streak = gusts * (0.03 + 0.75 * smoothstep(0.55, 0.76, fine) + 1.25 * smoothstep(0.55, 0.72, hair)) + 0.30 * smoothstep(0.66, 0.80, fine);
            float3 n = normalize(float3(p.x, -Flare * r, p.z)); float face = abs(dot(n, rd)), graze = min(1.0 / max(face, 0.05), 2.4) * smoothstep(0.02, 0.42, face);      // denser toward its sides, but with no edge to it
            float shown = smoothstep(0.0, 0.30, p.y) * smoothstep(H, H * 0.40, p.y) * smoothstep(0.5, 1.6, t) * hid * (dot(n.xz, rd.xz) < 0.0 ? 0.42 : 1.0);
            float one = streak * graze * shown; light += one * (0.40 - 0.05 * k);
            push += float2(-p.z * CamR.x + p.x * CamR.z, 0.25 * r) / max(r, 0.1) * (one * 3.2);
        }
    }
    light = 0.72 * (1.0 - exp(-light * (0.40 + 0.75 * gust) * 0.80)); float k_ = saturate(light * 5.0) * a;
    if (k_ < 0.003) return 0;
    // the air bends what is behind it, not whoever stands in front of that
    push = clamp(push, -7.0, 7.0) * Screen.y / 1080.0; float3 there; if (SurfaceAt(px + push, there) && length(there - WEye.xyz) < far * 0.94) push = 0;
    float3 behind = Scene(px + push, 0.0), wind = GaleTint(tint, 0.12 + 0.62 * light) * GaleLight(px);
    return float4((behind * (1.0 - 0.40 * light) + wind * light * 0.80) * k_, k_);
}

// where the view meets the plane through c with the axes x and y; false: it does not, or something stands before it
bool GalePlane(float2 px, float3 c, float3 x, float3 y, out float2 q, out float vis, out float pixel)
{
    float3 n = cross(x, y), rd = RayDir(px), sp; float down = dot(n, rd), t = dot(n, c - WEye.xyz) / (abs(down) < 1e-4 ? 1e-4 : down);
    float3 p = WEye.xyz + rd * t - c; q = float2(dot(p, x), dot(p, y)); pixel = t * 2.0 / (CamR.w * Screen.y); vis = 0.0;
    if (t < 0.15) return false;
    vis = SurfaceAt(px, sp) ? saturate((length(sp - WEye.xyz) - t) / 0.05 + 0.6) : 1.0;
    return vis > 0.0;
}

// row 0: -, alpha, seconds since it was let go, half its span   3: where its middle is, how bright   4: the way it goes, seconds since it went through the character (below 0: not yet)   5: along it, seed
float4 Crescent(float2 px, float a, float age, float span, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float2 q; float vis, pixel; float3 col = 0; float cover = 0.0, lit = GaleLight(px);
    if (d3.w > 0.004 && GalePlane(px, d3.xyz, d5.xyz, d4.xyz, q, vis, pixel))
    {
        float x = q.x / span, taper = saturate(1.0 - x * x), back = -0.55 * span * x * x - q.y;      // how far behind its edge
        float wide = 0.02 + 0.34 * span * taper * taper, soft = max(pixel * 1.2, 0.004);
        float inside = max(back, 0.0), front = smoothstep(-soft, soft, back), edge = front * exp(-min(inside / max(0.030 * taper + soft, 1e-3), 60.0)), body = front * exp(-min(inside * 2.6 / wide, 60.0));
        // torn air trailing off it
        float torn = smoothstep(0.42, 0.75, Noise4(float2(x * 1.3 + d5.w, q.y * 0.10 - age * 0.9)).g) * smoothstep(0.0, 0.1, back) * exp(-min(inside / (1.5 * wide + 0.05), 60.0));
        float k = sqrt(taper) * vis * d3.w; edge *= k; body *= k; torn *= k * taper;
        col += (GaleTint(tint, 1.0) * edge * 1.9 + GaleTint(tint, 0.35) * (body * 0.62 + torn * 0.55)) * lerp(0.55, 1.0, lit); cover = saturate(edge * 0.8 + body * 0.35 + torn * 0.15);
    }
    // the line it leaves on whom it went through
    float3 p, local;
    if (d4.w >= 0.0 && d4.w < 1.6 && SurfaceAt(px, p) && WBody.w > 0.0 && length(p - WBody.xyz) < WBody.w * 1.6)
    {
        float off = dot(p - d3.xyz, cross(d5.xyz, d4.xyz)); float cut = exp(-off * off / 0.00012), glow = exp(-off * off / 0.0022);
        if (glow > 0.01 && p.y > WBody.y + 0.05)
        {
            float on = smoothstep(0.075, 0.035, BodyDist(p, local)), along = dot(p - d3.xyz, d5.xyz), ragged = smoothstep(0.20, 0.55, Noise4(float2(along * 0.9 + d5.w, 0.3)).r + 0.75 * exp(-d4.w * 2.2));
            float left = exp(-d4.w * 2.4) * smoothstep(1.6, 1.1, d4.w) * on * ragged;
            col += (GaleTint(tint, 0.9) * cut * 1.7 + tint * glow * 0.45) * left * lerp(0.6, 1.0, lit); cover = max(cover, cut * left * 0.6);
        }
    }
    return float4(col, cover) * a;
}

// row 0: -, alpha, half its length, how much it glows   3: its middle, seed   4: from quill to tip   5: across
float4 Feather(float2 px, float a, float half_, float glow, float3 tint, float4 d3, float4 d4, float4 d5)
{
    float2 q; float vis, pixel; if (!GalePlane(px, d3.xyz, d4.xyz, d5.xyz, q, vis, pixel)) return 0;
    float x = q.x / half_, soft = pixel / half_; float bend = 0.10 * (1.0 - x * x), y = q.y / half_ - bend, side = abs(y);
    if (abs(x) > 1.05 || side > 0.4) return 0;
    // the vane: bare quill, broad above it, drawn to a point; one side narrower than the other, and split here and there
    float u = saturate((x + 0.62) / 1.62), vane = 0.27 * pow(saturate(u * 7.0), 0.6) * pow(saturate(1.0 - u), 0.55) * (y < 0.0 ? 0.72 : 1.0);
    float barb = x - side * 1.25, tear = Hash(float2(floor(barb * 9.0), d3.w + (y < 0.0 ? 3.0 : 0.0))), gap = frac(barb * 9.0);
    vane *= 1.0 - 0.42 * step(0.70, tear) * smoothstep(0.35, 0.0, abs(gap - 0.5)) - 0.05 * Hash(float2(floor(barb * 60.0), d3.w));
    float in_ = smoothstep(soft, -soft, side - vane) * step(-0.62, x), quill = smoothstep(soft + 0.012, 0.004, side) * smoothstep(1.0, 0.8, abs(x)); float cover = max(in_, quill) * vis * a;
    if (cover < 0.004) return 0;
    float lines = 0.5 + 0.5 * sin(barb * 190.0), show = saturate(0.020 / max(soft, 1e-4) - 0.6);
    float3 n = normalize(cross(d4.xyz, d5.xyz) + d5.xyz * (y * 1.6)); float l = 0.62 + 0.38 * abs(dot(n, KeyWorld()));
    float3 col = lerp(float3(0.80, 0.86, 0.82), tint * 0.55, smoothstep(0.35, 1.0, u) * 0.85) * l * (1.0 - 0.20 * lines * show) * GaleLight(px);
    col = lerp(col, col * 1.25 + 0.05, quill) + GaleTint(tint, 0.4) * glow * (0.35 + 0.65 * quill);
    return float4(col * cover, cover);
}

// row 0: -, alpha, gust, turns   3: seed, blow 0..1
float4 Stream(float2 px, float a, float gust, float turns, float3 tint, float4 d3)
{
    float2 q = (px - Screen.xy * 0.5) / (Screen.xy * 0.5); float e = length(q) * 0.86, rim = smoothstep(0.66 - 0.08 * d3.y, 1.12, e + 0.16 * (Noise4(q * 0.35 + d3.x).g - 0.5));
    if (rim <= 0.0) return 0;
    float ang = atan2(q.y, q.x) / 6.2831853, v = e * 0.62 + d3.x;
    float broad = Noise4(float2(ang - turns * 0.42, v * 0.9 + ang)).r, fine = Noise4(float2(ang - turns * 0.60, v * 5.0 + ang * 2.0)).g, hair = Noise4(float2(ang * 2.0 - turns * 0.95, v * 17.0 + ang * 5.0)).r;
    float gusts = smoothstep(0.46, 0.68, broad), streak = gusts * (0.45 * smoothstep(0.56, 0.78, fine) + 1.05 * smoothstep(0.56, 0.72, hair)) + 0.16 * smoothstep(0.64, 0.78, hair);
    float light = saturate(streak * rim * (0.34 + 0.45 * gust + 0.40 * d3.y)) * 0.38; float3 col = GaleTint(tint, 0.35 + 0.5 * light) * light * GaleLight(px);
    return float4(col, light * 0.30) * a;
}

// row 0: -, alpha, seconds since, half its width in pixels   3: from, to (pixels)   4: seed
float4 GlassCut(float2 px, float a, float age, float half_, float3 tint, float4 d3, float4 d4)
{
    float2 way = d3.zw - d3.xy; float len = length(way); way /= max(len, 1.0); float2 n = float2(-way.y, way.x), r = px - d3.xy;
    float x = dot(r, way) / len; if (x <= 0.0 || x >= 1.0) return 0;
    // drawn across in an instant, it gapes, and closes from its ends
    float shut = smoothstep(0.10, 0.75, age), y = dot(r, n) + len * 0.10 * (4.0 * x * (1.0 - x)), come = smoothstep(0.0, 0.03, age / 0.07 - x);
    float open_ = half_ * pow(saturate(4.0 * x * (1.0 - x) - shut * 0.9), 1.3) * (1.0 - 0.75 * shut), s = abs(y) - open_, fade = come * (1.0 - smoothstep(0.35, 0.80, age));
    if (s > half_ * 7.0 || fade <= 0.0) return 0;
    float unit = Screen.y / 1080.0, in_ = smoothstep(0.8 * unit, -0.8 * unit, s) * step(0.3, open_), lip = exp(-pow(s / (1.5 * unit), 2.0)) * saturate(open_ / (0.8 * unit)), halo = exp(-max(s, 0.0) / (7.0 * unit)) * saturate(open_ / unit);
    float3 slid = Scene(px + way * (half_ * 2.6 * (1.0 - shut)), 0.0) * 1.12; float lit = lerp(0.55, 1.0, GaleLight(px));
    float3 col = slid * in_ * 0.9 + (GaleTint(tint, 0.95) * lip * 1.3 + tint * halo * 0.28) * lit;
    return float4(col, max(in_ * 0.9, lip * 0.6)) * (fade * a);
}

float4 PSGale(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; float4 a = Row(i.inst, 0), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5); float3 tint = Lin(Row(i.inst, 2).rgb); int style = int(a.x + 0.5);
    if (Misc.y < 0.5) return 0;
    if (style == 3) return Stream(px, a.y, a.z, a.w, tint, d3);
    if (style == 4) return GlassCut(px, a.y, a.z, a.w, tint, d3, d4);
    if (WEye.w < 0.5) return 0;
    if (style == 0) return Cyclone(px, a.y, a.z, a.w, tint, d3, d4);
    if (style == 1) return Crescent(px, a.y, a.z, a.w, tint, d3, d4, d5);
    return Feather(px, a.y, a.z, a.w, tint, d3, d4, d5);
}
