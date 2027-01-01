// ================================================================ Curse.hlsl
// Doom's last seconds on the glass: a wolf's skull that rises out of the blood in the middle of the sigil, opens its jaws, and swallows the one who looks at it.

// A wolf's skull, y up, its snout toward the eye (+z), some 2.1 long. jaw: how far it hangs open, radians. stuff: 0 bone, 1 a tooth, 2 the throat
// A row of pointed cheek teeth along a line from a (at the back) to b: every one its own height. up: 1 they point up, -1 down
float Fangs(float3 p, float3 a, float3 b, float n, float high, float up)
{
    float3 ab = b - a; float h = clamp(dot(p - a, ab) / dot(ab, ab), 0.0, 1.0), id = clamp(floor(h * n), 0.0, n - 1.0), own = frac(sin(id * 12.99 + up) * 43.7);
    float3 at = a + ab * ((id + 0.5) / n); float tall = high * (1.15 - 0.55 * id / n) * (0.80 + 0.35 * own), half_ = 0.5 * length(ab) / n;
    float3 q = p - at; float y = q.y * up / tall, z = dot(q, normalize(ab)), x = length(q - float3(0, q.y, 0) - normalize(ab) * z);
    float w = half_ * 1.05 * (1.0 - saturate(y)) + 0.004;                                            // a blade: broad along the jaw, thin across it
    return max(length(float2(max(abs(z) - w * 0.72, 0.0), max(x - w * 0.34, 0.0))) - w * 0.16, max(q.y * up - tall, -q.y * up - 0.06)) * 0.62;
}

