namespace FPSBooster;

/// Scalar interpolation and easing helpers used by Tentacle Grab. These are the small math
/// utilities formerly supplied by the retired RealDebuffs DrawHelpers dependency.
internal static class TentacleMath
{
    public static float Saturate(float value) => Math.Clamp(value, 0f, 1f);

    public static float Lerp(float from, float to, float amount) => from + (to - from) * amount;

    public static float Smooth(float value)
    {
        value = Saturate(value);
        return value * value * (3f - 2f * value);
    }

    /// Smoothstep of x between two edges (edges may be reversed).
    public static float Smooth(float edge0, float edge1, float x) => Smooth((x - edge0) / (edge1 - edge0));
}
