using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace FPSBooster;

/// <summary>
/// Isolated procedural GPU tentacle experiment. The CPU submits only a small parameter texture;
/// the vertex shader reconstructs the body surface from SV_VertexID and the sucker cups from
/// SV_VertexID + SV_InstanceID. Nothing is drawn into an FFXIV-owned render target.
/// </summary>
public sealed class GpuTentacleLab : IDisposable
{
    private readonly FluidSimulationProbe _sharedFluid;
    private readonly GpuTentacleRenderer _renderer;
    private bool _renderEnabled = true;
    private bool _animate = true;

    // Morphology: a broad, raised dorsal mantle with a tapered flexible tip.
    private float _ribAmplitude = 0.16f;
    private float _ribFrequency = 1.0f;
    private float _twist = 0.42f;
    private float _ribWidth = 1.0f;
    private float _ribIrregularity = 1.0f;
    private int _lengthSegments = 320;
    private int _radialSegments = 104;

    // Ventral sucker anatomy: count is per row, not total.
    private int _suckersPerRow = 20;
    private float _suckerScale = 1.0f;
    private float _suckerRowSpacing = 0.72f;
    private float _suckerDepth = 1.0f;

    // Skin detail: smooth ventral skin still carries restrained papillae/mottling.
    private float _ventralTexture = 0.025f;
    private float _dorsalRoughness = 0.052f;
    private float _skinMottling = 0.62f;
    private float _timeSeconds;
    private long _lastFrameTimestamp;
    private bool _disposed;

    public GpuTentacleLab(FluidSimulationProbe sharedFluid)
    {
        _sharedFluid = sharedFluid;
        _renderer = new GpuTentacleRenderer(sharedFluid);
    }

    public void Draw()
    {
        ImGui.TextWrapped("GPU Disease tentacle port. Its geometry follows the current RealDebuffs StrokeParasite profile: exact taper and tip cap, pitched body frame, slow swell, seeded lump/wet fields, twisting belly line, separated dorsal capsule papillae, smooth sucker-bearing ventrum, and two half-pitch-staggered anatomical cup rows. The CPU uploads 64 compact path samples and cup sites; the GPU reconstructs the detailed surface and shading.");
        ImGui.Separator();

        if (!_sharedFluid.IsCreated)
        {
            ImGui.TextColored(new Vector4(1f, 0.72f, 0.32f, 1f), "The shared FPSBooster D3D11 device is not initialized.");
            if (ImGui.Button("Initialize shared D3D11 resources"))
                _sharedFluid.Create();
            ImGui.TextWrapped(_sharedFluid.Status);
            return;
        }

        ImGui.TextColored(new Vector4(0.45f, 0.85f, 0.45f, 1f), "Shared plugin-owned D3D11 device is ready.");
        ImGui.Checkbox("Render GPU tentacle", ref _renderEnabled);
        ImGui.SameLine();
        ImGui.Checkbox("Animate", ref _animate);
        if (ImGui.Button("Reset animation phase"))
        {
            _timeSeconds = 0f;
            _lastFrameTimestamp = Stopwatch.GetTimestamp();
        }

        ImGui.Separator();
        ImGui.Text("Disease morphology · StrokeParasite body profile");
        ImGui.SliderInt("Body length segments", ref _lengthSegments, 64, 512);
        ImGui.SliderInt("Cross-section segments", ref _radialSegments, 48, 160);
        ImGui.SliderFloat("Dorsal papilla height", ref _ribAmplitude, 0.02f, 0.24f, "%.3f");
        ImGui.SliderFloat("Papilla density multiplier", ref _ribFrequency, 0.60f, 1.60f, "%.2fx");
        ImGui.SliderFloat("Papilla width scale", ref _ribWidth, 0.60f, 1.65f, "%.2f");
        ImGui.SliderFloat("Rib irregularity", ref _ribIrregularity, 0f, 1f, "%.2f");
        ImGui.SliderFloat("Belly-line twist", ref _twist, 0f, 0.85f, "%.2f");

        ImGui.Separator();
        ImGui.Text("Ventral anatomy · paired sucker rows");
        ImGui.SliderInt("Maximum suckers per row", ref _suckersPerRow, 0, 48);
        ImGui.SliderFloat("Cup radius multiplier", ref _suckerScale, 0.55f, 1.45f, "%.2f");
        ImGui.SliderFloat("Sucker row angle", ref _suckerRowSpacing, 0.40f, 1.05f, "%.2f rad");
        ImGui.SliderFloat("Cup lift scale", ref _suckerDepth, 0.60f, 1.50f, "%.2f");

        ImGui.Separator();
        ImGui.Text("Disease skin · green pigment and surface roughness");
        ImGui.SliderFloat("Ventral microtexture", ref _ventralTexture, 0f, 0.075f, "%.3f");
        ImGui.SliderFloat("Dorsal skin roughness", ref _dorsalRoughness, 0f, 0.12f, "%.3f");
        ImGui.SliderFloat("Skin mottling", ref _skinMottling, 0f, 1f, "%.2f");

        int bodyVertices = _lengthSegments * _radialSegments * 6;
        const int suckerVertices = GpuTentacleRenderer.SuckerVertexCount;
        int suckerInstances = _suckersPerRow * 2;
        int totalVertices = bodyVertices + suckerInstances * suckerVertices;
        ImGui.Separator();
        ImGui.TextDisabled($"GPU surface: {bodyVertices:N0} body vertices · up to {suckerInstances:N0} anatomically profiled cups ({_suckersPerRow:N0}/row) · {totalVertices:N0} maximum vertex invocations.");
        ImGui.TextDisabled("Disease profile port: 64 centerline/tangent samples + compact sucker-site parameters. No body or cup surface vertices/indices are generated on the CPU.");

        if (_renderEnabled)
        {
            AdvanceClock();
            bool rendered = _renderer.Render(_timeSeconds, _ribAmplitude, _ribFrequency, _twist,
                _lengthSegments, _radialSegments, _suckersPerRow, _suckerScale, _ribWidth,
                _ventralTexture, _dorsalRoughness, _suckerDepth, _suckerRowSpacing,
                _skinMottling, _ribIrregularity);
            if (rendered)
            {
                ImGui.Separator();
                ImGui.TextDisabled("GPU Disease tentacle · tapered papilla relief · smooth ventral belly · paired concave sucker cups · per-pixel green skin shader");
                ImGui.Image(_renderer.TextureId, new Vector2(640f, 426f));
            }
            else
            {
                ImGui.TextColored(new Vector4(1f, 0.62f, 0.35f, 1f), _renderer.Status);
            }
        }
        else
        {
            _lastFrameTimestamp = Stopwatch.GetTimestamp();
            ImGui.TextDisabled("Rendering paused.");
        }

        ImGui.Separator();
        ImGui.Text("Performance diagnostics");
        ImGui.TextDisabled($"CPU setup + submit: {_renderer.CpuSubmitMilliseconds:F3} ms · GPU execution: {_renderer.GpuMilliseconds:F3} ms{(_renderer.GpuTimingAvailable ? $" · result {(_renderer.GpuResultAgeFrames > 0 ? $"{_renderer.GpuResultAgeFrames} frames delayed" : "recent")}" : " · timestamp query pending/unavailable")}");
        ImGui.TextDisabled($"GPU timer: {_renderer.GpuTimingStatus}");
        ImGui.TextDisabled($"Renderer: {_renderer.Status}");
        ImGui.TextWrapped("This is a synthetic test path using the current RealDebuffs Disease body/sucker formulas and material profile, not a live StrokePrimitive yet. The real Disease rig and player are not connected or modified. Body deformation, papilla placement, sucker spacing/taper/cup profile and pitch are ported; only the animated path itself remains synthetic.");
    }

