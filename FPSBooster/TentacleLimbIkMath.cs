using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Pure geometric two-bone IK helpers with explicit joint-angle and bend-pole limits.</summary>
public static class TentacleLimbIkMath
{
    public readonly record struct Solution(
        Vector3 DesiredJoint,
        Vector3 ReachedEndpoint,
        Vector3 Pole,
        float UpperLength,
        float LowerLength,
        float RequestedDistance,
        float SolvedDistance,
        float MinimumReach,
        float MaximumReach,
        float JointAngleRadians);

    /// <summary>
    /// Solves a two-segment chain while keeping the interior joint angle inside a safe range.
    /// The pole is taken from the animation's current bend, then stabilized against the previous
    /// frame's pole so the elbow/knee cannot randomly flip sides as the target moves. The input
    /// angles are interior joint angles (180 degrees is straight); minimum angles prevent collapse.
    /// </summary>
    public static bool TrySolve(
        Vector3 root,
        Vector3 joint,
        Vector3 endpoint,
        Vector3 desiredEndpoint,
        Vector3 previousPole,
        float minimumJointAngleDegrees,
        float maximumJointAngleDegrees,
        out Solution solution)
    {
        solution = default;
        if (!IsFinite(root) || !IsFinite(joint) || !IsFinite(endpoint) || !IsFinite(desiredEndpoint)
            || !float.IsFinite(minimumJointAngleDegrees) || !float.IsFinite(maximumJointAngleDegrees))
            return false;

        float upperLength = Vector3.Distance(root, joint);
        float lowerLength = Vector3.Distance(joint, endpoint);
        Vector3 targetVector = desiredEndpoint - root;
        float requestedDistance = targetVector.Length();
        if (!float.IsFinite(upperLength) || !float.IsFinite(lowerLength)
            || upperLength < 0.035f || lowerLength < 0.035f
            || !float.IsFinite(requestedDistance) || requestedDistance < 1e-5f)
            return false;

        minimumJointAngleDegrees = Math.Clamp(minimumJointAngleDegrees, 20f, 100f);
        maximumJointAngleDegrees = Math.Clamp(maximumJointAngleDegrees, 120f, 178f);
        if (maximumJointAngleDegrees <= minimumJointAngleDegrees + 5f)
            return false;

        float minAngle = minimumJointAngleDegrees * (MathF.PI / 180f);
        float maxAngle = maximumJointAngleDegrees * (MathF.PI / 180f);
        float minReachSquared = upperLength * upperLength + lowerLength * lowerLength
            - 2f * upperLength * lowerLength * MathF.Cos(minAngle);
        float maxReachSquared = upperLength * upperLength + lowerLength * lowerLength
            - 2f * upperLength * lowerLength * MathF.Cos(maxAngle);
        if (!float.IsFinite(minReachSquared) || !float.IsFinite(maxReachSquared)
            || minReachSquared <= 0f || maxReachSquared <= minReachSquared)
            return false;

        float minimumReach = MathF.Sqrt(minReachSquared);
        float maximumReach = MathF.Sqrt(maxReachSquared);
        float solvedDistance = Math.Clamp(requestedDistance, minimumReach, maximumReach);
        Vector3 direction = targetVector / requestedDistance;

        // Prefer the current animated bend direction. If it becomes nearly parallel to the
        // target direction, reuse the previous frame's pole projected onto the new bend plane.
        Vector3 currentPole = joint - root;
        currentPole -= direction * Vector3.Dot(currentPole, direction);
        Vector3 priorPole = previousPole;
        if (IsFinite(priorPole))
            priorPole -= direction * Vector3.Dot(priorPole, direction);
        else
            priorPole = Vector3.Zero;

        Vector3 pole;
        if (currentPole.LengthSquared() > 1e-6f)
        {
            Vector3 current = Vector3.Normalize(currentPole);
            if (priorPole.LengthSquared() > 1e-6f)
            {
                Vector3 previous = Vector3.Normalize(priorPole);
                if (Vector3.Dot(current, previous) < 0f)
                    current = -current;

                // Ease the bend plane as well as the coil point. A fast idle/walk animation can
                // rotate the baseline elbow pole sharply from frame to frame; taking it raw
                // makes the hinge snap even though the endpoint target itself is smoothed.
                const float poleResponse = 0.24f;
                Vector3 blended = Vector3.Lerp(previous, current, poleResponse);
                pole = blended.LengthSquared() > 1e-6f ? Vector3.Normalize(blended) : previous;
            }
            else
            {
                pole = current;
            }
        }
        else if (priorPole.LengthSquared() > 1e-6f)
        {
            pole = Vector3.Normalize(priorPole);
        }
        else
        {
            Vector3 fallback = Vector3.Cross(direction, Vector3.UnitZ);
            if (fallback.LengthSquared() < 1e-6f)
                fallback = Vector3.Cross(direction, Vector3.UnitY);
            if (fallback.LengthSquared() < 1e-6f)
                fallback = Vector3.Cross(direction, Vector3.UnitX);
            if (fallback.LengthSquared() < 1e-6f)
                return false;
            pole = Vector3.Normalize(fallback);
        }

        float axialDistance = (upperLength * upperLength + solvedDistance * solvedDistance
            - lowerLength * lowerLength) / (2f * solvedDistance);
        float heightSquared = upperLength * upperLength - axialDistance * axialDistance;
        if (!float.IsFinite(axialDistance) || !float.IsFinite(heightSquared) || heightSquared < -1e-4f)
            return false;

        float height = MathF.Sqrt(MathF.Max(0f, heightSquared));
        Vector3 desiredJoint = root + direction * axialDistance + pole * height;
        Vector3 reachedEndpoint = root + direction * solvedDistance;
        float cosine = Math.Clamp(
            (upperLength * upperLength + lowerLength * lowerLength - solvedDistance * solvedDistance)
                / (2f * upperLength * lowerLength),
            -1f, 1f);
        float jointAngle = MathF.Acos(cosine);

        if (!IsFinite(desiredJoint) || !IsFinite(reachedEndpoint) || !float.IsFinite(jointAngle))
            return false;

        solution = new Solution(desiredJoint, reachedEndpoint, pole,
            upperLength, lowerLength, requestedDistance, solvedDistance,
            minimumReach, maximumReach, jointAngle);
        return true;
    }

