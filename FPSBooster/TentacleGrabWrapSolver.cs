using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Builds an approach curve that transitions tangentially into a helical wrap around a sampled limb
/// segment. The orbit is root-facing and includes both the estimated body radius and tentacle radius,
/// so the tube surface sits outside the limb instead of cutting through its centerline.
/// </summary>
public static class TentacleGrabWrapSolver
{
    public static bool TryBuild(
        Vector3 root,
        Vector3 boneStart,
        Vector3 boneEnd,
        float limbSurfaceRadius,
        float tentacleTubeRadius,
        Span<Vector3> output,
        out float orbitRadius,
        out int wrapStartIndex)
    {
        orbitRadius = 0f;
        wrapStartIndex = 0;
        if (output.Length < 8 || !IsFinite(root) || !IsFinite(boneStart) || !IsFinite(boneEnd))
            return false;

        Vector3 axisVector = boneEnd - boneStart;
        float segmentLength = axisVector.Length();
        if (!(segmentLength > 0.07f) || !float.IsFinite(segmentLength))
            return false;

        Vector3 axis = axisVector / segmentLength;
        Vector3 midpoint = (boneStart + boneEnd) * 0.5f;
        Vector3 towardRoot = root - midpoint;
        towardRoot -= axis * Vector3.Dot(towardRoot, axis);
        if (towardRoot.LengthSquared() < 1e-6f)
            towardRoot = SafePerpendicular(axis);
        else
            towardRoot = Vector3.Normalize(towardRoot);

        Vector3 around = NormalizeOr(Vector3.Cross(axis, towardRoot), SafePerpendicular(axis));
        limbSurfaceRadius = Math.Clamp(limbSurfaceRadius, 0.015f, 0.18f);
        tentacleTubeRadius = Math.Clamp(tentacleTubeRadius, 0.008f, 0.16f);
        orbitRadius = limbSurfaceRadius + tentacleTubeRadius * 0.98f;

        // Leave both joints mostly clear. The coil sits on the body of the forearm/shin rather than
        // trying to wrap the elbow, wrist, knee, or ankle joint itself.
        const float wrapStart = 0.13f;
        const float wrapEnd = 0.87f;
        const float turns = 1.18f;
        int approachCount = Math.Clamp((output.Length * 5) / 12, 6, output.Length - 3);
        wrapStartIndex = approachCount - 1;

        Vector3 startCenter = boneStart + axis * (segmentLength * wrapStart) + towardRoot * orbitRadius;
        Vector3 helixDerivative = axis * (segmentLength * (wrapEnd - wrapStart))
            + around * (orbitRadius * MathF.Tau * turns);
        Vector3 startTangent = NormalizeOr(helixDerivative, axis);

        Vector3 approachDirection = NormalizeOr(startCenter - root, Vector3.UnitY);
        float lift = Math.Clamp(Vector3.Distance(root, startCenter) * 0.16f, 0.12f, 0.42f);
        Vector3 p1 = root + approachDirection * 0.30f + Vector3.UnitY * lift;
        Vector3 p2 = startCenter - startTangent * Math.Clamp(segmentLength * 0.55f, 0.10f, 0.24f);

        for (int i = 0; i < approachCount; i++)
        {
            float t = i / (float)(approachCount - 1);
            output[i] = Cubic(root, p1, p2, startCenter, t);
        }

        int coilIntervals = output.Length - 1 - wrapStartIndex;
        for (int i = wrapStartIndex; i < output.Length; i++)
        {
            float t = (i - wrapStartIndex) / (float)coilIntervals;
            float angle = MathF.Tau * turns * t;
            float axial = wrapStart + (wrapEnd - wrapStart) * t;
            Vector3 radial = towardRoot * MathF.Cos(angle) + around * MathF.Sin(angle);
            output[i] = boneStart + axis * (segmentLength * axial) + radial * orbitRadius;
        }

        output[0] = root;
        for (int i = 0; i < output.Length; i++)
            if (!IsFinite(output[i]))
                return false;
        return true;
    }

    private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    private static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f
            ? Vector3.UnitY : Vector3.UnitX;
        return NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }

    private static Vector3 NormalizeOr(Vector3 value, Vector3 fallback)
        => value.LengthSquared() > 1e-8f ? Vector3.Normalize(value) : fallback;

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