    private void AdvanceClock()
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastFrameTimestamp == 0)
            _lastFrameTimestamp = now;
        float dt = (float)Math.Clamp((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, 0d, 0.05d);
        _lastFrameTimestamp = now;
        if (_animate)
            _timeSeconds = (_timeSeconds + dt) % 10000f;
    }

    public void OnWindowClosed()
    {
        _renderEnabled = false;
        _lastFrameTimestamp = 0;
        _renderer.ResetResources();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderer.Dispose();
    }
}

internal sealed unsafe class GpuTentacleRenderer : IDisposable
{
    private const uint TargetWidth = 1024;
    private const uint TargetHeight = 682;
    private const uint ParameterWidth = 7;
    private const uint ControlPointCount = 64;
    private const int MaxSuckersPerRow = 48;
    private const int SuckerProfileSteps = 96;
    private const float DiseaseRootRadius = 0.178f;
    private const float SuckerPitch = 0.884f;
    private const float SuckerFirst = 1.35f;
    private const float SuckerRadiusFraction = 0.51f;
    private const float SuckerLift = 1.20f;
    private const float PixelScale = 512f;
    private const float TipThinStart = 0.50f;
    private const float TipThinExtra = 1.00f;
    private const int TimestampSetCount = 4;
    private const int DiseaseMorphologySeed = 72978;
    public const int SuckerVertexCount = 9 * 32 * 6;

