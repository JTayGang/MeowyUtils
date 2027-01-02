namespace RealDebuffs.Effects.Framework.Anatomy;

/// Tunables. Limpness: 0 = muscles hold the animated pose, 1 = nearly dead weight.
public sealed class TentacleSuspensionSettings
{
    public TentacleSuspensionSettings Clone() => (TentacleSuspensionSettings)MemberwiseClone();

    public readonly float Gravity = 9.8f;
    /// Global muscle strength multiplier.
    public float Muscle = 1f;
    /// 0..1 how hard the body fights the hold.
    public float Struggle = 0.3f;
    /// 0..1 it is trying to get free: no pauses between the bouts, and wider.
    public float Effort;
    /// 0..1: a body nothing holds, thrown about by spasms, now in one limb and now in another.
    public float Twitch;
    /// 0..1: how far limp ankles are braced while the feet come down, so the feet do not slap.
    public float Landing;
    /// Grips move through the frame instead of all at once at its start, so that they do not ring through the body they hold. Not for a body pinned down.
    public bool Travel = true;
    /// How much of it the arms take part in: bound behind the back they have nowhere to go, and would work themselves over the shoulder.
    public float ArmsStruggle = 1f;
    /// The same for the back, and for the neck and head.
    public float TrunkStruggle = 1f, HeadStruggle = 1f;
    public bool Grounded;               // someone dragged to the ground, by hands that go where they go: knees and elbows are firm, or they would give the wrong way, and the elbows are led to where one would hold them
    public float LimpTorso = 0.55f, LimpArms = 0.85f;
    public readonly float LimpHead = 0.25f, LimpLegs = 0.85f, LimpFeet = 0.8f;
    /// Air drag per second. Higher settles swings faster.
    public float DampTorso = 1.2f, DampLimbs = 1.6f;
    /// Simulation rate; substeps per frame follow from the frame time, so behaviour does not depend on fps.
    public readonly int SubstepHz = 960;
    public readonly float FloorFriction = 0.7f;
    /// How much the clavicles follow the arms (scapulohumeral rhythm). 1 = anatomical, 0 = the girdle only shrugs.
    public float Girdle = 1f;
    /// How much of the upper arm's change the shoulder skin helper (n_hkata) takes over the clavicle: 0.5 = half way, 1 = rigid with the arm.
    public readonly float ShoulderHelper = 1f;
    /// Share of the knee bend done at the knee bone (j_asi_b); the calf bone below it does the rest.
    public float KneeBoneShare = 0.45f;
    /// How tightly a segment with influence below 1 follows the animation (natural frequency squared, 1/s²).
    public readonly float Tracking = 1500f;
}

/// A grip on one joint, in world space. Wrists and ankles are what tentacles use; pelvis/chest work too.
public struct SuspensionHold
{
    public bool Active;
    public BodyJoint Joint;
    public Vector3 Anchor;
    /// 0..1 grip establishment (1 = rigid).
    public float Grip;
    /// Bound to the character's own back instead of the world: the joint is tied to a point on the small of the back, so the grip carries no weight and the body can hang however the other holds let it (Anchor is then only where the design put it).
    public bool TiedToBack;
    /// For a tie: sideways offset (+ is the character's left) and height above the pelvis along the spine, in metres, and how far behind the spine the point sits.
    public Vector3 TieOffset;
    /// Tied to the back as the body hangs, and not as its animation stands.
    public bool TieHangs;
}

/// One animated frame as the solver sees it; segment i starts at joint (BodyJoint)i. Positions are relative to Origin (the feet): far from the map origin, float positions quantise to microns and become velocity noise at a 1/1000 s substep, so the solver never works in raw world space.
public sealed class RagdollAnimation
{
    /// World position of the character; every position in this object and in the solver is relative to it.
    public Vector3 Origin;
    public Vector3 World(BodyJoint joint) => Joint[(int)joint] + Origin;
    /// Each upper arm (left, right) held straight out to its side with the roll it was modelled with, in the chest segment's frame.
    public readonly Quaternion[] ArmSide = new Quaternion[2];
    /// Inner end of each clavicle (left, right), relative to Origin.
    public readonly Vector3[] Clavicle = new Vector3[2];
    public readonly Vector3[] Joint = new Vector3[TentacleJoints.Count];
    /// Anatomical frame of each segment: Y along the bone, Z toward its front.
    public readonly Quaternion[] Frame = new Quaternion[TentacleRagdoll.Segments];
    /// Frame of segment i's parent at anatomical neutral, relative to the parent segment (from the bind pose).
    public readonly Quaternion[] Neutral = new Quaternion[TentacleRagdoll.Segments];
}

/// Articulated rigid-body model of the character: 18 oriented segments, XPBD with small substeps, anatomical swing/twist limits and torque-limited muscles pulling toward the animated pose. Pure math, Y up, no allocation per step; results are relative to the animation's origin.
public sealed class TentacleRagdoll
{
    public const int Segments = 18;

    internal static readonly int[] ParentOf = { -1, 0, 1, 2, 3, 4, 3, 3, 6, 7, 8, 9, 0, 0, 12, 13, 14, 15 };
    static readonly float[] Mass = { 9, 6, 6, 10, 2, 4.5f, 2.5f, 2.5f, 2, 2, 0.8f, 0.8f, 7, 7, 4, 4, 1.3f, 1.3f };
    static readonly float[] Girth = { .11f, .10f, .10f, .11f, .05f, .10f, .045f, .045f, .035f, .035f, .025f, .025f, .07f, .07f, .045f, .045f, .028f, .028f };

    readonly record struct JointSpec(float K, float Torque, float Damp, float FlexLo, float FlexHi, float SideLo, float SideHi,
        float TwistLo, float TwistHi, float Cone = 0f);

    static readonly JointSpec Spine = new(220, 160, 12, -12, 25, -14, 14, -14, 14);
    static readonly JointSpec Shoulder = new(60, 45, 5, 0, 0, 0, 0, -120, 120, 140);
    static readonly JointSpec Elbow = new(40, 35, 6, 0, 145, -3, 3, -75, 75);
    static readonly JointSpec Wrist = new(7, 6, 10, -60, 60, -25, 25, -15, 15);
    static readonly JointSpec Hip = new(150, 110, 6, -22, 110, -18, 55, -35, 35);
    static readonly JointSpec Knee = new(90, 70, 6, -145, 0, -3, 3, -8, 8);
    static readonly JointSpec Ankle = new(45, 30, 12, -45, 22, -10, 10, -14, 14);
    static readonly JointSpec[] Specs =
    {
        default, Spine, Spine, Spine, new(50, 30, 14, -28, 32, -22, 22, -32, 32), new(25, 14, 14, -22, 22, -14, 14, -28, 28),
        Shoulder, Shoulder, Elbow, Elbow, Wrist, Wrist, Hip, Hip, Knee, Knee, Ankle, Ankle,
    };

    /// Joint stops give a little (rad per N·m) and rub, so impossible grips settle instead of buzzing.
    /// Knees and elbows give far less: a grip that comes nearer to a straight leg would otherwise buckle it sideways or the wrong way.
    const float StopCompliance = 1f / 4000f, HingeCompliance = 1f / 20000f, StopFriction = 25f, DampingRatio = 0.7f, MaxSpin = 14f, TrackDamping = 60f;

    struct Body
    {
        public Vector3 X, Xp, V, W;
        public Quaternion Q, Qp;
        public float InvM, InvI;
        public float BaseInvM, BaseInvI; // before influence scaling
        public bool Kinematic;
        public Vector3 Head, Tail; // local offsets of the two segment ends from the centre of mass
    }

    struct JointState
    {
        public Vector3 OnParent;
        public Quaternion Neutral;
        public Vector3 Target; // (flex, twist, side) the muscle pulls toward
        public Vector3 Lo, Hi; // (flex, twist, side) radians
        public float Compliance, Torque, Damp, Cone;
        public bool AtStop;
    }

    struct Contact { public int Seg; public Vector3 Local; public float MinY; public bool Hit; }
    struct Pair { public int A, B; public Vector3 LocalA, LocalB; public float Min, CullSquared; }
    struct Pin { public Vector3 From, TieFrom; public int Seg; public Vector3 Local, Anchor; public float Compliance; public int Joint; public int TieSeg; public Vector3 TieLocal; }
    /// What keeps the two arms on their own sides while both wrists are gripped; see PrepareArmGuard.
    struct ArmGuard
    {
        public bool Active, Tied;
        public float ElbowGap, WristGap, ForearmGap; // metres; the first two are signed, left minus right along the chest's left
        public float Outward;                        // +1 or -1: which way the chest frame's X points relative to the character's left
        public Vector3 PoleL, PoleR;                 // where tied elbows like to rest, in the chest segment's frame
        public float PoleCompliance;
    }
    ArmGuard _arms;
    float _tiedBlend; // eases the guard between "arms bound" and "arms free to the sides", so neither switches in one frame

    readonly Body[] _b = new Body[Segments];
    readonly JointState[] _j = new JointState[Segments];
    readonly Contact[] _contacts = new Contact[22];
    readonly Pair[] _pairs = new Pair[24];
    readonly Pin[] _pins = new Pin[TentacleHoldController.HoldCount + HeldBodyInputs.MaxPins];
    readonly Vector3[] _tieBack = new Vector3[TentacleJoints.Count];   // the small of the back as it hangs, for each of them, eased
    readonly Vector3[] _tieCarrot = new Vector3[TentacleJoints.Count];   // where each tied wrist is being held on the lumbar segment, still on its way to the back
    readonly bool[] _tieHas = new bool[TentacleJoints.Count];
    readonly bool[] _tieRoundabout = new bool[TentacleJoints.Count];   // this wrist is coming from too high or too far forward to go straight
    const float TieSpeed = 1.0f;   // metres per second at body scale 1
    // A pin on the torso rather than a limb end starts where the body is and travels to its anchor, like a tie.
    readonly Vector3[] _bodyCarrot = new Vector3[TentacleJoints.Count];
    readonly bool[] _bodyHas = new bool[TentacleJoints.Count];
    const float SupportSpeed = 1.6f, SupportCompliance = 1f / 9000f; // m/N: a few centimetres of sag under a whole body
    readonly float[] _load = new float[TentacleJoints.Count];
    int _pairCount, _pinCount;
    // Shoulder girdle, per side: how far the clavicle has rotated from the animation (elevation, protraction), its pivot in
    // the chest's frame, and where that puts the shoulder socket.
    readonly Vector2[] _girdle = new Vector2[2];
    readonly Vector3[] _pivot = new Vector3[2], _socket = new Vector3[2];
    bool _initialized;
    float _time, _scale = 1f;
    Vector3 _lastOrigin;
    // The animated pose of this frame and (until ApplyInfluence runs) of the previous one.
    readonly Vector3[] _animCom = new Vector3[Segments];
    readonly Quaternion[] _animFrame = new Quaternion[Segments];
    bool _hasPrevious;

