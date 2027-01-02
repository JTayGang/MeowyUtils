// The Fx layer: everything that used to be flat ImGui triangles, as GPU meshes and passes. Packed by FxBatch, drawn by FxRenderer (game) and gpu_lab/fx_lab.py (lab).
// Every pass writes premultiplied LINEAR radiance (alpha = how much of the scene it covers, so alpha 0 with colour is added light);
// PSCompose lays that over the captured game picture and hands ImGui a straight-alpha image that reproduces the result.

cbuffer FxFrame : register(b0)
{
    float4 Screen;   // layout width, height, 1/width, 1/height (pixels)
    float4 Misc;     // time, 1 if the scene was captured, first instance of this draw, layout pixels per target pixel
    float4 KeyDir;   // toward the light on screen (x right, y down, z to viewer), strength
    float4 Misc2;    // fire row of Inst, frost texel size x, y, first texel of the water's header (Flood.hlsl)
};

Texture2D<float4> Inst     : register(t0);   // 1024 wide, six texels an instance
Texture2D<float4> NoiseTex : register(t1);   // FxNoise: fBm, fBm, cellular, grain
Texture2D<float4> SceneTex : register(t2);   // the game picture, with mips
Texture2D<float4> FrostTex : register(t3);   // FrostBake: thickness, birth, facet tone
Texture2D<float4> LayerTex : register(t4);   // a finished layer (compose, upsample, blit)
Texture2D<float4> ScriptTex : register(t10); // ScriptFont.BakeField: distance to each letter's strokes
SamplerState Wrap  : register(s0);
SamplerState Clamp_ : register(s1);

struct V
{
    float4 pos : SV_Position;
    float4 a : TEXCOORD0;
    float4 b : TEXCOORD1;
    float4 c : TEXCOORD2;
    float4 d : TEXCOORD3;
};

float4 Row(uint inst, uint k)
{
    uint t = (uint(Misc.z) + inst) * 6 + k;
    return Inst.Load(int3(t & 1023, t >> 10, 0));
}
// how much of something at a distance along the view shows past what stands there (Afflict.hlsl); 0 is on the glass, always seen
float Seen(float2 px, float dist, float soft);
float3 Retint(float3 fire, float3 tint, float amount);   // with the flames, below

float4 ToClip(float2 px) { return float4(px.x * Screen.z * 2.0 - 1.0, 1.0 - px.y * Screen.w * 2.0, 0.0, 1.0); }
float3 Lin(float3 c) { return c * c; }
float Max3(float3 c) { return max(c.r, max(c.g, c.b)); }
float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
float4 Noise4(float2 uv) { return NoiseTex.SampleLevel(Wrap, uv, 0.0); }
float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float2 Rot(float2 p, float a) { float s = sin(a), c = cos(a); return float2(c * p.x - s * p.y, s * p.x + c * p.y); }
float3 Scene(float2 px, float lod) { return Lin(SceneTex.SampleLevel(Clamp_, px * Screen.zw, lod).rgb); }

// What glass and ice mirror: a dim room with a pale sky, a warm floor and two soft windows. r: y down (screen), z toward the viewer.
float3 Env(float3 r)
{
    float up = -r.y;
    float3 c = lerp(float3(0.05, 0.04, 0.035), float3(0.22, 0.30, 0.42), saturate(up * 0.8 + 0.45));
    c += float3(1.6, 1.55, 1.45) * pow(saturate(dot(r, normalize(float3(-0.55, -0.70, 0.45)))), 48.0);
    c += float3(0.55, 0.65, 0.85) * pow(saturate(dot(r, normalize(float3(0.75, -0.15, 0.55)))), 20.0);
    return c;
}

// ---------------------------------------------------------------- full-screen helpers

float4 VSFxFull(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 2 ? 3.0 : -1.0, id == 1 ? 3.0 : -1.0, 0.0, 1.0);
}

static const float2 Quad[6] = { float2(0, -1), float2(0, 1), float2(1, -1), float2(1, -1), float2(0, 1), float2(1, 1) };

V VSFxScreen(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    V o;
    o.a = Row(inst, 0); o.b = Row(inst, 1); o.c = Row(inst, 2); o.d = 0;
    // the fire and frost instances have other layouts and take the whole screen, as most styles do
    float2 lo = 0, hi = Screen.xy;
    bool styled = o.c.a > 0.0 || any(o.c.rgb > 0.0);
    if (styled)
    {
        int style = int(o.a.x + 0.5);
        if (style == 2) { float reach = o.b.z + o.b.w * 3.0; lo = max(lo, o.b.xy - reach); hi = min(hi, o.b.xy + reach); }   // shock ring
        else if (style == 4) lo.y = max(0.0, Screen.y - o.a.z);                                                                 // heat haze
        else if (style == 5) { lo = max(lo, o.b.xy); hi = min(hi, o.b.zw); }                                                    // edge light
    }
    float2 q = Quad[id];
    o.pos = float4(lerp(lo.x, hi.x, q.x) * Screen.z * 2.0 - 1.0, 1.0 - lerp(lo.y, hi.y, q.y * 0.5 + 0.5) * Screen.w * 2.0, 0.0, 1.0);
    return o;
}

// ---------------------------------------------------------------- strips: light, cracked glass, torn skin

V VSStripFx(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    V o;
    float4 A = Row(inst, 0), B = Row(inst, 1), C = Row(inst, 2), D = Row(inst, 3), E = Row(inst, 4), F = Row(inst, 5);
    float2 q = Quad[id];
    int flags = int(C.w + 0.5);
    float2 p0 = A.xy, p1 = A.zw;
    float len = max(length(p1 - p0), 1e-3);
    float2 t = (p1 - p0) / len, n = float2(-t.y, t.x);
    float hw = q.x < 0.5 ? C.x : C.y;
    float reach = hw + C.z + 1.5;
    float2 m = q.x < 0.5 ? B.xy : B.zw;
    float2 p = (q.x < 0.5 ? p0 : p1) + m * (q.y * reach);
    float along = q.x * len;
    bool cap = q.x < 0.5 ? (flags & 16) != 0 : (flags & 32) != 0;
    if (cap) { float e = (q.x < 0.5 ? -1.0 : 1.0) * reach; p += t * e; along += e; }
    o.pos = ToClip(p);
    o.a = float4(q.y * reach, along, len, hw);
    o.b = q.x < 0.5 ? D : E;
    o.c = float4(lerp(F.x, F.y, q.x) + (cap ? (q.x < 0.5 ? -reach : reach) : 0.0), F.z, F.w, C.z);
    o.d = float4(float(flags & 15), float(flags & 48), n.x, n.y);
    return o;
}

float4 GlowStrip(V i)
{
    int caps = int(i.d.y + 0.5);
    float ex = (caps & 16) != 0 ? max(0.0, -i.a.y) : 0.0;
    float ey = (caps & 32) != 0 ? max(0.0, i.a.y - i.a.z) : 0.0;
    float e = max(ex, ey);
    float dist = sqrt(i.a.x * i.a.x + e * e);
    float hw = i.a.w, glow = max(i.c.w, 1.0);
    float core = saturate(hw + 0.6 - dist);
    if (hw < 0.6) core *= saturate(hw * 1.6);
    float x = saturate((dist - hw) / glow);
    float window = 1.0 - x; window *= window;
    float halo = window / (1.0 + 16.0 * x * x);
    float3 col = Lin(i.b.rgb);
    float hot = saturate(1.0 - dist / max(hw + 0.6, 1.0));
    float3 em = lerp(col, float3(1.0, 1.0, 1.0), hot * hot * saturate(i.c.z - 0.6)) * core * i.c.z + col * halo * (0.55 * i.c.z);
    return float4(em * i.b.a, core * i.b.a * 0.55);
}

// A soft shadow along a line: what keeps glowing script legible against a bright sky.
float4 ShadeStrip(V i)
{
    float x = saturate((abs(i.a.x) - i.a.w) / max(i.c.w, 1.0));
    float a = (1.0 - x) * (1.0 - x) * i.b.a;
    return float4(Lin(i.b.rgb) * a, a);
}

// A crack through a pane, seen nearly face on: the two walls are mirrors. One flank flashes where it faces the light, the hairline
// between them reads dark, and the view through either side is shifted by the step in the glass.
float4 FractureStrip(V i, float2 px)
{
    float v = i.a.x, along = i.c.x, seed = i.c.y;
    float2 n = i.d.zw;
    float4 nz = Noise4(float2(along / 190.0 + seed, seed * 3.1));
    float4 nf = Noise4(float2(along / 46.0 + seed * 7.0, v / 90.0 + seed));
    float wob = (nf.r - 0.5) * 2.2;
    float hw = max(i.a.w * (0.65 + 0.8 * nz.g), 0.6);
    float d = v + wob;
    float u = d / hw;
    float side = d < 0.0 ? -1.0 : 1.0;
    float facing = dot(n * side, KeyDir.xy);
    float body = saturate(hw + 0.8 - abs(d));
    float reach = max(i.c.w, 1.0);
    float out4 = 0.0;
    float3 rgb = 0; float a = 0;

    if (Misc.y > 0.5)
    {
        // the step: the far side of the crack shows the world a few pixels off
        float band = saturate(1.0 - (abs(d) - hw) / (reach * 0.55));
        if (band > 0.001)
        {
            float shift = (2.0 + hw * 2.2) * (0.5 + nz.r);
            float3 s = Scene(px + n * side * shift * band, 0.0);
            float k = band * band * 0.9 * i.b.a * (side > 0.0 ? 1.0 : 0.35);
            rgb = s * float3(0.97, 1.01, 0.99) * k; a = k;
        }
    }

    // ripples left by the stress wave, and the uneven scatter along the wall
    float wallner = 0.65 + 0.35 * sin(along * 0.21 + u * 2.6 + nz.r * 14.0);
    float scatter = smoothstep(0.28, 0.85, nz.r) * 0.9 + 0.25;
    float3 tint = Lin(i.b.rgb);
    float lit = saturate(0.35 + 0.95 * facing);
    float3 wall = lerp(tint, float3(1.0, 0.98, 0.97), 0.35 + 0.55 * lit) * (0.25 + 1.5 * lit * lit) * wallner * scatter;
    float wk = body * smoothstep(0.05, 0.75, abs(u)) * i.b.a * i.c.z;
    rgb = rgb * (1.0 - wk * 0.85) + wall * wk; a = a * (1.0 - wk * 0.85) + wk * 0.85;

    float core = saturate(1.0 - abs(u + 0.25 * side) * 2.4) * body * i.b.a;
    rgb *= 1.0 - core * 0.85; a = a + (1.0 - a) * core * 0.80;

    // mirror flashes where a facet of the wall happens to face the eye
    float spark = smoothstep(0.80, 0.92, nf.g) * saturate(hw * 1.2 + 0.8 - abs(d)) * i.b.a;
    float tw = 0.65 + 0.35 * sin(Misc.x * 1.7 + nz.g * 40.0 + along * 0.05);
    rgb += float3(2.2, 2.1, 2.0) * spark * tw * lit * i.c.z;

    // stress whitening beside the break
    float halo = saturate(1.0 - (abs(d) - hw) / reach);
    halo = halo * halo * (0.45 + 0.55 * Noise4(px / 420.0 + seed).r) * 0.13 * i.b.a;   // even along the crack: a noise that runs with it cuts the haze into dashes
    rgb += tint * halo; a += (1.0 - a) * halo * 0.5;
    return float4(rgb, saturate(a));
}

