namespace RealDebuffs.Effects;

public sealed class SlowEffect : AfflictionEffect
{
    /// Frame-history slots 0..2 hold the afterimages (slot 3 belongs to Stun).
    internal const int Echoes = 3;

    public SlowEffect() : base(DebuffKind.Slow, "Slow", "Time thickens: afterimages of yourself trail behind, the edge of sight lags, and everything adrift hangs almost still.",
        2, Status("Slow"), ["slow", "slowed", "sluggish", "lethargic"], "region.amber-drag", vignette: 0xFF0C3C64, thickness: 0.18f, strength: 0.42f) { }

    internal sealed class Memory : AfflictionState
    {
        public readonly Matrix4x4[] View = new Matrix4x4[Echoes];
        public readonly Vector3[] Anchor = new Vector3[Echoes];
        public readonly float[] Taken = new float[Echoes];
        public readonly bool[] Held = new bool[Echoes];
        public int Next, Capture = -1;
        public float Due;
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { Array.Clear(m.Held); m.Next = 0; m.Due = 0f; }
        m.Capture = -1;
        if (s.World is not { HasCamera: true, Body: { } body } w || f.Time < m.Due) return;
        int slot = m.Next;
        m.Capture = slot; m.View[slot] = w.ViewProj; m.Anchor[slot] = body[Joint.Chest]; m.Taken[slot] = f.Time; m.Held[slot] = true;
        m.Next = (slot + 1) % Echoes;
        m.Due = f.Time + (s.Calm ? 0.22f : 0.17f);
    }
}

internal sealed class RegionAmberDrag : AfflictionLook
{
    public override string Name => "region.amber-drag";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        float age = s.Age, k = body.Scale;
        Thick(fx, s, a);
        float arrive = Smooth(Saturate(age / 0.8f));

        if (s is SlowEffect.Memory m)
        {
            if (m.Capture >= 0) fx.TakeSnapshot(m.Capture);
            // oldest first, so the fresher memory lies over the fainter one
            for (int o = 0; o < SlowEffect.Echoes; o++)
            {
                int slot = (m.Next + o) % SlowEffect.Echoes;
                if (!m.Held[slot]) continue;
                fx.SetPast(slot, m.View[slot], m.Anchor[slot]);
                float old = s.Time - m.Taken[slot];
                if (old <= 0.02f || old > 0.75f) continue;
                float moved = Saturate((Vector3.Distance(m.Anchor[slot], body[Joint.Chest]) - 0.03f) / 0.30f);
                float fade = a * arrive * (1f - old / 0.75f) * Lerp(0.42f, 0.80f, moved);
                if (w.TrySphereRect(m.Anchor[slot], body.Height * 0.72f, s.Size, out var lo, out var hi))
                    fx.World(FxWorld.Echo, fade, lo, hi, color: Rgb(s, 255, 190, 98), d3: new(m.Anchor[slot], slot), d4: new(moved, old, 0f, 0f));
            }
            int newest = (m.Next + SlowEffect.Echoes - 1) % SlowEffect.Echoes, older = (m.Next + 1) % SlowEffect.Echoes;
            if (m.Held[older] && m.Held[newest])
                fx.Lens(FxLens.Stale, a * arrive * (s.Calm ? 0.4f : 1f), older, newest, d3: new(0.42f, 0.22f, 0f, 0f));
        }

        // a ripple spreading from your feet that takes an age to get anywhere
        for (int ring = 0; ring < 2; ring++)
        {
            float u = (age / 4.2f + ring * 0.5f) % 1f;
            if (age < ring * 2.1f) continue;
            float r = (0.25f + 1.6f * u) * k;
            float fade = a * Appear(u, 0.12f, 0.45f);
            const int N = 40;
            for (int i = 0; i < N; i++)
            {
                Vector3 At(int j)
                {
                    float t = j * Tau / N;
                    float wav = 1f + 0.025f * Sin(t * 5f + age * 0.7f + ring);
                    return body.Root + new Vector3(Cos(t) * r * wav, 0.03f, Sin(t) * r * wav);
                }
                fx.Spark(FxSpark.Mote, At(i), At(i + 1), 0.011f * k, 0.011f * k, Rgb(s, 255, 190, 96, fade * 0.55f), 0.8f, i, glow: 2.2f, softness: 0.08f);
            }
        }

        // drops of amber hanging in the air, hardly falling at all
        for (int i = 0; i < 44; i++)
        {
            float u = Life(s, i, 9f + 5f * Hash01(i * 23), out int seed);
            float ang = Hash01(seed + 1) * Tau, rad = (0.34f + 1.05f * Sqrt(Hash01(seed + 2))) * k;
            Vector3 at = body.Root + new Vector3(Cos(ang) * rad, (0.15f + 1.85f * Hash01(seed + 3) - 0.16f * u) * k, Sin(ang) * rad);
            float r = (0.006f + 0.013f * Pow(Hash01(seed + 4), 2f)) * k;
            float fade = a * arrive * Appear(u, 0.12f, 0.85f);
            fx.Spark(FxSpark.Strand, at + new Vector3(0f, r * 2.6f, 0f), at, r * 0.15f, r, Rgb(s, 214, 140, 34, fade * 0.92f), 1.7f, seed, minPx: 1.0f);
            fx.Spark(FxSpark.Mote, at, at, r * 0.5f, r * 0.5f, Rgb(s, 255, 214, 130, fade * 0.45f), 0.8f, seed, glow: 3f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        Vector2 size = s.Size;
        Thick(fx, s, a);
        float u0 = (age % 5.5f) / 5.5f;
        fx.Full(FxScreen.Shock, Rgb(s, 240, 192, 96), a * 0.55f * Appear(u0, 0.1f, 0.5f), 9f * px, 0f, size * 0.5f, 120f * px + u0 * 1100f * px, 90f * px);
        for (int i = 0; i < 46; i++)
        {
            float u = Life(s, i, 14f + 8f * Hash01(i * 23), out int seed);
            Vector2 at = new(Hash01(seed + 1) * size.X, Hash01(seed + 2) * size.Y * 0.9f + u * 70f * px);
            float clear = Smooth(Saturate((Vector2.Distance(at, size * 0.5f) / s.Short - 0.20f) / 0.25f));
            float r = HashRange(seed + 3, 2.2f, 5.5f) * px;
            uint col = Rgb(s, 255, 200, 80, a * 0.55f * clear * Appear(u));
            fx.Segment(FxStrip.Glow, at - new Vector2(0f, r * 9f), at, 0.4f * px, r * 0.6f, col & 0x00FFFFFFu, col, r * 1.6f, 0.7f, seed);
        }
    }

    static void Thick(FxBatch fx, AfflictionState s, float a)
    {
        float arrive = Smooth(Saturate(s.Age / 1.2f));
        fx.Lens(FxLens.Grade, a * arrive * 0.9f, 0.40f, 0.30f, Rgb(s, 255, 226, 178), d3: new(0f, 0.14f, 0.16f, 0f), d4: new(0.05f, 0f, 0.36f, 1f));
    }
}
