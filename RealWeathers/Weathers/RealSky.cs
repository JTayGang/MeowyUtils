namespace RealWeathers.Weathers;

/// A weather of another zone whose sky, light and fog a variation takes. Haze: how much of its own painted haze it keeps with them; Tint: how much of its own darkening and warmth, which the real light mostly
/// has already.
public sealed record Borrowed(string File, int Weather, float Haze = 0.6f, float Tint = 0f, float Broken = 0f)
{
    const string Zones = "bgcommon/env/global/ffxiv_genv/", LaNoscea = Zones + "genv_sea_s1/genv_s1_fld/", Thanalan = Zones + "genv_wil_w1/genv_w1_fld/";
    const string Limsa = Zones + "genv_sea_s1/genv_s1_twn/genv_s1t1.envb", Middle = LaNoscea + "genv_s1f1.envb", Eastern = LaNoscea + "genv_s1f3.envb", Western = LaNoscea + "genv_s1f4.envb", Upper = LaNoscea + "genv_s1f5.envb",
        Central = Thanalan + "genv_w1f2.envb", Southern = Thanalan + "genv_w1f4.envb", Coerthas = Zones + "genv_roc_r1/genv_r1_fld/genv_r1f1.envb", MorDhona = Zones + "genv_lak_l1/genv_l1_fld/genv_l1f1.envb";

    // the game's numbers of weathers
    const int Fair = 2, Clouds = 3, Fog = 4, Gales = 6, Rain = 7, Showers = 8, Thunder = 9, Thunderstorms = 10, Dust = 11, Heat = 14, Snow = 15, Blizzards = 16, Gloom = 17;

    /// By Variant.Id. All from zones of the base game, which every installation has. Not here: what lives under the open sky of its own zone (clear and fair skies, leaves, petals, whirls of dust), and what is
    /// itself a painted cloud: hanging pouches and racing cloud.
    static readonly Dictionary<string, Borrowed> ById = new()
    {
        ["thunderstorms.tempest"] = new(Upper, Thunderstorms), ["thunderstorms.squall"] = new(Upper, Thunderstorms), ["thunderstorms.brooding"] = new(Upper, Thunder),
        ["thunder.supercell"] = new(Upper, Thunderstorms), ["thunder.hail"] = new(Upper, Thunderstorms), ["thunder.dry"] = new(Upper, Thunder), ["thunder.spider"] = new(Upper, Thunder), ["thunder.distant"] = new(Upper, Thunder),
        ["rain.thunderous"] = new(Upper, Thunderstorms), ["rain.driven"] = new(Eastern, Showers), ["rain.drizzle"] = new(Limsa, Rain), ["rain.sleet"] = new(Limsa, Rain), ["rain.soaking"] = new(Limsa, Rain),
        ["showers.cloudburst"] = new(Eastern, Showers), ["showers.hail"] = new(Eastern, Showers), ["showers.fat"] = new(Upper, Thunder), ["showers.sun"] = new(Middle, Fair, 1f, 1f, 1f), ["showers.thunder"] = new(Upper, Thunderstorms),
        ["clouds.threatening"] = new(Upper, Thunder), ["clouds.spitting"] = new(Limsa, Rain), ["clouds.breaking"] = new(Middle, Fair, 1f, 1f, 1f), ["clouds.murk"] = new(Limsa, Clouds, 1f),
        ["fog.ground"] = new(Middle, Fair, 1f, 1f), ["fog.dense"] = new(Limsa, Fog, 1f), ["fog.rolling"] = new(Limsa, Fog, 1f), ["fog.drizzle"] = new(Limsa, Fog, 1f),
        ["gloom.pall"] = new(Upper, Thunder, 1f, 0.5f), ["gloom.creeping"] = new(MorDhona, Gloom, 1f, 0.5f), ["gloom.silentstorm"] = new(Upper, Thunderstorms, 1f, 0.3f), ["gloom.weeping"] = new(Eastern, Showers, 1f, 0.5f),
        ["heat.scorching"] = new(Southern, Heat, 0.6f, 0.4f), ["heat.sirocco"] = new(Southern, Heat, 1f, 0.5f), ["heat.sultry"] = new(Southern, Heat, 1f, 0.4f), ["heat.whirl"] = new(Southern, Heat, 1f, 0.4f),
        ["dust.wall"] = new(Central, Dust, 1f, 0.6f), ["dust.gritty"] = new(Central, Dust, 1f, 0.6f), ["dust.dry"] = new(Central, Dust, 1f, 1f), ["wind.dust"] = new(Central, Dust, 1f, 1f),
        ["sand.blackout"] = new(Central, Dust, 1f, 1f), ["sand.waves"] = new(Central, Dust, 1f, 1f), ["sand.streaming"] = new(Central, Dust, 1f, 1f), ["gales.sand"] = new(Central, Dust, 1f, 1f),
        ["gales.storm"] = new(Upper, Thunderstorms), ["gales.spray"] = new(Eastern, Showers, 1f), ["gales.debris"] = new(Western, Gales, 1f), ["gales.groundblizzard"] = new(Coerthas, Blizzards, 1f), ["wind.rain"] = new(Eastern, Showers),
        ["snow.heavy"] = new(Limsa, Snow, 1f), ["snow.big"] = new(Limsa, Snow, 1f), ["snow.squall"] = new(Limsa, Snow, 1f), ["snow.wet"] = new(Limsa, Snow, 1f), ["snow.sunlit"] = new(Middle, Snow, 1f),
        ["blizzard.whiteout"] = new(Coerthas, Blizzards, 1f), ["blizzard.howling"] = new(Coerthas, Blizzards, 1f), ["blizzard.ice"] = new(Coerthas, Blizzards, 1f), ["blizzard.thundersnow"] = new(Coerthas, Blizzards, 1f, 0.8f),
    };
    public static Borrowed? For(string id) => ById.GetValueOrDefault(id);
    public static IEnumerable<string> Ids => ById.Keys;
    /// Two variations with the same source have the same sky.
    public (string File, int Weather) Source => (File, Weather);

