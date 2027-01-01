namespace RealDebuffs.Effects;

/// Infirmity, as the game has it: "HP recovery via healing magic is reduced". It is what Twintania's Death Sentence, the claws of dragons and the slashes of voidsent leave in someone: a wound that eats healing.
/// So there are three burning gashes across the character's chest, and every few seconds healing comes up round them as white lilies, full of light. The wound drinks that light, and the lilies blacken from
/// the tips, hang their heads and crumble. One in every wave holds out longer than the rest: healing is reduced, not refused.
public sealed class InfirmityEffect : AfflictionEffect
{
    public InfirmityEffect() : base(DebuffKind.Infirmity, "Infirmity", "A wound that eats healing: white lilies full of light spring up around you, and the burning gashes across your chest drink them until they blacken and crumble.",
        PaintOrder.Infirmity, "Infirmity", ["infirm", "infirmity", "frail"], "region.withered-lilies", vignette: 0xFF240C1C, thickness: 0.20f, strength: 0.42f) { }

    /// One lily. Born: when it breaks the ground; Fades: when the wound begins to drink it; Slow: how much longer it takes to die.
    internal struct Bloom
    {
        public Vector3 At, Lean; public float Born, Fades, Tall, Long, Slow; public int Seed;
        /// How long the drinking takes, and the crumbling after it.
        public readonly float Dying => (1.7f + 0.7f * Hash01(Seed + 61)) * Slow;
        public readonly float Falling => 1.5f + 0.8f * Hash01(Seed + 62);
        public readonly bool Over(float now) => Long <= 0f || now > Fades + 0.85f * Dying + Falling;

        /// How it stands now. leave 0..1: the debuff is going, and all of them with it, each at its own moment.
        public readonly Poise Stand(float now, float leave)
        {
            float t = now - Born, x = now - Fades, own = Hash01(Seed + 63), quick = 0.85f + 0.4f * Hash01(Seed + 64), go = Saturate(leave * 1.7f - 0.7f * own);
            // it is drunk in draughts: on, and nearly still, and on
            float u = Saturate(x / Dying), wilt = u + 0.065f * Sin(u * 4f * PI); wilt = Saturate(wilt * wilt * (1.7f - 0.7f * wilt)); wilt = Max(wilt, Smooth(go));
            float droop = Max(Give(x - 0.34f * Dying, 2.7f / Sqrt(Slow) * quick, 0.40f), Smooth(go)), tug = Smooth(Saturate(x / 0.55f)) * Exp(-Max(0f, x - 0.5f) * 1.2f) * (1f - go);
            return new()
            {
                T = t, Seed = Seed, Quick = quick, Stem = Give(t, 3.3f * quick, 0.70f), Open = Give(t - 0.62f / quick, 2.7f * quick, 0.86f), Size = 0.30f + 0.70f * Give(t - 0.30f, 2.9f * quick, 0.80f),
                Wilt = wilt, Droop = droop, Tug = tug, Gone = Max(Pow(Saturate((x - 0.85f * Dying) / Falling), 1.35f), go * go), Glow = (0.22f + 0.78f * Smooth(Saturate((t - 0.9f) / 1.3f))) * (1f - Smooth(Saturate(wilt * 2f))) * (1f + 0.45f * tug)
            };
        }
    }

    /// A lily at one moment. Stem, Open and Droop come to rest as things with weight do: past it a little, and back.
    internal struct Poise
    {
        public float T, Quick, Stem, Open, Size, Wilt, Droop, Tug, Gone, Glow; public int Seed;
        /// Leaf j: each comes up on its own, before the flower does.
        public readonly float Leaf(int j) => Give(T - 0.10f - 0.24f * j - 0.2f * Hash01(Seed + 70 + j), 3.1f * Quick, 0.52f);
        /// The leaves sink after the head has.
        public readonly float Sink(int j) => Smooth(Saturate(Wilt * 1.6f - 0.35f - 0.25f * Hash01(Seed + 75 + j)));
        /// How far the bud still hangs its head: it lifts it as it opens.
        public readonly float Crook => 1f - Smooth(Saturate(Open * 1.15f));
    }

