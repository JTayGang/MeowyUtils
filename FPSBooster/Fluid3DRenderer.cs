using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FPSBooster;

/// <summary>
/// Reconstructs a smooth screen-space surface from world-space 3D particle spheres.
/// CPU ray/sphere rasterization writes reversed-Z depth and sphere normals into a plugin-owned
/// texture. Two GPU bilateral passes smooth the depth field, merge tiny coherent particle gaps,
/// and filter normals before a glossy water-shading and optional scene-depth pass.
/// </summary>
internal sealed class Fluid3DRenderer : IDisposable
{
    private const uint RenderWidth = 768;

    private const string ShaderSource = """
        struct VertexOutput
        {
            float4 Position : SV_Position;
        };

        VertexOutput VSMain(uint vertexId : SV_VertexID)
        {
            float2 p = float2((vertexId << 1) & 2, vertexId & 2);
            VertexOutput output;
            output.Position = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return output;
        }

        Texture2D<float4> SurfaceField : register(t0); // raw/filtered reversed-Z depth, world normal xyz
        Texture2D<float> SceneDepth : register(t1);
        Texture2D<float4> Parameters : register(t2);

        // Separable bilateral surface reconstruction. It smooths the depth field as well as
        // normals, and fills only tiny holes whose neighboring depths form one coherent cluster.
        // The two passes run on the GPU at the reduced fluid-render resolution.
        float4 FilterSurface(float4 position, int2 axis)
        {
            uint width;
            uint height;
            SurfaceField.GetDimensions(width, height);
            int2 pixel = clamp(int2(position.xy), int2(0, 0), int2(width, height) - 1);
            float4 center = SurfaceField.Load(int3(pixel, 0));
            float4 p3 = Parameters.Load(int3(3, 0, 0));
            float merge = saturate(p3.y);
            int radius = 1 + (int)round(merge * 3.0);
            float spatialSigma = 0.85 + merge * 1.35;

            float referenceDepth = center.x;
            bool centerValid = center.x > 0.000001;
            float minDepth = 1.0;
            float maxDepth = 0.0;
            int validCount = 0;

            // A missing center pixel is filled only when at least two neighbors agree in depth.
            // This bridges small inter-particle pinholes without joining unrelated surfaces.
            if (!centerValid)
            {
                [unroll]
                for (int offset = -4; offset <= 4; offset++)
                {
                    if (offset == 0 || abs(offset) > radius)
                        continue;
                    int2 samplePixel = clamp(pixel + axis * offset, int2(0, 0), int2(width, height) - 1);
                    float4 sample = SurfaceField.Load(int3(samplePixel, 0));
                    if (sample.x <= 0.000001)
                        continue;
                    minDepth = min(minDepth, sample.x);
                    maxDepth = max(maxDepth, sample.x);
                    validCount++;
                }

                float fillTolerance = max(0.00028, maxDepth * (0.035 + merge * 0.055));
                if (validCount < 2 || (maxDepth - minDepth) > fillTolerance)
                    return float4(0, 0, 0, 0);
                referenceDepth = (minDepth + maxDepth) * 0.5;
            }

            float depthTolerance = max(0.00022, referenceDepth * (0.020 + merge * 0.050));
            float3 normalSum = 0.0;
            float3 fallbackNormal = centerValid ? center.yzw : float3(0.0, 1.0, 0.0);
            float bestFallbackDepth = -1.0;
            float weightedDepth = 0.0;
            float weightSum = 0.0;
            [unroll]
            for (int offset = -4; offset <= 4; offset++)
            {
                if (abs(offset) > radius)
                    continue;
                int2 samplePixel = clamp(pixel + axis * offset, int2(0, 0), int2(width, height) - 1);
                float4 sample = SurfaceField.Load(int3(samplePixel, 0));
                if (sample.x <= 0.000001)
                    continue;
                float delta = abs(sample.x - referenceDepth);
                if (delta > depthTolerance)
                    continue;
                float spatialWeight = exp(-0.5 * (offset * offset) / (spatialSigma * spatialSigma));
                float depthWeight = exp(-delta / max(depthTolerance * 0.55, 0.000001));
                float weight = spatialWeight * depthWeight;
                weightedDepth += sample.x * weight;
                normalSum += sample.yzw * weight;
                if (sample.x > bestFallbackDepth)
                {
                    bestFallbackDepth = sample.x;
                    fallbackNormal = sample.yzw;
                }
                weightSum += weight;
            }

            if (weightSum < 0.0001)
                return centerValid ? center : float4(0, 0, 0, 0);

            float normalLengthSquared = dot(normalSum, normalSum);
            float3 filteredNormal = normalLengthSquared > 1e-8
                ? normalSum * rsqrt(normalLengthSquared)
                : normalize(fallbackNormal);
            return float4(weightedDepth / weightSum, filteredNormal);
        }

        float4 PSFilterHorizontal(float4 position : SV_Position) : SV_Target
        {
            return FilterSurface(position, int2(1, 0));
        }

        float4 PSFilterVertical(float4 position : SV_Position) : SV_Target
        {
            return FilterSurface(position, int2(0, 1));
        }

        float4 PSMain(float4 position : SV_Position) : SV_Target
        {
            uint width;
            uint height;
            SurfaceField.GetDimensions(width, height);
            int2 pixel = clamp(int2(position.xy), int2(0, 0), int2(width, height) - 1);
            float4 center = SurfaceField.Load(int3(pixel, 0));
            if (center.x <= 0.000001)
                return float4(0, 0, 0, 0);

            float4 p0 = Parameters.Load(int3(0, 0, 0)); // depth size x/y, has scene depth, bias
            float4 p1 = Parameters.Load(int3(1, 0, 0)); // opacity, smoothness, view direction x/y
            float4 p2 = Parameters.Load(int3(2, 0, 0)); // view direction z, light direction xyz
            float4 p3 = Parameters.Load(int3(3, 0, 0)); // debug mode, surface merge, roughness, reserved

            if (p0.z > 0.5)
            {
                int2 sceneSize = int2(p0.xy);
                float2 uv = (float2(pixel) + 0.5) / float2(width, height);
                int2 scenePixel = clamp(int2(uv * float2(sceneSize)), int2(0, 0), sceneSize - 1);
                float sceneDepth = SceneDepth.Load(int3(scenePixel, 0));
                if (sceneDepth > center.x + p0.w)
                {
                    if (p3.x > 0.5 && p3.x < 1.5)
                        return float4(0.95, 0.03, 0.015, 0.9); // occluded diagnostic
                    return float4(0, 0, 0, 0);
                }
                if (p3.x > 0.5 && p3.x < 1.5)
                    return float4(0.04, 0.95, 0.12, 0.9); // visible diagnostic
            }
            else if (p3.x > 0.5 && p3.x < 1.5)
            {
                return float4(0.05, 0.35, 1.0, 0.9);
            }

            float3 normalSum = center.yzw;
            float normalWeight = 1.0;
            float depthThreshold = max(0.00035, center.x * 0.012);
            int radius = (int)round(saturate(p1.y) * 2.0) + 1;
            [unroll]
            for (int y = -2; y <= 2; y++)
            {
                [unroll]
                for (int x = -2; x <= 2; x++)
                {
                    if (x == 0 && y == 0)
                        continue;
                    if (abs(x) > radius || abs(y) > radius)
                        continue;
                    int2 samplePixel = clamp(pixel + int2(x, y), int2(0, 0), int2(width, height) - 1);
                    float4 sample = SurfaceField.Load(int3(samplePixel, 0));
                    if (sample.x > 0.000001 && abs(sample.x - center.x) <= depthThreshold)
                    {
                        float weight = 1.0 / (1.0 + x * x + y * y);
                        normalSum += sample.yzw * weight;
                        normalWeight += weight;
                    }
                }
            }

            float3 normal = normalize(normalSum / max(normalWeight, 0.0001));
            float3 viewDirection = normalize(-float3(p1.z, p1.w, p2.x));
            if (dot(normal, viewDirection) < 0.0)
                normal = -normal;
            float3 lightDirection = normalize(p2.yzw);
            float3 halfVector = normalize(lightDirection + viewDirection);
            float ndl = saturate(dot(normal, lightDirection));
            float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(dot(normal, viewDirection)), 5.0);
            float roughness = saturate(p3.z);
            float specularPower = lerp(180.0, 24.0, roughness);
            float broadPower = lerp(34.0, 9.0, roughness);
            float specular = pow(saturate(dot(normal, halfVector)), specularPower) * lerp(1.75, 0.42, roughness);
            float broadSpecular = pow(saturate(dot(normal, halfVector)), broadPower) * lerp(0.16, 0.055, roughness);

            float3 deepWater = float3(0.004, 0.040, 0.055);
            float3 litWater = float3(0.018, 0.235, 0.295);
            float3 color = lerp(deepWater, litWater, 0.16 + ndl * 0.50);
            color = lerp(color, float3(0.12, 0.48, 0.55), fresnel * 0.38);
            color += specular.xxx + broadSpecular.xxx;

            float alpha = saturate((0.58 + fresnel * 0.20 + broadSpecular * 0.35) * p1.x);
            return float4(saturate(color), alpha);
        }
        """;