    /// What is left to paint when the sky, the light and the far fog are real.
    public Atmosphere Under(Atmosphere a) { a.Real = 1f; a.Drain = 0f; a.Cloud *= Broken; a.Shafts *= Broken; a.Grey = Weather is Fair or Heat || this == ById["snow.sunlit"] ? 0f : 1f; a.Dim *= Tint; a.Warm *= Tint; a.Haze *= Haze; return a; }
}

/// One weather of a zone's environment file (.envb), as the numbers the game would make of it: it reads the same keys, turns them the same way and blends them the same way through the day.
/// Learnt from the game's code; RealWeathers-dev/sky compares the two.
public sealed class RealSky
{
    /// Lines of the file that are taken, where the game's EnvState has them, and how many floats each is.
    public static readonly (int Line, int At, int Count)[] Parts = [(0, 0x20, 17), (1, 0x74, 9), (12, 0x98, 10), (13, 0xC0, 26), (7, 0x128, 8), (2, 0x148, 8)];
    public const int Floats = 78, SkyAt = 0x08, CloudAt = 0x168, SideCloudAt = 0x16C;
    const float DayLong = 86400f, Sunrise = 21600f, Sunset = 64800f;
    const int Later = 0x56373030;      // "007V": fields added later follow

    sealed class Key { public float Time; public float[] V = []; public uint Cloud, Side; }
    readonly Key[][] _keys = new Key[Parts.Length][];

    public uint Sky { get; private init; }

    /// Throws when the file is not what it is taken for.
    public static RealSky Read(byte[] d, int weather)
    {
        int I(int o) => BitConverter.ToInt32(d, o);
        if (d.Length < 32 || I(0) != 0x42564E45 || I(12) != 0x53564E45) throw new InvalidDataException("not an environment file");
        if (I(20) != 6) throw new InvalidDataException($"environment file of version {I(20)}, not 6");
        int first = 20 + I(24);
        for (int s = 0; s < I(28); s++)
        {
            int at = first + s * 16, foot = at + I(at + 12);
            if (I(at + 8) != weather) continue;
            if (BitConverter.ToSingle(d, foot) != DayLong) throw new InvalidDataException("a weather that does not last a day");
            var sky = new RealSky { Sky = (uint)I(foot + 4) };
            if (sky.Sky is 0 or >= 600) throw new InvalidDataException($"no sky {sky.Sky}");
            for (int k = 0; k < I(at + 4); k++)
            {
                int line = at + I(at) + k * 12, part = Array.FindIndex(Parts, p => p.Line == I(line + 8)), list = line + I(line);
                if (part < 0) continue;
                var keys = new Key[I(line + 4)];
                for (int q = 0; q < keys.Length; q++) keys[q] = ReadKey(d, Parts[part].Line, list + I(list + q * 4));
                sky._keys[part] = keys;
            }
            sky.Check();
            ByNightAndDay(sky._keys[0], 0, 3, 3);
            ByNightAndDay(sky._keys[2], 0, 0, 5);
            return sky;
        }
        throw new InvalidDataException($"no weather {weather} in it");
    }

