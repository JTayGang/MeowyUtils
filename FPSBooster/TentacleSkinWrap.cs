using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>The posed limb segment a tentacle wraps. Front is attached to the bone and follows its roll.</summary>
public struct WrapLimb
{
    public Vector3 Start;   // elbow or knee
    public Vector3 End;     // wrist or ankle
    /// <summary>Unit vector, ideally perpendicular to the axis, marking the limb's front-back ("deep") direction.</summary>
    public Vector3 Front;
}

/// <summary>
/// Cross-section of a limb segment: an ellipse whose semi-axes taper along the segment. Radii scale with the actual
/// segment length, so a Lalafell or a tall Hrothgar gets proportionate girth without per-race tables.
/// </summary>
public sealed class LimbSkinProfile
{
    private readonly float[] _wide;
    private readonly float[] _deep;

    public const int Samples = 9;
    /// <summary>Length the canonical radii were authored for.</summary>
    public float CanonicalLength { get; }

    private LimbSkinProfile(float canonicalLength, float[] wide, float[] deep)
    {
        CanonicalLength = canonicalLength;
        _wide = wide;
        _deep = deep;
    }

    /// <summary>Forearm: broad near the elbow, tapering to a slim wrist, slightly wider than deep.</summary>
    public static LimbSkinProfile Forearm()
    {
        var wide = new float[Samples];
        var deep = new float[Samples];
        for (int i = 0; i < Samples; i++)
        {
            float t = i / (float)(Samples - 1);
            float taper = MathF.Pow(1f - t, 1.25f);
            wide[i] = 0.026f + (0.044f - 0.026f) * taper;
            deep[i] = wide[i] * 0.88f;
        }
        return new LimbSkinProfile(0.27f, wide, deep);
    }

    /// <summary>Shin: the calf bulges in the upper third and narrows to the ankle.</summary>
    public static LimbSkinProfile Shin()
    {
        var wide = new float[Samples];
        var deep = new float[Samples];
        for (int i = 0; i < Samples; i++)
        {
            float t = i / (float)(Samples - 1);
            float r = t < 0.3f
                ? Lerp(0.050f, 0.058f, t / 0.3f)
                : Lerp(0.058f, 0.034f, MathF.Pow((t - 0.3f) / 0.7f, 0.8f));
            wide[i] = r * 0.96f;
            deep[i] = r;
        }
        return new LimbSkinProfile(0.43f, wide, deep);
    }

    /// <summary>A plain circular profile, used when a caller only knows one radius (the old behavior).</summary>
    public static LimbSkinProfile Cylinder(float radius)
    {
        var wide = new float[Samples];
        var deep = new float[Samples];
        Array.Fill(wide, radius);
        Array.Fill(deep, radius);
        return new LimbSkinProfile(1f, wide, deep);
    }

    public float Wide(float t, float scale) => Sample(_wide, t) * scale;

    public float Deep(float t, float scale) => Sample(_deep, t) * scale;

    /// <summary>Radius scale for a segment of the given length (1 for the canonical length), times a user girth multiplier.</summary>
    public float ScaleFor(float segmentLength, float girth)
        => (CanonicalLength > 0f ? Math.Clamp(segmentLength / CanonicalLength, 0.4f, 2.5f) : 1f) * Math.Clamp(girth, 0.3f, 3f);

