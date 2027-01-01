namespace RealDebuffs.Effects;

/// Windburn, as the game has it: wind that goes on cutting. It is what Garuda's Feather Rain, Aero and its kin, and the walls of a tornado leave on someone, and it wounds every few seconds.
/// So a cyclone has closed round the character, green and white, with feathers in it. Every three seconds or so a crescent of cutting wind goes right through them, staggers them, and leaves a line of
/// light where it went; and after every second or third come feathers like spears, that stand in the ground and blow away.
public sealed class WindburnEffect : AfflictionEffect
{
    public WindburnEffect() : base(DebuffKind.Windburn, "Windburn", "You are caught in one of Garuda's storms: a cyclone closes round you, blades of wind cut through you every few seconds, and feathers stab into the ground at your feet.",
        PaintOrder.Windburn, "Windburn", ["windburn", "windburnt", "gale"], "region.gale", vignette: 0xFF1C2608, thickness: 0.16f, strength: 0.26f) { }

    /// One crescent: it goes from Out behind the character to as far beyond, along Way, lying in the plane of Way and Along; Through is seen from the character's feet, so nobody outruns it. Born is when it is let go.
    internal struct Cut { public Vector3 Through, Way, Along; public float Born, Span; public int Seed; }
    /// A feather thrown at the ground.
    internal struct Dart { public Vector3 At, From; public float Born, Long; public int Seed; }

    internal sealed class Memory : AfflictionState
    {
        public Vector3 Wind, Foot, Lean, Drift; public float Turns, Gust, Next; public int Count, Darted; public bool Set;
        public readonly Cut[] Cuts = new Cut[3]; public readonly Dart[] Darts = new Dart[14];
        public ref Cut Last => ref Cuts[(Count + Cuts.Length - 1) % Cuts.Length];
    }

    /// How far off a crescent starts, how fast it comes (yalms a second), and so when it goes through the character.
    internal const float Out = 3.4f, Speed = 21f, Hits = Out / Speed;

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { m.Set = false; m.Count = m.Darted = 0; m.Turns = 0f; m.Next = 0.55f; m.Lean = m.Drift = default; Array.Clear(m.Cuts); Array.Clear(m.Darts); }
        // it blows by fits and starts, and hardest as it cuts
        float since = m.Count > 0 ? f.Age - m.Last.Born : 9f;
        m.Gust = Saturate(0.52f + 0.26f * Sin(f.Age * 1.7f + f.Seed % 7) * Sin(f.Age * 0.63f + 1f) + 0.14f * Sin(f.Age * 4.1f) * Sin(f.Age * 0.91f) + 0.55f * Smooth(Saturate(since / 0.10f)) * Exp(-since / 0.5f));
        m.Turns += f.Dt * (0.42f + 0.38f * m.Gust);
        bool strikes = f.Age >= m.Next && !f.Leaving;
        if (strikes) { m.Next = f.Age + HashRange(f.Seed + m.Count * 77 + 1, 2.5f, 3.5f); m.Cuts[m.Count++ % m.Cuts.Length] = new() { Born = f.Age, Seed = unchecked(f.Seed + m.Count * 7919), Span = 0f }; }
        if (s.World is not { HasCamera: true, Body: { } body } w) return;
        if (m.Wind == default) { Vector3 d = w.Right * ((f.Seed & 1) == 0 ? 1f : -1f) - new Vector3(w.Forward.X, 0f, w.Forward.Z) * 0.35f; d.Y = 0f; m.Wind = d.LengthSquared() > 1e-4f ? Vector3.Normalize(d) : Vector3.UnitX; }
        float k = body.Scale;
        // it goes along with them, a little behind, and leans after them like a top
        Vector3 at = body.Root; if (!m.Set || Vector3.Distance(at, m.Foot) > 6f) { m.Foot = at; m.Set = true; }
        Vector3 was = m.Foot; m.Foot = Vector3.Lerp(m.Foot, at, 1f - Exp(-f.Dt * 11f));
        Vector3 pace = f.Dt > 1e-4f ? (m.Foot - was) / f.Dt : default; pace.Y = 0f;
        Vector3 lean = new Vector3(0.10f * Sin(f.Age * 0.9f + f.Seed % 5) + 0.04f * Sin(f.Age * 2.3f), 0f, 0.10f * Cos(f.Age * 0.7f) + 0.04f * Sin(f.Age * 1.9f + 2f)) - pace * 0.05f;
        m.Drift += ((lean - m.Lean) * 30f - m.Drift * 8f) * Min(f.Dt, 0.05f); m.Lean += m.Drift * Min(f.Dt, 0.05f);
        if (!strikes) return;