    static Key ReadKey(byte[] d, int line, int e)
    {
        float F(int o) => BitConverter.ToSingle(d, e + o); int I(int o) => BitConverter.ToInt32(d, e + o);
        // colours lie elsewhere: four bytes, then how strong
        float C(int o, int n, bool strong = true) { int c = e + I(o); return d[c + n] / 255f * (strong ? BitConverter.ToSingle(d, c + 4) : 1f); }
        bool later;
        var k = new Key { Time = F(0) };
        switch (line)
        {
            case 0:
                later = I(0x2C) == Later;
                k.V = [C(4, 0), C(4, 1), C(4, 2), C(0x18, 0), C(0x18, 1), C(0x18, 2), C(0x14, 0), C(0x14, 1), C(0x14, 2), F(0x1C), F(8), F(0xC), later ? F(0x30) : 0f, F(0x10), F(0x24), F(0x28), F(0x20)];
                break;
            case 1: k.V = [C(4, 0), C(4, 1), C(4, 2), C(8, 0), C(8, 1), C(8, 2), C(0xC, 0), C(0xC, 1), C(0xC, 2)]; break;
            case 2:
                k.V = [C(0x14, 0), C(0x14, 1), C(0x14, 2), C(0x18, 0), C(0x18, 1), C(0x18, 2), F(0x10), F(0xC)];
                k.Cloud = (uint)I(4); k.Side = (uint)I(8);
                break;
            case 7: k.V = [C(8, 0, false), C(8, 1, false), C(8, 2, false), C(0xC, 0, false), C(0xC, 1, false), C(0xC, 2, false), F(0x10), F(0x14)]; break;
            case 12: k.V = [F(0x1C), F(4), F(8), F(0xC), F(0x10), C(0x14, 0), C(0x14, 1), C(0x14, 2), C(0x14, 3, false), F(0x18)]; break;
            case 13:
                later = I(0x20) == Later;
                float[] near = [C(4, 0, false), C(4, 1, false), C(4, 2, false), C(4, 3, false), F(8), F(0xC), F(0x10), F(0x14), F(0x18), F(0x1C)];
                float[] far = later ? [F(0x24), F(0x28), F(0x2C), F(0x30), F(0x34), F(0x38), F(0x3C), F(0x40), F(0x44), F(0x48), F(0x4C), C(0x50, 0, false), C(0x50, 1, false), C(0x50, 2, false), C(0x50, 3, false), (sbyte)d[e + 0x54]]
                    : [0.1f, -0.25f, 0.2f, 10f, 0f, 0.1f, -0.25f, 0.2f, 100f, 1f, 16f, 1f, 1f, 1f, 1f, 0f];
                k.V = [.. near, .. far];
                break;
        }
        return k;
    }

    void Check()
    {
        for (int p = 0; p < Parts.Length; p++)
        {
            var keys = _keys[p] ??= [];
            // without these two it is no sky; what else is missing is nothing, as in the game
            if (keys.Length == 0 && (Parts[p].Line is 0 or 13)) throw new InvalidDataException(Parts[p].Line == 0 ? "a weather without light" : "a weather without fog");
            for (int q = 0; q < keys.Length; q++)
            {
                if (!(keys[q].Time >= 0f && keys[q].Time <= DayLong) || q > 0 && keys[q].Time < keys[q - 1].Time) throw new InvalidDataException("hours out of order");
                if (keys[q].V.Length != Parts[p].Count || keys[q].V.Any(v => !float.IsFinite(v) || Abs(v) > 1e6f)) throw new InvalidDataException("numbers that cannot be right");
                if (keys[q].Cloud >= 31 || keys[q].Side >= 71) throw new InvalidDataException("no such cloud");
            }
        }
    }

