namespace FPSBooster;

/// World-space strand behavior for one grab tentacle; no native model or player-bone writes are involved.
internal sealed class GrabTentacleDriver
{
    internal const int CenterlineNodes = 24;

    enum GrabState { Idle, Reaching, Holding, Releasing }

    readonly VerletStrand3 _strand = new(CenterlineNodes);
    readonly Vector3[] _guide = new Vector3[CenterlineNodes];
    // Where the strand physically was when it last changed what it is doing; the new guide is eased in from there, so a
    // state change never moves the pinned tip or rewrites every link's rest length in a single frame.
    readonly Vector3[] _fromPose = new Vector3[CenterlineNodes];
    float _blendAge, _blendSeconds;
    GrabState _guideState;
    Vector3 _anchor;
    Vector3 _rootWorld;
    float _yaw;
    float _phase;
    float _stateAge;
    GrabState _state;
    bool _enabled;
    int _wrapStartIndex;
    bool _hasWrapTarget;
    readonly TentacleSkinWrap _skinWrap = new();
    Vector3 _limbFront;
    LimbSkinProfile _skinProfile = LimbSkinProfile.Forearm();
    SkinWrapSettings _skinSettings = SkinWrapSettings.Default(0.05f);
    float _stepDt = 1f / 60f;
    float _presence = 1f;
    bool _retiring;
    readonly TentacleBodyCollider _collider = new();
    TentacleBodyShape? _body;
    int _bodyLimb = -1;
    const float EmergeSeconds = 0.35f, RetireSeconds = 0.55f;
    const float ReachBlendSeconds = 0.30f, HoldBlendSeconds = 0.32f, ReleaseBlendSeconds = 0.55f;

    /// World position of the tentacle's ground root (the pre-lift tug direction and the strand's start).
    public Vector3 RootWorld => _rootWorld;

    /// Per-frame inputs for the coil: the limb's front direction, its cross-section and the wrap settings.
    public void SetSkin(Vector3 limbFront, LimbSkinProfile profile, in SkinWrapSettings settings)
    {
        _limbFront = limbFront;
        _skinProfile = profile;
        _skinSettings = settings;
    }

    /// The body to steer round, and the limb this tentacle is after (-1 = keep the last one, so a letting-go coil is not shoved off its limb).
    public void SetBody(TentacleBodyShape? body, int limb)
    {
        _body = body;
        if (limb >= 0) _bodyLimb = limb;
    }

    /// Index where the coil begins in Centerline (valid while HasWrapTarget).
    public int WrapStartIndex => _wrapStartIndex;
    public bool HasWrapTarget => _hasWrapTarget;

    public bool IsEnabled => _enabled;
    public bool IsHolding => _state == GrabState.Holding && _enabled;
    public bool IsReaching => _state == GrabState.Reaching && _enabled;
    public bool IsEngaged => (_state == GrabState.Reaching || _state == GrabState.Holding) && _enabled;
    public bool CanAcquire => _state == GrabState.Idle && _enabled && !_retiring;
    /// 0..1 visibility: a relief tentacle grows out of the ground and sinks back into it, so it never pops in or out.
    public float Presence => _presence;
    public bool IsRetiring => _retiring;
    public float DistanceToAnchor(Vector3 worldPosition) => Vector3.Distance(_anchor, worldPosition);
    public float DistanceSquaredToAnchor(Vector3 worldPosition) => Vector3.DistanceSquared(_anchor, worldPosition);
    public float Phase => _phase;
    public ReadOnlySpan<Vector3> Centerline => _strand.Pos;
    public string Status => _enabled
        ? $"{_state}; root=({_anchor.X:F1},{_anchor.Y:F1},{_anchor.Z:F1}); centerline={_strand.Count} nodes"
        : "stopped";

    public GrabTentacleDriver()
    {
        _strand.PinStart = true;
        _strand.PinEnd = false;
        _strand.Gravity = new Vector3(0f, -1.8f, 0f);
        _strand.Drag = 5.5f;
        _strand.Iterations = 14;
        _strand.BendStiffness = 0.30f;
    }

