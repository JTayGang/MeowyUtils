namespace RealDebuffs.Effects.Framework;

/// Packs one viscous-liquid particle for the GPU, for every ParticleGoop. A drop is a surface of revolution about its axis: the shader (VSDrop, DropRadius in Gpu3D.hlsl)
/// gives it its radius at each distance along it in closed form and shades it per pixel, glints included, so this only works out the shape's few numbers.
/// There is no mesh and no level of detail here: a speck, a dot and a full bead are the same record.
internal static class GoopDraw
{
    const float MinRadius = 0.45f;  // a thread thinner than this still draws as a hairline
    const float SpeckBelow = 1f;    // radius under this: a streak, drawn as a teardrop with a long tail

    /// ParticlePrimitive.Variant for a droplet too small to be worth a shape of its own: a streak with a glint.
    public const int Speck = 1;

    /// Variant for a drop in free fall: wobbles long and flat, rounds and flattens with speed, keeps its liquid's tail (needs Age).
    public const int Free = 2;

    /// Everything about how this particle is coloured and sized, resolved once.
    struct Look
    {
        public LiquidSpec Spec;
        public LiquidPhysics Phys;
        public float Scale, Alpha, Feather, Z;
        public int Group;
    }

    public static void Draw(ImDrawListPtr dl, in ParticlePrimitive p, Liquid liquid, in MaterialContext ctx)
    {
        var gpu = ctx.Gpu;
        float alpha = p.Brightness * ctx.Alpha;
        float rb = p.Size;
        if (gpu is not { Ready: true } || alpha <= 0.01f || rb < (p.Variant == Speck ? 0.3f : 0.5f)) return;

        var look = new Look
        {
            Spec = liquid.Look,
            Phys = liquid.Phys,
            Scale = Max(ctx.ScreenScale, 0.25f),
            Alpha = alpha > 1f ? 1f : alpha,
            Feather = Max(0.8f, ctx.ScreenScale * 0.9f),
            Group = gpu.SharedGroup(ColorOverrideParams),
            Z = gpu.TubeCount * GpuBatch.LayerPx + gpu.SolidCount * 2f + gpu.DropCount * 0.25f,   // drawn later is nearer, as the painter's order had it
        };

        if (p.Variant == Speck) { SpeckDraw(gpu, in p, in look); gpu.PlaceOnce(dl); return; }

        bool threaded = p.Tether > 0.001f;
        bool attached = threaded && Vector2.DistanceSquared(p.ThreadEnd, p.Position) < 0.25f;

        if (attached)
        {
            Pendant(gpu, in p, in look);
            gpu.PlaceOnce(dl);
            return;
        }
        if (threaded) Stub(gpu, in p, in look);
        if (rb < SpeckBelow) SpeckDraw(gpu, in p, in look);
        else if (p.Variant == Free) FreeDrop(gpu, in p, in look);
        else Bead(gpu, in p, in look);
        gpu.PlaceOnce(dl);
    }

    /// A flying droplet at a few pixels: a streak with a pip at its head.
    static void SpeckDraw(GpuBatch gpu, in ParticlePrimitive p, in Look look)
    {
        float rb = p.Size, speed = p.Velocity.Length();
        Vector2 d = speed > 1e-2f ? p.Velocity / speed : Vector2.UnitY;
        float tail = Min(speed * (1f / 120f), rb * 9f) + rb * 0.6f;  // half a frame of travel
        float w = Max(rb, 0.6f) + look.Feather * 0.4f;
        Teardrop(gpu, in look, p.Position, d, w * 1.15f, w, tail, 1f);
    }

    /// A drop hanging from the surface by a neck: anchor -> flare -> neck -> bead.
    static void Pendant(GpuBatch gpu, in ParticlePrimitive p, in Look look)
    {
        Vector2 a = p.Anchor;
        Vector2 toBead = p.Position - a;
        float len = toBead.Length();
        Vector2 d = len > 1e-3f ? toBead / len : Vector2.UnitY;

        float rb = p.Size;
        float rn = Max(MinRadius, rb * p.Tether);
        float stretch = Saturate(len / (rb * 4.5f));
        float hb = rb * (1f + 0.30f * stretch);  // bead half-length: a hanging drop is pear-shaped, longer than wide
        float rTop = Min(rb * 0.95f, rn + rb * 0.42f);  // where it clings, the neck flares into a meniscus

        gpu.AddDrop(new GpuBatch.DropSpec
        {
            Start = a, Dir = d, Z = look.Z, Radius = rb, Alpha = look.Alpha, Mode = GpuBatch.DropPendant, Group = look.Group,
            Shape = new(len, hb, rn, rTop), AttachFade = Max(1.5f, rTop * 1.3f), BeadAt = len, HalfLen = hb, Liquid = look.Spec,
        });
    }

