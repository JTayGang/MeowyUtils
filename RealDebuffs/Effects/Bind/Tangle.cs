namespace RealDebuffs.Effects.Framework.Materials;

/// Bind's ropes over the screen. Each is flung in from an edge, lies slack, and is hauled taut. Some run straight across; some go once round a rope that is there already and
/// leave another way, and drag it aside when they are pulled; and a pair or two are wound about each other: the second corkscrews loosely round the first as it flies, and the
/// haul draws the turns tight. They are simulated flat, as strands of points; how far over or under the others each lies is worked out afterwards, for the mesh to be drawn with.
internal sealed class Tangle
{
    public const int Most = 9, Samples = 112;
    const int Nodes = 48, Wrap = 32;
    static float Square(float x) => x * x;
    /// Fractions of the short side. Yalms do not come into it.
    const float Thick = 0.0215f, Thin = 0.0165f;
    /// Diameters: how far off the second of a pair winds while it is loose, and how long one of its turns is.
    const float LooseCoil = 2.5f, CoilPitch = 8.5f;

    internal enum Way : byte { Plain, Hitched, Wound }

    internal sealed class Cord
    {
        internal Way Way;
        internal int Host = -1, HostNode, Node;
        internal readonly Vector2[] X = new Vector2[Nodes], Was = new Vector2[Nodes];
        internal Vector2 A, W, C;                      // from, by way of (hitched), to
        internal float L1, L2, Flight, Hold, Haul, Bow, Side, TautBy, Loose1, Loose2, Fell = -1f;
        internal bool Flying = true;
        public readonly StrandPath Path = new(Samples);
        public readonly float[] Lift = new float[Samples], Open = new float[Samples];
        public float Delay, Diameter, Agitation;
        public bool Landed, Taut, LandedNow, TautNow;
        public int Seed;
        internal float Length => L1 + L2;
        internal float TautAt => Delay + Flight + Hold + Haul;
    }

    readonly Cord[] _cords = new Cord[Most];
    readonly float[] _shift = new float[Samples];
    readonly (int A, int B, float At, float Bt, float Sin)[] _cross = new (int, int, float, float, float)[64];
    int _crossings;
    public int Count { get; private set; }
    public Cord this[int i] => _cords[i];
    /// For the tests: how many crossings there were in the last frame.
    internal int Crossings => _crossings;

    public Tangle() { for (int i = 0; i < Most; i++) _cords[i] = new(); }

    // ---- the layout ----

    // the ends and, for a hitched one, where on its host it goes round. Places are fractions of the screen. Drawn up anew for every cast
    struct Course { public Way Way; public int Host; public float U; public Vector2 A, C; public bool Thick, Hosts; }
    readonly Course[] _plan = new Course[Most];
    readonly int[] _parts = new int[4];

