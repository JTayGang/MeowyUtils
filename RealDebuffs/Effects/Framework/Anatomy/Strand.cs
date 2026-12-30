namespace RealDebuffs.Effects.Framework.Anatomy;

/// How thick a tentacle is along its length, in the units RealDebuffs uses (StrokeParasite.Taper).
public static class TentacleProfile
{
    /// Tip radius as a fraction of the base's.
    public const float TipFrac = 0.075f;

    /// Radius multiplier at fraction u of the full length: thick root, fine tip. Same curve as StrokeParasite.Taper (open strand).
    public static float Taper(float u) => Lerp(TipFrac, 1f, Pow(Saturate(1f - u), 0.78f));

}

// Pure (System.Numerics only) so it can be tested headless. Both renderers use it, so the CPU fallback and the GPU path
// build the same centerline, frames and thickness.

/// Turns a solver centerline into evenly indexed samples with a non-twisting frame and a radius at each.
internal static class TentacleStrandFrames
{
    public const int Segments = 48;
    public const int Count = Segments + 1;

    public static void Build(ReadOnlySpan<Vector3> controlPoints, float baseRadius, bool holding,
        Span<Vector3> centers, Span<Vector3> tangents, Span<Vector3> sides, Span<float> radii)
    {
        for (int i = 0; i < Count; i++)
            centers[i] = SampleCatmullRom(controlPoints, i / (float)Segments);

        for (int i = 0; i < Count; i++)
        {
            // The neighbouring samples are exactly u ± one step, so the tangent needs no extra spline evaluations.
            Vector3 direction = centers[Math.Min(Segments, i + 1)] - centers[Math.Max(0, i - 1)];
            tangents[i] = NormalizeOr(direction, Vector3.UnitY);

            if (i == 0)
            {
                sides[i] = SafePerpendicular(tangents[i]);
            }
            else
            {
                // Parallel-transport the previous frame to avoid the abrupt twisting that a fresh
                // cross product at each sample causes when the strand passes vertical.
                Vector3 transported = sides[i - 1] - tangents[i] * Vector3.Dot(sides[i - 1], tangents[i]);
                sides[i] = transported.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(transported)
                    : SafePerpendicular(tangents[i]);
            }

            radii[i] = baseRadius * Profile(i / (float)Segments, holding);
        }
    }

    /// Radius as a fraction of the base radius. A held strand keeps its body along the coil and only narrows at the tip.
    public static float Profile(float u, bool holding)
    {
        if (!holding)
            return TentacleProfile.Taper(u);
        float profile = 0.84f - 0.08f * u;
        if (u > 0.94f)
            profile *= 1f - 0.58f * ((u - 0.94f) / 0.06f);
        return profile;
    }

    public static Vector3 SampleCatmullRom(ReadOnlySpan<Vector3> points, float u)
    {
        float sample = Saturate(u) * (points.Length - 1);
        int index = Math.Min((int)sample, points.Length - 2);
        float t = sample - index;
        Vector3 p0 = points[Math.Max(0, index - 1)];
        Vector3 p1 = points[index];
        Vector3 p2 = points[index + 1];
        Vector3 p3 = points[Math.Min(points.Length - 1, index + 2)];
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * ((2f * p1)
            + (-p0 + p2) * t
            + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
            + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    public static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f
            ? Vector3.UnitY : Vector3.UnitX;
        return NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }

    public static Vector3 NormalizeOr(Vector3 value, Vector3 fallback)
        => value.LengthSquared() > 1e-8f ? Vector3.Normalize(value) : fallback;
}
