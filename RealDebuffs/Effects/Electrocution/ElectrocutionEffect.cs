namespace RealDebuffs.Effects;

/// Electrocution: struck again and again. A little over once a second a stroke goes from a hand down into the floor and others across the body; each holds its shape and forks anew twice, throws sparks and lights
/// everything near. Where it earths it scorches the ground and leaps on, whole or split in two or three, sometimes twice, smaller each time, and scorches less. In between the charge crackles over the skin and
/// along the edges of the glass. Small stones hang over the floor and jump with every stroke.
public sealed class ElectrocutionEffect : AfflictionEffect
{
    public ElectrocutionEffect() : base(DebuffKind.Electrocution, "Electrocution", "Bolts strike through you into the floor over and over, throw sparks, and leap on across the ground until they die out. In between, the charge crackles over your skin and along the edges of the screen.",
        PaintOrder.Electrocution, "Electrocution", ["electrocution", "electrocuted", "zapped"], "region.arc-storm", vignette: 0xFF381808, thickness: 0.18f, strength: 0.38f) { }

    /// A scorched place. Size: 1 where a stroke went in, less where what was left of it came down again.
    internal struct Mark { public Vector3 At; public float Born, Size; public int Seed; }
    /// One leap of the current over the ground. Start: seconds after its stroke.
    internal struct Leap { public Vector3 From, To; public float Start, Size; public int Seed; }

    internal sealed class Memory : AfflictionState
    {
        public readonly Mark[] Marks = new Mark[20]; public int Marked;
        public readonly Leap[] Leaps = new Leap[6]; public int Leapt;
        public Vector3 Earth;
        public int Struck; public float StruckAt, Next; public int StrokeSeed; public float Force;
    }

    private protected override AfflictionState CreateState() => new Memory();

    private protected override void Step(AfflictionState s, in CastFrame f)
    {
        var m = (Memory)s;
        if (f.Fresh) { m.Struck = 0; m.Next = 0f; m.Marked = m.Leapt = 0; Array.Clear(m.Marks); }
        if (f.Age < m.Next || f.Leaving && m.Struck > 0) return;
        int k = m.StrokeSeed = unchecked(f.Seed + m.Struck * 7919);
        // never quite in time; now and then two close together
        m.StruckAt = f.Age; m.Force = HashRange(k + 11, 0.78f, 1f); m.Next = f.Age + (m.Struck > 0 && Hash01(k + 12) < 0.18f ? 0.48f : HashRange(k + 13, 0.92f, 1.42f)); m.Struck++; m.Leapt = 0;
        Strike(m, k, f.Age);
    }

    /// Chooses where a stroke earths and where it leaps to from there.
    internal void Strike(Memory s, int k, float now)
    {
        if (s.World?.Body is not { } body) return;
        var m = s; m.Leapt = 0;
        // where this one earths: a step out from the feet
        float ang = Hash01(k + 2) * Tau, r = HashRange(k + 3, 0.32f, 0.72f) * body.Scale; Vector3 at = body.Root + new Vector3(Cos(ang) * r, 0f, Sin(ang) * r);
        if (s.World!.Solid(at, 0.10f) is { } floor) at.Y = floor; else if (s.World.GroundBy(body.Root) is { } under) at = body.Root with { Y = under }; else { m.Earth = at; return; }      // by an edge it goes down between the feet; in the air it earths nowhere
        m.Earth = at; Scorch(m, at, now, 1f, k);
        // it leaps on, away from the body more often than not: whole, or split
        float lot = Hash01(k + 20), way = ang + HashRange(k + 21, -0.8f, 0.8f); int ways = lot < 0.42f ? 1 : lot < 0.84f ? 2 : 3;
        for (int i = 0; i < ways; i++)
        {
            int j = k + 30 + i * 17; float turn = way + (i - (ways - 1) * 0.5f) * 1.25f + HashRange(j, -0.25f, 0.25f), far = (ways == 1 ? HashRange(j + 1, 0.95f, 1.45f) : HashRange(j + 1, 0.60f, 1.10f)) * body.Scale, size = ways == 1 ? 0.72f : ways == 2 ? 0.58f : 0.48f;
            if (!LeapOn(m, s.World, at, turn, far, 0.045f + 0.02f * i, size, now, j, out var down)) continue;
            // and once more, if there is enough left of it
            if (Hash01(j + 2) < (ways == 1 ? 0.75f : 0.45f)) LeapOn(m, s.World, down, turn + HashRange(j + 3, -0.7f, 0.7f), far * HashRange(j + 4, 0.45f, 0.65f), 0.125f + 0.02f * i, size * 0.58f, now, j + 5, out _);
        }
    }