    /// How far something with weight has come t seconds after it was let go toward 1. w: how quick; z below 1: it swings past.
    internal static float Give(float t, float w, float z)
    {
        if (t <= 0f) return 0f;
        float d = w * Sqrt(1f - z * z); return 1f - Exp(-z * w * t) * (Cos(d * t) + z * w / d * Sin(d * t));
    }

    /// The breath of air that goes through them, -1..1: it comes from one side and passes over them one after another.
    internal static float Breeze(float x, float now, int seed) => (0.55f * Sin(now * 0.93f - x) + 0.30f * Sin(now * 2.05f - x * 1.9f + 1f) + 0.15f * Sin(now * 3.9f + seed % 17)) * (0.65f + 0.35f * Sin(now * 0.31f - x * 0.4f));

    internal const int PerWave = 11, Held = 3, Rows = 3;
    /// The field on the glass, from the back row to the front: how many in 1920 x 1080, how long a petal, how high a head stands and how much more at most (pixels of 1080), how far back.
    internal static readonly (int Many, float Long, float High, float More, float Back)[] Field = [(17, 43f, 128f, 62f, 0.85f), (13, 65f, 82f, 58f, 0.42f), (9, 98f, 38f, 50f, 0f)];
    internal const int MostInRow = 36;

    internal sealed class Memory : AfflictionState
    {
        public readonly Bloom[] Blooms = new Bloom[PerWave * Held], Glass = new Bloom[Rows * MostInRow * 2]; public int Waves; public float Next, Began = -9f, Drink; public Vector3 Was, Pace, Along, Step_; public bool Set;
        /// How hard the wound drinks t seconds into a wave.
        public static float DrinkAt(float t) => Smooth(Saturate((t - 2.1f) / 0.75f)) * (1f - Smooth(Saturate((t - 3.05f) / 1.2f)));
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { m.Set = false; m.Waves = 0; m.Next = 0.25f; m.Began = -9f; m.Pace = m.Along = default; Array.Clear(m.Blooms); Array.Clear(m.Glass); }
        var body = s.World is { HasCamera: true } w ? w.Body : null;
        if (body != null)
        {
            if (m.Set && f.Dt > 1e-4f) { Vector3 v = (body.Root - m.Was) / f.Dt; v.Y = 0f; if (v.Length() > 12f) v = default; m.Pace = Vector3.Lerp(m.Pace, v, 1f - Exp(-f.Dt * 5f)); }
            m.Was = body.Root; m.Set = true;
        }
        if (f.Age >= m.Next && !f.Leaving)
        {
            int n = unchecked(f.Seed + m.Waves * 6151), half = m.Waves % Held; m.Waves++; m.Began = f.Age; m.Next = f.Age + HashRange(n + 1, 4.3f, 5.5f);
            for (int i = 0; i < PerWave; i++)
            {
                ref var b = ref m.Blooms[half * PerWave + i]; b = default; if (body == null) continue;
                int q = n + 50 + i * 37; float k = body.Scale, ang = (i + HashRange(q, -0.38f, 0.38f)) * Tau / PerWave + Hash01(n + 2) * Tau, r = HashRange(q + 1, 0.55f, 1.75f) * k;
                // someone who runs finds them all along the way ahead, coming up as they get there
                float lead = m.Pace.Length() > 1.5f ? HashRange(q + 8, 1.2f, 4.2f) : 0f, late = Max(0f, lead - 1.3f);
                Vector3 at = body.Root + m.Pace * lead + new Vector3(Cos(ang) * r, 0f, Sin(ang) * r); if (s.World!.Solid(at, 0.12f) is not { } floor) continue; at.Y = floor; if (Abs(at.Y - body.Root.Y) > 1.2f * k) continue;
                bool hardy = i == (int)(Hash01(n + 3) * PerWave);
                b = new() { At = at, Lean = new(Cos(ang) * 0.16f + HashRange(q + 2, -0.2f, 0.2f), 1f, Sin(ang) * 0.16f + HashRange(q + 3, -0.2f, 0.2f)), Born = f.Age + late + HashRange(q + 4, 0f, 0.55f), Tall = HashRange(q + 6, 0.24f, 0.56f) * k * (hardy ? 1.15f : 1f),
                    Long = HashRange(q + 7, 0.145f, 0.205f) * k * (hardy ? 1.12f : 1f), Slow = hardy ? 1.7f : 1f, Seed = q };
                b.Fades = f.Age + late + (hardy ? 3.3f : 2.0f + 0.35f * r / (1.75f * k) + HashRange(q + 5, 0f, 0.75f));
            }
        }
        Grow(m, f);
        m.Drink = f.Leaving ? 0f : Memory.DrinkAt(f.Age - m.Began);
        if (body == null) return;
        // the gashes run slantwise over the chest, and go where it goes
        Vector3 up = body[Joint.Neck] - body[Joint.Pelvis]; up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.UnitY; float side = (f.Seed & 1) == 0 ? 1f : -1f;
        m.Along = Vector3.Normalize(body.Left * (0.75f * side) + up * 0.66f); m.Step_ = Vector3.Normalize(up * 0.75f - body.Left * (0.66f * side));
    }

