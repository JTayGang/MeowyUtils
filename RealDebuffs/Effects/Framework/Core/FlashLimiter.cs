namespace RealDebuffs.Effects.Framework;

/// Keeps full-screen flashes gentle for everyone: it holds how bright they may get and how fast they may get there. One budget for the whole
/// scene, so effects that flash together share it instead of adding up. Effects reach it through scene.Flash.
public sealed class FlashLimiter
{
    /// The most light flashes may lay over the screen at once, as opacity times the colour's brightness.
    public const float Peak = 0.16f;
    /// How fast they may brighten, per second: a swell, not a strobe.
    const float RisePerSecond = 1.2f;

    float _shown, _used;

    /// The player's Intensity setting, which multiplies whatever is granted here: the limits are for the screen, so it is taken into account.
    public float Intensity = 1f;

    /// The opacity a flash gets out of the one it asks for.
    public float Take(float alpha, uint tint, float dt)
    {
        if (alpha <= 0f) return 0f;
        float light = Max(0.05f, ((tint & 255) * 0.2126f + (tint >> 8 & 255) * 0.7152f + (tint >> 16 & 255) * 0.0722f) / 255f) * Max(0.1f, Intensity);
        float left = Min(Peak, _shown + RisePerSecond * Min(dt, 0.05f)) - _used;
        float given = Min(alpha * light, Max(0f, left));
        _used += given;
        return given / light;
    }

    /// Called by the scene as each frame begins.
    public void NextFrame() { _shown = _used; _used = 0f; }
}
