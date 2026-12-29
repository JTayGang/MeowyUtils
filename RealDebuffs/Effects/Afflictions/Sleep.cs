namespace RealDebuffs.Effects;

// Sleep cannot be acted through (the game lifts it on damage), so the lids may come well down; the middle never closes fully.
public sealed class SleepEffect : AfflictionEffect
{
    public SleepEffect() : base(DebuffKind.Sleep, "Sleep", "Your own eyelids grow heavy: sight doubles and blurs, the lids slide shut, you jerk awake, and they slide again.",
        11, Status("Sleep"), ["sleep", "asleep", "sleepy", "drowsy", "slumber"], "region.drowse") { }
}

internal sealed class RegionDrowse : AfflictionLook
{
    public override string Name => "region.drowse";

    const float Nod = 6.4f;

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a) => OnGlass(fx, s, a);

    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        float px = s.Px, age = s.Age;
        float t = age % Nod;
        // one nod: a long slide, a moment fully gone, the jerk awake, two quick blinks fighting it
        float slide = t < 3.6f ? Pow(t / 3.6f, 2.2f) : t < 4.15f ? 1f : t < 4.40f ? 1f - Smooth((t - 4.15f) / 0.25f) : 0f;
        float blink = s.Calm ? 0f : Max(Bump(t, 4.75f, 0.13f), Bump(t, 5.20f, 0.17f) * 0.85f);
        float heavy = Smooth(Saturate(age / 9f));
        float jolt = s.Calm ? 0f : t > 4.15f && t < 4.9f ? Exp(-(t - 4.15f) * 6f) * Sin((t - 4.15f) * 26f) : 0f;
        float depth = s.Calm ? 0.55f : 1f;
        float arrive = Smooth(Saturate(age / 1.4f));

        float upper = arrive * (0.070f + 0.050f * heavy) + depth * (0.25f * slide + 0.24f * blink);
        float lower = arrive * (0.035f + 0.030f * heavy) + depth * (0.13f * slide + 0.10f * blink);
        float sleepy = Saturate(0.35f + 0.65f * slide + 0.3f * heavy);
        Vector2 drift = new(Sin(age * 0.83f) + 0.35f * Sin(age * 1.9f), 0.30f * Cos(age * 0.61f));
        drift = drift * ((s.Calm ? 4f : 11f) * px * sleepy * arrive) + new Vector2(0f, jolt * 26f * px);

        Vector4 sight = new(drift.X, drift.Y, arrive * (0.18f + 0.62f * sleepy), arrive * (0.12f + 0.34f * slide));
        float roll = (s.Seed & 63) * 0.11f;
        fx.Lens(FxLens.Drowse, a, upper, lower, d3: sight, d4: new(age, roll, 0.75f, 0f), first: true);
        fx.Lens(FxLens.Drowse, a, upper, lower, d3: sight, d4: new(age, roll, 0.75f, 1f), top: true);

        static float Bump(float t, float at, float len) => t > at && t < at + len ? Sin((t - at) / len * PI) : 0f;
    }
}
