namespace RealDebuffs.Effects;

// The simpler screen afflictions. An effect says when it is on and how the cast is going; its look turns that into Fx-layer
// drawing. Everything on screen is a closed-form function of the cast's age and seed, so there is no simulation state to step,
// reset or keep in step with the screen size. To add one: an AfflictionEffect with a status name, and an AfflictionLook.

/// What a look needs each frame.
internal sealed class AfflictionState : IRegionState
{
    public float Age, Gate, Leave;
    public int Seed;
    public Vector2 Size;
    public float Short => Min(Size.X, Size.Y);
    public float Px => PixelScale(Size);
}

/// A debuff drawn by one full-screen look, with an optional vignette.
/// A look that drains the picture (FxBatch.Drain) rewrites the game's pixels from the capture, which would undo whatever was
/// drawn before it, so its effect takes DrawsFirst.
public abstract class AfflictionEffect : SceneEffect, IHasSwappableSlots
{
    protected const int DrawsFirst = -1;

    readonly AfflictionState _state = new();
    readonly uint _vignette;
    readonly float _thickness, _strength;

    protected AfflictionEffect(DebuffKind kind, string name, string description, int drawOrder, IReadOnlyDictionary<string, float> statuses,
                               string[] keywords, string look, uint vignette = 0, float thickness = 0f, float strength = 0f)
        : base(kind, name, description, drawOrder, statuses, keywords, envelope: true)
    {
        Slots = new SwappableSlot[] { Slot.Region(RegionKind.FlatFill, "Screen look", look, hero: true) };
        _vignette = vignette; _thickness = thickness; _strength = strength;
    }

    public IReadOnlyList<SwappableSlot> Slots { get; }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        _state.Age = f.Age; _state.Gate = f.Gate; _state.Leave = f.Leave; _state.Seed = f.Seed; _state.Size = f.Size;
        float a = Saturate(f.Alpha);
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = a, Tint = _vignette, ColorOverride = f.Color, State = _state });
        if (_strength > 0f) scene.RequestVignette(_vignette, _thickness, a * _strength, priority: DrawOrder, f.Color);
    }

    protected static Dictionary<string, float> Status(string name) => new() { [name] = 1f };
}

/// Base of the looks: the Fx-layer guard and the motion they share.
internal abstract class AfflictionLook : RegionMaterial<AfflictionState>
{
    protected override void Draw(AfflictionState s, in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a > 0.002f && ctx.Gpu?.Fx is { } fx) Paint(fx, s, a);
    }

    protected abstract void Paint(FxBatch fx, AfflictionState s, float a);

    /// Thing i of a family that lives seconds, ends, and is born again elsewhere: how far through this life it is (0..1),
    /// with a seed that is new every life. Lives are staggered, so the family is never all born at once.
    protected static float Life(AfflictionState s, int i, float seconds, out int seed)
    {
        float x = s.Age / seconds + Hash01(s.Seed + i * 131);
        int n = (int)Floor(x);
        seed = unchecked(s.Seed + i * 7919 + n * 104729);
        return x - n;
    }

    /// In at the start of a life and out at its end.
    protected static float Appear(float u, float inEnd = 0.15f, float outStart = 0.70f)
        => Smooth(Saturate(u / inEnd)) * (1f - Smooth(Saturate((u - outStart) / (1f - outStart))));

    /// A ragged path from a to b (an arc, a crack): midpoints wander sideways by up to jitter px, the ends stay put.
    protected static void Jagged(Span<Vector2> pts, Vector2 a, Vector2 b, float jitter, int seed)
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

    /// One strand of light or shadow along a path, tapering from width at its root to tip times that.
    protected static void Line(FxBatch fx, FxStrip style, ReadOnlySpan<Vector2> pts, float width, float tip, uint color, float glow, float intensity, int seed)
    {
        Span<float> half = stackalloc float[pts.Length];
        Span<uint> col = stackalloc uint[pts.Length];
        for (int i = 0; i < pts.Length; i++) { half[i] = Lerp(width, width * tip, i / (float)(pts.Length - 1)); col[i] = color; }
        fx.Strand(style, pts, half, col, glow, intensity, seed, minStepPx: 1f);
    }
}
