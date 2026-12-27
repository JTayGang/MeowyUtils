namespace RealDebuffs.Effects;

// Debuffs that take away movement or action: Stun, Sleep, Petrification, Weakness, Pacification, Slow.

public sealed class StunEffect : AfflictionEffect
{
    public StunEffect() : base(DebuffKind.Stun, "Stun", "A white crack of impact, a ringing shockwave, then stars circle overhead while the picture swims.",
        10, Status("Stun"), ["stun", "stunned", "concussed"], "region.concussion", vignette: 0xFF100C14, thickness: 0.20f, strength: 0.55f) { }
}

internal sealed class RegionConcussion : AfflictionLook
{
    public override string Name => "region.concussion";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size, centre = size * 0.5f;

        // the blow, then an echo of it every couple of seconds
        float flash = Exp(-age / 0.13f);
        if (flash > 0.02f) fx.Full(FxScreen.Wash, 0xFFFFFFFF, a * 0.75f * flash * s.Gate);
        float echo = age % 2.3f;
        float ring = age < 1f ? age : echo;
        float gain = age < 1f ? 1f : 0.45f;
        if (ring < 0.9f)
            fx.Full(FxScreen.Shock, 0xFFF4E8E0, a * gain * (1f - ring / 0.9f), 15f * px, 0f, centre, 60f * px + ring * 1500f * px, 75f * px);
        fx.Full(FxScreen.Lens, 0xFFC8E4FF, a * (0.30f + 0.20f * Sin(age * 2.2f)), 0.8f, 2f, centre, size.Y * 0.62f);

        // five stars on a tilted orbit high on the screen, well clear of the action
        Vector2 hub = new(size.X * 0.5f, size.Y * 0.17f);
        Vector2 orbit = new(size.X * 0.15f, size.Y * 0.055f);
        float arrive = Smooth(Saturate((age - 0.12f) / 0.4f));
        Span<Vector2> trail = stackalloc Vector2[10];
        for (int i = 0; i < 5; i++)
        {
            float ang = age * 2.5f + i * Tau / 5f;
            float near = 0.5f + 0.5f * Sin(ang);
            float k = a * arrive * (0.45f + 0.55f * near);
            for (int j = 0; j < trail.Length; j++)
            {
                float t = ang - j * 0.065f;
                trail[j] = hub + new Vector2(Cos(t) * orbit.X, Sin(t) * orbit.Y);
            }
            Line(fx, FxStrip.Glow, trail, 1.6f * px, 0.1f, WithAlpha(0xFF66CCFF, k * 0.7f), 7f * px, 1f, s.Seed + i);
            float r = (34f + 26f * near) * px * (0.6f + 0.4f * arrive);
            fx.Sprite(FxSprite.Star, trail[0], new(r, r), WithAlpha(0xFF8CE6FF, k), s.Seed + i, rotation: age * 3f + i);
        }
    }
}

public sealed class SleepEffect : AfflictionEffect
{
    public SleepEffect() : base(DebuffKind.Sleep, "Sleep", "Heavy lids droop, catch themselves and droop again, while soft letters drift up from a dim lilac hush.",
        1, Status("Sleep"), ["sleep", "asleep", "sleepy", "drowsy", "slumber"], "region.drowse") { }
}

internal sealed class RegionDrowse : AfflictionLook
{
    public override string Name => "region.drowse";

    const float Nod = 6.5f;

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;

        // nodding off: a slow slide shut, a jolt awake, a short while fighting it. Never fully closed: the game is still being played.
        float t = age % Nod;
        float lid = t < 4.0f ? 0.56f * Smooth(t / 4.0f) : t < 4.45f ? 0.56f * (1f - Smooth((t - 4.0f) / 0.45f)) : 0f;
        lid = Max(lid, 0.10f * Smooth(Saturate(age / 1.2f)));
        fx.Full(FxScreen.Vision, 0xFF2A1420, a * 0.92f, 0.28f + 0.30f * lid, lid);
        fx.Full(FxScreen.Wash, 0xFF301822, a * 0.22f);

