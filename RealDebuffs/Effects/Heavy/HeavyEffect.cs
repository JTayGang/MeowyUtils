namespace RealDebuffs.Effects;

/// Heavy: forged iron. In the world, a chain out of the ground shuts a cuff on the character's ankle and keeps them by its stake (Shackles); others are
/// flung across the screen like arrows and hang there.
public sealed class HeavyEffect : SceneEffect, IUsesWorld
{
    public override IReadOnlyList<SwappableSlot> Slots { get; } =
    [
        Slot.Stroke(PrimitiveRole.MainStroke, "Chains", "stroke.chain", hero: true),
        Slot.Particle(PrimitiveRole.Dust, "Dust", "particle.dust"),
        Slot.Region(RegionKind.EdgeGlow, "Gloom", "region.edge-glow"),
        Slot.Region(RegionKind.FlatFill, "Shackles in the world", "region.shackles"),
    ];

    const int MaxChains = 5, StrandNodes = 12, PathSamples = 56;


    const float MaxThrowDelay = 0.3f, FlightBow = 0.25f, FlightSag = 0.0012f, ReleaseSeconds = 0.18f, HangDrag = 1.85f;

    // After this long hanging the sim is frozen and only the sway moves the published path.
    const float SettlePhysicsSeconds = 5.0f;

    // Debris shows only this close to a screen edge, and within this arc distance of a chain's ends (px at 1080p).
    const float EmitEdgeReach = 190f, EmitEndReach = 300f;

    // Wind: a slow swell per chain plus gusts, so no chain is ever still.
    const float SwayAmp = 15f, SwayGustHz = 0.30f;

    static readonly MurkStyle Mood = new(Pack(0.010f, 0.014f, 0.022f), 0.12f, Pack(0.012f, 0.016f, 0.024f), 0.28f, 0.12f, 0.7f, 0.15f, 4.6f);

    static readonly float[] SwayShape = BuildSwayShape();

    static float[] BuildSwayShape()
    {
        var t = new float[PathSamples];
        for (int i = 0; i < PathSamples; i++)
            t[i] = Sin(PI * i / (PathSamples - 1f));
        return t;
    }

    // Fixed composition, so the screen is always covered evenly: (origin edge + range, destination edge + range)
    static readonly (ScreenEdge From, float FromLo, float FromHi,
                             ScreenEdge To,   float ToLo,   float ToHi)[] Archetypes =
    {
        (ScreenEdge.Top,    0.08f, 0.62f, ScreenEdge.Right,  0.20f, 0.85f),
        (ScreenEdge.Top,    0.38f, 0.92f, ScreenEdge.Left,   0.20f, 0.85f),
        (ScreenEdge.Right,  0.10f, 0.62f, ScreenEdge.Bottom, 0.15f, 0.80f),
        (ScreenEdge.Left,   0.10f, 0.62f, ScreenEdge.Bottom, 0.20f, 0.85f),
    };

    sealed class Rig : StrandRig
    {
        public float Slack, ArcSide, LinkFrac, LandTime, SwayPhase, SwayHz;

        public Rig() : base(StrandNodes, PathSamples) { }
    }

    readonly RigSet<Rig> _set = new(MaxChains);
    readonly WorldAura _aura = new();
    readonly Shackles _shackles = new();
    float _left = -1f;      // when the debuff ended

    /// The chains fall and are drawn into the ground; nothing of iron fades.
    public override float FadeOutSeconds => 2.6f;
    /// How far into that the last of those on the screen has dropped out of it.
    const float Fallen = 0.50f;

    public override string? HardcoreNote => "The chain slows you to a walk and keeps you in a circle round its pin. Without this it breaks loose when you walk away. That lasts in combat too. If the game slows you already, you aren't put to a walk as well.";
    public override bool HardcoreNeedsWorld => true;

