namespace RealDebuffs.Effects.Framework.Anatomy;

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

/// The shape a ground pin takes: how far the body has been got down, and which part of it is still holding out.
public enum GroundShape
{
    Auto,
    /// Spread flat on the back or tummy (the original layout).
    Flat,
    /// Trunk and arms down, legs still up: feet off the floor on the back, shins raised on the tummy.
    LegsRaised,
    /// Hips down, upper body pushed up off the floor on the arms: propped from behind, or pressed up from face down.
    TorsoRaised,
    /// Shoulders and feet down, hips arched off the floor.
    HipsRaised,
    /// Brought down onto the knees, trunk upright.
    Kneeling,
    /// Forced forward onto hands and knees.
    HandsAndKnees,
}

/// The ways of being down on hands and knees.
public enum CrawlStyle { Tabletop, Stride, SatBack, BothArmsBehind, OneArmBehind }

/// How the legs are held in a lift once both ankles are gripped.
public enum LegStyle
{
    Auto,
    /// Each ankle out to its own side (the original layout).
    Apart,
    /// Ankles side by side.
    Together,
    /// Knees drawn up and shins folded back, a curled-up hang.
    Tucked,
    /// Thighs in line with the back, knees bent right up behind it: the ankles over the seat, by the hands bound there.
    Folded,
}

/// How a suspended body is moved about once it is up. The motion carries every anchor together, so the holds never fight.
public enum HoldMotion
{
    Auto,
    Still,
    /// A slow pendulum swing.
    Sway,
    /// Turned slowly one way and back.
    Twirl,
    /// Dipped and raised.
    Bounce,
    /// Carried by something alive: it drifts, settles and is hitched up again, no two moments alike, and each holder a little on its own.
    Carried,
}

public enum ArmPose
{
    Auto,
    /// Each wrist out to its own side (the original layout).
    Spread,
    /// Both wrists gathered together above the head.
    Overhead,
    /// Both wrists together at the small of the back, in any orientation.
    BehindBack,
}

/// One rolled lift: how the whole body is oriented while held (rotation about the pelvis) and how the limbs are spread. Identity reproduces the original fixed layout.
/// Keeps a held body facing the way it was caught. The character underneath may still be turned (a right-mouse drag, an
/// auto-face, a forced turn); the drawn, simulated body is computed against the latched rotation instead, so it stays put.
/// Once movement is free again it eases round to wherever the character now faces.
public struct FacingLatch
{
    Quaternion _held;
    Vector3 _position;
    bool _latched;
    const float ReturnSpeed = 4f; // radians per second
    const float TeleportDistance = 3f;

    public readonly bool Latched => _latched;

    /// locked: movement is currently stopped by the hold. active: the controller still has any part of the body.
    public Quaternion Update(float dt, Quaternion actual, Vector3 position, bool locked, bool active)
    {
        if (_latched && (!active || Vector3.DistanceSquared(position, _position) > TeleportDistance * TeleportDistance))
            _latched = false;
        _position = position;
        if (!_latched)
        {
            if (!(locked && active)) return actual;
            _latched = true;
            _held = actual;
            return _held;
        }

        if (!locked)
        {
            float angle = TentaclePoseMath.AngleBetween(_held, actual), most = ReturnSpeed * Math.Max(0f, dt);
            if (angle <= most || angle < 1e-3f) { _latched = false; return actual; }
            _held = Quaternion.Normalize(Quaternion.Slerp(_held, actual, most / angle));
        }

        return _held;
    }

    public void Reset() => _latched = false;
}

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
    public LegStyle Legs { get; init; }
    public HoldMotion Motion { get; init; }
    /// The shape of a ground pin (Auto on a lift).
    public GroundShape Ground { get; init; }
    /// Ground pins, both 0..1: how far into the shape (how high, or how far sunk), and a second variation on it (lean, knee bend or arm reach).
    public float GroundDepth { get; init; }
    public float GroundLean { get; init; }
    /// Ground pins: 0..1 picks among a shape's distinct ways (see CrawlStyle; knees drawn up when sat back), and -1..1
    /// how lopsided it is and toward which side.
    public float GroundStyle { get; init; }
    public float GroundSkew { get; init; }
    /// How much of its length each limb (left and right wrist, left and right ankle) gives up to a bent elbow or knee, 0..1.
    public Vector4 Bend { get; init; }
    /// Gap between the two gathered wrists, as a multiple of body scale: overhead, or at the small of the back.
    public float WristGap { get; init; }
    /// Overhead: how far in front of the shoulders the joined hands are held, as a multiple of body scale.
    public float HandsForward { get; init; }
    /// Behind the back: wrist height as a fraction of pelvis-to-shoulder, and how far behind the spine (multiple of body scale).
    public float BackHeight { get; init; }
    public float BackDepth { get; init; }
    /// Held down and struggling from the hips: how much less hard than most (0..1), and how much of the chest going along with them is held back (at 0 the trunk turns about the head).
    public float Milder { get; init; }
    public float ChestStays { get; init; }
    /// Kneeling: bowed over this many degrees further than the lean goes.
    public float GroundBow { get; init; }
    /// Lying down: where an arm that nothing holds is stretched out to, from its shoulder, in arm lengths (X outward, Y up, Z as the layouts have it); zero leaves it be.
    public Vector3 ReachL { get; init; }
    public Vector3 ReachR { get; init; }
    /// Everything that is held is gathered in one place above, and the body slung beneath it.
    public bool Slung { get; init; }

    public static LiftPose Identity => new()
    {
        Kind = LiftArchetype.Upright, ArmSpread = 1f, LegSpread = 1f, HeightScale = 1f,
        Arms = ArmPose.Spread, Legs = LegStyle.Apart, Motion = HoldMotion.Still, WristGap = 0.09f, HandsForward = 0.04f, BackHeight = 0.4f, BackDepth = 0.2f,
    };

    public override string ToString()
    {
        const float deg = 180f / PI;
        if (Ground != GroundShape.Auto)
            return $"{Ground} on the ground ({Kind}, depth {GroundDepth:F2}, lean {GroundLean:F2}, yaw {Yaw * deg:F0}°, arms {Arms} ×{ArmSpread:F2}, legs ×{LegSpread:F2})";
        return $"{Kind} (pitch {Pitch * deg:F0}°, roll {Roll * deg:F0}°, yaw {Yaw * deg:F0}°, arms {Arms} ×{ArmSpread:F2}, legs {Legs} ×{LegSpread:F2}, {Motion})";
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
    public float ArmLength, ArmLengthL, ArmLengthR, LegLength;
    /// Side-specific shoulder-to-wrist reach. Limb indices 0/1 are left/right; falls back to ArmLength for older/default metrics.
    public float ArmLengthFor(int limb)
    {
        float side = (limb & 1) == 0 ? ArmLengthL : ArmLengthR;
        return side > 1e-4f ? side : ArmLength;
    }
    /// Hip to knee, and knee to ankle.
    public float ThighLength, ShinLength;
    /// Pelvis to shoulder height along the spine.
    public float PelvisToShoulder;
    /// Pelvis to the middle of the back along the spine: where a body with its arms tied is supported.
    public float PelvisToMidBack;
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
            ArmLengthL = Dist(j, BodyJoint.ShoulderL, BodyJoint.ElbowL) + Dist(j, BodyJoint.ElbowL, BodyJoint.WristL),
            ArmLengthR = Dist(j, BodyJoint.ShoulderR, BodyJoint.ElbowR) + Dist(j, BodyJoint.ElbowR, BodyJoint.WristR),
            ArmLength = 0.5f * (Dist(j, BodyJoint.ShoulderL, BodyJoint.ElbowL) + Dist(j, BodyJoint.ElbowL, BodyJoint.WristL)
                + Dist(j, BodyJoint.ShoulderR, BodyJoint.ElbowR) + Dist(j, BodyJoint.ElbowR, BodyJoint.WristR)),
            LegLength = 0.5f * (Dist(j, BodyJoint.HipL, BodyJoint.KneeL) + Dist(j, BodyJoint.KneeL, BodyJoint.AnkleL)
                + Dist(j, BodyJoint.HipR, BodyJoint.KneeR) + Dist(j, BodyJoint.KneeR, BodyJoint.AnkleR)),
            ShoulderHalf = shoulderWidth * 0.5f,
            HipHalf = Dist(j, BodyJoint.HipL, BodyJoint.HipR) * 0.5f,
            ThighLength = 0.5f * (Dist(j, BodyJoint.HipL, BodyJoint.KneeL) + Dist(j, BodyJoint.HipR, BodyJoint.KneeR)),
            ShinLength = 0.5f * (Dist(j, BodyJoint.KneeL, BodyJoint.AnkleL) + Dist(j, BodyJoint.KneeR, BodyJoint.AnkleR)),
        };
        float spine = Dist(j, BodyJoint.Pelvis, BodyJoint.Spine1) + Dist(j, BodyJoint.Spine1, BodyJoint.Spine2) + Dist(j, BodyJoint.Spine2, BodyJoint.Chest);
        m.PelvisToMidBack = Dist(j, BodyJoint.Pelvis, BodyJoint.Spine1) + Dist(j, BodyJoint.Spine1, BodyJoint.Spine2);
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
    public readonly int MinLimbsToHalt = 2;
    /// How far the lowest part of the body ends up above the ground.
    public float LiftHeight = 0.55f;
    /// Yalms on top of that, the same for every pose.
    public float LiftExtra;
    public float LiftSeconds = 3.2f;
    /// Lifted in two long pulls, the arms ahead of the legs, rather than in one smooth rise.
    public bool Hauled;
    /// Which way Carried wanders and when it hitches; another number, another lift.
    public int MotionSeed;
    public readonly float GripSeconds = 0.5f;
    /// Sideways/outward pull on a held limb before the player is lifted (yalms, scaled by body size).
    public readonly float TugDistance = 0.30f;
    public float MaxAnchorSpeed = 1.8f;
    /// How long a lifted body is left to fall and lie before it begins to get up.
    public float FallSeconds = 0.9f;
    /// How long it takes to get back to the animation, and to get up again after having been lifted or taken down.
    public float BlendOutSeconds = 0.6f;
    /// 0 = limbs hang straight, 1 = fully splayed when four are held.
    public readonly float Splay = 1f;
    /// 0 = always the same pose; 1 = anything from upright to inverted, on the back, tummy or side, with varied spread.
    public float PoseVariety = 0.85f;
    /// Forces the overall shape of a lift of three or more limbs instead of rolling it (null = roll).
    public LiftArchetype? ForceKind;
    /// How the arms are held when both wrists are gripped; Auto rolls it for each lift from the two chances below.
    /// BehindBack also needs both ankles gripped: the wrists are tied to the back and carry nothing (a body hung from them would need its shoulders hyper-extended). Head down, the legs carry it; in every other orientation the coils round the bound forearms also bear on the back and carry it there. With only one ankle held the free leg would stick out stiffly at its hip stop, so that case keeps the arms spread.
    public ArmPose Arms = ArmPose.Auto;
    /// The shape of a ground pin; Auto rolls it (flat is the only outcome at zero variety). Everything but Flat needs all four limbs, except LegsRaised, which needs both ankles. A shape the held limbs or a forced arm style cannot make falls back to Flat.
    public GroundShape GroundShape = GroundShape.Auto;
    /// Size of the hip and chest heaves on the ground, as a multiple; the Struggle setting switches and scales it too.
    public float GroundStruggle = 1f;
    /// How much quicker than usual those come, as a multiple: trying to get free.
    public float GroundHaste = 1f;
    /// A body on the ground heaves from the shoulders, as if to sit up, and leaves its hips where they are.
    public bool ChestLed;
    /// Held down, it fights in bouts from the hips, wrenched from side to side, with the arms and legs pulled in against what holds them; the chest and head stay about where they are.
    public bool HipLed;
    /// Stuck in something thick rather than held: it heaves up slowly out of it and is drawn back down.
    public bool Mired;
    /// Picks the pose for the limbs held (a bit for each) in place of rolling one.
    public Func<int, LiftPose>? Choose;
    /// Auto picks per lift (needs both ankles for anything but Apart).
    public LegStyle LegStyle = LegStyle.Auto;
    /// Auto picks per lift; MotionStrength scales how far it travels.
    public HoldMotion Motion = HoldMotion.Still;
    public float MotionStrength = 1f;
    /// In Auto, the chance that a pair of gripped wrists is gathered overhead, or held together behind the back (the rest stay spread).
    public readonly float OverheadChance = 0.3f, BehindBackChance = 0.2f;
    /// 0 = a different pose every time; any other value repeats the same sequence of poses (for testing).
    public int PoseSeed;
    /// Longest a tentacle spends walking a limb back to its animation before it lets go regardless.
    public readonly float ReleaseSeconds = 1.0f;
    /// Increase to roll a new pose right now, even while lifted.
    public int RerollRequest;
}

