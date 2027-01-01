namespace RealDebuffs.Effects.Framework;

/// What the sun sees of things that have no mesh, because they are worked out per pixel (ice, slime, horns, lilies): the same thing over again in rods, from the same numbers. Never drawn, only cast (Cast.hlsl).
/// Meshes cast by themselves. Everything of ours that is solid and stands in the world belongs here or there; there are no painted shadows.
public sealed partial class FxBatch
{
    public const int ShapeTexels = 4, MostShapes = 2048;
    /// Whether the game's shadow maps take ours at all; set before the effects draw, and Clear leaves it.
    public bool Shadows;
    /// Four float4 a shape. Fine ones are too thin for any but the nearest of the sun's maps.
    public readonly List<Vector4> Solid = new(1024), Fine = new(1024);

    bool Casts(Vector3 at, float alpha) => Shadows && View is { } v && alpha >= 0.04f && (Solid.Count + Fine.Count) / ShapeTexels < MostShapes && Vector3.DistanceSquared(at, v.Eye) < 70f * 70f;

    /// A rod with round ends. side: the way it is broad, where it is flat (its thickness as a part of its breadth); belly: how much thicker it is in the middle; cap: how far its ends stand out, in radii.
    public void CastRod(Vector3 a, float ra, Vector3 b, float rb, float alpha, Vector3 side = default, float flat = 1f, float belly = 0f, float cap = 1f)
    {
        if (!Casts(a, alpha)) return;
        var to = Max(ra, rb) + belly < 0.022f ? Fine : Solid;
        to.Add(new(a, ra)); to.Add(new(b, rb)); to.Add(new(side, flat)); to.Add(new(Saturate(alpha), 0f, belly, cap));
    }

    void CastIce(Vector3 foot, float height, Vector4 d4, Vector4 d5, float alpha)
    {
        // where each crystal stands is only known to the shader that draws them, which this one repeats
        for (int i = 0; i < (int)d4.Y && Casts(foot, alpha); i++) { Solid.Add(new(foot, height)); Solid.Add(d4); Solid.Add(d5); Solid.Add(new(Saturate(alpha), 1f, i, 0f)); }
    }

    /// Slime's rods. What coats the character casts nothing: their own shadow is there, and it would only darken the skin that shows through it.
    void CastGel(ReadOnlySpan<Vector4> pieces, float alpha)
    {
        for (int i = 0; i + 1 < pieces.Length; i += 2)
        {
            Vector4 a = pieces[i], b = pieces[i + 1]; if (b.W < 0f) continue;       // a pool lies flat
            Vector3 p = new(a.X, a.Y, a.Z), q = new(b.X, b.Y, b.Z); if (!(Hugs(p) && Hugs(q))) CastRod(p, a.W % 4f, q, b.W, alpha);
        }
    }

    bool Hugs(Vector3 p)
    {
        if (WorldData[WorldBody].W <= 0f) return false;
        for (int i = 0; i < BodyPose.Capsules; i++)
        {
            Vector4 a = WorldData[WorldCaps + 2 * i], b = WorldData[WorldCaps + 2 * i + 1]; Vector3 s = new(a.X, a.Y, a.Z), d = new Vector3(b.X, b.Y, b.Z) - s;
            if (Vector3.Distance(p, s + d * Saturate(Vector3.Dot(p - s, d) / Max(d.LengthSquared(), 1e-6f))) < a.W + 0.04f) return true;
        }
        return false;
    }

    static Vector2 Way(float a) => new(Cos(a), Sin(a));