    static void Scorch(Memory m, Vector3 at, float born, float size, int seed) => m.Marks[m.Marked++ % m.Marks.Length] = new() { At = at, Born = born, Size = size, Seed = seed };

    /// False where there is no floor to come down on: a ledge, a wall.
    static bool LeapOn(Memory m, WorldView w, Vector3 from, float turn, float far, float start, float size, float now, int seed, out Vector3 to)
    {
        to = from + new Vector3(Cos(turn) * far, 0f, Sin(turn) * far); if (w.Solid(to, 0.10f) is not { } floor) return false; to.Y = floor;
        if (m.Leapt == m.Leaps.Length || Abs(to.Y - from.Y) > 0.5f * far) return false;
        m.Leaps[m.Leapt++] = new() { From = from, To = to, Start = start, Size = size, Seed = seed }; Scorch(m, to, now + start + Travel, size, seed); return true;
    }
    /// How long the front of a leap is under way, in seconds.
    internal const float Travel = 0.05f;
}

internal sealed class RegionArcStorm : AfflictionLook
{
    public override string Name => "region.arc-storm";

    const int Main = 33, Fork = 9, Thread = 9, Round = 17, Stones = 16;
    const float Held = 0.36f, Refork = 0.11f, Tick = 13f;

    /// A forked path in space: midpoints displaced across the line, the ends fixed.
    static void Path(Span<Vector3> p, Vector3 a, Vector3 b, float jitter, int seed)
    {
        int last = p.Length - 1;
        p[0] = a; p[last] = b;
        for (int step = last / 2, level = 0; step >= 1; step /= 2, level++)
            for (int i = step; i < last; i += step * 2)
                p[i] = (p[i - step] + p[i + step]) * 0.5f + Scatter(seed + i * 29 + level * 977) * (jitter / (1f + level * 1.15f));
    }

    /// One stroke with forks that die in the air, as a single thread of light.
    static void Stroke(FxBatch fx, Vector3 a, Vector3 b, float jitter, float radius, int forks, float forkLength, float floor, float alpha, uint color, int seed)
    {
        Span<Vector3> p = stackalloc Vector3[Main], q = stackalloc Vector3[Fork]; Span<Vector4> at = stackalloc Vector4[Main + Fork * forks];
        Path(p, a, b, jitter, seed); int n = 0; Vector3 way = Toward(a, b);
        for (int i = 0; i < Main; i++) { if (i < Main - 1) p[i].Y = Max(p[i].Y, floor); at[n++] = new(p[i], radius * Lerp(1f, 0.6f, i / (Main - 1f))); }
        for (int f = 0; f < forks; f++)
        {
            int s = seed + 41 + f * 97, root = Math.Clamp((int)((f + HashRange(s, 0.35f, 1.05f)) * Main / (forks + 0.6f)), 1, Main - 2);
            Vector3 tip = p[root] + Vector3.Normalize(way * 0.8f + Scatter(s + 1)) * (forkLength * HashRange(s + 2, 0.5f, 1.2f)); tip.Y = Max(tip.Y, floor);
            Path(q, p[root], tip, forkLength * 0.24f, s + 3);
            for (int i = 0; i < Fork; i++) { q[i].Y = Max(q[i].Y, floor); float r = radius * 0.55f * (1f - 0.85f * i / (Fork - 1f)); at[n++] = new(q[i], i == 0 ? -r : r); }
        }
        fx.Bolt(at[..n], alpha, color, seed);
    }