// A claw cut: swollen reddened skin, two raised lips that catch the light on one side, and a wet cavity darkest at the bottom.
float4 WoundStrip(V i, float2 px)
{
    float along = i.c.x, seed = i.c.y;
    float2 n = i.d.zw;
    float4 n1 = Noise4(float2(along / 130.0 + seed, seed));
    float4 n2 = Noise4(float2(along / 150.0 + seed * 3.0, i.a.x / 190.0));
    float4 n3 = Noise4(float2(along / 420.0 + seed * 5.0, i.a.x / 90.0 + seed));
    float4 meat = Noise4(px / 96.0 + seed);
    float hw = max(i.a.w * (0.78 + 0.55 * n1.r), 0.5);
    float d = i.a.x + (n2.r - 0.5) * hw * 0.70 + (n2.g - 0.5) * 2.6 + (meat.a - 0.5) * 2.2;
    float u = d / hw;
    float au = abs(u);
    float fringe = max(i.c.w, 2.0);
    float side = u < 0.0 ? -1.0 : 1.0;
    float lit = dot(n * side, KeyDir.xy);
    float3 blood = Lin(i.b.rgb);
    float3 rgb = 0; float a = 0;

    // inflamed skin: a translucent redness that deepens toward the cut
    float t = saturate(1.0 - (abs(d) - hw) / fringe);
    float red = t * t * (0.30 + 0.45 * n1.g) * saturate(hw * 0.35);
    rgb = blood * float3(0.62, 0.28, 0.30) * red; a = red;

    // the lips: a raised ridge just outside the opening; its normal tilts into the cut
    float lip = saturate(1.0 - abs(au - 1.18) / 0.55);
    if (lip > 0.0 && hw > 1.2)
    {
        float slope = (au - 1.18) / 0.55;
        float3 nrm = normalize(float3(n * side * slope * 1.3, 1.0));
        float dif = saturate(dot(nrm, KeyDir.xyz));
        float3 flesh = lerp(float3(0.26, 0.045, 0.040), float3(0.44, 0.12, 0.09), n2.g) * (0.25 + 0.95 * dif);
        float sp = pow(saturate(dot(nrm, normalize(KeyDir.xyz + float3(0, 0, 1)))), 30.0) * 0.30;
        float k = smoothstep(0.0, 0.75, lip) * 0.90;
        rgb = rgb * (1.0 - k) + (flesh + sp) * k; a = a * (1.0 - k) + k;
    }

    // the cavity: deep red walls falling to near black, one wall in shadow
    float inside = saturate((1.0 - au) * hw + 0.8);
    if (inside > 0.0)
    {
        float depth = saturate(1.0 - au);
        float3 wall = blood * lerp(0.85, 0.05, smoothstep(0.0, 0.75, depth)) * (0.75 + 0.5 * n3.g);
        wall *= 1.0 - 0.65 * saturate(lit * 1.5) * smoothstep(0.35, 1.0, au);
        wall *= 0.45 + 1.15 * meat.g;                                      // torn fibre and clot, never one flat red
        wall += float3(0.10, 0.012, 0.012) * smoothstep(0.62, 0.86, meat.r) * (1.0 - depth * 0.6);
        // blood standing in it: a glossy meniscus line along the far wall, broken into glints
        float g = saturate(1.0 - abs(u * -sign(dot(n, KeyDir.xy) + 1e-3) - 0.38 - 0.16 * (n3.r - 0.5)) / 0.11);
        float glint = g * g * smoothstep(0.55, 0.80, n1.g * 0.5 + n3.r * 0.5) * saturate(hw / 5.0);
        float3 col = wall + float3(0.95, 0.70, 0.66) * glint * 1.1;
        rgb = rgb * (1.0 - inside) + col * inside; a = a * (1.0 - inside) + inside;
    }
    return float4(rgb, a) * (i.b.a * saturate(i.c.z));
}

float4 PSStripFx(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    int style = int(i.d.x + 0.5);
    float4 o;
    if (style == 1) o = FractureStrip(i, px);
    else if (style == 2) o = WoundStrip(i, px);
    else if (style == 3) o = ShadeStrip(i);
    else o = GlowStrip(i);
    return o;
}

// ---------------------------------------------------------------- sprites

struct VPlaced : V { nointerpolation float4 e : TEXCOORD4; nointerpolation float4 g : TEXCOORD5; };   // e.x: distance in the world, 0 on the glass

VPlaced VSSpriteFx(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    VPlaced o;
    float4 A = Row(inst, 0), B = Row(inst, 1), C = Row(inst, 2), D = Row(inst, 3);
    float2 q = Quad[id];
    float2 uv = float2(q.x * 2.0 - 1.0, q.y);
    o.pos = ToClip(A.xy + Rot(uv * A.zw, B.x));
    o.a = float4(uv, A.zw);
    o.b = C;
    o.c = float4(B.y, B.z, B.w, D.x);
    o.d = float4(D.y, D.z, A.xy);
    o.e = Row(inst, 4); o.g = Row(inst, 5);
    return o;
}

float4 OrbPixel(V i)
{
    float r = length(i.a.xy);
    if (r >= 1.0) return 0;
    float core = max(i.c.y, 0.02);
    float px = 1.0 / max(i.a.z, 1.0);
    float disc = saturate((core - r) / px + 0.5);
    float x = saturate((r - core) / (1.0 - core));
    float halo = (1.0 - x) * (1.0 - x) / (1.0 + 14.0 * x * x);
    float3 col = Lin(i.b.rgb);
    float3 rgb = lerp(col, float3(1, 1, 1), disc * saturate(1.0 - r / core) * 0.6) * disc * 1.3 + col * halo * 0.6;
    return float4(rgb * i.b.a, disc * i.b.a * 0.5);
}

// A mote out of focus: an even disc with a slightly brighter rim and a clipped side, the way a lens draws it.
float4 BokehPixel(V i)
{
    float2 p = i.a.xy;
    float r = max(length(p), length(p - normalize(i.d.zw - Screen.xy * 0.5 + 1e-3) * 0.22));
    float px = 1.5 / max(i.a.z, 1.0);
    float disc = smoothstep(1.0, 1.0 - max(px, 0.14), r);
    float rim = smoothstep(0.55, 0.92, r) * disc;
    float grain = 0.88 + 0.24 * Noise4(p * 0.33 + i.c.w).a;
    float k = (0.45 * disc + 0.55 * rim) * grain * i.b.a;
    return float4(Lin(i.b.rgb) * k * 1.15, k * 0.25);
}

// Glass ground to powder at the point of impact: a star of fine white breaks round a small dark pit.
float4 CrushPixel(V i, float2 px)
{
    float2 p = i.a.xy;
    float r = length(p), ang = atan2(p.y, p.x);
    float4 n = Noise4(float2(ang * 0.477 + i.c.w, i.c.w * 3.7));
    float4 f = Noise4(p * i.a.z / 210.0 + i.c.w);
    float edge = 0.35 + 0.65 * n.r;
    float mask = saturate((edge - r) / 0.30);
    if (mask <= 0.0) return 0;
    float spoke = smoothstep(0.55, 0.80, Noise4(float2(ang * 1.9 + i.c.w, r * 0.22)).g);
    float grit = smoothstep(0.30, 0.55, f.b) * 0.5 + smoothstep(0.55, 0.85, f.a) * 0.7;
    float white = saturate(grit * mask + spoke * mask * 0.8 + smoothstep(0.5, 0.0, r) * 0.45);
    float3 col = lerp(Lin(i.b.rgb), float3(0.92, 0.94, 0.95), 0.75) * (0.45 + 0.75 * f.r);
    float a = white * mask * i.b.a;
    float3 rgb = col * a;
    float pit = smoothstep(0.20, 0.04, r) * i.c.y;
    rgb *= 1.0 - pit; a = a + (1.0 - a) * pit * i.b.a * 0.85;
    rgb += float3(2.0, 2.0, 2.0) * smoothstep(0.84, 0.95, f.g) * mask * i.b.a;
    return float4(rgb, a);
}

