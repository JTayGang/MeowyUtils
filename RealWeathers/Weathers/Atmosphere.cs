using System.Runtime.InteropServices;

namespace RealWeathers.Weathers;

/// Everything that can be added to the game's weather, as plain numbers, so that any state can turn into any other by blending.
/// Floats only: Lerp walks over the fields. The default value of each means "leave the game's weather as it is".
[StructLayout(LayoutKind.Sequential)]
public struct Atmosphere
{
    public Atmosphere() { }

    /// How thick rain falls 0..1, how big its drops are (1 usual), how fast they fall in yalms a second.
    public float Rain, RainSize = 1f, RainFall = 8.6f;
    /// Curtains of rain seen moving in the distance 0..1.
    public float Sheets;
    public float Hail;
    /// How thick snow falls 0..1, size of its flakes, how fast they come down.
    public float Snow, SnowSize = 1f, SnowFall = 1.05f;
    /// Yalms a second, and how unevenly it blows 0..1.
    public float Wind = 0.6f, Gust = 0.3f;
    /// Rain, snow, dust and haze come and go in spells 0..1 (Conductor).
    public float Spells;
    /// Haze a yalm; where it begins; how close it keeps to the ground 0..1; how patchy it is 0..1; its colour against the sky's.
    public float Haze, HazeFrom = 6f, HazeLow, HazePatch = 0.3f, HazeR = 1f, HazeG = 1f, HazeB = 1f;
    /// Cloud laid over the game's sky 0..1, and how dark it is.
    public float Cloud, CloudDark;
    /// Light taken away, colour taken away, and warmer (above 0) or colder light.
    public float Dim, Drain, Warm;
    /// Lightning strikes a minute, and how near they come 0..1.
    public float Strikes, Near;
    /// What the ground comes to look like if this lasts: wet, and under snow.
    public float Wet, Cover;
    public float Dust, Leaves, Pollen, Fireflies;
    /// Heat rising from the ground, shafts of sunlight, a rainbow opposite the sun.
    public float Shimmer, Shafts, Rainbow;
    /// Petals on the air; shadows of cloud crossing the ground; cloud that hangs in pouches; a whirl of dust wandering about.
    public float Petals, Shade, Billow, Whirl;
    /// What a clear sky may show: northern lights, a ring of ice light round the sun or moon; and how many of the game's own shooting stars fall, 1 for a shower.
    public float Aurora, Meteors, Ring;
    /// How much of the lightning runs through the cloud and never comes down 0..1.
    public float Crawl;
    /// Drops on the lens, before the player's setting for them.
    public float Glass;
    /// A sky, light and fog of the game's, from another zone, in place of painted ones 0..1 (Borrowed).
    public float Real;
    /// 1 under a real sky that is grey all over: the game leaves the sun nearly as bright there as on a fair day.
    public float Grey;
    /// How much of the game's own falling rain, splashes, snow, and dust or leaves is left 0..1. Worked out by Once from the rest.
    public float GameRain = 1f, GameSplash = 1f, GameSnow = 1f, GameDust = 1f;

    public static readonly Atmosphere Calm = new();

    static Span<float> Fields(ref Atmosphere a) => MemoryMarshal.Cast<Atmosphere, float>(MemoryMarshal.CreateSpan(ref a, 1));

    public static Atmosphere Lerp(Atmosphere a, Atmosphere b, float t)
    {
        var o = a;
        Span<float> from = Fields(ref o), to = Fields(ref b);
        for (int i = 0; i < from.Length; i++) from[i] += (to[i] - from[i]) * t;
        return o;
    }

    /// The largest difference in any field from another state.
    public static float Distance(Atmosphere a, Atmosphere b)
    {
        Span<float> x = Fields(ref a), y = Fields(ref b);
        float most = 0f;
        for (int i = 0; i < x.Length; i++) most = Max(most, Abs(x[i] - y[i]));
        return most;
    }