    /// A leap from one place on the ground to another, in a low bow. come 0..1: how far its front is.
    static void Bounce(FxBatch fx, Vector3 a, Vector3 b, float radius, float come, float alpha, uint color, int seed)
    {
        Span<Vector3> p = stackalloc Vector3[Main], q = stackalloc Vector3[Fork]; Span<Vector4> at = stackalloc Vector4[Main + Fork * 2]; int n = 0, upTo = Math.Clamp((int)(come * (Main - 1) + 0.5f), 1, Main - 1);
        float far = Vector3.Distance(a, b), high = far * HashRange(seed / 613, 0.24f, 0.36f), floor = Min(a.Y, b.Y) + 0.012f; Path(p, a, b, far * 0.15f, seed); Vector3 way = Toward(a, b);
        for (int i = 0; i <= upTo; i++) { float x = i / (Main - 1f); p[i].Y = Max(p[i].Y + high * 4f * x * (1f - x), Max(floor, Lerp(a.Y, b.Y, x) + 0.012f)); at[n++] = new(p[i], radius * Lerp(1f, 0.62f, x)); }
        for (int f = 0; f < 2; f++)
        {
            int s = seed + 41 + f * 97, root = (int)((0.3f + 0.35f * f + 0.15f * Hash01(s)) * Main); if (root >= upTo) continue;
            Vector3 tip = p[root] + Vector3.Normalize(way * 0.7f + Scatter(s + 1) + new Vector3(0f, -0.25f, 0f)) * (far * HashRange(s + 2, 0.16f, 0.34f)); tip.Y = Max(tip.Y, floor);
            Path(q, p[root], tip, far * 0.06f, s + 3);
            for (int i = 0; i < Fork; i++) { q[i].Y = Max(q[i].Y, floor); float r = radius * 0.55f * (1f - 0.85f * i / (Fork - 1f)); at[n++] = new(q[i], i == 0 ? -r : r); }
        }
        fx.Bolt(at[..n], alpha, color, seed);
    }

