namespace RealDebuffs.Effects;

// Debuffs that hurt or spoil: Poison, Electrocution, Infirmity, Misery, Sludge, Windburn.

public sealed class PoisonEffect : AfflictionEffect
{
    public PoisonEffect() : base(DebuffKind.Poison, "Poison", "Venom runs down from the top while a sick green pulse throbs at the edges and bubbles rise through it.",
        4, new Dictionary<string, float> { ["Poison"] = 1f, ["Toxicosis"] = 1f }, ["poison", "poisoned", "venom", "envenomed", "toxic"],
        "region.venom", vignette: 0xFF0C2A14, thickness: 0.22f, strength: 0.70f) { }
}

internal sealed class RegionVenom : AfflictionLook
{
    public override string Name => "region.venom";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;

        float beat = Pow(Max(0f, Sin(age * 3.4f)), 6f) + 0.6f * Pow(Max(0f, Sin(age * 3.4f - 0.9f)), 6f);
        fx.Full(FxScreen.Vignette, WithAlpha(0xFF30C868, 1f), a * (0.26f + 0.30f * Min(1f, beat)), 0.10f);
        fx.Goo(WithAlpha(0xFF1CA05C, 1f), a, Smooth(Saturate(age / 2.5f)), 0f, 0.55f, 0.9f);

        Span<Vector2> ring = stackalloc Vector2[13];
        for (int i = 0; i < 34; i++)
        {
            float u = Life(s, i, 3.2f + 2.6f * Hash01(i * 29), out int seed);
            float x = Hash01(seed + 1);
            x = x < 0.5f ? x * 0.56f : 1f - (1f - x) * 0.56f;
            Vector2 at = new(x * size.X + Sin(u * 11f + i) * 14f * px, size.Y + 20f * px - u * size.Y * HashRange(seed + 2, 0.35f, 0.80f));
            float r = HashRange(seed + 3, 4f, 17f) * px * (0.6f + 0.4f * u);
            float k = a * Appear(u, 0.1f, 0.82f);
            float pop = Saturate((u - 0.90f) / 0.10f);   // the skin stretches and is gone
            for (int j = 0; j < ring.Length; j++)
            {
                float t = j / (float)(ring.Length - 1) * Tau;
                ring[j] = at + new Vector2(Cos(t), Sin(t)) * (r * (1f + 0.9f * pop));
            }
            Line(fx, FxStrip.Glow, ring, 1.1f * px * (1f - pop), 1f, WithAlpha(0xFF70F0A8, k * (1f - pop) * 0.85f), 4f * px, 0.9f, seed);
            fx.Sprite(FxSprite.Orb, at + new Vector2(-r, -r) * 0.35f, new(r * 0.7f, r * 0.7f), WithAlpha(0xFFD0FFE8, k * (1f - pop) * 0.8f), seed);
        }
    }
}

public sealed class ElectrocutionEffect : AfflictionEffect
{
    public ElectrocutionEffect() : base(DebuffKind.Electrocution, "Electrocution", "Live current crawls the edges in crackling arcs, with sudden surges that flash the screen and jump the corners.",
        7, Status("Electrocution"), ["electrocution", "electrocuted", "zapped"], "region.arc-storm", vignette: 0xFF381808, thickness: 0.18f, strength: 0.60f) { }
}

internal sealed class RegionArcStorm : AfflictionLook
{
    public override string Name => "region.arc-storm";

    const float SurgeEvery = 1.7f;

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float since = age % SurgeEvery;
        int surge = (int)(age / SurgeEvery);
        float power = Exp(-since / 0.22f);
        int tick = (int)(age * 24f);   // the arcs re-strike their paths 24 times a second

