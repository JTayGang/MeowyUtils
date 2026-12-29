namespace RealDebuffs.Effects;

public sealed class ElectrocutionEffect : AfflictionEffect
{
    public ElectrocutionEffect() : base(DebuffKind.Electrocution, "Electrocution", "Current arcs across your body and earths into the floor, lighting everything near it and leaving the ground scorched.",
        7, Status("Electrocution"), ["electrocution", "electrocuted", "zapped"], "region.arc-storm", vignette: 0xFF381808, thickness: 0.18f, strength: 0.45f) { }

    internal sealed class Memory : AfflictionState
    {
        public readonly Vector3[] Ground = new Vector3[2];
        public readonly float[] GroundAt = new float[2];
        public int Strikes = -1, Marks;
    }

    private protected override AfflictionState CreateState() => new Memory();

    /// Strikes come a little over once a second (under one and a half a second even counting the afterglow), slower when asked.
    internal static float Every(AfflictionState s) => s.Calm ? 2.1f : 1.15f;

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { m.Strikes = -1; m.Marks = 0; }
        int n = (int)(f.Age / Every(s));
        if (n == m.Strikes || s.World?.Body is not { } body) return;
        m.Strikes = n;
        // where this one earths: a step out from the feet
        int seed = unchecked(f.Seed + n * 7919);
        float ang = Hash01(seed + 2) * Tau, r = (0.30f + 0.40f * Hash01(seed + 3)) * body.Scale;
        int k = m.Marks++ % 2;
        m.Ground[k] = body.Root + new Vector3(Cos(ang) * r, 0f, Sin(ang) * r);
        m.GroundAt[k] = f.Age;
    }
}

internal sealed class RegionArcStorm : AfflictionLook
{
    public override string Name => "region.arc-storm";

    const int Points = 17;

    /// A forked path in space: midpoints displaced across the line, the ends fixed.
    static void Path(Span<Vector3> p, Vector3 a, Vector3 b, float jitter, int seed)
    {
        int last = p.Length - 1;
        p[0] = a; p[last] = b;
        for (int step = last / 2, level = 0; step >= 1; step /= 2, level++)
            for (int i = step; i < last; i += step * 2)
                p[i] = (p[i - step] + p[i + step]) * 0.5f + Scatter(seed + i * 29 + level * 977) * (jitter / (1f + level * 1.15f));
    }

    static void Arc(FxBatch fx, ReadOnlySpan<Vector3> p, float radius, uint color, float intensity, int seed, float taper = 0.35f)
    {
        int last = p.Length - 1;
        for (int i = 0; i < last; i++)
        {
            float ra = radius * Lerp(1f, taper, i / (float)last), rb = radius * Lerp(1f, taper, (i + 1) / (float)last);
            fx.Spark(FxSpark.Arc, p[i], p[i + 1], ra, rb, color, intensity, seed + i, glow: 6f, minPx: 0.7f, softness: 0.09f);
        }
    }

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale, every = ElectrocutionEffect.Every(s);
        int n = (int)(age / every);
        float since = age - n * every;
        int seed = unchecked(s.Seed + n * 7919);
        float power = Exp(-since / 0.16f) * (s.Calm ? 0.6f : 1f);
        uint blue = Rgb(s, 120, 170, 255, a);
        Span<Vector4> rig = stackalloc Vector4[BodyPose.Capsules * 2];
        body.Rig(rig);
        var m = s as ElectrocutionEffect.Memory;
        Vector3 earth = m is { Marks: > 0 } ? m.Ground[(m.Marks - 1) % 2] : body.Root + body.Left * (0.4f * k);

