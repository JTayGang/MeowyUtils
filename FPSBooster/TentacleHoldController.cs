using System;
using System.Numerics;

namespace FPSBooster;

public enum HoldPhase { Idle, Gripping, Tugging, Rising, Suspended, Lowering, Releasing }

/// <summary>Where held limbs are taken once enough are gripped.</summary>
public enum HoldStyle
{
    /// <summary>Lifted off the ground and hung.</summary>
    Suspend,
    /// <summary>Dragged down and spread on the ground, on the back.</summary>
    PinToGround,
}

/// <summary>Where the player stands. Rotation turns local space (+Z forward, +X left) into world; Position is at the feet.</summary>
public struct PlayerFrame
{
    public Vector3 Position;
    public Quaternion Rotation;
}

/// <summary>Body proportions measured from the animated pose, so layouts scale to any race or height.</summary>
public struct BodyMetrics
{
    public float Scale;
    public float ArmLength, LegLength;
    /// <summary>Pelvis to shoulder height along the spine.</summary>
    public float PelvisToShoulder;
    /// <summary>Pelvis to the top of the head.</summary>
    public float PelvisToHeadTop;
    public float ShoulderHalf, HipHalf;
    public float AnkleToSole;

    private static float Dist(ReadOnlySpan<Vector3> j, BodyJoint a, BodyJoint b) => Vector3.Distance(j[(int)a], j[(int)b]);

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
    /// <summary>How many gripped limbs are needed before the player is lifted.</summary>
    public int MinLimbsToSuspend = 2;
    /// <summary>How many gripped limbs stop movement entirely (fewer only slow it).</summary>
    public int MinLimbsToHalt = 2;
    /// <summary>How far the lowest part of the body ends up above the ground.</summary>
    public float LiftHeight = 0.55f;
    public float LiftSeconds = 3.2f;
    public float GripSeconds = 0.5f;
    /// <summary>Sideways/outward pull on a held limb before the player is lifted (yalms, scaled by body size).</summary>
    public float TugDistance = 0.30f;
    /// <summary>Slowdown per gripped limb (speed scale = 1 - this * count).</summary>
    public float SlowPerLimb = 0.28f;
    public float MaxAnchorSpeed = 1.8f;
    public float FallSeconds = 0.9f, BlendOutSeconds = 0.6f;
    /// <summary>0 = limbs hang straight, 1 = fully splayed when four are held.</summary>
    public float Splay = 1f;
}

public struct LimbHoldInput
{
    /// <summary>True once the tentacle has actually closed its grip on the limb.</summary>
    public bool Holding;
    public Vector3 RootWorld;
}

/// <summary>
/// Decides, every frame, what the held limbs are tugged or lifted toward. Anchors depend only on the player's frame, the
/// body's proportions, the root positions and time, never on the coil or the posed limb, so there is no feedback loop.
/// </summary>
public sealed class TentacleHoldController
{
    public const int Limbs = 4; // 0 forearm L, 1 forearm R, 2 shin L, 3 shin R

    public HoldConfig Config { get; set; } = new();

    private readonly bool[] _held = new bool[Limbs];
    private readonly float[] _gripTime = new float[Limbs];
    private readonly Vector3[] _capture = new Vector3[Limbs];     // player-local, at the moment the grip began
    private readonly Vector3[] _anchorLocal = new Vector3[Limbs]; // speed-limited, player-local
    private readonly SuspensionHold[] _holds = new SuspensionHold[Limbs];
    private float _lift;
    private float _blend;
    private float _releaseTime;
    private bool _wasLifted;
    private float _time;

