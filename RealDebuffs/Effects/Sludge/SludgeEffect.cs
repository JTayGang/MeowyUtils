namespace RealDebuffs.Effects;

public sealed class SludgeEffect : AfflictionEffect
{
    internal const int Prints = 6;

    public SludgeEffect() : base(DebuffKind.Sludge, "Sludge", "A pool of black mire wells up under your feet, climbs your boots, strings after you and leaves its prints, with gobs of it on your sight.",
        PaintOrder.Sludge, "Sludge", ["sludge", "muck", "mire"], "region.tar-mire", vignette: 0xFF081014, thickness: 0.22f, strength: 0.45f) { }

    internal sealed class Memory : AfflictionState
    {
        public Vector3 Pool, Last;
        public readonly Vector3[] Print = new Vector3[Prints];
        public readonly float[] PrintAt = new float[Prints];
        public int Count;
        public bool Placed;
        public float Speed;
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { m.Placed = false; m.Count = 0; m.Speed = 0f; }
        if (s.World?.Body is not { } body) return;
        if (!m.Placed || Vector3.DistanceSquared(m.Pool, body.Root) > 36f) { m.Pool = m.Last = body.Root; m.Placed = true; return; }
        float dt = Max(f.Dt, 1e-3f);
        float speed = Vector3.Distance(body.Root, m.Pool) / 0.35f;
        m.Speed += (speed - m.Speed) * Saturate(dt * 8f);
        // the pool drags after you; what you step out of stays behind
        m.Pool = Vector3.Lerp(m.Pool, body.Root, Saturate(dt * 5f));
        if (Vector3.Distance(body.Root, m.Last) > 0.62f * body.Scale)
        {
            int i = m.Count++ % Prints;
            m.Print[i] = m.Last; m.PrintAt[i] = f.Age; m.Last = body.Root;
        }
    }
}

internal sealed class RegionTarMire : AfflictionLook
{
    public override string Name => "region.tar-mire";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        var m = s as SludgeEffect.Memory;
        uint tar = Rgb(s, 30, 27, 22);
        float well = Smooth(Saturate(age / 3.2f)) * (1f - 0.55f * s.Leave);
        float run = m != null ? Saturate(m.Speed / 3f) : 0f;
        float seed = (s.Seed & 255) * 0.0713f;

        if (m != null)
            for (int i = 0; i < Math.Min(m.Count, SludgeEffect.Prints); i++)
            {
                float old = age - m.PrintAt[i];
                float fade = 1f - Smooth(Saturate((old - 4f) / 3f));
                if (fade <= 0f) continue;
                float radius = (0.24f + 0.10f * Hash01(i * 7 + s.Seed)) * k * (0.8f + 0.2f * Smooth(Saturate(old)));
                if (GroundRect(w, m.Print[i], radius * 1.5f, 0.1f, s.Size, out var plo, out var phi))
                    fx.World(FxWorld.Tar, a * fade, plo, phi, 0f, 1f, tar, d3: new(m.Print[i], radius), d4: new(0f, seed + i * 3.1f, 0.4f, 0f));
            }

        Vector3 pool = m is { Placed: true } ? m.Pool : body.Root;
        float main = (0.18f + 0.66f * well) * k * (1f - 0.38f * run);
        float climb = (0.10f + 0.20f * Smooth(Saturate((age - 0.6f) / 5f))) * body.Height * 0.62f * (1f - s.Leave);
        bool any = GroundRect(w, pool, main * 1.55f, 0.15f, s.Size, out var lo, out var hi);
        if (w.TryBodyRect(s.Size, 0.05f, out var blo, out var bhi)) { lo = any ? Vector2.Min(lo, blo) : blo; hi = any ? Vector2.Max(hi, bhi) : bhi; any = true; }
        if (any)
            fx.World(FxWorld.Tar, a, lo, hi, 0f, 1f, tar, d3: new(pool, main), d4: new(climb, seed, 1f, 1f));