    /// Afflict.hlsl's RelicDist: a horn is an arc of a circle in the plane it faces; a skull a few bones and two such horns.
    void CastRelic(bool skull, Vector3 foot, float scale, float facing, float lean, float grown, float alpha, float span, float root, float seed)
    {
        if (!Casts(foot, alpha) || grown <= 0.02f) return;
        Vector3 z = new(Sin(facing), 0f, Cos(facing)), x = new(Cos(facing), 0f, -Sin(facing)), y = Vector3.UnitY; float sl = Sin(lean), cl = Cos(lean);
        if (!skull) (x, y) = (x * cl + y * sl, y * cl - x * sl); else { (z, y) = (z * cl + y * sl, y * cl - z * sl); float sr = Sin(root), cr = Cos(root); (x, y) = (x * cr + y * sr, y * cr - x * sr); }
        Vector3 At(Vector3 q) => foot + (x * q.X + y * q.Y + z * q.Z) * scale;
        float wave = 0.16f * ((seed * 5.3f) % 1f > 0.5f ? 1f : -1f);
        if (!skull) { Horn(p => At(new(p.Z, p.Y, 1f - p.X)), (1f - grown) * span, root, scale); return; }
        float down = 1.02f * (1f - grown);
        void Bone(Vector3 a, float ra, Vector3 b, float rb) => CastRod(At(a - new Vector3(0f, down, 0f)), ra * scale, At(b - new Vector3(0f, down, 0f)), rb * scale, alpha);
        Bone(new(-0.04f, 0.83f, -0.05f), 0.175f, new(0.04f, 0.83f, -0.05f), 0.175f); Bone(new(0f, 0.70f, 0f), 0.165f, new(0f, 0.16f, 0.05f), 0.085f);
        for (int s = -1; s <= 1; s += 2)
        {
            Bone(new(0.190f * s, 0.68f, 0.055f), 0.098f, new(0.10f * s, 0.36f, 0.085f), 0.036f); Bone(new(0.05f * s, 0.875f, 0.045f), 0.055f, new(0.225f * s, 0.905f, -0.03f), 0.062f);
            Vector2 dir = Way(-0.16f); float side = s;
            Horn(c => { float along = 0.52f * c.Y, up = 0.52f * (1f - c.X); return At(new((0.235f + dir.X * along - dir.Y * up) * side, 0.905f + dir.Y * along + dir.X * up - down, -0.03f + 0.10f * along + 0.52f * c.Z)); }, 0f, 0.150f, 0.52f * scale);
        }
        void Horn(Func<Vector3, Vector3> place, float below, float r0, float size)
        {
            const int n = 9; Vector3 was = default; float thick = 0f;
            for (int i = 0; i <= n; i++)
            {
                float u = i / (float)n; Vector2 c = Way(u * span - below); Vector3 p = place(new(c, wave * Sin(u * 2.4f))); float r = (r0 * MathF.Pow(1f - u, 0.92f) + 0.003f) * size;
                if (i > 0) CastRod(was, thick, p, r, alpha); was = p; thick = r;
            }
        }
    }

    /// Lily.hlsl's Petals: two whorls of three, each petal an arc that bends outward.
    void CastLily(Vector3 at, Vector3 face, float len, float alpha, float open, float wilt, float turn)
    {
        if (!Casts(at, alpha)) return;
        Vector3 x = Vector3.Normalize(Vector3.Cross(face, Abs(face.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)), w = Vector3.Cross(x, face), X = x * Cos(turn) + w * Sin(turn), Z = w * Cos(turn) - x * Sin(turn);
        float o = Math.Clamp(open * 1.45f - 0.22f, 0f, 1.08f), dry = Saturate(wilt * 1.6f - 0.3f), bend = Lerp(0.30f, 1.85f, o) + dry * 0.92f, wide = len * Lerp(0.17f, 0.25f, o) * (1f - 0.55f * dry), R = len * (1f - 0.1f * dry) / bend;
        for (int i = 0; i < 6; i++)
        {
            float a = i * Tau / 6f; Vector3 out_ = X * Cos(a) + Z * Sin(a), side = Vector3.Cross(out_, face);
            Vector3 P(float s) => at + out_ * (0.03f * len + R * (1f - Cos(bend * s))) + face * (R * Sin(bend * s));
            Vector3 mid = P(0.5f); CastRod(P(0f), wide * 0.35f, mid, wide, alpha, side, 0.10f, 0f, 0.3f); CastRod(mid, wide, P(0.96f), wide * 0.25f, alpha, side, 0.10f, wide * 0.15f, 0.3f);
        }
    }

    void CastBlade(Vector3 from, Vector3 knee, Vector3 to, float half, bool leaf, float alpha, float grown)
    {
        if (!Casts(from, alpha)) return;
        const int n = 4; Vector3 was = from, along = to - from, side = leaf ? Vector3.Cross(along, knee - from) : default; float thick = half * (leaf ? 0.4f : 1.25f);
        for (int i = 1; i <= n; i++)
        {
            float s = i / (float)n, u = s * grown; Vector3 p = Vector3.Lerp(Vector3.Lerp(from, knee, u), Vector3.Lerp(knee, to, u), u);
            float r = half * (leaf ? MathF.Pow(Saturate(Sin(PI * (0.06f + 0.94f * MathF.Pow(s, 0.8f)))), 0.8f) + 0.05f : Lerp(1.25f, 0.75f, s)); CastRod(was, thick, p, r, alpha, side, leaf ? 0.15f : 1f); was = p; thick = r;
        }
    }
}
