namespace RealDebuffs.Effects.Framework.Materials;

/// What an eye is like. Carried in ParticlePrimitive.Variant (see ParticleEye.Held).
public enum EyeStyle
{
    /// Pale and bloodless: a cold iris on grey sclera, a round pupil.
    Watcher = 0,
    /// A dark socket with a burning iris and a slit pupil, like eyeshine caught in torchlight.
    Feral = 1,
    /// Milk-white, the iris all but gone and the pupil a pinprick: something wearing a person.
    Hollow = 2,
    /// Veined red, a wide amber iris and a pupil blown open: it has not slept, and it has seen something.
    Bloodshot = 3,
    /// Black all through, only a thin ring of cold light where the iris was.
    Void = 4,
    /// A pale gold iris with a flat, sideways slab of a pupil.
    Goat = 5,
    /// The pupil winds away into a slowly turning spiral.
    Spiral = 6,
    /// Three small pupils circling in one iris.
    Triple = 7,
    /// A watcher with a black tear running down from it.
    Weeping = 8,
    /// Stitched shut. It never opens.
    Sewn = 9,
    /// A lidless eyeball with its nerve trailing behind it.
    Orb = 10,
}


/// A watching eye: Size = half-width px; looks at screen centre; opens by AgeRatio unless Variant holds it (see Held).
/// All of it is the GPU's: one impostor per eye whose pixels ray-cast the ball and its cornea, the iris, the lids, the skin round it and, for an orb, the nerve it hangs from
/// (see EyePixel in Gpu3D.hlsl, where every style's look lives). This only works out where the eye is, how open, where it looks and where its light comes from, and packs that.
public sealed class ParticleEye : IParticleMaterial
{
    readonly string _name;

    public ParticleEye() : this("particle.eye", "eye", "eyes", "eyeball", "eyeballs", "watcher", "watchers") { }

