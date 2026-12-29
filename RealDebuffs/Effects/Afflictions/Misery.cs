namespace RealDebuffs.Effects;

public sealed class MiseryEffect : AfflictionEffect
{
    public MiseryEffect() : base(DebuffKind.Misery, "Misery", "Your own weather: cold rain falls through the world, the ground turns slick and ripples, the light goes slate, and drops run down your sight.",
        DrawsFirst, Status("Misery"), ["misery", "miserable", "despair", "sorrow"], "region.cold-rain", vignette: 0xFF241810, thickness: 0.28f, strength: 0.55f) { }
}

internal sealed class RegionColdRain : AfflictionLook
{
    public override string Name => "region.cold-rain";
    private protected override bool Weather => true;

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        float arrive = Smooth(Saturate(age / 1.4f)), soaked = Smooth(Saturate(age / 4f));
        Vector2 wind = new(1.5f + 0.5f * Sin(age * 0.37f), 0.7f);
        fx.World(FxWorld.Rain, a, Vector2.Zero, s.Size, color: Rgb(s, 255, 255, 255),
                 d3: new(wind.X, wind.Y, 0f, arrive), d4: new(arrive, soaked, 8.6f, 0f));

        // drops bursting on your head and shoulders
        for (int i = 0; i < (s.FirstPerson ? 0 : 26); i++)
        {
            float u = Life(s, i, 0.34f + 0.2f * Hash01(i * 19), out int seed);
            Vector3 root = body[(i % 4) switch { 0 => Joint.Head, 1 => Joint.ShoulderL, 2 => Joint.ShoulderR, _ => Joint.Chest }];
            Vector3 top = root + new Vector3((Hash01(seed) - 0.5f) * 0.16f * k, (i % 4 == 0 ? 0.11f : 0.07f) * k, (Hash01(seed + 1) - 0.5f) * 0.16f * k);
            Vector3 v = Scatter(seed + 2) * 0.55f; v.Y = Abs(v.Y) * 0.8f + 0.3f;
            float t = u * 0.16f;
            Vector3 p = top + (v * t + new Vector3(0f, -4.9f * t * t, 0f)) * k;
            fx.Spark(FxSpark.Mote, p, p, 0.0055f * k, 0.0055f * k, Raw(196, 214, 236, a * soaked * (1f - u) * 0.9f), 1.0f, seed, glow: 1.6f, minPx: 0.8f);
        }
        Glass(fx, s, a, 0.70f);
    }

    static void Glass(FxBatch fx, AfflictionState s, float a, float amount) =>
        fx.Lens(FxLens.Liquid, a, 1f, amount, Raw(150, 172, 200), d3: new(s.Age + 1.5f, s.Leave, (s.Seed & 255) * 0.311f, 0f), d4: new(new Vector3(0.10f, 0.07f, 0.04f), 0f));

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float arrive = Smooth(Saturate(age / 1.5f));
        fx.Drain(a, 0.55f * arrive, 0.2f);
        fx.Full(FxScreen.Wash, Rgb(s, 28, 36, 48), a * 0.26f * arrive);
        Vector2 fall = new(-0.14f, 0.99f);
        for (int i = 0; i < 240; i++)
        {
            float u = Life(s, i, 0.55f + 0.30f * Hash01(i * 41), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X * 1.15f, -60f * px + u * (size.Y + 120f * px));
            at.X -= u * size.Y * 0.14f;
            float depth = Hash01(seed + 2);
            float clear = 0.30f + 0.70f * Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.14f) / 0.32f));
            float len = (26f + 52f * depth) * px;
            uint col = Rgb(s, 200, 220, 240, a * arrive * (0.10f + 0.30f * depth) * clear);
            fx.Segment(FxStrip.Glow, at - fall * len, at, 0.3f * px, (0.5f + 0.8f * depth) * px, col & 0x00FFFFFFu, col, 1.4f * px, 0.9f, seed);
        }
        Glass(fx, s, a, 0.9f);
    }
}
