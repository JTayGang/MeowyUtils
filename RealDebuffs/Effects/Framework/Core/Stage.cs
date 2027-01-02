namespace RealDebuffs.Effects.Framework;

// The game world as an effect may see it: the camera, and where the local character's body is. Plain values only: the host fills
// them from the game once a frame (Gpu/BodySampler.cs), the harness from a synthetic scene. Null or HasCamera false means
// "unknown", and every look has to stay sensible without it.

public enum Joint { Head, Neck, Chest, Pelvis, ShoulderL, ShoulderR, ElbowL, ElbowR, HandL, HandR, KneeL, KneeR, FootL, FootR, Count }

/// The character's joints in world space, from the skeleton when it can be read and a standing figure otherwise.
public sealed class BodyPose
{
    public readonly Vector3[] J = new Vector3[(int)Joint.Count];
    public Vector3 Root;
    public float Yaw, Height = 1.7f;
    public bool FromBones;

    public Vector3 this[Joint j] { get => J[(int)j]; set => J[(int)j] = value; }
    public float Scale => Height / 1.7f;
    /// How thick the body is for its height. Short races are far stouter and bigger-headed than a scaled-down tall one.
    public float Girth => 0.35f + 0.65f * Scale;
    public Vector3 Forward => new(Sin(Yaw), 0f, Cos(Yaw));
    public Vector3 Left => new(Cos(Yaw), 0f, -Sin(Yaw));

    /// A plain standing figure: what is known without a skeleton.
    public void SetStanding(Vector3 root, float yaw, float height)
    {
        Root = root; Yaw = yaw; Height = height; FromBones = false;
        Vector3 l = Left, f = Forward;
        Vector3 At(float side, float up, float fwd = 0f) => root + (l * side + Vector3.UnitY * up + f * fwd) * height;
        this[Joint.Head] = At(0f, 0.91f); this[Joint.Neck] = At(0f, 0.83f); this[Joint.Chest] = At(0f, 0.72f); this[Joint.Pelvis] = At(0f, 0.52f);
        this[Joint.ShoulderL] = At(0.11f, 0.79f); this[Joint.ShoulderR] = At(-0.11f, 0.79f);
        this[Joint.ElbowL] = At(0.15f, 0.62f); this[Joint.ElbowR] = At(-0.15f, 0.62f);
        this[Joint.HandL] = At(0.165f, 0.465f, 0.03f); this[Joint.HandR] = At(-0.165f, 0.465f, 0.03f);
        this[Joint.KneeL] = At(0.06f, 0.28f); this[Joint.KneeR] = At(-0.06f, 0.28f);
        this[Joint.FootL] = At(0.065f, 0.04f); this[Joint.FootR] = At(-0.065f, 0.04f);
    }

    public void CopyFrom(BodyPose o)
    {
        o.J.CopyTo(J, 0);
        Root = o.Root; Yaw = o.Yaw; Height = o.Height; FromBones = o.FromBones;
    }

    public const int Capsules = 17;

