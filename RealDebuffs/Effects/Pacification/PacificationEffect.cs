namespace RealDebuffs.Effects;

public sealed class PacificationEffect : AfflictionEffect
{
    public PacificationEffect() : base(DebuffKind.Pacification, "Pacification", "Ribbons of pale silk wind themselves about your forearms and draw tight, and a paper seal hangs from your weapon wrist.",
        PaintOrder.Pacification, "Pacification", ["pacified", "pacification", "calmed"], "region.binding-calm", vignette: 0xFFE0C8D0, thickness: 0.14f, strength: 0.30f) { }
}

internal sealed class RegionBindingCalm : AfflictionLook
{
    public override string Name => "region.binding-calm";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Calm(fx, s, a);
        float wound = Smooth(Saturate(age / 1.0f)) * (1f - Saturate(s.Leave * 1.2f));
        // drawn tight with a small overshoot, then a gentle re-cinch now and again
        float t = age - 0.85f;
        float cinch = t <= 0f ? 0f : 1f - Exp(-t * 6f) * Cos(t * 15f);
        float squeeze = age > 3f ? Exp(-Pow((age % 3.6f - 0.5f) / 0.16f, 2f)) : 0f;
        cinch = Saturate(cinch) + 0.14f * squeeze;
        uint silk = Rgb(s, 232, 188, 214);

        for (int side = 0; side < 2; side++)
        {
            Vector3 elbow = body[side == 0 ? Joint.ElbowL : Joint.ElbowR], hand = body[side == 0 ? Joint.HandL : Joint.HandR];
            if (w.TrySphereRect(Vector3.Lerp(elbow, hand, 0.66f), 0.28f * k, s.Size, out var lo, out var hi))
                fx.World(FxWorld.Bands, a, lo, hi, color: silk, d3: new(elbow, 0.052f * body.Girth), d4: new(hand, cinch), d5: new(wound, side * 0.37f, 0.30f * cinch, 0f), top: true);

            // the fight being drawn out of the hand, up into the silk
            for (int i = 0; i < 8; i++)
            {
                float u = Life(s, side * 20 + i, 1.5f + 0.6f * Hash01(i * 11), out int seed);
                Vector3 from = hand + Scatter(seed) * (0.20f * k);
                Vector3 to = Vector3.Lerp(hand, elbow, 0.25f + 0.4f * Hash01(seed + 5));
                Vector3 At(float x) => Vector3.Lerp(from, to, x * x) + new Vector3(0f, 0.07f * Sin(x * PI) * k, 0f);
                float fade = a * wound * Appear(u, 0.2f, 0.7f);
                fx.Spark(FxSpark.Mote, At(Max(0f, u - 0.10f)), At(u), 0.001f * k, 0.008f * k, Rgb(s, 255, 214, 236, fade * 0.85f), 0.9f, seed, glow: 2.5f);
            }
        }

        // the seal, swinging from the right wrist
        float hung = Smooth(Saturate((age - 0.9f) / 0.5f)) * (1f - Saturate(s.Leave * 1.5f));
        if (hung <= 0f) return;
        Vector3 wrist = body[Joint.HandR] + Toward(body[Joint.HandR], w.Eye) * (0.075f * k);
        float swing = Sin(age * 2.6f) * 0.16f * Exp(-Max(0f, age - 1.2f) * 0.35f) + Sin(age * 1.4f) * 0.07f;
        Vector3 down = Vector3.Normalize(-Vector3.UnitY + w.Right * swing);
        Vector3 top = wrist + down * (0.075f * k);
        float len = 0.27f * k, half = 0.058f * k;
        fx.Spark(FxSpark.Strand, wrist, top + down * (0.01f * k), 0.0035f * k, 0.0035f * k, Raw(150, 36, 30, a * hung), 0.5f, 3, minPx: 0.8f);
        if (w.TrySphereRect(top + down * (len * 0.5f), len * 0.75f, s.Size, out var tlo, out var thi))
            fx.World(FxWorld.Tag, a * hung, tlo, thi, color: Rgb(s, 120, 60, 90), d3: new(top, half), d4: new(down, len), d5: new(1.7f, 0f, 0f, 0f), top: true);
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        Calm(fx, s, a);
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        // the same silk, drawn across the lower corners
        float drawn = Smooth(Saturate(age / 1.1f)) * (1f - s.Leave);
        float tight = Smooth(Saturate((age - 0.9f) / 0.8f));
        Span<Vector2> pts = stackalloc Vector2[24];
        for (int i = 0; i < 4; i++)
        {
            if (drawn < 0.02f) break;
            bool left = (i & 1) == 0;
            float reach = s.Short * (0.24f + 0.12f * (i >> 1));
            Vector2 p0 = new(left ? -10f : size.X + 10f, size.Y - reach), p1 = new(left ? reach * 1.35f : size.X - reach * 1.35f, size.Y + 10f);
            Vector2 along = Vector2.Normalize(p1 - p0), slack = new(-along.Y, along.X);
            if (slack.Y < 0f) slack = -slack;
            float sag = (1f - tight) * 52f * px + 16f * px + Sin(age * 1.6f + i) * 4f * px;
            for (int j = 0; j < pts.Length; j++)
            {
                float u = j / (float)(pts.Length - 1) * drawn;
                pts[j] = Vector2.Lerp(p0, p1, u) + slack * (Sin(u * PI) * sag);
            }
            Line(fx, FxStrip.Shade, pts, 7f * px, 1f, Raw(32, 24, 32, a * 0.45f), 7f * px, 1f, s.Seed + i);
            Line(fx, FxStrip.Glow, pts, 4.0f * px, 1f, Rgb(s, 236, 200, 224, a * 0.85f), 7f * px, 0.8f, s.Seed + i + 1);
        }
    }

    static void Calm(FxBatch fx, AfflictionState s, float a)
    {
        float arrive = Smooth(Saturate(s.Age / 1.4f));
        // a pearly hush at the edges: the heat goes out of the colours
        fx.Lens(FxLens.Grade, a * arrive, 0.42f, 0.22f, Raw(246, 236, 255), d3: new(0f, 0.30f, 0f, 0f), d4: new(0.34f, 0f, 0.46f, 1f));
    }
}
