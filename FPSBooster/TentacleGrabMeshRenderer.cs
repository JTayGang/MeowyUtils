using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Builds a small, fully 3D procedural tentacle mesh from a world-space centerline and submits
/// projected triangles to the existing scene-depth compositor. Geometry remains in world space
/// until projection, so it is independent of the camera and can be occluded by FFXIV scene depth.
/// </summary>
internal sealed class TentacleGrabMeshRenderer
{
    private const int TubeSegments = 48;
    private const int RingSegments = 12;
    private const int SuckerRows = 2;
    private const int SuckerCountPerRow = 10;
    private const int SuckerMajorSegments = 8;
    private const int SuckerMinorSegments = 4;

    private struct ProjectedVertex
    {
        public Vector2 Screen;
        public float Depth;
        public uint Color;
        public bool Valid;
    }

    private readonly Vector3[] _centers = new Vector3[TubeSegments + 1];
    private readonly Vector3[] _tangents = new Vector3[TubeSegments + 1];
    private readonly Vector3[] _sides = new Vector3[TubeSegments + 1];
    private readonly Vector3[] _ups = new Vector3[TubeSegments + 1];
    private readonly float[] _radii = new float[TubeSegments + 1];
    private readonly ProjectedVertex[,] _tube = new ProjectedVertex[TubeSegments + 1, RingSegments];
    private readonly ProjectedVertex[,] _sucker = new ProjectedVertex[SuckerMajorSegments + 1, SuckerMinorSegments + 1];
    private readonly ProjectedVertex[] _suckerDisk = new ProjectedVertex[SuckerMajorSegments + 1];

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.34f, 0.82f, -0.46f));

    public int LastTriangleCount { get; private set; }

    public void AddStrand(
        ReadOnlySpan<Vector3> controlPoints,
        float baseRadius,
        float phase,
        float time,
        bool holding,
        LiquidLabDepthRenderer target,
        in Matrix4x4 viewProjection,
        Vector2 viewportPosition,
        Vector2 viewportSize)
    {
        LastTriangleCount = 0;
        if (controlPoints.Length < 4 || baseRadius <= 0.001f)
            return;

        Vector3 eye = EstimateEye(viewProjection);
        BuildFrames(controlPoints, baseRadius, phase, time, holding, eye,
            viewProjection, viewportPosition, viewportSize);
        SubmitTube(target);
        SubmitCaps(target, viewProjection, viewportPosition, viewportSize);
        SubmitSuckers(baseRadius, holding, eye, target, viewProjection, viewportPosition, viewportSize);
    }

    private void BuildFrames(
        ReadOnlySpan<Vector3> points,
        float baseRadius,
        float phase,
        float time,
        bool holding,
        Vector3 eye,
        in Matrix4x4 viewProjection,
        Vector2 viewportPosition,
        Vector2 viewportSize)
    {
        for (int i = 0; i <= TubeSegments; i++)
        {
            float u = i / (float)TubeSegments;
            _centers[i] = SampleCatmullRom(points, u);

            float beforeU = MathF.Max(0f, u - 1f / TubeSegments);
            float afterU = MathF.Min(1f, u + 1f / TubeSegments);
            Vector3 direction = SampleCatmullRom(points, afterU) - SampleCatmullRom(points, beforeU);
            _tangents[i] = NormalizeOr(direction, Vector3.UnitY);

            if (i == 0)
            {
                _sides[i] = SafePerpendicular(_tangents[i]);
            }
            else
            {
                // Parallel-transport the previous frame to avoid the abrupt twisting that a fresh
                // cross product at each sample causes when the strand passes vertical.
                Vector3 transported = _sides[i - 1] - _tangents[i] * Vector3.Dot(_sides[i - 1], _tangents[i]);
                _sides[i] = transported.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(transported)
                    : SafePerpendicular(_tangents[i]);
            }

            _ups[i] = NormalizeOr(Vector3.Cross(_tangents[i], _sides[i]), Vector3.UnitZ);
            // During a hold the tube must keep enough body along the coil to read as a wrap;
            // the normal open-strand taper made the last half of the grip nearly hair-thin.
            // Keep a modest taper over the held section and only narrow the final tip.
            float heldProfile = 0.84f - 0.08f * u;
            if (u > 0.94f)
            {
                float tipT = (u - 0.94f) / 0.06f;
                heldProfile *= 1f - 0.58f * tipT;
            }
            _radii[i] = baseRadius * (holding ? heldProfile : TentacleProfile.Taper(u));

            for (int ring = 0; ring < RingSegments; ring++)
            {
                float angle = ring * (MathF.Tau / RingSegments);
                Vector3 radial = _sides[i] * MathF.Cos(angle) + _ups[i] * MathF.Sin(angle);

                // Cat-tongue dorsal surface: fine transverse ridges plus larger, regularly-spaced
                // raised humps. The front half remains comparatively smooth.
                float dorsal = MathF.Pow(MathF.Max(0f, MathF.Sin(angle)), 4f);
                float fineRibs = 0.018f * MathF.Sin(u * MathF.Tau * 30f + phase * 0.7f + time * 0.12f);
                float spineHumps = 0.060f * MathF.Pow(MathF.Max(0f,
                    MathF.Cos(u * MathF.Tau * 9f + phase * 0.31f + time * 0.05f)), 8f);
                float radialScale = 1f + dorsal * (fineRibs + spineHumps);
                Vector3 world = _centers[i] + radial * (_radii[i] * radialScale);
                Vector3 normal = NormalizeOr(radial - _tangents[i] * (fineRibs * dorsal), radial);
                uint color = Shade(world, normal, eye, holding, false, dorsal);
                _tube[i, ring] = Project(world, color, viewProjection, viewportPosition, viewportSize);
            }
        }
    }

    private void SubmitTube(LiquidLabDepthRenderer target)
    {
        for (int i = 0; i < TubeSegments; i++)
        {
            for (int ring = 0; ring < RingSegments; ring++)
            {
                int next = (ring + 1) % RingSegments;
                ProjectedVertex a = _tube[i, ring];
                ProjectedVertex b = _tube[i, next];
                ProjectedVertex c = _tube[i + 1, ring];
                ProjectedVertex d = _tube[i + 1, next];
                AddTriangle(target, a, b, c);
                AddTriangle(target, b, d, c);
            }
        }
    }


    private void SubmitCaps(
        LiquidLabDepthRenderer target,
        in Matrix4x4 viewProjection,
        Vector2 viewportPosition,
        Vector2 viewportSize)
    {
        // Close both ends so the procedural surface never reads as an open pipe when viewed
        // directly along its axis. The root cap is normally partly buried at the anchor.
        ProjectedVertex rootCenter = Project(_centers[0], Pack(0.012f, 0.18f, 0.018f, 0.98f),
            viewProjection, viewportPosition, viewportSize);
        ProjectedVertex tipCenter = Project(_centers[TubeSegments], Pack(0.025f, 0.31f, 0.035f, 0.98f),
            viewProjection, viewportPosition, viewportSize);

        for (int ring = 0; ring < RingSegments; ring++)
        {
            int next = (ring + 1) % RingSegments;
            AddTriangle(target, rootCenter, _tube[0, next], _tube[0, ring]);
            AddTriangle(target, tipCenter, _tube[TubeSegments, ring], _tube[TubeSegments, next]);
        }
    }

    private void SubmitSuckers(
        float baseRadius,
        bool holding,
        Vector3 eye,
        LiquidLabDepthRenderer target,
        in Matrix4x4 viewProjection,
        Vector2 viewportPosition,
        Vector2 viewportSize)
    {
        for (int row = 0; row < SuckerRows; row++)
        {
            float rowSign = row == 0 ? 1f : -1f;
            for (int suckerIndex = 0; suckerIndex < SuckerCountPerRow; suckerIndex++)
            {
                float u = 0.20f + ((suckerIndex + 0.5f) / SuckerCountPerRow) * 0.73f;
                GetFrame(u, out Vector3 center, out Vector3 tangent, out Vector3 side, out _, out float taperRadius);
                float radius = baseRadius * taperRadius;
                if (radius < 0.006f)
                    continue;

                Vector3 outward = side * rowSign;
                Vector3 across = NormalizeOr(Vector3.Cross(outward, tangent), Vector3.UnitZ);
                Vector3 cupCenter = center + outward * (radius * 0.88f);
                float majorRadius = radius * 0.285f;
                float minorRadius = radius * 0.095f;

                // Raised annular cup rim (a small torus), not a flat screen-space decal.
                for (int major = 0; major <= SuckerMajorSegments; major++)
                {
                    float angle = major * (MathF.Tau / SuckerMajorSegments);
                    Vector3 around = tangent * MathF.Cos(angle) + across * MathF.Sin(angle);
                    for (int minor = 0; minor <= SuckerMinorSegments; minor++)
                    {
                        float tubeAngle = minor * (MathF.Tau / SuckerMinorSegments);
                        Vector3 normal = NormalizeOr(around * MathF.Cos(tubeAngle) + outward * MathF.Sin(tubeAngle), outward);
                        Vector3 world = cupCenter
                            + around * (majorRadius + minorRadius * MathF.Cos(tubeAngle))
                            + outward * (minorRadius * MathF.Sin(tubeAngle));
                        uint color = Shade(world, normal, eye, holding, true, 0f);
                        _sucker[major, minor] = Project(world, color, viewProjection, viewportPosition, viewportSize);
                    }
                }

                for (int major = 0; major < SuckerMajorSegments; major++)
                {
                    for (int minor = 0; minor < SuckerMinorSegments; minor++)
                    {
                        ProjectedVertex a = _sucker[major, minor];
                        ProjectedVertex b = _sucker[major + 1, minor];
                        ProjectedVertex c = _sucker[major, minor + 1];
                        ProjectedVertex d = _sucker[major + 1, minor + 1];
                        AddTriangle(target, a, b, c);
                        AddTriangle(target, b, d, c);
                    }
                }

                // The darker inset disk makes each raised rim read as a cup instead of a bead.
                ProjectedVertex diskCenter = Project(cupCenter + outward * (minorRadius * 0.18f),
                    Pack((byte)10, (byte)72, (byte)20, (byte)245), viewProjection, viewportPosition, viewportSize);
                for (int segment = 0; segment <= SuckerMajorSegments; segment++)
                {
                    float angle = segment * (MathF.Tau / SuckerMajorSegments);
                    Vector3 world = cupCenter + outward * (minorRadius * 0.20f)
                        + (tangent * MathF.Cos(angle) + across * MathF.Sin(angle)) * (majorRadius * 0.62f);
                    _suckerDisk[segment] = Project(world, Pack((byte)10, (byte)72, (byte)20, (byte)245),
                        viewProjection, viewportPosition, viewportSize);
                }
                for (int segment = 0; segment < SuckerMajorSegments; segment++)
                    AddTriangle(target, diskCenter, _suckerDisk[segment], _suckerDisk[segment + 1]);
            }
        }
    }

    private void GetFrame(float u, out Vector3 center, out Vector3 tangent, out Vector3 side, out Vector3 up, out float radius)
    {
        float sample = Math.Clamp(u, 0f, 1f) * TubeSegments;
        int index = Math.Min((int)sample, TubeSegments - 1);
        float blend = sample - index;
        center = Vector3.Lerp(_centers[index], _centers[index + 1], blend);
        tangent = NormalizeOr(Vector3.Lerp(_tangents[index], _tangents[index + 1], blend), _tangents[index]);
        side = NormalizeOr(Vector3.Lerp(_sides[index], _sides[index + 1], blend), _sides[index]);
        side = NormalizeOr(side - tangent * Vector3.Dot(side, tangent), SafePerpendicular(tangent));
        up = NormalizeOr(Vector3.Cross(tangent, side), _ups[index]);
        radius = _radii[index] + (_radii[index + 1] - _radii[index]) * blend;
    }

    private static ProjectedVertex Project(
        Vector3 world,
        uint color,
        in Matrix4x4 viewProjection,
        Vector2 viewportPosition,
        Vector2 viewportSize)
    {
        if (!CollisionProbe.TryProjectWorldScreenAllowOffscreen(world, viewProjection,
                viewportPosition, viewportSize, out Vector2 screen)
            || !CollisionProbe.TryProjectDeviceDepth(world, viewProjection, out float depth, out _)
            || depth < 0f || depth > 1f)
            return default;

        return new ProjectedVertex
        {
            Screen = screen - viewportPosition,
            Depth = depth,
            Color = color,
            Valid = true,
        };
    }

    private void AddTriangle(LiquidLabDepthRenderer target, ProjectedVertex a, ProjectedVertex b, ProjectedVertex c)
    {
        if (!a.Valid || !b.Valid || !c.Valid)
            return;

        target.AddTriangle(a.Screen, a.Depth, a.Color, b.Screen, b.Depth, b.Color, c.Screen, c.Depth, c.Color);
        LastTriangleCount++;
    }

    private static uint Shade(Vector3 world, Vector3 normal, Vector3 eye, bool holding, bool sucker, float dorsal)
    {
        float diffuse = Math.Clamp(Vector3.Dot(normal, LightDirection), 0f, 1f);
        Vector3 view = NormalizeOr(eye - world, Vector3.UnitZ);
        Vector3 half = NormalizeOr(LightDirection + view, LightDirection);
        float specular = MathF.Pow(Math.Clamp(Vector3.Dot(normal, half), 0f, 1f), sucker ? 34f : 28f);
        float pulse = holding ? 1.04f : 0.96f;
        float ambient = 0.34f + diffuse * 0.66f;
        float dorsalShade = 1f - 0.08f * dorsal;
        float red = (sucker ? 0.025f : 0.018f) + specular * 0.15f;
        float green = ((sucker ? 0.28f : 0.23f) + diffuse * (sucker ? 0.34f : 0.31f)) * ambient * pulse * dorsalShade
            + specular * (sucker ? 0.72f : 0.60f);
        float blue = (sucker ? 0.035f : 0.025f) + diffuse * 0.035f + specular * 0.16f;
        return Pack(red, green, blue, 0.98f);
    }

    private static uint Pack(float red, float green, float blue, float alpha)
    {
        uint r = (uint)(Math.Clamp(red, 0f, 1f) * 255f + 0.5f);
        uint g = (uint)(Math.Clamp(green, 0f, 1f) * 255f + 0.5f);
        uint b = (uint)(Math.Clamp(blue, 0f, 1f) * 255f + 0.5f);
        uint a = (uint)(Math.Clamp(alpha, 0f, 1f) * 255f + 0.5f);
        return r | (g << 8) | (b << 16) | (a << 24);
    }

    private static uint Pack(byte red, byte green, byte blue, byte alpha)
        => red | ((uint)green << 8) | ((uint)blue << 16) | ((uint)alpha << 24);

    private static Vector3 EstimateEye(in Matrix4x4 viewProjection)
    {
        if (Matrix4x4.Invert(viewProjection, out Matrix4x4 inverse))
        {
            Vector4 near = Vector4.Transform(new Vector4(0f, 0f, 1f, 1f), inverse);
            if (MathF.Abs(near.W) > 1e-6f)
                return new Vector3(near.X, near.Y, near.Z) / near.W;
        }
        return Vector3.Zero;
    }

    private static Vector3 SampleCatmullRom(ReadOnlySpan<Vector3> points, float u)
    {
        float sample = Math.Clamp(u, 0f, 1f) * (points.Length - 1);
        int index = Math.Min((int)sample, points.Length - 2);
        float t = sample - index;
        Vector3 p0 = points[Math.Max(0, index - 1)];
        Vector3 p1 = points[index];
        Vector3 p2 = points[index + 1];
        Vector3 p3 = points[Math.Min(points.Length - 1, index + 2)];
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * ((2f * p1)
            + (-p0 + p2) * t
            + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
            + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    private static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f
            ? Vector3.UnitY : Vector3.UnitX;
        return NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }

    private static Vector3 NormalizeOr(Vector3 value, Vector3 fallback)
        => value.LengthSquared() > 1e-8f ? Vector3.Normalize(value) : fallback;
}
