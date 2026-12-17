namespace FPSBooster;

// Pure maths (System.Numerics only) so Tests/NativeTentacle can skin a synthetic tube with its output.

/// Turns a centerline into the model-space transform of each bone of a rigged chain, without assuming anything about the
/// chain's rest pose: it need not be straight, and the bones' local axes may point anywhere. Everything is relative to the
/// rest pose captured from the live skeleton (the same pose NativeSkeletalModelProbe captures), so a centerline equal to the
/// rest chain reproduces the rest pose exactly.
public sealed class TentacleBoneSolver
{
    public const int Bones = 16;

    readonly Vector3[] _restPos = new Vector3[Bones];
    readonly Quaternion[] _restRot = new Quaternion[Bones];
    readonly Vector3[] _restScale = new Vector3[Bones];
    readonly Vector3[] _restTangent = new Vector3[Bones];
    readonly Quaternion[] _restFrame = new Quaternion[Bones];  // twist-free frame along the rest chain, from the root
    readonly int[] _along = new int[Bones];                    // which local axis (0 X, 1 Y, 2 Z) of each bone runs along the chain
    readonly Vector3[] _newTangent = new Vector3[Bones];

    public bool HasRest { get; private set; }

    /// Distance from the first rest bone to the last.
    public float RestLength { get; private set; }

    /// How far the rest chain strays from a straight line, as a fraction of its length (0 = straight).
    public float RestCurvature { get; private set; }

    /// Per-bone local axis that runs along the chain (0 X, 1 Y, 2 Z), as detected from the rest rotations.
    public ReadOnlySpan<int> AlongAxes => _along;

    /// True when every bone agrees on the along-chain axis (the usual case for a model rigged one way).
    public bool AlongAxisConsistent { get; private set; }

