namespace RealWeathers.Weathers;

/// Decides what a weather turns into. The same stretch of weather always gives the same answer, so leaving a zone and coming back, or reloading, changes nothing.
public static class Forecast
{
    /// Eight Eorzean hours in real seconds: how long the game keeps one weather.
    public const long PeriodSeconds = 1400;

    public static long PeriodAt(long unixSeconds) => Math.DivRem(unixSeconds, PeriodSeconds, out _);
    /// The Eorzean hour a period begins at: 0, 8 or 16.
    public static int HourOf(long period) => (int)(period % 3) * 8;

    /// chance: percent for each variation. Only those that can happen in this climate at this hour take part, so a chance is a true one wherever its variation belongs.
    /// Whatever they leave up to 100 leaves the weather as the game made it (null); if they add up to more, they are scaled down.
    public static Variant? Roll(WeatherKind kind, Biome biome, long period, int salt, Func<Variant, float> chance)
    {
        int hour = HourOf(period);
        float pick = Unit(period, (int)kind, salt) * Max(Sum(kind, biome, hour, chance), 100f);
        foreach (var v in Roster.Of(kind))
            if (v.Fits(biome, hour) && (pick -= Math.Clamp(chance(v), 0f, 100f)) < 0f) return v;
        return null;
    }

    /// What the chances of a weather add up to in one climate, for the period that begins at an hour.
    public static float Sum(WeatherKind kind, Biome biome, int hour, Func<Variant, float> chance)
    {
        float sum = 0f;
        foreach (var v in Roster.Of(kind)) if (v.Fits(biome, hour)) sum += Math.Clamp(chance(v), 0f, 100f);
        return sum;
    }

    /// The most they add up to in any climate, at any hour.
    public static float Most(WeatherKind kind, Func<Variant, float> chance)
    {
        float most = 0f;
        for (var b = Biome.Temperate; b <= Biome.Cold; b++) for (int hour = 0; hour < 24; hour += 8) most = Max(most, Sum(kind, b, hour, chance));
        return most;
    }

    /// 0..1, well mixed (splitmix64).
    public static float Unit(long a, int b, int c)
    {
        ulong x = unchecked((ulong)a * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)b * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)c * 0x165667B19E3779F9UL);
        x = unchecked((x ^ x >> 30) * 0xBF58476D1CE4E5B9UL); x = unchecked((x ^ x >> 27) * 0x94D049BB133111EBUL); x ^= x >> 31;
        return (float)((x >> 40) / (double)(1UL << 24));
    }
}
