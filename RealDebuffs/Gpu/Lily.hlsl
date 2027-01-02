// ================================================================ Lily.hlsl
// Infirmity: healing that comes up as lilies and withers. By style (row 0 x): 0 a lily in the world, 1 a lily on the glass, 2 a stem or a leaf (either), 3 the tattoo on the skin that drinks them.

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

// ---- the marks: a tattoo of thorns, which burns violet ----

// A blade of ink, bent from a toward b to c: pointed at both ends and fullest a third of the way along. wide: half its width there. Returns how far p is from it (below 0: within); t: how far along, 0..1
float Thorn(float2 p, float2 a, float2 b, float2 c, float wide, out float t)
{
    float2 u = b - a, v = a - 2.0 * b + c, w = a - p; t = 0.0; float best = 1e5;
    // the nearest of five places along it, then closer by Newton's way
    [unroll] for (int i = 0; i < 5; i++) { float x = i * 0.25; float2 e = w + x * (2.0 * u + x * v); float d = dot(e, e); if (d < best) { best = d; t = x; } }
    [unroll] for (int j = 0; j < 3; j++) { float2 e = w + t * (2.0 * u + t * v), g = 2.0 * (u + t * v); t = saturate(t - dot(e, g) / max(dot(g, g) + 2.0 * max(dot(e, v), 0.0), 1e-6)); }
    return length(w + t * (2.0 * u + t * v)) - wide * 2.6 * sqrt(t) * (1.0 - t);
}

// The tattoo on breast and back, one half of it (the other is its mirror image): root and bend, tip, half width, when it is drawn
static const int Blades = 9;
static const float4 BladeA[Blades] = {
    // the flower of healing, hung head down: its middle petal, a side petal that curls up, the stem, and what falls from it
    float4(0.000, 0.040, 0.000, -0.010), float4(0.004, 0.046, 0.040, -0.030), float4(0.000, 0.052, 0.000, 0.100), float4(0.000, -0.150, 0.000, -0.130),
    // the sweep over the shoulder with its thorn, and the claw that closes round the flower
    float4(0.014, 0.066, 0.070, 0.170), float4(0.088, 0.122, 0.118, 0.140), float4(0.060, 0.082, 0.190, 0.020),
    // down the spine, and out along the ribs
    float4(0.000, -0.180, 0.000, -0.235), float4(0.014, -0.235, 0.050, -0.150) };
static const float4 BladeB[Blades] = {
    float4(0.000, -0.080, 0.0115, 0.02), float4(0.084, -0.018, 0.0085, 0.04), float4(0.000, 0.160, 0.0050, 0.00), float4(0.000, -0.102, 0.0050, 0.10),
    float4(0.215, 0.090, 0.0125, 0.05), float4(0.132, 0.185, 0.0055, 0.13), float4(0.040, -0.135, 0.0110, 0.09),
    float4(0.000, -0.335, 0.0065, 0.16), float4(0.165, -0.170, 0.0095, 0.17) };

// One thing that is drawn: e how far from its strokes (below 0: within), met when `front` has come past `at`. ink: the dark of it, a little wider than its light; light: what burns in it; halo: the little that it throws on the skin; fresh: it has only just been drawn
void Stroke(float e, float at, float front, float soft, float drink, inout float ink, inout float light, inout float halo)
{
    float there = smoothstep(at, at + 0.05, front), fresh = there * exp(-max(front - at - 0.05, 0.0) * 9.0); if (there <= 0.0) return;
    ink = max(ink, there * smoothstep(0.0085 + soft, 0.0030, e));
    float line_ = max(e, 0.0) / (0.0016 + soft * 0.7); light = max(light, there * exp(-line_ * line_) * saturate(0.0042 / (0.0016 + soft) * 0.75) * (1.0 + 1.2 * fresh));
    halo = max(halo, there * pow(saturate(1.0 - max(e, 0.0) / 0.019), 2.0) * (0.10 + 0.14 * drink + 0.25 * fresh));
}

