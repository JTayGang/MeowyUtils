// ================================================================ Stone.hlsl
// Joined after Shatter.hlsl. Petrification: the character's own surface, hair, tail and clothes with it, turned to granite, and the ground round their feet.
// What the game drew stays underneath, so every fold and buckle survives as carving.

// value noise shows its lattice as little squares: two of them, turned against each other and the axes, do not
float Soft(float3 p)
{
    float3 a = float3(dot(p, float3(0.36, 0.48, -0.80)), dot(p, float3(-0.80, 0.60, 0.00)), dot(p, float3(0.48, 0.64, 0.60)));
    float3 b = float3(dot(p, float3(0.67, -0.33, 0.67)), dot(p, float3(0.67, 0.67, -0.33)), dot(p, float3(-0.33, 0.67, 0.67))) * 1.19 + 5.7;
    return saturate((Noise3(a) + Noise3(b) - 1.0) * 0.72 + 0.5);
}
float SoftFbm(float3 p) { return Soft(p) * 0.55 + Soft(p * 2.13 + 7.1) * 0.29 + Soft(p * 4.37 + 3.3) * 0.16; }

// the way a surface faces, at two widths: the game's flat triangles and a depth image smaller than the screen would both show as facets
float3 StoneNormal(float2 px, float3 p, float wide)
{
    float2 step_ = max(1.5, 1.5 * Screen.xy / max(WDepth.xy, 1.0)) * wide;
    float3 a, b, c, d;
    bool ha = SurfaceAt(px + float2(step_.x, 0), a), hb = SurfaceAt(px - float2(step_.x, 0), b), hc = SurfaceAt(px + float2(0, step_.y), c), hd = SurfaceAt(px - float2(0, step_.y), d);
    float la = ha ? length(a - p) : 1e3, lb = hb ? length(b - p) : 1e3, lc = hc ? length(c - p) : 1e3, ld = hd ? length(d - p) : 1e3;
    // both sides where the surface runs on, the nearer alone at an edge
    float3 dx = max(la, lb) < 2.5 * min(la, lb) ? a - b : la < lb ? a - p : p - b, dy = max(lc, ld) < 2.5 * min(lc, ld) ? c - d : lc < ld ? c - p : p - d;
    float3 n = cross(dy, dx); float l = length(n);
    n = l > 1e-12 ? n / l : float3(0, 1, 0);
    return dot(n, WEye.xyz - p) < 0.0 ? -n : n;
}

// how far from the body, and from what hangs off it; which part is nearest (its capsule, or 100 and up), and the place as that part has it, so the grain moves with it
float StoneDist(float3 p, float margin, int first, int count, out float3 local, out int which, out float below)
{
    below = 0.0; float best = 1e5; local = p; which = -1;
    int own = int(WFwd.w); float thick = WBody.w / 1.7;
    [loop] for (int i = 0; i < own + 1 + count; i++)
    {
        float4 a, b; float more = margin;
        if (i < own) { a = Caps[i * 2]; b = Caps[i * 2 + 1]; }
        else if (i == own) { a = Caps[0]; b = Caps[1]; a.w = 0.185 * thick; b.w = 0.180 * thick; more = 0.0; }     // the hair on the head itself, a hat, horns
        else { int row = first + (i - own - 1) * 2; a = Fl(row); b = Fl(row + 1); more = 0.0; }
        float3 pa = p - a.xyz, ba = b.xyz - a.xyz;
        float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5)), d = length(pa - ba * h) - lerp(a.w, b.w, h) - more;
        // the body's own part wins where both have it: its grain and its stone are the ones that count
        float rank = i < own ? d : max(d, -0.004) + 0.006;
        if (rank >= best) continue;
        below = i < own ? 0.0 : (a.y + ba.y * h - p.y) / max(lerp(a.w, b.w, h), 1e-3);
        best = rank; which = i < own ? i : 100 + i - own;
        float3 ax = normalize(ba + float3(0, 1e-4, 0)), u = normalize(cross(ax, WFwd.xyz + float3(0, 0.31, 0.013))), v = cross(ax, u);
        int part = i == own ? 0 : i;
        local = float3(dot(pa, u), dot(pa, v), dot(pa, ax)) + float3(float(part) * 3.17, float(part) * 1.31, float(part) * 2.23);
    }
    return best;
}

