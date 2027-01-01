
// ================================================================ Cast.hlsl
// The world's meshes once more, as the sun sees them: only depth, into the game's own shadow maps (SunShadows.cs). Built with CASTING defined, which gives FleshClip the sun's camera (Tentacle.hlsl);
// the vertex shaders are the very ones that draw the meshes, so a shadow cannot differ from what casts it. The pixel shader is only bound for what is fading in or out.

struct CastV { float4 pos : SV_Position; nointerpolation float alpha : TEXCOORD0; };
CastV Casts(float4 pos) { CastV o; o.pos = pos; o.alpha = Fl(uint(Misc.z) + 1).x; return o; }

CastV VSCastArm(uint id : SV_VertexID) { return Casts(VSTentacle(id).pos); }
CastV VSCastCup(uint id : SV_VertexID, uint inst : SV_InstanceID) { return Casts(VSCup(id, inst).pos); }
CastV VSCastLink(uint id : SV_VertexID, uint inst : SV_InstanceID) { return Casts(VSLink(id, inst).pos); }
CastV VSCastCuff(uint id : SV_VertexID, uint inst : SV_InstanceID) { return Casts(VSCuff(id, inst).pos); }
CastV VSCastStake(uint id : SV_VertexID, uint inst : SV_InstanceID) { return Casts(VSStake(id, inst).pos); }
CastV VSCastCord(uint id : SV_VertexID) { return Casts(VSCord(id).pos); }

// Stand-ins for what is worked out per pixel (FxShapes.cs): four rows a shape. A rod: one end, radius | the other, radius | the way it is broad, how flat | alpha, 0, belly, how far its ends stand out.
// A crystal of an ice cluster: PSIce's d3 | its d4 | its d5 | alpha, 1, which one.
static const int ShapeSectors = 8;       // rings: a pole, one on the way, the end of the shaft, four along it, and the same again
CastV VSCastShape(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    uint at = uint(Misc.z) + inst * 4, ring = id / (ShapeSectors + 1); float turn = (id % (ShapeSectors + 1)) * 6.2831853 / ShapeSectors;
    float4 a = Fl(at), b = Fl(at + 1), c = Fl(at + 2), e = Fl(at + 3); float end = e.w; bool peak = false; CastV o; o.alpha = e.x;
    if (e.y > 0.5)
    {
        float s = e.z, seed = c.w; float4 h = float4(Hash(float2(seed, s + 1.0)), Hash(float2(seed + 3.7, s + 5.0)), Hash(float2(seed + 9.1, s + 11.0)), Hash(float2(seed + 5.3, s + 17.0)));
        float way = 2.39996 * s + h.x * 1.1 + seed, tilt = s < 0.5 ? 0.08 : (0.22 + 0.62 * h.y) * c.z;
        float3 Y = normalize(float3(cos(way) * sin(tilt) + c.x * 0.34, cos(tilt), sin(way) * sin(tilt) + c.y * 0.34));
        float L = s < 0.5 ? 1.0 : 0.26 + 0.52 * h.z, r = s < 0.5 ? 0.125 : 0.045 + 0.075 * h.z * (0.6 + 0.6 * h.w), up = saturate(b.x * 1.45 - 0.45 * (s / floor(b.y)));
        float3 root = float3(cos(way), 0, sin(way)) * (s < 0.5 ? 0.0 : 0.05 + 0.13 * h.w) * c.z - Y * (L * (1.0 - up) + 0.06);
        if (up < 0.02) { o.pos = float4(2, 2, 2, 1); return o; }
        end = min(1.7, 0.8 * L / r); b = float4(a.xyz + (root + Y * (L * 0.96 - r * end)) * a.w, r * a.w); a = float4(a.xyz + root * a.w, r * a.w); c = float4(0, 0, 0, 1); e.z = 0.0; peak = true;
    }
    float3 along = b.xyz - a.xyz; float len = length(along); along = len > 1e-5 ? along / len : float3(0, 1, 0);
    float3 side = c.xyz - along * dot(c.xyz, along); if (dot(side, side) < 1e-10) side = cross(along, abs(along.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)); side = normalize(side);
    float t = saturate((float(ring) - 2.0) / 5.0), cap = ring < 2 ? float(ring) * 0.5 - 1.0 : ring > 7 ? (float(ring) - 7.0) * 0.5 : 0.0, r = lerp(a.w, b.w, t) + e.z * sin(3.14159 * t);
    float off = peak ? cap : sin(cap * 1.5707963), round_ = peak ? 1.0 - abs(cap) : cos(cap * 1.5707963);
    float3 p = lerp(a.xyz, b.xyz, t) + along * (off * r * end) + (side * cos(turn) + cross(along, side) * (sin(turn) * c.w)) * (r * round_);
    float dist; o.pos = FleshClip(p, float4(0, 0, 0, 0), dist); return o;
}

// a half-faded thing lets half the light through: a fine screen, which the game's own softening blurs away
void PSCast(CastV i)
{
    static const float Screen4[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    uint2 q = uint2(i.pos.xy) & 3;
    clip(i.alpha - (Screen4[q.y * 4 + q.x] + 0.5) / 16.0);
}
