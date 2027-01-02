namespace RealDebuffs.Effects;

/// Weakness, as the game has it: what is left on someone who was raised from the dead. Their spirit came back, but not all the way in. It falls into the body as the debuff lands, and from then on
/// strains out of it again, up and to one side, a pale double made of their own picture; the colour goes out of them as it goes. Then the body catches it, and it is back with a jolt. Brink of Death lets it stray farther.
public sealed class WeaknessEffect : AfflictionEffect
{
    public WeaknessEffect() : base(DebuffKind.Weakness, "Weakness", "Your spirit is only half back in your body: it strains out of you, pale and flickering, and your colour goes with it, until your body catches it and pulls it back in.",
        PaintOrder.Weakness, new Dictionary<string, float> { ["Weakness"] = 0.8f, ["Brink of Death"] = 1f }, ["weak", "weakness", "weakened", "exhausted", "fatigued"],
        "region.loose-spirit", vignette: 0xFF1E1814, thickness: 0.22f, strength: 0.34f) { }

    public override string? HardcoreNote => "You have no strength to run or jump, only to walk. That lasts in combat too.";

    internal sealed class Memory : AfflictionState
    {
        /// Where the spirit's head is beyond the body's, yalms, and how fast it goes there; how far out it is, 0..1 and a little over; the jolt as it is caught, 1 and dying away.
        public Vector3 Off, Speed, Was, Pace; public float Out, Jolt;
        public float Began, Long, Peak; public int Turn; public bool Set, Caught;
        /// How far it may stray: Brink of Death is the whole of it.
        public float Stray = 1f;
    }

    private protected override AfflictionState CreateState() => new Memory();

    /// How much of a turn the spirit strains for; then it is caught, and rests.
    const float Strains = 0.74f, Full = 0.50f;

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s; var body = s.World is { HasCamera: true } w ? w.Body : null; float k = body?.Scale ?? 1f;
        if (f.Fresh) { m.Set = false; m.Turn = 0; m.Jolt = 0f; m.Pace = m.Speed = default; m.Caught = true; m.Began = f.Age; m.Long = 2.6f; m.Off = new(0f, 0.95f * k, 0f); }
        if (body != null)
        {
            if (m.Set && f.Dt > 1e-4f) { Vector3 v = (body.Root - m.Was) / f.Dt; if (v.Length() > 14f) v = default; m.Pace = Vector3.Lerp(m.Pace, v, 1f - Exp(-f.Dt * 6f)); }
            m.Was = body.Root; m.Set = true;
        }
        if (f.Leave < 0.9f) m.Stray = Lerp(0.78f, 1.12f, Saturate((f.Alpha / (1f - f.Leave) - 0.8f) / 0.2f));
        float into = (f.Age - m.Began) / m.Long;
        if (into >= 1f) { m.Turn++; int n = unchecked(f.Seed + m.Turn * 5147); m.Began = f.Age; m.Long = HashRange(n, 6.5f, 10.5f); m.Peak = HashRange(n + 1, 0.72f, 1f); m.Caught = false; into = 0f; }
        if (!m.Caught && into >= Strains) { m.Caught = true; m.Jolt = 1f; }
        m.Jolt *= Exp(-f.Dt * 3.2f);

