namespace FPSBooster;

public enum HoldPhase { Idle, Gripping, Tugging, Rising, Suspended, Lowering, Releasing }

/// Where held limbs are taken once enough are gripped.
public enum HoldStyle
{
    /// Lifted off the ground and hung.
    Suspend,
    /// Dragged down and spread on the ground, on the back.
    PinToGround,
}

/// The overall shape a lift takes. Rolled afresh for every lift so no two look alike.
public enum LiftArchetype { Upright, OnBack, OnTummy, Inverted, OnSide }

/// How the arms are held once both wrists are gripped. Auto picks one per lift; with fewer than two wrists held the arms are always spread.
public enum ArmPose
{
    Auto,
    /// Each wrist out to its own side (the original layout).
    Spread,
    /// Both wrists gathered together above the head.
    Overhead,
    /// Both wrists together at the small of the back, the body leaning forward from them.
    BehindBack,
}

/// One rolled lift: how the whole body is oriented while held (rotation about the pelvis) and how the limbs are spread. Identity reproduces the original fixed layout.
public readonly struct LiftPose
{
    public LiftArchetype Kind { get; init; }
    /// Radians. Positive tips the head backward (toward the player's back), negative forward.
    public float Pitch { get; init; }
    /// Radians about the player's front-back axis (lying on a side).
    public float Roll { get; init; }
    /// Radians about the vertical axis.
    public float Yaw { get; init; }
    /// Multipliers on the base limb angles.
    public float ArmSpread { get; init; }
    public float LegSpread { get; init; }
    /// Radians that swing limbs from out-to-the-side toward the front (negative: toward the back).
    public float ArmForward { get; init; }
    public float LegForward { get; init; }
    /// Radians added to one side's spread and taken from the other's.
    public float Asymmetry { get; init; }
    public float HeightScale { get; init; }
    /// How the arms are held when both wrists are gripped (never Auto here: it is resolved when the pose is rolled).
    public ArmPose Arms { get; init; }
    /// Gap between the two gathered wrists, as a multiple of body scale: overhead, or at the small of the back.
    public float WristGap { get; init; }
    /// Overhead: how far in front of the shoulders the joined hands are held, as a multiple of body scale.
    public float HandsForward { get; init; }
    /// Behind the back: wrist height as a fraction of pelvis-to-shoulder, and how far behind the spine (multiple of body scale).
    public float BackHeight { get; init; }
    public float BackDepth { get; init; }

    public static LiftPose Identity => new()
    {
        Kind = LiftArchetype.Upright, ArmSpread = 1f, LegSpread = 1f, HeightScale = 1f,
        Arms = ArmPose.Spread, WristGap = 0.09f, HandsForward = 0.04f, BackHeight = 0.4f, BackDepth = 0.2f,
    };

    public override string ToString()
    {
        const float deg = 180f / PI;
        return $"{Kind} (pitch {Pitch * deg:F0}°, roll {Roll * deg:F0}°, yaw {Yaw * deg:F0}°, arms {Arms} ×{ArmSpread:F2}, legs ×{LegSpread:F2})";
    }
}

/// Where the player stands. Rotation turns local space (+Z forward, +X left) into world; Position is at the feet.
public struct PlayerFrame
{
    public Vector3 Position;
    public Quaternion Rotation;
}

/// Body proportions measured from the animated pose, so layouts scale to any race or height.
public struct BodyMetrics
{
    public float Scale;
    public float ArmLength, LegLength;
    /// Pelvis to shoulder height along the spine.
    public float PelvisToShoulder;
    /// Pelvis to the top of the head.
    public float PelvisToHeadTop;
    public float ShoulderHalf, HipHalf;
    public float AnkleToSole;

    static float Dist(ReadOnlySpan<Vector3> j, BodyJoint a, BodyJoint b) => Vector3.Distance(j[(int)a], j[(int)b]);

