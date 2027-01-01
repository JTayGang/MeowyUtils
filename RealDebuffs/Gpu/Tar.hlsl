// ================================================================ Tar.hlsl
// Sludge's tar (packed by FxBatch.BeginTar): a sheet of it that lies over the ground as a mesh, in the pass and depth buffer the flood uses, and the look of the stuff,
// which the strings, boots and bubbles melted into it (PSPitch) and the film on the glass (PSOoze) share. In yalms.
//   header  (Fl, from its first texel)  0 first cell's place xz, cell size, height the grid counts from   1 alpha, depth, seed, 1 when the player chose the colour   2 colour (sRGB)
//   grid    height of the surface, how full the cell is, how lately it was stirred, height of the ground

Texture2D<float4> TarGrid : register(t14);

static const float TarSide = 128.0, TarRings = 191.0;

float4 TarTap(float2 cell) { return TarGrid.SampleLevel(Clamp_, (cell + 0.5) / TarSide, 0.0); }
// smooth to the second derivative, from four taps (GridSmooth's way)
float4 TarSmooth(float2 cell)
{
    float2 i = floor(cell), f = cell - i, f2 = f * f, f3 = f2 * f;
    float2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0, w3 = f3 / 6.0, w2 = 1.0 - w0 - w1 - w3;
    float2 a = w0 + w1, b = w2 + w3, p = i - 1.0 + w1 / a, q = i + 1.0 + w3 / b;
    return (TarTap(p) * a.x + TarTap(float2(q.x, p.y)) * b.x) * a.y + (TarTap(float2(p.x, q.y)) * a.x + TarTap(q) * b.x) * b.y;
}
// it heaves, very slowly
float TarHeave(float2 xz, float full)
{
    float t = Misc.x;
    return 0.015 * smoothstep(0.1, 0.8, full) * (sin(xz.x * 0.9 + t * 0.31 + 1.6 * sin(xz.y * 0.7 - t * 0.19)) + 0.6 * sin(xz.y * 1.8 - t * 0.37 + xz.x * 0.6));
}
// the height of its surface at a place
float TarTop(float4 h0, float2 xz) { float4 g = TarSmooth((xz - h0.xy) / h0.z); return h0.w + g.x + TarHeave(xz, g.y); }

// its skin: folds that lie in arcs, one pushed up against the next, as in anything thick that has crept
float TarFold(float3 p, float seed)
{
    float2 q = p.xz * 0.9 + seed; float a = Noise3(float3(q, p.y * 2.0 + Misc.x * 0.012)), b = Noise3(float3(q * 2.3 + 11.0, p.y * 4.0));
    float x = frac(a * 5.0 + b * 0.9), ridge = x < 0.72 ? x / 0.72 : (1.0 - x) / 0.28;       // each rises slowly and falls off short
    return ridge * ridge * (3.0 - 2.0 * ridge) * smoothstep(0.30, 0.62, b) * 0.30 + a * 0.55;
}

// the stuff itself, lit. thin: how much of it lies behind the surface, yalms; tint.w: 1 when the colour is the player's
float3 TarSkin(float3 p, float3 n, float3 v, float2 px, float thin, float stirred, float4 tint, float seed)
{
    float far = length(WEye.xyz - p), fine = smoothstep(14.0, 3.0, far);
    // a skin that has wrinkled as it crept: long folds, and smoother where something has just been through it
    float e = 0.03, w0 = TarFold(p, seed); float3 bump = float3(TarFold(p + float3(e, 0, 0), seed), TarFold(p + float3(0, e, 0), seed), TarFold(p + float3(0, 0, e), seed)) - w0;
    n = normalize(n - bump * 2.6 * fine * (1.0 - 0.8 * stirred));
    float ndv = saturate(dot(n, v)), wrap = 0.0;
    float3 key = KeyWorld(), light = max(SnowLight(px), 0.02); light *= lerp(0.40, 1.0, saturate(Luma(Ambient(px)) * 4.0)); wrap = saturate(dot(n, key) * 0.6 + 0.4);
    bool own = tint.w > 0.5; float3 chosen = Lin(tint.rgb);
    float3 body = own ? chosen * 0.26 + 0.003 : float3(0.0062, 0.0046, 0.0033), amber = own ? chosen * 0.75 + 0.02 : float3(0.170, 0.066, 0.012);
    float3 col = body * light * (0.45 + 1.15 * wrap);
    // brown where it is drawn thin
    col += amber * light * exp(-max(thin, 0.0) * 42.0) * (0.5 + 0.6 * wrap);
    // it mirrors as oil does: hard and dark, with a broad soft sheen under it
    float fres = 0.034 + 0.50 * pow(1.0 - ndv, 4.2); float3 r = reflect(-v, n); r.y = max(r.y, 0.03);
    // dull and brownish: a skin, not a sheet of water
    float3 mirrored = Mirror(p, normalize(r)); mirrored = lerp(mirrored, Luma(mirrored) * float3(1.04, 0.95, 0.82), 0.70) * 0.80;
    // petrol lying on it in patches
    float film = smoothstep(0.56, 0.74, Noise4(p.xz * 0.110 + seed * 0.13).r) * smoothstep(0.25, 0.9, n.y), ph = (1.0 - ndv) * 1.7 + Noise4(p.xz * 0.085 - seed * 0.07 + Misc.x * 0.0011).g * 3.2 + w0 * 0.35;
    float3 rain = 0.5 + 0.5 * cos(6.2831853 * (ph + float3(0.0, 0.33, 0.67)));
    col = lerp(col, mirrored * lerp(1.0.xxx, 0.35 + 1.3 * rain, film * 0.32), saturate(fres));
    col += rain * light * film * 0.012;
    float nh = saturate(dot(n, normalize(key + v)));
    return col + light * (pow(nh, 18.0) * 0.040 + pow(nh, 170.0) * 0.75);
}

