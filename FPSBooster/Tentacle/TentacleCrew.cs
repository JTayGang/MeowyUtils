namespace FPSBooster;

/// When a lifted player is held by a tentacle rooted far off to the side, a closer one takes over.
public sealed class HandoffSettings
{
    public bool Enabled = true;
    /// A tentacle whose root is farther than this (horizontally, in yalms) from the limb it holds counts as stretched.
    public float Distance = 1.6f;
    /// Lift progress (0..1) the player must reach before a swap is considered.
    public float MinLift = 0.5f;
    /// How far outward of the limb, horizontally, the relief's root is placed, so it rises beside the limb rather than through the body.
    public float RootOffset = 0.45f;
    /// Seconds the relief must have held the limb before the far tentacle lets go; both hold in between.
    public float Overlap = 0.5f;
    /// Seconds before the same limb is reconsidered after a swap or a failed attempt.
    public float Cooldown = 1.5f;
    /// A relief that has not taken hold within this many seconds gives up.
    public float GiveUpSeconds = 3.5f;
    public int MaxAtOnce = 2;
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
                float bestDistance = activationRadius;
                for (int candidate = 0; candidate < limbCount; candidate++)
                {
                    if (!limbValid[candidate] || _claimed[candidate])
                        continue;

                    float distance = driver.DistanceToAnchor((limbProximal[candidate] + limbDistal[candidate]) * 0.5f);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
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
        float bestFar = s.Distance;
        for (int p = 0; p < PrimaryCount; p++)
        {
            int limb = assignedLimb[p];
            if (!drivers[p].IsHolding || limb < 0 || limb >= Math.Min(PrimaryCount, limbValid.Length) || !limbValid[limb] || _limbCooldown[limb] > now)
                continue;
            if (HasRelief(limb, drivers, assignedLimb))
                continue;

            float far = Horizontal(drivers[p].RootWorld - (limbProximal[limb] + limbDistal[limb]) * 0.5f);
            if (far > bestFar)
            {
                bestFar = far;
                best = p;
            }
        }

        if (best < 0)
            return;

        int limbIndex = assignedLimb[best];
        Vector3 mid = (limbProximal[limbIndex] + limbDistal[limbIndex]) * 0.5f;
        Attempts++;
        Vector3? root = ChooseRoot(s, mid, playerPosition, drivers[best].RootWorld, ground);
        int free = FreeRelief(drivers);
        if (root is not { } start || free < 0 || Horizontal(start - mid) > bestFar * 0.6f)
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

    /// A ground point just outside the limb, horizontally: away from the body when the limb is out to a side, otherwise on the side the old tentacle came from.
    static Vector3? ChooseRoot(HandoffSettings s, Vector3 limbMid, Vector3 playerPosition, Vector3 oldRoot, Func<Vector3, Vector3?> ground)
    {
        Vector3 outward = new(limbMid.X - playerPosition.X, 0f, limbMid.Z - playerPosition.Z);
        if (outward.LengthSquared() < 0.25f * 0.25f)
            outward = new Vector3(oldRoot.X - limbMid.X, 0f, oldRoot.Z - limbMid.Z);
        if (outward.LengthSquared() < 1e-6f)
            outward = Vector3.UnitZ;

        Vector3 spot = limbMid + Vector3.Normalize(outward) * s.RootOffset;
        return ground(spot);
    }

    static float Horizontal(Vector3 v) => Sqrt(v.X * v.X + v.Z * v.Z);
}