    private readonly FluidSimulationProbe _fluid;
    private ID3D11DeviceContext? _deferredContext;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11PixelShader? _filterHorizontalShader;
    private ID3D11PixelShader? _filterVerticalShader;
    private ID3D11Texture2D? _surfaceTexture;
    private ID3D11ShaderResourceView? _surfaceSrv;
    private ID3D11Texture2D? _filterATexture;
    private ID3D11ShaderResourceView? _filterASrv;
    private ID3D11RenderTargetView? _filterARtv;
    private ID3D11Texture2D? _filterBTexture;
    private ID3D11ShaderResourceView? _filterBSrv;
    private ID3D11RenderTargetView? _filterBRtv;
    private ID3D11Texture2D? _outputTexture;
    private ID3D11ShaderResourceView? _outputSrv;
    private ID3D11RenderTargetView? _outputRtv;
    private ID3D11Texture2D? _parameterTexture;
    private ID3D11ShaderResourceView? _parameterSrv;
    private ID3D11Texture2D? _fallbackDepthTexture;
    private ID3D11ShaderResourceView? _fallbackDepthSrv;
    private float[] _surfacePixels = Array.Empty<float>();
    private Vector3[] _rayOrigins = Array.Empty<Vector3>();
    private Vector3[] _rayDirections = Array.Empty<Vector3>();
    private bool[] _validRays = Array.Empty<bool>();
    private readonly float[] _parameters = new float[16];
    private uint _width;
    private uint _height;
    private nint _devicePointer;
    private int _coveredPixels;
    private double _rasterMilliseconds;
    private string _status = "3D surface renderer has not been initialized.";
    private bool _disposed;