        ref var c = ref m.Last; int n = c.Seed; float side = Hash01(n + 1) < 0.5f ? 1f : -1f, roll = HashRange(n + 2, 0.45f, 1.15f) * (Hash01(n + 3) < 0.5f ? 1f : -1f);
        // across the view more or less, and tilted, so that it is seen as a crescent and not from its edge
        Vector3 flat = new(w.Forward.X, 0f, w.Forward.Z), way = w.Right * side + (flat.LengthSquared() > 1e-4f ? Vector3.Normalize(flat) : Vector3.UnitZ) * HashRange(n + 4, -0.55f, 0.55f); way.Y = HashRange(n + 5, -0.16f, 0.10f); way = Vector3.Normalize(way);
        Vector3 level = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, way)), up = Vector3.Cross(way, level);
        c.Way = way; c.Along = level * Cos(roll) + up * Sin(roll); c.Through = Vector3.Lerp(body[Joint.Pelvis], body[Joint.Chest], HashRange(n + 6, 0.1f, 1.1f)) - body.Root; c.Span = HashRange(n + 7, 1.05f, 1.5f) * k;
        // Feather Rain
        if (m.Count == 2 || m.Count > 2 && Hash01(n + 8) < 0.45f)
            for (int i = 0; i < 6; i++)
            {
                int q = n + 100 + i * 31; float ang = (i + HashRange(q, -0.35f, 0.35f)) * Tau / 6f, r = HashRange(q + 1, 0.65f, 1.7f) * k; Vector3 to = body.Root + new Vector3(Cos(ang) * r, 0f, Sin(ang) * r); if (w.Solid(to, 0.08f) is not { } floor) continue; to.Y = floor;
                Vector3 from = Vector3.Normalize(new Vector3(HashRange(q + 2, -0.45f, 0.45f), 1f, HashRange(q + 3, -0.45f, 0.45f)));
                m.Darts[m.Darted++ % m.Darts.Length] = new() { At = to, From = from, Born = f.Age + 0.35f + i * 0.07f + HashRange(q + 4, 0f, 0.05f), Long = HashRange(q + 5, 0.24f, 0.36f) * k, Seed = q };
            }
    }

    protected override void Emit(EffectScene scene, in CastFrame f)
    {
        base.Emit(scene, in f);
        if (f.Leaving || scene.World?.Body is not { } body || State is not Memory { Count: > 0 } m) return;
        // it staggers them: the arms are swept along, and swing back
        float t = f.Age - m.Last.Born - Hits; if (t <= 0f || t > 0.9f || m.Last.Span <= 0f) return;
        Vector3 pull = (m.Last.Way + new Vector3(0f, 0.25f, 0f)) * (0.20f * body.Scale * Smooth(Saturate(t / 0.12f)) * (1f - Smooth(Saturate((t - 0.13f) / 0.60f))));
        for (int i = 0; i < 2; i++) if (!scene.Hold.Limbs[i].Held) scene.Hold.Limbs[i] = new() { Held = true, Pull = pull * (i == 0 ? 1f : 0.8f), Root = body.Root };
    }
}

internal sealed class RegionGale : AfflictionLook
{
    public override string Name => "region.gale";
    private protected override bool Weather => true;

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        if (s is not WindburnEffect.Memory m) { OnGlass(fx, s, a); return; }
        float age = s.Age, k = body.Scale, arrive = Smooth(Saturate(age / 0.8f)), wide = (1f + 0.9f * (1f - arrive) + 0.5f * Smooth(s.Leave)) * k; uint green = Rgb(s, 96, 226, 158); Vector2 size = s.Size;
        // it closes in from farther off, and opens again as it lets go
        float r0 = 1.15f * wide, tall = 4.2f * k;
        if (w.TrySphereRect(m.Foot + new Vector3(0f, 0.45f * tall, 0f), 0.75f * tall + r0, size, out var lo, out var hi))
            fx.Cyclone(m.Foot, r0, tall, new(m.Lean.X, m.Lean.Z), a * arrive, m.Gust, m.Turns, (s.Seed & 63) * 0.17f, green, lo, hi);

