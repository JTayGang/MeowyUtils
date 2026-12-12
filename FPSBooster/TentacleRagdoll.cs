using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Tunables. Limpness: 0 = muscles hold the animated pose, 1 = nearly dead weight.</summary>
public sealed class TentacleSuspensionSettings
{
    public TentacleSuspensionSettings Clone() => (TentacleSuspensionSettings)MemberwiseClone();

    public float Gravity = 9.8f;
    /// <summary>Global muscle strength multiplier.</summary>
    public float Muscle = 1f;
    /// <summary>0..1 how hard the body fights the hold.</summary>
    public float Struggle = 0.3f;
    public float LimpTorso = 0.55f, LimpHead = 0.65f, LimpArms = 0.85f, LimpLegs = 0.85f, LimpFeet = 0.8f;
    /// <summary>Air drag per second. Higher settles swings faster.</summary>
    public float DampTorso = 1.2f, DampLimbs = 1.6f;
    /// <summary>Simulation rate; substeps per frame follow from the frame time, so behaviour does not depend on fps.</summary>
    public int SubstepHz = 960;
    public bool Floor = true;
    public float FloorFriction = 0.7f;
    /// <summary>How tightly a segment with influence below 1 follows the animation (natural frequency squared, 1/s²).</summary>
    public float Tracking = 1500f;
}

/// <summary>A grip on one joint, in world space. Wrists and ankles are what tentacles use; pelvis/chest work too.</summary>
public struct SuspensionHold
{
    public bool Active;
    public BodyJoint Joint;
    public Vector3 Anchor;
    /// <summary>0..1 grip establishment (1 = rigid).</summary>
    public float Grip;
}

/// <summary>
/// One animated frame as the solver sees it. Segment i starts at joint (BodyJoint)i. Positions are relative to
/// <see cref="Origin"/> (the character's feet): float positions far from the map origin quantise to microns and, divided by a
/// 1/1000 s substep, become velocity noise that no amount of damping removes, so the solver never works in raw world space.
/// </summary>
public sealed class RagdollAnimation
{
    /// <summary>World position of the character; every position in this object and in the solver is relative to it.</summary>
    public Vector3 Origin;
    public Vector3 World(BodyJoint joint) => Joint[(int)joint] + Origin;
    public readonly Vector3[] Joint = new Vector3[TentacleJoints.Count];
    /// <summary>Anatomical frame of each segment: Y along the bone, Z toward its front.</summary>
    public readonly Quaternion[] Frame = new Quaternion[TentacleRagdoll.Segments];
    /// <summary>Frame of segment i's parent at anatomical neutral, relative to the parent segment (from the bind pose).</summary>
    public readonly Quaternion[] Neutral = new Quaternion[TentacleRagdoll.Segments];
}

/// <summary>
/// Articulated rigid-body model of the character: 18 oriented segments, XPBD with small substeps. Joints have anatomical
/// swing/twist ranges and muscles that pull toward the animated pose with limited torque, so twist is simulated rather than
/// guessed afterwards. Pure math, Y up, no allocation per step. Everything it returns is relative to the animation's origin.
/// </summary>
public sealed class TentacleRagdoll
{
    public const int Segments = 18;

    internal static readonly int[] ParentOf = { -1, 0, 1, 2, 3, 4, 3, 3, 6, 7, 8, 9, 0, 0, 12, 13, 14, 15 };
    private static readonly float[] Mass = { 9, 6, 6, 10, 2, 4.5f, 2.5f, 2.5f, 2, 2, 0.8f, 0.8f, 7, 7, 4, 4, 1.3f, 1.3f };
    private static readonly float[] Girth = { .11f, .10f, .10f, .11f, .05f, .10f, .045f, .045f, .035f, .035f, .025f, .025f, .07f, .07f, .045f, .045f, .028f, .028f };

    private readonly record struct JointSpec(float K, float Torque, float Damp, float FlexLo, float FlexHi, float SideLo, float SideHi,
        float TwistLo, float TwistHi, float Cone = 0f);

