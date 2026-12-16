namespace FPSBooster;

/// <summary>
/// Pixel shader that draws LiquidLab's puddles per pixel instead of as CPU-rasterised triangles, and composites them
/// with the CPU-rasterised drop/splash layer against the captured scene depth.
///
/// Every pixel is intersected with each pool's plane analytically: clip space is linear in the plane coordinates (u, v),
/// so the pixel's (u, v) falls out of a 2x2 solve using the same view-projection that places everything else (no matrix
/// inverse, no near/far assumptions, identical depth to the CPU projection). The film thickness is then read through a
/// cubic B-spline (smooth value and gradient), which gives a smooth, anti-aliased rim and per-pixel lighting, and the
/// rim is the iso-contour of the thickness field rather than a boundary between whole mesh cells.
///
/// Layout of the Parameters texture and the thickness atlas is defined by <see cref="PuddleGpuData"/>.
/// </summary>
internal static class PuddleShader
{
    public const string PixelEntry = "PSPuddle";

    public const string Source = """
        struct VertexOutput
        {
            float4 Position : SV_Position;
        };

        Texture2D<float4> LiquidColor : register(t0);   // layer A: CPU-rasterised drops and splashes (straight alpha)
        Texture2D<float> LiquidDepth : register(t1);    // layer A: reversed-Z device depth
        Texture2D<float> SceneDepth : register(t2);     // captured game depth (reversed-Z)
        Texture2D<float4> Parameters : register(t3);
        Texture2D<float> Thickness : register(t4);      // puddle thickness atlas

        float4 Param(int texel)
        {
            return Parameters.Load(int3(texel, 0, 0));
        }

        // Uniform cubic B-spline weights and derivative weights for taps at -1, 0, +1, +2.
        void BSpline(float t, out float4 w, out float4 dw)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            w = float4(1.0 - 3.0 * t + 3.0 * t2 - t3,
                       4.0 - 6.0 * t2 + 3.0 * t3,
                       1.0 + 3.0 * t + 3.0 * t2 - 3.0 * t3,
                       t3) / 6.0;
            dw = float4(-3.0 + 6.0 * t - 3.0 * t2,
                        -12.0 * t + 9.0 * t2,
                        3.0 + 6.0 * t - 9.0 * t2,
                        3.0 * t2) / 6.0;
        }

        float TexelAt(int2 tileBase, int2 cell, int gridCells)
        {
            if (cell.x < 0 || cell.y < 0 || cell.x >= gridCells || cell.y >= gridCells)
                return 0.0;
            return Thickness.Load(int3(tileBase + cell, 0));
        }

        // Returns (thickness, d/dcellU, d/dcellV). Cell centres sit at integer + 0.5 in cellPos.
        float3 SampleField(int2 tileBase, float2 cellPos, int gridCells)
        {
            float2 g = cellPos - 0.5;
            float2 whole = floor(g);
            float2 frac2 = g - whole;
            int2 first = int2(whole) - 1;
            float4 wu;
            float4 dwu;
            float4 wv;
            float4 dwv;
            BSpline(frac2.x, wu, dwu);
            BSpline(frac2.y, wv, dwv);
            float h = 0.0;
            float gu = 0.0;
            float gv = 0.0;
            [unroll]
            for (int j = 0; j < 4; j++)
            {
                float rowH = 0.0;
                float rowG = 0.0;
                [unroll]
                for (int k = 0; k < 4; k++)
                {
                    float v = TexelAt(tileBase, first + int2(k, j), gridCells);
                    rowH += v * wu[k];
                    rowG += v * dwu[k];
                }
                h += rowH * wv[j];
                gu += rowG * wv[j];
                gv += rowH * dwv[j];
            }
            return float3(h, gu, gv);
        }

        // Pixel -> plane coordinates. clip(u, v) = c0 + u*cx + v*cz, and clip.xy = ndc * clip.w gives two linear equations.
        // Returns (u, v, clip.w, device depth); clip.w <= 0 means no usable solution.
        float4 SolvePlane(float4 c0, float4 cx, float4 cz, float2 ndc)
        {
            float2 colU = float2(cx.x - ndc.x * cx.w, cx.y - ndc.y * cx.w);
            float2 colV = float2(cz.x - ndc.x * cz.w, cz.y - ndc.y * cz.w);
            float2 rhs = -float2(c0.x - ndc.x * c0.w, c0.y - ndc.y * c0.w);
            float det = colU.x * colV.y - colV.x * colU.y;
            if (abs(det) < 1e-12)
                return float4(0.0, 0.0, -1.0, 0.0);
            float u = (rhs.x * colV.y - colV.x * rhs.y) / det;
            float v = (colU.x * rhs.y - rhs.x * colU.y) / det;
            float w = c0.w + u * cx.w + v * cz.w;
            float z = c0.z + u * cx.z + v * cz.z;
            if (w <= 0.0)
                return float4(u, v, -1.0, 0.0);
            return float4(u, v, w, z / w);
        }

        float4 PSPuddle(VertexOutput input) : SV_Target
        {
            float4 g0 = Param(0);
            float4 g1 = Param(1);
            float4 g2 = Param(2);
            float4 g3 = Param(3);
            float4 g4 = Param(4);
            float4 g5 = Param(5);
            float4 g6 = Param(6);
            float4 g7 = Param(7);
            float4 g8 = Param(8);
            float4 g9 = Param(9);

            float2 viewport = g0.xy;
            int poolCount = (int)(g0.z + 0.5);
            float2 screen = g1.xy + input.Position.xy;
            float2 ndc = float2(screen.x / viewport.x * 2.0 - 1.0, 1.0 - screen.y / viewport.y * 2.0);
            float2 ndcDx = float2(2.0 / viewport.x, 0.0);
            float2 ndcDy = float2(0.0, -2.0 / viewport.y);
            float3 eye = g2.xyz;
            float3 lightDir = g3.xyz;
            float relief = g3.w;
            float ambient = g4.x;
            float glossScale = g4.y;
            float shininess = g4.z;
            float opacity = g4.w;
            bool conservative = g5.w > 0.5;
            int2 depthSize = int2(g6.xy);
            int debugMode = (int)(g6.z + 0.5);
            float cellSize = g8.w;
            int gridCells = (int)(g9.x + 0.5);
            int tilesPerRow = max((int)(g9.y + 0.5), 1);

            // captured scene depth under this pixel (same sampling as the original compositor)
            int2 depthPixel = clamp(int2(screen / viewport * float2(depthSize)), int2(0, 0), depthSize - 1);
            float sceneDepth = SceneDepth.Load(int3(depthPixel, 0));
            if (conservative)
            {
                int2 depthMax = depthSize - 1;
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(1, 0), depthMax), 0)));
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(0, 1), depthMax), 0)));
                sceneDepth = max(sceneDepth, SceneDepth.Load(int3(min(depthPixel + int2(1, 1), depthMax), 0)));
            }

            // ---- layer B: puddles, composited in premultiplied form
            float3 puddleRgb = float3(0.0, 0.0, 0.0);
            float puddleAlpha = 0.0;
            float puddleDepth = 0.0;
            float rejected = 0.0;
            float halfSize = gridCells * cellSize * 0.5;

            [loop]
            for (int pi = 0; pi < poolCount; pi++)
            {
                int b = 16 + pi * 10;
                float4 edgeInfo = Param(b + 7);
                float4 rectMaxInfo = Param(b + 8);
                if (screen.x < edgeInfo.z || screen.y < edgeInfo.w || screen.x > rectMaxInfo.x || screen.y > rectMaxInfo.y)
                    continue;

                float4 c0 = Param(b);
                float4 cx = Param(b + 1);
                float4 cz = Param(b + 2);
                float4 hit = SolvePlane(c0, cx, cz, ndc);
                if (hit.z <= 0.0)
                    continue;
                if (abs(hit.x) >= halfSize || abs(hit.y) >= halfSize)
                    continue;

                float4 hitX = SolvePlane(c0, cx, cz, ndc + ndcDx);
                float4 hitY = SolvePlane(c0, cx, cz, ndc + ndcDy);
                float2 duvDx = hitX.xy - hit.xy;
                float2 duvDy = hitY.xy - hit.xy;

                float4 info3 = Param(b + 3);
                float4 info4 = Param(b + 4);
                float4 info5 = Param(b + 5);
                float4 info6 = Param(b + 6);
                int tile = (int)(info6.w + 0.5);
                int2 tileBase = int2((tile % tilesPerRow) * gridCells, (tile / tilesPerRow) * gridCells);

                float3 field = SampleField(tileBase, hit.xy / cellSize + gridCells * 0.5, gridCells);
                float h = field.x;
                float2 slope = field.yz / cellSize;                    // dh/du, dh/dv in yalm per yalm
                float footprint = abs(dot(slope, duvDx)) + abs(dot(slope, duvDy)) + 1e-9;   // |dh| across one pixel

                // rim = iso-contour of the thickness field, at least one pixel wide so it anti-aliases
                float edge = smoothstep(edgeInfo.x - 0.5 * footprint, edgeInfo.x + max(edgeInfo.y, 0.5 * footprint), h);
                if (edge <= 0.002)
                    continue;

                float3 center = info3.xyz;
                int kind = (int)(info3.w + 0.5);
                float3 axisX = info4.xyz;
                float wet = info4.w;
                float3 axisZ = info5.xyz;
                float fade = info5.w;
                float3 planeNormal = info6.xyz;

                float3 world = center + axisX * hit.x + axisZ * hit.y;
                float3 toEye = eye - world;
                float rayLength = length(toEye);
                float3 viewDir = toEye / max(rayLength, 1e-5);
                float cosView = dot(viewDir, planeNormal);
                if (cosView <= 0.0005)
                    continue;

                // Both depths use the same live Control.ViewProjection and reversed-Z encoding.
                // A strictly nearer scene sample hides the puddle; there is no added bias/tolerance.
                bool occluded = sceneDepth > 0.000001 && sceneDepth > hit.w;
                if (occluded)
                {
                    rejected = max(rejected, edge);
                    continue;
                }

                float3 n = normalize(planeNormal - axisX * (slope.x * relief) - axisZ * (slope.y * relief));
                float diffuse = saturate(dot(n, lightDir));
                float shade = ambient + (1.0 - ambient) * diffuse;
                float3 halfDir = normalize(lightDir + viewDir);
                float specular = pow(saturate(dot(n, halfDir)), shininess);

                float thick = saturate(h / 0.006);
                float3 baseColor;
                float baseAlpha;
                float gloss;
                if (kind == 0)
                {
                    float3 fresh = float3(lerp(0.70, 0.32, thick), lerp(0.03, 0.01, thick), lerp(0.04, 0.02, thick));
                    baseColor = lerp(float3(0.20, 0.07, 0.05), fresh, wet);
                    baseAlpha = 0.55 + 0.40 * thick;
                    gloss = 0.15 + 0.85 * wet;
                }
                else if (kind == 1)
                {
                    baseColor = float3(0.10, 0.17, 0.24);
                    baseAlpha = 0.20 + 0.25 * thick;
                    gloss = 1.0;
                }
                else if (kind == 3)
                {
                    baseColor = float3(lerp(0.48, 0.68, thick), lerp(0.66, 0.86, thick), lerp(0.76, 0.94, thick));
                    baseAlpha = 0.30 + 0.34 * thick;
                    gloss = 1.25 + 0.35 * wet;
                }
                else
                {
                    baseColor = float3(lerp(0.40, 0.25, thick), lerp(0.80, 0.55, thick), lerp(0.18, 0.10, thick));
                    baseAlpha = 0.70 + 0.25 * thick;
                    gloss = 0.6 + 0.4 * wet;
                }

                float spec = specular * gloss * glossScale;
                float3 color = baseColor * shade + spec * float3(1.00, 0.96, 0.88);
                float fadeCurve = fade * fade * (3.0 - 2.0 * fade);
                float alpha = saturate(baseAlpha + spec * 0.55) * edge * opacity * fadeCurve;

                puddleRgb = color * alpha + puddleRgb * (1.0 - alpha);
                puddleAlpha = alpha + puddleAlpha * (1.0 - alpha);
                puddleDepth = max(puddleDepth, hit.w);
            }

            // ---- layer A: drops and splashes rasterised on the CPU, tested against scene depth as before
            float4 dropColor = float4(0.0, 0.0, 0.0, 0.0);
            float dropDepth = -1.0;
            if (g8.z > 0.5)
            {
                float2 aUv = (screen - g7.xy) / g7.zw;
                if (aUv.x >= 0.0 && aUv.y >= 0.0 && aUv.x < 1.0 && aUv.y < 1.0)
                {
                    int2 aSize = int2(g8.xy);
                    int2 aPixel = clamp(int2(aUv * float2(aSize)), int2(0, 0), aSize - 1);
                    float4 sampled = LiquidColor.Load(int3(aPixel, 0));
                    float sampledDepth = LiquidDepth.Load(int3(aPixel, 0));
                    bool hidden = sceneDepth > 0.000001 && sceneDepth > sampledDepth;
                    if (sampled.a >= 0.001 && !hidden)
                    {
                        dropColor = sampled;
                        dropDepth = sampledDepth;
                    }
                }
            }

            // ---- composite: whichever layer is closer goes on top
            float3 dropRgb = dropColor.rgb * dropColor.a;
            float4 outPre;
            if (dropColor.a > 0.0 && (puddleAlpha <= 0.0 || dropDepth >= puddleDepth))
                outPre = float4(dropRgb + puddleRgb * (1.0 - dropColor.a), dropColor.a + puddleAlpha * (1.0 - dropColor.a));
            else
                outPre = float4(puddleRgb + dropRgb * (1.0 - puddleAlpha), puddleAlpha + dropColor.a * (1.0 - puddleAlpha));

            if (debugMode == 1 && rejected > 0.0)
            {
                float m = 0.65 * rejected;
                outPre = float4(float3(1.0, 0.0, 1.0) * m, m) + outPre * (1.0 - m);
            }

            if (outPre.a < 0.001)
                return float4(0.0, 0.0, 0.0, 0.0);
            return float4(outPre.rgb / outPre.a, outPre.a);
        }
        """;
}
