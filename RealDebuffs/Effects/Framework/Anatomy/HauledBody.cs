namespace RealDebuffs.Effects.Framework.Anatomy;

/// The character's body while something hauls on its limbs, lifts it or takes it to the ground: hold controller, bracing, posture, ragdoll,
/// retargeting, then hands, skin and tail in order, from this frame's animated pose to the one to draw. Plain math; the host reads and writes the skeleton (Posing/BodyPoser), the viewer and the tests a made-up one.
public sealed class HauledBody
{
    readonly TentacleHoldController _controller = new();
    readonly HoldConfig _config = new() { EnableSuspension = false, PoseVariety = 0f, LiftHeight = 0.34f, Motion = HoldMotion.Carried, Hauled = true, ChestLed = true, GroundStruggle = 0.55f };
    readonly TentacleRagdoll _ragdoll = new();
    readonly TentacleSuspensionSettings _solver = new() { Struggle = 0.35f };
    static readonly float LimpTorso = new TentacleSuspensionSettings().LimpTorso, LimpArms = new TentacleSuspensionSettings().LimpArms;
    readonly Brace _brace = new();
    readonly RagdollAnimation _animation = new();
    readonly SuspensionHold[] _holds = new SuspensionHold[TentacleHoldController.HoldCount + Brace.Pins];
    readonly Vector3[] _posted = new Vector3[TentacleHoldController.Limbs];
    readonly TailSettings _tailSettings = new();
    FacingLatch _facing;
    BodyRig? _rig;
    SkinShape? _skin;
    SkinContact? _contact;
    HandPose? _hands;
    TailSim? _tail;
    Posture? _posture;
    int _choice;
    float _up, _pace, _strain, _tailLoose;
    bool _dropped, _tempered;
    /// Seconds from being let go to getting up, twitching where it lies; and how long it has been so.
    const float Lie = 3.6f;
    float _lain;
    readonly Quaternion[] _joint = new Quaternion[TentacleRagdoll.Segments];
    Vector3 _stood;
    TentacleRagdollRig? _map;
    bool _wrote;

    public bool HasRig => _rig != null;
    /// Something still has the body, or it is settling back into its animation.
    public bool Active => _controller.Active;
    public float Braced => _brace.Level;
    /// How far it has been taken up or down, 0..1.
    public float Lift => _controller.Lift;
    /// The posture it is held in, or null while it is only hauled on.
    public string? Posture => _controller.Lift > 0.02f ? _posture?.Name : null;
    /// Letting go: falling, or getting back to its animation.
    public bool Releasing => _controller.Phase == HoldPhase.Releasing;
    /// Off its feet, or on the way up, down or back onto them.
    public bool Aloft => _controller.Lift > 0.02f || _up > 0f && _controller.Phase == HoldPhase.Releasing;
    /// In place and not in the middle of a heave: a moment that a still of it would show well.
    public bool Settled => _controller.Lift >= 0.95f && _controller.Heave <= 0.005f;
    public float JointGap => _ragdoll.MaxJointGap();
    public int Resets => _ragdoll.Resets;

    public HauledBody()
    {
        _config.Choose = mask => { _posture = Anatomy.Posture.Pick(_config.Style, mask, _choice); return _posture.Vary(_choice); };
        _controller.Config = _config;
    }

    public void Reset()
    {
        _controller.Reset(); _ragdoll.Invalidate(); _brace.Reset();
        _facing.Reset(); _hands?.Reset(); _tail?.Reset(); _posture = null; _up = _pace = _strain = _tailLoose = 0f; _dropped = _tempered = false;
        _rig = null; _map = null; _wrote = false;
    }

    /// Learns a skeleton: its animated pose, its bind pose and how to find bones by name. The reason when it is no use.
    public string? Learn(TentacleModelPose pose, TentacleModelPose bind, Func<string, int> find)
    {
        Reset();
        if (!TentacleBodyRigResolver.TryResolve(pose, find, LegConvention.Auto, out BodyRig rig, out string failure)) return failure;
        _rig = rig; _map = new TentacleRagdollRig(rig, bind);
        _skin = SkinShape.Rounded(bind, find); _contact = new SkinContact(bind, find); _hands = new HandPose(bind, find); _tail = TailSim.Find(bind, find);
        return null;
    }