// A snow crystal: a hexagonal plate with six feathered arms, seen tilted.
float4 FlakePixel(V i)
{
    float2 p = i.a.xy;
    float tilt = max(i.c.y, 0.25);
    p.y /= tilt;
    float r = length(p);
    if (r >= 1.0) return 0;
    float ang = atan2(p.y, p.x);
    ang = abs(frac(ang * 0.95493 + 0.5) - 0.5) * 1.04720;   // folded into one half sextant
    float2 q = float2(cos(ang), sin(ang)) * r;
    float soft = max(1.6 / max(i.a.z, 1.0), i.d.x);
    float arm = abs(q.y) - 0.055 * (1.0 - q.x);
    float2 b = q - float2(0.42, 0.0);
    float s1 = abs(dot(b, float2(-0.866, 0.5))) - 0.030 * saturate(1.0 - length(b) * 2.4);
    s1 = dot(b, float2(0.5, 0.866)) < 0.34 && b.x > -0.02 ? s1 : 1.0;
    float2 c = q - float2(0.66, 0.0);
    float s2 = abs(dot(c, float2(-0.866, 0.5))) - 0.022;
    s2 = dot(c, float2(0.5, 0.866)) < 0.20 && c.x > -0.02 ? s2 : 1.0;
    float plate = dot(q, float2(0.866, 0.5)) - 0.24;
    float d = min(min(arm, s1), min(s2, plate));
    float m = smoothstep(soft, -soft, d) * smoothstep(1.0, 0.9, r);
    float rim = smoothstep(soft * 2.5, 0.0, abs(d));
    float glint = pow(saturate(0.5 + 0.5 * sin(Misc.x * 2.3 + i.c.w * 17.0)), 18.0);
    float3 col = Lin(i.b.rgb) * (0.55 + 0.45 * rim) + float3(2.4, 2.6, 2.8) * glint * m;
    float a = m * (0.62 + 0.30 * rim) * i.b.a;
    float halo = exp(-r * r * 6.0) * 0.12 * i.b.a;
    return float4(col * a + Lin(i.b.rgb) * halo, a);
}

// A bright pinpoint seen through a lens: a hot core with thin diffraction spikes.
float4 StarPixel(V i)
{
    float2 p = i.a.xy;
    float r = length(p);
    float spikes = 0.0;
    int n = i.c.y > 5.0 ? 3 : 2;
    for (int k = 0; k < n; k++)
    {
        float2 q = Rot(p, float(k) * 3.14159265 / float(n));
        spikes += saturate(1.0 - abs(q.x)) * saturate(1.0 - abs(q.x)) * exp(-abs(q.y) * i.a.z * 0.9);
        spikes += saturate(1.0 - abs(q.y)) * saturate(1.0 - abs(q.y)) * exp(-abs(q.x) * i.a.z * 0.9) * (n == 2 ? 1.0 : 0.0);
    }
    float core = exp(-r * r * 55.0), halo = exp(-r * r * 7.0) * saturate(1.0 - r);
    float3 col = Lin(i.b.rgb);
    float3 rgb = lerp(col, float3(1, 1, 1), core) * core * 1.8 + col * (halo * 0.35 + spikes * 0.55);
    return float4(rgb * i.b.a, core * i.b.a * 0.4);
}

// A spark caught mid-flight by the eye: a short streak, hottest at the head. Local +x is the direction of travel.
float4 StreakPixel(V i)
{
    float2 p = i.a.xy;
    float len = i.a.z, wid = i.a.w;
    float2 s = float2(p.x * len, p.y * wid);
    float head = len - wid;
    float t = clamp(s.x, -head, head);
    float d = length(s - float2(t, 0.0)) / wid;
    float k = saturate((t + head) / max(2.0 * head, 1.0));
    float core = saturate(1.0 - d * 3.2);
    float x = saturate(d);
    float halo = (1.0 - x) * (1.0 - x) / (1.0 + 9.0 * x * x);
    float3 col = Lin(i.b.rgb);
    float3 rgb = lerp(col, float3(1.0, 0.9, 0.7), core * k * k) * core * (0.25 + 1.9 * k * k) + col * halo * 0.55 * (0.2 + k);
    return float4(rgb * i.b.a, core * k * i.b.a * 0.5);
}

// A whole candle: tallow pillar with its runs, the melt, the wick and the flame. Everything is in pillar radii, y up from the foot.
float4 CandlePixel(VPlaced i)
{
    float R = i.a.z / 4.2, H = i.e.y, x = i.a.x * 4.2, y = (1.0 - i.a.y) * i.a.w / R - 1.2;
    float seed = i.c.w, burn = i.c.y, tinted = i.c.z, flick = i.d.x, push = i.d.y, alpha = i.b.a, aa = 1.2 / R;
    float3 tint = Lin(i.b.rgb);
    float4 o = 0;

    // the pool of old wax it stands in, and its soft shadow
    float2 f = float2(x / 1.62, (y + 0.08) / 0.46);
    float foot = length(f) + (Noise4(float2(atan2(f.y, f.x) * 0.16, seed)).r - 0.5) * 0.5;
    o.a = 0.45 * smoothstep(1.7, 0.7, length(float2(x / 1.9, (y + 0.22) / 0.60)));
    float3 wax = lerp(float3(0.74, 0.60, 0.40), tint, 0.75 * tinted), melt = lerp(float3(1.0, 0.46, 0.12), tint, 0.8 * tinted);
    float pool = smoothstep(1.0 + 1.5 * aa, 1.0 - 1.5 * aa, foot);
    o = lerp(o, float4(wax * (float3(0.34, 0.24, 0.17) + 0.16 * smoothstep(0.70, 0.95, foot)) + float3(0.30, 0.07, 0.01) * smoothstep(0.2, 1.0, foot), 1.0), pool);

    // the pillar: not quite straight, its rim melted uneven
    float lip = (Noise4(float2(x * 0.16 + seed, seed * 0.7)).g - 0.5) * 0.55;
    float w = 1.0 + (Noise4(float2(seed, y * 0.05)).r - 0.5) * 0.14 + 0.22 * exp(-max(y, 0.0) * 1.8);
    float nx = clamp(x / w, -1.0, 1.0), nz = sqrt(saturate(1.0 - nx * nx));
    float top = H + lip - 0.30 * nz, bottom = -0.30 * nz;
    float body = smoothstep(aa, -aa, abs(x) - w) * smoothstep(-aa, aa, y - bottom) * smoothstep(aa, -aa, y - top);
    // runs of wax: a raised rope and the bead it set in
    float bump = 0.0, slope = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float4 r = Noise4(float2(seed * 1.31 + k * 0.273, k * 0.411 + seed));
        float cx = -0.78 + 0.52 * k + (r.r - 0.5) * 0.4, len = H * (0.10 + 0.75 * saturate(r.g * 1.5 - 0.35)), end = top - len;
        float rad = 0.12 + 0.10 * smoothstep(0.6, 0.0, abs(y - end)), yy = min(y - end, 0.0);
        float dd = length(float2(x - cx, yy)) / rad, m = saturate(1.0 - dd * dd) * step(y, top);
        slope += m > bump ? (x - cx) / rad * m : 0.0; bump = max(bump, m);
    }
    float3 n = normalize(float3(nx + slope * 0.9, -0.10, nz + 0.05));
    float key = saturate((dot(n, normalize(float3(KeyDir.xy, max(KeyDir.z, 0.35)))) + 0.35) / 1.35);
    float glow = burn * (0.86 + 0.14 * flick), under = H - y;
    float through = glow * exp(-max(under, 0.0) / 2.3);                   // the flame shining down through the wax
    float3 c = wax * (0.10 + 0.55 * key * key + 0.24 * bump) + wax * float3(0.55, 0.15, 0.03) * 0.55 * exp(-max(y, 0.0) / 2.4);   // and the fire round its foot
    c += melt * through * (0.35 + 0.75 * nz) * (0.9 + 0.35 * bump);
    c *= 1.0 - 0.30 * exp(-max(y - bottom, 0.0) * 2.5);
    o = lerp(o, float4(c, 1.0), body);
    // the melt on top, brimming with light
    float e = length(float2(x / w, (y - H - lip) / 0.30));
    float disc = smoothstep(1.0 + aa, 1.0 - aa, e);
    float3 liquid = lerp(wax * (0.45 + 0.4 * key), melt * 0.35 + float3(1.0, 0.62, 0.24) * 1.15 * (1.0 - 0.6 * tinted), glow * smoothstep(1.0, 0.55, e));
    o = lerp(o, float4(liquid, 1.0), disc);
    // the wick, curled over
    float wy = y - H - lip, wh = saturate(wy / 0.85), wx = x - 0.16 * wh * wh * (frac(seed * 3.7) > 0.5 ? 1.0 : -1.0);
    float wick = smoothstep(0.10 + aa, 0.10 - aa, abs(wx)) * step(0.0, wy) * smoothstep(0.85 + aa, 0.85 - aa, wy);
    o = lerp(o, float4(lerp(float3(0.012, 0.009, 0.008), float3(1.6, 0.30, 0.04), smoothstep(0.55, 1.0, wh) * saturate(0.3 + burn)), 1.0), wick);
    o *= alpha;
    if (burn < 0.01) return o;

    // the flame: a tall drop, clear and blue at its root, white-gold above, orange only at its skin
    float tall = (4.7 + 0.5 * flick) * burn, h = (wy - 0.30) / tall, hh = saturate(h);
    float fx = x - push * hh * hh - 0.10 * sin(hh * 5.0 - Misc.x * 9.0 + seed * 7.0) * hh;
    float wide = 1.42 * sqrt(burn) * pow(hh, 0.42) * pow(1.0 - hh, 0.80) + 1e-3;
    float in01 = 1.0 - abs(fx) / wide;
    if (h > 0.0 && h < 1.0 && in01 > 0.0)
    {
        float edge = smoothstep(0.0, 0.42, in01) * smoothstep(0.0, 0.05, h), heart = smoothstep(0.10, 0.80, in01);
        float3 fl = lerp(float3(1.0, 0.24, 0.02), float3(1.0, 0.66, 0.20), smoothstep(0.0, 0.40, in01));
        fl = lerp(fl, float3(1.0, 0.90, 0.58), heart * smoothstep(0.10, 0.34, h) * (1.0 - 0.55 * hh));
        fl = Retint(fl, i.b.rgb, tinted);
        float gas = smoothstep(0.30, 0.04, h);                          // unburnt gas round the wick: you see through it
        float br = edge * (1.0 - 0.72 * gas * heart) * lerp(1.55, 0.95, hh);
        o = float4(fl * br, br * 0.72) * alpha + o * (1.0 - saturate(br * 0.80 * alpha));
        o.rgb += float3(0.03, 0.13, 0.65) * gas * edge * (1.0 - heart) * alpha * (1.0 - tinted);
    }
    // the air round it
    float2 g = float2(x, wy - 0.38 * tall) / float2(3.0, 3.6);
    float air = exp(-dot(g, g) * 2.2) * saturate(1.0 - dot(i.a.xy, i.a.xy) * 0.9);
    o.rgb += melt * air * 0.34 * glow * alpha;
    return o;
}

