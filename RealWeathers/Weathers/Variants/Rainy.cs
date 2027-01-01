namespace RealWeathers.Weathers.Variants;

[Variants]
public static class Rainy
{
    public static readonly Variant[] Rain =
    [
        new("rain.thunderous", WeatherKind.Rain, "Thunderous downpour", "The sky opens: heavy rain in gusts, dark cloud, lightning.", 50f, new()
            { Rain = 0.95f, RainSize = 1.35f, RainFall = 9.6f, Sheets = 0.8f, Wind = 3.4f, Gust = 0.8f, Spells = 0.35f, Haze = 0.012f, HazeB = 1.06f, Cloud = 0.92f, CloudDark = 0.72f, Dim = 0.30f, Drain = 0.34f, Warm = -0.35f, Strikes = 3.2f, Near = 0.55f, Wet = 1f, Glass = 0.8f, Crawl = 0.25f }),
        new("rain.drizzle", WeatherKind.Rain, "Cold drizzle", "Fine, soft rain that hangs in the air as much as it falls.", 14f, new()
            { Rain = 0.55f, RainSize = 0.55f, RainFall = 4.2f, Wind = 0.7f, Haze = 0.014f, HazeLow = 0.25f, Cloud = 0.75f, CloudDark = 0.25f, Dim = 0.10f, Drain = 0.30f, Warm = -0.20f, Wet = 0.65f, Glass = 0.35f }),
        new("rain.driven", WeatherKind.Rain, "Wind-driven rain", "Rain blown slantwise, thick one minute and thin the next.", 12f, new()
            { Rain = 0.75f, RainSize = 1.05f, RainFall = 8.4f, Sheets = 0.9f, Wind = 6.5f, Gust = 0.9f, Spells = 0.6f, Haze = 0.009f, Cloud = 0.8f, CloudDark = 0.45f, Dim = 0.18f, Drain = 0.28f, Warm = -0.25f, Wet = 0.9f, Glass = 0.8f }),
        new("rain.sleet", WeatherKind.Rain, "Sleet", "Rain that can't decide, half of it snow.", 10f, new()
            { Rain = 0.5f, RainSize = 0.9f, RainFall = 7.4f, Snow = 0.45f, SnowSize = 0.9f, SnowFall = 2.6f, Wind = 2.2f, Gust = 0.6f, Haze = 0.010f, Cloud = 0.8f, CloudDark = 0.35f, Dim = 0.14f, Drain = 0.36f, Warm = -0.45f, Wet = 0.85f, Cover = 0.12f, Glass = 0.5f }) { Only = [Biome.Cold] },
        new("rain.soaking", WeatherKind.Rain, "Soaking rain", "Straight down, steady, and in no hurry to stop.", 8f, new()
            { Rain = 0.8f, RainSize = 1.1f, RainFall = 8.8f, Sheets = 0.4f, Wind = 0.5f, Gust = 0.2f, Haze = 0.013f, HazeLow = 0.2f, Cloud = 1f, CloudDark = 0.4f, Dim = 0.18f, Drain = 0.30f, Warm = -0.15f, Wet = 1f, Glass = 0.5f }) { Only = [Biome.Temperate, Biome.Arid] },
    ];

    public static readonly Variant[] Showers =
    [
        new("showers.cloudburst", WeatherKind.Showers, "Cloudburst", "A wall of water. It eases for a while, then comes back.", 32f, new()
            { Rain = 1f, RainSize = 1.5f, RainFall = 10f, Sheets = 1f, Wind = 2.4f, Gust = 0.7f, Spells = 0.75f, Haze = 0.017f, Cloud = 0.95f, CloudDark = 0.6f, Dim = 0.26f, Drain = 0.34f, Warm = -0.3f, Strikes = 0.5f, Near = 0.2f, Wet = 1f, Glass = 1f }),
        new("showers.sun", WeatherKind.Showers, "Sun shower", "The sun comes through while it still rains, and draws a rainbow opposite.", 20f, new()
            { Rain = 0.5f, RainSize = 1.0f, RainFall = 8f, Wind = 1.2f, Spells = 0.5f, Haze = 0.0035f, HazeR = 1.10f, HazeG = 1.04f, HazeB = 0.92f, Warm = 0.45f, Wet = 0.8f, Shafts = 0.55f, Rainbow = 0.9f, Glass = 0.4f, Shade = 0.5f }) { Hours = Hours.Day },
        new("showers.hail", WeatherKind.Showers, "Hail", "Ice among the rain, rattling down in bursts.", 14f, new()
            { Rain = 0.6f, RainSize = 1.2f, RainFall = 9f, Hail = 0.75f, Sheets = 0.6f, Wind = 2.8f, Gust = 0.7f, Spells = 0.8f, Haze = 0.009f, Cloud = 0.9f, CloudDark = 0.55f, Dim = 0.22f, Drain = 0.30f, Warm = -0.4f, Wet = 0.9f, Glass = 0.6f }),
        new("showers.thunder", WeatherKind.Showers, "Passing thunderstorm", "Thunder rolls in on the back of the rain.", 16f, new()
            { Rain = 0.85f, RainSize = 1.25f, RainFall = 9.2f, Sheets = 0.7f, Wind = 3.2f, Gust = 0.8f, Spells = 0.5f, Haze = 0.010f, Cloud = 0.92f, CloudDark = 0.68f, Dim = 0.27f, Drain = 0.32f, Warm = -0.3f, Strikes = 2.6f, Near = 0.5f, Wet = 1f, Glass = 0.8f, Crawl = 0.2f }),
        new("showers.fat", WeatherKind.Showers, "First fat drops", "Few drops, each as big as a coin, out of a heavy sky.", 7f, new()
            { Rain = 0.22f, RainSize = 2f, RainFall = 9.8f, Wind = 1.8f, Gust = 0.8f, Spells = 0.6f, Haze = 0.0050f, Cloud = 0.95f, CloudDark = 0.62f, Billow = 0.5f, Dim = 0.20f, Drain = 0.14f, Warm = 0.08f, Strikes = 0.9f, Near = 0.15f, Crawl = 0.4f, Wet = 0.45f, Glass = 0.4f }),
    ];

