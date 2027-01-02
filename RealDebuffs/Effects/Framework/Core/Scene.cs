namespace RealDebuffs.Effects.Framework;

/// Slot key; values are pinned (they seed particle randomness), so use an unused number. [Fallback] names the particle for an empty slot.
public enum PrimitiveRole
{
    MainStroke = 0,

    Spark = 3,
    [Fallback("particle.ember")] Ember = 7,
    [Fallback("particle.snowflake")] Snowflake = 10,
    [Fallback("particle.snow")] Snow = 11,
    [Fallback("particle.smoke")] Smoke = 18,
    [Fallback("particle.cinder")] Cinder = 19,
    [Fallback("particle.dust")] Dust = 20,
    [Fallback("particle.flake")] Flake = 21,
    [Fallback("particle.fibre")] Fibre = 22,
    [Fallback("particle.glint")] Glint = 23,
    [Fallback("particle.mist")] Mist = 24,
    [Fallback("particle.slime")] Goop = 25,
    [Fallback("particle.rune")] Rune = 26,
    Inscription = 27,
    Halo = 28,
    [Fallback("particle.mote")] Mote = 29,
    [Fallback("particle.miasma")] Miasma = 30,
    [Fallback("particle.arc")] Arc = 31,
    [Fallback("particle.thunderhead")] Haze = 32,
    [Fallback("particle.flare")] Flash = 33,
    Edge = 34,
    [Fallback("particle.candle")] Candle = 35,
    Horn = 36,
    [Fallback("particle.eye")] Eye = 37,
    Trail = 38,
    [Fallback("particle.whisper")] Whisper = 39,
    [Fallback("particle.shard")] Shard = 40,
}

[AttributeUsage(AttributeTargets.Field)]
public sealed class FallbackAttribute(string material) : Attribute
{
    public string Material { get; } = material;
}

/// Which half of an effect is shown: what is on the screen, what stands in the world, or both.
public enum Shown : sbyte { Screen = -1, Both = 0, World = 1 }

public struct StrokePrimitive
{
    public DebuffKind Owner;
    public StrandPath Path;
    public PrimitiveRole Role;
    public Vector4? ColorOverride;
    public float Reveal, WidthHint, Brightness, TipFlare;
    public int   Seed;
    public float Phase;
    public bool  FlushStart;
    /// It lies along something in the world, not on the glass.
    public bool  InWorld;

    // optional hints; zero is neutral

    /// The path is a closed loop (last point == first), so repeating elements (links, beads) wrap cleanly.
    public bool  Closed;

    /// 0 = at the focal plane (crisp, full contrast); 1 = far (hazier, softer, shorter shadow).
    public float Depth;

    /// 0..1: how hard the strand is being shaken right now (decays after an impact or a tug).
    public float Agitation;

    /// 0 = shed along the whole strand; above 0, trickles only spawn within this many px (at 1080p) of a screen edge.
    public float EmitEdgeReach;

    /// 0 = unrestricted; above 0, trickles only spawn within this arc distance (px at 1080p) of either end.
    public float EmitEndReach;

    /// Rotation about the strand's axis at its middle, radians (zero at anchored ends).
    public float Twist;

    /// 0 = solid; above 0, dashed, this many px (at 1080p) from the start of one dash to the next.
    public float Dash;

    /// Where a bolt of current races along the strand: 0 at the start, 1 at the end (needs SurgeGain above 0).
    public float SurgeAt;

    /// How brightly that surge lights the strand: 0 none, ~1 a clear run, 2+ blinding.
    public float SurgeGain;

    /// How far toward the viewer each point of Path is (px), for a strand that winds round others; and how open to the light it is there, 0..1. Null: flat, and open.
    public float[]? Lift, Open;

