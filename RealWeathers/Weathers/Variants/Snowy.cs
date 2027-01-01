namespace RealWeathers.Weathers.Variants;

[Variants]
public static class Snowy
{
    public static readonly Variant[] Snow =
    [
        new("snow.heavy", WeatherKind.Snow, "Heavy snowfall", "Thick, quiet snow that settles on everything.", 30f, new()
            { Snow = 0.9f, SnowSize = 1.25f, SnowFall = 1.25f, Wind = 0.8f, Haze = 0.014f, HazeB = 1.04f, Cloud = 0.95f, CloudDark = 0.05f, Drain = 0.20f, Warm = -0.25f, Cover = 0.75f }),
        new("snow.big", WeatherKind.Snow, "Great soft flakes", "Hardly a breath of wind, and flakes as big as petals.", 20f, new()
            { Snow = 0.55f, SnowSize = 1.9f, SnowFall = 0.85f, Wind = 0.25f, Gust = 0.1f, Haze = 0.0060f, Cloud = 0.7f, Drain = 0.10f, Warm = -0.12f, Cover = 0.55f }),
        new("snow.squall", WeatherKind.Snow, "Snow squalls", "A clear spell, then a white wall, then clear again.", 18f, new()
            { Snow = 0.95f, SnowSize = 0.9f, SnowFall = 1.5f, Wind = 5.5f, Gust = 0.9f, Spells = 0.95f, Haze = 0.020f, HazePatch = 0.8f, Cloud = 0.8f, CloudDark = 0.15f, Drain = 0.18f, Warm = -0.28f, Cover = 0.45f }),
        new("snow.wet", WeatherKind.Snow, "Wet snow", "Snow turning to rain on the way down; slush underfoot.", 12f, new()
            { Rain = 0.35f, RainSize = 0.8f, RainFall = 7f, Snow = 0.55f, SnowSize = 1.1f, SnowFall = 2.4f, Wind = 1.6f, Haze = 0.010f, Cloud = 0.9f, CloudDark = 0.25f, Dim = 0.10f, Drain = 0.30f, Warm = -0.30f, Wet = 0.8f, Cover = 0.22f, Glass = 0.4f }),
        new("snow.sunlit", WeatherKind.Snow, "Sunlit snow", "Flakes lit gold out of a broken sky, and blue shadows crossing the drifts.", 8f, new()
            { Snow = 0.38f, SnowSize = 1.2f, SnowFall = 0.95f, Wind = 1.1f, Gust = 0.5f, Spells = 0.6f, Haze = 0.0030f, HazeR = 1.08f, HazeG = 1.02f, HazeB = 0.95f, Cloud = 0.45f, CloudDark = 0.08f, Warm = 0.16f, Shafts = 0.5f, Shade = 0.7f, Ring = 0.3f, Cover = 0.55f }) { Hours = Hours.Day },
    ];

    public static readonly Variant[] Blizzards =
    [
        new("blizzard.whiteout", WeatherKind.Blizzards, "Whiteout", "Ground and sky run together; the wind does the rest.", 30f, new()
            { Snow = 1f, SnowSize = 0.9f, SnowFall = 1.6f, Wind = 10f, Gust = 0.9f, Spells = 0.3f, Haze = 0.050f, HazeFrom = 4f, HazeR = 1.02f, HazeG = 1.05f, HazeB = 1.10f, HazePatch = 0.6f, Cloud = 1f, Drain = 0.30f, Warm = -0.35f, Cover = 0.85f }),
        new("blizzard.howling", WeatherKind.Blizzards, "Howling gusts", "Snow in long horizontal streams, with lulls between.", 26f, new()
            { Snow = 1f, SnowSize = 0.8f, SnowFall = 1.4f, Wind = 11.5f, Gust = 1f, Spells = 0.8f, Haze = 0.024f, HazePatch = 1f, Cloud = 0.95f, CloudDark = 0.2f, Dim = 0.08f, Drain = 0.26f, Warm = -0.35f, Cover = 0.7f }),
        new("blizzard.thundersnow", WeatherKind.Blizzards, "Thundersnow", "The rare one: lightning inside a snowstorm.", 14f, new()
            { Snow = 1f, SnowSize = 1.2f, SnowFall = 1.7f, Wind = 6.5f, Gust = 0.9f, Spells = 0.4f, Haze = 0.024f, Cloud = 1f, CloudDark = 0.55f, Dim = 0.20f, Drain = 0.32f, Warm = -0.35f, Strikes = 2.4f, Near = 0.4f, Cover = 0.75f }),
        new("blizzard.ice", WeatherKind.Blizzards, "Ice pellets", "Hard little grains of ice instead of flakes.", 14f, new()
            { Snow = 0.45f, SnowSize = 0.7f, SnowFall = 2.2f, Hail = 0.8f, Wind = 7f, Gust = 0.9f, Spells = 0.5f, Haze = 0.015f, Cloud = 0.95f, CloudDark = 0.3f, Dim = 0.12f, Drain = 0.28f, Warm = -0.4f, Cover = 0.5f }),
    ];
}
