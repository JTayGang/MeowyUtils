using System.Reflection;

namespace RealWeathers.Weathers;

/// When in the day a variation makes sense. The game's weather lasts eight Eorzean hours, from 0, 8 or 16 o'clock.
public enum Hours { Any, Day, Night }

/// One thing a weather may turn into. Id is saved in settings: never rename one. Chance is its default, in percent.
public sealed record Variant(string Id, WeatherKind Kind, string Name, string About, float Chance, Atmosphere Air)
{
    public Hours Hours { get; init; } = Hours.Any;
    /// The climates it belongs to; empty means all of them.
    public Biome[] Only { get; init; } = [];

    public bool Fits(Biome biome, int hourOfPeriod) =>
        biome != Biome.Airless && (Only.Length == 0 || Only.Contains(biome))
        && (Hours == Hours.Any || (Hours == Hours.Day ? hourOfPeriod != 0 : hourOfPeriod != 8));
}

/// Marks a class whose static Variant[] fields are part of the roster.
[AttributeUsage(AttributeTargets.Class)]
public sealed class VariantsAttribute : Attribute;

public static class Roster
{
    /// Every variation, found by reflection: a new one needs no list to be updated.
    public static readonly Variant[] All = typeof(Roster).Assembly.GetTypes().Where(t => t.GetCustomAttribute<VariantsAttribute>() != null).OrderBy(t => t.Name, StringComparer.Ordinal)
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static)).Where(f => f.FieldType == typeof(Variant[])).SelectMany(f => (Variant[])f.GetValue(null)!).ToArray();

    static readonly Dictionary<WeatherKind, Variant[]> ByKind = All.GroupBy(v => v.Kind).ToDictionary(g => g.Key, g => g.ToArray());
    static readonly Dictionary<string, Variant> ById = All.ToDictionary(v => v.Id);

    public static IReadOnlyList<Variant> Of(WeatherKind kind) => ByKind.GetValueOrDefault(kind) ?? [];
    public static Variant? Find(string id) => ById.GetValueOrDefault(id);
}
