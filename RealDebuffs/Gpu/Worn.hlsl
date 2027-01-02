// ================================================================ Worn.hlsl
// The character's own skin and clothes, from the models they wear (WornMesh) and the bones as they stand, drawn into a picture that says of every pixel which place on the body it shows: where that place
// is in the pose the models were made in. What is drawn by that picture (the tattoo, Lily.hlsl) is fixed to the skin, however it bends, twists or swells. Nothing of it is seen by itself.

Texture2D<float4> WornAt : register(t17);       // where, a quarter of it from (0, 1, 0), and how surely it is the body that is seen there
Buffer<float4> WornVerts : register(t18);       // WornMesh.Texels a vertex
Buffer<float4> WornBones : register(t19);       // three rows a bone

float3 WornDecode(float3 c) { return (c - 0.5) * 4.0 + float3(0, 1, 0); }

struct WornV { float4 pos : SV_Position; float3 p : TEXCOORD0; float3 at : TEXCOORD1; };

WornV VSWorn(uint id : SV_VertexID)
{
    uint v = id * 5; float4 at = float4(WornVerts[v].xyz, 1.0), b[2] = { WornVerts[v + 1], WornVerts[v + 2] }, w[2] = { WornVerts[v + 3], WornVerts[v + 4] }; float3 p = 0;
    [unroll] for (int i = 0; i < 2; i++) [unroll] for (int k = 0; k < 4; k++)
    {
        uint r = uint(b[i][k] + 0.5) * 3; p += w[i][k] * float3(dot(WornBones[r], at), dot(WornBones[r + 1], at), dot(WornBones[r + 2], at));
    }
    WornV o; o.p = p; o.at = at.xyz; o.pos = ClipOf(p); return o;
}

float4 PSWorn(WornV i) : SV_Target
{
    float3 there, n = cross(ddx(i.p), ddy(i.p)); if (!SurfaceAt(i.pos.xy * Misc.w, there)) discard;
    // only what the game's own picture shows: hair, a tail or a cloak before it hides it, and so does a part of the clothes that is not worn
    float3 d = there - i.p; float off = abs(dot(d, n / max(length(n), 1e-12))), before = dot(d, WEye.xyz - i.p);
    float on = before > 0.0 ? 1.0 - smoothstep(0.008, 0.020, off) : 1.0 - smoothstep(0.018, 0.035, off);
    if (on < 0.02 || length(d) > 0.25) discard;
    return float4((i.at - float3(0, 1, 0)) * 0.25 + 0.5, on);
}