    /// False when there is nothing worth drawing (under two points, too faint or too little revealed); otherwise the alpha and reveal.
    public readonly bool Visible(in MaterialContext ctx, out float alpha, out float reveal)
    {
        alpha = Brightness * ctx.Alpha;
        reveal = Saturate(Reveal);
        return !(Path.Count < 2 || alpha <= 0.004f || reveal <= 0.001f);
    }
}

public struct ParticlePrimitive
{
    public DebuffKind Owner;
    public Vector2 Position, Velocity;
    public Vector4? ColorOverride;
    public float AgeRatio, Size, Brightness, Sway;
    public int   Seed;

    public PrimitiveRole Role;

    /// Forces this particle to render with a specific material name, bypassing role lookup.
    public string? MaterialName;

    /// Material-defined sub-kind. particle.ember uses it for flame layers; particle.fibre uses 1 hemp, 2 manila, 3 tarred (0 keeps its generic palette).
    public int Variant;

    /// Render-time SpriteFog subdivision selected by SceneRenderer; 0 means use the material's standalone default.
    internal byte FogSubdivision;

    /// Set by an effect whose fog is a volume (Amnesia, Charm, Frost): the slab this billow belongs to. When the GPU can march it, the slab draws once, in place of every billow carrying it; otherwise each billow draws as a sprite.
    internal FogVolumeParams? Volume;

    /// Position with the horizontal sway applied: where the particle is actually drawn.
    public readonly Vector2 DrawPos => new(Position.X + Sway, Position.Y);

    /// Which way the particle's own "up" points, in radians clockwise from screen-up.
    public float Rotation;

    /// Seconds since it came loose, for materials that animate a free particle's shape (Goop's Free variant).
    public float Age;

    // Optional thread. Zero is neutral, so a particle that never sets these draws as it always did.

    /// Filament thickness joining the particle to a point it is attached to
    public float Tether;

    /// The thread's fixed end in screen px, where it clings to the surface (read only when Tether is above 0).
    public Vector2 Anchor;

    /// The thread's free end: equals Position while attached
    public Vector2 ThreadEnd;

    /// Set when the particle belongs to a stroke (identified by owner and HostSeed).
    public bool HasHost;
    public int  HostSeed;

    /// Drawn right after the regions and before every stroke, so fog lies over it.
    public bool BelowVeil;

    /// Distance along the view in yalms when the particle has a place in the world (WorldAura.Place): nearer things then hide its sprites. 0 is on the glass.
    public float ViewDepth;

    /// Script in the world: where the phrase hangs, and one x-height along its line and up it, yalms. Used when ViewDepth is set.
    public Vector3 WorldAt, WorldRight, WorldUp;
}

public struct RegionPrimitive
{
    public DebuffKind Owner;
    public Vector2 Min, Max;
    public Vector4? ColorOverride;
    public uint Tint;
    public float Alpha;
    public bool Top, Bottom, Left, Right;

    /// Optional effect-built data too large for a primitive; materials ignore state they don't recognise.
    public IRegionState? State;

    public readonly bool HasEdge => Top || Bottom || Left || Right;

    public readonly RegionKind Kind => HasEdge ? RegionKind.EdgeGlow : RegionKind.FlatFill;
}

/// A coat to draw right after its host stroke: the film of matter lying on it.
public struct CoatPrimitive
{
    public DebuffKind Owner;
    public int HostSeed;
    public Coat Coat;
    public float Alpha;
    public Vector4? ColorOverride;
}

/// A one-frame impact: the effect says where and how hard; the stroke material decides what it throws.
public struct ImpactPrimitive
{
    public DebuffKind Owner;

    /// The owner's stroke role whose material should answer (almost always MainStroke).
    public PrimitiveRole StrokeRole;

    public Vector2 Position;

    /// Unit vector debris is thrown along (typically away from the surface that was hit).
    public Vector2 Direction;

    /// 0..1. Scales how much is thrown, and how hard.
    public float Strength;

    public float Brightness;
    public int   Seed;
    public Vector4? ColorOverride;

    /// The struck stroke's own seed, so debris can match its per-stroke look.
    public int? StrokeSeed;
}

