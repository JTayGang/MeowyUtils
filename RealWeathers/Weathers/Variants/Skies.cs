namespace RealWeathers.Weathers.Variants;

[Variants]
public static class Skies
{
    public static readonly Variant[] Clear =
    [
        new("clear.golden", WeatherKind.Clear, "Golden air", "Warm light with pollen drifting through it.", 18f, new()
            { Wind = 0.5f, Haze = 0.0034f, HazeR = 1.18f, HazeG = 1.05f, HazeB = 0.82f, Warm = 0.62f, Pollen = 0.75f, Shafts = 0.7f }) { Hours = Hours.Day, Only = [Biome.Temperate] },
        new("clear.fireflies", WeatherKind.Clear, "Fireflies", "A still, warm night with fireflies over the grass.", 22f, new()
            { Wind = 0.3f, Gust = 0.1f, Haze = 0.0020f, HazeLow = 0.7f, Fireflies = 0.7f }) { Hours = Hours.Night, Only = [Biome.Temperate] },
        new("clear.heat", WeatherKind.Clear, "Baking sun", "The air shivers over hot ground.", 26f, new()
            { Wind = 0.8f, Haze = 0.0032f, HazeR = 1.15f, HazeB = 0.85f, Warm = 0.50f, Shimmer = 0.75f, Dust = 0.03f }) { Hours = Hours.Day, Only = [Biome.Arid] },
        new("clear.diamond", WeatherKind.Clear, "Diamond dust", "So cold that the air itself freezes and glitters.", 26f, new()
            { Snow = 0.22f, SnowSize = 0.45f, SnowFall = 0.35f, Wind = 0.4f, Haze = 0.0014f, HazeB = 1.08f, Warm = -0.22f, Shafts = 0.35f, Ring = 0.55f }) { Only = [Biome.Cold] },
        new("clear.breeze", WeatherKind.Clear, "Fresh breeze", "Leaves on the move under an open sky.", 14f, new()
            { Wind = 3.2f, Gust = 0.7f, Spells = 0.4f, Leaves = 0.42f, Shade = 0.35f }) { Only = [Biome.Temperate] },
        new("clear.petals", WeatherKind.Clear, "Petals on the breeze", "Blossom let go by the trees, turning as it comes down.", 12f, new()
            { Wind = 1.6f, Gust = 0.7f, Spells = 0.5f, Petals = 0.75f, Warm = 0.18f, Pollen = 0.2f, Shade = 0.2f }) { Hours = Hours.Day, Only = [Biome.Temperate] },
        new("clear.meteors", WeatherKind.Clear, "Meteor shower", "A night to lie on your back: star after star falls, in ones and twos.", 12f, new()
            { Wind = 0.4f, Gust = 0.2f, Meteors = 0.85f, Warm = -0.08f }) { Hours = Hours.Night },
        new("clear.aurora", WeatherKind.Clear, "Northern lights", "Curtains of green and violet light over the cold.", 24f, new()
            { Wind = 0.5f, Gust = 0.2f, Aurora = 0.9f, Meteors = 0.15f, Warm = -0.12f, Snow = 0.06f, SnowSize = 0.45f, SnowFall = 0.35f }) { Hours = Hours.Night, Only = [Biome.Cold] },
    ];

    public static readonly Variant[] Fair =
    [
        new("fair.shafts", WeatherKind.Fair, "Sun through cloud", "Broken cloud with shafts of light between.", 16f, new()
            { Wind = 1f, Haze = 0.0040f, Cloud = 0.50f, CloudDark = 0.08f, Warm = 0.12f, Shafts = 0.9f, Shade = 0.75f }) { Hours = Hours.Day },
        new("fair.pollen", WeatherKind.Fair, "Drifting seeds", "Down and pollen floating on a mild wind.", 14f, new()
            { Wind = 1.1f, Gust = 0.5f, Warm = 0.22f, Pollen = 1f, Leaves = 0.05f, Shade = 0.3f }) { Hours = Hours.Day, Only = [Biome.Temperate] },
        new("fair.sunshower", WeatherKind.Fair, "Passing sun shower", "A few minutes of bright rain out of nowhere, then sun, then rain again.", 9f, new()
            { Rain = 0.42f, RainSize = 0.95f, RainFall = 7.8f, Wind = 1.3f, Spells = 0.9f, Haze = 0.0022f, Warm = 0.32f, Wet = 0.6f, Shafts = 0.4f, Rainbow = 0.85f, Glass = 0.3f }) { Hours = Hours.Day, Only = [Biome.Temperate] },
        new("fair.evening", WeatherKind.Fair, "Evening mist", "Mist gathering low over the ground, and fireflies in it.", 18f, new()
            { Wind = 0.4f, Haze = 0.010f, HazeFrom = 5f, HazeLow = 0.95f, HazePatch = 0.8f, Fireflies = 0.45f }) { Hours = Hours.Night, Only = [Biome.Temperate] },
        new("fair.flurry", WeatherKind.Fair, "Stray flakes", "A little snow out of a bright sky.", 18f, new()
            { Snow = 0.14f, SnowSize = 1f, SnowFall = 0.8f, Wind = 0.8f, Warm = -0.12f }) { Only = [Biome.Cold] },
        new("fair.dustdevil", WeatherKind.Fair, "Dust on the wind", "Thin veils of dust running along the ground.", 18f, new()
            { Wind = 4f, Gust = 0.9f, Spells = 0.7f, Haze = 0.0046f, HazeR = 1.22f, HazeG = 1.02f, HazeB = 0.74f, Warm = 0.2f, Dust = 0.28f, Shimmer = 0.25f }) { Only = [Biome.Arid] },
        new("fair.ring", WeatherKind.Fair, "Ring round the light", "A veil of ice cloud, high up, and a pale ring round the sun or the moon.", 9f, new()
            { Wind = 0.8f, Haze = 0.0016f, Cloud = 0.20f, Drain = 0.06f, Warm = -0.06f, Ring = 1f }),
        new("fair.petals", WeatherKind.Fair, "Blossom fall", "Petals by the handful whenever the wind gets up.", 9f, new()
            { Wind = 2.4f, Gust = 0.9f, Spells = 0.8f, Petals = 1f, Warm = 0.12f, Shade = 0.4f }) { Hours = Hours.Day, Only = [Biome.Temperate] },
        new("fair.whirl", WeatherKind.Fair, "Dust devils", "Hot ground sends up a whirl of dust that wanders about and falls apart.", 16f, new()
            { Wind = 2.2f, Gust = 0.6f, Haze = 0.0024f, HazeR = 1.22f, HazeG = 1.02f, HazeB = 0.74f, Warm = 0.28f, Dust = 0.10f, Shimmer = 0.45f, Whirl = 0.8f }) { Hours = Hours.Day, Only = [Biome.Arid] },
    ];