    /// Fills work with the pose to draw and returns true, or false when the animation is to be left alone.
    public bool Step(float dt, TentacleModelPose animated, TentacleModelPose work, BodyHold hold, Vector3 root, Quaternion rotation, Vector3 scale, float groundY)
    {
        if (_rig == null || _map == null) return false;
        if (!hold.Any && !_controller.Active) { _wrote = _tempered = false; return false; }
        // taken off its feet it stays as it was caught, whichever way the character is turned meanwhile
        Quaternion facing = _facing.Update(dt, rotation, root, _controller.Lift > 0.02f || _controller.Phase == HoldPhase.Releasing && _up > 0f, _controller.Active);
        _map.Sample(animated, root, facing, scale, _animation);
        foreach (Vector3 joint in _animation.Joint) if (!TentaclePoseMath.IsFinite(joint)) return false;
        BodyMetrics body = BodyMetrics.FromJoints(_animation.Joint);

        const int limbs = TentacleHoldController.Limbs;
        Span<LimbHoldInput> input = stackalloc LimbHoldInput[limbs];
        Span<Vector3> ends = stackalloc Vector3[limbs], home = stackalloc Vector3[limbs], pull = stackalloc Vector3[limbs];
        for (int i = 0; i < limbs; i++)
        {
            LimbPull l = hold.Limbs[i];
            bool ok = l.Held && TentaclePoseMath.IsFinite(l.Pull) && TentaclePoseMath.IsFinite(l.Root);
            home[i] = _animation.World(TentacleHoldController.JointOf(i));
            ends[i] = _wrote ? _posted[i] : home[i];
            pull[i] = ok ? l.Pull * hold.Strength : Vector3.Zero;
            input[i] = new LimbHoldInput { Holding = ok, RootWorld = l.Root, Directed = true, Pull = pull[i] };
        }
        // with no more than one grip left there is nothing to hang by: it falls, lies there a moment and gets up before anything can take hold again
        int held = 0;
        for (int i = 0; i < limbs; i++) if (input[i].Holding) held++;
        _dropped |= _controller.Lift > 0.02f && (hold.Take == HoldTake.Haul || held < 2 || hold.Take == HoldTake.Lift && !(input[0].Holding || input[1].Holding));     // nothing is hung by the feet
        if (_dropped) for (int i = 0; i < limbs; i++) input[i].Holding = false;
        float speed = dt > 1e-4f ? Vector3.Distance(root, _stood) / dt : 0f;
        _stood = root;
        _pace += ((speed is > 0.5f and < 20f ? speed : 0f) - _pace) * (1f - Exp(-dt * 6f));
        _config.BlendOutSeconds = _up > 0f ? Lerp(1.5f, 0.6f, Saturate((_pace - 1f) / 3f)) : 0.6f;     // slowly, unless it is already running
        _config.FallSeconds = Lerp(Lie, 0.9f, Saturate((_pace - 1f) / 2f));
        _config.EnableSuspension = hold.Take != HoldTake.Haul && !_dropped;
        if (_config.EnableSuspension)
        {
            int mask = 0;
            for (int i = 0; i < limbs; i++) if (input[i].Holding) mask |= 1 << i;
            if (mask != 0) _config.Style = Anatomy.Posture.Fitting(hold.Take == HoldTake.Pin ? HoldStyle.PinToGround : HoldStyle.Suspend, mask);
            _config.LiftSeconds = _config.Style == HoldStyle.PinToGround ? 1.35f : 3.4f;
            _config.MaxAnchorSpeed = 2.4f;
            if (_choice != hold.Choice) { _choice = hold.Choice; _config.MotionSeed = _choice & 1023; _config.RerollRequest++; }
            _up += dt;
        }
        else { _config.MaxAnchorSpeed = 1.8f; if (_controller.Lift <= 0f && _controller.Phase != HoldPhase.Releasing) _up = 0f; }
        // the more that have hold, the harder it fights them; lifted it tires a little, held down a lot
        _strain += ((held switch { 0 => 0f, 1 => 0.28f, 2 => 0.46f, 3 => 0.68f, _ => 0.92f }) - _strain) * (1f - Exp(-dt * 2.2f));
        float tired = Smooth(Saturate(_up / 9f));
        _solver.Travel = _config.Style == HoldStyle.Suspend;
        _controller.Struggle = _solver.Struggle = _config.Style == HoldStyle.PinToGround && _up > 0f ? Lerp(0.50f, 0.20f, tired) : _strain * Lerp(1f, 0.72f, tired);
        // dropped, it goes on struggling with nothing, in fits that die down
        _lain = _up > 0f && _controller.Phase == HoldPhase.Releasing ? _lain + dt : 0f;
        _solver.Twitch = _lain > 0f ? Smooth(Saturate((_lain - 0.35f) / 0.4f)) * Lerp(1f, 0.45f, Saturate(_lain / Lie)) * _controller.BlendWeight : 0f;
        _solver.Landing = _lain > 0f ? Smooth(Saturate((_lain - 0.35f) / 0.4f)) * (1f - Smooth(Saturate((_lain - 0.9f) / 0.6f))) : 0f;
        // with the arms bound behind it braces its back; limp, the arms would straighten and wring the chest round
        bool bound = _controller.ArmsInEffect == ArmPose.BehindBack && _controller.Lift > 0f;
        _solver.ArmsStruggle = bound ? 0.12f : 1f;
        _solver.LimpTorso = Lerp(_solver.LimpTorso, bound ? 0f : LimpTorso, 1f - Exp(-dt * 4f));
        _solver.LimpArms = Lerp(_solver.LimpArms, bound ? 1f : LimpArms, 1f - Exp(-dt * 4f));
        // borne up through something thick, it is not tossed; hanging there it may swing again
        float heavy = _up > 0f && _config.Style == HoldStyle.Suspend && !_dropped ? Lerp(1f, 0.16f, Smooth(Saturate((_up - 3.2f) / 2.5f))) : 0f;
        _solver.DampTorso = Lerp(1.2f, 11f, heavy); _solver.DampLimbs = Lerp(1.6f, 7f, heavy);
        _controller.Update(dt, new PlayerFrame { Position = new Vector3(root.X, groundY, root.Z), Rotation = facing }, body, input, ends, home);
        if (!_controller.Active) { _ragdoll.Invalidate(); _brace.Reset(); _hands?.Reset(); _tail?.Reset(); _tailLoose = 0f; _posture = null; _up = _strain = 0f; _dropped = _tempered = false; _wrote = false; return false; }
        float taken = Smooth(_controller.Lift);
        if (_posture != null && taken > 0f) _posture.Carry(_ragdoll.Carriage, _choice, taken); else Array.Clear(_ragdoll.Carriage);

        _controller.Influence.CopyTo(_ragdoll.Influence);
        _controller.Holds.CopyTo(_holds);
        int n = _brace.Apply(dt, _animation, pull, _holds, _controller.Holds.Length, _ragdoll.Influence, body, _controller.Lift, hold.Balance);
        _ragdoll.Step(dt, _animation, _holds.AsSpan(0, n), groundY, Max(_controller.LimpScale, Brace.Slack * _brace.Level), _solver);
        work.CopyTransformsFrom(animated);
        _map.Apply(work, animated, _ragdoll, _animation, rotation, scale, _controller.BlendWeight, _solver.ShoulderHelper, facing, _solver.KneeBoneShare);
        Finish(work, body, root, rotation, scale, groundY, dt);
        for (int i = 0; i < limbs; i++)
            _posted[i] = root + Vector3.Transform(work.Position[_rig.Bone[(int)TentacleHoldController.JointOf(i)]] * scale, rotation);
        return _wrote = true;
    }