    public HeavyEffect() : base(DebuffKind.Heavy, "Heavy",
        "A heavy iron chain bursts out of the ground and shackles your ankle to the spot, weighing you down, while others are flung across the screen.",
        PaintOrder.Heavy, "Heavy",
        keywords: ["chains", "shackle", "shackled"], envelope: true) { }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        if (f.Fresh || f.Resized) BuildLayout(f.Seed, f.Size);
        _aura.Update(scene, in f);
        // Alpha falls evenly over the whole of the leaving; iron does not turn to glass, so that is taken back out
        float strength = f.Leave < 0.999f ? Saturate(f.Alpha / (1f - f.Leave)) : 0f;
        if (_aura.On)
        {
            _shackles.Update(scene, in f, _aura, strength);
            scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = 1f, ColorOverride = f.Color, State = _shackles });
        }
        _left = !f.Leaving ? -1f : _left < 0f ? f.Time : _left;

        scene.Murk(in f, in Mood);

        if (f.Leave > Fallen) return;
        for (int n = 0; n < _set.Count; n++)
        {
            var rig = _set.At(n);
            if (f.Age < rig.Delay) continue;

            Step(scene, rig, in f);

            if (rig.Path.Count < 2) continue;
            if (_left >= 0f) Drop(rig, Max(f.Time - _left, f.Leave * FadeOutSeconds), f.Px);

            scene.AddStroke(new StrokePrimitive
            {
                Path = rig.Path,
                Role = PrimitiveRole.MainStroke,
                Reveal = 1f,
                WidthHint = f.Short * rig.LinkFrac,
                Brightness = strength,
                Seed = rig.Seed,
                Phase = rig.Phase,
                Depth = rig.Depth,
                Agitation = rig.Agitation,
                EmitEdgeReach = EmitEdgeReach,
                EmitEndReach = EmitEndReach,
                ColorOverride = f.Color,
            });
        }
    }


    /// One end lets go, then the other, and it falls out of the picture.
    static void Drop(Rig rig, float since, float px)
    {
        var path = rig.Path; int n = path.Count;
        float wait = 0.22f * Hash01(rig.Seed + 77); bool first = Hash01(rig.Seed + 78) < 0.5f;
        for (int i = 0; i < n; i++)
        {
            float u = i / (n - 1f), t = Max(0f, since - wait - 0.20f * (first ? u : 1f - u));
            path.Points[i].Y += 0.5f * 4600f * px * t * t;
        }
        path.BuildArc();
    }

    static void Step(EffectScene scene, Rig rig, in CastFrame f)
    {
        var strand = rig.Strand;
        float t = f.Age - rig.Delay;

        if (!rig.Launched) rig.Launch(2500f * f.Px, HangDrag);

        // Head: an arrow. Constant speed after a short launch ramp, stopped dead by the far anchor.
        float tau = Saturate(t / rig.Flight);
        float bow = rig.ArcSide * FlightBow * rig.ChordLen * Sin(PI * tau);
        Vector2 head = rig.Start + (rig.End - rig.Start) * StrandRig.Travel(tau) + rig.ChordPerp * bow;

        bool landedNow = false;
        if (tau >= 1f && !rig.Landed)
        {
            rig.Landed = true;
            landedNow = true;
            rig.LandTime = f.Time;
            rig.Agitation = 1f;
        }

        if (rig.Landed)
        {
            head = rig.End;
            head.Y += 5.5f * f.Px * Sin(f.Time * 0.85f + rig.SwayPhase);  // the load on the far end eases and settles
        }

        bool settled = rig.Landed && (f.Time - rig.LandTime) > SettlePhysicsSeconds;

        if (!settled)
        {
            float dist = Vector2.Distance(head, rig.Start);
            float flightExtra = dist * FlightSag;
            float extra = flightExtra;
            if (rig.Landed)
            {
                float release = Smooth((f.Time - rig.LandTime) / ReleaseSeconds);
                extra = Lerp(flightExtra, rig.ChordLen * rig.Slack, release);
            }

            strand.Length = Max(2f, dist + extra);

            // In flight the guide is a very slightly sagging taut cable; a near-vertical span bows to the seeded side.
            if (!rig.Landed)
                StrandGuide.Drape(rig.Start, head, rig.ChordDir, extra, new DrapeStyle(rig.ArcSide >= 0f ? 1f : -1f, Downhill: true), 0f, strand.Target);

            strand.SetEnds(rig.Start, head);

            if (!rig.Landed) strand.Drive(strand.Target, f.Dt);
            else             strand.Step(f.Dt);
        }

        rig.Publish(PathSamples, settled);
        if (rig.Landed) ApplySway(rig, f.Time, f.Px);

        if (landedNow)
        {
            Shock(rig, f.Px, strength: 0.1f, f.Time);
            rig.ReportEnd(scene, f.Size, fromStart: false, strength: 1f, f.Alpha, unchecked(rig.Seed + (int)(f.Time * 1000f)), f.Color);
        }

        rig.Agitation *= Exp(-f.Dt / 0.95f);
    }

    // Wind displaces the published path sideways, delayed along its length, zero at the anchors; applied after the sim
    static void ApplySway(Rig rig, float time, float px)
    {
        var path = rig.Path;
        float amp = SwayAmp * px * Saturate((time - rig.LandTime) / 1.2f);
        if (amp <= 0.01f) return;

        const int n = PathSamples;
        float invN = 1f / (n - 1f);
        float swellPhase0 = Tau * rig.SwayHz * time + rig.SwayPhase;
        float gustPhase0 = time * SwayGustHz + rig.SwayPhase;
        float gustSeed = rig.Seed * 0.013f;

        Span<Vector2> offset = stackalloc Vector2[n];
        for (int i = 0; i < n; i++)
        {
            Vector2 tan = path.Points[Math.Min(n - 1, i + 1)] - path.Points[Math.Max(0, i - 1)];
            float len = tan.Length();
            if (len < 1e-3f) { offset[i] = default; continue; }

            float u = i * invN;
            float swell = Sin(swellPhase0 - u * 1.6f);
            float gust = Noise.Value(gustPhase0 - u * 1.2f, gustSeed);
            offset[i] = new Vector2(-tan.Y, tan.X) / len * (amp * (0.6f * swell + 0.7f * gust) * SwayShape[i]);
        }

        for (int i = 0; i < n; i++) path.Points[i] += offset[i];
        path.BuildArc();
    }

    // A hard stop sends a TRANSVERSE shock down a taut chain
    static void Shock(Rig rig, float px, float strength, float time)
    {
        var strand = rig.Strand;

        Vector2 along = Vector2.Normalize(strand.Pos[StrandNodes - 1] - strand.Pos[StrandNodes - 4]);
        if (float.IsNaN(along.X)) along = new(1f, 0f);
        Vector2 side = new(-along.Y, along.X);
        float sign = Sign(rig.Seed + 710 + (int)(time * 10f));
        float v = 520f * px * strength * (1f - 0.35f * rig.Depth);

        // One smooth bump of sideways velocity (alternating signs on neighbours would fold the end into a zigzag).
        const int Reach = 6;
        for (int k = 1; k <= Reach; k++)
        {
            float bump = Sin(PI * k / (Reach + 1f));
            strand.Impulse(StrandNodes - 1 - k, side * (v * bump * sign));
        }
    }

    // 4 or 5 chains per cast (the fifth is a wildcard); one is the far chain: smaller, hazier, painted first.
    void BuildLayout(int castSeed, Vector2 size)
    {
        float overhang = Min(size.X, size.Y) * 0.07f;

        _set.Count = 4 + (int)(Hash01(castSeed + 1) * 2f);

        int farIdx = Math.Min((int)(Hash01(castSeed + 200) * _set.Count), _set.Count - 1);

        for (int i = 0; i < _set.Count; i++)
            BuildRig(_set.Rigs[i], i, castSeed, size, overhang, farIdx == i);

        _set.Sort();
    }

    static void BuildRig(Rig r, int index, int castSeed, Vector2 size, float overhang, bool far)
    {
        int s = unchecked(castSeed + index * 977 + 17);
        float H(int salt, float lo, float hi) => HashRange(s + salt, lo, hi);

        Vector2 a, b;
        if (index >= Archetypes.Length)
        {
            // Wildcard: any two perimeter points at least one full edge apart, so no corner stubs.
            float p = H(1, 0f, 4f);
            a = ScreenEdges.FromPerimeter(size, p, overhang, out _);
            b = ScreenEdges.FromPerimeter(size, p + H(2, 1.0f, 3.0f), overhang, out _);
        }
        else
        {
            var (from, fromLo, fromHi, to, toLo, toHi) = Archetypes[index];
            a = ScreenEdges.Anchor(size, from, H(1, fromLo, fromHi), overhang);
            b = ScreenEdges.Anchor(size, to,   H(2, toLo,   toHi),   overhang);
        }

        r.Reset(s);
        r.SetChord(a, b);

        r.Depth = far ? H(3, 0.55f, 0.90f) : H(3, 0.00f, 0.18f);
        r.LinkFrac = far ? H(4, 0.044f, 0.054f) : H(4, 0.070f, 0.092f);
        float slack = far ? H(5, 0.04f, 0.09f) : H(5, 0.03f, 0.13f);
        // Spare length becomes sag across a wide span; on a steep one a real chain would just hang straight.
        float horizontal = (b - a).LengthSquared() > 1f ? Abs(r.ChordDir.X) : 1f;
        r.Slack = slack * (0.30f + 0.70f * horizontal);
        r.Delay = H(6, 0f, MaxThrowDelay);
        // Speed is what's chosen, not flight time, so a long span isn't faster than a short one.
        float px = PixelScale(size);
        r.Flight = Math.Clamp(Vector2.Distance(a, b) / (H(7, 4300f, 6200f) * px), 0.20f, 0.50f);
        r.ArcSide = H(8, -0.07f, 0.07f);
        r.SwayPhase = H(9, 0f, Tau);
        r.SwayHz = H(10, 0.12f, 0.20f);
    }
}
