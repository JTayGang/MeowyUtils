namespace RealDebuffs.Effects.Framework;

/// What the GPU draws this frame, packed flat for upload: swept tubes with their cups and slime film, and solids (drops, chain links). Layout is shared with Gpu3D.hlsl.
public sealed class GpuBatch
{
    public const int MaxTubes = 32, MaxRows = 4096, MaxCups = 1024, MaxSolids = 1536, MaxFilms = 8, MaxLinkFilm = 256;
    public const int FilmSectors = 12, CupFilmCells = 18;  // film values per row; per cup (3 rows x 6 sectors)
    public const int LinkFilmRows = 6, LinkFilmCols = 5, LinkFilmCells = 2 * LinkFilmRows * LinkFilmCols;  // a link's film: per half, rows along it by columns across the bar
    public const int ProfileSphere = 0, ProfileRing = 1, ProfileOval = 2, ProfileLink = 3, ProfileFist = 4, ProfileCandle = 5, ProfileEye = 6;
    public const int SolidFloats = 8;  // float4 per solid
    public const int MaxDrops = 2048, DropFloats = 8, DropBase = MaxSolids * SolidFloats, DropVerts = 15 * 8 * 6;  // drops live in the solids texture after the solids, and have a grid of their own
    public const int KindSkin = 0, KindRope = 1, KindHorn = 2, KindPaint = 3;  // what a tube's rows are the cross-sections of
    public const int CupSegs = 32, CupRings = 23;           // cup tessellation: segments round, rings out from the skirt (small cups use fewer segments)
    public const float DepthRange = 20000f, LayerPx = 600f;  // depth of the pass in px; tube i sits i * LayerPx in front of the first

    // Row, 4 x float4: (Px, Py, Radius, Arc) (Tx, Ty, SinA, CapW) (Psi, Wet, Tone, LumpTilt) (WX, WRing, BumpAmp, CapAxial)
    public readonly Vector4[] Rows = new Vector4[MaxRows * 4];
    // Film thickness in px: 3 x float4 per row (12 sectors round the body from the belly line), then 16 x float4 per film-carrying link (half +1 then half -1, 6 x 5 each, padded to 32)
    public readonly Vector4[] Film = new Vector4[MaxRows * 3 + MaxLinkFilm * 16];
    // Tube, 8 x float4: (row0, rows, material, filmSlot) (lenSegs, aroundSegs, z, alpha) (reliefOy, bumpWave, diameter, fog) (agit, cups0, cups, seed) (body recolour) (film recolour) (hold, maxDraw, dry, px) (kind, shape, tilt, groove: the rope's ridge bulge, normal tilt and valley dark); recolour = (hue, sat, valuePower, valueScale), scale 0 = none
    public readonly Vector4[] Tubes = new Vector4[1024];
    // Cup, 6 x float4: (arc px, belt side +-1, radius px, tube index) then 18 film thicknesses in px (3 rows x 6 sectors, padded to 20)
    public readonly Vector4[] Cups = new Vector4[MaxCups * 6];
    // Solid, 8 x float4: (centre xyz, radius) (axis xyz, profile) (tangent xyz, material) (stretch, wet, tone, alpha) (group, rust, index, filmBase; -1 = none) then three float4 only some profiles read (an eye: gaze, light, size)
    public readonly Vector4[] Solids = new Vector4[MaxSolids * SolidFloats + MaxDrops * DropFloats];
    // Liquids the films are made of, 3 x float4 each: (thin rgb, opacity) (deep rgb, edge opacity) (gloss, caustic, env, absorb)
    public readonly Vector4[] Liquids = new Vector4[MaxFilms * 3];

    public int RowCount, TubeCount, CupCount, SolidCount, DropCount, LiquidCount, LinkFilmCount;

    /// Set by the host each frame once the GPU renderer is ready; without it GPU materials draw nothing.
    public bool Ready;

    /// Set by the host each frame: draws the GPU picture into the draw list at the point the first GPU stroke is drawn.
    public Action<ImDrawListPtr>? Place;
    bool _placed;

    public void Clear() { RowCount = TubeCount = CupCount = SolidCount = DropCount = LiquidCount = LinkFilmCount = 0; _placed = false; _shared.Clear(); }

    readonly List<(Vector4 Recolour, int Group)> _shared = new();

    /// Puts the picture into the draw list, once per frame, where the first GPU stroke sits in the draw order.
    public void PlaceOnce(ImDrawListPtr dl) { if (_placed) return; _placed = true; Place?.Invoke(dl); }