    /// Per-segment simulated share: 0 follows the animation (kinematic), 1 is free dynamics; between, the animation's motion is carried in and a world-space spring pulls back to the pose, so one held limb can be pulled while the rest keeps animating. Set by the caller each frame.
    public readonly float[] Influence = CreateOnes();
    /// What the muscles hold beyond the animation's own pose, each segment against its parent: (flex, twist, side) radians. All zero leaves it to the animation.
    public readonly Vector3[] Carriage = new Vector3[Segments];
    static float[] CreateOnes() { var a = new float[Segments]; Array.Fill(a, 1f); return a; }

    public bool Initialized => _initialized;
    /// Times the solver produced a non-finite value and fell back to the animation (should stay 0).
    public int Resets { get; private set; }
    public int LastResetSegment { get; private set; } = -1;
    /// Body weights carried by each held joint (smoothed).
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

    /// How far a shoulder (segment 6 or 7) has moved from its rest place on the chest.
    public Vector3 Shrug(int segment) => Point(segment, _b[segment].Head) - Point(ParentOf[segment], _j[segment].OnParent);

    /// The clavicle's rotation from the animation, in the chest segment's frame (segment 6 = left, 7 = right).
    public Quaternion GirdleTurn(int segment) => TentacleShoulderGirdle.Rotation(_girdle[segment - 6], segment == 6 ? 1f : -1f);

    /// The part of Shrug that the clavicle's rotation accounts for.
    public Vector3 GirdleShift(int segment) => Point(3, _socket[segment - 6]) - Point(3, _j[segment].OnParent);

    /// Elevation and protraction the clavicle has gained over the animation, radians.
    public Vector2 GirdlePose(int segment) => _girdle[segment - 6];

    /// Largest gap at any joint, in world units (diagnostic; the shoulder is excluded because it may shrug).
    public float MaxJointGap()
    {
        float worst = 0f;
        for (int c = 1; c < Segments; c++)
            if (c is not (6 or 7))
                worst = Max(worst, Vector3.Distance(Point(ParentOf[c], _j[c].OnParent), Point(c, _b[c].Head)));
        return worst;
    }

    /// Advances the body. holds anchors and floorY are world values.
    /// Adds a velocity at a joint: most of it to the segment that joint begins (or ends), half as much to the one above it,
    /// so a shove spreads through the body instead of spiking one bone. Ignored until the solver has a pose.
    public void Nudge(BodyJoint joint, Vector3 velocity)
    {
        if (!Initialized) return;
        int j = (int)joint;
        int seg = j is 8 or 9 or 10 or 11 or 14 or 15 or >= 16 ? j - 2 : j;
        if ((uint)seg >= (uint)Segments) return;
        _b[seg].V += velocity;
        if (ParentOf[seg] >= 0) _b[ParentOf[seg]].V += velocity * 0.5f;
    }

    public void Step(float dt, RagdollAnimation anim, ReadOnlySpan<SuspensionHold> holds, float floorY, float limpScale,
        TentacleSuspensionSettings s)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        limpScale = Saturate(limpScale);
        if (_initialized && Vector3.DistanceSquared(anim.Origin, _lastOrigin) > 4f) _initialized = false; // teleport
        _lastOrigin = anim.Origin;
        floorY -= anim.Origin.Y;
        _scale = Math.Clamp(Vector3.Distance(anim.Joint[6], anim.Joint[7]) / 0.38f, 0.3f, 3f);

        Measure(anim);
        if (!_initialized) Reset(anim);
        ApplyInfluence(anim);
        if (dt <= 1e-5f) return;

        int substeps = Math.Clamp((int)Ceiling(dt * Math.Clamp(s.SubstepHz, 240, 2400)), 2, 48);
        float h = dt / substeps;
        // what is left of the frame after the journey is for the joints to settle in
        int journey = Math.Max(1, (int)(substeps * Journey));
        Spread(journey);
        float held = Prepare(anim, holds, floorY, limpScale, s, dt);
        Span<float> force = stackalloc float[_pins.Length];
        force.Clear();

        for (int step = 0; step < substeps; step++)
        {
            _time += h;
            for (int i = 0; i < Segments && step < journey; i++)
                if (_carried[i]) { _b[i].X += _carry[i]; _b[i].Q = Quaternion.Normalize(_carryTurn[i] * _b[i].Q); }
            if (step % 4 == 0)
            {
                Muscles(anim, held, limpScale, s);
                Girdle(anim, h * 4f, s);
            }
            Integrate(h, s.Gravity * limpScale);
            Angles(h, s.Grounded);
            ArmTwist(h, anim);
            ArmRange(h);
            Track(h, s, Min(1f, (step + 1f) / journey));
            Collide();
            GuardArms(h);
            if (s.Grounded) PointElbows(h);
            for (int pass = 0; pass < 2; pass++)
            {
                Joints(h, pass == 1);
                float moved = s.Travel ? Min(1f, (step + 1f) / journey) : 1f;
                for (int p = 0; p < _pinCount; p++)
                {
                    ref Pin pin = ref _pins[p];
                    if (pin.TieSeg >= 0)
                    {
                        Correct(pin.Seg, pin.Local, pin.TieSeg, Vector3.Lerp(pin.TieFrom, pin.TieLocal, moved), default, pin.Compliance / (h * h), 0.05f * _scale);
                        continue;   // a tie holds the limb to the body: it supports nothing
                    }
                    float lambda = Correct(pin.Seg, pin.Local, -1, default, Vector3.Lerp(pin.From, pin.Anchor, moved), pin.Compliance / (h * h), 0.05f * _scale);
                    force[p] += lambda / (h * h) / substeps;
                }
            }
            Floor(floorY, s.FloorFriction);
            Velocities(h, s);
        }

        float weight = 0f;
        foreach (float m in Mass) weight += m;
        weight *= Max(1f, s.Gravity);
        Span<float> target = stackalloc float[TentacleJoints.Count];
        target.Clear();
        for (int p = 0; p < _pinCount; p++) target[_pins[p].Joint] = force[p] / weight;
        for (int i = 0; i < _load.Length; i++) _load[i] += (target[i] - _load[i]) * Saturate(dt * 6f);