public struct VignetteRequest
{
    public bool  Active;
    public uint  Tint;
    public float ThicknessFrac, Alpha;
    public int   Priority;
    public Vector4? ColorOverride;

    /// Drawn over the regions instead of under them (so a region can sit behind the vignette).
    public bool  Over;
}

/// Context passed to every material Draw call.
public readonly struct MaterialContext
{
    public readonly float Time, ScreenScale, Alpha;
    public readonly int   ScreenW, ScreenH;
    public readonly GpuBatch? Gpu;  // where GPU materials pack their geometry; null draws nothing for them

    public MaterialContext(float time, float screenScale, float alpha, int screenW, int screenH, GpuBatch? gpu = null)
    {
        Time = time; ScreenScale = screenScale; Alpha = alpha; ScreenW = screenW; ScreenH = screenH; Gpu = gpu;
    }

    public float ShortSide => ScreenW < ScreenH ? ScreenW : ScreenH;
}

/// Base of every material; NaturalLanguageWords are what a "made of X" phrase can select (empty = none).
public interface IMaterial
{
    string Name { get; }
    string[] NaturalLanguageWords => [];
}

/// A stroke drawn in passes with a coat between them, so the host's own parts cover and uncover the coat.
public interface ICoatLayeredHost : IStrokeMaterial
{
    /// True if this host draws that coat itself (then it must, in DrawWithCoat); false leaves it drawn over the finished stroke.
    bool Layers(Coat coat);

    /// Draws the stroke and, at the right points of its own order, the coat.
    void DrawWithCoat(in StrokePrimitive s, in MaterialContext ctx, Coat coat, float alpha);

    /// True for a coat that is another chart of the same stroke as layered, read while drawing that one (via Coat.Siblings) and not drawn on its own.
    bool Carries(Coat coat, Coat layered) => false;
}

public interface IStrokeMaterial : IMaterial
{
    void Draw(in StrokePrimitive s, in MaterialContext ctx);

    /// What it sheds along its strokes: a steady trickle, free-flying or path-following.
    ReadOnlySpan<StrokeEmission> Emissions => ReadOnlySpan<StrokeEmission>.Empty;

    /// What it throws when hit (EffectScene.AddImpact); each entry spawns independently, empty = nothing.
    ReadOnlySpan<ImpactEmission> ImpactEmissions => ReadOnlySpan<ImpactEmission>.Empty;

    /// Strand radius in px at arc length arc, so a drip finds the surface, not the centreline.
    float RadiusAt(in StrokePrimitive s, float arc, float shortSide) => Max(1f, s.WidthHint * 0.5f);

    /// False where a strand can't hold a drip, such as a tapered end with no surface left to hang from.
    bool CanDripAt(in StrokePrimitive s, float arc, float shortSide) => true;
}

public interface IParticleMaterial : IMaterial
{
    void Draw(in ParticlePrimitive p, in MaterialContext ctx);

    /// Emissions this material contributes as a stroke emitter; empty means it can't be one.
    ReadOnlySpan<StrokeEmission> Emissions => ReadOnlySpan<StrokeEmission>.Empty;

    /// True for matter that clings to or falls from a strand (slime, blood): drawn right after its host stroke.
    bool DrawsWithHost => false;
}

public interface IRegionMaterial : IMaterial
{
    void Draw(in RegionPrimitive r, in MaterialContext ctx);
}

/// Effect-built data a region material draws from; carried by RegionPrimitive.State.
public interface IRegionState { }

/// A region material that draws a specific state type and skips regions carrying anything else.
public abstract class RegionMaterial<TState> : IRegionMaterial where TState : class, IRegionState
{
    public abstract string Name { get; }

    public void Draw(in RegionPrimitive r, in MaterialContext ctx)
    {
        if (r.State is TState state) Draw(state, in r, in ctx);
        else DrawWithoutState(in r, in ctx);
    }