    public Fluid3DRenderer(FluidSimulationProbe fluid) => _fluid = fluid;

    public ImTextureID TextureId
    {
        get
        {
            nint pointer = _outputSrv?.NativePointer ?? 0;
            return Unsafe.As<nint, ImTextureID>(ref pointer);
        }
    }

    public bool HasOutput => _outputSrv != null;
    public int CoveredPixels => _coveredPixels;
    public double RasterMilliseconds => _rasterMilliseconds;
    public string Status => _status;

    public unsafe bool Render(ReadOnlySpan<Vector3> particles, float particleRadius, float visualRadiusScale,
        Matrix4x4 viewProjection, Vector2 viewportSize, ID3D11ShaderResourceView? sceneDepthSrv,
        uint sceneDepthWidth, uint sceneDepthHeight, float opacity, float normalSmoothing,
        float surfaceMerge, float roughness, float depthBias, int debugMode)
    {
        if (_disposed || particles.Length == 0 || viewportSize.X <= 1f || viewportSize.Y <= 1f)
        {
            _status = "No particles or invalid viewport; 3D surface pass skipped.";
            return false;
        }

        ID3D11Device? device = _fluid.Device;
        ID3D11DeviceContext? immediate = _fluid.ImmediateContext;
        if (device == null || immediate == null)
        {
            _status = "Create the Fluid Lab GPU resources first so the shared D3D11 device is available.";
            return false;
        }

        try
        {
            uint height = (uint)Math.Clamp((int)MathF.Round(RenderWidth * viewportSize.Y / viewportSize.X), 256, 512);
            EnsurePipeline(device, RenderWidth, height);
            if (!Matrix4x4.Invert(viewProjection, out Matrix4x4 inverseViewProjection))
            {
                _status = "Selected DSV-bound Control ViewProjection is not invertible.";
                return false;
            }

            long rasterStart = System.Diagnostics.Stopwatch.GetTimestamp();
            BuildCameraRays(inverseViewProjection);
            float renderRadius = particleRadius * Math.Clamp(visualRadiusScale, 0.90f, 1.55f);
            RasterizeParticles(particles, renderRadius, viewProjection);
            _rasterMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - rasterStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

            uint rowPitch = checked(_width * 16u);
            uint depthPitch = checked(rowPitch * _height);
            fixed (float* pixels = _surfacePixels)
            {
                immediate.UpdateSubresource(_surfaceTexture!, 0u, null, (IntPtr)pixels, rowPitch, depthPitch);
            }

            Array.Clear(_parameters);
            _parameters[0] = sceneDepthSrv != null ? sceneDepthWidth : 1f;
            _parameters[1] = sceneDepthSrv != null ? sceneDepthHeight : 1f;
            _parameters[2] = sceneDepthSrv != null ? 1f : 0f;
            _parameters[3] = Math.Clamp(depthBias, 0f, 0.00001f);
            _parameters[4] = Math.Clamp(opacity, 0.1f, 1f);
            _parameters[5] = Math.Clamp(normalSmoothing, 0f, 1f);
            Vector3 viewDirection = GetCenterRayDirection();
            _parameters[6] = viewDirection.X;
            _parameters[7] = viewDirection.Y;
            _parameters[8] = viewDirection.Z;
            _parameters[9] = -0.42f;
            _parameters[10] = 0.82f;
            _parameters[11] = 0.38f;
            _parameters[12] = Math.Clamp(debugMode, 0, 1);
            _parameters[13] = Math.Clamp(surfaceMerge, 0f, 1f);
            _parameters[14] = Math.Clamp(roughness, 0.025f, 0.45f);
            fixed (float* parameterPointer = _parameters)
            {
                immediate.UpdateSubresource(_parameterTexture!, 0u, null, (IntPtr)parameterPointer, 64u, 64u);
            }

            ID3D11ShaderResourceView depthView = sceneDepthSrv ?? _fallbackDepthSrv!;
            _deferredContext!.RSSetViewport(0f, 0f, _width, _height);
            _deferredContext.IASetInputLayout(null);
            _deferredContext.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _deferredContext.VSSetShader(_vertexShader!);

            // Horizontal bilateral depth/normal smoothing and first-stage pinhole bridging.
            _deferredContext.OMSetRenderTargets(_filterARtv!);
            _deferredContext.PSSetShader(_filterHorizontalShader!);
            _deferredContext.PSSetShaderResources(0, new[] { _surfaceSrv!, _fallbackDepthSrv!, _parameterSrv! });
            _deferredContext.Draw(3, 0);
            _deferredContext.PSUnsetShaderResources(0, 3);
            _deferredContext.UnsetRenderTargets();

            // Vertical pass completes the separable filter and fills tiny coherent pinholes left by the horizontal pass.
            _deferredContext.OMSetRenderTargets(_filterBRtv!);
            _deferredContext.PSSetShader(_filterVerticalShader!);
            _deferredContext.PSSetShaderResources(0, new[] { _filterASrv!, _fallbackDepthSrv!, _parameterSrv! });
            _deferredContext.Draw(3, 0);
            _deferredContext.PSUnsetShaderResources(0, 3);
            _deferredContext.UnsetRenderTargets();

            // Composite the smoothed implicit-looking surface against the live scene depth.
            _deferredContext.OMSetRenderTargets(_outputRtv!);
            _deferredContext.PSSetShader(_pixelShader!);
            _deferredContext.PSSetShaderResources(0, new[] { _filterBSrv!, depthView, _parameterSrv! });
            _deferredContext.Draw(3, 0);
            _deferredContext.PSUnsetShaderResources(0, 3);
            _deferredContext.UnsetRenderTargets();
            using ID3D11CommandList commandList = _deferredContext.FinishCommandList(false);
            immediate.ExecuteCommandList(commandList, true);

            _status = $"3D liquid surface submitted · {particles.Length:N0} particles · {_coveredPixels:N0} raw pixels · {_width}×{_height} · CPU sphere raster {_rasterMilliseconds:F2} ms · bilateral GPU surface merge {surfaceMerge:F2} · render radius {visualRadiusScale:F2}× · scene depth {(sceneDepthSrv != null ? "active" : "unavailable; depthless preview")}.";
            return true;
        }
        catch (Exception ex)
        {
            _status = "3D surface render failed: " + ex.GetBaseException().Message;
            return false;
        }
    }