        Span<Vector2> pts = stackalloc Vector2[20];
        for (int i = 0; i < 12; i++)
        {
            float u = Life(s, i, 0.34f + 0.30f * Hash01(i * 31), out int seed);
            float along = Hash01(seed + 1), run = HashRange(seed + 2, 0.10f, 0.26f), deep = HashRange(seed + 3, 8f, 54f) * px;
            Vector2 p0 = OnEdge(size, along, deep * Hash01(seed + 4)), p1 = OnEdge(size, along + run * 0.25f, deep);
            Jagged(pts, p0, p1, 34f * px, seed + tick * 613);
            float k = a * (1f - u) * (0.65f + 0.35f * Hash01(seed + tick));
            Bolt(fx, pts, 2.3f * px, px, k, seed);
            if ((i & 1) == 0)
            {
                Vector2 from = pts[9], to = from + Vector2.Normalize(size * 0.5f - from) * HashRange(seed + 5, 40f, 120f) * px;
                Jagged(pts, from, to, 20f * px, seed + tick * 331);
                Bolt(fx, pts, 1.2f * px, px, k * 0.7f, seed + 1);
            }
            for (int j = 0; j < 3; j++)   // sparks thrown inward, falling
            {
                Vector2 dir = Vector2.Normalize(size * 0.5f - p1) * HashRange(seed + 20 + j, 60f, 240f) + new Vector2((Hash01(seed + 30 + j) - 0.5f) * 220f, -40f);
                float t = u * 0.45f;
                Vector2 at = p1 + (dir * t + new Vector2(0f, 520f * t * t)) * px;
                Vector2 vel = dir + new Vector2(0f, 1040f * t);
                fx.Sprite(FxSprite.Streak, at, new(11f * px, 2f * px), WithAlpha(0xFFFFECC0, k), seed + j, rotation: Atan2(vel.Y, vel.X));
            }
        }

        // a surge: one long bolt across a corner, the whole picture jumping with it
        int cs = s.Seed + surge * 7907;
        if (since < 0.32f)
        {
            int corner = (int)(Hash01(cs) * 4f) & 3;
            Vector2 c = new((corner & 1) * size.X, (corner >> 1) * size.Y);
            Vector2 p0 = new(c.X == 0f ? size.X * HashRange(cs + 1, 0.22f, 0.42f) : size.X * (1f - HashRange(cs + 1, 0.22f, 0.42f)), c.Y);
            Vector2 p1 = new(c.X, c.Y == 0f ? size.Y * HashRange(cs + 2, 0.35f, 0.65f) : size.Y * (1f - HashRange(cs + 2, 0.35f, 0.65f)));
            Jagged(pts, p0, p1, 70f * px, cs + tick * 101);
            Bolt(fx, pts, 4.5f * px, px, a * (1f - since / 0.32f), cs);
        }
        if (power > 0.03f) fx.Full(FxScreen.Wash, 0xFFFFE8C0, a * 0.30f * power);
        if (since < 0.45f) fx.Full(FxScreen.Shock, 0xFFFFD090, a * (1f - since / 0.45f) * 0.7f, 10f * px, 0f, size * 0.5f, 300f * px + since * 2400f * px, 55f * px);
    }

    static void Bolt(FxBatch fx, ReadOnlySpan<Vector2> pts, float width, float px, float k, int seed)
    {
        Line(fx, FxStrip.Glow, pts, width * 1.2f, 0.4f, WithAlpha(0xFFFF9048, k * 0.75f), 20f * px, 1f, seed);
        Line(fx, FxStrip.Glow, pts, width * 0.55f, 0.4f, WithAlpha(0xFFFFFAEE, k), 3f * px, 1.25f, seed + 1);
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

public sealed class InfirmityEffect : AfflictionEffect
{
    public InfirmityEffect() : base(DebuffKind.Infirmity, "Infirmity", "Healing light rises toward you, turns grey and crumbles before it arrives.",
        DrawsFirst, Status("Infirmity"), ["infirm", "infirmity", "frail"], "region.refused-healing", vignette: 0xFF303830, thickness: 0.24f, strength: 0.65f) { }
}

internal sealed class RegionRefusedHealing : AfflictionLook
{
    public override string Name => "region.refused-healing";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size, centre = size * 0.5f;
        fx.Drain(a, 0.42f, 0.15f);

        for (int i = 0; i < 30; i++)
        {
            float u = Life(s, i, 3.4f + 1.8f * Hash01(i * 37), out int seed);
            Vector2 from = new(Hash01(seed + 1) * size.X, size.Y + 30f * px);
            Vector2 to = Vector2.Lerp(from, centre, HashRange(seed + 2, 0.42f, 0.66f));
            const float Turn = 0.55f;   // the point in its life where it is refused
            float rise = Smooth(Saturate(u / Turn));
            float fall = Saturate((u - Turn) / (1f - Turn));
            Vector2 at = Vector2.Lerp(from, to, rise) + new Vector2(Sin(u * 9f + i) * 16f * px, fall * fall * 190f * px);
            float grey = Smooth(Saturate((u - Turn + 0.08f) / 0.16f));
            uint col = LerpColor(0xFF8CFFB4, 0xFF70767C, grey);
            float k = a * Appear(u, 0.12f, 0.80f);
            float r = HashRange(seed + 3, 13f, 24f) * px * (1f - 0.35f * fall);
            fx.Sprite(FxSprite.Orb, at, new(r * 2.4f, r * 2.4f), WithAlpha(col, k * (1f - 0.40f * grey)), seed);
            if ((i & 1) != 0) continue;

            // a healing cross that breaks into its two bars and drops them
            float arm = r * 0.85f, part = fall * 26f * px, spin = fall * 2.4f;
            uint bar = WithAlpha(col, k);
            Vector2 h = new(Cos(spin) * arm, Sin(spin) * arm), v = new(-h.Y, h.X);
            Vector2 ch = at - new Vector2(part, -part * 0.4f), cv = at + new Vector2(part, part * 0.9f);
            fx.Segment(FxStrip.Glow, ch - h, ch + h, 2.6f * px, 2.6f * px, bar, bar, 7f * px, 0.85f, seed);
            fx.Segment(FxStrip.Glow, cv - v, cv + v, 2.6f * px, 2.6f * px, bar, bar, 7f * px, 0.85f, seed + 1);
        }

        // hairlines, as if the body were brittle
        Span<Vector2> pts = stackalloc Vector2[12];
        for (int i = 0; i < 10; i++)
        {
            int seed = s.Seed + 900 + i * 7717;
            bool left = (i & 1) == 0;
            Vector2 root = new(left ? 0f : size.X, size.Y * HashRange(seed, 0.05f, 0.95f));
            Vector2 tip = root + new Vector2((left ? 1f : -1f) * HashRange(seed + 1, 60f, 210f), HashRange(seed + 2, -90f, 90f)) * px;
            tip = Vector2.Lerp(root, tip, Smooth(Saturate((age - 0.3f * i) / 2.5f)));
            if (Vector2.DistanceSquared(root, tip) < 64f) continue;
            Jagged(pts, root, tip, 14f * px, seed);
            Line(fx, FxStrip.Fracture, pts, 1.6f * px, 0.1f, WithAlpha(0xFF404844, a * 0.7f), 3f * px, 0.6f, seed);
        }
    }
}