    public void Start(Vector3 anchor, float yaw, float phase, float now, bool emerge = false)
    {
        _presence = emerge ? 0f : 1f;
        _retiring = false;
        _anchor = anchor;
        _yaw = yaw;
        _phase = phase;
        _stateAge = 0f;
        _state = GrabState.Idle;
        _blendSeconds = 0f;
        _guideState = GrabState.Idle;
        _hasWrapTarget = false;
        _skinWrap.Reset();
        _bodyLimb = -1;
        _collider.Reset();
        _enabled = true;
        _rootWorld = anchor + Vector3.UnitY * 0.055f;
        _strand.FloorY = anchor.Y;
        BuildIdleGuide(now);
        _strand.Place(_guide);
        _strand.PinEnd = false;
    }

    /// Lets go: a reaching or holding tentacle unwinds and retracts to its idle pose.
    public void Release()
    {
        if (_state is not (GrabState.Reaching or GrabState.Holding))
            return;
        _state = GrabState.Releasing;
        _stateAge = 0f;
    }

    /// Lets go and sinks away; the driver stops itself once it has faded out.
    public void Retire()
    {
        if (!_enabled)
            return;
        Release();
        _retiring = true;
    }

    public void Stop()
    {
        _enabled = false;
        _retiring = false;
        _state = GrabState.Idle;
        _strand.PinEnd = false;
    }

