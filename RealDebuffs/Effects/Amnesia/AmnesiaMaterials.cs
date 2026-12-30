namespace RealDebuffs.Effects;

/// What the fog murmurs as it forgets. Edit freely: lowercase letters, spaces and ' , . ! ? - only (anything else is left blank).
public static class AmnesiaWhispers
{
    public static readonly string[] Phrases =
    {
        "what was i doing", "where was i going", "it was just here", "on the tip of my tongue", "who was i talking to", "why did i come here",
        "i knew this", "wait", "what was i saying", "something important", "i was just about to", "how long have i been here",
        "the name, the name", "it's slipping away", "never mind", "what day is it", "have we met", "which button was it",
        "what was the mechanic", "who has the tether", "what was my rotation", "i had a plan", "left or right", "was i afraid",
        "hold on", "it doesn't matter", "i remember...", "no, wait", "where am i", "who am i",
        "i can't think", "something about a door", "what was it", "i'm sure i knew", "just a second ago", "forgive me, i forgot",
    };
}

/// Amnesia: milky lilac fog and pearl light over deep indigo ink.
internal static class AmnesiaColor
{
    /// Light, dim to hot: 0 = indigo ink, 0.3 = periwinkle, 0.55 = lavender, 0.78 = pearl lilac, 1 = warm pearl.
    public static readonly Palette Glow = new(
        (0.00f, 0.100f, 0.100f, 0.270f),
        (0.30f, 0.300f, 0.330f, 0.620f),
        (0.55f, 0.580f, 0.620f, 0.880f),
        (0.78f, 0.820f, 0.860f, 0.980f),
        (1.00f, 1.000f, 0.980f, 0.960f));

    /// Fog lit from within: 0 = slate indigo shadow, 0.4 = periwinkle, 0.75 = milky lilac, 1 = pearl.
    public static readonly Palette Fog = new(
        (0.00f, 0.420f, 0.430f, 0.620f),
        (0.40f, 0.660f, 0.680f, 0.860f),
        (0.75f, 0.880f, 0.890f, 0.980f),
        (1.00f, 0.990f, 0.980f, 0.990f));

    /// Script: soft cool grey, dim to light, so the words sit in the fog instead of glowing on it.
    public static readonly Palette Murmur = new(
        (0.00f, 0.300f, 0.310f, 0.350f),
        (0.30f, 0.480f, 0.490f, 0.550f),
        (0.55f, 0.640f, 0.650f, 0.710f),
        (0.78f, 0.780f, 0.790f, 0.840f),
        (1.00f, 0.900f, 0.900f, 0.930f));

    /// The shade behind script: slate grey.
    public static readonly uint MurmurInk = Pack(0.300f, 0.310f, 0.360f);

    /// Edge tint for the screen's vignette: pale lilac, so the edges bleach rather than darken.
    public static readonly uint Vignette = Pack(0.800f, 0.820f, 0.940f);
}

internal sealed class AmnesiaMaterials : IMaterialPack
{
    public IEnumerable<IMaterial> Materials { get; } = new IMaterial[]
    {
        // Milky haze: a billow of pearl and lilac, slate in its folds
        new ParticlePuff("particle.pearlfog", new[] { "pearlfog", "milk", "cloud", "clouds", "brume" },
            new ParticlePuff.Look(
                Warm: Pack(0.84f, 0.86f, 0.96f), Cool: 0, CoolSpan: 0f,
                GrowFrom: 0.80f, GrowBy: 0.28f, FadeIn: 0.20f, FadeOutAt: 0.72f,
                Alpha: 0.56f, Squash: 0.78f, Irregular: 0.30f, MinSize: 6f, Ramp: AmnesiaColor.Fog, GpuTile: true),
            new StrokeEmission(Role: PrimitiveRole.Mist,
                DensityPer100px: 0.30f,
                SpeedMin: 5f, SpeedMax: 12f,
                LifespanMin: 3.0f, LifespanMax: 5.0f,
                SizeMin: 40f, SizeMax: 80f,
                SpreadRadians: 1.4f,
                BiasVelocity: new Vector2(0f, -6f),
                PrimaryDirection: new Vector2(0f, -1f))),
        new ParticleWhisper("particle.fugue", AmnesiaColor.Murmur, AmnesiaColor.MurmurInk, AmnesiaWhispers.Phrases, "fugue", "forgotten", "oblivion", "mumbling"),
        new ParticleMote("particle.lethe", AmnesiaColor.Glow, true, "lethe", "memory", "memories", "recollections"),
    };
}