    /// Captures the rest pose. False when the chain is degenerate (coincident or non-finite bones).
    public bool SetRest(ReadOnlySpan<Vector3> pos, ReadOnlySpan<Quaternion> rot, ReadOnlySpan<Vector3> scale)
    {
        HasRest = false;
        if (pos.Length < Bones || rot.Length < Bones || scale.Length < Bones) return false;
        for (int i = 0; i < Bones; i++)
        {
            if (!IsFinite(pos[i]) || !IsFinite(scale[i])) return false;
            _restPos[i] = pos[i];
            float l = rot[i].LengthSquared();
            _restRot[i] = float.IsFinite(l) && l > 1e-8f ? Quaternion.Normalize(rot[i]) : Quaternion.Identity;
            _restScale[i] = scale[i];
        }

        float total = 0f;
        for (int i = 1; i < Bones; i++)
        {
            float seg = Vector3.Distance(_restPos[i], _restPos[i - 1]);
            if (!(seg > 1e-5f)) return false;
            total += seg;
        }
        RestLength = Vector3.Distance(_restPos[0], _restPos[Bones - 1]);
        RestCurvature = total > 1e-6f ? Saturate(1f - RestLength / total) : 0f;

        Tangents(_restPos, _restTangent);

        _restFrame[0] = Quaternion.Identity;
        for (int i = 1; i < Bones; i++)
            _restFrame[i] = Quaternion.Normalize(Swing(_restTangent[i - 1], _restTangent[i]) * _restFrame[i - 1]);

        // The local axis most nearly parallel to the chain is the along-chain axis; the other two are the cross-section.
        bool same = true;
        for (int i = 0; i < Bones; i++)
        {
            float bx = Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitX, _restRot[i]), _restTangent[i]));
            float by = Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitY, _restRot[i]), _restTangent[i]));
            float bz = Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, _restRot[i]), _restTangent[i]));
            _along[i] = bx >= by && bx >= bz ? 0 : by >= bz ? 1 : 2;
            same &= _along[i] == _along[0];
        }
        AlongAxisConsistent = same;
        HasRest = true;
        return true;
    }

    /// Solves the chain onto a centerline.
    /// center: where each bone goes (model space).
    /// radius: cross-section multiplier per bone (1 = the model's own thickness).
    /// roll: turns the whole chain about its own axis, radians.
    /// extraRoll: optional additional roll per bone, radians (null = none), for a twist that varies along the length.
    public void Solve(ReadOnlySpan<Vector3> center, ReadOnlySpan<float> radius, float roll, ReadOnlySpan<float> extraRoll,
        Span<Vector3> outPos, Span<Quaternion> outRot, Span<Vector3> outScale)
    {
        if (!HasRest) throw new InvalidOperationException("SetRest has not succeeded.");
        if (center.Length < Bones || radius.Length < Bones || outPos.Length < Bones || outRot.Length < Bones || outScale.Length < Bones)
            throw new ArgumentException("Every span must hold " + Bones + " entries.");

        Tangents(center, _newTangent);

        // Twist-free frame along the new chain: the root swings from its rest tangent, then each bone follows the one before.
        Quaternion frame = Quaternion.CreateFromAxisAngle(_newTangent[0], roll) * Swing(_restTangent[0], _newTangent[0]);
        for (int i = 0; i < Bones; i++)
        {
            if (i > 0) frame = Quaternion.Normalize(Swing(_newTangent[i - 1], _newTangent[i]) * frame);

            // The rotation that takes this bone's rest frame to its new one, applied on top of its own rest rotation.
            Quaternion delta = frame * Quaternion.Conjugate(_restFrame[i]);
            if (!extraRoll.IsEmpty && extraRoll.Length > i && extraRoll[i] != 0f)
                delta = Quaternion.CreateFromAxisAngle(_newTangent[i], extraRoll[i]) * delta;
            outRot[i] = Quaternion.Normalize(delta * _restRot[i]);

            outPos[i] = center[i];

            // Taper: scale only the two cross-section axes of the bone's local frame.
            float r = Max(0.02f, radius[i]);
            Vector3 s = _restScale[i];
            int along = _along[i];
            if (along != 0) s.X *= r;
            if (along != 1) s.Y *= r;
            if (along != 2) s.Z *= r;
            outScale[i] = s;
        }
    }

    public Vector3 RestPosition(int i) => _restPos[i];
    public Quaternion RestRotation(int i) => _restRot[i];
    public Vector3 RestScale(int i) => _restScale[i];
    public Vector3 RestTangent(int i) => _restTangent[i];

    /// Unit tangents of a polyline by central differences (one-sided at the ends); a zero difference repeats the previous tangent.
    public static void Tangents(ReadOnlySpan<Vector3> pts, Span<Vector3> tangents)
    {
        int n = Bones;
        Vector3 last = Vector3.UnitZ;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = i == 0 ? pts[1] - pts[0] : i == n - 1 ? pts[i] - pts[i - 1] : pts[i + 1] - pts[i - 1];
            float l = d.Length();
            if (!(l > 1e-8f)) { tangents[i] = last; continue; }
            tangents[i] = last = d / l;
        }
    }

    /// The smallest rotation taking unit vector a to unit vector b (a half turn about any axis perpendicular to a when they oppose).
    public static Quaternion Swing(Vector3 a, Vector3 b)
    {
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f)
        {
            Vector3 axis = Vector3.Cross(a, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-4f) axis = Vector3.Cross(a, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), PI);
        }
        Vector3 c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1f + dot));
    }

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// Decides where the native test actor stands and what shape its 16 leash bones take; the probe keeps owning the actor, the Penumbra mod and the Havok pose write. Both calls happen on the framework thread; Tentacle Lab is the one implementation.
public interface INativeBoneDriver
{
    /// The actor's world position and yaw this frame; false leaves the probe's own placement (in front of the player).
    bool TryGetPlacement(out Vector3 position, out float yaw);

    /// Fills the model-space transform of each of the 16 bones, given the rest pose the probe captured from the live skeleton. False = write nothing this frame. Non-finite output is discarded by the probe, never written.
    bool Solve(float dt, ReadOnlySpan<Vector3> restPositions, ReadOnlySpan<Quaternion> restRotations, ReadOnlySpan<Vector3> restScales,
        Span<Vector3> positions, Span<Quaternion> rotations, Span<Vector3> scales);
}