float4 PSSpriteFx(VPlaced p) : SV_Target
{
    V i = (V)p;
    float2 px = i.pos.xy * Misc.w;
    int style = int(i.c.x + 0.5);
    float4 o;
    if (style == 1) o = CrushPixel(i, px);
    else if (style == 2) o = FlakePixel(i);
    else if (style == 3) o = StarPixel(i);
    else if (style == 4) o = StreakPixel(i);
    else if (style == 7) o = BokehPixel(i);
    else if (style == 8) o = CandlePixel(p);
    else o = OrbPixel(i);
    return o * Seen(px, p.e.x, 0.06);
}

// ---------------------------------------------------------------- script: whispered letters

// ScriptFont's numbers: cells across and down, a cell's corner and size (x-heights), and the distance the field reaches
static const float2 ScCells = float2(8, 6), ScMin = float2(-1.0, -2.55), ScSize = float2(3.3, 4.2);
static const float ScReach = 0.65;

V VSScript(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    V o;
    float4 A = Row(inst, 0), B = Row(inst, 1);
    float2 q = float2(Quad[id].x, Quad[id].y * 0.5 + 0.5), at = ScMin + q * ScSize;
    o.pos = ToClip(A.xy + A.zw * at.x + B.xy * at.y);
    float2 cell = float2(fmod(B.z, ScCells.x), floor(B.z / ScCells.x));
    o.a = float4((cell + q) / ScCells, B.w, Row(inst, 4).x);
    o.b = Row(inst, 2); o.c = Row(inst, 3);
    o.d = float4(Row(inst, 4).yz, 0, 0);
    return o;
}

float4 PSScript(V i) : SV_Target
{
    float f = ScriptTex.SampleLevel(Clamp_, i.a.xy, 0.0).r;
    if (f <= 0.004) return 0;
    float d = (1.0 - f) * ScReach, unit = max(i.d.x, 1.0);
    float halfW = i.c.x, soft = i.c.y, presence = i.c.z;
    float window = smoothstep(0.0, 0.25, f);
    // it gathers out of the mist and thins back into it in broad patches, never along its own strokes
    float mist = Noise4(i.pos.xy * Misc.w / (unit * 9.0) + i.a.w).r;
    float a = smoothstep(0.0, 1.0, saturate(presence * 1.6 - 0.6 * mist)) * i.b.a * Seen(i.pos.xy * Misc.w, i.d.y, 0.12);
    if (i.a.z > 0.5) { float s = d / 0.24; float k = exp(-s * s) * window * a; return float4(Lin(i.b.rgb) * k * 0.4, k); }
    float aa = 0.75 / unit, e = aa + soft;
    float core = (1.0 - smoothstep(halfW - e * 0.5, halfW + e, d)) / (1.0 + 2.6 * soft);
    float g = d / (0.13 + 0.5 * soft);
    float halo = exp(-g * g) * window * 0.30 * i.c.w / (1.0 + 1.5 * soft);
    return float4(Lin(i.b.rgb) * (core * 1.15 + halo) * a, core * 0.80 * a);
}

// ---------------------------------------------------------------- soft matter (half resolution): flame and smoke

// Soot glowing at a temperature: dull red, orange, yellow, then nearly white. t 0..1.
float3 FireRamp(float t)
{
    float3 c = lerp(float3(0.10, 0.004, 0.0), float3(0.62, 0.045, 0.002), saturate(t * 4.0));
    c = lerp(c, float3(1.0, 0.24, 0.008), saturate((t - 0.25) * 4.0));
    c = lerp(c, float3(1.0, 0.55, 0.07), saturate((t - 0.50) * 4.2));
    c = lerp(c, float3(1.0, 0.86, 0.42), saturate((t - 0.74) * 4.5));
    return c;
}

// A colour override keeps the fire's brightness structure and swaps its hue.
float3 Retint(float3 fire, float3 tint, float amount)
{
    if (amount <= 0.0) return fire;
    float l = Max3(fire);
    float3 t = Lin(tint) * l * 1.1;
    return lerp(fire, t, amount);
}

float4 FlamePixel(V i, float2 px)
{
    float h = saturate(0.5 - 0.5 * i.a.y);                     // 0 at the wick, 1 at the tip
    float seed = i.c.w, t = Misc.x;
    float x = i.a.x;
    float4 w = Noise4(float2(seed * 0.37, h * 0.55 - t * 0.9 + seed));
    float turb = lerp(0.22, 1.0, saturate((i.a.z - 7.0) / 26.0));     // a small flame burns smooth, a large one boils
    x += (w.r - 0.5) * 1.1 * h * turb + sin(h * 4.0 - t * 6.0 + seed * 9.0) * 0.09 * h;
    float4 n = Noise4(float2(x * i.a.z / 130.0 + seed, h * i.a.w / 120.0 - t * 1.9));
    float4 m = Noise4(float2(x * i.a.z / 52.0 - seed, h * i.a.w / 55.0 - t * 3.4));
    float shape = sqrt(saturate(h * 5.0 + 0.18)) * pow(saturate(1.0 - h), 0.62);
    float dens = 1.0 - abs(x) / max(shape, 0.02) + ((n.r - 0.5) * 1.7 + (m.g - 0.5) * 0.9) * (0.25 + h) * turb;
    dens *= smoothstep(0.0, 0.10, h + 0.06) * smoothstep(1.0, 0.80, abs(i.a.x)) * smoothstep(1.0, 0.86, h);
    if (dens <= 0.0) return 0;
    float temp = saturate(smoothstep(0.0, 0.85, dens) * (1.08 - 0.62 * h) * i.c.y);
    float3 col = Retint(FireRamp(temp), i.b.rgb, i.c.z);
    float a = smoothstep(0.0, 0.60, dens) * i.b.a * 0.90;
    float3 rgb = col * a * (0.55 + 0.9 * temp);
    // unburnt gas just above a wick is dark
    float cone = smoothstep(0.34, 0.06, abs(x)) * smoothstep(0.05, 0.14, h) * smoothstep(0.36, 0.16, h) * (1.0 - turb) * 1.25;
    rgb *= 1.0 - 0.6 * saturate(cone); a *= 1.0 - 0.3 * saturate(cone);
    // the root of a clean flame burns blue
    float blue = (1.0 - turb) * smoothstep(0.22, 0.0, h) * smoothstep(0.45, 0.9, abs(x) / max(shape, 0.02)) * saturate(dens * 3.0);
    rgb += float3(0.02, 0.10, 0.55) * blue * i.b.a * (1.0 - i.c.z);
    return float4(rgb, a * 0.86);
}

float4 SmokePixel(V i, float2 px)
{
    float2 p = i.a.xy;
    float seed = i.c.w, t = Misc.x;
    float4 w = Noise4(p * 0.22 + float2(seed, seed * 1.7 - t * 0.04));
    float2 q = p + (w.rg - 0.5) * 0.55;
    float4 n = Noise4(q * 0.34 + float2(seed * 3.0, -t * 0.07));
    float4 m = Noise4(q * 0.91 + float2(-seed, -t * 0.13));
    float woolly = i.c.z;   // smoke off a fire: broad soft folds instead of clots
    float dens = saturate((1.0 - dot(q, q)) * 1.25 + (n.r - 0.55) * lerp(1.7, 1.0, woolly) + (m.g - 0.5) * lerp(0.7, 0.3, woolly));
    dens *= saturate(1.0 - dot(p, p));
    if (dens <= 0.003) return 0;
    float wisp = Noise4(q * 1.9 + float2(seed, -t * 0.19)).g;
    float a = smoothstep(0.0, 0.95, dens) * i.b.a * lerp(saturate(0.35 + 1.5 * (wisp - 0.3)), 0.55 + 0.5 * wisp, woolly);
    // shade: denser toward the light side is self-shadowing; the underside takes the fire's orange
    float toward = Noise4((q + KeyDir.xy * 0.18) * 0.34 + float2(seed * 3.0, -t * 0.07)).r;
    float shade = saturate(0.55 + (n.r - toward) * 2.4 - KeyDir.y * p.y * 0.2);
    float3 col = Lin(i.b.rgb) * (0.45 + 1.1 * shade);
    col += float3(0.55, 0.16, 0.02) * i.c.y * saturate(p.y * 0.8 + 0.35) * saturate(1.3 - dens) ;
    return float4(col * a, a);
}

float4 FireRingPixel(VPlaced i, float2 px);

float4 PSSoftFx(VPlaced p) : SV_Target
{
    V i = (V)p;
    float2 px = i.pos.xy * Misc.w;
    float4 o;
    if (int(i.c.x + 0.5) == 9) return FireRingPixel(p, px);
    if (int(i.c.x + 0.5) == 5) o = FlamePixel(i, px);
    else o = SmokePixel(i, px);
    return o * Seen(px, p.e.x, 0.35);
}

// ---------------------------------------------------------------- broken pane facets

V VSFacet(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    V o;
    float4 A = Row(inst, 0), B = Row(inst, 1);
    uint tri = id / 3, corner = id % 3;
    uint k = corner == 2 ? (tri + 1) % 8 : tri;
    float4 pair = Row(inst, 2 + k / 2);
    float2 v = (k & 1) != 0 ? pair.zw : pair.xy;
    float2 p = corner == 0 ? A.xy : v;
    o.pos = ToClip(p);
    o.a = float4(corner == 0 ? 1.0 : 0.0, A.zw, B.x);
    uint tint = uint(B.w);
    o.b = float4(B.y, B.z, 0, 0);
    o.c = float4(float(tint & 255), float((tint >> 8) & 255), float((tint >> 16) & 255), 0) / 255.0;
    o.d = 0;
    return o;
}