        // ropes of it from boots and fingertips
        for (int i = 0; i < 6; i++)
        {
            bool leg = i < 4;
            Vector3 from = body[leg ? ((i & 1) == 0 ? Joint.FootL : Joint.FootR) : ((i & 1) == 0 ? Joint.HandL : Joint.HandR)];
            from += Scatter(s.Seed + i * 41) * (0.05f * k);
            if (leg) from.Y += (0.07f + 0.08f * Hash01(i * 3)) * k;
            float u = Life(s, i, 2.2f + 1.3f * Hash01(i * 23), out int ls);
            Vector3 foot = new(pool.X + (from.X - pool.X) * 1.4f + Scatter(ls).X * 0.12f * k, body.Root.Y + 0.008f, pool.Z + (from.Z - pool.Z) * 1.4f + Scatter(ls).Z * 0.12f * k);
            if (leg)
            {
                // a sagging strand that thins until it parts
                float thin = 1f - Smooth(Saturate((u - 0.55f) / 0.4f));
                if (thin <= 0.02f) continue;
                Vector3 mid = Vector3.Lerp(from, foot, 0.5f) + new Vector3(0f, -0.06f * u * k, 0f);
                const int N = 9;
                for (int j = 0; j < N; j++)
                {
                    Vector3 At(float x) => Vector3.Lerp(Vector3.Lerp(from, mid, x), Vector3.Lerp(mid, foot, x), x);
                    float R(float x) => (0.004f + 0.020f * Pow(Abs(x - 0.5f) * 2f, 2.2f)) * thin * k;
                    fx.Spark(FxSpark.Strand, At(j / (float)N), At((j + 1) / (float)N), R(j / (float)N), R((j + 1) / (float)N), Rgb(s, 22, 20, 17, a), 0.9f, ls, minPx: 0.7f);
                }
            }
            else
            {
                float fall = Saturate((u - 0.5f) / 0.5f) * 0.65f;
                Vector3 at = from + new Vector3(0f, -0.05f * k - 4.9f * fall * fall, 0f);
                if (at.Y < body.Root.Y) continue;
                float r = 0.021f * k * Smooth(Saturate(u * 2.5f));
                fx.Spark(FxSpark.Strand, at + new Vector3(0f, (0.03f + 0.10f * fall) * k, 0f), at, r * 0.3f, r, Rgb(s, 22, 20, 17, a), 1f, ls, minPx: 0.8f);
            }
        }

        // drops thrown by bursting bubbles, and the reek off the top of it
        for (int i = 0; i < 9; i++)
        {
            float u = Life(s, 100 + i, 1.4f + Hash01(i * 17), out int bs);
            if (u > 0.4f) continue;
            float t = u * 0.9f, ang = Hash01(bs) * Tau, rad = main * 0.8f * Sqrt(Hash01(bs + 1));
            Vector3 v = new((Hash01(bs + 2) - 0.5f) * 0.5f, 0.9f + 0.9f * Hash01(bs + 3), (Hash01(bs + 4) - 0.5f) * 0.5f);
            Vector3 p = pool + new Vector3(Cos(ang) * rad, 0.02f, Sin(ang) * rad) + v * t + new Vector3(0f, -4.9f * t * t, 0f);
            if (p.Y < body.Root.Y) continue;
            fx.Spark(FxSpark.Strand, p, p, 0.012f * k, 0.012f * k, Rgb(s, 26, 23, 18, a * well), 1.2f, bs, minPx: 0.9f);
        }
        for (int i = 0; i < 10; i++)
        {
            float u = Life(s, 200 + i, 3.5f + 2f * Hash01(i * 47), out int fs);
            float ang = Hash01(fs) * Tau, rad = main * Sqrt(Hash01(fs + 1));
            Vector3 at = pool + new Vector3(Cos(ang) * rad, (0.04f + 0.55f * u) * k, Sin(ang) * rad);
            float r = (0.09f + 0.17f * u) * k;
            fx.Spark(FxSpark.Vapor, at, at, r, r, Raw(44, 46, 30, a * well * 0.30f * Appear(u, 0.25f, 0.5f)), 1f, fs, softness: 0.3f);
        }

        Gobs(fx, s, a, 0.95f);
    }

    static void Gobs(FxBatch fx, AfflictionState s, float a, float amount) =>
        fx.Lens(FxLens.Liquid, a, 2f, amount, Rgb(s, 26, 22, 16), d3: new(s.Age, s.Leave, (s.Seed & 255) * 0.219f, 0f), d4: new(new Vector3(3.0f, 3.2f, 3.5f), 0f));

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float age = s.Age;
        float grow = Smooth(Saturate(age / 3f)) * (1f - 0.6f * s.Leave);
        fx.Goo(Rgb(s, 30, 26, 12), a, grow, 0.10f, 0.97f, 0.75f);
        Gobs(fx, s, a, 0.95f);
    }
}
