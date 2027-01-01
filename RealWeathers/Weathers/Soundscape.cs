namespace RealWeathers.Weathers;

/// What there is to hear, as plain numbers from the same wind, spells and strikes that are drawn, so that a gust is heard as it is seen. Sound/Synth makes the sound.
public struct Soundscape
{
    public Soundscape() { }
    /// How thick each falls 0..1, and how big the drops are (1 usual).
    public float Rain, Drop = 1f, Hail, Snow;
    /// Yalms a second, gusts and all.
    public float Wind;
    public float Leaves, Dust;
    /// How wet the ground is, and how much open sky stands over the listener 0..1.
    public float Wet, Open = 1f;
    /// Insects of a warm night, and of a hot day.
    public float Crickets, Cicadas;
}

/// One stroke of lightning to be heard: yalms away, -1 left to 1 right, whether it ran through the cloud rather than to the ground.
public readonly record struct Strike(float Distance, float Pan, bool InCloud, int Seed);
