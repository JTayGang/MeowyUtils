namespace RealDebuffs.Effects.Framework;

/// Which vertex/pixel pair of Fx.hlsl draws an instance. Order is the renderer's and the lab's table: append only.
public enum FxPipe { Strip, Sprite, Soft, Facet, Shard, Screen, Fire, Frost, Lens, World, Spark, Liquid, Stone, Tar, Rain, Dust, Script, Hex, Pyre, Relic, Candle, Snow, Ice, Flesh, Burrow, Flurry, Count }

/// Strip pixel styles.
public enum FxStrip { Glow, Fracture, Wound, Shade }

/// Sprite styles (Sprite pipe: sharp; Soft pipe: flame and smoke at half resolution).
public enum FxSprite { Orb, Crush, Flake, Star, Streak, Flame, Smoke, Bokeh, Candle, FireRing }

/// Full-screen styles of the Screen pipe.
public enum FxScreen { Wash, Vignette, Shock, Vision, Haze, Edge, Lens, Water, Affliction }

// The three enums below are the style numbers of Afflict.hlsl: append only.

/// Passes that work on the picture as a lens or an eye would (Lens pipe).
public enum FxLens { Drowse, Concuss, Liquid, Grade, Flush, Stale }

/// Passes that rebuild each pixel's place in the world from the game's depth (World pipe).
public enum FxWorld { Stone, Tar, Rain, Dust, Light, Scorch, Membrane, Bands, Tag, Echo, Pallor }

/// Small things with a place in the world, hidden by whatever stands in front of them (Spark pipe).
public enum FxSpark { Arc, Mote, Chip, Vapor, Strand, Ash }

