namespace RealDebuffs.Effects;

public sealed class StunEffect : AfflictionEffect
{
    /// The blow repeats as a weaker aftershock this often.
    internal const float Aftershock = 2.6f;

    public StunEffect() : base(DebuffKind.Stun, "Stun", "A blow to the head: sight splits in two, the instant of impact stays burned on your eyes, and points of light swim round you.",
        10, Status("Stun"), ["stun", "stunned", "concussed"], "region.concussion", vignette: 0xFF100C14, thickness: 0.20f, strength: 0.50f) { }

    internal sealed class Memory : AfflictionState
    {
        public int Cycle = -1;
        public bool Capture;
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) m.Cycle = -1;
        int cycle = (int)(f.Age / Aftershock);
        m.Capture = cycle != m.Cycle;   // keep what was seen at the instant of each blow
        m.Cycle = cycle;
    }
}

internal sealed class RegionConcussion : AfflictionLook
{
    public override string Name => "region.concussion";

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        Vector2 centre = w.TryProject(body[Joint.Head], s.Size, out var p, out _) ? p : s.Size * 0.5f;
        Blow(fx, s, a, centre);

        // "seeing stars": small hard points of light reeling around the head, passing behind it
        float age = s.Age, k = body.Scale;
        float arrive = Smooth(Saturate((age - 0.10f) / 0.35f));
        Vector3 hub = body[Joint.Head] + new Vector3(0f, 0.17f * k, 0f);
        for (int i = 0; i < 7; i++)
        {
            float phase = age * (3.1f + 0.25f * (i % 3)) + i * Tau / 7f;
            float wobble = 1f + 0.22f * Sin(age * 2.3f + i * 2.1f);
            Vector3 At(float ph) => hub + new Vector3(Cos(ph) * 0.27f * k * wobble, (0.055f * Sin(ph + age) + 0.03f * Sin(ph * 2f + i)) * k, Sin(ph) * 0.27f * k * wobble);
            float twinkle = 0.55f + 0.45f * Sin(age * 9f + i * 3.7f);
            Vector3 head = At(phase);
            float r = (0.012f + 0.010f * Hash01(i * 5 + s.Seed)) * k;
            fx.Spark(FxSpark.Mote, At(phase - 0.34f), head, r * 0.1f, r * 0.55f, Rgb(s, 255, 226, 160, a * arrive * 0.55f), 1.1f, i, glow: 2.5f);
            fx.Spark(FxSpark.Mote, head, head, r, r, Rgb(s, 255, 244, 214, a * arrive), 1.3f + 1.2f * twinkle, i, glow: 3.2f, minPx: 1.6f);
        }
    }

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a) => Blow(fx, s, a, s.Size * 0.5f);

    static void Blow(FxBatch fx, AfflictionState s, float a, Vector2 head)
    {
        float px = s.Px, age = s.Age;
        float since = age % StunEffect.Aftershock;
        float force = age < StunEffect.Aftershock ? 1f : 0.45f;
        if (s is StunEffect.Memory { Capture: true }) fx.TakeSnapshot(3);

        // eyes knocked apart: the second image swings on a damped spring, and keeps drifting and snapping back
        float swing = (s.Calm ? 16f : 52f) * px * force * Exp(-since / 0.75f);
        float saw = since * 2.3f % 1f;
        float nystagmus = s.Calm ? 0f : (saw < 0.82f ? saw / 0.82f : 1f - (saw - 0.82f) / 0.18f) - 0.5f;
        Vector2 ghost = new(Cos(since * 9.5f) * swing + (13f + 17f * nystagmus) * px, Sin(since * 6.1f) * swing * 0.45f + 4f * px * Sin(age * 1.3f));
        float radial = force * Exp(-since / 0.45f) + 0.22f;
        float doubled = 0.55f + 0.40f * Exp(-since / 0.9f) * force;
        float imprint = since > 0.05f ? force * (s.Calm ? 0.25f : 0.55f) * Exp(-(since - 0.05f) / 0.55f) : 0f;
        Vector2 slip = new Vector2(-26f, 15f) * (px * since);

        fx.Lens(FxLens.Concuss, a, radial, doubled, d3: new(ghost.X, ghost.Y, imprint, 1f - 0.055f * Smooth(Saturate(since / 1.2f))),
                d4: new(slip.X, slip.Y, 0.34f + 0.30f * Exp(-since / 1.1f) * force, age), first: true);

        if (age < 0.5f && !s.Calm) fx.Full(FxScreen.Wash, 0xFFFFFFFF, a * 0.62f * Exp(-age / 0.09f) * s.Gate);
        if (since < 0.85f)
            fx.Full(FxScreen.Shock, 0xFFF4E8E0, a * force * (1f - since / 0.85f) * 0.85f, 17f * px, 0f, head, 40f * px + since * 1600f * px, 70f * px);
    }
}
