using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace RealWeathers.Game;

/// What the game's sheets say about weather: which rows are which kind (by their English names), and a zone's climate and whether it is out of doors.
internal sealed class WeatherCatalog
{
    // TerritoryIntendedUse rows: cities, open world, residential districts, the Firmament, the Diadem, Eureka, ocean fishing, Bozja, Island Sanctuary, Occult Crescent
    static readonly HashSet<uint> Outdoors = [0, 1, 13, 21, 26, 38, 41, 46, 47, 48, 49, 61];
    // rooms whose ceilings a ray may not find: inns, houses, barracks, company workshops
    static readonly HashSet<uint> Rooms = [2, 14, 30];

    public readonly record struct Zone(Biome Biome, bool Outdoor, bool Room)
    {
        /// Dry weathers the zone has, 0 for none: one that sounds of a fair day, one that sounds dull.
        public byte Fair { get; init; }
        public byte Dull { get; init; }
    }
    /// The weathers that sound of rain.
    public HashSet<byte> Wet { get; } = new();

    readonly IDataManager _data;
    readonly Dictionary<uint, string> _names = new();
    readonly Dictionary<uint, Zone> _zones = new();

    public WeatherCatalog(IDataManager data, IPluginLog log)
    {
        _data = data;
        foreach (var row in data.GetExcelSheet<Weather>(ClientLanguage.English)) _names[row.RowId] = row.Name.ToString();
        foreach (var (id, _) in _names) if (id < 256 && KindOf(id) is WeatherKind.Rain or WeatherKind.Showers or WeatherKind.Thunderstorms) Wet.Add((byte)id);
        var missing = WeatherNames.Known.Except(_names.Values, StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0) log.Warning($"RealWeathers: the game has no weather named {string.Join(", ", missing)}.");
    }

    public string NameOf(uint id) => _names.GetValueOrDefault(id, "");
    public WeatherKind KindOf(uint id) => WeatherNames.KindOf(NameOf(id));

    public Zone ZoneOf(uint territory)
    {
        if (_zones.TryGetValue(territory, out var known)) return known;
        Zone zone = default;
        if (_data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory) is { } t)
        {
            var names = new List<string>(); var ids = new HashSet<uint>();
            if (_data.GetExcelSheet<WeatherRate>().GetRowOrDefault(t.WeatherRate.RowId) is { } rate)
                for (int i = 0; i < rate.Weather.Count; i++) if (rate.Rate[i] > 0) { names.Add(NameOf(rate.Weather[i].RowId)); ids.Add(rate.Weather[i].RowId); }
            uint use = t.TerritoryIntendedUse.RowId;
            zone = new(WeatherNames.BiomeOf(names), Outdoors.Contains(use), Rooms.Contains(use)) { Fair = First(ids, 3, 2, 1, 4), Dull = First(ids, 4, 3, 2, 1) };
        }
        return _zones[territory] = zone;
        // fog, clouds, fair and clear skies: every sound file of a zone where it rains has one of them
        static byte First(HashSet<uint> ids, params byte[] wanted) => wanted.FirstOrDefault(w => ids.Contains(w));
    }
}