    public void Step(float dt, float now, Vector3 playerPosition, bool hasLimb, Vector3 limbProximal,
        Vector3 limbDistal, float activationRadius, float releaseDistance, float tentacleBaseRadius)
    {
        if (!_enabled) return;
        float safeDt = Math.Clamp(dt, 0f, 0.1f);
        _stepDt = safeDt;
        _stateAge += safeDt;
        if (_retiring)
        {
            _presence = Max(0f, _presence - safeDt / RetireSeconds);
            if (_presence <= 0f)
            {
                Stop();
                return;
            }
        }
        else if (_presence < 1f)
            _presence = Min(1f, _presence + safeDt / EmergeSeconds);

        Vector3 midpoint = (limbProximal + limbDistal) * 0.5f;
        float playerDistanceSquared = Vector3.DistanceSquared(_anchor, playerPosition);
        float targetDistanceSquared = hasLimb ? Vector3.DistanceSquared(_anchor, midpoint) : float.PositiveInfinity;
        float activationRadiusSquared = activationRadius * activationRadius;
        float releaseDistanceSquared = releaseDistance * releaseDistance;

        switch (_state)
        {
            case GrabState.Idle:
                if (hasLimb && targetDistanceSquared <= activationRadiusSquared)
                {
                    _state = GrabState.Reaching;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Reaching:
                if (!hasLimb || playerDistanceSquared > releaseDistanceSquared)
                {
                    _state = GrabState.Releasing;
                    _stateAge = 0f;
                }
                else if (Vector3.DistanceSquared(_strand.Pos[CenterlineNodes - 1], limbDistal) < 0.24f * 0.24f || _stateAge >= 0.85f)
                {
                    _skinWrap.Reset(); // a new grip picks its start angle and winding from the strand's approach
                    _state = GrabState.Holding;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Holding:
                if (!hasLimb || playerDistanceSquared > releaseDistanceSquared)
                {
                    _state = GrabState.Releasing;
                    _stateAge = 0f;
                }
                break;
            case GrabState.Releasing:
                // Only once the guide has finished easing back: on the first frames it still lies where the grip was, so the
                // tip is trivially "home" and the strand would jump to its idle shape without ever retracting.
                if (_stateAge >= ReleaseBlendSeconds && Vector3.DistanceSquared(_strand.Pos[CenterlineNodes - 1], _guide[CenterlineNodes - 1]) < 0.30f * 0.30f)
                {
                    _state = GrabState.Idle;
                    _stateAge = 0f;
                }
                break;
        }

        if (_state == GrabState.Holding && !hasLimb)
            _state = GrabState.Releasing;

        switch (_state)
        {
            case GrabState.Reaching:
                BuildReachGuide(limbDistal);
                _strand.ShapeStiffness = 118f;
                _strand.Drag = 8f;
                _strand.BendStiffness = 0.46f;
                _strand.PinEnd = false;
                break;
            case GrabState.Holding:
                BuildWrapGuide(limbProximal, limbDistal, tentacleBaseRadius);
                _strand.ShapeStiffness = 154f;
                _strand.Drag = 10f;
                // The old 0.68 bend resistance fought the tight curvature needed to encircle
                // a limb, flattening the helix into a broad hook. Let the guide drive the coil.
                _strand.BendStiffness = 0.06f;
                _strand.PinEnd = true;
                break;
            case GrabState.Releasing:
                BuildIdleGuide(now);
                _strand.ShapeStiffness = 92f;
                _strand.Drag = 14f; // damping ratio ~0.7: it draws back once instead of bouncing
                _strand.BendStiffness = 0.34f;
                _strand.PinEnd = false;
                break;
            default:
                BuildIdleGuide(now);
                _strand.ShapeStiffness = 56f;
                _strand.Drag = 9.5f;
                _strand.BendStiffness = 0.28f;
                _strand.PinEnd = false;
                break;
        }

        EaseInNewGuide(safeDt);

        if (_body is { Count: > 0 } body)
        {
            // The coil lies on the skin already; everything before it has to find a way round.
            int freeEnd = _state == GrabState.Holding && _hasWrapTarget ? _wrapStartIndex : CenterlineNodes;
            _collider.Prepare(body, CenterlineNodes, freeEnd, _bodyLimb, tentacleBaseRadius * _presence, _rootWorld);
            _collider.Route(_guide, _strand.FloorY, _stepDt);
            _collider.Gather(_strand.Pos, _guide);
            _strand.Collider = _collider;
        }
        else _strand.Collider = null;

        _strand.Length = Math.Clamp(GuideLength(_guide), 0.35f, 5.5f);
        // The approach is much longer than the coil. Uniform link lengths stretch the short
        // wrap section open, so preserve the guide's actual spacing along every link.
        _strand.SetRestLengths(_guide);
        for (int i = 0; i < CenterlineNodes; i++)
            _strand.Target[i] = _guide[i];
        _strand.SetEnds(_rootWorld, _guide[CenterlineNodes - 1]);
        _strand.Step(dt);
    }

    /// Settling from releasing into idle keeps the same guide, so only real changes of intent start a blend.
    void EaseInNewGuide(float dt)
    {
        if (_state != _guideState)
        {
            float seconds = _state switch
            {
                GrabState.Reaching => ReachBlendSeconds,
                GrabState.Holding => HoldBlendSeconds,
                GrabState.Releasing => ReleaseBlendSeconds,
                _ => 0f,
            };
            if (seconds > 0f)
            {
                _strand.Pos.CopyTo(_fromPose, 0);
                _collider.Reset(); // that pose already includes the old detour, so the route starts over from it
                _blendAge = 0f;
                _blendSeconds = seconds;
            }
            _guideState = _state;
        }

        if (_blendSeconds <= 0f) return;
        _blendAge += dt;
        float t = Saturate(_blendAge / _blendSeconds);
        if (t >= 1f) { _blendSeconds = 0f; return; }
        float blend = t * t * (3f - 2f * t);
        for (int i = 0; i < CenterlineNodes; i++)
            _guide[i] = Vector3.Lerp(_fromPose[i], _guide[i], blend);
    }

    void BuildIdleGuide(float now)
    {
        _hasWrapTarget = false;
        Vector3 up = Vector3.UnitY;
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw));
        Vector3 tip = _rootWorld + up * (0.42f + 0.08f * Sin(now * 1.1f + _phase)) + forward * 0.08f;
        BuildBezier(_rootWorld, _rootWorld + up * 0.24f + forward * 0.10f,
            tip - up * 0.10f, tip, _guide);
    }