    /// The keys of the night say nothing of the sun's colour (so many numbers from the first), nor those of the day of the moon's: it goes evenly from the last that does to the next.
    static void ByNightAndDay(Key[] keys, int sun, int suns, int moon)
    {
        if (keys.Length == 0) return;
        int moons = moon == 3 ? 3 : 5;
        bool Sunny(Key k) => k.Time is >= Sunrise and <= Sunset; bool Dark(Key k) => k.Time is <= Sunrise or >= Sunset;
        int n = keys.Length, rise = Math.Max(Array.FindIndex(keys, Sunny), 0), set = Math.Max(Array.FindLastIndex(keys, Sunny), 0), dusk = 0, dawn = 0;
        float riseAt = keys[rise].Time, setAt = keys[set].Time, duskAt = keys[0].Time, dawnAt = keys[0].Time;
        for (int i = 0; i < n; i++) { int q = (set + i) % n; if (Dark(keys[q])) { dusk = q; duskAt = keys[q].Time; break; } }
        for (int i = 0; i < n; i++) { int q = (rise + n - i) % n; if (Dark(keys[q])) { dawn = q; dawnAt = keys[q].Time; break; } }
        if (setAt >= riseAt) riseAt += DayLong;
        if (dawnAt >= duskAt) duskAt += DayLong;
        foreach (var k in keys)
        {
            if (k.Time is < Sunrise or > Sunset) Even(k, sun, suns, keys[set], keys[rise], setAt, riseAt, k.Time < Sunrise ? k.Time + DayLong : k.Time);
            if (k.Time is > Sunrise and < Sunset) Even(k, moon, moons, keys[dawn], keys[dusk], dawnAt, duskAt, k.Time);
        }
        static void Even(Key k, int from, int count, Key a, Key b, float ta, float tb, float t) { t = (t - ta) / (tb - ta); for (int i = from; i < from + count; i++) k.V[i] = a.V[i] * (1f - t) + b.V[i] * t; }
    }

    /// From a to b as the game blends: evenly, but what belongs to something that one of them has not got is the other's alone. Into may be a.
    public static void Blend(int line, ReadOnlySpan<float> a, uint cloudA, uint sideA, ReadOnlySpan<float> b, uint cloudB, uint sideB, float t, Span<float> into)
    {
        Span<float> mixed = stackalloc float[a.Length];
        for (int n = 0; n < a.Length; n++) mixed[n] = a[n] * (1f - t) + b[n] * t;
        static void Lone(Span<float> mixed, ReadOnlySpan<float> a, ReadOnlySpan<float> b, int from, int to, bool hasA, bool hasB) { if (hasA != hasB) for (int n = from; n <= to; n++) mixed[n] = hasA ? a[n] : b[n]; }
        switch (line)
        {
            case 0: Lone(mixed, a, b, 14, 15, a[13] > 0f, b[13] > 0f); break;
            case 2:
                bool onA = sideA > 0 && a[7] > 0f, onB = sideB > 0 && b[7] > 0f;
                Lone(mixed, a, b, 0, 6, cloudA > 0 || onA, cloudB > 0 || onB);
                Lone(mixed, a, b, 7, 7, onA, onB);
                break;
            case 13 when mixed[25] <= 0f:
                Lone(mixed, a, b, 0, 4, a[3] > 0f && a[5] > 0f, b[3] > 0f && b[5] > 0f);
                Lone(mixed, a, b, 6, 6, a[7] > 0f, b[7] > 0f);
                break;
        }
        mixed.CopyTo(into);
    }

    /// The numbers of an hour, in seconds of the day, in the order of Parts.
    public void At(float seconds, Span<float> to, out uint cloud, out uint side)
    {
        cloud = side = 0; int o = 0;
        for (int p = 0; p < Parts.Length; p++)
        {
            var keys = _keys[p]; int count = Parts[p].Count; var into = to.Slice(o, count); o += count;
            if (keys.Length == 0) { into.Clear(); if (Parts[p].Line == 2) { into[..6].Fill(1f); into[6] = 0.5f; } continue; }
            int i = keys.Length - 1; while (i >= 0 && keys[i].Time > seconds) i--;
            Key a = keys[i < 0 ? ^1 : i], b = keys[(i + 1) % keys.Length];
            float ta = i < 0 ? a.Time - DayLong : a.Time, tb = b.Time <= ta ? b.Time + DayLong : b.Time, t = keys.Length == 1 ? 0f : (seconds - ta) / (tb - ta);
            Blend(Parts[p].Line, a.V, a.Cloud, a.Side, b.V, b.Cloud, b.Side, t, into);
            if (Parts[p].Line == 2) { cloud = a.Cloud; side = a.Side; }
        }
    }
}