    /// The eye under another name (its palette is the GPU's, HysteriaColor.Glow: another palette needs a ramp slot of its own, see GpuMaterials.HauntRamp).
    internal ParticleEye(string name, params string[] words)
    {
        _name = name;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    // Variant bits: 0-7 openness (with HeldBit), 9-12 EyeStyle, 13 mirror, 14-19 haze (0..63), 20-24 straight-out gaze (0..31).
    const int HeldBit = 0x100;
    const int StyleShift = 9, StyleMask = 0xF, MirrorBit = 1 << 13, HazeShift = 14, HazeMask = 0x3F, ForwardShift = 20, ForwardMask = 0x1F;

    /// An eye whose lids the effect drives itself (0 shut, 1 wide); haze (0..1) is the dusty air in front of it.
    public static int Held(float open, EyeStyle style = EyeStyle.Watcher, bool mirror = false, float haze = 0f, float forward = 0f)
        => (int)(255f * Saturate(open)) | HeldBit | ((int)style << StyleShift) | (mirror ? MirrorBit : 0) | ((int)(63f * Saturate(haze)) << HazeShift) | ((int)(31f * Saturate(forward)) << ForwardShift);

    /// What Held packed, for another eye that takes the same.
    internal static void Read(in ParticlePrimitive p, out float open, out EyeStyle style, out bool mirror, out float forward)
    {
        style = (EyeStyle)((p.Variant >> StyleShift) & StyleMask); mirror = (p.Variant & MirrorBit) != 0; forward = ((p.Variant >> ForwardShift) & ForwardMask) / 31f;
        open = (p.Variant & HeldBit) != 0 ? (p.Variant & 0xFF) / 255f : Smooth(p.AgeRatio / 0.16f) * (1f - Smooth((p.AgeRatio - 0.80f) / 0.20f));
    }

    public void Draw(in ParticlePrimitive p, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        float k = p.Brightness * ctx.Alpha;
        float w = p.Size;
        if (gpu is not { Ready: true } || k <= 0.004f || w <= 2.5f) return;

        var style = (EyeStyle)((p.Variant >> StyleShift) & StyleMask);
        float open = (p.Variant & HeldBit) != 0
            ? (p.Variant & 0xFF) / 255f
            : Smooth(p.AgeRatio / 0.16f) * (1f - Smooth((p.AgeRatio - 0.80f) / 0.20f));
        if (style == EyeStyle.Sewn) open = 0f;
        bool mirror = (p.Variant & MirrorBit) != 0;
        float haze = ((p.Variant >> HazeShift) & HazeMask) / 63f;
        float forward = ((p.Variant >> ForwardShift) & ForwardMask) / 31f;

        // The only light is at the tunnel's far end (screen centre): eyes are lit from there and look toward it.
        Vector2 toMid = new Vector2(ctx.ScreenW * 0.5f, ctx.ScreenH * 0.5f) - p.DrawPos;
        float len = toMid.Length();
        Vector2 toLight = len > 1f ? toMid / len : new Vector2(0f, -1f);

        // Screen directions in the eye's own frame (x along its opening, y down), which is the frame the shader works in.
        float cos = Cos(p.Rotation), sin = Sin(p.Rotation);
        Vector2 Local(Vector2 d) => new(d.X * cos + d.Y * sin, -d.X * sin + d.Y * cos);
        Vector2 light = Local(toLight);
        Vector3 light3 = Vector3.Normalize(new(light.X, light.Y, 0.45f));   // from the tunnel's lit end, a little toward you

        float time = ctx.Time + Hash01(p.Seed + 5) * Tau;
        Vector2 gaze = Vector2.Zero, toward = Vector2.Zero;   // gaze in w, in the eye's frame
        if (style == EyeStyle.Orb)
        {
            // It faces you, iris leaning toward screen centre; its nerve trails back the way it came. (When something is being shown the iris comes round to face straight out.)
            toward = Local(toLight);
            int glance = (int)(time * 1.3f);
            Vector2 jitter = new Vector2(Hash01(p.Seed * 3 + glance * 17) - 0.5f, Hash01(p.Seed * 5 + glance * 29) - 0.5f) * 0.10f;
            gaze = (toward * 0.30f + jitter) * (1f - forward);
        }
        else if (open >= 0.06f)
        {
            // Gaze: toward screen centre with the odd glance; when something is shown, straight out at you.
            Vector2 lookDir = light;
            int glance = (int)(ctx.Time * 1.3f + Hash01(p.Seed) * 10f);
            lookDir.X += (Hash01(p.Seed * 3 + glance * 17) - 0.5f) * 0.30f;
            lookDir.Y += (Hash01(p.Seed * 5 + glance * 29) - 0.5f) * 0.20f;
            gaze = new Vector2(Math.Clamp(lookDir.X * 0.30f, -0.40f, 0.40f), Math.Clamp(lookDir.Y * 0.15f, -0.09f, 0.09f) * open) * (1f - forward);
        }

        // Eyes sit in the order they were drawn: later ones nearer, as the painter's order had it.
        if (gpu.EyeMeshReady && style != EyeStyle.Orb)   // an orb's nerve is still the impostor's (the mesh has the globe, not the nerve yet)
        {
            // A real 3D eye (VSEyeMesh): a globe with the cornea's dome, lids with a margin, the skin round them, lashes. The gaze is the globe's own turn in its head; the lights are in the eye's frame.
            const bool orb = false;
            float yaw = MathF.Asin(Math.Clamp(gaze.X, -0.95f, 0.95f)), pitch = MathF.Asin(Math.Clamp(-gaze.Y, -0.95f, 0.95f));   // the shader's y is up, the eye frame's down
            Vector3 key = Vector3.Normalize(new(-0.35f, -0.55f, 0.76f));
            Vector3 keyEye = new(key.X * cos + key.Y * sin, -key.X * sin + key.Y * cos, key.Z);                                    // the studio key, into the eye's frame
            gpu.AddEyeMesh(new(p.DrawPos, gpu.TubeCount * GpuBatch.LayerPx + gpu.SolidCount * 2f + gpu.RibbonCount * 0.25f), w * 1.04f, p.Rotation, mirror, (int)style, open, k, haze, yaw, pitch, orb, light3, keyEye, p.Seed);
            gpu.PlaceOnce();
            return;
        }
        int group = gpu.SharedGroup(ColorOverrideParams);
        gpu.AddEye(new(p.DrawPos, gpu.TubeCount * GpuBatch.LayerPx + gpu.SolidCount * 2f + gpu.RibbonCount * 0.25f + gpu.EyeDepth), w, p.Rotation, (int)style, open, k, haze, forward, gaze, light3, toward, mirror, p.Seed, time, w / ctx.ScreenScale, ctx.ScreenScale, group);
        gpu.PlaceOnce();
    }

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    // As a stroke emitter: small eyes opening along the line, watching, and closing again.
    static readonly StrokeEmission[] Shed =
    {
        new(Role: PrimitiveRole.Eye,
            DensityPer100px: 0.16f,
            SpeedMin: 3f, SpeedMax: 10f,
            LifespanMin: 2.2f, LifespanMax: 4.0f,
            SizeMin: 9f, SizeMax: 17f,
            SpreadRadians: 1.4f,
            BiasVelocity: new Vector2(0f, -5f),
            PrimaryDirection: new Vector2(0f, -1f)),
    };
}
