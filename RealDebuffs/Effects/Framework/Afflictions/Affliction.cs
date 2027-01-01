namespace RealDebuffs.Effects.Framework;

// The screen-and-world afflictions. An effect says when it is on and how the cast is going; its look turns that into Fx-layer
// drawing (Fx.hlsl and Afflict.hlsl). Motion is a closed-form function of the cast's age and seed; the few effects that have to
// remember something (where the mire has been, what was on screen a moment ago) keep it in their own state class. Every look
// has two tiers: in the world when the camera and the character are known, and on the glass when they are not.

/// What a look needs each frame.
internal class AfflictionState : IRegionState
{
    public float Age, Gate, Leave, Time, Dt;
    public int Seed;
    public Vector2 Size;
    public WorldView? World;
    /// Opacity of the white flash FlashAt asked for, as the scene allowed it.
    public float Flash;
    public Vector4? Color;
    /// The camera sits in the character's head, so the model is not drawn: nothing should be hung on it.
    public bool FirstPerson;
    public float Short => Min(Size.X, Size.Y);
    public float Px => PixelScale(Size);
}

/// A debuff drawn by one full-screen look, with an optional vignette.
/// Where it sits among the others is PaintOrder's business. Within one look: grades that only hold the rim set d4.w = 1, and passes
/// on the character are drawn top, above any weather.
public abstract class AfflictionEffect : SceneEffect, IUsesWorld
{
    AfflictionState? _state;
    /// What it remembers, once it has shown.
    private protected AfflictionState? State => _state;
    readonly uint _vignette;
    readonly float _thickness, _strength;

    protected AfflictionEffect(DebuffKind kind, string name, string description, int drawOrder, IReadOnlyDictionary<string, float> statuses,
                               string[] keywords, string look, uint vignette = 0, float thickness = 0f, float strength = 0f)
        : base(kind, name, description, drawOrder, statuses, keywords, envelope: true)
    {
        Slots = [Slot.Region(RegionKind.FlatFill, "Screen look", look, hero: true)];
        _vignette = vignette; _thickness = thickness; _strength = strength;
    }

    protected AfflictionEffect(DebuffKind kind, string name, string description, int drawOrder, string status,
                               string[] keywords, string look, uint vignette = 0, float thickness = 0f, float strength = 0f)
        : this(kind, name, description, drawOrder, new Dictionary<string, float> { [status] = 1f }, keywords, look, vignette, thickness, strength) { }

    public override IReadOnlyList<SwappableSlot> Slots { get; }

    private protected virtual AfflictionState CreateState() => new();
    /// Once a frame, before the look draws: for effects that remember.
    private protected virtual void Step(AfflictionState s, in CastFrame f) { }

    /// A white flash this effect wants right now, as opacity; its look draws what it is given (AfflictionState.Flash).
    private protected virtual float FlashAt(AfflictionState s) => 0f;

    /// The character ends up wet through (EffectScene.Soaked).
    private protected virtual bool Soaks => false;

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        var s = _state ??= CreateState();
        s.Age = f.Age; s.Gate = f.Gate; s.Leave = f.Leave; s.Seed = f.Seed; s.Size = f.Size; s.Time = f.Time; s.Dt = f.Dt;
        s.World = scene.World; s.Color = f.Color;
        s.FirstPerson = s.World is { HasCamera: true, Body: { } seen } w && Vector3.Distance(w.Eye, seen[Joint.Head]) < 0.55f * seen.Girth;
        Step(s, f);
        scene.Soaked |= scene.Hardcore && Soaks && f.Age > 0.8f && f.Leave < 0.9f;
        s.Flash = scene.Flashes.Take(FlashAt(s), 0xFFFFFFFF, f.Dt);
        float a = Saturate(f.Alpha);
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = a, Tint = _vignette, ColorOverride = f.Color, State = s });
        if (_strength > 0f) scene.RequestVignette(_vignette, _thickness, a * _strength, priority: DrawOrder, f.Color);
    }
}

