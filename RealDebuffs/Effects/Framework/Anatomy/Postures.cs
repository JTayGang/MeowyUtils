namespace RealDebuffs.Effects.Framework.Anatomy;

/// A way of being held that a body really falls into: where the limbs are taken (LiftPose), and how the rest carries itself. Chosen for
/// which limbs are held, never put together at random; a posture is mirrored, varied by a few degrees, and otherwise left as designed.
public sealed record Posture(string Name, HoldStyle Style, Func<int, bool> Suits, float Weight, LiftPose Pose, Posture.Bearing Body)
{
    /// Degrees added to what the muscles hold, joint by joint (+ is toward the front, knees bend with -). L is the side that gives more.
    /// LegsOut: how far each leg of someone held down is rolled out from the body at the hip, the left to the left and the right to the right (LegLay); 0 leaves them.
    /// KneesOut: how far the hips of a lifted body turn the thighs apart, so that what holds one leg has room beside what holds the other.
    public readonly record struct Bearing(float Spine = 0f, float Neck = 0f, float Head = 0f, float HeadTurn = 0f, float HeadTilt = 0f,
        float HipL = 0f, float HipR = 0f, float KneeL = 0f, float KneeR = 0f, float Feet = 0f, float ElbowL = 0f, float ElbowR = 0f, float ArmL = 0f, float ArmR = 0f, float KneesOut = 14f, float LegsOut = 0f);

    public const int WristL = 1, WristR = 2, AnkleL = 4, AnkleR = 8;
    const float Deg = PI / 180f;
    static readonly LiftPose Plain = LiftPose.Identity with { Motion = HoldMotion.Sway };

    static int Wrists(int m) => (m & 1) + (m >> 1 & 1);
    static int Ankles(int m) => (m >> 2 & 1) + (m >> 3 & 1);

