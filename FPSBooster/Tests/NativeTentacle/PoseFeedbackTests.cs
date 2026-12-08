using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class PoseFeedbackTests
{
    public static void Run()
    {
        T.Section("L. Pre-IK pose feedback isolation helpers");

        T.Check("baseline target index order is left forearm, left shin, right forearm, right shin",
            TentaclePoseFeedbackMath.GetTargetIndex(true, true) == 0
            && TentaclePoseFeedbackMath.GetTargetIndex(false, true) == 1
            && TentaclePoseFeedbackMath.GetTargetIndex(true, false) == 2
            && TentaclePoseFeedbackMath.GetTargetIndex(false, false) == 3);

        long frequency = 1_000_000;
        T.Check("fresh baseline pose snapshot accepted",
            TentaclePoseFeedbackMath.IsSnapshotFresh(1_150_000, 1_000_000, frequency, 0.20));
        T.Check("stale baseline pose snapshot rejected",
            !TentaclePoseFeedbackMath.IsSnapshotFresh(1_300_000, 1_000_000, frequency, 0.20));
        T.Check("future, missing, and invalid-frequency snapshots rejected",
            !TentaclePoseFeedbackMath.IsSnapshotFresh(900_000, 1_000_000, frequency, 0.20)
            && !TentaclePoseFeedbackMath.IsSnapshotFresh(1_000_000, 0, frequency, 0.20)
            && !TentaclePoseFeedbackMath.IsSnapshotFresh(1_000_000, 900_000, 0, 0.20));

        Vector3 start = Vector3.Zero;
        Vector3 farGoal = new(1f, 0f, 0f);
        Vector3 filtered = TentaclePoseFeedbackMath.SmoothTarget(start, farGoal, 1f / 60f);
        T.Check("coil target smoothing caps each update's world-space movement",
            filtered.X > 0f && filtered.X <= (5f / 60f) + 1e-5f
            && MathF.Abs(filtered.Y) < 1e-6f && MathF.Abs(filtered.Z) < 1e-6f,
            $"filtered={filtered}");

        Vector3 settled = start;
        for (int i = 0; i < 180; i++)
            settled = TentaclePoseFeedbackMath.SmoothTarget(settled, farGoal, 1f / 60f);
        T.Check("smoothed coil target converges to a stationary baseline goal",
            Vector3.Distance(settled, farGoal) < 0.02f, $"settled={settled}");

        bool adaptivePull = TentaclePoseFeedbackMath.TryComputePullGoal(
            Vector3.Zero, new Vector3(0.5f, 0f, 0f), 0.48f, 1f,
            out Vector3 pullGoal, out float requestedPull);
        T.Check("default pull visibly advances most of a typical coil gap",
            adaptivePull && requestedPull > 0.35f && requestedPull <= 0.48f
            && pullGoal.X > 0.35f && pullGoal.X < 0.5f,
            $"goal={pullGoal}, requested={requestedPull:F3}");

        bool cappedPull = TentaclePoseFeedbackMath.TryComputePullGoal(
            Vector3.Zero, new Vector3(2f, 0f, 0f), 0.48f, 1f,
            out Vector3 cappedGoal, out float cappedDistance);
        T.Check("long coil gaps are capped by the configured maximum",
            cappedPull && MathF.Abs(cappedDistance - 0.48f) < 1e-5f
            && MathF.Abs(cappedGoal.X - 0.48f) < 1e-5f);

        bool closePull = TentaclePoseFeedbackMath.TryComputePullGoal(
            Vector3.Zero, new Vector3(0.1f, 0f, 0f), 0.48f, 1f,
            out Vector3 closeGoal, out float closeDistance);
        T.Check("nearby coil points are not overshot",
            closePull && closeDistance < 0.1f && closeGoal.X < 0.1f
            && closeGoal.X > 0.07f, $"goal={closeGoal}, requested={closeDistance:F3}");

        bool weightedPull = TentaclePoseFeedbackMath.TryComputePullGoal(
            Vector3.Zero, new Vector3(0.5f, 0f, 0f), 0.48f, 0.5f,
            out _, out float halfWeightDistance);
        T.Check("capture weight scales the stronger pull smoothly",
            weightedPull && MathF.Abs(halfWeightDistance - requestedPull * 0.5f) < 1e-5f,
            $"half={halfWeightDistance:F3}, full={requestedPull:F3}");

        T.Check("invalid coil positions never produce a pull goal",
            !TentaclePoseFeedbackMath.TryComputePullGoal(Vector3.Zero, new Vector3(float.NaN),
                0.48f, 1f, out _, out _));
    }
}