    /// The body as tapered capsules (two float4 each: end and radius). Radii are generous: they have to take in clothing and armour.
    public void Rig(Span<Vector4> into)
    {
        float s = Scale, girth = Girth;
        int n = 0;
        void Cap(Span<Vector4> d, Vector3 a, Vector3 b, float ra, float rb) { d[n * 2] = new(a, ra * girth); d[n * 2 + 1] = new(b, rb * girth); n++; }
        Vector3 head = this[Joint.Head], neck = this[Joint.Neck], chest = this[Joint.Chest], pelvis = this[Joint.Pelvis];
        Cap(into, head, head + new Vector3(0f, 0.07f * s, 0f), 0.115f, 0.11f);
        Cap(into, neck, head, 0.065f, 0.075f);
        Cap(into, chest, neck, 0.16f, 0.085f);
        Cap(into, pelvis, chest, 0.14f, 0.165f);
        Cap(into, this[Joint.ShoulderL], this[Joint.ShoulderR], 0.085f, 0.085f);
        for (int side = 0; side < 2; side++)
        {
            Vector3 sh = this[side == 0 ? Joint.ShoulderL : Joint.ShoulderR], el = this[side == 0 ? Joint.ElbowL : Joint.ElbowR],
                    ha = this[side == 0 ? Joint.HandL : Joint.HandR], kn = this[side == 0 ? Joint.KneeL : Joint.KneeR],
                    ft = this[side == 0 ? Joint.FootL : Joint.FootR];
            Vector3 along = ha - el;
            along = along.LengthSquared() > 1e-6f ? Vector3.Normalize(along) : -Vector3.UnitY;
            Cap(into, sh, el, 0.075f, 0.058f);
            Cap(into, el, ha, 0.058f, 0.045f);
            Cap(into, ha, ha + along * (0.11f * s), 0.052f, 0.035f);
            Cap(into, pelvis, kn, 0.125f, 0.078f);
            Cap(into, kn, ft, 0.078f, 0.06f);
            Cap(into, ft, ft + Forward * (0.13f * s) + new Vector3(0f, -0.02f * s, 0f), 0.065f, 0.05f);
        }
    }
}

/// The camera (row-vector view-projection, reversed-Z depth, as the game keeps it) and the body it looks at.
public sealed class WorldView
{
    public bool HasCamera;
    public Matrix4x4 ViewProj, InvViewProj;
    public Vector3 Eye, Right, Up, Forward;
    /// |projection m22|: a world radius at distance w is radius * ProjY * height / (2 w) pixels.
    public float ProjY = 2f;
    /// The height of the ground under a point, or null where there is none near; null itself when nothing can say. Ask on spawning something, not every frame.
    public Func<Vector3, float?>? Ground;
    /// The ground's height at a point near the character, their own when it is unknown.
    public float GroundAt(Vector3 p)
    {
        float own = Body?.Root.Y ?? p.Y;
        return Ground?.Invoke(new(p.X, own, p.Z)) is { } y && Abs(y - own) < 2.5f ? y : own;
    }
    /// The ground's height under a point, looked for about the height it has; null over a drop, or where there is none. The character's own when nothing can say.
    public float? GroundBy(Vector3 p) => Ground == null ? Body?.Root.Y ?? p.Y : Ground(p) is { } y && Abs(y - p.Y) < 2.5f ? y : null;
    /// The height at which something so wide can stand there; null over a drop, across an edge, or where it would hang in the air on one side. Everything that comes out of the ground asks this first.
    public float? Solid(Vector3 p, float radius)
    {
        if (GroundBy(p) is not { } y) return null;
        if (Ground != null && radius > 0f)
            for (int k = 0; k < 4; k++)
                if (GroundBy(p + new Vector3(k == 0 ? radius : k == 1 ? -radius : 0f, 0f, k == 2 ? radius : k == 3 ? -radius : 0f)) is not { } side || Abs(side - y) > 0.12f + 0.9f * radius) return null;
        return y;
    }
    /// The character's forearms (left, right) and shins as measured, null for each that was not; and a request to measure them anew, answered some frames later.
    public Anatomy.LimbSkinProfile?[]? Limbs;
    public Action? MeasureLimbs;
    /// The character's hair, tail and the like this frame (Anatomy.LooseParts), read when asked for; null when nothing can say.
    public Func<IReadOnlyList<Vector4>>? Loose;
    /// The skin and clothes of the character as triangles, and how their bones stand this frame, read when asked for; null until the models are read, and when they cannot be.
    public Func<Anatomy.WornPose?>? Worn;
    /// Whether Worn may still come to give something.
    public Func<bool>? WornPending;
    /// Null when there is no local character to speak of.
    public BodyPose? Body;