    public static readonly Variant[] Thunder =
    [
        new("thunder.supercell", WeatherKind.Thunder, "Supercell", "Cloud like slate, bolt after bolt, and rain in sheets.", 28f, new()
            { Rain = 0.9f, RainSize = 1.4f, RainFall = 9.8f, Sheets = 1f, Wind = 5f, Gust = 0.9f, Spells = 0.45f, Haze = 0.011f, HazeG = 1.05f, Cloud = 1f, CloudDark = 0.9f, Dim = 0.36f, Drain = 0.32f, Warm = -0.3f, Strikes = 5.5f, Near = 0.85f, Wet = 1f, Glass = 0.8f, Crawl = 0.3f, Billow = 0.8f }),
        new("thunder.dry", WeatherKind.Thunder, "Dry thunder", "No rain to speak of: a hot wind, and lightning crawling through high cloud.", 20f, new()
            { Wind = 4f, Gust = 0.8f, Haze = 0.004f, HazeR = 1.12f, HazeB = 0.86f, Cloud = 0.85f, CloudDark = 0.65f, Dim = 0.22f, Drain = 0.12f, Warm = 0.2f, Strikes = 4.5f, Near = 0.6f, Dust = 0.10f, Crawl = 0.75f }),
        new("thunder.distant", WeatherKind.Thunder, "Distant storm", "Flashes behind the horizon and a light rain at the edge of it.", 20f, new()
            { Rain = 0.3f, RainSize = 0.8f, RainFall = 7.5f, Sheets = 0.9f, Wind = 1.4f, Haze = 0.006f, Cloud = 0.7f, CloudDark = 0.5f, Dim = 0.12f, Drain = 0.18f, Warm = -0.1f, Strikes = 3.5f, Near = 0.12f, Wet = 0.45f, Glass = 0.2f }),
        new("thunder.hail", WeatherKind.Thunder, "Hailstorm", "Hail thrown down out of a black sky.", 12f, new()
            { Rain = 0.55f, RainSize = 1.3f, RainFall = 9.5f, Hail = 1f, Sheets = 0.7f, Wind = 4f, Gust = 0.9f, Spells = 0.7f, Haze = 0.009f, Cloud = 0.96f, CloudDark = 0.8f, Dim = 0.30f, Drain = 0.32f, Warm = -0.4f, Strikes = 3f, Near = 0.6f, Wet = 0.9f, Glass = 0.7f }),
        new("thunder.spider", WeatherKind.Thunder, "Spider lightning", "Lightning that never comes down, but runs from end to end of the cloud.", 9f, new()
            { Rain = 0.25f, RainSize = 0.9f, RainFall = 8f, Wind = 2f, Gust = 0.6f, Spells = 0.5f, Haze = 0.0050f, Cloud = 1f, CloudDark = 0.8f, Billow = 0.7f, Dim = 0.28f, Drain = 0.24f, Warm = -0.2f, Strikes = 5f, Near = 0.5f, Crawl = 1f, Wet = 0.4f, Glass = 0.2f }),
    ];

    public static readonly Variant[] Thunderstorms =
    [
        new("thunderstorms.tempest", WeatherKind.Thunderstorms, "Tempest", "Everything at once: gale, deluge, and lightning close by.", 34f, new()
            { Rain = 1f, RainSize = 1.45f, RainFall = 10f, Sheets = 1f, Wind = 8f, Gust = 1f, Spells = 0.35f, Haze = 0.015f, Cloud = 1f, CloudDark = 0.95f, Dim = 0.38f, Drain = 0.38f, Warm = -0.4f, Strikes = 7f, Near = 1f, Wet = 1f, Leaves = 0.15f, Glass = 1f, Crawl = 0.2f }),
        new("thunderstorms.squall", WeatherKind.Thunderstorms, "Squall line", "It hits, moves off, and hits again.", 22f, new()
            { Rain = 1f, RainSize = 1.3f, RainFall = 9.6f, Sheets = 1f, Wind = 6f, Gust = 1f, Spells = 0.95f, Haze = 0.011f, Cloud = 0.95f, CloudDark = 0.75f, Dim = 0.28f, Drain = 0.30f, Warm = -0.3f, Strikes = 4f, Near = 0.7f, Wet = 1f, Glass = 0.9f }),
        new("thunderstorms.brooding", WeatherKind.Thunderstorms, "Brooding storm", "Low black cloud and steady rain; far off one grumble runs into the next.", 30f, new()
            { Rain = 0.65f, RainSize = 1.05f, RainFall = 8.8f, Sheets = 0.6f, Wind = 2.2f, Haze = 0.013f, HazeLow = 0.2f, Cloud = 1f, CloudDark = 0.85f, Dim = 0.33f, Drain = 0.36f, Warm = -0.25f, Strikes = 4.2f, Near = 0.2f, Wet = 1f, Glass = 0.5f, Crawl = 0.45f, Billow = 0.5f }),
    ];
}
