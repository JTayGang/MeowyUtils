namespace RealDebuffs.Effects;

public sealed class PetrificationEffect : AfflictionEffect
{
    public PetrificationEffect() : base(DebuffKind.Petrification, "Petrification", "Your own body turns to granite from the feet and hands upward, crusting the ground, and breaks away plate by plate as it lifts.",
        PaintOrder.Petrification, "Petrification", ["petrified", "petrify", "petrification"], "region.stone-skin") { }
}

internal sealed class RegionStoneSkin : AfflictionLook
{
    public override string Name => "region.stone-skin";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Vector2 size = s.Size;
        // feet and shins seize at once, then it climbs to the crown over a few seconds
        float front = 0.34f * Smooth(Saturate(age / 0.9f)) + 0.86f * Smooth(Saturate((age - 0.6f) / 5.0f));
        float hands = 0.23f * k * Smooth(Saturate((age - 0.25f) / 2.2f));
        float crust = 0.62f * k * Smooth(Saturate(age / 2.4f));
        float crumble = Saturate(s.Leave * 1.15f);
        float hold = s.Leave > 0f ? Saturate(a * 3f) : a;   // while it breaks up the plates go one by one, not all faded

        // the outer picture goes a little grey and cold
        fx.Lens(FxLens.Grade, a * 0.9f, 0.55f, 0.25f, Raw(228, 232, 238), d3: new(0.5f, 0.1f, 0.22f, 0f), d4: new(0.02f, 0f, 0.55f, 1f));

        Vector2 lo = Vector2.Zero, hi = Vector2.Zero;
        bool seen = w.TryBodyRect(size, 0.12f, out lo, out hi);
        if (GroundRect(w, body.Root, crust * 1.5f, 0.1f, size, out var glo, out var ghi))
        {
            lo = seen ? Vector2.Min(lo, glo) : glo; hi = seen ? Vector2.Max(hi, ghi) : ghi; seen = true;
        }
        if (seen)
            fx.World(FxWorld.Stone, hold, lo, hi, front, crumble, Rgb(s, 188, 186, 180),
                     d3: new(0.045f * k, crust, hands, 0f), d4: new(body[Joint.HandL], 0f), d5: new(body[Joint.HandR], 0f), top: true);

        Span<Vector4> rig = stackalloc Vector4[BodyPose.Capsules * 2];
        body.Rig(rig);
        float ground = body.Root.Y;

        // chips spall off what has turned, and rain down when it all lets go
        int chips = crumble > 0f ? 70 : 20;
        for (int i = 0; i < chips; i++)
        {
            float life = 1.3f + 0.9f * Hash01(i * 17);
            float u = crumble > 0f && i >= 20 ? Saturate(crumble * 1.3f - 0.25f * Hash01(i * 23)) : Life(s, i, life, out _);
            if (crumble > 0f && i >= 20 && u <= 0f) continue;
            Life(s, i, life, out int seed);
            if (crumble > 0f && i >= 20) seed = s.Seed + i * 7919;
            Vector3 p = OnBody(rig, seed, 1.05f, out var n);
            if ((p.Y - ground) / body.Height > front + 0.05f) continue;
            float t = u * life;
            Vector3 v = new Vector3(n.X, 0.15f, n.Z) * (0.22f + 0.5f * Hash01(seed + 3));
            Vector3 at = p + v * t + new Vector3(0f, -4.4f * t * t, 0f);
            bool landed = at.Y < ground + 0.015f;
            if (landed) at.Y = ground + 0.015f;
            float r = (0.009f + 0.022f * Hash01(seed + 5) * Hash01(seed + 6)) * k;
            float fade = a * (1f - Smooth(Saturate((u - 0.7f) / 0.3f)));
            fx.Spark(FxSpark.Chip, at, at, r, r, Rgb(s, 138, 134, 126, fade), 1f, seed, minPx: 0.9f);
        }

        // grit dust breathing off the crust
        for (int i = 0; i < 10; i++)
        {
            float u = Life(s, 200 + i, 2.2f + Hash01(i * 11), out int seed);
            float ang = Hash01(seed + 1) * Tau, rad = crust * (0.4f + 0.8f * Hash01(seed + 2));
            Vector3 at = body.Root + new Vector3(Cos(ang) * rad, 0.05f + 0.35f * u * k, Sin(ang) * rad);
            float r = (0.09f + 0.20f * u) * k;
            float puff = a * Appear(u, 0.2f, 0.45f) * (age < 4f ? 0.38f : 0.16f) * (1f + 1.5f * crumble);
            fx.Spark(FxSpark.Vapor, at, at, r, r, Raw(150, 145, 134, puff), 1f, seed, softness: 0.25f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        float grow = (0.52f * Smooth(Saturate(age / 1.6f)) + 0.26f * Saturate(age / 12f)) * (1f - 0.7f * s.Leave);
        fx.Stone(Rgb(s, 140, 132, 120), a, grow, s.Seed);
        Span<Vector2> pts = stackalloc Vector2[14];
        for (int i = 0; i < 6; i++)
        {
            int seed = s.Seed + 500 + i * 977;
            Vector2 root = new((i & 1) * size.X, i < 4 ? (i >> 1) * size.Y : size.Y * HashRange(seed, 0.25f, 0.75f));
            float len = s.Short * HashRange(seed + 1, 0.16f, 0.28f) * Smooth(Saturate((grow - 0.15f - 0.2f * Hash01(seed + 2)) * 2.4f));
            if (len < 8f * px) continue;
            Jagged(pts, root, root + Vector2.Normalize(size * 0.5f - root) * len, 22f * px, seed);
            Line(fx, FxStrip.Fracture, pts, 2.6f * px, 0.1f, Raw(56, 52, 48, a * 0.9f), 5f * px, 0.7f, seed);
        }
        for (int i = 0; i < 16; i++)
        {
            float u = Life(s, i, 2.4f + Hash01(i * 7), out int seed);
            float x = Hash01(seed + 1);
            x = x < 0.5f ? x * 0.44f : 1f - (1f - x) * 0.44f;
            Vector2 at = new(x * size.X, Hash01(seed + 2) * size.Y * 0.25f + u * u * size.Y * 0.85f);
            fx.Shard(at, HashRange(seed + 3, 4f, 11f) * px, 4f * px, new(u * 7f + seed, u * 5f, u * 3f), a * grow * Appear(u), Rgb(s, 126, 120, 112), seed);
        }
    }
}