    private static readonly JointSpec Spine = new(220, 160, 12, -12, 25, -14, 14, -14, 14);
    private static readonly JointSpec Shoulder = new(60, 45, 5, 0, 0, 0, 0, -120, 120, 140);
    private static readonly JointSpec Elbow = new(40, 35, 6, 0, 145, -3, 3, -75, 75);
    private static readonly JointSpec Wrist = new(7, 6, 10, -60, 60, -25, 25, -15, 15);
    private static readonly JointSpec Hip = new(150, 110, 6, -22, 110, -18, 55, -35, 35);
    private static readonly JointSpec Knee = new(90, 70, 6, -145, 0, -3, 3, -8, 8);
    private static readonly JointSpec Ankle = new(45, 30, 12, -45, 22, -10, 10, -14, 14);
    private static readonly JointSpec[] Specs =
    {
        default, Spine, Spine, Spine, new(50, 30, 14, -28, 32, -22, 22, -32, 32), new(25, 14, 14, -22, 22, -14, 14, -28, 28),
        Shoulder, Shoulder, Elbow, Elbow, Wrist, Wrist, Hip, Hip, Knee, Knee, Ankle, Ankle,
    };

    /// <summary>Joint stops give a little (rad per N·m) and rub, so impossible grips settle instead of buzzing.</summary>
    private const float StopCompliance = 1f / 4000f, StopFriction = 25f, DampingRatio = 0.7f, MaxSpin = 14f, TrackDamping = 60f;

    private struct Body
    {
        public Vector3 X, Xp, V, W;
        public Quaternion Q, Qp;
        public float InvM, InvI;
        public float BaseInvM, BaseInvI; // before influence scaling
        public bool Kinematic;
        public Vector3 Head, Tail; // local offsets of the two segment ends from the centre of mass
    }

    private struct JointState
    {
        public Vector3 OnParent;
        public Quaternion Neutral;
        public Vector3 Target; // (flex, twist, side) the muscle pulls toward
        public Vector3 Lo, Hi; // (flex, twist, side) radians
        public float Compliance, Torque, Damp, Cone;
        public bool AtStop;
    }

    private struct Contact { public int Seg; public Vector3 Local; public float MinY; public bool Hit; }
    private struct Pair { public int A, B; public Vector3 LocalA, LocalB; public float Min; }
    private struct Pin { public int Seg; public Vector3 Local, Anchor; public float Compliance; public int Joint; }

    private readonly Body[] _b = new Body[Segments];
    private readonly JointState[] _j = new JointState[Segments];
    private readonly Contact[] _contacts = new Contact[22];
    private readonly Pair[] _pairs = new Pair[24];
    private readonly Pin[] _pins = new Pin[8];
    private readonly float[] _load = new float[TentacleJoints.Count];
    private int _pairCount, _pinCount;
    private bool _initialized;
    private float _time, _scale = 1f;
    private Vector3 _lastOrigin;
    // The animated pose of this frame and (until ApplyInfluence runs) of the previous one.
    private readonly Vector3[] _animCom = new Vector3[Segments];
    private readonly Quaternion[] _animFrame = new Quaternion[Segments];
    private bool _hasPrevious;

    /// <summary>
    /// How much of each segment is simulated: 0 follows the animation exactly (kinematic), 1 is free dynamics. In between, the
    /// animation's own motion is carried into the segment and a world-space spring pulls it back to the animated pose, so a
    /// single held limb can be pulled while the rest of the body keeps playing its animation. Set by the caller each frame.
    /// </summary>
    public readonly float[] Influence = CreateOnes();
    private static float[] CreateOnes() { var a = new float[Segments]; Array.Fill(a, 1f); return a; }

    public bool Initialized => _initialized;
    /// <summary>Times the solver produced a non-finite value and fell back to the animation (should stay 0).</summary>
    public int Resets { get; private set; }
    public int LastResetSegment { get; private set; } = -1;
    /// <summary>Body weights carried by each held joint (smoothed).</summary>
    public ReadOnlySpan<float> PinLoad => _load;

    public void Invalidate() { _initialized = false; _hasPrevious = false; }

    public Quaternion Orientation(int segment) => _b[segment].Q;

    public Vector3 JointPosition(BodyJoint joint)
    {
        int j = (int)joint;
        if (j >= Segments) return Point(j - 2, _b[j - 2].Tail);      // toes
        if (j is 10 or 11 or 16 or 17) return Point(j - 2, _b[j - 2].Tail); // wrists and ankles: end of forearm / shin
        return Point(j, _b[j].Head);
    }

    /// <summary>How far a shoulder (segment 6 or 7) has moved from its rest place on the chest.</summary>
    public Vector3 Shrug(int segment) => Point(segment, _b[segment].Head) - Point(ParentOf[segment], _j[segment].OnParent);

