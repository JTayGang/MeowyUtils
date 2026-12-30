namespace RealDebuffs.Effects.Framework;

/// The space around the character, for small things that hang in the world instead of on the screen (Charm's and Amnesia's words and
/// sparkles). What it places stays put: new things appear round the character, ahead of them while they run. Without a camera and a
/// character On is false, and the effect lays the same things out on the screen instead.
internal sealed class WorldAura
{
    const float Lost = 12f;       // further than this in one frame (yalms) is a teleport
    const float LeadSecs = 1.3f, LeadMax = 9f;   // how far ahead of a running character things appear
    WorldView _w = null!;
    Vector2 _screen;

    public bool On { get; private set; }
    /// Where the character's feet are.
    public Vector3 Root { get; private set; }
    /// How the character is moving, yalms a second, smoothed.
    public Vector3 Velocity { get; private set; }
    /// 0 standing, 1 at a run.
    public float Hurry => Saturate(Velocity.Length() / 6f);
    /// Where the character will be by the time something new has appeared; part 0..1 of the way there.
    public Vector3 Ahead(float part) { var v = Velocity * LeadSecs; float l = v.Length(); return Root + (l > LeadMax ? v * (LeadMax / l) : v) * part; }
    /// The character has gone past this place and on, or is nowhere near it.
    public bool Passed(Vector3 at, float by)
    {
        Vector3 d = at - Root; d.Y = 0f;
        float l = d.Length();
        return l > LeadMax + 4f || l > by && Vector3.Dot(d, Velocity) <= 0f;
    }
    public WorldView View => _w;
    /// The camera's distance from the character's middle, yalms.
    public float Distance { get; private set; }
    /// World sizes are chosen for a camera 5 yalms away; this keeps them readable from further off and modest up close.
    public float Reach => Pow(Math.Clamp(Distance, 2f, 14f) / 5f, 0.65f);

    public void Update(EffectScene scene, in CastFrame f)
    {
        if (scene.World is not { HasCamera: true, Body: { } body } w) { On = false; return; }
        _w = w; _screen = f.Size;
        Vector3 moved = body.Root - Root;
        if (!On || f.Fresh || moved.Length() > Lost) Velocity = Vector3.Zero;
        else if (f.Dt > 1e-4f) Velocity = Vector3.Lerp(Velocity, moved / f.Dt, 1f - Exp(-5f * f.Dt));
        Root = body.Root;
        Distance = Vector3.Distance(w.Eye, body.Root + new Vector3(0f, 0.6f * body.Height, 0f));
        On = true;
    }

    /// Puts a particle at a point of the world, radius yalms across the middle: its place, size and distance on this frame's screen.
    /// False when it is out of sight. It fades as it nears the lens and sinks into the fog with distance.
    public bool Place(ref ParticlePrimitive p, Vector3 at, float radius, float minPx)
    {
        if (!_w.TryProject(at, _screen, out var px, out float dist) || dist < 0.3f) return false;
        float size = Max(minPx, radius * _w.PixelsAt(dist, _screen)), pad = size * 4f;
        if (px.X < -pad || px.Y < -pad || px.X > _screen.X + pad || px.Y > _screen.Y + pad) return false;
        p.Position = px; p.Size = size; p.ViewDepth = dist;
        p.Brightness *= Smooth(Saturate((dist - 0.3f) / 0.9f)) * Sunk(dist);
        return true;
    }

    /// Specks of light hanging in the air of a box round the character, drifting a little and thinning out toward its edge. maxPx: how large one may get by the lens.
    public void Dust(EffectScene scene, in CastFrame f, int seed, int count, Vector3 box, float level, float maxPx = float.MaxValue)
    {
        for (int i = 0; i < count; i++)
        {
            int s = seed + i * 1723;
            Vector3 home = new Vector3(Hash01(s + 1), Hash01(s + 2), Hash01(s + 3)) * box;
            home += new Vector3(0.10f * f.Age + 0.12f * Sin(f.Age * 0.43f + s), HashRange(s + 4, 0.05f, 0.18f) * f.Age, 0.12f * Cos(f.Age * 0.37f + s));
            Vector3 at = Nearest(home, box, out float outward);
            var p = new ParticlePrimitive
            {
                AgeRatio = 0.5f, Brightness = level * 0.9f * (0.6f + 0.4f * Sin(f.Age * HashRange(s + 5, 0.8f, 1.9f) + s)) * (1f - Smooth(Saturate(outward * 2.2f - 1.2f))),
                Seed = s, Role = PrimitiveRole.Mote, ColorOverride = f.Color,
            };
            if (p.Brightness > 0.01f && Place(ref p, at, HashRange(s + 6, 0.009f, 0.019f) * Reach, 1.3f * f.Px)) { p.Size = Min(p.Size, maxPx); scene.AddParticle(p); }
        }
    }

    /// How much of a light still shows through the fog from this far away.
    public static float Sunk(float dist) => 1f - 0.55f * Smooth(Saturate((dist - 5f) / 13f));

    /// A place fixed in the world, out of a pattern that repeats every box yalms: the copy nearest the character, and how far out it is
    /// (0 at the character, 1 at the edge, where it must have faded). Walking moves the character through these, not these along.
    public Vector3 Nearest(Vector3 at, Vector3 box, out float outward)
    {
        Vector3 c = Root + new Vector3(0f, box.Y * 0.5f - 0.1f, 0f);
        static float Near(float v, float span) => v - span * Floor(v / span + 0.5f);
        Vector3 d = new(Near(at.X - c.X, box.X), Near(at.Y - c.Y, box.Y), Near(at.Z - c.Z, box.Z));
        outward = Max(new Vector2(d.X / box.X, d.Z / box.Z).Length() * 2f, Abs(d.Y) / box.Y * 2f);
        return c + d;
    }
}
