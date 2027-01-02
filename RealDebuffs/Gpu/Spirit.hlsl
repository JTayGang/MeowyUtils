// ================================================================ Weakness: the spirit that will not stay in (FxBatch.Spirit, Ebb)
// Row 0: style, alpha, how far out, jolt. 2: tint. 3: how far its head is from theirs xyz, seed. 4: their chest.

// whether this pixel of the game's picture is the character. Hair and cloth reach past the capsules, but near the feet that would take in the floor
float IsThem(float2 px)
{
    float3 p, local;
    [branch] if (any(px < 0.0) || any(px >= Screen.xy) || !SurfaceAt(px, p)) return 0.0;
    float up = (p.y - WBody.y) / max(WBody.w, 0.1), reach = lerp(0.035, 0.15, smoothstep(0.10, 0.50, up));
    // the floor and what is far off are most of the picture, and cheap to tell
    [branch] if (up < 0.008 || up > 1.5 || length(p.xz - WBody.xz) > 0.85 * WBody.w) return 0.0;
    return smoothstep(reach, reach * 0.55, BodyDist(p, local)) * smoothstep(0.008, 0.03, up);
}

float2 PxAt(float3 p) { return PxOf(ClipOf(p)); }

float4 SpiritOut(float2 px, float4 a, float3 tint, float4 d3, float3 chest)
{
    if (WBody.w <= 0.0 || a.z < 0.01) return 0;
    float3 rd = RayDir(px); float along = dot(rd, CamF.xyz); if (along < 0.1) return 0;
    float t = dot(chest - WEye.xyz, CamF.xyz) / along; if (t <= 0.0) return 0;
    float3 X = WEye.xyz + rd * t, p, local; float now = Misc.x, out_ = a.z, seed = d3.w, k = WBody.w / 1.7;
    bool hit = SurfaceAt(px, p);
    if (hit && dot(p - WEye.xyz, rd) < t - 0.6 * k) return 0;           // something stands before it
    // back along the way it came: the feet have not moved, the head has gone the whole of it
    float3 q = X; float h = 0.0, f = 0.0;
    [loop] for (int i = 0; i < 5; i++)
    {
        h = saturate((q.y - WBody.y) / WBody.w); f = smoothstep(0.02, 0.95, h);
        float wave = (Noise4(float2(h * 0.55 - now * 0.16, seed)).r - 0.5) * 0.30 + 0.030 * sin(h * 9.0 - now * 2.3 + seed);
        q = X - (d3.xyz + CamR.xyz * wave * k * min(out_, 1.0)) * f;
    }
    float2 from = PxAt(q); float unit = length(PxAt(q + CamR.xyz * 0.02 * k) - from);      // two centimetres
    // its edge is soft: how much of them there is round here, near and a little wider
    float here = IsThem(from), near = here, wide = 0.0;
    [loop] for (int n = 0; n < 6; n++)
    {
        float s, c_; sincos(n * 1.0472 + 0.3, s, c_); float2 way = float2(c_, s) * unit;
        near += IsThem(from + way * 0.8); wide += IsThem(from + way * 2.3);
    }
    near /= 7.0; wide /= 6.0;
    float gone = smoothstep(0.10, 0.55, h) * smoothstep(0.03, 0.30, out_);
    [branch] if (gone <= 0.002) return 0;
    float mid = smoothstep(0.10, 0.85, near), rim = mid * (1.0 - smoothstep(0.35, 1.0, wide)), halo = wide * (1.0 - mid);
    // it smokes upward: what stood a little lower is still seen here
    float side = dot(q - WBody.xyz, CamR.xyz) / k, trail = 0.0;
    float2 thread = float2(side * 0.95 + seed, h * 0.16 - now * 0.11);
    float fine = Noise4(thread).r, strands = smoothstep(0.34, 0.68, fine * 0.65 + Noise4(thread * float2(2.7, 1.6) + 0.37).r * 0.45);
    float between = frac(52.9829189 * frac(dot(floor(px), float2(0.06711056, 0.00583715))));       // no steps to be seen between them
    [loop] for (int j = 0; j < 6; j++)
    {
        float back_ = (j + between) / 6.0;
        trail += IsThem(PxAt(q - CamU.xyz * (0.02 + 0.24 * back_ * (0.5 + 0.9 * fine)) * k * min(out_ * 1.5, 1.0))) * (1.0 - back_);
    }
    [branch] if (trail + near + wide <= 0.002) return 0;
    trail = saturate(trail * 0.42) * (1.0 - here) * strands;
    float body = mid * lerp(0.62, 1.05, strands);
    // over the one it comes out of it is only a sheen, or they would be lost in it
    bool self = hit && p.y > WBody.y + 0.03 && BodyDist(p, local) < 0.12;
    float veil = self ? 0.30 : 1.0, flick = 0.90 + 0.10 * sin(now * 7.3 + seed) * sin(now * 4.1);
    float light = sqrt(max(Luma(Scene(from, 0.7)), 0.0)), around = sqrt(max(Luma(Scene(from, 4.0)), 0.0));
    light = saturate(0.30 + (light - around) * 1.5 + around * 0.45);     // their folds and features, whatever they wear
    float3 glow = tint * (body * (0.06 + 0.72 * light) + rim * (0.16 + 0.14 * strands) + halo * 0.10 + trail * 0.42);
    float cover = saturate(body * 0.48 + halo * 0.06 + trail * 0.22);
    return float4(glow * (0.85 + 0.35 * a.w), cover) * gone * veil * flick * a.y;
}

float4 SpiritEbb(float2 px, float4 a, float3 tint, float seed)
{
    float2 u = px * Screen.zw, c = u * 2.0 - 1.0; float asp = Screen.x * Screen.w, now = Misc.x, out_ = min(a.z, 1.0);
    float edge = max(abs(c.x), 0.90 * abs(c.y)), sides = smoothstep(0.60, 1.10, abs(c.x) + 0.10 * (Noise4(float2(seed, u.y * 0.5 - now * 0.03)).r - 0.5));
    float pallid = saturate((0.16 + 0.40 * out_) * lerp(0.45, 1.35, smoothstep(0.15, 1.0, edge)));
    float3 was = Scene(px, 0.0), col = lerp(was, Luma(was) * float3(0.93, 0.99, 1.07), pallid) * (1.0 - 0.26 * out_ * smoothstep(0.45, 1.25, length(c * float2(1.0, 0.8))));
    // wisps of it go up at the sides
    float2 w = float2(u.x * asp * 0.85 + seed, u.y * 0.30 + now * 0.050); w.x += (Noise4(float2(u.y * 0.35 + now * 0.03, seed)).g - 0.5) * 0.22;
    float n = Noise4(w).r * 0.62 + Noise4(w * float2(2.3, 1.7) + float2(0.3, now * 0.03)).r * 0.42;
    float wisp = smoothstep(0.50, 0.78, n) * sides * smoothstep(1.02, 0.55, u.y * 0.4 + 0.5) * (0.20 + 0.80 * out_);
    col = col * (1.0 - 0.25 * wisp) + tint * wisp * (0.05 + 0.16 * saturate(sqrt(Luma(Scene(Screen.xy * 0.5, 8.0))) * 2.0));
    return float4(col, 1.0) * a.y;
}

float4 PSSpirit(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; if (Misc.y < 0.5) return 0;
    float4 a = Row(i.inst, 0), c = Row(i.inst, 2), d3 = Row(i.inst, 3);
    return a.x < 0.5 ? SpiritOut(px, a, Lin(c.rgb), d3, Row(i.inst, 4).xyz) : SpiritEbb(px, a, Lin(c.rgb), d3.w);
}
