namespace RealDebuffs.Effects.Framework;

/// The bones of a shadow hand: five fingers of five points (the wrist's side of the palm, the knuckle, two joints, the tip), long and thin with pointed ends.
/// In whatever space it is given, yalms or pixels. The thumb is finger 0.
internal static class ShadowHand
{
    public const int Fingers = 5, Joints = 5, Points = Fingers * Joints;

    // in hand lengths: how far out along the palm and across it each knuckle is, how long the finger is, and how far it is splayed when open
    static readonly (float Out, float Across, float Long, float Splay)[] Bones =
        [(0.17f, 0.105f, 0.46f, 0.74f), (0.38f, 0.092f, 0.68f, 0.22f), (0.40f, 0.030f, 0.78f, 0.04f), (0.38f, -0.034f, 0.70f, -0.14f), (0.33f, -0.090f, 0.56f, -0.36f)];
    static readonly float[] Thick = [0.060f, 0.043f, 0.034f, 0.024f, 0.003f];

    /// How thick each joint is, in hand lengths.
    public static float Radius(int joint, int finger) => Thick[joint] * (finger == 0 ? 1.08f : finger == 4 ? 0.86f : 1f);

    /// Held open or half closed in the air. along: the way the arm runs on into it; thumb: across the palm toward the thumb; both of length one and square to each other.
    /// spread 0..1 how far the fingers are fanned, curl 0..1 how far they are bent to `palm`; restless: how much each moves by itself.
    public static void Open(Span<Vector3> at, Vector3 wrist, Vector3 along, Vector3 thumb, Vector3 palm, float size, float spread, float curl, float restless, float time, int seed)
    {
        for (int f = 0; f < Fingers; f++)
        {
            var b = Bones[f];
            float own = Hash01(seed + f * 31), way = b.Splay * Lerp(0.35f, 1.25f, spread) + 0.07f * (own - 0.5f) + 0.05f * restless * Sin(time * (1.3f + own) + own * Tau);
            Vector3 dir = along * Cos(way) + thumb * Sin(way), p = wrist + along * (b.Out * size) + thumb * (b.Across * size);
            // they do not move together: one after the other, as fingers drum
            float bend = curl * 1.15f + 0.10f + 0.16f * restless * Sin(time * (1.9f + 0.4f * own) - f * 0.75f + seed % 7), turned = f == 0 ? 0.55f : 1f;
            at[f * Joints] = wrist + thumb * (b.Across * 0.16f * size); at[f * Joints + 1] = p;
            float a = bend * 0.45f * turned;
            for (int j = 2; j < Joints; j++)
            {
                p += (dir * Cos(a) + palm * Sin(a)) * (b.Long * size * (j == 2 ? 0.42f : j == 3 ? 0.31f : 0.27f));
                at[f * Joints + j] = p; a += bend * (0.75f + 0.25f * own) * turned;
            }
        }
    }

    /// Closed round a limb: c a point on its axis, axis the way it runs, away from it to where the arm comes from, girth its radius.
    public static void Grip(Span<Vector3> at, Vector3 c, Vector3 axis, Vector3 away, float girth, float size, float squeeze, int seed)
    {
        Vector3 side = Vector3.Cross(axis, away), wrist = Wrist(c, away, girth, size);
        float r = girth + 0.036f * size;
        for (int f = 0; f < Fingers; f++)
        {
            float own = Hash01(seed + f * 31) - 0.5f, off = (f == 0 ? 0.05f : 0.20f - 0.115f * (f - 1)) * size, turn = f == 0 ? -1f : 1f, reach = Bones[f].Long * size / Max(r, 1e-4f);
            at[f * Joints] = wrist + axis * (off * 0.35f) + side * (0.02f * size * turn);
            float a0 = (f == 0 ? 0.62f : 0.70f) + 0.08f * own, span = Min(reach * (0.92f + 0.05f * squeeze), f == 0 ? 2.3f : 3.7f);
            for (int j = 1; j < Joints; j++)
            {
                float u = j == 1 ? 0f : j == 2 ? 0.42f : j == 3 ? 0.73f : 1f, a = (a0 + span * u) * turn;
                // knuckles stand off the limb and the tips dig in
                float lift = r + (j == 1 ? 0.075f : j == 2 ? 0.030f : 0f) * size;
                at[f * Joints + j] = c + axis * (off * (1f + 0.10f * u) + 0.03f * own * size * u) + (away * Cos(a) + side * Sin(a)) * lift;
            }
        }
    }

