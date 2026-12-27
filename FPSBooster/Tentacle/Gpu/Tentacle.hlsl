// HLSL for TentacleGpuRenderer: the CPU uploads only 49 frames per strand and every tube and sucker vertex is expanded from those
// in the vertex shader. Positions are relative to the camera so float precision does not depend on where in the zone the player stands.
#define SAMPLES 49
#define RING 12
#define MAX_STRANDS 8
#define SUCKERS 20
#define GROUPS 4          // shadow culling: each strand is four groups of four capsules
static const float TAU = 6.283185307f;

// Fixed angular samples used by the tube and sucker meshes. Looking these up avoids repeated sin/cos
// evaluations for vertices whose angles are identical on every strand and every frame.
static const float2 RingDirections[RING] = {
    float2( 1.0000000,  0.0000000), float2( 0.8660254,  0.5000000),
    float2( 0.5000000,  0.8660254), float2( 0.0000000,  1.0000000),
    float2(-0.5000000,  0.8660254), float2(-0.8660254,  0.5000000),
    float2(-1.0000000,  0.0000000), float2(-0.8660254, -0.5000000),
    float2(-0.5000000, -0.8660254), float2( 0.0000000, -1.0000000),
    float2( 0.5000000, -0.8660254), float2( 0.8660254, -0.5000000)
};
static const float2 SuckerDirections[8] = {
    float2( 1.0000000,  0.0000000), float2( 0.7071068,  0.7071068),
    float2( 0.0000000,  1.0000000), float2(-0.7071068,  0.7071068),
    float2(-1.0000000,  0.0000000), float2(-0.7071068, -0.7071068),
    float2( 0.0000000, -1.0000000), float2( 0.7071068, -0.7071068)
};
static const float2 SuckerTubeDirections[4] = {
    float2( 1.0000000,  0.0000000), float2( 0.0000000,  1.0000000),
    float2(-1.0000000,  0.0000000), float2( 0.0000000, -1.0000000)
};

cbuffer FrameCB : register(b0)
{
    row_major float4x4 ViewProj;
    row_major float4x4 InvViewProj;
    float4 Screen;       // viewport width, height, drawn rectangle left, top (pixels)
    float4 DepthSize;    // depth texels actually rendered (x, y), shadow target size (z, w)
    float4 ToLight;      // unit vector toward the sun or moon, shadow strength
    float4 KeyLight;     // sun or moon hue, directional share of the light
    float4 Ambient;      // ambient hue, exposure implied by time of day
    float4 Look;         // game lighting, surroundings sampled (0 or 1), HUD mask, time
    float4 Bounds[MAX_STRANDS * GROUPS]; // shadow reach of each capsule group: centre, radius
    uint4 Counts;        // strands
};

cbuffer StrandCB : register(b1)
{
    float4 Center[SAMPLES * MAX_STRANDS];    // xyz, radius
    float4 Side[SAMPLES * MAX_STRANDS];      // xyz, holding
    float4 Tangent[SAMPLES * MAX_STRANDS];   // xyz, phase
};

Texture2D<float4> SceneDepth : register(t0);
Texture2D<float4> BackBuffer : register(t1);
Texture2D<float4> Probe : register(t2);
Texture2DMS<float4, 4> ObjectColor : register(t3);
Texture2D<float4> ShadowMap : register(t4);
SamplerState LinearClamp : register(s0);

struct Surface
{
    float4 position : SV_Position;
    float3 relative : TEXCOORD1;
    float3 normal : TEXCOORD2;
    float4 material : TEXCOORD3;             // along the strand, dorsal, cap weight, sucker
    float3 capColor : TEXCOORD4;             // already multiplied by the cap weight
    nointerpolation float2 strand : TEXCOORD5;   // root height, holding
};

Surface Emit(float3 rel, float3 normal, float u, float dorsal, float cap, float sucker, float3 capColor, uint strand)
{
    Surface o;
    o.position = mul(float4(rel, 1), ViewProj);
    o.relative = rel;
    o.normal = normal;
    o.material = float4(u, dorsal, cap, sucker);
    o.capColor = capColor;
    o.strand = float2(Center[strand * SAMPLES].y, Side[strand * SAMPLES].w);
    return o;
}

