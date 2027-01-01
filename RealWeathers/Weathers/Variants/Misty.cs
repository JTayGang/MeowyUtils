namespace RealWeathers.Weathers.Variants;

[Variants]
public static class Misty
{
    public static readonly Variant[] Fog =
    [
        new("fog.dense", WeatherKind.Fog, "Pea soup", "Thick, still fog. What is thirty paces off is a shadow.", 26f, new()
            { Wind = 0.3f, Gust = 0.1f, Haze = 0.045f, HazeFrom = 3.5f, HazePatch = 0.35f, Cloud = 1f, CloudDark = 0.05f, Dim = 0.05f, Drain = 0.30f, Warm = -0.10f, Wet = 0.25f }),
        new("fog.rolling", WeatherKind.Fog, "Rolling banks", "Banks of fog that pass over and leave gaps between them.", 26f, new()
            { Wind = 2.2f, Gust = 0.5f, Spells = 0.5f, Haze = 0.032f, HazeFrom = 4f, HazeLow = 0.45f, HazePatch = 1f, Drain = 0.18f, Warm = -0.08f, Wet = 0.15f }),
        new("fog.ground", WeatherKind.Fog, "Ground fog", "It lies knee to chest deep; above it the air is clear.", 22f, new()
            { Wind = 0.5f, Haze = 0.060f, HazeFrom = 2.5f, HazeLow = 1f, HazePatch = 0.75f, Drain = 0.08f, Warm = -0.05f, Wet = 0.15f }),
        new("fog.drizzle", WeatherKind.Fog, "Wet fog", "Fog so full of water that it falls.", 12f, new()
            { Rain = 0.35f, RainSize = 0.45f, RainFall = 3.2f, Wind = 0.6f, Haze = 0.030f, HazeFrom = 4f, HazePatch = 0.5f, Cloud = 1f, CloudDark = 0.12f, Dim = 0.08f, Drain = 0.32f, Warm = -0.18f, Wet = 0.6f, Glass = 0.3f }),
    ];

    public static readonly Variant[] Gloom =
    [
        new("gloom.pall", WeatherKind.Gloom, "Pall", "The light goes out of the day; a dark haze settles.", 28f, new()
            { Wind = 0.6f, Haze = 0.013f, HazeR = 0.82f, HazeG = 0.84f, HazeB = 0.95f, HazePatch = 0.6f, Cloud = 1f, CloudDark = 0.8f, Dim = 0.30f, Drain = 0.42f, Warm = -0.15f }),
        new("gloom.creeping", WeatherKind.Gloom, "Creeping mist", "A grey mist crawling along the ground.", 24f, new()
            { Wind = 0.9f, Haze = 0.045f, HazeFrom = 3f, HazeR = 0.88f, HazeG = 0.92f, HazeLow = 0.95f, HazePatch = 0.95f, Cloud = 0.7f, CloudDark = 0.55f, Dim = 0.18f, Drain = 0.30f, Warm = -0.12f }),
        new("gloom.silentstorm", WeatherKind.Gloom, "Silent storm", "Lightning without rain, deep in black cloud.", 20f, new()
            { Wind = 2.4f, Gust = 0.7f, Haze = 0.007f, HazeR = 0.86f, HazeG = 0.88f, Cloud = 1f, CloudDark = 0.95f, Dim = 0.32f, Drain = 0.32f, Warm = -0.2f, Strikes = 3f, Near = 0.3f, Crawl = 0.6f, Billow = 0.6f }),
        new("gloom.weeping", WeatherKind.Gloom, "Weeping sky", "A thin dark rain that makes no promise of ending.", 10f, new()
            { Rain = 0.4f, RainSize = 0.7f, RainFall = 5.6f, Wind = 0.6f, Gust = 0.3f, Spells = 0.3f, Haze = 0.012f, HazeR = 0.86f, HazeG = 0.88f, HazeB = 0.96f, HazePatch = 0.5f, Cloud = 1f, CloudDark = 0.75f, Billow = 0.3f, Dim = 0.28f, Drain = 0.44f, Warm = -0.2f, Wet = 0.75f, Glass = 0.3f }),
    ];
}
