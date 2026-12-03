namespace RealDebuffs.Effects;

/// Bleeding: a claw rake of blood across the lens, pulsing with a heartbeat, spurting and dripping beads down the glass.
public sealed class BleedingEffect : SceneEffect, IHasSwappableSlots
{
    // The cuts are what a "made of X" phrase replaces; a particle in that phrase swaps the blood itself.
    public IReadOnlyList<SwappableSlot> Slots { get; } = new SwappableSlot[]
    {
        Slot.Stroke(PrimitiveRole.MainStroke, "Cuts", "stroke.gash", hero: true),
        Slot.Particle(PrimitiveRole.Goop, "Blood", "particle.blood", modifier: true),
        Slot.Region(RegionKind.EdgeGlow, "Spatter and runs", "region.liquid"),
    };

    const int MaxCuts = 4, CutPoints = 30;
    static readonly uint Gloom = Pack(0.12f, 0.000f, 0.008f);

    // the pen: when the first cut starts, and the gap before the next
    const float PenStart = 0.10f, PenGap = 0.10f;

    // the pulse: the first beat lands after the cuts, and the bleed eases to this share of its strength
    const float FirstBeat = 1.0f, DrainFloor = 0.38f, DrainSecs = 12f;

    readonly StrandPath[] _cut = new StrandPath[MaxCuts];
    readonly float[] _width = new float[MaxCuts], _start = new float[MaxCuts], _secs = new float[MaxCuts];
    readonly bool[] _struck = new bool[MaxCuts];
    int _cuts;

    readonly LiquidField _field = new();
    readonly Heartbeat _heart = new();
    bool _high;
    int _beats;
    float _nextSplat;

    public BleedingEffect() : base(DebuffKind.Bleeding, "Bleeding",
        "Claw cuts of blood open across the screen and pulse with a heartbeat: blood spurts, drips and spatters, and beads of it run down the glass.",
        6, "Bleeding",
        keywords: ["bleed", "bleeding", "hemorrhage"], envelope: true)
    {
        for (int i = 0; i < MaxCuts; i++) _cut[i] = new(CutPoints);
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        var liquid = Liquid.Resolve(scene, Kind, PrimitiveRole.Goop);

        if (f.Fresh || f.Resized)
        {
            _field.Begin(scene.CurrentOwner, f.Size, liquid, f.Seed, 0, 0);
            Layout(in f);
        }
        if (f.Fresh) Begin(in f);
        _field.SetLiquid(liquid);
        _field.Color = f.Color;

        float beat = _heart.Level(f.Age, 0f);
        float drain = Lerp(DrainFloor, 1f, Exp(-f.Age / DrainSecs));

        EmitCuts(scene, in f, beat, drain);
        Pulse(in f, beat, drain);
        Spatter(in f);

        for (float left = f.Dt; left > 1e-4f;)
        {
            float h = Min(left, 1f / 30f);
            _field.Step(h);
            left -= h;
        }

        // The vignette eases in and swells a little on each beat.
        float castIn = Smooth(f.Age / 0.9f);
        scene.RequestVignette(Gloom, 0.15f + 0.03f * beat, Min(1f, f.Alpha * castIn * (0.55f + 0.30f * beat * drain)), priority: 14, f.Color);

        _field.Emit(scene, f.Alpha);
    }

    void Begin(in CastFrame f)
    {
        Array.Clear(_struck);
        _heart.Begin(f.Seed, FirstBeat);
        _high = false;
        _beats = 0;
        _nextSplat = 3.5f + 3f * Hash01(f.Seed + 9);
    }