    /// The field keeps itself: every place has two lilies, and the second comes up while the first is still dying, a little to one side.
    static void Grow(Memory m, in CastFrame f)
    {
        if (f.Leaving || f.Size.Y <= 0f) return;
        // never more than a third of them at once: whoever is next waits
        int dying = 0, all = 0; for (int row = 0; row < Rows; row++) all += InRow(row, f.Size);
        foreach (ref var g in m.Glass.AsSpan()) if (g.Long > 0f && f.Age >= g.Fades && !g.Over(f.Age)) dying++;
        foreach (ref var g in m.Glass.AsSpan()) if (g.Long > 0f && g.Fades > f.Age && g.Fades <= f.Age + 0.1f) { if (dying >= all / 3) g.Fades += 0.3f + 0.9f * Hash01(g.Seed + (int)(f.Age * 10f)); else dying++; }
        for (int row = 0; row < Rows; row++)
        {
            int many = InRow(row, f.Size);
            for (int i = 0; i < many; i++)
            {
                int at = (row * MostInRow + i) * 2; ref var a = ref m.Glass[at]; ref var b = ref m.Glass[at + 1]; bool first = a.Long <= 0f && b.Long <= 0f;
                if (!first && (a.Long > 0f && f.Age < a.Fades + 0.55f * a.Dying || b.Long > 0f && f.Age < b.Fades + 0.55f * b.Dying)) continue;
                ref var n = ref a; if (!first && !a.Over(f.Age)) { if (!b.Over(f.Age)) continue; n = ref b; }
                int q = unchecked(f.Seed + at * 7919 + (int)(f.Age * 60f) * 31); var r = Field[row]; float x = (i + 0.5f + HashRange(q, -0.42f, 0.42f)) / many, side = Abs(x * 2f - 1f);
                // lowest in the middle, where the hotbars are; the first of them come up from both sides inward
                n = new() { At = new(x * 1.04f - 0.02f, (r.High + r.More * Hash01(q + 1)) * (0.58f + 0.97f * Smooth(side)), 0f), Lean = new(HashRange(q + 2, -1f, 1f) + (0.5f - x) * 0.5f, 0f, 0f), Long = r.Long * HashRange(q + 3, 0.82f, 1.16f) * (0.80f + 0.22f * Smooth(side)), Slow = 1f, Seed = q,
                    Born = f.Age + (first ? 0.15f + 0.9f * (1f - side) + HashRange(q + 4, 0f, 0.7f) : HashRange(q + 4, 0f, 0.3f)) };
                n.Fades = n.Born + (first ? 2.4f + 11f * Hash01(q + 5) : 3.4f + 8.5f * Hash01(q + 5));
            }
        }
    }

    internal static int InRow(int row, Vector2 size) => Math.Clamp((int)Round(Field[row].Many * size.X / size.Y / 1.7778f), 3, MostInRow);