    private const string ShaderSource = """
        Texture2D<float4> Parameters : register(t0);
        Texture2D<float4> ControlPoints : register(t1);
        static const uint ControlPointCount = 64u;
        static const float PI = 3.14159265359;
        static const float TAU = 6.28318530718;
        static const float TipFrac = 0.075;
        static const float SuckerRadiusFrac = 0.51;
        static const float SuckerLiftDefault = 1.20;
        static const float VentralSmoothCos = 0.21394485;
        static const float VentralFadeCos = 0.55;

        static const float CupRhoValues[10] = { 1.64, 1.40, 1.20, 1.00, 0.94, 0.80, 0.72, 0.60, 0.52, 0.00 };
        static const float CupZValues[10] = { 0.00, 0.00, 0.02, 0.34, 0.54, 0.80, 0.78, 0.48, 0.30, 0.20 };
        static const float2 CupNormalValues[10] = {
            float2(0.0000, 1.0000), float2(0.0454, 0.9990), float2(0.4229, 0.9062),
            float2(0.9285, 0.3714), float2(0.9487, 0.3162), float2(0.4472, 0.8944),
            float2(-0.6823, 0.7311), float2(-0.9406, 0.3396), float2(-0.8232, 0.5677), float2(0.0, 1.0)
        };

        struct VertexOutput
        {
            float4 Position : SV_Position;
            float3 Normal : TEXCOORD0;
            float2 Uv : TEXCOORD1;
            float Kind : TEXCOORD2;
            float3 ViewPosition : TEXCOORD3;
            float Angle : TEXCOORD4;
            float Dorsal : TEXCOORD5;
            float Papilla : TEXCOORD6;
            float SkinMottle : TEXCOORD7;
            float CupRow : TEXCOORD8;
            float VentralTexture : TEXCOORD9;
            float DorsalRoughness : TEXCOORD10;
        };

        float Smooth01(float x)
        {
            x = saturate(x);
            return x * x * (3.0 - 2.0 * x);
        }

        float Hash01(uint seed)
        {
            uint h = seed;
            h ^= h >> 16;
            h *= 0x7feb352du;
            h ^= h >> 15;
            h *= 0x846ca68bu;
            h ^= h >> 16;
            return (h & 0x00ffffffu) * (1.0 / 16777216.0);
        }

        float Hash21(float2 p)
        {
            return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453123);
        }

        float DiseaseNoiseTableValue(int x, int y)
        {
            uint xi = (uint)x & 255u;
            uint yi = (uint)y & 255u;
            uint index = (yi << 8u) | xi;
            return Hash01(index * 7u + 12345u) * 2.0 - 1.0;
        }

        // Exact shader-side port of RealDebuffs.Framework.Noise.Value:
        // same 256x256 hash table, quintic interpolation, wrap and 1.25 amplitude.
        float DiseaseValueNoise(float2 p)
        {
            float2 floored = floor(p);
            int x = (int)floored.x;
            int y = (int)floored.y;
            float2 f = p - floored;
            float2 w = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
            float a = DiseaseNoiseTableValue(x, y);
            float b = DiseaseNoiseTableValue(x + 1, y);
            float c = DiseaseNoiseTableValue(x, y + 1);
            float d = DiseaseNoiseTableValue(x + 1, y + 1);
            return lerp(lerp(a, b, w.x), lerp(c, d, w.x), w.y) * 1.25;
        }

        float MaterialValueNoise(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = Hash21(i);
            float b = Hash21(i + float2(1.0, 0.0));
            float c = Hash21(i + float2(0.0, 1.0));
            float d = Hash21(i + float2(1.0, 1.0));
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        }

        float Taper(float u)
        {
            return lerp(TipFrac, 1.0, pow(saturate(1.0 - u), 0.78));
        }

        float4 ReadControlPoint(float u, uint row)
        {
            float coordinate = saturate(u) * (float)(ControlPointCount - 1u);
            uint a = (uint)floor(coordinate);
            uint b = min(a + 1u, ControlPointCount - 1u);
            return lerp(ControlPoints.Load(int3((int)a, (int)row, 0)),
                        ControlPoints.Load(int3((int)b, (int)row, 0)), frac(coordinate));
        }

        float3 Centerline(float u)
        {
            // Cubic Hermite reconstruction preserves the Disease rig's curved path while
            // allowing the GPU to emit considerably denser surface geometry.
            float coordinate = saturate(u) * (float)(ControlPointCount - 1u);
            uint a = (uint)floor(coordinate);
            uint b = min(a + 1u, ControlPointCount - 1u);
            float t = frac(coordinate);
            float t2 = t * t;
            float t3 = t2 * t;
            float4 pointA = ControlPoints.Load(int3((int)a, 0, 0));
            float4 pointB = ControlPoints.Load(int3((int)b, 0, 0));
            float3 tangentA = normalize(float3(ControlPoints.Load(int3((int)a, 1, 0)).xy, 0.0));
            float3 tangentB = normalize(float3(ControlPoints.Load(int3((int)b, 1, 0)).xy, 0.0));
            float chord = length(pointB.xy - pointA.xy);
            float h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
            float h10 = t3 - 2.0 * t2 + t;
            float h01 = -2.0 * t3 + 3.0 * t2;
            float h11 = t3 - t2;
            return pointA.xyz * h00 + tangentA * (chord * h10)
                + pointB.xyz * h01 + tangentB * (chord * h11);
        }

        float3 TangentAt(float u)
        {
            float2 tangent = ReadControlPoint(u, 1u).xy;
            return normalize(float3(tangent, 0.0));
        }

        // Port StrokeParasite's pitched tube frame. Row.SinA/Row.CosA tilt the axis
        // toward/away from the viewer while preserving the true 2D path tangent.
        void MakeFrame(float u, float pitch, out float3 tangent, out float3 side, out float3 frameNormal)
        {
            float3 pathTangent = TangentAt(u);
            float3 viewAxis = float3(0.0, 0.0, 1.0);
            side = normalize(cross(viewAxis, pathTangent));
            float sn = sin(pitch);
            float cs = cos(pitch);
            tangent = pathTangent * cs + viewAxis * sn;
            frameNormal = -pathTangent * sn + viewAxis * cs;
        }

        float DiseasePsi(float u, float time, float twist, float agitation, float pathLength,
                         float diameter, float psi0, float phase3)
        {
            float arc = u * pathLength;
            float psi = psi0 + TAU * arc / max(diameter * 40.0, 0.001)
                + 0.45 * sin(0.31 * time + phase3) + twist * sin(PI * u);
            psi += agitation * 0.05 * sin(time * 17.0 + TAU * arc / max(diameter * 8.6, 0.001));
            return psi;
        }

        float DiseasePitch(float u, float time, float agitation, float pathLength,
                           float diameter, float phase2)
        {
            float arc = u * pathLength;
            return (0.40 + 0.22 * agitation)
                * sin(TAU * arc / max(diameter * 13.0, 0.001) + phase2 + 0.55 * time);
        }

        float DiseaseLump(float u, float time, float pathLength, float diameter,
                          float offA, float offB, float flowSign, float flowPhase, out float outWet)
        {
            // StrokeParasite.FillRow uses FieldScale=min(diameter,70 px) and the
            // same scrolling 2D Noise.Value field for slow swell and wetness.
            float arcPx = u * pathLength * 512.0;
            float diameterPx = diameter * 512.0;
            float fieldScale = min(diameterPx, 70.0);
            float scroll = flowSign * (time + flowPhase * 3.1) * 24.0;
            float lumpField = Smooth01((DiseaseValueNoise(float2(
                (arcPx - scroll * 0.8) / max(fieldScale * 2.4, 0.001) + offA,
                offA * 0.37)) - 0.46) / 0.28);
            float wetField = 0.55 + 0.45 * Smooth01((DiseaseValueNoise(float2(
                (arcPx - scroll) / max(fieldScale * 3.3, 0.001) + offB,
                offB * 0.37)) - 0.34) / 0.34);
            outWet = wetField;
            return lumpField * wetField;
        }

        float PapillaHeight(float u, float phi, float pathLength, float diameter, float irregularity,
                            float papillaFrequency, float papillaWidthScale, float bumpOffset)
        {
            // Port of StrokeParasite.PapillaHeight: a sparse, deterministic field of
            // separated, rounded axial capsules. The sucker-bearing belly remains smooth.
            float cosPhi = cos(phi);
            float sinPhi = sin(phi);
            float dorsal = Smooth01((VentralSmoothCos - cosPhi) / VentralFadeCos);
            if (dorsal <= 0.0001) return 0.0;

            float bumpWave = pathLength / max(papillaFrequency, 1.0);
            float taper = Taper(u);
            float ring = (0.5 * diameter * taper) / max(bumpWave, 0.0001);
            float x = u * papillaFrequency + bumpOffset + cosPhi * ring;
            float y = bumpOffset * 0.37 + 5.3 + sinPhi * ring;

            const float pitchAlong = 1.48;
            const float pitchAround = 0.62;
            int iy = (int)floor(y / pitchAround);
            uint rowSeed = ((uint)iy * 83492791u) ^ 0x2c1b3c6du;
            float rowShift = (Hash01(rowSeed) - 0.5) * pitchAlong * irregularity;
            int ix = (int)floor((x - rowShift) / pitchAlong);

            float best = 0.0;
            [unroll]
            for (int dxCell = -1; dxCell <= 1; dxCell++)
            {
                int cellX = ix + dxCell;
                uint h = ((uint)cellX * 73856093u) ^ ((uint)iy * 19349663u) ^ 0x45d9f3bu;
                float cx = (cellX + 0.5) * pitchAlong + rowShift
                    + (Hash01(h + 11u) - 0.5) * (pitchAlong * 0.32) * irregularity;
                float cy = (iy + 0.5) * pitchAround
                    + (Hash01(h + 17u) - 0.5) * (pitchAround * 0.30) * irregularity;
                float shear = (Hash01(h + 29u) - 0.5) * 0.45 * irregularity;
                float dx = x - cx;
                float dy = y - cy;
                float along = dx + shear * dy;
                float around = dy - shear * dx;
                float halfLength = (0.58 + 0.04 * Hash01(h + 37u)) * 0.80;
                float halfWidth = (0.19 + 0.025 * Hash01(h + 41u)) * papillaWidthScale;
                float widthTaper = 1.0 - 0.08 * clamp(along / halfLength, -1.0, 1.0);
                float halfSegment = max(0.0, halfLength - halfWidth);
                float endDistance = along - clamp(along, -halfSegment, halfSegment);
                float d2 = endDistance * endDistance + around * around / (widthTaper * widthTaper);
                float radius2 = halfWidth * halfWidth;
                if (d2 >= radius2) continue;
                float edge = 1.0 - sqrt(d2 / radius2);
                float dome = edge * edge * (3.0 - 2.0 * edge);
                float height = dome * (0.90 + 0.10 * Hash01(h + 53u));
                best = max(best, height);
            }
            return best * dorsal;
        }

        float SurfaceRadius(float u, float phi, float time, float agitation, float twist,
                            float pathLength, float baseRadius, float papillaHeightScale,
                            float papillaFrequency, float papillaWidthScale, float irregularity,
                            float phase1, float phase2, float phase3, float psi0,
                            float offA, float offB, float bumpOffset, float flowSign, float flowPhase)
        {
            float diameter = baseRadius * 2.0;
            float taper = Taper(u);
            float arc = u * pathLength;
            float swellPhase = TAU * arc / max(diameter * 6.4, 0.001) + phase1;
            float swell = 1.0 + 0.045 * sin(swellPhase - time * 1.7)
                + 0.030 * agitation * sin(swellPhase - time * 4.7);
            float wet;
            float lump = DiseaseLump(u, time, pathLength, diameter, offA, offB,
                flowSign, flowPhase, wet);
            float pitch = DiseasePitch(u, time, agitation, pathLength, diameter, phase2);
            float perspective = 1.0 + 0.18 * sin(pitch);

            float papilla = PapillaHeight(u, phi, pathLength, diameter, irregularity,
                papillaFrequency, papillaWidthScale, bumpOffset);
            // DiseaseEffect spawns these arms flush beyond the screen edge: the root
            // is a full-radius continuation, while only the visible tip receives a dome.
            float capStart = 1.0;
            float remaining = max(0.0, pathLength - arc);
            float capLength = max(baseRadius * TipFrac, 0.001);
            float domeT = 1.0 - saturate(remaining / capLength);
            float capEnd = sqrt(max(0.0, 1.0 - domeT * domeT));
            float cap = min(capStart, capEnd);
            return baseRadius * taper * swell * (1.0 + 0.16 * lump) * perspective * cap
                * (1.0 + papillaHeightScale * papilla);
        }

        float3 SurfacePosition(float u, float phi, float time, float agitation, float twist,
                               float pathLength, float baseRadius, float papillaHeightScale,
                               float papillaFrequency, float papillaWidthScale, float irregularity,
                               float phase1, float phase2, float phase3, float psi0,
                               float offA, float offB, float bumpOffset, float flowSign, float flowPhase)
        {
            float pitch = DiseasePitch(u, time, agitation, pathLength, baseRadius * 2.0, phase2);
            float3 tangent, side, frameNormal;
            MakeFrame(u, pitch, tangent, side, frameNormal);
            float psi = DiseasePsi(u, time, twist, agitation, pathLength, baseRadius * 2.0, psi0, phase3);
            float surfaceAngle = phi - psi;
            float radius = SurfaceRadius(u, phi, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            // StrokeParasite defines phi from the visible-depth axis: cos(phi) is the
            // toward-viewer component and sin(phi) is the lateral component.
            float3 radial = side * sin(surfaceAngle) + frameNormal * cos(surfaceAngle);
            return Centerline(u) + radial * radius;
        }

        uint2 BodyGridCorner(uint localVertex, uint uCell, uint vCell)
        {
            if (localVertex == 0) return uint2(uCell, vCell);
            if (localVertex == 1) return uint2(uCell + 1, vCell);
            if (localVertex == 2) return uint2(uCell, vCell + 1);
            if (localVertex == 3) return uint2(uCell, vCell + 1);
            if (localVertex == 4) return uint2(uCell + 1, vCell);
            return uint2(uCell + 1, vCell + 1);
        }

        VertexOutput VSMain(uint vertexId : SV_VertexID)
        {
            float4 p0 = Parameters.Load(int3(0, 0, 0));
            float4 p1 = Parameters.Load(int3(1, 0, 0));
            float4 p2 = Parameters.Load(int3(2, 0, 0));
            float4 p3 = Parameters.Load(int3(3, 0, 0));
            float4 p4 = Parameters.Load(int3(4, 0, 0));
            float4 p5 = Parameters.Load(int3(5, 0, 0));
            float4 p6 = Parameters.Load(int3(6, 0, 0));
            float time = p0.x;
            float agitation = p0.y;
            float twist = p0.z;
            float baseRadius = p0.w;
            uint lengthSegments = max((uint)p1.x, 1u);
            uint radialSegments = max((uint)p1.y, 3u);
            float papillaHeightScale = p2.x;
            float papillaFrequency = p2.y;
            float papillaWidthScale = p2.z;
            float rowAngle = p3.x;
            float skinMottling = p3.z;
            float pathLength = p3.w;
            float ventralTexture = p3.y;
            float irregularity = p1.w;
            float dorsalRoughness = p4.y;
            float flowSign = p4.z;
            float flowPhase = p4.w;
            float phase1 = p5.x;
            float phase2 = p5.y;
            float phase3 = p5.z;
            float psi0 = p5.w;
            float offA = p6.x;
            float offB = p6.y;
            float bumpOffset = p6.z;

            uint cell = vertexId / 6u;
            uint localVertex = vertexId % 6u;
            uint uCell = cell / radialSegments;
            uint vCell = cell - uCell * radialSegments;
            uint2 grid = BodyGridCorner(localVertex, uCell, vCell);
            float u = (float)grid.x / (float)lengthSegments;
            float phi = ((float)grid.y / (float)radialSegments) * TAU;

            float3 position = SurfacePosition(u, phi, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float du = max(0.0012, 0.45 / (float)lengthSegments);
            float dv = max(0.006, 0.45 * TAU / (float)radialSegments);
            float3 u0 = SurfacePosition(max(0.0, u - du), phi, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float3 u1 = SurfacePosition(min(1.0, u + du), phi, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float3 v0 = SurfacePosition(u, phi - dv, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float3 v1 = SurfacePosition(u, phi + dv, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float3 normal = normalize(cross(v1 - v0, u1 - u0));
            if (dot(normal, position - Centerline(u)) < 0.0) normal = -normal;

            float dorsal = Smooth01((VentralSmoothCos - cos(phi)) / VentralFadeCos);
            float papilla = PapillaHeight(u, phi, pathLength, baseRadius * 2.0,
                irregularity, papillaFrequency, papillaWidthScale, bumpOffset);

            VertexOutput output;
            output.Position = float4(position.x * 1.04, position.y * 1.66, 0.48 - position.z * 0.78, 1.0);
            output.Normal = normal;
            output.Uv = float2(u, phi / TAU);
            output.Kind = 0.0;
            output.ViewPosition = position;
            output.Angle = phi;
            output.Dorsal = dorsal;
            output.Papilla = papilla;
            output.SkinMottle = skinMottling;
            output.CupRow = 0.0;
            output.VentralTexture = ventralTexture;
            output.DorsalRoughness = dorsalRoughness;
            return output;
        }

        uint2 SuckerGridCorner(uint localVertex, uint ringCell, uint angleCell)
        {
            if (localVertex == 0) return uint2(ringCell, angleCell);
            if (localVertex == 1) return uint2(ringCell + 1, angleCell);
            if (localVertex == 2) return uint2(ringCell, angleCell + 1);
            if (localVertex == 3) return uint2(ringCell, angleCell + 1);
            if (localVertex == 4) return uint2(ringCell + 1, angleCell);
            return uint2(ringCell + 1, angleCell + 1);
        }

        float CupRho(uint ring)
        {
            return CupRhoValues[min(ring, 9u)];
        }

        float CupZ(uint ring)
        {
            return CupZValues[min(ring, 9u)];
        }

        float2 CupNormal(uint ring)
        {
            return CupNormalValues[min(ring, 9u)];
        }

        float2 CupProfile(float ring)
        {
            float clamped = saturate(ring) * 9.0;
            uint a = (uint)floor(clamped);
            uint b = min(a + 1u, 9u);
            float f = frac(clamped);
            return float2(lerp(CupRho(a), CupRho(b), f), lerp(CupZ(a), CupZ(b), f));
        }

        float2 CupProfileNormal(float ring)
        {
            float clamped = saturate(ring) * 9.0;
            uint a = (uint)floor(clamped);
            uint b = min(a + 1u, 9u);
            float f = frac(clamped);
            return normalize(lerp(CupNormal(a), CupNormal(b), f));
        }

        VertexOutput VSSuckerMain(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
        {
            float4 p0 = Parameters.Load(int3(0, 0, 0));
            float4 p1 = Parameters.Load(int3(1, 0, 0));
            float4 p2 = Parameters.Load(int3(2, 0, 0));
            float4 p3 = Parameters.Load(int3(3, 0, 0));
            float4 p4 = Parameters.Load(int3(4, 0, 0));
            float4 p5 = Parameters.Load(int3(5, 0, 0));
            float4 p6 = Parameters.Load(int3(6, 0, 0));
            float time = p0.x;
            float agitation = p0.y;
            float twist = p0.z;
            float baseRadius = p0.w;
            uint suckerCount = max((uint)p1.z, 1u);
            float suckerScale = p4.x;
            float papillaHeightScale = p2.x;
            float papillaFrequency = p2.y;
            float papillaWidthScale = p2.z;
            float cupLiftScale = p2.w;
            float rowAngle = p3.x;
            float skinMottling = p3.z;
            float pathLength = p3.w;
            float irregularity = p1.w;
            float dorsalRoughness = p4.y;
            float flowSign = p4.z;
            float flowPhase = p4.w;
            float phase1 = p5.x;
            float phase2 = p5.y;
            float phase3 = p5.z;
            float psi0 = p5.w;
            float offA = p6.x;
            float offB = p6.y;
            float bumpOffset = p6.z;

            uint row = instanceId / suckerCount;
            uint indexInRow = instanceId - row * suckerCount;
            float4 site = ControlPoints.Load(int3((int)indexInRow, (int)(2u + row), 0));
            float u = site.x;
            float cupScale = site.y;

            uint cell = vertexId / 6u;
            uint localVertex = vertexId % 6u;
            uint ringCell = cell / 32u;
            uint angleCell = cell - ringCell * 32u;
            uint2 grid = SuckerGridCorner(localVertex, ringCell, angleCell);
            float ring = (float)grid.x / 9.0;
            float phiCup = ((float)grid.y / 32.0) * TAU;

            float materialPhi = row == 0u ? rowAngle : -rowAngle;
            float psi = DiseasePsi(u, time, twist, agitation, pathLength, baseRadius * 2.0, psi0, phase3);
            float pitch = DiseasePitch(u, time, agitation, pathLength, baseRadius * 2.0, phase2);
            float surfaceAngle = materialPhi - psi;
            float3 tangent, side, frameNormal;
            MakeFrame(u, pitch, tangent, side, frameNormal);
            // StrokeParasite defines phi from the visible-depth axis: cos(phi) is the
            // toward-viewer component and sin(phi) is the lateral component.
            float3 radial = side * sin(surfaceAngle) + frameNormal * cos(surfaceAngle);
            float3 around = side * cos(surfaceAngle) - frameNormal * sin(surfaceAngle);
            float skin = SurfaceRadius(u, materialPhi, time, agitation, twist, pathLength,
                baseRadius, papillaHeightScale, papillaFrequency, papillaWidthScale, irregularity,
                phase1, phase2, phase3, psi0, offA, offB, bumpOffset, flowSign, flowPhase);
            float3 centerline = Centerline(u);
            float cupRadius = SuckerRadiusFrac * (baseRadius * Taper(u)) * cupScale * suckerScale;
            float lift = SuckerLiftDefault * cupRadius * cupLiftScale;

            float2 profile = CupProfile(ring);
            float rho = profile.x * cupRadius;
            float z = profile.y * lift;
            float x = rho * cos(phiCup);
            float y = rho * sin(phiCup);

            // Wrap the cup base around the curved tentacle skin exactly as the Disease
            // cup builder does: lateral displacement rotates the radial surface frame.
            float d = y / max(skin, 0.001);
            float sd = sin(d);
            float cd = cos(d);
            float3 cupRadial = radial * cd + around * sd;
            float3 cupAround = around * cd - radial * sd;
            float3 position = centerline + tangent * x + cupRadial * (skin + z);

            float2 profileNormal = CupProfileNormal(ring);
            float3 cupTangent = normalize(tangent * cos(phiCup) + cupAround * sin(phiCup));
            float3 normal = normalize(cupTangent * profileNormal.x + cupRadial * profileNormal.y);

            VertexOutput output;
            output.Position = float4(position.x * 1.04, position.y * 1.66, 0.48 - position.z * 0.78, 1.0);
            output.Normal = normal;
            output.Uv = float2(ring, phiCup / TAU);
            output.Kind = 1.0;
            output.ViewPosition = position;
            output.Angle = materialPhi;
            output.Dorsal = 0.0;
            output.Papilla = 0.0;
            output.SkinMottle = skinMottling;
            output.CupRow = (float)row;
            output.VentralTexture = 0.0;
            output.DorsalRoughness = dorsalRoughness;
            return output;
        }

        float4 PSMain(VertexOutput input) : SV_Target
        {
            float3 normal = normalize(input.Normal);
            float3 lightDir = normalize(float3(-0.42, 0.68, 0.76));
            float3 viewDir = normalize(float3(0.0, 0.02, 2.0) - input.ViewPosition);
            float3 halfDir = normalize(lightDir + viewDir);
            float diffuse = saturate(dot(normal, lightDir));
            float fresnel = pow(1.0 - saturate(dot(normal, viewDir)), 3.0);

            float3 albedo;
            float roughness;
            float specularStrength;
            if (input.Kind > 0.5)
            {
                float r = input.Uv.x;
                float cavity = Smooth01((r - 0.70) / 0.26);
                float innerWall = smoothstep(0.34, 0.63, r) * (1.0 - smoothstep(0.75, 0.94, r));
                float lip = exp(-pow((r - 0.67) / 0.105, 2.0));
                float rowVariation = input.CupRow * 0.018;
                float3 cupDeep = float3(0.008, 0.040, 0.020);
                float3 cupFlesh = float3(0.026, 0.105, 0.044);
                float3 cupLip = float3(0.105, 0.285, 0.105);
                albedo = cupDeep * (1.0 + cavity * 0.25)
                    + cupFlesh * innerWall
                    + cupLip * lip;
                albedo += rowVariation * float3(0.18, 0.55, 0.18);
                roughness = 0.31 + cavity * 0.24 + input.DorsalRoughness * 0.20;
                specularStrength = 0.48 * (1.0 - cavity * 0.54) + lip * 0.22;
            }
            else
            {
                float dorsal = input.Dorsal;
                float ventral = 1.0 - dorsal;
                float2 uv = input.Uv;
                float angleCos = cos(input.Angle);
                float angleSin = sin(input.Angle);
                float2 broadCoord = float2(uv.x * 32.0 + angleCos * 6.5,
                    uv.x * 13.0 + angleSin * 6.5);
                float2 midCoord = float2(uv.x * 117.0 + angleCos * 23.0,
                    uv.x * 47.0 + angleSin * 23.0);
                float2 fineCoord = float2(uv.x * 430.0 + angleCos * 61.0,
                    uv.x * 170.0 + angleSin * 61.0);
                float broadNoise = MaterialValueNoise(broadCoord);
                float midNoise = MaterialValueNoise(midCoord);
                float fineNoise = MaterialValueNoise(fineCoord);
                float mottle = ((broadNoise - 0.5) * 0.25 + (midNoise - 0.5) * 0.16)
                    * lerp(0.08, 1.0, saturate(input.SkinMottle));
                float poreCells = Hash21(floor(fineCoord * 0.72));
                float pores = smoothstep(0.82, 0.97, poreCells) * (0.10 + 0.18 * fineNoise)
                    * lerp(0.10, 1.0, saturate(input.SkinMottle));
                float ventralGrain = (fineNoise - 0.5) * input.VentralTexture * (1.0 - dorsal);
                float3 deepGreen = float3(0.008, 0.044, 0.022);
                float3 livingGreen = float3(0.022, 0.125, 0.050);
                float3 dorsalGreen = float3(0.050, 0.220, 0.082);
                float3 ventralGreen = float3(0.060, 0.185, 0.070);
                float3 papillaHighlight = float3(0.085, 0.165, 0.048) * input.Papilla;
                float3 dorsalGroove = float3(0.010, 0.052, 0.024) * input.Papilla;
                albedo = lerp(deepGreen, livingGreen, saturate(0.42 + mottle));
                albedo = lerp(albedo, ventralGreen, ventral * 0.76);
                albedo = lerp(albedo, dorsalGreen, dorsal * 0.34);
                albedo += papillaHighlight;
                albedo -= dorsalGroove;
                albedo *= 1.0 + (fineNoise - 0.5) * (0.16 + input.VentralTexture * 1.8) + mottle * 0.38 + ventralGrain;
                albedo *= 1.0 - pores * 0.36;
                albedo += (pores * 0.15 + (fineNoise - 0.5) * 0.035) * float3(0.24, 0.44, 0.23);
                roughness = lerp(0.39, 0.56, dorsal) + ventral * 0.035 + input.DorsalRoughness * dorsal * 0.35;
                specularStrength = lerp(0.30, 0.43, ventral);
            }

            float diffuseTerm = 0.23 + diffuse * 0.84;
            float shininess = lerp(62.0, 17.0, saturate(roughness));
            float specular = pow(saturate(dot(normal, halfDir)), shininess) * specularStrength;
            float3 highlightColor = input.Kind > 0.5
                ? float3(0.42, 0.66, 0.35)
                : float3(0.44, 0.78, 0.38);
            float3 color = albedo * diffuseTerm
                + highlightColor * (specular + fresnel * 0.10);
            color = color / (1.0 + color * 0.16);
            return float4(saturate(color), 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct TimestampDisjointData
    {
        public ulong Frequency;
        public int Disjoint;
    }

    private sealed class TimestampSet : IDisposable
    {
        public ID3D11Query Disjoint { get; }
        public ID3D11Query Start { get; }
        public ID3D11Query End { get; }
        public bool Pending;
        public long Frame;

        public TimestampSet(ID3D11Device device)
        {
            ID3D11Query disjoint = device.CreateQuery(QueryType.TimestampDisjoint);
            try
            {
                ID3D11Query start = device.CreateQuery(QueryType.Timestamp);
                try
                {
                    ID3D11Query end = device.CreateQuery(QueryType.Timestamp);
                    Disjoint = disjoint;
                    Start = start;
                    End = end;
                }
                catch
                {
                    start.Dispose();
                    throw;
                }
            }
            catch
            {
                disjoint.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            End.Dispose();
            Start.Dispose();
            Disjoint.Dispose();
            Pending = false;
        }
    }

    private readonly FluidSimulationProbe _fluid;
    private readonly float[] _parameters = new float[28];
    private readonly float[] _controlPoints = new float[64 * 4 * 4];
    private readonly float[] _suckerProfile = new float[SuckerProfileSteps + 1];
    private float _pathLength;
    private int _activeSuckersPerRow;
    private readonly TimestampSet?[] _timestampSets = new TimestampSet?[TimestampSetCount];
    private ID3D11DeviceContext? _deferredContext;
    private ID3D11VertexShader? _bodyVertexShader;
    private ID3D11VertexShader? _suckerVertexShader;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11Texture2D? _parameterTexture;
    private ID3D11ShaderResourceView? _parameterSrv;
    private ID3D11Texture2D? _controlTexture;
    private ID3D11ShaderResourceView? _controlSrv;
    private ID3D11Texture2D? _outputTexture;
    private ID3D11ShaderResourceView? _outputSrv;
    private ID3D11RenderTargetView? _outputRtv;
    private ID3D11Texture2D? _depthTexture;
    private ID3D11DepthStencilView? _depthView;
    private ID3D11DepthStencilState? _depthState;
    private ID3D11RasterizerState? _rasterizerState;
    private nint _devicePointer;
    private long _frame;
    private int _nextTimestampSet;
    private bool _disposed;
    private bool _gpuQueriesSupported;
    private bool _gpuQueriesAttempted;
    private double _cpuSubmitMilliseconds;
    private double _gpuMilliseconds;
    private int _gpuResultAgeFrames;
    private string _gpuTimingStatus = "GPU timestamp queries have not been initialized.";
    private string _status = "Waiting for the shared D3D11 device.";

    public GpuTentacleRenderer(FluidSimulationProbe fluid) => _fluid = fluid;

    public ImTextureID TextureId
    {
        get
        {
            nint pointer = _outputSrv?.NativePointer ?? 0;
            return Unsafe.As<nint, ImTextureID>(ref pointer);
        }
    }

    public double CpuSubmitMilliseconds => _cpuSubmitMilliseconds;
    public double GpuMilliseconds => _gpuMilliseconds;
    public int GpuResultAgeFrames => _gpuResultAgeFrames;
    public bool GpuTimingAvailable => _gpuQueriesSupported && _gpuMilliseconds > 0d;
    public string GpuTimingStatus => _gpuTimingStatus;
    public string Status => _status;
    public int ActiveSuckersPerRow => _activeSuckersPerRow;

    public bool Render(float time, float ribAmplitude, float ribFrequency, float twist,
        int lengthSegments, int radialSegments, int suckersPerRow, float suckerScale,
        float ribWidth, float ventralTexture, float dorsalRoughness, float suckerDepth,
        float suckerRowSpacing, float skinMottling, float ribIrregularity)
    {
        if (_disposed)
        {
            _status = "Renderer has been disposed.";
            return false;
        }

        ID3D11Device? device = _fluid.Device;
        ID3D11DeviceContext? immediate = _fluid.ImmediateContext;
        if (device == null || immediate == null)
        {
            _status = "Create the shared Fluid Lab GPU resources first.";
            return false;
        }

        try
        {
            EnsurePipeline(device);
            if (_deferredContext == null || _parameterTexture == null || _parameterSrv == null
                || _outputTexture == null || _outputSrv == null || _outputRtv == null
                || _controlTexture == null || _controlSrv == null
                || _depthTexture == null || _depthView == null || _depthState == null || _rasterizerState == null
                || _bodyVertexShader == null || _suckerVertexShader == null || _pixelShader == null)
            {
                _status = "GPU tentacle resources were not fully initialized.";
                return false;
            }

            _frame++;
            PollGpuQueries(immediate);

            var cpuTimer = Stopwatch.StartNew();
            _activeSuckersPerRow = BuildControlPoints(time, Math.Clamp(suckersPerRow, 0, MaxSuckersPerRow));

            // Seven compact float4 rows: pose/tessellation, body relief, ventral/material
            // controls, cup shading/flow, exact Disease phase seeds, and relief-field offsets.
            float diameterPixels = DiseaseRootRadius * 2f * PixelScale;
            float stepPixels = Math.Clamp(diameterPixels * 0.06f, 3.5f, 7.5f); // Thick StrokeParasite tier
            float bumpWavePixels = Math.Max(2.60f * stepPixels, 0.10f * diameterPixels);
            float papillaFrequency = _pathLength * PixelScale / Math.Max(bumpWavePixels, 0.001f)
                * Math.Clamp(ribFrequency, 0.60f, 1.60f);
            Vector3 root = SampleCenterline(0f, time);
            Vector3 tip = SampleCenterline(1f, time);
            float flowSign = tip.Y >= root.Y ? 1f : -1f; // StrokeParasite.Setup flow direction
            _parameters[0] = time;
            _parameters[1] = 0.30f; // restrained muscular agitation from Disease.FillRow
            _parameters[2] = Math.Clamp(twist, 0f, 1f);
            _parameters[3] = DiseaseRootRadius;
            _parameters[4] = Math.Clamp(lengthSegments, 1, 512);
            _parameters[5] = Math.Clamp(radialSegments, 3, 160);
            _parameters[6] = _activeSuckersPerRow;
            _parameters[7] = Math.Clamp(ribIrregularity, 0f, 1f);
            _parameters[8] = Math.Clamp(ribAmplitude, 0f, 0.30f);
            _parameters[9] = Math.Clamp(papillaFrequency, 1f, 128f);
            _parameters[10] = Math.Clamp(ribWidth, 0.45f, 1.75f);
            _parameters[11] = Math.Clamp(suckerDepth, 0.50f, 1.75f);
            _parameters[12] = Math.Clamp(suckerRowSpacing, 0.40f, 1.05f);
            _parameters[13] = Math.Clamp(ventralTexture, 0f, 0.10f);
            _parameters[14] = Math.Clamp(skinMottling, 0f, 1f);
            _parameters[15] = _pathLength;
            _parameters[16] = Math.Clamp(suckerScale, 0.55f, 1.45f);
            _parameters[17] = Math.Clamp(dorsalRoughness, 0f, 0.16f);
            _parameters[18] = flowSign;
            _parameters[19] = HashRange(DiseaseMorphologySeed + 92, 0f, 400f); // StrokePrimitive.Phase analogue
            _parameters[20] = HashRange(DiseaseMorphologySeed + 81, 0f, MathF.Tau);
            _parameters[21] = HashRange(DiseaseMorphologySeed + 82, 0f, MathF.Tau);
            _parameters[22] = HashRange(DiseaseMorphologySeed + 83, 0f, MathF.Tau);
            _parameters[23] = HashRange(DiseaseMorphologySeed + 84, 0f, MathF.Tau);
            _parameters[24] = HashRange(DiseaseMorphologySeed + 85, 0f, 400f);
            _parameters[25] = HashRange(DiseaseMorphologySeed + 86, 0f, 400f);
            _parameters[26] = HashRange(DiseaseMorphologySeed + 91, 0f, 200f);
            _parameters[27] = 0f;

            fixed (float* parametersPointer = _parameters)
                immediate.UpdateSubresource(_parameterTexture, 0u, null, (IntPtr)parametersPointer, ParameterWidth * 16u, ParameterWidth * 16u);
            fixed (float* controlPointsPointer = _controlPoints)
                immediate.UpdateSubresource(_controlTexture!, 0u, null, (IntPtr)controlPointsPointer,
                    ControlPointCount * 16u, ControlPointCount * 4u * 16u);

            _deferredContext.ClearRenderTargetView(_outputRtv, new Color4(0f, 0f, 0f, 0f));
            _deferredContext.ClearDepthStencilView(_depthView, DepthStencilClearFlags.Depth, 1f, 0);
            _deferredContext.OMSetRenderTargets(_outputRtv, _depthView);
            _deferredContext.OMSetDepthStencilState(_depthState);
            _deferredContext.RSSetState(_rasterizerState);
            _deferredContext.RSSetViewport(0f, 0f, TargetWidth, TargetHeight);
            _deferredContext.IASetInputLayout(null);
            _deferredContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _deferredContext.VSSetShaderResources(0, new[] { _parameterSrv, _controlSrv! });
            _deferredContext.PSSetShader(_pixelShader);
            _deferredContext.VSSetShader(_bodyVertexShader);
            int bodyVertexCount = checked(lengthSegments * radialSegments * 6);
            _deferredContext.Draw((uint)bodyVertexCount, 0);

            if (_activeSuckersPerRow > 0)
            {
                _deferredContext.VSSetShader(_suckerVertexShader);
                _deferredContext.DrawInstanced((uint)SuckerVertexCount, (uint)(_activeSuckersPerRow * 2), 0, 0);
            }

            _deferredContext.VSUnsetShaderResources(0, 2);
            _deferredContext.UnsetRenderTargets();
            using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);

            TimestampSet? timestampSet = GetWritableTimestampSet();
            if (timestampSet != null)
            {
                immediate.Begin(timestampSet.Disjoint);
                immediate.End(timestampSet.Start);
                immediate.ExecuteCommandList(commandList, true);
                immediate.End(timestampSet.End);
                immediate.End(timestampSet.Disjoint);
                timestampSet.Pending = true;
                timestampSet.Frame = _frame;
            }
            else
            {
                immediate.ExecuteCommandList(commandList, true);
            }
            cpuTimer.Stop();
            _cpuSubmitMilliseconds = cpuTimer.Elapsed.TotalMilliseconds;

            int suckerInstances = _activeSuckersPerRow * 2;
            int totalVertices = bodyVertexCount + suckerInstances * SuckerVertexCount;
            _status = $"Rendered · {bodyVertexCount:N0} body vertices · {suckerInstances:N0} Disease-profile cups ({_activeSuckersPerRow:N0}/row) · {totalVertices:N0} total vertex invocations · path {_pathLength:F3} · {TargetWidth}×{TargetHeight} target.";
            return true;
        }
        catch (Exception ex)
        {
            _status = "GPU tentacle render failed: " + ex.GetBaseException().Message;
            return false;
        }
    }

    private int BuildControlPoints(float time, int maxSuckersPerRow)
    {
        Array.Clear(_controlPoints, 0, _controlPoints.Length);
        _pathLength = 0f;
        Vector3 previous = default;
        for (int i = 0; i < (int)ControlPointCount; i++)
        {
            float u = i / (float)(ControlPointCount - 1);
            float u0 = MathF.Max(0f, u - 1f / (ControlPointCount - 1));
            float u1 = MathF.Min(1f, u + 1f / (ControlPointCount - 1));
            Vector3 center = SampleCenterline(u, time);
            Vector3 tangentDelta = SampleCenterline(u1, time) - SampleCenterline(u0, time);
            Vector3 tangent = tangentDelta.LengthSquared() > 1e-8f
                ? Vector3.Normalize(tangentDelta)
                : Vector3.UnitX;
            if (i > 0)
                _pathLength += Vector3.Distance(previous, center);
            previous = center;

            int positionOffset = i * 4;
            _controlPoints[positionOffset] = center.X;
            _controlPoints[positionOffset + 1] = center.Y;
            _controlPoints[positionOffset + 2] = center.Z;
            _controlPoints[positionOffset + 3] = DiseaseRootRadius;

            int tangentOffset = ((int)ControlPointCount + i) * 4;
            _controlPoints[tangentOffset] = tangent.X;
            _controlPoints[tangentOffset + 1] = tangent.Y;
            _controlPoints[tangentOffset + 2] = tangent.Z;
            _controlPoints[tangentOffset + 3] = 0f;
        }

        return BuildSuckerSites(maxSuckersPerRow);
    }

    private int BuildSuckerSites(int maxSuckersPerRow)
    {
        if (maxSuckersPerRow <= 0 || _pathLength <= 1e-4f)
            return 0;

        float diameter = DiseaseRootRadius * 2f;
        float scaleN = _pathLength / (SuckerPitch * diameter);
        _suckerProfile[0] = 0f;
        for (int i = 0; i < SuckerProfileSteps; i++)
        {
            float uMid = (i + 0.5f) / SuckerProfileSteps;
            float openUp = 1f + TipThinExtra * Smooth01((uMid - TipThinStart) / (1f - TipThinStart));
            _suckerProfile[i + 1] = _suckerProfile[i]
                + scaleN / (SuckerProfileSteps * DiseaseTaper(uMid) * openUp);
        }

        float nTotal = _suckerProfile[SuckerProfileSteps];
        int row0Count = 0;
        int row1Count = 0;
        for (int row = 0; row < 2; row++)
        {
            int rowCount = 0;
            for (int m = 0; m < maxSuckersPerRow; m++)
            {
                float n = SuckerFirst + m + 0.5f * row;
                if (n >= nTotal - 0.6f)
                    break;

                float u = UFromN(n);
                float refRadius = DiseaseRootRadius * DiseaseTaper(u);
                float refRadiusPixels = refRadius * PixelScale;
                float remainingPixels = (1f - u) * _pathLength * PixelScale;
                float grow = Smooth01(remainingPixels / (1.7f * refRadiusPixels + 1f));
                float small = Smooth01((2f * refRadiusPixels - 6f) / 7f);
                float cupScale = grow * small;
                float cupRadiusPixels = SuckerRadiusFraction * refRadiusPixels * cupScale;
                if (cupScale < 0.02f || cupRadiusPixels < 1f)
                    break;

                int offset = ((2 + row) * (int)ControlPointCount + rowCount) * 4;
                _controlPoints[offset] = u;
                _controlPoints[offset + 1] = cupScale;
                _controlPoints[offset + 2] = 0f;
                _controlPoints[offset + 3] = 0f;
                rowCount++;
            }

            if (row == 0) row0Count = rowCount;
            else row1Count = rowCount;
        }

        // Both rows are drawn with one instanced call, so keep a matched count.
        // The source layout staggers row 1 by half a pitch; it can lose the final
        // cup slightly earlier at the tapered tip.
        return Math.Min(row0Count, row1Count);
    }

    private static float Hash01(int seed)
    {
        unchecked
        {
            uint h = (uint)seed;
            h ^= h >> 16;
            h *= 0x7feb352du;
            h ^= h >> 15;
            h *= 0x846ca68bu;
            h ^= h >> 16;
            return (h & 0x00ffffffu) / 16777216f;
        }
    }

    private static float HashRange(int seed, float min, float max)
        => min + (max - min) * Hash01(seed);

    private float UFromN(float n)
    {
        int lo = 0;
        int hi = SuckerProfileSteps;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_suckerProfile[mid] <= n) lo = mid;
            else hi = mid;
        }

        float span = _suckerProfile[hi] - _suckerProfile[lo];
        float fraction = span > 1e-6f ? (n - _suckerProfile[lo]) / span : 0f;
        return (lo + fraction) / SuckerProfileSteps;
    }

    private static float DiseaseTaper(float u)
        => 0.075f + (1f - 0.075f) * MathF.Pow(Math.Clamp(1f - u, 0f, 1f), 0.78f);

    private static float Smooth01(float value)
    {
        float t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static Vector3 SampleCenterline(float u, float time)
    {
        float x = -1.08f + 1.94f * u;
        float y = -0.005f + 0.205f * MathF.Sin(u * 5.15f + time * 0.46f)
            + 0.105f * MathF.Sin(u * 10.35f - time * 0.29f)
            + 0.035f * MathF.Sin(u * 17.0f + time * 0.18f);
        return new Vector3(x, y, 0f);
    }

    private void EnsurePipeline(ID3D11Device device)
    {
        if (_devicePointer != device.NativePointer)
        {
            ReleaseResources();
            _devicePointer = device.NativePointer;
        }

        _deferredContext ??= device.CreateDeferredContext();
        _bodyVertexShader ??= device.CreateVertexShader(CompileShader("VSMain", "vs_5_0"));
        _suckerVertexShader ??= device.CreateVertexShader(CompileShader("VSSuckerMain", "vs_5_0"));
        _pixelShader ??= device.CreatePixelShader(CompileShader("PSMain", "ps_5_0"));

        if (_parameterTexture == null || _parameterSrv == null)
        {
            _parameterTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, ParameterWidth, 1,
                arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _parameterSrv = device.CreateShaderResourceView(_parameterTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }

        if (_controlTexture == null || _controlSrv == null)
        {
            _controlTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, ControlPointCount, 4,
                arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _controlSrv = device.CreateShaderResourceView(_controlTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }

        if (_outputTexture == null || _outputSrv == null || _outputRtv == null)
        {
            _outputTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm, TargetWidth, TargetHeight,
                arraySize: 1, mipLevels: 1, initialData: null,
                bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _outputSrv = device.CreateShaderResourceView(_outputTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
            _outputRtv = device.CreateRenderTargetView(_outputTexture,
                new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
        }

        if (_depthTexture == null || _depthView == null)
        {
            _depthTexture = device.CreateTexture2D(Format.D32_Float, TargetWidth, TargetHeight, 1, 1, null, BindFlags.DepthStencil);
            _depthView = device.CreateDepthStencilView(_depthTexture,
                new DepthStencilViewDescription(_depthTexture, DepthStencilViewDimension.Texture2D));
        }

        if (_depthState == null)
        {
            // Vortice 3.8.x exposes the D3D11 descriptor as DepthStencilDescription.
            // The target uses a conventional local depth buffer (clear=1, LessEqual).
            DepthStencilDescription description = DepthStencilDescription.Default;
            description.DepthEnable = true;
            description.DepthFunc = ComparisonFunction.LessEqual;
            description.DepthWriteMask = DepthWriteMask.All;
            _depthState = device.CreateDepthStencilState(description);
        }

        if (_rasterizerState == null)
        {
            // CullNone is a solid-fill rasterizer with depth clipping enabled.
            _rasterizerState = device.CreateRasterizerState(RasterizerDescription.CullNone);
        }

        if (!_gpuQueriesAttempted)
        {
            _gpuQueriesAttempted = true;
            try
            {
                for (int i = 0; i < _timestampSets.Length; i++)
                    _timestampSets[i] = new TimestampSet(device);
                _gpuQueriesSupported = true;
                _gpuTimingStatus = "Asynchronous timestamp/disjoint queries active.";
            }
            catch (Exception ex)
            {
                foreach (TimestampSet? set in _timestampSets) set?.Dispose();
                Array.Clear(_timestampSets, 0, _timestampSets.Length);
                _gpuQueriesSupported = false;
                _gpuTimingStatus = "GPU timing unavailable: " + ex.GetBaseException().Message;
            }
        }
    }

    private TimestampSet? GetWritableTimestampSet()
    {
        if (!_gpuQueriesSupported) return null;
        for (int i = 0; i < _timestampSets.Length; i++)
        {
            int index = (_nextTimestampSet + i) % _timestampSets.Length;
            TimestampSet? candidate = _timestampSets[index];
            if (candidate == null || candidate.Pending) continue;
            _nextTimestampSet = (index + 1) % _timestampSets.Length;
            return candidate;
        }
        _gpuTimingStatus = "All timestamp slots are still pending; this frame was not timed to avoid a GPU stall.";
        return null;
    }

    private void PollGpuQueries(ID3D11DeviceContext immediate)
    {
        if (!_gpuQueriesSupported) return;
        foreach (TimestampSet? set in _timestampSets)
        {
            if (set == null || !set.Pending) continue;
            if (!immediate.GetData(set.Disjoint, AsyncGetDataFlags.DoNotFlush, out TimestampDisjointData disjoint)
                || !immediate.GetData(set.Start, AsyncGetDataFlags.DoNotFlush, out ulong start)
                || !immediate.GetData(set.End, AsyncGetDataFlags.DoNotFlush, out ulong end))
                continue;

            set.Pending = false;
            if (disjoint.Disjoint == 0 && disjoint.Frequency > 0 && end >= start)
            {
                _gpuMilliseconds = (end - start) * 1000d / disjoint.Frequency;
                _gpuResultAgeFrames = (int)Math.Clamp(_frame - set.Frame, 0, int.MaxValue);
                _gpuTimingStatus = $"Valid GPU timestamps · {disjoint.Frequency:N0} Hz · {(_gpuResultAgeFrames == 0 ? "same-frame ready" : $"{_gpuResultAgeFrames} frame(s) delayed")}.";
            }
            else
            {
                _gpuTimingStatus = "GPU timestamp interval was disjoint; waiting for a valid sample.";
            }
        }
    }

    public void ResetResources()
    {
        if (_disposed) return;
        ReleaseResources();
        _status = "GPU tentacle resources released.";
        _gpuTimingStatus = "GPU timestamp queries have not been initialized.";
    }

    private void ReleaseResources()
    {
        foreach (TimestampSet? set in _timestampSets) set?.Dispose();
        Array.Clear(_timestampSets, 0, _timestampSets.Length);
        _gpuQueriesSupported = false;
        _gpuQueriesAttempted = false;
        _nextTimestampSet = 0;
        _deferredContext?.Dispose(); _deferredContext = null;
        _rasterizerState?.Dispose(); _rasterizerState = null;
        _depthState?.Dispose(); _depthState = null;
        _depthView?.Dispose(); _depthView = null;
        _depthTexture?.Dispose(); _depthTexture = null;
        _outputRtv?.Dispose(); _outputRtv = null;
        _outputSrv?.Dispose(); _outputSrv = null;
        _outputTexture?.Dispose(); _outputTexture = null;
        _controlSrv?.Dispose(); _controlSrv = null;
        _controlTexture?.Dispose(); _controlTexture = null;
        _parameterSrv?.Dispose(); _parameterSrv = null;
        _parameterTexture?.Dispose(); _parameterTexture = null;
        _pixelShader?.Dispose(); _pixelShader = null;
        _suckerVertexShader?.Dispose(); _suckerVertexShader = null;
        _bodyVertexShader?.Dispose(); _bodyVertexShader = null;
        _devicePointer = 0;
    }

    private static byte[] CompileShader(string entryPoint, string target)
    {
        byte[] source = Encoding.UTF8.GetBytes(ShaderSource);
        IntPtr compiledBlob = IntPtr.Zero;
        IntPtr errorBlob = IntPtr.Zero;
        try
        {
            int result;
            fixed (byte* sourcePointer = source)
            {
                result = D3DCompile((IntPtr)sourcePointer, (nuint)source.Length, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, entryPoint, target, 1u << 11, 0, out compiledBlob, out errorBlob);
            }
            if (result < 0)
            {
                string details = errorBlob != IntPtr.Zero
                    ? Encoding.UTF8.GetString(CopyCompilerBlob(errorBlob)).TrimEnd('\0', '\r', '\n')
                    : "No compiler diagnostic was returned.";
                throw new InvalidOperationException($"HLSL compilation failed for {entryPoint} ({target}): {details} (HRESULT 0x{result:X8}).");
            }
            if (compiledBlob == IntPtr.Zero)
                throw new InvalidOperationException($"D3DCompile returned no bytecode for {entryPoint} ({target}).");
            return CopyCompilerBlob(compiledBlob);
        }
        finally
        {
            if (compiledBlob != IntPtr.Zero) Marshal.Release(compiledBlob);
            if (errorBlob != IntPtr.Zero) Marshal.Release(errorBlob);
        }
    }

    private static byte[] CopyCompilerBlob(IntPtr blob)
    {
        void** vtable = *(void***)blob;
        var getBufferPointer = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtable[3];
        var getBufferSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)vtable[4];
        IntPtr data = getBufferPointer(blob);
        nuint nativeSize = getBufferSize(blob);
        if (nativeSize > int.MaxValue)
            throw new InvalidOperationException("D3DCompile returned an unexpectedly large blob.");
        byte[] bytes = new byte[checked((int)nativeSize)];
        if (bytes.Length > 0) Marshal.Copy(data, bytes, 0, bytes.Length);
        return bytes;
    }

    [DllImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr sourceData, nuint sourceDataSize, IntPtr sourceName, IntPtr defines,
        IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entryPoint, [MarshalAs(UnmanagedType.LPStr)] string target,
        uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseResources();
    }
}
