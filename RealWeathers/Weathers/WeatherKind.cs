namespace RealWeathers.Weathers;

/// The game's natural weathers. Saved in settings: append only.
public enum WeatherKind { None, Clear, Fair, Clouds, Fog, Wind, Gales, Rain, Showers, Thunder, Thunderstorms, DustStorms, Sandstorms, HeatWaves, Snow, Blizzards, Gloom }

/// What a zone's own forecast says about its climate. Airless places (the moon) are left alone altogether.
public enum Biome { Temperate, Arid, Cold, Airless }

public static class WeatherNames
{
    // English names of the Weather sheet. Several rows share a name; every one of them counts. Aetherial and story weathers are left as they are.
    static readonly Dictionary<string, WeatherKind> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Clear Skies"] = WeatherKind.Clear, ["Fair Skies"] = WeatherKind.Fair, ["Clouds"] = WeatherKind.Clouds, ["Storm Clouds"] = WeatherKind.Clouds,
        ["Louring"] = WeatherKind.Clouds, ["Fog"] = WeatherKind.Fog, ["Wind"] = WeatherKind.Wind, ["Gales"] = WeatherKind.Gales, ["Rain"] = WeatherKind.Rain,
        ["Showers"] = WeatherKind.Showers, ["Thunder"] = WeatherKind.Thunder, ["Thunderstorms"] = WeatherKind.Thunderstorms, ["Dust Storms"] = WeatherKind.DustStorms,
        ["Sandstorms"] = WeatherKind.Sandstorms, ["Hot Spells"] = WeatherKind.HeatWaves, ["Heat Waves"] = WeatherKind.HeatWaves, ["Snow"] = WeatherKind.Snow,
        ["Blizzards"] = WeatherKind.Blizzards, ["Gloom"] = WeatherKind.Gloom,
    };

    public static IEnumerable<string> Known => ByName.Keys;
    public static WeatherKind KindOf(string name) => ByName.GetValueOrDefault(name);

    public static string Title(WeatherKind kind) => kind switch
    {
        WeatherKind.Clear => "Clear Skies", WeatherKind.Fair => "Fair Skies", WeatherKind.DustStorms => "Dust Storms", WeatherKind.HeatWaves => "Heat Waves", _ => kind.ToString(),
    };

    /// The climate of a zone, from the names of everything its forecast can bring.
    public static Biome BiomeOf(IEnumerable<string> forecast)
    {
        var all = forecast.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (all.Contains("Moon Dust") || all.Contains("Astromagnetic Storms")) return Biome.Airless;
        if (all.Contains("Snow") || all.Contains("Blizzards")) return Biome.Cold;
        return all.Contains("Dust Storms") || all.Contains("Sandstorms") || all.Contains("Heat Waves") || all.Contains("Hot Spells") ? Biome.Arid : Biome.Temperate;
    }
}