float4 PSFacet(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float w = i.a.x;
    float2 tilt = i.a.yz;
    float alpha = i.a.w, sheen = i.b.x, tone = i.b.y;
    float2 grad = float2(ddx(w), ddy(w));
    float gl = length(grad);
    float edge = saturate(1.0 - w / max(gl * 1.7, 1e-5));
    float2 outward = gl > 1e-6 ? -grad / gl : float2(0, -1);
    float facing = dot(outward, KeyDir.xy);
    float3 n = normalize(float3(tilt * 0.035, 1.0));
    float3 r = float3(2.0 * n.z * n.x, 2.0 * n.z * n.y, 2.0 * n.z * n.z - 1.0);
    float fres = 0.04 + 0.96 * pow(1.0 - saturate(n.z), 3.0);
    float3 tint = Lin(i.c.rgb);
    float3 rgb = 0; float a = 0;
    if (Misc.y > 0.5)
    {
        // behind a tilted piece the world steps sideways; near its edges the bevel bends it further
        float2 off = tilt - outward * edge * 5.0;
        float3 s = float3(Scene(px + off * 1.10, 0.0).r, Scene(px + off, 0.0).g, Scene(px + off * 0.90, 0.0).b);
        s *= lerp(float3(1, 1, 1), tint * 1.2 + 0.35, 0.03 * tone);
        a = alpha;
        rgb = s * a;
    }
    float3 refl = Env(r) * (fres + sheen * 0.16) * alpha * (0.12 + 0.88 * saturate(Luma(Scene(px, 5.0)) * 4.0));       // by night there is little to mirror
    rgb += refl;
    // the broken edge: a hairline that flashes on the lit side and shadows on the other
    float e = edge * saturate(alpha * 1.6);
    float bright = pow(saturate(facing), 2.0) * (0.35 + tone);
    rgb = rgb * (1.0 - e * saturate(-facing) * 0.55) + (float3(0.9, 0.94, 0.95) * bright + tint * 0.10) * e;
    a = a + (1.0 - a) * e * saturate(0.25 - facing) * 0.55;
    return float4(rgb, a);
}

// ---------------------------------------------------------------- tumbling shards (extruded 3D quads)

V VSShard(uint id : SV_VertexID, uint inst : SV_InstanceID)
{
    V o;
    float4 A = Row(inst, 0), B = Row(inst, 1), P = Row(inst, 2), Q = Row(inst, 3), C = Row(inst, 4), S = Row(inst, 5);
    float2 v[4] = { P.xy, P.zw, Q.xy, Q.zw };
    uint tri = id / 3, c = id % 3;
    float th = A.w * 0.5;
    float3 p, nrm;
    float3 bary = float3(c == 0, c == 1, c == 2);
    float face = 0;
    if (tri < 4)   // the two faces
    {
        float z = tri < 2 ? th : -th;
        uint k = c == 0 ? 0 : ((tri & 1) == 0 ? c : c + 1);
        p = float3(v[k], z);
        nrm = float3(0, 0, tri < 2 ? 1 : -1);
    }
    else           // the broken sides
    {
        uint s = (tri - 4) / 2;
        float2 a = v[s], b = v[(s + 1) & 3];
        bool second = ((tri - 4) & 1) != 0;
        float2 e = second ? (c == 0 ? b : c == 1 ? b : a) : (c == 0 ? a : c == 1 ? b : a);
        float z = second ? (c == 0 ? -th : c == 1 ? th : th) : (c == 0 ? -th : c == 1 ? -th : th);
        p = float3(e, z);
        float2 d = b - a;
        nrm = normalize(float3(d.y, -d.x, 0));
        face = 1;
    }
    float3 sn = sin(B.xyz), cs = cos(B.xyz);
    float3x3 Rx = { 1, 0, 0, 0, cs.x, -sn.x, 0, sn.x, cs.x };
    float3x3 Ry = { cs.y, 0, sn.y, 0, 1, 0, -sn.y, 0, cs.y };
    float3x3 Rz = { cs.z, -sn.z, 0, sn.z, cs.z, 0, 0, 0, 1 };
    float3x3 R = mul(Rz, mul(Ry, Rx));
    float3 wp = mul(R, p), wn = mul(R, nrm);
    float persp = 1.0 / (1.0 - wp.z * 0.08);
    o.pos = wn.z > 0.0 ? ToClip(A.xy + wp.xy * A.z * persp) : float4(2, 2, 2, 1);   // convex: the facing sides never overlap
    o.a = float4(wn, face);
    o.b = float4(bary, B.w);
    o.c = C;
    o.d = float4(A.z, S.x, p.z / max(th, 1e-3), S.y);
    return o;
}

float4 PSShard(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float3 n = normalize(i.a.xyz);
    float side = i.a.w;
    float3 r = float3(2.0 * n.z * n.x, 2.0 * n.z * n.y, 2.0 * n.z * n.z - 1.0);
    float fres = 0.04 + 0.96 * pow(1.0 - saturate(n.z), 4.0);
    float3 tint = Lin(i.c.rgb);
    float alpha = i.b.w * i.c.a * Seen(px, i.d.w, 0.05);
    float3 through = Misc.y > 0.5 ? Scene(px - n.xy * i.d.x * 1.1, 0.0) : float3(0.06, 0.07, 0.08);
    float3 col = through * lerp(float3(0.93, 0.98, 0.95), tint + 0.35, 0.25);
    col = lerp(col, Env(r), saturate(fres + 0.06));
    float glint = pow(saturate(dot(r, normalize(KeyDir.xyz))), 60.0);
    col += float3(3.0, 2.9, 2.8) * glint;
    // thick edges pipe light: a bright greenish-white band on the broken sides
    col = lerp(col, col * 0.45 + (float3(0.55, 0.78, 0.70) * 0.55 + tint * 0.35) * (0.35 + saturate(dot(n, KeyDir.xyz))), side);
    float fw = fwidth(i.b.x) + fwidth(i.b.y) + 1e-4;
    float edge = side > 0.5 ? 0.0 : saturate(1.0 - min(i.b.x, i.b.y) / (fw * 1.2));
    col += edge * 0.25;
    float a = alpha * (Misc.y > 0.5 ? 0.97 : saturate(fres + 0.25 + side * 0.4 + glint));
    return float4(col * a, a);
}

// ---------------------------------------------------------------- full-screen styles

// ---- afflictions ----

float SMin(float a, float b, float k) { float h = saturate(0.5 + 0.5 * (b - a) / k); return lerp(b, a, h) - k * h * (1.0 - h); }

float4 Drained(float2 px, float amount, float sag, float alpha)
{
    float2 q = (px - Screen.xy * 0.5) / (Screen.xy * 0.5);
    float edge = saturate(length(q) * 0.90 - 0.22);
    float k = alpha * saturate(amount * (0.55 + 0.45 * edge));
    if (Misc.y < 0.5) return float4(float3(0.012, 0.012, 0.014) * k * edge, k * edge);
    float drag = sag * 34.0 * edge * Screen.y / 1080.0;
    float lod = 0.2 + 2.6 * edge;
    float3 s = Scene(px, lod) * 0.50 + Scene(px - float2(0, drag), lod + 0.6) * 0.30 + Scene(px - float2(0, drag * 2.3), lod + 1.2) * 0.20;
    float l = Luma(s);
    s = lerp(s, l * float3(0.90, 0.93, 0.99), 0.92);
    s *= 1.0 - edge * 0.55;
    return float4(s * k, k);
}

// signed distance (px, negative inside) to the liquid: a sheet along the top, its drips, and the standing pool
float GooField(float2 px, float grow, float pool)
{
    float unit = Screen.y / 1080.0, t = Misc.x;
    float x = px.x / unit;
    float base = Screen.y * 0.040 * grow * saturate(0.25 + 1.6 * Noise4(float2(x / 610.0, 0.37)).r);
    float d = px.y - base;
    float cell = 118.0;
    float first = floor(x / cell);
    for (int k = -1; k <= 1; k++)
    {
        float id = first + k;
        float h = Hash(float2(id, 3.0));
        if (h < 0.34) continue;
        float cx = (id + 0.25 + 0.5 * Hash(float2(id, 11.0))) * cell * unit;
        float r = (6.0 + 13.0 * Hash(float2(id, 17.0))) * unit;
        float len = Screen.y * (0.025 + 0.22 * pow(Hash(float2(id, 23.0)), 2.0)) * grow * (0.88 + 0.12 * sin(t * 0.45 + id * 2.1));
        float tip = base + len;
        float along = clamp(px.y, 0.0, tip);
        float neck = r * lerp(0.95, 0.42, saturate(along / max(tip, 1.0)));      // thins as it stretches
        float drip = length(px - float2(cx, along)) - neck;
        float bead = length(px - float2(cx, tip)) - r * 0.82;
        d = SMin(d, SMin(drip, bead, 7.0 * unit), 18.0 * unit);
    }
    if (pool > 0.001)
    {
        float surf = Screen.y * (1.0 - pool * grow) + (9.0 * sin(x / 150.0 + t * 0.7) + 5.0 * sin(x / 61.0 - t * 1.1) + 26.0 * (Noise4(float2(x / 900.0 + t * 0.006, 0.71)).r - 0.5)) * unit;
        d = SMin(d, surf - px.y, 24.0 * unit);
    }
    return d;
}

float4 ThickLiquid(float2 px, float grow, float pool, float opacity, float gloss, float3 tint, float alpha)
{
    float unit = Screen.y / 1080.0;
    float d = GooField(px, grow, pool);
    if (d > 2.0) return 0;
    float2 g = float2(GooField(px + float2(2, 0), grow, pool) - d, GooField(px + float2(0, 2), grow, pool) - d);
    float2 n = g / max(length(g), 1e-3);                                            // out of the liquid
    float thick = saturate(-d / (26.0 * unit));
    float lip = exp(-abs(d + 6.0 * unit) / (4.0 * unit));
    float spec = pow(saturate(dot(n, normalize(float2(-0.45, -0.9)))), 3.0) * lip * gloss;
    float4 v = Noise4(float2(px.x / 190.0, px.y / 520.0 - Misc.x * 0.018) / unit);
    float3 body = tint * (0.45 + 0.55 * thick + 0.55 * (v.r - 0.5)) * (1.0 - 0.35 * lip);
    float cover = smoothstep(1.5, -1.5, d);
    float3 rgb = body;
    float a = opacity;
    if (Misc.y > 0.5 && opacity < 0.95)
    {
        float2 bend = n * (1.0 - thick) * 26.0 * unit + (v.gb - 0.5) * 12.0 * unit;
        float3 seen = Scene(px + bend, 0.4 + 1.6 * thick) * lerp(float3(1, 1, 1), saturate(tint * 1.7), 0.75);
        rgb = lerp(seen, body, opacity);
        a = 1.0;
    }
    a = max(a, spec);
    float k = cover * alpha;
    return float4((rgb * a + spec * (tint * 0.6 + 0.4)) * k, a * k);
}