        for (int i = 0; i < 36; i++)
        {
            float u = Life(s, i, 7f + 4f * Hash01(i * 17), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X, size.Y * (Hash01(seed + 2) * 1.1f) - u * 90f * px);
            at.X += Sin(age * 0.6f + i) * 24f * px;
            float r = HashRange(seed + 3, 3f, 11f) * px;
            fx.Sprite(FxSprite.Bokeh, at, new(r, r), WithAlpha(0xFFE8B8C8, a * 0.20f * Appear(u, 0.3f, 0.6f)), seed);
        }

        // the letter z, drawn as three strokes, rising from the lower right and growing
        Span<Vector2> z = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            float u = Life(s, 200 + i, 4.4f, out int seed);
            if (age < i * 1.1f) continue;
            float h = (13f + 30f * u) * px;
            Vector2 c = new(size.X * 0.84f + u * 150f * px + Sin(u * 7f + i) * 22f * px, size.Y * 0.60f - u * size.Y * 0.34f);
            float tilt = Sin(u * 5f + seed) * 0.22f;
            Vector2 x = new(Cos(tilt) * h, Sin(tilt) * h), y = new(-x.Y, x.X);
            z[0] = c - x - y; z[1] = c + x - y; z[2] = c - x + y; z[3] = c + x + y;
            uint col = WithAlpha(0xFFFFD8E6, a * 0.85f * Appear(u, 0.2f, 0.6f));
            for (int k = 0; k < 3; k++)
                fx.Segment(FxStrip.Glow, z[k], z[k + 1], (1.4f + 1.6f * u) * px, (1.4f + 1.6f * u) * px, col, col, 9f * px, 0.8f, seed + k);
        }
    }
}

public sealed class PetrificationEffect : AfflictionEffect
{
    public PetrificationEffect() : base(DebuffKind.Petrification, "Petrification", "Grey stone creeps in from every edge, splitting as it comes, and shedding grit and chips.",
        3, Status("Petrification"), ["petrified", "petrify", "petrification"], "region.stone-skin") { }
}

internal sealed class RegionStoneSkin : AfflictionLook
{
    public override string Name => "region.stone-skin";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;

        // quickly over the border, then a slow creep for as long as it holds; it crumbles back as the status lifts
        float grow = (0.72f * Smooth(Saturate(age / 1.6f)) + 0.28f * Saturate(age / 14f)) * (1f - 0.7f * s.Leave);
        fx.Stone(WithAlpha(0xFF78848C, 1f), a, grow, s.Seed);

        // cracks running inward ahead of the stone, from the corners and long edges
        Span<Vector2> pts = stackalloc Vector2[14];
        for (int i = 0; i < 8; i++)
        {
            int seed = s.Seed + 500 + i * 977;
            Vector2 root = i < 4 ? new((i & 1) * size.X, (i >> 1) * size.Y)
                                 : i < 6 ? new(size.X * HashRange(seed, 0.2f, 0.8f), (i & 1) * size.Y)
                                         : new((i & 1) * size.X, size.Y * HashRange(seed, 0.25f, 0.75f));
            Vector2 toward = Vector2.Normalize(size * 0.5f - root);
            float len = s.Short * HashRange(seed + 1, 0.16f, 0.30f) * Smooth(Saturate((grow - 0.2f - 0.3f * Hash01(seed + 2)) * 2.2f));
            if (len < 8f * px) continue;
            Jagged(pts, root, root + toward * len, 22f * px, seed);
            Line(fx, FxStrip.Fracture, pts, 2.8f * px, 0.1f, WithAlpha(0xFF303438, a * 0.9f), 5f * px, 0.7f, seed);
        }