    /// Lays the rake from the top corner on one side: a few near-parallel cuts, bowed alike, ending short of the middle.
    void Layout(in CastFrame f)
    {
        int seed = f.Seed;
        float W = f.Size.X, H = f.Size.Y, px = f.Px;
        float r = Hash01(seed + 1);
        _cuts = r < 0.25f ? 2 : r < 0.80f ? 3 : 4;
        bool right = Sign(seed + 2) > 0f;

        // As seen from the left side; the right side is its mirror.
        Vector2 a = new(W * HashRange(seed + 3, 0.00f, 0.08f), H * HashRange(seed + 4, -0.04f, 0.02f));
        Vector2 b = new(W * HashRange(seed + 5, 0.34f, 0.46f), H * HashRange(seed + 6, 0.60f, 0.80f));
        float len = Vector2.Distance(a, b);
        Vector2 u = (b - a) / len, n = new(-u.Y, u.X);  // n points toward the screen edge
        float spacing = 0.05f * f.Short * HashRange(seed + 7, 0.85f, 1.15f);
        float bow = len * HashRange(seed + 8, -0.07f, 0.07f);

        for (int k = 0; k < _cuts; k++)
        {
            int s = seed + 100 + k * 37;
            float centre = k - 0.5f * (_cuts - 1);
            float off = (centre + 0.5f + HashRange(s + 1, -0.12f, 0.12f)) * spacing;
            Vector2 p0 = a + u * (len * HashRange(s + 2, 0f, 0.10f)) + n * off;
            Vector2 p2 = b - u * (len * HashRange(s + 3, 0f, 0.16f)) + n * off;
            Vector2 p1 = (a + b) * 0.5f + n * (off + bow + len * HashRange(s + 4, -0.012f, 0.012f));

            var path = _cut[k];
            for (int i = 0; i < CutPoints; i++)
            {
                float t = i / (CutPoints - 1f), v = 1f - t;
                Vector2 p = v * v * p0 + 2f * v * t * p1 + t * t * p2;
                if (right) p.X = W - p.X;
                path.Points[i] = p;
            }
            path.Count = CutPoints;
            path.BuildArc();

            float deep = 1f - Abs(centre) / (0.5f * _cuts);  // the middle cuts are the widest
            _width[k] = px * (20f + 22f * deep) * HashRange(s + 5, 0.85f, 1.15f);
            _start[k] = PenStart + PenGap * k;
            _secs[k] = HashRange(s + 6, 0.30f, 0.42f);
        }
    }

    float Drawn(float age, int k) => Smooth(Saturate((age - _start[k]) / _secs[k]));

    void EmitCuts(EffectScene scene, in CastFrame f, float beat, float drain)
    {
        for (int k = 0; k < _cuts; k++)
        {
            float reveal = Drawn(f.Age, k);
            if (reveal <= 0.001f) continue;

            // As the pen lands, the blow throws a little blood and spatters the lens beside the cut.
            if (!_struck[k] && f.Age >= _start[k] + 0.04f)
            {
                _struck[k] = true;
                Strike(scene, in f, k);
            }

            scene.AddStroke(new StrokePrimitive
            {
                Path = _cut[k], Role = PrimitiveRole.MainStroke, Reveal = reveal, WidthHint = _width[k],
                Brightness = f.Alpha, Seed = f.Seed + 31 + k * 977, Phase = k * 0.7f, Agitation = beat * drain,
                Closed = false, ColorOverride = f.Color,
            });
        }
    }

    void Strike(EffectScene scene, in CastFrame f, int k)
    {
        var path = _cut[k];
        path.SampleAtArc(path.Length * 0.12f, out Vector2 at, out Vector2 tan);
        Vector2 down = Downhill(tan);

        scene.AddImpact(new ImpactPrimitive
        {
            StrokeRole = PrimitiveRole.MainStroke, Position = at, Direction = down, Strength = 0.8f,
            Brightness = f.Alpha, Seed = f.Seed + k * 977 + 5, ColorOverride = f.Color,
        });
        _field.Splat(at + down * (_field.Rand(20f, 46f) * f.Px), Bead(), (int)_field.Rand(6f, 10f));
    }

    /// A bead big enough to run down the glass: a thicker liquid clings until it is larger.
    float Bead() => (2.8f + 6f * _field.Liquid.Phys.Viscosity) * _field.Rand(1.15f, 1.7f);

    /// The side of a cut that faces down, as a unit vector.
    static Vector2 Downhill(Vector2 tan)
    {
        Vector2 d = new(tan.Y, -tan.X);
        return d.Y < 0f ? -d : d;
    }