// The blindfold's relief: long folds pulled sideways to the knot, closing up as they go. x from the middle, v up from the hem, in screen heights.
float Folds(float x, float v, float seed)
{
    float s = v * (1.0 + 0.45 * x * x) + 0.05 * sin(x * 1.9 + seed) + 0.018 * sin(x * 4.3 - seed * 2.0);
    float a = sin(s * 11.0 + seed * 3.0 + 1.3 * sin(x * 1.3 + s * 3.1 + seed)), b = sin(s * 24.0 - seed * 2.0 + 1.7 * sin(x * 2.2 - s * 4.0));
    return 0.5 + 0.34 * a + 0.13 * b * (0.5 + 0.5 * sin(x * 2.7 + seed * 4.0));
}

float4 PSScreenFx(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    int style = int(i.a.x + 0.5);
    float alpha = i.a.y, p0 = i.a.z, p1 = i.a.w;
    float3 col = Lin(i.c.rgb);
    float t = Misc.x;
    float shortSide = min(Screen.x, Screen.y);
    float4 o = 0;
    if (style == 0)        // a wash: light adds, shade covers
    {
        float l = Luma(i.c.rgb);
        float k = alpha * i.c.a;
        float light = smoothstep(0.25, 0.65, l);
        float2 q = (px - Screen.xy * 0.5) / Screen.y;
        float fall = 1.0 - 0.35 * saturate(dot(q, q));
        o = float4(col * k * lerp(1.0, fall, light), k * lerp(1.0, 0.35, light));
    }
    else if (style == 1)   // vignette: the lens falloff, rounded, with a little living unevenness
    {
        float T = max(p0 * shortSide * 1.75, 1.0);
        float ex = saturate(1.0 - min(px.x, Screen.x - px.x) / T), ey = saturate(1.0 - min(px.y, Screen.y - px.y) / T);
        float m = 1.0 - (1.0 - ex * ex) * (1.0 - ey * ey);
        float n = Noise4(px / 900.0 + float2(t * 0.013, -t * 0.009)).r;
        m = saturate(m * (0.86 + 0.28 * n));
        float k = alpha * i.c.a * m * (2.0 - m);
        o = float4(col * k, k);
    }
    else if (style == 2)   // a pressure wave: seen only by the way it bends what is behind it
    {
        float2 q = px - i.b.xy;
        float r = max(length(q), 1e-3);
        float x = (r - i.b.z) / max(i.b.w, 1.0);
        float env = exp(-x * x * 1.6);
        if (env * alpha < 0.004) return 0;
        float2 dir = q / r;
        float bend = -x * env * 2.3 * p0;
        float crest = exp(-(x + 0.35) * (x + 0.35) * 14.0), trough = exp(-(x - 0.45) * (x - 0.45) * 9.0);
        float k = saturate(env * alpha * 1.6);
        if (Misc.y > 0.5)
        {
            float3 s = float3(Scene(px + dir * bend * 1.10, 0.0).r, Scene(px + dir * bend, 0.0).g, Scene(px + dir * bend * 0.90, 0.0).b);
            s *= 1.0 - trough * 0.30 * alpha;
            o = float4(s * k, k);
        }
        o.rgb += col * (crest * 0.55 + env * 0.05) * alpha * i.c.a;
    }
    else if (style == 3)   // a blindfold: heavy cloth drawn down over the eyes. p0 how far down (1 = tied), p1 its swing, b.x seed
    {
        float unit = Screen.y / 1080.0, seed = i.b.x;
        float x = (px.x - Screen.x * 0.5) * Screen.w, y = px.y * Screen.w;
        float bridge = exp(-x * x * 26.0);                                       // it rides up over the nose, and up again to the knot
        float hem = lerp(-0.16, 0.845, p0) + p1 * (0.5 + x) * 0.05 - 0.040 * bridge - 0.030 * x * x + (Noise4(float2(x * 0.45 + seed, 0.3)).r - 0.5) * 0.030;
        float v = hem - y;                                                       // up from the hem, travelling with the cloth
        if (v < -0.16) return 0;
        if (v < 0.0)                                                             // the gap underneath: only the cloth's soft shadow
        {
            float s = exp(v * 24.0) * 0.62 * alpha;
            return float4(0, 0, 0, s);
        }
        float e = 0.008, h = Folds(x, v, seed), hy = Folds(x, v + e, seed), hx = Folds(x + e, v, seed);
        float lit = saturate(0.26 + (h - hy) * 6.5 + (hx - h) * 2.0);             // light from above and a little to the side
        float crease = smoothstep(0.50, 0.12, h);
        // the hem: turned over and stitched
        float roll = smoothstep(0.034, 0.028, v), lip = exp(-pow((v - 0.006) / 0.005, 2.0));
        float seam = exp(-pow((v - 0.031) / 0.0022, 2.0));
        float stitch = smoothstep(0.35, 0.55, abs(frac(x * 34.0) - 0.5) * 2.0) * exp(-pow((v - 0.023) / 0.0018, 2.0));
        // the weave, close to the eye and so only half in focus
        float2 th = float2(px.x + v * 60.0 * unit, v * Screen.y) / (4.2 * unit);
        float weave = sin(th.x * 3.14159) * sin(th.y * 3.14159);
        float slub = Noise4(float2(px.x / (900.0 * unit), v * 26.0)).a - 0.5;
        float shade = (0.05 + 0.80 * lit) * (1.0 - 0.70 * crease) * (1.0 + 0.10 * weave + 0.22 * slub);
        shade = shade * (1.0 - 0.35 * seam) + roll * 0.10 + lip * 0.22 + stitch * 0.30;
        float3 cloth = col * shade;
        // stretched thin it lets a little of the world through; doubled in a crease or at the hem, almost none
        float thin = lerp(0.135, 0.035, crease) * lerp(1.0, 0.45, roll) * lerp(1.0, 0.50, smoothstep(0.35, 1.05, abs(x))) * (1.0 + 0.16 * weave);
        float edge = smoothstep(0.0, 1.6 * unit * Screen.w, v);
        if (Misc.y > 0.5)
        {
            float3 seen = Scene(px, 2.6) * 0.6 + Scene(px + 14.0 * unit, 3.8) * 0.4;
            cloth += lerp(seen, Luma(seen).xxx, 0.55) * thin;
            o = float4(cloth, 1.0);
        }
        else o = float4(cloth, 1.0 - thin);
        o *= alpha * edge;
    }
    else if (style == 5)   // light or gloom leaning in from the edges of a rectangle, falling off like real spill and never quite still
    {
        float2 lo = i.b.xy, hi = i.b.zw;
        if (px.x < lo.x || px.y < lo.y || px.x > hi.x || px.y > hi.y) return 0;
        int flags = int(p0 + 0.5);
        float2 ext = max(hi - lo, 1.0);
        float2 s0 = saturate((px - lo) / ext), s1 = saturate((hi - px) / ext);
        float keep = 1.0;
        if ((flags & 1) != 0) keep *= 1.0 - s1.y * s1.y;
        if ((flags & 2) != 0) keep *= 1.0 - s0.y * s0.y;
        if ((flags & 4) != 0) keep *= 1.0 - s1.x * s1.x;
        if ((flags & 8) != 0) keep *= 1.0 - s0.x * s0.x;
        float m = 1.0 - keep;
        if (p1 > 0.5)      // firelight: it comes from below, so the sides only catch it low down
            m = max(pow(s0.y, 2.4), pow(max(s0.x, s1.x), 6.0) * s0.y * s0.y);
        float4 n = Noise4(float2(px.x / 640.0, px.y / 520.0 - t * 0.11));
        float4 f = Noise4(float2(px.x / 260.0 + t * 0.05, px.y / 210.0 - t * 0.33));
        m *= 0.70 + 0.42 * n.r + 0.18 * f.g * p1;
        float k = saturate(alpha * i.c.a * m);
        float light = smoothstep(0.10, 0.45, Luma(i.c.rgb));
        o = float4(col * k, k * lerp(1.0, 0.30, light));
    }
    else if (style == 7)   // under water: the world ripples, loses its red, is crossed by caustics, and mirrors itself just under the surface
    {
        if (Misc.y < 0.5) return 0;
        float x = clamp(px.x * Screen.z * 256.0 - 0.5, 0.0, 254.999);
        int k = int(x), row = int(Misc2.x);
        float surf = lerp(Inst.Load(int3(512 + k, row, 0)).x, Inst.Load(int3(513 + k, row, 0)).x, x - k);
        float d = px.y - surf;
        if (d < -1.0) return 0;
        float unit = Screen.y / 1080.0;
        float depth = max(d, 0.0) / unit;
        float4 a = Noise4(float2(px.x / 260.0 + t * 0.035, px.y / 150.0 - t * 0.09) / unit);
        float4 b = Noise4(float2(px.x / 97.0 - t * 0.06, px.y / 71.0 + t * 0.11) / unit);
        float2 off = ((float2(a.r, a.g) - 0.5) * 20.0 + (float2(b.r, b.g) - 0.5) * 8.0) * unit * saturate(0.25 + depth / 60.0);
        float3 s = float3(Scene(px + off * 1.06, 0.6).r, Scene(px + off, 0.6).g, Scene(px + off * 0.94, 0.6).b);
        // total internal reflection in a thin band under the surface
        float mirror = exp(-depth / 16.0) * 0.65;
        s = lerp(s, Scene(float2(px.x + off.x * 2.0, surf - d * 0.8 - 2.0), 1.2), mirror);
        float thick = saturate(depth / 230.0);
        s *= lerp(float3(0.82, 0.94, 0.98), float3(0.34, 0.66, 0.80), thick);
        s += float3(0.004, 0.030, 0.045) * thick;
        float c1 = Noise4(float2(px.x / 330.0 + t * 0.021, px.y / 190.0 + t * 0.033) / unit + (a.rg - 0.5) * 0.12).b;
        float c2 = Noise4(float2(px.x / 250.0 - t * 0.027, px.y / 150.0 - t * 0.018) / unit + (b.rg - 0.5) * 0.08).b;
        float caustic = pow(saturate(min(c1, c2) * 1.75), 5.0);
        s += col * caustic * 0.34 * exp(-depth / 190.0);
        float kk = alpha * saturate(d + 1.0);
        o = float4(s * kk, kk);
    }
    else if (style == 6)   // the mind's lens: 0 memory swirling loose, 1 panic pounding at the edges, 2 a charmed, hazed bloom
    {
        if (Misc.y < 0.5) return 0;
        int mode = int(p1 + 0.5);
        float2 c = i.b.xy, q = px - c;
        float R = max(i.b.z, 1.0);
        float r = length(q) / R;
        float ang = atan2(q.y, q.x);
        if (mode == 0)
        {
            float turn = p0 * exp(-r * r * 1.7) + p0 * 0.10 * sin(ang * 3.0 + r * 8.0 - t * 1.3) * saturate(r * 2.0);
            // what you were looking at a moment ago is still partly there: three exposures, each turned a little further
            float3 s0 = Scene(c + Rot(q, turn), 0.6 * saturate(r));
            float3 s1 = Scene(c + Rot(q, turn * 2.2) * 1.012, 1.6 * saturate(r));
            float3 s2 = Scene(c + Rot(q, -turn * 0.8) * 0.988, 1.0);
            float3 s = s0 * 0.52 + s1 * 0.27 + s2 * 0.21;
            float l = Luma(s);
            s = lerp(s, float3(l, l, l) * float3(0.96, 0.98, 1.06), 0.55);
            float k = alpha * saturate(0.30 + 0.75 * saturate(1.25 - r));
            o = float4(s * k, k);
        }
        else if (mode == 1)
        {
            float beat = i.b.w;                       // 0..1, the pulse
            float edge = saturate((r - 0.18) * 1.5);
            float zoom = (0.010 + 0.028 * beat) * p0 * edge;
            float2 dir = q;
            float jit = (Noise4(float2(ang * 2.0, t * 1.7)).r - 0.5) * 0.012 * p0 * edge;
            float3 s;
            s.r = Scene(c + Rot(dir, jit) * (1.0 - zoom * 1.6), 0.5 * edge).r;
            s.g = Scene(c + Rot(dir, jit) * (1.0 - zoom * 0.7), 0.5 * edge).g;
            s.b = Scene(c + Rot(dir, jit) * (1.0 + zoom * 0.3), 0.5 * edge).b;
            s = s * 0.72 + Scene(c + dir * (1.0 - zoom * 3.0), 1.5 * edge) * 0.28;
            s *= 1.0 - edge * (0.22 + 0.28 * beat) * p0;
            s *= lerp(float3(1, 1, 1), col * 0.8 + 0.6, edge * 0.45);
            float k = alpha * saturate(edge * 1.6);
            o = float4(s * k, k);
        }
        else
        {
            // halation: every bright thing bleeds a warm glow, the way a diffusion filter or a dazed eye sees it
            float3 wide = Scene(px, 5.5) * 0.55 + Scene(px + float2(9, 6), 3.5) * 0.45;
            float3 glow = max(wide - 0.06, 0.0) * (col * 1.5 + 0.25);
            float breathe = 0.85 + 0.15 * sin(t * 1.4);
            float soft = saturate(r * 0.9 - 0.25);
            float3 near_ = Scene(px, 2.2 * soft);
            float k = alpha * soft * 0.85;
            o = float4(near_ * k + (glow * 0.75 + col * 0.018) * alpha * p0 * breathe, k);
        }
    }
    else if (style == 8)   // afflictions, by mode (p1): 1 strength draining, 2 a thick liquid
    {
        int mode = int(p1 + 0.5);
        if (mode == 1) return Drained(px, p0, i.b.w, alpha);
        return ThickLiquid(px, p0, i.b.x, i.b.y, i.b.z, col, alpha * i.c.a);
    }
    else                    // heat haze above a fire: rising cells of thinner air
    {
        float h = max(p0, 1.0);
        float d = Screen.y - px.y;
        // no line above: here it reaches higher, there less, and it drifts
        h *= 0.35 + 0.65 * Noise4(float2(px.x / 900.0 + t * 0.021, t * 0.047)).r;
        float m = smoothstep(h, h * 0.35, d) * smoothstep(0.0, h * 0.30, d) * alpha;
        if (m < 0.004 || Misc.y < 0.5) return 0;
        float4 n = Noise4(float2(px.x / 190.0, px.y / 240.0 + t * 0.85));
        float4 f = Noise4(float2(px.x / 71.0, px.y / 90.0 + t * 1.7));
        float2 off = (float2(n.r, n.g) - 0.5) * 7.0 + (float2(f.r, f.g) - 0.5) * 3.5;
        float k = saturate(m * 2.2) * saturate(length(off * m) * 1.2);
        o = float4(Scene(px + off * m, 0.0) * k, k);
    }
    return o;
}