    void BuildReachGuide(Vector3 target)
    {
        _hasWrapTarget = false;
        Vector3 delta = target - _rootWorld;
        Vector3 direction = delta.LengthSquared() > 1e-6f ? Vector3.Normalize(delta) : Vector3.UnitZ;
        Vector3 side = SafePerpendicular(direction);
        Vector3 p1 = _rootWorld + Vector3.UnitY * 0.60f + direction * 0.25f + side * Sin(_phase) * 0.12f;
        Vector3 p2 = target - direction * 0.34f + Vector3.UnitY * 0.22f;
        BuildBezier(_rootWorld, p1, p2, target, _guide);
    }

    void BuildWrapGuide(Vector3 proximal, Vector3 distal, float tentacleBaseRadius)
    {
        SkinWrapSettings settings = _skinSettings;
        settings.TubeRadius = tentacleBaseRadius * 0.78f;
        var limb = new WrapLimb { Start = proximal, End = distal, Front = _limbFront };
        _hasWrapTarget = _skinWrap.TryBuild(_rootWorld, limb, _skinProfile, settings, _stepDt, _guide, out _wrapStartIndex);
        if (!_hasWrapTarget)
            BuildReachGuide(distal);
    }

    static void BuildBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3[] output)
    {
        for (int i = 0; i < output.Length; i++)
            output[i] = TentaclePoseMath.CubicBezier(p0, p1, p2, p3, i / (output.Length - 1f));
    }

    static float GuideLength(Vector3[] points)
    {
        float length = 0f;
        for (int i = 1; i < points.Length; i++)
            length += Vector3.Distance(points[i - 1], points[i]);
        return length;
    }

    static Vector3 SafePerpendicular(Vector3 direction)
    {
        Vector3 value = Vector3.Cross(direction, Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        return value.LengthSquared() > 1e-6f ? Vector3.Normalize(value) : Vector3.UnitX;
    }
}

/// When a lifted player is held by a tentacle rooted far off to the side, a closer one takes over.
public sealed class HandoffSettings
{
    public bool Enabled = true;
    /// A tentacle whose root is farther than this (horizontally, in yalms) from the limb it holds counts as stretched.
    public readonly float Distance = 1.6f;
    /// Lift progress (0..1) the player must reach before a swap is considered.
    public readonly float MinLift = 0.5f;
    /// How far outward of the limb, horizontally, the relief's root is placed, so it rises beside the limb rather than through the body.
    public readonly float RootOffset = 0.45f;
    /// Seconds the relief must have held the limb before the far tentacle lets go; both hold in between.
    public readonly float Overlap = 0.5f;
    /// Seconds before the same limb is reconsidered after a swap or a failed attempt.
    public float Cooldown = 1.5f;
    /// A relief that has not taken hold within this many seconds gives up.
    public float GiveUpSeconds = 3.5f;
    public readonly int MaxAtOnce = 2;
}

/// The tentacles of one grab test: which limb each has claimed, stepping them, and swapping a far one for a closer one. A relief tentacle is raised from the ground beside the lifted limb, wraps it while the far tentacle still holds it, and only then does the far one let go, so the limb is never left without a holder. Pure: the lab supplies the limbs and a ground sampler, and the drivers do the moving.
internal sealed class TentacleCrew
{
    public const int PrimaryCount = 4;
    public const int DriverCount = 8;
    const float StartUpSeconds = 0.8f;

    /// Drivers 0..3 are the ring spawned with the test; 4..7 are relief tentacles, running only while one is needed.
    public readonly GrabTentacleDriver[] Drivers = new GrabTentacleDriver[DriverCount];
    /// The limb each driver has claimed, or -1.
    public readonly int[] AssignedLimb = new int[DriverCount];
    readonly bool[] _claimed = new bool[PrimaryCount];

    readonly bool[] _relief = new bool[DriverCount];
    readonly int[] _takesOverFrom = new int[DriverCount];   // for a relief still relieving: the driver it replaces
    readonly float[] _startedAt = new float[DriverCount];
    readonly float[] _holdingSince = new float[DriverCount];
    readonly float[] _limbCooldown = new float[PrimaryCount];