    /// How many ropes, of which kinds, and where: every one is picked by lot from a handful that would do, the likelier the more it crosses and the emptier the part of the
    /// screen it runs through. The middle, where the character is, is left clear.
    void Draw(int seed, Vector2 size)
    {
        int drawn = 0; float brief = Min(size.X, size.Y);
        float R() => Hash01(unchecked(seed * 31 + ++drawn * 7919));
        Count = 7 + Math.Min((int)(R() * 3f), 2);
        int wound = R() < 0.28f ? 2 : 1, plain = Math.Clamp(3 + (int)(R() * 3f), 3, Count - wound - 2);
        var parts = _parts; Array.Clear(parts);
        Vector2 Edge()
        {
            float at = R() * 2f * (size.X + size.Y), along;
            if (at < 2f * size.X) { along = at % size.X / size.X; return new(Lerp(0.04f, 0.96f, along), at < size.X ? 0f : 1f); }
            at -= 2f * size.X; along = at % size.Y / size.Y; return new(at < size.Y ? 0f : 1f, Lerp(0.04f, 0.96f, along));
        }
        static bool SameEdge(Vector2 a, Vector2 b) => a.X == b.X && (a.X == 0f || a.X == 1f) || a.Y == b.Y && (a.Y == 0f || a.Y == 1f);
        // how near a line comes to the middle, 1 at the edges
        static float Clear(Vector2 a, Vector2 b)
        {
            a = a * 2f - Vector2.One; b = b * 2f - Vector2.One; Vector2 d = b - a; float l = d.LengthSquared();
            return (a + d * (l > 1e-6f ? Saturate(-Vector2.Dot(a, d) / l) : 0f)).Length();
        }
        static float Turned(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d) => Turned(b - a, c - a) * Turned(b - a, d - a) < 0f && Turned(d - c, a - c) * Turned(d - c, b - c) < 0f;
        static int Part(Vector2 p) => (p.X < 0.5f ? 0 : 1) + (p.Y < 0.5f ? 0 : 2);
        // what is there already: crossed so many times, or lain along
        int Meets(int n, Vector2 a, Vector2 b, int but, out bool along)
        {
            int m = 0; along = false;
            for (int i = 0; i < n; i++)
            {
                ref var q = ref _plan[i]; if (q.Way == Way.Wound) continue;
                Vector2 w = q.Way == Way.Hitched ? Vector2.Lerp(_plan[q.Host].A, _plan[q.Host].C, q.U) : q.C;
                for (int leg = 0; leg < (q.Way == Way.Hitched ? 2 : 1); leg++)
                {
                    Vector2 c = leg == 0 ? q.A : w, d = leg == 0 ? w : q.C;
                    if (i != but && Cross(a, b, c, d)) m++;
                    Vector2 u = Vector2.Normalize((b - a) * size), v = Vector2.Normalize((d - c) * size);
                    if (i != but && Abs(Turned(u, v)) < 0.24f && Abs(Turned(u, ((c + d) * 0.5f - (a + b) * 0.5f) * size)) < 0.09f * brief) along = true;
                }
            }
            return m;
        }
        void Took(Vector2 a, Vector2 b) { parts[Part(Vector2.Lerp(a, b, 0.3f))]++; parts[Part(Vector2.Lerp(a, b, 0.7f))]++; }

        float bold = R() < 0.4f ? 0.40f : 0.50f;       // now and then one comes a little farther in
        for (int i = 0; i < Count; i++)
        {
            Way way = i < plain ? Way.Plain : i < plain + wound ? Way.Wound : Way.Hitched;
            var best = new Course { Host = -1 }; float most = -1e9f; int found = 0;
            if (way == Way.Wound)
            {
                // round one that is long enough, and has none yet
                for (int h = 0; h < plain; h++)
                {
                    bool taken = false; for (int q = plain; q < i; q++) taken |= _plan[q].Host == h;
                    float score = Min(Vector2.Distance(_plan[h].A * size, _plan[h].C * size) / brief, 1.1f) + 0.7f * R();
                    if (!taken && score > most) { most = score; best = new Course { Way = Way.Wound, Host = h, Thick = true }; }
                }
                _plan[best.Host].Hosts = true; _plan[i] = best; continue;
            }
            for (int go = 0; go < 400 && found < 7; go++)
            {
                float ease = Max(0f, go - 160f) / 240f;       // the longer it takes, the less is asked
                var c = new Course { Way = way, Host = -1, A = Edge(), C = Edge(), Thick = i < 2 || R() < 0.45f }; float score = 1.1f * R();
                if (way == Way.Plain)
                {
                    float far = Vector2.Distance(c.A * size, c.C * size) / brief, clear = Clear(c.A, c.C);
                    if (SameEdge(c.A, c.C) || far < (i < 2 ? 0.75f : 0.42f) * (1f - 0.4f * ease) || clear < (i == 2 ? bold : 0.52f) * (1f - 0.35f * ease)) continue;
                    if (clear > 1.22f) continue;       // and does not merely cut off a corner
                    int m = Meets(i, c.A, c.C, -1, out bool along); if (along && ease < 0.8f) continue;
                    score += 0.55f * Math.Min(m, 2) - 0.70f * (parts[Part(Vector2.Lerp(c.A, c.C, 0.3f))] + parts[Part(Vector2.Lerp(c.A, c.C, 0.7f))]);
                }
                else
                {
                    c.Host = Math.Min((int)(R() * plain), plain - 1); c.U = Lerp(0.22f, 0.78f, R());
                    Vector2 a = _plan[c.Host].A, d = _plan[c.Host].C, w = Vector2.Lerp(a, d, c.U); bool near = false;
                    for (int q = plain; q < i; q++) near |= _plan[q].Way == Way.Hitched && _plan[q].Host == c.Host && Abs(_plan[q].U - c.U) < 0.20f;
                    if (near || Turned((d - a) * size, (c.A - w) * size) * Turned((d - a) * size, (c.C - w) * size) >= 0f) continue;       // it comes from the one side and leaves on the other
                    Vector2 l1 = (w - c.A) * size, l2 = (c.C - w) * size, line = Vector2.Normalize((d - a) * size); float n1 = l1.Length() / brief, n2 = l2.Length() / brief;
                    if (Min(n1, n2) < 0.16f || n1 + n2 < 0.55f || Min(Clear(c.A, w), Clear(w, c.C)) < 0.44f * (1f - 0.4f * ease)) continue;
                    l1 = Vector2.Normalize(l1); l2 = Vector2.Normalize(l2); float turn = Acos(Math.Clamp(Vector2.Dot(l1, l2), -1f, 1f));
                    if (Min(Abs(Turned(l1, line)), Abs(Turned(l2, line))) < 0.30f || turn > 1.75f || turn < 0.20f * (1f - ease)) continue;
                    int m = Meets(i, c.A, w, c.Host, out bool along1) + Meets(i, w, c.C, c.Host, out bool along2); if ((along1 || along2) && ease < 0.8f) continue;
                    score += 0.50f * Math.Min(m, 2) + 0.45f * Min(turn, 1.2f) - 0.70f * (parts[Part((c.A + w) * 0.5f)] + parts[Part((c.C + w) * 0.5f)]);
                }
                found++; if (score > most) { most = score; best = c; }
            }
            if (found == 0) { Count = i; break; }       // no room for it: then there are fewer
            _plan[i] = best;
            if (way == Way.Plain) Took(best.A, best.C);
            else { _plan[best.Host].Hosts = true; Vector2 w = Vector2.Lerp(_plan[best.Host].A, _plan[best.Host].C, best.U); Took(best.A, w); Took(w, best.C); }
        }
    }