    private void BuildCameraRays(Matrix4x4 inverseViewProjection)
    {
        int count = checked((int)(_width * _height));
        if (_rayOrigins.Length != count)
        {
            _rayOrigins = new Vector3[count];
            _rayDirections = new Vector3[count];
            _validRays = new bool[count];
        }

        for (int y = 0; y < (int)_height; y++)
        for (int x = 0; x < (int)_width; x++)
        {
            int index = y * (int)_width + x;
            float ndcX = 2f * ((x + 0.5f) / _width) - 1f;
            float ndcY = 1f - 2f * ((y + 0.5f) / _height);
            Vector4 nearH = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), inverseViewProjection);
            Vector4 farH = Vector4.Transform(new Vector4(ndcX, ndcY, 0f, 1f), inverseViewProjection);
            if (!float.IsFinite(nearH.W) || MathF.Abs(nearH.W) < 1e-7f)
            {
                _validRays[index] = false;
                continue;
            }

            Vector3 nearPoint = new(nearH.X / nearH.W, nearH.Y / nearH.W, nearH.Z / nearH.W);
            Vector3 direction;
            if (MathF.Abs(farH.W) < 1e-7f)
                direction = new Vector3(farH.X, farH.Y, farH.Z);
            else
            {
                Vector3 farPoint = new(farH.X / farH.W, farH.Y / farH.W, farH.Z / farH.W);
                direction = farPoint - nearPoint;
            }