        for (int i = 0; i < Segments; i++)
            if (!TentaclePoseMath.IsFinite(_b[i].X) || !TentaclePoseMath.IsFinite(_b[i].Q)) { Resets++; LastResetSegment = i; Reset(anim); return; }
    }

    // ---------------------------------------------------------------- setup

    /// Segment geometry and inertia from the animated pose, so any race, height or skeleton fits.
    void Measure(RagdollAnimation a)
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
            b.BaseInvI = 1f / (Mass[i] * Max(gyration * gyration, length * length / 12f + r * r * 0.5f));
        }
        for (int c = 1; c < Segments; c++)
        {
            int p = ParentOf[c];
            Vector3 parentCom = p == 0 ? a.Joint[0] : a.Joint[p] - Vector3.Transform(_b[p].Head, a.Frame[p]);
            _j[c].OnParent = Vector3.Transform(a.Joint[c] - parentCom, Quaternion.Conjugate(a.Frame[p]));
        }
        Vector3 chest = a.Joint[3] - Vector3.Transform(_b[3].Head, a.Frame[3]);
        for (int side = 0; side < 2; side++)
        {
            _pivot[side] = Vector3.Transform(a.Clavicle[side] - chest, Quaternion.Conjugate(a.Frame[3]));
            PlaceSocket(side);
        }
    }

    Vector3 AnimatedCentre(RagdollAnimation a, int i) => a.Joint[i] - Vector3.Transform(_b[i].Head, a.Frame[i]);

    void Reset(RagdollAnimation a)
    {
        Array.Clear(_tieHas);
        Array.Clear(_bodyHas);
        Array.Clear(_pinHad);
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            b.X = b.Xp = AnimatedCentre(a, i);
            b.Q = b.Qp = a.Frame[i];
            b.V = b.W = Vector3.Zero;
        }
        Array.Clear(_load);
        _tiedBlend = 0f;
        Array.Clear(_girdle);
        PlaceSocket(0);
        PlaceSocket(1);
        _hasPrevious = false;
        _initialized = true;
    }

    // Where each joint's grip was last frame. Grips travel from there over the substeps: moved all at once, every frame would begin with a jerk that rings through the shoulders.
    readonly Vector3[] _pinWas = new Vector3[TentacleJoints.Count], _tieWas = new Vector3[TentacleJoints.Count];
    readonly bool[] _pinHad = new bool[TentacleJoints.Count], _tieHad = new bool[TentacleJoints.Count];
    // What the animation moved each segment by this frame, spread over the substeps in the same way so that limb and grip arrive together.
    readonly Vector3[] _carry = new Vector3[Segments];
    readonly Quaternion[] _carryTurn = new Quaternion[Segments];
    readonly bool[] _carried = new bool[Segments];
    readonly Vector3[] _animComWas = new Vector3[Segments];
    readonly Quaternion[] _animFrameWas = new Quaternion[Segments];
    const float Journey = 0.75f, FarthestJourney = 0.04f;

    float Prepare(RagdollAnimation a, ReadOnlySpan<SuspensionHold> holds, float floorY, float limpScale, TentacleSuspensionSettings s, float dt)
    {
        _pinCount = 0;
        Span<bool> tiedNow = stackalloc bool[TentacleJoints.Count], bodyNow = stackalloc bool[TentacleJoints.Count], pinnedNow = stackalloc bool[TentacleJoints.Count];
        float held = 0f;
        foreach (SuspensionHold hold in holds)
        {
            int j = (int)hold.Joint;
            if (!hold.Active || (uint)j >= TentacleJoints.Count || !TentaclePoseMath.IsFinite(hold.Anchor) || _pinCount >= _pins.Length) continue;
            float grip = Saturate(hold.Grip);
            if (grip <= 0.001f) continue;
            held = Max(held, grip);
            bool onTail = j is 8 or 9 or 10 or 11 or 14 or 15 or >= 16;
            int seg = onTail ? j - 2 : j;
            var pin = new Pin
            {
                Seg = seg, Local = onTail ? _b[seg].Tail : _b[seg].Head, Anchor = hold.Anchor - a.Origin, Joint = j,
                Compliance = (1f - grip) * (1f - grip) * 0.002f, TieSeg = -1,
            };
            if (!onTail)
            {
                if (!_bodyHas[j]) { _bodyCarrot[j] = Point(seg, pin.Local); _bodyHas[j] = true; }
                Vector3 toward = pin.Anchor - _bodyCarrot[j];
                float length = toward.Length(), limit = SupportSpeed * _scale * dt;
                _bodyCarrot[j] = length > limit && length > 1e-6f ? _bodyCarrot[j] + toward * (limit / length) : pin.Anchor;
                pin.Anchor = _bodyCarrot[j];
                pin.Compliance = Max(pin.Compliance, SupportCompliance); // it gives a little, like the coil it stands for
                bodyNow[j] = true;
            }
            if (hold.TiedToBack && TentaclePoseMath.IsFinite(hold.TieOffset))
            {
                // The tie starts at the wrist's own place on the lumbar segment and draws it to the back at a limited speed, so
                // binding the wrists never snaps an arm; a tie that has just been set up has no sudden pull.
                Vector3 target = BackPoint(a, hold.TieOffset);
                if (hold.TieHangs)
                {
                    // off the ground it hangs otherwise than the animation stands: a chest turned from the hips would have both hands off to a side. Gently, for the arms turn the trunk in their turn.
                    Vector3 hung = HungBackPoint(hold.TieOffset);
                    _tieBack[j] = _tieHas[j] ? Vector3.Lerp(_tieBack[j], hung, 1f - Exp(-dt / 0.15f)) : hung;
                    target = _tieBack[j];
                }
                if (!_tieHas[j])
                {
                    Vector3 wrist = _b[seg].X + Vector3.Transform(pin.Local, _b[seg].Q);
                    _tieCarrot[j] = Vector3.Transform(wrist - _b[1].X, Quaternion.Conjugate(_b[1].Q));
                    _tieHas[j] = true;
                    // A straight line from overhead (or from in front) to the small of the back runs through the shoulder
                    // and ribs, and the arm flips over on the way. Such a wrist goes out to the side first, then round.
                    _tieRoundabout[j] = _tieCarrot[j].Y > target.Y + 0.28f * _scale || _tieCarrot[j].Z > target.Z + 0.45f * _scale;
                }
                Vector3 goal = target;
                if (_tieRoundabout[j])
                {
                    float side = j == (int)BodyJoint.WristL ? 1f : -1f;
                    goal = new Vector3(target.X + side * 0.45f * _scale, target.Y + 0.08f * _scale, target.Z * 0.4f);
                    if (Vector3.Distance(goal, _tieCarrot[j]) < 0.08f * _scale) _tieRoundabout[j] = false;
                }
                Vector3 toward = goal - _tieCarrot[j];
                float length = toward.Length(), limit = TieSpeed * _scale * dt;
                _tieCarrot[j] = length > limit && length > 1e-6f ? _tieCarrot[j] + toward * (limit / length) : goal;
                Vector3 carrot = _tieCarrot[j];
                tiedNow[j] = true;
                pin.TieSeg = 1;
                pin.TieLocal = carrot;
            }
            bool tie = pin.TieSeg >= 0;
            // the last stretch of a long way only: a foot whipped along by a stride would tear at its knee
            Vector3 way = _pinHad[j] ? pin.Anchor - _pinWas[j] : default;
            pin.From = pin.Anchor - way * Min(1f, FarthestJourney * _scale / Max(way.Length(), 1e-5f));
            pin.TieFrom = tie && _pinHad[j] && _tieHad[j] ? _tieWas[j] : pin.TieLocal;
            _pinWas[j] = pin.Anchor; _tieWas[j] = pin.TieLocal; _tieHad[j] = tie;
            pinnedNow[j] = true;
            _pins[_pinCount++] = pin;
        }
        for (int j = 0; j < pinnedNow.Length; j++) _pinHad[j] = pinnedNow[j];
        for (int j = 0; j < tiedNow.Length; j++)
        {
            if (!tiedNow[j]) _tieHas[j] = false;   // a tie that was let go starts afresh next time
            if (!bodyNow[j]) _bodyHas[j] = false;
        }

        // Joint ranges: anatomical, widened to whatever the animation itself is doing.
        const float rad = PI / 180f;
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
            j.Cone = spec.Cone > 0f ? Max(spec.Cone * rad, Sqrt(now.X * now.X + now.Z * now.Z) + margin.X) : 0f;
        }

        for (int c = 6; c <= 7; c++)
            _backAnimated[c - 6] = Asin(Math.Clamp(-Vector3.Transform(Vector3.Transform(Vector3.UnitY, a.Frame[c]), Quaternion.Conjugate(a.Frame[3])).Z, -1f, 1f)) + 3f * rad;

        PrepareContacts(a, floorY);
        PreparePairs(a);
        PrepareArmGuard(a, dt);
        return held;
    }

    /// With both wrists gripped the elbows are still free to swivel about the shoulder-to-wrist lines, and nothing in the
    /// joint limits or the point-sphere pairs knows left from right: gravity can swing them past each other into an X, and
    /// the pairs then push them further across. This records the side-to-side gaps to hold, never tighter than the
    /// animation itself has them, and for arms tied behind the back a comfortable place for each elbow.
    void PrepareArmGuard(RagdollAnimation a, float dt)
    {
        _arms = default;
        float gripL = 0f, gripR = 0f;
        bool tiedL = false, tiedR = false;
        for (int p = 0; p < _pinCount; p++)
        {
            ref Pin pin = ref _pins[p];
            float grip = 1f - Sqrt(pin.Compliance / 0.002f);
            if (pin.Joint == (int)BodyJoint.WristL) { gripL = grip; tiedL = pin.TieSeg >= 0; }
            else if (pin.Joint == (int)BodyJoint.WristR) { gripR = grip; tiedR = pin.TieSeg >= 0; }
        }
        bool tied = tiedL && tiedR;
        float toward = tied ? 1f : 0f, most = dt / 0.6f;
        _tiedBlend += Math.Clamp(toward - _tiedBlend, -most, most);
        if (gripL <= 0f || gripR <= 0f) return; // one free arm may cross the body as it likes

        Vector3 chestX = Vector3.Transform(Vector3.UnitX, a.Frame[3]);
        float across = Vector3.Dot(a.Joint[(int)BodyJoint.ShoulderL] - a.Joint[(int)BodyJoint.ShoulderR], chestX);
        float sign = across < 0f ? -1f : 1f;
        Vector3 left = chestX * sign;
        float Animated(BodyJoint l, BodyJoint r) => Vector3.Dot(a.Joint[(int)l] - a.Joint[(int)r], left);

        float grip01 = Min(gripL, gripR);
        _arms.Active = true;
        _arms.Tied = _tiedBlend > 0.001f;
        _arms.Outward = sign;
        // Elbows of tied arms sit about as wide as the shoulders; pinned-out or overhead arms only must not pass each other.
        _arms.ElbowGap = Min(Lerp(0.10f, 0.26f, _tiedBlend) * _scale, Animated(BodyJoint.ElbowL, BodyJoint.ElbowR) - 0.01f);
        _arms.WristGap = Min(0.05f * _scale, Animated(BodyJoint.WristL, BodyJoint.WristR) - 0.01f);
        float forearms = TentacleBodyShape.Closest(a.Joint[(int)BodyJoint.ElbowL], a.Joint[(int)BodyJoint.WristL],
            a.Joint[(int)BodyJoint.ElbowR], a.Joint[(int)BodyJoint.WristR], out _, out _);
        _arms.ForearmGap = Min(0.065f * _scale, forearms * 0.9f);

        if (!_arms.Tied) return;
        Vector3 chest = AnimatedCentre(a, 3);
        Quaternion toChest = Quaternion.Conjugate(a.Frame[3]);
        Vector3 Pole(BodyJoint shoulder, BodyJoint elbow, float side)
        {
            float upper = Vector3.Distance(a.Joint[(int)shoulder], a.Joint[(int)elbow]);
            // Down the back, a little out to its own side and behind: where an elbow goes with the hand at the waist.
            Vector3 rest = Vector3.Normalize(new Vector3(side * sign * 0.22f, -0.82f, -0.52f));
            return Vector3.Transform(a.Joint[(int)shoulder] - chest, toChest) + rest * upper;
        }
        _arms.PoleL = Pole(BodyJoint.ShoulderL, BodyJoint.ElbowL, 1f);
        _arms.PoleR = Pole(BodyJoint.ShoulderR, BodyJoint.ElbowR, -1f);
        _arms.PoleCompliance = 1f / (260f * _scale * Max(0.05f, grip01 * _tiedBlend));
    }

    void GuardArms(float h)
    {
        if (!_arms.Active) return;
        if (_arms.Tied)
        {
            float soft = _arms.PoleCompliance / (h * h);
            Correct(8, _b[8].Head, 3, _arms.PoleL, default, soft, 0.1f * _scale);
            Correct(9, _b[9].Head, 3, _arms.PoleR, default, soft, 0.1f * _scale);
        }
        Vector3 left = Vector3.Transform(Vector3.UnitX, _b[3].Q) * _arms.Outward;
        KeepOrder(8, _b[8].Head, 9, _b[9].Head, left, _arms.ElbowGap);
        KeepOrder(8, _b[8].Tail, 9, _b[9].Tail, left, _arms.WristGap);

        // The forearms as capsules, so they cannot pass through one another between their ends.
        Vector3 a0 = Point(8, _b[8].Head), a1 = Point(8, _b[8].Tail), b0 = Point(9, _b[9].Head), b1 = Point(9, _b[9].Tail);
        float distance = TentacleBodyShape.Closest(a0, a1, b0, b1, out float t, out Vector3 q);
        if (distance >= _arms.ForearmGap) return;
        Vector3 along = b1 - b0;
        float u = Saturate(Vector3.Dot(q - b0, along) / Max(1e-8f, along.LengthSquared()));
        Vector3 pa = Vector3.Lerp(a0, a1, t), apart = distance > 1e-4f ? (pa - q) / distance : left;
        // Never through: if the two have met side-on the wrong way round, part them toward their own sides.
        if (Vector3.Dot(apart, left) < 0f) apart = TentaclePoseMath.NormalizeOr(apart - 2f * Vector3.Dot(apart, left) * left, left);
        float push = MathF.Min(_arms.ForearmGap - distance, 0.004f) * 0.5f;
        Vector3 localA = Vector3.Lerp(_b[8].Head, _b[8].Tail, t), localB = Vector3.Lerp(_b[9].Head, _b[9].Tail, u);
        Correct(8, localA, -1, default, pa + apart * push, 0f, 1f);
        Correct(9, localB, -1, default, q - apart * push, 0f, 1f);
    }

    /// Point a stays at least gap further along left than point b (gap may be negative). Unlike a distance pair this knows
    /// which side each belongs on, so arms that have already crossed are walked back instead of pushed further through.
    void KeepOrder(int a, Vector3 localA, int b, Vector3 localB, Vector3 left, float gap)
    {
        Vector3 pa = Point(a, localA), pb = Point(b, localB);
        float missing = gap - Vector3.Dot(pa - pb, left);
        if (missing <= 0f) return;
        Vector3 push = left * (MathF.Min(missing, 0.0015f) * 0.5f); // at most ~1.4 m/s: walked apart, never flung
        Correct(a, localA, -1, default, pa + push, 0f, 1f);
        Correct(b, localB, -1, default, pb - push, 0f, 1f);
    }

    /// The small of the back as a point in the lumbar segment's own frame: pelvis up the spine, across the hips, and behind the spine.
    Vector3 BackPoint(RagdollAnimation a, Vector3 offset)
    {
        // between the hips and the shoulders, one of which may be turned from the other
        Vector3 across = TentaclePoseMath.NormalizeOr(a.Joint[(int)BodyJoint.HipL] - a.Joint[(int)BodyJoint.HipR], Vector3.UnitX)
            + 1.5f * TentaclePoseMath.NormalizeOr(a.Joint[(int)BodyJoint.ShoulderL] - a.Joint[(int)BodyJoint.ShoulderR], Vector3.Zero);
        Vector3 up = a.Joint[(int)BodyJoint.Spine2] - a.Joint[(int)BodyJoint.Pelvis];
        up = up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitY;
        across = TentaclePoseMath.NormalizeOr(across - up * Vector3.Dot(across, up), Vector3.UnitX);
        Vector3 forward = Vector3.Cross(across, up);    // not where the feet point: one turned out would swing both hands round to a side
        Vector3 point = a.Joint[(int)BodyJoint.Pelvis] + up * offset.Y + across * offset.X - forward * offset.Z;
        return Vector3.Transform(point - AnimatedCentre(a, 1), Quaternion.Conjugate(a.Frame[1]));
    }

    /// The same by how the body itself hangs just now: on the line from between the shoulders to the pelvis, square behind the shoulders.
    Vector3 HungBackPoint(Vector3 offset)
    {
        Vector3 l = Point(6, _b[6].Head), r = Point(7, _b[7].Head), pelvis = Point(0, _b[0].Head);
        Vector3 up = TentaclePoseMath.NormalizeOr((l + r) * 0.5f - pelvis, Vector3.UnitY), across = l - r;
        across = TentaclePoseMath.NormalizeOr(across - up * Vector3.Dot(across, up), Vector3.UnitX);
        Vector3 point = pelvis + up * offset.Y + across * offset.X - Vector3.Cross(across, up) * offset.Z;
        return Vector3.Transform(point - _b[1].X, Quaternion.Conjugate(_b[1].Q));
    }

    void PrepareContacts(RagdollAnimation a, float floorY)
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

    void PreparePairs(RagdollAnimation a)
    {
        _pairCount = 0;
        Vector3 At(int seg, Vector3 local) => AnimatedCentre(a, seg) + Vector3.Transform(local, a.Frame[seg]);
        void Add(int sa, Vector3 la, int sb, Vector3 lb, float min)
        {
            // Never push apart further than the animation already has them.
            float animated = Vector3.Distance(At(sa, la), At(sb, lb));
            float minimum = MathF.Min(min * _scale, animated * 0.92f);
            _pairs[_pairCount++] = new Pair
            {
                A = sa, LocalA = la, B = sb, LocalB = lb, Min = minimum,
                CullSquared = minimum * minimum * 1.000002f,
            };
        }
        for (int side = 0; side < 2; side++)
        {
            Add(8 + side, _b[8 + side].Tail, 3, Vector3.Zero, .16f);   // wrist vs chest
            Add(8 + side, _b[8 + side].Tail, 5, Vector3.Zero, .13f);   // wrist vs head
            Add(8 + side, _b[8 + side].Head, 3, Vector3.Zero, .14f);   // elbow vs chest
            Add(8 + side, _b[8 + side].Tail, 1, Vector3.Zero, .14f);   // wrist vs waist
            Add(8 + side, _b[8 + side].Head, 5, Vector3.Zero, .13f);   // elbow vs head
            Add(8 + side, Vector3.Zero, 5, Vector3.Zero, .12f);        // middle of the forearm vs head
            Add(6 + side, Vector3.Zero, 5, Vector3.Zero, .12f);        // middle of the upper arm vs head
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

    /// 0..1: a jerk and its dying away, at odd moments, every group of muscles in its own time and sometimes twice running.
    static float Spasm(float t, int group)
    {
        float every = 0.62f + 0.11f * group, x = t / every + group * 0.37f, n = MathF.Floor(x), at = (x - n) * every;
        int seed = (int)n * 131 + group * 17;
        if (Hash01(seed) > 0.72f) return 0f;
        at -= Hash01(seed + 1) * (every - 0.42f);
        return at <= 0f ? 0f : HashRange(seed + 2, 0.5f, 1f) * Smooth(Saturate(at / 0.07f)) * (1f - Smooth(Saturate((at - 0.10f) / 0.30f)));
    }

    /// How the muscles of segment c strain when it fights, as a turn in its joint at full strength (radians): slow waves, each its own, the left and the right by turns.
    internal static Vector3 Strain(int c, float t)
    {
        float Wave(float hz, float phase) => Sin(Tau * hz * t + phase);
        float side = (c & 1) == 0 ? 0f : PI; // left and right work in alternation
        return c switch
        {
            <= 3 => new Vector3(.10f * Wave(.62f, .3f), .13f * Wave(.47f, 1.9f + c * .4f), .05f * Wave(.71f, 2.2f)),
            4 => new Vector3(.14f * Wave(.55f, 4f), .22f * Wave(.83f, .9f), .08f * Wave(.4f, 1f)),
            6 or 7 => new Vector3(.12f * Wave(.9f, side), 0f, .12f * Wave(.7f, 2f + side)),
            8 or 9 => new Vector3(.55f * Max(0f, Wave(.9f, side)), 0f, 0f),
            10 or 11 => new Vector3(.35f * Wave(1.4f, side), .1f * Wave(1.1f, side), 0f),
            12 or 13 => new Vector3(.45f * Wave(.8f, side), .1f * Wave(.6f, side), 0f),
            14 or 15 => new Vector3(-.65f * Max(0f, Wave(.8f, side + .9f)), 0f, 0f),
            16 or 17 => new Vector3(.30f * Wave(1.5f, side), 0f, 0f),
            _ => Vector3.Zero,
        };
    }

    void Muscles(RagdollAnimation a, float held, float limpScale, TentacleSuspensionSettings s)
    {
        float t = _time;
        float burst = Max(0f, Sin(t * 1.45f + 1.3f * Sin(t * 0.53f)));
        float fight = Saturate(s.Struggle) * (0.3f + 0.7f * burst * burst * burst) * held;
        fight += (Saturate(s.Struggle) * held * (1.15f + 0.45f * burst) - fight) * Saturate(s.Effort);
        float twitch = Saturate(s.Twitch);

        for (int c = 1; c < Segments; c++)
        {
            int parent = ParentOf[c];
            // With both ends kinematic, neither muscle torque nor joint friction can move either body.
            // Angles and Joints skip this same no-op pair below.
            if (_b[parent].Kinematic && _b[c].Kinematic) continue;

            ref JointState j = ref _j[c];
            JointSpec spec = Specs[c];
            float limp = c <= 3 ? s.LimpTorso : c <= 5 ? s.LimpHead : c <= 11 ? s.LimpArms : c <= 15 ? s.LimpLegs : s.LimpFeet;
            limp = Saturate(limp * limpScale);
            // lying there only the hips and the chest stir; head, arms and legs are limp and go where those take them
            float jerk = twitch > 0f && c <= 3 ? twitch * Spasm(t, c == 1 ? 0 : 1) * Saturate(Influence[c]) : 0f;
            float tone = Math.Clamp(s.Muscle, 0f, 3f) * (1f + (0.08f - 1f) * limp) + fight * Saturate(Influence[c]) * 0.6f + jerk * 1.7f + (c >= 16 ? 0.6f * s.Landing : 0f);
            j.Compliance = 1f / Max(0.01f, spec.K * tone * _scale);
            j.Torque = spec.Torque * tone * _scale;
            // Damping follows from stiffness and the pair's inertia (a fraction of critical), so light distal segments
            // settle instead of ringing; spec.Damp is only the floor for slack, tissue-like friction.
            float stiffness = 1f / j.Compliance, reduced = _b[ParentOf[c]].InvI + _b[c].InvI;
            j.Damp = Max(spec.Damp * (0.5f + MathF.Min(tone, 1f)), 2f * DampingRatio * Sqrt(stiffness * reduced));
            if (twitch > 0f && c is 8 or 9) j.Damp *= 1f + 5f * twitch;     // dead weight: not flicked about by the chest

            Vector3 offset = Strain(c, t);
            offset *= fight * Saturate(Influence[c]) * (c is >= 6 and <= 11 ? s.ArmsStruggle : c <= 3 ? s.TrunkStruggle : c <= 5 ? s.HeadStruggle : 1f); // only what is actually being simulated struggles
            if (jerk > 0f) offset += jerk * (c == 1 ? new Vector3(-.16f, .16f, .06f) : new Vector3(.12f, -.12f, -.04f));     // one rolls against the other
            Quaternion animated = Quaternion.Conjugate(a.Frame[ParentOf[c]] * j.Neutral) * a.Frame[c];
            j.Target = Decompose(Quaternion.Normalize(FromVector(offset) * animated));
            if (Carriage[c] != Vector3.Zero) j.Target = Vector3.Clamp(j.Target + Carriage[c] * Saturate(Influence[c]), j.Lo, j.Hi);
        }
    }

    // ---------------------------------------------------------------- shoulder girdle

    /// Moves each shoulder socket with its arm. Only the difference from what the animation's own arm would call for is applied, so an arm that plays its animation leaves the clavicle exactly as animated.
    void Girdle(RagdollAnimation a, float dt, TentacleSuspensionSettings s)
    {
        Quaternion chest = Quaternion.Conjugate(_b[3].Q), animatedChest = Quaternion.Conjugate(a.Frame[3]);
        float follow = 1f - Exp(-dt / 0.06f), amount = Math.Clamp(s.Girdle, 0f, 1.25f);
        for (int side = 0; side < 2; side++)
        {
            int c = 6 + side;
            Vector3 now = Vector3.Transform(Vector3.Transform(Vector3.UnitY, _b[c].Q), chest);
            Vector3 animated = Vector3.Transform(Vector3.Transform(Vector3.UnitY, a.Frame[c]), animatedChest);
            Vector2 wanted = (TentacleShoulderGirdle.PoseFor(now) - TentacleShoulderGirdle.PoseFor(animated)) * (amount * Saturate(Influence[c]));
            _girdle[side] += (wanted - _girdle[side]) * follow;
            PlaceSocket(side);
        }
    }

    void PlaceSocket(int side)
    {
        Quaternion turn = TentacleShoulderGirdle.Rotation(_girdle[side], side == 0 ? 1f : -1f);
        _socket[side] = _pivot[side] + Vector3.Transform(_j[6 + side].OnParent - _pivot[side], turn);
    }

    /// Keeps a raised upper arm rolled the way the mesh was modelled: the bind pose's arm, taken out to the side and then on to wherever it points, which is raising it sideways with the thumb leading. Left to the muscles alone an overhead arm settles half turned or more, and raised forward-and-up instead it ends fully half turned from the skin's point of view: the shoulder wrings itself thin.
    void ArmTwist(float h, RagdollAnimation a)
    {
        for (int c = 6; c <= 7; c++)
        {
            if (_b[c].Kinematic) continue;
            Vector3 outward = c == 6 ? Vector3.UnitX : -Vector3.UnitX;
            Quaternion actual = Quaternion.Normalize(Quaternion.Conjugate(_b[3].Q) * _b[c].Q);
            Vector3 along = Vector3.Transform(Vector3.UnitY, actual);
            // An arm doing what its animation does keeps the animated roll, and so does a low one (wrists tied behind the
            // back live there). Straight across the body the reference is undefined.
            Vector3 animated = Vector3.Transform(Vector3.Transform(Vector3.UnitY, a.Frame[c]), Quaternion.Conjugate(a.Frame[3]));
            float raised = TentaclePoseMath.SmoothStep(0.28f * PI, 0.5f * PI, Acos(Math.Clamp(-along.Y, -1f, 1f)))
                * TentaclePoseMath.SmoothStep(0.17f * PI, 0.4f * PI, Acos(Math.Clamp(Vector3.Dot(along, animated), -1f, 1f)))
                * TentaclePoseMath.SmoothStep(-0.95f, -0.7f, Vector3.Dot(along, outward)) * Saturate(Influence[c]);
            if (raised <= 0f) continue;
            Quaternion reference = TentaclePoseMath.Swing(outward, along, Vector3.UnitZ) * a.ArmSide[c - 6];

            // Compared as joint twist coordinates, not as the shortest way round: that keeps the correction inside the
            // shoulder's range, so an arm that is half a turn out unwinds the way it wound instead of stalling.
            ref readonly JointState j = ref _j[c];
            Quaternion neutral = Quaternion.Conjugate(j.Neutral);
            float wanted = Math.Clamp(Decompose(neutral * reference).Y, j.Lo.Y, j.Hi.Y);
            float twist = wanted - Decompose(neutral * actual).Y;
            Angular(3, c, Vector3.Transform(Vector3.UnitY, _b[c].Q) * twist, 1f / (40f * raised * _scale * h * h), 25f * _scale * h * h);
        }
    }

    /// Radians an upper arm goes back behind the chest: most when it hangs, less out to the side, least when raised. d: where it points, in the chest's frame with X to its own side.
    internal static float FarthestBack(Vector3 d)
    {
        float up = Atan2(d.Y, Max(0f, d.X)) / (0.5f * PI);
        return (up < 0f ? Lerp(32f, 56f, Smooth(-up)) : Lerp(32f, 26f, Smooth(up))) * (PI / 180f);
    }

    /// Keeps the upper arms from going farther round behind the back than a shoulder lets them, or than their animation has them.
    void ArmRange(float h)
    {
        for (int c = 6; c <= 7; c++)
        {
            if (_b[c].Kinematic) continue;
            float outward = c == 6 ? 1f : -1f;
            Vector3 along = Vector3.Transform(Vector3.Transform(Vector3.UnitY, _b[c].Q), Quaternion.Conjugate(_b[3].Q)), d = along with { X = along.X * outward };
            float over = Asin(Math.Clamp(-d.Z, -1f, 1f)) - Max(FarthestBack(d), _backAnimated[c - 6]);
            if (over <= 0f) continue;
            Vector3 axis = Vector3.Cross(along, Vector3.UnitZ);
            if (axis.LengthSquared() < 1e-4f) axis = Vector3.UnitX * -1f;     // straight back: down and forward again
            Angular(3, c, Vector3.Transform(Vector3.Normalize(axis), _b[3].Q) * Min(over, 0.025f), StopCompliance * 0.25f / (h * h), float.MaxValue);
        }
    }
    readonly float[] _backAnimated = new float[2];

    /// Where the elbow of an arm held by its wrist comes to: hands high, out to the side; hands level, down; hands low, out and behind. Chest frame, X to its own side.
    internal static Vector3 ElbowSide(Vector3 wrist)
    {
        Vector3 level = new(0.35f, -0.80f, -0.25f);
        return wrist.Y > 0f ? Vector3.Lerp(level, new Vector3(1f, 0.10f, -0.12f), Smooth(Saturate(wrist.Y / 0.8f))) : Vector3.Lerp(level, new Vector3(0.65f, 0f, -0.75f), Smooth(Saturate(-wrist.Y / 0.8f)));
    }

    /// An elbow is free to swivel about the line from shoulder to wrist, and limp it goes wherever it was last pushed. This leads it to where one would hold it.
    void PointElbows(float h)
    {
        for (int p = 0; p < _pinCount; p++)
        {
            ref Pin pin = ref _pins[p];
            if (pin.Joint is not ((int)BodyJoint.WristL or (int)BodyJoint.WristR) || pin.TieSeg >= 0) continue;
            int fore = pin.Seg, upper = fore - 2; float outward = fore == 8 ? 1f : -1f;
            Vector3 shoulder = Point(upper, _b[upper].Head), elbow = Point(fore, _b[fore].Head), wrist = Point(fore, _b[fore].Tail);
            Vector3 line = TentaclePoseMath.NormalizeOr(wrist - shoulder, -Vector3.UnitY), off = TentaclePoseMath.ProjectOnPlane(elbow - shoulder, line);
            Vector3 local = Vector3.Transform(line, Quaternion.Conjugate(_b[3].Q)); local.X *= outward;
            Vector3 side = ElbowSide(local); side.X *= outward;
            Vector3 to = TentaclePoseMath.ProjectOnPlane(Vector3.Transform(side, _b[3].Q), line);
            if (to.LengthSquared() < 0.01f) continue;
            float grip = Saturate(Influence[upper]), soft = 1f / (200f * _scale * Max(0.02f, grip * grip) * h * h);
            Correct(fore, _b[fore].Head, -1, default, elbow - off + Vector3.Normalize(to) * off.Length(), soft, 0.1f * _scale);
        }
    }

    // ---------------------------------------------------------------- substep

    void Integrate(float h, float gravity)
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

    void Angles(float h, bool firm)
    {
        for (int c = 1; c < Segments; c++)
        {
            int p = ParentOf[c];
            // Angular() has zero inverse inertia at both ends, so neither muscle nor stop projection can change pose.
            // AtStop is only consumed when relative inverse inertia is nonzero; it is refreshed before that can happen.
            if (_b[p].Kinematic && _b[c].Kinematic) continue;

            ref JointState j = ref _j[c];
            Quaternion neutral = Quaternion.Normalize(_b[p].Q * j.Neutral);

            // Muscle: compliant, torque-limited pull toward the (animated or struggling) target. The error is measured in
            // joint coordinates, not as a quaternion shortest arc: with an arm overhead and the target at the side that arc
            // is near 180°, flips direction, and can trap the arm in a second, rolled-over rest state.
            Vector3 want = j.Target - Decompose(Quaternion.Conjugate(neutral) * _b[c].Q);
            want.Y = IEEERemainder(want.Y, Tau);
            Vector3 error = Vector3.Transform(new Vector3(want.X, 0f, want.Z), neutral) + Vector3.Transform(Vector3.UnitY, _b[c].Q) * want.Y;
            Angular(p, c, error, j.Compliance / (h * h), j.Torque * h * h);

            // Range of motion: stiff.
            neutral = Quaternion.Normalize(_b[p].Q * j.Neutral);
            Vector3 now = Decompose(Quaternion.Conjugate(neutral) * _b[c].Q);
            Vector3 clamped = now;
            clamped.Y = Math.Clamp(now.Y, j.Lo.Y, j.Hi.Y);
            if (j.Cone > 0f)
            {
                float swing = Sqrt(now.X * now.X + now.Z * now.Z);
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
            Angular(p, c, fix, (firm && (c is 8 or 9 or 14 or 15) ? HingeCompliance : StopCompliance) / (h * h), float.MaxValue);
        }
    }

    /// Applies the per-segment influence: light resistance where the body is simulated, kinematic where not, and the animation's frame motion carried in between, so only deviations from the animation are simulated and nothing lags a walk cycle.
    void ApplyInfluence(RagdollAnimation a)
    {
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float f = Saturate(Influence[i]), follow = 1f - f;
            _carry[i] = b.X; _carryTurn[i] = b.Q;
            Vector3 com = a.Joint[i] - Vector3.Transform(b.Head, a.Frame[i]);
            Vector3 previousCom = _animCom[i];
            Quaternion previousFrame = _animFrame[i];
            _animComWas[i] = _hasPrevious ? previousCom : com;
            _animFrameWas[i] = _hasPrevious ? previousFrame : a.Frame[i];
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

    /// Takes back what ApplyInfluence moved, to be given out evenly by the substeps.
    void Spread(int substeps)
    {
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            Vector3 from = _carry[i]; Quaternion was = _carryTurn[i], turn = Quaternion.Normalize(b.Q * Quaternion.Conjugate(was));
            _carried[i] = Influence[i] < 1f;
            if (!_carried[i]) continue;
            if (turn.W < 0f) turn = Quaternion.Negate(turn);
            _carry[i] = (b.X - from) / substeps; _carryTurn[i] = Quaternion.Slerp(Quaternion.Identity, turn, 1f / substeps);
            b.X = from; b.Q = was;
        }
    }

    /// Pulls segments with influence below 1 back toward the animated pose, in world space.
    void Track(float h, TentacleSuspensionSettings s, float moved)
    {
        float inverse = 1f / (h * h), stiffness = Max(1f, s.Tracking);
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float follow = 1f - Saturate(Influence[i]);
            if (b.Kinematic || follow < 0.001f) continue;
            float k = follow * follow;
            Correct(i, Vector3.Zero, -1, default, Vector3.Lerp(_animComWas[i], _animCom[i], moved), inverse / (stiffness * Mass[i] * k), 0.05f * _scale);
            Angular(-1, i, ToVector(Quaternion.Slerp(_animFrameWas[i], _animFrame[i], moved) * Quaternion.Conjugate(b.Q)), inverse / (stiffness * Mass[i] * Inertia(i) * k), float.MaxValue);
        }
    }

    float Inertia(int i) => 1f / (_b[i].BaseInvI * Mass[i]); // per unit mass

    void Joints(float h, bool reverse)
    {
        for (int k = 1; k < Segments; k++)
        {
            int c = reverse ? Segments - k : k, p = ParentOf[c];
            // Correct() cannot move either end when both inverse masses and inertias are zero.
            if (_b[p].Kinematic && _b[c].Kinematic) continue;
            if (c is 6 or 7)
            {
                // Shoulder: the socket rides the clavicle, with an elastic shrug around it.
                Vector3 socket = _socket[c - 6];
                // The girdle floats on muscle: travel its clavicle has not used yet is given up to a hard pull, so an arm that
                // goes taut part way through a lift draws the shoulder after it instead of snapping the elbow straight.
                float spent = Saturate(_girdle[c - 6].X / TentacleShoulderGirdle.MaxElevation);
                float gap = Vector3.Distance(Point(p, socket), Point(c, _b[c].Head)), slack = (0.02f + 0.03f * (1f - spent)) * _scale;
                if (gap > slack) Correct(p, socket, c, _b[c].Head, default, 0f, gap - slack);
                Correct(p, socket, c, _b[c].Head, default, 0.0003f / (h * h), 1f);
            }
            else Correct(p, _j[c].OnParent, c, _b[c].Head, default, 0f, 1f);
        }
    }

    void Collide()
    {
        for (int i = 0; i < _pairCount; i++)
        {
            ref Pair pair = ref _pairs[i];
            // An immovable pair cannot be separated by Correct(), even if the capsules overlap.
            if (_b[pair.A].Kinematic && _b[pair.B].Kinematic) continue;

            Vector3 pa = Point(pair.A, pair.LocalA), pb = Point(pair.B, pair.LocalB);
            Vector3 d = pa - pb;
            float distanceSquared = d.LengthSquared();
            // Cull clearly separated pairs without a square root. Keep near-boundary cases on the original
            // length comparison so the contact decision at the threshold is not changed by squared rounding.
            if (distanceSquared > pair.CullSquared) continue;
            float length = Sqrt(distanceSquared);
            if (length >= pair.Min || length < 1e-5f) continue;
            Vector3 apart = d / length * MathF.Min(pair.Min - length, 0.004f);
            Correct(pair.A, pair.LocalA, -1, default, pa + apart * 0.5f, 0f, 1f);
            Correct(pair.B, pair.LocalB, -1, default, pb - apart * 0.5f, 0f, 1f);
        }
    }

    void Floor(float floorY, float friction)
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
            Correct(c.Seg, c.Local, -1, default, p + new Vector3(0f, depth, 0f) - slide * Saturate(friction), 0f, 1f);
        }
    }

    void Velocities(float h, TentacleSuspensionSettings s)
    {
        float torso = Exp(-s.DampTorso * h), limbs = Exp(-s.DampLimbs * h);
        float maxSpeed = 10f * _scale;
        for (int i = 0; i < Segments; i++)
        {
            ref Body b = ref _b[i];
            float follow = 1f - Saturate(Influence[i]);
            float drag = (i <= 5 ? torso : limbs) * Exp(-TrackDamping * follow * follow * h);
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

    Vector3 Point(int seg, Vector3 local) => _b[seg].X + Vector3.Transform(local, _b[seg].Q);

    /// XPBD point constraint: body a's point toward body b's point (or a world point when b is -1).
    float Correct(int a, Vector3 localA, int b, Vector3 localB, Vector3 world, float compliance, float maxError)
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

    void Angular(int parent, int child, Vector3 error, float compliance, float maxLambda)
    {
        float angle = error.Length();
        if (angle < 1e-6f) return;
        float wp = parent >= 0 ? _b[parent].InvI : 0f, wc = _b[child].InvI;
        if (wp + wc + compliance < 1e-9f) return;
        Vector3 impulse = error / angle * MathF.Min(angle / (wp + wc + compliance), maxLambda);
        Rotate(ref _b[child].Q, impulse * wc);
        if (parent >= 0) Rotate(ref _b[parent].Q, -impulse * wp);
    }

    static void Rotate(ref Quaternion q, Vector3 delta)
    {
        Quaternion d = new Quaternion(delta.X * 0.5f, delta.Y * 0.5f, delta.Z * 0.5f, 0f) * q;
        q = Quaternion.Normalize(new Quaternion(q.X + d.X, q.Y + d.Y, q.Z + d.Z, q.W + d.W));
    }

    static Vector3 ToVector(Quaternion q)
    {
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var v = new Vector3(q.X, q.Y, q.Z);
        float sin = v.Length();
        return sin < 1e-6f ? v * 2f : v * (2f * Atan2(sin, q.W) / sin);
    }

    static Quaternion FromVector(Vector3 v)
    {
        float angle = v.Length();
        return angle < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(v / angle, angle);
    }

    /// Swing/twist about the bone axis: (flex about X, twist about Y, side about Z) in radians.
    internal static Vector3 Decompose(Quaternion q)
    {
        if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float n = Sqrt(q.Y * q.Y + q.W * q.W);
        Quaternion twist = n < 1e-6f ? Quaternion.Identity : new Quaternion(0f, q.Y / n, 0f, q.W / n);
        Vector3 swing = ToVector(q * Quaternion.Conjugate(twist));
        return new Vector3(swing.X, 2f * Atan2(twist.Y, twist.W), swing.Z);
    }

    static Quaternion Compose(Vector3 v)
        => FromVector(new Vector3(v.X, 0f, v.Z)) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, v.Y);

    static Vector3 Limit(Vector3 v, float max)
    {
        float l2 = v.LengthSquared();
        return l2 > max * max ? v * (max / Sqrt(l2)) : v;
    }
}