        for (int i = 0; i < 16; i++)
        {
            float u = Life(s, i, 2.4f + Hash01(i * 7), out int seed);
            float x = Hash01(seed + 1);
            x = x < 0.5f ? x * 0.44f : 1f - (1f - x) * 0.44f;   // the middle of the screen stays clear
            Vector2 at = new(x * size.X, Hash01(seed + 2) * size.Y * 0.25f + u * u * size.Y * 0.85f);
            fx.Shard(at, HashRange(seed + 3, 5f, 14f) * px, 4f * px, new(u * 7f + seed, u * 5f, u * 3f), a * grow * Appear(u), WithAlpha(0xFF70787E, 1f), seed);
        }
        for (int i = 0; i < 80; i++)
        {
            float u = Life(s, 100 + i, 3.5f + 2f * Hash01(i * 11), out int seed);
            float side = Hash01(seed + 1);
            float x = side < 0.5f ? side * 0.6f : 1f - (1f - side) * 0.6f;
            Vector2 at = new(x * size.X + Sin(age + i) * 9f * px, Hash01(seed + 2) * size.Y * 0.7f + u * size.Y * 0.4f);
            float r = HashRange(seed + 3, 1.4f, 3.6f) * px;
            fx.Sprite(FxSprite.Orb, at, new(r * 2f, r * 2f), WithAlpha(0xFFB4C0C8, a * grow * 0.55f * Appear(u)), seed);
        }
    }
}

public sealed class WeaknessEffect : AfflictionEffect
{
    public WeaknessEffect() : base(DebuffKind.Weakness, "Weakness", "The colour and strength drain out of the world, which sags and slides while pale motes sink.",
        DrawsFirst, new Dictionary<string, float> { ["Weakness"] = 0.8f, ["Brink of Death"] = 1f }, ["weak", "weakness", "weakened", "exhausted", "fatigued"],
        "region.drained", vignette: 0xFF18161A, thickness: 0.28f, strength: 0.60f) { }
}

internal sealed class RegionDrained : AfflictionLook
{
    public override string Name => "region.drained";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;

        float breath = 0.5f + 0.5f * Sin(age * 1.25f);
        fx.Drain(a, 0.92f * Smooth(Saturate(age / 1.8f)), 0.35f + 0.65f * breath * breath);

        for (int i = 0; i < 70; i++)
        {
            float u = Life(s, i, 5f + 3f * Hash01(i * 13), out int seed);
            float x = Hash01(seed + 1) * size.X;
            Vector2 at = new(x + Sin(age * 0.5f + i) * 8f * px, Hash01(seed + 2) * size.Y * 0.8f + u * u * size.Y * 0.3f);
            float r = HashRange(seed + 3, 1.2f, 3.2f) * px;
            float clear = Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.20f) / 0.25f));
            fx.Sprite(FxSprite.Orb, at, new(r * 2f, r * 3.4f), WithAlpha(0xFFC8C0BC, a * 0.45f * clear * Appear(u)), seed);
        }
    }
}

public sealed class PacificationEffect : AfflictionEffect
{
    public PacificationEffect() : base(DebuffKind.Pacification, "Pacification", "A pearly calm settles: petals drift, and pale cords are drawn across the corners to keep your weapon arm still.",
        2, Status("Pacification"), ["pacified", "pacification", "calmed"], "region.binding-calm", vignette: 0xFFE0C8D0, thickness: 0.16f, strength: 0.45f) { }
}

internal sealed class RegionBindingCalm : AfflictionLook
{
    public override string Name => "region.binding-calm";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        fx.Full(FxScreen.Wash, 0xFFF0E0E8, a * 0.055f);
        fx.Full(FxScreen.Lens, 0xFFF4DCE8, a * 0.55f, 0.55f, 2f, size * 0.5f, size.Y * 0.62f);