    /// Where the arm ends that has hold of a limb so.
    public static Vector3 Wrist(Vector3 c, Vector3 away, float girth, float size) => c + away * (girth + 0.30f * size);

    /// The order to draw the fingers in, the farthest first.
    public static void Sort(Span<int> order, ReadOnlySpan<Vector4> at)
    {
        Span<float> far = stackalloc float[Fingers];
        for (int f = 0; f < Fingers; f++) { order[f] = f; far[f] = at[f * Joints + 2].W + at[f * Joints + 3].W; }
        for (int i = 1; i < Fingers; i++) for (int j = i; j > 0 && far[order[j]] > far[order[j - 1]]; j--) (order[j], order[j - 1]) = (order[j - 1], order[j]);
    }

    /// How thick an arm is at u (0 where it begins, 1 at the wrist), in hand lengths: thin and long, a little fuller below the elbow.
    public static float Arm(float u) => Lerp(0.140f, 0.066f, Smooth(Saturate(u * 1.05f))) + 0.020f * Exp(-(u - 0.74f) * (u - 0.74f) * 60f);

    /// Projects an arm and its hand and adds them to the frame. line: from the root to the wrist, world.
    public static void Draw(FxBatch fx, ReadOnlySpan<Vector3> line, ReadOnlySpan<Vector3> hand, float size, float alpha, uint tint, bool tinted, int seed, float eyeOpen = 0f, int eyeStyle = 0)
    {
        if (fx.View is not { } view) return;
        for (int i = 2; i < line.Length; i += 2) fx.CastRod(line[i - 2], Arm((i - 2) / (line.Length - 1f)) * size, line[i], Arm(i / (line.Length - 1f)) * size, alpha);
        fx.CastRod(line[^1], Arm(1f) * size, hand[2 * Joints + 1], 0.13f * size, alpha, hand[Joints + 1] - hand[4 * Joints + 1], 0.35f);      // the palm
        for (int i = 0; i < Points; i++) if (i % Joints > 1) fx.CastRod(hand[i - 1], Radius(i % Joints - 1, i / Joints) * size, hand[i], Radius(i % Joints, i / Joints) * size, alpha);
        Span<Vector4> arm = stackalloc Vector4[line.Length], raw = stackalloc Vector4[Points], fingers = stackalloc Vector4[Points];
        Vector2 screen = fx.Screen; int n = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (!view.TryProject(line[i], screen, out var px, out float w) || w < 0.35f) { if (n > 1) return; n = 0; continue; }      // what is behind the lens is cut off
            arm[n++] = new(px.X, px.Y, Arm(i / (line.Length - 1f)) * size * view.PixelsAt(w, screen), w);
        }
        if (n < 2) return;
        float unit = 0f;
        for (int i = 0; i < Points; i++)
        {
            if (!view.TryProject(hand[i], screen, out var px, out float w) || w < 0.35f) return;
            float k = view.PixelsAt(w, screen); unit = Max(unit, size * k);
            raw[i] = new(px.X, px.Y, Radius(i % Joints, i / Joints) * size * k, w);
        }
        alpha *= Smooth(Saturate((arm[n - 1].W - 0.45f) / 0.7f));       // it would fill the picture
        Span<int> order = stackalloc int[Fingers]; Sort(order, raw);
        for (int f = 0; f < Fingers; f++) raw.Slice(order[f] * Joints, Joints).CopyTo(fingers[(f * Joints)..]);
        Vector4 eye = default, look = default;
        if (eyeOpen > 0.02f)
        {
            // in the palm, and only while that is turned enough this way to hold one
            Vector2 a = new(raw[10].X, raw[10].Y), b = new(raw[11].X, raw[11].Y), i1 = new(raw[6].X, raw[6].Y), p4 = new(raw[21].X, raw[21].Y); float wide = Vector2.Distance(i1, p4), tall = Vector2.Distance(a, b);
            eye = new((a + b) * 0.5f + (b - a) * 0.12f, unit * 0.105f * Saturate(wide / (unit * 0.17f)), eyeOpen * Saturate(tall / (unit * 0.26f) - 0.35f));
            look = new(0.4f * Sin(seed * 1.7f), 0.1f, Atan2(p4.Y - i1.Y, p4.X - i1.X), eyeStyle);
        }
        fx.ShadeHand(arm[..n], fingers, unit, size * 0.05f, alpha, tint, tinted, seed, eye, look);
    }
}