public sealed class MiseryEffect : AfflictionEffect
{
    public MiseryEffect() : base(DebuffKind.Misery, "Misery", "A cold grey pall and thin driving rain, with drops that gather on the glass and run.",
        DrawsFirst, Status("Misery"), ["misery", "miserable", "despair", "sorrow"], "region.cold-rain", vignette: 0xFF241810, thickness: 0.28f, strength: 0.70f) { }
}

internal sealed class RegionColdRain : AfflictionLook
{
    public override string Name => "region.cold-rain";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float arrive = Smooth(Saturate(age / 1.5f));
        fx.Drain(a, 0.55f * arrive, 0.2f);
        fx.Full(FxScreen.Wash, 0xFF30241C, a * 0.26f * arrive);

        Vector2 fall = new(-0.14f, 0.99f);
        for (int i = 0; i < 240; i++)
        {
            float u = Life(s, i, 0.55f + 0.30f * Hash01(i * 41), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X * 1.15f, -60f * px + u * (size.Y + 120f * px));
            at.X -= u * size.Y * 0.14f;
            float depth = Hash01(seed + 2);
            float clear = 0.30f + 0.70f * Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.14f) / 0.32f));
            float len = (26f + 52f * depth) * px;
            uint col = WithAlpha(0xFFF0DCC8, a * arrive * (0.10f + 0.30f * depth) * clear);
            fx.Segment(FxStrip.Glow, at - fall * len, at, 0.3f * px, (0.5f + 0.8f * depth) * px, col & 0x00FFFFFFu, col, 1.4f * px, 0.9f, seed);
        }

        Span<Vector2> trail = stackalloc Vector2[10];
        for (int i = 0; i < 20; i++)
        {
            float u = Life(s, i + 400, 5f + 4f * Hash01(i * 43), out int seed);
            float x = Hash01(seed + 1);
            x = x < 0.5f ? x * 0.62f : 1f - (1f - x) * 0.62f;
            float run = Saturate((u - 0.3f) / 0.7f);
            run = run * run + 0.012f * Sin(run * 40f + i);   // it sticks, then slides
            Vector2 head = new(x * size.X, size.Y * (HashRange(seed + 2, 0.02f, 0.55f) + run * 0.55f));
            float r = HashRange(seed + 3, 4f, 9f) * px;
            float k = a * arrive * Appear(u, 0.12f, 0.85f);
            if (run > 0.02f)
            {
                for (int j = 0; j < trail.Length; j++)
                {
                    float v = j / (float)(trail.Length - 1);
                    trail[j] = new(head.X + Sin(v * 6f + seed) * 2.2f * px, head.Y - (1f - v) * Min(run * size.Y * 0.55f, 170f * px));
                }
                Line(fx, FxStrip.Glow, trail, 0.2f * px, 8f, WithAlpha(0xFFE8D4C0, k * 0.24f), 2f * px, 0.9f, seed);
            }
            fx.Sprite(FxSprite.Orb, head, new(r * 1.7f, r * 2.1f), WithAlpha(0xFFD8C4B0, k * 0.45f), seed);
            fx.Sprite(FxSprite.Orb, head + new Vector2(-r, -r) * 0.3f, new(r * 0.6f, r * 0.6f), WithAlpha(0xFFFFFFFF, k * 0.8f), seed + 1);
        }
    }
}

