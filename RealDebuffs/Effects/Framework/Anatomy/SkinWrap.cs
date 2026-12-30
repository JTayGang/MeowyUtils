namespace RealDebuffs.Effects.Framework.Anatomy;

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
    readonly float[] _wideSlopes;
    readonly float[] _deepSlopes;

    public const int Samples = 9;
    /// Length the canonical radii were authored for.
    public float CanonicalLength { get; }

    LimbSkinProfile(float canonicalLength, float[] wide, float[] deep)
    {
        CanonicalLength = canonicalLength;
        _wide = wide;
        _deep = deep;
        // Profiles are immutable after construction; precompute tangents once so per-frame surface sampling is cheap.
        _wideSlopes = BuildSlopes(wide);
        _deepSlopes = BuildSlopes(deep);
    }

    /// A limb as measured (LimbGauge), taken as round: length between its joints, and Samples radii from the upper one to the lower.
    public static LimbSkinProfile Round(float length, float[] radius) => new(length, radius, radius);

    /// The same thickness over a limb this long.
    public LimbSkinProfile Over(float length) => new(length, _wide, _deep);

    public LimbSkinProfile Thicker(float by) => by == 1f ? this : new(CanonicalLength, Array.ConvertAll(_wide, r => r * by), Array.ConvertAll(_deep, r => r * by));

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

    public float Wide(float t, float scale) => Sample(_wide, _wideSlopes, t, out _) * SafeScale(scale);

    public float Deep(float t, float scale) => Sample(_deep, _deepSlopes, t, out _) * SafeScale(scale);

    /// Samples both radii and their derivatives with respect to normalized position along the limb.
    /// Monotone cubic Hermite interpolation keeps the authored shape continuous without overshooting its samples.
    internal void Sample(float t, float scale, out float deep, out float wide, out float dDeepDt, out float dWideDt)
    {
        float safeScale = SafeScale(scale);
        deep = Sample(_deep, _deepSlopes, t, out dDeepDt) * safeScale;
        wide = Sample(_wide, _wideSlopes, t, out dWideDt) * safeScale;
        dDeepDt *= safeScale;
        dWideDt *= safeScale;
    }

    /// Radius scale for a segment of the given length (1 for the canonical length), times a user girth multiplier.
    public float ScaleFor(float segmentLength, float girth)
    {
        float canonical = float.IsFinite(CanonicalLength) && CanonicalLength > 1e-5f ? CanonicalLength : 1f;
        float length = float.IsFinite(segmentLength) && segmentLength > 0f ? segmentLength : canonical;
        float safeGirth = float.IsFinite(girth) ? girth : 1f;
        return Math.Clamp(length / canonical, 0.4f, 2.5f) * Math.Clamp(safeGirth, 0.3f, 3f);
    }

    static float SafeScale(float scale) => float.IsFinite(scale) && scale > 0f ? scale : 1f;

    static float Sample(float[] table, float[] slopes, float t, out float derivative)
    {
        if (!float.IsFinite(t)) t = 0.5f;
        float clamped = Math.Clamp(t, 0f, 1f);
        float x = clamped * (table.Length - 1);
        int i = Math.Min((int)x, table.Length - 2);
        float u = x - i;
        float y0 = table[i], y1 = table[i + 1];
        float m0 = slopes[i], m1 = slopes[i + 1];
        float u2 = u * u, u3 = u2 * u;

        float value = (2f * u3 - 3f * u2 + 1f) * y0
            + (u3 - 2f * u2 + u) * m0
            + (-2f * u3 + 3f * u2) * y1
            + (u3 - u2) * m1;
        float dDu = (6f * u2 - 6f * u) * y0
            + (3f * u2 - 4f * u + 1f) * m0
            + (-6f * u2 + 6f * u) * y1
            + (3f * u2 - 2f * u) * m1;
        derivative = t == clamped ? dDu * (table.Length - 1) : 0f;
        return value;
    }

    static float[] BuildSlopes(float[] table)
    {
        var slopes = new float[table.Length];
        for (int i = 0; i < slopes.Length; i++) slopes[i] = Slope(table, i);
        return slopes;
    }

    /// Fritsch-Carlson node slope (per sample interval). The harmonic mean is zero at extrema and never changes the sign of a monotone run.
    static float Slope(float[] table, int index)
    {
        int last = table.Length - 1;
        if (index <= 0) return table[1] - table[0];
        if (index >= last) return table[last] - table[last - 1];
        float before = table[index] - table[index - 1];
        float after = table[index + 1] - table[index];
        if (before == 0f || after == 0f || MathF.Sign(before) != MathF.Sign(after)) return 0f;
        return 2f * before * after / (before + after);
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
    bool _hasFrame;
    Vector3 _frameAxis, _frameFront;

    public float Phase => _phase;
    public int Direction => _direction;

    public void Reset()
    {
        _initialized = false;
        _hasFrame = false;
        _direction = 1;
    }

    /// Fills output with guide nodes (approach first, then the coil) from the tentacle's world root to the limb, and gives the index where the coil starts.
    public bool TryBuild(Vector3 root, in WrapLimb limb, LimbSkinProfile profile, in SkinWrapSettings settings, float dt,
        Span<Vector3> output, out int wrapStartIndex)
    {
        wrapStartIndex = 0;
        if (profile is null || output.Length < 8 || !TentaclePoseMath.IsFinite(root)
            || !TentaclePoseMath.IsFinite(limb.Start) || !TentaclePoseMath.IsFinite(limb.End)) return false;

        Vector3 axisVector = limb.End - limb.Start;
        float length = axisVector.Length();
        if (!(length > 0.07f) || !float.IsFinite(length)) return false;
        Vector3 axis = axisVector / length;

        // A front sample can be absent or nearly parallel to the bone. Transport the previous frame by the shortest
        // swing in that case instead of selecting a new world-axis fallback (which can flip near its branch boundary).
        Vector3 transported = _hasFrame
            ? Vector3.Transform(_frameFront, TentaclePoseMath.Swing(_frameAxis, axis, _frameFront))
            : TentaclePoseMath.SafePerpendicular(axis);
        transported = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(transported, axis), TentaclePoseMath.SafePerpendicular(axis));

        Vector3 front = TentaclePoseMath.ProjectOnPlane(limb.Front, axis);
        if (!TentaclePoseMath.IsFinite(front) || front.LengthSquared() <= 1e-8f)
            front = transported;
        else
        {
            front = Vector3.Normalize(front);
            // The ellipse's front axis is unoriented: F/S and -F/-S describe the same surface. Pick the representation
            // nearest the transported frame, and rotate the phase by pi with it so the existing contact point is unchanged.
            if (_hasFrame && Vector3.Dot(front, transported) < 0f)
            {
                front = -front;
                if (_initialized) _phase = WrapAngle(_phase + PI);
            }
        }
        Vector3 side = TentaclePoseMath.NormalizeOr(Vector3.Cross(axis, front), TentaclePoseMath.SafePerpendicular(axis));
        _frameAxis = axis;
        _frameFront = front;
        _hasFrame = true;

        float girth = FiniteOr(settings.Girth, 1f);
        float scale = profile.ScaleFor(length, girth);
        float tube = Math.Clamp(FiniteOr(settings.TubeRadius, 0.03f), 0.008f, 0.16f);
        float t0 = Math.Clamp(FiniteOr(settings.StartT, 0.26f), 0.05f, 0.8f);
        float t1 = Math.Clamp(FiniteOr(settings.EndT, 0.90f), t0 + 0.1f, 0.97f);
        float turns = Math.Clamp(FiniteOr(settings.Turns, 1.25f), 0.5f, 3f);
        float embed = Math.Clamp(FiniteOr(settings.Embed, 0.22f), 0f, 0.7f);
        float clearance = tube * (1f - embed);
        float phaseRate = Math.Clamp(FiniteOr(settings.PhaseRate, 2f), 0f, 64f);
        float step = float.IsFinite(dt) ? Math.Clamp(dt, 0f, 0.1f) : 0f;

        // Where on the cross-section does the root lie? The coil start migrates there, slowly, and never jumps.
        Vector3 startCentre = limb.Start + axis * (length * t0);
        Vector3 toRoot = TentaclePoseMath.ProjectOnPlane(root - startCentre, axis);
        float desired = TentaclePoseMath.IsFinite(toRoot) && toRoot.LengthSquared() > 1e-6f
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
            float maxStep = phaseRate * step;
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

        int maxApproach = output.Length - 3;
        int minApproach = Math.Min(6, maxApproach);
        int approachCount = Math.Clamp((output.Length * 5) / 12, minApproach, maxApproach);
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
            output[i] = TentaclePoseMath.CubicBezier(root, p1, p2, startPoint, i / (float)(approachCount - 1));
        output[0] = root;

        for (int i = 0; i < output.Length; i++)
            if (!TentaclePoseMath.IsFinite(output[i])) return false;
        return true;
    }

    /// Point on the limb surface (plus clearance along the true outward normal of the tapered ellipse).
    public static Vector3 SurfacePoint(Vector3 start, Vector3 axis, Vector3 front, Vector3 side, LimbSkinProfile profile, float scale,
        float t, float phi, float clearance, float length, out Vector3 normal)
    {
        if (profile is null || !TentaclePoseMath.IsFinite(start) || !TentaclePoseMath.IsFinite(axis)
            || !TentaclePoseMath.IsFinite(front) || !TentaclePoseMath.IsFinite(side))
        {
            normal = Vector3.UnitY;
            return TentaclePoseMath.IsFinite(start) ? start : Vector3.Zero;
        }
        if (!float.IsFinite(t)) t = 0.5f;
        t = Math.Clamp(t, 0f, 1f);
        if (!float.IsFinite(phi)) phi = 0f;
        if (!float.IsFinite(length) || length < 0f) length = 0f;
        if (!float.IsFinite(clearance)) clearance = 0f;

        profile.Sample(t, scale, out float rf, out float rw, out float drf, out float drw);
        rf = Max(1e-4f, rf);
        rw = Max(1e-4f, rw);
        float c = Cos(phi), s = Sin(phi);
        Vector3 radial = front * (rf * c) + side * (rw * s);
        Vector3 tangentPhi = front * (-rf * s) + side * (rw * c);
        Vector3 tangentT = axis * length + front * (drf * c) + side * (drw * s);
        // Unlike the cross-section-only ellipse gradient, this normal includes the axial component caused by taper.
        // That keeps the requested embed/clearance measured perpendicular to the actual skin surface.
        normal = TentaclePoseMath.NormalizeOr(Vector3.Cross(tangentPhi, tangentT),
            TentaclePoseMath.NormalizeOr(front * c + side * s, front));
        return start + axis * (length * t) + radial + normal * clearance;
    }

    static Vector3 DPhi(Vector3 front, Vector3 side, LimbSkinProfile profile, float scale, float t, float phi)
    {
        float rf = profile.Deep(t, scale), rw = profile.Wide(t, scale);
        return front * (-rf * Sin(phi)) + side * (rw * Cos(phi));
    }

    static float FiniteOr(float value, float fallback) => float.IsFinite(value) ? value : fallback;

    public static float WrapAngle(float a)
    {
        if (!float.IsFinite(a)) return 0f;
        a %= Tau;
        if (a > PI) a -= Tau;
        else if (a < -PI) a += Tau;
        return a;
    }
}
