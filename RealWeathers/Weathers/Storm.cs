namespace RealWeathers.Weathers;

/// Keeps lightning gentle: how much light it may lay over the screen, and how fast it may get there. As in RealDebuffs.
public sealed class FlashLimiter
{
    public const float Peak = 0.15f;
    const float RisePerSecond = 1.2f;
    float _shown;
    public float Take(float want, float dt) => _shown = Min(Max(0f, want), Min(Peak, _shown + RisePerSecond * Min(dt, 0.05f)));
}

/// When lightning strikes, from which way and how near. No two waits are alike.
public sealed class StormClock
{
    readonly FlashLimiter _limit = new();
    Random _random = new();
    float _wait = -1f, _since = 99f, _again, _gap, _strength;

    /// The way it stands (xz), how bright it is now, and which way its bolt runs (0: only the clouds light up).
    public Vector2 From = Vector2.UnitY;
    public float Flash, Bolt;
    /// The bolt of now ran through the cloud and never came down.
    public bool InCloud;
    /// The stroke that came in this very step, to be heard later.
    public Strike? Struck;

    /// From here on the same seed brings the same storm.
    public void Begin(int seed) { _random = new(seed); _wait = -1f; }

    float Next() => (float)_random.NextDouble();

    public void Step(float strikes, float near, float crawl, Vector3 ahead, Vector3 right, float dt)
    {
        _since += dt; Struck = null;
        if (strikes < 0.05f) _wait = -1f;
        else
        {
            float every = 60f / strikes;
            if (_wait < 0f) _wait = every * (0.15f + 0.5f * Next());
            else if ((_wait -= dt) <= 0f && _since > 1.6f)
            {
                _wait = every * (0.35f + 1.3f * Next());
                _since = 0f; _again = Next() < 0.7f ? 0.35f + 0.35f * Next() : 0f; _gap = 0.45f + 0.25f * Next();
                bool close = Next() < 0.25f + 0.5f * near;
                _strength = (0.35f + 0.65f * near) * (close ? 1f : 0.55f) * (0.7f + 0.3f * Next());
                float a = Atan2(ahead.Z, ahead.X) + (Next() - 0.5f) * 2.4f;      // mostly somewhere ahead, where it is seen
                From = new(Cos(a), Sin(a));
                InCloud = Next() < crawl;
                Bolt = close || InCloud ? 0.05f + 0.9f * Next() : 0f;
                float away = close ? (1900f - 1500f * near) * (0.55f + 0.9f * Next()) : (9500f - 5500f * near) * (0.6f + 0.6f * Next());
                Struck = new(away, Math.Clamp(Vector2.Dot(From, new(right.X, right.Z)), -1f, 1f), InCloud, _random.Next());
            }
        }
        Flash = _limit.Take(0.13f * _strength * (Swell(_since) + _again * Swell(_since - _gap)), dt);
        static float Swell(float t) => t <= 0f ? 0f : Math.Clamp(t / 0.12f, 0f, 1f) * Exp(-Max(t - 0.12f, 0f) / 0.22f);
    }
}
