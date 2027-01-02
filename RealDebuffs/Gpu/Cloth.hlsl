
// ================================================================ Cloth.hlsl
// Compiled as the tail of Fx.hlsl and those after it. Cloth, drawn from the net of points that moves it (ClothSheet): each four of them are rounded into a smooth piece, and the weave and the fine
// creases that the net is too coarse for are worked out per pixel, in the cloth's own measure so that they travel with it. FxBatch.Cloth packs it:
//   header  0 columns, rows, on the screen 1, height of the ground   1 alpha, how dense, how hard it is pulled   2 tint, how far it is tinted   3 its size lying flat, seed
//   points  row after row: where, how far it is pushed together there
// On the screen it hangs before the eyes and the light comes through it; those sheets have a picture of their own (VeilTex), since everything else in the world is drawn over it.

Texture2D<float4> VeilTex : register(t16);

static const float SheetRings = 110.0, SheetSectors = 180.0, StripRings = 72.0, StripSectors = 10.0;

struct CV
{
    float4 pos : SV_Position;
    float3 p : TEXCOORD0;
    float3 du : TEXCOORD1;
    float3 dv : TEXCOORD2;
    float4 s : TEXCOORD3;                     // along and down 0..1, pushed together, distance along the view
    nointerpolation uint first : TEXCOORD4;
};

float4 Bend(float f) { float g = f * f, h = g * f; return float4(1.0 - 3.0 * f + 3.0 * g - h, 4.0 - 6.0 * g + 3.0 * h, 1.0 + 3.0 * f + 3.0 * g - 3.0 * h, h) / 6.0; }
float4 BendBy(float f) { float g = f * f; return float4(-1.0 + 2.0 * f - g, -4.0 * f + 3.0 * g, 1.0 + 2.0 * f - 3.0 * g, g) * 0.5; }

// past its edge the net goes on as it ended, so that the cloth reaches all the way there
float4 Knot(uint first, int c, int r, int cols, int rows)
{
    int c1 = clamp(c, 0, cols - 1), r1 = clamp(r, 0, rows - 1);
    float4 a = Fl(first + 4 + r1 * cols + c1);
    if (c1 != c || r1 != r) a.xyz = 2.0 * a.xyz - Fl(first + 4 + clamp(2 * r1 - r, 0, rows - 1) * cols + clamp(2 * c1 - c, 0, cols - 1)).xyz;
    return a;
}

CV Sheet(uint first, float2 uv)
{
    CV o; float4 h0 = Fl(first); int cols = int(h0.x), rows = int(h0.y);
    float2 x = uv * float2(cols - 1, rows - 1), i = min(floor(x), float2(cols - 2, rows - 2)), f = x - i;
    float4 wu = Bend(f.x), wv = Bend(f.y), tu = BendBy(f.x), tv = BendBy(f.y), p = 0; float3 du = 0, dv = 0;
    [unroll] for (int r = 0; r < 4; r++) [unroll] for (int c = 0; c < 4; c++)
    {
        float4 k = Knot(first, int(i.x) + c - 1, int(i.y) + r - 1, cols, rows);
        p += k * (wu[c] * wv[r]); du += k.xyz * (tu[c] * wv[r]); dv += k.xyz * (wu[c] * tv[r]);
    }
    o.p = p.xyz; o.du = du; o.dv = dv; o.s = float4(uv, saturate(p.w), 0); o.first = first;
    o.pos = FleshClip(o.p, h0, o.s.w);
    return o;
}
CV VSCloth(uint id : SV_VertexID) { float n = SheetSectors + 1.0, r = floor(id / n); return Sheet(uint(Misc.z), float2((id - r * n) / SheetSectors, r / SheetRings)); }
CV VSRibbon(uint id : SV_VertexID) { float n = StripSectors + 1.0, r = floor(id / n); return Sheet(uint(Misc.z), float2((id - r * n) / StripSectors, r / StripRings)); }

// The creases, in screen heights: long ones that run along the pull, and short ones where it is pushed together.
float Creases(float2 q, float seed, float slack, float pulled)
{
    float4 a = Noise4(float2(q.x * 0.16, q.y * 1.15) + seed), b = Noise4(float2(q.x * 0.31 + 0.4, q.y * 2.6) + seed * 1.7), c = Noise4(q * float2(0.9, 1.1) + seed * 2.3);
    return ((1.0 - abs(a.r * 2.0 - 1.0)) * lerp(0.014, 0.038, pulled) + (1.0 - abs(b.g * 2.0 - 1.0)) * lerp(0.004, 0.010, pulled)) * (0.60 + 1.2 * slack) + c.r * 0.016 * slack;
}

