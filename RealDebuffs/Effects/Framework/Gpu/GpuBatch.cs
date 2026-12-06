namespace RealDebuffs.Effects.Framework;

/// What the GPU draws this frame, packed flat for upload: swept tubes with their cups and slime film, and revolved solids. Layout is shared with Gpu3D.hlsl.
public sealed class GpuBatch
{
    public const int MaxTubes = 32, MaxRows = 4096, MaxCups = 1024, MaxSolids = 2048, MaxFilms = 8;
    public const int FilmSectors = 12, CupFilmCells = 18;  // film values per row; per cup (3 rows x 6 sectors)
    public const int CupSegs = 32, CupRings = 23;           // cup tessellation: segments round, rings out from the skirt (small cups use fewer segments)
    public const float DepthRange = 20000f, LayerPx = 600f;  // depth of the pass in px; tube i sits i * LayerPx in front of the first

    // Row, 4 x float4: (Px, Py, Radius, Arc) (Tx, Ty, SinA, CapW) (Psi, Wet, Tone, LumpTilt) (WX, WRing, BumpAmp, CapAxial)
    public readonly Vector4[] Rows = new Vector4[MaxRows * 4];
    // Film thickness in px, 3 x float4 per row: 12 sectors round the body from the belly line
    public readonly Vector4[] Film = new Vector4[MaxRows * 3];
    // Tube, 8 x float4: (row0, rows, material, filmSlot) (lenSegs, aroundSegs, z, alpha) (reliefOy, bumpWave, diameter, fog) (agit, cups0, cups, seed) (body recolour) (film recolour) (hold, maxDraw, dry, px) (reserved); recolour = (hue, sat, valuePower, valueScale), scale 0 = none
    public readonly Vector4[] Tubes = new Vector4[1024];
    // Cup, 6 x float4: (arc px, belt side +-1, radius px, tube index) then 18 film thicknesses in px (3 rows x 6 sectors, padded to 20)
    public readonly Vector4[] Cups = new Vector4[MaxCups * 6];
    // Solid, 4 x float4: (centre xyz, radius) (axis xyz, profile) (tangent xyz, material) (stretch, wet, tone, alpha)
    public readonly Vector4[] Solids = new Vector4[MaxSolids * 4];
    // Liquids the films are made of, 3 x float4 each: (thin rgb, opacity) (deep rgb, edge opacity) (gloss, caustic, env, absorb)
    public readonly Vector4[] Liquids = new Vector4[MaxFilms * 3];

    public int RowCount, TubeCount, CupCount, SolidCount, LiquidCount;

    /// Set by the host each frame once the GPU renderer is ready; without it GPU materials draw nothing.
    public bool Ready;

    /// Set by the host each frame: draws the GPU picture into the draw list at the point the first GPU stroke is drawn.
    public Action<ImDrawListPtr>? Place;
    bool _placed;

    public void Clear() { RowCount = TubeCount = CupCount = SolidCount = LiquidCount = 0; _placed = false; }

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
        public int Material, FilmSlot;
        public float Z, Alpha, ReliefOy, BumpWave, Diameter, Fog, Agit, Seed, Hold, MaxDraw, Dry, Px;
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
        Tubes[i + 7] = default;
        return true;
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
        Tubes[i + 1].X = Math.Clamp(Ceiling(arc / segPx), rows - 1, 600);
        Tubes[i + 1].Y = Math.Clamp(Ceiling(PI * maxRadius / aroundPx), 16, 96);
        Tubes[i + 3].Z = CupCount - (int)Tubes[i + 3].Y;
        TubeCount++;
    }

    /// A revolved solid (drop, eye, link, candle): centre, outward axis, tangent, size, profile and material.
    public void AddSolid(Vector3 c, float radius, Vector3 axis, int profile, Vector3 tangent, int material, float stretch, float wet, float tone, float alpha)
    {
        if (SolidCount >= MaxSolids) return;
        int s = SolidCount++ * 4;
        Solids[s] = new(c, radius);
        Solids[s + 1] = new(axis, profile);
        Solids[s + 2] = new(tangent, material);
        Solids[s + 3] = new(stretch, wet, tone, alpha);
    }
}

/// The GPU's material table, built from SurfacePresets so the shader and the matcaps cannot disagree. 4 x float4 per slot.
public static class GpuMaterials
{
    public const int Flesh = 0, WetCoat = 1, BlackIron = 2, WornSteel = 3, AgedIron = 4, Hemp = 5, Tarred = 6, Horn = 7, Tallow = 8, Rust = 9, Slots = 16;

    static readonly SurfaceSpec[] Specs =
    {
        SurfacePresets.ParasiteFlesh, SurfacePresets.WetCoat, SurfacePresets.BlackIron, SurfacePresets.WornSteel, SurfacePresets.AgedIron,
        SurfacePresets.Hemp, SurfacePresets.Tarred, SurfacePresets.Horn, SurfacePresets.Tallow, SurfacePresets.Rust,
    };

    public static void Fill(Vector4[] table)
    {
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
