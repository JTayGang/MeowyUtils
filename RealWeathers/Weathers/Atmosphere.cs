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
    /// Drops on the lens, before the player's setting for them.
    public float Glass;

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

    /// Whether any of it would show.
    public readonly bool Visible => Max(Max(Max(Rain, Hail), Max(Snow, Haze * 40f)), Max(Max(Max(Cloud, Dim), Max(Drain, Abs(Warm))), Max(Max(Max(Wet, Cover), Max(Dust, Leaves)),
        Max(Max(Pollen, Fireflies), Max(Max(Shimmer, Shafts), Rainbow))))) > 0.002f;
}