    /// Bend is left wrist, right wrist, left ankle, right ankle: how much of the limb's length is given up to a bent elbow or knee.
    public static readonly Posture[] All =
    [
        // up by the arms, one hip dropped, one knee drawn, the head sunk between the shoulders
        new("hoisted by the arms", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) < 2, 1.2f,
            Plain with { ArmSpread = 1.35f, LegSpread = 0.95f, ArmForward = 12f * Deg, Asymmetry = 5f * Deg, Bend = new(0.05f, 0.01f, 0.28f, 0.10f) },
            new(Spine: -15f, Neck: -8f, Head: -16f, HeadTurn: 12f, HeadTilt: 9f, HipL: 40f, HipR: 10f, KneeL: -72f, KneeR: -24f, Feet: -36f, KneesOut: 25f)),
        // by one arm and dragged the other way by a leg: a long diagonal
        new("strung between two", HoldStyle.Suspend, m => Wrists(m) == 1 && Ankles(m) >= 1, 1.1f,
            Plain with { ArmSpread = 1.4f, LegSpread = 1.15f, ArmForward = 10f * Deg, Bend = new(0.02f, 0.02f, 0.07f, 0.07f) },
            new(Spine: -12f, Neck: -8f, Head: -14f, HeadTurn: 14f, HeadTilt: 7f, HipL: 28f, HipR: 10f, KneeL: -52f, KneeR: -22f, Feet: -28f, ElbowL: 22f, ElbowR: 22f, ArmL: 10f, ArmR: 10f, KneesOut: 20f)),
        // hauled up by all of them, chest forward between the arms, legs trailing loose
        new("held aloft", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 1.1f,
            Plain with { Pitch = -9f * Deg, ArmSpread = 0.92f, LegSpread = 0.60f, ArmForward = -10f * Deg, LegForward = -30f * Deg, Asymmetry = 4f * Deg, HeightScale = 1.05f, Bend = new(0.07f, 0.02f, 0.30f, 0.05f) },
            new(Spine: -16f, Neck: -6f, Head: -12f, HeadTurn: -10f, HeadTilt: 9f, HipL: 28f, HipR: 10f, KneeL: -46f, KneeR: -20f, Feet: -32f, KneesOut: 22f)),
        // tipped back off the feet: back arched over nothing, head fallen after it, one knee higher than the other
        new("borne backward", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) >= 1, 1.3f,
            Plain with { Kind = LiftArchetype.OnBack, Pitch = 56f * Deg, Roll = 7f * Deg, ArmSpread = 1.05f, LegSpread = 0.60f, ArmForward = -8f * Deg, Asymmetry = 5f * Deg, HeightScale = 2.0f, Bend = new(0.08f, 0.02f, 0.24f, 0.05f) },
            new(Spine: -18f, Neck: -16f, Head: -24f, HeadTurn: 11f, HeadTilt: 8f, Feet: -34f, HipL: 26f, KneeL: -62f, HipR: 10f, KneeR: -22f, KneesOut: 22f)),
        // carried forward, face up toward where it is being taken
        new("swept forward", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.7f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -46f * Deg, Roll = -6f * Deg, ArmSpread = 1.10f, LegSpread = 0.58f, ArmForward = 6f * Deg, Asymmetry = 5f * Deg, HeightScale = 1.30f, Bend = new(0.03f, 0.09f, 0.22f, 0.05f) },
            new(Spine: -12f, Neck: -12f, Head: -16f, HeadTurn: 8f, Feet: -30f, HipL: 26f, HipR: 8f, KneeL: -46f, KneeR: -18f, KneesOut: 20f)),

        // both wrists gathered above the head, the whole length of the body hanging from them, slowly turning, one knee drawn up
        new("strung up by the wrists", HoldStyle.Suspend, m => Wrists(m) == 2, 1.1f,
            Plain with { Arms = ArmPose.Overhead, WristGap = 0.11f, HandsForward = 0.05f, LegSpread = 0.50f, Motion = HoldMotion.Twirl, HeightScale = 1.15f, Bend = new(0f, 0f, 0.28f, 0.03f) },
            new(Spine: -16f, Neck: -8f, Head: -16f, HeadTurn: 14f, HeadTilt: 8f, HipL: 38f, HipR: 6f, KneeL: -72f, KneeR: -14f, Feet: -36f, KneesOut: 22f)),
        // maximum arch, head thrown back, one knee drawn high, wrists up
        new("high arch, wrists up", HoldStyle.Suspend, m => Wrists(m) == 2, 1.5f,
            Plain with { Arms = ArmPose.Overhead, WristGap = 0.13f, LegSpread = 0.55f, Motion = HoldMotion.Twirl, HeightScale = 1.25f, Bend = new(0f, 0f, 0.30f, 0.02f) },
            new(Spine: -22f, Neck: -14f, Head: -24f, HeadTurn: 14f, HeadTilt: 8f, HipL: 44f, HipR: 12f, KneeL: -84f, KneeR: -16f, Feet: -38f, KneesOut: 26f)),
        // the arms drawn behind the back and held there, borne up from between the shoulders
        new("arms held behind", HoldStyle.Suspend, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -26f * Deg, Arms = ArmPose.BehindBack, WristGap = 0.10f, BackHeight = 0.30f, BackDepth = 0.18f, LegSpread = 0.62f, LegForward = -18f * Deg, Asymmetry = 4f * Deg, HeightScale = 1.35f, Bend = new(0f, 0f, 0.24f, 0.05f) },
            new(Spine: -12f, Neck: -8f, Head: -10f, HeadTurn: 14f, HeadTilt: 6f, Feet: -28f, HipL: 20f, HipR: 8f, KneeL: -36f, KneeR: -14f, KneesOut: 18f)),
        // upside down by the ankles, the arms drawn down and apart, one knee bent
        new("hung head down", HoldStyle.Suspend, m => m == 15, 0.8f,
            Plain with { Kind = LiftArchetype.Inverted, Pitch = 166f * Deg, Roll = 5f * Deg, ArmSpread = 0.72f, ArmForward = 12f * Deg, LegSpread = 0.60f, Asymmetry = 5f * Deg, HeightScale = 1.25f, Bend = new(0.10f, 0.03f, 0.16f, 0.02f), Motion = HoldMotion.Twirl },
            new(Spine: -10f, Neck: -10f, Head: -12f, HeadTurn: 10f, Feet: -24f, HipL: 16f, HipR: 4f, KneeL: -34f, KneeR: -12f, KneesOut: 20f)),
        // swept off sideways: a long curve from the reaching arm to the trailing foot
        new("swept aside", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.9f,
            Plain with { Kind = LiftArchetype.OnSide, Roll = 62f * Deg, Pitch = -8f * Deg, ArmSpread = 0.80f, LegSpread = 0.62f, ArmForward = 14f * Deg, LegForward = 16f * Deg, HeightScale = 1.55f, Bend = new(0.04f, 0.14f, 0.22f, 0.04f) },
            new(Spine: -10f, Neck: 4f, Head: 6f, HeadTurn: 10f, HeadTilt: -10f, Feet: -26f, HipL: 22f, KneeL: -42f, KneesOut: 20f)),
        // knees drawn up and shins folded under, curled round itself between arms held wide
        new("curled up", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.7f,
            Plain with { Pitch = 10f * Deg, Legs = LegStyle.Tucked, ArmSpread = 0.85f, ArmForward = 16f * Deg, Asymmetry = 5f * Deg, HeightScale = 1.45f, Bend = new(0.08f, 0.03f, 0f, 0f) },
            new(Spine: 8f, Neck: 14f, Head: 18f, HeadTurn: 9f, HeadTilt: 6f, Feet: -20f)),
        // drawn out to its full length on a long slant, wrists together at one end and ankles at the other
        new("drawn out long", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.9f,
            Plain with { Kind = LiftArchetype.OnBack, Pitch = 42f * Deg, Arms = ArmPose.Overhead, WristGap = 0.11f, Legs = LegStyle.Together, HeightScale = 1.7f, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.14f, 0.02f) },
            new(Spine: -16f, Neck: -8f, Head: -14f, HeadTurn: 14f, HeadTilt: 5f, Feet: -32f, HipL: 18f, KneeL: -36f, KneesOut: 18f)),
        // the same the other way up: flung out flat ahead, hands first
        new("flung out ahead", HoldStyle.Suspend, m => m == 15, 0.7f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -58f * Deg, Roll = 5f * Deg, Arms = ArmPose.Overhead, WristGap = 0.13f, LegSpread = 0.50f, HeightScale = 1.85f, Bend = new(0.03f, 0.03f, 0.22f, 0.04f) },
            new(Spine: -12f, Neck: -10f, Head: -14f, HeadTurn: 10f, HeadTilt: 5f, Feet: -30f, HipL: 20f, KneeL: -40f, KneesOut: 18f)),
        // laid along on one side at full length
        new("drawn out sideways", HoldStyle.Suspend, m => m == 15, 0.7f,
            Plain with { Kind = LiftArchetype.OnSide, Roll = 66f * Deg, Pitch = 6f * Deg, Arms = ArmPose.Overhead, WristGap = 0.13f, LegSpread = 0.50f, HeightScale = 1.55f, Bend = new(0.04f, 0.04f, 0.18f, 0.04f) },
            new(Spine: -10f, Neck: 2f, Head: 4f, HeadTurn: 12f, Feet: -28f, HipL: 18f, KneeL: -36f, KneesOut: 18f)),
        // head down, drawn straight by the hands from below
        new("drawn head down", HoldStyle.Suspend, m => m == 15, 0.7f,
            Plain with { Kind = LiftArchetype.Inverted, Pitch = 170f * Deg, Roll = 4f * Deg, Arms = ArmPose.Overhead, WristGap = 0.14f, LegSpread = 0.45f, HeightScale = 1.35f, Bend = new(0.05f, 0.05f, 0.14f, 0.02f), Motion = HoldMotion.Twirl },
            new(Spine: -10f, Neck: -8f, Head: -10f, HeadTurn: 12f, Feet: -26f, HipL: 14f, KneeL: -30f, KneesOut: 18f)),
        // head down with the arms held behind
        new("hung head down, arms behind", HoldStyle.Suspend, m => m == 15, 0.6f,
            Plain with { Kind = LiftArchetype.Inverted, Pitch = 172f * Deg, Arms = ArmPose.BehindBack, WristGap = 0.10f, BackHeight = 0.32f, BackDepth = 0.18f, LegSpread = 0.55f, HeightScale = 1.25f, Bend = new(0f, 0f, 0.14f, 0.02f), Motion = HoldMotion.Twirl },
            new(Spine: -10f, Neck: -8f, Head: -10f, HeadTurn: 14f, Feet: -24f, HipL: 14f, KneeL: -30f, KneesOut: 18f)),
        // upright, the arms straight out and the feet together
        new("held like a cross", HoldStyle.Suspend, m => m == 15, 0.8f,
            Plain with { ArmSpread = 1.45f, Legs = LegStyle.Together, ArmForward = 4f * Deg, Asymmetry = 3f * Deg, HeightScale = 1.2f, Bend = new(0.04f, 0.02f, 0.22f, 0.02f) },
            new(Spine: -12f, Neck: -6f, Head: -12f, HeadTurn: 12f, HeadTilt: 8f, Feet: -28f, HipL: 28f, KneeL: -50f, KneesOut: 20f)),

        // thrown down on the back, arms wide, one knee up
        new("floored", HoldStyle.PinToGround, m => Ankles(m) >= 1, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, ArmSpread = 1.35f, LegSpread = 0.6f, Bend = new(0.10f, 0.03f, 0.22f, 0.02f) },
            new(Spine: -6f, Neck: 4f, Head: 8f, HeadTurn: 12f, HipL: 24f, KneeL: -50f, Feet: -20f, ElbowL: 26f, ElbowR: 16f, ArmL: -14f, ArmR: -8f, LegsOut: 38f)),
        // hauled off the feet from behind and dragged
        new("dragged down", HoldStyle.PinToGround, m => Ankles(m) >= 1, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, ArmSpread = 0.62f, LegSpread = 0.5f, Bend = new(0.16f, 0.03f, 0.12f, 0.01f) },
            new(Spine: -8f, Neck: -10f, Head: -14f, HeadTurn: 14f, ArmL: 105f, ArmR: 70f, ElbowL: 30f, ElbowR: 62f, Feet: -24f, HipL: 16f, KneeL: -30f, LegsOut: 36f)),
        // on the knees, back arched, head up
        new("brought to the knees", HoldStyle.PinToGround, m => m == 15, 1.4f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.52f, GroundLean = 0.62f, ArmSpread = 0.82f, ArmForward = -14f * Deg, Asymmetry = 9f * Deg, LegSpread = 0.7f, Bend = new(0.05f, 0.02f, 0f, 0f) },
            new(Spine: -8f, Neck: -4f, Head: -8f, HeadTurn: 10f, HeadTilt: 6f, HipL: 14f, KneeL: -28f)),
        // sat down hard and propped on the hands, leaning back
        new("sat down hard", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.TorsoRaised, GroundDepth = 0.35f, GroundLean = 0.35f, GroundStyle = 0.72f, LegSpread = 0.7f },
            new(Spine: -8f, Neck: -4f, Head: -6f, HeadTurn: 14f, Feet: -20f, HipL: 18f, KneeL: -36f, LegsOut: 30f)),
    ];

    /// On one line, by whatever it caught. A body so hung is let hang: only its weight and a few degrees say how.
    public static readonly Posture[] Hung =
    [
        new("hung by the wrists", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 0, 1.1f,
            Plain with { Arms = ArmPose.Overhead, WristGap = 0.11f, HandsForward = 0.05f, HeightScale = 1.45f, Motion = HoldMotion.Twirl },
            new(Spine: -10f, Neck: -6f, Head: -10f, HeadTurn: 12f, HeadTilt: 8f, HipL: 30f, HipR: 6f, KneeL: -56f, KneeR: -14f, Feet: -32f, KneesOut: 22f)),
        new("hung by a wrist", HoldStyle.Suspend, m => Wrists(m) == 1 && Ankles(m) == 0, 1.0f,
            Plain with { ArmSpread = 0.4f, HeightScale = 1.75f, Motion = HoldMotion.Twirl },
            new(Spine: -10f, Neck: 0f, Head: 2f, HeadTurn: 16f, HeadTilt: 10f, HipL: 32f, HipR: 8f, KneeL: -58f, KneeR: -18f, Feet: -28f, ElbowL: 20f, ElbowR: 20f, ArmL: 8f, ArmR: 8f, KneesOut: 20f)),
        new("hung by the ankles", HoldStyle.Suspend, m => Ankles(m) == 2 && Wrists(m) == 0, 1.0f,
            Plain with { Kind = LiftArchetype.Inverted, LegSpread = 0.35f, HeightScale = 1.35f, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.14f, 0.02f) },
            new(Spine: -10f, Neck: -8f, Head: -10f, HeadTurn: 12f, HeadTilt: 6f, Feet: -22f, ElbowL: 16f, ElbowR: 10f, ArmL: 12f, ArmR: 6f, HipL: 14f, KneeL: -30f, KneesOut: 8f)),
        // the leg nothing holds folds and falls to the side
        new("hung by an ankle", HoldStyle.Suspend, m => Ankles(m) == 1 && Wrists(m) == 0, 1.0f,
            Plain with { Kind = LiftArchetype.Inverted, LegSpread = 0.2f, HeightScale = 1.35f, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.14f, 0.02f) },
            new(Spine: -10f, Neck: -8f, Head: -10f, HeadTurn: 14f, HeadTilt: 7f, HipL: 40f, HipR: 40f, KneeL: -66f, KneeR: -66f, Feet: -20f, ElbowL: 18f, ElbowR: 12f, ArmL: 14f, ArmR: 6f, KneesOut: 18f)),
        new("slung by an arm and a leg", HoldStyle.Suspend, m => Wrists(m) >= 1 && Ankles(m) >= 1 && m != 15, 1.0f,
            Plain with { Slung = true, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.14f, 0.14f) },
            new(Spine: -8f, Neck: -6f, Head: -10f, HeadTurn: 12f, HeadTilt: 6f, HipL: 20f, HipR: 20f, KneeL: -52f, KneeR: -52f, Feet: -26f, ElbowL: 20f, ElbowR: 20f, KneesOut: 20f)),
        // wrists and ankles all in one knot, slung under it
        new("slung by all four", HoldStyle.Suspend, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Pitch = 74f * Deg, Slung = true, HeightScale = 2.6f, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.22f, 0.02f) },
            new(Spine: -10f, Neck: -6f, Head: -14f, HeadTurn: 10f, HeadTilt: 6f, HipL: 22f, HipR: 4f, KneeL: -48f, KneeR: -10f, Feet: -20f, KneesOut: 8f)),
        // the same behind the back: face down, wrists and ankles drawn together above it
        new("slung by all four, behind", HoldStyle.Suspend, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -84f * Deg, Arms = ArmPose.BehindBack, WristGap = 0.08f, BackHeight = 0.10f, BackDepth = 0.24f, Legs = LegStyle.Folded, HeightScale = 2.6f, Motion = HoldMotion.Twirl, Bend = new(0f, 0f, 0.18f, 0.02f) },
            new(Spine: -12f, Neck: -6f, Head: -6f, HeadTurn: 12f, HeadTilt: 5f, Feet: -26f, HipL: 18f, KneeL: -32f, KneesOut: 8f)),
    ];

    /// Held down by hands, and after those stuck in slime. Each is settled on before they take hold, and says which limbs they go for (as laid out, before it is mirrored): the body goes down when all of those are held.
    public static readonly (int Held, Posture Way)[] Pins =
    [
        // flat on the back, arms straight out from the shoulders, ankles close
        (15, new("laid out like a cross", HoldStyle.PinToGround, m => m == 15, 1.2f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, ArmSpread = 2.0f, LegSpread = 0.40f, Milder = 0.2f, Bend = new(0.03f, 0.02f, 0.14f, 0.01f) },
            new(Spine: -14f, Neck: -8f, Head: -10f, HeadTurn: 36f, HeadTilt: 9f, Feet: -36f, HipL: 20f, KneeL: -44f, LegsOut: 44f))),
        // on the back, both wrists caught above the head, one knee drawn up
        (15, new("arms over the head", HoldStyle.PinToGround, m => m == 15, 1.3f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, Arms = ArmPose.Overhead, WristGap = 0.20f, LegSpread = 0.45f, Milder = 0.30f, Bend = new(0.08f, 0.05f, 0.28f, 0.02f) },
            new(Spine: -15f, Neck: -8f, Head: -12f, HeadTurn: 34f, HeadTilt: 10f, HipL: 28f, KneeL: -56f, Feet: -32f, LegsOut: 44f))),
        // flat on the back, arched, one knee drawn, arms above the head
        (15, new("flat arch, arms up", HoldStyle.PinToGround, m => m == 15, 1.5f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, Arms = ArmPose.Overhead, WristGap = 0.24f, LegSpread = 0.42f, Milder = 0.20f, Bend = new(0.10f, 0.06f, 0.32f, 0.02f) },
            new(Spine: -18f, Neck: -10f, Head: -14f, HeadTurn: 28f, HeadTilt: 10f, HipL: 32f, HipR: 4f, KneeL: -74f, KneeR: -8f, Feet: -34f, LegsOut: 46f))),
        // on the back with one arm still free, stretched up
        (14, new("reaching up", HoldStyle.PinToGround, m => m >= 13, 1.2f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, ArmSpread = 1.55f, LegSpread = 0.45f, ReachL = new(0.22f, 0.86f, -0.20f), Bend = new(0f, 0.05f, 0.22f, 0.02f) },
            new(Spine: -10f, Neck: 4f, Head: 6f, HeadTurn: 12f, HipL: 22f, KneeL: -44f, Feet: -22f, LegsOut: 42f))),
        // face down and dragged by the feet
        (12, new("dragged away", HoldStyle.PinToGround, m => Ankles(m) >= 1, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, ArmSpread = 0.62f, LegSpread = 0.40f, ReachL = new(0.12f, 0f, 0.88f), ReachR = new(0.42f, 0f, 0.62f), Bend = new(0f, 0f, 0.16f, 0.01f), Milder = 0.35f, ChestStays = 1f },
            new(Spine: -10f, Neck: -12f, Head: -16f, HeadTurn: 10f, Feet: -28f, HipL: 12f, KneeL: -24f, LegsOut: 42f))),
        // pushing up off the ground, head raised
        (15, new("pushing up", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.TorsoRaised, GroundDepth = 0.25f, GroundLean = 0.55f, LegSpread = 0.5f, Milder = 0.2f, ChestStays = 1f },
            new(Spine: -8f, Neck: -8f, Head: -12f, HeadTurn: 12f, Feet: -28f, HipL: 14f, KneeL: -28f, LegsOut: 42f))),
        // on the knees, arms drawn out wide to either side
        (15, new("on the knees, arms wide", HoldStyle.PinToGround, m => m == 15, 1.2f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.55f, GroundLean = 0.38f, ChestStays = -0.5f, ArmSpread = 1.75f, ArmForward = -16f * Deg, Asymmetry = 7f * Deg, LegSpread = 0.7f, Bend = new(0.03f, 0.02f, 0f, 0f) },
            new(Spine: 3f, Neck: 8f, Head: 14f, HeadTurn: 10f, HeadTilt: 8f))),
        // on the knees and bowed right over
        (15, new("bowed down", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.72f, GroundLean = 0.92f, GroundBow = 28f, ArmSpread = 0.55f, ArmForward = -52f * Deg, Asymmetry = 8f * Deg, LegSpread = 0.7f, Bend = new(0.03f, 0.03f, 0f, 0f) },
            new(Spine: 8f, Neck: 14f, Head: 20f, HeadTurn: 8f, HeadTilt: 6f))),
        // sat down and leaning back on both hands, head fallen to one side
        (15, new("sat back", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.TorsoRaised, GroundDepth = 0.30f, GroundLean = 0.45f, GroundStyle = 0.66f, LegSpread = 0.6f },
            new(Spine: -8f, Neck: -4f, Head: -4f, HeadTurn: 18f, HeadTilt: 10f, Feet: -22f, HipL: 16f, KneeL: -32f, LegsOut: 34f))),
        // caught crawling off, one hand ahead of the other
        (15, new("crawling off", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.HandsAndKnees, GroundDepth = 0.30f, GroundLean = 0.45f, GroundStyle = 0.3f, GroundSkew = 0.8f, LegSpread = 0.6f },
            new(Spine: 6f, Neck: -4f, Head: -6f, HeadTurn: 16f, Feet: -20f, HipL: 14f, KneeL: -28f))),
        // the back arched right up off the ground, on the shoulders and the soles
        (15, new("arched up", HoldStyle.PinToGround, m => m == 15, 1.2f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.HipsRaised, GroundDepth = 0.35f, GroundLean = 0.42f, LegSpread = 0.6f },
            new(Spine: -16f, Neck: -6f, Head: -10f, HeadTurn: 16f, HeadTilt: 5f, HipL: 18f, KneeL: -36f, LegsOut: 22f))),
        // on the knees with both arms hauled up overhead
        (15, new("on the knees, arms up", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.40f, GroundLean = 0.30f, Arms = ArmPose.Overhead, WristGap = 0.26f, LegSpread = 0.7f, Milder = 0.15f, Bend = new(0.12f, 0.10f, 0f, 0f) },
            new(Spine: -6f, Neck: -6f, Head: -8f, HeadTurn: 12f, HeadTilt: 8f, HipL: 14f, KneeL: -28f))),
        // sunk back onto the heels, face turned up
        (15, new("sunk on the heels", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.92f, GroundLean = 0.08f, ArmSpread = 0.62f, ArmForward = 4f * Deg, Asymmetry = 6f * Deg, LegSpread = 0.7f, Bend = new(0.12f, 0.10f, 0f, 0f) },
            new(Spine: -8f, Neck: -10f, Head: -16f, HeadTurn: 10f, HeadTilt: 6f))),
        // hauled up by the feet until only the shoulders are left on the ground
        (15, new("hauled up by the feet", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.LegsRaised, GroundDepth = 0.75f, GroundLean = 0.3f, GroundSkew = 0.5f, ArmSpread = 1.5f, LegSpread = 0.4f },
            new(Spine: -8f, Neck: -2f, Head: -4f, HeadTurn: 20f, HeadTilt: 6f, Feet: -26f, HipL: 18f, KneeL: -38f, LegsOut: 38f))),
        // forced down onto hands and knees, wrists pulled out ahead, chest and head bowed
        (15, new("on hands and knees", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.HandsAndKnees, GroundDepth = 0.40f, GroundLean = 0.95f, GroundStyle = 0.0f, LegSpread = 0.6f, ArmSpread = 0.85f, ChestStays = -0.5f },
            new(Spine: 22f, Neck: 26f, Head: 30f, HeadTurn: 14f, HeadTilt: 6f))),
        // sat on the heels with both arms dragged out along the ground ahead
        (15, new("dragged forward", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.HandsAndKnees, GroundDepth = 0.75f, GroundLean = 0.7f, GroundStyle = 0.5f, LegSpread = 0.6f },
            new(Spine: 6f, Neck: -4f, Head: -6f, HeadTurn: 14f, HeadTilt: 4f, HipL: 12f, KneeL: -24f))),
        // one arm locked behind the back, holding up on the other
        (15, new("one arm behind", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.HandsAndKnees, GroundDepth = 0.20f, GroundLean = 0.5f, GroundStyle = 0.9f, GroundSkew = 0.7f, WristGap = 0.10f, BackHeight = 0.30f, BackDepth = 0.16f, LegSpread = 0.6f },
            new(Spine: 4f, Neck: -4f, Head: -6f, HeadTurn: 18f, HeadTilt: 6f, HipL: 12f, KneeL: -24f))),
        // upright on the knees, both arms held behind
        (15, new("on the knees, arms behind", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.45f, GroundLean = 0.45f, Arms = ArmPose.BehindBack, WristGap = 0.10f, BackHeight = 0.26f, BackDepth = 0.16f, LegSpread = 0.7f },
            new(Spine: -4f, Neck: 4f, Head: 8f, HeadTurn: 12f, HeadTilt: 6f, HipL: 14f, KneeL: -28f))),
        // flat on the face with the arms held behind, head turned to the side
        (15, new("face down, arms behind", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, Arms = ArmPose.BehindBack, WristGap = 0.10f, BackHeight = 0.26f, BackDepth = 0.20f, LegSpread = 0.45f, Milder = 0.45f },
            new(Neck: -3f, Head: -4f, HeadTurn: 32f, Feet: -28f, LegsOut: 42f))),
        // face down and drawn out by the wrists
        (15, new("stretched out face down", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, Arms = ArmPose.Overhead, WristGap = 0.24f, LegSpread = 0.42f, Milder = 0.4f, ChestStays = 0.6f, Bend = new(0.06f, 0.10f, 0.10f, 0.01f) },
            new(Spine: -6f, Neck: -6f, Head: -8f, HeadTurn: 20f, Feet: -28f, HipL: 12f, KneeL: -24f, LegsOut: 42f))),
        // hauled off by the feet, the arms trailing out past the head
        (15, new("hauled off, arms trailing", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.LegsRaised, GroundDepth = 0.25f, GroundLean = 0.4f, GroundSkew = -0.4f, Arms = ArmPose.Overhead, WristGap = 0.40f, LegSpread = 0.4f, Bend = new(0.01f, 0.02f, 0f, 0f) },
            new(Spine: -8f, Neck: -4f, Head: -6f, HeadTurn: 16f, HeadTilt: 5f, Feet: -24f, HipL: 16f, KneeL: -32f, LegsOut: 40f))),

        // ---- from here on Poison's (FirstMired): not held by anyone, but stuck fast, and pulling against it
        // on hands and knees, one hand dragged up out of it on strings, looking at it
        (15, new("stuck by the hands, one drawn up", HoldStyle.PinToGround, m => m == 15, 1.3f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.HandsAndKnees, GroundDepth = 0.80f, GroundLean = 0.50f, GroundStyle = 0.1f, LegSpread = 0.7f, ReachL = new(0.24f, -0.42f, 0.76f) },
            new(Spine: 4f, Neck: -2f, Head: 2f, HeadTurn: 16f, HeadTilt: 5f, Feet: -16f))),
        // on the knees, thrown back against two hands that will not come free
        (15, new("hauling back from stuck hands", HoldStyle.PinToGround, m => m == 15, 1.3f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.62f, GroundLean = 0.10f, GroundBow = -8f, LegSpread = 0.7f, ReachL = new(-0.10f, -0.62f, 0.72f), ReachR = new(-0.02f, -0.70f, 0.66f), ChestStays = 0.2f },
            new(Spine: -4f, Neck: 4f, Head: 8f, HeadTurn: 10f, HeadTilt: 6f))),
        // sat down in it, one hand stuck behind, the other pulling out to the side
        (15, new("sat down in it", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.TorsoRaised, GroundDepth = 0.55f, GroundLean = 0.40f, GroundStyle = 0.80f, LegSpread = 0.7f, ReachL = new(0.66f, -0.40f, 0.50f) },
            new(Spine: 2f, Neck: 4f, Head: 8f, HeadTurn: 14f, HeadTilt: 5f, Feet: -18f, HipL: 10f, KneeL: -20f, LegsOut: 32f))),
        // face down, pushed up on one arm, the other drawn out ahead
        (15, new("pushing up out of it", HoldStyle.PinToGround, m => m == 15, 1.1f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.TorsoRaised, GroundDepth = 0.45f, GroundLean = 0.60f, LegSpread = 0.55f, ReachL = new(0.22f, -0.34f, 0.82f), Milder = 0.25f },
            new(Spine: -8f, Neck: -6f, Head: -8f, HeadTurn: 14f, Feet: -28f, HipL: 12f, KneeL: -24f, LegsOut: 42f))),
        // flat on the back, stuck all along it, the head lifted to look
        (15, new("stuck on the back", HoldStyle.PinToGround, m => m == 15, 1.0f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, ArmSpread = 1.15f, LegSpread = 0.55f, Bend = new(0.14f, 0.06f, 0.26f, 0.03f), Milder = 0.15f },
            new(Spine: 4f, Neck: 12f, Head: 16f, HeadTurn: 12f, HipL: 26f, KneeL: -52f, Feet: -22f, LegsOut: 40f))),
        // face down in it with one arm out of it yet, stretched for something to hold on to
        (14, new("one arm still free", HoldStyle.PinToGround, m => m >= 13, 1.0f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, ArmSpread = 1.25f, LegSpread = 0.5f, ReachL = new(0.16f, 0.16f, 0.90f), Bend = new(0f, 0.12f, 0.18f, 0.01f), Milder = 0.35f, ChestStays = 0.8f },
            new(Spine: -10f, Neck: -10f, Head: -14f, HeadTurn: 10f, Feet: -26f, HipL: 14f, KneeL: -28f, LegsOut: 42f))),
    ];

    /// Set in a choice: one of those someone is stuck in slime in, rather than held down by hands.
    public const int Mired = 1 << 16;
    /// Where those begin in Pins: a pin for the hands put in before them moves this along. (Not looked up by name: poses.cmd renames them.)
    public const int FirstMired = 21;
    static (int From, int To) Family(int choice) => (choice & Mired) != 0 ? (FirstMired, Pins.Length) : (0, FirstMired);
    /// All the pins a choice like this can give, a bit each.
    public static int Kin(int choice) { var (from, to) = Family(choice); return (1 << to) - (1 << from); }

    /// For looking at one: this pin and no other, by its place in the list; -1: as the lot falls.
    internal static int Set = -1;
    /// The same for a lift, by its place in All.
    internal static int SetLift = -1;

    /// Whether it is one of those: only they lay out the legs.
    public bool Laid { get { foreach (var p in Pins) if (p.Way == this) return true; return false; } }

    public static int PinOf(int choice)
    {
        if ((uint)Set < (uint)Pins.Length) return Set;
        var (from, to) = Family(choice);
        float total = 0f; for (int i = from; i < to; i++) total += Pins[i].Way.Weight;
        float at = Hash01(choice * 7919 + 41) * total;
        for (int i = from; i < to; i++) if ((at -= Pins[i].Way.Weight) < 0f) return i;
        return to - 1;
    }

    /// The first choice from this one on whose pin is not among those already had (a bit each), so that they all come round before any does again.
    public static int Fresh(int choice, int had)
    {
        for (int k = 0; k < 200; k++) { int c = (choice + k * 613) & 0xFFFF | choice & Mired; if ((had >> PinOf(c) & 1) == 0) return c; }
        return choice;
    }

    /// The limbs to be taken for the pin this choice gives.
    public static int Wanted(int choice)
    {
        int m = Pins[PinOf(choice)].Held;
        return Mirrored(choice) ? (m & 5) << 1 | (m & 10) >> 1 : m;
    }

    /// The arms that stretch out by themselves in it, a bit each.
    public static int Reaching(int choice)
    {
        LiftPose p = Pins[PinOf(choice)].Way.Pose; int m = (p.ReachL != Vector3.Zero ? 1 : 0) | (p.ReachR != Vector3.Zero ? 2 : 0);
        return Mirrored(choice) ? (m & 1) << 1 | m >> 1 : m;
    }

    /// The pin settled on, if the limbs held can make it; otherwise one that they can.
    public static Posture PickPin(int mask, int choice)
    {
        int want = Wanted(choice);
        return (mask & want) == want && Pins[PinOf(choice)].Way is { } way && way.Suits(mask) ? way : Pick(HoldStyle.PinToGround, mask, choice);
    }

    /// The same choice gives the same one; where there are several, each is as likely.
    public static Posture PickHung(int mask, int choice)
    {
        int fit = 0; foreach (var p in Hung) if (p.Suits(mask)) fit++;
        int at = Math.Min((int)(Hash01(choice * 7919 + 29) * fit), fit - 1);
        foreach (var p in Hung) if (p.Suits(mask) && at-- == 0) return p;
        return Hung[0];
    }

    /// Nothing is hung by the feet, and nothing is held down that has its legs free.
    public static HoldStyle Fitting(HoldStyle style, int mask) => Wrists(mask) == 0 ? HoldStyle.PinToGround : Ankles(mask) == 0 ? HoldStyle.Suspend : style;

    /// The posture for these limbs (bits in the hold controller's order). The same choice gives the same one while it still suits;
    /// losing a grip moves on to the next that does.
    public static Posture Pick(HoldStyle style, int mask, int choice)
    {
        if (style == HoldStyle.Suspend && (uint)SetLift < (uint)All.Length && All[SetLift] is { Style: HoldStyle.Suspend } one && one.Suits(mask)) return one;
        float total = 0f;
        foreach (var p in All) if (p.Style == style && p.Suits(mask)) total += p.Weight;
        float at = Hash01(choice * 7919 + 13) * total;
        Posture? last = null;
        foreach (var p in All)
        {
            if (p.Style != style || !p.Suits(mask)) continue;
            last = p;
            if ((at -= p.Weight) < 0f) break;
        }
        return last ?? Array.Find(All, p => p.Style == style)!;
    }

    public static bool Mirrored(int choice) => Hash01(choice * 104729 + 7) < 0.5f;

    /// The pose as it is laid out: turned to one side or the other, and never twice quite alike.
    public LiftPose Vary(int choice)
    {
        LiftPose p = Pose;
        float V(int k, float most) => HashRange(choice * 31 + k, -most, most);
        p = p with
        {
            Pitch = p.Pitch + V(1, 5f) * Deg, Roll = p.Roll + V(2, 3f) * Deg, Yaw = V(3, 14f) * Deg, ArmSpread = p.ArmSpread * (1f + V(4, 0.10f)),
            GroundDepth = Saturate(p.GroundDepth + V(5, 0.10f)), GroundLean = Saturate(p.GroundLean + V(6, 0.12f)), HeightScale = p.HeightScale * (1f + V(7, 0.08f)),
        };
        return Mirrored(choice)
            ? p with { Roll = -p.Roll, Yaw = -p.Yaw, Asymmetry = -p.Asymmetry, GroundSkew = -p.GroundSkew, Bend = new(p.Bend.Y, p.Bend.X, p.Bend.W, p.Bend.Z), ReachL = p.ReachR, ReachR = p.ReachL }
            : p;
    }

    /// Fills what the ragdoll's muscles hold beyond the animation: (flex, twist, side) radians for each segment, all of it at amount 1.
    public void Carry(Span<Vector3> into, int choice, float amount)
    {
        bool m = Mirrored(choice);
        float k = amount * Deg, s = m ? -1f : 1f;
        Bearing b = Body;
        into.Clear();
        for (int i = 1; i <= 3; i++) into[i] = new Vector3(b.Spine, 0f, 0f) * k;
        into[4] = new Vector3(b.Neck, 0.4f * s * b.HeadTurn, 0.4f * s * b.HeadTilt) * k;
        into[5] = new Vector3(b.Head, 0.6f * s * b.HeadTurn, 0.6f * s * b.HeadTilt) * k;
        void Pair(Span<Vector3> to, int seg, float l, float r) { to[seg] = new Vector3(m ? r : l, 0f, 0f) * k; to[seg + 1] = new Vector3(m ? l : r, 0f, 0f) * k; }
        Pair(into, 6, b.ArmL, b.ArmR); Pair(into, 8, b.ElbowL, b.ElbowR); Pair(into, 12, b.HipL, b.HipR); Pair(into, 14, b.KneeL, b.KneeR); Pair(into, 16, b.Feet, b.Feet);
        if (Style == HoldStyle.Suspend) { into[12].Z += b.KneesOut * k; into[13].Z -= b.KneesOut * k; }
    }
}