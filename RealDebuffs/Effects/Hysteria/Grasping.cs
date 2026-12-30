namespace RealDebuffs.Effects;

/// The shadow hands on the screen. A few at a time feel their way in round its edges, linger and draw back; now and then a crowd of them snatches at the middle (Swarm), or one strikes the glass and slides down it (Slam).
internal sealed class Grasping
{
    const int Most = 16, Points = 26;

    enum Way : byte { None, Lurk, Snatch, Strike }

    sealed class Arm
    {
        public Way Way;
        public float Born, Life, Size, Bow, Beat;
        public Vector2 Root, To;      // fractions of the screen
        public int Seed, Side;
        public readonly StrandPath Path = new(Points);
        public float Open, Shake; public bool Struck;
    }

    readonly Arm[] _arms = new Arm[Most];
    int _seed, _sent; float _next, _still;

    public Grasping() { for (int i = 0; i < Most; i++) _arms[i] = new(); }

    public void Begin(int seed) { _seed = seed; _sent = 0; _next = 1.3f; _still = 0f; foreach (var a in _arms) a.Way = Way.None; }

    Arm? Free() { foreach (var a in _arms) if (a.Way == Way.None) return a; return null; }

    /// From a place on the edge, 0..1 the whole way round from the top left, to one so far in toward the middle.
    static void Aim(Arm a, Vector2 size, float round, float deep, float off)
    {
        float per = 2f * (size.X + size.Y), s = (round - Floor(round)) * per; Vector2 at, inward;
        if (s < size.X) { at = new(s, 0f); inward = Vector2.UnitY; }
        else if ((s -= size.X) < size.Y) { at = new(size.X, s); inward = -Vector2.UnitX; }
        else if ((s -= size.Y) < size.X) { at = new(size.X - s, size.Y); inward = -Vector2.UnitY; }
        else { at = new(0f, size.Y - (s - size.X)); inward = Vector2.UnitX; }
        float shortSide = Min(size.X, size.Y); Vector2 mid = size * 0.5f - at, way = Vector2.Normalize(inward + 0.55f * Vector2.Normalize(mid)), cross = new(-way.Y, way.X);
        a.Root = (at - inward * (shortSide * 0.16f) + cross * (off * shortSide * 0.35f)) / size; a.To = (at + way * (deep * shortSide)) / size;
    }

    void Send(in CastFrame f, bool world)
    {
        if (Free() is not { } a) return;
        int s = _seed + ++_sent * 4517;
        a.Way = Way.Lurk; a.Born = f.Age; a.Life = HashRange(s, 5.5f, 9f); a.Seed = s; a.Struck = false;
        a.Size = HashRange(s + 1, 0.17f, 0.27f); a.Bow = HashRange(s + 2, 0.10f, 0.22f) * Sign(s + 3); a.Side = Hash01(s + 4) < 0.5f ? -1 : 1; a.Beat = HashRange(s + 5, 0.7f, 1.2f);
        // spread round the screen, whatever the dice say
        Aim(a, f.Size, Hash01(_seed + 5) + _sent * 0.381966f + 0.06f * Hash01(s + 6), HashRange(s + 7, 0.16f, 0.30f) * (world ? 1f : 1.15f), HashRange(s + 8, -1f, 1f));
    }

    /// All round at once, in toward the middle and away again.
    public void Swarm(in CastFrame f, int seed, int count, float life)
    {
        float first = Hash01(seed);
        for (int i = 0; i < count; i++)
        {
            if (Free() is not { } a) return;
            int s = seed + 1 + i * 389;
            a.Way = Way.Snatch; a.Born = f.Age + 0.30f * Hash01(s); a.Life = life * HashRange(s + 1, 0.75f, 1f); a.Seed = s; a.Struck = false;
            a.Size = HashRange(s + 2, 0.20f, 0.32f); a.Bow = HashRange(s + 3, 0.05f, 0.16f) * Sign(s + 4); a.Side = Hash01(s + 5) < 0.5f ? -1 : 1; a.Beat = 1.6f;
            Aim(a, f.Size, first + (i + 0.5f * Hash01(s + 6)) / count, HashRange(s + 7, 0.22f, 0.36f), HashRange(s + 8, -0.7f, 0.7f));
        }
    }

    public void Slam(in CastFrame f, int seed)
    {
        if (Free() is not { } a) return;
        bool left = Hash01(seed + 1) < 0.5f;
        a.Way = Way.Strike; a.Born = f.Age; a.Life = 2.5f; a.Seed = seed; a.Struck = false; a.Size = 0.42f; a.Bow = 0.10f * Sign(seed + 2); a.Side = left ? 1 : -1; a.Beat = 1f;
        a.Root = new(left ? -0.10f : 1.10f, HashRange(seed + 3, 0.75f, 1.10f)); a.To = new(left ? HashRange(seed + 4, 0.20f, 0.30f) : HashRange(seed + 4, 0.70f, 0.80f), HashRange(seed + 5, 0.36f, 0.50f));
    }

