using System;
using System.Numerics;

namespace FPSBooster;

// Pure maths (System.Numerics only, no Dalamud / ClientStructs / ImGui) so Tests/NativeTentacle can run it headless.
// The strand and behaviour are 3D ports of RealDebuffs' VerletStrand and DiseaseEffect rig: same constants, same shapes.

/// 3D port of RealDebuffs' VerletStrand: point masses with fixed-length links, many small sub-steps, optional guide spring.
public sealed class VerletStrand3
{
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
    private readonly float[] _segmentRestLengths;
    public bool UseCustomRestLengths { get; private set; }

    /// 0..1 resistance to folding into a hairpin.
    public float BendStiffness = 0.35f;

    /// Nodes never go below this world Y (the ground); -infinity = no floor. Not in the 2D original.
    public float FloorY = float.NegativeInfinity;

    /// Share of a floor-clamped node's horizontal velocity removed per sub-step.
    public float FloorFriction = 0.15f;

    Vector3 _startFrom, _startTo, _endFrom, _endTo;
    float _lastH = SubstepSeconds;
    bool _anchored;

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
        else { _startFrom = _startTo; _endFrom = _endTo; }
        _startTo = start; _endTo = end;
    }

    /// <summary>Sets each link's rest length from a guide pose with one point per strand node.</summary>
    public void SetRestLengths(ReadOnlySpan<Vector3> guide)
    {
        if (guide.Length < Count)
            throw new ArgumentException($"The guide must contain at least {Count} points.", nameof(guide));

        for (int i = 0; i < Count - 1; i++)
        {
            float length = Vector3.Distance(guide[i], guide[i + 1]);
            _segmentRestLengths[i] = float.IsFinite(length) ? MathF.Max(0.001f, length) : 0.001f;
        }
        UseCustomRestLengths = true;
    }

    /// <summary>Returns to the original evenly spaced constraints based on <see cref="Length"/>.</summary>
    public void ClearCustomRestLengths() => UseCustomRestLengths = false;

    /// <summary>Gets the active rest length for a link, useful for diagnostics and headless tests.</summary>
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
        dt = MathF.Min(dt, MaxSubstepsPerFrame * SubstepSeconds * 1.25f);  // a stall: run slow rather than leap
        int steps = Math.Clamp((int)MathF.Round(dt / SubstepSeconds), 1, MaxSubstepsPerFrame);
        float h = dt / steps;

        for (int s = 0; s < steps; s++)
        {
            float k = (s + 1f) / steps;
            Substep(h, Vector3.Lerp(_startFrom, _startTo, k), Vector3.Lerp(_endFrom, _endTo, k));
        }
    }

    void Substep(float h, Vector3 start, Vector3 end)
    {
        float dragK = MathF.Max(0f, 1f - Drag * h) * (h / _lastH);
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
    public static float Taper(float u) => Lerp(TipFrac, 1f, MathF.Pow(Math.Clamp(1f - u, 0f, 1f), 0.78f));

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

/// A tentacle's behaviour in world space: wanders, probes, reaches for ground, grips, lets go. Y is up; units are yalms.
public sealed class TentacleRig3D
{
    public const int Nodes = 18;           // Disease's StrandNodes
    public const int GuideSamples = 64;    // density of the target curve before it is cut into nodes

    // Constants carried over from DiseaseEffect (fractions of the tentacle's length unless noted).
    const float GravityPerLength = 0.9f;   // 1/s^2: DiseaseEffect's 700 px/s^2 on a ~0.8 x 1080 px arm
    const float BendPulseWidth = 0.13f;
    const float HomeReach = 0.80f;
    const float WanderLateral = 0.20f;
    const float WanderAxial = 0.07f;
    const float WanderVertical = 0.10f;    // new in 3D: the tip also bobs up and down
    const float GripMinReach = 0.52f, GripMaxReach = 0.84f;
    const float PinSeconds = 0.45f;
    const float UnfurlCurl = 1.9f, UnfurlRate = 2.1f;
    const float AgitationAttack = 0.12f;

    public enum Mode : byte { Wander, Reach, Grip, Release }

    // ---- inputs -------------------------------------------------------------------------------------------------

    /// Total length in world units.
    public float Length = 1.5f;

    /// Seconds the tentacle takes to rise from nothing.
    public float Grow = 1.3f;

    /// Lets the tentacle choose ground to grip. Off = it only wanders.
    public bool AllowGrip = true;

    /// 0..1: how strongly the wandering goal leans toward ReachTarget (a curious tentacle).
    public float Interest;

    /// Where it is curious about, in world space; null = nowhere.
    public Vector3? InterestPoint;

    /// Ground at a world XZ: returns the world hit, or null when there is none. Null delegate = a flat floor at FloorY.
    public Func<Vector3, Vector3?>? SampleGround;

    /// World Y of the flat floor used when SampleGround is null, and the strand's floor.
    public float FloorY;

    // ---- outputs ------------------------------------------------------------------------------------------------

    public readonly VerletStrand3 Strand = new(Nodes);
    public Vector3 Root { get; private set; }
    public Mode CurrentMode { get; private set; }
    public Vector3 GripPoint { get; private set; }
    public float Reveal { get; private set; }
    public float Agitation { get; private set; }
    public float Tension { get; private set; }
    public float Age { get; private set; }

    /// True while a travelling bend pulse (the localized bump DiseaseEffect sends base to tip) is in the target curve.
    public bool BendPulseActive { get; private set; }
    public Vector3 Tip => Strand.Pos[Nodes - 1];
    public int Seed => _seed;

    /// A per-cast phase the overlay's surface detail is varied by (StrokePrimitive.Phase).
    public float Phase => _breathPhase;

    // ---- state --------------------------------------------------------------------------------------------------

    bool _started;
    int _seed;
    Vector3 _up = Vector3.UnitY, _fwd = Vector3.UnitZ, _side = Vector3.UnitX;
    float _startTime;
    Vector3 _home, _goal, _goalVel, _head, _headVel, _lastTip, _tipVelocity, _pinFrom, _pinVel;
    float _curl, _curlVel, _tensionVel, _agitTarget, _modeTime, _nextGripAt, _gripHold, _gripStart, _gripSide = 1f;
    float _nextProbeAt, _probeStart, _probeDuration, _probeSide;
    int _probeCount;
    float _bendAt, _bendGain, _bendDuration, _bendHeight, _bendSide;
    bool _bendReverse;

    // per-cast variation, drawn once from the seed
    float _latAmp, _axAmp, _verAmp, _w1, _w2, _w3, _p1, _p2, _p3, _shapeAngle0, _shapeRate, _planeAngle0, _planeRate;
    float _curlAmp, _curlPhase, _unfurlSign, _twistAmp, _twistPhase, _breathPhase, _wavePhase, _firstGripDelay;

    readonly Vector3[] _bez = new Vector3[GuideSamples + 1];
    readonly float[] _prof = new float[GuideSamples + 1];
    readonly Vector3[] _pts = new Vector3[GuideSamples + 1];
    readonly Vector3[] _shift = new Vector3[GuideSamples + 1];
    readonly float[] _cum = new float[GuideSamples + 1];
    readonly Vector3[] _dense = new Vector3[GuideSamples];
    readonly float[] _denseArc = new float[GuideSamples];

    /// Starts a fresh cast: the strand lies on its first target, so nothing has to settle.
    public void Restart(int seed, Vector3 root, Vector3 forward, float time)
    {
        _seed = seed;
        _startTime = time;
        SetFrame(root, forward);
        float H(int salt, float lo, float hi) => lo + (hi - lo) * Hash01(unchecked(seed * 977 + salt));

        _latAmp = H(10, 0.75f, 1.1f); _axAmp = H(11, 0.7f, 1.1f); _verAmp = H(31, 0.7f, 1.1f);
        _w1 = H(12, 0.45f, 0.72f); _w2 = H(13, 0.55f, 0.95f); _w3 = H(32, 0.40f, 0.80f);
        _p1 = H(14, 0f, MathF.Tau); _p2 = H(15, 0f, MathF.Tau); _p3 = H(33, 0f, MathF.Tau);
        _shapeAngle0 = H(16, 0f, MathF.Tau); _shapeRate = H(17, 0.14f, 0.28f) * Sign(seed + 18);
        _planeAngle0 = H(34, 0f, MathF.Tau); _planeRate = H(35, 0.05f, 0.13f) * Sign(seed + 36);
        _curlAmp = H(19, 0.6f, 1.3f); _curlPhase = H(20, 0f, MathF.Tau); _unfurlSign = Sign(seed + 21);
        _twistAmp = H(22, 0.5f, 1.2f); _twistPhase = H(23, 0f, MathF.Tau);
        _breathPhase = H(24, 0f, MathF.Tau); _wavePhase = H(25, 0f, MathF.Tau);
        _bendDuration = H(26, 0.95f, 1.30f); _bendHeight = H(27, 0.038f, 0.052f); _bendSide = Sign(seed + 28);
        _firstGripDelay = H(9, 2.0f, 8.0f);

        _started = true;
        CurrentMode = Mode.Wander;
        _modeTime = time;
        _nextGripAt = time + Grow + _firstGripDelay;
        _home = HomePoint();
        _goal = _home; _goalVel = default;
        _head = Vector3.Normalize(_up * 0.8f + _fwd * 0.2f); _headVel = default;
        _curl = UnfurlCurl * _unfurlSign; _curlVel = 0f;
        BeginBendPulse(time, 0.42f, false);
        _nextProbeAt = time + 2.8f + 1.5f * Hash01(seed + 29);
        _probeStart = -100f; _probeDuration = 0f; _probeCount = 0;
        Tension = 0f; _tensionVel = 0f;
        Agitation = 1f; _agitTarget = 1f;
        Reveal = 0f; Age = 0f;
        GripPoint = default;

        var s = Strand;
        s.FloorY = FloorY;
        s.Reset(Root);
        float length = BuildTarget(time);
        s.Length = MathF.Max(0.05f, length);
        s.Place(s.Target);
        _lastTip = s.Pos[Nodes - 1];
    }

    void SetFrame(Vector3 root, Vector3 forward)
    {
        Root = root;
        _up = Vector3.UnitY;
        Vector3 f = new(forward.X, 0f, forward.Z);
        _fwd = f.LengthSquared() > 1e-8f ? Vector3.Normalize(f) : Vector3.UnitZ;
        _side = Vector3.Normalize(Vector3.Cross(_up, _fwd));  // +side is to the right of forward in a left-handed Y-up world
    }

    Vector3 HomePoint() => Root + Vector3.Normalize(_up * 0.90f + _fwd * 0.38f) * (Length * HomeReach);

    /// Advances one frame. root follows the actor (it may move); forward is the heading the tentacle launches toward.
    public void Step(float dt, float time, Vector3 root, Vector3 forward)
    {
        if (!_started) Restart(1, root, forward, time);
        dt = Math.Clamp(dt, 0f, 0.05f);  // DiseaseEffect.MaxStep: a hitch can't become a leap
        if (dt <= 1e-6f) return;

        // The root can travel (the actor follows the player); the whole home frame travels with it.
        Vector3 shift = root - Root;
        SetFrame(root, forward);
        if (shift != Vector3.Zero) { _goal += shift; _lastTip += shift; _pinFrom += shift; }
        _home = HomePoint();

        Age = time - _startTime;
        float t = Age;
        var strand = Strand;
        strand.FloorY = FloorY;

        Decide(time, t, out Vector3 goalWant, out Vector3 headWant, out float curlWant, out float tensionWant, out float goalOmega);

        // critically damped springs: every state change is a glide, never a jump
        Spring(ref _goal, ref _goalVel, goalWant, goalOmega, dt);
        SpringDir(ref _head, ref _headVel, headWant, 3.2f, dt);
        Spring(ref _curl, ref _curlVel, curlWant, CurrentMode == Mode.Wander && t < 3f ? UnfurlRate : 2.6f, dt);
        float tension = Tension;
        Spring(ref tension, ref _tensionVel, tensionWant, 3f, dt);
        Tension = tension;

        float length = BuildTarget(time);
        strand.Length = MathF.Max(0.05f, length);
        strand.Gravity = new Vector3(0f, -GravityPerLength * Length, 0f);
        switch (CurrentMode)
        {
            case Mode.Reach: strand.Drag = 8.0f; strand.ShapeStiffness = 86f; strand.BendStiffness = 0.54f; break;
            case Mode.Grip: strand.Drag = 10.5f; strand.ShapeStiffness = 112f; strand.BendStiffness = 0.72f; break;
            case Mode.Release: strand.Drag = 6.2f; strand.ShapeStiffness = 44f; strand.BendStiffness = 0.46f; break;
            default: strand.Drag = 7.4f; strand.ShapeStiffness = 58f; strand.BendStiffness = 0.58f; break;
        }
        strand.Iterations = 8;

        bool pinned = CurrentMode == Mode.Grip;
        strand.PinStart = true;
        strand.PinEnd = pinned;
        Vector3 tip = strand.Pos[Nodes - 1];
        Vector3 end = tip;
        if (pinned)
        {
            // Settle onto the point along a curve from the tip's velocity to rest, so the pin takes over without a dead stop.
            float k = Saturate((time - _gripStart) / PinSeconds);
            end = Hermite(_pinFrom, _pinVel * PinSeconds, GripPoint, k);
        }
        strand.SetEnds(Root, end);  // unpinned, the end argument tracks the tip so a later pin starts from it
        _tipVelocity = (tip - _lastTip) / dt;
        _lastTip = tip;
        strand.Step(dt);

        float grow = Saturate(t / MathF.Max(0.1f, Grow));
        Reveal = 1f - MathF.Pow(1f - grow, 2.6f);

        float floor = CurrentMode switch { Mode.Reach => 0.30f, Mode.Grip => 0.22f + 0.14f * MathF.Sin(time * 2.6f + _p1), _ => 0.04f };
        if (!_entered && Reveal * Length > 0.12f * Length) { _entered = true; _agitTarget = 1f; }
        _agitTarget = MathF.Max(_agitTarget * MathF.Exp(-dt / 0.9f), floor);
        Agitation += (_agitTarget - Agitation) * (1f - MathF.Exp(-dt / AgitationAttack));
    }

    bool _entered;

    /// Roll about the strand's axis the overlay draws with (RealDebuffs' StrokePrimitive.Twist), radians.
    public float Twist(float time) =>
        _twistAmp * MathF.Sin(0.27f * time + _twistPhase) + 0.5f * Tension * Smooth((Tension - 0.6f) / 0.4f);

    // ---- behaviour ----------------------------------------------------------------------------------------------

    void Decide(float time, float t, out Vector3 goal, out Vector3 head, out float curl, out float tension, out float goalOmega)
    {
        // Where it searches when it is not holding on: a slow Lissajous round its home point, in three dimensions.
        float lat = _latAmp * Length * WanderLateral * (0.80f * MathF.Sin(_w1 * t + _p1) + 0.35f * MathF.Sin(_w1 * 2.3f * t + _p2));
        float ax = _axAmp * Length * WanderAxial * MathF.Sin(_w2 * t + _p2);
        float ver = _verAmp * Length * WanderVertical * MathF.Sin(_w3 * t + _p3);
        Vector3 wander = _home + _side * lat + _fwd * ax + _up * ver;
        if (InterestPoint is Vector3 want && Interest > 0.001f)
            wander = Vector3.Lerp(wander, want, Math.Clamp(Interest, 0f, 1f) * 0.85f);

        Vector3 chord = Vector3.Normalize(wander - Root + new Vector3(0f, 1e-4f, 0f));
        float turn = 0.8f * MathF.Sin(_w1 * 0.7f * t + _p2);
        Vector3 wanderHead = Vector3.Normalize(Vector3.Lerp(Vector3.Transform(chord, Quaternion.CreateFromAxisAngle(_up, turn)), _up, 0.25f));
        float wanderCurl = _curlAmp * (0.75f * MathF.Sin(_w1 * 0.55f * t + _curlPhase) + 0.30f * MathF.Sin(_w2 * 1.4f * t));

        // Short, independent probing bouts interrupt the broad idle sweep, as if the tip is feeling around.
        float probe = 0f;
        if (CurrentMode == Mode.Wander)
        {
            if (time >= _nextProbeAt)
            {
                int salt = unchecked(_seed + 3001 + _probeCount * 101);
                _probeStart = time;
                _probeDuration = 0.72f + 0.38f * Hash01(salt);
                _probeSide = Hash01(salt + 1) < 0.5f ? -1f : 1f;
                _probeCount++;
                _nextProbeAt = time + _probeDuration + 2.2f + 1.8f * Hash01(salt + 2);
            }
            float probeT = _probeDuration > 1e-3f ? (time - _probeStart) / _probeDuration : -1f;
            if (probeT >= 0f && probeT <= 1f)
                probe = Smooth(probeT / 0.22f) * Smooth((1f - probeT) / 0.22f);
        }

        goal = wander + _side * (Length * 0.035f * probe * _probeSide);
        head = wanderHead;
        curl = wanderCurl + 0.22f * probe * _probeSide;
        tension = 0f; goalOmega = 3.0f;

        switch (CurrentMode)
        {
            case Mode.Wander:
                if (AllowGrip && time >= _nextGripAt && t > Grow + 0.4f)
                {
                    if (PickGrip(time))
                    {
                        CurrentMode = Mode.Reach; _modeTime = time;
                        BeginBendPulse(time, 1f, false);
                    }
                    else _nextGripAt = time + 1.5f;
                }
                break;

            case Mode.Reach:
            {
                goal = GripPoint; head = GripHeading(); curl = 0f; tension = 0.55f; goalOmega = 2.9f;
                float arrived = Vector3.Distance(_goal, GripPoint);
                Vector3 tipNow = Strand.Pos[Nodes - 1];
                bool near = Vector3.Distance(tipNow, GripPoint) < 0.07f * Length;
                if (arrived < 0.03f * Length && near && time - _modeTime > 0.6f)
                {
                    CurrentMode = Mode.Grip; _gripStart = time; _pinFrom = tipNow; _modeTime = time;
                    // Carry the tip's velocity into the pin, but never so much that the blend overshoots the point.
                    float reachDist = Vector3.Distance(tipNow, GripPoint);
                    float cap = 3f * reachDist / PinSeconds;
                    _pinVel = _tipVelocity.LengthSquared() > cap * cap ? Vector3.Normalize(_tipVelocity) * cap : _tipVelocity;
                    _agitTarget = MathF.Max(_agitTarget, 0.9f);
                }
                else if (time - _modeTime > 3.2f)
                {
                    CurrentMode = Mode.Release; _modeTime = time;
                    BeginBendPulse(time, 0.52f, true);
                }  // it could not get there; let go
                break;
            }

            case Mode.Grip:
                goal = GripPoint; head = GripHeading(); curl = 0f; tension = 1f; goalOmega = 4.0f;
                if (time - _gripStart > _gripHold)
                {
                    CurrentMode = Mode.Release; _modeTime = time;
                    BeginBendPulse(time, 0.52f, true);
                }
                break;

            case Mode.Release:
                if (time - _modeTime > 1.3f)
                {
                    CurrentMode = Mode.Wander; _modeTime = time;
                    _nextGripAt = time + 4.0f + 5.5f * Hash01(_seed + (int)(time * 10f));
                    _nextProbeAt = time + 1.8f + 1.4f * Hash01(_seed + (int)(time * 100f) + 31);
                }
                break;
        }
    }

    /// The tip arrives pointing into the ground it is about to hold, hooked a little to one side.
    Vector3 GripHeading()
    {
        Vector3 outward = new(GripPoint.X - Root.X, 0f, GripPoint.Z - Root.Z);
        outward = outward.LengthSquared() > 1e-6f ? Vector3.Normalize(outward) : _fwd;
        Vector3 hook = Vector3.Cross(Vector3.UnitY, outward) * (0.35f * _gripSide);
        return Vector3.Normalize(outward * 0.35f - Vector3.UnitY * 0.85f + hook);
    }

    /// Picks ground to grip: in reach but a real stretch away, on a level enough patch, in front of the tentacle.
    bool PickGrip(float time)
    {
        int salt = unchecked(_seed + (int)(time * 100f));
        Vector3 best = default; float bestScore = -1f;
        const int N = 24;
        for (int i = 0; i < N; i++)
        {
            float ang = (i + Hash01(salt + i * 13)) * (MathF.Tau / N);
            Vector3 dir = new(MathF.Sin(ang), 0f, MathF.Cos(ang));
            float dist = Length * (GripMinReach + (GripMaxReach - GripMinReach) * Hash01(salt + i * 17 + 3));
            Vector3 probeAt = Root + dir * dist;

            Vector3? hit;
            if (SampleGround != null) hit = SampleGround(probeAt);
            else hit = new Vector3(probeAt.X, FloorY, probeAt.Z);
            if (hit is not Vector3 g) continue;

            float rise = g.Y - Root.Y;
            if (MathF.Abs(rise) > 0.35f * Length) continue;                 // no cliffs
            float reach = Vector3.Distance(g, Root);
            if (reach < GripMinReach * Length * 0.9f || reach > GripMaxReach * Length * 1.05f) continue;

            float score = Hash01(salt + i * 31 + 7) + 0.35f * Vector3.Dot(dir, _fwd);  // a mild liking for what the player can see
            if (score > bestScore) { bestScore = score; best = g; }
        }
        if (bestScore < 0f) return false;

        GripPoint = best;
        _gripHold = 2.4f + 2.8f * Hash01(salt + 5);
        _gripSide = Sign(salt + 6);
        return true;
    }

    void BeginBendPulse(float time, float gain, bool reverse)
    {
        _bendAt = time;
        _bendGain = gain;
        _bendReverse = reverse;
    }

    // ---- the target curve ---------------------------------------------------------------------------------------

    /// Fills the strand's target with this frame's shape and returns its length; spare length becomes bulge.
    float BuildTarget(float time)
    {
        // The arm contracts and relaxes a little; gripping tugs it harder.
        float breath = 1f + 0.035f * MathF.Sin(0.7f * time + _breathPhase);
        float holding = Smooth((Tension - 0.6f) / 0.4f);
        float tug = holding * (0.5f + 0.5f * MathF.Sin(MathF.Tau * (time - _gripStart) / 2.5f));
        float lenWant = Length * breath * (1f - 0.09f * tug);

        // Holding on, the arm can't contract below the distance to its grip point (that would stretch it).
        if (CurrentMode == Mode.Reach || CurrentMode == Mode.Grip)
            lenWant = MathF.Max(lenWant, Vector3.Distance(Root, GripPoint) * 1.04f);

        // The goal may not be further than the arm can reach.
        Vector3 toGoal = _goal - Root;
        float c = toGoal.Length();
        float maxReach = lenWant * 0.985f;
        if (c > maxReach) { toGoal *= maxReach / c; c = maxReach; }
        if (c < 1e-3f * Length) { toGoal = _up * (1e-2f * Length); c = toGoal.Length(); }
        Vector3 goal = Root + toGoal;
        lenWant = MathF.Max(lenWant, c * 1.012f);

        Vector3 dirChord = toGoal / c;
        // Bulge directions: two axes perpendicular to the chord; the bulge's plane turns slowly round it.
        Vector3 perp1 = Vector3.Cross(dirChord, _up);
        if (perp1.LengthSquared() < 1e-4f) perp1 = Vector3.Cross(dirChord, _fwd);
        perp1 = Vector3.Normalize(perp1);
        Vector3 perp2 = Vector3.Cross(dirChord, perp1);
        float phi = _planeAngle0 + _planeRate * time;
        Vector3 bulgeDir = perp1 * MathF.Cos(phi) + perp2 * MathF.Sin(phi);

        Vector3 launch = Vector3.Normalize(_up * 0.85f + dirChord * 0.15f);   // it leaves its root heading mostly up, as DiseaseEffect's leaves along Inward
        Vector3 p0 = Root, p1 = Root + launch * (0.34f * c), p2 = goal - _head * (0.30f * c), p3 = goal;

        // The bulge's profile: a blend of one arch and one S, rotating slowly through every combination.
        float ang = _shapeAngle0 + _shapeRate * time;
        float fa = MathF.Cos(ang), fb = MathF.Sin(ang);
        fb *= 1f - 0.65f * Tension;  // gripping calms only the S term, so the hook reads as an arch

        for (int k = 0; k <= GuideSamples; k++)
        {
            float u = k / (float)GuideSamples;
            float v = 1f - u;
            _bez[k] = v * v * v * p0 + 3f * v * v * u * p1 + 3f * v * u * u * p2 + u * u * u * p3;
            _prof[k] = fa * MathF.Sin(MathF.PI * u) + fb * MathF.Sin(MathF.Tau * u);
        }

        float scale = SolveBulge(_bez, _prof, bulgeDir, lenWant, c);
        Arc(_bez, _prof, bulgeDir, scale, _pts);

        // The tip's curl: re-integrates the last quarter with a progressively turned heading, keeping its length.
        float curl = _curl;
        if (MathF.Abs(curl) > 0.002f)
        {
            Vector3 axis = Vector3.Cross(dirChord, bulgeDir);
            axis = axis.LengthSquared() > 1e-6f ? Vector3.Normalize(axis) : perp1;
            int hinge = (int)(GuideSamples * 0.74f);
            Vector3 prev = _pts[hinge];
            for (int k = hinge + 1; k <= GuideSamples; k++)
            {
                Vector3 seg = _pts[k] - _pts[k - 1];
                float segLen = seg.Length();
                float a = curl * Smooth((k - hinge) / (float)(GuideSamples - hinge));
                Vector3 turned = Vector3.Transform(seg, Quaternion.CreateFromAxisAngle(axis, a));
                Vector3 next = prev + turned;
                _pts[k] = next;
                prev = next;
            }
        }

        // A quiet background undulation remains, while active reaches send a distinct bend from base to tip.
        float arcTotal = Accumulate(_pts, _cum);
        float waveAmp = 0.014f * Length * (1f - 0.80f * Tension);
        float pulseT = _bendDuration > 1e-3f ? (time - _bendAt) / _bendDuration : -1f;
        bool pulseActive = pulseT > 0f && pulseT < 1f && _bendGain > 0.01f;
        BendPulseActive = pulseActive;
        float pulseCenter = 0f, pulseAmp = 0f;
        if (pulseActive)
        {
            float travel = Smooth(pulseT);
            pulseCenter = _bendReverse ? Lerp(0.92f, 0.08f, travel) : Lerp(0.08f, 0.92f, travel);
            pulseAmp = Length * _bendHeight * _bendGain * MathF.Sin(MathF.PI * pulseT) * (1f - 0.35f * Tension);
        }
        float minAmp = 0.005f * Length;
        if (waveAmp > minAmp || pulseAmp > minAmp)
        {
            for (int k = 0; k <= GuideSamples; k++)
            {
                Vector3 tan = _pts[Math.Min(GuideSamples, k + 1)] - _pts[Math.Max(0, k - 1)];
                Vector3 n = bulgeDir - tan * (Vector3.Dot(bulgeDir, tan) / MathF.Max(1e-8f, tan.LengthSquared()));
                n = n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : perp1;
                float u = arcTotal > 1e-3f ? _cum[k] / arcTotal : 0f;
                float offset = waveAmp * MathF.Pow(u, 1.3f) * MathF.Sin(MathF.Tau * 1.15f * u - 1.7f * time + _wavePhase);
                if (pulseAmp > minAmp)
                {
                    float d = (u - pulseCenter) / BendPulseWidth;
                    float packet = MathF.Exp(-2.2f * d * d);
                    float ends = Smooth(u / 0.055f) * Smooth((1f - u) / 0.055f);
                    offset += _bendSide * pulseAmp * packet * ends;
                }
                _shift[k] = _pts[k] + n * offset;
            }
            Array.Copy(_shift, _pts, GuideSamples + 1);
            arcTotal = Accumulate(_pts, _cum);
        }

        // Cut into equal-length links, matching the strand's.
        var target = Strand.Target;
        int seg2 = 0;
        for (int i = 0; i < Nodes; i++)
        {
            float want = arcTotal * i / (Nodes - 1f);
            while (seg2 < GuideSamples - 1 && _cum[seg2 + 1] < want) seg2++;
            float span = _cum[seg2 + 1] - _cum[seg2];
            float f = span > 1e-6f ? (want - _cum[seg2]) / span : 0f;
            target[i] = Vector3.Lerp(_pts[seg2], _pts[seg2 + 1], f);
        }
        // The ground is not a place the guide curve may go either.
        if (!float.IsNegativeInfinity(FloorY))
            for (int i = 1; i < Nodes; i++) if (target[i].Y < FloorY) target[i].Y = FloorY;
        return arcTotal;
    }

    static float Accumulate(Vector3[] pts, float[] cum)
    {
        float total = 0f;
        cum[0] = 0f;
        for (int k = 1; k < pts.Length; k++) { total += Vector3.Distance(pts[k], pts[k - 1]); cum[k] = total; }
        return total;
    }

    static float SolveBulge(ReadOnlySpan<Vector3> bez, ReadOnlySpan<float> prof, Vector3 dir, float want, float chord)
    {
        // Bracket: an amplitude long enough that the curve is at least as long as wanted.
        float hi = MathF.Max(0.04f, chord * 0.03f);
        for (int i = 0; i < 12 && ArcLength(bez, prof, dir, hi) < want; i++) hi *= 2f;

        // Least length, by ternary search (valid because the length is convex in the amplitude).
        float a = 0f, b = hi;
        for (int i = 0; i < 14; i++)
        {
            float m1 = a + (b - a) / 3f, m2 = b - (b - a) / 3f;
            if (ArcLength(bez, prof, dir, m1) < ArcLength(bez, prof, dir, m2)) b = m2; else a = m1;
        }
        float lo = 0.5f * (a + b);
        if (ArcLength(bez, prof, dir, lo) >= want) return lo;  // it cannot be this short: take the shortest it can be
        if (ArcLength(bez, prof, dir, hi) < want) return hi;

        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (ArcLength(bez, prof, dir, mid) < want) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    static float ArcLength(ReadOnlySpan<Vector3> bez, ReadOnlySpan<float> prof, Vector3 dir, float scale)
    {
        float len = 0f;
        Vector3 prev = bez[0] + dir * (scale * prof[0]);
        for (int k = 1; k < bez.Length; k++)
        {
            Vector3 cur = bez[k] + dir * (scale * prof[k]);
            len += Vector3.Distance(cur, prev);
            prev = cur;
        }
        return len;
    }

    static void Arc(ReadOnlySpan<Vector3> bez, ReadOnlySpan<float> prof, Vector3 dir, float scale, Span<Vector3> outPts)
    {
        for (int k = 0; k < bez.Length; k++) outPts[k] = bez[k] + dir * (scale * prof[k]);
    }

    // ---- reading the strand out ---------------------------------------------------------------------------------

    /// The strand as a Catmull-Rom curve resampled to dst.Length points (RealDebuffs' StrandPath.CatmullRomResample, in 3D).
    public void SampleDense(Span<Vector3> dst)
    {
        int n = dst.Length;
        if (n < 2) return;
        var src = Strand.Pos;
        int count = Nodes;
        float scale = (float)(count - 1) / (n - 1);
        for (int i = 0; i < n; i++)
        {
            float t = i * scale;
            int seg = (int)t;
            if (seg >= count - 1) { seg = count - 2; t = count - 1; }
            float lt = t - seg;
            Vector3 p0 = src[Math.Max(0, seg - 1)], p1 = src[seg], p2 = src[Math.Min(count - 1, seg + 1)], p3 = src[Math.Min(count - 1, seg + 2)];
            float t2 = lt * lt, t3 = t2 * lt;
            dst[i] = 0.5f * (2f * p1 + (p2 - p0) * lt + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }
    }

    /// n points spaced evenly in arc length from the root to reveal * (full length), for driving bones.
    public void SampleEven(Span<Vector3> dst, float reveal)
    {
        int n = dst.Length;
        if (n < 2) return;
        SampleDense(_dense);
        float total = 0f;
        _denseArc[0] = 0f;
        for (int i = 1; i < _dense.Length; i++) { total += Vector3.Distance(_dense[i - 1], _dense[i]); _denseArc[i] = total; }

        float reach = total * Saturate(reveal);
        int seg = 0;
        for (int i = 0; i < n; i++)
        {
            float want = reach * i / (n - 1f);
            while (seg < _dense.Length - 2 && _denseArc[seg + 1] < want) seg++;
            float span = _denseArc[seg + 1] - _denseArc[seg];
            float f = span > 1e-8f ? Saturate((want - _denseArc[seg]) / span) : 0f;
            dst[i] = Vector3.Lerp(_dense[seg], _dense[seg + 1], f);
        }
    }

    /// The strand's current length through its nodes (chord sum), for diagnostics.
    public float NodeLength()
    {
        float l = 0f;
        for (int i = 1; i < Nodes; i++) l += Vector3.Distance(Strand.Pos[i - 1], Strand.Pos[i]);
        return l;
    }

    // ---- small helpers ------------------------------------------------------------------------------------------

    static void Spring(ref Vector3 x, ref Vector3 v, Vector3 target, float omega, float dt)
    {
        Vector3 a = (target - x) * (omega * omega) - v * (2f * omega);
        v += a * dt;
        x += v * dt;
    }

    static void Spring(ref float x, ref float v, float target, float omega, float dt)
    {
        float a = (target - x) * (omega * omega) - v * (2f * omega);
        v += a * dt;
        x += v * dt;
    }

    /// A critically damped spring on a direction: the vector springs, then is brought back to unit length.
    static void SpringDir(ref Vector3 x, ref Vector3 v, Vector3 target, float omega, float dt)
    {
        Spring(ref x, ref v, target, omega, dt);
        float l = x.Length();
        x = l > 1e-6f ? x / l : target;
    }

    /// Cubic Hermite from p0 (leaving with tangent m0) to p1 (arriving at rest).
    static Vector3 Hermite(Vector3 p0, Vector3 m0, Vector3 p1, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return (2f * t3 - 3f * t2 + 1f) * p0 + (t3 - 2f * t2 + t) * m0 + (-2f * t3 + 3f * t2) * p1;
    }

    static float Saturate(float x) => Math.Clamp(x, 0f, 1f);
    static float Lerp(float a, float b, float t) => a + (b - a) * t;
    static float Smooth(float x) { x = Saturate(x); return x * x * (3f - 2f * x); }
    static float Sign(int n) => Hash01(n) < 0.5f ? -1f : 1f;

    /// A stable 0..1 hash of an integer.
    public static float Hash01(int n)
    {
        unchecked
        {
            uint x = (uint)n;
            x ^= x >> 16; x *= 0x7feb352dU; x ^= x >> 15; x *= 0x846ca68bU; x ^= x >> 16;
            return (x & 0xFFFFFF) / 16777216f;
        }
    }
}
