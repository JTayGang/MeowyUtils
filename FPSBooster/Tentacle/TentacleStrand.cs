namespace FPSBooster;

// Shared, game-independent strand simulation used by Tentacle Grab and its headless tests.

/// 3D port of RealDebuffs' VerletStrand: point masses with fixed-length links, many small sub-steps, optional guide spring.
/// Something solid a strand is kept out of.
public interface IStrandCollider
{
    void Resolve(VerletStrand3 strand);
}

public sealed class VerletStrand3
{
    /// Applied at the end of every sub-step; null = the strand collides with nothing but the floor.
    public IStrandCollider? Collider;

    // Many small steps beat one big step with many iterations, which stretches and zigzags a long strand.
    const float SubstepSeconds = 1f / 360f;
    const int MaxSubstepsPerFrame = 12;

    public readonly int Count;
    public readonly Vector3[] Pos, Prev;

    /// Caller-owned guide pose: with ShapeStiffness above zero each node is sprung toward it.
    public readonly Vector3[] Target;

    /// Spring toward Target in 1/s^2 (acceleration per unit of error); 0 = off.
    public float ShapeStiffness;

    public bool PinStart = true, PinEnd = true;

    /// Total length; may change every frame.
    public float Length = 1f;

    /// Acceleration, world Y up.
    public Vector3 Gravity = new(0f, -9.8f, 0f);

    /// Velocity damping in 1/s.
    public float Drag = 1f;

    public int Iterations = 12;

    // Optional per-link rest lengths. Most tentacle rigs use evenly spaced nodes and leave this off;
    // grab strands enable it because their long approach and tight limb coil need very different
    // point spacing. Without this, the uniform constraint length actively pulls the coil open.
    readonly float[] _segmentRestLengths;
    public bool UseCustomRestLengths { get; private set; }

    /// 0..1 resistance to folding into a hairpin.
    public float BendStiffness = 0.35f;

    /// Nodes never go below this world Y (the ground); -infinity = no floor. Not in the 2D original.
    public float FloorY = float.NegativeInfinity;

    /// Share of a floor-clamped node's horizontal velocity removed per sub-step.
    public float FloorFriction = 0.15f;

    Vector3 _startFrom, _startTo, _endFrom, _endTo;
    float _lastH = SubstepSeconds;
    bool _anchored, _endWasPinned;

    public VerletStrand3(int nodeCount)
    {
        if (nodeCount < 3) throw new ArgumentOutOfRangeException(nameof(nodeCount), "A strand needs at least 3 nodes.");
        Count = nodeCount;
        Pos = new Vector3[nodeCount];
        Prev = new Vector3[nodeCount];
        Target = new Vector3[nodeCount];
        _segmentRestLengths = new float[nodeCount - 1];
    }

    /// Drops every node onto one point, at rest.
    public void Reset(Vector3 at)
    {
        for (int i = 0; i < Count; i++) { Pos[i] = at; Prev[i] = at; }
        _startFrom = _startTo = _endFrom = _endTo = at;
        _lastH = SubstepSeconds;
        _anchored = false;
        _endWasPinned = false;
    }

    /// Puts every node on the pose, at rest.
    public void Place(ReadOnlySpan<Vector3> pose)
    {
        for (int i = 0; i < Count; i++) { Pos[i] = pose[i]; Prev[i] = pose[i]; }
        _startFrom = _startTo = pose[0];
        _endFrom = _endTo = pose[Count - 1];
        _lastH = SubstepSeconds;
        _anchored = false;
    }

    /// Where the pinned ends should end this frame; they travel there in a line through every sub-step.
    public void SetEnds(Vector3 start, Vector3 end)
    {
        if (!_anchored) { _startFrom = start; _endFrom = end; _anchored = true; }
        // A tip that was free last step is pinned from wherever it actually is, not from a target it may never have reached.
        else { _startFrom = _startTo; _endFrom = _endWasPinned ? _endTo : Pos[Count - 1]; }
        _startTo = start; _endTo = end;
    }

    /// Sets each link's rest length from a guide pose with one point per strand node.
    public void SetRestLengths(ReadOnlySpan<Vector3> guide)
    {
        if (guide.Length < Count)
            throw new ArgumentException($"The guide must contain at least {Count} points.", nameof(guide));

        for (int i = 0; i < Count - 1; i++)
        {
            float length = Vector3.Distance(guide[i], guide[i + 1]);
            _segmentRestLengths[i] = float.IsFinite(length) ? Max(0.001f, length) : 0.001f;
        }
        UseCustomRestLengths = true;
    }

    /// Returns to the original evenly spaced constraints based on Length.
    public void ClearCustomRestLengths() => UseCustomRestLengths = false;