    /// On each lub a cut that is fully open spurts: a puff of droplets and now and then a fat gout, weaker as the bleed goes on.
    void Pulse(in CastFrame f, float beat, float drain)
    {
        bool high = beat > 0.5f;
        bool lub = high && !_high;
        _high = high;
        if (!lub || f.Leave >= 0.01f) return;

        int k = _beats++ % _cuts;
        if (Drawn(f.Age, k) < 0.95f) return;

        float power = drain * _field.Rand(0.8f, 1.2f);
        var path = _cut[k];
        path.SampleAtArc(path.Length * _field.Rand(0.30f, 0.65f), out Vector2 at, out Vector2 tan);
        Vector2 down = Downhill(tan);

        // Droplets stay above the size the liquid draws as a bare glint, so each one reads as blood.
        float angle = Atan2(down.X, down.Y) + _field.Rand(-0.35f, 0.35f);
        for (int i = 0, n = 5 + (int)(9f * power); i < n; i++)
        {
            float a = angle + _field.Rand(-0.22f, 0.22f), v = (620f + 620f * power) * _field.Rand(0.35f, 1f);
            _field.Fling(at, new Vector2(Sin(a), Cos(a)) * v, 1.8f + 3.4f * Pow(_field.Rand(), 1.8f));
        }
        if (_field.Rand() < 0.45f)
            _field.Fling(at, down * (_field.Rand(160f, 380f) * power), _field.Rand(4.5f, 7f) * (0.6f + 0.4f * power));
    }

    /// Every few seconds a spurt lands on the lens beside a cut.
    void Spatter(in CastFrame f)
    {
        if (f.Age < _nextSplat || f.Leave >= 0.01f) return;
        _nextSplat = f.Age + _field.Rand(3.5f, 8f);

        int k = (int)(_field.Rand() * _cuts) % _cuts;
        if (Drawn(f.Age, k) < 0.95f) return;
        _cut[k].SampleAtArc(_cut[k].Length * _field.Rand(0.25f, 0.85f), out Vector2 at, out Vector2 tan);
        _field.Splat(at + Downhill(tan) * (_field.Rand(24f, 80f) * f.Px), Bead(), (int)_field.Rand(5f, 10f));
    }
}

/// Bleeding's palette: a near-black opening, torn flesh lips, and wet blood with a pale sheen.
internal static class BleedColor
{
    public static readonly Vector3 Void = new(0.035f, 0.000f, 0.008f), WallDark = new(0.15f, 0.010f, 0.020f), WallLit = new(0.46f, 0.070f, 0.070f);
    public static readonly Vector3 LipLit = new(0.82f, 0.33f, 0.31f), LipDark = new(0.42f, 0.070f, 0.080f);
    public static readonly Vector3 Wet = new(0.42f, 0.012f, 0.020f), WetHot = new(0.72f, 0.040f, 0.050f), Sheen = new(1.00f, 0.74f, 0.70f);
    public static readonly Vector3 Bruise = new(0.30f, 0.020f, 0.040f);
}

/// A flat cut: pointed slit, torn lips, dark opening with blood pooled on its lower wall and a spreading bruise.
public sealed class StrokeGash : IStrokeMaterial
{
    public string Name => "stroke.gash";
    public string[] NaturalLanguageWords { get; } = { "gash", "gashes", "wound", "wounds", "laceration", "lacerations", "slash", "slashes" };

    // Columns across a cut: feather, lip, then the opening from one edge to the other (seven), lip, feather.
    const int Cols = 11;
    const float HalfOpen = 0.30f, LipFrac = 0.55f;
    static readonly float[] Across = { -1f, -0.66f, -0.33f, 0f, 0.33f, 0.66f, 1f };

    static readonly LightStrand Strand = new();
    static readonly MeshBuilder Mb = new();
    static readonly float[] HalfA = new float[LightStrand.MaxSamples], HalfB = new float[LightStrand.MaxSamples], Reach = new float[LightStrand.MaxSamples];

    /// Lens-shaped across the cut's length: sharp at both ends, fullest a little before the middle.
    static float Profile(float t)
    {
        t = Saturate(t);
        return Pow(Max(0f, Sin(PI * Pow(t, 0.76f))), 1.1f);
    }