    /// While it is off its feet no limb turns faster in its joint than a real one could. Fading from a body thrown on the floor to one that is
    /// up and walking can pass a limb through half a turn, where the way round changes between two frames.
    void Temper(TentacleModelPose work, float dt)
    {
        const float Fastest = 13f;   // radians a second
        float most = Fastest * dt;
        for (int s = 6; s < TentacleRagdoll.Segments; s++)
        {
            int bone = _rig!.Bone[s], parent = _rig.Bone[TentacleRagdoll.ParentOf[s]];
            Quaternion now = Quaternion.Normalize(Quaternion.Conjugate(work.Rotation[parent]) * work.Rotation[bone]);
            if (_up > 0f && _tempered)
            {
                float angle = TentaclePoseMath.AngleBetween(_joint[s], now);
                if (angle > most && angle > 1e-3f)
                {
                    now = Quaternion.Normalize(Quaternion.Slerp(_joint[s], now, most / angle));
                    work.RotateSubtree(bone, work.Position[bone], Quaternion.Normalize(work.Rotation[parent] * now * Quaternion.Conjugate(work.Rotation[bone])));
                }
            }
            _joint[s] = now;
        }
        _tempered = true;
    }

    /// What is done to the solved pose before it is drawn: palms laid flat, the skin kept out of the floor, the tail swung.
    void Finish(TentacleModelPose work, in BodyMetrics body, Vector3 root, Quaternion rotation, Vector3 scale, float groundY, float dt)
    {
        float lift = _controller.Lift, down = Max(0.1f, scale.Y), floor = (groundY - root.Y) / down;
        // faded with the hold, so that a standing body is left exactly as it was animated; one that was dropped may be on the floor
        float gate = _controller.BlendWeight * (_controller.Phase == HoldPhase.Releasing && _up > 0f ? 1f : TentaclePoseMath.SmoothStep(0f, 0.5f, lift));
        LiftPose pose = _controller.Pose;
        bool pinned = _config.Style == HoldStyle.PinToGround;
        if (pinned && gate > 0f) _hands!.Apply(work, floor, gate, pose.Kind != LiftArchetype.OnBack || pose.Ground == GroundShape.TorsoRaised, body.Scale / down, Math.Clamp(dt, 0.001f, 0.1f));
        else _hands!.Reset();
        if (gate > 0f)
            _contact!.Resolve(work, _skin!, floor, gate, pinned ? TentaclePoseMath.SmoothStep(0.85f, 1f, lift) : 0f, 0, pose.Ground == GroundShape.Flat, _controller.Heave / down);
        Temper(work, dt);
        SwingTail(work, root, rotation, scale, groundY, dt);
    }