    public static BodyMetrics FromJoints(ReadOnlySpan<Vector3> j)
    {
        float shoulderWidth = Dist(j, BodyJoint.ShoulderL, BodyJoint.ShoulderR);
        var m = new BodyMetrics
        {
            Scale = Math.Clamp(shoulderWidth / 0.38f, 0.3f, 3f),
            ArmLength = 0.5f * (Dist(j, BodyJoint.ShoulderL, BodyJoint.ElbowL) + Dist(j, BodyJoint.ElbowL, BodyJoint.WristL)
                + Dist(j, BodyJoint.ShoulderR, BodyJoint.ElbowR) + Dist(j, BodyJoint.ElbowR, BodyJoint.WristR)),
            LegLength = 0.5f * (Dist(j, BodyJoint.HipL, BodyJoint.KneeL) + Dist(j, BodyJoint.KneeL, BodyJoint.AnkleL)
                + Dist(j, BodyJoint.HipR, BodyJoint.KneeR) + Dist(j, BodyJoint.KneeR, BodyJoint.AnkleR)),
            ShoulderHalf = shoulderWidth * 0.5f,
            HipHalf = Dist(j, BodyJoint.HipL, BodyJoint.HipR) * 0.5f,
        };
        float spine = Dist(j, BodyJoint.Pelvis, BodyJoint.Spine1) + Dist(j, BodyJoint.Spine1, BodyJoint.Spine2) + Dist(j, BodyJoint.Spine2, BodyJoint.Chest);
        m.PelvisToShoulder = spine + 0.08f * m.Scale;
        m.PelvisToHeadTop = spine + Dist(j, BodyJoint.Chest, BodyJoint.Neck) + Dist(j, BodyJoint.Neck, BodyJoint.Head) + 0.17f * m.Scale;
        m.AnkleToSole = 0.09f * m.Scale;
        return m;
    }
}

public sealed class HoldConfig
{
    public HoldConfig Clone() => (HoldConfig)MemberwiseClone();

    public bool EnableSuspension = true;
    public HoldStyle Style = HoldStyle.Suspend;
    /// How many gripped limbs are needed before the player is lifted.
    public int MinLimbsToSuspend = 2;
    /// How many gripped limbs stop movement.
    public int MinLimbsToHalt = 2;
    /// How far the lowest part of the body ends up above the ground.
    public float LiftHeight = 0.55f;
    public float LiftSeconds = 3.2f;
    public float GripSeconds = 0.5f;
    /// Sideways/outward pull on a held limb before the player is lifted (yalms, scaled by body size).
    public float TugDistance = 0.30f;
    public float MaxAnchorSpeed = 1.8f;
    public float FallSeconds = 0.9f, BlendOutSeconds = 0.6f;
    /// 0 = limbs hang straight, 1 = fully splayed when four are held.
    public float Splay = 1f;
    /// 0 = always the same pose; 1 = anything from upright to inverted, on the back, tummy or side, with varied spread.
    public float PoseVariety = 0.85f;
    /// Forces the overall shape of a lift of three or more limbs instead of rolling it (null = roll). Wrists bound behind the back always hang the body head down, whatever is chosen here.
    public LiftArchetype? ForceKind;
    /// How the arms are held when both wrists are gripped; Auto rolls it for each lift from the two chances below.
    /// BehindBack also needs both ankles gripped: the wrists are tied to the back and carry nothing (a body hung from them would need its shoulders hyper-extended), so the legs hang it head down. With only one ankle held the free leg would stick out stiffly at its hip stop, so that case keeps the arms spread.
    public ArmPose Arms = ArmPose.Auto;
    /// In Auto, the chance that a pair of gripped wrists is gathered overhead, or held together behind the back (the rest stay spread).
    public float OverheadChance = 0.3f, BehindBackChance = 0.2f;
    /// 0 = a different pose every time; any other value repeats the same sequence of poses (for testing).
    public int PoseSeed;
    /// Longest a tentacle spends walking a limb back to its animation before it lets go regardless.
    public float ReleaseSeconds = 1.0f;
    /// Increase to roll a new pose right now, even while lifted.
    public int RerollRequest;
}

public struct LimbHoldInput
{
    /// True once the tentacle has actually closed its grip on the limb.
    public bool Holding;
    public Vector3 RootWorld;
}

/// Decides, every frame, what the held limbs are tugged or lifted toward. Anchors depend only on the player's frame, the body's proportions, the root positions and time, never on the coil or the posed limb, so there is no feedback loop.
public sealed class TentacleHoldController
{
    public const int Limbs = 4; // 0 forearm L, 1 forearm R, 2 shin L, 3 shin R

    public HoldConfig Config { get; set; } = new();

    readonly bool[] _held = new bool[Limbs];
    readonly float[] _gripTime = new float[Limbs];
    readonly Vector3[] _capture = new Vector3[Limbs];     // player-local, at the moment the grip began
    readonly Vector3[] _anchorLocal = new Vector3[Limbs]; // speed-limited, player-local
    readonly SuspensionHold[] _holds = new SuspensionHold[Limbs];
    float _lift;
    float _blend;
    float _releaseTime;
    bool _wasLifted;
    float _time;
    readonly bool[] _letting = new bool[Limbs];
    readonly float[] _letGoTime = new float[Limbs], _gripAtLetGo = new float[Limbs];
    readonly Vector3[] _homePrev = new Vector3[Limbs];
    readonly float[] _influence = new float[Segments];
    LiftPose _pose = LiftPose.Identity;
    bool _poseRolled, _poseRich;
    int _armKey;   // which limb pairs were gripped when the pose was rolled: bit 0 both wrists, bit 1 both ankles
    int _rerollSeen;
    int _seedUsed = int.MinValue;
    int _rolls;
    Random? _rng;

