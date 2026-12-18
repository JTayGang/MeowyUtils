using FPSBooster;

namespace NativeTentacleTests;

static class PoseFeedbackTests
{
    public static void Run()
    {
        T.Section("L. Posed-limb snapshot freshness");

        long frequency = 1_000_000;
        T.Check("fresh snapshot accepted",
            TentaclePoseMath.IsSnapshotFresh(1_150_000, 1_000_000, frequency, 0.20));
        T.Check("stale snapshot rejected",
            !TentaclePoseMath.IsSnapshotFresh(1_300_000, 1_000_000, frequency, 0.20));
        T.Check("future, missing, and invalid-frequency snapshots rejected",
            !TentaclePoseMath.IsSnapshotFresh(900_000, 1_000_000, frequency, 0.20)
            && !TentaclePoseMath.IsSnapshotFresh(1_000_000, 0, frequency, 0.20)
            && !TentaclePoseMath.IsSnapshotFresh(1_000_000, 900_000, 0, 0.20));
    }
}