// ---------------------------------------------------------------- the fire along the edges

float4 FireProfile(float s, int first, int count)
{
    float x = clamp(s * count - 0.5, 0.0, count - 1.001);
    int i = int(x);
    int row = int(Misc2.x);
    return lerp(Inst.Load(int3(first + i, row, 0)), Inst.Load(int3(first + i + 1, row, 0)), x - i);
}

// The light of burning gas where it is dens thick, u flame-heights up. Hot and nearly opaque at the heart, red and thin at the edges.
float4 FlameBody(float dens, float u, float heat, float4 n2, float4 n3, float3 tint, float tintAmount)
{
    float flame = smoothstep(0.04, 0.95, dens);
    // folds: broad brighter and darker veils, never outlines
    float fold = (n2.r - 0.5) * 0.38 + (n3.g - 0.5) * 0.34 + (n3.b - 0.5) * 0.18;
    float temp = saturate(flame * (0.94 - 0.42 * saturate(u)) * heat + fold * flame);
    float3 col = Retint(FireRamp(temp), tint, tintAmount);
    float al = smoothstep(0.03, 0.62, dens) * (0.92 - 0.34 * saturate(u - 0.3));
    return float4(col * al * (0.45 + 0.95 * temp * temp), al * (0.45 + 0.38 * flame));
}

// One wall of fire: 'd' is the height above its base, 'along' the distance along it, both in pixels.
float4 FireWall(float d, float along, float4 prof, float unit, float intensity, float4 tint, float tintAmount)
{
    float H = prof.x;
    if (H < 2.0 || d > H * 2.3) return 0;
    float t = Misc.x;
    float u = d / H;
    float a = along / unit, y = d / unit;
    // the flow: every scale rises, the small ones faster, and the large swirls shear the small
    float4 w = Noise4(float2(a / 620.0, y / 520.0 - t * 0.62));
    a += (w.r - 0.5) * 150.0 * saturate(u + 0.25);
    y += (w.g - 0.5) * 70.0;
    float4 n1 = Noise4(float2(a / 330.0, y / 560.0 - t * 0.88));
    float4 n2 = Noise4(float2(a / 140.0 + 0.37, y / 250.0 - t * 1.75));
    float4 n3 = Noise4(float2(a / 57.0 + 0.71, y / 105.0 - t * 3.30));
    float turb = (n1.r - 0.5) * 1.55 + (n2.g - 0.5) * 0.95 + (n3.r - 0.5) * 0.42;
    float dens = (0.88 - u * 0.86) + turb * (0.55 + 1.10 * saturate(u));
    float4 o = 0;
    float flame = smoothstep(0.06, 0.78, dens);
    if (flame > 0.0)
    {
        o = FlameBody(dens, u, prof.y, n2, n3, tint.rgb, tintAmount);
    }
    // its light on the air in front of it
    float fade = saturate(1.0 - u / 2.3);
    float light = exp(-max(d, 0.0) / (H * 0.7)) * fade * fade * 0.030;
    o.rgb += Retint(float3(1.0, 0.30, 0.04), tint.rgb, tintAmount) * light * saturate(H / (90.0 * unit));
    return o * intensity;
}

// Fire on a ring. Gas rises, so each pixel looks down the way it came for the burning line below it: the flames of the near side,
// the far side and the steep flanks are then one fire, wherever they meet.
float4 FireRingPixel(VPlaced i, float2 px)
{
    float2 centre = i.d.zw, A = i.g.xy, B = i.g.zw;
    float H = i.d.x, width = i.d.y, seed = i.c.w, intensity = i.c.y, t = Misc.x, det = A.x * B.y - A.y * B.x;
    if (H < 2.0 || abs(det) < 1.0) return 0;
    float R = sqrt(abs(det)), k = 135.0 / H;                             // noise sizes follow the flame's own
    // nowhere near the ring: outside it, or in the middle
    float2 q0 = px - centre;
    float r0 = length(float2(q0.x * B.y - q0.y * B.x, A.x * q0.y - A.y * q0.x) / det);
    if ((r0 - 1.0) * R > H * 1.7 + width * 2.0 || (1.0 - r0) * R > H * 1.7 + width * 2.0) return 0;

    float a = px.x * k + seed * 97.0, y = -px.y * k;
    float4 w = Noise4(float2(a / 620.0, y / 520.0 - t * 0.70));
    float4 n1 = Noise4(float2((a + (w.r - 0.5) * 120.0) / 330.0, y / 560.0 - t * 0.98));
    float4 n2 = Noise4(float2((a + (w.r - 0.5) * 150.0) / 140.0 + 0.37, (y + (w.g - 0.5) * 60.0) / 250.0 - t * 1.90));
    float4 n3 = Noise4(float2((a + (w.r - 0.5) * 150.0) / 57.0 + 0.71, (y + (w.g - 0.5) * 60.0) / 105.0 - t * 3.50));
    float sway = (w.r - 0.5) * 0.9 + (n2.b - 0.5) * 0.55;

    float best = -1.0, up = 0.0;
    [loop] for (int s = 0; s < 14; s++)
    {
        float u = (float(s) + 0.5 * n3.a) / 14.0 * 1.6;
        float2 q = px + float2(sway * u * H, u * H) - centre;
        float2 l = float2(q.x * B.y - q.y * B.x, A.x * q.y - A.y * q.x) / det;
        float r = length(l), sd = (r - 1.0) * R / width;
        if (abs(sd) > 2.6) continue;
        float ang = atan2(l.y, l.x);
        float tall = 0.80 + 0.22 * sin(ang * 5.0 + t * 0.9 + seed) + 0.20 * sin(ang * 9.0 - t * 1.4 + seed * 2.3) + 0.14 * sin(ang * 17.0 + t * 2.3);
        float gap = abs(frac((ang - i.e.z) / 6.2831853 * i.e.y + 0.5) - 0.5) / max(i.e.y, 1.0) * 6.2831853;
        tall *= 0.22 + 0.78 * smoothstep(0.05, 0.17, gap);
        float d = 0.92 * exp(-sd * sd * 0.8) - 0.86 * u / max(tall, 0.15);
        if (d > best) { best = d; up = u; }
    }
    float dens = best + ((n1.r - 0.5) * 1.45 + (n2.g - 0.5) * 0.95 + (n3.r - 0.5) * 0.42) * (0.45 + 1.0 * saturate(up));
    if (best < -0.95 || dens <= 0.0) return 0;
    return FlameBody(dens, up, 1.0, n2, n3, i.b.rgb, i.c.z) * intensity * i.b.a;
}