    /// A free bead: a sphere that elongates into a teardrop along its direction of travel.
    static void Bead(GpuBatch gpu, in ParticlePrimitive p, in Look look)
    {
        float rb = p.Size;
        float speed = p.Velocity.Length();
        Vector2 d = speed > 1e-2f ? p.Velocity / speed : Vector2.UnitY;

        float sigma = Math.Clamp(speed / 900f, 0f, 1.4f);
        float a = rb * (1f + 0.32f * sigma);  // half-length of the bead along the axis
        float tail = rb * (0.35f + 1.9f * sigma);
        Teardrop(gpu, in look, p.Position, d, a, rb, tail, 1f);
    }

    /// A drop in free fall: wobbles long to flat at its own pace (thick liquid soon stops), big fast ones squash, the release tail draws back in.
    static void FreeDrop(GpuBatch gpu, in ParticlePrimitive p, in Look look)
    {
        float rb = p.Size, speed = p.Velocity.Length(), age = p.Age, scale = look.Scale;
        Vector2 d = speed > 1e-2f ? p.Velocity / speed : Vector2.UnitY;
        float h1 = Hash01(p.Seed * 7 + 1), h2 = Hash01(p.Seed * 7 + 2), h3 = Hash01(p.Seed * 7 + 3), h4 = Hash01(p.Seed * 7 + 4), h5 = Hash01(p.Seed * 7 + 5);
        var ph = look.Phys;
        float big = Smooth(rb / (6f * scale));

        float freq = Lerp(9f, 4f, big);  // Hz: small drops ring faster
        float ring = Lerp(1.2f, 0.07f, Pow(ph.Viscosity, 0.6f));  // seconds the ringing lasts
        float wobble = (0.10f + 0.40f * h1) * Exp(-age / ring) * Cos(Tau * (freq * age + h2));
        float fast = Min(1f, speed / (2400f * scale));
        float flat = 0.10f * Smooth(rb / (7f * scale)) * fast;
        float blur = 0.58f * Pow(h5, 1.4f) * fast * (1f - 0.35f * big);  // fast drops are drawn stretched along their travel, each by its own amount

        float q = Math.Clamp((1f + wobble) * (1f + blur) - flat, 0.74f, 1.9f);  // long axis over short; the volume stays that of a sphere of radius rb
        float b = rb / Cbrt(q), a = b * q;

        float st = ph.Stringiness;
        float keep = Smooth(0.55f, 1f, h3);  // zero for most; some drops stay teardrops, each with its own length of tail
        float tail = rb * ((0.5f + 2.2f * st) * (0.5f + h3) * Exp(-age / (0.07f + 0.25f * st)) + (1.1f * st + 1.7f * keep) * Min(1f, speed / (900f * scale)));

        var lk = look;
        lk.Alpha *= 0.84f + 0.16f * h4;
        Teardrop(gpu, in lk, p.Position, d, a, b, tail, Smooth(tail / (1.3f * rb)));  // a short tail is thin too, so it fades out instead of leaving a nub
    }

    /// A bead of half-length a and radius rb along d, drawing out into a pointed tail behind it.
    static void Teardrop(GpuBatch gpu, in Look look, Vector2 at, Vector2 d, float a, float rb, float tail, float tailW)
    {
        float sc = tail + a;  // axis distance from the tail tip to the bead's centre
        gpu.AddDrop(new GpuBatch.DropSpec
        {
            Start = at - d * sc, Dir = d, Z = look.Z, Radius = rb, Alpha = look.Alpha, Mode = GpuBatch.DropTeardrop, Group = look.Group,
            Shape = new(sc, a, tailW, 0f), AttachFade = 0f, BeadAt = sc, HalfLen = a, Liquid = look.Spec,
        });
    }

    /// The stub of a thread whose drop has fallen away: flared at the anchor, rounded off at the free end.
    static void Stub(GpuBatch gpu, in ParticlePrimitive p, in Look look)
    {
        Vector2 toEnd = p.ThreadEnd - p.Anchor;
        float len = toEnd.Length();
        if (len < 1.2f) return;
        float rs = Max(MinRadius, p.Size * p.Tether);
        float rTop = rs * 1.7f;

        gpu.AddDrop(new GpuBatch.DropSpec
        {
            Start = p.Anchor, Dir = toEnd / len, Z = look.Z, Radius = 0f, Alpha = look.Alpha, Mode = GpuBatch.DropStub, Group = look.Group,   // no bead, so no glint
            Shape = new(len, rs, rTop, 0f), AttachFade = Max(1.5f, rTop * 1.3f), Liquid = look.Spec,
        });
    }
}

/// The keyframed pendant a ceiling seep hangs (LiquidField): when it lets go, and its shape at swell q.
internal static class PendantKeys
{
    public const float RestEnd = 0.10f, PinchAt = 0.86f;

    /// The drop at q (0..1 through its swell): bead radius, how far it hangs, and the neck's thickness as a fraction of the bead.
    public static void Shape(float q, float rMax, float lMax, float stringiness, out float rb, out float len, out float neck)
    {
        rb = rMax * (0.40f + 0.60f * Sqrt(q));
        len = rb * 0.45f + lMax * Pow(q, 2.4f);
        neck = Lerp(0.66f, 0.10f + 0.10f * (1f - stringiness), Pow(q, 1.4f));
    }
}