WV VSTar(uint id : SV_VertexID)
{
    WV o;
    uint first = uint(Misc.z), side = uint(TarRings) + 1;
    float4 h0 = Fl(first);
    float2 cell = float2(id % side, id / side) / TarRings * (TarSide - 1.0), xz = h0.xy + cell * h0.z;
    float4 g = TarSmooth(cell);
    o.p = float3(xz.x, h0.w + g.x + TarHeave(xz, g.y), xz.y);
    o.n = float3(0, 1, 0); o.t = float3(cell, 0); o.s = 0;
    o.pos = ClipOf(o.p); o.dist = o.pos.w;
    return o;
}

float4 PSTarMesh(WV i) : SV_Target
{
    uint first = uint(Misc.z);
    float2 px = i.pos.xy * Misc.w; float4 h0 = Fl(first), h1 = Fl(first + 1), g = TarSmooth(i.t.xy);
    if (g.y < 0.012 || Misc.y < 0.5) discard;
    float3 there; bool ground = SurfaceAt(px, there);
    float beyond = ground ? ClipOf(there).w - i.dist : 1000.0, deep = i.p.y - (h0.w + g.w);
    float alpha = h1.x * saturate(beyond / 0.010 + 0.5) * smoothstep(0.25, 0.8, i.dist) * smoothstep(0.012, 0.07, g.y) * saturate(deep / 0.010);
    if (alpha < 0.004) discard;
    float2 xz = i.p.xz; float e = 0.05, up = TarTop(h0, xz);
    float3 n = normalize(float3(up - TarTop(h0, xz + float2(e, 0)), e, up - TarTop(h0, xz + float2(0, e))));
    float3 col = TarSkin(i.p, n, normalize(WEye.xyz - i.p), px, ground ? min(deep, length(there - i.p)) : deep, saturate(g.z), float4(Fl(first + 2).rgb, h1.w), h1.z);
    // the picture has the game's own hotbars in it: at the foot of the screen, what is small and sharp in it shows through
    float foot = smoothstep(0.80, 0.94, px.y * Screen.w);
    if (foot > 0.0) col = max(col + (Scene(px, 0.0) - Scene(px, 4.0)) * 0.30 * foot, 0.0);
    return float4(sqrt(saturate(Shoulder(col))) * alpha, alpha);
}

// the film on the glass, seen against the light: brown at its lip, black behind it. path: how thick, n: its slope
float3 TarGlass(float3 behind, float path, float3 n, float3 light, float3 key, float lum, float4 tint)
{
    bool own = tint.w > 0.5; float3 chosen = Lin(tint.rgb);
    float3 body = own ? chosen * 0.26 + 0.003 : float3(0.0070, 0.0052, 0.0038), takes = own ? 2.0 + 9.0 * (1.0 - chosen / max(Max3(chosen), 0.04)) : float3(9.0, 13.5, 21.0);
    float3 col = behind * exp(-takes * path * 1.3) + body * light * (0.5 + 1.0 * saturate(dot(n, key))) * smoothstep(0.0, 0.4, path);
    col += (lum * 1.6 + 0.02) * (pow(saturate(dot(n, normalize(key + float3(0, 0, 1)))), 130.0) * 1.6 + pow(saturate(dot(n, normalize(float3(0.55, -0.25, 0.78)))), 26.0) * 0.075);
    return lerp(col, Env(reflect(float3(0, 0, -1), n)) * (0.20 + lum * 1.2), 0.03 + 0.40 * pow(1.0 - saturate(n.z), 3.5));
}