    public static readonly Variant[] Clouds =
    [
        new("clouds.threatening", WeatherKind.Clouds, "Threatening sky", "Dark, low cloud and a restless wind. It might rain; it doesn't.", 22f, new()
            { Wind = 3.4f, Gust = 0.8f, Haze = 0.0045f, Cloud = 0.95f, CloudDark = 0.62f, Dim = 0.20f, Drain = 0.20f, Warm = -0.18f, Leaves = 0.10f, Billow = 0.45f }),
        new("clouds.spitting", WeatherKind.Clouds, "Spitting rain", "A few drops now and then.", 20f, new()
            { Rain = 0.24f, RainSize = 0.8f, RainFall = 7f, Wind = 1.6f, Spells = 0.9f, Haze = 0.0055f, Cloud = 0.85f, CloudDark = 0.35f, Dim = 0.12f, Drain = 0.18f, Warm = -0.12f, Wet = 0.40f, Glass = 0.2f }),
        new("clouds.breaking", WeatherKind.Clouds, "Breaking cloud", "The overcast tears open, and patches of sunlight cross the land.", 26f, new()
            { Wind = 2.7f, Haze = 0.0035f, Cloud = 0.6f, CloudDark = 0.28f, Warm = 0.14f, Shafts = 1f, Shade = 1f }) { Hours = Hours.Day },
        new("clouds.murk", WeatherKind.Clouds, "Low murk", "Cloud down to the rooftops; distances are gone.", 14f, new()
            { Wind = 0.8f, Haze = 0.017f, HazeFrom = 12f, HazePatch = 0.5f, Cloud = 1f, CloudDark = 0.22f, Dim = 0.10f, Drain = 0.26f, Warm = -0.10f, Wet = 0.15f }),
        new("clouds.hanging", WeatherKind.Clouds, "Hanging cloud", "The underside of the cloud sags in pouches. Something is done raining, or about to.", 8f, new()
            { Wind = 1.2f, Gust = 0.5f, Haze = 0.0040f, Cloud = 1f, CloudDark = 0.5f, Billow = 1f, Dim = 0.14f, Drain = 0.10f, Warm = 0.16f }),
    ];

    public static readonly Variant[] HeatWaves =
    [
        new("heat.scorching", WeatherKind.HeatWaves, "Scorching", "Every distance wavers, and water seems to lie on the ground far off.", 40f, new()
            { Wind = 0.5f, Haze = 0.0060f, HazeR = 1.18f, HazeG = 1.05f, HazeB = 0.86f, Warm = 0.85f, Drain = 0.10f, Shimmer = 1f }) { Hours = Hours.Day },
        new("heat.sirocco", WeatherKind.HeatWaves, "Hot wind", "A furnace wind carrying grit.", 24f, new()
            { Wind = 5.5f, Gust = 0.9f, Spells = 0.6f, Haze = 0.0060f, HazeR = 1.28f, HazeG = 1.02f, HazeB = 0.70f, Warm = 0.5f, Dust = 0.35f, Shimmer = 0.6f }),
        new("heat.sultry", WeatherKind.HeatWaves, "Sultry haze", "Heavy, windless air, with heat lightning far off after dark.", 20f, new()
            { Wind = 0.2f, Gust = 0.1f, Haze = 0.0085f, HazeR = 1.10f, HazeG = 1.03f, HazeB = 0.90f, Cloud = 0.30f, CloudDark = 0.15f, Warm = 0.36f, Shimmer = 0.45f, Strikes = 0.8f, Near = 0.08f }),
        new("heat.whirl", WeatherKind.HeatWaves, "Whirling dust", "Dust devils over baking ground, one after another.", 6f, new()
            { Wind = 2.6f, Gust = 0.7f, Haze = 0.0044f, HazeR = 1.24f, HazeG = 1.03f, HazeB = 0.76f, Warm = 0.55f, Dust = 0.14f, Shimmer = 0.7f, Whirl = 1f }) { Hours = Hours.Day },
    ];
}