/// Maps a skeleton onto the ragdoll and back. Anatomical segment frames are taken from the bind pose once and then carried by each bone's rotation, so bone twist (and therefore foot, hand and head direction) is never re-derived from joint positions.
public sealed class TentacleRagdollRig
{
    readonly BodyRig _rig;
    readonly Quaternion[] _local = new Quaternion[TentacleRagdoll.Segments];   // bone rotation -> segment frame
    readonly Quaternion[] _neutral = new Quaternion[TentacleRagdoll.Segments]; // joint neutral, parent-relative
    readonly Quaternion[] _armSide = new Quaternion[2]; // see RagdollAnimation.ArmSide
    // Bind pose of each upper arm against its girdle bone: rotation, and the arm's direction in that bone's frame.
    readonly Quaternion[] _bindArm = new Quaternion[2];
    readonly Vector3[] _bindAlong = new Vector3[2];
    /// How far the skeleton's upper arms are modelled from hanging straight down, degrees: about 90 for arms out, 45 for angled.
    public readonly float BindArmAngle;

    /// Largest radial shoulder shift (model units) applied on top of the clavicle swing so a hung wrist stays on its anchor.
    const float MaxShoulderShift = 0.03f;

    public TentacleRagdollRig(BodyRig rig, TentacleModelPose bind)
    {
        _rig = rig;
        Vector3 P(int joint) => bind.Position[rig.Bone[joint]];
        Span<Quaternion> frame = stackalloc Quaternion[TentacleRagdoll.Segments];
        for (int i = 0; i < TentacleRagdoll.Segments; i++)
        {
            Vector3 front = Vector3.UnitZ;
            Vector3 along = i switch
            {
                >= 1 and <= 4 => P(i + 1) - P(i),
                5 => P(5) - P(4),
                10 or 11 => P(i) - P(i - 2),          // the hand continues the forearm
                16 or 17 => P(i + 2) - P(i),
                _ => i == 0 ? Vector3.UnitY : P(i + 2) - P(i),
            };
            if (i is 16 or 17)
            {
                if (along.LengthSquared() < 1e-6f) along = Vector3.UnitZ; // no toe bone
                front = Vector3.UnitY;
            }
            frame[i] = i == 0
                ? TentaclePoseMath.FrameRotation(P(1) - (P(12) + P(13)) * 0.5f, P(12) - P(13))
                : Frame(along, front);
            _local[i] = Quaternion.Normalize(Quaternion.Conjugate(bind.Rotation[rig.Bone[i]]) * frame[i]);
        }

        for (int side = 0; side < 2; side++)
        {
            int girdle = GirdleBone(side), arm = rig.Bone[6 + side];
            Quaternion inverse = Quaternion.Conjugate(bind.Rotation[girdle]);
            _bindArm[side] = Quaternion.Normalize(inverse * bind.Rotation[arm]);
            Vector3 along = TentaclePoseMath.NormalizeOr(P(8 + side) - P(6 + side), -Vector3.UnitY);
            _bindAlong[side] = Vector3.Transform(along, inverse);
            BindArmAngle += Acos(Math.Clamp(-along.Y, -1f, 1f)) * (90f / PI);
        }

        for (int i = 1; i < TentacleRagdoll.Segments; i++)
        {
            Quaternion parent = Quaternion.Conjugate(frame[TentacleRagdoll.ParentOf[i]]);
            if (i is 8 or 9 or 14 or 15) _neutral[i] = Quaternion.Identity; // elbows and knees: neutral is straight
            else if (i is 6 or 7)
            {
                // Shoulders: measure from the middle of the range (out, down, forward) so the unreachable side is opposite.
                Vector3 middle = Vector3.Normalize(new Vector3(i == 6 ? 0.65f : -0.65f, -0.35f, 0.65f));
                // The roll is the bind pose's, taken out to the side first, so the range means the same whether the
                // skeleton was modelled with its arms out, angled or hanging.
                Vector3 outward = i == 6 ? Vector3.UnitX : -Vector3.UnitX;
                Quaternion inChest = Quaternion.Normalize(parent * frame[i]);
                Quaternion toSide = TentaclePoseMath.Swing(Vector3.Transform(Vector3.UnitY, inChest), outward, Vector3.UnitZ);
                _armSide[i - 6] = Quaternion.Normalize(toSide * inChest);
                _neutral[i] = Quaternion.Normalize(TentaclePoseMath.Swing(outward, middle, Vector3.UnitZ) * _armSide[i - 6]);
            }
            else _neutral[i] = Quaternion.Normalize(parent * frame[i]);
        }
    }