float SkullSdf(float3 p, float jaw, out float stuff)
{
    float3 m = float3(abs(p.x), p.yz);
    float d = Ball(m - float3(0.0, 0.22, -0.52), float3(0.335, 0.30, 0.47));                                // braincase
    d = Melt(d, Ball(m - float3(0.0, 0.26, -0.04), float3(0.29, 0.20, 0.36)), 0.10);                       // forehead
    d = Melt(d, Rod(m, float3(0.0, 0.44, -0.18), float3(0.0, 0.46, -0.92), 0.030, 0.045), 0.10);           // the crest along the top
    d = Melt(d, Rod(m, float3(0.085, 0.14, 0.12), float3(0.045, -0.015, 0.98), 0.155, 0.075), 0.06);       // the long bridge of the nose
    d = Melt(d, Rod(m, float3(0.185, -0.08, 0.16), float3(0.085, -0.13, 0.96), 0.130, 0.088), 0.06);       // the jaw above the teeth
    d = Melt(d, Ball(m - float3(0.125, -0.10, 0.84), float3(0.066, 0.13, 0.13)), 0.05);                    // the root of the fang, swelling in the side
    d = -Melt(-d, Ball(m - float3(0.260, 0.035, 0.56), float3(0.075, 0.095, 0.26)), 0.06);                 // and the hollow behind it
    d = Melt(d, Rod(m, float3(0.155, 0.345, 0.06), float3(0.325, 0.270, 0.035), 0.070, 0.026), 0.05);      // the brow's spur over the eye
    d = -Melt(-d, Ball(m - float3(0.315, 0.125, 0.145), float3(0.145, 0.135, 0.190)), 0.030);              // the eye, set aslant
    d = -Melt(-d, Ball(m - float3(0.43, 0.14, -0.26), float3(0.150, 0.26, 0.24)), 0.05);                   // the temple
    d = Melt(d, Rod(m, float3(0.250, -0.075, 0.25), float3(0.505, -0.060, -0.04), 0.075, 0.056), 0.04);    // the arch of the cheek
    d = Melt(d, Rod(m, float3(0.505, -0.060, -0.04), float3(0.475, -0.005, -0.42), 0.056, 0.045), 0.04);
    d = Melt(d, Rod(m, float3(0.475, -0.005, -0.42), float3(0.290, 0.03, -0.62), 0.045, 0.060), 0.04);
    d = -Melt(-d, Ball(m - float3(0.0, -0.035, 1.07), float3(0.082, 0.072, 0.17)), 0.018);                 // the nose, open to the bone
    d = min(d, max(abs(p.x) - 0.006, length((p - float3(0.0, -0.06, 0.88)).yz) - 0.07));                   // with its thin wall
    stuff = 0.0;
    float t = Rod(m, float3(0.125, -0.19, 0.885), float3(0.148, -0.34, 0.930), 0.050, 0.037);              // fang: down, forward, and hooked back
    t = Melt(t, Rod(m, float3(0.148, -0.34, 0.930), float3(0.145, -0.50, 0.895), 0.036, 0.006), 0.02);
    t = min(t, Rod(m, float3(0.026, -0.19, 1.030), float3(0.027, -0.275, 1.045), 0.022, 0.010)); t = min(t, Rod(m, float3(0.073, -0.19, 1.005), float3(0.077, -0.295, 1.022), 0.025, 0.010));
    t = min(t, Fangs(m, float3(0.265, -0.175, 0.08), float3(0.145, -0.195, 0.80), 6.0, 0.145, -1.0));
    if (t < d) { d = t; stuff = 1.0; }
    // the lower jaw, on its hinge below the ear
    float c = cos(jaw), s = sin(jaw); float3 h = m - float3(0.0, -0.10, -0.36); h.yz = float2(c * h.y + s * h.z, c * h.z - s * h.y); float3 j = h + float3(0.0, -0.10, -0.36);
    float e = Rod(j, float3(0.365, -0.14, -0.34), float3(0.285, -0.44, 0.06), 0.060, 0.082);
    e = Melt(e, Rod(j, float3(0.285, -0.44, 0.06), float3(0.085, -0.405, 0.90), 0.084, 0.066), 0.05);
    e = Melt(e, Rod(j, float3(0.060, -0.410, 0.92), float3(0.0, -0.420, 0.78), 0.062, 0.055), 0.05);       // where its halves meet
    e = Melt(e, Rod(j, float3(0.340, -0.30, -0.14), float3(0.350, 0.05, -0.22), 0.055, 0.030), 0.06);      // the blade that rises inside the cheek
    t = Rod(j, float3(0.100, -0.385, 0.945), float3(0.122, -0.24, 0.995), 0.044, 0.031); t = Melt(t, Rod(j, float3(0.122, -0.24, 0.995), float3(0.112, -0.115, 0.965), 0.030, 0.006), 0.02);
    t = min(t, Rod(j, float3(0.030, -0.375, 0.985), float3(0.031, -0.300, 1.005), 0.022, 0.011));
    t = min(t, Fangs(j, float3(0.250, -0.375, 0.10), float3(0.105, -0.350, 0.84), 6.0, 0.125, 1.0));
    if (min(e, t) < d) { stuff = t < e ? 1.0 : 0.0; d = min(e, t); }
    t = Ball(m - float3(0.0, -0.30 - 0.16 * jaw, -0.10), float3(0.27, 0.16 + 0.26 * jaw, 0.20)); if (t < d) { d = t; stuff = 2.0; }
    return d;
}