    /// <summary>Largest gap at any joint, in world units (diagnostic; the shoulder is excluded because it may shrug).</summary>
    public float MaxJointGap()
    {
        float worst = 0f;
        for (int c = 1; c < Segments; c++)
            if (c is not (6 or 7))
                worst = MathF.Max(worst, Vector3.Distance(Point(ParentOf[c], _j[c].OnParent), Point(c, _b[c].Head)));
        return worst;
    }

    /// <summary>Advances the body. <paramref name="holds"/> anchors and <paramref name="floorY"/> are world values.</summary>
    public void Step(float dt, RagdollAnimation anim, ReadOnlySpan<SuspensionHold> holds, float floorY, float limpScale,
        TentacleSuspensionSettings s)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        limpScale = Math.Clamp(limpScale, 0f, 1f);
        if (_initialized && Vector3.DistanceSquared(anim.Origin, _lastOrigin) > 4f) _initialized = false; // teleport
        _lastOrigin = anim.Origin;
        floorY -= anim.Origin.Y;
        _scale = Math.Clamp(Vector3.Distance(anim.Joint[6], anim.Joint[7]) / 0.38f, 0.3f, 3f);

        Measure(anim);
        if (!_initialized) Reset(anim);
        ApplyInfluence(anim);
        if (dt <= 1e-5f) return;

        int substeps = Math.Clamp((int)MathF.Ceiling(dt * Math.Clamp(s.SubstepHz, 240, 2400)), 2, 48);
        float h = dt / substeps;
        float held = Prepare(anim, holds, floorY, limpScale, s);
        Span<float> force = stackalloc float[8];
        force.Clear();

        for (int step = 0; step < substeps; step++)
        {
            _time += h;
            if (step % 4 == 0) Muscles(anim, held, limpScale, s);
            Integrate(h, s.Gravity * limpScale);
            Angles(h);
            Track(h, s);
            Collide();
            for (int pass = 0; pass < 2; pass++)
            {
                Joints(h, pass == 1);
                for (int p = 0; p < _pinCount; p++)
                {
                    ref Pin pin = ref _pins[p];
                    float lambda = Correct(pin.Seg, pin.Local, -1, default, pin.Anchor, pin.Compliance / (h * h), 0.05f * _scale);
                    force[p] += lambda / (h * h) / substeps;
                }
            }
            if (s.Floor) Floor(floorY, s.FloorFriction);
            Velocities(h, s);
        }

        float weight = 0f;
        foreach (float m in Mass) weight += m;
        weight *= MathF.Max(1f, s.Gravity);
        Span<float> target = stackalloc float[TentacleJoints.Count];
        target.Clear();
        for (int p = 0; p < _pinCount; p++) target[_pins[p].Joint] = force[p] / weight;
        for (int i = 0; i < _load.Length; i++) _load[i] += (target[i] - _load[i]) * Math.Clamp(dt * 6f, 0f, 1f);