    private protected override void InWorld(FxBatch fx, AfflictionState s, WorldView w, BodyPose body, float a)
    {
        var m = (ElectrocutionEffect.Memory)s;
        float age = s.Age, k = body.Scale, since = age - m.StruckAt, power = Exp(-since / 0.16f) * m.Force, floor = body.Root.Y + 0.01f;
        int seed = m.StrokeSeed, tick = (int)(age * Tick);
        uint blue = Rgb(s, 112, 164, 255);
        Span<Vector4> rig = stackalloc Vector4[BodyPose.Capsules * 2]; body.Rig(rig);

        foreach (ref var g in m.Marks.AsSpan())
        {
            float old = age - g.Born, stay = 1.6f + 2.4f * g.Size, radius = 0.30f * k * Lerp(0.35f, 1f, g.Size); if (g.Size <= 0f || old < 0f || old > stay || !GroundRect(w, g.At, radius * 1.5f, 0.05f, s.Size, out var lo, out var hi)) continue;
            fx.World(FxWorld.Scorch, a * Saturate((stay - old) / 1.2f), lo, hi, (1.4f * Exp(-old / 0.8f) + 0.12f) * Lerp(0.45f, 1f, g.Size), radius, Rgb(s, 150, 196, 255), d3: new(g.At, Hash01(g.Seed) * 9f));
        }

        Vector3 earth = m.Marked > 0 ? m.Earth : body.Root + body.Left * (0.4f * k), lampA = body[Joint.Chest], lampB = lampA;
        if (since < Held && m.Struck > 0)
        {
            // the channel holds its shape and only re-forks twice, as a real stroke does
            int form = seed + (int)(since / Refork) * 613; bool left = Hash01(seed + 5) < 0.5f; float bright = a * (0.30f + 0.70f * power);
            Vector3 from = Facing(w, body[left ? Joint.HandL : Joint.HandR], 0.06f * k), to = earth + new Vector3(0f, 0.01f, 0f);
            Stroke(fx, from, to, 0.20f * k, 0.0125f * k, 4, 0.34f * k, floor, bright, blue, form); lampA = Vector3.Lerp(from, to, 0.5f);
            // across the body, and down it
            Vector3 p0 = Facing(w, body[left ? Joint.ShoulderR : Joint.ShoulderL], 0.11f * k);
            Stroke(fx, p0, Facing(w, body[left ? Joint.HandL : Joint.HandR], 0.07f * k), 0.14f * k, 0.0085f * k, 3, 0.20f * k, floor, bright, blue, form + 3001); lampB = Vector3.Lerp(p0, from, 0.5f);
            Stroke(fx, Facing(w, body[Joint.Head], 0.13f * k), Facing(w, body[left ? Joint.KneeR : Joint.KneeL], 0.09f * k), 0.12f * k, 0.0065f * k, 3, 0.18f * k, floor, bright * 0.9f, blue, form + 7001);
            // some strokes find a second way into the ground, off a foot
            if (Hash01(seed + 6) < 0.6f)
            {
                float ang = Hash01(seed + 7) * Tau; Vector3 far = body.Root + new Vector3(Cos(ang), 0f, Sin(ang)) * (HashRange(seed + 8, 0.8f, 1.9f) * k); if (w.GroundBy(far) is { } floor2) Stroke(fx, body[left ? Joint.KneeL : Joint.KneeR], far with { Y = floor2 + 0.01f }, 0.17f * k, 0.0075f * k, 3, 0.26f * k, floor, bright * 0.85f, blue, form + 9001);
            }
        }

        // what is left of the stroke leaps on over the ground, each time smaller
        foreach (ref var g in m.Leaps.AsSpan(0, m.Leapt))
        {
            float t = since - g.Start; if (t < 0f || t > 0.34f) continue;
            float gone = Max(0f, t - ElectrocutionEffect.Travel); Vector3 land = g.To;
            Bounce(fx, g.From, g.To, 0.0118f * k * g.Size, Saturate((t + 0.012f) / ElectrocutionEffect.Travel), a * (0.12f + 0.88f * Exp(-gone / 0.13f)) * Lerp(0.6f, 1f, g.Size), blue, g.Seed + (int)(gone / Refork) * 613);
            for (int i = 0; i < 12; i++)
            {
                float x = gone - 0.01f * Hash01(g.Seed + i * 3), life = HashRange(g.Seed + i * 5, 0.22f, 0.34f); if (x <= 0f || x > life || i >= 14f * g.Size) continue;
                Vector3 v = (Scatter(g.Seed + i * 53) * 1.1f + Toward(g.From, g.To) * 0.5f) * HashRange(g.Seed + i, 0.5f, 1.4f); v.Y = Abs(v.Y) + 0.5f;
                Vector3 At(float y) { Vector3 p = land + v * y + new Vector3(0f, -4.9f * y * y, 0f); p.Y = Max(p.Y, land.Y); return p; }
                fx.Spark(FxSpark.Mote, At(Max(0f, x - 0.03f)), At(x), 0.0015f * k, 0.005f * k, Rgb(s, 176, 208, 255, a * (1f - x / life)), 1.6f, g.Seed + i, glow: 2.5f);
            }
        }

        // between strokes the charge crawls over the skin in little threads, here for a moment and then there
        Span<Vector3> thread = stackalloc Vector3[Thread]; Span<Vector4> pts = stackalloc Vector4[Round];
        float restless = 0.44f + 0.30f * Exp(-since / 0.35f);
        for (int i = 0; i < 11; i++)
        {
            int cs = s.Seed + tick * 131 + i * 7; if (Hash01(cs + 99) > restless) continue;
            Vector3 p0 = OnBody(rig, cs, 1.12f, out _);
            if (Vector3.Dot(p0 - body[Joint.Chest], Toward(body[Joint.Chest], w.Eye)) < -0.05f) p0 = Vector3.Lerp(p0, Facing(w, body[Joint.Chest], 0.17f * k), 0.5f);
            Path(thread, p0, p0 + Scatter(cs + 3) * (0.22f * k), 0.065f * k, cs + 11);
            for (int j = 0; j < Thread; j++) pts[j] = new(thread[j], 0.0040f * k * Lerp(1f, 0.3f, j / (Thread - 1f)));
            fx.Bolt(pts[..Thread], a * 0.9f, blue, cs);
        }
        // and snaps round a limb, partly behind it
        for (int i = 0; i < 5; i++)
        {
            int cs = s.Seed + 5003 + tick / 2 * 157 + i * 11; if (Hash01(cs + 99) > restless * 0.8f) continue;
            int c = Limb(cs); Vector4 A = rig[c * 2], B = rig[c * 2 + 1]; Vector3 p0 = new(A.X, A.Y, A.Z), p1 = new(B.X, B.Y, B.Z), axis = Toward(p0, p1), e1 = Vector3.Normalize(Vector3.Cross(axis, Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)), e2 = Vector3.Cross(axis, e1);
            float h0 = HashRange(cs + 1, -0.05f, 0.5f), h1 = h0 + HashRange(cs + 2, 0.3f, 0.7f), t0 = Hash01(cs + 3) * Tau, round = HashRange(cs + 5, 2.4f, 5.5f) * (Hash01(cs + 6) < 0.5f ? -1f : 1f), wide = HashRange(cs + 7, 0.0030f, 0.0052f) * k;
            for (int j = 0; j < Round; j++)
            {
                float x = j / (Round - 1f), h = Lerp(h0, h1, x) + 0.16f * (Hash01(cs + 20 + j) - 0.5f), t = t0 + round * x + 0.7f * (Hash01(cs + 50 + j) - 0.5f), r = Lerp(A.W, B.W, Saturate(h)) * HashRange(cs + 80 + j, 1.02f, 1.32f);
                pts[j] = new(Vector3.Lerp(p0, p1, h) + (e1 * Cos(t) + e2 * Sin(t)) * r, wide * Lerp(1f, 0.35f, x));
            }
            fx.Bolt(pts, a * 0.9f * (1f - 0.55f * (age * Tick * 0.5f - Floor(age * Tick * 0.5f))), blue, cs);
        }
        // now and then it jumps to the floor by itself
        int hop = (int)(age * 7f), hs = s.Seed + 9011 + hop * 211;
        if (since > Held && Hash01(hs) < 0.34f)
        {
            Vector3 from = body[(Joint)((int)Joint.HandL + (int)(Hash01(hs + 1) * 6f) % 6)]; float ang = Hash01(hs + 2) * Tau; Vector3 to = new Vector3(from.X, 0f, from.Z) + new Vector3(Cos(ang), 0f, Sin(ang)) * (HashRange(hs + 3, 0.15f, 0.7f) * k); to.Y = body.Root.Y; if (w.GroundBy(to) is { } floor3) Stroke(fx, from, to with { Y = floor3 + 0.01f }, 0.12f * k, 0.0050f * k, 2, 0.18f * k, floor, a * 0.85f, blue, hs);
        }

        // thrown sparks: they bounce off the floor once. Fewer fly off the body
        for (int i = 0; i < 42; i++)
        {
            bool low = i < 28; float t = since - 0.012f * Hash01(seed + i * 3), life = HashRange(seed + i * 5, 0.45f, 0.95f); if (t < 0f || t > life || m.Struck == 0) continue;
            Vector3 v = Scatter(seed + i * 53) * HashRange(seed + i, 0.7f, 2.4f), at = low ? earth : lampB; v.Y = low ? Abs(v.Y) * 1.3f + 0.5f : v.Y * 0.6f + 0.5f;
            Vector3 At(float x)
            {
                Vector3 p = at + v * x + new Vector3(0f, -4.9f * x * x, 0f);
                if (p.Y < body.Root.Y) p.Y = body.Root.Y + (body.Root.Y - p.Y) * 0.35f;
                return p;
            }
            fx.Spark(FxSpark.Mote, At(Max(0f, t - 0.035f)), At(t), 0.002f * k, 0.007f * k, Rgb(s, 176, 208, 255, a * (1f - t / life)), 1.8f, seed + i, glow: 2.5f);
        }

        // stones, held off the floor by the charge: they tremble, and every stroke jerks them
        for (int i = 0; i < Stones; i++)
        {
            float life = HashRange(s.Seed + 900 + i * 17, 3.0f, 5.5f), u = Life(s, 80 + i, life, out int ss); if (age < u * life + 0.2f) continue;
            float turn = Hash01(ss + 1) * Tau, far = 2.3f * k * Sqrt(HashRange(ss + 2, 0.04f, 1f)), high = HashRange(ss + 3, 0.08f, 0.60f) * k; Vector3 p = body.Root + new Vector3(Cos(turn) * far, 0f, Sin(turn) * far); if (w.GroundBy(p) is not { } ground) continue; float drop = Max(0f, u - 0.86f) * life;
            float up = Max(0f, high * Smooth(Saturate(u / 0.30f)) * (1f - Smooth(Saturate(s.Leave * 1.6f))) - 4.9f * drop * drop); if (up <= 0.001f) continue;
            float jerk = Min(1f, up * 5f) * (0.004f + 0.05f * Smooth(Saturate(since / 0.05f)) * Exp(-since / 0.22f)) * k;
            p.Y = ground + up; p += new Vector3(Sin(age * 47f + i), 0.8f + Sin(age * 53f + i * 2.1f), Sin(age * 43f + i * 1.3f)) * jerk;
            float size = HashRange(ss + 4, 0.010f, 0.030f) * k; fx.Spark(FxSpark.Chip, p, p + new Vector3(0f, 0.001f, 0f), size, size, Raw(84, 80, 78, a * Smooth(Saturate(up * 14f))), 1f, ss, minPx: 0.8f);
        }

        // the light it throws
        if (w.TrySphereRect(body[Joint.Pelvis], 2.6f * k, s.Size, out var llo, out var lhi))
        {
            float bright = since < Held ? 0.16f + 0.95f * power : 0.06f + 0.07f * Hash01(s.Seed + tick);
            fx.World(FxWorld.Light, a, llo, lhi, 1.25f, color: Rgb(s, 130, 175, 255), d3: new(lampA + Toward(lampA, w.Eye) * (0.15f * k), bright), d4: new(lampB + Toward(lampB, w.Eye) * (0.2f * k), bright * 0.7f), d5: new(earth + new Vector3(0f, 0.12f, 0f), bright * 0.9f));
        }
        OnGlass(fx, s, a);
    }

