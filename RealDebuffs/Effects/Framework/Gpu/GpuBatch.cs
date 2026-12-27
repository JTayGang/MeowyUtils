namespace RealDebuffs.Effects.Framework;

/// Where finished GPU pictures go in the frame's draw order. The host implements it over the ImGui draw list; materials never see one.
public interface IFrameSurface
{
    void Main();                 // the 3D picture
    void Under();                // what a region puts below everything else
    void Fx(bool over);          // the Fx layer's two pictures
    bool EnsureFogAtlas();
    void FogTile(int slot, Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, uint col);
    void FogSlab(int slot);
}

/// Which GPU features this frame's host can draw; everything off means GPU materials pack nothing.
public readonly record struct GpuFrameCaps(bool Ready, bool Fog = false, bool EyeMesh = false, bool FogVolume = false, FogCamera Camera = default);

/// What the GPU draws this frame, packed flat for upload: swept tubes with their cups and slime film, solids (drops, chain links), and the liquid layer (ribbons, quads, the pool). A region that lies below everything else packs into Under, its own picture. Layout is shared with Gpu3D.hlsl.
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

    // Strips, one float4 texture (t6) shared by the three liquid-layer primitives: the pool's column strips, quads and ribbons (see the "strips" region below)
    public const int StripField = 0, FieldFloats = 12, StripSurf = 1024, StripLux = 2048, MaxPoolCols = 1024, LuxPlanes = 8;
    public const int StripQuads = 4096, QuadFloats = 8, MaxQuads = 640;
    public const int StripHeads = 9216, HeadFloats = 12, MaxRibbons = 80;
    public const int StripRows = 10240, RibbonRowFloats = 6, MaxRibbonRows = 65536;
    public const int StripTexels = StripRows + MaxRibbonRows * RibbonRowFloats;  // 202 rows of 1024
    public readonly Vector4[] Strips = new Vector4[StripTexels];

    // Per-billow fog tiles: an 8x8 atlas of 96x96 non-MSAA sprites (768x768), emitted at the original ImGui draw call.
    public const int MaxFogTiles = 64, FogAtlasCols = 8, FogTilePx = 96, FogAtlasPx = FogAtlasCols * FogTilePx;
    public const int FogTilePad = 2, FogTileFloats = 7, MaxFogPalettes = 8, FogPaletteBase = 512;
    // Tile float4s (0..447): (ox, oy, freq, seedPhase), (upx, upy, lx, ly), (side, squash, age, alphaScale),
    // (time, ext, irregular, quadPx), (palette, styleId, 0, 0), (recolour), (parent patch bounds: u0, v0, u1, v1).
    // Four float4 palette stops per slot occupy 512..543; the 64-tile record area ends at texel 448.
    public readonly Vector4[] FogTiles = new Vector4[1024];
    public int FogCount, FogPaletteCount;
    public bool FogReady;

    public int RowCount, TubeCount, CupCount, SolidCount, DropCount, LiquidCount, LinkFilmCount;
    public int QuadCount, RibbonCount, RibbonRowCount, PoolCols;

    /// Set by BeginFrame once the GPU renderer is ready; without it GPU materials draw nothing.
    public bool Ready;
    /// The screen-space GPU layer (Fx.hlsl). The host binds it even while unavailable; affected GPU-only materials then skip drawing.
    public FxBatch? Fx;

    /// Where the pictures are placed; set by BeginFrame.
    public IFrameSurface? Surface;   // a host sets this through BeginFrame; tests may set it alone
    bool _placed, _isUnder;

    /// The one place a host says what it can draw this frame and where pictures go. Call after Clear, before rendering.
    public void BeginFrame(IFrameSurface surface, in GpuFrameCaps caps)
    {
        Surface = surface;
        Ready = caps.Ready;
        FogReady = caps.Ready && caps.Fog;
        EyeMeshReady = caps.Ready && caps.EyeMesh;
        FogVolReady = caps.Ready && caps.FogVolume;
        FogCam = caps.Camera;
    }

    public void Clear()
    {
        RowCount = TubeCount = CupCount = SolidCount = DropCount = LiquidCount = LinkFilmCount = QuadCount = RibbonCount = RibbonRowCount = PoolCols = FogCount = FogPaletteCount = EyeMeshCount = FogSlabCount = 0;
        EyeDepth = 0f; _paintRibbon = -1;
        _placed = false; _shared.Clear(); _open = -1; Array.Clear(_slabPlaced);
        _under?.Clear();
        Fx?.Clear();
    }

    /// Where the next thing packed sits in depth: nearer than everything packed so far, as the painter's order had it.
    public float NextZ => TubeCount * LayerPx + SolidCount * 2f + DropCount * 0.25f + RibbonCount * 0.25f;

    /// True if the strips hold anything to draw.
    public bool HasStrips => PoolCols > 0 || QuadCount > 0 || RibbonCount > 0;

    /// A second picture drawn first, for what a region puts below everything else (Dropsy's water): it keeps the order the CPU draw list gave it, and has its own placement.
    public GpuBatch Under { get { _under ??= new GpuBatch { _isUnder = true }; _under.Ready = Ready; _under.Surface = Surface; return _under; } }
    GpuBatch? _under;

    /// True if the main picture has something to draw (a coat's bands count; a region's water is in the under picture).
    public bool HasMain => TubeCount > 0 || SolidCount > 0 || DropCount > 0 || RibbonCount > 0 || EyeMeshCount > 0;

    /// True if there is anything for the GPU to draw this frame.
    public bool HasContent => HasMain || HasUnder || FogCount > 0 || FogSlabCount > 0;

    /// True if the under picture has something to draw.
    public bool HasUnder => _under != null && _under.HasStrips;

    /// Puts the under picture into the draw list, once per frame, where the calling region sits in the draw order.
    public void PlaceUnderOnce() => Under.PlaceOnce();

    readonly List<(Vector4 Recolour, int Group)> _shared = new();

    /// Puts the picture into the draw list, once per frame, where the first GPU stroke sits in the draw order.
    public void PlaceOnce() { if (_placed) return; _placed = true; if (_isUnder) Surface?.Under(); else Surface?.Main(); }

    /// Slot of a 1-4 stop palette, or -1 if the ramp cannot be represented or the table is full.
    internal int FogPalette(Palette ramp)
    {
        int n = ramp.StopCount;
        if (n is < 1 or > 4) return -1;
        Vector4 s0 = ramp.StopAt(0);
        Vector4 s1 = n > 1 ? ramp.StopAt(1) : new(s0.X, s0.Y, s0.Z, 1f);
        Vector4 s2 = n > 2 ? ramp.StopAt(2) : new(s1.X, s1.Y, s1.Z, 1f);
        Vector4 s3 = n > 3 ? ramp.StopAt(3) : new(s2.X, s2.Y, s2.Z, 1f);
        for (int i = 0; i < FogPaletteCount; i++)
        {
            int b = FogPaletteBase + i * 4;
            if (FogTiles[b] == s0 && FogTiles[b + 1] == s1 && FogTiles[b + 2] == s2 && FogTiles[b + 3] == s3) return i;
        }
        if (FogPaletteCount >= MaxFogPalettes) return -1;
        int slot = FogPaletteCount++;
        int dst = FogPaletteBase + slot * 4;
        FogTiles[dst] = s0; FogTiles[dst + 1] = s1; FogTiles[dst + 2] = s2; FogTiles[dst + 3] = s3;
        return slot;
    }

    /// Minimum projected width eligible for a spare-capacity 2x2 upgrade.
    internal const float FogRefineMinQuadPx = 768f;

    /// Standalone fallback grid when a fog material is drawn outside SceneRenderer's frame-wide budget prepass.
    internal static int FogSubdivisionFor(float quadPx)
    {
        if (!float.IsFinite(quadPx) || quadPx <= 0f) return 1;
        return quadPx > 2304f ? 3 : quadPx > 2048f ? 2 : 1;
    }

    /// Plans per-particle grids before drawing: reserve one base tile per visible fog billow, honor the existing
    /// large-billow tiers, then spend remaining complete 2x2 upgrades on the largest eligible billows first.
    /// The grids stay aligned with quadSizes; if the atlas cannot fit the candidates, draw-time reservation safely skips affected billows.
    internal static int PlanFogSubdivisions(ReadOnlySpan<float> quadSizes, Span<byte> grids)
    {
        int count = quadSizes.Length;
        if (grids.Length < count) throw new ArgumentException("Grid output is shorter than the fog candidate list.", nameof(grids));
        grids[..count].Fill(1);
        if (count == 0) return 0;
        if (count > MaxFogTiles) return count; // Drawing retains painter order; billows without atlas space are skipped.

        Span<int> order = stackalloc int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        // Stable insertion sort: fog candidate lists are small and this avoids per-frame comparer/list allocations.
        for (int i = 1; i < count; i++)
        {
            int item = order[i];
            float size = float.IsFinite(quadSizes[item]) ? quadSizes[item] : 0f;
            int j = i - 1;
            while (j >= 0)
            {
                float prior = float.IsFinite(quadSizes[order[j]]) ? quadSizes[order[j]] : 0f;
                if (prior >= size) break;
                order[j + 1] = order[j];
                j--;
            }
            order[j + 1] = item;
        }

        int extra = MaxFogTiles - count;
        // Preserve the existing 3x3 intro-bloom and >2048px behavior first, always in largest-first order.
        for (int n = 0; n < count; n++)
        {
            int i = order[n];
            float size = quadSizes[i];
            if (!float.IsFinite(size) || size <= 2048f) continue;
            if (size > 2304f && extra >= 8) { grids[i] = 3; extra -= 8; }
            else if (extra >= 3) { grids[i] = 2; extra -= 3; }
        }

        // Use otherwise-idle atlas capacity to refine the next-largest remaining billows. A 2x2 upgrade costs
        // three additional slots; leave a one- or two-slot remainder unused rather than creating asymmetric patches.
        for (int n = 0; n < count && extra >= 3; n++)
        {
            int i = order[n];
            if (grids[i] != 1 || !float.IsFinite(quadSizes[i]) || quadSizes[i] < FogRefineMinQuadPx) continue;
            grids[i] = 2;
            extra -= 3;
        }

        int used = count;
        for (int i = 0; i < count; i++) used += grids[i] * grids[i] - 1;
        return used;
    }

    /// Normalized parent-field bounds for one subdivision, in [-1, 1]. Stored as (u0, v0, u1, v1).
    internal static Vector4 FogPatchBounds(int grid, int x, int y)
    {
        if (grid is < 1 or > 3 || (uint)x >= (uint)grid || (uint)y >= (uint)grid)
            throw new ArgumentOutOfRangeException(nameof(grid));
        float u0 = -1f + 2f * x / grid, u1 = -1f + 2f * (x + 1) / grid;
        float v0 = -1f + 2f * y / grid, v1 = -1f + 2f * (y + 1) / grid;
        return new(u0, v0, u1, v1);
    }

    /// Checks capacity before palette allocation or any tile writes, so a parent billow can fall back atomically.
    internal bool CanReserveFogTiles(int count) => count > 0 && count <= MaxFogTiles - FogCount;

    /// Reserves every slot for one parent billow before its first patch is emitted.
    internal bool TryReserveFogTiles(int count, out int firstSlot)
    {
        firstSlot = FogCount;
        if (!CanReserveFogTiles(count)) return false;
        FogCount += count;
        return true;
    }

    /// Writes a previously reserved tile record. patchBounds maps this tile's image back into the parent field.
    internal void WriteFogTile(int slot, float ox, float oy, float freq, float seedPhase,
                               float upx, float upy, float lx, float ly,
                               float side, float squash, float age, float alphaScale,
                               float time, float ext, float irregular, float quadPx,
                               int palette, int styleId, int parentSlot, int grid, Vector4 recolour, Vector4 patchBounds)
    {
        int i = slot * FogTileFloats;
        FogTiles[i] = new(ox, oy, freq, seedPhase);
        FogTiles[i + 1] = new(upx, upy, lx, ly);
        FogTiles[i + 2] = new(side, squash, age, alphaScale);
        FogTiles[i + 3] = new(time, ext, irregular, quadPx);
        FogTiles[i + 4] = new(palette, styleId, parentSlot, grid);
        FogTiles[i + 5] = recolour;
        FogTiles[i + 6] = patchBounds;
    }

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

    // ---- eye meshes: real 3D eyes (VSEyeMesh), packed as 8 float4 each (see the layout at the top of the eye mesh in Gpu3D.hlsl) ----

    public const int MaxEyeMeshes = 128, EyeMeshFloats = 8;
    public readonly Vector4[] EyeMeshes = new Vector4[MaxEyeMeshes * EyeMeshFloats];
    public int EyeMeshCount;
    /// How far toward the viewer the eyes packed so far reach (px). A mesh eye has real depth, so each takes its own slab of it: later eyes stand wholly in front, never intersecting.
    public float EyeDepth;
    /// Set by the host: the renderer can draw eye meshes (else an effect packs the impostor, AddEye).
    public bool EyeMeshReady;

    /// A 3D eye at pixel position `c` (z toward the viewer), globe radius `radius` px, turned in the screen plane by `roll` (as AddEye's), `mirror` flipping it.
    /// `yaw`/`pitch` turn the globe in its head (radians, +yaw toward +x of the eye's own frame, +pitch up); `light` and `key` are unit directions toward the lights and `view` toward the viewer, all in the eye frame (x along the opening, y down, z toward the viewer).
    /// To seat an eye in the world instead, pass its object-to-world rows through `AddEyeMeshWorld` (see PLAN section 12).
    public void AddEyeMesh(Vector3 c, float radius, float roll, bool mirror, int style, float open, float alpha, float haze, float yaw, float pitch, bool orb, Vector3 light, Vector3 key, int seed)
    {
        if (EyeMeshCount >= MaxEyeMeshes) return;
        float cs = Cos(roll), sn = Sin(roll), mx = mirror ? -1f : 1f;
        int s = EyeMeshCount++ * EyeMeshFloats;
        EyeMeshes[s] = new(radius * cs * mx, radius * sn, 0f, c.X);           // object (x right, y up) -> eye frame (y down, x mirrored) -> turned by roll
        EyeMeshes[s + 1] = new(radius * sn * mx, -radius * cs, 0f, c.Y);
        EyeMeshes[s + 2] = new(0f, 0f, radius, c.Z + EyeDepth);
        EyeDepth += radius * 1.6f;   // the skin starts at about 0.25 radius and the lashes end near 1.4
        EyeMeshes[s + 3] = new(style, open, haze, seed & 0xFFFF);
        EyeMeshes[s + 4] = new(yaw, pitch, orb ? 1f : 0f, 1f);
        EyeMeshes[s + 5] = new(mx * light.X, -light.Y, light.Z, alpha);
        EyeMeshes[s + 6] = new(mx * key.X, -key.Y, key.Z, radius);
        EyeMeshes[s + 7] = new(0f, 0f, 1f, 0f);
    }

    // ---- volumetric fog: slabs the GPU ray-marches in world space against the game's depth (PSFogVol); one image per slab, placed where its first user draws ----

    public const int MaxFogSlabs = 4;
    public readonly FogVolumeParams?[] FogSlabs = new FogVolumeParams?[MaxFogSlabs];
    public int FogSlabCount;
    /// Set by the host: the volume pass can run (shader, noise and targets are up) and the camera this frame.
    public bool FogVolReady;
    public FogCamera FogCam;
    /// Set by the host: puts slab `slot`'s image in the draw list over the whole screen.

    readonly bool[] _slabPlaced = new bool[MaxFogSlabs];

    /// The slot of a slab already registered this frame, or -1.
    public int FogSlabSlot(FogVolumeParams p) { for (int i = 0; i < FogSlabCount; i++) if (ReferenceEquals(FogSlabs[i], p)) return i; return -1; }

    /// True once per slab per frame: the first billow to ask puts the slab's image in the draw list, the rest draw nothing.
    public bool TakeFogSlabPlace(int slot) { if (_slabPlaced[slot]) return false; _slabPlaced[slot] = true; return true; }

    /// Registers a slab and returns its slot, or -1 if there is no room (the caller then draws its billows the old way).
    public int AddFogSlab(FogVolumeParams p)
    {
        if (!FogVolReady || FogSlabCount >= MaxFogSlabs) return -1;
        FogSlabs[FogSlabCount] = p;
        return FogSlabCount++;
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

    // ---- strips: the liquid layer ----
    // Ribbons are a half-cylinder swept along a polyline, lit per pixel: a stream, a wet trail, a coat's film or snow bank, a filament. Quads are one-pixel-exact sprites (radial gradients, the air under a stream, a splash sheet).
    // The pool is a pair of column strips (what is under the streams, and the waterline over them) read from a height table. All three live in Strips (t6): field header + height + light tables, quads, ribbon headers, ribbon rows.

    public const int RibbonStream = 0, RibbonLiquid = 1, RibbonPowder = 2, RibbonFlat = 3, RibbonTrail = 4, RibbonGlow = 5, RibbonGash = 6, RibbonFibre = 7, RibbonPaint = 8;
    public const int QuadRadial = 0, QuadPlunge = 1, QuadSheet = 2;  // quad kinds
    public const int QuadVerts = 6, RibbonVertsPerRow = 24;           // a quad is two triangles; a ribbon row pair is four quads (skirt, left, right, skirt)

    /// What a ribbon needs besides its rows. A gash's A is (light strength, feather px). A stream's A..D are foam rgb + foam on, spark rgb + px, halo rgb + roughness, white rgb + fill-highlight strength; a flat or trail ribbon's A is its colour. Edge and LeftMul shape the across profile (1 at the middle, Edge at the sides; the left side times LeftMul).
    public struct RibbonSpec
    {
        public int Style, Group, Material;  // Ribbon*; the recolour group (-1 none); a powder's surface slot
        public bool Closed;                 // the last row joins the first
        public bool NoBoost;                // recolour by hue only, without pulling the colour's saturation toward the override (glows, wounds)
        public float Z, Alpha, Edge, LeftMul, Seed;
        public LiquidSpec Liquid;
        public Vector4 A, B, C, D;
    }

    /// One cross-section of a ribbon: centre P, unit direction D across it, half-widths either side (a stream's edges differ), the soft skirt beyond them, the slope that tilts a stream's normal along the flow.
    /// Alpha scales the row's colour; Halo is the skirt's opacity; Born and Gain drive a stream's froth and Gate its glitter; Dark dims a liquid film. Key and Fill are a stream's two highlight lines (offset px, half-width px, opacity); C0 and C1 are a glow's colours at the middle and the edge (a fibre's colour is C0, its opacity Alpha).
    public struct RibbonRow
    {
        public Vector2 P, D;
        public float Wl, Wr, Skirt, Slope, Alpha, Halo, Born, Gain, Dark, Gate;
        public bool Gap;                    // no ribbon between this row and the next
        public Vector3 Key, Fill, C0, C1;
    }

    int _open = -1, _openRow0, _openStyle;

    /// Starts a ribbon; false if the batch is full. Add its rows with AddRibbonRow, then EndRibbon.
    public bool BeginRibbon(in RibbonSpec r)
    {
        if (RibbonCount >= MaxRibbons || _open >= 0) return false;
        int h = StripHeads + RibbonCount * HeadFloats; var l = r.Liquid;
        Strips[h] = new(r.Style, r.Alpha, r.Z, r.Group);
        Strips[h + 1] = new(l.Thin, l.Opacity);
        Strips[h + 2] = new(l.Deep, l.EdgeOpacity);
        Strips[h + 3] = new(l.Gloss, l.Caustic, l.Env, l.Sheen);
        Strips[h + 4] = new(l.Window, r.Seed, r.Edge, r.LeftMul);
        Strips[h + 5] = r.A; Strips[h + 6] = r.B; Strips[h + 7] = r.C; Strips[h + 8] = r.D;
        Strips[h + 9] = new(RibbonRowCount, 0f, r.Closed ? 1f : 0f, r.Material);
        Strips[h + 10] = new(r.NoBoost ? 1f : 0f, 0f, 0f, 0f);
        _open = RibbonCount; _openRow0 = RibbonRowCount; _openStyle = r.Style;
        return true;
    }

    public bool AddRibbonRow(in RibbonRow w)
    {
        if (_open < 0 || RibbonRowCount >= MaxRibbonRows) return false;
        int i = StripRows + RibbonRowCount++ * RibbonRowFloats;
        Strips[i] = new(w.P.X, w.P.Y, w.D.X, w.D.Y);
        Strips[i + 1] = new(w.Wl, w.Wr, w.Skirt, w.Slope);
        Strips[i + 2] = new(w.Alpha, w.Halo, w.Born, _open);
        Strips[i + 3] = new(w.Gain, w.Gap ? 0f : 1f, w.Dark, w.Gate);
        if (_openStyle is RibbonGlow or RibbonFibre or RibbonPaint) { Strips[i + 4] = new(w.C0, 0f); Strips[i + 5] = new(w.C1, 0f); }
        else { Strips[i + 4] = new(w.Key, w.Fill.X); Strips[i + 5] = new(w.Fill.Y, w.Fill.Z, 0f, 0f); }
        return true;
    }

    /// Closes the ribbon; one that has fewer than two rows is dropped.
    public void EndRibbon()
    {
        if (_open < 0) return;
        int rows = RibbonRowCount - _openRow0;
        if (rows < 2) { RibbonRowCount = _openRow0; _open = -1; return; }
        Strips[StripHeads + _open * HeadFloats + 9].Y = rows;
        RibbonCount++; _open = -1;
    }

    // ---- paint: flat translucent shapes authored on the CPU (tunnel walls, vortex, smoke strands, light pools) ----

    /// One cross-section of a paint strip: from P - D*Half (colour C0) to P + D*Half (colour C1), then fading out over Skirt px on both sides. Colours are ImGui-packed, straight alpha.
    public struct PaintRow
    {
        public Vector2 P, D;
        public float Half, Skirt;
        public uint C0, C1;
        public bool Gap;   // the strip ends here
    }

    int _paintRibbon = -1, _paintEndRow, _paintSolids;

    /// Appends strips in painter order. Consecutive calls with nothing else packed between them share one ribbon header, so MaxRibbons does not limit how much is painted.
    public void Paint(ReadOnlySpan<PaintRow> rows)
    {
        if (rows.Length < 2 || _open >= 0) return;
        bool append = _paintRibbon >= 0 && _paintRibbon == RibbonCount - 1 && _paintEndRow == RibbonRowCount
            && _paintSolids == TubeCount + SolidCount + DropCount + EyeMeshCount;
        if (!append)
        {
            if (RibbonCount >= MaxRibbons) return;
            BeginRibbon(new RibbonSpec { Style = RibbonPaint, Group = -1, Alpha = 1f, Z = NextZ });
        }
        else { _open = _paintRibbon; _openRow0 = (int)Strips[StripHeads + _open * HeadFloats + 9].X; _openStyle = RibbonPaint; RibbonCount--; }

        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly PaintRow w = ref rows[i];
            // a row joined to nothing visible on either side costs vertices and draws nothing
            bool seenNext = !w.Gap && i + 1 < rows.Length && Seen(in w, in rows[i + 1]);
            bool seenPrev = i > 0 && !rows[i - 1].Gap && Seen(in rows[i - 1], in w);
            if (!seenNext && !seenPrev) continue;
            if (RibbonRowCount >= MaxRibbonRows) break;
            int at = StripRows + RibbonRowCount++ * RibbonRowFloats;
            Vector4 c0 = FxBatch.Col(w.C0), c1 = FxBatch.Col(w.C1);
            Strips[at] = new(w.P.X, w.P.Y, w.D.X, w.D.Y);
            Strips[at + 1] = new(w.Half, w.Half, w.Skirt, c1.W);
            Strips[at + 2] = new(c0.W, 0f, 0f, _open);
            Strips[at + 3] = new(0f, seenNext ? 1f : 0f, 1f, 0f);
            Strips[at + 4] = c0;
            Strips[at + 5] = c1;
        }

        int count = RibbonRowCount - _openRow0;
        if (count < 2) { RibbonRowCount = _openRow0; _open = -1; _paintRibbon = -1; return; }
        Strips[StripHeads + _open * HeadFloats + 9].Y = count;
        _paintRibbon = _open; _paintEndRow = RibbonRowCount; _paintSolids = TubeCount + SolidCount + DropCount + EyeMeshCount;
        RibbonCount++; _open = -1;

        static bool Seen(in PaintRow a, in PaintRow b) => ((a.C0 | a.C1 | b.C0 | b.C1) >> 24) != 0;
    }

    /// A quad record: bounds, kind and layer (0 under the streams, 1 over them), recolour group, then up to five float4 of its own. Returns its slot to fill (or -1 if full).
    public int AddQuad(int kind, int layer, int group, Vector2 min, Vector2 max)
    {
        if (QuadCount >= MaxQuads) return -1;
        int q = StripQuads + QuadCount++ * QuadFloats;
        Strips[q] = new(min.X, min.Y, max.X, max.Y);
        Strips[q + 1] = new(kind + 8 * layer, group, 0f, 0f);
        for (int k = 2; k < QuadFloats; k++) Strips[q + k] = default;
        return q;
    }

    /// A radial gradient: colour at the middle, then at three radii (straight RGBA each; beyond the last radius nothing).
    public void AddRadial(int layer, int group, Vector2 at, float r0, float r1, float r2, Vector4 centre, Vector4 c0, Vector4 c1, Vector4 c2)
    {
        float ext = Math.Max(r2, Math.Max(r0, r1)) + 1f;
        int q = AddQuad(QuadRadial, layer, group, at - new Vector2(ext), at + new Vector2(ext));
        if (q < 0) return;
        Strips[q + 2] = new(at.X, at.Y, r0, r1);
        Strips[q + 3] = new(r2, 0f, 0f, 0f);
        Strips[q + 4] = centre; Strips[q + 5] = c0; Strips[q + 6] = c1; Strips[q + 7] = c2;
    }

    /// Where the pool's surface table is written: one float4 per column, (y, slope, foam, 0). Sets how many columns there are.
    public Span<Vector4> PoolSurface(int cols) { PoolCols = Math.Min(cols, MaxPoolCols); return Strips.AsSpan(StripSurf, PoolCols); }

    /// One float4 of the pool's header (see Gpu3D.hlsl PoolBody and PoolSurface for what each holds).
    public void SetField(int k, Vector4 v) => Strips[StripField + k] = v;

    /// One value of the traced light table: plane 0..7 at column c.
    public void SetLux(int plane, int c, float v)
    {
        ref Vector4 t = ref Strips[StripLux + (plane >> 2) * 1024 + c];
        switch (plane & 3) { case 0: t.X = v; break; case 1: t.Y = v; break; case 2: t.Z = v; break; default: t.W = v; break; }
    }
}