public sealed class SludgeEffect : AfflictionEffect
{
    public SludgeEffect() : base(DebuffKind.Sludge, "Sludge", "Black muck slides down the glass and wells up from below, heaving, popping and fuming.",
        4, Status("Sludge"), ["sludge", "muck", "mire"], "region.tar-mire", vignette: 0xFF081014, thickness: 0.22f, strength: 0.65f) { }
}

internal sealed class RegionTarMire : AfflictionLook
{
    public override string Name => "region.tar-mire";

    const float Pool = 0.115f;

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float grow = Smooth(Saturate(age / 3f)) * (1f - 0.6f * s.Leave);

        for (int i = 0; i < 26; i++)   // fumes off the surface, behind the muck
        {
            float u = Life(s, i, 3.5f + 2f * Hash01(i * 47), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X + Sin(age * 0.8f + i) * 30f * px, size.Y * (1f - Pool * grow) - u * 210f * px);
            float r = HashRange(seed + 2, 40f, 95f) * px * (0.5f + u);
            fx.Sprite(FxSprite.Smoke, at, new(r, r * 0.8f), WithAlpha(0xFF183034, a * grow * 0.34f * Appear(u, 0.25f, 0.5f)), seed, rotation: Hash01(seed + 3) * 1.2f - 0.6f);
        }

        fx.Goo(WithAlpha(0xFF0C1A1E, 1f), a, grow, Pool, 0.97f, 0.75f);

        Span<Vector2> dome = stackalloc Vector2[11];
        for (int i = 0; i < 14; i++)
        {
            float u = Life(s, 100 + i, 1.9f + 1.6f * Hash01(i * 53), out int seed);
            float swell = Saturate(u / 0.75f), pop = Saturate((u - 0.75f) / 0.25f);
            float r = HashRange(seed + 1, 10f, 34f) * px * (0.3f + 0.7f * Smooth(swell));
            Vector2 at = new(Hash01(seed + 2) * size.X, size.Y * (1f - Pool * grow) + HashRange(seed + 3, 6f, 60f) * px);
            float k = a * grow * (1f - pop);
            for (int j = 0; j < dome.Length; j++)
            {
                float t = PI + j / (float)(dome.Length - 1) * PI;
                dome[j] = at + new Vector2(Cos(t) * r * (1f + pop), Sin(t) * r * (0.75f - 0.6f * pop));
            }
            Line(fx, FxStrip.Glow, dome, 1.3f * px, 1f, WithAlpha(0xFF5A8890, k * 0.75f), 3f * px, 0.85f, seed);
            if (pop <= 0f) continue;
            for (int j = 0; j < 5; j++)
            {
                Vector2 v = new((Hash01(seed + 10 + j) - 0.5f) * 180f, -HashRange(seed + 20 + j, 80f, 230f));
                float t = pop * 0.45f;
                Vector2 p = at + (v * t + new Vector2(0f, 560f * t * t)) * px;
                fx.Sprite(FxSprite.Orb, p, new(5f * px, 5f * px), WithAlpha(0xFF3A5860, a * (1f - pop)), seed + j);
            }
        }
    }
}

