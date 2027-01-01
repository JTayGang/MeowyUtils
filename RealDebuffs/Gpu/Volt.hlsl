// ================================================================ Volt.hlsl
// Electrocution's bolts. PSBolt: one arc with its forks, as a single thread of light, so that nothing doubles up where its pieces meet.

float3 VoltColor(float hot, float3 tint) { return lerp(tint, 0.35 + 0.65 * max(tint, 0.75), saturate(hot)); }

// d0: first point in FleshData, how many, alpha, a seed. Each point: pixel xy, half its width in pixels (below 0: a new branch starts here), how far off (0: on the glass)
float4 PSBolt(VA i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w; float4 a = Row(i.inst, 0); float3 tint = Lin(Row(i.inst, 2).rgb);
    float best = 1e6, wide = 1.0, off = 1.0, along = 0.0; int first = int(a.x), count = int(a.y); float4 A = Fl(first);
    [loop] for (int k = 1; k < count; k++)
    {
        float4 B = Fl(first + k);
        if (B.z > 0.0)
        {
            float2 ab = B.xy - A.xy; float h = saturate(dot(px - A.xy, ab) / max(dot(ab, ab), 1e-4)), w = lerp(abs(A.z), B.z, h), x = length(px - A.xy - ab * h) / max(w, 0.8);
            if (x < best) { best = x; wide = w; off = lerp(A.w, B.w, h); along = float(k) + h; }
        }
        A = B;
    }
    if (best > 26.0) return 0;
    // current pulses along it, here thicker, there thinner
    float live = 0.72 + 0.56 * Noise4(float2(along * 0.045 - Misc.x * 0.55, a.w)).r, thin = saturate(wide / 0.8);
    float core = exp(-best * best * 0.85), sheath = exp(-best * best * 0.10), halo = saturate(1.0 - best / 26.0); halo *= halo * halo;
    float3 col = VoltColor(1.0, tint) * core * 2.1 + tint * (sheath * 0.62 + halo * 0.115);
    float3 sp; float vis = 1.0;
    if (off > 0.0 && SurfaceAt(px, sp)) vis = saturate((ClipOf(sp).w - off) / 0.10 + 1.0);
    return float4(col * live, core * 0.6) * (thin * vis * a.z);
}
