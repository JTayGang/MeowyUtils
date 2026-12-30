namespace RealDebuffs.Effects.Framework.Anatomy;

/// A way of being held that a body really falls into: where the limbs are taken (LiftPose), and how the rest carries itself. Chosen for
/// which limbs are held, never put together at random; a posture is mirrored, varied by a few degrees, and otherwise left as designed.
public sealed record Posture(string Name, HoldStyle Style, Func<int, bool> Suits, float Weight, LiftPose Pose, Posture.Bearing Body)
{
    /// Degrees added to what the muscles hold, joint by joint (+ is toward the front, knees bend with -). L is the side that gives more.
    /// KneesOut: how far the hips of a lifted body turn the thighs apart, so that what holds one leg has room beside what holds the other.
    public readonly record struct Bearing(float Spine = 0f, float Neck = 0f, float Head = 0f, float HeadTurn = 0f, float HeadTilt = 0f,
        float HipL = 0f, float HipR = 0f, float KneeL = 0f, float KneeR = 0f, float Feet = 0f, float ElbowL = 0f, float ElbowR = 0f, float ArmL = 0f, float ArmR = 0f, float KneesOut = 14f);

    public const int WristL = 1, WristR = 2, AnkleL = 4, AnkleR = 8;
    const float Deg = PI / 180f;
    static readonly LiftPose Plain = LiftPose.Identity with { Motion = HoldMotion.Sway };

    static int Wrists(int m) => (m & 1) + (m >> 1 & 1);
    static int Ankles(int m) => (m >> 2 & 1) + (m >> 3 & 1);