        // what it has picked up goes round in it: a place on the storm, how far round and how high
        Vector3 Round(float ang, float high, float out_) { float r = (r0 + 0.23f * high) * out_; return m.Foot + new Vector3(Cos(ang) * r + m.Lean.X * high, high, Sin(ang) * r + m.Lean.Z * high); }
        for (int i = 0; i < 30; i++)
        {
            float u = Life(s, i, 1.6f + 1.4f * Hash01(i * 59), out int n), out__ = HashRange(n + 1, 0.75f, 1.35f), high = (0.05f + (0.25f + 1.6f * Hash01(n + 2) * Hash01(n + 3)) * u) * k;
            float ang = Hash01(n + 4) * Tau + m.Turns * Tau * HashRange(n + 5, 0.75f, 1.15f); Vector3 p = Round(ang, high, out__), q = Round(ang - 0.09f, high - 0.01f, out__);
            float r = HashRange(n + 6, 0.004f, 0.011f) * k; uint leaf = i % 3 == 0 ? Raw(112, 118, 74, a * arrive * Appear(u)) : Rgb(s, 176, 226, 198, a * arrive * 0.7f * Appear(u));
            fx.Spark(FxSpark.Strand, q, p, r * 0.4f, r, leaf, 0.2f, n, minPx: 0.8f);
        }
        for (int i = 0; i < 12; i++)
        {
            float u = Life(s, 60 + i, 1.4f + 0.8f * Hash01(i * 11), out int n), ang = Hash01(n + 1) * Tau + m.Turns * 4.4f, r = (0.12f + 0.24f * u) * k; Vector3 p = Round(ang, (0.06f + 0.25f * u) * k, HashRange(n + 2, 0.8f, 1.25f));
            fx.Spark(FxSpark.Vapor, p, p, r, r, Rgb(s, 188, 212, 198, a * arrive * (0.10f + 0.12f * m.Gust) * Appear(u, 0.2f, 0.4f)), 1f, n, softness: 0.25f);
        }
        // feathers: they rise in it and turn over and over
        for (int i = 0; i < 15; i++)
        {
            float u = Life(s, 90 + i, 3.2f + 2f * Hash01(i * 23), out int n), high = (0.15f + 2.9f * Pow(u, 1.2f) * HashRange(n + 1, 0.6f, 1f)) * k, ang = Hash01(n + 2) * Tau + m.Turns * Tau * HashRange(n + 3, 0.55f, 0.85f), roll = age * HashRange(n + 4, 1.4f, 3.6f) + Hash01(n + 5) * Tau;
            Vector3 p = Round(ang, high, HashRange(n + 6, 0.80f, 1.30f)), along = Vector3.Normalize(new Vector3(-Sin(ang), 0.35f + 0.5f * Sin(roll * 0.7f), Cos(ang))); Across(w, p, along, 0.9f * Sin(roll), out var side);
            fx.Feather(p, along, side, HashRange(n + 7, 0.085f, 0.165f) * k, a * arrive * Appear(u, 0.12f, 0.75f), 0f, n, green);
        }