// The smoke going up from the fire along the bottom: wisps that rise out of the flames and thin out on their way, at no height in particular.
// S: how tall the fire is here without its flicker; with the flicker it would be a band that hops up and down with the flames
float4 FireSmoke(float d, float x, float S, float unit)
{
    float t = Misc.x, u = d / max(S, 1.0), X = x / unit, y = d / unit;
    if (S < 2.0 || u > 4.6) return 0;
    float4 w = Noise4(float2(X / 900.0, y / 760.0 - t * 0.16)); X += (w.r - 0.5) * 260.0 * saturate(u * 0.5); y += (w.g - 0.5) * 120.0;
    float4 a = Noise4(float2(X / 310.0 + 0.2, y / 820.0 - t * 0.27)), b = Noise4(float2(X / 120.0 + 0.6, y / 300.0 - t * 0.46)), c = Noise4(float2(X / 1500.0 + t * 0.012, y / 1900.0 - t * 0.07));
    float thick = a.r * 0.62 + b.g * 0.38 + (c.r - 0.5) * 0.55, need = lerp(0.50, 0.80, saturate(u / 4.2));      // higher up only the thickest is left
    float k = smoothstep(need, need + 0.30, thick) * smoothstep(0.15, 1.10, u) * smoothstep(4.6, 1.2, u) * 0.36;
    return float4((float3(0.030, 0.023, 0.021) + float3(0.10, 0.028, 0.004) * saturate(1.7 - u)) * k, k);
}

float4 PSFire(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float intensity = i.a.x, tallest = i.a.y, tintAmount = i.a.z;
    float4 tint = i.b;
    float unit = Screen.y / 1080.0;
    float4 o = 0;
    float dl = px.x, dr = Screen.x - px.x, db = Screen.y - px.y;
    float v = 1.0 - px.y * Screen.w;
    if (dl < tallest * 2.3) o = FireWall(dl, db * 1.05 + 311.0, FireProfile(v, 256, 128), unit, intensity, tint, tintAmount);
    if (dr < tallest * 2.3)
    {
        float4 f = FireWall(dr, db * 1.05 + 977.0, FireProfile(v, 384, 128), unit, intensity, tint, tintAmount);
        o = f + o * (1.0 - f.a);
    }
    float4 smoke = FireSmoke(db, px.x, FireProfile(px.x * Screen.z, 0, 256).z, unit) * saturate(intensity); o += smoke * (1.0 - o.a);
    if (db < tallest * 2.3)
    {
        float4 f = FireWall(db, px.x, FireProfile(px.x * Screen.z, 0, 256), unit, intensity, tint, tintAmount);
        o = f + o * (1.0 - f.a);
    }
    return o;
}

// ---------------------------------------------------------------- frost on the glass

float FrostHeight(float2 uv, float progress)
{
    float3 s = FrostTex.SampleLevel(Clamp_, uv, 0.0).rgb;
    return s.r * saturate((progress - s.g) * 13.0);
}

float4 PSFrost(V i) : SV_Target
{
    float2 px = i.pos.xy * Misc.w;
    float2 uv = px * Screen.zw;
    float progress = i.a.x, alpha = i.a.y;
    float3 tint = Lin(i.b.rgb);
    float3 s = FrostTex.SampleLevel(Clamp_, uv, 0.0).rgb;
    float grow = saturate((progress - s.g) * 13.0);
    float thick = s.r * grow;
    if (thick < 0.004) return 0;
    float2 e = Misc2.yz;
    float hx = FrostHeight(uv + float2(e.x, 0), progress) - FrostHeight(uv - float2(e.x, 0), progress);
    float hy = FrostHeight(uv + float2(0, e.y), progress) - FrostHeight(uv - float2(0, e.y), progress);
    float unit = Screen.y / 1080.0;
    float4 g = Noise4(px / (230.0 * unit));
    float4 f = Noise4(px / (71.0 * unit) + 0.3);
    // crystal grain: each grain tilts its own way, which is what makes frost glitter rather than glow
    float2 grain = (float2(g.a, f.a) - 0.5) * 1.1;
    float3 n = normalize(float3(-hx * 3.6 + grain.x * thick, -hy * 3.6 + grain.y * thick, 1.0));
    float3 L = normalize(KeyDir.xyz);
    float diff = saturate(dot(n, L));
    float spec = pow(saturate(dot(n, normalize(L + float3(0, 0, 1)))), 48.0);
    float spine = smoothstep(0.30, 0.85, thick);
    float3 ice = lerp(float3(0.36, 0.50, 0.66), float3(0.86, 0.93, 1.0), spine) * (0.34 + 0.72 * diff) * (0.75 + 0.45 * s.b);
    ice *= lerp(float3(1, 1, 1), tint * 1.5, 0.45);
    float scatter = saturate(thick * 1.05 - 0.04);
    // ice has no light of its own: at night it is as dim as the room behind it
    float ambient = Misc.y > 0.5 ? saturate(0.34 + 1.9 * sqrt(Luma(Scene(px * 0.6 + Screen.xy * 0.2, 7.0)))) : 1.0;
    ice *= ambient;
    float3 rgb; float a = saturate(thick * 2.6) * alpha;
    if (Misc.y > 0.5)
    {
        float lod = saturate(thick * 2.2) * 3.4;
        float2 off = n.xy * (10.0 + 30.0 * thick) * unit;
        float3 behind = Scene(px + off, lod);
        behind = behind * 0.55 + Scene(px + off + float2(7, -5) * unit, lod) * 0.45;
        rgb = lerp(behind * (0.96 + 0.1 * diff), ice, scatter * 0.82) * a;
    }
    else
    {
        a = saturate(thick * 1.1) * alpha;
        rgb = ice * a;
    }
    float tw = smoothstep(0.78, 0.95, frac(f.r * 7.0 + g.g * 3.0 + Misc.x * 0.07 * (0.3 + s.b)));
    rgb += float3(1.0, 1.05, 1.15) * (spec * (0.35 + 0.9 * s.b) * saturate(thick * 2.0) + tw * smoothstep(0.62, 0.9, g.b) * thick * 1.6) * alpha * ambient;
    // the advancing front catches the light
    float front = saturate(1.0 - abs(progress - s.g - 0.035) / 0.035) * step(progress, 0.93);
    rgb += tint * front * s.r * 0.28 * alpha;
    return float4(rgb, a);
}

// ---------------------------------------------------------------- composing

float4 PSSoftUp(float4 pos : SV_Position) : SV_Target
{
    return LayerTex.SampleLevel(Clamp_, pos.xy * Misc.w * Screen.zw, 0.0);
}

// Straight-alpha pictures (the creature and prop renderer's) laid over the captured scene, so glass above them bends them too.
float4 PSBlit(float4 pos : SV_Position) : SV_Target
{
    return LayerTex.SampleLevel(Clamp_, pos.xy * Misc.w * Screen.zw, 0.0);
}

// What takes a picture away where the game's own interface lies. The game leaves how much interface covers a pixel in the alpha of its finished frame; if nearly the whole screen is covered, that alpha holds something else and says nothing.
float4 PSClear(float4 pos : SV_Position) : SV_Target
{
    if (Misc.y < 0.5 || SceneTex.SampleLevel(Clamp_, float2(0.5, 0.5), 20.0).a > 0.90) return 0;
    return float4(0.0, 0.0, 0.0, SceneTex.Load(int3(int2(pos.xy * Misc.w), 0)).a * KeyDir.w);
}

float3 Shoulder(float3 x) { return x < 0.8 ? x : 0.8 + 0.2 * (1.0 - exp(-(x - 0.8) / 0.2)); }

float4 PSCompose(float4 pos : SV_Position) : SV_Target
{
    float4 l = LayerTex.Load(int3(int2(pos.xy), 0));
    if (l.a <= 0.0 && Max3(l.rgb) <= 0.0005) return 0;
    if (Misc.y > 0.5)
    {
        float3 d = SceneTex.Load(int3(int2(pos.xy), 0)).rgb;
        float3 lit = Lin(d) * (1.0 - l.a) + l.rgb;
        // highlights roll off instead of clipping, but an untouched pixel stays exactly itself
        float3 r = sqrt(saturate(max(lit, 0.0)));
        float amount = saturate(Max3(l.rgb) * 4.0 + l.a * 4.0);
        r = lerp(r, sqrt(saturate(Shoulder(max(lit, 0.0)))), amount);
        // the least alpha that can express the change keeps whatever else lies under this image as intact as possible
        float3 need = r > d ? (r - d) / max(1.0 - d, 1e-3) : (d - r) / max(d, 1e-3);
        float a = saturate(max(Max3(need), l.a));
        if (a < 0.002) return 0;
        return float4(saturate(d + (r - d) / a), a);
    }
    float al = saturate(l.a + Max3(l.rgb) * (1.0 - l.a));
    if (al < 0.002) return 0;
    return float4(sqrt(saturate(Shoulder(l.rgb / al))), al);
}