    public const int Segments = TentacleRagdoll.Segments;

    public ReadOnlySpan<SuspensionHold> Holds => _holds;
    /// How much of each body segment is simulated (0 = plays the animation untouched). See TentacleRagdoll.Influence.
    public ReadOnlySpan<float> Influence => _influence;
    /// The pose rolled for the current lift.
    public LiftPose Pose => _pose;
    /// The arm style actually in effect: the rolled one when both wrists are held, otherwise Spread.
    public ArmPose ArmsInEffect { get; private set; } = ArmPose.Spread;
    public float Lift => _lift;
    public float LimpScale { get; private set; }
    public float BlendWeight => _blend;
    public bool MovementLocked { get; private set; }
    public int GrippedCount { get; private set; }
    public HoldPhase Phase { get; private set; }
    /// True while the body should still be simulated (holding, falling, or easing out).
    public bool Active => _blend > 0f || GrippedCount > 0;

    public static bool IsForearm(int limb) => limb < 2;
    public static bool IsLeft(int limb) => (limb & 1) == 0;
    public static BodyJoint JointOf(int limb) => TentacleJoints.HeldJoint(IsForearm(limb), IsLeft(limb));

    public void Reset()
    {
        Array.Clear(_held, 0, Limbs);
        Array.Clear(_gripTime, 0, Limbs);
        Array.Clear(_holds, 0, Limbs);
        _lift = 0f; _blend = 0f; _releaseTime = 0f; _wasLifted = false;
        Array.Clear(_influence, 0, Segments);
        Array.Clear(_letting, 0, Limbs); Array.Clear(_letGoTime, 0, Limbs); Array.Clear(_gripAtLetGo, 0, Limbs);
        _pose = LiftPose.Identity; _poseRolled = false; _rerollSeen = 0; ArmsInEffect = ArmPose.Spread;
        LimpScale = 0f; MovementLocked = false; GrippedCount = 0; Phase = HoldPhase.Idle;
    }

    /// Advances the hold. limbEndWorld is each held joint's (wrist or ankle) world position, which starts a grip; animatedEndWorld is where the animation alone has them, and a limb being let go of drifts back there.
    public void Update(float dt, PlayerFrame player, BodyMetrics body, ReadOnlySpan<LimbHoldInput> input, ReadOnlySpan<Vector3> limbEndWorld,
        ReadOnlySpan<Vector3> animatedEndWorld = default)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        _time += dt;
        HoldConfig cfg = Config;
        Quaternion toWorld = player.Rotation, toLocal = Quaternion.Inverse(player.Rotation);
        Vector3 ToLocal(Vector3 w) => Vector3.Transform(w - player.Position, toLocal);
        Vector3 ToWorld(Vector3 l) => player.Position + Vector3.Transform(l, toWorld);

        int holding = 0, gripped = 0, letting = 0;
        float maxGrip = 0f;
        Span<float> grip = stackalloc float[Limbs];
        for (int i = 0; i < Limbs; i++)
        {
            bool now = i < input.Length && input[i].Holding;
            if (now && !_held[i])
            {
                _held[i] = true;
                _gripTime[i] = 0f;
                Vector3 end = i < limbEndWorld.Length ? limbEndWorld[i] : player.Position;
                _capture[i] = ToLocal(end);
                _anchorLocal[i] = _capture[i];
                _letting[i] = false;
            }
            else if (now && _letting[i])
            {
                // Grabbed again while letting go: take hold at once.
                _letting[i] = false;
                _gripTime[i] = Max(_gripTime[i], cfg.GripSeconds);
            }
            else if (!now && _held[i] && !_letting[i])
            {
                if (_lift < 0.02f)
                {
                    // Only a tug: the tentacle opens gradually and the limb drifts back to its animation.
                    _letting[i] = true;
                    _letGoTime[i] = 0f;
                    _homePrev[i] = i < animatedEndWorld.Length ? ToLocal(animatedEndWorld[i]) : _capture[i];
                    _gripAtLetGo[i] = TentaclePoseMath.SmoothStep(0f, Max(0.05f, cfg.GripSeconds), _gripTime[i]);
                }
                else
                {
                    // A lifted body simply falls.
                    _held[i] = false;
                    _gripTime[i] = 0f;
                }
            }
            if (now)
            {
                holding++;
                _gripTime[i] += dt;
                grip[i] = TentaclePoseMath.SmoothStep(0f, Max(0.05f, cfg.GripSeconds), _gripTime[i]);
                if (grip[i] >= 0.6f) gripped++;
                maxGrip = Max(maxGrip, grip[i]);
            }
            else if (_held[i] && _letting[i])
            {
                // The grip stays firm while the limb is walked back to its animation, then opens all at once: a limb let go
                // of partway would be left to lag the animation and snap when the last of the control is withdrawn.
                _letGoTime[i] += dt;
                bool home = i < limbEndWorld.Length && i < animatedEndWorld.Length
                    && Vector3.DistanceSquared(limbEndWorld[i], animatedEndWorld[i]) < Square(0.025f * body.Scale)
                    && Vector3.DistanceSquared(player.Position + Vector3.Transform(_anchorLocal[i], toWorld), animatedEndWorld[i]) < Square(0.01f * body.Scale);
                if (home || _letGoTime[i] > cfg.ReleaseSeconds)
                {
                    _held[i] = false; _letting[i] = false; _gripTime[i] = 0f; grip[i] = 0f;
                }
                else
                {
                    grip[i] = _gripAtLetGo[i];
                    letting++;
                    maxGrip = Max(maxGrip, grip[i]);
                }
            }
            else grip[i] = 0f;
        }
        GrippedCount = holding;