        foreach (ref var c in m.Cuts.AsSpan())
        {
            float t = age - c.Born; if (c.Span <= 0f || t < 0f || t > 2.2f) continue;
            float gone = t * WindburnEffect.Speed - WindburnEffect.Out, shown = Smooth(Saturate(t / 0.04f)) * (1f - Smooth(Saturate((gone - 1.4f) / 2.2f)));
            Vector3 through = body.Root + c.Through; fx.Crescent(through, c.Way, c.Along, gone, c.Span * (0.85f + 0.15f * Saturate(t / 0.15f)), a, shown, t, t - WindburnEffect.Hits, c.Seed, green);
            float x = t - WindburnEffect.Hits; if (x < 0f || x > 0.7f) continue;
            for (int i = 0; i < 20; i++)
            {
                float life = HashRange(c.Seed + i * 5, 0.3f, 0.65f); if (x > life) continue; Vector3 v = Vector3.Normalize(c.Way * 1.6f + Scatter(c.Seed + i * 53)) * HashRange(c.Seed + i, 1.2f, 3.6f), from = through + c.Along * (HashRange(c.Seed + i * 7, -0.35f, 0.35f) * k);
                Vector3 At(float y) => from + v * ((1f - Exp(-3f * y)) / 3f) + new Vector3(0f, -0.9f * y * y, 0f);
                fx.Spark(FxSpark.Mote, At(Max(0f, x - 0.03f)), At(x), 0.0015f * k, 0.005f * k, Rgb(s, 168, 255, 210, a * (1f - x / life)), 1.3f, c.Seed + i, glow: 2.2f);
            }
        }
        foreach (ref var d in m.Darts.AsSpan())
        {
            float t = age - d.Born; if (d.Long <= 0f || t < 0f || t > 2.6f) continue;
            const float Fall = 0.16f; float down = Saturate(t / Fall), stuck = Max(0f, t - Fall), quiver = 0.16f * Exp(-stuck * 6f) * Sin(stuck * 52f), leave = Smooth(Saturate((t - 1.7f) / 0.9f));
            Vector3 tilt = Vector3.Normalize(d.From + new Vector3(quiver, 0f, 0.6f * quiver)), p = d.At + tilt * (d.Long * 0.80f + (1f - down) * 3.4f * k + leave * 0.35f * k); Across(w, p, tilt, 0.5f * (Hash01(d.Seed) - 0.5f), out var side);
            fx.Feather(p, tilt, side, d.Long, a * Saturate(t / 0.03f) * (1f - leave), 0.85f * Exp(-stuck / 0.30f), d.Seed, green);
            if (down < 1f) { Vector3 tail = p + tilt * (d.Long + 0.9f * k); fx.Spark(FxSpark.Mote, tail, p, 0.002f * k, 0.012f * k, Rgb(s, 150, 255, 200, a * 0.8f), 1.1f, d.Seed, glow: 2.5f); }
            else if (stuck < 0.5f)
            {
                float r = (0.08f + 0.55f * Smooth(stuck / 0.5f)) * k; Vector3 puff = d.At + new Vector3(0f, 0.05f * k, 0f);
                fx.Spark(FxSpark.Vapor, puff, puff, r, r, Rgb(s, 190, 216, 202, a * 0.42f * (1f - stuck / 0.5f)), 1f, d.Seed, softness: 0.2f);
            }
        }
        OnGlass(fx, s, a);
    }

    /// The way across a feather: mostly toward whoever looks, or it would be a line; turned by roll.
    static void Across(WorldView w, Vector3 at, Vector3 along, float roll, out Vector3 side)
    {
        side = Vector3.Cross(along, Toward(at, w.Eye)); side = side.LengthSquared() > 1e-5f ? Vector3.Normalize(side) : Vector3.Normalize(Vector3.Cross(along, Vector3.UnitX + 0.1f * Vector3.UnitZ));
        side = side * Cos(roll) + Vector3.Cross(along, side) * Sin(roll);
    }

    /// The glass: the wind going by at its border, and with each crescent a cut or two across a corner of it.
    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        var m = s as WindburnEffect.Memory; float age = s.Age, arrive = Smooth(Saturate(age / 0.8f)), px = s.Px, since = m is { Count: > 0 } ? age - m.Last.Born - WindburnEffect.Hits : 9f, blow = since >= 0f ? Exp(-since / 0.45f) : 0f; uint green = Rgb(s, 96, 226, 158); Vector2 size = s.Size;
        fx.Stream(a * arrive, m?.Gust ?? 0.6f, m?.Turns ?? age * 0.6f, (s.Seed & 63) * 0.11f, blow, green);
        if (m is not { Count: > 0 } || since < 0f || since > 0.85f) return;
        int n = m.Last.Seed, cuts = Hash01(n + 60) < 0.45f ? 2 : 1, first = (int)(Hash01(n + 61) * 4f) & 3;
        for (int i = 0; i < cuts; i++)
        {
            int q = n + 70 + i * 19, corner = i == 0 ? first : 3 - first; Vector2 c = new((corner & 1) * size.X, (corner >> 1) * size.Y), inward = new(c.X == 0f ? 1f : -1f, c.Y == 0f ? 1f : -1f);
            Vector2 p0 = c + inward * new Vector2(size.X * HashRange(q, 0.20f, 0.36f), -8f * px), p1 = c + inward * new Vector2(-8f * px, size.Y * HashRange(q + 1, 0.34f, 0.62f)); if (Hash01(q + 2) < 0.5f) (p0, p1) = (p1, p0);
            fx.GlassCut(p0, p1, HashRange(q + 3, 3.2f, 5.2f) * px * (i == 0 ? 1f : 0.7f), a, Max(0f, since - 0.09f * i), q, green);
        }
    }
}