        // it works itself loose by fits and starts, and trembles at the end of its reach
        float want = 0f; int q = unchecked(f.Seed + m.Turn * 5147);
        if (!m.Caught && !f.Leaving) { float u = into / Strains; want = m.Peak * Saturate(Smooth(Saturate(u * 1.15f)) + 0.055f * Sin(u * 21f + Hash01(q + 2) * 6f) * Sin(u * PI) + 0.03f * Smooth(u) * Sin(f.Age * 17f)); }
        float ang = (Hash01(q + 3) < 0.5f ? 0f : PI) + HashRange(q + 4, -0.6f, 0.6f);
        // to a side as the camera sees it, or it would hide behind the one it comes out of
        Vector3 right = s.World is { HasCamera: true } c ? c.Right : Vector3.UnitX, deep = Vector3.Cross(right, Vector3.UnitY);
        Vector3 to = (new Vector3(0f, 0.66f, 0f) + (right * Cos(ang) + deep * (0.5f * Sin(ang))) * 0.72f) * (Full * k * m.Stray * want);
        // and it cannot keep up with someone who runs
        Vector3 lag = m.Pace * -0.085f; if (lag.Length() > 0.5f * k) lag *= 0.5f * k / lag.Length(); to += lag * (f.Leaving ? 0.3f : 1f);
        float pull = m.Caught || f.Leaving ? m.Turn == 0 ? 4.2f : 9.5f : 4.5f, damp = m.Caught && m.Turn > 0 ? 0.62f : 0.95f;
        for (float left = Min(f.Dt, 0.1f); left > 1e-5f; left -= 1f / 120f)
        {
            float h = Min(left, 1f / 120f); m.Speed += ((to - m.Off) * (pull * pull) - m.Speed * (2f * damp * pull)) * h; m.Off += m.Speed * h;
        }
        m.Out = Min(1.5f, m.Off.Length() / (Full * k));
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        base.Emit(scene, in f);
        if (!scene.Hardcore || f.Leaving || f.Age < 0.6f) return;
        scene.Hold.Slows = true;
    }
}

internal sealed class RegionLooseSpirit : AfflictionLook
{
    public override string Name => "region.loose-spirit";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        if (s is not WeaknessEffect.Memory m) { OnGlass(fx, s, a); return; }
        float k = body.Scale, out_ = m.Out; uint pale = Rgb(s, 176, 216, 238);
        Ebb(fx, s, m, a);
        if (w.TryBodyRect(s.Size, 0.1f, out var lo, out var hi))
            fx.World(FxWorld.Pallor, a, lo, hi, Saturate(0.22f + 0.62f * out_) * Smooth(Saturate(s.Age / 0.8f)), color: Rgb(s, 168, 176, 192), top: true);
        if (w.TrySphereRect(body[Joint.Chest] + m.Off * 0.6f + new Vector3(0f, 0.1f * k, 0f), (1.05f + 0.5f * out_) * k, s.Size, out lo, out hi))
            fx.Spirit(lo, hi, a, out_, m.Jolt, m.Off, body[Joint.Chest], s.Seed, pale, s.Color.HasValue);

        // what comes off it, and does not come back
        Vector3 head = body[Joint.Head] + m.Off, chest = body[Joint.Chest] + m.Off * 0.72f, side = body.Left;
        for (int i = 0; i < 16; i++)
        {
            float u = Life(s, i, 2.6f + 1.6f * Hash01(i * 29), out int seed);
            Vector3 from = Vector3.Lerp(chest, head, Hash01(seed + 1)) + side * (HashRange(seed + 2, -0.17f, 0.17f) * k);
            Vector3 at = from + new Vector3(0.05f * Sin(u * 7f + seed % 9), 0.62f * u, 0.05f * Cos(u * 6f + seed % 7)) * k;
            float r = HashRange(seed + 3, 0.0022f, 0.0060f) * k * (1f - 0.6f * u);
            fx.Spark(FxSpark.Mote, at, at, r, r, Rgb(s, 190, 224, 244, a * 0.50f * Min(1f, out_) * Appear(u, 0.2f, 0.4f)), 0.9f, seed, glow: 3f, minPx: 0.7f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        if (s is not WeaknessEffect.Memory m) return;
        Ebb(fx, s, m, a);
    }

    static void Ebb(FxBatch fx, AfflictionState s, WeaknessEffect.Memory m, float a)
        => fx.Ebb(a * Smooth(Saturate(s.Age / 1.2f)), m.Out, m.Jolt, s.Seed, Rgb(s, 176, 216, 238), s.Color.HasValue);
}