    public bool SetCamera(in Matrix4x4 viewProj)
    {
        HasCamera = false;
        if (!Matrix4x4.Invert(viewProj, out var inv)) return false;
        ViewProj = viewProj; InvViewProj = inv;
        // the eye is the one point that projects to x = y = w = 0: clip (0,0,1,0) carried back
        if (Abs(inv.M34) < 1e-12f) return false;
        Eye = new Vector3(inv.M31, inv.M32, inv.M33) / inv.M34;
        Vector3 At(float x, float y)
        {
            var h = Vector4.Transform(new Vector4(x, y, 0.5f, 1f), inv);
            return new Vector3(h.X, h.Y, h.Z) / h.W;
        }
        Vector3 c = At(0f, 0f);
        Forward = Vector3.Normalize(c - Eye);
        Right = Vector3.Normalize(At(0.1f, 0f) - c);
        Up = Vector3.Normalize(At(0f, 0.1f) - c);
        ProjY = new Vector3(viewProj.M12, viewProj.M22, viewProj.M32).Length();
        HasCamera = float.IsFinite(Eye.X) && float.IsFinite(Forward.X) && float.IsFinite(ProjY) && ProjY > 0f;
        return HasCamera;
    }

    /// Screen position (pixels) and distance along the view; false behind the camera.
    public bool TryProject(Vector3 p, Vector2 screen, out Vector2 px, out float w)
    {
        var c = Vector4.Transform(new Vector4(p, 1f), ViewProj);
        w = c.W; px = default;
        if (!HasCamera || w < 0.05f) return false;
        px = new((c.X / w * 0.5f + 0.5f) * screen.X, (0.5f - c.Y / w * 0.5f) * screen.Y);
        return true;
    }

    /// Pixels per world unit at a distance w.
    public float PixelsAt(float w, Vector2 screen) => ProjY * screen.Y * 0.5f / Max(w, 0.05f);

    /// The screen rectangle around the body, grown by pad world units; false when none of it can be seen.
    public bool TryBodyRect(Vector2 screen, float pad, out Vector2 lo, out Vector2 hi)
    {
        lo = new(float.MaxValue); hi = new(float.MinValue);
        if (Body is not { } b) { lo = hi = default; return false; }
        int behind = 0, seen = 0;
        for (int i = 0; i < b.J.Length + 1; i++)
        {
            Vector3 p = i < b.J.Length ? b.J[i] : b.Root;
            float r = (0.2f + pad) * b.Scale;
            for (int k = 0; k < 2; k++)
            {
                if (!TryProject(p + new Vector3(0f, k == 0 ? r : -r, 0f), screen, out var px, out var w)) { behind++; continue; }
                float rpx = r * PixelsAt(w, screen);
                lo = Vector2.Min(lo, px - new Vector2(rpx)); hi = Vector2.Max(hi, px + new Vector2(rpx));
                seen++;
            }
        }
        if (seen == 0) return false;
        if (behind > 0) { lo = Vector2.Zero; hi = screen; return true; }   // the camera is inside the body: cover everything
        lo = Vector2.Max(lo, Vector2.Zero); hi = Vector2.Min(hi, screen);
        return hi.X > lo.X && hi.Y > lo.Y;
    }

    /// The screen rectangle around a world-space sphere; false when out of sight.
    public bool TrySphereRect(Vector3 centre, float radius, Vector2 screen, out Vector2 lo, out Vector2 hi)
    {
        lo = Vector2.Zero; hi = screen;
        if (!HasCamera) return false;
        if (Vector3.DistanceSquared(centre, Eye) < radius * radius * 2.25f) return true;
        if (!TryProject(centre, screen, out var px, out var w)) return false;
        float r = radius * 1.25f * PixelsAt(Max(w - radius, 0.2f), screen);
        lo = Vector2.Max(px - new Vector2(r), Vector2.Zero); hi = Vector2.Min(px + new Vector2(r), screen);
        return hi.X > lo.X && hi.Y > lo.Y;
    }
}