    /// The same weather as it comes this once: a little heavier or lighter, windier or stiller, darker or paler. No two visits are alike, and the same seed is always the same.
    /// What a weather does not have it does not get, and no amount passes 1.
    public static Atmosphere Once(Atmosphere a, int seed)
    {
        float Of(int n, float least, float most) => least + (most - least) * Forecast.Unit(seed, n, 77);
        static float Part(float v, float by) => Min(v * by, Max(v, 1f));
        float force = Of(0, 0.82f, 1.14f), air = Of(1, 0.72f, 1.25f);        // what belongs together goes together
        a.Rain = Part(a.Rain, force * Of(2, 0.92f, 1.08f)); a.Snow = Part(a.Snow, force * Of(3, 0.92f, 1.08f)); a.Hail = Part(a.Hail, force * Of(4, 0.8f, 1.2f));
        a.RainSize *= Of(5, 0.86f, 1.16f); a.RainFall *= Of(6, 0.93f, 1.08f); a.SnowSize *= Of(7, 0.82f, 1.22f); a.SnowFall *= Of(8, 0.85f, 1.2f);
        a.Wind *= Of(9, 0.72f, 1.22f); a.Gust = Part(a.Gust, Of(10, 0.8f, 1.2f)); a.Spells = Part(a.Spells, Of(11, 0.7f, 1.25f)); a.Sheets = Part(a.Sheets, Of(12, 0.75f, 1.2f));
        a.Haze *= air; a.HazeFrom *= Of(13, 0.85f, 1.25f); a.HazePatch = Part(a.HazePatch, Of(14, 0.7f, 1.2f));
        a.CloudDark = Part(a.CloudDark, Of(15, 0.82f, 1.12f)); a.Dim *= Of(16, 0.85f, 1.12f); a.Warm *= Of(17, 0.8f, 1.2f); if (a.Cloud < 0.9f) a.Cloud *= Of(18, 0.82f, 1.1f);
        a.Strikes *= Of(19, 0.6f, 1.5f); a.Near = Part(a.Near, Of(20, 0.7f, 1.25f)); a.Crawl = Part(a.Crawl, Of(21, 0.7f, 1.3f));
        a.Dust = Part(a.Dust, Of(22, 0.8f, 1.15f)); a.Leaves = Part(a.Leaves, Of(23, 0.6f, 1.25f)); a.Petals = Part(a.Petals, Of(24, 0.65f, 1.25f)); a.Pollen = Part(a.Pollen, Of(25, 0.7f, 1.2f)); a.Fireflies = Part(a.Fireflies, Of(26, 0.6f, 1.3f));
        a.Shafts = Part(a.Shafts, Of(27, 0.75f, 1.15f)); a.Shade = Part(a.Shade, Of(28, 0.75f, 1.2f)); a.Aurora = Part(a.Aurora, Of(29, 0.55f, 1.3f)); a.Meteors = Part(a.Meteors, Of(30, 0.5f, 1.5f)); a.Ring = Part(a.Ring, Of(31, 0.7f, 1.2f));
        return Fit(a);
    }

    /// Leaves of the game's own weather what fits this one. It falls gently and nearly straight: never where nothing falls, little where it only drizzles, and not in a strong wind.
    static Atmosphere Fit(Atmosphere a)
    {
        static float Rise(float from, float to, float x) { x = Math.Clamp((x - from) / (to - from), 0f, 1f); return x * x * (3f - 2f * x); }
        float still = 1f - Rise(2f, 6f, a.Wind), rain = a.Rain * Min(a.RainSize, 1f);
        a.GameRain = Rise(0.1f, 0.7f, rain) * still;
        a.GameSplash = Rise(0.1f, 0.7f, rain);      // drops land the same whichever way they came
        a.GameSnow = Rise(0.05f, 0.5f, a.Snow) * still;
        // dust and leaves do not fly in the wet, unless this weather has its own
        a.GameDust = Max(1f - Rise(0.05f, 0.3f, Max(a.Rain, a.Snow)), Rise(0f, 0.1f, Max(a.Dust, Max(a.Leaves, a.Petals))));
        return a;
    }

    /// Whether any of it would show.
    public readonly bool Visible => Max(Max(Max(Rain, Hail), Max(Snow, Haze * 40f)), Max(Max(Max(Cloud, Dim), Max(Drain, Abs(Warm))), Max(Max(Max(Wet, Cover), Max(Dust, Leaves)),
        Max(Max(Pollen, Fireflies), Max(Max(Shimmer, Shafts), Rainbow))))) > 0.002f
        || Max(Max(Max(Petals, Shade), Aurora), Max(Max(Ring, Whirl), Real)) > 0.002f;
}