/// The GPU's material table, built from SurfacePresets so the shader and the matcaps cannot disagree. 4 x float4 per slot.
public static class GpuMaterials
{
    public const int Flesh = 0, WetCoat = 1, BlackIron = 2, WornSteel = 3, AgedIron = 4, Hemp = 5, Tarred = 6, Horn = 7, Tallow = 8, Rust = 9, Manila = 10, HauntRamp = 11, Powder = 13, Slots = 16;  // HauntRamp: slots 11 and 12 hold the eye palette's five stops at RampAt

    static readonly SurfaceSpec[] Specs =
    {
        SurfacePresets.ParasiteFlesh, SurfacePresets.WetCoat, SurfacePresets.BlackIron, SurfacePresets.WornSteel, SurfacePresets.AgedIron,
        SurfacePresets.Hemp, SurfacePresets.Tarred, SurfacePresets.Horn, SurfacePresets.Tallow, SurfacePresets.Rust, SurfacePresets.Manila,
    };

    /// Where on HauntColor.Glow the five stops sit (the shader's Ramp() interpolates between them, so these are the same numbers as there).
    public static readonly float[] RampAt = { 0f, 0.30f, 0.55f, 0.78f, 1f };

    static Vector4 Rgb(uint c) => new((c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f, 0f);

    static void Put(Vector4[] table, int slot, in SurfaceSpec s)
    {
        table[slot * 4] = new(s.Albedo, s.Metalness);
        table[slot * 4 + 1] = new(s.F0, s.Roughness);
        table[slot * 4 + 2] = new(s.EnvStrength, s.Ambient, s.Wrap, 0f);
        table[slot * 4 + 3] = new(s.Scatter, 0f);
    }

    public static void Fill(Vector4[] table)
    {
        for (int k = 0; k < RampAt.Length; k++) table[HauntRamp * 4 + k] = Rgb(HauntColor.Glow.SampleBase(RampAt[k]));
        for (int i = 0; i < Specs.Length; i++) Put(table, i, in Specs[i]);
        Put(table, Powder, in SurfacePresets.Powder);
    }
}

/// Dynamic render-scale controller: 0.05 rungs, filtered timestamps, settle samples, and empirical one-rung probes.
/// A probe is attempted only after sustained headroom at the current scale; a failed probe is rolled back and backed off.
internal struct RenderScaleGovernor
{
    public const float MinScale = 0.50f, MaxScale = 1.00f, Step = 0.05f;
    public const int SettleSamples = 8, DownSamples = 20, UpSamples = 120, ProbeWatchSamples = 180;
    public const double EmaAlpha = 0.12, UpSafety = 0.95;

