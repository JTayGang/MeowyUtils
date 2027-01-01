using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static SkyrimCompass.Gfx;

namespace SkyrimCompass;

// Flowing strings of magic: a few glowing strands that twist around a horizontal axis while light runs along them.
// Used by the name ribbons and the Limit Break glow; the fields below are what sets the two apart.
internal struct MagicStrands
{
    private const int MaxSamples = 96;
    private const float SamplesPerWave = 13f; // enough to keep the curves round
    private const float RootFade = 12f;       // px over which strands emerge from the anchor

    public float Length;
    public uint Color;            // already includes the overall alpha
    public int Strands, Motes;
    public float Amp, WaveLen, Core, Glow, Phase, Seed;
    public float AnchorSpread;    // 0 = all strands leave the anchor from one point, 1 = fully spread
    public float TipStart;        // where the far end begins to fade (0..1)
    public float Grow;            // 0..1, unrolls from the anchor
    public float Drain;           // 0..1, dissolves from the far end back to the anchor
    public float Shadow;          // opacity of the dark outline

    public uint CastColor;        // takes over from the anchor up to Cast
    public float Cast, CastWipe;  // CastWipe 0..1 clears the cast color from the anchor outward

    // Draws the same bundle at every anchor. Flip is (+-1, +-1): X picks the direction it flows, Y mirrors it vertically.
    public readonly void Draw(ImDrawListPtr dl, ReadOnlySpan<(Vector2 Anchor, Vector2 Flip)> places)
    {
        if (Length < 8f || Grow <= 0f || Drain >= 1f || Color >> 24 == 0) return;

        int n = Math.Clamp((int)(Length / WaveLen * SamplesPerWave) + 1, 8, MaxSamples);
        Span<float> fade = stackalloc float[n];
        Span<uint> tint = stackalloc uint[n];
        Span<Vector2> pts = stackalloc Vector2[n];
        Span<Vector2> normals = stackalloc Vector2[n];
        Span<uint> cols = stackalloc uint[n];
        for (int i = 0; i < n; i++)
        {
            fade[i] = Visibility(i / (float)(n - 1), out float cast);
            tint[i] = MixColor(Color, CastColor, cast);
        }

        for (int s = 0; s < Strands; s++)
        {
            float glint = Frac(Phase * 0.07f + s / (float)Strands + Seed) * 1.5f - 0.25f;
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)(n - 1);
                pts[i] = Point(s, u, out float depth);
                float g = MathF.Max(0f, 1f - MathF.Abs(u - glint) / 0.2f);
                // Strands dim as they pass behind the others; a slow glint runs outward along each one.
                cols[i] = WithAlpha(tint[i], fade[i] * (0.62f + 0.22f * depth + 0.5f * g * g));
            }
            Mesh.Normals(pts, normals);
            foreach (var (anchor, flip) in places)
            {
                if (Shadow > 0f) Mesh.SoftShadow(dl, pts, normals, cols, anchor, flip, Glow * 0.8f, Shadow);
                Mesh.GlowLine(dl, pts, normals, cols, anchor, flip, Core, Glow, 0.30f, 70u);
            }
        }

        for (int m = 0; m < Motes; m++) DrawMote(dl, m, places);
        if (Cast > 0f) DrawCastHead(dl, places);
    }

    // Offset from the anchor. Depth is 1 when the strand is nearest the viewer, -1 when it is behind the others.
    private readonly Vector2 Point(int strand, float u, out float depth)
    {
        float along = Length * u, k = MathF.Tau / WaveLen;
        float turn = strand * MathF.Tau / Strands + Seed * MathF.Tau;
        var (sin, cos) = MathF.SinCos(along * k - Phase + turn);
        depth = cos;
        // The second, slower wave keeps the braid from ever repeating exactly.
        float wave = 0.76f * sin + 0.24f * MathF.Sin(along * k * 0.57f - Phase * 0.61f + turn * 2f + 1.1f);
        float spread = Lerp(1f, AnchorSpread, FadeOut(u, 0f, 0.35f)) * Lerp(0.55f, 1f, FadeOut(u, 0.6f, 1f));
        return V(along, Amp * spread * wave);
    }

    private readonly float Visibility(float u, out float cast)
    {
        cast = CastMask(u);
        return MathF.Max(FadeOut(u, TipStart, 1f), cast)
            * FadeOut(u, Grow * 1.15f - 0.15f, Grow * 1.15f)
            * FadeOut(u, 1f - Drain * 1.4f, 1.4f - Drain * 1.4f)
            * (1f - FadeOut(u * Length, -1f, RootFade));
    }

    // 1 up to the cast progress, then cleared from the anchor outward as the wipe advances.
    private readonly float CastMask(float u) => Cast <= 0f ? 0f
        : FadeOut(u, Cast, Cast + 0.08f) * (1f - FadeOut(u, CastWipe * 1.4f - 0.4f, CastWipe * 1.4f));

    // Sparks that ride a strand outward and drift off it as they fade.
    private readonly void DrawMote(ImDrawListPtr dl, int m, ReadOnlySpan<(Vector2 Anchor, Vector2 Flip)> places)
    {
        float u = Frac(Phase * Lerp(0.045f, 0.085f, Hash(m, 1)) + Hash(m, 2));
        float a = MathF.Sin(MathF.PI * u) * Visibility(u, out float cast);
        if (a <= 0.03f) return;
        Vector2 local = Point(m % Strands, u, out _) + V(0f, (Hash(m, 3) - 0.5f) * 14f * u);
        uint c = Brighten(MixColor(Color, CastColor, cast), 80u);
        foreach (var (anchor, flip) in places)
        {
            Vector2 pos = anchor + local * flip;
            dl.AddCircleFilled(pos, Core * 1.9f, WithAlpha(c, 0.13f * a), 10);
            dl.AddCircleFilled(pos, Core * 0.8f, WithAlpha(c, 0.85f * a), 8);
        }
    }

    private readonly void DrawCastHead(ImDrawListPtr dl, ReadOnlySpan<(Vector2 Anchor, Vector2 Flip)> places)
    {
        float vis = Visibility(Cast, out _) * CastMask(Cast) * (0.82f + 0.18f * MathF.Sin(Phase * 2.1f));
        foreach (var (anchor, flip) in places)
        {
            Vector2 pos = anchor + V(Length * Cast * flip.X, 0f);
            dl.AddCircleFilled(pos, 6f, WithAlpha(CastColor, 0.10f * vis), 16);
            dl.AddCircleFilled(pos, 3.6f, WithAlpha(CastColor, 0.22f * vis), 12);
            dl.AddCircleFilled(pos, 1.8f, WithAlpha(Brighten(CastColor, 110u), 0.95f * vis), 10);
        }
    }

    // Cheap stable per-mote randomness in [0, 1).
    private readonly float Hash(int m, int channel) => Frac(MathF.Sin((m + 1) * 12.9898f + channel * 78.233f + Seed * 37.7f) * 437.5453f);
}
