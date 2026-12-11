using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Finds a stable point on the held tentacle's coil, excluding its long approach strand.</summary>
public static class TentacleVisualPullTargetSolver
{
    /// <summary>
    /// Finds the closest point on the coil polyline to a sampled limb midpoint. The supplied
    /// coilStartIndex comes from TentacleGrabWrapSolver so the approach segment is never selected.
    /// Returns false when the strand is invalid or the coil is implausibly far from the limb.
    /// </summary>
    public static bool TryFindNearestCoilPoint(
        ReadOnlySpan<Vector3> centerline,
        int coilStartIndex,
        Vector3 limbMidpoint,
        out Vector3 coilPoint,
        float maximumDistance = 1.5f)
    {
        coilPoint = default;
        if (centerline.Length < 2
            || !IsFinite(limbMidpoint)
            || !float.IsFinite(maximumDistance)
            || maximumDistance <= 0f)
            return false;

        // A start index past the last segment means there is no coil yet: report that instead of
        // silently clamping onto the strand's final segment (which would target the approach tail).
        if (coilStartIndex > centerline.Length - 2)
            return false;
        int first = Math.Max(coilStartIndex, 0);
        float bestDistanceSquared = float.PositiveInfinity;
        float maximumDistanceSquared = maximumDistance * maximumDistance;

        for (int i = first; i < centerline.Length - 1; i++)
        {
            Vector3 a = centerline[i];
            Vector3 b = centerline[i + 1];
            if (!IsFinite(a) || !IsFinite(b))
                continue;

            Vector3 segment = b - a;
            float segmentLengthSquared = segment.LengthSquared();
            float t = segmentLengthSquared > 1e-8f
                ? Math.Clamp(Vector3.Dot(limbMidpoint - a, segment) / segmentLengthSquared, 0f, 1f)
                : 0f;
            Vector3 closest = a + segment * t;
            float distanceSquared = Vector3.DistanceSquared(closest, limbMidpoint);
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                coilPoint = closest;
            }
        }

        return float.IsFinite(bestDistanceSquared) && bestDistanceSquared <= maximumDistanceSquared
            && IsFinite(coilPoint);
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
