using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Pure helpers for keeping visual IK targets independent and temporally stable.</summary>
public static class TentaclePoseFeedbackMath
{
    /// <summary>Canonical target order: left forearm, left shin, right forearm, right shin.</summary>
    public static int GetTargetIndex(bool isForearm, bool isLeft)
        => isLeft ? (isForearm ? 0 : 1) : (isForearm ? 2 : 3);

    public static bool IsSnapshotFresh(long nowTicks, long sampleTicks, long frequency, double maxAgeSeconds)
    {
        if (frequency <= 0 || sampleTicks <= 0 || nowTicks < sampleTicks
            || !double.IsFinite(maxAgeSeconds) || maxAgeSeconds <= 0d)
            return false;

        return (nowTicks - sampleTicks) / (double)frequency <= maxAgeSeconds;
    }

    /// <summary>
    /// Moves a rendered hand/foot toward the current coil point by a fraction of the real gap,
    /// capped by the user setting. The fractional cap prevents overshooting the coil when the
    /// limb is already close, while making distant holds visibly pull instead of applying a
    /// fixed tiny nudge.
    /// </summary>
    public static bool TryComputePullGoal(
        Vector3 endpoint,
        Vector3 coilPoint,
        float maximumPullDistance,
        float weight,
        out Vector3 desiredEndpoint,
        out float requestedDistance,
        float gapFraction = 0.82f)
    {
        desiredEndpoint = endpoint;
        requestedDistance = 0f;
        if (!IsFinite(endpoint) || !IsFinite(coilPoint)
            || !float.IsFinite(maximumPullDistance) || !float.IsFinite(weight)
            || !float.IsFinite(gapFraction))
            return false;

        maximumPullDistance = Math.Clamp(maximumPullDistance, 0f, 0.75f);
        weight = Math.Clamp(weight, 0f, 1f);
        gapFraction = Math.Clamp(gapFraction, 0f, 0.95f);
        Vector3 delta = coilPoint - endpoint;
        float gap = delta.Length();
        if (!float.IsFinite(gap) || gap < 0.01f || maximumPullDistance <= 0f || weight <= 0f)
            return false;

        requestedDistance = MathF.Min(maximumPullDistance, gap * gapFraction) * weight;
        if (!float.IsFinite(requestedDistance) || requestedDistance < 0.001f)
        {
            requestedDistance = 0f;
            return false;
        }

        desiredEndpoint = endpoint + delta / gap * requestedDistance;
        return IsFinite(desiredEndpoint);
    }

    /// <summary>
    /// Exponentially smooths a world-space goal and caps its maximum motion per second. This
    /// filters animation jitter without allowing the target to jump when a new pose is published.
    /// </summary>
    public static Vector3 SmoothTarget(
        Vector3 previous,
        Vector3 target,
        float deltaTime,
        float smoothingSeconds = 0.09f,
        float maximumSpeed = 5.0f)
    {
        if (!IsFinite(previous)) return target;
        if (!IsFinite(target)) return previous;
        if (!float.IsFinite(deltaTime) || deltaTime <= 0f) return previous;

        smoothingSeconds = Math.Clamp(float.IsFinite(smoothingSeconds) ? smoothingSeconds : 0.09f, 0.01f, 1f);
        maximumSpeed = Math.Clamp(float.IsFinite(maximumSpeed) ? maximumSpeed : 5f, 0.1f, 30f);
        float alpha = 1f - MathF.Exp(-deltaTime / smoothingSeconds);
        Vector3 step = (target - previous) * alpha;
        float maximumStep = maximumSpeed * Math.Clamp(deltaTime, 0f, 0.1f);
        float stepLength = step.Length();
        if (stepLength > maximumStep && stepLength > 1e-6f)
            step *= maximumStep / stepLength;
        return previous + step;
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
