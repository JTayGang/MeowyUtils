namespace RealDebuffs.Effects.Framework;

/// How long whatever has caught someone keeps them: the same for tentacles, hands, slime and snares.
internal static class Captivity
{
    /// Seconds it all lingers once the debuff is over, and how far into that it lets go of whoever is still held: after some 27 seconds.
    public const float Lingering = 30f, LastHold = 0.92f;
    /// Seconds someone is held at a time while the debuff lasts.
    public const float Least = 14f, Most = 20f;
}

/// Remembers which squares of ground had nothing to stand on, so that they are not asked about again every frame.
internal sealed class Barren
{
    readonly Dictionary<(int, int), float> _at = new();
    public void Clear() => _at.Clear();
    public void Add(int x, int z, float level) { if (_at.Count > 2000) _at.Clear(); _at[(x, z)] = level; }
    /// Of a level much higher or lower nothing is known.
    public bool Has(int x, int z, float level) => _at.TryGetValue((x, z), out float l) && Abs(l - level) < 0.5f;
}