    /// How open the cut is at an arc, 0 to 1: its lens shape, narrowed to a point at the pen's tip while it is drawn.
    static float Open(float arc, float total, float reveal, float px)
    {
        float tipLen = Max(22f * px, 0.12f * total);
        float edgeAt = reveal >= 0.999f ? total + tipLen : total * reveal;
        return Profile(arc / total) * Smooth((edgeAt - arc) / tipLen);
    }

    /// A torn edge: the half-width wobbles from place to place, differently on each side.
    static float Torn(float arc, float phase) =>
        Max(0.5f, 1f + 0.16f * (0.6f * Sin(arc * 0.09f + phase) + 0.4f * Sin(arc * 0.23f + phase * 1.7f)));

    // Drips only hang where the opening has a lip to hang from: not on the tapered ends, nor at the pen's tip.
    const float DripFloor = 0.42f;

    public bool CanDripAt(in StrokePrimitive s, float arc, float shortSide) =>
        Open(arc, Max(1f, s.Path.Length), s.Reveal, shortSide / 1080f) >= DripFloor;

    public float RadiusAt(in StrokePrimitive s, float arc, float shortSide)
    {
        float open = Max(2f * shortSide / 1080f, s.WidthHint) * HalfOpen;
        return Max(1f, open * (1f + LipFrac) * Profile(arc / Max(1f, s.Path.Length)));
    }

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        float alpha = s.Brightness * ctx.Alpha;
        if (path.Count < 2 || alpha <= 0.004f || s.Reveal <= 0.001f) return;
        float total = path.Length;
        if (total < 3f) return;

        float px = ctx.ScreenScale;
        float visible = total * Saturate(s.Reveal);
        float open = Max(2f * px, s.WidthHint) * HalfOpen;
        float agit = Saturate(s.Agitation);
        bool overridden = ColorOverrideActive;
        Vector2 light = -StudioLighting.ShadowDirection;
        float lightStrength = StudioLighting.ShadowStrength;
        float phA = Hash01(s.Seed + 3) * Tau, phB = Hash01(s.Seed + 5) * Tau, phF = Hash01(s.Seed + 7) * Tau;

        var st = Strand;
        st.Resample(path, visible, Math.Clamp(9f * px, 6f, 14f));
        int n = st.Count;
        if (n < 2) return;

        for (int i = 0; i < n; i++)
        {
            float a = st.Arc[i];
            float prof = Open(a, total, s.Reveal, px);
            float h = open * prof;
            HalfA[i] = h * Torn(a, phA);
            HalfB[i] = h * Torn(a, phB);
            Reach[i] = prof * (open * (1f + LipFrac) * 2.4f + 4f * px);
        }

        Mb.Clear();
        Mb.Reserve(n * (Cols + 3), (n - 1) * (6 * (Cols - 1) + 12));

        // The bruise first, under everything.
        Mb.Tent(st.Pts.AsSpan(0, n), st.Nrm.AsSpan(0, n), Reach.AsSpan(0, n), Tint(Pack(BleedColor.Bruise), alpha * 0.32f, overridden));

        int first = Mb.Vertices;
        float fe = 1.6f * px;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = st.Pts[i], nm = st.Nrm[i];
            float nl = nm.Length();
            Vector2 unit = nl > 1e-4f ? nm / nl : new Vector2(0f, 1f);
            float a = st.Arc[i];
            float prof = Open(a, total, s.Reveal, px);
            float fade = Smooth(prof * 4f);

            float sD = unit.Y >= 0f ? 1f : -1f;                       // which side of the cut is downhill
            float sL = Vector2.Dot(unit, light) >= 0f ? 1f : -1f;     // which side faces the light
            float sheenGain = 0.55f + 0.45f * Sin(a * 0.021f - ctx.Time * 1.4f + phF);
            float fill = 0.52f + 0.10f * Sin(a * 0.013f + phF) + 0.20f * agit;

            float hA = HalfA[i], hB = HalfB[i];
            float lipA = LipFrac * hA + 0.7f * px * (prof > 0.02f ? 1f : 0f), lipB = LipFrac * hB + 0.7f * px * (prof > 0.02f ? 1f : 0f);