    /// The posed body this frame, or null when the body is not being posed.
    public TentacleBodyShape? Body;

    public int Swaps { get; private set; }
    public int Attempts { get; private set; }
    public int GaveUp { get; private set; }

    public TentacleCrew()
    {
        for (int i = 0; i < DriverCount; i++)
            Drivers[i] = new GrabTentacleDriver();
        Reset();
    }

    public void Reset()
    {
        Array.Fill(AssignedLimb, -1);
        Array.Fill(_relief, false);
        Array.Fill(_takesOverFrom, -1);
        Array.Fill(_holdingSince, -1f);
        Array.Clear(_limbCooldown);
        Swaps = Attempts = GaveUp = 0;
    }

    /// Relief drivers are the ones above the ring of primaries; this says whether one is currently in use.
    public bool IsRelief(int driver) => _relief[driver];

    /// True while the relief for this driver is wrapping a limb that its far tentacle still holds too.
    public bool IsOverlapping(int driver) => _relief[driver] && _takesOverFrom[driver] >= 0;

    public int ReliefsInProgress
    {
        get
        {
            int n = 0;
            for (int k = PrimaryCount; k < DriverCount; k++)
                if (_relief[k] && _takesOverFrom[k] >= 0) n++;
            return n;
        }
    }

    /// One frame. Idle primaries claim the nearest free limb, every driver steps, then a hand-off may start, progress or finish; true while any tentacle holds. limbProximal/limbDistal/limbValid describe the four limbs; ground returns the ground point under a horizontal position, or null; prepare(driver, limb) runs just before a driver steps toward a limb (the lab sets its skin there).
    public bool Step(HandoffSettings s, float dt, float now, float lift, bool lifted, Vector3 playerPosition,
        ReadOnlySpan<Vector3> limbProximal, ReadOnlySpan<Vector3> limbDistal, ReadOnlySpan<bool> limbValid,
        float activationRadius, float releaseDistance, float baseRadius, Func<Vector3, Vector3?> ground, Action<int, int>? prepare = null)
    {
        int limbCount = Math.Min(PrimaryCount, limbValid.Length);

        // Limbs already approached or held stay claimed, so the idle tentacles do not all pick the same wrist.
        Array.Clear(_claimed);
        for (int i = 0; i < DriverCount; i++)
        {
            int assigned = AssignedLimb[i];
            if (Drivers[i].IsEngaged && assigned >= 0 && assigned < limbCount && limbValid[assigned])
                _claimed[assigned] = true;
        }

        bool anyHolding = false;
        for (int i = 0; i < DriverCount; i++)
        {
            GrabTentacleDriver driver = Drivers[i];
            if (!driver.IsEnabled)
                continue;

            int limb = -1;
            int assignedLimb = AssignedLimb[i];
            bool assignedOk = assignedLimb >= 0 && assignedLimb < limbCount && limbValid[assignedLimb];
            // A relief tentacle is aimed at its limb from the moment it is raised, until it has let go of it.
            bool reliefAiming = _relief[i] && !driver.IsRetiring && !(driver.CanAcquire && now - _startedAt[i] > StartUpSeconds);
            if (driver.IsEngaged || reliefAiming)
            {
                if (assignedOk)
                    limb = assignedLimb;
            }
            else if (driver.CanAcquire && i < PrimaryCount)
            {
                float bestDistanceSquared = activationRadius * activationRadius;
                for (int candidate = 0; candidate < limbCount; candidate++)
                {
                    if (!limbValid[candidate] || _claimed[candidate])
                        continue;

                    float distanceSquared = driver.DistanceSquaredToAnchor((limbProximal[candidate] + limbDistal[candidate]) * 0.5f);
                    if (distanceSquared < bestDistanceSquared)
                    {
                        bestDistanceSquared = distanceSquared;
                        limb = candidate;
                    }
                }

                if (limb >= 0)
                {
                    AssignedLimb[i] = limb;
                    _claimed[limb] = true;
                }
            }

            bool hasLimb = limb >= 0;
            if (hasLimb)
                prepare?.Invoke(i, limb);
            driver.SetBody(Body, limb);

            // A relief is placed right under its limb, so it is always in range; it also emerges at reduced girth.
            driver.Step(dt, now, playerPosition, hasLimb, hasLimb ? limbProximal[limb] : default, hasLimb ? limbDistal[limb] : default,
                _relief[i] ? float.MaxValue : activationRadius, releaseDistance, baseRadius * Lerp(0.5f, 1f, driver.Presence));

            if (!driver.IsEngaged && !_relief[i])
                AssignedLimb[i] = -1;
            anyHolding |= driver.IsHolding;
        }

        Update(s, now, lift, lifted, playerPosition, limbProximal, limbDistal, limbValid, ground);
        return anyHolding;
    }