    int GirdleBone(int side)
    {
        int clavicle = side == 0 ? _rig.ClavicleL : _rig.ClavicleR;
        return clavicle >= 0 ? clavicle : _rig[BodyJoint.Chest];
    }

    /// How far an upper arm (0 left, 1 right) is rolled about its own length, as the skin sees it: against the clavicle, from the bind pose, degrees. Near 0 is as modelled; towards 180 the shoulder wrings itself thin.
    public float UpperArmRoll(TentacleModelPose pose, int side)
    {
        Quaternion now = Quaternion.Normalize(Quaternion.Conjugate(pose.Rotation[GirdleBone(side)]) * pose.Rotation[_rig.Bone[6 + side]]);
        Quaternion change = Quaternion.Normalize(now * Quaternion.Conjugate(_bindArm[side]));
        float roll = 2f * Atan2(Vector3.Dot(new Vector3(change.X, change.Y, change.Z), _bindAlong[side]), change.W);
        return Abs(IEEERemainder(roll, Tau)) * (180f / PI);
    }

    static Quaternion Frame(Vector3 along, Vector3 frontHint)
    {
        Vector3 y = TentaclePoseMath.NormalizeOr(along, Vector3.UnitY);
        Vector3 z = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(frontHint, y),
            TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(Vector3.UnitY, y), Vector3.UnitX));
        return TentaclePoseMath.FrameRotation(y, Vector3.Cross(y, z));
    }

    /// Reads one animated model-space pose for the solver, relative to rootPosition (see RagdollAnimation).
    public void Sample(TentacleModelPose pose, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale, RagdollAnimation into)
    {
        into.Origin = rootPosition;
        _armSide.CopyTo(into.ArmSide, 0);
        for (int j = 0; j < TentacleJoints.Count; j++)
            into.Joint[j] = Vector3.Transform(pose.Position[_rig.Bone[j]] * rootScale, rootRotation);
        for (int side = 0; side < 2; side++)
        {
            int clavicle = side == 0 ? _rig.ClavicleL : _rig.ClavicleR, shoulder = 6 + side;
            // Without a clavicle bone the pivot is where one would be.
            into.Clavicle[side] = clavicle >= 0
                ? Vector3.Transform(pose.Position[clavicle] * rootScale, rootRotation)
                : Vector3.Lerp(into.Joint[shoulder], (into.Joint[6] + into.Joint[7]) * 0.5f, TentacleShoulderGirdle.LengthOfShoulderHalf);
        }
        for (int i = 0; i < TentacleRagdoll.Segments; i++)
        {
            into.Frame[i] = Quaternion.Normalize(rootRotation * pose.Rotation[_rig.Bone[i]] * _local[i]);
            into.Neutral[i] = _neutral[i];
        }
    }

    // Which way round each segment was last turned from its animation; see Fade.
    readonly Quaternion[] _delta = new Quaternion[TentacleRagdoll.Segments];
    readonly bool[] _hasDelta = new bool[TentacleRagdoll.Segments];

    /// Part of the way (blend) from the animation to the simulated turn of one segment. A plain slerp takes the shorter way,
    /// which flips from one frame to the next when a falling or recovering segment is near half a turn from its animation,
    /// snapping the bone. This keeps unwinding the way it was wound.
    Quaternion Fade(int segment, Quaternion delta, float blend)
    {
        bool negate = _hasDelta[segment] ? Quaternion.Dot(delta, _delta[segment]) < 0f : delta.W < 0f;
        if (negate) delta = Quaternion.Negate(delta);
        // Fully simulated, the sign makes no visible difference: drop back to the short way before it can wind up a full turn.
        if (delta.W < (blend < 0.9999f ? -0.9f : -0.5f)) delta = Quaternion.Negate(delta);
        _delta[segment] = delta;
        _hasDelta[segment] = blend > 0f;
        if (blend >= 0.9999f) return delta;

        var axis = new Vector3(delta.X, delta.Y, delta.Z);
        float sin = axis.Length();
        return sin < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / sin, 2f * Atan2(sin, delta.W) * blend);
    }

    /// Writes the solved body onto work (which must start equal to baseline). blend fades the whole result in and out. Returns the worst wrist/ankle miss in model units.
    static readonly BodyJoint[] s_heldEnds = { BodyJoint.WristL, BodyJoint.WristR, BodyJoint.AnkleL, BodyJoint.AnkleR };

    public float Apply(TentacleModelPose work, TentacleModelPose baseline, TentacleRagdoll body, RagdollAnimation animation,
        Quaternion rootRotation, Vector3 rootScale, float blend, float shoulderHelper = 0.5f, Quaternion? sampledRotation = null,
        float kneeShare = 0.45f)
    {
        // The rotation the animation was sampled with. It differs from the current one while the facing is being held, and
        // then the simulated body stays where it is in the world although the character has turned underneath it.
        Quaternion sampled = sampledRotation ?? rootRotation;
        blend = Saturate(blend);
        Quaternion toModel = Quaternion.Conjugate(rootRotation);
        Vector3 ToModel(Vector3 local) => Vector3.Transform(local, toModel) / rootScale;
        // Body and animation are blended in the frame they were simulated in, and the result is then carried round to the
        // character's present facing as the blend runs out. Blending straight toward a turned animation can put the two
        // nearly half a turn apart, where the direction of the blend flips from one frame to the next.
        Quaternion fromSampled = Quaternion.Conjugate(sampled);
        Quaternion carried = sampledRotation == null ? Quaternion.Identity
            : Quaternion.Normalize(toModel * Quaternion.Slerp(rootRotation, sampled, blend));
        Quaternion Turn(int i)
        {
            Quaternion delta = Quaternion.Normalize(fromSampled * body.Orientation(i) * Quaternion.Conjugate(animation.Frame[i]) * sampled);
            return Quaternion.Normalize(carried * Fade(i, delta, blend));
        }

        int pelvis = _rig[BodyJoint.Pelvis];
        Vector3 pelvisWas = baseline.Position[pelvis];
        Vector3 pelvisNow = Vector3.Lerp(Vector3.Transform(pelvisWas, carried), ToModel(body.JointPosition(BodyJoint.Pelvis)), blend);
        Quaternion rootTurn = Turn(0);
        work.RotateSubtree(_rig.Root, pelvisWas, rootTurn);
        work.TranslateSubtree(_rig.Root, pelvisNow - work.Position[pelvis]);

        for (int i = 1; i < TentacleRagdoll.Segments; i++) // parents come before children
        {
            int bone = _rig.Bone[i];
            if (i is 6 or 7)
            {
                int clavicle = i == 6 ? _rig.ClavicleL : _rig.ClavicleR;
                Vector3 girdle = Vector3.Transform(body.GirdleShift(i), toModel) / rootScale * blend;
                if (clavicle >= 0) RotateClavicle(work, clavicle, bone, i, body, blend);
                else work.TranslateSubtree(bone, girdle);
                // an arm held taut rattles in the give of its shoulder: that much is let through only slowly, where it is asked for
                Vector3 give = body.Shrug(i) - body.GirdleShift(i);
                _give[i - 6] = _gave ? Vector3.Lerp(give, _give[i - 6], SteadyShoulders) : give;
                Shrug(work, clavicle, bone, Vector3.Transform(_give[i - 6] + body.GirdleShift(i), toModel) / rootScale * blend - girdle);
            }
            Quaternion wanted = Quaternion.Normalize(Turn(i) * baseline.Rotation[bone]);
            Quaternion change = Quaternion.Normalize(wanted * Quaternion.Conjugate(work.Rotation[bone]));
            int kneeBone = i == 14 ? _rig.KneeBoneL : i == 15 ? _rig.KneeBoneR : -1;
            if (kneeBone >= 0 && kneeShare > 0f) BendKnee(work, i, kneeBone, change, Saturate(kneeShare));
            else work.RotateSubtree(bone, work.Position[bone], change);
        }

        _gave = true;

        // Reconcile each arm against the actual character skeleton after the clavicle and shoulder have moved. The
        // ragdoll's elbow is a preference for the bend plane; its wrist is the desired endpoint. Bone lengths and the
        // elbow's feasible range remain hard constraints, so asymmetric/modded arm proportions never get stretched.
        RetargetArm(work, baseline, body, BodyJoint.ShoulderL, BodyJoint.ElbowL, BodyJoint.WristL,
            rootTurn, pelvisWas, pelvisNow, toModel, rootScale, blend);
        RetargetArm(work, baseline, body, BodyJoint.ShoulderR, BodyJoint.ElbowR, BodyJoint.WristR,
            rootTurn, pelvisWas, pelvisNow, toModel, rootScale, blend);

        FollowShoulderHelper(work, baseline, _rig.HelperL, _rig.ClavicleL, BodyJoint.ShoulderL, Saturate(shoulderHelper));
        FollowShoulderHelper(work, baseline, _rig.HelperR, _rig.ClavicleR, BodyJoint.ShoulderR, Saturate(shoulderHelper));

        if (blend < 0.9999f) return 0f;
        float worst = 0f;
        foreach (BodyJoint j in s_heldEnds)
            worst = Max(worst, Vector3.Distance(work.Position[_rig[j]], ToModel(body.JointPosition(j))));
        return worst;
    }

    /// How much of last frame's give in the shoulders is kept, 0..1; 0 leaves them as the solver has them.
    public float SteadyShoulders;
    readonly Vector3[] _give = new Vector3[2]; bool _gave;

    void RetargetArm(TentacleModelPose work, TentacleModelPose baseline, TentacleRagdoll body,
        BodyJoint shoulderJoint, BodyJoint elbowJoint, BodyJoint wristJoint, Quaternion rootTurn,
        Vector3 pelvisWas, Vector3 pelvisNow, Quaternion toModel, Vector3 rootScale, float blend)
    {
        if (blend <= 0f) return; // blend zero is byte-for-byte animation, even if its authored elbow is unusually straight.

        int shoulderBone = _rig[shoulderJoint], elbowBone = _rig[elbowJoint], wristBone = _rig[wristJoint];
        Vector3 shoulder = work.Position[shoulderBone];
        Vector3 elbow = work.Position[elbowBone];
        Vector3 wrist = work.Position[wristBone];
        float upper = Vector3.Distance(shoulder, elbow), lower = Vector3.Distance(elbow, wrist);
        if (upper <= 1e-4f || lower <= 1e-4f) return;

        Vector3 simulatedWrist = Vector3.Transform(body.JointPosition(wristJoint), toModel) / rootScale;
        Vector3 simulatedElbow = Vector3.Transform(body.JointPosition(elbowJoint), toModel) / rootScale;
        // Fade the target point from the carried animation to the solved endpoint. The segment rotations above are also
        // faded, so blending from their already-faded wrist would apply the blend twice and over-pull the arm.
        Vector3 animatedWrist = pelvisNow + Vector3.Transform(baseline.Position[wristBone] - pelvisWas, rootTurn);
        Vector3 animatedElbow = pelvisNow + Vector3.Transform(baseline.Position[elbowBone] - pelvisWas, rootTurn);
        // Between a hand far from its animation (overhead, or thrown out on the floor) and the animation, a straight line can run through the
        // shoulder, where the arm would flip. The faded rotations carry the hand round instead, and the exact place takes over as the blend completes.
        float far = Smooth(Saturate((Vector3.Distance(animatedWrist, simulatedWrist) / (upper + lower) - 0.35f) / 0.35f));
        Vector3 Toward(Vector3 animated, Vector3 simulated, Vector3 carried)
            => Vector3.Lerp(Vector3.Lerp(animated, simulated, blend), Vector3.Lerp(carried, simulated, Smooth(Saturate((blend - 0.7f) / 0.3f))), far);
        Vector3 target = Toward(animatedWrist, simulatedWrist, wrist);
        Vector3 axis = TentaclePoseMath.NormalizeOr(target - shoulder, -Vector3.UnitY);
        Vector3 preferredElbow = Toward(animatedElbow, simulatedElbow, elbow);
        // A nearly straight simulated arm has no reliable pole. Retain the already-retargeted arm's bend side before
        // falling back to the model's forward direction; this avoids a left/right branch flip at full extension.
        if (TentaclePoseMath.ProjectOnPlane(preferredElbow - shoulder, axis).LengthSquared() < 1e-8f)
            preferredElbow = elbow;

        if (!TentacleHingeMath.TrySolveTwoBoneArm(shoulder, target, preferredElbow, TentacleHingeMath.DefaultFold(true),
            upper, lower, out TentacleArmSolution solved)) return;

        Quaternion upperTurn = TentaclePoseMath.Swing(elbow - shoulder, solved.Elbow - shoulder, Vector3.UnitZ);
        work.RotateSubtree(shoulderBone, shoulder, upperTurn);

        // The upper-arm swing carried the forearm too. Hinge it from the now-correct elbow so the wrist lands on the
        // solved point while the hand/finger subtree follows the new forearm orientation.
        Vector3 nowElbow = work.Position[elbowBone];
        Vector3 nowWrist = work.Position[wristBone];
        Quaternion lowerTurn = TentaclePoseMath.Swing(nowWrist - nowElbow, solved.Wrist - solved.Elbow, Vector3.UnitZ);
        work.RotateSubtree(elbowBone, nowElbow, lowerTurn);
    }

    /// Makes the knee's bend (bend: what the shin still has to turn once carried by the thigh) at two bones: the knee bone
    /// takes its share and the calf bone the rest. The two do not pivot at the same point, which on its own would move the
    /// ankle off the grip holding it, so the whole bend is trimmed and the leg swung a little at the hip to leave the ankle
    /// where a single hinge would have put it.
    void BendKnee(TentacleModelPose work, int segment, int kneeBone, Quaternion bend, float share)
    {
        int calf = _rig.Bone[segment], thigh = _rig.Bone[segment - 2], ankle = _rig.Bone[segment + 2];
        Vector3 hip = work.Position[thigh], upper = work.Position[kneeBone], lower = work.Position[calf], end = work.Position[ankle];
        bool chained = work.IsDescendant(kneeBone, calf); // otherwise turning the knee bone does not carry the calf
        Vector3 target = lower + Vector3.Transform(end - lower, bend);

        Vector3 Ankle(float amount)
        {
            Quaternion whole = Part(bend, amount);
            Vector3 knee = chained ? upper + Vector3.Transform(lower - upper, Part(whole, share)) : lower;
            return knee + Vector3.Transform(end - lower, whole);
        }

        // Trim the bend until the ankle is as far from the hip as it should be. Damped, so that a nearly straight leg, whose
        // length hardly changes with the bend, is left alone rather than jumping.
        float reach = Vector3.Distance(target, hip), amount = 1f;
        float shin = 0.25f * Vector3.Distance(end, lower), damping = shin * shin;
        for (int n = 0; n < 4; n++)
        {
            float error = Vector3.Distance(Ankle(amount), hip) - reach;
            float slope = (Vector3.Distance(Ankle(amount + 0.02f), hip) - reach - error) / 0.02f;
            amount = Math.Clamp(amount - error * slope / (slope * slope + damping), 0.75f, 1.25f);
        }

        Quaternion total = Part(bend, amount), first = Part(total, share);
        Quaternion swing = TentaclePoseMath.Swing(Ankle(amount) - hip, target - hip);
        Quaternion unswing = Quaternion.Conjugate(swing);
        work.RotateSubtree(thigh, hip, swing);
        work.RotateSubtree(kneeBone, work.Position[kneeBone], Quaternion.Normalize(swing * first * unswing));
        Quaternion rest = chained ? total * Quaternion.Conjugate(first) : total;
        work.RotateSubtree(calf, work.Position[calf], Quaternion.Normalize(swing * rest * unswing));
    }

    /// The same turn, a fraction (or small multiple) of the way, the short way round.
    static Quaternion Part(Quaternion turn, float amount)
    {
        if (turn.W < 0f) turn = Quaternion.Negate(turn);
        var axis = new Vector3(turn.X, turn.Y, turn.Z);
        float sin = axis.Length();
        return sin < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / sin, 2f * Atan2(sin, turn.W) * amount);
    }

    /// Turns the clavicle as the solver did: up and forward/back about its inner end, plus the backward roll about its own length. The arm's orientation is set afterwards, so only the girdle's skin and the shoulder's place change.
    void RotateClavicle(TentacleModelPose work, int clavicle, int shoulder, int segment, TentacleRagdoll body, float blend)
    {
        Quaternion chest = Quaternion.Normalize(work.Rotation[_rig.Bone[3]] * _local[3]); // chest segment frame, model space
        Quaternion turn = Quaternion.Normalize(chest * body.GirdleTurn(segment) * Quaternion.Conjugate(chest));
        if (blend < 0.9999f) turn = Quaternion.Slerp(Quaternion.Identity, turn, blend);
        Vector3 pivot = work.Position[clavicle];
        work.RotateSubtree(clavicle, pivot, turn);

        Vector3 length = work.Position[shoulder] - pivot;
        if (length.LengthSquared() < 1e-8f) return;
        float roll = body.GirdlePose(segment).X * TentacleShoulderGirdle.AxialRoll * blend;
        // About the clavicle's own line, oriented toward the character's left on both sides, so the top always rolls backward.
        Vector3 leftward = Vector3.Normalize(length) * (segment == 6 ? 1f : -1f);
        work.RotateSubtree(clavicle, pivot, Quaternion.CreateFromAxisAngle(leftward, -roll));
    }

    /// The shoulder helper bone holds the skin over the deltoid. Carried rigidly by a raised arm it lets the shoulder collapse, so it takes only part of the way from the clavicle's motion to the arm's. This works whichever of the two the skeleton parents it to.
    void FollowShoulderHelper(TentacleModelPose work, TentacleModelPose baseline, int helper, int clavicle, BodyJoint joint, float share)
    {
        if (helper < 0) return;
        int shoulder = _rig[joint], girdle = clavicle >= 0 ? clavicle : _rig[BodyJoint.Chest];
        if (!work.Dirty[shoulder]) return;
        Quaternion Change(int bone) => Quaternion.Normalize(work.Rotation[bone] * Quaternion.Conjugate(baseline.Rotation[bone]));
        Quaternion from = Change(girdle), to = Change(shoulder);
        int elbow = _rig[joint == BodyJoint.ShoulderL ? BodyJoint.ElbowL : BodyJoint.ElbowR];
        Vector3 across = work.Position[_rig[BodyJoint.ShoulderL]] - work.Position[_rig[BodyJoint.ShoulderR]];
        Vector3 outward = TentaclePoseMath.NormalizeOr(joint == BodyJoint.ShoulderL ? across : -across, Vector3.UnitX);
        Vector3 start = TentaclePoseMath.NormalizeOr(Vector3.Transform(baseline.Position[elbow] - baseline.Position[shoulder], from), outward);
        Vector3 end = TentaclePoseMath.NormalizeOr(work.Position[elbow] - work.Position[shoulder], start);
        // Exactly part of the way along the turn from one to the other; the route only decides which way round that is.
        Quaternion turn = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        if (turn.W < 0f) turn = Quaternion.Negate(turn);
        Vector3 vector = new(turn.X, turn.Y, turn.Z);
        Quaternion carried = from;
        if (vector.LengthSquared() > 1e-10f)
        {
            Vector3 axis = Vector3.Normalize(vector);
            float angle = 2f * Acos(Math.Clamp(turn.W, -1f, 1f));
            Quaternion shorter = Quaternion.CreateFromAxisAngle(axis, angle * share) * from;
            Quaternion longer = Quaternion.CreateFromAxisAngle(-axis, (Tau - angle) * share) * from;
            Quaternion route = PartWay(from, to, start, end, outward, share);
            carried = Quaternion.Normalize(Abs(Quaternion.Dot(shorter, route)) >= Abs(Quaternion.Dot(longer, route)) ? shorter : longer);
        }
        Vector3 position = work.Position[shoulder] + Vector3.Transform(baseline.Position[helper] - baseline.Position[shoulder], carried);
        Quaternion wanted = Quaternion.Normalize(carried * baseline.Rotation[helper]);
        work.RotateSubtree(helper, work.Position[helper], Quaternion.Normalize(wanted * Quaternion.Conjugate(work.Rotation[helper])));
        work.TranslateSubtree(helper, position - work.Position[helper]);
    }

    /// A rotation part of the way from one arm orientation to another, with the arm travelling by way of its own side. A plain slerp takes the shortest way, which for an arm going from hanging to overhead-and-inward is nearly half a turn and can go either way round, through the head.
    static Quaternion PartWay(Quaternion from, Quaternion to, Vector3 start, Vector3 end, Vector3 outward, float share)
    {
        Quaternion Route(Vector3 d) => TentaclePoseMath.Swing(outward, d, Vector3.UnitZ) * TentaclePoseMath.Swing(start, outward, Vector3.UnitZ);
        // What is left once the swing is taken out is roll about the starting direction.
        Quaternion rest = Quaternion.Normalize(Quaternion.Conjugate(Route(end)) * to * Quaternion.Conjugate(from));
        if (rest.W < 0f) rest = Quaternion.Negate(rest);
        float roll = 2f * Atan2(Vector3.Dot(new Vector3(rest.X, rest.Y, rest.Z), start), rest.W);
        float lean = share * (1f - share) * (1f - Vector3.Dot(start, end)); // bows a near-reversal out to the side
        Vector3 mid = TentaclePoseMath.NormalizeOr(Vector3.Lerp(start, end, share) + outward * lean, outward);
        return Quaternion.Normalize(Route(mid) * Quaternion.CreateFromAxisAngle(start, roll * share) * from);
    }

    static void Shrug(TentacleModelPose work, int clavicle, int shoulder, Vector3 offset)
    {
        Vector3 target = work.Position[shoulder] + offset;
        if (clavicle >= 0)
        {
            Vector3 pivot = work.Position[clavicle];
            work.RotateSubtree(clavicle, pivot, TentaclePoseMath.Swing(work.Position[shoulder] - pivot, target - pivot));
        }
        Vector3 rest = target - work.Position[shoulder];
        float length = rest.Length();
        if (length > MaxShoulderShift) rest *= MaxShoulderShift / length;
        work.TranslateSubtree(shoulder, rest);
    }

    /// Carries one bone of a hung partial skeleton (face, hair, ears, hat) along with the body bone it hangs from. The game places those skeletons before our post-animation edit, so they do not follow on their own.
    public static void Follow(Vector3 wasPosition, Quaternion wasRotation, Vector3 nowPosition, Quaternion nowRotation,
        ref Vector3 position, ref Quaternion rotation)
    {
        Quaternion turn = Quaternion.Normalize(nowRotation * Quaternion.Conjugate(wasRotation));
        position = nowPosition + Vector3.Transform(position - wasPosition, turn);
        rotation = Quaternion.Normalize(turn * rotation);
    }
}