    /// One of the body's capsules that is long enough to go round (BodyPose.Rig): trunk, arms, legs.
    static int Limb(int seed) { ReadOnlySpan<int> of = [2, 3, 3, 5, 6, 8, 9, 11, 12, 14, 15]; return of[Math.Min(of.Length - 1, (int)(Hash01(seed) * of.Length))]; }

    /// The glass: with each stroke a bolt across a corner; between them, short bolts that crackle along the edges.
    private protected override void OnGlass(FxBatch fx, AfflictionState s, float a)
    {
        var m = (ElectrocutionEffect.Memory)s; if (m.Struck == 0) return;
        float px = s.Px, since = s.Age - m.StruckAt, power = Exp(-since / 0.18f); Vector2 size = s.Size; int seed = m.StrokeSeed;
        uint blue = Rgb(s, 112, 164, 255);
        for (int i = 0; i < 6; i++)
        {
            float u = Life(s, i, 0.35f + 0.35f * Hash01(i * 31), out int k); if (Hash01(k + 9) < 0.25f) continue;
            float along = Hash01(k + 1), run = HashRange(k + 2, 0.04f, 0.10f) * (Hash01(k + 6) < 0.5f ? -1f : 1f); int form = k + (int)(u * 4f) * 101;     // each jumps to a new shape a few times
            Vector2 p0 = OnEdge(size, along, 0f), p1 = OnEdge(size, along + run, HashRange(k + 3, 0f, 40f) * px);
            // from the border to the border, bowed into the picture
            Streak(fx, p0, p1, (size * 0.5f - p0) * HashRange(k + 4, 0.03f, 0.14f), HashRange(k + 5, 0.9f, 1.6f) * px, 2, a * (1f - u * u) * 0.9f, blue, form);
        }
        if (since < 0.32f)
        {
            int cs = seed + 7907, corner = (int)(Hash01(cs) * 4f) & 3;
            Vector2 c = new((corner & 1) * size.X, (corner >> 1) * size.Y);
            Vector2 p0 = new(c.X == 0f ? size.X * HashRange(cs + 1, 0.16f, 0.32f) : size.X * (1f - HashRange(cs + 1, 0.16f, 0.32f)), c.Y);
            Vector2 p1 = new(c.X, c.Y == 0f ? size.Y * HashRange(cs + 2, 0.28f, 0.52f) : size.Y * (1f - HashRange(cs + 2, 0.28f, 0.52f)));
            Streak(fx, p0, p1, (size * 0.5f - c) * 0.10f, 2.6f * px, 4, a * (0.25f + 0.75f * power), blue, cs + (int)(since / Refork) * 101);
        }
    }