Surface VSTube(uint id : SV_VertexID, uint strand : SV_InstanceID)
{
    if (id >= SAMPLES * RING)
    {
        // the two cap centres
        bool root = id == SAMPLES * RING;
        uint centre = strand * SAMPLES + (root ? 0 : SAMPLES - 1);
        float3 capColor = root ? float3(0.012, 0.18, 0.018) : float3(0.025, 0.31, 0.035);
        return Emit(Center[centre].xyz, Tangent[centre].xyz, root ? 0 : 1, 0, 1, 0, capColor, strand);
    }

    uint ring = id / RING;
    uint i = strand * SAMPLES + ring;
    float3 t = Tangent[i].xyz;
    float3 s = Side[i].xyz;
    float3 up = normalize(cross(t, s));
    float2 ringDirection = RingDirections[id % RING];
    float3 radial = s * ringDirection.x + up * ringDirection.y;
    float u = ring / (float)(SAMPLES - 1);
    float phase = Tangent[i].w;
    float time = Look.w;

    // Cat-tongue dorsal surface: fine transverse ridges plus larger raised humps.
    float dorsal = max(ringDirection.y, 0);
    dorsal *= dorsal;
    dorsal *= dorsal;
    float ribs = 0.018 * sin(u * TAU * 30 + phase * 0.7 + time * 0.12);
    float humps = 0.060 * pow(abs(max(cos(u * TAU * 9 + phase * 0.31 + time * 0.05), 0)), 8);
    float3 rel = Center[i].xyz + radial * (Center[i].w * (1 + dorsal * (ribs + humps)));
    return Emit(rel, normalize(radial - t * (ribs * dorsal)), u, dorsal, 0, 0, 0, strand);
}

// Vertices 0-31: rim torus (4 around the tube x 8 around the cup). 32-39: disk rim. 40: disk centre.
Surface VSSucker(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    uint strand = instance / SUCKERS;
    uint k = instance % SUCKERS;
    float u = 0.20 + ((k % 10) + 0.5) / 10.0 * 0.73;
    float along = u * (SAMPLES - 1);
    uint index = min((uint)along, (uint)(SAMPLES - 2));
    float blend = along - index;
    uint a = strand * SAMPLES + index;
    uint b = a + 1;
    float3 centre = lerp(Center[a].xyz, Center[b].xyz, blend);
    float3 tangent = normalize(lerp(Tangent[a].xyz, Tangent[b].xyz, blend));
    float3 side = lerp(Side[a].xyz, Side[b].xyz, blend);
    side = normalize(side - tangent * dot(side, tangent));
    float radius = lerp(Center[a].w, Center[b].w, blend);
    if (radius < 0.006)
        return Emit(centre, side, u, 0, 1, 0, 0, strand);   // every vertex coincides, nothing is drawn

    float3 outward = side * (k < 10 ? 1.0 : -1.0);
    float3 across = normalize(cross(outward, tangent));
    float3 cup = centre + outward * radius;
    float major = radius * 0.285;
    float minor = radius * 0.095;

    if (id >= 32)
    {
        float3 disk = cup + outward * (minor * 0.19);
        if (id < 40)
        {
            float2 around = SuckerDirections[id - 32];
            disk += (tangent * around.x + across * around.y) * (major * 0.62);
        }
        return Emit(disk, outward, u, 0, 1, 1, float3(10, 72, 20) / 255.0, strand);
    }

    float2 around = SuckerDirections[id % 8];
    float2 tube = SuckerTubeDirections[id / 8];
    float3 radial = tangent * around.x + across * around.y;
    float3 normal = normalize(radial * tube.x + outward * tube.y);
    float3 rim = cup + radial * (major + minor * tube.x) + outward * (minor * tube.y);
    return Emit(rim, normal, u, 0, 0, 1, 0, strand);
}

