namespace RealDebuffs.Effects.Framework;

/// Which vertex/pixel pair of Fx.hlsl draws an instance. Order is the renderer's and the lab's table: append only.
public enum FxPipe { Strip, Sprite, Soft, Facet, Shard, Screen, Fire, Frost, Lens, World, Spark, Liquid, Stone, Tar, Rain, Dust, Script, Hex, Pyre, Relic, Candle, Snow, Ice, Flesh, Burrow, Flurry, Drench, Downpour, Shackle, Shade, Gel, Ooze, Pitch, Shatter, Bolt, Gale, Lily, Curse, Veil, Slot, Spirit, Count }

/// Strip pixel styles.
public enum FxStrip { Glow, Fracture, Wound, Shade }

/// Sprite styles (Sprite pipe: sharp; Soft pipe: flame and smoke at half resolution).
public enum FxSprite { Orb, Crush, Flake, Star, Streak, Flame, Smoke, Bokeh, Candle, FireRing }

/// Full-screen styles of the Screen pipe.
public enum FxScreen { Wash, Vignette, Shock, Vision, Haze, Edge, Lens, Water, Affliction }

// The three enums below are the style numbers of Afflict.hlsl: append only.

/// Passes that work on the picture as a lens or an eye would (Lens pipe).
public enum FxLens { Drowse, Concuss, Liquid, Grade, Flush, Stale, Colourless, Glare }

/// Passes that rebuild each pixel's place in the world from the game's depth (World pipe).
public enum FxWorld { Tar = 1, Rain, Dust, Light, Scorch, Membrane, Bands, Tag, Echo, Pallor }

/// Small things with a place in the world, hidden by whatever stands in front of them (Spark pipe).
public enum FxSpark { Arc, Mote, Chip, Vapor, Strand, Ash, Spatter }

/// One frame of the Fx layer: instances of six float4 each, in two layers (under the strokes, over everything), each drawn in three
/// steps: the backdrop (washes, vignettes, haze), then soft matter at half resolution (fire, smoke), then the sharp geometry. Harness-safe: the host renderer and gpu_lab both read exactly this.
public sealed partial class FxBatch
{
    public const int Floats = 6, MaxPerBucket = 12288, Buckets = 6;
    public const int FireBottom = 256, FireSide = 128, FireTexels = FireBottom + 2 * FireSide, WaterTexels = 256, TableTexels = FireTexels + WaterTexels;

    public struct Run { public FxPipe Pipe; public int First, Count; }

    public sealed class Bucket
    {
        public Vector4[] Data = new Vector4[256 * Floats];
        public int Count;
        public readonly List<Run> Runs = new(32);
    }

    /// Under: 0 backdrop, 1 soft, 2 sharp. Over: 3 backdrop, 4 soft, 5 sharp.
    public readonly Bucket[] B = { new(), new(), new(), new(), new(), new() };

    /// Flame profile along the edges, written by Burns: (height px, heat, ragged seed, 0) for the bottom row, then left, then right.
    /// After the fire's texels: the pool's surface height at WaterTexels columns, written by Underwater.
    public readonly Vector4[] Fire = new Vector4[TableTexels];

    // ---- the world, for the passes that need it (Afflict.hlsl's cbuffer FxWorld, in this order) ----
    public const int WorldVectors = 72, PastSlots = 4;
    const int WorldEye = 8, WorldDepth = 9, WorldBody = 10, WorldFwd = 11, WorldCamR = 12, WorldCaps = 15, WorldPast = 51, WorldAnchor = 67;
    public readonly Vector4[] WorldData = new Vector4[WorldVectors];
    /// Something this frame reads the game's depth.
    public bool UsesWorld;
    /// The frame-history slot to copy this frame's game picture into, or -1.
    public int Snapshot = -1;
    /// Bodies, camera and depth are placed here from the view; WorldData[9] (depth size) is the renderer's.
    public WorldView? View { get; private set; }

    public void SetWorld(WorldView? view)
    {
        View = view is { HasCamera: true } ? view : null;
        Array.Clear(WorldData);
        if (View is not { } v) return;
        var m = v.ViewProj; var i = v.InvViewProj;
        WorldData[0] = new(m.M11, m.M12, m.M13, m.M14); WorldData[1] = new(m.M21, m.M22, m.M23, m.M24);
        WorldData[2] = new(m.M31, m.M32, m.M33, m.M34); WorldData[3] = new(m.M41, m.M42, m.M43, m.M44);
        WorldData[4] = new(i.M11, i.M12, i.M13, i.M14); WorldData[5] = new(i.M21, i.M22, i.M23, i.M24);
        WorldData[6] = new(i.M31, i.M32, i.M33, i.M34); WorldData[7] = new(i.M41, i.M42, i.M43, i.M44);
        WorldData[WorldEye] = new(v.Eye, 1f);
        WorldData[WorldCamR] = new(v.Right, v.ProjY);
        WorldData[WorldCamR + 1] = new(v.Up, 0f);
        WorldData[WorldCamR + 2] = new(v.Forward, 0f);
        if (v.Body is not { } b) return;
        WorldData[WorldDepth].W = b.Root.Y;
        WorldData[WorldBody] = new(b.Root, b.Height);
        WorldData[WorldFwd] = new(b.Forward, BodyPose.Capsules);
        b.Rig(WorldData.AsSpan(WorldCaps, BodyPose.Capsules * 2));
    }

    /// What the camera was when history slot 'slot' was taken, and the point its subject stood at.
    public void SetPast(int slot, in Matrix4x4 m, Vector3 anchor)
    {
        if ((uint)slot >= PastSlots) return;
        int at = WorldPast + slot * 4;
        WorldData[at] = new(m.M11, m.M12, m.M13, m.M14); WorldData[at + 1] = new(m.M21, m.M22, m.M23, m.M24);
        WorldData[at + 2] = new(m.M31, m.M32, m.M33, m.M34); WorldData[at + 3] = new(m.M41, m.M42, m.M43, m.M44);
        WorldData[WorldAnchor + slot] = new(anchor, 1f);
    }

    /// Ask for this frame's game picture to be kept in a history slot (the character is marked in its alpha).
    public void TakeSnapshot(int slot)
    {
        if ((uint)slot >= PastSlots) return;
        Snapshot = slot; NeedsScene = true; UsesWorld = true;
    }

    /// Distance along the view (yalms) of the particle being drawn; its sprites and letters hide behind nearer things. 0: on the glass.
    public float ViewDepth;

    /// Only what stands in the world is wanted: every pass that lies on the glass draws nothing (EffectScene.Begin).
    public bool NoGlass;

    /// Materials add to this layer; SceneRenderer sets it (regions under, strokes and particles over).
    public bool Over;
    public bool NeedsScene;
    /// The frost film to sample this frame, if any (baked once per freeze).
    public FrostBake? Frost;
    /// Width and height in pixels of the screen the instances are laid out on.
    public Vector2 Screen;
    public int Dropped;

    public bool HasUnder => B[0].Count + B[1].Count + B[2].Count + _slots.Count > 0;
    public bool HasOver => B[3].Count + B[4].Count + B[5].Count > 0;
    public bool HasContent => HasUnder || HasOver;

    public void Clear()
    {
        foreach (var b in B) { b.Count = 0; b.Runs.Clear(); }
        _slots.Clear();
        Over = false; NeedsScene = false; Frost = null; Dropped = 0; UsesWorld = false; Snapshot = -1; View = null; ViewDepth = 0f; NoGlass = false; Worn = null;
        FleshUsed = 0; Arms.Clear(); HasWater = false; Streams.Clear(); Crowns = Droplets = default; _crowns.Clear(); _droplets.Clear(); Irons.Clear(); Cords.Clear(); Cloths.Clear(); Outlines = HasTar = false; Solid.Clear(); Fine.Clear();
    }

    bool _backdrop = true;

    /// Reserves one instance and returns its six float4, or an empty span when the bucket is full.
    /// Like Add, but ahead of everything already in this layer's backdrop.
    Span<Vector4> AddFirst(FxPipe pipe)
    {
        var b = B[Over ? 3 : 0];
        if (b.Count >= MaxPerBucket) { Dropped++; return default; }
        if ((b.Count + 1) * Floats > b.Data.Length) Array.Resize(ref b.Data, b.Data.Length * 2);
        Array.Copy(b.Data, 0, b.Data, Floats, b.Count * Floats);
        for (int i = 0; i < b.Runs.Count; i++) { var r = b.Runs[i]; r.First++; b.Runs[i] = r; }
        if (b.Runs.Count > 0 && b.Runs[0].Pipe == pipe) { var r = b.Runs[0]; r.First = 0; r.Count++; b.Runs[0] = r; }
        else b.Runs.Insert(0, new Run { Pipe = pipe, First = 0, Count = 1 });
        b.Count++;
        var d = b.Data.AsSpan(0, Floats);
        d.Clear();
        return d;
    }

    Span<Vector4> Add(FxPipe pipe, bool soft = false, bool? over = null, bool top = false)
    {
        bool wash = pipe == FxPipe.Screen ? _backdrop : pipe is FxPipe.Lens or FxPipe.World or >= FxPipe.Liquid && !top;
        var b = B[((over ?? Over) ? 3 : 0) + (soft ? 1 : wash ? 0 : 2)];
        _backdrop = true;
        if (b.Count >= MaxPerBucket) { Dropped++; return default; }
        int at = b.Count * Floats;
        if (at + Floats > b.Data.Length) Array.Resize(ref b.Data, b.Data.Length * 2);
        if (b.Runs.Count > 0 && b.Runs[^1].Pipe == pipe)
        {
            var r = b.Runs[^1]; r.Count++; b.Runs[^1] = r;
        }
        else b.Runs.Add(new Run { Pipe = pipe, First = b.Count, Count = 1 });
        b.Count++;
        return b.Data.AsSpan(at, Floats);
    }