    void Update(HandoffSettings s, float now, float lift, bool lifted, Vector3 playerPosition,
        ReadOnlySpan<Vector3> limbProximal, ReadOnlySpan<Vector3> limbDistal, ReadOnlySpan<bool> limbValid, Func<Vector3, Vector3?> ground)
    {
        GrabTentacleDriver[] drivers = Drivers;
        int[] assignedLimb = AssignedLimb;
        for (int k = PrimaryCount; k < DriverCount; k++)
            if (_relief[k])
                Progress(s, now, k, drivers, assignedLimb);

        if (!s.Enabled || !lifted || lift < s.MinLift || ReliefsInProgress >= s.MaxAtOnce)
            return;

        // The most stretched tentacle first, one new relief per frame.
        int best = -1;
        float bestFarSquared = s.Distance * s.Distance;
        for (int p = 0; p < PrimaryCount; p++)
        {
            int limb = assignedLimb[p];
            if (!drivers[p].IsHolding || limb < 0 || limb >= Math.Min(PrimaryCount, limbValid.Length) || !limbValid[limb] || _limbCooldown[limb] > now)
                continue;
            if (HasRelief(limb, drivers, assignedLimb))
                continue;

            float farSquared = HorizontalSquared(drivers[p].RootWorld - (limbProximal[limb] + limbDistal[limb]) * 0.5f);
            if (farSquared > bestFarSquared)
            {
                bestFarSquared = farSquared;
                best = p;
            }
        }

        if (best < 0)
            return;

        int limbIndex = assignedLimb[best];
        Vector3 mid = (limbProximal[limbIndex] + limbDistal[limbIndex]) * 0.5f;
        Attempts++;
        Vector3? root = ChooseRoot(s, mid, playerPosition, drivers[best].RootWorld, ground, Body, limbIndex);
        int free = FreeRelief(drivers);
        if (root is not { } start || free < 0 || HorizontalSquared(start - mid) > bestFarSquared * 0.36f)
        {
            _limbCooldown[limbIndex] = now + s.Cooldown;   // no useful spot: look again later, not every frame
            return;
        }

        drivers[free].Start(start, Atan2(mid.X - start.X, mid.Z - start.Z), free * 1.7f, now, emerge: true);
        assignedLimb[free] = limbIndex;
        _relief[free] = true;
        _takesOverFrom[free] = best;
        _startedAt[free] = now;
        _holdingSince[free] = -1f;
    }