public sealed class WindburnEffect : AfflictionEffect
{
    public WindburnEffect() : base(DebuffKind.Windburn, "Windburn", "A scouring gale streaks across the screen, carrying grit, while raw red rises at the edges.",
        3, Status("Windburn"), ["windburn", "windburnt", "gale"], "region.wind-scour") { }
}

internal sealed class RegionWindScour : AfflictionLook
{
    public override string Name => "region.wind-scour";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float gust = 0.62f + 0.38f * Sin(age * 1.9f) * Sin(age * 0.73f + 1f);
        fx.Full(FxScreen.Vignette, WithAlpha(0xFF283CD8, 1f), a * (0.22f + 0.30f * gust), 0.11f);

        Span<Vector2> pts = stackalloc Vector2[14];
        for (int i = 0; i < 70; i++)
        {
            float u = Life(s, i, 0.60f + 0.55f * Hash01(i * 59), out int seed);
            float y = Hash01(seed + 1);
            float fromMiddle = Abs(y - 0.5f) * 2f;
            float depth = Hash01(seed + 2);
            float len = (110f + 260f * depth) * px;
            float head = -0.1f * size.X + u * (size.X * 1.2f + len);
            for (int j = 0; j < pts.Length; j++)
            {
                float x = head - len * (1f - j / (float)(pts.Length - 1));
                pts[j] = new(x, y * size.Y + Sin(x / (230f * px) + seed) * 24f * px + x * 0.045f);
            }
            float k = a * gust * Appear(u, 0.15f, 0.75f) * (0.28f + 0.72f * fromMiddle);
            Line(fx, FxStrip.Glow, pts, 0.2f * px, 7f, WithAlpha(0xFFE8F4E0, k * (0.20f + 0.35f * depth)), 4f * px, 0.9f, seed);
        }

        for (int i = 0; i < 40; i++)
        {
            float u = Life(s, 200 + i, 1.1f + 0.8f * Hash01(i * 61), out int seed);
            Vector2 at = new(-40f * px + u * (size.X + 80f * px), Hash01(seed + 1) * size.Y + Sin(u * 12f + i) * 34f * px + u * 80f * px);
            float r = HashRange(seed + 2, 3f, 8f) * px;
            fx.Sprite(FxSprite.Flake, at, new(r, r * 0.6f), WithAlpha(0xFF90B4C8, a * gust * 0.80f * Appear(u, 0.1f, 0.85f)), seed, rotation: u * 14f + i);
        }

        // raw scratches that open with each gust and fade
        for (int i = 0; i < 8; i++)
        {
            float u = Life(s, 300 + i, 1.5f + Hash01(i * 67), out int seed);
            float side = (i & 1) == 0 ? HashRange(seed + 1, 0.02f, 0.14f) : HashRange(seed + 1, 0.86f, 0.98f);
            Vector2 p0 = new(side * size.X, Hash01(seed + 2) * size.Y);
            Vector2 p1 = p0 + new Vector2(HashRange(seed + 3, 50f, 130f), HashRange(seed + 4, -16f, 30f)) * px * Saturate(u * 5f);
            Jagged(pts, p0, p1, 5f * px, seed);
            Line(fx, FxStrip.Wound, pts, 2.4f * px, 0.1f, WithAlpha(0xFF2030B0, a * Appear(u, 0.08f, 0.55f) * 0.85f), 7f * px, 0.9f, seed);
        }
    }
}