// row 0: -, alpha, front, crumble. 2: tint. 3: margin, crust radius, reach up the arms, how grey. 4: what hangs off them in FleshData, how many
float4 PSStone(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 a = Row(i.inst, 0), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4);
    float3 tint = Lin(Row(i.inst, 2).rgb) * 1.9, p;
    float alpha = a.y, front = a.z, crumble = a.w, crustR = d3.y, arms = d3.z;
    if (Misc.y < 0.5 || WEye.w < 0.5 || WBody.w <= 0.0 || !SurfaceAt(px, p)) return 0;
    float3 root = WBody.xyz;
    float tall = WBody.w, above = p.y - root.y, flat_ = length(p.xz - root.xz);
    if (length(p - root - float3(0, tall * 0.5, 0)) > tall * 1.5) return 0;
    float3 local; int which; float below;
    float d = StoneDist(p, d3.x, int(d4.x), int(d4.y), local, which, below);
    // floor that lies within reach of a wide tail or a hem faces up from beneath it, which none of its own surface does
    if (which >= 100 && below > 0.25 && above < 0.12 * tall && StoneNormal(px, p, 2.6).y > 0.88) d = 1.0;
    bool ground = above < 0.05 && above > -0.45 && flat_ < crustR * 1.45;
    bool body = d < 0.035 && (above >= 0.022 || (above >= 0.004 && (which >= 100 || StoneNormal(px, p, 2.6).y < 0.80)));      // down to the soles, but not the floor by them
    if (!ground && !body) return 0;
    float3 q = body ? local : float3(p.x, p.y * 0.2, p.z);

    // how far the stone has come: up from the feet, and along the arms from the hands
    float ragged = (SoftFbm(q * 8.0) - 0.5) * 0.26, grown, band;
    if (body)
    {
        int part = which >= 5 && which < 17 ? (which - 5) % 6 : -1;      // 0 upper arm, 1 forearm, 2 hand
        [branch] if (part >= 0 && part < 3)
        {
            int c = which - part; float3 hand = Caps[(c + 1) * 2 + 1].xyz, elbow = Caps[(c + 1) * 2].xyz;
            float along = part == 2 ? -length(p - hand) : part == 1 ? length(p - hand) : length(elbow - hand) + length(p - elbow);
            float reach = arms + ragged * 0.25;
            grown = smoothstep(reach + 0.012, reach - 0.012, along) * step(0.005, arms);
            band = exp(-pow((along - reach) / 0.022, 2.0)) * step(0.005, arms);
        }
        else
        {
            float high = above / tall + ragged;
            grown = smoothstep(front + 0.012, front - 0.012, high);
            band = exp(-pow((high - front) / 0.032, 2.0)) * step(0.01, front);
        }
    }
    else
    {
        float R = crustR * (0.62 + 0.75 * SoftFbm(float3(p.xz * 4.2, 3.0)));
        grown = smoothstep(R, R - 0.03, flat_);
        band = exp(-pow((flat_ - R) / 0.03, 2.0)) * 0.6;
    }
    if (max(grown, band) < 0.02) return 0;

    float3 v = Voronoi3(q * (body ? 7.5 : 5.0) + (float3(Soft(q * 13.0), Soft(q * 13.0 + 31.0), Soft(q * 13.0 + 57.0)) - 0.5) * 0.55);
    // as the curse lifts the shell breaks off plate by plate
    if (v.z < crumble * 1.15) return 0;

    float3 scene = Scene(px, 0.0), key = KeyWorld(), view = normalize(WEye.xyz - p);
    float lum = Luma(scene);
    float3 n = normalize(StoneNormal(px, p, 1.0) + StoneNormal(px, p, 2.6) * 1.3 + 1e-4);

    // grain finer than a pixel only shimmers: let it fade into the base tone with distance
    float pixel = length(p - WEye.xyz) * 2.0 / (CamR.w * Screen.y);
    float fine = saturate(0.0075 / pixel - 0.7), coarse = saturate(0.016 / pixel - 0.6);

    // granite is crystals grown into each other: each its own shade, pale feldspar, clear grey quartz, black mica
    float3 wander = (float3(Soft(q * 60.0), Soft(q * 60.0 + 19.0), Soft(q * 60.0 + 43.0)) - 0.5);
    float3 big = Voronoi3(q * 46.0 + wander * 0.9), small_ = Voronoi3(q * 118.0 + wander * 1.7 + 9.0);
    float fb = SoftFbm(q * 4.5 + 2.0), rust = Soft(q * 17.0 + 11.0);
    float3 stone = lerp(float3(0.205, 0.208, 0.212), float3(0.400, 0.382, 0.350), smoothstep(0.25, 0.75, fb));
    float inside = smoothstep(0.02, 0.22, big.y), core = smoothstep(0.02, 0.26, small_.y);
    stone *= 1.0 + (big.z - 0.5) * 0.42 * inside * coarse + (small_.z - 0.5) * 0.34 * core * fine;
    stone = lerp(stone, float3(0.60, 0.575, 0.535), smoothstep(0.80, 0.90, big.z) * inside * coarse * 0.50);
    stone = lerp(stone, float3(0.062, 0.058, 0.058), smoothstep(0.84, 0.90, small_.z) * core * fine * 0.72);
    stone = lerp(stone, float3(0.29, 0.215, 0.145), smoothstep(0.55, 0.88, rust) * smoothstep(0.62, 0.35, fb) * 0.45);   // iron staining
    // dark clothes make no black stone, but a dark night does: the light is judged from the picture round about
    float about = (Luma(Scene(px, 6.0)) + Luma(Scene(px + float2(0.16, 0) * Screen.y, 6.0)) + Luma(Scene(px - float2(0.16, 0) * Screen.y, 6.0))) / 3.0;
    float shade = clamp(pow(max(lum, 0.0), 0.40) * 1.45, 0.34, 1.30) * lerp(0.22, 1.0, smoothstep(0.0, 0.32, sqrt(max(about, 0.0))));
    stone *= tint * shade;

    // worn, pitted relief bends the light; the slope of the noise itself, so it has no steps
    const float E = 0.35;
    float3 r = q * 30.0; float h0 = Soft(r);
    float3 slope = float3(Soft(r + float3(E, 0, 0)), Soft(r + float3(0, E, 0)), Soft(r + float3(0, 0, E))) - h0;
    float3 nb = normalize(n - slope * 1.15 * coarse + (float3(big.z, small_.z, big.x) - 0.5) * 0.10 * fine);
    float ndl = saturate(dot(nb, key) * 0.66 + 0.34), gloss = saturate(dot(reflect(-view, nb), key));
    stone *= 0.45 + 1.02 * ndl;
    stone *= 0.86 + 0.28 * lerp(0.5, h0, coarse);
    stone += pow(gloss, 18.0) * 0.09 * shade;
    stone += step(0.86, small_.z) * core * fine * pow(gloss, 6.0) * 0.28;       // mica catches the light

    // fissures: a dark split with a pale lip on the lit side
    float open_ = smoothstep(0.34, 0.62, Soft(q * 5.0 + 23.0));
    float wall = 1.0 - smoothstep(0.015, 0.085, v.y);
    stone *= 1.0 - 0.80 * wall * open_;
    stone += smoothstep(0.075, 0.12, v.y) * smoothstep(0.24, 0.13, v.y) * open_ * 0.09 * ndl * shade;
    stone *= 0.92 + 0.16 * v.z;                    // each plate its own tone
    if (!body) stone *= 0.70;

    // the advancing edge blooms chalky, crusted like salt
    float3 chalk = float3(0.62, 0.60, 0.54) * (0.30 + 0.80 * shade) * (body ? 0.80 + 0.35 * h0 : 0.55);
    stone = lerp(stone, chalk, saturate(band * (0.35 + 1.1 * smoothstep(0.35, 0.7, rust))) * (1.0 - crumble));
    float cover = max(grown, saturate(band * 1.6 - 0.35) * 0.9);
    if (body) cover *= smoothstep(0.035, 0.008, d);
    else cover *= smoothstep(crustR * 1.45, crustR, flat_) * (0.86 - 0.30 * smoothstep(0.3, 1.0, flat_ / max(crustR, 0.01)));
    float k = saturate(cover) * alpha;
    return float4(lerp(stone, Luma(stone).xxx, d3.w) * k, k);
}