        // two cords across each lower corner and one across each upper, drawn on and then drawn tight
        float drawn = Smooth(Saturate(age / 1.1f)) * (1f - s.Leave);
        float tight = Smooth(Saturate((age - 0.9f) / 0.8f));
        Span<Vector2> pts = stackalloc Vector2[24], twist = stackalloc Vector2[24];
        for (int i = 0; i < 6; i++)
        {
            bool left = (i & 1) == 0, low = i < 4;
            float reach = s.Short * (low ? 0.24f + 0.12f * (i >> 1) : 0.17f);
            Vector2 p0 = new(left ? -10f : size.X + 10f, low ? size.Y - reach : reach);
            Vector2 p1 = new(left ? reach * 1.35f : size.X - reach * 1.35f, low ? size.Y + 10f : -10f);
            Vector2 along = Vector2.Normalize(p1 - p0), slack = new(-along.Y, along.X);
            if ((slack.Y < 0f) == low) slack = -slack;
            float sag = (1f - tight) * 52f * px + 16f * px + Sin(age * 1.6f + i) * 4f * px;
            for (int j = 0; j < pts.Length; j++)
            {
                float u = j / (float)(pts.Length - 1) * drawn;
                pts[j] = Vector2.Lerp(p0, p1, u) + slack * (Sin(u * PI) * sag);
            }
            if (drawn < 0.02f) break;
            Line(fx, FxStrip.Shade, pts, 6.5f * px, 1f, WithAlpha(0xFF201820, a * 0.45f), 7f * px, 1f, s.Seed + i);
            for (int strand = -1; strand <= 1; strand += 2)
            {
                for (int j = 0; j < pts.Length; j++) twist[j] = pts[j] + slack * (strand * Sin(j * 1.35f) * 4.5f * px);
                Line(fx, FxStrip.Glow, twist, 2.0f * px, 1f, WithAlpha(0xFFC8ECFF, a * 0.78f), 7f * px, 0.85f, s.Seed + i + strand);
            }
            Vector2 knot = pts[pts.Length / 2];
            fx.Sprite(FxSprite.Orb, knot, new(20f * px, 20f * px), WithAlpha(0xFFC8ECFF, a * 0.75f * drawn * (0.8f + 0.2f * Sin(age * 3f + i))), s.Seed + i);
        }

        for (int i = 0; i < 46; i++)
        {
            float u = Life(s, i, 7f + 4f * Hash01(i * 19), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X + Sin(u * 9f + i) * 40f * px, -30f * px + u * (size.Y + 60f * px));
            float clear = Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.18f) / 0.28f));
            float w = HashRange(seed + 3, 6f, 12f) * px;
            fx.Sprite(FxSprite.Bokeh, at, new(w, w * (0.30f + 0.25f * Abs(Sin(age * 2f + i)))), WithAlpha(0xFFECD8FF, a * 0.55f * clear * Appear(u, 0.1f, 0.85f)), seed,
                      rotation: Sin(u * 6f + i) * 1.2f);
        }
    }
}

public sealed class SlowEffect : AfflictionEffect
{
    public SlowEffect() : base(DebuffKind.Slow, "Slow", "Thick amber runs down the glass and stands along the bottom, and everything adrift in it barely moves.",
        2, Status("Slow"), ["slow", "slowed", "sluggish", "lethargic"], "region.amber-drag", vignette: 0xFF0C3C64, thickness: 0.18f, strength: 0.45f) { }
}

internal sealed class RegionAmberDrag : AfflictionLook
{
    public override string Name => "region.amber-drag";

    protected override void Paint(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;

        float grow = Smooth(Saturate(age / 4.5f)) * (1f - 0.5f * s.Leave);
        fx.Goo(WithAlpha(0xFF189CE0, 1f), a, 0.35f + 0.65f * grow, 0.085f, 0.46f, 1.0f);
        fx.Full(FxScreen.Wash, 0xFF1478BE, a * 0.07f);

        // a ripple that takes a very long time to cross
        float u0 = (age % 5.5f) / 5.5f;
        fx.Full(FxScreen.Shock, 0xFF60C0F0, a * 0.55f * Appear(u0, 0.1f, 0.5f), 9f * px, 0f, size * 0.5f, 120f * px + u0 * 1100f * px, 90f * px);

        for (int i = 0; i < 46; i++)
        {
            float u = Life(s, i, 14f + 8f * Hash01(i * 23), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X, Hash01(seed + 2) * size.Y * 0.9f + u * 70f * px);
            float clear = Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.20f) / 0.25f));
            float r = HashRange(seed + 3, 2.2f, 5.5f) * px;
            uint col = WithAlpha(0xFF50C8FF, a * 0.55f * clear * Appear(u));
            fx.Segment(FxStrip.Glow, at - new Vector2(0f, r * 9f), at, 0.4f * px, r * 0.6f, WithAlpha(0xFF50C8FF, 0f), col, r * 1.6f, 0.7f, seed);
        }
    }
}
