namespace RealDebuffs.Effects;

/// Petrification: the character turns to granite where they stand. They fight it with whatever is still theirs, and what the stone reaches keeps the shape it was in (Anatomy.Statue).
public sealed class PetrificationEffect : AfflictionEffect, IReceivesTimer
{
    public override string? HardcoreNote => "You can't move, jump or turn while you turn to stone. You struggle, and freeze as a statue. That lasts in combat too. While the game itself holds you, this adds nothing to it.";
    public override bool HardcoreNeedsWorld => true;

    public PetrificationEffect() : base(DebuffKind.Petrification, "Petrification", "Your own body turns to granite from the feet and hands upward, hair and tail with it, while you struggle; what it has reached freezes as it was, and the colour drains out of the world in splotches until none is left. You can't move, turn or jump. It breaks away plate by plate as it lifts.",
        PaintOrder.Petrification, "Petrification", ["petrified", "petrify", "petrification"], "region.stone-skin") { }

    /// Long enough for the plates to be seen falling and the limbs to come loose.
    public override float FadeOutSeconds => 1.3f;

    /// Seconds from the feet to the crown: most of a short status is spent as a statue, and a long one is not hurried.
    const float Slowest = 8f, Quickest = 3.2f;
    float _left, _whole = Slowest;
    StoneState _stone = new();
    public void SetTimeLeft(float seconds) => _left = seconds;
    private protected override AfflictionState CreateState() => _stone = new StoneState();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        if (f.Fresh) _whole = _left > 0f ? Math.Clamp(_left * 0.55f, Quickest, Slowest) : Slowest;
        float u = Saturate(f.Age / _whole), k = s.World?.Body?.Scale ?? 1f;
        // it creeps, and gains by fits and starts
        float creep = u + 0.026f * Sin(u * 23f + Hash01(f.Seed) * Tau) * Sin(u * PI);
        _stone.Front = Max(0.075f * Smooth(Saturate(f.Age / 0.35f)), 1.22f * creep);
        _stone.Arms = 0.80f * k * Saturate((creep - 0.21f) / 0.55f);
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        base.Emit(scene, in f);
        if (f.Leaving || !scene.Hardcore || scene.Shown == Shown.Screen) return;
        scene.Hold.Stops = true;
        scene.Hold.Stone = Max(_stone.Front, 1e-3f); scene.Hold.Hands = Max(_stone.Arms, 1e-3f); scene.Hold.StoneSeed = f.Seed & 0xFFFFFF;
    }
}

/// How high the stone has come, of their height, and how far up the arms from the wrists, yalms.
internal sealed class StoneState : AfflictionState { public float Front, Arms; }

internal sealed class RegionStoneSkin : AfflictionLook
{
    public override string Name => "region.stone-skin";

    /// How much of the picture has lost its colour, 0..1: all of it when the stone closes over the crown. It comes back as the stone breaks away.
    static float Drained(AfflictionState s) => Saturate(((s as StoneState)?.Front ?? s.Age / 7f) / 1.13f) * (1f - Smooth(Saturate(s.Leave * 1.1f)));

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Vector2 size = s.Size;
        var stone = s as StoneState; float front = stone?.Front ?? 1.2f, arms = stone?.Arms ?? k;
        var loose = w.Loose?.Invoke();
        float crust = 0.62f * k * Smooth(Saturate(age / 2.4f));
        float crumble = Saturate(s.Leave * 1.15f);
        float hold = s.Leave > 0f ? Saturate(a * 3f) : a;   // while it breaks up the plates go one by one, not all faded

        // the colour goes out of everything as they turn, out of the place where they stand last
        float grey = Drained(s); Vector2 focus = w.TryProject(body[Joint.Chest], size, out var mid, out _) ? Vector2.Clamp(mid, size * 0.25f, size * 0.75f) : size * 0.5f;
        fx.Colourless(hold, grey, focus, s.Seed);

        Vector2 lo = Vector2.Zero, hi = Vector2.Zero;
        bool seen = w.TryBodyRect(size, 0.12f, out lo, out hi);
        if (GroundRect(w, body.Root, crust * 1.5f, 0.1f, size, out var glo, out var ghi))
        {
            lo = seen ? Vector2.Min(lo, glo) : glo; hi = seen ? Vector2.Max(hi, ghi) : ghi; seen = true;
        }
        if (seen && loose != null)
            foreach (var c in loose)
                if (w.TrySphereRect(new(c.X, c.Y, c.Z), c.W + 0.04f, size, out var clo, out var chi)) { lo = Vector2.Min(lo, clo); hi = Vector2.Max(hi, chi); }
        if (seen) fx.Stone(hold, lo, hi, front, arms, crumble, 0.045f * k, crust, Rgb(s, 188, 186, 180), loose, s.Color == null ? Smooth(Saturate((grey - 0.55f) / 0.45f)) : 0f);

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
            fx.Spark(FxSpark.Chip, at, at, r, r, Rgb(s, 134, 134, 134, fade), 1f, seed, minPx: 0.9f);
        }

        // grit dust breathing off the crust
        for (int i = 0; i < 10; i++)
        {
            float u = Life(s, 200 + i, 2.2f + Hash01(i * 11), out int seed);
            float ang = Hash01(seed + 1) * Tau, rad = crust * (0.4f + 0.8f * Hash01(seed + 2));
            Vector3 at = body.Root + new Vector3(Cos(ang) * rad, 0.05f + 0.35f * u * k, Sin(ang) * rad);
            float r = (0.09f + 0.20f * u) * k;
            float puff = a * Appear(u, 0.2f, 0.45f) * (age < 4f ? 0.38f : 0.16f) * (1f + 1.5f * crumble);
            fx.Spark(FxSpark.Vapor, at, at, r, r, Raw(145, 145, 145, puff), 1f, seed, softness: 0.25f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        fx.Colourless(s.Leave > 0f ? Saturate(a * 3f) : a, Drained(s), s.Size * 0.5f, s.Seed);
    }
}