            // lips and feathers
            Vertex(p - unit * (hA + lipA + fe), Lip(-1f, sD, sL, fill, lightStrength), 0f, alpha, overridden);
            Vertex(p - unit * (hA + lipA), Lip(-1f, sD, sL, fill, lightStrength), 0.85f * fade, alpha, overridden);

            for (int c = 0; c < Across.Length; c++)
            {
                float u = Across[c];
                float half = u < 0f ? hA : hB;
                Vertex(p + unit * (u * half), Inside(u, sD, sL, fill, agit, sheenGain, lightStrength), fade, alpha, overridden);
            }

            Vertex(p + unit * (hB + lipB), Lip(1f, sD, sL, fill, lightStrength), 0.85f * fade, alpha, overridden);
            Vertex(p + unit * (hB + lipB + fe), Lip(1f, sD, sL, fill, lightStrength), 0f, alpha, overridden);
        }
        Mb.StitchGrid(first, n, Cols);
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));
    }

    static void Vertex(Vector2 pos, Vector3 rgb, float a, float alpha, bool overridden)
    {
        float k = a * alpha;
        Mb.VertexReserved(pos, VertexColor(rgb, k, AlphaBits(k), overridden));
    }

    /// A point in the opening at u (-1..1 across): dark and deep centrally, lit on the wall facing the light, blood pooled below.
    static Vector3 Inside(float u, float sD, float sL, float fill, float agit, float sheenGain, float lightStrength)
    {
        float m = Abs(u);
        Vector3 c = Vector3.Lerp(BleedColor.Void, BleedColor.WallDark, Pow(m, 1.6f));
        if (u * sL < 0f) c += BleedColor.WallLit * (0.55f * m * m * lightStrength);
        c = Vector3.Lerp(c, BleedColor.WallDark * 0.6f, 0.6f * Smooth(0.75f, 1f, m));

        float v = u * sD;  // -1 uphill edge, +1 downhill edge
        float blood = Smooth((v - (1f - 2f * fill)) / 0.8f);
        Vector3 wet = Vector3.Lerp(BleedColor.Wet, BleedColor.WetHot, 0.30f + 0.45f * agit + 0.25f * sheenGain);
        c = Vector3.Lerp(c, wet, 0.92f * blood);

        float band = (v - 0.5f) / 0.22f;
        c += BleedColor.Sheen * (0.30f * Exp(-band * band) * sheenGain * blood);
        return c;
    }

    /// A lip on one side (-1 or 1): paler on the side the light finds, stained by blood spilling over the lower one.
    static Vector3 Lip(float side, float sD, float sL, float fill, float lightStrength)
    {
        Vector3 neutral = (BleedColor.LipLit + BleedColor.LipDark) * 0.5f;
        Vector3 directional = side * sL > 0f ? BleedColor.LipLit : BleedColor.LipDark;
        Vector3 c = Vector3.Lerp(neutral, directional, lightStrength);
        return side * sD > 0f ? Vector3.Lerp(c, BleedColor.Wet, 0.45f * fill) : c;
    }

    // what it sheds, and what happens when it is hit

    public ReadOnlySpan<StrokeEmission> Emissions => Shed;

    /// Blood running over the lower lip and letting go; only where the opening can hold it (CanDripAt), and a cut has no skin to gloss.
    static readonly StrokeEmission[] Shed =
    {
        StrokeEmission.Coated(PrimitiveRole.Goop, supply: 1.0f, clump: 0.5f, skin: 0f),
    };

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => Hit;

    /// A splatter flung off the point of impact.
    static readonly ImpactEmission[] Hit =
    {
        new(Role: PrimitiveRole.Goop, CountMin: 5, CountMax: 9,
            SpeedMin: 180f, SpeedMax: 520f, LifespanMin: 1.1f, LifespanMax: 1.8f,
            SizeMin: 2.2f, SizeMax: 5.0f, ConeRadians: 1.25f, Gravity: new Vector2(0f, 1800f)),
    };
}