public struct LimbHoldInput
{
    /// True once the tentacle has actually closed its grip on the limb.
    public bool Holding;
    public Vector3 RootWorld;
    /// The holder says itself how far (yalms, world) it is dragging the limb from where the animation wants it. The limb then goes on
    /// walking with its animation, dragged; without this it is tugged in a fixed rhythm from where it was caught.
    public bool Directed;
    public Vector3 Pull;
}

/// Decides, every frame, what the held limbs are tugged or lifted toward. Anchors depend only on the player's frame, the body's proportions, the root positions and time, never on the coil or the posed limb, so there is no feedback loop.
public sealed class TentacleHoldController
{
    public const int Limbs = 4; // 0 forearm L, 1 forearm R, 2 shin L, 3 shin R
    /// Index in Holds of the extra grip on the middle of the back, used while a bound body is not hanging by its legs.
    public const int BackSupport = Limbs;
    /// Index in Holds of the soft support under the pelvis, used by ground shapes that keep the hips up.
    public const int HipSupport = Limbs + 1;
    /// Index in Holds of the left knee's guide (the right follows), used by the two shapes that rest on the knees.
    public const int KneeSupport = Limbs + 2;
    const int Supports = 4; // back, hips, left knee, right knee
    static readonly BodyJoint[] SupportJoint = { BodyJoint.Spine2, BodyJoint.Pelvis, BodyJoint.KneeL, BodyJoint.KneeR };
    public const int HoldCount = Limbs + Supports;

    public HoldConfig Config { get; set; } = new();

