// ================================================================ hotbar icons, covered (FxBatch.Slot)
// Row 0: style, alpha, how far gone, heat. 2: tint, w 1 if there is one. 3: the icon's corner, its side in pixels, a lot 0..1.

// the icon itself, out of the game's picture; u runs -1..1 over it
float3 SlotIcon(float4 d3, float2 u, float lod)
{
    if (Misc.y < 0.5) return 0.05;
    return Scene(d3.xy + (clamp(u, -0.93, 0.93) * 0.5 + 0.5) * d3.z, lod);
}

float4 SlotSealed(float2 u, float box, float foot, float k, float heat, float4 c, float4 d3)
{
    float seed = d3.w, t = Misc.x, r = length(u), n = Noise4(u * 0.20 + seed * 5.0).r, coal = Noise4(u * 0.12 + float2(seed, -t * 0.03)).g;
    // burnt black from the middle out, with a live edge
    float f = k * 1.55 - 0.55 * n - 0.50 * r, burnt = smoothstep(0.0, 0.16, f), rim = exp(-f * f * 160.0) * (1.0 - smoothstep(0.85, 1.0, k));
    float3 col = lerp(SlotIcon(d3, u, 0.0), float3(0.013, 0.006, 0.006) * (0.6 + n) + SlotIcon(d3, u, 1.0) * 0.025, burnt);
    // the seal is drawn round as it burns in
    float way = frac(atan2(u.x, -u.y) / 6.2831853 + seed), pen = smoothstep(0.30, 0.92, k), drawn = smoothstep(0.0, 0.05, pen * 1.06 - way);
    float ring = abs(r - 0.81) - 0.022, inner = abs(r - 0.60) - 0.006;
    float spoke = abs(frac(way * 12.0) - 0.5) / 12.0 * 6.2831853 * r, tick = r > 0.62 && r < 0.79 ? spoke - 0.012 : 1.0;
    float rune = RuneDist(Rot(u, 0.05 * sin(t * 0.8 + seed * 40.0)) / 0.52, seed) * 0.52 - 0.020;
    float d = min(min(ring, inner), tick), mark = smoothstep(0.55, 1.0, k);
    float aa = foot * 0.9, line_ = smoothstep(aa, -aa * 0.3, d) * drawn, big = smoothstep(aa + 0.030, 0.0, rune) * mark;
    float glow = exp(-max(d, 0.0) * 13.0) * drawn * 0.5 + exp(-max(rune, 0.0) * 9.0) * mark;
    float breath = 0.82 + 0.18 * sin(t * 1.7 + seed * 30.0), hot = 0.40 + 0.20 * coal + 0.22 * saturate(heat);
    float inside = smoothstep(foot, -foot, box);
    col += (Hot(hot, c.rgb, c.a) * line_ * 0.75 + Hot(hot + 0.14, c.rgb, c.a) * big * 1.1 + Hot(0.34, c.rgb, c.a) * glow * 0.20) * breath * (0.75 + 0.5 * saturate(heat));
    col += Hot(0.62, c.rgb, c.a) * rim * 0.9;
    float4 o = float4(col, 1.0) * inside * smoothstep(0.0, 0.10, k);
    // and it lights what is round it a little
    o.rgb += Hot(0.34, c.rgb, c.a) * exp(-max(box, 0.0) * 9.0) * (1.0 - inside) * saturate(0.56 - box) * k * (0.10 + 0.22 * saturate(heat)) * breath;
    return o;
}

float SlotRime(float2 u, float seed) { float4 a = Noise4(u * 0.30 + seed * 3.0), b = Noise4(u * 0.85 + seed * 9.0); return a.r * 0.55 + b.r * 0.30 + a.b * 0.35; }

float4 SlotFrozen(float2 u, float box, float foot, float k, float4 c, float4 d3)
{
    float seed = d3.w, n = Noise4(u * 0.22 + seed * 4.0).r, edge = max(abs(u.x), abs(u.y));
    // a lump of ice a little larger than the icon, uneven round the edge, with icicles under it once it has set
    float body = box - (0.03 + 0.13 * n) * k, hang = smoothstep(0.55, 1.0, k);
    [loop] for (int i = 0; i < 5; i++)
    {
        float h = Hash(float2(i, floor(seed * 997.0))), len = (0.16 + 0.34 * h) * hang, x = -0.78 + 0.39 * i + 0.16 * (h - 0.5), y = (u.y - 0.92) / max(len, 0.001);
        if (y > -0.5 && y < 1.0) body = min(body, abs(u.x - x + 0.02 * n) - 0.105 * (1.0 - max(y, 0.0)) * hang);
    }
    float cover = smoothstep(foot, -foot, body);
    // it creeps in from the rim
    float front = k * 1.75 - 0.85 * saturate(1.0 - edge) - 0.60 * n, set = smoothstep(0.0, 0.22, front);
    if (cover * set <= 0.002) return 0;
    const float e = 0.05;
    float h0 = SlotRime(u, seed), hx = SlotRime(u + float2(e, 0.0), seed) - h0, hy = SlotRime(u + float2(0.0, e), seed) - h0;
    float bevel = smoothstep(-0.26, 0.0, body);
    float3 nrm = normalize(float3(-hx * 4.5 + u.x * bevel * 1.1, -hy * 4.5 + u.y * bevel * 1.1, 1.0)), L = normalize(float3(-0.45, -0.70, 0.60));
    float diff = saturate(dot(nrm, L)), spec = pow(saturate(dot(nrm, normalize(L + float3(0.0, 0.0, 1.0)))), 40.0);
    // what is left to see of the icon: bent, blurred and nearly colourless
    float3 under_ = SlotIcon(d3, u + nrm.xy * 0.26, 1.2) * 0.6 + SlotIcon(d3, u + nrm.xy * 0.26 + 0.12, 2.2) * 0.4;
    under_ = lerp(under_, Luma(under_).xxx, 0.55) * float3(0.62, 0.82, 1.0) + float3(0.02, 0.04, 0.06);
    float3 v = Voronoi3(float3(u * 1.15 + (n - 0.5) * 0.5, seed * 31.0));
    float crack = 1.0 - smoothstep(0.010, 0.030 + foot, v.y);
    float3 ice = lerp(float3(0.13, 0.24, 0.36), float3(0.56, 0.70, 0.82), saturate(h0 * 1.15 - 0.30 + 0.35 * bevel)) * (0.45 + 0.75 * diff);
    if (c.a > 0.5) ice *= lerp(1.0.xxx, Lin(c.rgb) * 1.7, 0.55);
    float3 col = lerp(under_, ice, saturate(0.40 + 0.32 * h0 + 0.35 * bevel));
    col = lerp(col, float3(0.62, 0.76, 0.88), crack * 0.45) + spec * 0.40;
    // a slow glint wanders over it
    float glint = smoothstep(0.90, 1.0, sin((u.x + u.y * 0.6) * 1.6 - Misc.x * 0.55 + seed * 6.28)); col += glint * 0.10 * h0;
    col += float3(0.45, 0.60, 0.72) * exp(-front * front * 90.0) * (1.0 - smoothstep(0.8, 1.0, k)) * 0.4;
    return float4(col, 1.0) * cover * set;
}