    readonly double _budget;
    float _scale;
    double _ema, _m0, _m1;
    bool _hasEma;
    int _hist, _settle, _slow, _fast, _backoff, _probeWatch;

    public readonly float Scale => _scale;
    public readonly double SmoothedMs => _ema;

    public RenderScaleGovernor(double budgetMs)
    {
        _budget = budgetMs;
        _scale = MaxScale;
        _ema = _m0 = _m1 = 0;
        _hasEma = false;
        _hist = _settle = _slow = _fast = _backoff = _probeWatch = 0;
    }

    public void Reset(float scale = MaxScale, bool settle = true)
    {
        _scale = Math.Clamp(scale, MinScale, MaxScale);
        _ema = _m0 = _m1 = 0;
        _hasEma = false;
        _hist = _slow = _fast = _backoff = _probeWatch = 0;
        _settle = settle ? SettleSamples : 0;
    }

    /// Feeds one completed GPU timestamp (ms); true if Scale changed.
    public bool Update(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0.0) return false;
        if (_settle > 0) { _settle--; return false; }

        if (_hist < 2)
        {
            if (_hist == 0) _m0 = ms; else _m1 = ms;
            _hist++;
            return false;
        }

        double a = _m0, b = _m1, c = ms;
        _m0 = b; _m1 = c;
        double med = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