    internal static Vector3 Wound(BodyPose body) => Vector3.Lerp(body[Joint.Pelvis], body[Joint.Chest], 0.92f);

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        base.Emit(scene, in f);
        if (f.Leaving || scene.World?.Body is not { } body || State is not Memory { Drink: > 0.01f } m) return;
        // a hand goes to it while it drinks
        int arm = (m.Waves + f.Seed & 1) == 0 ? 0 : 1; if (scene.Hold.Limbs[arm].Held) return;
        Vector3 to = Wound(body) + body.Forward * (0.12f * body.Scale) - body[arm == 0 ? Joint.HandL : Joint.HandR]; float far = to.Length(); if (far < 0.05f) return;
        scene.Hold.Limbs[arm] = new() { Held = true, Pull = to / far * (Min(far, 0.26f * body.Scale) * m.Drink), Root = body.Root };
    }
}

internal sealed class RegionWitheredLilies : AfflictionLook
{
    public override string Name => "region.withered-lilies";
    private protected override bool Weather => true;

    static readonly int[] Order = new int[InfirmityEffect.PerWave * InfirmityEffect.Held]; static readonly float[] Depth = new float[InfirmityEffect.PerWave * InfirmityEffect.Held];

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        if (s is not InfirmityEffect.Memory m) { OnGlass(fx, s, a); return; }
        float age = s.Age, k = body.Scale, since = age - m.Began, leave = Smooth(s.Leave); uint blight = Rgb(s, 168, 62, 255); Vector2 size = s.Size; Vector3 wound = InfirmityEffect.Wound(body);
        // the light they come up with, and that the wound takes back
        float light = Smooth(Saturate((since - 0.3f) / 1.2f)) * (1f - Smooth(Saturate((since - 2.2f) / 1.6f)));
        if (light > 0.01f && w.TrySphereRect(body.Root, 2.8f * k, size, out var llo, out var lhi))
            fx.World(FxWorld.Light, a * light, llo, lhi, 1.1f, color: Raw(196, 255, 150), d3: new(body.Root + new Vector3(0f, 0.35f * k, 0f), 0.55f * light), d4: default, d5: default);
        if (!s.FirstPerson && w.TrySphereRect(wound, 0.55f * k, size, out var glo, out var ghi))
            fx.Gash(wound, m.Along, m.Step_, 0.30f * k, a, Smooth(Saturate(age / 0.5f)) * (1f - leave), m.Drink, age, s.Seed, blight, glo, ghi);