        bool eligible = cfg.EnableSuspension && gripped >= Math.Max(1, cfg.MinLimbsToSuspend);
        float liftTarget = eligible ? 1f : 0f;
        float liftRate = liftTarget > _lift ? 1f / Max(0.2f, cfg.LiftSeconds) : 1f / Max(0.2f, cfg.LiftSeconds * 0.7f);
        float previousLift = _lift;
        _lift = MoveToward(_lift, liftTarget, liftRate * dt);
        float ease = TentaclePoseMath.SmoothStep(0f, 1f, _lift);

        int wristsHeld = 0, anklesHeld = 0;
        for (int i = 0; i < Limbs; i++)
            if (_held[i]) { if (IsForearm(i)) wristsHeld++; else anklesHeld++; }
        bool rich = wristsHeld + anklesHeld >= 3;
        int armKey = (wristsHeld == 2 ? 1 : 0) | (anklesHeld == 2 ? 2 : 0);
        if (eligible && (!_poseRolled || rich != _poseRich || armKey != _armKey || cfg.RerollRequest != _rerollSeen))
        {
            _pose = RollPose(cfg, rich, (armKey & 1) != 0, (armKey & 2) != 0);
            _poseRolled = true;
            _poseRich = rich;
            _armKey = armKey;
            _rerollSeen = cfg.RerollRequest;
        }

        if (holding + letting > 0)
        {
            _releaseTime = 0f;
            _blend = MoveToward(_blend, 1f, dt / 0.35f);
            if (_lift > 0.15f) _wasLifted = true;
            Span<Vector3> templates = stackalloc Vector3[Limbs];
            bool inBodyFrame = ComputeTemplates(body, cfg, ease, templates);
            float scale = body.Scale;
            for (int i = 0; i < Limbs; i++)
            {
                if (!_held[i]) { _holds[i] = default; continue; }
                if (_letting[i])
                {
                    // Letting go: the anchor eases back to where the animation has this limb.
                    // The anchor rides along with the animated end (so it keeps up with a swinging limb) and closes the
                    // remaining gap at the ordinary grip speed.
                    Vector3 home = i < animatedEndWorld.Length ? ToLocal(animatedEndWorld[i]) : _capture[i];
                    _anchorLocal[i] += home - _homePrev[i];
                    _homePrev[i] = home;
                    Vector3 back = home - _anchorLocal[i];
                    float stepBack = cfg.MaxAnchorSpeed * body.Scale * dt, distance = back.Length();
                    _anchorLocal[i] = distance > stepBack && distance > 1e-6f ? _anchorLocal[i] + back * (stepBack / distance) : home;
                    _holds[i] = new SuspensionHold { Active = true, Joint = JointOf(i), Anchor = ToWorld(_anchorLocal[i]), Grip = grip[i] };
                    continue;
                }
                // Before the lift: a pulsing tug toward the tentacle's root, along the ground.
                Vector3 awayLocal = ToLocal(input[i].RootWorld) - _capture[i];
                awayLocal.Y = 0f;
                Vector3 tugDir = TentaclePoseMath.NormalizeOr(awayLocal, Vector3.Zero);
                float pulse = 1f + 0.2f * Sin(_time * 5.6f + i * 1.7f);
                Vector3 tug = tugDir * (cfg.TugDistance * scale * grip[i] * (1f - ease) * pulse);
                // Rotated poses already blend from the grip position inside the turning body's own frame, so a limb sweeps
                // around the body instead of cutting through it; the others blend in a straight line.
                Vector3 wanted = inBodyFrame ? templates[i] + tug : Vector3.Lerp(_capture[i] + tug, templates[i], ease);
                // Speed-limited follow: adding or losing a tentacle can never teleport a limb.
                Vector3 step = wanted - _anchorLocal[i];
                float maxStep = cfg.MaxAnchorSpeed * scale * dt;
                float len = step.Length();
                _anchorLocal[i] = len > maxStep && len > 1e-6f ? _anchorLocal[i] + step * (maxStep / len) : wanted;
                bool tied = ArmsInEffect == ArmPose.BehindBack && IsForearm(i);
                _holds[i] = new SuspensionHold
                {
                    Active = true, Joint = JointOf(i), Anchor = ToWorld(_anchorLocal[i]), Grip = grip[i],
                    TiedToBack = tied, TieOffset = tied ? TieOffset(i, body, _pose) : default,
                };
            }
            LimpScale = Lerp(0.18f * maxGrip, 1f, ease);
            UpdateInfluence(dt, grip, ease);
        }
        else
        {
            Array.Clear(_holds, 0, Limbs);
            if (_blend > 0f)
            {
                _releaseTime += dt;
                // A lifted body drops under its own weight first, then eases back to the animation.
                float fall = _wasLifted ? cfg.FallSeconds : 0f;
                if (_releaseTime > fall) _blend = MoveToward(_blend, 0f, dt / Max(0.1f, cfg.BlendOutSeconds));
                LimpScale = _wasLifted ? 1f : Max(0f, LimpScale - dt * 3f);
                _lift = 0f;
                // A dropped body stays fully simulated while it falls; a released tug hands the limb back to the animation.
                if (!_wasLifted) FadeInfluence(dt);
                if (_blend <= 0f)
                {
                    _wasLifted = false; LimpScale = 0f; _poseRolled = false;
                    Array.Clear(_influence, 0, Segments);
                }
            }
            else { _lift = 0f; _poseRolled = false; }
        }

