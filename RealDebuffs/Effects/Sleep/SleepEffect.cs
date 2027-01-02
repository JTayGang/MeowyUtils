namespace RealDebuffs.Effects;

// Sleep cannot be acted through (the game lifts it on damage), so the eyes may shut for a moment.
public sealed class SleepEffect : AfflictionEffect
{
    public override bool HasWorldHalf => false;     // the lids are all there is
    public override bool CoversInterface => true;

    public override string? HardcoreNote => "You talk in your sleep: whatever you say in chat comes out as \"zzz...\" or \"*snores*\", and others see it that way. Other commands still work.";

    public SleepEffect() : base(DebuffKind.Sleep, "Sleep", "You are falling asleep: sight blurs, heavy black eyelids slide shut, struggle open, and slide shut again.",
        PaintOrder.Sleep, "Sleep", ["sleep", "asleep", "sleepy", "drowsy", "slumber"], "region.drowse") { }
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
        // one nod: a long slide shut, a moment gone, a slow struggle open, and a heavy half-blink fighting it
        float shut = t < 3.4f ? Pow(t / 3.4f, 2.2f) : t < 3.9f ? 1f : 1f - Smooth(Saturate((t - 3.9f) / 1.2f));
        float blink = t is > 5.2f and < 6.1f ? 0.55f * Pow(Sin((t - 5.2f) / 0.9f * PI), 2f) : 0f;
        float heavy = Smooth(Saturate(age / 9f)), arrive = Smooth(Saturate(age / 1.6f));
        float open = Lerp(1.75f, Lerp(0.92f - 0.16f * heavy, -0.16f, Max(shut, blink)), arrive);

        float blur = arrive * px * (7f + 5f * heavy + 26f * Max(shut, blink));
        Vector2 slip = new Vector2(Sin(age * 0.83f) + 0.35f * Sin(age * 1.9f), 0.30f * Cos(age * 0.61f)) * (4f * px * arrive);
        fx.Lens(FxLens.Drowse, a, d3: new(slip.X, slip.Y, blur, 0f), first: true);
        fx.Lens(FxLens.Drowse, a, open, color: Rgb(s, 0, 0, 0), d4: new(age, (s.Seed & 63) * 0.11f, 0f, 1f), top: true);
    }
}