    void Progress(HandoffSettings s, float now, int k, GrabTentacleDriver[] drivers, int[] assignedLimb)
    {
        GrabTentacleDriver driver = drivers[k];
        if (!driver.IsEnabled)
        {
            _relief[k] = false;
            _takesOverFrom[k] = -1;
            return;
        }

        int limb = assignedLimb[k];
        if (_takesOverFrom[k] >= 0)
        {
            int p = _takesOverFrom[k];
            bool farStillHolds = limb >= 0 && assignedLimb[p] == limb && drivers[p].IsHolding;
            _holdingSince[k] = driver.IsHolding ? (_holdingSince[k] < 0f ? now : _holdingSince[k]) : -1f;

            if (driver.IsHolding && now - _holdingSince[k] >= s.Overlap)
            {
                if (farStillHolds)
                {
                    drivers[p].Release();
                    assignedLimb[p] = -1;
                }
                _takesOverFrom[k] = -1;
                Swaps++;
                if (limb >= 0)
                    _limbCooldown[limb] = now + s.Cooldown;
            }
            else if (now - _startedAt[k] > s.GiveUpSeconds || (!farStillHolds && !driver.IsEngaged && now - _startedAt[k] > 0.6f))
            {
                // It never took hold, or the limb was let go while it was still on its way.
                driver.Retire();
                assignedLimb[k] = -1;
                _takesOverFrom[k] = -1;
                GaveUp++;
                if (limb >= 0)
                    _limbCooldown[limb] = now + s.Cooldown;
            }
            return;
        }

        // It holds the limb on its own now; when the limb is finally let go it sinks away instead of idling as a fifth tentacle.
        if (!driver.IsEngaged && driver.CanAcquire && now - _startedAt[k] > StartUpSeconds)
        {
            driver.Retire();
            assignedLimb[k] = -1;
        }
    }

    /// Whether some tentacle is already relieving, or has relieved, this limb.
    bool HasRelief(int limb, GrabTentacleDriver[] drivers, int[] assignedLimb)
    {
        for (int k = PrimaryCount; k < DriverCount; k++)
            if (_relief[k] && assignedLimb[k] == limb && drivers[k].IsEnabled && !drivers[k].IsRetiring)
                return true;
        return false;
    }

    static int FreeRelief(GrabTentacleDriver[] drivers)
    {
        for (int k = PrimaryCount; k < DriverCount; k++)
            if (!drivers[k].IsEnabled)
                return k;
        return -1;
    }

    /// A ground point just outside the limb, horizontally: away from the body when the limb is out to a side, otherwise on the side the old tentacle came from. With a body to go round, other directions and a wider berth are tried too, and the clearest way up to the limb wins.
    static Vector3? ChooseRoot(HandoffSettings s, Vector3 limbMid, Vector3 playerPosition, Vector3 oldRoot, Func<Vector3, Vector3?> ground,
        TentacleBodyShape? body, int limb)
    {
        Vector3 outward = new(limbMid.X - playerPosition.X, 0f, limbMid.Z - playerPosition.Z);
        if (outward.LengthSquared() < 0.25f * 0.25f)
            outward = new Vector3(oldRoot.X - limbMid.X, 0f, oldRoot.Z - limbMid.Z);
        if (outward.LengthSquared() < 1e-6f)
            outward = Vector3.UnitZ;
        outward = Vector3.Normalize(outward);

        if (body is not { Count: > 0 })
            return ground(limbMid + outward * s.RootOffset);

        Vector3? best = null;
        float bestScore = float.MaxValue;
        for (int ring = 0; ring < 3; ring++)
        for (int turn = 0; turn < 8; turn++)
        {
            // 0, +45, -45, +90, -90, +135, -135, 180 degrees
            float angle = (turn + 1) / 2 * (PI / 4f) * ((turn & 1) == 1 ? 1f : -1f);
            float radius = s.RootOffset + ring * 0.3f;
            Vector3 direction = Vector3.Transform(outward, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle));
            if (ground(limbMid + direction * radius) is not { } spot) continue;

            // The way up: out of the ground, then across to the limb.
            float blocked = 0f;
            Vector3 p1 = spot + Vector3.UnitY * 0.6f, p2 = limbMid + direction * 0.3f, previous = spot;
            for (int i = 1; i <= 12; i++)
            {
                Vector3 next = TentaclePoseMath.CubicBezier(spot, p1, p2, limbMid, i / 12f);
                blocked += body.Penetration(previous, next, 0.03f, limb);
                previous = next;
            }
            float score = blocked * 20f + Abs(angle) / PI * 0.3f + ring * 0.25f;
            if (score < bestScore) { bestScore = score; best = spot; }
        }
        return best;
    }

    static float HorizontalSquared(Vector3 v) => v.X * v.X + v.Z * v.Z;
}