    /// Gets the active rest length for a link, useful for diagnostics and headless tests.
    public float GetLinkRestLength(int linkIndex)
    {
        if ((uint)linkIndex >= (uint)(Count - 1))
            throw new ArgumentOutOfRangeException(nameof(linkIndex));
        return UseCustomRestLengths ? _segmentRestLengths[linkIndex] : Length / (Count - 1);
    }

    public void Step(float dt)
    {
        if (!(dt > 1e-6f)) return;

        // Advance by exactly dt, in a whole number of near-equal substeps.
        dt = Min(dt, MaxSubstepsPerFrame * SubstepSeconds * 1.25f);  // a stall: run slow rather than leap
        int steps = Math.Clamp((int)Round(dt / SubstepSeconds), 1, MaxSubstepsPerFrame);
        float h = dt / steps;

        for (int s = 0; s < steps; s++)
        {
            float k = (s + 1f) / steps;
            Substep(h, Vector3.Lerp(_startFrom, _startTo, k), Vector3.Lerp(_endFrom, _endTo, k));
        }
        _endWasPinned = PinEnd;
    }

    void Substep(float h, Vector3 start, Vector3 end)
    {
        float dragK = Max(0f, 1f - Drag * h) * (h / _lastH);
        float hh = h * h;
        _lastH = h;

        for (int i = 0; i < Count; i++)
        {
            Vector3 p = Pos[i];
            Vector3 v = (p - Prev[i]) * dragK;
            Prev[i] = p;
            Vector3 a = Gravity;
            if (ShapeStiffness > 0f) a += (Target[i] - p) * ShapeStiffness;
            Pos[i] = p + v + a * hh;
        }

        if (PinStart) Pos[0] = start;
        if (PinEnd) Pos[Count - 1] = end;
        ApplyFloor();

        float uniformRest = Length / (Count - 1);

        for (int it = 0; it < Iterations; it++)
        {
            bool fwd = (it & 1) == 0;  // alternate sweep direction so the correction doesn't bias toward one end
            for (int n = 0; n < Count - 1; n++)
            {
                int i = fwd ? n : Count - 2 - n;
                float rest = UseCustomRestLengths ? _segmentRestLengths[i] : uniformRest;
                Solve(i, i + 1, rest);
            }

            if (BendStiffness > 0f)
            {
                for (int i = 0; i < Count - 2; i++)
                {
                    Vector3 d = Pos[i + 2] - Pos[i];
                    float len = d.Length();
                    float bendMin = UseCustomRestLengths
                        ? (_segmentRestLengths[i] + _segmentRestLengths[i + 1]) * 0.90f
                        : uniformRest * 2f * 0.90f;
                    if (len >= bendMin || len < 1e-5f) continue;

                    Vector3 push = d / len * ((bendMin - len) * 0.5f * BendStiffness);
                    if (!(PinStart && i == 0)) Pos[i] -= push;
                    if (!(PinEnd && i + 2 == Count - 1)) Pos[i + 2] += push;
                }
            }

            if (PinStart) Pos[0] = start;
            if (PinEnd) Pos[Count - 1] = end;
            ApplyFloor();
        }

        if (Collider != null)
        {
            Collider.Resolve(this);
            ApplyFloor();
        }
    }

    void ApplyFloor()
    {
        if (float.IsNegativeInfinity(FloorY)) return;
        for (int i = 0; i < Count; i++)
        {
            if (Pos[i].Y >= FloorY) continue;
            if ((PinStart && i == 0) || (PinEnd && i == Count - 1)) continue;  // a pinned end is where the caller put it
            Pos[i].Y = FloorY;
            // Drag it along the ground rather than letting it skate: pull the previous horizontal position toward the current one.
            Prev[i].X += (Pos[i].X - Prev[i].X) * FloorFriction;
            Prev[i].Z += (Pos[i].Z - Prev[i].Z) * FloorFriction;
            Prev[i].Y = Pos[i].Y;
        }
    }

    void Solve(int a, int b, float rest)
    {
        Vector3 d = Pos[b] - Pos[a];
        float len = d.Length();
        if (len < 1e-6f) return;

        float diff = (len - rest) / len;
        bool aPinned = PinStart && a == 0;
        bool bPinned = PinEnd && b == Count - 1;

        if (aPinned && bPinned) return;
        if (aPinned) Pos[b] -= d * diff;
        else if (bPinned) Pos[a] += d * diff;
        else
        {
            Vector3 corr = d * (diff * 0.5f);
            Pos[a] += corr;
            Pos[b] -= corr;
        }
    }
}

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
