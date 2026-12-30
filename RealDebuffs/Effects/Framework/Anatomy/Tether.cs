namespace RealDebuffs.Effects.Framework.Anatomy;

/// How far someone on a chain gets.
public static class Tether
{
    /// Over this far before the end it brings them up, yalms, so that they do not run into a wall.
    const float Ease = 0.25f;

    /// A step (left, forward, relative to facing: radians, 0 toward +Z and a quarter turn toward +X) with as much of what leads outward taken away as there is
    /// chain left for. off: where they are from the stake.
    public static (float Left, float Forward) Limit(float left, float forward, float facing, Vector3 off, float reach)
    {
        float far = Sqrt(off.X * off.X + off.Z * off.Z);
        if (far < 1e-3f || far <= reach - Ease) return (left, forward);
        float s = Sin(facing), c = Cos(facing), ox = off.X / far, oz = off.Z / far;
        // forward is (s, c), left a quarter turn on: (c, -s)
        float x = forward * s + left * c, z = forward * c - left * s, outward = x * ox + z * oz;
        if (outward <= 0f) return (left, forward);
        float take = outward * Saturate((far - reach + Ease) / Ease);
        x -= ox * take; z -= oz * take;
        // a step along the circle leads a hair outside it, so past the end it bears in a little
        float along = Sqrt(x * x + z * z) * Saturate((far - reach) * 4f);
        x -= ox * along; z -= oz * along;
        // next to nothing left over is no step at all
        return x * x + z * z < 0.0025f ? (0f, 0f) : (x * c - z * s, x * s + z * c);
    }
}