// The fixed studio look (used when game lighting is off).
float3 StudioColor(float3 n, float3 v, float holding, float sucker, float dorsal)
{
    float3 light = normalize(float3(-0.34, 0.82, -0.46));
    float diffuse = saturate(dot(n, light));
    float specular = pow(saturate(dot(n, normalize(light + v))), sucker > 0.5 ? 34 : 28);
    float pulse = holding > 0.5 ? 1.04 : 0.96;
    float ambient = 0.34 + diffuse * 0.66;
    float dorsalShade = 1 - 0.08 * dorsal;
    return float3(
        lerp(0.018, 0.025, sucker) + specular * 0.15,
        (lerp(0.23, 0.28, sucker) + diffuse * lerp(0.31, 0.34, sucker)) * ambient * pulse * dorsalShade
            + specular * lerp(0.60, 0.72, sucker),
        lerp(0.025, 0.035, sucker) + diffuse * 0.035 + specular * 0.16);
}

// Lit by the game's sun or moon and ambient hues.
float3 GameColor(Surface i, float3 n, float3 v)
{
    float3 light = ToLight.xyz;
    float share = KeyLight.a;
    float wrapped = saturate((dot(n, light) + 0.3) / 1.3);
    float hemisphere = 0.5 + 0.5 * n.y;
    float3 irradiance = Ambient.rgb * ((0.55 + 0.45 * hemisphere) * (1 - share) * 1.35)
        + KeyLight.rgb * (wrapped * share * 1.9);
    float3 albedo = lerp(float3(0.022, 0.31, 0.045), float3(0.030, 0.39, 0.060), i.material.w);
    albedo.g *= 1 - 0.08 * i.material.y;
    // grounding: darker where the strand leaves the floor
    float occlusion = lerp(0.5, 1.0, saturate((i.relative.y - i.strand.x) / 0.16))
        * lerp(0.7, 1.0, saturate(i.material.x / 0.1));
    float specular = pow(saturate(dot(n, normalize(light + v))), 40) * 0.40 * (0.5 + share);
    float sheen = pow(abs(1 - saturate(dot(n, v))), 4) * 0.12;    // wet rim picking up the sky
    return (albedo * irradiance + KeyLight.rgb * specular + Ambient.rgb * sheen) * occlusion;
}

float4 PSObject(Surface i) : SV_Target
{
    // position is in target pixels; add the drawn rectangle's corner to get the screen pixel
    float2 uv = (i.position.xy + Screen.zw) / Screen.xy;
    float scene = SceneDepth.Load(int3(uv * DepthSize.xy, 0)).r;
    if (scene > i.position.z + 0.000001)
        discard;   // reversed-Z: larger is nearer, so the scene is in front

    float3 n = normalize(i.normal);
    float3 v = normalize(-i.relative);
    float cap = i.material.z;
    if (Look.x < 0.5)
        return float4(saturate(StudioColor(n, v, i.strand.y, i.material.w, i.material.y) * (1 - cap) + i.capColor), 1);

    // brightness and tint of what is around the tentacles right now (PSProbe)
    float3 surroundings = Probe.Load(int3(0, 0, 0)).rgb;
    float luminance = dot(surroundings, float3(0.299, 0.587, 0.114));
    float exposure = lerp(Ambient.a, clamp(pow(abs(max(luminance, 0.001) / 0.45), 0.6), 0.22, 1.15), Look.y);
    float3 tint = lerp(float3(1, 1, 1), clamp(surroundings / max(luminance, 0.02), 0.6, 1.5), 0.35 * Look.y);
    return float4(saturate((GameColor(i, n, v) * (1 - cap) + i.capColor) * exposure * tint), 1);
}