        Vector3 lampA = body[Joint.Chest], lampB = lampA, lampC = earth;
        Span<Vector3> pts = stackalloc Vector3[Points], fork = stackalloc Vector3[9], thread = stackalloc Vector3[9];
        if (since < 0.36f)
        {
            // the channel holds its shape and only re-forks twice, as a real stroke does
            int form = seed + (int)(since / 0.11f) * 613;
            // main stroke: from a hand or shoulder down to the floor; a second across the body
            bool left = Hash01(seed + 5) < 0.5f;
            Vector3 from = Facing(w, body[left ? Joint.HandL : Joint.HandR], 0.06f * k);
            Path(pts, from, earth + new Vector3(0f, 0.01f, 0f), 0.17f * k, form);
            Arc(fx, pts, 0.011f * k, blue, 1.45f * (0.25f + 0.75f * power), form, 0.55f);
            lampA = pts[Points / 2];
            for (int f = 0; f < 3; f++)   // forks that die in the air
            {
                Vector3 root = pts[4 + f * 4];
                Vector3 tip = root + (Scatter(form + f * 41) + new Vector3(0f, -0.4f, 0f)) * (0.24f * k);
                Path(fork, root, tip, 0.06f * k, form + f * 97);
                Arc(fx, fork, 0.005f * k, blue, 0.95f * power, form + f, 0.1f);
            }
            Vector3 p0 = Facing(w, body[left ? Joint.ShoulderR : Joint.ShoulderL], 0.11f * k);
            Vector3 p1 = Facing(w, body[left ? Joint.HandL : Joint.HandR], 0.07f * k);
            Path(pts, p0, p1, 0.13f * k, form + 3001);
            Arc(fx, pts, 0.0075f * k, blue, 1.25f * power + 0.15f, form + 9);
            lampB = pts[Points / 2];
            Path(pts, Facing(w, body[Joint.Head], 0.13f * k), Facing(w, body[left ? Joint.KneeR : Joint.KneeL], 0.09f * k), 0.11f * k, form + 7001);
            Arc(fx, pts, 0.0055f * k, blue, power, form + 17);
        }

        // between strokes the charge crawls over the skin in little threads
        int crawl = (int)(age * (s.Calm ? 6f : 13f));
        for (int i = 0; i < 9; i++)
        {
            int cs = s.Seed + crawl * 131 + i * 7;
            if (Hash01(cs + 99) > 0.62f) continue;
            Vector3 p0 = OnBody(rig, cs, 1.12f, out _);
            if (Vector3.Dot(p0 - body[Joint.Chest], Toward(body[Joint.Chest], w.Eye)) < -0.05f) p0 = Vector3.Lerp(p0, Facing(w, body[Joint.Chest], 0.17f * k), 0.5f);
            Path(thread, p0, p0 + Scatter(cs + 3) * (0.19f * k), 0.055f * k, cs + 11);
            Arc(fx, thread, 0.0035f * k, blue, 0.85f, cs, 0.3f);
        }

        // thrown sparks: they bounce off the floor once
        for (int i = 0; i < 22; i++)
        {
            float t = since - 0.01f * Hash01(seed + i * 3);
            if (t < 0f || t > 0.75f) continue;
            Vector3 v = Scatter(seed + i * 53) * (0.6f + 1.5f * Hash01(seed + i));
            v.Y = Abs(v.Y) * 1.2f + 0.4f;
            Vector3 At(float x)
            {
                Vector3 p = earth + v * x + new Vector3(0f, -4.9f * x * x, 0f);
                if (p.Y < body.Root.Y) p.Y = body.Root.Y + (body.Root.Y - p.Y) * 0.35f;
                return p;
            }
            fx.Spark(FxSpark.Mote, At(Max(0f, t - 0.035f)), At(t), 0.002f * k, 0.007f * k, Rgb(s, 176, 208, 255, a * (1f - t / 0.75f)), 1.7f, seed + i, glow: 2.5f);
        }

