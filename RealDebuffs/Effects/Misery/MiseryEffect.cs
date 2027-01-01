namespace RealDebuffs.Effects;

/// The storm: when lightning last lit the clouds, and from which way.
internal sealed class MiseryState : AfflictionState
{
    public int Strike = -1;
    public Vector2 From = Vector2.UnitY;
    /// Which way the bolt of this one runs; 0 when only the clouds light up.
    public float Bolt;
}

public sealed class MiseryEffect : AfflictionEffect
{
    public override string? HardcoreNote => "The rain soaks your character with the game's own wet look. Only you see it.";

    public MiseryEffect() : base(DebuffKind.Misery, "Misery", "Your own weather: cold rain falls through the world, the ground turns slick and ripples, the light goes slate, lightning glows far off, and drops run down your sight.",
        PaintOrder.Misery, "Misery", ["misery", "miserable", "despair", "sorrow"], "region.cold-rain", vignette: 0xFF241810, thickness: 0.28f, strength: 0.55f) { }

    private protected override bool Soaks => true;
    private protected override AfflictionState CreateState() => new MiseryState();

    const float Every = 21f;     // one in each stretch this long, at no regular time

    /// Lightning far away: a soft swell, and mostly a weaker one on its heels. The scene's limiter has the last word on how bright (FlashLimiter).
    private protected override float FlashAt(AfflictionState state)
    {
        var s = (MiseryState)state;
        int n = (int)(s.Age / Every), seed = unchecked(s.Seed + n * 7753);
        float t = s.Age - n * Every - (n == 0 ? 4f + 4f * Hash01(seed) : 2f + 16f * Hash01(seed));
        if (t is < 0f or > 2.5f) return 0f;
        if (s.Strike != n)
        {
            // mostly somewhere ahead, where it is seen
            s.Strike = n;
            var ahead = s.World is { HasCamera: true } w ? w.Forward : Vector3.UnitZ;
            float a = Atan2(ahead.Z, ahead.X) + (Hash01(seed + 1) - 0.5f) * 2.2f;
            s.From = new(Cos(a), Sin(a));
            s.Bolt = Hash01(seed + 2) < 0.45f ? 0.05f + 0.9f * Hash01(seed + 3) : 0f;
        }
        float again = Hash01(seed + 4) < 0.7f ? 0.35f + 0.3f * Hash01(seed + 5) : 0f;
        return 0.085f * (0.65f + 0.35f * Hash01(seed + 6)) * (Swell(t) + again * Swell(t - 0.45f - 0.25f * Hash01(seed + 7))) * (1f - s.Leave);

        static float Swell(float t) => t <= 0f ? 0f : Smooth(Saturate(t / 0.12f)) * Exp(-Max(t - 0.12f, 0f) / 0.24f);
    }
}

internal sealed class RegionColdRain : AfflictionLook
{
    public override string Name => "region.cold-rain";
    private protected override bool Weather => true;

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        float arrive = Smooth(Saturate(age / 1.4f)), soaked = Smooth(Saturate(age / 4f));
        // the wind sways; what it has carried a drop so far is its sum, so that a drop always moves the way it is drawn
        Vector2 wind = new(1.5f + 0.5f * Sin(age * 0.37f), 0.7f), carried = new(1.5f * age + 0.5f / 0.37f * (1f - Cos(age * 0.37f)), 0.7f * age);
        var storm = (MiseryState)s;
        fx.World(FxWorld.Rain, a, Vector2.Zero, s.Size, color: Rgb(s, 255, 255, 255),
                 d3: new(0f, 0f, 0f, arrive), d4: new(0f, soaked, 0f, 0f), d5: new(storm.From, s.Flash, storm.Bolt));
        fx.Downpour(a, arrive, wind, carried, 8.6f, age, s.Flash, Rgb(s, 255, 255, 255), s.Seed);

        // drops breaking on your head, shoulders and arms: each throws off two or three hairs of water that arc away and are gone
        for (int i = 0; i < (s.FirstPerson ? 0 : 23); i++)
        {
            float seconds = 0.40f + 0.35f * Hash01(i * 19), t = Life(s, i, seconds, out int seed) * seconds;
            const float Flight = 0.16f;
            if (t >= Flight) continue;
            Vector3 n = Scatter(seed); n.Y = 0.55f + 0.45f * Abs(n.Y); n = Vector3.Normalize(n);
            bool left = (i & 1) == 0;
            Vector3 hit = i % 3 == 0
                ? body[Joint.Head] + new Vector3(0f, 0.05f * k, 0f) + n * (0.135f * k)
                : Vector3.Lerp(body[left ? Joint.ShoulderL : Joint.ShoulderR], body[left ? Joint.ElbowL : Joint.ElbowR], 0.6f * Hash01(seed + 3)) + n * (0.075f * k);
            for (int j = 0; j < (Hash01(seed + 4) < 0.4f ? 3 : 2); j++)
            {
                Vector3 way = n * (0.9f + 0.7f * Hash01(seed + 11 + j)) + Scatter(seed + 21 + j * 5) * 0.65f + new Vector3(wind.X, 0f, wind.Y) * 0.12f;
                Vector3 At(float at) => hit + (way * at + new Vector3(0f, -4.9f * at * at, 0f)) * k;
                float gone = t / Flight;
                fx.Spark(FxSpark.Spatter, At(Max(0f, t - 0.042f)), At(t), 0.0005f * k, 0.0010f * k, Raw(188, 204, 224, a * soaked * (1f - gone * gone) * 0.75f), 0.9f, seed + j, minPx: 0.6f, softness: 0.12f);
            }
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
        if (s.Flash > 0f) fx.Full(FxScreen.Wash, Raw(206, 222, 255), s.Flash);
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
