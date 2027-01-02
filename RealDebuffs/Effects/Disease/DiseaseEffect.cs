namespace RealDebuffs.Effects;

/// Disease. In the world, nests of tentacles burst out of the ground and take hold of the character (Infestation), while a few feel in
/// from the edges of the screen and drip slime; one may grip a border point. Without a camera there are only those, and more of them.
public sealed class DiseaseEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Stroke(PrimitiveRole.MainStroke, "Tentacles", "stroke.parasite", hero: true),
        Slot.Particle(PrimitiveRole.Goop, "Slime", "particle.slime"),
        Slot.Region(RegionKind.FlatFill, "Tentacles in the world", "region.infestation"),
    ];

    // Each tentacle is meshed every frame, so a cast skips one of the seven side tentacles.
    const int MaxTentacles = 6, StrandNodes = 18, PathSamples = 64;
    const int GuideSamples = 64;  // density of the target curve before it is cut into nodes


    const float StrandGravity = 700f;  // px/s^2 at 1080p: the slime-laden weight, a droop and no more
    const float BendPulseWidth = 0.13f;  // fraction of arm length occupied by an active bend

    const float HomeReach = 0.80f;  // home point, as a fraction of the tentacle's length from its root
    const float WanderLateral = 0.20f;  // sweep either side of home, as a fraction of length
    const float WanderAxial = 0.07f;

    // gripping
    const float GripMinReach = 0.52f;  // min grip distance from the root, as a fraction of length
    const float GripMaxReach = 0.84f;  // ...and no further than this
    const float GripInsetFrac = 0.005f;  // how far inside the border the tip lands, as a fraction of the short side
    const float GripSpacing = 240f;  // two tentacles never grip closer than this (px at 1080p)
    const float PinSeconds = 0.45f;  // how long the tip takes to settle onto the point it has reached
    const int   MaxGrippers = 3;

    // intro
    const float UnfurlCurl = 1.9f;  // radians of curl in the tip as it emerges
    const float UnfurlRate = 2.1f;  // 1/s: how quickly it uncurls
    const float AgitationAttack = 0.12f;  // s: time constant for Agitation to catch up with a new target

    static readonly MurkStyle Mood = new(Pack(0.012f, 0.022f, 0.012f), 0.16f, Pack(0.010f, 0.020f, 0.012f), 0.34f, 0.15f, 0.9f, 0.18f, 5.3f);

    enum Mode : byte { Wander, Reach, Grip, Release }

    /// Where each tentacle comes from and how big it is. The set is fixed so the frame is always covered evenly.
    readonly record struct Archetype(ScreenEdge Edge, float AlongLo, float AlongHi,
                                             float LengthLo, float LengthHi, float DiameterLo, float DiameterHi);

    static readonly Archetype[] Archetypes =
    {
        new(ScreenEdge.Bottom, 0.08f, 0.30f, 0.80f, 0.94f, 0.130f, 0.152f),  // three big near ones rising from below
        new(ScreenEdge.Bottom, 0.40f, 0.62f, 0.76f, 0.90f, 0.130f, 0.152f),
        new(ScreenEdge.Bottom, 0.70f, 0.92f, 0.80f, 0.94f, 0.130f, 0.152f),
        new(ScreenEdge.Left,   0.28f, 0.66f, 0.66f, 0.82f, 0.098f, 0.118f),  // one from each side (one is skipped per cast)
        new(ScreenEdge.Right,  0.28f, 0.66f, 0.66f, 0.82f, 0.098f, 0.118f),
        new(ScreenEdge.Top,    0.08f, 0.38f, 0.56f, 0.70f, 0.092f, 0.110f),  // two hanging from the top: the tip is the lowest point, so it drips
        new(ScreenEdge.Top,    0.62f, 0.92f, 0.56f, 0.70f, 0.092f, 0.110f),
    };

    sealed class Rig
    {
        public readonly VerletStrand Strand = new(StrandNodes);
        public readonly StrandPath Path = new(PathSamples);

        // layout: fixed for a cast
        public Vector2 Root, Inward, Home;
        public float Overhang;  // how far behind the edge the root sits
        public float Length, DiameterFrac, Depth, Delay, Grow;
        public int Seed;
        public float Phase, LatAmp, AxAmp, W1, W2, P1, P2, ShapeAngle0, ShapeRate;
        public float CurlAmp, CurlPhase, UnfurlSign, TwistAmp, TwistPhase, BreathPhase, WavePhase, FirstGripDelay;
        public float BendDuration, BendHeight, BendAt, BendGain, BendSide;
        public bool BendReverse;
        public float NextProbeAt, ProbeStart, ProbeDuration, ProbeSide;
        public int ProbeCount;

        // state
        public bool Started, Entered;
        public Mode Mode;
        public float ModeTime, NextGripAt, GripHold, GripStart;
        public Vector2 Goal, GoalVel, GripPoint, PinFrom, PinVel, LastTip, TipVelocity;
        public float HeadAngle, HeadVel, Curl, CurlVel, Tension, TensionVel, Agitation, Reveal;
        public float AgitTarget;  // what events and mode floors ask for; Agitation chases it
        public float Age;  // seconds since this tentacle started
        public float GripSide;  // which way the tip hooks round the border
    }

    readonly WorldAura _aura = new();
    readonly Infestation _nests = new();
    bool _inWorld;

    /// They linger: those on the screen draw back one after another in the first seconds, those in the world take half a minute (Infestation).
    public override float FadeOutSeconds => Captivity.Lingering;

    readonly Rig[] _rigs = new Rig[MaxTentacles];
    readonly int[] _drawOrder = new int[MaxTentacles];
    readonly int[] _active = new int[MaxTentacles];  // the archetype each rig is built from, this cast
    int _count;

    public override string? HardcoreNote => "Tentacles that have hold of you slow you to a walk, and lift you into the air, where you can't move. When the popup comes up, click it or tap Jump quickly to break free; a cleanse frees you at once. Without this they only grab at you as you pass. That lasts in combat too. If the game slows you already, you aren't put to a walk as well.";
    public override bool HardcoreNeedsWorld => true;

    public DiseaseEffect() : base(DebuffKind.Disease, "Disease",
        "Slimy, wart-backed tentacles burst out of the ground around you, seize your arms and legs and lift you off your feet, while others feel in from the edges.",
        PaintOrder.Disease, "Disease",
        keywords: ["parasite", "parasites", "infest", "infested", "tentacle", "tentacles"], envelope: true)
    {
        for (int i = 0; i < MaxTentacles; i++) _rigs[i] = new();
    }

    protected override float MaxStep => 0.05f;

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _aura.Update(scene, in f);
        if (f.Fresh || f.Resized || _inWorld != _aura.On) { _inWorld = _aura.On; BuildLayout(f.Seed, f.Size); }
        if (_aura.On)
        {
            _nests.Update(scene, in f, _aura, f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _nests });
        }
        // Alpha falls evenly over the whole of it; nothing here should turn glassy, so it is taken back out
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f, clear = 1f - Smooth(Saturate(f.Leave / 0.30f));

        scene.Murk(new CastFrame(f.Size, strength * clear, f.Gate, f.Leave, f.Leaving, f.Age, f.Time, f.Dt, f.Seed, f.Fresh, f.Resized, f.Color), in Mood);
        if (f.Leave > 0.34f) return;

        for (int n = 0; n < _count; n++)
        {
            var rig = _rigs[_drawOrder[n]];
            if (f.Age < rig.Delay) continue;

            Step(scene, rig, in f);
            if (rig.Path.Count < 2 || rig.Reveal <= 0.002f) continue;

            float retreat = 1f - Smooth(Saturate((f.Leave - 0.02f - 0.035f * n) / 0.12f));
            if (retreat <= 0.002f) continue;
            float growing = Saturate(1f - rig.Reveal);
            scene.AddStroke(new StrokePrimitive
            {
                Path = rig.Path,
                Role = PrimitiveRole.MainStroke,
                Reveal = rig.Reveal * retreat,
                FlushStart = true,  // its root is behind the edge; no cap to show
                WidthHint = f.Short * rig.DiameterFrac,
                Brightness = strength,
                TipFlare = growing > 0.02f ? Min(1f, growing * 1.6f) : 0f,
                Seed = rig.Seed,
                Phase = rig.Phase,
                Depth = rig.Depth,
                Agitation = rig.Agitation,
                Twist = rig.TwistAmp * Sin(0.27f * f.Time + rig.TwistPhase) + 0.5f * rig.Tension * Smooth((rig.Tension - 0.6f) / 0.4f),
                ColorOverride = f.Color,
            });
        }
    }


    // One tentacle, one frame

    void Step(EffectScene scene, Rig r, in CastFrame f)
    {
        r.Age = f.Age - r.Delay;
        float t = r.Age;
        var strand = r.Strand;

        if (!r.Started) Start(r, f.Time);

        // what it wants this frame
        Vector2 goalWant;
        float headWant, curlWant, tensionWant, goalOmega;
        Decide(r, f.Size, f.Px, f.Time, t, out goalWant, out headWant, out curlWant, out tensionWant, out goalOmega);

        // critically damped springs: every state change is a glide, never a jump
        Spring(ref r.Goal, ref r.GoalVel, goalWant, goalOmega, f.Dt);
        SpringAngle(ref r.HeadAngle, ref r.HeadVel, headWant, 3.2f, f.Dt);
        Spring(ref r.Curl, ref r.CurlVel, curlWant, r.Mode == Mode.Wander && t < 3f ? UnfurlRate : 2.6f, f.Dt);
        Spring(ref r.Tension, ref r.TensionVel, tensionWant, 3f, f.Dt);

        // the target curve, and a strand that chases it
        float length = BuildTarget(r, f.Time);
        strand.Length = Max(8f, length);
        strand.Gravity = new(0f, StrandGravity * f.Px);
        // The arm follows its guide more firmly while reaching or holding, then yields during release.
        switch (r.Mode)
        {
            case Mode.Reach: strand.Drag = 8.0f; strand.ShapeStiffness = 86f; strand.BendStiffness = 0.54f; break;
            case Mode.Grip: strand.Drag = 10.5f; strand.ShapeStiffness = 112f; strand.BendStiffness = 0.72f; break;
            case Mode.Release: strand.Drag = 6.2f; strand.ShapeStiffness = 44f; strand.BendStiffness = 0.46f; break;
            default: strand.Drag = 7.4f; strand.ShapeStiffness = 58f; strand.BendStiffness = 0.58f; break;
        }
        strand.Iterations = 8;

        bool pinned = r.Mode == Mode.Grip;
        strand.PinStart = true;
        strand.PinEnd = pinned;
        Vector2 tip = strand.Pos[StrandNodes - 1];
        Vector2 end = tip;
        if (pinned)
        {
            // Settle onto the point along a curve from the tip's velocity to rest, so the pin takes over without a dead stop.
            float k = Saturate((f.Time - r.GripStart) / PinSeconds);
            end = Hermite(r.PinFrom, r.PinVel * PinSeconds, r.GripPoint, k);
        }
        strand.SetEnds(r.Root, end);  // unpinned, the end argument tracks the tip so a later pin starts from it
        r.TipVelocity = f.Dt > 1e-4f ? (tip - r.LastTip) / f.Dt : default;
        r.LastTip = tip;

        strand.Step(f.Dt);
        strand.FillPath(r.Path, PathSamples);

        // reveal: it surges out of the edge, fast at first and settling
        float grow = Saturate(t / r.Grow);
        r.Reveal = 1f - Pow(1f - grow, 2.6f);

        // events
        if (!r.Entered && r.Reveal * r.Length > r.Overhang + 14f)
        {
            r.Entered = true;
            r.AgitTarget = 1f;
            if (ScreenEdges.TryFindEntry(r.Path, f.Size, out Vector2 at, out Vector2 inward))
                Splat(scene, at, inward, 1f - 0.4f * r.Depth, f.Alpha, f.Time, r.Seed, f.Color);
        }

        float floor = r.Mode switch { Mode.Reach => 0.30f, Mode.Grip => 0.22f + 0.14f * Sin(f.Time * 2.6f + r.Phase), _ => 0.04f };
        r.AgitTarget = Max(r.AgitTarget * Exp(-f.Dt / 0.9f), floor);
        r.Agitation += (r.AgitTarget - r.Agitation) * (1f - Exp(-f.Dt / AgitationAttack));
    }

    /// Places a tentacle that just began: its strand lies on its first target, so nothing has to settle.
    void Start(Rig r, float time)
    {
        r.Started = true;
        r.Entered = false;
        r.Mode = Mode.Wander;
        r.ModeTime = time;
        r.NextGripAt = time + r.Grow + r.FirstGripDelay;
        r.Goal = r.Home;
        r.GoalVel = default;
        r.HeadAngle = Atan2(r.Inward.Y, r.Inward.X);
        r.HeadVel = 0f;
        r.Curl = UnfurlCurl * r.UnfurlSign;
        r.CurlVel = 0f;
        BeginBendPulse(r, time, 0.42f, reverse: false);
        r.NextProbeAt = time + HashRange(r.Seed + 29, 2.8f, 4.3f);
        r.ProbeStart = -100f; r.ProbeDuration = 0f; r.ProbeCount = 0;
        r.Tension = 0f;
        r.TensionVel = 0f;
        r.Agitation = 1f;
        r.AgitTarget = 1f;
        r.Reveal = 0f;

        var s = r.Strand;
        s.Reset(r.Root);
        float length = BuildTarget(r, time);
        s.Length = Max(8f, length);
        s.Place(s.Target);  // at rest: Drive would launch each node from the root
    }

    // Behaviour

    void Decide(Rig r, Vector2 size, float px, float time, float t,
                        out Vector2 goal, out float head, out float curl, out float tension, out float goalOmega)
    {
        Vector2 perp = new(-r.Inward.Y, r.Inward.X);

        // Where it searches when it is not holding on: a slow Lissajous round its home point.
        float lat = r.LatAmp * (0.80f * Sin(r.W1 * t + r.P1) + 0.35f * Sin(r.W1 * 2.3f * t + r.P2));
        float ax = r.AxAmp * Sin(r.W2 * t + r.P2);
        Vector2 wander = r.Home + perp * lat + r.Inward * ax;
        float wanderHead = Atan2(r.Inward.Y, r.Inward.X) + 0.8f * Sin(r.W1 * 0.7f * t + r.P2);
        float wanderCurl = r.CurlAmp * (0.75f * Sin(r.W1 * 0.55f * t + r.CurlPhase) + 0.30f * Sin(r.W2 * 1.4f * t));

        // Short, independent probing bouts interrupt the broad idle sweep, as if the tip is feeling around.
        float probe = 0f;
        if (r.Mode == Mode.Wander)
        {
            if (time >= r.NextProbeAt)
            {
                int salt = unchecked(r.Seed + 3001 + r.ProbeCount * 101);
                r.ProbeStart = time;
                r.ProbeDuration = HashRange(salt, 0.72f, 1.10f);
                r.ProbeSide = (Hash01(salt + 1) < 0.5f) ? -1f : 1f;
                r.ProbeCount++;
                r.NextProbeAt = time + r.ProbeDuration + HashRange(salt + 2, 2.2f, 4.0f);
            }
            float probeT = r.ProbeDuration > 1e-3f ? (time - r.ProbeStart) / r.ProbeDuration : -1f;
            if (probeT >= 0f && probeT <= 1f)
                probe = Smooth(probeT / 0.22f) * Smooth((1f - probeT) / 0.22f);
        }

        goal = wander + perp * (r.Length * 0.035f * probe * r.ProbeSide);
        head = wanderHead + 0.24f * probe * r.ProbeSide;
        curl = wanderCurl + 0.22f * probe * r.ProbeSide;
        tension = 0f; goalOmega = 3.0f;

        switch (r.Mode)
        {
            case Mode.Wander:
                if (time >= r.NextGripAt && t > r.Grow + 0.4f && CountGrippers() < MaxGrippers)
                {
                    if (PickGrip(r, size, px, time))
                    {
                        Vector2 across = new(-r.Inward.Y, r.Inward.X);
                        float lateral = Vector2.Dot(r.GripPoint - r.Root, across);
                        if (Abs(lateral) > 1f) r.BendSide = lateral < 0f ? -1f : 1f;
                        r.Mode = Mode.Reach; r.ModeTime = time;
                        BeginBendPulse(r, time, 1f, reverse: false);
                    }
                    else r.NextGripAt = time + 1.5f;
                }
                break;

            case Mode.Reach:
            {
                goal = r.GripPoint; head = GripHeading(r, size); curl = 0f; tension = 0.55f; goalOmega = 2.9f;
                float arrived = Vector2.Distance(r.Goal, r.GripPoint);
                Vector2 tipNow = r.Strand.Pos[StrandNodes - 1];
                bool near = Vector2.Distance(tipNow, r.GripPoint) < 22f * px;
                if ((arrived < 12f * px && near && time - r.ModeTime > 0.6f))
                {
                    r.Mode = Mode.Grip; r.GripStart = time; r.PinFrom = tipNow; r.ModeTime = time;
                    // Carry the tip's velocity into the pin, but never so much that the blend overshoots the point.
                    float reachDist = Vector2.Distance(tipNow, r.GripPoint);
                    float cap = 3f * reachDist / PinSeconds;
                    r.PinVel = r.TipVelocity.LengthSquared() > cap * cap ? Vector2.Normalize(r.TipVelocity) * cap : r.TipVelocity;
                    r.AgitTarget = Max(r.AgitTarget, 0.9f);
                }
                else if (time - r.ModeTime > 3.2f)
                {
                    r.Mode = Mode.Release; r.ModeTime = time;
                    BeginBendPulse(r, time, 0.52f, reverse: true);
                }  // it could not get there; let go
                break;
            }

            case Mode.Grip:
                goal = r.GripPoint; head = GripHeading(r, size); curl = 0f; tension = 1f; goalOmega = 4.0f;
                if (time - r.GripStart > r.GripHold)
                {
                    r.Mode = Mode.Release; r.ModeTime = time;
                    BeginBendPulse(r, time, 0.52f, reverse: true);
                }
                break;

            case Mode.Release:
                if (time - r.ModeTime > 1.3f)
                {
                    r.Mode = Mode.Wander; r.ModeTime = time;
                    r.NextGripAt = time + HashRange(r.Seed + (int)(time * 10f), 4.0f, 9.5f);
                    r.NextProbeAt = time + HashRange(r.Seed + (int)(time * 100f) + 31, 1.8f, 3.2f);
                }
                break;
        }
    }

    static void BeginBendPulse(Rig r, float time, float gain, bool reverse)
    {
        r.BendAt = time;
        r.BendGain = gain;
        r.BendReverse = reverse;
    }

    int CountGrippers()
    {
        int n = 0;
        for (int i = 0; i < _count; i++) if (_rigs[i].Mode == Mode.Reach || _rigs[i].Mode == Mode.Grip) n++;
        return n;
    }

    /// The tip arrives heading out through the border it is about to hold, hooked a little to one side.
    static float GripHeading(Rig r, Vector2 size)
    {
        Vector2 outward = -ScreenEdges.Inward(ScreenEdges.Nearest(size, r.GripPoint));
        return Atan2(outward.Y, outward.X) + 0.55f * r.GripSide;
    }

    /// Picks a border point to grip: in reach but a real stretch away, clear of corners and other grips.
    bool PickGrip(Rig r, Vector2 size, float px, float time)
    {
        float shortSide = Min(size.X, size.Y);
        float inset = shortSide * GripInsetFrac;
        Vector2 centre = size * 0.5f;
        int salt = unchecked(r.Seed + (int)(time * 100f));

        Vector2 best = default; float bestScore = -1f;
        const int N = 48;
        for (int i = 0; i < N; i++)
        {
            float p = (i + Hash01(salt + i * 13)) * (4f / N);
            Vector2 pt = ScreenEdges.FromPerimeter(size, p, -inset, out ScreenEdge edge);
            float along = (edge == ScreenEdge.Top || edge == ScreenEdge.Bottom) ? pt.X / size.X : pt.Y / size.Y;
            if (along < 0.07f || along > 0.93f) continue;  // not in a corner

            float d = Vector2.Distance(pt, r.Root);
            if (d < GripMinReach * r.Length || d > GripMaxReach * r.Length) continue;

            if (DistanceToSegment(centre, r.Root, pt) < 0.20f * shortSide) continue;  // keep the middle clear

            bool crowded = false;
            for (int k = 0; k < _count; k++)
            {
                var o = _rigs[k];
                if (o == r || (o.Mode != Mode.Reach && o.Mode != Mode.Grip)) continue;
                if (Vector2.Distance(o.GripPoint, pt) < GripSpacing * px) { crowded = true; break; }
            }
            if (crowded) continue;

            float score = Hash01(salt + i * 31 + 7);
            if (score > bestScore) { bestScore = score; best = pt; }
        }
        if (bestScore < 0f) return false;

        r.GripPoint = best;
        r.GripHold = HashRange(salt + 5, 2.4f, 5.2f);
        r.GripSide = Sign(salt + 6);
        return true;
    }

    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Vector2.Dot(p - a, ab) / Max(1e-4f, ab.LengthSquared());
        return Vector2.Distance(p, a + ab * Saturate(t));
    }

    // The target curve

    /// Fills the strand's target with this frame's shape and returns its length; spare length becomes bulge.
    float BuildTarget(Rig r, float time)
    {
        // The arm contracts and relaxes a little; gripping tugs it harder.
        float breath = 1f + 0.035f * Sin(0.7f * time + r.BreathPhase);
        // Weighted smoothly by grip, so the arm's length doesn't step when tension crosses a threshold.
        float holding = Smooth((r.Tension - 0.6f) / 0.4f);
        float tug = holding * (0.5f + 0.5f * Sin(Tau * (time - r.GripStart) / 2.5f));
        float lenWant = r.Length * breath * (1f - 0.09f * tug);

        // Holding on, the arm can't contract below the distance to its grip point (that would stretch it).
        Vector2 root = r.Root;
        if (r.Mode == Mode.Reach || r.Mode == Mode.Grip)
            lenWant = Max(lenWant, Vector2.Distance(root, r.GripPoint) * 1.04f);

        // The goal may not be further than the arm can reach.
        Vector2 toGoal = r.Goal - root;
        float c = toGoal.Length();
        float maxReach = lenWant * 0.985f;
        if (c > maxReach) { toGoal *= maxReach / c; c = maxReach; }
        if (c < 1f) { toGoal = r.Inward; c = 1f; }
        Vector2 goal = root + toGoal;
        lenWant = Max(lenWant, c * 1.012f);

        Vector2 dirChord = toGoal / c;
        Vector2 perp = new(-dirChord.Y, dirChord.X);
        Vector2 d1 = Dir(r.HeadAngle);

        Vector2 p0 = root, p1 = root + r.Inward * (0.34f * c), p2 = goal - d1 * (0.30f * c), p3 = goal;

        // The bulge's profile: a blend of one arch and one S, rotating slowly through every combination.
        float ang = r.ShapeAngle0 + r.ShapeRate * time;
        float fa = Cos(ang), fb = Sin(ang);
        // Gripping calms only the S term, so the hook reads as an arch.
        fb *= 1f - 0.65f * r.Tension;

        Span<Vector2> bez = stackalloc Vector2[GuideSamples + 1];
        Span<float> prof = stackalloc float[GuideSamples + 1];
        Span<Vector2> pts = stackalloc Vector2[GuideSamples + 1];
        for (int k = 0; k <= GuideSamples; k++)
        {
            float u = k / (float)GuideSamples;
            float v = 1f - u;
            bez[k] = v * v * v * p0 + 3f * v * v * u * p1 + 3f * v * u * u * p2 + u * u * u * p3;
            prof[k] = fa * Sin(PI * u) + fb * Sin(Tau * u);
        }

        // Spend spare length: choose the bulge amplitude that makes the curve as long as the tentacle.
        float scale = SolveBulge(bez, prof, perp, lenWant, c);
        Arc(bez, prof, perp, scale, pts);

        // The tip's curl: re-integrates the last quarter with a progressively turned heading, keeping its length.
        float curl = r.Curl;
        if (Abs(curl) > 0.002f)
        {
            int hinge = (int)(GuideSamples * 0.74f);
            Vector2 prev = pts[hinge];
            for (int k = hinge + 1; k <= GuideSamples; k++)
            {
                Vector2 seg = pts[k] - pts[k - 1];
                float segLen = seg.Length();
                float a = Atan2(seg.Y, seg.X) + curl * Smooth((k - hinge) / (float)(GuideSamples - hinge));
                Vector2 next = prev + Dir(a) * segLen;
                pts[k] = next;
                prev = next;
            }
        }

        // A quiet background undulation remains, while active reaches send a distinct bend from base to tip.
        float arcTotal = 0f;
        Span<float> cum = stackalloc float[GuideSamples + 1];
        for (int k = 1; k <= GuideSamples; k++) { arcTotal += Vector2.Distance(pts[k], pts[k - 1]); cum[k] = arcTotal; }
        float waveAmp = 0.014f * r.Length * (1f - 0.80f * r.Tension);
        float pulseT = r.BendDuration > 1e-3f ? (time - r.BendAt) / r.BendDuration : -1f;
        bool pulseActive = pulseT > 0f && pulseT < 1f && r.BendGain > 0.01f;
        float pulseCenter = 0f, pulseAmp = 0f;
        if (pulseActive)
        {
            float travel = Smooth(pulseT);
            pulseCenter = r.BendReverse ? Lerp(0.92f, 0.08f, travel) : Lerp(0.08f, 0.92f, travel);
            pulseAmp = r.Length * r.BendHeight * r.BendGain * Sin(PI * pulseT) * (1f - 0.35f * r.Tension);
        }
        if (waveAmp > 0.5f || pulseAmp > 0.5f)
        {
            Span<Vector2> shifted = stackalloc Vector2[GuideSamples + 1];
            for (int k = 0; k <= GuideSamples; k++)
            {
                Vector2 tan = pts[Math.Min(GuideSamples, k + 1)] - pts[Math.Max(0, k - 1)];
                float tl = tan.Length();
                Vector2 n = tl > 1e-4f ? new Vector2(-tan.Y, tan.X) / tl : perp;
                float u = arcTotal > 1f ? cum[k] / arcTotal : 0f;
                float offset = waveAmp * Pow(u, 1.3f) * Sin(Tau * 1.15f * u - 1.7f * time + r.WavePhase);
                if (pulseAmp > 0.5f)
                {
                    float d = (u - pulseCenter) / BendPulseWidth;
                    float packet = Exp(-2.2f * d * d);
                    float ends = Smooth(u / 0.055f) * Smooth((1f - u) / 0.055f);
                    offset += r.BendSide * pulseAmp * packet * ends;
                }
                shifted[k] = pts[k] + n * offset;
            }
            for (int k = 0; k <= GuideSamples; k++) pts[k] = shifted[k];
            arcTotal = 0f;
            for (int k = 1; k <= GuideSamples; k++) { arcTotal += Vector2.Distance(pts[k], pts[k - 1]); cum[k] = arcTotal; }
        }

        // Cut into equal-length links, matching the strand's.
        var target = r.Strand.Target;
        int seg2 = 0;
        for (int i = 0; i < StrandNodes; i++)
        {
            float want = arcTotal * i / (StrandNodes - 1f);
            while (seg2 < GuideSamples - 1 && cum[seg2 + 1] < want) seg2++;
            float span = cum[seg2 + 1] - cum[seg2];
            float f = span > 1e-4f ? (want - cum[seg2]) / span : 0f;
            target[i] = Vector2.Lerp(pts[seg2], pts[seg2 + 1], f);
        }
        return arcTotal;
    }

    static float SolveBulge(ReadOnlySpan<Vector2> bez, ReadOnlySpan<float> prof, Vector2 perp, float want, float chord)
    {
        // Bracket: an amplitude long enough that the curve is at least as long as wanted.
        float hi = Max(4f, chord * 0.03f);
        for (int i = 0; i < 12 && ArcLength(bez, prof, perp, hi) < want; i++) hi *= 2f;

        // Least length, by ternary search (valid because the length is convex in the amplitude).
        float a = 0f, b = hi;
        for (int i = 0; i < 14; i++)
        {
            float m1 = a + (b - a) / 3f, m2 = b - (b - a) / 3f;
            if (ArcLength(bez, prof, perp, m1) < ArcLength(bez, prof, perp, m2)) b = m2; else a = m1;
        }
        float lo = 0.5f * (a + b);
        if (ArcLength(bez, prof, perp, lo) >= want) return lo;  // it cannot be this short: take the shortest it can be
        if (ArcLength(bez, prof, perp, hi) < want) return hi;  // or this long (cannot happen within the bracket, but never loop on it)

        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (ArcLength(bez, prof, perp, mid) < want) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    static float ArcLength(ReadOnlySpan<Vector2> bez, ReadOnlySpan<float> prof, Vector2 perp, float scale)
    {
        float len = 0f;
        Vector2 prev = bez[0] + perp * (scale * prof[0]);
        for (int k = 1; k < bez.Length; k++)
        {
            Vector2 cur = bez[k] + perp * (scale * prof[k]);
            len += Vector2.Distance(cur, prev);
            prev = cur;
        }
        return len;
    }

    /// Builds the Bezier offset by scale times the bulge profile into outPts, and returns its length.
    static float Arc(ReadOnlySpan<Vector2> bez, ReadOnlySpan<float> prof, Vector2 perp, float scale, Span<Vector2> outPts)
    {
        float len = 0f;
        for (int k = 0; k < bez.Length; k++)
        {
            outPts[k] = bez[k] + perp * (scale * prof[k]);
            if (k > 0) len += Vector2.Distance(outPts[k], outPts[k - 1]);
        }
        return len;
    }

    // Springs

    /// Critically damped spring: reaches the target with no overshoot, at a rate set by omega.
    static void Spring(ref Vector2 x, ref Vector2 v, Vector2 target, float omega, float dt)
    {
        Vector2 a = (target - x) * (omega * omega) - v * (2f * omega);
        v += a * dt;
        x += v * dt;
    }

    static void Spring(ref float x, ref float v, float target, float omega, float dt)
    {
        float a = (target - x) * (omega * omega) - v * (2f * omega);
        v += a * dt;
        x += v * dt;
    }

    /// The same for an angle, taking the short way round.
    static void SpringAngle(ref float x, ref float v, float target, float omega, float dt)
    {
        float diff = target - x;
        diff -= Tau * Round(diff / Tau);
        float a = diff * (omega * omega) - v * (2f * omega);
        v += a * dt;
        x += v * dt;
    }

    /// Cubic Hermite from p0 (leaving with tangent m0) to p1 (arriving at rest).
    static Vector2 Hermite(Vector2 p0, Vector2 m0, Vector2 p1, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return (2f * t3 - 3f * t2 + 1f) * p0 + (t3 - 2f * t2 + t) * m0 + (-2f * t3 + 3f * t2) * p1;
    }

    // Impacts

    /// Slime thrown off where a tentacle breaks through an edge or lands on one.
    static void Splat(EffectScene scene, Vector2 at, Vector2 direction, float strength,
                              float alpha, float time, int seed, Vector4? colorOverride)
    {
        scene.AddImpact(new ImpactPrimitive
        {
            StrokeRole = PrimitiveRole.MainStroke,
            Position = at,
            Direction = direction,
            Strength = Saturate(strength),
            Brightness = alpha,
            Seed = unchecked(seed + (int)(time * 1000f)),
            ColorOverride = colorOverride,
        });
    }

    // Layout

    void BuildLayout(int castSeed, Vector2 size)
    {
        float shortSide = Min(size.X, size.Y);
        float overhang = shortSide * 0.12f;  // keep a thick root behind the edge: its flat cut must not show

        // Which archetypes this cast uses.
        ScreenEdge skipEdge = Hash01(unchecked(castSeed * 31 + 17)) < 0.5f ? ScreenEdge.Left : ScreenEdge.Right;
        _count = 0;
        for (int a = 0; a < Archetypes.Length && _count < MaxTentacles; a++)
        {
            if (Archetypes[a].Edge == skipEdge) continue;
            if (_inWorld && a is (1 or 5)) continue;   // most of them are out there: leave the way ahead clear
            _active[_count++] = a;
        }

        for (int i = 0; i < _count; i++)
            BuildRig(_rigs[i], _active[i], castSeed, size, overhang, shortSide);

        // Far ones are painted first.
        for (int i = 0; i < _count; i++) _drawOrder[i] = i;
        Array.Sort(_drawOrder, 0, _count, Comparer<int>.Create((a, b) => _rigs[b].Depth.CompareTo(_rigs[a].Depth)));
    }

    static void BuildRig(Rig r, int index, int castSeed, Vector2 size, float overhang, float shortSide)
    {
        var a = Archetypes[index];
        int s = unchecked(castSeed + index * 977 + 29);
        float H(int salt, float lo, float hi) => HashRange(s + salt, lo, hi);

        float along = H(1, a.AlongLo, a.AlongHi);

        r.Root = ScreenEdges.Anchor(size, a.Edge, along, overhang);
        r.Overhang = overhang;
        r.Inward = ScreenEdges.Inward(a.Edge);
        r.Length = shortSide * H(2, a.LengthLo, a.LengthHi);
        r.DiameterFrac = H(3, a.DiameterLo, a.DiameterHi);
        r.Depth = H(4, 0f, 0.14f);
        r.Seed = s;
        r.Phase = H(5, 0f, Tau);

        // Home: a point out along its inward direction, off to one side a little, kept clear of the border.
        Vector2 perp = new(-r.Inward.Y, r.Inward.X);
        Vector2 home = r.Root + r.Inward * (r.Length * HomeReach) + perp * (r.Length * H(6, -0.07f, 0.07f));
        float m = shortSide * 0.04f;
        r.Home = new(Math.Clamp(home.X, m, size.X - m), Math.Clamp(home.Y, m, size.Y - m));

        r.Delay = H(7, 0f, 0.55f);
        r.Grow = H(8, 1.1f, 1.6f);
        r.FirstGripDelay = H(9, 2.0f, 8.0f);

        r.LatAmp = r.Length * WanderLateral * H(10, 0.75f, 1.1f);
        r.AxAmp = r.Length * WanderAxial * H(11, 0.7f, 1.1f);
        r.W1 = H(12, 0.45f, 0.72f);
        r.W2 = H(13, 0.55f, 0.95f);
        r.P1 = H(14, 0f, Tau);
        r.P2 = H(15, 0f, Tau);
        r.ShapeAngle0 = H(16, 0f, Tau);
        r.ShapeRate = H(17, 0.14f, 0.28f) * Sign(s + 18);
        r.CurlAmp = H(19, 0.6f, 1.3f);
        r.CurlPhase = H(20, 0f, Tau);
        r.UnfurlSign = Sign(s + 21);
        r.TwistAmp = H(22, 0.5f, 1.2f);
        r.TwistPhase = H(23, 0f, Tau);
        r.BreathPhase = H(24, 0f, Tau);
        r.WavePhase = H(25, 0f, Tau);
        r.BendDuration = H(26, 0.95f, 1.30f);
        r.BendHeight = H(27, 0.038f, 0.052f);
        r.BendSide = Sign(s + 28);

        r.Started = false;
        r.Entered = false;
        r.Mode = Mode.Wander;
        r.Reveal = 0f;
        r.Agitation = 0f; r.AgitTarget = 0f;
        r.Path.Count = 0;
    }
}