        // the light it throws, and the mark it leaves
        if (w.TrySphereRect(body[Joint.Pelvis], 2.4f * k, s.Size, out var lo, out var hi))
        {
            float bright = since < 0.36f ? 0.20f + 1.0f * power : 0.06f + 0.06f * Hash01(s.Seed + crawl);
            fx.World(FxWorld.Light, a, lo, hi, 1.25f, color: Rgb(s, 130, 175, 255),
                     d3: new(lampA + Toward(lampA, w.Eye) * (0.15f * k), bright), d4: new(lampB + Toward(lampB, w.Eye) * (0.2f * k), bright * 0.7f),
                     d5: new(lampC + new Vector3(0f, 0.12f, 0f), bright * 0.9f));
        }
        if (m != null)
            for (int i = 0; i < Math.Min(2, m.Marks); i++)
            {
                float old = age - m.GroundAt[i];
                float radius = 0.30f * k;
                if (GroundRect(w, m.Ground[i], radius * 1.5f, 0.05f, s.Size, out var glo, out var ghi))
                    fx.World(FxWorld.Scorch, a * Saturate((5f - old) / 1.5f), glo, ghi, 1.4f * Exp(-old / 0.8f) + 0.12f, radius,
                             Rgb(s, 150, 196, 255), d3: new(m.Ground[i], Hash01(s.Seed + i * 7 + m.Strikes / 2 * 2) * 9f));
            }

        if (!s.Calm && since < 0.12f)
            fx.Full(FxScreen.Wash, Rgb(s, 200, 222, 255), a * 0.075f * (1f - since / 0.12f));
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age, every = ElectrocutionEffect.Every(s);
        Vector2 size = s.Size;
        int n = (int)(age / every);
        float since = age - n * every;
        float power = Exp(-since / 0.18f) * (s.Calm ? 0.55f : 1f);
        Span<Vector2> pts = stackalloc Vector2[20];
        for (int i = 0; i < 7; i++)
        {
            float u = Life(s, i, 0.5f + 0.4f * Hash01(i * 31), out int seed);
            float along = Hash01(seed + 1), run = HashRange(seed + 2, 0.08f, 0.18f), deep = HashRange(seed + 3, 8f, 54f) * px;
            Vector2 p0 = OnEdge(size, along, deep * Hash01(seed + 4)), p1 = OnEdge(size, along + run * 0.25f, deep);
            Jagged(pts, p0, p1, 34f * px, seed);
            Bolt(fx, s, pts, 2.0f * px, px, a * (1f - u) * 0.9f, seed);
        }
        if (since < 0.32f)
        {
            int cs = s.Seed + n * 7907;
            int corner = (int)(Hash01(cs) * 4f) & 3;
            Vector2 c = new((corner & 1) * size.X, (corner >> 1) * size.Y);
            Vector2 p0 = new(c.X == 0f ? size.X * HashRange(cs + 1, 0.22f, 0.42f) : size.X * (1f - HashRange(cs + 1, 0.22f, 0.42f)), c.Y);
            Vector2 p1 = new(c.X, c.Y == 0f ? size.Y * HashRange(cs + 2, 0.35f, 0.65f) : size.Y * (1f - HashRange(cs + 2, 0.35f, 0.65f)));
            Jagged(pts, p0, p1, 70f * px, cs + (int)(since / 0.11f) * 101);
            Bolt(fx, s, pts, 4.0f * px, px, a * (0.3f + 0.7f * power), cs);
        }
    }

    static void Bolt(FxBatch fx, AfflictionState s, ReadOnlySpan<Vector2> pts, float width, float px, float k, int seed)
    {
        Line(fx, FxStrip.Glow, pts, width * 1.2f, 0.4f, Rgb(s, 72, 144, 255, k * 0.75f), 20f * px, 1f, seed);
        Line(fx, FxStrip.Glow, pts, width * 0.55f, 0.4f, Raw(238, 250, 255, k), 3f * px, 1.25f, seed + 1);
    }

    /// A point inset px inside the screen's border, by position around it (0..1, clockwise from the top left).
    static Vector2 OnEdge(Vector2 size, float along, float inset)
    {
        float w = size.X, h = size.Y, d = (along - Floor(along)) * 2f * (w + h);
        if (d < w) return new(d, inset);
        if (d < w + h) return new(w - inset, d - w);
        if (d < 2f * w + h) return new(2f * w + h - d, h - inset);
        return new(inset, 2f * (w + h) - d);
    }
}