        var all = m.Blooms; for (int i = 0; i < all.Length; i++) { Order[i] = i; Depth[i] = -Vector3.DistanceSquared(all[i].At, w.Eye); }
        Array.Sort(Depth, Order);
        foreach (int i in Order)
        {
            ref var b = ref all[i]; float t = age - b.Born; if (b.Long <= 0f || t <= 0f) continue;
            var o = b.Stand(age, s.Leave); float gone = o.Gone, wilt = o.Wilt, droop = o.Droop, glow = o.Glow; if (gone >= 1f || Vector3.Distance(b.At, w.Eye) < 0.45f) continue;
            // the stem gives with the air, strains toward the wound while it is drunk, and then the head goes down
            float air = InfirmityEffect.Breeze(b.At.X * 0.9f + b.At.Z * 0.5f, age, b.Seed), tall = b.Tall * o.Stem * (1f - 0.22f * gone); Vector3 out_ = new(b.Lean.X, 0f, b.Lean.Z); out_ = out_.LengthSquared() > 1e-4f ? Vector3.Normalize(out_) : Vector3.UnitX;
            Vector3 pull = wound - b.At; pull.Y = 0f; pull = pull.LengthSquared() > 1e-4f ? Vector3.Normalize(pull) : default; Vector3 axis = Vector3.Normalize(b.Lean + new Vector3(0.13f, 0f, 0.08f) * (air * (1f - 0.5f * droop)) + pull * (0.26f * o.Tug));
            Vector3 bend = b.At + axis * (tall * (0.66f + 0.10f * droop + 0.12f * o.Crook)), head = b.At + axis * (tall * (1f - 0.26f * droop - 0.08f * o.Crook)) + out_ * (tall * (0.12f + 0.34f * droop + 0.12f * o.Crook));
            Vector3 face = Vector3.Normalize(axis * (1f - 1.5f * droop - 0.9f * o.Crook) + out_ * (0.45f + 0.75f * droop + 0.5f * o.Crook) + Toward(head, w.Eye) * (0.25f * Saturate(o.Open) * (1f - Saturate(droop))) + pull * (0.35f * o.Tug) + new Vector3(0.10f * air, 0f, 0.05f * air));
            for (int j = 0; j < 2; j++)
            {
                float ang = Hash01(b.Seed + 11) * Tau + j * 2.6f, up = o.Leaf(j), sink = o.Sink(j), len = b.Tall * (0.62f + 0.2f * Hash01(b.Seed + 13 + j)) * (0.25f + 0.75f * up) * (1f - 0.2f * gone), flap = 0.06f * InfirmityEffect.Breeze(b.At.X + 0.7f, age, b.Seed + j); if (up <= 0f) continue; Vector3 to = new(Cos(ang), 0f, Sin(ang));
                // it comes up rolled and upright, and lies over as it lengthens
                float over = 0.30f + 0.55f * up; fx.Blade(b.At, b.At + to * (len * 0.40f * over) + new Vector3(0f, len * (0.80f - 0.15f * sink), 0f), b.At + to * (len * (over + 0.1f * sink)) + new Vector3(0f, len * (1.05f - 0.36f * up - 0.62f * sink + flap), 0f), 0.017f * k * (0.45f + 0.55f * Saturate(up)), true, a, Saturate(up * 1.4f), Saturate(wilt * 1.25f - 0.2f * Hash01(b.Seed + 15 + j)), gone, b.Seed + j, blight);
            }
            fx.Blade(b.At, bend, head, 0.0065f * k * (0.6f + 0.4f * Saturate(o.Stem)), false, a, 1f, Saturate(wilt * 1.2f - 0.15f), gone, b.Seed + 5, blight);
            fx.Lily(head, face, b.Long * o.Size, a * Saturate(t / 0.15f), Max(0f, o.Open), wilt, gone, glow, Hash01(b.Seed) * Tau, b.Seed, blight);

            // its light, drawn off to the wound: it winds in, green and gold, and is violet by the time it gets there
            float x0 = age - b.Fades; if (x0 < 3f * b.Slow && x0 > -0.15f && leave <= 0f)
                for (int j = 0; j < 14; j++)
                {
                    int q = b.Seed + 200 + j * 17; float u = (x0 - j * 0.075f * b.Slow - 0.10f * Hash01(q)) / HashRange(q + 1, 1.15f, 1.6f); if (u <= 0f || u >= 1f) continue;
                    Vector3 way = wound - head, side = Vector3.Cross(way, Vector3.UnitY); side = side.LengthSquared() > 1e-5f ? Vector3.Normalize(side) : Vector3.UnitX; float turn = HashRange(q + 2, -1.3f, 1.3f), rise = HashRange(q + 3, 0.10f, 0.50f) * k;
                    Vector3 At(float y) { y = Saturate(y); float e = y * y * (1.6f - 0.6f * y), arc = Sin(e * PI); return head + way * e + side * (arc * turn * 0.35f * k) + new Vector3(0f, arc * rise, 0f); }
                    uint col = LerpColor(Raw(206, 255, 140), blight, Smooth(Saturate((u - 0.45f) / 0.4f))); float r = HashRange(q + 4, 0.005f, 0.011f) * k * (1f - 0.45f * u);
                    // like fireflies, with a faint thread behind each
                    float seen = a * Appear(u, 0.12f, 0.86f); Vector3 p = At(u); fx.Spark(FxSpark.Mote, p, p, r, r, WithAlpha(col, seen), 1.3f, q, glow: 4.5f);
                    for (int g = 0; g < 5; g++) fx.Spark(FxSpark.Mote, At(u - 0.022f * (g + 1)), At(u - 0.022f * g), r * 0.16f, r * 0.2f, WithAlpha(col, seen * (0.34f - 0.06f * g)), 0.8f, q, glow: 1.5f);
                }
            // while it lives, healing rises off it
            if (glow > 0.3f && leave <= 0f)
                for (int j = 0; j < 3; j++)
                {
                    float u = Life(s, 300 + i * 3 + j, 1.5f + 0.6f * Hash01(i + j * 5), out int n); Vector3 p = head + new Vector3(Sin(age * 1.4f + n % 7) * 0.05f, 0.04f + 0.55f * u, Cos(age * 1.1f + n % 5) * 0.05f) * k;
                    fx.Spark(FxSpark.Mote, p, p, 0.006f * k, 0.006f * k, Raw(214, 255, 150, a * Appear(u) * glow), 1.2f, n, glow: 4f);
                }
            // and what crumbles off it
            if (gone > 0f && leave <= 0f)
                for (int j = 0; j < 7; j++)
                {
                    int q = b.Seed + 400 + j * 13; float y = age - (b.Fades + 0.85f * b.Dying) - (0.2f + 0.7f * Hash01(q)) * b.Falling; if (y <= 0f || y > 1.5f) continue;
                    Vector3 v = Scatter(q) * 0.16f, p = head + v * (b.Long * 3f + y) + new Vector3(0.05f * Sin(y * 5f + j), -0.32f * y * y, 0f); p.Y = Max(p.Y, b.At.Y + 0.01f); float r = HashRange(q + 3, 0.008f, 0.018f) * k;
                    fx.Spark(FxSpark.Ash, p, p, r, r, Raw(58, 46, 60, a * (1f - Smooth(Saturate((y - 0.8f) / 0.7f)))), 1f, q, minPx: 0.8f);
                }
        }
        // a breath of the dark comes out of the wound as it has its fill
        if (!s.FirstPerson && leave <= 0f)
            for (int i = 0; i < 9; i++)
            {
                float u = Life(s, 30 + i, 1.6f + 0.7f * Hash01(i * 7), out int n), r = (0.03f + 0.10f * u) * k; Vector3 p = wound + m.Along * (HashRange(n, -0.22f, 0.22f) * k) + (body.Forward * 0.13f + new Vector3(0.05f * Sin(age + i), 0.42f * u, 0f)) * k;
                fx.Spark(FxSpark.Vapor, p, p, r, r, Raw(34, 18, 44, a * (0.16f + 0.30f * m.Drink) * Appear(u, 0.2f, 0.4f)), 1f, n, softness: 0.1f);
                if (i < 6) { Vector3 e = p + Scatter(n) * (0.10f * k); fx.Spark(FxSpark.Mote, e, e, 0.004f * k, 0.004f * k, WithAlpha(blight, a * Appear(u) * (0.4f + 0.6f * m.Drink)), 1.4f, n, glow: 2.5f); }
            }
        OnGlass(fx, s, a);
    }

    /// The glass: a field of them along its foot, three rows deep. The wound takes them one here and one there; what it takes goes up in threads of light and is lost.
    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        if (s is not InfirmityEffect.Memory m) return;
        float age = s.Age, px = s.Px, foot = s.Size.Y + 10f * px; uint blight = Rgb(s, 168, 62, 255); Vector2 size = s.Size;
        for (int row = 0; row < InfirmityEffect.Rows; row++)
        {
            var r = InfirmityEffect.Field[row]; int many = InfirmityEffect.InRow(row, size), first = row * InfirmityEffect.MostInRow * 2; float near = r.Long / 98f;
            // the green they stand in
            int blades = (int)(many * 2.4f);
            for (int i = 0; i < blades; i++)
            {
                float u = Life(s, 500 + row * 100 + i, 8f + 5f * Hash01(i * 17 + row), out int n), old = s.Age - u * (8f + 5f * Hash01(i * 17 + row)); if (old < 0f) u = Max(0f, u + old / (8f + 5f * Hash01(i * 17 + row)));
                float x = (i + 0.5f + HashRange(n, -0.6f, 0.6f)) / blades, side = Abs(x * 2f - 1f), go = Saturate(s.Leave * 1.6f - 0.6f * Hash01(n + 1)), up = InfirmityEffect.Give(Min(u * 10f, age - 0.8f * (1f - side)), 2.2f, 0.6f), sink = Max(Smooth(Saturate((u - 0.62f) / 0.22f)), go), gone = Max(Saturate((u - 0.82f) / 0.17f), go * go); if (up <= 0.01f || gone >= 1f) continue;
                float len = (r.High * 0.75f + 46f * near + 40f * Hash01(n + 2)) * (0.55f + 0.80f * Smooth(side)) * px * up, over = HashRange(n + 3, -0.75f, 0.75f) + 0.16f * InfirmityEffect.Breeze(x * 7f, age, n); Vector2 root = new(x * size.X, foot);
                fx.BladeGlass(root, root + new Vector2(over * 0.25f * len, -len * (0.78f - 0.1f * sink)), root + new Vector2(over * len * (0.8f + 0.3f * sink), -len * (0.95f - 0.25f * Abs(over) - 0.5f * sink)), HashRange(n + 4, 6.5f, 10f) * (0.45f + 0.55f * near) * px, true, a, Saturate(up * 1.3f), sink * 0.95f, gone, n, blight, r.Back);
            }
            for (int i = 0; i < many * 2; i++)
            {
                ref var b = ref m.Glass[first + i]; float t = age - b.Born; if (t <= 0f || b.Over(age)) continue;
                var o = b.Stand(age, s.Leave); if (o.Gone >= 1f) continue;
                float air = InfirmityEffect.Breeze(b.At.X * 7f, age, b.Seed), tall = b.At.Y * px * o.Stem * (1f - 0.25f * o.Gone) + 10f * px, lean = b.Lean.X * 0.20f + 0.10f * air * (1f - 0.5f * o.Droop), way = b.Lean.X < 0f ? -1f : 1f; Vector2 root = new(b.At.X * size.X, foot);
                // pulled up first, and then it lets its head hang
                float high = tall * (1f + 0.12f * o.Tug - 0.30f * o.Droop - 0.07f * o.Crook), off = tall * lean + way * b.Long * px * (0.10f + 0.62f * o.Droop + 0.22f * o.Crook); Vector2 head = root + new Vector2(off, -high), knee = root + new Vector2(tall * lean * 0.35f, -tall * (0.68f + 0.10f * o.Droop + 0.10f * o.Tug));
                for (int j = 0; j < 2; j++)
                {
                    float up = o.Leaf(j), sink = o.Sink(j), to = (j == 0 ? 1f : -1f) * HashRange(b.Seed + 20 + j, 0.45f, 0.85f) + 0.12f * air, len = (b.At.Y * 0.62f + 34f * near) * px * (0.25f + 0.75f * up) * (0.8f + 0.35f * Hash01(b.Seed + 22 + j)); if (up <= 0f) continue;
                    fx.BladeGlass(root, root + new Vector2(to * len * 0.30f, -len * (0.80f - 0.12f * sink)), root + new Vector2(to * len * (0.35f + 0.60f * up + 0.1f * sink), -len * (1.02f - 0.34f * up - 0.55f * sink)), 10.5f * (0.4f + 0.6f * near) * px * (0.45f + 0.55f * Saturate(up)), true, a, Saturate(up * 1.4f), Saturate(o.Wilt * 1.25f - 0.2f * Hash01(b.Seed + 24 + j)), o.Gone, b.Seed + j, blight, r.Back);
                }
                fx.BladeGlass(root, knee, head, (1.5f + 2.3f * near) * px, false, a, 1f, Saturate(o.Wilt * 1.2f - 0.15f), o.Gone, b.Seed + 7, blight, r.Back);
                float turn = Hash01(b.Seed + 30); Vector3 face = Vector3.Normalize(new Vector3(way * (0.15f + 1.15f * turn + 0.4f * o.Crook) * (1f - 0.6f * o.Tug) + 0.25f * air, 0.30f + 0.75f * Hash01(b.Seed + 31) + 0.6f * o.Tug - 1.75f * o.Droop - 0.9f * o.Crook, 0.30f + 0.65f * Hash01(b.Seed + 32) + 0.2f * o.Droop));
                fx.LilyGlass(head, face, b.Long * px * o.Size, a * Saturate(t / 0.15f), Max(0f, o.Open), o.Wilt, o.Gone, o.Glow * 0.85f, turn * Tau, b.Seed, blight, r.Back);
                if (s.Leave <= 0f) Siphon(fx, b, age, head, near, px, a * (1f - 0.35f * r.Back), blight);
            }
        }
    }

    /// What is drawn out of a lily on the glass: threads and sparks that rise from its throat, wander, turn from green to violet and thin out into nothing; and then what is left of it, as ash.
    static void Siphon(FxBatch fx, in InfirmityEffect.Bloom b, float age, Vector2 head, float near, float px, float a, uint blight)
    {
        float x = age - b.Fades, scale = (0.55f + 0.45f * near) * px; if (x <= -0.1f) return;
        Vector2 Way(int q, float u) { float e = 1f - (1f - u) * (1f - u) * (0.55f + 0.45f * (1f - u)), h = HashRange(q, 190f, 380f) * scale; return head + new Vector2((Sin(u * HashRange(q + 1, 3.5f, 6.5f) + Hash01(q + 2) * Tau) - Sin(Hash01(q + 2) * Tau)) * (10f + 46f * u) * scale + HashRange(q + 3, -34f, 34f) * u * scale, -h * e); }
        float over = b.Dying * 0.85f; Span<Vector2> pts = stackalloc Vector2[12]; Span<float> half = stackalloc float[12]; Span<uint> col = stackalloc uint[12];
        for (int j = 0; j < 3; j++)
        {
            int q = b.Seed + 500 + j * 23; float u = (x - over * (j + 0.4f * Hash01(q + 9)) / 3f) / HashRange(q + 4, 1.5f, 2.2f); if (u <= 0f || u >= 1.25f) continue;
            for (int i = 0; i < 12; i++)
            {
                float v = Saturate(u - 0.42f * i / 11f), seen = Sin(PI * Saturate((i + 0.5f) / 12f)) * Smooth(Saturate(v / 0.10f)) * (1f - Smooth(Saturate((v - 0.35f) / 0.60f)));
                pts[i] = Way(q, v); half[i] = (0.25f + 0.45f * seen) * scale; col[i] = WithAlpha(LerpColor(Raw(206, 255, 140), blight, Smooth(Saturate((v - 0.35f) / 0.4f))), a * 0.34f * seen);
            }
            fx.Strand(FxStrip.Glow, pts, half, col, 13f * scale, 0.8f, q, minStepPx: 0.5f);
        }
        for (int j = 0; j < 16; j++)
        {
            int q = b.Seed + 600 + j * 17; float u = (x - over * (j + Hash01(q + 9)) / 16f) / HashRange(q + 4, 1.3f, 2.3f); if (u <= 0f || u >= 1f) continue;
            float r = HashRange(q + 5, 6f, 14f) * scale * (1f - 0.55f * u); fx.Sprite(FxSprite.Orb, Way(q, u), new(r, r), WithAlpha(LerpColor(Raw(214, 255, 150), blight, Smooth(Saturate((u - 0.4f) / 0.4f))), a * Appear(u, 0.10f, 0.45f) * (0.75f + 0.25f * Sin(age * 9f + j))), q);
        }
        for (int j = 0; j < 6; j++)
        {
            int q = b.Seed + 300 + j * 13; float y = x - 0.85f * b.Dying - (0.15f + 0.75f * Hash01(q)) * b.Falling; if (y <= 0f || y > 1.2f) continue;
            Vector2 p = head + new Vector2(HashRange(q + 1, -0.8f, 0.8f) * b.Long * px + Sin(y * 4f + j) * 9f * scale, HashRange(q + 2, -0.5f, 0.5f) * b.Long * px + 90f * scale * y * y); float r = HashRange(q + 3, 3f, 6.5f) * scale;
            fx.Sprite(FxSprite.Flake, p, new(r, r * 0.6f), Raw(56, 44, 58, a * (1f - Smooth(Saturate((y - 0.5f) / 0.7f)))), q, rotation: y * 4f + j);
        }
    }
}
