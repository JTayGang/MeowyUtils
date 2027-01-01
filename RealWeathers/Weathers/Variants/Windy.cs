namespace RealWeathers.Weathers.Variants;

[Variants]
public static class Windy
{
    public static readonly Variant[] Wind =
    [
        new("wind.leaves", WeatherKind.Wind, "Leaves in the wind", "Gusts that strip the trees.", 32f, new()
            { Wind = 6f, Gust = 0.9f, Spells = 0.5f, Leaves = 0.8f, Shade = 0.35f }) { Only = [Biome.Temperate] },
        new("wind.dust", WeatherKind.Wind, "Blowing dust", "Sand skating over the ground and dust in the air.", 34f, new()
            { Wind = 7f, Gust = 0.9f, Spells = 0.6f, Haze = 0.0065f, HazeR = 1.25f, HazeG = 1.02f, HazeB = 0.72f, Warm = 0.25f, Dust = 0.55f }) { Only = [Biome.Arid] },
        new("wind.spindrift", WeatherKind.Wind, "Spindrift", "Loose snow torn off the ground.", 34f, new()
            { Snow = 0.42f, SnowSize = 0.6f, SnowFall = 0.5f, Wind = 7.5f, Gust = 0.9f, Spells = 0.6f, Haze = 0.0085f, HazeLow = 0.8f, HazePatch = 0.9f, Warm = -0.25f, Cover = 0.10f }) { Only = [Biome.Cold] },
        new("wind.racing", WeatherKind.Wind, "Racing cloud", "Cloud tearing past overhead, sun and shade by turns.", 20f, new()
            { Wind = 6.5f, Gust = 0.8f, Cloud = 0.62f, CloudDark = 0.35f, Dim = 0.05f, Shafts = 0.55f, Leaves = 0.08f, Shade = 1f }),
        new("wind.rain", WeatherKind.Wind, "Rain on the wind", "Thin rain, nearly level.", 14f, new()
            { Rain = 0.4f, RainSize = 0.85f, RainFall = 6.8f, Sheets = 0.6f, Wind = 8f, Gust = 0.9f, Spells = 0.8f, Haze = 0.006f, Cloud = 0.8f, CloudDark = 0.4f, Dim = 0.12f, Drain = 0.18f, Warm = -0.2f, Wet = 0.55f, Glass = 0.5f }) { Only = [Biome.Temperate, Biome.Cold] },
        new("wind.petals", WeatherKind.Wind, "Petal storm", "Blossom torn off and driven by in clouds.", 10f, new()
            { Wind = 5.5f, Gust = 0.9f, Spells = 0.7f, Petals = 1f, Leaves = 0.12f, Shade = 0.4f }) { Only = [Biome.Temperate] },
        new("wind.devils", WeatherKind.Wind, "Wandering whirls", "Now and again the wind ties itself in a knot and carries the dust up.", 12f, new()
            { Wind = 4.5f, Gust = 0.9f, Spells = 0.5f, Haze = 0.0040f, HazeR = 1.24f, HazeG = 1.02f, HazeB = 0.73f, Warm = 0.2f, Dust = 0.28f, Whirl = 1f }) { Only = [Biome.Arid] },
    ];