    public ReadOnlySpan<SuspensionHold> Holds => _holds;
    public float Lift => _lift;
    public float LimpScale { get; private set; }
    public float BlendWeight => _blend;
    public float SpeedScale { get; private set; } = 1f;
    public bool MovementLocked { get; private set; }
    public int GrippedCount { get; private set; }
    public HoldPhase Phase { get; private set; }
    /// <summary>True while the body should still be simulated (holding, falling, or easing out).</summary>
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
        LimpScale = 0f; SpeedScale = 1f; MovementLocked = false; GrippedCount = 0; Phase = HoldPhase.Idle;
    }

    /// <param name="limbEndWorld">Current world position of each held joint (wrist/ankle), used to capture the start of a grip.</param>
    public void Update(float dt, PlayerFrame player, BodyMetrics body, ReadOnlySpan<LimbHoldInput> input, ReadOnlySpan<Vector3> limbEndWorld)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        _time += dt;
        HoldConfig cfg = Config;
        Quaternion toWorld = player.Rotation, toLocal = Quaternion.Inverse(player.Rotation);
        Vector3 ToLocal(Vector3 w) => Vector3.Transform(w - player.Position, toLocal);
        Vector3 ToWorld(Vector3 l) => player.Position + Vector3.Transform(l, toWorld);

        int holding = 0, gripped = 0;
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
            }
            else if (!now && _held[i])
            {
                _held[i] = false;
                _gripTime[i] = 0f;
            }
            if (now)
            {
                holding++;
                _gripTime[i] += dt;
                grip[i] = TentaclePoseMath.SmoothStep(0f, MathF.Max(0.05f, cfg.GripSeconds), _gripTime[i]);
                if (grip[i] >= 0.6f) gripped++;
                maxGrip = MathF.Max(maxGrip, grip[i]);
            }
            else grip[i] = 0f;
        }
        GrippedCount = holding;

        bool eligible = cfg.EnableSuspension && gripped >= Math.Max(1, cfg.MinLimbsToSuspend);
        float liftTarget = eligible ? 1f : 0f;
        float liftRate = liftTarget > _lift ? 1f / MathF.Max(0.2f, cfg.LiftSeconds) : 1f / MathF.Max(0.2f, cfg.LiftSeconds * 0.7f);
        float previousLift = _lift;
        _lift = MoveToward(_lift, liftTarget, liftRate * dt);
        float ease = TentaclePoseMath.SmoothStep(0f, 1f, _lift);

        if (holding > 0)
        {
            _releaseTime = 0f;
            _blend = MoveToward(_blend, 1f, dt / 0.35f);
            if (_lift > 0.15f) _wasLifted = true;
            Span<Vector3> templates = stackalloc Vector3[Limbs];
            ComputeTemplates(body, cfg, templates);
            float scale = body.Scale;
            for (int i = 0; i < Limbs; i++)
            {
                if (!_held[i]) { _holds[i] = default; continue; }
                // Before the lift: a pulsing tug toward the tentacle's root, along the ground.
                Vector3 awayLocal = ToLocal(input[i].RootWorld) - _capture[i];
                awayLocal.Y = 0f;
                Vector3 tugDir = TentaclePoseMath.NormalizeOr(awayLocal, Vector3.Zero);
                float pulse = 1f + 0.2f * MathF.Sin(_time * 5.6f + i * 1.7f);
                Vector3 tug = tugDir * (cfg.TugDistance * scale * grip[i] * (1f - ease) * pulse);
                Vector3 wanted = Vector3.Lerp(_capture[i] + tug, templates[i], ease);
                // Speed-limited follow: adding or losing a tentacle can never teleport a limb.
                Vector3 step = wanted - _anchorLocal[i];
                float maxStep = cfg.MaxAnchorSpeed * scale * dt;
                float len = step.Length();
                _anchorLocal[i] = len > maxStep && len > 1e-6f ? _anchorLocal[i] + step * (maxStep / len) : wanted;
                _holds[i] = new SuspensionHold { Active = true, Joint = JointOf(i), Anchor = ToWorld(_anchorLocal[i]), Grip = grip[i] };
            }
            LimpScale = Lerp(0.18f * maxGrip, 1f, ease);
        }
        else
        {
            Array.Clear(_holds, 0, Limbs);
            if (_blend > 0f)
            {
                _releaseTime += dt;
                // A lifted body drops under its own weight first, then eases back to the animation.
                float fall = _wasLifted ? cfg.FallSeconds : 0f;
                if (_releaseTime > fall) _blend = MoveToward(_blend, 0f, dt / MathF.Max(0.1f, cfg.BlendOutSeconds));
                LimpScale = _wasLifted ? 1f : MathF.Max(0f, LimpScale - dt * 3f);
                _lift = 0f;
                if (_blend <= 0f) { _wasLifted = false; LimpScale = 0f; }
            }
            else _lift = 0f;
        }

        // Movement: slowed per limb, stopped when enough are gripped or the player is off the ground.
        SpeedScale = holding == 0 ? 1f : Math.Clamp(1f - cfg.SlowPerLimb * gripped, 0f, 1f);
        MovementLocked = (gripped >= Math.Max(1, cfg.MinLimbsToHalt)) || _lift > 0.02f || (holding == 0 && _blend > 0.2f);
        if (MovementLocked) SpeedScale = 0f;

        Phase = holding == 0 ? (_blend > 0f ? HoldPhase.Releasing : HoldPhase.Idle)
            : _lift >= 0.98f ? HoldPhase.Suspended
            : _lift > 0.02f ? (_lift > previousLift ? HoldPhase.Rising : HoldPhase.Lowering)
            : (gripped < holding || maxGrip < 1f) ? HoldPhase.Gripping : HoldPhase.Tugging;
    }

    /// <summary>
    /// Target anchor for each held limb when fully suspended: a consistent body layout (pelvis position plus limb angles),
    /// so any combination of held limbs is geometrically feasible by construction.
    /// </summary>
    private void ComputeTemplates(BodyMetrics m, HoldConfig cfg, Span<Vector3> templates)
    {
        int wrists = 0, ankles = 0;
        for (int i = 0; i < Limbs; i++)
            if (_held[i]) { if (IsForearm(i)) wrists++; else ankles++; }
        bool inverted = ankles > 0 && wrists == 0;
        float splay = Math.Clamp(cfg.Splay, 0f, 1.5f);
        bool four = wrists == 2 && ankles == 2;
        float armAngle = (four ? 48f : wrists == 2 ? 16f : 10f) * splay * (MathF.PI / 180f);
        float legAngle = (four ? 30f : (ankles == 2 && wrists == 0) ? 10f : 18f) * splay * (MathF.PI / 180f);

        float legLen = m.LegLength * 0.985f, armLen = m.ArmLength * 0.985f;
        if (cfg.Style == HoldStyle.PinToGround)
        {
            // Head toward the back of the player (-Z), feet forward, so a standing body is taken down onto its back.
            float arm = 40f * splay * (MathF.PI / 180f), leg = 16f * splay * (MathF.PI / 180f);
            for (int i = 0; i < Limbs; i++)
            {
                float s = IsLeft(i) ? 1f : -1f;
                templates[i] = IsForearm(i)
                    ? new Vector3(s * (m.ShoulderHalf + armLen * MathF.Sin(arm)), 0.04f * m.Scale, -(m.PelvisToShoulder + armLen * MathF.Cos(arm)))
                    : new Vector3(s * (m.HipHalf + legLen * MathF.Sin(leg)), 0.07f * m.Scale, legLen * MathF.Cos(leg));
            }
            return;
        }
        // Pelvis height so that the lowest part of the body clears the ground by LiftHeight.
        float pelvisY = inverted
            ? m.PelvisToHeadTop + cfg.LiftHeight
            : legLen + m.AnkleToSole + cfg.LiftHeight;
        var pelvis = new Vector3(0f, pelvisY, 0f);

        for (int i = 0; i < Limbs; i++)
        {
            if (!_held[i]) { templates[i] = Vector3.Zero; continue; }
            float side = IsLeft(i) ? 1f : -1f;
            if (IsForearm(i))
            {
                // Arms rise from the shoulder: nearly straight up when hung from the wrists, splayed for a spread pose.
                templates[i] = pelvis + new Vector3(side * (m.ShoulderHalf + armLen * MathF.Sin(armAngle)), m.PelvisToShoulder + armLen * MathF.Cos(armAngle), 0f);
            }
            else
            {
                // Hung by the ankles the legs rise from the pelvis (body head-down beneath); otherwise they splay down and out.
                float x = side * (m.HipHalf + legLen * MathF.Sin(legAngle));
                float y = (inverted ? 1f : -1f) * legLen * MathF.Cos(legAngle);
                templates[i] = pelvis + new Vector3(x, y, 0f);
            }
        }
    }

    private static float MoveToward(float value, float target, float maxDelta)
        => value < target ? MathF.Min(target, value + maxDelta) : MathF.Max(target, value - maxDelta);

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