    /// Slot of a liquid in this frame's table (added if new; the last slot is reused when the table is full).
    public int Liquid(in Vector4 thin, in Vector4 deep, in Vector4 look)
    {
        for (int i = 0; i < LiquidCount; i++)
            if (Liquids[i * 3] == thin && Liquids[i * 3 + 1] == deep && Liquids[i * 3 + 2] == look) return i;
        int slot = Math.Min(LiquidCount, MaxFilms - 1);
        Liquids[slot * 3] = thin; Liquids[slot * 3 + 1] = deep; Liquids[slot * 3 + 2] = look;
        if (LiquidCount < MaxFilms) LiquidCount++;
        return slot;
    }

    /// What a tube needs besides its rows.
    public struct TubeSpec
    {
        public int Material, FilmSlot, Kind;
        public float Z, Alpha, ReliefOy, BumpWave, Diameter, Fog, Agit, Seed, Hold, MaxDraw, Dry, Px, Shape, Tilt, Groove;
        public Vector4 Recolour, FilmRecolour;
    }

    /// Starts a tube; false if the batch is full. Add its rows with AddRow (and film with SetFilm), its cups with AddCup, then EndTube.
    public bool BeginTube(in TubeSpec t)
    {
        if (TubeCount >= MaxTubes) return false;
        int i = TubeCount * 8;
        Tubes[i] = new(RowCount, 0, t.Material, t.FilmSlot);
        Tubes[i + 1] = new(0, 0, t.Z, t.Alpha);
        Tubes[i + 2] = new(t.ReliefOy, t.BumpWave, t.Diameter, t.Fog);
        Tubes[i + 3] = new(t.Agit, CupCount, 0, t.Seed);
        Tubes[i + 4] = t.Recolour; Tubes[i + 5] = t.FilmRecolour;
        Tubes[i + 6] = new(t.Hold, t.MaxDraw, t.Dry, t.Px);
        Tubes[i + 7] = new(t.Kind, t.Shape, t.Tilt, t.Groove);
        return true;
    }

    /// A header with no rows: what the solids of one stroke share (film liquid, colour override, fog, agitation, depth layer). Its index, or -1 if the batch is full.
    public int BeginGroup(in TubeSpec t) => BeginTube(in t) ? TubeCount++ : -1;

    /// A group that only carries a colour override, shared by every solid of the frame that wears the same one (many small things, one header); -1 if the batch is full.
    public int SharedGroup(Vector4 recolour)
    {
        foreach (var (r, g) in _shared) if (r == recolour) return g;
        int group = BeginGroup(new TubeSpec { Recolour = recolour });
        if (group >= 0) _shared.Add((recolour, group));
        return group;
    }

    public bool AddRow(Vector2 p, float radius, float arc, Vector2 t, float sinA, float capW,
                       float psi, float wet, float tone, float lump, float wx, float wRing, float bump, float capAxial)
    {
        if (RowCount >= MaxRows) return false;
        int r = RowCount * 4;
        Rows[r] = new(p.X, p.Y, radius, arc);
        Rows[r + 1] = new(t.X, t.Y, sinA, capW);
        Rows[r + 2] = new(psi, wet, tone, lump);
        Rows[r + 3] = new(wx, wRing, bump, capAxial);
        int f = RowCount * 3; Film[f] = Film[f + 1] = Film[f + 2] = default;
        RowCount++;
        return true;
    }

    /// Film thickness (px) of the 12 body sectors of a row already added.
    public void SetFilm(int row, ReadOnlySpan<float> sectors)
    {
        int f = row * 3;
        for (int k = 0; k < FilmSectors; k++) Put(ref Film[f + (k >> 2)], k & 3, sectors[k]);
    }

    /// A cup of the tube being built: where it sits, its size, and (optionally) its 18 film thicknesses.
    public void AddCup(float arc, float belt, float radius, ReadOnlySpan<float> film = default)
    {
        if (CupCount >= MaxCups) return;
        int c = CupCount++ * 6;
        Cups[c] = new(arc, belt, radius, TubeCount);
        for (int j = 1; j < 6; j++) Cups[c + j] = default;
        for (int k = 0; k < film.Length && k < CupFilmCells; k++) Put(ref Cups[c + 1 + (k >> 2)], k & 3, film[k]);
    }

    static void Put(ref Vector4 v, int lane, float x)
    {
        switch (lane) { case 0: v.X = x; break; case 1: v.Y = x; break; case 2: v.Z = x; break; default: v.W = x; break; }
    }