    private static float Sample(float[] table, float t)
    {
        float x = Math.Clamp(t, 0f, 1f) * (table.Length - 1);
        int i = Math.Min((int)x, table.Length - 2);
        return Lerp(table[i], table[i + 1], x - i);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

public struct SkinWrapSettings
{
    public float TubeRadius;
    /// <summary>Fraction of the tube radius sunk into the skin (0 = resting on it). The scene-depth test hides the buried part, which reads as pressing into flesh.</summary>
    public float Embed;
    public float Turns;
    /// <summary>Axial range of the coil along the segment (0 = proximal joint, 1 = distal).</summary>
    public float StartT, EndT;
    /// <summary>Radius multiplier (girth slider).</summary>
    public float Girth;
    /// <summary>How fast the coil start may slide around the limb toward the root side, radians per second.</summary>
    public float PhaseRate;

    public static SkinWrapSettings Default(float tubeRadius) => new()
    {
        TubeRadius = tubeRadius, Embed = 0.22f, Turns = 1.25f, StartT = 0.26f, EndT = 0.90f, Girth = 1f,
        PhaseRate = 2.0f,
    };
}

/// <summary>
/// Builds the approach curve and a helical coil that sits on the (elliptical, tapering) surface of the posed limb.
/// Keeps its start angle and winding direction between frames, expressed in the limb's own attached frame, so the coil
/// rides with the limb through twists and inversions instead of re-deriving itself from the direction to the root.
/// One instance per tentacle.
/// </summary>
public sealed class TentacleSkinWrap
{
    private float _phase;
    private int _direction = 1;
    private bool _initialized;

    public float Phase => _phase;
    public int Direction => _direction;

    public void Reset() => _initialized = false;

    /// <param name="root">World position of the tentacle root.</param>
    /// <param name="output">Guide nodes: approach first, then the coil.</param>
    public bool TryBuild(Vector3 root, in WrapLimb limb, LimbSkinProfile profile, in SkinWrapSettings settings, float dt,
        Span<Vector3> output, out int wrapStartIndex)
    {
        wrapStartIndex = 0;
        if (output.Length < 8 || !TentaclePoseMath.IsFinite(root) || !TentaclePoseMath.IsFinite(limb.Start)
            || !TentaclePoseMath.IsFinite(limb.End)) return false;

        Vector3 axisVector = limb.End - limb.Start;
        float length = axisVector.Length();
        if (!(length > 0.07f) || !float.IsFinite(length)) return false;
        Vector3 axis = axisVector / length;

        Vector3 front = TentaclePoseMath.ProjectOnPlane(limb.Front, axis);
        front = front.LengthSquared() > 1e-8f ? Vector3.Normalize(front) : SafePerpendicular(axis);
        Vector3 side = Vector3.Normalize(Vector3.Cross(axis, front));

        float scale = profile.ScaleFor(length, settings.Girth);
        float tube = Math.Clamp(settings.TubeRadius, 0.008f, 0.16f);
        float t0 = Math.Clamp(settings.StartT, 0.05f, 0.8f);
        float t1 = Math.Clamp(settings.EndT, t0 + 0.1f, 0.97f);
        float turns = Math.Clamp(settings.Turns, 0.5f, 3f);
        float clearance = tube * (1f - Math.Clamp(settings.Embed, 0f, 0.7f));

        // Where on the cross-section does the root lie? The coil start migrates there, slowly, and never jumps.
        Vector3 startCentre = limb.Start + axis * (length * t0);
        Vector3 toRoot = TentaclePoseMath.ProjectOnPlane(root - startCentre, axis);
        float desired = toRoot.LengthSquared() > 1e-6f
            ? MathF.Atan2(Vector3.Dot(toRoot, side), Vector3.Dot(toRoot, front))
            : (_initialized ? _phase : 0f);
        if (!_initialized)
        {
            _phase = desired;
            _initialized = true;
            _direction = 0; // chosen below, once the approach direction is known
        }
        else
        {
            float delta = WrapAngle(desired - _phase);
            float maxStep = MathF.Max(0f, settings.PhaseRate) * Math.Clamp(dt, 0f, 0.1f);
            _phase = WrapAngle(_phase + Math.Clamp(delta, -maxStep, maxStep));
        }

        Vector3 startPoint = SurfacePoint(limb.Start, axis, front, side, profile, scale, t0, _phase, clearance, length, out _);
        if (_direction == 0)
        {
            // Wind the way the strand is already travelling so it arrives tangentially and keeps going.
            Vector3 tangentPhi = DPhi(front, side, profile, scale, t0, _phase);
            Vector3 incoming = startPoint - root;
            incoming -= axis * Vector3.Dot(incoming, axis);
            float side0 = Vector3.Dot(tangentPhi, incoming);
            _direction = side0 >= 0f ? 1 : -1;
        }

        int approachCount = Math.Clamp((output.Length * 5) / 12, 6, output.Length - 3);
        wrapStartIndex = approachCount - 1;
        int coilIntervals = output.Length - 1 - wrapStartIndex;

        // Coil on the skin.
        for (int i = wrapStartIndex; i < output.Length; i++)
        {
            float s = (i - wrapStartIndex) / (float)coilIntervals;
            float t = t0 + (t1 - t0) * s;
            float phi = _phase + _direction * MathF.Tau * turns * s;
            output[i] = SurfacePoint(limb.Start, axis, front, side, profile, scale, t, phi, clearance, length, out _);
        }

        // Approach: a cubic that leaves the root and meets the coil's first tangent.
        Vector3 coilTangent = TentaclePoseMath.NormalizeOr(output[wrapStartIndex + 1] - output[wrapStartIndex], axis);
        Vector3 approachDirection = TentaclePoseMath.NormalizeOr(startPoint - root, Vector3.UnitY);
        float lift = Math.Clamp(Vector3.Distance(root, startPoint) * 0.16f, 0.12f, 0.42f);
        Vector3 p1 = root + approachDirection * 0.30f + Vector3.UnitY * lift;
        Vector3 p2 = startPoint - coilTangent * Math.Clamp(length * 0.55f, 0.10f, 0.24f);
        for (int i = 0; i < approachCount; i++)
            output[i] = Cubic(root, p1, p2, startPoint, i / (float)(approachCount - 1));
        output[0] = root;

        for (int i = 0; i < output.Length; i++)
            if (!TentaclePoseMath.IsFinite(output[i])) return false;
        return true;
    }

    /// <summary>Point on the limb surface (plus <paramref name="clearance"/> along the outward normal).</summary>
    public static Vector3 SurfacePoint(Vector3 start, Vector3 axis, Vector3 front, Vector3 side, LimbSkinProfile profile, float scale,
        float t, float phi, float clearance, float length, out Vector3 normal)
    {
        float rf = MathF.Max(1e-4f, profile.Deep(t, scale)), rw = MathF.Max(1e-4f, profile.Wide(t, scale));
        float c = MathF.Cos(phi), s = MathF.Sin(phi);
        Vector3 radial = front * (rf * c) + side * (rw * s);
        // Outward normal of an ellipse at that parameter: gradient of (x/rf)^2 + (y/rw)^2.
        normal = TentaclePoseMath.NormalizeOr(front * (c / rf) + side * (s / rw), front * c + side * s);
        return start + axis * (length * t) + radial + normal * clearance;
    }

    private static Vector3 DPhi(Vector3 front, Vector3 side, LimbSkinProfile profile, float scale, float t, float phi)
    {
        float rf = profile.Deep(t, scale), rw = profile.Wide(t, scale);
        return front * (-rf * MathF.Sin(phi)) + side * (rw * MathF.Cos(phi));
    }

    public static float WrapAngle(float a)
    {
        a %= MathF.Tau;
        if (a > MathF.PI) a -= MathF.Tau;
        else if (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    private static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f ? Vector3.UnitY : Vector3.UnitX;
        return TentaclePoseMath.NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }
}