        // Movement stops when enough limbs are gripped or the player is off the ground.
        MovementLocked = (gripped >= Math.Max(1, cfg.MinLimbsToHalt)) || _lift > 0.02f || (holding == 0 && _blend > 0.2f);

        Phase = holding == 0 ? (_blend > 0f ? HoldPhase.Releasing : HoldPhase.Idle)
            : _lift >= 0.98f ? HoldPhase.Suspended
            : _lift > 0.02f ? (_lift > previousLift ? HoldPhase.Rising : HoldPhase.Lowering)
            : (gripped < holding || maxGrip < 1f) ? HoldPhase.Gripping : HoldPhase.Tugging;
    }

    // ------------------------------------------------------------ how much of the body is simulated

    // Influence of a held limb on each segment while it is only being tugged (pelvis, lumbar, thoracic, chest, neck, head,
    // upper arms L/R, forearms, hands, thighs, shins, feet). The held limb is free; the spine leans a little; the rest of the
    // body keeps playing its animation, feet included, so the player can still walk and stand.
    static readonly float[] TugArm =  { .20f, .30f, .38f, .50f, .28f, .22f, 1f, .15f, 1f, .08f, 1f, .08f, .06f, .06f, .06f, .06f, 0f, 0f };
    static readonly float[] TugLeg =  { .60f, .42f, .30f, .22f, .12f, .10f, .10f, .10f, .08f, .08f, .08f, .08f, 1f, .30f, 1f, .10f, 1f, 0f };

    void UpdateInfluence(float dt, ReadOnlySpan<float> grip, float ease)
    {
        Span<float> tug = stackalloc float[Segments];
        tug.Clear();
        for (int limb = 0; limb < Limbs; limb++)
        {
            if (!_held[limb] || grip[limb] <= 0f) continue;
            bool right = !IsLeft(limb);
            for (int seg = 0; seg < Segments; seg++)
            {
                // The tables are written for the left limb; mirror them for the right.
                int mirrored = Mirror(seg, right);
                float weight = (IsForearm(limb) ? TugArm[mirrored] : TugLeg[mirrored]) * grip[limb];
                tug[seg] = Max(tug[seg], weight);
            }
        }
        for (int seg = 0; seg < Segments; seg++)
        {
            float target = Lerp(tug[seg], 1f, ease);
            // Rising with the grip, and falling at least as fast as a tentacle lets go, so nothing is left free when the pin goes.
            float rate = target > _influence[seg] ? dt / 0.25f : dt / 0.1f;
            _influence[seg] = MoveToward(_influence[seg], target, rate);
        }
    }

    void FadeInfluence(float dt)
    {
        for (int seg = 0; seg < Segments; seg++) _influence[seg] = MoveToward(_influence[seg], 0f, dt / 0.3f);
    }

    /// Swaps left and right segments (arms 6/7, 8/9, 10/11; legs 12/13, 14/15, 16/17) when the held limb is on the right.
    static int Mirror(int seg, bool right) => right && seg >= 6 ? seg ^ 1 : seg;

    // ------------------------------------------------------------ pose variety

    LiftPose RollPose(HoldConfig cfg, bool rich, bool pair, bool anklePair)
    {
        float v = Saturate(cfg.PoseVariety);
        ArmPose forced = cfg.Style == HoldStyle.Suspend ? cfg.Arms : ArmPose.Spread;
        LiftArchetype? forcedKind = cfg.Style == HoldStyle.Suspend && rich ? cfg.ForceKind : null;
        if (v <= 0.001f && forcedKind == null) return forced == ArmPose.Auto ? LiftPose.Identity : LiftPose.Identity with { Arms = forced };
        if (_rng == null || _seedUsed != cfg.PoseSeed)
        {
            _seedUsed = cfg.PoseSeed;
            _rng = cfg.PoseSeed != 0 ? new Random(cfg.PoseSeed) : new Random(unchecked(Environment.TickCount * 397) ^ (_rolls * 7919));
        }
        _rolls++;
        Random rng = _rng;
        float U(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
        float Sign() => rng.Next(2) == 0 ? -1f : 1f;
        const float deg = PI / 180f;

        LiftArchetype kind = LiftArchetype.Upright;
        if (cfg.Style == HoldStyle.PinToGround)
            kind = U(0f, 1f) < 0.5f * v ? LiftArchetype.OnTummy : LiftArchetype.OnBack;
        else if (rich)
        {
            // Hanging straight is always possible; the more variety, the more the body is taken somewhere else.
            float upright = 0.12f + 0.8f * (1f - v), back = 0.26f * v, tummy = 0.26f * v, inverted = 0.20f * v, side = 0.16f * v;
            float pick = U(0f, upright + back + tummy + inverted + side);
            kind = (pick -= upright) < 0f ? LiftArchetype.Upright
                 : (pick -= back) < 0f ? LiftArchetype.OnBack
                 : (pick -= tummy) < 0f ? LiftArchetype.OnTummy
                 : (pick -= inverted) < 0f ? LiftArchetype.Inverted
                 : LiftArchetype.OnSide;
        }

        if (forcedKind is { } chosen)
            kind = chosen;

        // Both wrists together overhead, or bound behind the back; otherwise the arms stay spread.
        bool behindOk = pair && anklePair;
        ArmPose arms = forced;
        if (arms == ArmPose.Auto)
        {
            float overhead = pair ? Saturate(cfg.OverheadChance) : 0f, behind = behindOk ? Saturate(cfg.BehindBackChance) : 0f, draw = U(0f, 1f);
            arms = draw < overhead ? ArmPose.Overhead : draw < overhead + behind ? ArmPose.BehindBack : ArmPose.Spread;
        }
        // Wrists tied behind the back carry nothing, so the legs hang the body: head down by both ankles, the bound arms just hang with it.
        bool bound = arms == ArmPose.BehindBack && behindOk;
        if (bound)
            kind = LiftArchetype.Inverted;   // whatever shape was asked for: any other would drop the body onto the floor

        float pitch = kind switch
        {
            LiftArchetype.OnBack => U(55f, 95f),
            LiftArchetype.OnTummy => -U(55f, 95f),
            LiftArchetype.Inverted => Sign() * U(150f, 180f),
            LiftArchetype.OnSide => U(-12f, 12f),
            _ => U(-10f, 10f) * v,
        };
        if (bound && kind == LiftArchetype.Inverted)
            pitch = Sign() * U(165f, 180f);
        float roll = kind == LiftArchetype.OnSide ? Sign() * U(60f, 95f) : U(-12f, 12f) * v * (rich ? 1f : 0f);
        float yaw = U(-40f, 40f) * v;
        return new LiftPose
        {
            Kind = kind,
            Pitch = pitch * deg,
            Roll = roll * deg,
            Yaw = yaw * deg,
            ArmSpread = Exp(U(-1.3f, 0.9f) * v),
            LegSpread = Exp(U(-0.9f, 0.9f) * v),
            ArmForward = U(-32f, 32f) * v * deg,
            LegForward = U(-20f, 20f) * v * deg,
            Asymmetry = U(-8f, 8f) * v * deg,
            HeightScale = 1f + U(-0.15f, 0.6f) * v,
            Arms = arms,
            WristGap = arms == ArmPose.Overhead ? U(0.085f, 0.15f) : U(0.07f, 0.12f),
            HandsForward = U(0f, 0.10f),
            BackHeight = U(0.34f, 0.46f),
            BackDepth = U(0.18f, 0.22f),
        };
    }

    /// Target anchor for each held limb from one consistent body layout (pelvis, body rotation, limb angles), so any combination of held limbs is feasible by construction. Three or more held: the body is posed whole and rotated rigidly into Pose by ease (lift progress); fewer: gravity decides the orientation. True when the templates already include the blend from where each limb was grabbed.
    bool ComputeTemplates(BodyMetrics m, HoldConfig cfg, float ease, Span<Vector3> templates)
    {
        int wrists = 0, ankles = 0;
        for (int i = 0; i < Limbs; i++)
            if (_held[i]) { if (IsForearm(i)) wrists++; else ankles++; }
        bool inverted = ankles > 0 && wrists == 0;
        bool rich = wrists + ankles >= 3;
        float splay = Math.Clamp(cfg.Splay, 0f, 1.5f);
        bool four = wrists == 2 && ankles == 2;
        const float deg = PI / 180f;
        LiftPose pose = _pose;
        float armBase = (four ? 48f : wrists == 2 ? 16f : 10f) * splay * deg * pose.ArmSpread;
        float legBase = (four ? 30f : (ankles == 2 && wrists == 0) ? 10f : 18f) * splay * deg * pose.LegSpread;

        float legLen = m.LegLength * 0.985f, armLen = m.ArmLength * 0.985f;
        Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw);
        ArmPose arms = wrists == 2 && cfg.Style == HoldStyle.Suspend ? pose.Arms : ArmPose.Spread;
        if (arms == ArmPose.BehindBack && ankles != 2)
            arms = ArmPose.Spread;   // the legs must carry the body, and a free leg would stick out stiffly
        ArmsInEffect = arms;

        if (cfg.Style == HoldStyle.PinToGround)
        {
            // Head toward the back of the player (-Z) and feet forward, so a standing body is taken down onto its back;
            // mirrored front to back when the body is to end up on its tummy.
            float arm = 40f * splay * deg * pose.ArmSpread, leg = 16f * splay * deg * pose.LegSpread;
            float zSign = pose.Kind == LiftArchetype.OnTummy ? -1f : 1f;
            for (int i = 0; i < Limbs; i++)
            {
                float s = IsLeft(i) ? 1f : -1f;
                Vector3 girdle = TentacleShoulderGirdle.ShoulderShift(PI - arm, m.ShoulderHalf, s);
                Vector3 local = IsForearm(i)
                    ? new Vector3(s * (m.ShoulderHalf + armLen * Sin(arm)) + girdle.X, 0.04f * m.Scale, -zSign * (m.PelvisToShoulder + girdle.Y + armLen * Cos(arm)))
                    : new Vector3(s * (m.HipHalf + legLen * Sin(leg)), 0.07f * m.Scale, zSign * legLen * Cos(leg));
                templates[i] = Vector3.Transform(local, yaw);
            }
            return false;
        }

        bool rotated = pose.Kind != LiftArchetype.Upright || Abs(pose.Pitch) + Abs(pose.Roll) > 1e-4f;
        if (rich && rotated)
        {
            ComputeRotatedTemplates(m, cfg, ease, arms, armBase, legBase, armLen, legLen, templates);
            return true;
        }

        // Pelvis height so that the lowest part of the body clears the ground by LiftHeight.
        float lift = cfg.LiftHeight * pose.HeightScale;
        float pelvisY = inverted ? m.PelvisToHeadTop + lift : legLen + m.AnkleToSole + lift;
        var pelvis = new Vector3(0f, pelvisY, 0f);

        for (int i = 0; i < Limbs; i++)
        {
            if (!_held[i]) { templates[i] = Vector3.Zero; continue; }
            float side = IsLeft(i) ? 1f : -1f;
            Vector3 local;
            if (IsForearm(i))
            {
                // Arms rise from the shoulder: nearly straight up when hung from the wrists, splayed for a spread pose.
                local = WristLocal(i, m, pose, arms, armBase, armLen);
            }
            else
            {
                // Hung by the ankles the legs rise from the pelvis (body head-down beneath); otherwise they splay down and out.
                float b = legBase + side * pose.Asymmetry, f = pose.LegForward;
                local = new Vector3(side * (m.HipHalf + legLen * Sin(b) * Cos(f)), (inverted ? 1f : -1f) * legLen * Cos(b), legLen * Sin(b) * Sin(f));
            }
            templates[i] = pelvis + Vector3.Transform(local, yaw);
        }
        return false;
    }

    /// Where a bound wrist is tied on the back: sideways (+ is left), height above the pelvis along the spine, and depth behind it, in metres.
    static Vector3 TieOffset(int limb, BodyMetrics m, LiftPose pose)
        => new((IsLeft(limb) ? 1f : -1f) * pose.WristGap * m.Scale * 0.5f, m.PelvisToShoulder * pose.BackHeight, pose.BackDepth * m.Scale);

    /// Where a held wrist goes, in the body's own frame (pelvis at the origin, +Y up the spine, +Z forward, +X left).
    static Vector3 WristLocal(int limb, BodyMetrics m, LiftPose pose, ArmPose arms, float armBase, float armLen)
    {
        float side = IsLeft(limb) ? 1f : -1f;
        switch (arms)
        {
            case ArmPose.Overhead:
            {
                // Both hands above the head, held together: the arms converge from the shoulders, just short of straight.
                float gap = pose.WristGap * m.Scale, forward = pose.HandsForward * m.Scale;
                // The shoulders ride up and in on their clavicles, so the hands reach higher than from the resting joint.
                Vector3 girdle = TentacleShoulderGirdle.ShoulderShift(PI * 0.94f, m.ShoulderHalf, side);
                float across = m.ShoulderHalf - Abs(girdle.X) - gap * 0.5f;
                float rise = Sqrt(Max(Square(0.1f * m.Scale), armLen * armLen - across * across - forward * forward));
                return new Vector3(side * gap * 0.5f, m.PelvisToShoulder + girdle.Y + rise, forward);
            }
            case ArmPose.BehindBack:
                // Both wrists together at the small of the back, a hand's width apart; the elbows fold behind the torso.
                return new Vector3(side * pose.WristGap * m.Scale * 0.5f, m.PelvisToShoulder * pose.BackHeight, -pose.BackDepth * m.Scale);
            default:
            {
                float a = armBase + side * pose.Asymmetry, f = pose.ArmForward;
                Vector3 girdle = TentacleShoulderGirdle.ShoulderShift(PI - Abs(a), m.ShoulderHalf, side);
                return new Vector3(side * (m.ShoulderHalf + armLen * Sin(a) * Cos(f)), m.PelvisToShoulder + armLen * Cos(a), armLen * Sin(a) * Sin(f)) + girdle;
            }
        }
    }

    /// A spread-eagle body, rotated as a whole about the pelvis and set down so its lowest point clears the ground.
    void ComputeRotatedTemplates(BodyMetrics m, HoldConfig cfg, float ease, ArmPose arms, float armBase, float legBase, float armLen, float legLen, Span<Vector3> templates)
    {
        LiftPose pose = _pose;
        Quaternion full = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, pose.Roll)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pose.Pitch);
        Quaternion turn = Quaternion.Slerp(Quaternion.Identity, full, ease);

        // The body in its own frame, pelvis at the origin, +Y up the spine and +Z forward.
        Span<Vector3> limb = stackalloc Vector3[Limbs];
        for (int i = 0; i < Limbs; i++)
        {
            float side = IsLeft(i) ? 1f : -1f;
            if (IsForearm(i))
            {
                limb[i] = WristLocal(i, m, pose, arms, armBase, armLen);
            }
            else
            {
                float b = legBase + side * pose.Asymmetry, f = pose.LegForward;
                limb[i] = new Vector3(side * (m.HipHalf + legLen * Sin(b) * Cos(f)), -legLen * Cos(b), legLen * Sin(b) * Sin(f));
            }
        }

        // Where the pelvis goes: the lowest point of the whole body in its final orientation clears the ground by LiftHeight
        // plus an allowance for the body sagging between its holds.
        float lowest = float.MaxValue;
        void Probe(Vector3 p) => lowest = Min(lowest, Vector3.Transform(p, full).Y);
        Probe(new Vector3(0f, m.PelvisToHeadTop, 0f));
        Probe(new Vector3(m.ShoulderHalf, m.PelvisToShoulder, 0f)); Probe(new Vector3(-m.ShoulderHalf, m.PelvisToShoulder, 0f));
        Probe(new Vector3(m.HipHalf, 0f, 0f)); Probe(new Vector3(-m.HipHalf, 0f, 0f));
        Probe(new Vector3(0f, 0f, -0.1f * m.Scale)); Probe(new Vector3(0f, 0f, 0.1f * m.Scale));
        for (int i = 0; i < Limbs; i++) Probe(limb[i] + (i >= 2 ? new Vector3(0f, -m.AnkleToSole, 0f) : default));
        float pelvisFinalY = cfg.LiftHeight * pose.HeightScale + 0.12f * m.Scale - lowest;
        float pelvisStandY = m.LegLength * 0.985f + m.AnkleToSole;
        var pelvis = new Vector3(0f, Lerp(pelvisStandY, pelvisFinalY, ease), 0f);

        // Each limb goes from where it was grabbed (relative to the standing pelvis) to its place in the spread body, in the
        // body's own frame, and the frame turns and rises as a whole.
        var standing = new Vector3(0f, pelvisStandY, 0f);
        for (int i = 0; i < Limbs; i++)
            templates[i] = _held[i] ? pelvis + Vector3.Transform(Vector3.Lerp(_capture[i] - standing, limb[i], ease), turn) : Vector3.Zero;
    }

    static float Square(float x) => x * x;

    static float MoveToward(float value, float target, float maxDelta)
        => value < target ? Min(target, value + maxDelta) : Max(target, value - maxDelta);

}
