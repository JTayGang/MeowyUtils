namespace RealWeathers.Weathers;

/// An effect file of the game's own weathers, for a variation whose zone does not have it: what stands in the sky, and what blows about the camera. The game loads, places, fades and removes them itself.
/// Kind is what its weathers write beside them: 0 still, 1 falling, 2 blowing.
public sealed record RealEffect(string? Far, Vector3 FarColour, string? Near, Vector3 NearColour, byte Kind, bool Night = false)
{
    const string Folder = "bgcommon/nature/vfx/eff/";
    /// Where they stand in the game's numbers of a weather (EnvState): two colours, two speeds, two paths, the seconds they fade over, the kind.
    public const int FarColourAt = 0x2A0, NearColourAt = 0x2AC, FarPaceAt = 0x2B8, NearPaceAt = 0x2BC, FarAt = 0x2C0, NearAt = 0x2C8, FadeAt = 0x2D0, KindAt = 0x2D4;

    static readonly Dictionary<string, RealEffect> ById = Make();
    static Dictionary<string, RealEffect> Make()
    {
        // the northern lights of Coerthas' western highlands on a clear night; the blowing sand of central Thanalan's dust storms
        var all = new Dictionary<string, RealEffect> { ["clear.aurora"] = new(Folder + "we_aura01f_y.avfx", Vector3.One, null, Vector3.One, 0, true) };
        var sand = new RealEffect(null, Vector3.One, Folder + "we_sand01n_o.avfx", Vector3.One, 2);
        foreach (string id in new[] { "dust.wall", "dust.gritty", "dust.dry", "wind.dust", "sand.blackout", "sand.waves", "sand.streaming", "gales.sand" }) all[id] = sand;
        return all;
    }
    public static RealEffect? For(string id) => ById.GetValueOrDefault(id);
    public static IEnumerable<string> Ids => ById.Keys;
    public IEnumerable<string> Files => new[] { Far, Near }.OfType<string>();

    /// Whether an effect of the zone's own weather contradicts what is shown: rain in a dry storm, soft snow in a blizzard, leaves in the rain.
    public static bool Clashes(ReadOnlySpan<byte> path, float rain, float snow, float dust) =>
        rain < 0.5f && path.IndexOf("/we_rain"u8) >= 0 || snow < 0.5f && path.IndexOf("/we_snow"u8) >= 0
        || dust < 0.5f && (path.IndexOf("/we_wind"u8) >= 0 || path.IndexOf("/we_sand"u8) >= 0);
}