float4 PSCloth(CV i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float4 h0 = Fl(i.first), h1 = Fl(i.first + 1), h2 = Fl(i.first + 2), h3 = Fl(i.first + 3);
    bool screen = h0.z > 0.5; float alpha = h1.x, dist = i.s.w;
    if (!screen)
    {
        float3 there;
        if (SurfaceAt(px, there)) alpha *= saturate((ClipOf(there).w - dist) / 0.012 + 1.0);
        alpha *= smoothstep(0.35, 0.9, dist);
    }
    if (alpha < 0.004) discard;
    float3 V = screen ? float3(0, 0, 1) : normalize(WEye.xyz - i.p), N = normalize(cross(i.du, i.dv) + float3(0, 0, 1e-9));
    if (dot(N, V) < 0.0) N = -N;
    float3 T = normalize(i.du + 1e-9), B = normalize(i.dv + 1e-9), own = Lin(h2.rgb);
    float2 q = i.s.xy * h3.xy; float seed = h3.z, slack = i.s.z;

    [branch] if (!screen)
    {
        // a strip of it in the world: creased along its length, darker where it turns away
        float unit = max(h3.x, 1e-3), w = q.x / unit, e = 0.04;
        float a = Noise4(float2(w * 0.55 + seed, q.y * 0.35)).r, b = Noise4(float2((w + e) * 0.55 + seed, q.y * 0.35)).r;
        N = normalize(N - T * clamp((b - a) / e * 0.55, -1.2, 1.2));
        float3 light = max(Misc.y > 0.5 ? FleshLight(px) : float3(0.55, 0.55, 0.55), 0.035), key = KeyWorld();
        float ndl = dot(N, key), sky = 0.5 + 0.5 * N.y, wrap = saturate((ndl + 0.35) / 1.35), rim = pow(1.0 - saturate(dot(N, V)), 3.0);
        float hem = smoothstep(0.10, 0.05, min(w, 1.0 - w)), fine = saturate(1.5 - fwidth(q.y) / unit * 30.0), weave = 1.0 + 0.10 * fine * sin(q.y / unit * 190.0) * sin(w * 190.0);
        float3 col = own * light * (0.30 * (0.3 + 0.7 * sky) + 0.75 * wrap * wrap + 0.35 * rim) * weave * (1.0 + 0.35 * hem) * (0.75 + 0.5 * a);
        col = Shoulder(max(col, 0.0));
        return float4(sqrt(saturate(col)) * alpha, alpha);
    }

    // before the eyes. Bent by the creases first
    float e2 = 0.004, pulled = h1.z, c0 = Creases(q, seed, slack, pulled);
    float2 slope = float2(Creases(q + float2(e2, 0), seed, slack, pulled) - c0, Creases(q + float2(0, e2), seed, slack, pulled) - c0) / e2;
    N = normalize(N - (T * slope.x + B * slope.y) * 1.15);
    float unit2 = Screen.y / 1080.0, dense = h1.y, facing = saturate(N.z), from = (1.0 - i.s.y) * h3.y, side = min(i.s.x, 1.0 - i.s.x) * h3.x;
    // it lets less through the more steeply it is seen, and next to nothing where it lies double
    float thick = 1.0 / max(facing, 0.16), through = exp(-(0.95 + 0.10 * slack) * (thick - 1.0) - 1.1 * slack);
    // turned over and stitched at the hem
    float roll = smoothstep(0.034, 0.029, from), lip = exp(-pow((from - 0.005) / 0.004, 2.0)), seam = exp(-pow((from - 0.032) / 0.0022, 2.0));
    float stitch = smoothstep(0.35, 0.55, abs(frac(q.x * 34.0) - 0.5) * 2.0) * exp(-pow((from - 0.024) / 0.0018, 2.0));
    // the weave, so near the eye that it is half out of focus, and the threads that are thicker than the rest
    float2 th = q * 1080.0 / 4.2; float weave = sin(th.x * 3.14159) * sin(th.y * 3.14159), slub = Noise4(float2(q.x * 1.3, q.y * 26.0)).a + Noise4(float2(q.x * 26.0, q.y * 1.3) + 0.37).a - 1.0;
    through *= lerp(1.0, 0.45, roll) * (1.0 + 0.16 * weave + 0.35 * slub);

    float3 key = normalize(float3(-0.35, -0.75, 0.55)), H = normalize(key + V);
    float ndl = saturate(dot(N, key)), sheen = pow(1.0 - facing, 2.5);
    float3 near = Misc.y > 0.5 ? Scene(Screen.xy * 0.5, 9.0) : float3(0.2, 0.2, 0.2); float lum = Luma(near);
    near = lerp(float3(1, 1, 1), near / max(lum, 1e-3), 0.25) * clamp(pow(lum, 0.5) * 1.5, 0.25, 1.0);
    float3 col = own * near * (0.030 + 1.05 * ndl * ndl + 0.20 * sheen * saturate(0.5 - N.y)) * (1.0 + 0.12 * weave + 0.25 * slub);
    col = col * (1.0 - 0.45 * seam) + own * near * (roll * 0.05 + lip * 0.16 + stitch * 0.20);
    if (Misc.y > 0.5)
    {
        // what is behind it, as shapes, drawn a little aside where the cloth slants
        float2 at = px + N.xy * 26.0 * unit2;
        float3 seen = Scene(at, 2.8) * 0.6 + Scene(at + 14.0 * unit2, 4.0) * 0.4;
        col += lerp(seen, Luma(seen).xxx * lerp(float3(1, 1, 1), own / max(Luma(own), 0.02), 0.35), 0.5) * through * lerp(0.105, 0.016, dense);
    }
    return float4(sqrt(saturate(col)) * alpha, alpha);
}

float4 PSVeil(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; float a = Row(i.inst, 0).y, unit = Screen.y / 1080.0;
    float4 c = VeilTex.Load(int3(int2(i.pos.xy), 0));
    float3 s = c.a > 0.002 ? c.rgb / c.a : float3(0, 0, 0); float cover = c.a * a, shade = 0.0;
    // it keeps the light off what is just below its edge
    if (c.a < 0.995) { [unroll] for (int k = 0; k < 8; k++) { float d = (k + 0.5) * 11.0 * unit; shade += VeilTex.SampleLevel(Clamp_, (px - float2(0, d)) * Screen.zw, 0.0).a * exp(-d / (34.0 * unit)); } shade = saturate(shade * 0.22) * a; }
    return float4(s * s * cover, cover + (1.0 - cover) * shade);
}