/// One frame of the winding tunnel the specks drift down (see At), and how far sight has slipped (RegionVortex).
internal sealed class VortexField : IRegionState
{
    /// Heights are px toward the viewer at 1080p (LayerCamera's); the far end is a light, the near end is past the lens.
    public const float FarHeight = -6000f, NearHeight = 700f;

    /// The wall's radius at the lens and at the far end, as fractions of the short side at the focal plane.
    public const float WallRadius = 0.90f, Narrow = 0.50f;

    /// Length of one swell of the throat: the tunnel's whole length divided by seven, so a lap never jumps.
    public const float RippleEvery = (NearHeight - FarHeight) / 7f;

    public TunnelFlight Flight = null!;
    public LayerCamera Cam;
    public float Px, Short, Time;

    /// Twist of the walls per px of height, and roll of the whole view, radians; so the arms are helices.
    public float Swirl, Roll;

    public float Breath = 1f, Alpha = 1f;

    /// 0..1: how far the slipping of sight has set in.
    public float Appear = 1f;

    float _bendPhase, _bendDir = 1f;

    public void Begin(int seed)
    {
        _bendPhase = Hash01(seed + 14) * Tau;
        _bendDir = Sign(seed + 15);
    }

    /// Where the tunnel's middle is at this height (px at 1080p): it wanders as it recedes.
    public Vector2 Bend(float hu)
    {
        float s = Math.Clamp((NearHeight - hu) / (NearHeight - FarHeight), 0f, 1.25f);
        float phi = _bendPhase + _bendDir * 0.14f * Time;
        var d = Dir(phi);
        return d * (Short * 0.16f * s * s) + new Vector2(-d.Y, d.X) * (Short * 0.04f * s * Sin(2.4f * s + 0.33f * Time + _bendPhase * 3f));
    }

    /// The wall's radius in px at this height: a funnel that narrows toward the light, swelling and easing as it passes.
    public float RadiusAt(float hu)
    {
        float funnel = Narrow + (1f - Narrow) * Pow(Flight.Near(hu), 0.6f);
        float swell = 1f + 0.035f * Sin(Tau * (hu - Flight.Travel) / RippleEvery);
        return WallRadius * Short * Breath * funnel * swell;
    }

    /// Where the point at angle theta, this fraction of the wall's radius, at height hu lands on screen, and its magnification.
    public Vector2 At(float theta, float hu, float frac, out float scale)
    {
        float a = theta + Swirl * hu + Roll, r = RadiusAt(hu) * frac;
        Vector2 b = Bend(hu);
        return Cam.Project(r * Cos(a) + b.X, r * Sin(a) + b.Y, hu * Px, out scale);
    }
}

/// Memory slipping: what was in view a moment ago is still partly there, turned very slightly. The fog and its spiral are the volume's (FogVolumeParams).
internal sealed class RegionVortex : RegionMaterial<VortexField>
{
    public override string Name => "region.vortex";

    /// The most the middle of the view is turned, radians. Small on purpose: a picture that visibly turns makes people sick.
    const float Turn = 0.045f;

    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);

    protected override void Draw(VortexField f, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha * f.Alpha;
        if (a <= 0.003f || f.Appear <= 0.01f || ctx.Gpu?.Fx is not { } fx) return;
        fx.Full(FxScreen.Lens, AmnesiaColor.Glow.Sample(0.80f), Saturate(a * 1.1f), Turn * (1f + 0.35f * Sin(ctx.Time * 0.31f)), 0f,
                (r.Min + r.Max) * 0.5f, 0.78f * f.Short * Max(0.2f, f.Appear));
    }
}
