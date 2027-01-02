namespace RealWeathers.Weathers;

/// When the next star falls. Each comes by itself, so there are lulls and there are flurries, and now and then one brings another with it.
public sealed class StarFall(int seed)
{
    /// Seconds from one to the next, on average, when much is 1.
    public const float Mean = 1.7f;
    /// Never closer together than this.
    public const float Least = 0.25f;

    readonly Random _luck = new(seed);
    float _wait = 1f;

    /// Call every frame. True: one falls now.
    public bool Step(float much, float dt)
    {
        if (much <= 0.01f) { _wait = 1f; return false; }
        // the wait runs by how many there are, so that a shower can gather and fade
        _wait -= dt * much;
        if (_wait > 0f) return false;
        bool pair = _luck.NextSingle() < 0.22f;
        _wait = Max(Least * Max(much, 1f), pair ? 0.45f * _luck.NextSingle() : -1.2f * Mean * MathF.Log(1f - _luck.NextSingle()));
        return true;
    }
}