    public static readonly Variant[] Gales =
    [
        new("gales.storm", WeatherKind.Gales, "Storm-force rain", "Rain like thrown gravel under racing black cloud.", 30f, new()
            { Rain = 0.9f, RainSize = 1.2f, RainFall = 8.8f, Sheets = 1f, Wind = 10.5f, Gust = 1f, Spells = 0.55f, Haze = 0.012f, Cloud = 0.95f, CloudDark = 0.7f, Dim = 0.26f, Drain = 0.30f, Warm = -0.3f, Wet = 1f, Leaves = 0.12f, Glass = 1f }) { Only = [Biome.Temperate, Biome.Cold] },
        new("gales.debris", WeatherKind.Gales, "Flying debris", "Leaves, twigs and grit going past sideways.", 26f, new()
            { Wind = 11f, Gust = 1f, Spells = 0.4f, Haze = 0.0045f, HazeR = 1.08f, HazeB = 0.92f, Cloud = 0.6f, CloudDark = 0.4f, Dim = 0.08f, Leaves = 1f, Dust = 0.16f }) { Only = [Biome.Temperate] },
        new("gales.spray", WeatherKind.Gales, "Flying spray", "Air full of fine water, everything wet, distances washed out.", 18f, new()
            { Rain = 0.55f, RainSize = 0.55f, RainFall = 5f, Wind = 11f, Gust = 1f, Spells = 0.6f, Haze = 0.014f, HazePatch = 0.9f, Cloud = 0.7f, CloudDark = 0.3f, Dim = 0.08f, Drain = 0.22f, Warm = -0.15f, Wet = 0.8f, Glass = 0.9f }) { Only = [Biome.Temperate, Biome.Cold] },
        new("gales.sand", WeatherKind.Gales, "Rising sandstorm", "The gale picks up the desert.", 40f, new()
            { Wind = 11f, Gust = 1f, Spells = 0.6f, Haze = 0.016f, HazeR = 1.30f, HazeG = 1.0f, HazeB = 0.66f, HazePatch = 0.7f, Cloud = 0.6f, CloudDark = 0.1f, Dim = 0.08f, Warm = 0.35f, Dust = 0.8f }) { Only = [Biome.Arid] },
        new("gales.groundblizzard", WeatherKind.Gales, "Ground blizzard", "No snow falls. The gale lifts what lay there, and the land streams.", 26f, new()
            { Snow = 0.75f, SnowSize = 0.6f, SnowFall = 0.45f, Wind = 11f, Gust = 1f, Spells = 0.6f, Haze = 0.030f, HazeLow = 0.9f, HazeB = 1.06f, HazePatch = 1f, Drain = 0.10f, Warm = -0.3f, Cover = 0.45f }) { Only = [Biome.Cold] },
    ];

    public static readonly Variant[] DustStorms =
    [
        new("dust.wall", WeatherKind.DustStorms, "Wall of dust", "The sun goes brown and the horizon disappears.", 30f, new()
            { Wind = 9f, Gust = 0.9f, Spells = 0.35f, Haze = 0.036f, HazeFrom = 4f, HazeR = 1.32f, HazeG = 0.98f, HazeB = 0.62f, HazePatch = 0.6f, Cloud = 1f, CloudDark = 0.2f, Dim = 0.20f, Warm = 0.5f, Dust = 0.9f }),
        new("dust.gritty", WeatherKind.DustStorms, "Stinging grit", "Clearer air, but the ground itself is moving.", 24f, new()
            { Wind = 10.5f, Gust = 1f, Spells = 0.6f, Haze = 0.0095f, HazeLow = 0.75f, HazeR = 1.28f, HazeG = 1.02f, HazeB = 0.70f, HazePatch = 1f, Warm = 0.3f, Dust = 1f }),
        new("dust.dry", WeatherKind.DustStorms, "Dust and lightning", "Static in the dust: dry lightning inside the storm.", 18f, new()
            { Wind = 8f, Gust = 0.9f, Spells = 0.5f, Haze = 0.020f, HazeR = 1.24f, HazeG = 0.97f, HazeB = 0.70f, HazePatch = 0.8f, Cloud = 1f, CloudDark = 0.6f, Dim = 0.24f, Warm = 0.32f, Dust = 0.7f, Strikes = 3f, Near = 0.4f, Crawl = 0.4f }),
    ];

    public static readonly Variant[] Sandstorms =
    [
        new("sand.blackout", WeatherKind.Sandstorms, "Blackout", "Sand so thick that day turns to dusk.", 32f, new()
            { Wind = 12f, Gust = 1f, Spells = 0.3f, Haze = 0.052f, HazeFrom = 3f, HazeR = 1.32f, HazeG = 0.94f, HazeB = 0.56f, HazePatch = 0.6f, Cloud = 1f, CloudDark = 0.4f, Dim = 0.30f, Warm = 0.6f, Dust = 1f }),
        new("sand.waves", WeatherKind.Sandstorms, "Waves of sand", "It comes in surges, with a glimpse of sky between.", 28f, new()
            { Wind = 11f, Gust = 1f, Spells = 0.95f, Haze = 0.032f, HazeFrom = 4f, HazeR = 1.30f, HazeG = 0.98f, HazeB = 0.62f, HazePatch = 1f, Dim = 0.12f, Warm = 0.45f, Dust = 1f }),
        new("sand.streaming", WeatherKind.Sandstorms, "Streaming sand", "Rivers of sand along the ground, thin above.", 20f, new()
            { Wind = 10f, Gust = 0.9f, Haze = 0.034f, HazeLow = 0.95f, HazeR = 1.28f, HazeG = 1f, HazeB = 0.66f, HazePatch = 1f, Warm = 0.35f, Dust = 0.8f }),
    ];
}