    /// A stroke on the glass from a to b, pushed out by bow at its middle, with forks.
    static void Streak(FxBatch fx, Vector2 a, Vector2 b, Vector2 bow, float half, int forks, float alpha, uint color, int seed)
    {
        Span<Vector3> p = stackalloc Vector3[Main], q = stackalloc Vector3[Fork]; Span<Vector4> at = stackalloc Vector4[Main + Fork * forks]; int n = 0; float len = Vector2.Distance(a, b);
        Path(p, new(a, 0f), new(b, 0f), len * 0.17f, seed);
        for (int i = 0; i < Main; i++) { float x = i / (Main - 1f); p[i] += new Vector3(bow * (4f * x * (1f - x)), 0f); at[n++] = new(p[i].X, p[i].Y, 0f, half * Lerp(1f, 0.55f, x)); }
        for (int f = 0; f < forks; f++)
        {
            int s = seed + 41 + f * 97, root = Math.Clamp((int)((f + HashRange(s, 0.35f, 1.05f)) * Main / (forks + 0.6f)), 1, Main - 2);
            Vector2 way = Vector2.Normalize(Vector2.Normalize(b - a) * 0.7f + Dir(Hash01(s + 1) * Tau) + Vector2.Normalize(bow + new Vector2(1e-3f)) * 0.4f); Path(q, p[root], p[root] + new Vector3(way * (len * HashRange(s + 2, 0.14f, 0.36f)), 0f), len * 0.06f, s + 3);
            for (int i = 0; i < Fork; i++) { float r = half * 0.55f * (1f - 0.8f * i / (Fork - 1f)); at[n++] = new(q[i].X, q[i].Y, 0f, i == 0 ? -r : r); }
        }
        fx.BoltGlass(at[..n], alpha, color, seed);
    }

    /// A point inset px inside the screen's border, by position around it (0..1, clockwise from the top left).
    static Vector2 OnEdge(Vector2 size, float along, float inset)
    {
        float w = size.X, h = size.Y, d = (along - Floor(along)) * 2f * (w + h);
        if (d < w) return new(d, inset);
        if (d < w + h) return new(w - inset, d - w);
        if (d < 2f * w + h) return new(2f * w + h - d, h - inset);
        return new(inset, 2f * (w + h) - d);
    }
}