/// Base of the looks: the Fx-layer guard, the world helpers and the motion they share.
internal abstract class AfflictionLook : RegionMaterial<AfflictionState>
{
    protected override void Draw(AfflictionState s, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.002f || ctx.Gpu?.Fx is not { } fx) return;
        if (s.World is { HasCamera: true, Body: not null } w && (!s.FirstPerson || Weather)) InWorld(fx, s, w, w.Body!, a);
        else OnGlass(fx, s, a);
    }

    /// True for looks that are about the world around you, and so stand in first person too.
    private protected virtual bool Weather => false;

    /// The camera and the character are known.
    private protected abstract void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a);

    /// They are not: a restrained picture on the screen alone.
    private protected abstract void OnGlass(FxBatch fx, AfflictionState s, float a);

    /// A colour given as red, green, blue, unless the player chose their own for this debuff.
    private protected static uint Rgb(AfflictionState s, int r, int g, int b, float alpha = 1f)
    {
        if (s.Color is { } c) { r = (int)(Saturate(c.X) * 255f); g = (int)(Saturate(c.Y) * 255f); b = (int)(Saturate(c.Z) * 255f); }
        return Raw(r, g, b, alpha);
    }

    /// A colour that is part of the material, not the debuff's identity (paper, ash, lids).
    private protected static uint Raw(int r, int g, int b, float alpha = 1f)
        => (uint)(Saturate(alpha) * 255f + 0.5f) << 24 | (uint)b << 16 | (uint)g << 8 | (uint)r;

    /// Thing i of a family that lives seconds, ends, and is born again elsewhere: how far through this life it is (0..1),
    /// with a seed that is new every life. Lives are staggered, so the family is never all born at once.
    private protected static float Life(AfflictionState s, int i, float seconds, out int seed)
    {
        float x = s.Age / seconds + Hash01(s.Seed + i * 131);
        int n = (int)Floor(x);
        seed = unchecked(s.Seed + i * 7919 + n * 104729);
        return x - n;
    }

    /// In at the start of a life and out at its end.
    private protected static float Appear(float u, float inEnd = 0.15f, float outStart = 0.70f)
        => Smooth(Saturate(u / inEnd)) * (1f - Smooth(Saturate((u - outStart) / (1f - outStart))));

    /// A ragged path from a to b on screen: midpoints wander sideways by up to jitter px, the ends stay put.
    private protected static void Jagged(Span<Vector2> pts, Vector2 a, Vector2 b, float jitter, int seed)
    {
        Vector2 d = b - a;
        Vector2 n = d.LengthSquared() > 1e-4f ? Vector2.Normalize(new Vector2(-d.Y, d.X)) : Vector2.UnitY;
        int last = pts.Length - 1;
        for (int i = 0; i <= last; i++)
        {
            float u = i / (float)last;
            float sway = (Hash01(seed + i * 37) - 0.5f) * 2f + (Hash01(seed + i / 3 * 911) - 0.5f) * 2.5f;
            pts[i] = a + d * u + n * (sway * jitter * Sin(u * PI));
        }
    }

    /// One strand of light or shadow along a screen path, tapering from width at its root to tip times that.
    private protected static void Line(FxBatch fx, FxStrip style, ReadOnlySpan<Vector2> pts, float width, float tip, uint color, float glow, float intensity, int seed)
    {
        Span<float> half = stackalloc float[pts.Length];
        Span<uint> col = stackalloc uint[pts.Length];
        for (int i = 0; i < pts.Length; i++) { half[i] = Lerp(width, width * tip, i / (float)(pts.Length - 1)); col[i] = color; }
        fx.Strand(style, pts, half, col, glow, intensity, seed, minStepPx: 1f);
    }

    /// A direction on the unit sphere from a seed.
    private protected static Vector3 Scatter(int seed)
    {
        float y = Hash01(seed) * 2f - 1f, t = Hash01(seed + 1) * Tau, r = Sqrt(Max(0f, 1f - y * y));
        return new(Cos(t) * r, y, Sin(t) * r);
    }

    /// A random point on the skin of the body (from a capsule chosen by size), pushed out along its normal.
    private protected static Vector3 OnBody(ReadOnlySpan<Vector4> rig, int seed, float out_, out Vector3 normal)
    {
        int i = (int)(Hash01(seed) * BodyPose.Capsules) % BodyPose.Capsules;
        Vector4 a = rig[i * 2], b = rig[i * 2 + 1];
        float h = Hash01(seed + 7);
        Vector3 at = Vector3.Lerp(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), h);
        normal = Scatter(seed + 13);
        return at + normal * (Lerp(a.W, b.W, h) * out_);
    }

    private protected static Vector3 Toward(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.UnitY;
    }

    /// The point on a joint's surface that faces the camera.
    private protected static Vector3 Facing(WorldView w, Vector3 joint, float radius) => joint + Toward(joint, w.Eye) * radius;

    /// A screen rectangle holding a flat disc of the floor and the air a little above it.
    private protected static bool GroundRect(WorldView w, Vector3 centre, float radius, float up, Vector2 screen, out Vector2 lo, out Vector2 hi)
    {
        lo = new(float.MaxValue); hi = new(float.MinValue);
        int seen = 0, lost = 0;
        for (int i = 0; i < 16; i++)
        {
            float t = i * Tau / 8f;
            Vector3 p = centre + new Vector3(Cos(t) * radius, i < 8 ? -0.25f : up, Sin(t) * radius);
            if (!w.TryProject(p, screen, out var px, out _)) { lost++; continue; }
            lo = Vector2.Min(lo, px); hi = Vector2.Max(hi, px); seen++;
        }
        if (seen == 0) return false;
        if (lost > 0) { lo = Vector2.Zero; hi = screen; return true; }
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, screen);
        return hi.X > lo.X && hi.Y > lo.Y;
    }
}