/// One frame of the Fx layer: instances of six float4 each, in two layers (under the strokes, over everything), each drawn in three
/// steps: the backdrop (washes, vignettes, haze), then soft matter at half resolution (fire, smoke), then the sharp geometry. Harness-safe: the host renderer and gpu_lab both read exactly this.
public sealed class FxBatch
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

    /// Materials add to this layer; SceneRenderer sets it (regions under, strokes and particles over).
    public bool Over;
    public bool NeedsScene;
    /// The frost film to sample this frame, if any (baked once per freeze).
    public FrostBake? Frost;
    /// Width and height in pixels of the screen the instances are laid out on.
    public Vector2 Screen;
    public int Dropped;

    public bool HasUnder => B[0].Count + B[1].Count + B[2].Count > 0;
    public bool HasOver => B[3].Count + B[4].Count + B[5].Count > 0;
    public bool HasContent => HasUnder || HasOver;

    public void Clear()
    {
        foreach (var b in B) { b.Count = 0; b.Runs.Clear(); }
        Over = false; NeedsScene = false; Frost = null; Dropped = 0; UsesWorld = false; Snapshot = -1; View = null; ViewDepth = 0f;
        FleshUsed = 0; Arms.Clear();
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

    /// A falling chip: an extruded quad tumbling in 3D.
    public void Shard(Vector2 center, float size, float thickness, Vector3 rotation, float alpha, uint tint, int seed)
    {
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
        d[5] = new((seed & 4095) * 0.01731f, 0f, 0f, 0f);
    }

    // ---- full screen ----

    public void Full(FxScreen style, uint color, float alpha, float p0 = 0f, float p1 = 0f, Vector2 center = default,
                        float radius = 0f, float width = 0f, bool? over = null)
    {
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

    /// Petrified stone creeping in from the edges; grow 0..1 is how far it has come (never past the middle third).
    public void Stone(uint color, float alpha, float grow, int seed) => Full(FxScreen.Affliction, color, alpha, grow, 0f, new(seed & 255, 0f));

    /// The colour and strength draining out of the picture, more toward the edges; sag drags it downward.
    public void Drain(float alpha, float amount, float sag) => Full(FxScreen.Affliction, 0xFFFFFFFF, alpha, amount, 1f, default, 0f, sag);

    /// A thick liquid running down from the top and standing at the bottom. grow 0..1 lets it arrive; pool is the standing depth as a
    /// fraction of the screen; opacity 1 is tar, low is honey that bends what is behind it.
    public void Goo(uint color, float alpha, float grow, float pool, float opacity, float gloss) =>
        Full(FxScreen.Affliction, color, alpha, grow, 2f, new(pool, opacity), gloss);

    /// Light or gloom leaning in from the chosen edges of a rectangle (flags: 1 top, 2 bottom, 4 left, 8 right).
    public void EdgeLight(Vector2 min, Vector2 max, int flags, uint color, float alpha, float flicker = 0f)
    {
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
        FxPipe pipe = style == FxLens.Liquid ? FxPipe.Liquid : FxPipe.Lens;
        var d = first ? AddFirst(pipe) : Add(pipe, top: top);
        if (d.IsEmpty) return;
        NeedsScene = true;
        d[0] = new((int)style, Saturate(alpha), p0, p1);   // the Intensity setting goes past 1; more than opaque would subtract the picture beneath
        d[1] = new(0f, 0f, Screen.X, Screen.Y);
        d[2] = Col(color);
        d[3] = d3; d[4] = d4; d[5] = d5;
    }

    /// A pass over the screen rectangle lo..hi that reads the game's depth. Nothing is drawn without a camera.
    public void World(FxWorld style, float alpha, Vector2 lo, Vector2 hi, float p0 = 0f, float p1 = 0f, uint color = 0xFFFFFFFF,
                      Vector4 d3 = default, Vector4 d4 = default, Vector4 d5 = default, bool top = false)
    {
        if (View == null || hi.X <= lo.X || hi.Y <= lo.Y) return;
        // the heavy styles have shaders of their own
        var d = Add(style switch { FxWorld.Stone => FxPipe.Stone, FxWorld.Tar => FxPipe.Tar, FxWorld.Rain => FxPipe.Rain,
                                   FxWorld.Dust => FxPipe.Dust, _ => FxPipe.World }, top: top);
        if (d.IsEmpty) return;
        NeedsScene = true; UsesWorld = true;
        d[0] = new((int)style, Saturate(alpha), p0, p1);   // the Intensity setting goes past 1; more than opaque would subtract the picture beneath
        d[1] = new(lo.X, lo.Y, hi.X, hi.Y);
        d[2] = Col(color);
        d[3] = d3; d[4] = d4; d[5] = d5;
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
    public void Relic(bool skull, Vector3 foot, float scale, float facing, float lean, float grown, float alpha, Vector2 fire, float heat, float earth, float eyes, float span, float root, uint tint, bool tinted, int seed, bool front)
    {
        Vector3 z = new(Sin(facing), 0f, Cos(facing));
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

    /// A cluster of ice crystals standing at foot, its tallest height yalms: grown 0..1 out of the ground, lean the way it bows (x, z), snow lodged on it, charge a light that runs up through it.
    public void IceCluster(Vector3 foot, float height, float grown, int count, float snow, Vector2 lean, float spread, float alpha, float charge, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Ice, foot + new Vector3(lean.X * 0.17f, 0.5f, lean.Y * 0.17f) * height, height * (0.62f + 0.16f * spread));
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), charge, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        d[3] = new(foot, height); d[4] = new(grown, count, snow, 0f); d[5] = new(lean, spread, (seed & 1023) * 0.0173f);
    }

    /// A burning candle standing at foot: radius in yalms, height in radii, lean how far the tip of its flame is blown (radii), fire the light round its foot.
    public void CandleSolid(Vector3 foot, float radius, float height, float alpha, float burn, float flicker, Vector2 lean, float fire, uint tint, bool tinted, int seed)
    {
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

    public const int FleshTexels = 1024 * 12, ArmRows = 64;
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

    /// Lays this layer's tentacles into it here, all of them together. Once a layer and frame is enough; more does nothing.
    public void PlaceTentacles()
    {
        foreach (var r in B[Over ? 5 : 2].Runs) if (r.Pipe == FxPipe.Flesh) return;
        var d = Add(FxPipe.Flesh, top: true);
        if (d.IsEmpty) return;
        d[0] = new(0f, 1f, 0f, 0f); d[1] = new(0f, 0f, Screen.X, Screen.Y);
    }

    /// The hole that arms came up through: open 0..1, rot how far it has crept 0..1, arms the ones that stand in it (from Tentacle), for their shadows.
    public void Burrow(Vector3 foot, float reach, float alpha, float open, float rot, ReadOnlySpan<int> arms, uint tint, bool tinted, int seed)
    {
        var d = Placed(FxPipe.Burrow, foot, reach * 3.2f);
        if (d.IsEmpty) return;
        d[0] = new(0f, Saturate(alpha), 0f, 0f);
        d[2] = Col(tint) with { W = tinted ? 1f : 0f };
        int n = 0; Vector4 at = default;
        foreach (int a in arms) if (a >= 0 && n < 4) at[n++] = a;
        d[3] = new(foot, reach); d[4] = new(open, rot, (seed & 1023) * 0.0171f, n); d[5] = at;
    }

    /// Harness: build baked textures on the spot instead of on a worker.
    public bool BakeNow;

    /// The fire field along the edges; the Fire profile must have been filled this frame.
    public void FireField(float intensity, float tallestPx, Vector4 tint, float tintAmount)
    {
        var d = Add(FxPipe.Fire, soft: true);
        if (d.IsEmpty) return;
        d[0] = new(intensity, tallestPx, tintAmount, 0f);
        d[1] = tint;
        d[2] = default; d[3] = default; d[4] = default; d[5] = default;
    }

    /// The frost film: progress 0..1 reveals the baked ferns in the order they grew.
    public void FrostFilm(FrostBake bake, float progress, float alpha, float age, uint tint)
    {
        var d = Add(FxPipe.Frost);
        if (d.IsEmpty) return;
        Frost = bake; NeedsScene = true;
        d[0] = new(progress, Saturate(alpha), age, 0f);
        d[1] = Col(tint);
        d[2] = default; d[3] = default; d[4] = default; d[5] = default;
    }
}