    /// Bend is left wrist, right wrist, left ankle, right ankle: how much of the limb's length is given up to a bent elbow or knee.
    public static readonly Posture[] All =
    [
        // up by the arms, everything below hanging from them: one hip dropped, one knee drawn, the head sunk between the shoulders
        new("hoisted by the arms", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) < 2, 1f,
            Plain with { ArmSpread = 1.35f, LegSpread = 0.95f, ArmForward = 12f * Deg, Asymmetry = 5f * Deg, Bend = new(0.05f, 0.01f, 0.10f, 0.10f) },
            new(Spine: -4f, Neck: 12f, Head: 16f, HeadTurn: 10f, HeadTilt: 8f, HipL: 26f, HipR: 6f, KneeL: -52f, KneeR: -20f, Feet: -26f, KneesOut: 19f)),
        // by one arm and dragged the other way by a leg: a long diagonal, the free arm trailing, the face turned up to the arm that holds
        new("strung between two", HoldStyle.Suspend, m => Wrists(m) == 1 && Ankles(m) >= 1, 1f,
            Plain with { ArmSpread = 1.4f, LegSpread = 1.15f, ArmForward = 10f * Deg, Bend = new(0.02f, 0.02f, 0.07f, 0.07f) },
            new(Spine: -5f, Neck: -4f, Head: -10f, HeadTurn: 14f, HeadTilt: 6f, HipL: 14f, HipR: 6f, KneeL: -34f, KneeR: -18f, Feet: -24f, ElbowL: 22f, ElbowR: 22f, ArmL: 10f, ArmR: 10f, KneesOut: 19f)),
        // hauled up by all of them, chest forward between the arms, legs trailing loose
        new("held aloft", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 1f,
            Plain with { Pitch = -9f * Deg, ArmSpread = 0.92f, LegSpread = 0.60f, ArmForward = -10f * Deg, LegForward = -30f * Deg, Asymmetry = 4f * Deg, HeightScale = 1.05f, Bend = new(0.07f, 0.02f, 0.13f, 0.05f) },
            new(Spine: -7f, Neck: 10f, Head: 12f, HeadTurn: -8f, HeadTilt: 7f, Feet: -24f)),
        // tipped back off the feet: the back arches over nothing, the head falls after it, one knee higher than the other
        new("borne backward", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) >= 1, 1f,
            Plain with { Kind = LiftArchetype.OnBack, Pitch = 56f * Deg, Roll = 7f * Deg, ArmSpread = 1.05f, LegSpread = 0.60f, ArmForward = -8f * Deg, Asymmetry = 5f * Deg, HeightScale = 2.0f, Bend = new(0.08f, 0.02f, 0.16f, 0.05f) },
            new(Spine: -9f, Neck: -10f, Head: -16f, HeadTurn: 9f, HeadTilt: 5f, Feet: -26f, KneeL: -12f)),
        // carried forward, face up toward where it is being taken
        new("swept forward", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.6f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -46f * Deg, Roll = -6f * Deg, ArmSpread = 1.10f, LegSpread = 0.58f, ArmForward = 6f * Deg, Asymmetry = 5f * Deg, HeightScale = 1.30f, Bend = new(0.03f, 0.09f, 0.14f, 0.05f) },
            new(Spine: -8f, Neck: -10f, Head: -14f, HeadTurn: 8f, Feet: -28f)),

        // both wrists gathered above the head and the whole length of the body hanging from them, slowly turning, one knee drawn up a little
        new("strung up by the wrists", HoldStyle.Suspend, m => Wrists(m) == 2, 0.8f,
            Plain with { Arms = ArmPose.Overhead, WristGap = 0.11f, HandsForward = 0.05f, LegSpread = 0.50f, Motion = HoldMotion.Twirl, HeightScale = 1.15f, Bend = new(0f, 0f, 0.15f, 0.03f) },
            new(Spine: -3f, Neck: 12f, Head: 14f, HeadTurn: 12f, HeadTilt: 6f, HipL: 22f, HipR: 4f, KneeL: -42f, KneeR: -12f, Feet: -28f)),
        // the arms drawn behind the back and held there, borne up from between the shoulders: chest out, head up, one leg kicked back
        new("arms held behind", HoldStyle.Suspend, m => m == 15, 0.9f,
            Plain with { Kind = LiftArchetype.OnTummy, Pitch = -26f * Deg, Arms = ArmPose.BehindBack, WristGap = 0.10f, BackHeight = 0.30f, BackDepth = 0.18f, LegSpread = 0.62f, LegForward = -18f * Deg, Asymmetry = 4f * Deg, HeightScale = 1.35f, Bend = new(0f, 0f, 0.20f, 0.05f) },
            new(Spine: -7f, Neck: -5f, Head: -7f, HeadTurn: 14f, HeadTilt: 5f, Feet: -26f)),
        // upside down by the ankles, the arms drawn down and apart, one knee bent, looking up at the ground
        new("hung head down", HoldStyle.Suspend, m => m == 15, 0.7f,
            Plain with { Kind = LiftArchetype.Inverted, Pitch = 166f * Deg, Roll = 5f * Deg, ArmSpread = 0.72f, ArmForward = 12f * Deg, LegSpread = 0.60f, Asymmetry = 5f * Deg, HeightScale = 1.25f, Bend = new(0.10f, 0.03f, 0.13f, 0.02f), Motion = HoldMotion.Twirl },
            new(Spine: -4f, Neck: -8f, Head: -10f, HeadTurn: 10f, Feet: -22f)),
        // swept off sideways: a long curve from the reaching arm to the trailing foot, the upper knee drawn in
        new("swept aside", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.8f,
            Plain with { Kind = LiftArchetype.OnSide, Roll = 62f * Deg, Pitch = -8f * Deg, ArmSpread = 0.80f, LegSpread = 0.62f, ArmForward = 14f * Deg, LegForward = 16f * Deg, HeightScale = 1.55f, Bend = new(0.04f, 0.14f, 0.19f, 0.04f) },
            new(Spine: -4f, Neck: 6f, Head: 8f, HeadTurn: 10f, HeadTilt: -10f, Feet: -24f)),
        // knees drawn up and shins folded under, curled round itself between arms held wide
        new("curled up", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.7f,
            Plain with { Pitch = 10f * Deg, Legs = LegStyle.Tucked, ArmSpread = 0.85f, ArmForward = 16f * Deg, Asymmetry = 5f * Deg, HeightScale = 1.45f, Bend = new(0.08f, 0.03f, 0f, 0f) },
            new(Spine: 6f, Neck: 13f, Head: 17f, HeadTurn: 9f, HeadTilt: 6f, Feet: -20f)),
        // drawn out to its full length on a long slant, wrists together at one end and ankles at the other, slowly turned
        new("drawn out long", HoldStyle.Suspend, m => Wrists(m) == 2 && Ankles(m) == 2, 0.7f,
            Plain with { Kind = LiftArchetype.OnBack, Pitch = 42f * Deg, Arms = ArmPose.Overhead, WristGap = 0.11f, Legs = LegStyle.Together, HeightScale = 1.7f, Motion = HoldMotion.Twirl },
            new(Spine: -7f, Neck: -6f, Head: -9f, HeadTurn: 14f, HeadTilt: 4f, Feet: -30f)),

        // thrown down on the back, arms wide, one knee up, straining to lift the head and see what has hold
        new("floored", HoldStyle.PinToGround, m => Ankles(m) >= 1, 1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.Flat, ArmSpread = 1.35f, LegSpread = 0.6f, Bend = new(0.10f, 0.03f, 0.13f, 0.02f) },
            new(Spine: 2f, Neck: 9f, Head: 13f, HeadTurn: 10f, HipL: 10f, KneeL: -24f, Feet: -16f, ElbowL: 26f, ElbowR: 16f, ArmL: -14f, ArmR: -8f)),
        // hauled off the feet from behind and dragged, reaching for something to hold on to
        new("dragged down", HoldStyle.PinToGround, m => Ankles(m) >= 1, 1f,
            Plain with { Kind = LiftArchetype.OnTummy, Ground = GroundShape.Flat, ArmSpread = 0.62f, LegSpread = 0.5f, Bend = new(0.16f, 0.03f, 0.05f, 0.01f) },
            new(Spine: -5f, Neck: -9f, Head: -13f, HeadTurn: 14f, ArmL: 105f, ArmR: 70f, ElbowL: 30f, ElbowR: 62f, Feet: -20f)),
        // brought to the knees with the arms drawn out, bowed under it
        new("brought to the knees", HoldStyle.PinToGround, m => m == 15, 1.6f,
            Plain with { Ground = GroundShape.Kneeling, GroundDepth = 0.52f, GroundLean = 0.62f, ArmSpread = 0.82f, ArmForward = -14f * Deg, Asymmetry = 9f * Deg, LegSpread = 0.7f, Bend = new(0.05f, 0.02f, 0f, 0f) },
            new(Spine: 3f, Neck: 10f, Head: 14f, HeadTurn: 9f, HeadTilt: 5f)),
        // sat down hard and propped on the hands, leaning away
        new("sat down hard", HoldStyle.PinToGround, m => m == 15, 1f,
            Plain with { Kind = LiftArchetype.OnBack, Ground = GroundShape.TorsoRaised, GroundDepth = 0.35f, GroundLean = 0.35f, GroundStyle = 0.72f, LegSpread = 0.7f },
            new(Neck: 8f, Head: 10f, HeadTurn: 8f, Feet: -14f)),
    ];

    /// Nothing is hung by the feet, and nothing is held down that has its legs free.
    public static HoldStyle Fitting(HoldStyle style, int mask) => Wrists(mask) == 0 ? HoldStyle.PinToGround : Ankles(mask) == 0 ? HoldStyle.Suspend : style;

    /// The posture for these limbs (bits in the hold controller's order). The same choice gives the same one while it still suits;
    /// losing a grip moves on to the next that does.
    public static Posture Pick(HoldStyle style, int mask, int choice)
    {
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
            ? p with { Roll = -p.Roll, Yaw = -p.Yaw, Asymmetry = -p.Asymmetry, GroundSkew = -p.GroundSkew, Bend = new(p.Bend.Y, p.Bend.X, p.Bend.W, p.Bend.Z) }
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