        for (int i = 0; i < Segments; i++)
            if (!TentaclePoseMath.IsFinite(_b[i].X) || !TentaclePoseMath.IsFinite(_b[i].Q)) { Resets++; LastResetSegment = i; Reset(anim); return; }
    }

    // ---------------------------------------------------------------- setup

    /// <summary>Segment geometry and inertia from the animated pose, so any race, height or skeleton fits.</summary>
    private void Measure(RagdollAnimation a)
    {
        for (int i = 0; i < Segments; i++)
        {
            Vector3 head = a.Joint[i];
            Vector3 along = Vector3.Transform(Vector3.UnitY, a.Frame[i]);
            Vector3 tail = i switch
            {
                0 => (a.Joint[12] + a.Joint[13]) * 0.5f,
                5 => head + along * (0.12f * _scale),
                10 or 11 => head + along * (0.09f * _scale),
                _ => a.Joint[i + (i is >= 1 and <= 4 ? 1 : 2)],
            };
            if (i is 16 or 17 && Vector3.DistanceSquared(head, tail) < 1e-4f) tail = head + along * (0.14f * _scale);
            Vector3 com = i == 0 ? head : (head + tail) * 0.5f;
            Quaternion inverse = Quaternion.Conjugate(a.Frame[i]);
            ref Body b = ref _b[i];
            b.Head = Vector3.Transform(head - com, inverse);
            b.Tail = Vector3.Transform(tail - com, inverse);
            float length = Vector3.Distance(head, tail), r = Girth[i] * _scale, gyration = 0.08f * _scale;
            b.BaseInvM = 1f / Mass[i];
            b.BaseInvI = 1f / (Mass[i] * MathF.Max(gyration * gyration, length * length / 12f + r * r * 0.5f));
        }
        for (int c = 1; c < Segments; c++)
        {
            int p = ParentOf[c];
            Vector3 parentCom = p == 0 ? a.Joint[0] : a.Joint[p] - Vector3.Transform(_b[p].Head, a.Frame[p]);
            _j[c].OnParent = Vector3.Transform(a.Joint[c] - parentCom, Quaternion.Conjugate(a.Frame[p]));
        }
    }

    private Vector3 AnimatedCentre(RagdollAnimation a, int i) => a.Joint[i] - Vector3.Transform(_b[i].Head, a.Frame[i]);

    private void Reset(RagdollAnimation a)
    {
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            b.X = b.Xp = AnimatedCentre(a, i);
            b.Q = b.Qp = a.Frame[i];
            b.V = b.W = Vector3.Zero;
        }
        Array.Clear(_load);
        _hasPrevious = false;
        _initialized = true;
    }

    private float Prepare(RagdollAnimation a, ReadOnlySpan<SuspensionHold> holds, float floorY, float limpScale, TentacleSuspensionSettings s)
    {
        _pinCount = 0;
        float held = 0f;
        foreach (SuspensionHold hold in holds)
        {
            int j = (int)hold.Joint;
            if (!hold.Active || (uint)j >= TentacleJoints.Count || !TentaclePoseMath.IsFinite(hold.Anchor) || _pinCount >= _pins.Length) continue;
            float grip = Math.Clamp(hold.Grip, 0f, 1f);
            if (grip <= 0.001f) continue;
            held = MathF.Max(held, grip);
            bool onTail = j is 8 or 9 or 10 or 11 or 14 or 15 or >= 16;
            int seg = onTail ? j - 2 : j;
            _pins[_pinCount++] = new Pin
            {
                Seg = seg, Local = onTail ? _b[seg].Tail : _b[seg].Head, Anchor = hold.Anchor - a.Origin, Joint = j,
                Compliance = (1f - grip) * (1f - grip) * 0.002f,
            };
        }

        // Joint ranges: anatomical, widened to whatever the animation itself is doing.
        const float rad = MathF.PI / 180f;
        for (int c = 1; c < Segments; c++)
        {
            ref JointState j = ref _j[c];
            JointSpec spec = Specs[c];
            int p = ParentOf[c];
            j.Neutral = a.Neutral[c];
            Vector3 now = Decompose(Quaternion.Conjugate(a.Frame[p] * j.Neutral) * a.Frame[c]);
            float sideLo = spec.SideLo, sideHi = spec.SideHi;
            if (c is 7 or 13) (sideLo, sideHi) = (-sideHi, -sideLo); // right side mirrors "outward"
            Vector3 margin = new(3f * rad);
            j.Lo = Vector3.Min(new Vector3(spec.FlexLo, spec.TwistLo, sideLo) * rad, now - margin);
            j.Hi = Vector3.Max(new Vector3(spec.FlexHi, spec.TwistHi, sideHi) * rad, now + margin);
            j.Cone = spec.Cone > 0f ? MathF.Max(spec.Cone * rad, MathF.Sqrt(now.X * now.X + now.Z * now.Z) + margin.X) : 0f;
        }

        PrepareContacts(a, floorY);
        PreparePairs(a);
        return held;
    }

    private void PrepareContacts(RagdollAnimation a, float floorY)
    {
        int n = 0;
        void Add(int seg, Vector3 local, float radius)
        {
            float animated = (AnimatedCentre(a, seg) + Vector3.Transform(local, a.Frame[seg])).Y - floorY;
            // Never hold a point higher than the animation itself has it.
            _contacts[n++] = new Contact { Seg = seg, Local = local, MinY = Math.Clamp(animated, 0f, radius * _scale) };
        }
        Add(0, _b[0].Head, .11f); Add(1, _b[1].Head, .10f); Add(2, _b[2].Head, .10f); Add(3, _b[3].Head, .11f);
        Add(3, _b[3].Tail, .06f); Add(5, Vector3.Zero, .095f);
        for (int side = 0; side < 2; side++)
        {
            Add(6 + side, _b[6 + side].Head, .055f);
            Add(8 + side, _b[8 + side].Head, .04f); Add(8 + side, _b[8 + side].Tail, .03f); Add(10 + side, _b[10 + side].Tail, .022f);
            Add(12 + side, _b[12 + side].Head, .085f); Add(14 + side, _b[14 + side].Head, .055f);
            Add(14 + side, _b[14 + side].Tail, .045f); Add(16 + side, _b[16 + side].Tail, .025f);
        }
    }

    private void PreparePairs(RagdollAnimation a)
    {
        _pairCount = 0;
        Vector3 At(int seg, Vector3 local) => AnimatedCentre(a, seg) + Vector3.Transform(local, a.Frame[seg]);
        void Add(int sa, Vector3 la, int sb, Vector3 lb, float min)
        {
            // Never push apart further than the animation already has them.
            float animated = Vector3.Distance(At(sa, la), At(sb, lb));
            _pairs[_pairCount++] = new Pair { A = sa, LocalA = la, B = sb, LocalB = lb, Min = MathF.Min(min * _scale, animated * 0.92f) };
        }
        for (int side = 0; side < 2; side++)
        {
            Add(8 + side, _b[8 + side].Tail, 3, Vector3.Zero, .16f);   // wrist vs chest
            Add(8 + side, _b[8 + side].Tail, 5, Vector3.Zero, .13f);   // wrist vs head
            Add(8 + side, _b[8 + side].Head, 3, Vector3.Zero, .14f);   // elbow vs chest
            Add(8 + side, _b[8 + side].Tail, 1, Vector3.Zero, .14f);   // wrist vs waist
            Add(10 + side, _b[10 + side].Tail, 0, Vector3.Zero, .13f); // hand vs pelvis
        }
        Add(8, _b[8].Tail, 9, _b[9].Tail, .07f);
        Add(8, _b[8].Head, 9, _b[9].Head, .10f);
        Add(12, Vector3.Zero, 13, Vector3.Zero, .13f);
        Add(14, _b[14].Head, 15, _b[15].Head, .11f);
        Add(14, _b[14].Tail, 15, _b[15].Tail, .09f);
        Add(16, _b[16].Tail, 17, _b[17].Tail, .06f);
    }

    // ---------------------------------------------------------------- muscles and struggling

    private void Muscles(RagdollAnimation a, float held, float limpScale, TentacleSuspensionSettings s)
    {
        float t = _time;
        float burst = MathF.Max(0f, MathF.Sin(t * 1.45f + 1.3f * MathF.Sin(t * 0.53f)));
        float fight = Math.Clamp(s.Struggle, 0f, 1f) * (0.3f + 0.7f * burst * burst * burst) * held;
        float Wave(float hz, float phase) => MathF.Sin(MathF.Tau * hz * t + phase);

        for (int c = 1; c < Segments; c++)
        {
            ref JointState j = ref _j[c];
            JointSpec spec = Specs[c];
            float limp = c <= 3 ? s.LimpTorso : c <= 5 ? s.LimpHead : c <= 11 ? s.LimpArms : c <= 15 ? s.LimpLegs : s.LimpFeet;
            limp = Math.Clamp(limp * limpScale, 0f, 1f);
            float tone = Math.Clamp(s.Muscle, 0f, 3f) * (1f + (0.08f - 1f) * limp) + fight * Math.Clamp(Influence[c], 0f, 1f) * 0.6f;
            j.Compliance = 1f / MathF.Max(0.01f, spec.K * tone * _scale);
            j.Torque = spec.Torque * tone * _scale;
            // Damping follows from stiffness and the pair's inertia (a fraction of critical), so light distal segments
            // settle instead of ringing; spec.Damp is only the floor for slack, tissue-like friction.
            float stiffness = 1f / j.Compliance, reduced = _b[ParentOf[c]].InvI + _b[c].InvI;
            j.Damp = MathF.Max(spec.Damp * (0.5f + MathF.Min(tone, 1f)), 2f * DampingRatio * MathF.Sqrt(stiffness * reduced));

            float side = (c & 1) == 0 ? 0f : MathF.PI; // left and right work in alternation
            Vector3 offset = c switch
            {
                <= 3 => new Vector3(.10f * Wave(.62f, .3f), .13f * Wave(.47f, 1.9f + c * .4f), .05f * Wave(.71f, 2.2f)),
                4 => new Vector3(.14f * Wave(.55f, 4f), .22f * Wave(.83f, .9f), .08f * Wave(.4f, 1f)),
                6 or 7 => new Vector3(.12f * Wave(.9f, side), 0f, .12f * Wave(.7f, 2f + side)),
                8 or 9 => new Vector3(.55f * MathF.Max(0f, Wave(.9f, side)), 0f, 0f),
                10 or 11 => new Vector3(.35f * Wave(1.4f, side), .1f * Wave(1.1f, side), 0f),
                12 or 13 => new Vector3(.45f * Wave(.8f, side), .1f * Wave(.6f, side), 0f),
                14 or 15 => new Vector3(-.65f * MathF.Max(0f, Wave(.8f, side + .9f)), 0f, 0f),
                16 or 17 => new Vector3(.30f * Wave(1.5f, side), 0f, 0f),
                _ => Vector3.Zero,
            };
            Quaternion animated = Quaternion.Conjugate(a.Frame[ParentOf[c]] * j.Neutral) * a.Frame[c];
            float effort = fight * Math.Clamp(Influence[c], 0f, 1f); // only what is actually being simulated struggles
            j.Target = Decompose(Quaternion.Normalize(FromVector(offset * effort) * animated));
        }
    }

    // ---------------------------------------------------------------- substep

    private void Integrate(float h, float gravity)
    {
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            b.Xp = b.X;
            b.Qp = b.Q;
            b.V.Y -= gravity * h;
            b.X += b.V * h;
            Rotate(ref b.Q, b.W * h);
        }
    }

    private void Angles(float h)
    {
        for (int c = 1; c < Segments; c++)
        {
            int p = ParentOf[c];
            ref JointState j = ref _j[c];
            Quaternion neutral = Quaternion.Normalize(_b[p].Q * j.Neutral);

            // Muscle: compliant, torque-limited pull toward the (animated or struggling) target. The error is measured in
            // joint coordinates, not as a quaternion shortest arc: with an arm overhead and the target at the side that arc
            // is near 180°, flips direction, and can trap the arm in a second, rolled-over rest state.
            Vector3 want = j.Target - Decompose(Quaternion.Conjugate(neutral) * _b[c].Q);
            want.Y = MathF.IEEERemainder(want.Y, MathF.Tau);
            Vector3 error = Vector3.Transform(new Vector3(want.X, 0f, want.Z), neutral) + Vector3.Transform(Vector3.UnitY, _b[c].Q) * want.Y;
            Angular(p, c, error, j.Compliance / (h * h), j.Torque * h * h);

            // Range of motion: stiff.
            neutral = Quaternion.Normalize(_b[p].Q * j.Neutral);
            Vector3 now = Decompose(Quaternion.Conjugate(neutral) * _b[c].Q);
            Vector3 clamped = now;
            clamped.Y = Math.Clamp(now.Y, j.Lo.Y, j.Hi.Y);
            if (j.Cone > 0f)
            {
                float swing = MathF.Sqrt(now.X * now.X + now.Z * now.Z);
                if (swing > j.Cone) { clamped.X *= j.Cone / swing; clamped.Z *= j.Cone / swing; }
            }
            else
            {
                clamped.X = Math.Clamp(now.X, j.Lo.X, j.Hi.X);
                clamped.Z = Math.Clamp(now.Z, j.Lo.Z, j.Hi.Z);
            }
            j.AtStop = clamped != now;
            if (!j.AtStop) continue;
            Vector3 fix = ToVector(neutral * Compose(clamped) * Quaternion.Conjugate(_b[c].Q));
            float angle = fix.Length();
            if (angle > 0.025f) fix *= 0.025f / angle; // never snap
            Angular(p, c, fix, StopCompliance / (h * h), float.MaxValue);
        }
    }

    /// <summary>
    /// Applies the per-segment influence: lighter-than-real resistance only where the body is meant to be simulated, kinematic
    /// where it is not, and the animation's frame-to-frame motion carried into everything in between (so only deviations from
    /// the animation are simulated and nothing lags behind a walk cycle).
    /// </summary>
    private void ApplyInfluence(RagdollAnimation a)
    {
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float f = Math.Clamp(Influence[i], 0f, 1f), follow = 1f - f;
            Vector3 com = a.Joint[i] - Vector3.Transform(b.Head, a.Frame[i]);
            Vector3 previousCom = _animCom[i];
            Quaternion previousFrame = _animFrame[i];
            _animCom[i] = com;
            _animFrame[i] = a.Frame[i];
            b.Kinematic = f < 0.001f;
            float resist = b.Kinematic ? 0f : 0.1f + 0.9f * f; // low influence = heavy and slow to push around
            b.InvM = b.BaseInvM * resist;
            b.InvI = b.BaseInvI * resist;
            if (_hasPrevious && follow > 0f)
            {
                b.X += (com - previousCom) * follow;
                Quaternion turn = Quaternion.Normalize(a.Frame[i] * Quaternion.Conjugate(previousFrame));
                b.Q = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, turn, follow) * b.Q);
            }
            if (b.Kinematic) { b.X = com; b.Q = a.Frame[i]; b.V = b.W = Vector3.Zero; }
        }
        _hasPrevious = true;
    }

    /// <summary>Pulls segments with influence below 1 back toward the animated pose, in world space.</summary>
    private void Track(float h, TentacleSuspensionSettings s)
    {
        float inverse = 1f / (h * h), stiffness = MathF.Max(1f, s.Tracking);
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float follow = 1f - Math.Clamp(Influence[i], 0f, 1f);
            if (b.Kinematic || follow < 0.001f) continue;
            float k = follow * follow;
            Correct(i, Vector3.Zero, -1, default, _animCom[i], inverse / (stiffness * Mass[i] * k), 0.05f * _scale);
            Angular(-1, i, ToVector(_animFrame[i] * Quaternion.Conjugate(b.Q)), inverse / (stiffness * Mass[i] * Inertia(i) * k), float.MaxValue);
        }
    }

    private float Inertia(int i) => 1f / (_b[i].BaseInvI * Mass[i]); // per unit mass

    private void Joints(float h, bool reverse)
    {
        for (int k = 1; k < Segments; k++)
        {
            int c = reverse ? Segments - k : k, p = ParentOf[c];
            if (c is 6 or 7)
            {
                // Shoulder girdle: elastic, and never further than a shrug.
                float gap = Vector3.Distance(Point(p, _j[c].OnParent), Point(c, _b[c].Head)), slack = 0.03f * _scale;
                if (gap > slack) Correct(p, _j[c].OnParent, c, _b[c].Head, default, 0f, gap - slack);
                Correct(p, _j[c].OnParent, c, _b[c].Head, default, 0.0003f / (h * h), 1f);
            }
            else Correct(p, _j[c].OnParent, c, _b[c].Head, default, 0f, 1f);
        }
    }

    private void Collide()
    {
        for (int i = 0; i < _pairCount; i++)
        {
            ref Pair pair = ref _pairs[i];
            Vector3 pa = Point(pair.A, pair.LocalA), pb = Point(pair.B, pair.LocalB);
            Vector3 d = pa - pb;
            float length = d.Length();
            if (length >= pair.Min || length < 1e-5f) continue;
            Vector3 apart = d / length * MathF.Min(pair.Min - length, 0.004f);
            Correct(pair.A, pair.LocalA, -1, default, pa + apart * 0.5f, 0f, 1f);
            Correct(pair.B, pair.LocalB, -1, default, pb - apart * 0.5f, 0f, 1f);
        }
    }

    private void Floor(float floorY, float friction)
    {
        for (int i = 0; i < _contacts.Length; i++)
        {
            ref Contact c = ref _contacts[i];
            Vector3 p = Point(c.Seg, c.Local);
            float depth = floorY + c.MinY - p.Y;
            c.Hit = depth > 0f;
            if (!c.Hit) continue;
            Vector3 before = _b[c.Seg].Xp + Vector3.Transform(c.Local, _b[c.Seg].Qp);
            Vector3 slide = new(p.X - before.X, 0f, p.Z - before.Z);
            Correct(c.Seg, c.Local, -1, default, p + new Vector3(0f, depth, 0f) - slide * Math.Clamp(friction, 0f, 1f), 0f, 1f);
        }
    }

    private void Velocities(float h, TentacleSuspensionSettings s)
    {
        float torso = MathF.Exp(-s.DampTorso * h), limbs = MathF.Exp(-s.DampLimbs * h);
        float maxSpeed = 10f * _scale;
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float follow = 1f - Math.Clamp(Influence[i], 0f, 1f);
            float drag = (i <= 5 ? torso : limbs) * MathF.Exp(-TrackDamping * follow * follow * h);
            b.V = Limit((b.X - b.Xp) / h * drag, maxSpeed);
            b.W = Limit(ToVector(b.Q * Quaternion.Conjugate(b.Qp)) / h * drag, MaxSpin);
        }
        // Contacts are inelastic.
        foreach (Contact c in _contacts)
            if (c.Hit && _b[c.Seg].V.Y > 0.5f) _b[c.Seg].V.Y = 0.5f;
        // Joint friction: removes relative spin, which is what makes a body read as flesh instead of a chain.
        for (int c = 1; c < Segments; c++)
        {
            ref Body child = ref _b[c];
            ref Body parent = ref _b[ParentOf[c]];
            float total = child.InvI + parent.InvI;
            if (total <= 0f) continue; // both kinematic: nothing to damp, and 0/0 would poison every velocity
            Vector3 relative = (child.W - parent.W) * MathF.Min(1f, (_j[c].Damp + (_j[c].AtStop ? StopFriction : 0f)) * h);
            float share = child.InvI / total;
            child.W -= relative * share;
            parent.W += relative * (1f - share);
        }
    }

    // ---------------------------------------------------------------- primitives

    private Vector3 Point(int seg, Vector3 local) => _b[seg].X + Vector3.Transform(local, _b[seg].Q);

    /// <summary>XPBD point constraint: body a's point toward body b's point (or a world point when b is -1).</summary>
    private float Correct(int a, Vector3 localA, int b, Vector3 localB, Vector3 world, float compliance, float maxError)
    {
        ref Body first = ref _b[a];
        Vector3 ra = Vector3.Transform(localA, first.Q), rb = default, target = world;
        if (b >= 0) { rb = Vector3.Transform(localB, _b[b].Q); target = _b[b].X + rb; }
        Vector3 d = target - (first.X + ra);
        float error = d.Length();
        if (error < 1e-7f) return 0f;
        Vector3 n = d / error;
        float weight = first.InvM + Vector3.Cross(ra, n).LengthSquared() * first.InvI;
        if (b >= 0) weight += _b[b].InvM + Vector3.Cross(rb, n).LengthSquared() * _b[b].InvI;
        if (weight + compliance < 1e-12f) return 0f;
        float lambda = MathF.Min(error, maxError) / (weight + compliance);
        Vector3 impulse = n * lambda;
        first.X += impulse * first.InvM;
        Rotate(ref first.Q, Vector3.Cross(ra, impulse) * first.InvI);
        if (b >= 0)
        {
            ref Body second = ref _b[b];
            second.X -= impulse * second.InvM;
            Rotate(ref second.Q, -Vector3.Cross(rb, impulse) * second.InvI);
        }
        return lambda;
    }

    private void Angular(int parent, int child, Vector3 error, float compliance, float maxLambda)
    {
        float angle = error.Length();
        if (angle < 1e-6f) return;
        float wp = parent >= 0 ? _b[parent].InvI : 0f, wc = _b[child].InvI;
        if (wp + wc + compliance < 1e-9f) return;
        Vector3 impulse = error / angle * MathF.Min(angle / (wp + wc + compliance), maxLambda);
        Rotate(ref _b[child].Q, impulse * wc);
        if (parent >= 0) Rotate(ref _b[parent].Q, -impulse * wp);
    }

    private static void Rotate(ref Quaternion q, Vector3 delta)
    {
        Quaternion d = new Quaternion(delta.X * 0.5f, delta.Y * 0.5f, delta.Z * 0.5f, 0f) * q;
        q = Quaternion.Normalize(new Quaternion(q.X + d.X, q.Y + d.Y, q.Z + d.Z, q.W + d.W));
    }

    private static Vector3 ToVector(Quaternion q)
    {
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var v = new Vector3(q.X, q.Y, q.Z);
        float sin = v.Length();
        return sin < 1e-6f ? v * 2f : v * (2f * MathF.Atan2(sin, q.W) / sin);
    }

    private static Quaternion FromVector(Vector3 v)
    {
        float angle = v.Length();
        return angle < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(v / angle, angle);
    }

    /// <summary>Swing/twist about the bone axis: (flex about X, twist about Y, side about Z) in radians.</summary>
    internal static Vector3 Decompose(Quaternion q)
    {
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float n = MathF.Sqrt(q.Y * q.Y + q.W * q.W);
        Quaternion twist = n < 1e-6f ? Quaternion.Identity : new Quaternion(0f, q.Y / n, 0f, q.W / n);
        Vector3 swing = ToVector(q * Quaternion.Conjugate(twist));
        return new Vector3(swing.X, 2f * MathF.Atan2(twist.Y, twist.W), swing.Z);
    }

    private static Quaternion Compose(Vector3 v)
        => FromVector(new Vector3(v.X, 0f, v.Z)) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, v.Y);

    private static Vector3 Limit(Vector3 v, float max)
    {
        float l2 = v.LengthSquared();
        return l2 > max * max ? v * (max / MathF.Sqrt(l2)) : v;
    }
}
