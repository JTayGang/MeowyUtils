namespace FPSBooster;

/// <summary>Pure helpers for the pose hook's published snapshots.</summary>
public static class TentaclePoseFeedbackMath
{
    /// <summary>True when a snapshot was taken no longer ago than <paramref name="maxAgeSeconds"/> and not in the future.</summary>
    public static bool IsSnapshotFresh(long nowTicks, long sampleTicks, long frequency, double maxAgeSeconds)
    {
        if (frequency <= 0 || sampleTicks <= 0 || nowTicks < sampleTicks
            || !double.IsFinite(maxAgeSeconds) || maxAgeSeconds <= 0d)
            return false;

        return (nowTicks - sampleTicks) / (double)frequency <= maxAgeSeconds;
    }
}
