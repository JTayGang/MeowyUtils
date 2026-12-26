namespace FPSBooster;

/// Scalar interpolation and easing helpers used by Tentacle Grab. These are the small math
/// utilities formerly supplied by the retired RealDebuffs DrawHelpers dependency.
internal static class TentacleMath
{
    /// The ground under the character. The model's origin is not it when something (SimpleHeels, for heeled shoes) draws the
    /// model above or below where the game has the character. A large difference is something else (a mount), where the
    /// model's own origin is the better guide.
    public static float GroundHeight(float modelOriginY, float characterY)
        => float.IsFinite(characterY) && Math.Abs(modelOriginY - characterY) <= 0.75f ? characterY : modelOriginY;

    /// A tentacle's centreline with a stem carried straight down from its root, so that the end of the tube is under the
    /// ground (hidden by the scene's depth) instead of resting on it. into needs two more places than the line.
    public static void Bury(ReadOnlySpan<Vector3> line, float depth, Span<Vector3> into)
    {
        into[0] = line[0] - new Vector3(0f, depth, 0f);
        into[1] = line[0] - new Vector3(0f, depth * 0.5f, 0f);
        line.CopyTo(into[2..]);
    }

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