            float lengthSquared = direction.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-10f)
            {
                _validRays[index] = false;
                continue;
            }
            _rayOrigins[index] = nearPoint;
            _rayDirections[index] = direction / MathF.Sqrt(lengthSquared);
            _validRays[index] = true;
        }
    }

    private void RasterizeParticles(ReadOnlySpan<Vector3> particles, float particleRadius, Matrix4x4 viewProjection)
    {
        Array.Clear(_surfacePixels);
        _coveredPixels = 0;
        float radius = Math.Clamp(particleRadius, 0.035f, 0.25f);
        int width = (int)_width;
        int height = (int)_height;

        for (int particleIndex = 0; particleIndex < particles.Length; particleIndex++)
        {
            Vector3 center = particles[particleIndex];
            if (!TryProject(center, viewProjection, out Vector2 centerPixel, out float centerDepth, out float clipW))
                continue;
            if (clipW <= 0.001f || centerDepth < -0.15f || centerDepth > 1.15f)
                continue;

            float radiusX = 2f;
            float radiusY = 2f;
            ExpandProjectedRadius(center, Vector3.UnitX, radius, viewProjection, centerPixel, ref radiusX, ref radiusY);
            ExpandProjectedRadius(center, Vector3.UnitY, radius, viewProjection, centerPixel, ref radiusX, ref radiusY);
            ExpandProjectedRadius(center, Vector3.UnitZ, radius, viewProjection, centerPixel, ref radiusX, ref radiusY);
            // The screen-space projection of a sphere can extend along a diagonal combination
            // of world axes. Inflate the maximum single-axis estimate so the particle quad never
            // misses a visible cap at oblique camera angles.
            radiusX = Math.Clamp(radiusX * 1.75f + 1.5f, 2f, width * 0.25f);
            radiusY = Math.Clamp(radiusY * 1.75f + 1.5f, 2f, height * 0.45f);

            int minX = Math.Clamp((int)MathF.Floor(centerPixel.X - radiusX), 0, width - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(centerPixel.X + radiusX), 0, width - 1);
            int minY = Math.Clamp((int)MathF.Floor(centerPixel.Y - radiusY), 0, height - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(centerPixel.Y + radiusY), 0, height - 1);
            if (maxX < minX || maxY < minY)
                continue;

            float radiusSquared = radius * radius;
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                int pixelIndex = y * width + x;
                if (!_validRays[pixelIndex])
                    continue;
                Vector3 rayOrigin = _rayOrigins[pixelIndex];
                Vector3 rayDirection = _rayDirections[pixelIndex];
                Vector3 toCenter = center - rayOrigin;
                float along = Vector3.Dot(toCenter, rayDirection);
                float perpendicularSquared = toCenter.LengthSquared() - along * along;
                float discriminant = radiusSquared - perpendicularSquared;
                if (discriminant < 0f)
                    continue;

                float frontDistance = along - MathF.Sqrt(discriminant);
                if (frontDistance <= 0f)
                    frontDistance = along + MathF.Sqrt(discriminant);
                if (frontDistance <= 0f)
                    continue;

                Vector3 hitPoint = rayOrigin + rayDirection * frontDistance;
                Vector4 hitClip = Vector4.Transform(new Vector4(hitPoint, 1f), viewProjection);
                if (!float.IsFinite(hitClip.W) || hitClip.W <= 0.001f)
                    continue;
                float depth = hitClip.Z / hitClip.W;
                if (!float.IsFinite(depth) || depth < 0f || depth > 1f)
                    continue;

                int offset = pixelIndex * 4;
                if (depth <= _surfacePixels[offset])
                    continue;
                bool firstSurfaceHit = _surfacePixels[offset] <= 0.000001f;
                Vector3 normal = (hitPoint - center) / radius;
                float normalLength = normal.LengthSquared();
                if (normalLength > 1e-6f)
                    normal /= MathF.Sqrt(normalLength);
                _surfacePixels[offset] = depth;
                _surfacePixels[offset + 1] = normal.X;
                _surfacePixels[offset + 2] = normal.Y;
                _surfacePixels[offset + 3] = normal.Z;
                if (firstSurfaceHit)
                    _coveredPixels++;
            }
        }
    }

    private void ExpandProjectedRadius(Vector3 center, Vector3 axis, float radius, Matrix4x4 viewProjection,
        Vector2 centerPixel, ref float radiusX, ref float radiusY)
    {
        if (TryProject(center + axis * radius, viewProjection, out Vector2 positive, out _, out _))
        {
            radiusX = Math.Max(radiusX, MathF.Abs(positive.X - centerPixel.X));
            radiusY = Math.Max(radiusY, MathF.Abs(positive.Y - centerPixel.Y));
        }
        if (TryProject(center - axis * radius, viewProjection, out Vector2 negative, out _, out _))
        {
            radiusX = Math.Max(radiusX, MathF.Abs(negative.X - centerPixel.X));
            radiusY = Math.Max(radiusY, MathF.Abs(negative.Y - centerPixel.Y));
        }
    }

    private bool TryProject(Vector3 world, Matrix4x4 viewProjection, out Vector2 pixel, out float depth, out float clipW)
    {
        pixel = default;
        depth = 0f;
        clipW = 0f;
        Vector4 clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
        if (!float.IsFinite(clip.W) || clip.W <= 0.001f || !float.IsFinite(clip.X) || !float.IsFinite(clip.Y))
            return false;
        float inverseW = 1f / clip.W;
        float ndcX = clip.X * inverseW;
        float ndcY = clip.Y * inverseW;
        depth = clip.Z * inverseW;
        clipW = clip.W;
        if (!float.IsFinite(ndcX) || !float.IsFinite(ndcY) || !float.IsFinite(depth)
            || MathF.Abs(ndcX) > 8f || MathF.Abs(ndcY) > 8f)
            return false;
        pixel = new Vector2((ndcX * 0.5f + 0.5f) * _width, (0.5f - ndcY * 0.5f) * _height);
        return true;
    }

    private Vector3 GetCenterRayDirection()
    {
        int index = ((int)_height / 2) * (int)_width + (int)_width / 2;
        return _validRays.Length > index && _validRays[index] ? _rayDirections[index] : new Vector3(0f, 0f, 1f);
    }

    private void EnsurePipeline(ID3D11Device device, uint width, uint height)
    {
        if (_devicePointer != device.NativePointer || _width != width || _height != height)
        {
            ReleaseResources();
            _devicePointer = device.NativePointer;
            _width = width;
            _height = height;
        }

        _deferredContext ??= device.CreateDeferredContext();
        _vertexShader ??= device.CreateVertexShader(CompileShader("VSMain", "vs_5_0"));
        _pixelShader ??= device.CreatePixelShader(CompileShader("PSMain", "ps_5_0"));
        _filterHorizontalShader ??= device.CreatePixelShader(CompileShader("PSFilterHorizontal", "ps_5_0"));
        _filterVerticalShader ??= device.CreatePixelShader(CompileShader("PSFilterVertical", "ps_5_0"));
        if (_surfaceTexture == null || _surfaceSrv == null)
        {
            _surfaceTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, _width, _height,
                arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _surfaceSrv = device.CreateShaderResourceView(_surfaceTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
            _surfacePixels = new float[checked((int)(_width * _height * 4u))];
            _rayOrigins = new Vector3[checked((int)(_width * _height))];
            _rayDirections = new Vector3[_rayOrigins.Length];
            _validRays = new bool[_rayOrigins.Length];
        }
        if (_filterATexture == null || _filterASrv == null || _filterARtv == null)
        {
            _filterATexture = device.CreateTexture2D(Format.R32G32B32A32_Float, _width, _height,
                arraySize: 1, mipLevels: 1, initialData: null,
                bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _filterASrv = device.CreateShaderResourceView(_filterATexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
            _filterARtv = device.CreateRenderTargetView(_filterATexture,
                new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R32G32B32A32_Float));
        }
        if (_filterBTexture == null || _filterBSrv == null || _filterBRtv == null)
        {
            _filterBTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, _width, _height,
                arraySize: 1, mipLevels: 1, initialData: null,
                bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _filterBSrv = device.CreateShaderResourceView(_filterBTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
            _filterBRtv = device.CreateRenderTargetView(_filterBTexture,
                new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R32G32B32A32_Float));
        }
        if (_outputTexture == null || _outputSrv == null || _outputRtv == null)
        {
            _outputTexture = device.CreateTexture2D(Format.R8G8B8A8_UNorm, _width, _height,
                arraySize: 1, mipLevels: 1, initialData: null,
                bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, usage: ResourceUsage.Default);
            _outputSrv = device.CreateShaderResourceView(_outputTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R8G8B8A8_UNorm, 0, 1));
            _outputRtv = device.CreateRenderTargetView(_outputTexture,
                new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.R8G8B8A8_UNorm));
        }
        if (_parameterTexture == null || _parameterSrv == null)
        {
            _parameterTexture = device.CreateTexture2D(Format.R32G32B32A32_Float, 4, 1,
                arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _parameterSrv = device.CreateShaderResourceView(_parameterTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32G32B32A32_Float, 0, 1));
        }
        if (_fallbackDepthTexture == null || _fallbackDepthSrv == null)
        {
            _fallbackDepthTexture = device.CreateTexture2D(Format.R32_Float, 1, 1,
                arraySize: 1, mipLevels: 1, initialData: null, bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default);
            _fallbackDepthSrv = device.CreateShaderResourceView(_fallbackDepthTexture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, 0, 1));
        }
    }

    private void ReleaseResources()
    {
        _fallbackDepthSrv?.Dispose(); _fallbackDepthSrv = null;
        _fallbackDepthTexture?.Dispose(); _fallbackDepthTexture = null;
        _parameterSrv?.Dispose(); _parameterSrv = null;
        _parameterTexture?.Dispose(); _parameterTexture = null;
        _outputRtv?.Dispose(); _outputRtv = null;
        _filterBRtv?.Dispose(); _filterBRtv = null;
        _filterBSrv?.Dispose(); _filterBSrv = null;
        _filterBTexture?.Dispose(); _filterBTexture = null;
        _filterARtv?.Dispose(); _filterARtv = null;
        _filterASrv?.Dispose(); _filterASrv = null;
        _filterATexture?.Dispose(); _filterATexture = null;
        _outputSrv?.Dispose(); _outputSrv = null;
        _outputTexture?.Dispose(); _outputTexture = null;
        _surfaceSrv?.Dispose(); _surfaceSrv = null;
        _surfaceTexture?.Dispose(); _surfaceTexture = null;
        _filterVerticalShader?.Dispose(); _filterVerticalShader = null;
        _filterHorizontalShader?.Dispose(); _filterHorizontalShader = null;
        _pixelShader?.Dispose(); _pixelShader = null;
        _vertexShader?.Dispose(); _vertexShader = null;
        _deferredContext?.Dispose(); _deferredContext = null;
        _surfacePixels = Array.Empty<float>();
        _rayOrigins = Array.Empty<Vector3>();
        _rayDirections = Array.Empty<Vector3>();
        _validRays = Array.Empty<bool>();
        _width = 0;
        _height = 0;
    }

    private static byte[] CompileShader(string entryPoint, string target)
    {
        byte[] source = Encoding.UTF8.GetBytes(ShaderSource);
        IntPtr compiledBlob = IntPtr.Zero;
        IntPtr errorBlob = IntPtr.Zero;
        try
        {
            int result;
            unsafe
            {
                fixed (byte* sourcePointer = source)
                {
                    result = D3DCompile((IntPtr)sourcePointer, (nuint)source.Length, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, entryPoint, target, 1u << 11, 0, out compiledBlob, out errorBlob);
                }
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

    private static unsafe byte[] CopyCompilerBlob(IntPtr blob)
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
