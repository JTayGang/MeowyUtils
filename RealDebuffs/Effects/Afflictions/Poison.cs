namespace RealDebuffs.Effects;

public sealed class PoisonEffect : AfflictionEffect
{
    public PoisonEffect() : base(DebuffKind.Poison, "Poison", "Viscous venom runs down the glass and bends the world behind it, your heartbeat swims, and your skin turns sickly.",
        4, new Dictionary<string, float> { ["Poison"] = 1f, ["Toxicosis"] = 1f }, ["poison", "poisoned", "venom", "envenomed", "toxic"],
        "region.venom") { }
}

internal sealed class RegionVenom : AfflictionLook
{
    public override string Name => "region.venom";

    /// A labouring heart: two thumps, then a gap.
    static float Heart(float age)
    {
        float t = age % 1.15f;
        return Exp(-Pow((t - 0.10f) / 0.07f, 2f)) + 0.65f * Exp(-Pow((t - 0.34f) / 0.08f, 2f));
    }

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Sickness(fx, s, a);

        // the colour of health leaves your skin
        if (w.TryBodyRect(s.Size, 0.1f, out var lo, out var hi))
            fx.World(FxWorld.Pallor, a, lo, hi, 0.62f * Smooth(Saturate(age / 2f)), color: Rgb(s, 160, 196, 96), d3: new(0.12f, 0f, 0f, 0f), top: true);

        // venom sweating off the fingertips, and a low foul vapour
        for (int i = 0; i < 6; i++)
        {
            float u = Life(s, i, 1.5f + 0.5f * Hash01(i * 13), out int seed);
            Vector3 hand = body[i % 2 == 0 ? Joint.HandL : Joint.HandR] + Scatter(seed) * (0.035f * k) + new Vector3(0f, -0.05f * k, 0f);
            float fall = Saturate((u - 0.35f) / 0.65f);
            float t = fall * 0.55f;
            Vector3 at = hand + new Vector3(0f, -4.9f * t * t, 0f);
            float r = 0.011f * k * Smooth(Saturate(u / 0.35f));
            if (at.Y < body.Root.Y) continue;
            fx.Spark(FxSpark.Strand, at + new Vector3(0f, 0.05f * fall * k, 0f), at, r * 0.35f, r, Rgb(s, 134, 168, 30, a), 1f, seed, minPx: 1f);
        }
        for (int i = 0; i < 14; i++)
        {
            float u = Life(s, 40 + i, 2.8f + Hash01(i * 7), out int seed);
            float ang = Hash01(seed + 1) * Tau + u * 1.4f, rad = (0.22f + 0.25f * Hash01(seed + 2)) * k;
            Vector3 at = body.Root + new Vector3(Cos(ang) * rad, (0.1f + 1.15f * u * Hash01(seed + 3)) * k, Sin(ang) * rad);
            float r = (0.11f + 0.14f * u) * k;
            fx.Spark(FxSpark.Vapor, at, at, r, r, Rgb(s, 134, 160, 56, a * 0.17f * Appear(u, 0.25f, 0.55f)), 1f, seed, softness: 0.3f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        Sickness(fx, s, a);
        float px = s.Px;
        Vector2 size = s.Size;
        for (int i = 0; i < 16; i++)
        {
            float u = Life(s, i, 3.2f + 2.6f * Hash01(i * 29), out int seed);
            float x = Hash01(seed + 1);
            x = x < 0.5f ? x * 0.50f : 1f - (1f - x) * 0.50f;
            Vector2 at = new(x * size.X + Sin(u * 11f + i) * 14f * px, size.Y + 20f * px - u * size.Y * HashRange(seed + 2, 0.35f, 0.80f));
            float r = HashRange(seed + 3, 3f, 11f) * px;
            fx.Sprite(FxSprite.Bokeh, at, new(r, r), Rgb(s, 160, 220, 70, a * 0.45f * Appear(u, 0.1f, 0.82f)), seed);
        }
    }

    static void Sickness(FxBatch fx, AfflictionState s, float a)
    {
        float age = s.Age, px = s.Px;
        float beat = Heart(age);
        float sway = s.Calm ? 0.35f : 1f;
        float arrive = Smooth(Saturate(age / 1.2f));
        // the edge of sight swims and turns bilious with each beat
        fx.Lens(FxLens.Grade, a * arrive, 0.34f, 0.35f + 0.55f * beat * sway, Rgb(s, 206, 255, 150),
                d3: new(0f, 0.12f, 0.34f + 0.22f * beat, (1.5f + 9f * beat * sway) * px), d4: new(0f, 7f * px * sway * (0.5f + 0.5f * Sin(age * 1.3f)), 0.42f, 1f));
        // the venom itself, green-gold, thick enough to stain what is seen through it
        Vector3 absorb = new(0.72f, 0.18f, 1.55f);
        fx.Lens(FxLens.Liquid, a, 0f, 0.97f, Rgb(s, 118, 150, 22), d3: new(age, s.Leave, (s.Seed & 255) * 0.173f, 0f), d4: new(absorb, 0f));
    }
}
