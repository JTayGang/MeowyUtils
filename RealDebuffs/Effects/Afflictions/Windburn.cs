namespace RealDebuffs.Effects;

public sealed class WindburnEffect : AfflictionEffect
{
    public WindburnEffect() : base(DebuffKind.Windburn, "Windburn", "A dry, scouring gale crosses the world: sand snakes along the ground, grit streams past you, and your face is rubbed raw.",
        DrawsFirst, Status("Windburn"), ["windburn", "windburnt", "gale"], "region.wind-scour") { }

    internal sealed class Memory : AfflictionState
    {
        public Vector3 Wind;
        public bool Set;
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) m.Set = false;
        if (m.Set || s.World is not { HasCamera: true } w) return;
        // the wind is fixed in the world, chosen to start out crossing the view
        float side = (f.Seed & 1) == 0 ? 1f : -1f;
        Vector3 d = w.Right * side - new Vector3(w.Forward.X, 0f, w.Forward.Z) * 0.35f;
        d.Y = 0f;
        m.Wind = d.LengthSquared() > 1e-4f ? Vector3.Normalize(d) : Vector3.UnitX;
        m.Set = true;
    }
}

internal sealed class RegionWindScour : AfflictionLook
{
    public override string Name => "region.wind-scour";
    private protected override bool Weather => true;

    static float Gust(AfflictionState s)
        => s.Calm ? 0.55f : Saturate(0.55f + 0.34f * Sin(s.Age * 1.7f) * Sin(s.Age * 0.63f + 1f) + 0.20f * Sin(s.Age * 4.1f) * Sin(s.Age * 0.91f));

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        float gust = Gust(s), arrive = Smooth(Saturate(age / 0.9f));
        Vector3 wind = s is WindburnEffect.Memory { Set: true } m ? m.Wind : w.Right;
        fx.World(FxWorld.Dust, a, Vector2.Zero, s.Size, color: Rgb(s, 196, 162, 112),
                 d3: new(wind.X, wind.Z, gust, arrive), d4: new(arrive * (s.Calm ? 0.55f : 1f), arrive, 0f, 0f));

        // grit and torn scraps going by at every distance
        Vector3 across = new(-wind.Z, 0f, wind.X);
        for (int i = 0; i < 36; i++)
        {
            float u = Life(s, i, 0.85f + 0.7f * Hash01(i * 59), out int seed);
            Vector3 mid = body.Root + across * ((Hash01(seed + 1) - 0.5f) * 3.4f) + new Vector3(0f, (0.05f + 2.1f * Pow(Hash01(seed + 2), 1.6f)) * k, 0f);
            Vector3 At(float x) => mid + wind * ((x - 0.5f) * 7f) + new Vector3(0f, Sin(x * 17f + seed % 7) * 0.07f, 0f) + across * (Sin(x * 11f + seed % 5) * 0.09f);
            float fade = a * arrive * (0.35f + 0.65f * gust) * Appear(u, 0.15f, 0.8f);
            float r = (0.005f + 0.010f * Hash01(seed + 3)) * k;
            fx.Spark(FxSpark.Strand, At(u - 0.018f), At(u), r * 0.35f, r, Rgb(s, 150, 116, 74, fade * 0.9f), 0.15f, seed, minPx: 0.8f);
        }
        // dust tearing off your windward side
        for (int i = 0; i < (s.FirstPerson ? 0 : 16); i++)
        {
            float u = Life(s, 200 + i, 0.8f + 0.5f * Hash01(i * 67), out int seed);
            Joint j = (i % 6) switch { 0 => Joint.ShoulderL, 1 => Joint.ShoulderR, 2 => Joint.Head, 3 => Joint.Chest, 4 => Joint.ElbowL, _ => Joint.KneeR };
            Vector3 from = body[j] + wind * (0.07f * k) + Scatter(seed) * (0.09f * k);
            Vector3 at = from + wind * (u * u * 1.3f * k + u * 0.15f) + new Vector3(0f, (0.09f * u + 0.04f * Sin(u * 9f + i)) * k, 0f);
            float r = (0.035f + 0.11f * u) * k;
            fx.Spark(FxSpark.Vapor, at, at, r, r, Rgb(s, 204, 176, 132, a * arrive * (0.25f + 0.35f * gust) * Appear(u, 0.15f, 0.4f)), 1f, seed, softness: 0.12f);
        }

        Vector2 screenWind = new(Vector3.Dot(wind, w.Right), -Vector3.Dot(wind, w.Up));
        Scour(fx, s, a, gust, screenWind);
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float gust = Gust(s);
        Scour(fx, s, a, gust, new(1f, 0.08f));
        Span<Vector2> pts = stackalloc Vector2[14];
        for (int i = 0; i < 70; i++)
        {
            float u = Life(s, i, 0.60f + 0.55f * Hash01(i * 59), out int seed);
            float y = Hash01(seed + 1), fromMiddle = Abs(y - 0.5f) * 2f, depth = Hash01(seed + 2);
            float len = (110f + 260f * depth) * px;
            float head = -0.1f * size.X + u * (size.X * 1.2f + len);
            for (int j = 0; j < pts.Length; j++)
            {
                float x = head - len * (1f - j / (float)(pts.Length - 1));
                pts[j] = new(x, y * size.Y + Sin(x / (230f * px) + seed) * 24f * px + x * 0.045f);
            }
            float k = a * gust * Appear(u, 0.15f, 0.75f) * (0.28f + 0.72f * fromMiddle);
            Line(fx, FxStrip.Glow, pts, 0.2f * px, 7f, Rgb(s, 224, 196, 150, k * (0.18f + 0.30f * depth)), 4f * px, 0.9f, seed);
        }
    }

    static void Scour(FxBatch fx, AfflictionState s, float a, float gust, Vector2 screenWind)
    {
        float arrive = Smooth(Saturate(s.Age / 0.9f));
        fx.Lens(FxLens.Flush, a * arrive, gust, s.Calm ? 0.3f : 0.9f, Rgb(s, 156, 58, 34), d3: new(screenWind.X, screenWind.Y, (s.Seed & 63) * 0.13f, 0f));
    }
}