    protected abstract void Draw(TState state, in RegionPrimitive r, in MaterialContext ctx);

    /// What a region without this state draws; nothing by default.
    protected virtual void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) { }

    /// The region's rectangle in its tint, for materials that degrade to a plain fill.
    protected static void FlatFill(in RegionPrimitive r, in MaterialContext ctx)
    {
        float a = r.Alpha * ctx.Alpha;
        if (a <= 0.001f || ctx.Gpu is not { Ready: true } gpu) return;
        uint c = WithAlpha(r.Tint, a);
        MeshBuilder.Scratch.Grid(1, 1, [r.Min, new(r.Max.X, r.Min.Y), new(r.Min.X, r.Max.Y), r.Max], [c, c, c, c]);
        MeshBuilder.Scratch.Flush(gpu.Under);
    }
}

/// Variants of a material family; packs are found by reflection like any material.
public interface IMaterialPack
{
    IEnumerable<IMaterial> Materials { get; }
}

/// One thing a stroke material (or a particle material used as a stroke emitter) sheds along its length.
public readonly record struct StrokeEmission(
    PrimitiveRole Role,
    float DensityPer100px,
    float SpeedMin,
    float SpeedMax,
    float LifespanMin,
    float LifespanMax,
    float SizeMin,
    float SizeMax,
    float SpreadRadians,
    Vector2 BiasVelocity,
    Vector2? PrimaryDirection = null,
    Vector2 Gravity = default,
    StrokeFlowOptions? Flow = null,
    string? RenderMaterial = null,
    float ClusterWindowSeconds = 0f,
    float ClusterConeRadians = 0f,
    CoatOptions? Coat = null)
{
    /// A coat: the matter clings to the strand, runs, pools and lets go (see Coat); only the role and options matter.
    public static StrokeEmission Coated(PrimitiveRole role, float supply = 1f, float clump = 0.6f, float skin = 1f) =>
        new(role, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, Vector2.Zero, Coat: new CoatOptions(supply, clump, skin));
}

/// How an emission loads its strand: supply multiplier, patchiness (0 even, 1 clumped), thin-skin coverage (0 none; glossy hosts want little).
public readonly record struct CoatOptions(float Supply = 1f, float Clump = 0.6f, float Skin = 1f);

/// One burst a stroke material throws when hit.
public readonly record struct ImpactEmission(
    PrimitiveRole Role,
    int CountMin,
    int CountMax,
    float SpeedMin,
    float SpeedMax,
    float LifespanMin,
    float LifespanMax,
    float SizeMin,
    float SizeMax,
    float ConeRadians,
    Vector2 Gravity = default,
    string? RenderMaterial = null);

/// The path-following half of a stroke emission.
public readonly record struct StrokeFlowOptions(
    float Share,
    float SpeedMin,
    float SpeedMax,
    float WobbleAmplitude,
    float WobbleFrequencyHz,
    float ObstacleSpacingPx,
    float LateralOffsetFrac);

public sealed class EffectScene
{
    public readonly List<StrokePrimitive>   Strokes   = new(256);
    public readonly List<ParticlePrimitive> Particles = new(2048);
    public readonly List<RegionPrimitive>   Regions   = new(64);
    public readonly List<ImpactPrimitive>   Impacts   = new(8);
    public readonly List<CoatPrimitive>     Coats     = new(16);
    public readonly GpuBatch                Gpu       = new();

    /// Display size in pixels, set by the host each frame. Zero means unknown.
    public Vector2 ScreenSize;

    /// The camera and the local character's body, set by the host before effects emit. Null when unknown.
    public WorldView? World;

    /// What this frame's full-screen flashes may still use, shared by every effect (see FlashLimiter).
    public readonly FlashLimiter Flashes = new();

    /// What has hold of the character's limbs this frame, for the host to pose the body by (nothing, unless an effect says so).
    public readonly Anatomy.BodyHold Hold = new();