    /// 1 or more when every quarter of the screen has its share of rope, and there are ropes enough.
    float Even(Vector2 size)
    {
        Span<float> share = stackalloc float[4]; share.Clear(); float all = 0f; Span<float> q = share;
        for (int i = 0; i < Count; i++)
        {
            ref var c = ref _plan[i]; Vector2 a = c.A, b = c.C;
            if (c.Way == Way.Wound) { a = _plan[c.Host].A; b = _plan[c.Host].C; }
            Vector2 w = c.Way == Way.Hitched ? Vector2.Lerp(_plan[c.Host].A, _plan[c.Host].C, c.U) : (a + b) * 0.5f;
            for (int leg = 0; leg < 2; leg++)
            {
                Vector2 from = leg == 0 ? a : w, to = leg == 0 ? w : b; float l = Vector2.Distance(from * size, to * size) / 16f; all += l * 16f;
                for (int k = 0; k < 16; k++) { Vector2 p = Vector2.Lerp(from, to, (k + 0.5f) / 16f); q[(p.X < 0.5f ? 0 : 1) + (p.Y < 0.5f ? 0 : 2)] += l; }
            }
        }
        float least = Min(Min(q[0], q[1]), Min(q[2], q[3])) / Max(all, 1f);
        return Min(least / 0.08f, Count / 7f);
    }

