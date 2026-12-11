using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class CoilPullTargetTests
{
    public static void Run()
    {
        T.Section("K. Visual IK coil-contact target selection");

        Vector3[] line =
        {
            new(-0.25f, 0.00f, 0.00f),
            new(-0.10f, 0.05f, 0.00f), // approach strand
            new( 0.10f, 0.05f, 0.00f),
            new( 0.30f, 0.10f, 0.00f), // coil begins here
            new( 0.35f, 0.25f, 0.00f),
            new( 0.25f, 0.40f, 0.00f),
        };

        bool found = TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
            line, 3, new Vector3(0.30f, 0.25f, 0.00f), out Vector3 point);
        T.Check("visual pull target resolves onto the held coil", found
            && Vector3.Distance(point, new Vector3(0.30f, 0.25f, 0.00f)) < 0.08f,
            $"found={found}, point={point}");

        bool rejectsApproachOnly = !TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
            line, line.Length - 1, new Vector3(-0.10f, 0.05f, 0.00f), out _);
        T.Check("coil targeting does not fall back to the distant approach/root", rejectsApproachOnly);

        bool rejectsDistant = !TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
            line, 3, new Vector3(5.0f, 5.0f, 5.0f), out _);
        T.Check("coil targeting rejects a stale or distant strand", rejectsDistant);

        // NaN on the last node leaves segment 3-4 valid. (NaN on node 4 would poison both remaining segments.)
        line[5] = new Vector3(float.NaN);
        bool skipsNonFinitePoint = TentacleVisualPullTargetSolver.TryFindNearestCoilPoint(
            line, 3, new Vector3(0.30f, 0.25f, 0.00f), out Vector3 finitePoint);
        T.Check("coil targeting ignores non-finite strand segments", skipsNonFinitePoint
            && float.IsFinite(finitePoint.X) && float.IsFinite(finitePoint.Y) && float.IsFinite(finitePoint.Z));
    }
}