    /// An ImGui-packed colour (straight alpha) as floats.
    public static Vector4 Col(uint c) => new((c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f, (c >> 24) / 255f);

    // ---- strips ----

    static readonly Vector2[] Miter = new Vector2[2048];
    static readonly int[] Keep = new int[2048];

    /// A polyline drawn as one mitred mesh strip: no joint is covered twice, so light does not bead up at the corners.
    /// halfPx is the solid core, glowPx how far the light (or the damage) reaches past it, colors are per point.
    public void Strand(FxStrip style, ReadOnlySpan<Vector2> pts, ReadOnlySpan<float> halfPx, ReadOnlySpan<uint> colors,
                       float glowPx, float intensity, int seed, float minStepPx = 3f, bool? over = null)
    {
        if (NoGlass) return;
        int n = Math.Min(pts.Length, Keep.Length);
        if (n < 2) return;
        // decimate: points closer than minStepPx add triangles and nothing to see
        int m = 0; Keep[m++] = 0;
        for (int i = 1; i < n - 1; i++) if (Vector2.DistanceSquared(pts[i], pts[Keep[m - 1]]) >= minStepPx * minStepPx) Keep[m++] = i;
        if (Vector2.DistanceSquared(pts[n - 1], pts[Keep[m - 1]]) > 0.25f) Keep[m++] = n - 1;
        if (m < 2) return;

        Vector2 prev = Normal(pts[Keep[0]], pts[Keep[1]]);
        Miter[0] = prev;
        for (int i = 1; i < m - 1; i++)
        {
            Vector2 next = Normal(pts[Keep[i]], pts[Keep[i + 1]]);
            Vector2 s = prev + next;
            float len = s.Length();
            Vector2 mt = len > 0.2f ? s / len : next;
            Miter[i] = mt / Math.Max(0.72f, Vector2.Dot(mt, next));
            prev = next;
        }
        Miter[m - 1] = prev;

        float along = 0f;
        for (int i = 0; i < m - 1; i++)
        {
            int a = Keep[i], c = Keep[i + 1];
            float len = Vector2.Distance(pts[a], pts[c]);
            var d = Add(FxPipe.Strip, over: over);
            if (d.IsEmpty) return;
            d[0] = new(pts[a].X, pts[a].Y, pts[c].X, pts[c].Y);
            d[1] = new(Miter[i].X, Miter[i].Y, Miter[i + 1].X, Miter[i + 1].Y);
            d[2] = new(halfPx[a], halfPx[c], glowPx, (int)style + (i == 0 ? 16 : 0) + (i == m - 2 ? 32 : 0));
            d[3] = Col(colors[a]);
            d[4] = Col(colors[c]);
            d[5] = new(along, along + len, (seed & 1023) * 0.0137f, intensity);
            along += len;
        }
    }

    static Vector2 Normal(Vector2 a, Vector2 b)
    {
        Vector2 d = b - a; float l = d.Length();
        return l > 1e-4f ? new Vector2(-d.Y, d.X) / l : new Vector2(0f, 1f);
    }

    /// One straight segment with rounded ends (spokes, short slivers, spark streaks).
    public void Segment(FxStrip style, Vector2 a, Vector2 b, float halfA, float halfB, uint colA, uint colB, float glowPx, float intensity, int seed, bool? over = null)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Strip, over: over);
        if (d.IsEmpty) return;
        Vector2 n = Normal(a, b);
        d[0] = new(a.X, a.Y, b.X, b.Y);
        d[1] = new(n.X, n.Y, n.X, n.Y);
        d[2] = new(halfA, halfB, glowPx, (int)style + 48);
        d[3] = Col(colA); d[4] = Col(colB);
        d[5] = new(0f, Vector2.Distance(a, b), (seed & 1023) * 0.0137f, intensity);
    }

    // ---- sprites ----

    public void Sprite(FxSprite style, Vector2 center, Vector2 half, uint color, int seed, float rotation = 0f,
                       float p0 = 0f, float p1 = 0f, float p2 = 0f, float p3 = 0f, bool? over = null)
    {
        if (NoGlass) return;
        bool soft = style is FxSprite.Flame or FxSprite.Smoke;
        var d = Add(soft ? FxPipe.Soft : FxPipe.Sprite, soft, over);
        if (d.IsEmpty) return;
        d[0] = new(center.X, center.Y, half.X, half.Y);
        d[1] = new(rotation, (int)style, p0, p1);
        d[2] = Col(color);
        d[3] = new((seed & 4095) * 0.01731f, p2, p3, 0f);
        d[4] = new(ViewDepth, 0f, 0f, 0f); d[5] = default;
        UsesWorld |= ViewDepth > 0f;
    }

    /// A candle standing at foot, drawn whole in front of any fire: pillar radius r px and height in radii, how strongly it burns 0..1,
    /// the draught pushing its flame (radii at the tip) and a quick flicker 0..1.
    public void Candle(Vector2 foot, float r, float height, float rotation, uint color, float burn, float push, float flicker, bool tinted, int seed)
    {
        if (NoGlass) return;
        const float Side = 4.2f, Below = 1.2f, Above = 7.2f;   // the quad round it, radii (Fx.hlsl CandlePixel)
        var d = Add(FxPipe.Sprite);
        if (d.IsEmpty) return;
        float half = 0.5f * (height + Below + Above) * r;
        Vector2 up = new(Sin(rotation), -Cos(rotation)), c = foot + up * (half - Below * r);
        d[0] = new(c.X, c.Y, Side * r, half);
        d[1] = new(rotation, (int)FxSprite.Candle, burn, tinted ? 1f : 0f);
        d[2] = Col(color);
        d[3] = new((seed & 4095) * 0.01731f, flicker, push, 0f);
        d[4] = new(ViewDepth, height, 0f, 0f); d[5] = default;
        UsesWorld |= ViewDepth > 0f;
    }

    /// Fire standing on a ring seen at an angle: centre plus the two half-axes a and b on screen. height is a flame's, px; the fire thins
    /// round each of `gaps` evenly spaced places, the first at gapAngle (from a toward b).
    public void FireRing(Vector2 centre, Vector2 a, Vector2 b, float height, float width, float intensity, uint tint, float tintAmount, int gaps, float gapAngle, int seed)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Soft, soft: true);
        if (d.IsEmpty) return;
        Vector2 ext = new(Sqrt(a.X * a.X + b.X * b.X) + width * 3f + height * 0.7f, Sqrt(a.Y * a.Y + b.Y * b.Y) + width * 3f + height * 1.8f);
        d[0] = new(centre.X, centre.Y, ext.X, ext.Y);
        d[1] = new(0f, (int)FxSprite.FireRing, intensity, tintAmount);
        d[2] = Col(tint);
        d[3] = new((seed & 4095) * 0.01731f, height, width, 0f);
        d[4] = new(0f, gaps, gapAngle, 0f);
        d[5] = new(a.X, a.Y, b.X, b.Y);
    }

    // ---- script ----

    /// One letter of the script font: a quad on the baked distance field, so its strokes can never cover each other twice.
    /// origin is the letter's own (0, 0) on screen, right and down one x-height along its axes; half is the stroke's half-width and
    /// soft its blur (x-heights); presence 0..1 lets it condense out of the mist. shade draws the dark behind it, else its light.
    public void Letter(int glyph, Vector2 origin, Vector2 right, Vector2 down, uint color, float half, float soft, float presence, float glow, int seed, bool shade, float viewDepth = 0f)
    {
        var d = Add(FxPipe.Script);
        if (d.IsEmpty) return;
        d[0] = new(origin.X, origin.Y, right.X, right.Y);
        d[1] = new(down.X, down.Y, glyph, shade ? 1f : 0f);
        d[2] = Col(color);
        d[3] = new(half, soft, presence, glow);
        d[4] = new((seed & 1023) * 0.0137f, right.Length(), viewDepth, 0f);
        d[5] = default;
        UsesWorld |= viewDepth > 0f;
    }

    // ---- glass ----

    /// A polygon of broken pane: it shows what is behind it shifted by its own tilt. Up to 8 corners (more are thinned).
    public void Facet(ReadOnlySpan<Vector2> poly, Vector2 center, Vector2 tilt, float alpha, float sheen, float tone, uint tint)
    {
        if (NoGlass) return;
        int n = poly.Length;
        if (n < 3) return;
        var d = Add(FxPipe.Facet);
        if (d.IsEmpty) return;
        NeedsScene = true;
        int m = Math.Min(n, 8);
        d[0] = new(center.X, center.Y, tilt.X, tilt.Y);
        d[1] = new(alpha, sheen, tone, tint & 0x00FFFFFF);  // tint: rgb only, an integer a float holds exactly
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = poly[Math.Min(2 * i, m - 1) * n / m], b = poly[Math.Min(2 * i + 1, m - 1) * n / m];
            d[2 + i] = new(a.X, a.Y, b.X, b.Y);
        }
    }

    /// The sky as broken glass (Shatter.hlsl). blows, two float4 each: the way to it and how far it reaches, radians, then seconds since, a seed, and 1 for the one an eye opens behind.
    /// open 0..1: how far the cracks stand open; gone and broken 0..1: how much of the sky has fallen out, how bad it all is.
    public void Shatter(ReadOnlySpan<Vector4> blows, float alpha, float open, float glow, float gone, float broken, uint tint, bool tinted)
    {
        if (View == null || alpha <= 0.004f || blows.Length < 2 || FleshUsed + blows.Length > FleshTexels) return;
        var d = AddFirst(FxPipe.Shatter); if (d.IsEmpty) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        d[0] = new(0f, alpha, open, glow); d[1] = new(0f, 0f, Screen.X, Screen.Y); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(FleshUsed, blows.Length / 2, gone, broken); d[4] = d[5] = default;
        blows.CopyTo(FleshData.AsSpan(FleshUsed)); FleshUsed += blows.Length; Outlines = NeedsScene = UsesWorld = true;
    }

    /// The skull of Doom's last seconds on the glass (Curse.hlsl), and the dark that closes round the eye. at and unit: its middle and half its height, px; there 0..1: how much of it has
    /// gathered; jaw: how far it hangs open, radians; burn: the fire in its eyes; crack, near (1: past the eye, gone) and dark 0..1; turn: yaw, pitch, roll.
    public void Curse(Vector2 at, float unit, float alpha, float there, float jaw, float burn, float crack, float near, float dark, Vector3 turn, int seed, uint tint, bool tinted)
    {
        if (NoGlass || alpha <= 0.004f || (there <= 0.002f && dark <= 0.002f)) return;
        Vector2 r = new(1.62f * unit), lo = dark > 0.002f ? Vector2.Zero : Vector2.Max(at - r, Vector2.Zero), hi = dark > 0.002f ? Screen : Vector2.Min(at + r, Screen); if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        var d = Add(FxPipe.Curse, top: true); if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new(0f, Saturate(alpha), Saturate(there), Saturate(dark)); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(at, unit, (seed & 255) * 0.137f); d[4] = new(jaw, burn, crack, Saturate(near)); d[5] = new(turn, 0f);
    }

    // ---- Infirmity's lilies (Lily.hlsl) ----

    Span<Vector4> Lily(int style, float alpha, float p0, float p1, Vector2 lo, Vector2 hi, uint tint)
    {
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, Screen); if (alpha <= 0.004f || hi.X <= lo.X || hi.Y <= lo.Y) return default;
        var d = Add(FxPipe.Lily, top: true); if (d.IsEmpty) return default;
        NeedsScene = true; if (View != null) UsesWorld = true;
        d[0] = new(style, Saturate(alpha), p0, p1); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint); return d;
    }

    /// A lily in the world. at: where its petals spring from; face: the way it looks; len: of a petal; open, wilt and gone 0..1: bud to flower, flower to husk, husk to nothing; glow: the light in its throat.
    public void Lily(Vector3 at, Vector3 face, float len, float alpha, float open, float wilt, float gone, float glow, float turn, int seed, uint tint)
    { CastLily(at, face, len, alpha * (1f - gone), open, wilt, turn); if (View != null && View.TrySphereRect(at, 1.14f * len, Screen, out var lo, out var hi) && Lily(0, alpha, len, glow, lo, hi, tint) is { IsEmpty: false } d) { d[3] = new(at, open); d[4] = new(face, wilt); d[5] = new(turn, (seed & 255) * 0.137f, gone, 0f); } }

    /// The same on the glass: pixels, and face in x right, y up, z toward the viewer. back 0..0.9: how far behind the others it stands.
    public void LilyGlass(Vector2 at, Vector3 face, float len, float alpha, float open, float wilt, float gone, float glow, float turn, int seed, uint tint, float back = 0f)
    { if (NoGlass) return; Vector2 r = new(1.14f * len); if (Lily(1, alpha, len, glow, at - r, at + r, tint) is { IsEmpty: false } d) { d[3] = new(at, 0f, open); d[4] = new(face, wilt); d[5] = new(turn, (seed & 255) * 0.137f, gone, back); } }

    /// A stem or a leaf, bent toward knee on its way. half: half its width, yalms; grown 0..1: how much of it is there.
    public void Blade(Vector3 from, Vector3 knee, Vector3 to, float half, bool leaf, float alpha, float grown, float wilt, float gone, int seed, uint tint)
    {
        CastBlade(from, knee, to, half, leaf, alpha * (1f - gone), grown);
        if (View == null || !View.TryProject(from, Screen, out var a, out float wa) || !View.TryProject(knee, Screen, out var b, out _) || !View.TryProject(to, Screen, out var c, out float wc) || wa < 0.3f || wc < 0.3f) return;
        Blade(a, b, c, wa, wc, Max(half * View.PixelsAt(wa, Screen), 0.6f), leaf, alpha, grown, wilt, gone, seed, tint);
    }

    public void BladeGlass(Vector2 from, Vector2 knee, Vector2 to, float half, bool leaf, float alpha, float grown, float wilt, float gone, int seed, uint tint, float back = 0f) { if (!NoGlass) Blade(from, knee, to, 0f, 0f, half, leaf, alpha, grown, wilt, gone, seed, tint, back); }

    void Blade(Vector2 a, Vector2 b, Vector2 c, float wa, float wc, float half, bool leaf, float alpha, float grown, float wilt, float gone, int seed, uint tint, float back = 0f)
    {
        Vector2 r = new(half * 1.3f + 1.5f); if (grown <= 0.01f) return;
        if (Lily(2, alpha, half, (leaf ? 1f : 0f) + Min(back, 0.9f), Vector2.Min(Vector2.Min(a, b), c) - r, Vector2.Max(Vector2.Max(a, b), c) + r, tint) is { IsEmpty: false } d) { d[3] = new(a.X, a.Y, b.X, b.Y); d[4] = new(c.X, c.Y, wc, wa); d[5] = new(grown, wilt, (seed & 255) * 0.137f, gone); }
    }

    /// The tattoo on the skin of one part of the character: blades of ink that burn. part: its capsule (BodyPose.Rig), or -1 for the trunk, which bears the flower; rig: from OnSkin, and then facing and scale are those of that pose; facing: where its vine begins (the trunk: the character's left); turns: how often that goes round the limb, below 0 the other way;
    /// spread: how far they have come from the seal, and begins: how far from it this part is (yalms at scale 1); drink 0..1: how hard they burn; run: where a run of light is, as spread, below 0 none; loose: from Hung.
    public void Marks(int part, Vector3 facing, float turns, Vector3 at, float reach, float alpha, float spread, float begins, float drink, float run, float age, float scale, int seed, uint tint, (int First, int Count) loose, int rig = -1)
    {
        if (View == null || spread <= begins || !View.TrySphereRect(at, reach, Screen, out var lo, out var hi) || Lily(3, alpha, drink, age, lo, hi, tint) is not { IsEmpty: false } d) return;
        d[2].W = run; d[3] = new(part, spread, begins, scale); d[4] = new(facing, turns); d[5] = new((seed & 255) * 0.137f, loose.First, loose.Count, rig + 1);
    }

    /// The character's skin, which the renderer draws into WornAt this frame (Worn.hlsl).
    public Anatomy.WornPose? Worn;
    /// Has that done, and gives where the capsules of the pose it was made in are, for Marks; -1 when there is none to draw.
    public int OnSkin(Anatomy.WornPose? worn)
    {
        if (worn == null || FleshUsed + BodyPose.Capsules * 2 > FleshTexels) return -1;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed; worn.Mesh.Rig.CopyTo(FleshData, first); FleshUsed += BodyPose.Capsules * 2; Outlines = true; NeedsScene = UsesWorld = true; Worn = worn; return first;
    }

    /// What hangs off the character (WorldView.Loose), for the passes that have to tell it from the body.
    public (int First, int Count) Hung(IReadOnlyList<Vector4>? loose)
    {
        int n = Math.Min(loose?.Count ?? 0, FleshTexels - FleshUsed) & ~1, first = FleshUsed; if (n == 0) return (0, 0);
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        for (int i = 0; i < n; i++) FleshData[FleshUsed++] = loose![i];
        Outlines = true; return (first, n / 2);
    }

    // ---- Windburn's storm (Gale.hlsl) ----

    Span<Vector4> Gale(int style, float alpha, float p0, float p1, Vector2 lo, Vector2 hi, uint tint, bool first = false)
    {
        if (alpha <= 0.004f || hi.X <= lo.X || hi.Y <= lo.Y) return default;
        var d = first ? AddFirst(FxPipe.Gale) : Add(FxPipe.Gale, top: true); if (d.IsEmpty) return default;
        NeedsScene = true; if (style < 3) UsesWorld = true;
        d[0] = new(style, Saturate(alpha), p0, p1); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint); d[3] = d[4] = d[5] = default; return d;
    }

    /// The cyclone. foot: where it stands; radius: there; lean: how far it leans in a yalm of height (x, z); turns: how often it has gone round.
    public void Cyclone(Vector3 foot, float radius, float tall, Vector2 lean, float alpha, float gust, float turns, float seed, uint tint, Vector2 lo, Vector2 hi)
    { if (View != null && Gale(0, alpha, gust, turns, lo, hi, tint, first: true) is { IsEmpty: false } d) { d[3] = new(foot, radius); d[4] = new(lean.X, lean.Y, tall, seed); } }

    /// A crescent of cutting wind that goes along way, lying in the plane of way and along. through: where it cuts; gone: how far past that it is; span: half of it from tip to tip; since: seconds since it cut (below 0: it has yet to).
    public void Crescent(Vector3 through, Vector3 way, Vector3 along, float gone, float span, float alpha, float bright, float age, float since, int seed, uint tint)
    {
        if (View == null) return;
        Vector3 at = through + way * gone; Vector2 lo = Vector2.Zero, hi = Screen; bool blade = bright > 0.004f && View.TrySphereRect(at - way * (0.5f * span), 1.5f * span, Screen, out lo, out hi);
        if (since >= 0f && View.TryBodyRect(Screen, 0.12f, out var blo, out var bhi)) { lo = blade ? Vector2.Min(lo, blo) : blo; hi = blade ? Vector2.Max(hi, bhi) : bhi; } else if (!blade) return;
        if (Gale(1, alpha, age, span, lo, hi, tint) is { IsEmpty: false } d) { d[3] = new(at, blade ? bright : 0f); d[4] = new(way, since); d[5] = new(along, (seed & 255) * 0.137f); }
    }

    /// A feather. along: from quill to tip; across: the way its vane is spread; half: of its length; glow: how much light is in it.
    public void Feather(Vector3 at, Vector3 along, Vector3 across, float half, float alpha, float glow, int seed, uint tint)
    { CastRod(at - along * (0.62f * half), 0.01f * half, at + along * half, 0.01f * half, alpha, across, 0.08f, 0.22f * half); if (View != null && alpha > 0.004f && View.TrySphereRect(at, half * 1.08f, Screen, out var lo, out var hi) && Gale(2, alpha, half, glow, lo, hi, tint) is { IsEmpty: false } d) { d[3] = new(at, seed & 255); d[4] = new(along, 0f); d[5] = new(across, 0f); } }

    /// Wind going by at the border of the glass. blow 0..1: how hard just now.
    public void Stream(float alpha, float gust, float turns, float seed, float blow, uint tint) { if (!NoGlass && Gale(3, alpha, gust, turns, Vector2.Zero, Screen, tint) is { IsEmpty: false } d) d[3] = new(seed, blow, 0f, 0f); }

    /// A cut in the glass that gapes and closes. half: half its width, pixels.
    public void GlassCut(Vector2 from, Vector2 to, float half, float alpha, float age, int seed, uint tint)
    {
        if (NoGlass) return;
        Vector2 reach = new(Vector2.Distance(from, to) * 0.12f + half * 8f);
        if (Gale(4, alpha, age, half, Vector2.Max(Vector2.Min(from, to) - reach, Vector2.Zero), Vector2.Min(Vector2.Max(from, to) + reach, Screen), tint) is { IsEmpty: false } d) { d[3] = new(from.X, from.Y, to.X, to.Y); d[4] = new(seed & 255, 0f, 0f, 0f); }
    }

    /// One arc with its forks (Volt.hlsl). at: place and half its thickness in yalms, below 0 where a new branch starts. Hidden by whatever stands before it.
    public void Bolt(ReadOnlySpan<Vector4> at, float alpha, uint tint, int seed)
    {
        if (View == null || alpha <= 0.004f || at.Length < 2 || FleshUsed + at.Length > FleshTexels) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue); int n = FleshUsed;
        foreach (var p in at)
        {
            if (!View.TryProject(new(p.X, p.Y, p.Z), Screen, out var px, out float w) || w < 0.25f) return;
            float wide = Abs(p.W) * View.PixelsAt(w, Screen), reach = 26f * Max(wide, 0.8f);
            FleshData[n++] = new(px, p.W < 0f ? -Max(wide, 0.05f) : Max(wide, 0.05f), w); lo = Vector2.Min(lo, px - new Vector2(reach)); hi = Vector2.Max(hi, px + new Vector2(reach));
        }
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, Screen); if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        var d = Add(FxPipe.Bolt, top: true); if (d.IsEmpty) return;
        UsesWorld = Outlines = true;
        d[0] = new(FleshUsed, at.Length, Saturate(alpha), (seed & 255) * 0.137f); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint); d[3] = d[4] = d[5] = default;
        FleshUsed = n;
    }

    /// The same on the glass. at: pixel xy, 0, half its thickness in pixels, below 0 where a new branch starts.
    public void BoltGlass(ReadOnlySpan<Vector4> at, float alpha, uint tint, int seed)
    {
        if (NoGlass) return;
        if (alpha <= 0.004f || at.Length < 2 || FleshUsed + at.Length > FleshTexels) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue); int n = FleshUsed;
        foreach (var p in at) { Vector2 px = new(p.X, p.Y), reach = new(26f * Max(Abs(p.W), 0.8f)); FleshData[n++] = new(px, p.W, 0f); lo = Vector2.Min(lo, px - reach); hi = Vector2.Max(hi, px + reach); }
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, Screen); if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        var d = Add(FxPipe.Bolt, top: true); if (d.IsEmpty) return;
        Outlines = true;
        d[0] = new(FleshUsed, at.Length, Saturate(alpha), (seed & 255) * 0.137f); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint); d[3] = d[4] = d[5] = default;
        FleshUsed = n;
    }

    /// A falling chip: an extruded quad tumbling in 3D. dist: how far off it is, yalms, to be hidden by what stands before it; 0 is on the glass.
    public void Shard(Vector2 center, float size, float thickness, Vector3 rotation, float alpha, uint tint, int seed, float dist = 0f)
    {
        if (NoGlass && dist <= 0f) return;
        var d = Add(FxPipe.Shard);
        if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new(center.X, center.Y, size, thickness);
        d[1] = new(rotation, alpha);
        Span<Vector2> v = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            float a = i * (Tau / 4f) + HashRange(seed + 11 * i, -0.55f, 0.55f);
            float r = i == 0 ? 1.55f : HashRange(seed + 17 * i + 3, 0.40f, 1.0f);
            v[i] = new(Cos(a) * r, Sin(a) * r);
        }
        d[2] = new(v[0].X, v[0].Y, v[1].X, v[1].Y);
        d[3] = new(v[2].X, v[2].Y, v[3].X, v[3].Y);
        d[4] = Col(tint);
        d[5] = new((seed & 4095) * 0.01731f, dist, 0f, 0f); UsesWorld |= dist > 0f;
    }

    // ---- full screen ----

    public void Full(FxScreen style, uint color, float alpha, float p0 = 0f, float p1 = 0f, Vector2 center = default,
                        float radius = 0f, float width = 0f, bool? over = null)
    {
        if (NoGlass) return;
        _backdrop = style != FxScreen.Shock;   // a pressure wave bends what is already drawn; the others lie beneath
        var d = Add(FxPipe.Screen, over: over);
        if (d.IsEmpty) return;
        if (style is FxScreen.Shock or FxScreen.Vision or FxScreen.Haze or FxScreen.Lens or FxScreen.Water
            || (style is FxScreen.Affliction && p1 > 0.5f)) NeedsScene = true;   // stone is opaque and needs no capture
        d[0] = new((int)style, Saturate(alpha), p0, p1);   // the Intensity setting goes past 1; more than opaque would subtract the picture beneath
        d[1] = new(center.X, center.Y, radius, width);
        d[2] = Col(color);
        d[3] = default; d[4] = default; d[5] = default;
    }

    /// The colour going out of the picture in splotches, from the border in to focus (pixels). grow 0..1: none to all of it.
    public void Colourless(float alpha, float grow, Vector2 focus, int seed) { if (grow > 0f) Lens(FxLens.Colourless, alpha, Saturate(grow), (seed & 255) * 0.73f, d3: new(focus, 0f, 0f), first: true); }

    /// The colour and strength draining out of the picture, more toward the edges; sag drags it downward.
    public void Drain(float alpha, float amount, float sag) => Full(FxScreen.Affliction, 0xFFFFFFFF, alpha, amount, 1f, default, 0f, sag);

    /// A thick liquid running down from the top and standing at the bottom. grow 0..1 lets it arrive; pool is the standing depth as a
    /// fraction of the screen; opacity 1 is tar, low is honey that bends what is behind it.
    public void Goo(uint color, float alpha, float grow, float pool, float opacity, float gloss) =>
        Full(FxScreen.Affliction, color, alpha, grow, 2f, new(pool, opacity), gloss);

    /// Light or gloom leaning in from the chosen edges of a rectangle (flags: 1 top, 2 bottom, 4 left, 8 right).
    public void EdgeLight(Vector2 min, Vector2 max, int flags, uint color, float alpha, float flicker = 0f)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Screen);
        if (d.IsEmpty) return;
        d[0] = new((int)FxScreen.Edge, alpha, flags, flicker);
        d[1] = new(min.X, min.Y, max.X, max.Y);
        d[2] = Col(color);
        d[3] = default; d[4] = default; d[5] = default;
    }

    // ---- lens, world and spark passes (Afflict.hlsl) ----

    /// A lens or eye pass over the whole screen. top: above the other washes of its layer. first: beneath all of them, for a pass
    /// that rewrites the whole picture (it works from the captured game, so anything drawn before it would be lost).
    public void Lens(FxLens style, float alpha, float p0 = 0f, float p1 = 0f, uint color = 0xFFFFFFFF,
                     Vector4 d3 = default, Vector4 d4 = default, Vector4 d5 = default, bool top = false, bool first = false)
    {
        if (NoGlass) return;
        FxPipe pipe = style == FxLens.Liquid ? FxPipe.Liquid : FxPipe.Lens;
        var d = first ? AddFirst(pipe) : Add(pipe, top: top);
        if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new((int)style, Saturate(alpha), p0, p1);   // the Intensity setting goes past 1; more than opaque would subtract the picture beneath
        d[1] = new(0f, 0f, Screen.X, Screen.Y);
        d[2] = Col(color);
        d[3] = d3; d[4] = d4; d[5] = d5;
    }

    /// Water running down the glass (Flood.hlsl). A douse: seconds since it came (below 0: none), strength, seed.
    public void Drench(float alpha, float wet, float age, float seed, Vector3 thin, float opacity, float viscosity, Vector4 douseA, Vector4 douseB)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Drench);
        if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new(Saturate(alpha), wet, viscosity, opacity);
        d[1] = new(0f, 0f, Screen.X, Screen.Y);
        d[2] = new(thin, 1f);
        d[3] = new(age, seed, 0f, 0f); d[4] = douseA; d[5] = douseB;
    }

    /// A pass over the screen rectangle lo..hi that reads the game's depth. Nothing is drawn without a camera.
    public void World(FxWorld style, float alpha, Vector2 lo, Vector2 hi, float p0 = 0f, float p1 = 0f, uint color = 0xFFFFFFFF,
                      Vector4 d3 = default, Vector4 d4 = default, Vector4 d5 = default, bool top = false)
    {
        if (View == null || hi.X <= lo.X || hi.Y <= lo.Y) return;
        // the heavy styles have shaders of their own
        var d = Add(style switch { FxWorld.Tar => FxPipe.Tar, FxWorld.Rain => FxPipe.Rain,
                                   FxWorld.Dust => FxPipe.Dust, _ => FxPipe.World }, top: top);
        if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new((int)style, Saturate(alpha), p0, p1);   // the Intensity setting goes past 1; more than opaque would subtract the picture beneath
        d[1] = new(lo.X, lo.Y, hi.X, hi.Y);
        d[2] = Col(color);
        d[3] = d3; d[4] = d4; d[5] = d5;
    }

    /// The character turned to stone, and the ground round their feet (Stone.hlsl). front: how high it has come, of their height; reach: how far up the arms from the wrists; crumble 0..1: broken away again.
    /// margin: what clothes add to the body; loose: hair, tail and the like (WorldView.Loose). grey 0..1: how much of its colour it has lost.
    public void Stone(float alpha, Vector2 lo, Vector2 hi, float front, float reach, float crumble, float margin, float crust, uint tint, IReadOnlyList<Vector4>? loose, float grey = 0f)
    {
        if (View is not { Body: not null } || hi.X <= lo.X || hi.Y <= lo.Y) return;
        int n = Math.Min(loose?.Count ?? 0, FleshTexels - FleshUsed) & ~1;
        var d = Add(FxPipe.Stone, top: true); if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), front, crumble); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint);
        d[3] = new(margin, crust, reach, Saturate(grey)); d[4] = new(FleshUsed, n / 2, 0f, 0f); d[5] = default;
        NeedsScene = UsesWorld = true;
        if (n == 0) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        for (int i = 0; i < n; i++) FleshData[FleshUsed++] = loose![i];
        Outlines = true;
    }

    // ---- Doom's own passes ----

    Span<Vector4> Placed(FxPipe pipe, Vector3 centre, float radius, bool soft = false, bool top = false)
    {
        if (View is not { } v || !v.TrySphereRect(centre, radius, Screen, out var lo, out var hi)) return default;
        var d = Add(pipe, soft, top: top);
        if (d.IsEmpty) return default;
        NeedsScene = true; UsesWorld = true;
        d[1] = new(lo.X, lo.Y, hi.X, hi.Y);
        return d;
    }

    /// A star in rings with runes between them, burnt into the ground, and the light of its fire on all that is near.
    /// rings and star 0..1: how much is drawn; charge: where a run of light is on the runes, 0..1, or below 0.
    public void HexCircle(Vector3 centre, float radius, Vector2 slope, float alpha, float rings, float star, float heat, float charge, int n, int k, float turn, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Hex, centre, radius * 3f);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), charge, (seed & 4095) * 0.01731f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(centre, radius); d[4] = new(rings, star, heat, turn); d[5] = new(slope.X, slope.Y, n, k);
    }

    /// Ground torn open round something that came up: open 0..1.
    public void HexRift(Vector3 centre, float reach, float alpha, float heat, float open, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Hex, centre, reach * 1.25f);
        if (d.IsEmpty) return;
        d[0] = new(1f, Saturate(alpha), 0f, (seed & 4095) * 0.01731f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(centre, reach); d[4] = new(heat, open, 0f, 0f); d[5] = default;
    }

    /// Fire standing on the circle and along its star; height in yalms, spread 0..1 how far it has run round.
    public void Pyre(Vector3 centre, float radius, Vector2 slope, float alpha, float height, float spread, int n, int k, float turn, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Pyre, centre + new Vector3(0f, height * 0.5f, 0f), radius + height, soft: true);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(centre, radius); d[4] = new(height, spread, turn, (seed & 4095) * 0.01731f); d[5] = new(slope.X, slope.Y, n, k);
    }

    /// A horn, or a horned skull, standing at foot: grown 0..1 out of the ground, eyes the light in its sockets. fire: the way to the nearest fire (radians) and how strongly it
    /// reaches; heat: the glow of the hole it came from; earth 0..1: how much of the heap round it is left. front: over the fire, for one nearer than it.
    /// root: how thick a horn is at its foot; of a skull, how far it has rolled to the side, radians.
    public void Relic(bool skull, Vector3 foot, float scale, float facing, float lean, float grown, float alpha, Vector2 fire, float heat, float earth, float eyes, float span, float root, uint tint, bool tinted, int seed, bool front)
    {
        Vector3 z = new(Sin(facing), 0f, Cos(facing)); CastRelic(skull, foot, scale, facing, lean, grown, alpha, span, root, (seed & 4095) * 0.01731f);
        var d = Placed(FxPipe.Relic, foot + new Vector3(0f, 0.55f * scale, 0f) + z * (skull ? 0f : 0.62f * scale), scale * (skull ? 1.22f : 1.15f), top: front);
        if (d.IsEmpty) return;
        d[0] = new(fire.X, Saturate(alpha), eyes, fire.Y);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, scale); d[4] = new(facing, lean, grown, heat); d[5] = new((skull ? 1f : 0f) + 0.4f * Saturate(earth), span, root, (seed & 4095) * 0.01731f);
    }

    /// Snow over the whole scene: depth 0..1, reach how far out from origin it lies (yalms), rime what the character carries, flakes the fall in the distance, thaw how wet it leaves the ground it has gone from.
    public void SnowCover(Vector3 origin, float alpha, float depth, float reach, float rime, Vector3 wind, float gust, uint tint, bool tinted, int seed, float thaw = 0f, float bare = 0f)
    {
        if (View == null) return;
        var d = Add(FxPipe.Snow);
        if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new(0f, Saturate(alpha), Saturate(bare), 0f);
        d[1] = new(0f, 0f, Screen.X, Screen.Y);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(wind.X, wind.Z, gust, (seed & 1023) * 0.0371f); d[4] = new(depth, reach, rime, 0f); d[5] = new(origin, Saturate(thaw));
    }

    /// Snow falling through all the air in sight, thick 0..1.
    public void Flurry(float alpha, float thick, Vector3 wind, float gust, uint tint, bool tinted, int seed)
    {
        if (View == null || thick <= 0.002f || alpha <= 0.002f) return;
        var d = Add(FxPipe.Flurry);
        if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new(0f, Saturate(alpha), 0f, 0f); d[1] = default;
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(wind.X, wind.Z, gust, (seed & 1023) * 0.0371f); d[4] = new(Saturate(thick), 0f, 0f, 0f); d[5] = default;
    }

    /// Rain, drop by drop, falling at so many yalms a second, each a little its own way. wind: as it blows now; carried: how far it has blown since the rain began. seconds: how long it has been falling. light: lightning on it.
    public void Downpour(float alpha, float thick, Vector2 wind, Vector2 carried, float fall, float seconds, float light, uint tint, int seed)
    {
        if (View == null || thick <= 0.002f || alpha <= 0.002f) return;
        var d = Add(FxPipe.Downpour);
        if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new(0f, Saturate(alpha), 0f, 0f); d[1] = default; d[2] = Col(tint);
        d[3] = new(wind.X, wind.Y, fall, (seed & 1023) * 0.0371f); d[4] = new(Saturate(thick), seconds, light, 0f); d[5] = new(carried, 0f, 0f);
    }

    /// A cluster of ice crystals standing at foot, its tallest height yalms: grown 0..1 out of the ground, lean the way it bows (x, z), snow lodged on it, charge a light that runs up through it.
    public void IceCluster(Vector3 foot, float height, float grown, int count, float snow, Vector2 lean, float spread, float alpha, float charge, uint tint, bool tinted, int seed)
    {
        Vector4 how = new(grown, count, snow, 0f), stands = new(lean, spread, (seed & 1023) * 0.0173f); CastIce(foot, height, how, stands, alpha * 0.85f);      // some light comes through
        var d = Placed(FxPipe.Ice, foot + new Vector3(lean.X * 0.17f, 0.5f, lean.Y * 0.17f) * height, height * (0.62f + 0.16f * spread));
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), charge, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, height); d[4] = how; d[5] = stands;
    }

    /// A burning candle standing at foot: radius in yalms, height in radii, lean how far the tip of its flame is blown (radii), fire the light round its foot.
    public void CandleSolid(Vector3 foot, float radius, float height, float alpha, float burn, float flicker, Vector2 lean, float fire, uint tint, bool tinted, int seed)
    {
        CastRod(foot, radius, foot + new Vector3(0f, height * radius, 0f), radius * 0.92f, alpha, cap: 0.4f);
        var d = Placed(FxPipe.Candle, foot + new Vector3(0f, (height + 5f) * 0.5f * radius, 0f), ((height + 5f) * 0.5f + 1.6f) * radius, top: true);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, radius); d[4] = new(height, burn, flicker, fire); d[5] = new(lean, (seed & 4095) * 0.01731f, 0f);
    }

    /// A segment (or, with a == b, a point) in the world with radius ra to rb. minPx keeps far ones from vanishing;
    /// softness is how far behind a surface it takes to hide it; glow widens the drawn halo.
    public void Spark(FxSpark style, Vector3 a, Vector3 b, float ra, float rb, uint color, float intensity, int seed,
                      float glow = 1f, float minPx = 0.7f, float softness = 0.04f)
    {
        if (View == null || (color >> 24) == 0) return;
        if (style == FxSpark.Chip) CastRod(a, ra, b, a == b ? ra : rb, (color >> 24) / 255f);
        var d = Add(FxPipe.Spark);
        if (d.IsEmpty) return;
        UsesWorld = true;
        d[0] = new(a, ra); d[1] = new(b, rb);
        d[2] = Col(color);
        d[3] = new((int)style, intensity, (seed & 1023) * 0.0137f, minPx);
        d[4] = new(softness, glow, 0f, 0f);
        d[5] = default;
    }

    // ---- tentacles: meshes with a depth buffer of their own (Tentacle.hlsl) ----

    public const int FleshTexels = 1024 * 24, ArmRows = 64;
    const int MaxCups = 176;
    /// One arm to draw: which layer, where its header is in FleshData, and how many cups it has.
    /// Size: half its thickness in pixels where that is greatest; 0 when none of it is on the screen, and then only its shadow is drawn.
    public readonly record struct Arm(bool Over, int First, int Cups, float Size);
    public readonly List<Arm> Arms = new(32);
    public Vector4[] FleshData = [];
    public int FleshUsed;
    static readonly float[] ArmK = new float[ArmRows];

    /// A tentacle, from its tip (row 0) to its root, up to ArmRows rows. In the world, or on the screen when `screen` (pixels, z toward the viewer).
    /// belly: which way its suckers face at each row. Returns the arm's place in FleshData for Burrow, or -1 when there was no room.
    public int Tentacle(ReadOnlySpan<Vector3> at, ReadOnlySpan<float> radius, ReadOnlySpan<Vector3> belly, bool screen, float alpha, float wet, float agitation,
                        float ground, uint tint, bool tinted, uint slime, float slimed, int seed, float smallest = 0f)
    {
        int n = Math.Min(at.Length, ArmRows), need = 4 + 2 * n + MaxCups;
        if (n < 4 || alpha <= 0.004f || FleshUsed + need > FleshTexels) return -1;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed, cups = first + 4 + 2 * n, count = 0;
        var d = FleshData.AsSpan();
        float k = 0f, number = (seed & 1023) * 0.0137f, size = 0f;
        Span<float> scale = stackalloc float[n];     // pixels to a unit
        for (int i = 0; i < n; i++)
        {
            if (i > 0) k += Vector3.Distance(at[i], at[i - 1]) / Max(0.5f * (radius[i] + radius[i - 1]), 1e-4f);
            ArmK[i] = k;
            scale[i] = 1f;
            Vector2 px = new(at[i].X, at[i].Y);
            bool seen = screen;
            if (!screen && View != null) { seen = View.TryProject(at[i], Screen, out px, out float w); scale[i] = seen ? View.PixelsAt(w, Screen) : 0f; }
            float half = radius[i] * scale[i], margin = half * 4f + 0.04f * Screen.Y;      // wide enough for the stretch to the next row
            if (seen && px.X > -margin && px.Y > -margin && px.X < Screen.X + margin && px.Y < Screen.Y + margin) size = Max(size, half);
            d[first + 4 + 2 * i] = new(at[i], radius[i]); d[first + 5 + 2 * i] = new(belly[i], k);
        }
        // two rows of cups, set alternately, as large as they fit; smaller ones crowd toward the tip
        // all the way down: a long arm sets them wider rather than running out
        float pitch = Max(0.62f, (k - 1.6f) / MaxCups);
        int row = 0;
        for (int j = 0; count < MaxCups; j++)
        {
            float want = 1.1f + j * pitch;
            if (want > k - 0.5f) break;
            while (row < n - 2 && ArmK[row + 1] < want) row++;
            float x = row + Saturate((want - ArmK[row]) / Max(ArmK[row + 1] - ArmK[row], 1e-4f));
            float thick = Lerp(radius[row], radius[row + 1], x - row);
            if (thick < smallest || thick * Max(scale[row], scale[row + 1]) < 1.6f) continue;      // too small to see
            float h = Hash01(seed + j * 31);
            d[cups + count++] = new(x, (j & 1) == 0 ? 1f : -1f, (0.48f + 0.05f * h) * Smooth(Saturate(want / 4f + 0.45f)), h);
        }
        d[first] = new(n, number, screen ? 1f : 0f, ground);
        d[first + 1] = new(Saturate(alpha), wet, agitation, cups);
        d[first + 2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[first + 3] = Col(slime) with { W = slimed };
        FleshUsed = cups + count;
        Arms.Add(new Arm(Over, first, count, size));
        if (!screen) UsesWorld = true;
        NeedsScene = true;
        return first;
    }

    // ---- forged iron: meshes in the same pass and depth buffer (Chain.hlsl) ----

    public enum IronKind : byte { Link, Cuff, Stake }
    /// Some pieces of iron to draw: which layer, where their header is in FleshData, how many; Fine: large enough on the screen for the full mesh.
    public readonly record struct Forged(bool Over, IronKind Kind, int First, int Count, bool Fine);
    public readonly List<Forged> Irons = new(32);

    /// Pieces of one kind, four float4 each as Chain.hlsl lays them out; in the world, or on the screen when `screen` (pixels, z toward the viewer). size: a piece's, in pixels.
    public void Iron(IronKind kind, ReadOnlySpan<Vector4> pieces, bool screen, float alpha, float ground, float size, uint tint, bool tinted, uint slime, int seed)
    {
        int n = Math.Min(pieces.Length, FleshTexels - FleshUsed - 4) / 4;
        if (n <= 0 || alpha <= 0.004f || !screen && View == null) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed;
        FleshData[first] = new(n, (seed & 1023) * 0.0137f, screen ? 1f : 0f, ground);
        FleshData[first + 1] = new(Saturate(alpha), 0f, 0f, 0f);
        FleshData[first + 2] = Col(tint) with { W = tinted ? 1f : 0f };
        FleshData[first + 3] = Col(slime);
        pieces[..(n * 4)].CopyTo(FleshData.AsSpan(first + 4));
        FleshUsed += 4 + n * 4;
        Irons.Add(new Forged(Over, kind, first, n, size > 46f));
        if (!screen) UsesWorld = true;
        NeedsScene = true;
    }

    // ---- rope, and the poles it hangs from: meshes in the same pass and depth buffer (Rope.hlsl) ----

    /// One rope or pole to draw: where its header is, how many stray fibres it has, and which of the meshes it needs.
    public readonly record struct Laid(bool Over, int First, int Hairs, bool Long, bool Round);
    public readonly List<Laid> Cords = new(48);

    /// A rope along these points, or with `wood` a pole; in the world, or on the screen when `screen` (pixels, z toward the viewer). side: any way across it where it begins, that
    /// does not turn from one frame to the next. open: how much light reaches each point, film: how wet it is with slime; either may be empty. turns: a closed loop, whose lay must meet.
    public void Cord(ReadOnlySpan<Vector3> at, ReadOnlySpan<float> radius, ReadOnlySpan<float> open, ReadOnlySpan<float> film, Vector3 side, bool screen, bool wood, int fibre,
                     float alpha, float ground, uint tint, bool tinted, uint slime, int seed, bool closed = false)
    {
        int n = at.Length;
        if (n < 3 || alpha <= 0.004f || !screen && View == null || FleshUsed + 4 + 3 * n > FleshTexels) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed; var d = FleshData.AsSpan(first);
        float k = 0f, size = 0f, total = 0f, thick = 0f; bool seen = false;
        for (int i = 0; i < n; i++) thick = Max(thick, radius[i]);
        if (closed)
        {
            for (int i = 1; i < n; i++) total += Vector3.Distance(at[i], at[i - 1]) / (2f * thick);
            const float lay = 3.5f; total = Max(1f, Round(total / lay)) * lay / Max(total, 1e-3f);
        }
        else total = 1f;
        for (int i = 0; i < n; i++)
        {
            Vector3 along = at[Math.Min(i + 1, n - 1)] - at[Math.Max(i - 1, 0)];
            float l = along.Length(); along = l > 1e-6f ? along / l : Vector3.UnitX;
            Vector3 y = screen ? Vector3.UnitZ - along * along.Z : side - along * Vector3.Dot(side, along);
            if (screen && y.LengthSquared() < 0.05f) y = side - along * Vector3.Dot(side, along);
            if (y.LengthSquared() < 1e-8f) y = Vector3.Cross(along, Abs(along.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            side = Vector3.Normalize(y);
            if (i > 0) k += Vector3.Distance(at[i], at[i - 1]) / (2f * thick) * total;
            Vector2 px = new(at[i].X, at[i].Y); float scale = 1f; bool here = screen;
            if (!screen) { here = View!.TryProject(at[i], Screen, out px, out float w); scale = here ? View.PixelsAt(w, Screen) : 0f; }
            float reach = Screen.Y * 0.12f + radius[i] * scale * 3f;
            if (here && px.X > -reach && px.Y > -reach && px.X < Screen.X + reach && px.Y < Screen.Y + reach) { seen = true; size = Max(size, radius[i] * scale); }
            d[4 + i * 3] = new(at[i], radius[i]); d[5 + i * 3] = new(side, k);
            d[6 + i * 3] = new(open.IsEmpty ? 1f : Saturate(open[i]), film.IsEmpty ? 0f : film[i], 0f, 0f);
        }
        if (!seen && (screen || !Shadows)) return;      // out of sight, its shadow may still be in it
        d[0] = new(n, (seed & 1023) * 0.0137f, screen ? 1f : 0f, ground);
        d[1] = new(Saturate(alpha), wood ? 1f : 0f, Math.Clamp(fibre, 0, 2), k);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = Col(slime);
        FleshUsed += 4 + 3 * n;
        int hairs = wood || size < 2.2f ? 0 : (int)Min(k * (size > 6f ? 7f : 4f), 900f);
        Cords.Add(new Laid(Over, first, hairs, k > 34f && size > 4f, size > 4f));
        if (!screen) UsesWorld = true;
        NeedsScene = true;
    }

    /// The broken ground about a stake (broken 0..1).
    public void Shackle(Vector3 foot, float reach, float alpha, float broken, int seed)
    {
        if (broken <= 0.01f || View == null) return;
        var d = Placed(FxPipe.Shackle, foot, reach * 2.8f);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f); d[2] = default; d[3] = new(foot, reach); d[4] = new(broken, (seed & 1023) * 0.0171f, 0f, 0f); d[5] = default;
    }

    // ---- water in the world: meshes in the same pass and depth buffer (Flood.hlsl) ----

    public const int WaterSide = 128;
    /// The flood's surface: height above the header's, how full the cell is, foam, height of the ground.
    public Vector4[] WaterGrid = [];
    public bool HasWater { get; private set; }
    /// The layer it is in, and its header's place in FleshData.
    public bool WaterOver { get; private set; }
    public int WaterFirst { get; private set; }
    /// The streams' places in FleshData; and where the crowns and drops lie there, and how many.
    public readonly List<int> Streams = new(8);
    public (int First, int Count) Crowns, Droplets;
    readonly List<Vector4> _crowns = new(64), _droplets = new(1024);

    /// Starts this frame's water: fill WaterGrid, add streams, crowns and drops, then EndWater. False when there was no room, or there is water already.
    public bool BeginWater(Vector2 first, float cell, float from, float depth, float alpha, Vector3 thin, Vector3 deep, float opacity, float viscosity)
    {
        if (View == null || HasWater || FleshUsed + 4 > FleshTexels) return false;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        if (WaterGrid.Length == 0) WaterGrid = new Vector4[WaterSide * WaterSide];
        HasWater = true; WaterOver = Over; WaterFirst = FleshUsed;
        FleshData[FleshUsed++] = new(first, cell, from);
        FleshData[FleshUsed++] = new(Saturate(alpha), depth, viscosity, opacity);
        FleshData[FleshUsed++] = new(thin, 0f);
        FleshData[FleshUsed++] = new(deep, 0f);
        NeedsScene = true; UsesWorld = true;
        return true;
    }

    /// A stream from its source down: at each row its place and radius, then the way it moves and the moment it left.
    public void WaterStream(ReadOnlySpan<Vector4> rows, float alpha, float seed, float radius)
    {
        if (FleshUsed + 4 + rows.Length > FleshTexels) return;
        Streams.Add(FleshUsed);
        FleshData[FleshUsed] = new(rows.Length / 2, seed, 0f, 0f); FleshData[FleshUsed + 1] = new(alpha, radius, 0f, 0f);
        FleshData[FleshUsed + 2] = FleshData[FleshUsed + 3] = default;
        rows.CopyTo(FleshData.AsSpan(FleshUsed + 4));
        FleshUsed += 4 + rows.Length;
    }

    /// The sheet thrown up in a ring where something lands; age 0..1.
    public void WaterCrown(Vector3 at, float radius, float height, float age, float seed) { _crowns.Add(new(at, radius)); _crowns.Add(new(height, age, seed, 0f)); }
    public void WaterDrop(Vector3 at, Vector3 way, float radius) { _droplets.Add(new(at, radius)); _droplets.Add(new(way, 0f)); }

    public void EndWater()
    {
        Crowns = Lay(_crowns); Droplets = Lay(_droplets);
        (int, int) Lay(List<Vector4> from)
        {
            int first = FleshUsed, n = Math.Min(from.Count, FleshTexels - FleshUsed) & ~1;
            for (int i = 0; i < n; i++) FleshData[first + i] = from[i];
            FleshUsed += n;
            return (first, n / 2);
        }
    }

    // ---- tar in the world: a sheet over the ground, a mesh as the flood is, that can lie there beside it (Tar.hlsl) ----

    /// The sheet's surface, WaterSide cells a side: height above the header's, how full the cell is, how lately it was stirred, height of the ground.
    public Vector4[] TarGrid = [];
    public bool HasTar { get; private set; }
    public bool TarOver { get; private set; }
    public int TarFirst { get; private set; }

    /// Starts this frame's sheet of tar: fill TarGrid, then PlaceMeshes. False when there was no room, or there is one already.
    public bool BeginTar(Vector2 first, float cell, float from, float depth, float alpha, uint tint, bool tinted, int seed)
    {
        if (View == null || HasTar || FleshUsed + 3 > FleshTexels) return false;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        if (TarGrid.Length == 0) TarGrid = new Vector4[WaterSide * WaterSide];
        HasTar = true; TarOver = Over; TarFirst = FleshUsed;
        FleshData[FleshUsed++] = new(first, cell, from); FleshData[FleshUsed++] = new(Saturate(alpha), depth, (seed & 1023) * 0.0137f, tinted ? 1f : 0f); FleshData[FleshUsed++] = Col(tint);
        NeedsScene = true; UsesWorld = true;
        return true;
    }

    // ---- shadow hands and what goes with them: flat silhouettes worked out per pixel (Shade.hlsl) ----

    public const int HandPoints = 25;
    /// A hand's outline is in FleshData this frame.
    public bool Outlines { get; private set; }

    Span<Vector4> Paper(int kind, float alpha, Vector2 lo, Vector2 hi, uint tint, bool tinted, bool top)
    {
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, Screen);
        if (hi.X <= lo.X || hi.Y <= lo.Y || alpha <= 0.004f) return default;
        var d = Add(FxPipe.Shade, top: top);
        if (d.IsEmpty) return default;
        d[0] = new(kind, Saturate(alpha), 0f, 0f); d[1] = new(lo.X, lo.Y, hi.X, hi.Y); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = d[4] = d[5] = default;
        return d;
    }

    /// An arm and the hand at its end: points in pixels with their radius, and how far away they are (0: on the screen). fingers: five of five points, from the wrist to the tip, the farthest finger first.
    /// unit: the hand's length in pixels; near: how much nearer than its bones it is drawn (yalms). eye: where one is in the palm (x, y, half its width, open); look: where it looks, its roll and its style.
    public void ShadeHand(ReadOnlySpan<Vector4> arm, ReadOnlySpan<Vector4> fingers, float unit, float near, float alpha, uint tint, bool tinted, int seed, Vector4 eye = default, Vector4 look = default)
    {
        int n = arm.Length;
        if (n < 2 || fingers.Length != HandPoints || unit < 3f || alpha <= 0.004f || FleshUsed + 4 + n + HandPoints > FleshTexels) return;
        float glow = Max(unit * 0.15f, 3f), line = Max(unit * 0.017f, 1.1f);
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var p in arm) { Vector2 c = new(p.X, p.Y), r = new(p.Z); lo = Vector2.Min(lo, c - r); hi = Vector2.Max(hi, c + r); }
        foreach (var p in fingers) { Vector2 c = new(p.X, p.Y), r = new(p.Z); lo = Vector2.Min(lo, c - r); hi = Vector2.Max(hi, c + r); }
        Vector2 margin = new(glow + unit * 0.04f); lo = Vector2.Max(lo - margin, Vector2.Zero); hi = Vector2.Min(hi + margin, Screen);
        if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed; bool screen = arm[0].W <= 0f; var d = FleshData.AsSpan(first);
        d[0] = new(n, screen ? 1f : 0f, (seed & 1023) * 0.0137f, unit); d[1] = new(glow, line, near, 0f); d[2] = eye; d[3] = look;
        arm.CopyTo(d[4..]); fingers.CopyTo(d[(4 + n)..]); FleshUsed += 4 + n + HandPoints; Outlines = true;
        if (!screen) UsesWorld = true;
        NeedsScene = true;
        // only the squares it comes near, and in each only the part of the arm that does
        float step = Ceiling(Max(40f, Max(hi.X - lo.X, hi.Y - lo.Y) / 14f)), half = step * 0.7072f;
        for (float y = Floor(lo.Y); y < hi.Y; y += step)
            for (float x = Floor(lo.X); x < hi.X; x += step)
            {
                Vector2 c = new(x + step * 0.5f, y + step * 0.5f); int from = -1, to = -1; bool hand = false;
                for (int i = 1; i < n; i++) if (Off(c, arm[i - 1], arm[i]) < half + margin.X) { if (from < 0) from = i - 1; to = i; }
                for (int i = 0; i < HandPoints && !hand; i++) if (i % 5 != 0) hand = Off(c, fingers[i - 1], fingers[i]) < half + margin.X;
                if (from < 0 && !hand) continue;
                var q = Paper(0, alpha, new(x, y), new(x + step, y + step), tint, tinted, top: true);
                if (q.IsEmpty) continue;
                q[0].Z = first; q[3] = new(Math.Max(from, 0), Math.Max(to, 0), hand ? 1f : 0f, 0f);
            }
        static float Off(Vector2 p, Vector4 a, Vector4 b)
        {
            Vector2 s = new(a.X, a.Y), e = new Vector2(b.X, b.Y) - s;
            return Vector2.Distance(p, s + e * Saturate(Vector2.Dot(p - s, e) / Max(e.LengthSquared(), 1e-3f))) - Max(a.Z, b.Z);
        }
    }

    /// The splash of ink on the ground a hand comes out of; open 0..1. eye: how open the one in it is, where it looks, and its roll.
    public void ShadeBlot(Vector3 foot, float reach, float alpha, float open, Vector4 eye, int style, uint tint, bool tinted, int seed)
    {
        if (open <= 0.01f || alpha <= 0.004f) return;
        var d = Placed(FxPipe.Shade, foot, reach * 2.25f);
        if (d.IsEmpty) return;
        d[0] = new(1f, Saturate(alpha), open, (seed & 1023) * 0.0137f); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, reach); d[4] = eye; d[5] = new(style, 0f, 0f, 0f);
    }

    /// An eye; half: half its width in pixels, dist how far away it is (0: on the screen).
    public void ShadeEye(Vector2 at, float half, float roll, float alpha, float open, Vector2 gaze, int style, float dist, float beat, bool mirror, uint tint, bool tinted, int seed)
    {
        Vector2 r = new(half * 2.05f);
        var d = Paper(2, alpha, at - r, at + r, tint, tinted, top: true);
        if (d.IsEmpty) return;
        d[0].W = (seed & 1023) * 0.0137f; d[3] = new(at, half, roll); d[4] = new(Saturate(open), gaze.X, gaze.Y, style); d[5] = new(dist, beat, mirror ? 1f : 0f, 0f);
        UsesWorld |= dist > 0f;
    }

    /// Torn paper closing in from the edges of the screen; close 0..1.
    public void ShadeBorder(float alpha, float close, float beat, uint tint, bool tinted, int seed)
    {
        if (NoGlass) return;
        var d = Paper(3, alpha, Vector2.Zero, Screen, tint, tinted, top: false);
        if (d.IsEmpty) return;
        d[0].Z = close; d[0].W = (seed & 1023) * 0.0137f; d[3] = new(beat, 0f, 0f, 0f);
    }

    /// Darkness standing off: clear for so many yalms round the character, thick so many farther on, and how thick at most. Only where there is a camera: it reads the game's depth.
    public void ShadeFog(float alpha, float clear, float range, float most, uint tint, bool tinted, int seed)
    {
        var d = Paper(5, alpha, Vector2.Zero, Screen, tint, tinted, top: false);
        if (d.IsEmpty) return;
        d[0].W = (seed & 1023) * 0.0137f; d[3] = new(clear, Max(range, 0.1f), most, 0f);
    }

    /// A scrap of the same paper; flat -1..1: how far it is turned toward the viewer.
    public void ShadeScrap(Vector2 at, float size, float turn, float flat, float alpha, float dist, uint tint, bool tinted, int seed)
    {
        Vector2 r = new(size * 2.1f);
        var d = Paper(4, alpha, at - r, at + r, tint, tinted, top: true);
        if (d.IsEmpty) return;
        d[0].W = (seed & 1023) * 0.0137f; d[3] = new(at, size, turn); d[4] = new(dist, flat, 0f, 0f);
        UsesWorld |= dist > 0f;
    }

    // ---- slime: solids and films that run together, worked out per pixel (Slime.hlsl) ----

    /// The most pieces one body of slime may be made of.
    public const int MostGel = 64;

    /// A body of slime in the world, all its pieces run together over about `blend` yalms. Two float4 a piece. A rod: one end and its radius + 4 x the number of the string of rods it is
    /// one of, then the other end and its radius. A pool: its middle and 4 x such a number, then its reach, its height, 0 and -1. lively 0..1: how much it stirs.
    /// tar: of Sludge's stuff instead, and one with the sheet of it where there is one (BeginTar).
    public void Gel(ReadOnlySpan<Vector4> pieces, float blend, float alpha, float lively, uint tint, bool tinted, int seed, bool tar = false)
    {
        int n = Math.Min(pieces.Length / 2, MostGel);
        CastGel(pieces[..(2 * n)], alpha * (tar ? 1f : 0.75f));       // slime lets some light through
        if (n == 0 || alpha <= 0.004f || View == null || FleshUsed + 2 * n > FleshTexels) return;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 0; i < n; i++)
        {
            Vector4 a = pieces[2 * i], b = pieces[2 * i + 1]; Vector3 p = new(a.X, a.Y, a.Z), q = new(b.X, b.Y, b.Z);
            if (b.W < 0f) { Vector3 r = new(b.X, b.Y, b.X); lo = Vector3.Min(lo, p - r with { Y = 0f }); hi = Vector3.Max(hi, p + r); }
            else { Vector3 r = new(Max(a.W % 4f, b.W)); lo = Vector3.Min(lo, Vector3.Min(p, q) - r); hi = Vector3.Max(hi, Vector3.Max(p, q) + r); }
        }
        var d = Placed(tar ? FxPipe.Pitch : FxPipe.Gel, (lo + hi) * 0.5f, Vector3.Distance(lo, hi) * 0.5f + blend, top: true);
        if (d.IsEmpty) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        // no more of the screen than its corners take in
        Vector2 from = new(float.MaxValue), to = new(float.MinValue); bool whole = true;
        for (int i = 0; i < 8; i++)
        {
            Vector3 c = new((i & 1) == 0 ? lo.X - blend : hi.X + blend, (i & 2) == 0 ? lo.Y - 0.02f : hi.Y + blend, (i & 4) == 0 ? lo.Z - blend : hi.Z + blend);
            if (!View.TryProject(c, Screen, out var px, out float w) || w < 0.4f) { whole = false; break; }
            from = Vector2.Min(from, px); to = Vector2.Max(to, px);
        }
        if (whole) d[1] = new(Max(from.X, d[1].X), Max(from.Y, d[1].Y), Max(Min(to.X, d[1].Z), from.X), Max(Min(to.Y, d[1].W), from.Y));
        d[0] = new(0f, Saturate(alpha), lively, (seed & 1023) * 0.0137f); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(FleshUsed, n, blend, 0f); d[4] = tar && HasTar ? FleshData[TarFirst] : default; d[5] = tar && HasTar ? new(FleshData[TarFirst + 1].Z, 0f, 0f, 0f) : default;
        pieces[..(2 * n)].CopyTo(FleshData.AsSpan(FleshUsed)); FleshUsed += 2 * n; Outlines = true;
    }

    /// The most drips and blobs on the glass at once: a tile says which are near it in three numbers of 24 bits.
    public const int MostOoze = 72;

    /// Slime on the glass: it comes in from the edges (close: how far, 1 as usual) and runs together with these drips and blobs, two float4 each: one end in pixels and its radius, then the other.
    /// tar: of Sludge's stuff.
    public void Ooze(ReadOnlySpan<Vector4> drops, float close, float alpha, float age, uint tint, bool tinted, int seed, bool tar = false)
    {
        if (NoGlass) return;
        int n = Math.Min(drops.Length / 2, MostOoze);
        if (alpha <= 0.004f || close <= 0.004f || FleshUsed + 2 * n > FleshTexels) return;
        if (FleshData.Length == 0) FleshData = new Vector4[FleshTexels];
        int first = FleshUsed; drops[..(2 * n)].CopyTo(FleshData.AsSpan(first)); FleshUsed += 2 * n; Outlines = true; NeedsScene = true;
        // only the squares it comes near, and in each only the drops that do
        float unit = Screen.Y / 1080f, blend = 34f * unit, step = Ceiling(Screen.Y / 12f), half = step * 0.7072f, reach = 240f * unit * close + blend; Span<int> near = stackalloc int[3];
        for (float y = 0f; y < Screen.Y; y += step)
            for (float x = 0f; x < Screen.X; x += step)
            {
                Vector2 c = new(x + step * 0.5f, y + step * 0.5f); near.Clear();
                for (int i = 0; i < n; i++)
                {
                    Vector4 a = drops[2 * i], b = drops[2 * i + 1]; Vector2 s = new(a.X, a.Y), e = new Vector2(b.X, b.Y) - s;
                    if (Vector2.Distance(c, s + e * Saturate(Vector2.Dot(c - s, e) / Max(e.LengthSquared(), 1e-3f))) < Max(a.Z, b.Z) + half + blend) near[i / 24] |= 1 << i % 24;
                }
                if ((near[0] | near[1] | near[2]) == 0 && x > reach && y > reach && x + step < Screen.X - reach && y + step < Screen.Y - reach) continue;
                var d = Add(FxPipe.Ooze, top: tar); if (d.IsEmpty) return;
                d[0] = new(first, Saturate(alpha), close, (seed & 1023) * 0.0137f); d[1] = new(x, y, Min(x + step, Screen.X), Min(y + step, Screen.Y)); d[2] = Col(tint) with { W = tinted ? 1f : 0f };
                d[3] = new(near[0], near[1], near[2], age); d[4] = new(blend, unit, tar ? 1f : 0f, 0f); d[5] = default;
            }
    }

    /// Lays this layer's meshes (tentacles, iron, water) into it here, all of them together. Once a layer and frame is enough; more does nothing.
    public void PlaceMeshes()
    {
        foreach (var r in B[Over ? 5 : 2].Runs) if (r.Pipe == FxPipe.Flesh) return;
        var d = Add(FxPipe.Flesh, top: true);
        if (d.IsEmpty) return;
        d[0] = new(0f, 1f, 0f, 0f); d[1] = new(0f, 0f, Screen.X, Screen.Y);
    }

    /// The hole that arms came up through: open 0..1, rot how far it has crept 0..1.
    public void Burrow(Vector3 foot, float reach, float alpha, float open, float rot, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Burrow, foot, reach * 3.2f);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, reach); d[4] = new(open, rot, (seed & 1023) * 0.0171f, 0f); d[5] = default;
    }

    /// Harness: build baked textures on the spot instead of on a worker.
    public bool BakeNow;

    /// The fire field along the edges; the Fire profile must have been filled this frame.
    /// The profile: height now, heat, and the height without its flicker, which the smoke goes by. steadyPx: the tallest of those.
    public void FireField(float intensity, float tallestPx, float steadyPx, Vector4 tint, float tintAmount)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Fire, soft: true);
        if (d.IsEmpty) return;
        d[0] = new(intensity, tallestPx, tintAmount, steadyPx);
        d[1] = tint;
        d[2] = default; d[3] = default; d[4] = default; d[5] = default;
    }

    /// The frost film: progress 0..1 reveals the baked ferns in the order they grew.
    public void FrostFilm(FrostBake bake, float progress, float alpha, float age, uint tint)
    {
        if (NoGlass) return;
        var d = Add(FxPipe.Frost);
        if (d.IsEmpty) return;
        Frost = bake; NeedsScene = true;
        d[0] = new(progress, Saturate(alpha), age, 0f);
        d[1] = Col(tint);
        d[2] = default; d[3] = default; d[4] = default; d[5] = default;
    }
}