    /// Closes the tube; its tessellation follows its rows (about one segment per `segPx` along, one per `aroundPx` of the visible half-rim).
    public void EndTube(float segPx, float aroundPx, float maxRadius)
    {
        int i = TubeCount * 8;
        int first = (int)Tubes[i].X, rows = RowCount - first;
        if (rows < 2) { RowCount = first; CupCount = (int)Tubes[i + 3].Y; return; }
        float arc = Rows[(RowCount - 1) * 4].W - Rows[first * 4].W;
        Tubes[i].Y = rows;
        Tubes[i + 1].X = Math.Clamp(Ceiling(arc / segPx), Math.Min(rows - 1, 600), 600);  // a very long tube keeps its rows; only the tessellation between them is capped
        Tubes[i + 1].Y = Math.Clamp(Ceiling(PI * maxRadius / aroundPx), 16, 96);
        Tubes[i + 3].Z = CupCount - (int)Tubes[i + 3].Y;
        TubeCount++;
    }

    /// A revolved solid (drop, eye, candle): centre, outward axis, tangent, size, profile and material.
    public void AddSolid(Vector3 c, float radius, Vector3 axis, int profile, Vector3 tangent, int material, float stretch, float wet, float tone, float alpha)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * SolidFloats;
        Solids[s] = new(c, radius);
        Solids[s + 1] = new(axis, profile);
        Solids[s + 2] = new(tangent, material);
        Solids[s + 3] = new(stretch, wet, tone, alpha);
        Solids[s + 4] = new(-1f, 0f, 0f, -1f);
        Solids[s + 5] = Solids[s + 6] = Solids[s + 7] = default;
    }

    /// A rope's monkey's fist: a sphere of three crossing coils; `along` and `normal` are two of the coil axes (the third follows). `group` is the rope's tube, for its colour and fog.
    public void AddFist(Vector3 c, float radius, Vector3 normal, Vector3 along, int material, float alpha, int group)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * SolidFloats;
        Solids[s] = new(c, radius);
        Solids[s + 1] = new(normal, ProfileFist);
        Solids[s + 2] = new(along, material);
        Solids[s + 3] = new(1f, 0f, 1f, alpha);
        Solids[s + 4] = new(group, 0f, 0f, -1f);
        Solids[s + 5] = Solids[s + 6] = Solids[s + 7] = default;
    }

    /// A candle's pillar: a cylinder of `radius` and `heightInRadii` along `axis` from its foot (the axis leans toward the viewer so the melt on top shows), `right` across it.
    /// `glow` is how brightly its flame burns, `screenHeightInRadii` its height as the ground-plane picture sees it, `seed` varies its wax.
    public void AddCandle(Vector3 foot, float radius, Vector3 axis, Vector3 right, float heightInRadii, float screenHeightInRadii, float glow, float alpha, int seed, int group)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * SolidFloats;
        Solids[s] = new(foot, radius);
        Solids[s + 1] = new(axis, ProfileCandle);
        Solids[s + 2] = new(right, GpuMaterials.Tallow);
        Solids[s + 3] = new(heightInRadii, glow, 1f, alpha);
        Solids[s + 4] = new(group, screenHeightInRadii, seed & 0xFFFF, -1f);
        Solids[s + 5] = Solids[s + 6] = Solids[s + 7] = default;
    }

    /// A chain link: a stadium ring of outer `length` in the plane of `along` (its long axis) and `normal`'s perpendicular, bar radius `bar` in lengths, in a group (or -1). `film` is
    /// LinkFilmCells thicknesses in px (half +1 then half -1, each LinkFilmRows along the half from its +along tip by LinkFilmCols across the bar's view-facing half), or empty for none.
    public void AddLink(Vector3 c, float length, Vector3 normal, Vector3 along, int material, float bar, float tone, float alpha, float rust, int index, int group, ReadOnlySpan<float> film)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * SolidFloats;
        Solids[s] = new(c, length);
        Solids[s + 1] = new(normal, ProfileLink);
        Solids[s + 2] = new(along, material);
        Solids[s + 3] = new(bar, 0f, tone, alpha);
        float filmBase = -1f;
        if (film.Length >= LinkFilmCells && LinkFilmCount < MaxLinkFilm)
        {
            int b = MaxRows * 3 + LinkFilmCount++ * 16;
            for (int j = 0; j < 16; j++) Film[b + j] = default;
            for (int k = 0; k < LinkFilmCells; k++)
            {
                int half = k / (LinkFilmRows * LinkFilmCols), cell = k % (LinkFilmRows * LinkFilmCols);
                Put(ref Film[b + half * 8 + (cell >> 2)], cell & 3, film[k]);
            }
            filmBase = b;
        }
        Solids[s + 4] = new(group, rust, index, filmBase);
        Solids[s + 5] = Solids[s + 6] = Solids[s + 7] = default;
    }
    /// A watching eye as one impostor quad whose pixels ray-cast the ball, cornea, iris, lids and skin (and an orb's nerve); the eye frame is x along the opening, y down, z toward the viewer.
    /// `w` is half the opening's width in px, `size` the same in screen-scale px, `gaze` where the iris points (in w), `light` the unit direction toward the light and `toward` the nerve's direction, both in the eye frame.
    public void AddEye(Vector3 c, float w, float roll, int style, float open, float bright, float haze, float forward, Vector2 gaze, Vector3 light, Vector2 toward, bool mirror, int seed, float time, float size, float px, int group)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * SolidFloats;
        Solids[s] = new(c, w);
        Solids[s + 1] = new(0f, 0f, 1f, ProfileEye);
        Solids[s + 2] = new(Cos(roll), Sin(roll), 0f, GpuMaterials.HauntRamp);
        Solids[s + 3] = new(style, open, haze, bright);
        Solids[s + 4] = new(group, mirror ? -1f : 1f, seed & 0xFFFF, -1f);
        Solids[s + 5] = new(gaze.X, gaze.Y, forward, time);
        Solids[s + 6] = new(light, 0f);
        Solids[s + 7] = new(size, px, toward.X, toward.Y);
    }
    public const int DropTeardrop = 0, DropPendant = 1, DropStub = 2;

    /// One drop of liquid: a surface of revolution about an axis, its radius at each distance along it given by closed forms in the shader (VSDrop; see DropRadius).
    /// Teardrop: Shape = (tip to bead centre, bead half-length, tail width, 0). Pendant: (anchor to bead centre, bead half-length, neck radius, flare radius). Stub: (length, radius, flare radius, 0).
    public struct DropSpec
    {
        public Vector2 Start, Dir;        // where the axis begins (a tail tip, or the anchor) and its unit direction
        public float Z, Radius, Alpha;    // layer, the bead's radius, overall opacity
        public int Mode, Group;           // DropTeardrop/Pendant/Stub; the recolour group
        public Vector4 Shape;
        public float AttachFade;          // px over which a hanging drop fades in from its anchor (0: none)
        public float BeadAt, HalfLen;     // where the bead's centre sits along the axis, and its half-length: where the glints go
        public LiquidSpec Liquid;
    }

    public void AddDrop(in DropSpec d)
    {
        if (DropCount >= MaxDrops) return;
        int s = DropBase + DropCount++ * DropFloats;
        var l = d.Liquid;
        Solids[s] = new(d.Start, d.Z, d.Radius);
        Solids[s + 1] = new(d.Dir, d.Mode, d.Alpha);
        Solids[s + 2] = d.Shape;
        Solids[s + 3] = new(l.Thin, l.Opacity);
        Solids[s + 4] = new(l.Deep, l.EdgeOpacity);
        Solids[s + 5] = new(l.Gloss, l.Caustic, l.Env, l.Sheen);
        Solids[s + 6] = new(l.Window, d.Group, d.AttachFade, 0f);
        Solids[s + 7] = new(d.BeadAt, d.HalfLen, 0f, 0f);
    }
}

