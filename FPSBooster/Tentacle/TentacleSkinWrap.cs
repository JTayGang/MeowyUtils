namespace FPSBooster;

/// The posed limb segment a tentacle wraps. Front is attached to the bone and follows its roll.
public struct WrapLimb
{
    public Vector3 Start;   // elbow or knee
    public Vector3 End;     // wrist or ankle
    /// Unit vector, ideally perpendicular to the axis, marking the limb's front-back ("deep") direction.
    public Vector3 Front;
}

/// Cross-section of a limb segment: an ellipse whose semi-axes taper along the segment. Radii scale with the actual segment length, so a Lalafell or a tall Hrothgar gets proportionate girth without per-race tables.
public sealed class LimbSkinProfile
{
    readonly float[] _wide;
    readonly float[] _deep;

    public const int Samples = 9;
    /// Length the canonical radii were authored for.
    public float CanonicalLength { get; }

    LimbSkinProfile(float canonicalLength, float[] wide, float[] deep)
    {
        CanonicalLength = canonicalLength;
        _wide = wide;
        _deep = deep;
    }

    /// Forearm: broad near the elbow, tapering to a slim wrist, slightly wider than deep.
    public static LimbSkinProfile Forearm()
    {
        var wide = new float[Samples];
        var deep = new float[Samples];
        for (int i = 0; i < Samples; i++)
        {
            float t = i / (float)(Samples - 1);
            float taper = Pow(1f - t, 1.25f);
            wide[i] = 0.026f + (0.044f - 0.026f) * taper;
            deep[i] = wide[i] * 0.88f;
        }
        return new LimbSkinProfile(0.27f, wide, deep);
    }

    /// Shin: the calf bulges in the upper third and narrows to the ankle.
    public static LimbSkinProfile Shin()
    {
        var wide = new float[Samples];
        var deep = new float[Samples];
        for (int i = 0; i < Samples; i++)
        {
            float t = i / (float)(Samples - 1);
            float r = t < 0.3f
                ? Lerp(0.050f, 0.058f, t / 0.3f)
                : Lerp(0.058f, 0.034f, Pow((t - 0.3f) / 0.7f, 0.8f));
            wide[i] = r * 0.96f;
            deep[i] = r;
        }
        return new LimbSkinProfile(0.43f, wide, deep);
    }

    public float Wide(float t, float scale) => Sample(_wide, t) * scale;

    public float Deep(float t, float scale) => Sample(_deep, t) * scale;

    /// Radius scale for a segment of the given length (1 for the canonical length), times a user girth multiplier.
    public float ScaleFor(float segmentLength, float girth)
        => (CanonicalLength > 0f ? Math.Clamp(segmentLength / CanonicalLength, 0.4f, 2.5f) : 1f) * Math.Clamp(girth, 0.3f, 3f);

    static float Sample(float[] table, float t)
    {
        float x = Saturate(t) * (table.Length - 1);
        int i = Math.Min((int)x, table.Length - 2);
        return Lerp(table[i], table[i + 1], x - i);
    }

}

public struct SkinWrapSettings
{
    public float TubeRadius;
    /// Fraction of the tube radius sunk into the skin (0 = resting on it). The scene-depth test hides the buried part, which reads as pressing into flesh.
    public float Embed;
    public float Turns;
    /// Axial range of the coil along the segment (0 = proximal joint, 1 = distal).
    public float StartT, EndT;
    /// Radius multiplier (girth slider).
    public float Girth;
    /// How fast the coil start may slide around the limb toward the root side, radians per second.
    public float PhaseRate;

    public static SkinWrapSettings Default(float tubeRadius) => new()
    {
        TubeRadius = tubeRadius, Embed = 0.22f, Turns = 1.25f, StartT = 0.26f, EndT = 0.90f, Girth = 1f,
        PhaseRate = 2.0f,
    };
}

/// Builds the approach curve and a helical coil on the posed limb's elliptical, tapering surface. The start angle and winding direction persist between frames in the limb's own frame, so the coil rides through twists and inversions. One instance per tentacle.
public sealed class TentacleSkinWrap
{
    float _phase;
    int _direction = 1;
    bool _initialized;

    public float Phase => _phase;
    public int Direction => _direction;

    public void Reset() => _initialized = false;

    /// Fills output with guide nodes (approach first, then the coil) from the tentacle's world root to the limb, and gives the index where the coil starts.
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
            ? Atan2(Vector3.Dot(toRoot, side), Vector3.Dot(toRoot, front))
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
            float maxStep = Max(0f, settings.PhaseRate) * Math.Clamp(dt, 0f, 0.1f);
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
            float phi = _phase + _direction * Tau * turns * s;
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

    /// Point on the limb surface (plus clearance along the outward normal).
    public static Vector3 SurfacePoint(Vector3 start, Vector3 axis, Vector3 front, Vector3 side, LimbSkinProfile profile, float scale,
        float t, float phi, float clearance, float length, out Vector3 normal)
    {
        float rf = Max(1e-4f, profile.Deep(t, scale)), rw = Max(1e-4f, profile.Wide(t, scale));
        float c = Cos(phi), s = Sin(phi);
        Vector3 radial = front * (rf * c) + side * (rw * s);
        // Outward normal of an ellipse at that parameter: gradient of (x/rf)^2 + (y/rw)^2.
        normal = TentaclePoseMath.NormalizeOr(front * (c / rf) + side * (s / rw), front * c + side * s);
        return start + axis * (length * t) + radial + normal * clearance;
    }

    static Vector3 DPhi(Vector3 front, Vector3 side, LimbSkinProfile profile, float scale, float t, float phi)
    {
        float rf = profile.Deep(t, scale), rw = profile.Wide(t, scale);
        return front * (-rf * Sin(phi)) + side * (rw * Cos(phi));
    }

    public static float WrapAngle(float a)
    {
        a %= Tau;
        if (a > PI) a -= Tau;
        else if (a < -PI) a += Tau;
        return a;
    }

    static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 reference = Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.88f ? Vector3.UnitY : Vector3.UnitX;
        return TentaclePoseMath.NormalizeOr(Vector3.Cross(direction, reference), Vector3.UnitZ);
    }
}