    /// The icons on the game's hotbars, for an effect that covers them (IUsesHotbar); empty unless one may.
    public readonly List<HotbarSlot> Hotbar = new();

    /// The character is wet through this frame; the host may have the game show them so.
    public bool Soaked;

    /// Resolves slots to materials under this frame's overrides, for the renderer, the shed and effects whose physics depends on a slot.
    public readonly MaterialResolver Materials = new();

    /// The material overrides in force this frame; replace the instance to change them.
    public IReadOnlyDictionary<string, string>? Overrides
    {
        get => Materials.Overrides;
        set => Materials.Overrides = value;
    }

    IReadOnlyDictionary<DebuffKind, Vector4>? _modifierColors;
    Vector4?[] _modColor = [];
    ulong[] _modRoles = [];

    /// Second colour per effect for its modifier layer; absent means the effect's colour. Replace the instance to change it.
    public IReadOnlyDictionary<DebuffKind, Vector4>? ModifierColors
    {
        get => _modifierColors;
        set
        {
            if (ReferenceEquals(value, _modifierColors)) return;
            _modifierColors = value;
            if (value is null || value.Count == 0) { _modColor = []; _modRoles = []; return; }

            int size = (int)value.Keys.Max() + 1;
            _modColor = new Vector4?[size];
            _modRoles = new ulong[size];
            foreach (var kv in value)
            {
                _modColor[(int)kv.Key] = kv.Value;
                if (EffectRegistry.ModifierFor(kv.Key) is { } slot) _modRoles[(int)kv.Key] = 1UL << (int)slot.Role;
            }
        }
    }

    /// The modifier colour for an effect, if its status named one.
    public Vector4? ModifierColorFor(DebuffKind owner) => (uint)owner < (uint)_modColor.Length ? _modColor[(int)owner] : null;

    public VignetteRequest Vignette;
    public DebuffKind CurrentOwner;

    /// What the effect that emits now is to show, and whether it may do more than look: hold the player back, lift them, soak them. Set by Begin; whoever calls no Begin gets all of it.
    public Shown Shown { get; private set; }
    public bool Hardcore { get; private set; } = true;
    /// Its status was taken off early (Esuna and the like), and did not run out: what is left of it may still grab at the player and slow them, but no longer has them fast.
    public bool Cleansed { get; private set; }
    /// Whether the effect that emits now may have the player fast: lift them, pin them, keep them where they are. Hardcore alone says whether it may slow them.
    public bool Keeps => Hardcore && !Cleansed;
    /// The player has fought free (EscapeTrial): whatever has them fast lets go this frame. Set by the host.
    public bool Escaped;
    /// The effects that have the player fast this frame, and let go only for Escaped.
    public readonly HashSet<DebuffKind> Captors = new();
    public void Captive() => Captors.Add(CurrentOwner);
    readonly Shown[] _shownOf = new Shown[256];
    WorldView? _world; VignetteRequest _vignette; int _strokes, _particles, _regions, _impacts;

    /// Before an effect emits. Without its world half it knows of no world, and lays out on the screen what it has for that.
    public void Begin(DebuffKind owner, Shown shown, bool hardcore, bool cleansed = false)
    {
        Cleansed = cleansed;
        CurrentOwner = owner; Shown = _shownOf[(byte)owner] = shown; Hardcore = hardcore;
        _world = World; _vignette = Vignette; _strokes = Strokes.Count; _particles = Particles.Count; _regions = Regions.Count; _impacts = Impacts.Count;
        if (shown == Shown.Screen) World = null;
        if (Gpu.Fx is { } fx) fx.NoGlass = shown == Shown.World;
    }

