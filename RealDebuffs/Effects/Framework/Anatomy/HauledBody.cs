namespace RealDebuffs.Effects.Framework.Anatomy;

/// The character's body while something hauls on its limbs, lifts it or takes it to the ground. On its feet it keeps its animation, and bears up under
/// the pull (Bearing). Taken off them it is a ragdoll until it is back: hold controller, posture, ragdoll, retargeting, then hands, skin and tail in order, from this frame's animated pose to the one to draw. Plain math; the host reads and writes the skeleton (Posing/BodyPoser), the viewer and the tests a made-up one.
public sealed class HauledBody
{
    readonly TentacleHoldController _controller = new();
    /// How much higher whoever is hung by a line is than what arms lift, in yalms: feet hang down, and must be plainly off the ground.
    public const float HungHigher = 0.30f;
    readonly HoldConfig _config = new() { EnableSuspension = false, PoseVariety = 0f, LiftHeight = 0.34f, Motion = HoldMotion.Carried, Hauled = true, ChestLed = true, GroundStruggle = 0.55f };
    readonly TentacleRagdoll _ragdoll = new();
    readonly TentacleSuspensionSettings _solver = new() { Struggle = 0.35f };
    static readonly float LimpTorso = new TentacleSuspensionSettings().LimpTorso, LimpArms = new TentacleSuspensionSettings().LimpArms;
    readonly Bearing _bearing = new();
    /// The animation as it is borne; and how far the ragdoll has taken over from it, 0..1.
    TentacleModelPose? _borne;
    float _taken;
    readonly RagdollAnimation _animation = new();
    readonly SuspensionHold[] _holds = new SuspensionHold[TentacleHoldController.HoldCount];
    readonly Vector3[] _posted = new Vector3[TentacleHoldController.Limbs];
    readonly TailSettings _tailSettings = new();
    FacingLatch _facing;
    BodyRig? _rig;
    SkinShape? _skin;
    SkinContact? _contact;
    LegLay? _legs; float _rolled, _trailed;
    HandPose? _hands;
    TailSim? _tail;
    Posture? _posture;
    int _choice;
    float _up, _pace, _strain, _tailLoose, _effort;
    /// Off its feet it hangs on a line.
    bool _hung, _pinned;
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
    public bool Active => Hauling || _statue.Active;
    bool Hauling => _controller.Active || _bearing.Active;
    readonly Statue _statue = new();
    /// The part of it that turns to stone.
    public Statue Statue => _statue;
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

    /// This posture, whatever the choice would give: for looking at one.
    public Posture? Shown { get; set; }

    /// Lets go at once, without falling; the next step is the animation again.
    public void Drop()
    {
        _statue.Reset(); _controller.Reset(); _ragdoll.Invalidate(); _bearing.Reset(); _facing.Reset(); _hands?.Reset(); _tail?.Reset();
        _posture = null; _effort = _taken = _up = _pace = _strain = _tailLoose = _lain = 0f; _dropped = _tempered = _wrote = false;
    }

    public HauledBody()
    {
        _config.Choose = mask => { _posture = Shown != null ? Shown : _hung ? Anatomy.Posture.PickHung(mask, _choice) : _pinned ? Anatomy.Posture.PickPin(mask, _choice) : Anatomy.Posture.Pick(_config.Style, mask, _choice); return _posture.Vary(_choice); };
        _controller.Config = _config;
    }

    public void Reset()
    {
        _statue.Forget(); _controller.Reset(); _ragdoll.Invalidate(); _bearing.Reset(); _taken = 0f;
        _facing.Reset(); _hands?.Reset(); _tail?.Reset(); _posture = null; _up = _pace = _strain = _tailLoose = 0f; _dropped = _tempered = false;
        _rig = null; _map = null; _wrote = false;
    }

    /// How the character is dressed, once that is known (SkinShape.Worn), and the bones' own scales; without them the rounded limbs are used.
    public SkinShape? Skin { get => _skin; set { if (value != null && _skin != null && value.Points.Length == _skin.Points.Length) _skin = value; } }
    public Vector3[]? BoneScales { set { if (_contact != null) _contact.BoneScales = value; } }

    /// The shape it is really being held in, which a lost grip can change.
    public GroundShape Ground => _controller.Pose.Ground;

