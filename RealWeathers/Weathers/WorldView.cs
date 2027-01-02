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
    /// How high their knees are: snow and puddles leave alone what is above, and lie on what is below, be it shoes or ground.
    public float Knee = 0.45f;
    /// Their tail, which hangs lower and stays clean all the same: points from its root to its tip, w its thickness there; TailPoints of them, 0 without one.
    public readonly Vector4[] Tail = new Vector4[MostTail];
    public const int MostTail = 6;
    public int TailPoints;
    /// Where the nearest other players stand, w how high their knees are; OtherCount of them. Simpler than one's own character: no tails.
    public readonly Vector4[] Others = new Vector4[MostOthers];
    public const int MostOthers = 12;
    public int OtherCount;
    /// The ground, or water, under the character, who may be jumping or flying above it; null when nothing is found there.
    public float? Floor;
    /// Toward the sun, or the moon at night; and how high the day stands, 0 at night to 1 at noon.
    public Vector3 ToSun = Vector3.Normalize(new(-0.45f, 0.78f, 0.42f));
    public float Day = 1f;
    /// The hour, 0 to 24; not a number when unknown.
    public float Hour = float.NaN;
    /// How much light the sky gives, 0 at night to 1 by day. It outlasts the sun: in the game's own weathers sky and mist have half of it left at 18 o'clock, a fifth at 19, and none at 21.
    public float Light => float.IsNaN(Hour) ? Smooth(0f, 0.45f, Day) : LightAt(Hour);

    static readonly (float FromNoon, float Light)[] Dusk = [(4f, 1f), (5f, 0.68f), (6f, 0.44f), (6.5f, 0.31f), (7f, 0.20f), (7.5f, 0.14f), (8f, 0.09f), (9f, 0.02f), (10f, 0f)];
    public static float LightAt(float hour)
    {
        float h = Abs(hour - 12f);
        if (h <= Dusk[0].FromNoon) return 1f;
        for (int i = 1; i < Dusk.Length; i++) if (h < Dusk[i].FromNoon) return float.Lerp(Dusk[i - 1].Light, Dusk[i].Light, (h - Dusk[i - 1].FromNoon) / (Dusk[i].FromNoon - Dusk[i - 1].FromNoon));
        return 0f;
    }
    static float Smooth(float a, float b, float v) { v = Math.Clamp((v - a) / (b - a), 0f, 1f); return v * v * (3f - 2f * v); }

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
