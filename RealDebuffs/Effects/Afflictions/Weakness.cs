namespace RealDebuffs.Effects;

public sealed class WeaknessEffect : AfflictionEffect
{
    public WeaknessEffect() : base(DebuffKind.Weakness, "Weakness", "The strength goes out of you: your colour drains, your breath comes hard, and the world sags with every heave.",
        DrawsFirst - 2, new Dictionary<string, float> { ["Weakness"] = 0.8f, ["Brink of Death"] = 1f }, ["weak", "weakness", "weakened", "exhausted", "fatigued"],
        "region.drained", vignette: 0xFF18161A, thickness: 0.26f, strength: 0.55f) { }
}

internal sealed class RegionDrained : AfflictionLook
{
    public override string Name => "region.drained";

    const float Period = 3.4f;

    /// Heaving breath: a quick pull in, a long let-go. 0 empty .. 1 full.
    static float Breath(float age)
    {
        float t = age % Period / Period;
        return t < 0.38f ? Smooth(t / 0.38f) : 1f - Smooth((t - 0.38f) / 0.62f);
    }

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Fatigue(fx, s, a);
        if (w.TryBodyRect(s.Size, 0.1f, out var lo, out var hi))
            fx.World(FxWorld.Pallor, a, lo, hi, 0.80f * Smooth(Saturate(age / 2f)), color: Rgb(s, 164, 172, 192), d3: new(0f, 0f, 0f, 0f), top: true);

        // ragged breath showing on each exhale
        Vector3 mouth = body[Joint.Head] + body.Forward * (0.12f * k) + new Vector3(0f, -0.045f * k, 0f);
        int breath = (int)(age / Period);
        for (int c = 0; c < 2; c++)
        {
            float since = age - ((breath - c) * Period + 0.38f * Period);
            if (since < 0f || breath - c < 0) continue;
            for (int i = 0; i < 9; i++)
            {
                float u = (since - i * 0.075f) / 1.5f;
                if (u <= 0f || u >= 1f) continue;
                int seed = s.Seed + (breath - c) * 131 + i * 17;
                float out_ = (1f - Exp(-u * 3.2f)) * (0.34f + 0.12f * Hash01(seed));
                Vector3 at = mouth + body.Forward * (out_ * k) + Scatter(seed + 1) * (0.07f * u * k) + new Vector3(0f, (-0.05f * u + 0.11f * u * u) * k, 0f);
                float r = (0.025f + 0.085f * u) * k;
                fx.Spark(FxSpark.Vapor, at, at, r, r, Raw(214, 224, 238, a * 0.50f * Appear(u, 0.1f, 0.35f)), 1f, seed, softness: 0.15f);
            }
        }
        // cold sweat
        for (int i = 0; i < 4; i++)
        {
            float u = Life(s, i, 1.7f + Hash01(i * 3), out int seed);
            float fall = Saturate((u - 0.5f) / 0.5f) * 0.8f;
            Vector3 from = body[Joint.Head] + Toward(body[Joint.Head], w.Eye) * (0.10f * k) + Scatter(seed) * (0.07f * k);
            Vector3 at = from + new Vector3(0f, -4.9f * fall * fall, 0f);
            if (at.Y < body.Root.Y) continue;
            fx.Spark(FxSpark.Strand, at + new Vector3(0f, 0.035f * Saturate(fall * 4f) * k, 0f), at, 0.002f * k, 0.008f * k, Raw(150, 176, 200, a * 0.85f * Saturate(u * 4f)), 1.6f, seed, minPx: 0.9f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        Fatigue(fx, s, a);
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        for (int i = 0; i < 30; i++)
        {
            float u = Life(s, i, 5f + 3f * Hash01(i * 13), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X + Sin(age * 0.5f + i) * 8f * px, Hash01(seed + 2) * size.Y * 0.8f + u * u * size.Y * 0.3f);
            float r = HashRange(seed + 3, 1.2f, 3.0f) * px;
            float clear = Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.20f) / 0.25f));
            fx.Sprite(FxSprite.Orb, at, new(r * 2f, r * 3.4f), Raw(188, 192, 200, a * 0.40f * clear * Appear(u)), seed);
        }
    }

    static void Fatigue(FxBatch fx, AfflictionState s, float a)
    {
        float age = s.Age, px = s.Px;
        float arrive = Smooth(Saturate(age / 1.6f));
        float breath = Breath(age);
        float move = s.Calm ? 0.35f : 1f;
        fx.Lens(FxLens.Grade, a * arrive, 0.62f, 0.25f + 0.55f * (1f - breath) * move, Rgb(s, 242, 245, 255),
                d3: new(0.9f, 0.34f, 0.34f + 0.20f * (1f - breath) * move, 0f),
                d4: new(0.22f, (6f + 20f * (1f - breath)) * px * move, 0.30f, 0f));
    }
}