    readonly bool[] _held = new bool[Limbs];
    readonly float[] _gripTime = new float[Limbs];
    readonly Vector3[] _capture = new Vector3[Limbs];     // player-local, at the moment the grip began
    readonly Vector3[] _anchorLocal = new Vector3[Limbs]; // speed-limited, player-local
    readonly SuspensionHold[] _holds = new SuspensionHold[HoldCount];
    // Supports (see SupportJoint), player-local.
    readonly Vector3[] _supportTarget = new Vector3[Supports], _supportAnchor = new Vector3[Supports];
    readonly bool[] _hasSupportTarget = new bool[Supports];
    readonly float[] _supportStrength = new float[Supports];
    int _supportLimbs = 0b0011;   // bit per limb whose grip the supports wait for
    float _struggleTime;
    readonly Writhe _writhe = new();
    /// Radians the shoulders are wrung round against the hips by a struggle on the ground.
    public float Twist { get; private set; }
    int _tiedWrists;         // bit per wrist that this shape binds behind the back on its own (the other arm stays free)
    bool _armsLed;           // the wrists' templates already lead from where they were caught, round the body
    bool _supportHips;       // in the air: the knee guides hold the hip joints instead
    bool _supportShoulders;  // on the way down to lying flat: the knee guides hold the shoulders level instead
    bool _supportQuick;      // slung face up it must be laid back before the limbs drag it over forward
    bool _supportHigh;       // the back support holds the chest itself, for shapes whose shoulders are off the floor
    readonly bool[] _wasTied = new bool[Limbs];
    readonly bool[] _ridden = new bool[Limbs];   // the anchor is being carried along by the animation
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
    // A different ground pose waiting for the body to be hauled back up. Sliding the anchors of a body that is already down
    // straight across to another shape wrings it, sometimes for good; going down from upright is the path that works.
    LiftPose? _next;
    HoldStyle _rolledStyle;   // the style _pose was chosen for
    const float RepositionAbove = 0.5f; // below this the body is still near upright and takes a new shape directly
    // The orientation the laid-out body currently has. It follows the rolled pose at a limited rate, so a re-roll (or a grip
    // coming and going) turns the whole set of anchors rigidly instead of sending each one off on its own straight line,
    // which would wring the body between them until it snapped through.
    Quaternion _turnNow = Quaternion.Identity;
    bool _turnHas;
    float _dt;
    const float TurnSpeed = 1.5f; // radians per second
    // Overhead and behind the back are a long way apart; in the air, arms change between them by way of out-to-the-sides.
    ArmPose _armsShown = ArmPose.Spread;
    float _armsVia;
    const float ViaSpreadSeconds = 1.2f;
    float _motionTime;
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
    /// How hard the body is struggling, 0..1 (the solver's setting); drives the heaving of a ground pin.
    public float Struggle { get; set; } = 0.3f;
    /// Being hauled up on the way to another ground pose.
    public bool Repositioning => _next != null;
    /// How far the struggle is heaving the body right now, in metres.
    public float Heave { get; private set; }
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
        _struggleTime = 0f; Heave = 0f; _writhe.Reset();
        Array.Clear(_held, 0, Limbs);
        Array.Clear(_gripTime, 0, Limbs);
        Array.Clear(_holds);
        Array.Clear(_supportStrength); Array.Clear(_wasTied); Array.Clear(_ridden);
        _turnHas = false; _armsShown = ArmPose.Spread; _armsVia = 0f;
        _motionTime = 0f;
        _lift = 0f; _blend = 0f; _releaseTime = 0f; _wasLifted = false;
        Array.Clear(_influence, 0, Segments);
        Array.Clear(_letting, 0, Limbs); Array.Clear(_letGoTime, 0, Limbs); Array.Clear(_gripAtLetGo, 0, Limbs);
        _pose = LiftPose.Identity; _next = null; _poseRolled = false; _rerollSeen = 0; ArmsInEffect = ArmPose.Spread;
        LimpScale = 0f; MovementLocked = false; GrippedCount = 0; Phase = HoldPhase.Idle;
    }

    /// Advances the hold. limbEndWorld is each held joint's (wrist or ankle) world position, which starts a grip; animatedEndWorld is where the animation alone has them, and a limb being let go of drifts back there.
    public void Update(float dt, PlayerFrame player, BodyMetrics body, ReadOnlySpan<LimbHoldInput> input, ReadOnlySpan<Vector3> limbEndWorld,
        ReadOnlySpan<Vector3> animatedEndWorld = default)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        _dt = dt;
        _struggleTime += dt;
        Heave = Twist = 0f; // only a ground pin sets it; left over from one, it would read as heaving for ever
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
                _letting[i] = false; _ridden[i] = false;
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
        float liftTarget = eligible && _next == null ? 1f : 0f;
        float liftRate = liftTarget > _lift ? 1f / Max(0.2f, cfg.LiftSeconds) : 1f / Max(0.2f, cfg.LiftSeconds * 0.7f);
        float previousLift = _lift;
        _lift = MoveToward(_lift, liftTarget, liftRate * dt);
        bool hauled = cfg.Hauled && cfg.Style == HoldStyle.Suspend;
        float ease = hauled ? Pulls(_lift) : TentaclePoseMath.SmoothStep(0f, 1f, _lift);

        int wristsHeld = 0, anklesHeld = 0;
        for (int i = 0; i < Limbs; i++)
            if (_held[i]) { if (IsForearm(i)) wristsHeld++; else anklesHeld++; }
        bool rich = wristsHeld + anklesHeld >= 3;
        int armKey = (wristsHeld == 2 ? 1 : 0) | (anklesHeld == 2 ? 2 : 0);
        // A grip lost under a ground pin is not a reason to choose again: the body keeps its shape if what is left can
        // still make it, and otherwise sags flat the way it was facing.
        if (cfg.Style == HoldStyle.PinToGround && _poseRolled && (armKey & ~_armKey) == 0 && armKey != _armKey && cfg.RerollRequest == _rerollSeen)
        {
            _armKey = armKey;
            _poseRich = rich;
            _next = null;
            if (!CanMake(_pose.Ground, _pose.Arms, (armKey & 1) != 0, (armKey & 2) != 0))
                _pose = _pose with { Ground = GroundShape.Flat, Kind = _pose.Kind == LiftArchetype.Upright ? LiftArchetype.OnTummy : _pose.Kind };
        }
        bool restyled = _poseRolled && cfg.Style != _rolledStyle;
        if (eligible && (!_poseRolled || restyled || rich != _poseRich || armKey != _armKey || cfg.RerollRequest != _rerollSeen))
        {
            LiftPose rolled = cfg.Choose != null ? cfg.Choose(HeldMask) : RollPose(cfg, rich, (armKey & 1) != 0, (armKey & 2) != 0);
            if (_poseRolled && !restyled && cfg.Style == HoldStyle.PinToGround && _lift > RepositionAbove && (rolled.Ground != _pose.Ground || rolled.Kind != _pose.Kind))
                _next = rolled;
            else { _pose = rolled; _next = null; }
            _poseRolled = true;
            _rolledStyle = cfg.Style;
            _poseRich = rich;
            _armKey = armKey;
            _rerollSeen = cfg.RerollRequest;
        }
        if (_next is { } next && (_lift <= 0.02f || cfg.Style != HoldStyle.PinToGround))
        {
            _pose = next;
            _next = null;
        }

        if (holding + letting > 0)
        {
            _releaseTime = 0f;
            _blend = MoveToward(_blend, 1f, dt / 0.35f);
            if (_lift > 0.15f) _wasLifted = true;
            Span<Vector3> templates = stackalloc Vector3[Limbs];
            bool inBodyFrame;
            if (hauled && _lift < 1f && wristsHeld > 0 && anklesHeld > 0)
            {
                // legs brought up as fast as the arms would shove the body on past where it is going to hang
                Span<Vector3> later = stackalloc Vector3[Limbs];
                ComputeTemplates(body, cfg, Pulls(Saturate((_lift - 0.22f) / 0.78f)), later);
                inBodyFrame = ComputeTemplates(body, cfg, Pulls(Saturate(_lift / 0.86f)), templates);
                for (int i = 0; i < Limbs; i++) if (!IsForearm(i)) templates[i] = later[i];
            }
            else inBodyFrame = ComputeTemplates(body, cfg, ease, templates);
            ApplyMotion(dt, body, cfg, ease, templates);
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
                float own = !hauled || wristsHeld == 0 || anklesHeld == 0 ? ease : IsForearm(i) ? Pulls(Saturate(_lift / 0.86f)) : Pulls(Saturate((_lift - 0.22f) / 0.78f));
                Vector3 wanted = inBodyFrame || _armsLed && IsForearm(i) ? templates[i] + tug : Vector3.Lerp(_capture[i] + tug, templates[i], own);
                bool tied = IsForearm(i) && (ArmsInEffect == ArmPose.BehindBack || (_next == null && (_tiedWrists & (1 << i)) != 0));
                // A wrist coming untied starts from where it actually is, not from the unused point its anchor had wandered to.
                if (_wasTied[i] && !tied && i < limbEndWorld.Length) _anchorLocal[i] = ToLocal(limbEndWorld[i]);
                _wasTied[i] = tied;
                // Speed-limited follow: adding or losing a tentacle can never teleport a limb.
                if (input[i].Directed && ease <= 0f && i < animatedEndWorld.Length)
                {
                    Vector3 home = ToLocal(animatedEndWorld[i]);
                    if (_ridden[i]) _anchorLocal[i] += home - _homePrev[i];
                    _ridden[i] = true;
                    _homePrev[i] = home; _capture[i] = home;
                    wanted = home + Vector3.Transform(input[i].Pull, toLocal) * grip[i];
                }
                else _ridden[i] = false;
                Vector3 step = wanted - _anchorLocal[i];
                float maxStep = cfg.MaxAnchorSpeed * scale * dt;
                float len = step.Length();
                _anchorLocal[i] = len > maxStep && len > 1e-6f ? _anchorLocal[i] + step * (maxStep / len) : wanted;
                _holds[i] = new SuspensionHold
                {
                    Active = true, Joint = JointOf(i), Anchor = ToWorld(_anchorLocal[i]), Grip = grip[i],
                    TiedToBack = tied, TieOffset = tied ? TieOffset(i, body, _pose) : default, TieHangs = tied && cfg.Style == HoldStyle.Suspend,
                };
            }
            UpdateSupports(dt, player, grip, ease);
            LimpScale = Lerp(0.18f * maxGrip, 1f, ease);
            UpdateInfluence(dt, grip, ease);
        }
        else
        {
            Array.Clear(_holds);
            Array.Clear(_supportStrength); Array.Clear(_wasTied);
            _turnHas = false; _armsShown = ArmPose.Spread; _armsVia = 0f;
            _next = null;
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
                    _wasLifted = false; LimpScale = 0f; _poseRolled = false; _next = null;
                    Array.Clear(_influence, 0, Segments);
                }
            }
            else { _lift = 0f; _poseRolled = false; _next = null; }
        }

        // Movement stops when enough limbs are gripped or the player is off the ground.
        MovementLocked = (gripped >= Math.Max(1, cfg.MinLimbsToHalt)) || _lift > 0.02f || (holding == 0 && _blend > 0.2f);

        Phase = holding == 0 ? (_blend > 0f ? HoldPhase.Releasing : HoldPhase.Idle)
            : _lift >= 0.98f ? HoldPhase.Suspended
            : _lift > 0.02f ? (_lift > previousLift ? HoldPhase.Rising : HoldPhase.Lowering)
            : (gripped < holding || maxGrip < 1f) ? HoldPhase.Gripping : HoldPhase.Tugging;
    }

    /// Progress 0..1 of a load hauled up hand over hand.
    static float Pulls(float x) { float q = TentaclePoseMath.SmoothStep(0f, 1f, x); return q - 0.5f * Sin(Tau * 2f * q) / (Tau * 2f); }

    /// Something that wanders without repeating, about -1..1; each lane goes its own way. It never turns sharply.
    static float Wander(float t, int lane, int seed)
    {
        float h = seed * 0.618f + lane * 2.399f;
        return 0.52f * Sin(t * 0.83f + 5.1f * h + 0.9f * Sin(t * 0.21f + h)) + 0.31f * Sin(t * 1.37f + 3.7f * h) + 0.17f * Sin(t * 2.23f + 7.3f * h);
    }

    /// Now and then the holders take a better grip and hitch their load up: quick to rise, slow to sag. 0..1.
    static float Hitch(float t, int seed)
    {
        float sum = 0f, at = 1.4f + 1.8f * Frac(Sin(seed * 4.1414f) * 43758.547f);
        for (int i = 0; i < 12 && at < t; i++)
        {
            float x = t - at, h = Frac(Sin(seed * 12.9898f + i * 78.233f) * 43758.547f);
            sum += (0.55f + 0.45f * h) * TentaclePoseMath.SmoothStep(0f, 0.9f, x) * (1f - TentaclePoseMath.SmoothStep(0.9f, 3.4f, x));
            at += 2.9f + 3.1f * h;
        }
        return Min(1f, sum);
    }
    static float Frac(float x) => x - Floor(x);

    /// Moves the anchors of a lifted body together: one rigid motion, so that no hold pulls hard against another.
    void ApplyMotion(float dt, BodyMetrics m, HoldConfig cfg, float ease, Span<Vector3> templates)
    {
        HoldMotion motion = cfg.Motion != HoldMotion.Auto ? cfg.Motion : _pose.Motion;
        float strength = Saturate(cfg.MotionStrength * 0.5f) * 2f; // 0..2
        if (cfg.Style != HoldStyle.Suspend || motion is HoldMotion.Still or HoldMotion.Auto || strength <= 0f || _lift < 0.5f)
        {
            _motionTime = 0f;
            return;
        }

        _motionTime += dt;
        // Grows from nothing over the first seconds in the air, and vanishes with the lift.
        int seed = cfg.MotionSeed;
        float t = _motionTime, k = strength * ease * TentaclePoseMath.SmoothStep(0f, 3f, t), s = m.Scale;
        Vector3 offset = Vector3.Zero;
        Quaternion twist = Quaternion.Identity;
        switch (motion)
        {
            case HoldMotion.Sway:
                offset = new Vector3(0.20f * Sin(t * 1.35f), 0.02f * (1f - Cos(t * 2.7f)), 0.11f * Sin(t * 0.85f + 1f)) * (k * s);
                break;
            case HoldMotion.Twirl:
                twist = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.65f * k * Sin(t * 0.55f));
                break;
            case HoldMotion.Bounce:
                offset = new Vector3(0f, 0.11f * Sin(t * 2.6f), 0f) * (k * s);
                break;
            case HoldMotion.Carried:
                offset = new Vector3(0.085f * Wander(t * 0.8f, 0, seed), 0.020f * Wander(t * 0.7f, 1, seed) + 0.060f * Hitch(t, seed), 0.065f * Wander(t * 0.7f, 2, seed)) * (k * s);
                twist = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (_pose.Motion == HoldMotion.Twirl ? 0.55f : 0.13f) * k * Wander(t * 0.55f, 3, seed)) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.035f * k * Wander(t * 0.6f, 4, seed));
                // in bouts it fights: limbs are wrenched in against what holds them, one side and then the other, and drawn out again
                Vector3 middle = Vector3.Zero; int n = 0;
                for (int i = 0; i < Limbs; i++) if (_held[i]) { middle += templates[i]; n++; }
                float bout = Max(0f, Sin(t * 1.45f + 1.3f * Sin(t * 0.53f) + seed)), hard = 0.13f * Saturate(Struggle) * bout * bout * bout * k * s;
                for (int i = 0; i < Limbs && n > 1; i++)
                    if (_held[i] && !(IsForearm(i) && ArmsInEffect == ArmPose.BehindBack)) templates[i] += TentaclePoseMath.NormalizeOr(middle / n - templates[i], Vector3.Zero) * (hard * (0.55f + 0.45f * Sin(t * 5.2f + (i is 0 or 3 ? 0f : PI))));
                for (int i = 0; i < Limbs; i++)
                    templates[i] += new Vector3(Wander(t, 5 + i * 3, seed), 0.8f * Wander(t * 1.1f, 6 + i * 3, seed), Wander(t * 0.9f, 7 + i * 3, seed)) * (0.022f * k * s);
                break;
        }

        for (int i = 0; i < Limbs; i++) templates[i] = Vector3.Transform(templates[i], twist) + offset;
        for (int i = 0; i < Supports; i++) _supportTarget[i] = Vector3.Transform(_supportTarget[i], twist) + offset;
    }

    /// Soft holds on the trunk and knees. Bound arms carry nothing, so unless the legs are doing it (head down) the body needs holding
    /// at the back, whether to carry it in the air or to keep it down on the ground. Ground shapes that are not flat also use
    /// these, standing for the effort that keeps the hips or chest off the floor, and to say which way the knees go down. The grip grows with the lift; the solver
    /// starts each pin where the body is and brings it to the anchor at a limited speed.
    void UpdateSupports(float dt, PlayerFrame player, ReadOnlySpan<float> grip, float ease)
    {
        float weakest = 1f;
        bool letting = false;
        for (int limb = 0; limb < Limbs; limb++)
        {
            if ((_supportLimbs & (1 << limb)) == 0) continue;
            weakest = Min(weakest, grip[limb]);
            letting |= _letting[limb];
        }
        for (int i = 0; i < Supports; i++)
        {
            bool wanted = _hasSupportTarget[i] && !letting;
            // A knee is only guided: left rigid it would fight the ankle grip for the shin.
            // The hips come first: drawn down together with everything else, the trunk can get there ahead of them and trap
            // them on the floor (under an upright chest, or between planted feet).
            float early = _supportQuick ? Min(1f, ease * 8f) : i == 1 || Config.HipLed && (i == 0 || _supportShoulders) ? Min(1f, ease * 2.5f) : ease;
            // Being hauled back up to change pose, the supports stay firm all the way to the top.
            if (_next != null) early = 1f;
            float strength = wanted ? weakest * early * (i >= 2 && !_supportQuick ? 0.6f : 1f) : 0f;
            // Eased both ways: a pose that stops needing the support hands the weight over instead of dropping it in one frame.
            _supportStrength[i] = MoveToward(_supportStrength[i], strength, dt / (_supportQuick ? 0.15f : 0.6f));
            if (_supportStrength[i] <= 0.001f)
            {
                _holds[Limbs + i] = default;
                continue;
            }

            // While fading out it stays where it was: the target now belongs to a different pose.
            if (wanted) _supportAnchor[i] = _supportTarget[i];
            _holds[Limbs + i] = new SuspensionHold
            {
                Active = true, Joint = i == 0 && _supportHigh ? BodyJoint.Chest : i >= 2 && _supportShoulders ? (i == 2 ? BodyJoint.ShoulderL : BodyJoint.ShoulderR) : i >= 2 && _supportHips ? (i == 2 ? BodyJoint.HipL : BodyJoint.HipR) : SupportJoint[i], Grip = _supportStrength[i],
                Anchor = player.Position + Vector3.Transform(_supportAnchor[i], player.Rotation),
            };
        }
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
        ArmPose forced = cfg.Arms;
        LiftArchetype? forcedKind = cfg.Style == HoldStyle.Suspend && rich ? cfg.ForceKind : null;
        bool pinned = cfg.Style == HoldStyle.PinToGround;
        if (v <= 0.001f && forcedKind == null && (!pinned || cfg.GroundShape is GroundShape.Auto or GroundShape.Flat))
            return LiftPose.Identity with
            {
                Ground = pinned ? GroundShape.Flat : GroundShape.Auto,
                Arms = forced == ArmPose.Auto ? ArmPose.Spread : forced,
                Legs = cfg.LegStyle == LegStyle.Auto || !anklePair ? LegStyle.Apart : cfg.LegStyle,
            };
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
        bool bound = arms == ArmPose.BehindBack && behindOk;
        // Pinned to the ground with the arms tied goes face down: lying on the bound hands would bury them.
        if (bound && cfg.Style == HoldStyle.PinToGround)
            kind = LiftArchetype.OnTummy;

        float pitch = kind switch
        {
            LiftArchetype.OnBack => U(55f, 95f),
            LiftArchetype.OnTummy => -U(55f, 95f),
            LiftArchetype.Inverted => Sign() * U(150f, 180f),
            LiftArchetype.OnSide => U(-12f, 12f),
            _ => U(-10f, 10f) * v,
        };
        if (bound && kind == LiftArchetype.Inverted)
            pitch = Sign() * U(165f, 180f);   // hung by the ankles with no help from the arms: close to straight down
        float roll = kind == LiftArchetype.OnSide ? Sign() * U(60f, 95f) : U(-12f, 12f) * v * (rich ? 1f : 0f);
        float yaw = U(-40f, 40f) * v;
        var rolled = new LiftPose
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

        // These are drawn last, so the rest of a seed's pose is the same whatever they come out as.
        float legDraw = U(0f, 1f), motionDraw = U(0f, 1f);
        LegStyle legs = cfg.LegStyle != LegStyle.Auto ? cfg.LegStyle
            : legDraw < 0.22f * v ? LegStyle.Together : legDraw < 0.40f * v ? LegStyle.Tucked : LegStyle.Apart;
        // Hung by the ankles the body's weight straightens the knees, so a tuck can only be had when something else carries it.
        if (!anklePair || (legs == LegStyle.Tucked && kind == LiftArchetype.Inverted)) legs = LegStyle.Apart;
        HoldMotion motion = motionDraw >= 0.6f * v ? HoldMotion.Still
            : (HoldMotion)((int)HoldMotion.Sway + Math.Min(2, (int)(motionDraw / (0.6f * v) * 3f)));
        rolled = rolled with { Legs = legs, Motion = motion };
        if (!pinned) return rolled;

        // The shape is chosen first and the arms fitted to it: drawn the other way round, the arm styles that need the hands
        // free would rule half the shapes out and most pins would come out flat. A forced arm style still limits the shapes.
        GroundShape shape = RollGroundShape(cfg.GroundShape, v, cfg.Arms == ArmPose.Auto ? ArmPose.Spread : arms, pair, anklePair, U(0f, 1f));
        if (cfg.Arms == ArmPose.Auto && !CanMake(shape, arms, pair, anklePair))
            arms = ArmPose.Spread;
        // Which way up the shape goes. Bound arms go face down wherever that is possible; upright and face-up shapes keep clear of them by design.
        LiftArchetype facing = shape switch
        {
            GroundShape.Kneeling => LiftArchetype.Upright,
            GroundShape.HandsAndKnees => LiftArchetype.OnTummy,
            _ => rolled.Kind,
        };
        return rolled with
        {
            Arms = arms, WristGap = arms == rolled.Arms ? rolled.WristGap : 0.09f, Kind = facing, Pitch = 0f, Roll = 0f, Motion = HoldMotion.Still, Legs = LegStyle.Apart, Ground = shape,
            GroundDepth = Lerp(0.5f, U(0f, 1f), Min(1f, v * 1.2f)), GroundLean = Lerp(0.5f, U(0f, 1f), Min(1f, v * 1.2f)),
            GroundStyle = v > 0.001f ? U(0f, 1f) : 0f, GroundSkew = U(-1f, 1f) * Min(1f, v * 1.2f),
        };
    }

    /// Whether the held limbs can make this ground shape with these arms.
    static bool CanMake(GroundShape shape, ArmPose arms, bool wristPair, bool anklePair) => shape switch
    {
        GroundShape.LegsRaised => anklePair,
        GroundShape.Kneeling => wristPair && anklePair,
        // The hands are on the floor, out to the sides. (A bridge with the wrists gathered overhead never came to rest.)
        GroundShape.TorsoRaised or GroundShape.HandsAndKnees or GroundShape.HipsRaised => wristPair && anklePair && arms == ArmPose.Spread,
        _ => true,
    };

    /// Picks among the shapes that can be made; flat always can, and takes everything at zero variety.
    static GroundShape RollGroundShape(GroundShape forced, float variety, ArmPose arms, bool wristPair, bool anklePair, float draw)
    {
        if (forced != GroundShape.Auto)
            return CanMake(forced, arms, wristPair, anklePair) ? forced : GroundShape.Flat;

        ReadOnlySpan<(GroundShape Shape, float Weight)> choices =
        [
            (GroundShape.Flat, 0.18f), (GroundShape.Kneeling, 0.22f), (GroundShape.LegsRaised, 0.18f),
            (GroundShape.TorsoRaised, 0.16f), (GroundShape.HipsRaised, 0.14f), (GroundShape.HandsAndKnees, 0.12f),
        ];
        float Weight((GroundShape Shape, float Weight) c)
            => !CanMake(c.Shape, arms, wristPair, anklePair) ? 0f : c.Shape == GroundShape.Flat ? c.Weight + Square(1f - variety) : c.Weight * variety;

        float total = 0f;
        foreach (var c in choices) total += Weight(c);
        float pick = draw * total;
        foreach (var c in choices)
            if ((pick -= Weight(c)) < 0f) return c.Shape;
        return GroundShape.Flat;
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

        // Each wrist template below uses its own measured shoulder-to-wrist reach.
        float legLen = m.LegLength * 0.985f;
        Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw);
        Array.Clear(_hasSupportTarget);
        _supportLimbs = 0b0011;
        _supportHigh = _supportHips = _supportShoulders = _supportQuick = _armsLed = false;
        _tiedWrists = 0;
        ArmPose arms = wrists == 2 ? pose.Arms : ArmPose.Spread;
        if (arms == ArmPose.BehindBack && ankles != 2)
            arms = ArmPose.Spread;   // the legs must carry the body, and a free leg would stick out stiffly
        if (_lift > 0.3f && arms != _armsShown && arms != ArmPose.Spread && _armsShown != ArmPose.Spread) _armsVia = ViaSpreadSeconds;
        if (_armsVia > 0f && wrists == 2)
        {
            _armsVia -= _dt;
            _armsShown = ArmPose.Spread;
            arms = ArmPose.Spread;
        }
        else { _armsVia = 0f; _armsShown = arms; }
        ArmsInEffect = arms;

        if (cfg.Style == HoldStyle.PinToGround)
        {
            ComputeGroundTemplates(cfg, m, pose, arms, splay, ease, yaw, templates);
            return false;
        }

        if (pose.Slung && !four && cfg.Style == HoldStyle.Suspend)
        {
            // as high as the seat needs to clear the ground, or the leg that nothing holds
            float k = m.Scale, high = cfg.LiftHeight * pose.HeightScale + cfg.LiftExtra + legLen * (ankles == 2 ? 0.92f : 1.80f) + 0.13f * k;
            for (int i = 0; i < Limbs; i++)
            {
                float side = IsLeft(i) ? 1f : -1f;
                templates[i] = !_held[i] ? Vector3.Zero : Vector3.Transform(IsForearm(i) ? new Vector3(side * 0.055f * k, high, -0.075f * k) : new Vector3(side * 0.075f * k, high + 0.03f * k, 0.065f * k), yaw);
            }
            return false;
        }

        // A bound body is always laid out whole, so there is a definite place to support it from.
        bool rotated = arms == ArmPose.BehindBack || pose.Legs != LegStyle.Apart || pose.Kind != LiftArchetype.Upright || Abs(pose.Pitch) + Abs(pose.Roll) > 1e-4f;
        if (rich && rotated)
        {
            ComputeRotatedTemplates(m, cfg, ease, arms, armBase, legBase, legLen, templates);
            return true;
        }

        // Pelvis height so that the lowest part of the body clears the ground by LiftHeight.
        float lift = cfg.LiftHeight * pose.HeightScale + cfg.LiftExtra;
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
                local = WristLocal(i, m, pose, arms, armBase, m.ArmLengthFor(i) * 0.985f * Straight(pose, i));
            }
            else
            {
                // Hung by the ankles the legs rise from the pelvis (body head-down beneath); otherwise they splay down and out.
                float b = legBase + side * pose.Asymmetry, f = pose.LegForward, leg = legLen * Straight(pose, i);
                local = new Vector3(side * (m.HipHalf + leg * Sin(b) * Cos(f)), (inverted ? 1f : -1f) * leg * Cos(b), leg * Sin(b) * Sin(f));
            }
            templates[i] = pelvis + Vector3.Transform(local, yaw);
        }
        return false;
    }

    /// Ground pins. Every shape is laid out in the player's frame (+Z forward, +X left, floor at zero), with the head toward
    /// the back of the player on a face-up shape and toward the front on a face-down one, then turned by the pose's yaw.
    void ComputeGroundTemplates(HoldConfig cfg, BodyMetrics m, LiftPose pose, ArmPose arms, float splay, float ease, Quaternion yaw, Span<Vector3> templates)
    {
        const float deg = PI / 180f;
        float k = m.Scale, depth = pose.GroundDepth, lean = pose.GroundLean, style = pose.GroundStyle, skew = pose.GroundSkew;
        // Shared shoulder-height / torso support is limited by the shorter arm; individual wrist placement uses its own reach.
        float shortArmLen = Min(m.ArmLengthFor(0), m.ArmLengthFor(1)) * 0.985f;
        float legLen = m.LegLength * 0.985f;
        float arm = 40f * splay * deg * pose.ArmSpread, leg = Max(13f, 16f * splay * pose.LegSpread) * deg;
        float zSign = pose.Kind == LiftArchetype.OnTummy ? -1f : 1f;
        float wristFloor = 0.04f * k, ankleFloor = 0.07f * k, kneeFloor = 0.065f * k, trunkFloor = 0.11f * k;
        float chestUp = m.PelvisToShoulder - 0.08f * k;   // pelvis to the chest joint along the spine
        // Half the gap between the ankles, and between the knees. They are never closer than this whatever the splay: any
        // narrower and the coils on one leg pass through the other and the knees meet.
        float wider = Max(0f, splay * Math.Clamp(pose.LegSpread, 0.7f, 1.3f) - 0.7f);
        float ankleApart = m.HipHalf + (0.14f + 0.12f * wider) * k, kneeApart = m.HipHalf + (0.11f + 0.06f * wider) * k;
        GroundShape shape = pose.Ground;
        if (shape == GroundShape.Auto || !CanMake(shape, arms,
                _held[0] && _held[1], _held[2] && _held[3]))
            shape = GroundShape.Flat;
        Span<Vector3> local = stackalloc Vector3[Limbs];

        // The arms lying on the floor, from shoulders that are at this place along Z.
        void ArmsOnFloor(Span<Vector3> into, float shoulderZ)
        {
            for (int i = 0; i < 2; i++)
            {
                float s = IsLeft(i) ? 1f : -1f, sideArm = m.ArmLengthFor(i) * 0.985f * Straight(pose, i);
                Vector3 girdle = TentacleShoulderGirdle.ShoulderShift(PI - arm, m.ShoulderHalf, s);
                into[i] = arms == ArmPose.Overhead // stretched out past the head, wrists together
                    ? new Vector3(s * pose.WristGap * k * 0.5f, wristFloor + (cfg.HipLed && zSign > 0f ? 0.06f * k : 0f), shoulderZ - zSign * sideArm * 0.95f)
                    : new Vector3(s * (m.ShoulderHalf + sideArm * Sin(arm)) + girdle.X, wristFloor, shoulderZ - zSign * (girdle.Y + sideArm * Cos(arm)));
                Vector3 reach = i == 0 ? pose.ReachL : pose.ReachR;
                if (reach != Vector3.Zero)
                {
                    into[i] = new Vector3(s * m.ShoulderHalf, trunkFloor, shoulderZ) + new Vector3(s * reach.X, reach.Y, reach.Z) * (m.ArmLengthFor(i) * 0.985f);
                    into[i].Y = Max(wristFloor, into[i].Y);
                }
            }
        }

        // Where a knee comes to between a hip and a foot, both as (Z, Y): bent upward on the back, downward face down.
        Vector2 Knee(Vector2 hip, Vector2 foot)
        {
            float span = Math.Clamp(Vector2.Distance(hip, foot), Abs(m.ThighLength - m.ShinLength) + 0.01f * k, m.ThighLength + m.ShinLength);
            float along = (Square(m.ThighLength) - Square(m.ShinLength) + span * span) / (2f * span);
            Vector2 toFoot = Vector2.Normalize(foot - hip);
            return hip + toFoot * along + new Vector2(-toFoot.Y, toFoot.X) * Sqrt(Max(0f, Square(m.ThighLength) - along * along));
        }

        // Lying flat: what a pose that does not say otherwise keeps.
        ArmsOnFloor(local, -zSign * m.PelvisToShoulder);
        for (int i = 2; i < Limbs; i++)
        {
            float s = IsLeft(i) ? 1f : -1f;
            local[i] = new Vector3(s * Max(ankleApart, m.HipHalf + legLen * Sin(leg)), ankleFloor, zSign * legLen * Cos(leg) * Straight(pose, i));
        }

        Vector3? back = null, hips = null, kneeL = null, kneeR = null;
        void Knees(float z, float y) { kneeL = new Vector3(kneeApart, y, z); kneeR = new Vector3(-kneeApart, y, z); }
        switch (shape)
        {
            case GroundShape.LegsRaised:
            {
                // A low hang: hips and legs up by the ankles, shoulders and head left on the floor.
                float height = Lerp(0.24f, 0.42f, depth) * k, footHeight = Lerp(0.74f, 1.0f, depth) * k;
                float rise = height - trunkFloor, run = Sqrt(Max(0f, Square(m.PelvisToShoulder) - rise * rise));
                Vector3 pelvis = new(0f, height, 0f), toShoulders = Vector3.Normalize(new Vector3(0f, -rise, -zSign * run));
                hips = pelvis;
                back = pelvis + toShoulders * m.PelvisToMidBack;
                ArmsOnFloor(local, -zSign * run);
                float reach = legLen * Lerp(0.985f, 0.95f, lean), foot = 0f;
                for (int i = 2; i < Limbs; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f, high = footHeight + s * skew * 0.07f * k;
                    float ahead = Sqrt(Max(Square(0.35f * reach), Square(reach) - Square(high - height)));
                    local[i] = new Vector3(s * ankleApart, high, zSign * ahead);
                    foot += ahead * 0.5f;
                }
                break;
            }
            case GroundShape.TorsoRaised when zSign > 0f:
            {
                // Sat back on the hands: trunk well up, legs out in front or drawn part way in with the knees up.
                float highest = Asin(Saturate((shortArmLen * 0.97f + wristFloor - trunkFloor) / m.PelvisToShoulder));
                float up = Min(highest, Lerp(50f, 68f, depth) * deg);
                var along = new Vector3(0f, Sin(up), -Cos(up));
                Vector3 pelvis = new(0f, trunkFloor, 0f), shoulders = pelvis + along * m.PelvisToShoulder;
                back = pelvis + along * chestUp;
                _supportHigh = true;
                hips = pelvis;
                float rise = shoulders.Y - wristFloor;
                for (int i = 0; i < 2; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f, outward = Lerp(0.55f, 0.9f, lean);
                    float sideArm = m.ArmLengthFor(i) * 0.985f;
                    float run = Sqrt(Max(Square(0.12f * k), Square(sideArm) - rise * rise));
                    local[i] = new Vector3(s * (m.ShoulderHalf + run * outward), wristFloor, shoulders.Z - run * Sqrt(1f - outward * outward));
                }
                float drawn = Saturate((style - 0.35f) / 0.5f), footZ = Lerp(legLen * Cos(leg), legLen * 0.62f, drawn);
                for (int i = 2; i < Limbs; i++) local[i] = new Vector3((IsLeft(i) ? 1f : -1f) * ankleApart, ankleFloor, footZ);
                Vector2 knee = Knee(new Vector2(0f, trunkFloor), new Vector2(footZ, ankleFloor));
                Knees(knee.X, knee.Y);
                break;
            }
            case GroundShape.TorsoRaised:
            {
                // Pressing up from face down: hips and legs stay flat, the chest is pushed up off the floor on the arms.
                float maximumUp = Asin(Saturate((shortArmLen * 0.97f + wristFloor - trunkFloor) / m.PelvisToShoulder));
                float up = Min(maximumUp, Lerp(32f, 42f, depth) * deg);
                var along = new Vector3(0f, Sin(up), Cos(up));
                Vector3 pelvis = new(0f, trunkFloor, 0f), shoulders = pelvis + along * m.PelvisToShoulder;
                back = pelvis + along * chestUp;
                _supportHigh = true;
                hips = pelvis;
                // The arms are all but straight: a deeply bent supporting arm never settles (the elbow hunts for a place).
                float rise = shoulders.Y - wristFloor;
                for (int i = 0; i < 2; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f, outward = Lerp(0.25f, 0.65f, lean);
                    float sideArm = m.ArmLengthFor(i) * 0.985f;
                    float run = Sqrt(Max(Square(0.12f * k), Square(sideArm) - rise * rise));
                    local[i] = new Vector3(s * (m.ShoulderHalf + run * outward), wristFloor, shoulders.Z + run * Sqrt(1f - outward * outward));
                }
                break;
            }
            case GroundShape.HipsRaised:
            {
                // Hips driven up between the shoulders, which stay on the floor, and the planted feet. On the back the knees are
                // well bent (a bridge); face down the legs reach back nearly straight.
                // Face down there are no bent knees to show the hips are up, so they ride higher than in the bridge.
                float height = (zSign > 0f ? Lerp(0.27f, 0.43f, depth) : Lerp(0.43f, 0.53f, depth)) * k;
                float rise = height - trunkFloor, run = Sqrt(Max(0f, Square(m.PelvisToShoulder) - rise * rise));
                Vector3 pelvis = new(0f, height, 0f);
                float shoulderZ = -zSign * run;
                hips = pelvis;
                // The chest is held where it belongs as well, or the trunk can slump the wrong way over the hips.
                back = pelvis + Vector3.Normalize(new Vector3(0f, -rise, -zSign * run)) * chestUp;
                _supportHigh = true;
                float footZ = zSign > 0f
                    ? Lerp(0.52f, 0.42f, depth) * k
                    : -Sqrt(Max(Square(0.3f * legLen), Square(legLen * Lerp(0.97f, 0.9f, lean)) - Square(height - ankleFloor)));
                float out_ = Lerp(55f, 125f, lean) * deg;   // from "past the head" round to "down by the sides"
                for (int i = 0; i < Limbs; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f;
                    float sideArm = m.ArmLengthFor(i) * 0.985f;
                    local[i] = IsForearm(i)
                        ? new Vector3(s * (m.ShoulderHalf + sideArm * 0.96f * Sin(out_)), wristFloor, shoulderZ - zSign * sideArm * 0.96f * Cos(out_))
                        : new Vector3(s * ankleApart, ankleFloor, footZ + s * skew * 0.05f * k);
                }
                // Face down the legs are all but straight, and a guide for a knee that barely bends only twists the leg.
                if (zSign > 0f)
                {
                    Vector2 knee = Knee(new Vector2(0f, height), new Vector2(footZ, ankleFloor));
                    Knees(knee.X, knee.Y);
                }
                break;
            }
            case GroundShape.Kneeling:
            {
                // Thighs from upright to sat well back toward the heels; trunk from just arched back to bowed forward.
                float sit = Lerp(0f, 52f, depth) * deg, bow = (Lerp(-6f, 30f, lean) + pose.GroundBow) * deg;
                float kneeZ = m.ThighLength * Sin(sit) * 0.7f;
                var pelvis = new Vector3(0f, kneeFloor + m.ThighLength * Cos(sit) + 0.02f * k, kneeZ - m.ThighLength * Sin(sit));
                Quaternion bowed = Quaternion.CreateFromAxisAngle(Vector3.UnitX, bow);
                Vector3 Body(Vector3 p) => pelvis + Vector3.Transform(p, bowed);
                hips = pelvis;
                back = Body(new Vector3(0f, m.PelvisToMidBack, 0f));
                Knees(kneeZ, kneeFloor);
                for (int i = 0; i < Limbs; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f;
                    if (!IsForearm(i))
                        local[i] = new Vector3(s * ankleApart, ankleFloor, kneeZ - m.ShinLength * 0.98f);
                    else if (arms != ArmPose.Spread)
                        local[i] = Body(WristLocal(i, m, pose, arms, 0f, m.ArmLengthFor(i) * 0.985f * Straight(pose, i)));
                    else
                    {
                        // Held out to the sides, anywhere from dragged down by the hips to pulled up level with the shoulders.
                        float out_ = Lerp(38f, 100f, Saturate(0.5f + (pose.ArmSpread - 1f) * 0.6f)) * deg + s * pose.Asymmetry;
                        Vector3 shoulder = Body(new Vector3(s * m.ShoulderHalf, m.PelvisToShoulder, 0f));
                        local[i] = shoulder + new Vector3(s * Sin(out_), -Cos(out_), Sin(pose.ArmForward) * 0.5f) * (m.ArmLengthFor(i) * 0.985f * 0.95f * Straight(pose, i));
                        local[i].Y = Max(wristFloor, local[i].Y);
                    }
                }
                break;
            }
            case GroundShape.HandsAndKnees:
            {
                // On the knees and pitched forward, in one of five ways.
                var way = (CrawlStyle)Math.Clamp((int)(style * 5f), 0, 4);
                float side = skew >= 0f ? 1f : -1f;   // which side leads
                float sit = way == CrawlStyle.SatBack ? Lerp(36f, 52f, depth) * deg : 0f;
                float pitch = way switch
                {
                    CrawlStyle.SatBack => Lerp(2f, 18f, lean) * deg,
                    CrawlStyle.BothArmsBehind => Lerp(28f, 48f, depth) * deg,
                    _ => Lerp(-4f, 12f, depth) * deg,
                };
                float kneeZ = -0.2f * k, twist = skew * 0.06f * k;
                var pelvis = new Vector3(-twist, kneeFloor + m.ThighLength * 0.98f * Cos(sit) + 0.02f * k, kneeZ - m.ThighLength * Sin(sit));
                var along = Vector3.Normalize(new Vector3(2f * twist / m.PelvisToShoulder, Sin(pitch), Cos(pitch)));
                Vector3 shoulders = pelvis + along * m.PelvisToShoulder;
                hips = pelvis;
                back = pelvis + along * chestUp;
                _supportHigh = true;
                float aside = Lerp(0.02f, 0.18f, lean) * k, rise = shoulders.Y - wristFloor;
                Knees(kneeZ, kneeFloor);
                // A wrist that is not on the floor is bound behind the back, never left hanging in the air.
                if (way == CrawlStyle.BothArmsBehind) _tiedWrists = 0b11;
                else if (way == CrawlStyle.OneArmBehind) _tiedWrists = side > 0f ? 0b01 : 0b10;
                for (int i = 0; i < Limbs; i++)
                {
                    float s = IsLeft(i) ? 1f : -1f;
                    bool leading = s == side;
                    if (!IsForearm(i))
                    {
                        // Crawling, the knee opposite the leading hand is forward.
                        float step = way == CrawlStyle.Stride ? (leading ? -0.11f : 0.13f) * k : 0f;
                        local[i] = new Vector3(s * ankleApart, ankleFloor, kneeZ + step - m.ShinLength * 0.98f);
                        if (leading) { if (s > 0f) kneeL = kneeL!.Value with { Z = kneeZ + step }; else kneeR = kneeR!.Value with { Z = kneeZ + step }; }
                        else { if (s > 0f) kneeL = kneeL!.Value with { Z = kneeZ + step }; else kneeR = kneeR!.Value with { Z = kneeZ + step }; }
                        continue;
                    }
                    float sideArm = m.ArmLengthFor(i) * 0.985f;
                    float sideAhead = Sqrt(Max(0f, Square(sideArm) - rise * rise - aside * aside));
                    float strideAhead = Math.Clamp((leading ? 0.2f : -0.08f) * k, -sideAhead, sideAhead);
                    var planted = new Vector3(shoulders.X + s * aside, wristFloor, shoulders.Z + Min(sideAhead, 0.16f * k));
                    local[i] = way switch
                    {
                        CrawlStyle.Stride => planted with { Z = shoulders.Z + strideAhead },
                        CrawlStyle.SatBack => planted with { Z = shoulders.Z + Min(sideAhead, 0.36f * k) },   // arms dragged out ahead
                        _ => planted,
                    };
                }
                break;
            }
        }

        // An arm drawn out of its place, propped or knelt: from its shoulder, as ArmsOnFloor has it for those lying down.
        if (shape is not (GroundShape.Flat or GroundShape.LegsRaised) && hips is { } under && back is { } over)
        {
            Vector3 neck = under + TentaclePoseMath.NormalizeOr(over - under, Vector3.UnitY) * m.PelvisToShoulder;
            for (int i = 0; i < 2; i++)
            {
                Vector3 reach = i == 0 ? pose.ReachL : pose.ReachR; if (reach == Vector3.Zero) continue;
                float s = IsLeft(i) ? 1f : -1f;
                local[i] = neck + new Vector3(s * m.ShoulderHalf, 0f, 0f) + new Vector3(s * reach.X, reach.Y, reach.Z) * (m.ArmLengthFor(i) * 0.985f);
                local[i].Y = Max(wristFloor, local[i].Y);
            }
        }

        // Bound arms pin nothing, so a lying torso is held down at the back too; otherwise it rolls about on its ankles.
        if (back == null && arms == ArmPose.BehindBack)
            back = new Vector3(0f, trunkFloor, -zSign * m.PelvisToMidBack);

        // Which limbs must be gripped for the supports to work.
        int held = (_held[0] ? 1 : 0) | (_held[1] ? 2 : 0) | (_held[2] ? 4 : 0) | (_held[3] ? 8 : 0);
        _supportLimbs = shape switch { GroundShape.LegsRaised => 0b1100, GroundShape.Flat => 0b0011, _ => 0b1111 };

        // A body on its way back up to take another pose is held at the hips and back, so that it really does get upright.
        if (_next != null)
        {
            back ??= new Vector3(0f, trunkFloor, -zSign * m.PelvisToMidBack);
            hips ??= new Vector3(0f, trunkFloor, 0f);
        }

        // Struggling on the ground: bursts in which the hips and chest heave up and wrench from side to side. The muscles
        // alone barely show against the floor and the grips, so the supports themselves are moved.
        float heave = Sqrt(Saturate(Struggle)) * Math.Clamp(cfg.GroundStruggle, 0f, 2f) * 0.2f * k * TentaclePoseMath.SmoothStep(0.7f, 1f, _lift);
        Heave = 0f;
        // held by the chest rather than the middle of the back, the head does not swing about above it
        // and one laid flat is taken down by its hips and chest from the first: left to its arms it would stay up until they are past it, and be wrung round after them
        if (cfg.HipLed && shape == GroundShape.Flat)
        {
            hips ??= new Vector3(0f, trunkFloor, 0f);
            if (back == null) { back = new Vector3(0f, trunkFloor, -zSign * chestUp); _supportHigh = true; }
            _supportLimbs = held;
        }
        if (cfg.HipLed && !_supportHigh && back is { } low && hips is { } from) { back = from + TentaclePoseMath.NormalizeOr(low - from, Vector3.UnitY) * chestUp; _supportHigh = true; }
        if (cfg.HipLed && heave > 0.001f && _next == null)
        {
            // propped on knees, hands or shoulders there is less to push against before it would tip over
            float room = shape switch { GroundShape.Flat => 1f, GroundShape.LegsRaised or GroundShape.HipsRaised => 0.6f, _ => 0.75f };
            float size = TentaclePoseMath.SmoothStep(0.7f, 1f, _lift) * room * (1f - pose.Milder) * k;
            // the trunk turns about the head: the chest goes along with the hips by its share of the way there
            float share = hips is { } p && back is { } q ? Saturate(1f - Vector3.Distance(p, q) / (m.PelvisToShoulder + 0.20f * k)) : 0f;
            _writhe.Step(_dt * cfg.GroundHaste, cfg.MotionSeed, Saturate(Struggle), share * (1f - pose.ChestStays), cfg.Mired);
            Vector3 swung = _writhe.Hips * size, thrown = _writhe.Chest * size;
            float wrench = Math.Clamp(_writhe.Hips.X / 0.11f, -1f, 1f), effort = size * Max(_writhe.Effort, 0.6f * Abs(wrench));
            swung.Y = Max(0f, swung.Y); thrown.Y = Max(0f, thrown.Y); Heave = swung.Y; Twist = _writhe.Twist * size / k * (arms == ArmPose.Overhead ? 0.45f : 1f);
            if (hips is { } h) hips = h + swung;
            if (back is { } b) back = b + thrown;
            // arms held up or out in the air go with the shoulders, or they would be drawn straight and the elbows snap over
            if (shape == GroundShape.Kneeling) for (int i = 0; i < 2; i++) local[i] += thrown;
            // and one drawn out of slime comes up a little farther with each heave
            else if (cfg.Mired && shape != GroundShape.Flat) for (int i = 0; i < 2; i++) if ((i == 0 ? pose.ReachL : pose.ReachR) != Vector3.Zero) local[i] += thrown + new Vector3(0f, 0.05f * _writhe.Effort * size, 0f);
            float legs = zSign < 0f && shape is GroundShape.Flat or GroundShape.TorsoRaised ? 0.030f : 0.045f;
            // the side it is wrenched away from is the one that pulls
            for (int i = 0; i < Limbs; i++)
            {
                if (!_held[i] || IsForearm(i) && (arms != ArmPose.Spread || (_tiedWrists >> i & 1) != 0) || (i == 0 ? pose.ReachL : i == 1 ? pose.ReachR : default) != Vector3.Zero) continue;
                float mine = 0.5f + 0.5f * wrench * (IsLeft(i) ? -1f : 1f) * (IsForearm(i) ? 1f : -1f);
                Vector3 inward = (IsForearm(i) ? back : hips) is { } to ? to - local[i] : -local[i]; inward.Y = 0f;
                local[i] += TentaclePoseMath.NormalizeOr(inward, Vector3.Zero) * ((IsForearm(i) ? shape is GroundShape.Kneeling or GroundShape.TorsoRaised ? 0f : 0.022f : legs) * mine * effort);
            }
        }
        else if (heave > 0.001f && _next == null)
        {
            if (shape == GroundShape.Flat)
            {
                hips ??= new Vector3(0f, trunkFloor, 0f);
                if (back == null) { back = new Vector3(0f, trunkFloor, -zSign * chestUp); _supportHigh = true; }
                _supportLimbs = held;
            }
            float t = _struggleTime, burst = Max(0f, Sin(t * 1.7f + 1.2f * Sin(t * 0.6f))), effort = heave * burst * burst;
            float wrench = Sin(t * 5.9f + 1f), buck = Sin(t * 8.1f);
            Heave = effort;
            if (hips is { } h) hips = h + new Vector3(0.7f * wrench, 0.7f + 0.3f * buck, 0f) * (cfg.ChestLed ? 0.12f * effort : effort);
            if (back is { } b) back = b + new Vector3(-0.5f * wrench, 0.55f - 0.3f * buck, 0f) * effort;
        }

        for (int i = 0; i < Limbs; i++) templates[i] = Vector3.Transform(local[i], yaw);

        // Supports go from the standing body down to their place as the hold takes over, like the limbs do.
        var standing = new Vector3(0f, m.LegLength * 0.985f + m.AnkleToSole, 0f);
        // The trunk tips over as a whole while it goes down.
        Vector3 seat = hips ?? new Vector3(0f, trunkFloor, 0f), spine = (back ?? seat - Vector3.UnitZ * (zSign * chestUp)) - seat, sinking = Vector3.Lerp(standing, seat, ease);
        float tipped = Atan2(spine.Z, spine.Y); Quaternion turning = Quaternion.Slerp(Quaternion.Identity, yaw, ease), tip = Quaternion.CreateFromAxisAngle(Vector3.UnitX, tipped * ease);
        float late = TentaclePoseMath.SmoothStep(0.14f, 1f, _lift);     // a little behind it: the trunk has weight, and takes a moment to follow
        _armsLed = true;
        for (int i = 0; i < 2 && ease < 1f; i++)
        {
            // The wrists go with it, and round it: straight from hanging to above the head of someone falling on their back would be up behind them.
            if (!_held[i]) continue;
            float s = IsLeft(i) ? 1f : -1f; var shoulder = new Vector3(s * m.ShoulderHalf, m.PelvisToShoulder, 0f);
            Vector3 caught = _capture[i] - standing - shoulder, goal = Vector3.Transform(local[i] - seat, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -tipped)) - shoulder;
            Vector3 at = Vector3.Lerp(standing, seat, late) + Vector3.Transform(shoulder + Around(caught, goal, s, late), Quaternion.CreateFromAxisAngle(Vector3.UnitX, tipped * late));
            at.Y = Max(Min(wristFloor, _capture[i].Y), at.Y);
            templates[i] = Vector3.Transform(at, Quaternion.Slerp(Quaternion.Identity, yaw, late));
        }
        void Support(int index, Vector3? target, Vector3 from)
        {
            _hasSupportTarget[index] = target != null;
            if (target is { } to) _supportTarget[index] = Vector3.Lerp(from, Vector3.Transform(to, yaw), ease);
        }
        Support(0, back, standing + new Vector3(0f, _supportHigh ? chestUp : m.PelvisToMidBack, 0f));
        if (back != null && ease < 1f)
        {
            float length = Lerp(_supportHigh ? chestUp : m.PelvisToMidBack, spine.Length(), ease), aside = Lerp(0f, spine.X, ease);
            _supportTarget[0] = Vector3.Transform(sinking + Vector3.Transform(new Vector3(0f, length, 0f), tip) + new Vector3(aside, 0f, 0f), turning);
        }
        Support(1, hips, standing);
        Support(2, kneeL, new Vector3(kneeApart, m.AnkleToSole + m.ShinLength, 0f));
        Support(3, kneeR, new Vector3(-kneeApart, m.AnkleToSole + m.ShinLength, 0f));
        if (cfg.HipLed && (shape is GroundShape.Flat or GroundShape.LegsRaised))
        {
            // or it lands on one shoulder with the arm folded under the head; once down it is free to roll about
            _supportShoulders = true;
            for (int i = 0; i < 2; i++)
            {
                _hasSupportTarget[2 + i] = _lift < 0.98f;
                _supportTarget[2 + i] = Vector3.Transform(sinking + Vector3.Transform(new Vector3((i == 0 ? 1f : -1f) * m.ShoulderHalf, m.PelvisToShoulder, 0f), tip), turning);
            }
        }
    }

    /// Part of the way (k) from one place of a wrist to another, both as seen from its shoulder in the trunk's frame. Far apart, by way of its own side and the front, never behind the back.
    static Vector3 Around(Vector3 from, Vector3 to, float side, float k)
    {
        float a = from.Length(), b = to.Length();
        if (a < 1e-3f || b < 1e-3f) return Vector3.Lerp(from, to, k);
        Vector3 p = from / a, q = to / b, via = Vector3.Normalize(new Vector3(0.75f * side, 0f, 0.65f)), straight = (p + q) * 0.5f;
        via = Vector3.Lerp(straight, via, TentaclePoseMath.SmoothStep(0.8f, 1.9f, Acos(Math.Clamp(Vector3.Dot(p, q), -1f, 1f))));
        Vector3 way = Vector3.Lerp(Vector3.Lerp(p, via, k), Vector3.Lerp(via, q, k), k);
        return TentaclePoseMath.NormalizeOr(way, via) * Lerp(a, b, k);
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
    void ComputeRotatedTemplates(BodyMetrics m, HoldConfig cfg, float ease, ArmPose arms, float armBase, float legBase, float legLen, Span<Vector3> templates)
    {
        LiftPose pose = _pose;
        Quaternion full = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, pose.Roll)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pose.Pitch);
        if (!_turnHas || _lift < 0.05f) { _turnNow = full; _turnHas = true; } // on the ground the lift itself eases it in
        else
        {
            float angle = TentaclePoseMath.AngleBetween(_turnNow, full), most = TurnSpeed * _dt;
            _turnNow = angle > most && angle > 1e-4f ? Quaternion.Normalize(Quaternion.Slerp(_turnNow, full, most / angle)) : full;
        }
        full = _turnNow;
        Quaternion turn = Quaternion.Slerp(Quaternion.Identity, full, ease);

        // The body in its own frame, pelvis at the origin, +Y up the spine and +Z forward.
        Span<Vector3> limb = stackalloc Vector3[Limbs];
        for (int i = 0; i < Limbs; i++)
        {
            float side = IsLeft(i) ? 1f : -1f;
            if (IsForearm(i))
            {
                limb[i] = WristLocal(i, m, pose, arms, armBase, m.ArmLengthFor(i) * 0.985f * Straight(pose, i));
            }
            else
            {
                float b = legBase + side * pose.Asymmetry, f = pose.LegForward;
                limb[i] = pose.Legs switch
                {
                    LegStyle.Together => new Vector3(side * 0.23f * m.Scale, -legLen * 0.975f * Cos(f * 0.5f), legLen * Sin(f * 0.5f)),
                    // Ankles behind and below the hips: the knees bend forward and the shins fold back under.
                    LegStyle.Tucked => new Vector3(side * (m.HipHalf + 0.17f * m.Scale), -legLen * (0.46f + 0.05f * Cos(f)), -legLen * (0.27f - side * pose.Asymmetry)),
                    LegStyle.Folded => new Vector3(side * 0.075f * m.Scale, -0.96f * m.ThighLength + 0.56f * m.ShinLength, -0.80f * m.ShinLength),
                    _ => new Vector3(side * (m.HipHalf + legLen * Sin(b) * Cos(f)), -legLen * Cos(b) * Straight(pose, i), legLen * Sin(b) * Sin(f)),
                };
            }
        }

        bool slung = pose.Slung && _held[0] && _held[1] && _held[2] && _held[3];
        if (slung)
            // everything reaches up in front of it: the hands over the belly, the feet higher and farther out, as the legs are longer. With the feet drawn in to the hands the
            // knees would have to fold past the chest, and it rolls over to get out of that
            for (int i = 0; i < Limbs; i++)
            {
                float side = IsLeft(i) ? 1f : -1f, up = 0.88f * Min(m.ArmLengthL > 1e-4f ? m.ArmLengthL : m.ArmLength, m.ArmLengthR > 1e-4f ? m.ArmLengthR : m.ArmLength);
                limb[i] = IsForearm(i) ? new Vector3(side * 0.055f * m.Scale, 0.50f * m.PelvisToShoulder, up) : new Vector3(side * 0.075f * m.Scale, -0.24f * legLen, 0.84f * legLen);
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
        if (arms == ArmPose.BehindBack)
        {
            // The folded elbows stick out behind the back, lowest of all when the body lies face up.
            Probe(new Vector3(m.ShoulderHalf, m.PelvisToMidBack, -0.3f * m.Scale));
            Probe(new Vector3(-m.ShoulderHalf, m.PelvisToMidBack, -0.3f * m.Scale));
        }
        float pelvisFinalY = cfg.LiftHeight * pose.HeightScale + cfg.LiftExtra + 0.12f * m.Scale - lowest;
        float pelvisStandY = m.LegLength * 0.985f + m.AnkleToSole;
        var pelvis = new Vector3(0f, Lerp(pelvisStandY, pelvisFinalY, ease), 0f);

        // Each limb goes from where it was grabbed (relative to the standing pelvis) to its place in the spread body, in the
        // body's own frame, and the frame turns and rises as a whole.
        var standing = new Vector3(0f, pelvisStandY, 0f);
        _hasSupportTarget[0] = slung || arms == ArmPose.BehindBack && pose.Kind != LiftArchetype.Inverted;
        // leaning forward it would tip over a hold at the middle of its back: it is borne between the shoulders, and steadied
        _supportQuick = slung;
        _supportHigh = slung || _hasSupportTarget[0] && pose.Kind != LiftArchetype.OnBack;
        _supportTarget[0] = pelvis + Vector3.Transform(new Vector3(0f, _supportHigh ? m.PelvisToShoulder - 0.08f * m.Scale : m.PelvisToMidBack, 0f), turn);
        // by both hips, or it would spin about its own length
        _supportHips = _hasSupportTarget[2] = _hasSupportTarget[3] = _supportHigh;
        for (int i = 2; i < Supports; i++) _supportTarget[i] = pelvis + Vector3.Transform(new Vector3(i == 2 ? m.HipHalf : -m.HipHalf, 0f, 0f), turn);
        for (int i = 0; i < Limbs; i++)
            templates[i] = _held[i] ? pelvis + Vector3.Transform(Vector3.Lerp(_capture[i] - standing, limb[i], ease), turn) : Vector3.Zero;
    }

    int HeldMask => (_held[0] ? 1 : 0) | (_held[1] ? 2 : 0) | (_held[2] ? 4 : 0) | (_held[3] ? 8 : 0);
    static float Straight(in LiftPose pose, int limb) => 1f - Math.Clamp(limb switch { 0 => pose.Bend.X, 1 => pose.Bend.Y, 2 => pose.Bend.Z, _ => pose.Bend.W }, 0f, 0.4f);

    static float Square(float x) => x * x;

    static float MoveToward(float value, float target, float maxDelta)
        => value < target ? Min(target, value + maxDelta) : Max(target, value - maxDelta);

}