    /// still 0..1: they stop where they are, and listen.
    public void Step(in CastFrame f, bool world, float still)
    {
        _still = still;
        if (!f.Leaving && f.Age > _next)
        {
            int lurking = 0; foreach (var a in _arms) if (a.Way == Way.Lurk) lurking++;
            if (lurking < (world ? 4 : 6)) Send(in f, world);
            _next = f.Age + HashRange(_seed + _sent * 17, 0.7f, 1.9f);
        }
        foreach (var a in _arms)
        {
            if (a.Way == Way.None) continue;
            float t = f.Age - a.Born; if (t > a.Life) { a.Way = Way.None; continue; }
            a.Path.Count = 0; if (t <= 0f) continue;
            float left = a.Life - t, k, live = a.Beat * (1f - 0.92f * _still), clock = f.Age * live + Hash01(a.Seed + 9) * 40f; Vector2 size = f.Size, root = a.Root * size, to = a.To * size; float s = f.Short;
            switch (a.Way)
            {
                case Way.Lurk:
                    // in by fits and starts, fingers first
                    float x = Saturate(t / 2.2f), steps = (Floor(x * 3f) + Smooth(Saturate((x * 3f - Floor(x * 3f)) / 0.45f))) / 3f; k = Min(steps, Smooth(Saturate(left / 0.55f)));
                    to += new Vector2(Sin(clock * 0.9f), Cos(clock * 0.67f)) * (0.030f * s) + (size * 0.5f - to) * (0.05f * Sin(clock * 0.41f));
                    a.Open = 0.52f + 0.32f * Sin(clock * 0.75f) - 0.3f * _still * 0f; a.Shake = 0.35f; break;
                case Way.Snatch:
                    k = Smooth(Saturate(t / 0.26f)) * (1f + 0.10f * Exp(-Max(0f, t - 0.26f) * 6f)) * Smooth(Saturate(left / 0.45f));
                    a.Open = t < 0.45f ? 1f : Max(0.22f, 1f - (t - 0.45f) * 2.2f); a.Shake = 1f; to += new Vector2(Sin(f.Age * 23f + a.Seed), Cos(f.Age * 19f + a.Seed)) * (0.004f * s); break;
                default:
                    k = Saturate(t / 0.11f); k = k * k * Smooth(Saturate(left / 0.40f));
                    to.Y += 0.16f * s * Smooth(Saturate((t - 0.45f) / 1.7f)); a.Open = 1f; a.Shake = 0.15f; break;
            }
            Vector2 end = Vector2.Lerp(root, to, k), d = end - root; float l = Max(d.Length(), 1f); Vector2 n = new(-d.Y / l, d.X / l);
            // long, and boneless as smoke: a bow and a slow wave along it, none of it at the wrist
            for (int i = 0; i < Points; i++)
            {
                float u = i / (Points - 1f), bow = a.Bow * Sin(PI * u) * (1f + 0.5f * Sin(clock * 0.5f)), wave = 0.030f * Sin(TauOf(u, clock)) * u * (1.15f - u);
                a.Path.Points[i] = root + d * u + n * ((bow + wave) * Max(l, 0.3f * s));
            }
            a.Path.Count = Points; a.Path.BuildArc();
        }
        static float TauOf(float u, float clock) => u * 7.5f - clock * 1.4f;
    }

    public void Emit(EffectScene scene, in CastFrame f, float shown)
    {
        for (int pass = 0; pass < 2; pass++)
            foreach (var a in _arms)
            {
                if (a.Way == Way.None || a.Path.Count < 2 || a.Way == Way.Strike != (pass == 1)) continue;
                scene.AddStroke(new StrokePrimitive
                {
                    Path = a.Path, Role = PrimitiveRole.MainStroke, Reveal = 1f, FlushStart = true, WidthHint = a.Size * f.Short * StrokeShadowHand.WidthOf, Brightness = shown,
                    TipFlare = Saturate(a.Open), Twist = a.Side, Agitation = a.Shake * (1f - _still), Seed = a.Seed, Phase = a.Seed % 63 * 0.1f, ColorOverride = f.Color,
                });
                if (a.Way != Way.Strike || a.Struck || f.Age - a.Born < 0.11f) continue;
                // the glass takes the blow
                a.Struck = true;
                if (scene.Gpu.Fx is not null)
                    scene.AddImpact(new ImpactPrimitive { StrokeRole = PrimitiveRole.MainStroke, Position = a.To * f.Size, Direction = -Vector2.UnitY, Strength = 1f, Brightness = shown, Seed = a.Seed, StrokeSeed = a.Seed, ColorOverride = f.Color });
            }
        foreach (var a in _arms)
            if (a.Way == Way.Strike && scene.Gpu.Fx is { } fx && f.Age - a.Born - 0.11f is >= 0f and < 0.5f and var x)
                fx.Full(FxScreen.Shock, 0xFFFFFFFF, shown * 0.6f * (1f - x / 0.5f), 0.5f, 0f, a.To * f.Size, (0.10f + 0.9f * x) * f.Short, 0.06f * f.Short, over: true);
    }
}