    void SwingTail(TentacleModelPose work, Vector3 root, Quaternion rotation, Vector3 scale, float groundY, float dt)
    {
        if (_tail == null) return;
        // only off its feet does it hang and swing; it comes loose, and goes back to the animation, gradually
        bool loose = _controller.Lift > 0.02f || _controller.Phase == HoldPhase.Releasing && _up > 0f && _controller.BlendWeight > 0.6f;
        _tailLoose = Math.Clamp(_tailLoose + (loose ? dt / 0.6f : -dt / 0.45f), 0f, 1f);
        if (_tailLoose <= 0f) { _tail.Reset(); return; }
        Vector3 World(Vector3 p) => root + Vector3.Transform(p * scale, rotation);
        Quaternion back = Quaternion.Conjugate(rotation);
        Span<(Vector3, Vector3, float)> legs = stackalloc (Vector3, Vector3, float)[4];
        for (int s = 0; s < 2; s++)
        {
            Vector3 J(BodyJoint left) => World(work.Position[_rig!.Bone[(int)left + s]]);
            legs[s * 2] = (J(BodyJoint.HipL), J(BodyJoint.KneeL), 0.08f * scale.Y); legs[s * 2 + 1] = (J(BodyJoint.KneeL), J(BodyJoint.AnkleL), 0.055f * scale.Y);
        }
        _tail.Step(work, World, p => Vector3.Transform(p - root, back) / scale, groundY, dt, _tailSettings, legs, Smooth(_tailLoose));
    }

    /// Where a joint of the learnt skeleton is in a pose.
    public Vector3 At(TentacleModelPose pose, BodyJoint joint, Vector3 root, Quaternion rotation, Vector3 scale)
        => root + Vector3.Transform(pose.Position[_rig!.Bone[(int)joint]] * scale, rotation);
}