// The body is taken part by part. row 0: -, alpha, how hard it drinks, seconds   2: tint, where the run of light is   3: which capsule (below 0 the trunk), how far the marks have spread and how far along that this part begins (yalms), scale
// 4: the way its vine faces where it begins (the trunk: the character's left), how often it goes round the limb (below 0: the other way)   5: seed, what hangs off them in FleshData, how many, one more than where the capsules of the pose the models were made in are in FleshData
// By those it goes by WornAt (Worn.hlsl): everything is measured on the body in that pose, so that it stays on its place on the skin. Without (0) it goes by the capsules as they stand, which is near enough only for someone who stands still.
float4 Marks(float2 px, float a, float drink, float age, float4 d2, float4 d3, float4 d4, float4 d5)
{
    float3 p, seen_; if (WBody.w <= 0.0 || !SurfaceAt(px, seen_)) return 0; p = seen_;
    int rig = int(d5.w + 0.5) - 1; float sure = 1.0; [branch] if (rig >= 0) { float4 w = WornAt.Load(int3(int2(px / Misc.w), 0)); if (w.a <= 0.0) return 0; p = WornDecode(w.rgb); sure = w.a; }
    // the part of the body this is, and only that
    int own = int(WFwd.w), part = int(round(d3.x)), which = -1; float near = 1e5;
    [loop] for (int i = 0; i < own; i++)
    {
        // the hips and the seat are the trunk's as far down as the crease of the thigh
        float4 c0 = rig < 0 ? Caps[i * 2] : Fl(rig + i * 2), c1 = rig < 0 ? Caps[i * 2 + 1] : Fl(rig + i * 2 + 1); float3 pa = p - c0.xyz, ba = c1.xyz - c0.xyz; float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5)), d = length(pa - ba * h) - lerp(c0.w, c1.w, h);
        if (d < near) { near = d; which = rig >= 0 && (i == 8 || i == 14) && h < 0.26 ? 3 : i; }
    }
    float reach = rig < 0 ? 0.075 : 0.14; if (near > reach || (part < 0 ? which < 2 || which > 4 : which != part)) return 0;
    float on = smoothstep(reach, reach - 0.04, near) * sure, k = d3.w, seed = d5.x, front = d3.y, pixel = length(seen_ - WEye.xyz) * 2.0 / (CamR.w * Screen.y), facing = saturate(dot(NormalAt(px, seen_), normalize(WEye.xyz - seen_)));
    float soft = pixel * 0.9 / k, ink = 0.0, light = 0.0, halo = 0.0, at = 0.0; float2 q;

    [branch] if (part < 0)
    {
        // the same on the breast and between the shoulders: healing as a flower hung head down, and thorns that close round it. Left and right are mirrored, so the sweeps meet at the ribs
        float4 hip = rig < 0 ? Caps[6] : Fl(rig + 6), chest = rig < 0 ? Caps[7] : Fl(rig + 7), neck = rig < 0 ? Caps[5] : Fl(rig + 5); float3 up = normalize(neck.xyz - hip.xyz), left = normalize(d4.xyz - up * dot(d4.xyz, up)), ahead = cross(left, up), r = p - lerp(hip.xyz, chest.xyz, 0.92);
        // as far round as it is on the skin itself, so that no stroke swells where the body does
        float z = dot(r, ahead), side = z < 0.0 ? 1.0 : -1.0; q = float2(atan2(dot(r, left) * -side, max(abs(z), 1e-3)) * (rig < 0 ? 0.155 : clamp(length(r - up * dot(r, up)) / k, 0.08, 0.22)), dot(r, up) / k); at = length(q); q.x = abs(q.x);
        [loop] for (int n = 0; n < Blades; n++) { float4 A = BladeA[n], B = BladeB[n]; float t, e = Thorn(q, A.xy, A.zw, B.xy, B.z, t); Stroke(e, B.w + t * 0.12, front, soft, drink, ink, light, halo); }
    }
    else
    {
        float4 c0 = rig < 0 ? Caps[part * 2] : Fl(rig + part * 2), c1 = rig < 0 ? Caps[part * 2 + 1] : Fl(rig + part * 2 + 1); float3 ax = c1.xyz - c0.xyz; float len = length(ax); ax /= max(len, 1e-4);
        float3 u = normalize(d4.xyz - ax * dot(d4.xyz, ax)), v = cross(ax, u), r = p - c0.xyz; float s = dot(r, ax) / k, R = 0.82 * 0.5 * (c0.w + c1.w) / k; len /= k;
        // one vine winds down the limb. Unrolled, it is a slanting line: l runs along it, c across
        float m = 6.2831853 * R * abs(d4.w) / len, slant = sqrt(1.0 + m * m), turn = atan2(dot(r, v) * sign(d4.w), dot(r, u)) / 6.2831853 - abs(d4.w) * s / len;
        float from = part == 8 || part == 14 ? (rig < 0 ? 0.06 : 0.28) : 0.06, round_ = rig < 0 ? R : clamp(length(r - ax * dot(r, ax)) / k, 0.6 * R, 1.8 * R);
        float c = (turn - round(turn)) * 6.2831853 * round_ / slant, l = s * slant + c * m, L = len * slant, x = saturate((l / L - from) / (0.96 - from)); at = d3.z + s;
        c += 0.0065 * sin(l * 21.0 + seed); q = float2(c, l);
        float ends = max(from * L - l, l - 0.96 * L); Stroke(max(length(float2(c, max(ends, 0.0))) - 0.0062 * sqrt(x) * (1.0 - x) * 2.6, 0.0) - 0.0002, at, front, soft, drink, ink, light, halo);
        // thorns leave it by turns to one side and the other, no two alike, smaller toward its end
        float pitch = 0.072, cell = floor(l / pitch);
        [unroll] for (int n = -1; n <= 0; n++)
        {
            float id = cell + n, own = Hash(float2(id + 11.0, seed + part)), size = (0.80 + 0.40 * own) * lerp(1.15, 0.70, x), root = (id + 0.15 * own) * pitch; if (root < (from + 0.02) * L || root > 0.80 * L) continue;
            float2 g = float2(c * (frac(id * 0.5) < 0.25 ? 1.0 : -1.0), l - root) / size; float t, e = Thorn(g, float2(0.0, 0.0), float2(0.002, 0.052), float2(0.042, 0.064), 0.0070, t) * size;
            Stroke(e, at + 0.03, front, soft, drink, ink, light, halo);
        }
    }
    if (max(ink, max(light, halo)) < 0.004) return 0;

    // hair, a tail or a skirt that hangs before the skin has no ink on it: only the light comes through. WornAt has left them out already
    float hung = 1e5; int first = int(d5.y), count_ = int(d5.z);
    [loop] for (int j = 0; j < count_; j++) { float4 c0 = Fl(first + j * 2), c1 = Fl(first + j * 2 + 1); float3 pa = p - c0.xyz, ba = c1.xyz - c0.xyz; float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-5)); hung = min(hung, length(pa - ba * h) - lerp(c0.w, c1.w, h)); }
    float skin = rig >= 0 ? 1.0 : max(smoothstep(0.012, 0.035, hung), smoothstep(-0.005, -0.030, near) * smoothstep(-0.02, 0.0, hung));
    // seen edge-on the ink would only smear
    skin *= smoothstep(0.10, 0.35, facing); ink *= skin; light *= skin; halo *= lerp(0.15, 1.0, skin);

    // embers crawl in them, and while it drinks the light runs in along them from the hands and feet: healing, green when it is taken and violet by the time it is at the flower
    float crawl = 0.30 + 1.05 * smoothstep(0.40, 0.66, Noise4(float2(q.x * 2.2 + seed, at * 1.9 + age * 0.06)).r), run = d2.w >= 0.0 ? exp(-pow((at - d2.w) / 0.13, 2.0)) : 0.0;
    float3 tint = Lin(d2.rgb), seen = Scene(px, 0.0); float pale = saturate(halo * 2.0) * 0.5, k_ = saturate(max(ink * 0.95, pale)) * on;
    float3 col = lerp(Luma(seen).xxx * 0.62, tint * 0.02, ink) * k_ + tint * (1.0 - run * smoothstep(0.15, 0.60, at)) * ((light * 0.62 + halo * 0.8) * crawl * (0.60 + 0.55 * drink)) * on + lerp(tint, float3(0.30, 1.0, 0.12), smoothstep(0.15, 0.60, at)) * ((light * 0.7 + halo * 0.5) * run * on);
    return float4(col, k_) * a;
}

float4 PSLily(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; float4 a = Row(i.inst, 0), d3 = Row(i.inst, 3), d4 = Row(i.inst, 4), d5 = Row(i.inst, 5); float3 tint = Lin(Row(i.inst, 2).rgb); int style = int(a.x + 0.5);
    if (Misc.y < 0.5) return 0;
    if (style == 1) return Lily(px, a.y, a.z, a.w, true, tint, d3, d4, d5);
    if (style == 2) return Blade(px, a.y, a.z, a.w, tint, d3, d4, d5);
    if (WEye.w < 0.5) return 0;
    if (style == 0) return Lily(px, a.y, a.z, a.w, false, tint, d3, d4, d5);
    return Marks(px, a.y, a.z, a.w, Row(i.inst, 2), d3, d4, d5);
}