    /// <summary>Projects a vector onto the plane perpendicular to a normalized axis.</summary>
    public static Vector3 ProjectOnPlane(Vector3 value, Vector3 normal)
    {
        if (!IsFinite(value) || !IsFinite(normal) || normal.LengthSquared() < 1e-8f)
            return Vector3.Zero;
        normal = Vector3.Normalize(normal);
        return value - normal * Vector3.Dot(value, normal);
    }

    /// <summary>Returns a signed roll angle from one plane vector to another around an axis.</summary>
    public static bool TryGetSignedPlaneAngle(Vector3 from, Vector3 to, Vector3 axis, out float radians)
    {
        radians = 0f;
        if (!IsFinite(from) || !IsFinite(to) || !IsFinite(axis)
            || from.LengthSquared() < 1e-8f || to.LengthSquared() < 1e-8f || axis.LengthSquared() < 1e-8f)
            return false;

        axis = Vector3.Normalize(axis);
        from = Vector3.Normalize(ProjectOnPlane(from, axis));
        to = Vector3.Normalize(ProjectOnPlane(to, axis));
        if (!IsFinite(from) || !IsFinite(to) || from.LengthSquared() < 1e-8f || to.LengthSquared() < 1e-8f)
            return false;

        radians = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)),
            Math.Clamp(Vector3.Dot(from, to), -1f, 1f));
        return float.IsFinite(radians);
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