    /// After it: without its screen half, everything that lies flat on the glass is taken out again. Regions that draw both kinds are told apart as they draw (FxBatch.NoGlass).
    public void End()
    {
        if (Shown == Shown.World)
        {
            Vignette = _vignette;
            Sift(Strokes, _strokes, static s => s.InWorld);
            Sift(Particles, _particles, static p => p.ViewDepth > 0f || p.Volume != null);
            Sift(Regions, _regions, static r => r.State != null && !r.HasEdge);
            Sift(Impacts, _impacts, static _ => false);
        }
        World = _world; Shown = Shown.Both; Hardcore = true; Cleansed = false;
        if (Gpu.Fx is { } fx) fx.NoGlass = false;
    }

    static void Sift<T>(List<T> list, int from, Func<T, bool> keep)
    {
        int n = from;
        for (int i = from; i < list.Count; i++) if (keep(list[i])) list[n++] = list[i];
        list.RemoveRange(n, list.Count - n);
    }

    /// What an effect was told to show this frame, for the renderer.
    public Shown ShownOf(DebuffKind owner) => _shownOf[(byte)owner];

    public void Clear()
    {
        FrameProbe.BeginFrame();
        Strokes.Clear();
        Particles.Clear();
        Regions.Clear();
        Impacts.Clear();
        Coats.Clear();
        Gpu.Clear();
        Flashes.NextFrame();
        Hold.Clear();
        Captors.Clear(); Escaped = false;
        Hotbar.Clear();
        Soaked = false;
        Vignette = default;
        CurrentOwner = default;
        Array.Clear(_shownOf);
    }

    public void AddStroke(in StrokePrimitive s)  { var c = s; c.Owner = CurrentOwner; Strokes.Add(c); }
    public void AddParticle(in ParticlePrimitive p)
    {
        var c = p; c.Owner = CurrentOwner;
        int o = (int)c.Owner;
        if ((uint)o < (uint)_modColor.Length && _modColor[o] is { } mc && ((_modRoles[o] >> (int)c.Role) & 1UL) != 0) c.ColorOverride = mc;
        Particles.Add(c);
    }
    public void AddRegion(in RegionPrimitive r) { var c = r; c.Owner = CurrentOwner; Regions.Add(c); }
    public void AddCoat(in CoatPrimitive c) => Coats.Add(c);
    public void AddImpact(in ImpactPrimitive i) { var c = i; c.Owner = CurrentOwner; Impacts.Add(c); }

    /// For post-effect emission passes where CurrentOwner isn't the right effect anymore.
    public void AddParticleForOwner(in ParticlePrimitive p, DebuffKind owner)
    {
        var copy = p; copy.Owner = owner; Particles.Add(copy);
    }

    public void RequestVignette(uint tint, float thicknessFrac, float alpha, int priority, Vector4? colorOverride, bool over = false)
    {
        if (!Vignette.Active || priority > Vignette.Priority ||
            (priority == Vignette.Priority && alpha > Vignette.Alpha))
        {
            Vignette = new()
            {
                Active = true, Tint = tint, ThicknessFrac = thicknessFrac,
                Alpha = alpha, Priority = priority, ColorOverride = colorOverride, Over = over,
            };
        }
    }
}

/// Everything an effect needs about one frame of a cast, derived once from Emit's arguments.
public readonly struct CastFrame
{
    public readonly Vector2 Size;
    public readonly float Short, Px, Age, Time, Dt;

    /// Manager alpha, or the envelope's faster fade-in when the tracker has one.
    public readonly float Alpha;

    /// Full strength from the first frame, for the cast's own flash (envelope only).
    public readonly float Gate;

    /// 0 while held, rising to 1 as the status lifts (envelope only).
    public readonly float Leave;

    /// Stable per cast: derived from its start time.
    public readonly int Seed;

    /// Fresh: first frame of a cast. Resized: screen size changed mid-cast. Leaving: alpha has started to fall.
    public readonly bool Fresh, Resized, Leaving;

    public readonly Vector4? Color;

    public Vector2 Center => Size * 0.5f;

    public CastFrame(Vector2 size, float alpha, float gate, float leave, bool leaving, float age, float time, float dt, int seed, bool fresh, bool resized, Vector4? color)
    {
        Size = size; Short = Min(size.X, size.Y); Px = PixelScale(size);
        Alpha = alpha; Gate = gate; Leave = leave; Leaving = leaving;
        Age = age; Time = time; Dt = dt; Seed = seed; Fresh = fresh; Resized = resized; Color = color;
    }
}