// one vine of Infirmity's tattoo across the icon, with its thorns; x along it
float ThornDist(float2 p, float seed, float grown)
{
    float tip = -1.25 + 2.5 * grown, along = saturate((tip - p.x) / 0.45);
    float y = p.y - 0.20 * sin(p.x * 2.7 + seed * 6.28), w = 0.088 * sqrt(along) * (1.0 - 0.30 * p.x * p.x);
    float d = max(abs(y) - w, p.x - tip);
    float cell = floor(p.x / 0.40 + 0.5), lx = p.x - cell * 0.40, side = frac(cell * 0.5) < 0.25 ? 1.0 : -1.0, up = y * side;
    float high = 0.30 * along * (0.75 + 0.5 * Hash(float2(cell + 7.0, seed * 91.0)));
    float spike = max(abs(lx - 0.45 * up) - 0.085 * (1.0 - up / max(high, 0.01)), max(-up, up - high));
    return min(d, max(spike, p.x - tip));
}

// healing that the curse has: the icon withers from its rim inward, grey and dark, and two thorned vines close over it. heat: it has just been tried, and its light is drunk
float4 SlotWithered(float2 u, float box, float foot, float k, float heat, float4 c, float4 d3)
{
    float seed = d3.w, t = Misc.x, r = length(u), n = Noise4(u * 0.20 + seed * 5.0).r, edge = max(abs(u.x), abs(u.y));
    float3 blight = c.a > 0.5 ? Lin(c.rgb) : float3(0.39, 0.047, 1.0);
    float f = k * 1.9 - 0.65 * n - 0.90 * saturate(1.0 - edge), dead = smoothstep(0.0, 0.25, f), rim = exp(-f * f * 110.0) * (1.0 - smoothstep(0.85, 1.0, k));
    float3 was = SlotIcon(d3, u * (1.0 - 0.05 * k), 0.8 * k), husk = Luma(was) * lerp(float3(0.20, 0.17, 0.19), float3(0.11, 0.09, 0.13), n) + 0.004;
    float3 col = lerp(was, husk, dead);
    // what little light it had left
    float eaten = saturate(heat); col += float3(0.30, 0.85, 0.16) * (eaten * eaten * 0.55) * saturate(1.0 - r * lerp(2.2, 1.0, eaten)) * dead;
    float grown = smoothstep(0.25, 1.0, k), sway = 0.05 * sin(t * 0.7 + seed * 30.0), lean = (seed - 0.5) * 0.5;
    float d = ThornDist(Rot(u, 0.80 + lean + sway), seed, grown), far = ThornDist(Rot(u, 2.36 + lean - sway), frac(seed * 7.3), smoothstep(0.1, 1.0, grown));
    float beat = 0.75 + 0.25 * sin(t * 1.5 + seed * 40.0);
    [unroll] for (int i = 0; i < 2; i++)
    {
        float v = i == 0 ? far : d; if (grown <= 0.0) break;
        col *= 1.0 - 0.55 * exp(-max(v, 0.0) * 11.0);
        col += blight * exp(-max(v, 0.0) * 9.0) * (0.10 * beat + 0.75 * eaten);
        float ink = smoothstep(foot, -foot, v), lip = smoothstep(0.045 + foot, 0.0, abs(v + 0.020));
        col = lerp(col, float3(0.010, 0.005, 0.016) + blight * (lip * (0.34 * beat + 0.9 * eaten) + 0.10 * eaten), ink);
    }
    col += blight * rim * 0.5;
    return float4(col, 1.0) * smoothstep(foot, -foot, box) * smoothstep(0.0, 0.10, k);
}

float4 PSSlot(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3);
    float2 u = (px - d3.xy) / d3.z * 2.0 - 1.0, q = abs(u) - 0.82;
    float foot = 1.4 / d3.z, box = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - 0.16;
    float4 o = a.x < 0.5 ? SlotSealed(u, box, foot, a.z, a.w, c, d3) : a.x < 1.5 ? SlotFrozen(u, box, foot, a.z, c, d3) : SlotWithered(u, box, foot, a.z, a.w, c, d3);
    return o * a.y;
}