    public void Begin(int seed, Vector2 size, float age)
    {
        float brief = Min(size.X, size.Y), px = PixelScale(size);
        // drawn again when it falls out lopsided or thin; and the best of them if none is good
        int best = 0; float good = -1f;
        for (int go = 0; go < 8 && good < 1f; go++) { Draw(seed + go * 6151, size); float q = Even(size); if (q > good) { good = q; best = go; } }
        if (good < 1f) Draw(seed + best * 6151, size);
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i]; var p = _plan[i]; int s = unchecked(seed + i * 977 + 17);
            float H(int k, float lo, float hi) => HashRange(s + k, lo, hi);
            c.Seed = s; c.Way = p.Way; c.Host = p.Host; c.Fell = -1f; c.Flying = true; c.Landed = c.Taut = c.LandedNow = c.TautNow = false; c.Agitation = 0f; c.Path.Count = 0;
            c.Diameter = brief * (p.Thick ? Thick : Thin) * H(1, 0.90f, 1.12f);
            Vector2 Place(Vector2 q)
            {
                // set some way beyond its edge
                bool level = q.Y is 0f or 1f;
                Vector2 at = q * size, off = level ? new(0f, q.Y < 0.5f ? -1f : 1f) : new(q.X < 0.5f ? -1f : 1f, 0f);
                return at + off * brief * 0.07f;
            }
            if (p.Way == Way.Wound)
            {
                var h = _cords[p.Host];
                c.A = h.C; c.C = h.A; c.W = default; c.L1 = h.L1; c.L2 = 0f; c.Node = 0; c.Diameter = h.Diameter * H(2, 0.94f, 1f);
                c.Delay = h.Delay + H(3, 0.14f, 0.24f); c.Flight = h.Flight * H(4, 1.10f, 1.25f); c.Hold = Max(0.15f, h.TautAt - h.Haul - c.Delay - c.Flight); c.Haul = h.Haul * 1.12f;
                c.TautBy = 1f; continue;
            }
            c.A = Place(p.A); c.C = Place(p.C);
            float speed = H(8, 2500f, 3300f) * px;
            if (p.Way == Way.Hitched)
            {
                var h = _cords[p.Host]; float u = p.U;
                c.HostNode = Math.Clamp((int)Round(u * (Nodes - 1)), 6, Nodes - 7);
                c.W = Vector2.Lerp(h.A, h.C, c.HostNode / (Nodes - 1f));
                c.L1 = Vector2.Distance(c.A, c.W); c.L2 = Vector2.Distance(c.W, c.C);
                c.Node = Math.Clamp((int)Round(c.L1 / c.Length * (Nodes - 1)), 6, Nodes - 7);
                c.Flight = Math.Clamp(c.Length / speed, 0.45f, 0.95f);
                c.Delay = Max(h.Delay + h.Flight * 0.75f, 0.05f) + H(9, 0f, 0.12f);
                c.TautBy = H(10, 0.972f, 0.984f);
            }
            else
            {
                c.L1 = Vector2.Distance(c.A, c.C); c.L2 = 0f; c.W = c.C; c.Node = Nodes - 1;
                c.Flight = Math.Clamp(c.L1 / speed, 0.38f, 0.75f);
                c.Delay = i < 2 ? H(9, 0f, 0.10f) : H(9, 0.08f, 0.50f);
                c.TautBy = H(10, 1.0012f, 1.0030f);
            }
            c.Hold = H(11, 0.35f, 0.70f) + (p.Hosts ? 0.35f : 0f); c.Haul = H(12, 0.34f, 0.52f);
            c.Bow = H(13, 0.060f, 0.105f);
            Vector2 way = c.C - c.A; c.Side = StrandGuide.DownhillSide(Vector2.Normalize(way), Hash01(s + 14) < 0.5f ? 1f : -1f);
        }
        // begun in the middle of it, when the window has changed: it is all in place already
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i];
            if (age <= c.TautAt || c.Way == Way.Wound) { if (age > c.TautAt) { c.Flying = false; c.Landed = c.Taut = true; } continue; }
            for (int k = 0; k < Nodes; k++) c.X[k] = c.Was[k] = Line(c, k / (Nodes - 1f) * c.Length);
            c.Flying = false; c.Landed = c.Taut = true; c.Loose1 = c.L1; c.Loose2 = c.L2;
        }
    }

    static Vector2 Line(Cord c, float s) => c.Way == Way.Hitched && s > c.L1 ? Vector2.Lerp(c.W, c.C, Saturate((s - c.L1) / c.L2)) : Vector2.Lerp(c.A, c.Way == Way.Hitched ? c.W : c.C, Saturate(s / c.L1));

    // ---- how they move ----

    /// left: seconds since the debuff ended, or below 0.
    public void Step(float age, float dt, float px, float left)
    {
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i]; float t = age - c.Delay;
            c.LandedNow = c.TautNow = false;
            c.Agitation *= Exp(-dt / 0.8f);
            if (t < 0f) continue;
            if (!c.Landed && t >= c.Flight) { c.Landed = c.LandedNow = true; c.Agitation = 0.6f; }
            if (!c.Taut && t >= c.Flight + c.Hold + c.Haul) { c.Taut = c.TautNow = true; c.Agitation = 1f; }
            if (left >= 0f && c.Fell < 0f && left > 0.30f * Hash01(c.Seed + 77)) c.Fell = age;
            if (c.Way != Way.Wound && !c.Landed) Fly(c, t);
            else if (c.Way != Way.Wound && c.Flying)
            {
                // it has been a drawn curve until now; from here on it is a strand, as long as it came out
                c.Flying = false; Fly(c, c.Flight);
                c.Loose1 = c.Loose2 = 0f;
                for (int k = 1; k < Nodes; k++) { float l = Vector2.Distance(c.X[k], c.X[k - 1]); if (k <= c.Node) c.Loose1 += l; else c.Loose2 += l; }
                Array.Copy(c.X, c.Was, Nodes);
            }
            if (c.TautNow && c.Way != Way.Wound && dt > 0f)
            {
                // plucked
                Vector2 n = Vector2.Normalize(c.C - c.A); n = new(-n.Y, n.X); float kick = HashRange(c.Seed + 15, 380f, 620f) * px * c.Side * Min(dt, 1f / 60f);
                for (int k = 1; k < Nodes - 1; k++) { float v = k / (Nodes - 1f); c.Was[k] += n * (kick * (Sin(PI * v) + 0.4f * Sin(2f * PI * v))); }
            }
        }
        int steps = Math.Clamp((int)Ceiling(dt * 70f), 1, 4); float h = Min(dt, 0.06f) / steps;
        if (h > 1e-5f) for (int s = 0; s < steps; s++) Solve(age, h, px);
        Trace(age, px);
    }

    /// In flight: along its line as far as it has got, bowed and rippling behind the loose end.
    static void Fly(Cord c, float t)
    {
        float head = StrandRig.Travel(Saturate(t / c.Flight)) * c.Length, w1 = HashRange(c.Seed + 21, 1.4f, 2.3f), w2 = HashRange(c.Seed + 22, 3.1f, 4.4f), p = Hash01(c.Seed + 23) * Tau;
        for (int k = 0; k < Nodes; k++)
        {
            float v = k / (Nodes - 1f), s = v * head;
            Vector2 at = Line(c, s), way = c.Way == Way.Hitched ? Vector2.Normalize(Vector2.Lerp(c.W - c.A, c.C - c.W, Smooth(Saturate((s - c.L1) / (0.3f * c.Length) + 0.5f)))) : Vector2.Normalize(c.C - c.A);
            Vector2 n = new Vector2(-way.Y, way.X) * c.Side;
            float bell = Sin(PI * v), fall = Min(t * 1.4f, 1f);
            // where it goes round another it is held near that one
            float tied = c.Way == Way.Hitched && head > c.L1 ? 1f - Exp(-Square((s - c.L1) / (0.13f * c.Length))) : 1f;
            at += n * (head * tied * (c.Bow * bell * (0.45f + 0.55f * fall) + 0.020f * Sin(v * Tau * w1 + p - t * 9f) * bell + 0.009f * Sin(v * Tau * w2 + p * 2f + t * 13f) * bell));
            c.Was[k] = c.X[k]; c.X[k] = at;
        }
    }

    void Solve(float age, float h, float px)
    {
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i];
            if (c.Flying || c.Way == Way.Wound) continue;
            float haul = Tight(c, age), free = c.Fell >= 0f ? 1f : 0f, drag = Exp(-h * Lerp(2.4f, c.Taut ? 3.4f : 14f, haul) * (1f - 0.8f * free));
            float g = 2600f * px * Lerp(1f, 0.20f, haul) * (1f + free * 1.2f);
            Vector2 way = Vector2.Normalize(c.C - c.A), n = new(-way.Y, way.X);
            float w = 150f * px * (Sin(age * 0.83f + c.Seed % 17) + 0.6f * Sin(age * 1.9f + c.Seed % 11));       // a draught, never quite still
            for (int k = 0; k < Nodes; k++)
            {
                float v = k / (Nodes - 1f);
                Vector2 step = (c.X[k] - c.Was[k]) * drag; float l = step.Length(), most = 9000f * px * h; if (l > most) step *= most / l;
                c.Was[k] = c.X[k];
                c.X[k] += step + (new Vector2(0f, g) + n * (w * Sin(PI * v + 0.7f * Sin(age * 0.5f + c.Seed % 7)))) * (h * h);
            }
        }
        for (int round = 0; round < 26; round++)
        {
            for (int i = 0; i < Count; i++)
            {
                var c = _cords[i];
                if (c.Flying || c.Way == Way.Wound) continue;
                float e = Tight(c, age), loose = c.Fell >= 0f ? 1.02f : 1f;
                float r1 = Lerp(c.Loose1, c.L1 * c.TautBy, e) * loose / c.Node, r2 = c.Node < Nodes - 1 ? Lerp(c.Loose2, c.L2 * c.TautBy, e) * loose / (Nodes - 1 - c.Node) : r1;
                bool first = Hash01(c.Seed + 78) < 0.5f; float gone = c.Fell >= 0f ? age - c.Fell : -1f;
                bool a = gone < (first ? 0f : 0.22f), b = gone < (first ? 0.22f : 0f);
                Pin();
                for (int q = 1; q < Nodes; q++)
                {
                    int k = (round & 1) == 0 ? q : Nodes - q; float rest = k <= c.Node ? r1 : r2;
                    Vector2 d = c.X[k] - c.X[k - 1]; float l = d.Length();
                    if (l < 1e-4f || l < rest && l > rest * 0.6f) continue;       // rope pushes hardly at all
                    d *= (l - rest) / l * 0.5f;
                    c.X[k - 1] += d; c.X[k] -= d;
                }
                // and bends in no small circle
                if ((round & 3) == 0)
                    for (int k = 2; k < Nodes - 2; k++) if (Math.Abs(k - c.Node) > 2) c.X[k] += ((c.X[k - 2] + c.X[k + 2]) * 0.5f - c.X[k]) * 0.12f;
                Pin();
                void Pin() { if (a) c.X[0] = c.A; if (b) c.X[Nodes - 1] = c.C; }
            }
            for (int i = 0; i < Count; i++)
            {
                var c = _cords[i];
                if (c.Way != Way.Hitched || c.Flying || c.Fell >= 0f && age > c.Fell + 0.12f) continue;
                var host = _cords[c.Host]; if (host.Flying || host.Fell >= 0f) continue;
                Vector2 mid = (c.X[c.Node] + host.X[c.HostNode]) * 0.5f;
                c.X[c.Node] = Vector2.Lerp(c.X[c.Node], mid, 0.8f); host.X[c.HostNode] = Vector2.Lerp(host.X[c.HostNode], mid, 0.8f);
            }
        }
    }

    /// How far it has been hauled in, 0..1.
    static float Tight(Cord c, float age)
    {
        float x = Saturate((age - c.Delay - c.Flight - c.Hold) / c.Haul);
        if (c.Taut) x = 1f;
        return c.Fell >= 0f ? 1f - Smooth(Saturate((age - c.Fell) / 0.4f)) : x * x;
    }

    // ---- the lines that are drawn ----

    static Vector2 At(Cord c, float x)
    {
        x = Math.Clamp(x, 0f, Nodes - 1.001f); int k = (int)x; float f = x - k, f2 = f * f, f3 = f2 * f;
        Vector2 a = c.X[Math.Max(k - 1, 0)], b = c.X[k], d = c.X[k + 1], e = c.X[Math.Min(k + 2, Nodes - 1)];
        return 0.5f * (2f * b + (d - a) * f + (2f * a - 5f * b + 4f * d - e) * f2 + (3f * b - a - 3f * d + e) * f3);
    }

    void Trace(float age, float px)
    {
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i];
            if (age < c.Delay) { c.Path.Count = 0; continue; }
            Array.Clear(c.Lift); Array.Fill(c.Open, 1f);
            if (c.Way == Way.Wound) Wind(c, age); else if (c.Way == Way.Hitched) Hitch(c, age); else Plain(c, age);
            c.Path.BuildArc();
        }
        Weave(age);
    }

    /// The two of a pair, wound: how far off the middle line, and which way round, at x (0..1 along the first).
    void Coil(Cord wound, float age, float x, out float off, out float angle, out float fan)
    {
        var h = _cords[wound.Host]; float e = Tight(wound, age), t = age - wound.Delay, d = wound.Diameter;
        float turns = Max(3f, Round(h.L1 / (CoilPitch * d)));
        // no two turns alike, and closer together where they were flung thickest
        angle = Tau * (turns * (x + 0.035f * Sin(Tau * x * 1.3f + wound.Seed % 9) * 1f) + Hash01(wound.Seed + 31)) + (1f - e) * 0.9f * Sin(t * 5f + x * 9f);
        float loose = LooseCoil * d * (0.75f + 0.45f * Sin(x * 11f + wound.Seed % 13) * Sin(x * 5f + 1f)) * (1f + 0.35f * Exp(-Max(t, 0f) * 2f));
        off = Lerp(loose, 0.5f * d, Pow(e, 0.7f));
        float end = Saturate((0.13f - Min(x, 1f - x)) / 0.13f);
        fan = d * 7f * end * end * e;
    }

    Vector2 Across(Cord h, float x) { Vector2 d = At(h, x + 0.7f) - At(h, x - 0.7f); float l = d.Length(); return l > 1e-4f ? new Vector2(-d.Y, d.X) / l : Vector2.UnitY; }

    void Plain(Cord c, float age)
    {
        Cord? with = null; for (int i = 0; i < Count; i++) if (_cords[i].Way == Way.Wound && _cords[_cords[i].Host] == c && age > _cords[i].Delay) with = _cords[i];
        c.Path.Count = Samples;
        for (int k = 0; k < Samples; k++)
        {
            float x = k / (Samples - 1f) * (Nodes - 1); Vector2 p = At(c, x);
            if (with != null)
            {
                Coil(with, age, x / (Nodes - 1), out _, out float angle, out float fan);
                float e = Pow(Tight(with, age), 0.7f), r = 0.5f * c.Diameter * e;
                p -= Across(c, x) * (r * Cos(angle) + fan * 0.25f); c.Lift[k] = -r * Sin(angle); c.Open[k] = Lerp(1f, 0.82f, e);
            }
            c.Path.Points[k] = p;
        }
    }

    void Wind(Cord c, float age)
    {
        var h = _cords[c.Host]; float t = age - c.Delay, head = StrandRig.Travel(Saturate(t / c.Flight)); c.Path.Count = Samples;
        float back = h.Flying ? StrandRig.Travel(Saturate((age - h.Delay) / h.Flight)) : 1f;
        for (int k = 0; k < Samples; k++)
        {
            // it comes from the other end
            float x = 1f - k / (Samples - 1f) * head, on = x / Max(back, 0.05f);
            Coil(c, age, x, out float off, out float angle, out float fan);
            Vector2 mid = on <= 1f ? At(h, on * (Nodes - 1)) : Line(h, x * h.L1), n = on <= 1f ? Across(h, on * (Nodes - 1)) : Vector2.Normalize(new Vector2(-(h.C - h.A).Y, (h.C - h.A).X));
            float fallen = c.Fell >= 0f ? Smooth(Saturate((age - c.Fell) / 0.7f)) : 0f;
            c.Path.Points[k] = mid + n * (off * (1f + 3f * fallen) * Cos(angle) + fan); c.Lift[k] = off * Sin(angle); c.Open[k] = Lerp(1f, 0.82f, Tight(c, age));
        }
    }

    void Hitch(Cord c, float age)
    {
        var h = _cords[c.Host]; float t = age - c.Delay, head = c.Flying ? StrandRig.Travel(Saturate(t / c.Flight)) * c.Length : c.Length;
        float node = c.Flying ? Min(c.L1 / Max(head, 1f), 1f) * (Nodes - 1) : c.Node, past = Saturate((head - c.L1) / (9f * c.Diameter));
        c.Path.Count = Samples;
        bool off = c.Fell >= 0f && age > c.Fell + 0.12f;
        if (past <= 0f || off) { for (int k = 0; k < Samples; k++) { c.Path.Points[k] = At(c, k / (Samples - 1f) * (Nodes - 1)); c.Lift[k] = 0f; } return; }

        float e = Tight(c, age), R = Lerp(2.6f * c.Diameter, 0.5f * (h.Diameter + c.Diameter) * 1.02f, Pow(e, 0.6f)) * (0.4f + 0.6f * past);
        float hx = c.HostNode; Vector2 w = At(c, node), nh = Across(h, hx), th = new(nh.Y, -nh.X);
        float ahead = 2.4f; Vector2 di = Vector2.Normalize(w - At(c, node - ahead)), d0 = At(c, Min(node + ahead, Nodes - 1f)) - w; d0 = d0.LengthSquared() > 1f ? Vector2.Normalize(d0) : di;
        float si = Vector2.Dot(di, nh) >= 0f ? 1f : -1f, so = Vector2.Dot(d0, nh) >= 0f ? 1f : -1f;
        // over the front of it and round: once, and leaving from the front again, or once and a half
        float turn = so == si ? Tau : 3f * PI, adv = Vector2.Dot(d0 - di, th) >= 0f ? 1f : -1f, pitch = c.Diameter * Lerp(1.7f, 1.06f, e);
        Vector2 On(float u, out float z) { float a = PI * 0.5f - si * turn * u; z = Sin(a) * R; return w + nh * (Cos(a) * R) + th * (adv * pitch * (turn / Tau) * (u - 0.5f)); }
        // what is left of the strand on either side, short of the coil
        float per = Vector2.Distance(At(c, Max(node - 1f, 0f)), w), cut = Min(2.2f * R / Max(per, 1f), node * 0.5f), per2 = Vector2.Distance(At(c, Min(node + 1f, Nodes - 1f)), w), cut2 = Min(2.2f * R / Max(per2, 1f), (Nodes - 1 - node) * 0.5f);
        const int side = (Samples - Wrap) / 2;
        for (int k = 0; k < side; k++)
        {
            float u = k / (side - 1f); c.Path.Points[k] = At(c, u * (node - cut)); float near = Vector2.Distance(c.Path.Points[k], w); c.Lift[k] = R * Exp(-Square(near / (5f * R)));
            c.Path.Points[Samples - 1 - k] = At(c, Nodes - 1 - u * (Nodes - 1 - node - cut2)); near = Vector2.Distance(c.Path.Points[Samples - 1 - k], w); c.Lift[Samples - 1 - k] = (so == si ? R : -R) * Exp(-Square(near / (5f * R)));
        }
        for (int k = 0; k < Wrap; k++) { c.Path.Points[side + k] = On(k / (Wrap - 1f), out float z); c.Lift[side + k] = z; c.Open[side + k] = Lerp(1f, 0.78f, e); }
        for (int k = 0; k < Samples; k++) { float a = Vector2.Distance(h.Path.Points[k], w) / (1.6f * c.Diameter); h.Open[k] = Min(h.Open[k], 1f - 0.45f * e * Exp(-a * a)); }
    }

    /// Where two cross, one goes over: always the same one, so nothing changes places while they sway. The rope beneath lies in the other's shade.
    void Weave(float age)
    {
        const int stride = 3; _crossings = 0;
        for (int i = 0; i < Count; i++)
            for (int j = i + 1; j < Count; j++)
            {
                Cord a = _cords[i], b = _cords[j];
                if (a.Path.Count < 2 || b.Path.Count < 2 || b.Way == Way.Wound && b.Host == i) continue;
                Vector2? tie = b.Way == Way.Hitched && b.Host == i ? a.X[b.HostNode] : null;
                for (int p = 0; p + stride < Samples; p += stride)
                {
                    Vector2 a0 = a.Path.Points[p], da = a.Path.Points[p + stride] - a0;
                    for (int q = 0; q + stride < Samples; q += stride)
                    {
                        Vector2 b0 = b.Path.Points[q], db = b.Path.Points[q + stride] - b0, o = b0 - a0;
                        float det = da.X * db.Y - da.Y * db.X; if (Abs(det) < 1e-3f) continue;
                        float u = (o.X * db.Y - o.Y * db.X) / det, v = (o.X * da.Y - o.Y * da.X) / det;
                        if (u < 0f || u >= 1f || v < 0f || v >= 1f || _crossings == _cross.Length) continue;
                        if (tie is { } at && Vector2.Distance(a0 + da * u, at) < 6f * b.Diameter) continue;
                        _cross[_crossings++] = (i, j, Lerp(a.Path.Arc[p], a.Path.Arc[p + stride], u), Lerp(b.Path.Arc[q], b.Path.Arc[q + stride], v), Abs(det) / Max(da.Length() * db.Length(), 1e-3f));
                    }
                }
            }
        for (int i = 0; i < Count; i++)
        {
            var c = _cords[i]; if (c.Path.Count < 2) continue;
            Array.Clear(_shift);
            for (int x = 0; x < _crossings; x++)
            {
                var q = _cross[x]; if (q.A != i && q.B != i) continue;
                bool isA = q.A == i, over = ((q.A + q.B) & 1) == 0 ? isA : !isA; Cord o = _cords[isA ? q.B : q.A]; float arc = isA ? q.At : q.Bt, sin = Max(q.Sin, 0.35f);
                float apart = (Bulk(c) + Bulk(o)) * 0.30f, wide = 1.5f * (Bulk(c) + Bulk(o)) / sin, shade = 0.75f * Bulk(o) / sin;
                for (int k = 0; k < Samples; k++)
                {
                    float d = c.Path.Arc[k] - arc; if (Abs(d) > wide * 2.5f) continue;
                    float bell = Exp(-d * d / (wide * wide)), s = over ? apart : -apart;
                    if (Abs(s * bell) > Abs(_shift[k])) _shift[k] = s * bell;
                    c.Open[k] = Min(c.Open[k], 1f - (over ? 0.12f : 0.62f) * Exp(-d * d / (shade * shade)));
                }
            }
            for (int k = 0; k < Samples; k++) c.Lift[k] += _shift[k];
        }
    }

    /// How thick a rope is to one that lies across it: a pair is two.
    float Bulk(Cord c)
    {
        if (c.Way == Way.Wound) return 2f * c.Diameter;
        for (int i = 0; i < Count; i++) if (_cords[i].Way == Way.Wound && _cords[_cords[i].Host] == c) return 2f * c.Diameter;
        return c.Diameter;
    }
}
