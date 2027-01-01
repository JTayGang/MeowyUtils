namespace RealWeathers.Weathers;

/// The game world as the weather may see it, as plain values: Game/WorldReader fills it from the game, the viewer from a capture or a test scene.
public sealed class WorldView
{
    public Matrix4x4 ViewProj, InvViewProj;       // row vectors, reversed-Z depth, as the game keeps it
    public Vector3 Eye, Right, Up, Forward;
    /// |projection m22|: a world radius at distance w is radius * ProjY * height / (2 w) pixels.
    public float ProjY = 2f;
    /// Where the character stands and how tall they are; Tall 0 when there is none.
    public Vector3 Root;
    public float Tall;
    /// The ground, or water, under the character, who may be jumping or flying above it; null when nothing is found there.
    public float? Floor;
    /// Toward the sun, or the moon at night; and how high the day stands, 0 at night to 1 at noon.
    public Vector3 ToSun = Vector3.Normalize(new(-0.45f, 0.78f, 0.42f));
    public float Day = 1f;

    public bool SetCamera(in Matrix4x4 viewProj)
    {
        if (!Matrix4x4.Invert(viewProj, out var inv) || Abs(inv.M34) < 1e-12f) return false;
        ViewProj = viewProj; InvViewProj = inv;
        // the eye is the one point that projects to x = y = w = 0: clip (0,0,1,0) carried back
        Eye = new Vector3(inv.M31, inv.M32, inv.M33) / inv.M34;
        Vector3 At(float x, float y)
        {
            var h = Vector4.Transform(new Vector4(x, y, 0.5f, 1f), inv);
            return new Vector3(h.X, h.Y, h.Z) / h.W;
        }
        Vector3 c = At(0f, 0f);
        Forward = Vector3.Normalize(c - Eye); Right = Vector3.Normalize(At(0.1f, 0f) - c); Up = Vector3.Normalize(At(0f, 0.1f) - c);
        ProjY = new Vector3(viewProj.M12, viewProj.M22, viewProj.M32).Length();
        return float.IsFinite(Eye.X + Eye.Y + Eye.Z) && float.IsFinite(Forward.X) && float.IsFinite(ProjY) && ProjY > 0f;
    }
}