/// Tracks one effect's casts: a gap over a second between Emit calls means the status was re-applied.
public sealed class CastTracker
{
    /// Seconds the host takes to fade an effect in; the cast envelope is timed against it.
    public const float FadeInSeconds = 0.35f;

    const float NewCastGapSeconds = 1.0f;
    readonly CastEnvelope? _env;
    float _last = -100f, _start;
    Vector2 _lastSize;

    /// With an envelope, Alpha fades in faster and Gate/Leave/Leaving are reported (see CastEnvelope).
    public CastTracker(bool envelope = false) => _env = envelope ? new CastEnvelope() : null;

    /// Call once per Emit.
    public CastFrame Frame(Vector2 size, float alpha, float time, float dt, Vector4? color)
    {
        bool fresh = time - _last > NewCastGapSeconds;
        if (fresh)
        {
            _start = time;
            _env?.Begin(dt);
        }
        _last = time;
        bool resized = !fresh && size != _lastSize;
        _lastSize = size;
        float age = time - _start;

        float gate = alpha, leave = 0f;
        bool leaving = false;
        if (_env != null)
        {
            _env.Update(alpha, age);
            alpha = _env.Alpha; gate = _env.Gate; leave = _env.Leave; leaving = _env.Leaving;
        }
        return new(size, alpha, gate, leave, leaving, age, time, dt, unchecked((int)(_start * 1000f)), fresh, resized, color);
    }
}

/// Turns the manager's linear alpha into a punchier fade-in plus a leave signal; Begin per cast, Update per Emit.
internal sealed class CastEnvelope
{
    float _lastAlpha, _peakAlpha, _rampLead;

    /// Manager alpha with the fade-in sped up (up to 3x).
    public float Alpha { get; private set; }

    /// Like Alpha but full strength from the first frame, for the cast's own flash.
    public float Gate { get; private set; }

    /// 0 while held, rising to 1 as the status lifts.
    public float Leave { get; private set; }

    /// True from the first frame alpha falls.
    public bool Leaving { get; private set; }

    public void Begin(float dt)
    {
        _rampLead = dt;
        Leaving = false;
        _peakAlpha = _lastAlpha = 0f;
    }

    public void Update(float alpha, float age)
    {
        if (alpha > _lastAlpha + 1e-4f) Leaving = false;
        else if (alpha < _lastAlpha - 1e-4f) Leaving = true;
        _lastAlpha = alpha;
        if (!Leaving) _peakAlpha = Max(_peakAlpha, alpha);
        Leave = _peakAlpha > 0.01f ? Saturate(1f - alpha / _peakAlpha) : 0f;   // applied again while it goes, it comes back the way it went

        float gate = alpha;
        if (!Leaving && age + _rampLead < CastTracker.FadeInSeconds)
        {
            float toFull = CastTracker.FadeInSeconds / Max(age + _rampLead, 0.001f);
            gate = Min(alpha * toFull, 1f);
            alpha *= Min(3f, toFull);
        }
        Alpha = alpha;
        Gate = gate;
    }
}

/// A ring of excitement travelling through concentric rings: front radius (px), width, and strength.
internal readonly record struct ShockFront(float Front, float Width, float Gain)
{
    /// Summed, capped gaussian excitation of a ring at the given screen radius.
    public static float Excite(ReadOnlySpan<ShockFront> fronts, float screenRadius)
    {
        float e = 0f;
        foreach (var f in fronts)
        {
            float d = (screenRadius - f.Front) / f.Width;
            e += f.Gain * Exp(-d * d);
        }
        return Min(e, 1.8f);
    }
}