// row 0: -, alpha, how much of it is there, how dark it is round the eye   3: centre px, px to a unit, seed   4: jaw (radians), how it burns, how far it has cracked, how near it is: it shuts out the light as it comes, and is gone at 1   5: yaw, pitch, roll
float4 PSCurse(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; if (Misc.y < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5);
    float seed = d3.w, t0 = Misc.x; float2 u = (px - d3.xy) / d3.z; u.y = -u.y;
    float4 outp = 0;

    // the dark: smoke that closes from the edges, with the fire behind it showing at its hem
    float2 v = (px - Screen.xy * 0.5) * Screen.w; float rim = length(v * float2(0.62, 1.0));
    float4 smoke = Noise4(v * 0.55 + float2(seed, -t0 * 0.035)), fine = Noise4(v * 1.45 - float2(t0 * 0.03, seed));
    float in_ = rim + (smoke.r - 0.5) * 0.55 + (fine.g - 0.5) * 0.20, edge = lerp(1.15, -0.85, a.w), dark = a.w > 0.002 ? smoothstep(edge, edge + 0.42, in_) * 0.94 : 0.0;
    float hem = dark * (1.0 - dark) * 4.0 * smoothstep(0.42, 0.70, fine.r + 0.25 * smoke.b);
    outp = float4(Hot(0.30 + 0.25 * fine.g, c.rgb, c.a) * hem * 0.045 * saturate(a.w * 3.0), dark);

    if (a.z > 0.002 && dot(u, u) < 2.6)
    {
        // a stain of shadow behind it, so it reads on snow as well as at night
        float stain = smoothstep(1.55, 0.55, length(u * float2(1.10, 0.92)) + (smoke.g - 0.5) * 0.5) * 0.62 * smoothstep(0.0, 0.5, a.z); outp = outp * (1.0 - stain) + float4(0, 0, 0, stain);
        float3 ro = float3(0, 0, 5.0), rd = normalize(float3(u, -5.0));
        float sy = sin(d5.x), cy = cos(d5.x), sp = sin(d5.y), cp = cos(d5.y), sr = sin(d5.z), cr = cos(d5.z);
        #define TURN(q) q.xy = float2(cr * q.x + sr * q.y, cr * q.y - sr * q.x); q.yz = float2(cp * q.y + sp * q.z, cp * q.z - sp * q.y); q.xz = float2(cy * q.x - sy * q.z, cy * q.z + sy * q.x);
        TURN(ro) TURN(rd)
        float b = dot(ro, rd), disc = b * b - dot(ro, ro) + 2.40, pixel = 1.0 / d3.z;
        if (disc > 0.0)
        {
            disc = sqrt(disc); float t = -b - disc, end = -b + disc, near = 1e5, at = t, w, w2;
            [loop] for (int k = 0; k < 84; k++)
            {
                float e = SkullSdf(ro + rd * t, d4.x, w); if (e < near) { near = e; at = t; }
                if (e < pixel * 0.25) break;
                t += max(e * 0.78, pixel * 0.5); if (t > end) break;
            }
            float cover = saturate(1.2 - near / pixel), flame = 0.82 + 0.36 * Noise4(float2(t0 * 0.35, seed)).r, lit = 1.0 - smoothstep(0.70, 1.0, d4.w), solid = cover;
            if (cover > 0.0)
            {
                float3 p = ro + rd * at; SkullSdf(p, d4.x, w); float h = max(0.0035, pixel);
                float3 n = 0;
                [loop] for (int q = 0; q < 4; q++) { float3 g = q == 0 ? float3(1, -1, -1) : q == 1 ? float3(-1, -1, 1) : q == 2 ? float3(-1, 1, -1) : float3(1, 1, 1); n += g * SkullSdf(p + g * h, d4.x, w2); }
                n = normalize(n);
                float ao = 1.0, f = 1.0;
                [loop] for (int o = 1; o <= 4; o++) { ao -= saturate(0.05 * o - SkullSdf(p + n * 0.05 * o, d4.x, w2)) * 4.4 * f; f *= 0.65; }
                ao = saturate(ao);
                float fb = Fbm3(p * 5.0 + seed), gr = Fbm3(p * 17.0 + seed * 3.0), pore = Fbm3(p * 52.0 + seed);
                if (w < 1.5)       // old bone is not smooth: pitted, and grained along the snout
                {
                    float3 k1 = float3(22.0, 22.0, 9.0), g1; float e1 = 0.012, n0 = Fbm3(p * k1 + seed) + 0.35 * pore;
                    g1 = float3(Fbm3((p + float3(e1, 0, 0)) * k1 + seed) + 0.35 * Fbm3((p + float3(e1, 0, 0)) * 52.0 + seed), Fbm3((p + float3(0, e1, 0)) * k1 + seed) + 0.35 * Fbm3((p + float3(0, e1, 0)) * 52.0 + seed),
                                Fbm3((p + float3(0, 0, e1)) * k1 + seed) + 0.35 * Fbm3((p + float3(0, 0, e1)) * 52.0 + seed)) - n0;
                    n = normalize(n - (g1 - n * dot(g1, n)) * (w > 0.5 ? 0.35 : 1.15));
                }
                // it gathers out of the blood from the jaw up, and is ember where it is still coming
                float left = a.z * 1.75 - fb * 0.85 - 0.33 * (p.y + 1.0) * 0.5 - 0.20; cover *= smoothstep(0.0, 0.03, left); float raw = exp(-max(left, 0.0) * 9.0) * (1.0 - smoothstep(0.92, 1.0, a.z));
                float3 alb = lerp(float3(0.50, 0.435, 0.335), float3(0.235, 0.175, 0.118), smoothstep(0.34, 0.74, fb)) * (0.50 + 0.9 * gr) * (1.0 - 0.28 * smoothstep(0.54, 0.74, pore)) * lerp(0.30, 1.0, smoothstep(0.25, 0.95, ao));
                float blood = smoothstep(0.64, 0.72, Fbm3(float3(p.x * 13.0, p.y * 2.0 + 0.5 * gr, p.z * 3.0) + seed * 2.0) + 0.06 * p.y);          // runs down from the crown
                alb = lerp(alb, lerp(float3(0.16, 0.008, 0.006), Lin(c.rgb) * 0.13, c.a), blood * 0.85); if (w > 0.5) alb = w > 1.5 ? 0.004 : lerp(float3(0.46, 0.39, 0.27), float3(0.13, 0.060, 0.030), saturate(1.1 * gr + 0.25 * fb)) * (0.35 + 0.65 * ao);
                float3 hol = float3(abs(p.x), p.yz); float pit = min(length((hol - float3(0.300, 0.120, 0.090)) / float3(0.150, 0.140, 0.190)), length((hol - float3(0.0, -0.035, 0.94)) / float3(0.085, 0.075, 0.17)));
                alb *= smoothstep(0.55, 1.10, pit); ao *= lerp(0.10, 1.0, smoothstep(0.60, 1.15, pit));       // sockets and nose are black inside
                float3 key = normalize(float3(0.35, -0.75, 0.62)), top = normalize(float3(-0.45, 0.70, 0.55)); TURN(key) TURN(top)
                float flick = 0.82 + 0.36 * Noise4(float2(t0 * 0.35, seed)).r; float3 fire = Hot(0.62, c.rgb, c.a), red = Hot(0.34, c.rgb, c.a);
                float3 col = alb * ao * (fire * saturate(dot(n, key) * 0.8 + 0.2) * 0.85 * flick + lerp(float3(0.50, 0.52, 0.60), Luma(red).xxx, 0.3) * saturate(dot(n, top)) * 0.62 + 0.022);
                float3 refl = reflect(rd, n); col += (fire * pow(saturate(dot(refl, key)), 24.0) + 0.5 * pow(saturate(dot(refl, top)), 30.0)) * ao * (0.06 + 0.45 * blood) * (w > 1.5 ? 0.0 : 1.0);
                col += red * pow(1.0 - saturate(-dot(n, rd)), 3.0) * 0.22 * ao;
                col *= 1.0 - 0.90 * smoothstep(0.0, 0.62, d4.w); cover *= 1.0 - smoothstep(0.70, 1.0, d4.w);
                // and through the cracks as it gives way
                float3 cp3 = p + (gr - 0.5) * 0.16; float crack = max(1.0 - smoothstep(0.0, 0.011, abs(Noise3(cp3 * 4.2 + seed) - 0.5)), 0.7 - 0.7 * smoothstep(0.0, 0.013, abs(Noise3(cp3 * 8.5 - seed) - 0.5))) * smoothstep(0.7, 1.1, pit); if (w < 0.5) col += Hot(0.60, c.rgb, c.a) * crack * d4.z * (1.0 - 0.6 * d4.w) * (0.35 + 0.65 * gr) * 1.3;
                col += Hot(0.55, c.rgb, c.a) * raw * 1.1;
                outp = outp * (1.0 - cover) + float4(col, 1.0) * cover;
            }
            // an ember in each socket, seen wherever no bone stands before it
            [loop] for (int g = -1; g <= 1; g += 2)
            {
                float3 er = float3(0.285 * g, 0.135, 0.120) - ro; float te = dot(er, rd), es = length(er - rd * te), seen = lerp(1.0, smoothstep(-0.07, 0.01, at - te), solid);
                float wisp = 0.7 + 0.6 * Noise4(u * 0.9 + float2(0.0, t0 * 0.22 + g)).g;
                outp.rgb += Hot(0.36 + 0.60 * exp(-es * 30.0), c.rgb, c.a) * (exp(-es * es * 2200.0) * 2.4 + exp(-es * 24.0) * 0.42 * wisp) * seen * d4.y * flame * lit;
            }
        }
    }
    return outp * a.y;
}