        if (!_hasEma) { _ema = med; _hasEma = true; }
        else _ema += EmaAlpha * (med - _ema);

        if (_probeWatch > 0 && --_probeWatch == 0) _backoff = 0;

        if (_ema > _budget)
        {
            _fast = Math.Max(0, _fast - 2);
            if (++_slow >= DownSamples && _scale > MinScale)
            {
                _backoff = _probeWatch > 0 ? Math.Min(_backoff + 1, 4) : 0;
                _probeWatch = 0;
                ChangeTo(Rung(-1));
                return true;
            }
            return false;
        }

        _slow = Math.Max(0, _slow - 1);
        if (_scale >= MaxScale) { _fast = 0; return false; }

        // This is an empirical probe, not a prediction that all GPU time scales with pixel area.
        // Fixed upload/vertex/clear cost does not shrink with render scale. Require 5% headroom
        // at the current rung, then test exactly one 0.05 rung and roll back if it misses budget.
        if (_ema <= _budget * UpSafety)
        {
            if (++_fast >= (UpSamples << _backoff))
            {
                ChangeTo(Rung(+1));
                _probeWatch = ProbeWatchSamples;
                return true;
            }
        }
        else _fast = Math.Max(0, _fast - 1);
        return false;
    }

    readonly float Rung(int delta)
    {
        int k = (int)MathF.Round(_scale / Step) + delta;
        return Math.Clamp(MathF.Round(k * Step, 2), MinScale, MaxScale);
    }

    void ChangeTo(float next)
    {
        _scale = next;
        _ema = 0; _hasEma = false;
        _hist = 0;
        _settle = SettleSamples;
        _slow = _fast = 0;
    }
}