/// The GPU's material table, built from SurfacePresets so the shader and the matcaps cannot disagree. 4 x float4 per slot.
public static class GpuMaterials
{
    public const int Flesh = 0, WetCoat = 1, BlackIron = 2, WornSteel = 3, AgedIron = 4, Hemp = 5, Tarred = 6, Horn = 7, Tallow = 8, Rust = 9, Manila = 10, HauntRamp = 11, Slots = 16;  // HauntRamp: slots 11 and 12 hold the eye palette's five stops at RampAt

    static readonly SurfaceSpec[] Specs =
    {
        SurfacePresets.ParasiteFlesh, SurfacePresets.WetCoat, SurfacePresets.BlackIron, SurfacePresets.WornSteel, SurfacePresets.AgedIron,
        SurfacePresets.Hemp, SurfacePresets.Tarred, SurfacePresets.Horn, SurfacePresets.Tallow, SurfacePresets.Rust, SurfacePresets.Manila,
    };

    /// Where on HauntColor.Glow the five stops sit (the shader's Ramp() interpolates between them, so these are the same numbers as there).
    public static readonly float[] RampAt = { 0f, 0.30f, 0.55f, 0.78f, 1f };

    static Vector4 Rgb(uint c) => new((c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f, 0f);

    public static void Fill(Vector4[] table)
    {
        for (int k = 0; k < RampAt.Length; k++) table[HauntRamp * 4 + k] = Rgb(HauntColor.Glow.SampleBase(RampAt[k]));
        for (int i = 0; i < Specs.Length; i++)
        {
            ref readonly SurfaceSpec s = ref Specs[i];
            table[i * 4] = new(s.Albedo, s.Metalness);
            table[i * 4 + 1] = new(s.F0, s.Roughness);
            table[i * 4 + 2] = new(s.EnvStrength, s.Ambient, s.Wrap, 0f);
            table[i * 4 + 3] = new(s.Scatter, 0f);
        }
    }
}