float4 VSFullscreen(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

void Accumulate(float3 rel, inout float3 sum, inout float weight)
{
    float4 clip = mul(float4(rel, 1), ViewProj);
    if (clip.w <= 0.05)
        return;
    float2 uv = clip.xy / clip.w * float2(0.5, -0.5) + 0.5;
    if (any(uv <= 0) || any(uv >= 1))
        return;
    float4 color = BackBuffer.SampleLevel(LinearClamp, uv, 0);
    // The game keeps HUD coverage in backbuffer alpha; skip the HUD when that channel is trustworthy.
    float w = Look.z > 0.5 ? saturate(1 - color.a * 2) : 1;
    sum += color.rgb * w;
    weight += w;
}

// One pixel: the average colour of the finished frame around each root and behind each strand. Blended over time.
float4 PSProbe() : SV_Target
{
    float3 sum = 0;
    float weight = 0;
    for (uint s = 0; s < Counts.x; s++)
    {
        float3 root = Center[s * SAMPLES].xyz;
        for (uint k = 0; k < 6; k++)
        {
            float angle = k * (TAU / 6);
            Accumulate(root + float3(cos(angle) * 0.5, 0, sin(angle) * 0.5), sum, weight);
        }
        Accumulate(Center[s * SAMPLES + SAMPLES / 2].xyz, sum, weight);
    }
    if (weight < 2)
        discard;
    return float4(sum / weight, 1);
}

// distance between the ray from origin and the segment ab, and how far along the ray that is
float2 RayToSegment(float3 origin, float3 dir, float3 a, float3 b)
{
    float3 e = b - a;
    float3 w = origin - a;
    float de = dot(dir, e);
    float ee = dot(e, e);
    float denom = ee - de * de;
    float s = denom > 0.0000001 ? saturate((dot(e, w) - de * dot(dir, w)) / denom) : 0;
    float t = max(dot(a + e * s - origin, dir), 0);
    s = saturate(dot(origin + dir * t - a, e) / max(ee, 0.00000001));
    return float2(distance(origin + dir * t, a + e * s), t);
}

// Soft cast shadow plus contact darkening from the tentacles, as capsule chains, onto whatever the depth buffer holds.
float Shadow(float3 p)
{
    float3 light = ToLight.xyz;
    float occlusion = 0;
    for (uint s = 0; s < Counts.x; s++)
    {
        for (uint g = 0; g < GROUPS; g++)
        {
            float4 reach = Bounds[s * GROUPS + g];
            if (distance(p + light * max(dot(reach.xyz - p, light), 0), reach.xyz) > reach.w)
                continue;
            for (uint k = 0; k < 4; k++)
            {
                uint a = s * SAMPLES + (g * 4 + k) * 3;
                uint b = a + 3;
                float radius = 0.5 * (Center[a].w + Center[b].w);
                float3 pa = Center[a].xyz;
                float3 pb = Center[b].xyz;
                float2 hit = RayToSegment(p, light, pa, pb);
                float spread = radius * 0.5 + hit.y * 0.09;       // penumbra widens away from the caster
                float cast = (1 - smoothstep(radius - spread, radius + spread, hit.x)) * saturate(1 - hit.y / 4);
                float3 e = pb - pa;
                float along = saturate(dot(p - pa, e) / max(dot(e, e), 0.00000001));
                float contact = saturate(1 - (distance(p, pa + e * along) - radius) / (radius * 2.5));
                occlusion = max(occlusion, max(cast * 0.85, contact * contact));
            }
        }
    }
    return occlusion;
}

// Half resolution: the shadows are soft, and this is the expensive part.
float4 PSShadow(float4 position : SV_Position) : SV_Target
{
    float2 uv = (position.xy * 2 + Screen.zw) / Screen.xy;
    if (any(uv >= 1))
        return 0;
    float depth = SceneDepth.Load(int3(uv * DepthSize.xy, 0)).r;
    if (depth <= 0)   // reversed-Z: 0 is the sky
        return 0;
    float4 world = mul(float4(uv.x * 2 - 1, 1 - uv.y * 2, depth, 1), InvViewProj);
    return Shadow(world.xyz / world.w) * ToLight.w;
}

// Resolves the multisampled object layer and lays it over the shadow. Outputs straight alpha for ImGui.
float4 PSComposite(float4 position : SV_Position) : SV_Target
{
    int2 local = int2(position.xy);
    float4 object = 0;
    [unroll] for (uint s = 0; s < 4; s++)
        object += ObjectColor.Load(local, s);
    object *= 0.25 * 0.98;

    float2 pixel = position.xy + Screen.zw;
    float shadow = ToLight.w > 0.001 ? ShadowMap.SampleLevel(LinearClamp, position.xy / (2 * DepthSize.zw), 0).r : 0;

    float alpha = object.a + (1 - object.a) * shadow;
    float3 color = object.rgb;
    if (Look.z > 0.5)
    {
        float behindHud = 1 - BackBuffer.Load(int3(pixel, 0)).a;
        behindHud *= behindHud;
        color *= behindHud;
        alpha *= behindHud;
    }
    return alpha > 0.002 ? float4(color / alpha, alpha) : float4(0, 0, 0, 0);
}
