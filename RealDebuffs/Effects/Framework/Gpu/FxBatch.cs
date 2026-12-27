namespace RealDebuffs.Effects.Framework;

/// Which vertex/pixel pair of Fx.hlsl draws an instance. Order is the renderer's and the lab's table: append only.
public enum FxPipe { Strip, Sprite, Soft, Facet, Shard, Screen, Fire, Frost, Count }

/// Strip pixel styles.
public enum FxStrip { Glow, Fracture, Wound, Shade }

/// Sprite styles (Sprite pipe: sharp; Soft pipe: flame and smoke at half resolution).
public enum FxSprite { Orb, Crush, Flake, Star, Streak, Flame, Smoke, Bokeh }

/// Full-screen styles of the Screen pipe.
public enum FxScreen { Wash, Vignette, Shock, Vision, Haze, Edge, Lens, Water, Affliction }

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
        Over = false; NeedsScene = false; Frost = null; Dropped = 0;
    }

    bool _backdrop = true;

    /// Reserves one instance and returns its six float4, or an empty span when the bucket is full.
    Span<Vector4> Add(FxPipe pipe, bool soft = false, bool? over = null)
    {
        var b = B[((over ?? Over) ? 3 : 0) + (soft ? 1 : pipe == FxPipe.Screen ? (_backdrop ? 0 : 2) : 2)];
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
        d[4] = default; d[5] = default;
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
        d[0] = new((int)style, alpha, p0, p1);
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
        d[0] = new(progress, alpha, age, 0f);
        d[1] = Col(tint);
        d[2] = default; d[3] = default; d[4] = default; d[5] = default;
    }
}