    /// Learns a skeleton: its animated pose, its bind pose and how to find bones by name. The reason when it is no use.
    public string? Learn(TentacleModelPose pose, TentacleModelPose bind, Func<string, int> find)
    {
        Reset();
        if (!TentacleBodyRigResolver.TryResolve(pose, find, LegConvention.Auto, out BodyRig rig, out string failure)) return failure;
        _rig = rig; _map = new TentacleRagdollRig(rig, bind);
        _borne = pose.Clone(); _crown = Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(bind.Rotation[rig.Bone[(int)BodyJoint.Head]]));
        _skin = SkinShape.Rounded(bind, find); _contact = new SkinContact(bind, find); _hands = new HandPose(bind, find); _tail = TailSim.Find(bind, find); _legs = new LegLay(rig, bind);
        return null;
    }

    /// Fills work with the pose to draw and returns true, or false when the animation is to be left alone.
    public bool Step(float dt, TentacleModelPose animated, TentacleModelPose work, BodyHold hold, Vector3 root, Quaternion rotation, Vector3 scale, float groundY)
    {
        bool hauled = Haul(dt, animated, work, hold, root, rotation, scale, groundY);
        return _rig != null && _statue.Step(dt, hauled ? work : animated, work, _rig, hold, !Aloft, root, rotation, scale, groundY) || hauled;
    }

    bool Haul(float dt, TentacleModelPose animated, TentacleModelPose work, BodyHold hold, Vector3 root, Quaternion rotation, Vector3 scale, float groundY)
    {
        if (_rig == null || _map == null) return false;
        if (!hold.Any && !Hauling) { _wrote = _tempered = false; return false; }
        const int limbs = TentacleHoldController.Limbs;
        Span<Vector3> pull = stackalloc Vector3[limbs], borne = stackalloc Vector3[limbs];
        float speed = dt > 1e-4f ? Vector3.Distance(root, _stood) / dt : 0f;
        _stood = root;
        _pace += ((speed is > 0.5f and < 20f ? speed : 0f) - _pace) * (1f - Exp(-dt * 6f));
        bool off = hold.Take != HoldTake.Haul || _controller.Lift > 0.02f || _controller.Phase == HoldPhase.Releasing && _up > 0f;
        _taken = Math.Clamp(_taken + (off ? dt / 0.35f : -dt / 0.40f), 0f, 1f);
        for (int i = 0; i < limbs; i++)
        {
            LimbPull l = hold.Limbs[i];
            Vector3 p = l.Held && TentaclePoseMath.IsFinite(l.Pull) ? l.Pull * hold.Strength : Vector3.Zero;
            pull[i] = p * Smooth(_taken); borne[i] = p - pull[i];
        }
        TentacleModelPose game = animated;
        _bearing.Step(dt, game, _borne!, _rig, borne, rotation, scale, _pace, hold.Balance);
        animated = _borne!;
        // taken off its feet it stays as it was caught, whichever way the character is turned meanwhile
        Quaternion facing = _facing.Update(dt, rotation, root, _controller.Lift > 0.02f || _controller.Phase == HoldPhase.Releasing && _up > 0f, _controller.Active);
        _map.Sample(animated, root, facing, scale, _animation);
        foreach (Vector3 joint in _animation.Joint) if (!TentaclePoseMath.IsFinite(joint)) return false;
        BodyMetrics body = BodyMetrics.FromJoints(_animation.Joint);

        Span<LimbHoldInput> input = stackalloc LimbHoldInput[limbs];
        Span<Vector3> ends = stackalloc Vector3[limbs], home = stackalloc Vector3[limbs];
        for (int i = 0; i < limbs; i++)
        {
            LimbPull l = hold.Limbs[i];
            bool ok = l.Held && TentaclePoseMath.IsFinite(l.Pull) && TentaclePoseMath.IsFinite(l.Root);
            home[i] = _animation.World(TentacleHoldController.JointOf(i));
            ends[i] = _wrote ? _posted[i] : home[i];
            input[i] = new LimbHoldInput { Holding = ok, RootWorld = l.Root, Directed = true, Pull = pull[i] };
        }
        // with no more than one grip left there is nothing to hang by: it falls, lies there a moment and gets up before anything can take hold again
        int held = 0;
        for (int i = 0; i < limbs; i++) if (input[i].Holding) held++;
        bool hang = hold.Take == HoldTake.Hang;
        if (hold.Take != HoldTake.Haul && _controller.Phase != HoldPhase.Releasing) { _hung = hang; _pinned = hold.Take == HoldTake.Pin; }
        _dropped |= _controller.Lift > 0.02f && (hold.Take == HoldTake.Haul || held < (hang ? 1 : 2) || hold.Take == HoldTake.Lift && !(input[0].Holding || input[1].Holding));     // nothing is hung by the feet
        if (_dropped) for (int i = 0; i < limbs; i++) input[i].Holding = false;
        _config.BlendOutSeconds = _up > 0f ? Lerp(1.5f, 0.6f, Saturate((_pace - 1f) / 3f)) : 0.6f;     // slowly, unless it is already running
        _config.FallSeconds = Lerp(Lie, 0.9f, Saturate((_pace - 1f) / 2f));
        _config.EnableSuspension = hold.Take != HoldTake.Haul && !_dropped;
        if (_config.EnableSuspension)
        {
            // an arm left free in a pin that has it reaching for something is put there as the held ones are, by nothing that shows
            if (_pinned && Anatomy.Posture.Reaching(hold.Choice) is var free and > 0)
            {
                int real = 0; for (int i = 0; i < limbs; i++) if (input[i].Holding) real |= 1 << i;
                if ((real & Anatomy.Posture.Wanted(hold.Choice)) == Anatomy.Posture.Wanted(hold.Choice))
                    for (int i = 0; i < 2; i++) if ((free >> i & 1) != 0 && !input[i].Holding) input[i] = new LimbHoldInput { Holding = true, RootWorld = home[i] + Vector3.UnitY, Directed = true };
            }
            int mask = 0;
            for (int i = 0; i < limbs; i++) if (input[i].Holding) mask |= 1 << i;
            _config.MinLimbsToSuspend = hang ? 1 : 2; _config.Hauled = !hang; _config.LiftExtra = hang ? HungHigher : 0f;
            if (mask != 0) _config.Style = hang ? HoldStyle.Suspend : Anatomy.Posture.Fitting(hold.Take == HoldTake.Pin ? HoldStyle.PinToGround : HoldStyle.Suspend, mask);
            _config.LiftSeconds = _config.Style == HoldStyle.PinToGround ? 1.35f : hang ? mask == 15 ? 1.25f : 0.85f : 3.4f;      // a line that is let fly is quicker than arms; by all four the body has to be turned over on the way
            _config.MaxAnchorSpeed = hang ? _posture?.Pose.Slung == true && held == 4 ? 2.2f : 5.2f : 2.4f;
            if (_choice != hold.Choice) { _choice = hold.Choice; _config.MotionSeed = _choice & 1023; _config.RerollRequest++; }
            _up += dt;
        }
        else { _config.MaxAnchorSpeed = 1.8f; if (_controller.Lift <= 0f && _controller.Phase != HoldPhase.Releasing) _up = 0f; }
        // the more that have hold, the harder it fights them; lifted it tires a little, held down a lot
        _strain += ((held switch { 0 => 0f, 1 => 0.28f, 2 => 0.46f, 3 => 0.68f, _ => 0.92f }) - _strain) * (1f - Exp(-dt * 2.2f));
        float tired = Smooth(Saturate(_up / 9f));
        _solver.Travel = _config.Style == HoldStyle.Suspend;
        _controller.Struggle = _solver.Struggle = _config.Style == HoldStyle.PinToGround && _up > 0f ? Lerp(0.50f, 0.20f, tired) : _strain * Lerp(1f, 0.72f, tired);
        _config.HipLed = _pinned; _config.Mired = _pinned && (_choice & Anatomy.Posture.Mired) != 0; _solver.Grounded = _pinned && _config.Style == HoldStyle.PinToGround; _solver.HeadStruggle = _pinned && _config.Style == HoldStyle.PinToGround ? 0.25f : 1f; _solver.TrunkStruggle = _solver.HeadStruggle < 1f ? 0.6f : 1f;
        if (_pinned && _config.Style == HoldStyle.PinToGround && _up > 0f) _controller.Struggle = Lerp(1f, 0.72f, tired);      // as hard as in the air; the muscles less, which would shake the head
        // trying to get free it gives all it has, tired or not; held down the muscles get less of that, or the head would shake
        _effort += (Saturate(hold.Effort) - _effort) * (1f - Exp(-dt * 5f));
        if (_effort > 0.001f)
        {
            _controller.Struggle = Lerp(_controller.Struggle, 1f, _effort);
            _solver.Struggle = Lerp(_solver.Struggle, _solver.Grounded ? Max(_solver.Struggle, 0.65f) : 1f, _effort);
        }
        _solver.Effort = _effort * (_solver.Grounded ? 0.6f : 1f);
        _config.GroundStruggle = Lerp(0.55f, 1.25f, _effort); _config.GroundHaste = Lerp(1f, 1.9f, _effort);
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
        float heavy = _up > 0f && _config.Style == HoldStyle.Suspend && !_dropped ? _hung ? 0.55f : Lerp(1f, 0.16f, Smooth(Saturate((_up - 3.2f) / 2.5f))) : 0f;
        if (_hung && _dropped) heavy = 0.35f;
        _solver.DampTorso = Lerp(1.2f, 11f, heavy); _solver.DampLimbs = Lerp(1.6f, 7f, heavy);
        _controller.Update(dt, new PlayerFrame { Position = new Vector3(root.X, groundY, root.Z), Rotation = facing }, body, input, ends, home);
        if (!_controller.Active) { _ragdoll.Invalidate(); _hands?.Reset(); _tail?.Reset(); _tailLoose = _taken = 0f; _posture = null; _up = _strain = 0f; _dropped = _tempered = false; if (!_bearing.Active) return _wrote = false; }
        if (_taken <= 0f)
        {
            // on its feet: the animation, as it bears up
            _ragdoll.Invalidate(); _tempered = false;
            work.CopyTransformsFrom(animated); Array.Copy(animated.Dirty, work.Dirty, work.Count);
            Post(work, root, rotation, scale);
            return _wrote = true;
        }
        float taken = Smooth(_controller.Lift);
        if (_posture != null && taken > 0f) _posture.Carry(_ragdoll.Carriage, _choice, taken); else Array.Clear(_ragdoll.Carriage);
        for (int i = 1; i <= 3; i++) _ragdoll.Carriage[i].Y += _controller.Twist / 3f;

        _controller.Influence.CopyTo(_ragdoll.Influence);
        _controller.Holds.CopyTo(_holds);
        _ragdoll.Step(dt, _animation, _holds.AsSpan(0, _controller.Holds.Length), groundY, _controller.LimpScale, _solver);
        work.CopyTransformsFrom(animated);
        _map.SteadyShoulders = _config.Style == HoldStyle.PinToGround ? Exp(-dt / 0.06f) : 0f;
        _map.Apply(work, animated, _ragdoll, _animation, rotation, scale, _controller.BlendWeight * Smooth(_taken), _solver.ShoulderHelper, facing, _solver.KneeBoneShare);
        Finish(work, body, root, rotation, scale, groundY, dt);
        for (int i = 0; i < work.Count; i++) work.Dirty[i] |= animated.Dirty[i];
        Post(work, root, rotation, scale);
        return _wrote = true;
    }

    void Post(TentacleModelPose work, Vector3 root, Quaternion rotation, Vector3 scale)
    {
        for (int i = 0; i < _posted.Length; i++)
            _posted[i] = root + Vector3.Transform(work.Position[_rig!.Bone[(int)TentacleHoldController.JointOf(i)]] * scale, rotation);
    }

    /// While it is off its feet no limb turns faster in its joint than a real one could. Fading from a body thrown on the floor to one that is
    /// up and walking can pass a limb through half a turn, where the way round changes between two frames.
    void Temper(TentacleModelPose work, float dt)
    {
        // radians a second; held on the ground, where a leg swings about its whole length, less; and the back less again
        const float Fastest = 12f, Pinned = 8.5f, Trunk = 5f, Arms = 3.5f;     // Arms: pinned and fighting, nearly straight, an elbow would flick over
        bool pinned = _config.Style == HoldStyle.PinToGround && _controller.Lift > 0.5f && _controller.Phase != HoldPhase.Releasing;
        // let go by a line it may be flung round as a whole; what hung head down turns over no faster than it could fall
        {
            const float Whole = 7.5f;
            int hips = _rig!.Bone[0];
            Quaternion now = work.Rotation[hips];
            if ((_hung || _pinned) && _up > 0f && _tempered)
            {
                float angle = TentaclePoseMath.AngleBetween(_joint[0], now);
                if (angle > Whole * dt)
                {
                    now = Quaternion.Normalize(Quaternion.Slerp(_joint[0], now, Whole * dt / angle));
                    work.RotateSubtree(hips, work.Position[hips], Quaternion.Normalize(now * Quaternion.Conjugate(work.Rotation[hips])));
                }
            }
            _joint[0] = now;
        }
        for (int s = 1; s < TentacleRagdoll.Segments; s++)
        {
            int bone = _rig!.Bone[s], parent = _rig.Bone[TentacleRagdoll.ParentOf[s]];
            float most = (s < 6 ? pinned ? Trunk : 99f : s < 10 && pinned && _config.HipLed && _controller.Lift > 0.97f ? Arms : pinned ? Pinned : (_hung || _pinned) && _dropped ? Pinned : Fastest) * dt;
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

    float _raised, _down; bool _raising;
    float _outward, _calm;
    readonly Quaternion[] _kept = new Quaternion[2];
    static readonly BodyJoint[] HeadAndNeck = { BodyJoint.Neck, BodyJoint.Head };

    /// Held down, the neck and head keep the way they are turned, and only drift after what the trunk does under them; let go, it fades.
    void SteadyHead(TentacleModelPose work, bool on, float dt, float floor, float k)
    {
        if (!on && _calm <= 0f || _kept[0] == default)
        {
            for (int i = 0; i < 2; i++) _kept[i] = work.Rotation[_rig!.Bone[(int)HeadAndNeck[i]]];
            if (!on) { _calm = 0f; _room[0] = _room[1] = default; _between = 0f; return; }
        }
        _calm = Toward(_calm, on ? 1f : 0f, dt / 0.8f);
        for (int i = 0; i < 2; i++)
        {
            int bone = _rig!.Bone[(int)HeadAndNeck[i]];
            Quaternion now = work.Rotation[bone];
            _kept[i] = Quaternion.Normalize(Quaternion.Slerp(_kept[i], now, 1f - Exp(-dt / 1.6f)));
            float apart = TentaclePoseMath.AngleBetween(_kept[i], now), most = i == 0 ? 0.40f : 0.55f;
            if (apart > most) _kept[i] = Quaternion.Normalize(Quaternion.Slerp(now, _kept[i], most / apart));
            work.RotateSubtree(bone, work.Position[bone], Quaternion.Normalize(Quaternion.Slerp(now, _kept[i], Smooth(_calm)) * Quaternion.Conjugate(now)));
        }
        Centre(work, Smooth(_calm), dt, k); MakeRoom(work, Smooth(_calm), dt, floor, k);
    }

    /// The crown of the head as the head's bone sees it.
    Vector3 _crown;

    /// Carries the neck and the head in line with the trunk rather than fallen over to a side, with a little left of the way they leaned.
    void Centre(TentacleModelPose work, float amount, float dt, float k)
    {
        // between raised arms it settles toward the side with more room
        float l = Beside(work, 0, k, out _).Length(), r = Beside(work, 1, k, out _).Length(), wide = 0.26f * k;
        _between += (Math.Clamp((Min(l, wide) - Min(r, wide)) / (0.10f * k), -1f, 1f) * 0.07f - _between) * (1f - Exp(-dt / 0.35f));
        Vector3 P(BodyJoint j) => work.Position[_rig!.Bone[(int)j]];
        Vector3 up = TentaclePoseMath.NormalizeOr(P(BodyJoint.Neck) - P(BodyJoint.Spine2), Vector3.UnitY), left = P(BodyJoint.ShoulderL) - P(BodyJoint.ShoulderR);
        left = TentaclePoseMath.NormalizeOr(left - up * Vector3.Dot(left, up), Vector3.UnitX);
        void Upright(BodyJoint joint, Vector3 line, float keep)
        {
            float lean = Asin(Math.Clamp(Vector3.Dot(line, left), -1f, 1f)); Vector3 axis = Vector3.Cross(line, left);
            if (axis.LengthSquared() < 1e-4f) return;
            int bone = _rig!.Bone[(int)joint];
            work.RotateSubtree(bone, work.Position[bone], Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), (keep * Tanh(lean / 0.25f) + _between - lean) * amount));
        }
        Upright(BodyJoint.Neck, TentaclePoseMath.NormalizeOr(P(BodyJoint.Head) - P(BodyJoint.Neck), up), 0.05f);
        Upright(BodyJoint.Head, Vector3.Transform(_crown, work.Rotation[_rig!.Bone[(int)BodyJoint.Head]]), 0.09f);
    }

    /// How far each arm is kept from the middle of the skull, now; and which way the head settles between them, radians to the left.
    readonly Vector3[] _room = new Vector3[2];
    float _between;

    /// From the middle of the skull to the nearest of an arm.
    Vector3 Beside(TentacleModelPose work, int side, float k, out Vector3 at)
    {
        Vector3 P(BodyJoint left) => work.Position[_rig!.Bone[(int)left + side]];
        int head = _rig!.Bone[(int)BodyJoint.Head]; Vector3 skull = work.Position[head] + Vector3.Transform(_crown, work.Rotation[head]) * (0.08f * k), s = P(BodyJoint.ShoulderL), e = P(BodyJoint.ElbowL), w = P(BodyJoint.WristL);
        Vector3 On(Vector3 a, Vector3 b) { Vector3 d = b - a; return a + d * Saturate(Vector3.Dot(skull - a, d) / Max(d.LengthSquared(), 1e-8f)); }
        Vector3 upper = On(s, e), fore = On(e, w); at = Vector3.DistanceSquared(upper, skull) < Vector3.DistanceSquared(fore, skull) ? upper : fore;
        return at - skull;
    }

    /// An arm that lies against the head is moved out from the shoulder until it is beside it; the hand keeps the way it is turned.
    void MakeRoom(TentacleModelPose work, float amount, float dt, float floor, float k)
    {
        float apart = 0.17f * k; Span<Vector3> want = stackalloc Vector3[2];
        for (int side = 0; side < 2; side++)
        {
            Vector3 off = Beside(work, side, k, out Vector3 at), out_ = off; float near = off.Length();
            // on the ground it goes along it, and from under the head out to its own side
            float down = Min(0f, out_.Y), kept = down * Smooth(Saturate((at.Y - floor) / (0.25f * k) - 0.4f));
            if (down < 0f)
            {
                Vector3 own = work.Position[_rig!.Bone[(int)BodyJoint.ShoulderL + side]] - work.Position[_rig.Bone[(int)BodyJoint.ShoulderL + 1 - side]]; own.Y = 0f;
                out_.Y = kept; out_ += TentaclePoseMath.NormalizeOr(own, default) * (kept - down);
            }
            want[side] = near < apart ? TentaclePoseMath.NormalizeOr(out_, default) * (apart - near) : default;
        }
        // wrists held together over the head go over together
        if (_controller.Pose.Arms == ArmPose.Overhead)
        {
            float l = want[0].Length(), r = want[1].Length(), all = Max(l + r, 1e-5f); Vector3 a = want[0], b = want[1];
            // with one on either side of the head, each goes its own way
            float shared = 1f - Min(l, r) / Max(Max(l, r), 1e-5f);
            want[0] = a + b * (r / all * shared); want[1] = b + a * (l / all * shared);
        }
        for (int side = 0; side < 2; side++)
        {
            int top = _rig!.Bone[(int)BodyJoint.ShoulderL + side], hand = _rig.Bone[(int)BodyJoint.WristL + side];
            Beside(work, side, k, out Vector3 at);
            // once held out it is let back only slowly
            _room[side] += (want[side] - _room[side]) * (1f - Exp(-dt / (want[side].LengthSquared() > _room[side].LengthSquared() ? 0.10f : 0.40f)));
            if (_room[side].LengthSquared() < 1e-8f) continue;
            Vector3 root = work.Position[top], from = at - root, to = from + _room[side], axis = Vector3.Cross(from, to);
            if (axis.LengthSquared() < 1e-10f || from.LengthSquared() < 0.0025f * k * k) continue;
            Quaternion kept = work.Rotation[hand]; int elbow = _rig.Bone[(int)BodyJoint.ElbowL + side];
            float over = floor + 0.04f * k, elbowOver = Min(over, work.Position[elbow].Y), handOver = Min(over, work.Position[hand].Y);
            work.RotateSubtree(top, root, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), Min(0.6f, Atan2(axis.Length(), Vector3.Dot(from, to))) * amount));
            // but never into the ground
            void Lift(int joint, float least)
            {
                Vector3 arm = work.Position[joint] - root; float low = least - work.Position[joint].Y; Vector3 flat = arm with { Y = 0f };
                if (low <= 0f || flat.LengthSquared() < 1e-4f) return;
                work.RotateSubtree(top, root, Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(arm, Vector3.UnitY)), Min(0.5f, low / flat.Length())));
            }
            Lift(elbow, elbowOver); Lift(hand, handOver);
            work.RotateSubtree(hand, work.Position[hand], Quaternion.Normalize(kept * Quaternion.Conjugate(work.Rotation[hand])));
        }
    }

    /// Where the middle of the skull is, for reports and tests.
    public Vector3 Skull(TentacleModelPose pose, Vector3 root, Quaternion rotation, Vector3 scale, float up = 0.08f)
        => root + Vector3.Transform((pose.Position[_rig!.Bone[(int)BodyJoint.Head]] + Vector3.Transform(_crown, pose.Rotation[_rig.Bone[(int)BodyJoint.Head]]) * up) * scale, rotation);

    static float Toward(float v, float to, float step) => v < to ? Min(to, v + step) : Max(to, v - step);

    /// What is done to the solved pose before it is drawn: palms laid flat, the skin kept out of the floor, the tail swung.
    void Finish(TentacleModelPose work, in BodyMetrics body, Vector3 root, Quaternion rotation, Vector3 scale, float groundY, float dt)
    {
        float lift = _controller.Lift, down = Max(0.1f, scale.Y), floor = (groundY - root.Y) / down;
        // faded with the hold, so that a standing body is left exactly as it was animated; one that was dropped may be on the floor
        float gate = _controller.BlendWeight * (_controller.Phase == HoldPhase.Releasing && _up > 0f ? 1f : TentaclePoseMath.SmoothStep(0f, 0.5f, lift));
        LiftPose pose = _controller.Pose;
        bool pinned = _config.Style == HoldStyle.PinToGround;
        // which of the two it is can change under way (a grip lost), so each comes and goes by itself
        bool laid = pinned && gate > 0f && _posture is { Laid: true }, knees = pose.Ground is GroundShape.Kneeling or GroundShape.HandsAndKnees;
        // the lift is over the moment they are let go: what is undone then fades with the two below, never at once
        if (_controller.Phase != HoldPhase.Releasing) _down = TentaclePoseMath.SmoothStep(0.35f, 0.95f, lift);
        float down01 = _down;
        if (_posture is { Laid: true } way && way.Body.LegsOut != 0f) _outward = way.Body.LegsOut * PI / 180f;
        _rolled = Toward(_rolled, laid && !knees && _posture!.Body.LegsOut != 0f ? 1f : 0f, dt / 0.6f); _trailed = Toward(_trailed, laid && (knees || pose.Kind == LiftArchetype.OnTummy) ? 1f : 0f, dt / 0.6f);
        _legs!.Roll(work, _outward, Smooth(_rolled) * down01 * gate, dt); _legs.Trail(work, floor, body.Scale / down, Smooth(_trailed) * down01 * gate);
        if (pinned && gate > 0f) _hands!.Apply(work, floor, gate, pose.Kind != LiftArchetype.OnBack || pose.Ground == GroundShape.TorsoRaised, body.Scale / down, Math.Clamp(dt, 0.001f, 0.1f));
        else _hands!.Reset();
        if (gate > 0f)
        {
            _contact!.Resolve(work, _skin!, floor, gate, pinned ? TentaclePoseMath.SmoothStep(0.85f, 1f, lift) : 0f, 0, pose.Ground == GroundShape.Flat, _controller.Heave / down);
            if (pinned)
            {
                // an elbow that brushes the ground would have the whole body hop up in one frame: it is raised at a pace, and an elbow may dip in meanwhile
                float raised = _contact.LastLift;
                _raised = _raising ? _raised + Math.Clamp(raised - _raised, -0.14f * dt / down, 0.24f * dt / down) : raised; _raising = lift > 0.97f;
                work.TranslateSubtree(_rig!.Bone[0], new Vector3(0f, _raised - raised, 0f));
            }
            else _raising = false;
        }
        else _raising = false;
        SteadyHead(work, _pinned && pinned && gate > 0f && lift > 0.97f && _controller.Phase != HoldPhase.Releasing, dt, floor, body.Scale / down);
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
