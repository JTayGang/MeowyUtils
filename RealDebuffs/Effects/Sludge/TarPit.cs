using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

internal static class TarColor
{
    /// What it is when the player has chosen nothing: black, with some brown in it.
    public static readonly uint Body = Pack(0.118f, 0.106f, 0.086f);
}

/// Sludge in the world: a wide pit of tar wells up where the character is, and stays there. It lies over the ground as the ground runs (a height field fixed to the world, drawn as a mesh, Tar.hlsl);
/// what treads in it leaves holes and furrows that close slowly, great bubbles rise and burst, and strings of it hold on to every step until they part. Whoever is in it can only wade
/// (EffectScene.Hold); out of it they are free again, with boots full of it that leave prints. RegionTarPit draws it.
internal sealed class TarPit : IRegionState
{
    const int N = FxBatch.WaterSide, Step8 = 8, Side = N / Step8 + 1;
    const float Cell = 0.14f, Tick = 1f / 30f;
    const float Reach = 6.9f;                     // yalms: how far out it goes, more or less
    const float Ankle = 0.105f;                   // how deep it lies, of the character's height
    const float Lost = 45f;                       // that far from it there is a new one
    const int RaysPerFrame = 24, Islets = 7, Bubbles = 11, Strings = 14, Prints = 12, Gobs = 9;

    float[] _h = new float[N * N], _spare = new float[N * N];
    readonly float[] _fill = new float[N * N], _stir = new float[N * N], _ground = new float[N * N], _dry = new float[N * N], _out = new float[N * N], _top = new float[N * N];
    readonly float[] _ny = new float[Side * Side], _nd = new float[Side * Side], _nx = new float[Side * Side], _nq = new float[Side * Side];
    readonly bool[] _known = new bool[Side * Side];
    static readonly int[] Order = Enumerable.Range(0, Side * Side).OrderBy(i => (i % Side - Side / 2) * (i % Side - Side / 2) + (i / Side - Side / 2) * (i / Side - Side / 2)).ToArray();
    const float Wait = 0.12f;
    bool _awaits = true;
    int _ox, _oz, _asked;
    Vector3 _centre, _root;
    float _own, _depth, _left, _bornAt, _scale = 1f;

    struct Bubble { public Vector3 At; public float Born, Rise, R; public int Seed; public bool Burst, Great; }
    readonly Bubble[] _bubbles = new Bubble[Bubbles];
    struct Strand { public bool On; public int Foot, Seed; public Vector3 At; public float Born, Cut, Thick, Most, Up; }
    readonly Strand[] _strands = new Strand[Strings];
    struct Print { public Vector3 At; public float Born; public int Seed; }
    readonly Print[] _prints = new Print[Prints];
    readonly Vector3[] _foot = new Vector3[2], _stuck = new Vector3[2], _drag = new Vector3[2], _strung = new Vector3[2], _trod = new Vector3[2];
    readonly float[] _coat = new float[2];
    readonly List<Vector4> _gel = new(2 * FxBatch.MostGel);
    int _chain, _laps, _next;
    WorldAura _aura = null!;
    CastFrame _f;

    /// The character is in it, and wades.
    public bool Has { get; private set; }
    /// A great bubble has just burst close by; its seed. Once.
    public bool Spat(out int seed) { seed = _spat; _spat = 0; return seed != 0; }
    int _spat;
    internal Vector3 Centre => _centre;
    internal float Depth => _depth;
    /// How full of tar a place is, 0..1.
    internal float Full(Vector3 p) => Find(p, out int i, out float u, out float v) ? Mix(_fill, i, u, v) : 0f;
    /// How far its surface has been pushed down or up at a place, yalms.
    internal float Dent(Vector3 p) => Find(p, out int i, out float u, out float v) ? Mix(_h, i, u, v) : 0f;
    internal float Top(Vector3 p) => Find(p, out int i, out float u, out float v) ? Mix(_top, i, u, v) : _own;

    static float Mix(float[] a, int i, float u, float v) => Lerp(Lerp(a[i], a[i + 1], u), Lerp(a[i + N], a[i + N + 1], u), v);
    bool Find(Vector3 p, out int i, out float u, out float v)
    {
        float a = p.X / Cell - _ox, b = p.Z / Cell - _oz; i = 0; u = v = 0f;
        if (!(a >= 1f && b >= 1f && a < N - 2 && b < N - 2)) return false;
        int c = (int)a, r = (int)b; u = a - c; v = b - r; i = r * N + c;
        return true;
    }

    // ================================================================ each frame

    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float strength)
    {
        _f = f; _aura = aura; _root = aura.Root;
        if (aura.View.Body is not { } body) return;
        _scale = body.Scale;
        // how fast they are going is known only after a moment, and whoever runs must not leave it behind before it is there
        if (f.Fresh) { _awaits = true; Has = false; Array.Clear(_fill); Array.Clear(_h); Array.Clear(_strands); Array.Clear(_bubbles); Array.Clear(_prints); Array.Clear(_coat); }
        if (_awaits && (f.Age < Wait || aura.View.GroundBy(_root) == null)) return;       // it needs a floor to spread on
        if (_awaits || Vector3.Distance(_root, _centre) > Lost && !f.Leaving && aura.View.GroundBy(_root) != null) Begin(body);
        if (_asked < Order.Length) Survey();
        _left = Min(_left + f.Dt, 0.1f);
        while (_left >= Tick) { _left -= Tick; Settle(); }
        Level();
        Tread(body, Min(f.Dt, 0.05f));
        Boil();
        Hold(scene, body, strength);
    }

    void Begin(BodyPose body)
    {
        _awaits = false; _laps++; _bornAt = _f.Age; _depth = _left = 0f; _spat = 0; _next = 0; Has = false;
        // someone running gets it before them, but never out of reach of where they are
        Vector3 to = _aura.Ahead(0.75f) - _root; float far = to.Length(); _centre = _root + (far > 5.5f ? to * (5.5f / far) : to);
        if (_aura.View.Solid(_centre, 0.5f) is not { } floor) { _centre = _root; floor = _aura.View.GroundBy(_root) ?? _root.Y; }
        _own = floor;
        _ox = (int)Floor(_centre.X / Cell) - N / 2; _oz = (int)Floor(_centre.Z / Cell) - N / 2;
        Array.Clear(_h); Array.Clear(_fill); Array.Clear(_stir); Array.Clear(_known); Array.Clear(_strands); Array.Clear(_bubbles); Array.Clear(_drag); Array.Clear(_coat); Array.Clear(_prints);
        Array.Fill(_ny, _own); Array.Clear(_nd); _asked = 0;
        for (int k = 0; k < 2; k++) _foot[k] = _stuck[k] = _strung[k] = _trod[k] = body[k == 0 ? Joint.FootL : Joint.FootR];
        Outline(); Lay();
    }

    /// How far out of the pit each cell is, 1 at its edge: lobes, for no pool is round, and islets that it has thrown about it.
    void Outline()
    {
        int s = _f.Seed + _laps * 4231; Span<Vector3> islets = stackalloc Vector3[Islets];
        float Edge(float a) => Reach * (1f + 0.11f * Sin(2f * a + s % 17) + 0.09f * Sin(3f * a - s % 23) + 0.055f * Sin(5f * a + s % 31) + 0.03f * Sin(9f * a + s % 13));
        for (int k = 0; k < Islets; k++) { float a = (k + HashRange(s + k * 7, 0.1f, 0.9f)) / Islets * Tau, r = HashRange(s + k * 7 + 1, 0.22f, 0.62f); islets[k] = new(Cos(a), Sin(a), r); float d = Min(Edge(a) + r + HashRange(s + k * 7 + 2, -0.1f, 0.45f), 8.1f - r); islets[k].X *= d; islets[k].Y *= d; }
        for (int z = 0; z < N; z++)
            for (int x = 0; x < N; x++)
            {
                float dx = (_ox + x) * Cell - _centre.X, dz = (_oz + z) * Cell - _centre.Z, d = Sqrt(dx * dx + dz * dz), q = d / Min(Edge(Atan2(dz, dx)), 8.2f);
                foreach (var i in islets) { float e = Sqrt((dx - i.X) * (dx - i.X) + (dz - i.Y) * (dz - i.Y)); q = Min(q, 1f + (e - i.Z) / Reach); }
                _out[z * N + x] = q;
            }
    }

    // ---- the ground ----

    readonly float[] _around = new float[9];
    void Survey()
    {
        var ask = _aura.View.Ground; int left = ask == null ? int.MaxValue : RaysPerFrame;
        for (; _asked < Order.Length && left > 0; _asked++, left--)
        {
            int i = Order[_asked]; float? y = ask == null ? _own : ask(new((_ox + i % Side * Step8) * Cell, _own, (_oz + i / Side * Step8) * Cell));
            _ny[i] = y ?? _own; _nd[i] = y == null ? 1f : 0f; _known[i] = true;
        }
        Lay();
    }

    void Lay()
    {
        // the middle one of a point and its neighbours: slopes and stairs stay, a crate or a post does not lift it; and it does not hang down a wall
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int n = 0, k = z * Side + x; float lo = float.MaxValue, hi = float.MinValue;
                for (int b = Math.Max(0, z - 1); b <= Math.Min(Side - 1, z + 1); b++) for (int a = Math.Max(0, x - 1); a <= Math.Min(Side - 1, x + 1); a++) { int j = b * Side + a; if (_known[j] && _nd[j] == 0f) { _around[n++] = _ny[j]; } }
                Array.Sort(_around, 0, n); _nx[k] = n == 0 ? _own : _around[n / 2];
                if (n > 2) { lo = _around[1]; hi = _around[n - 2]; }
                _nq[k] = Max(_nd[k], hi - lo > 2.6f ? 1f : 0f);
            }
        for (int z = 0; z < N; z++)
            for (int x = 0; x < N; x++)
            {
                int k = z / Step8 * Side + x / Step8; float u = x % Step8 / (float)Step8, v = z % Step8 / (float)Step8;
                _ground[z * N + x] = Lerp(Lerp(_nx[k], _nx[k + 1], u), Lerp(_nx[k + Side], _nx[k + Side + 1], u), v);
                _dry[z * N + x] = Lerp(Lerp(_nq[k], _nq[k + 1], u), Lerp(_nq[k + Side], _nq[k + Side + 1], u), v);
            }
    }

    // ---- the sheet ----

    /// One tick: it creeps out, or back; and what was pushed out of its place flows home, the finer the sooner.
    void Settle()
    {
        float age = _f.Age - _bornAt, gone = Smooth(0.10f, 0.95f, _f.Leave), grown = (1f - Exp(-age * 1.5f)) * 1.02f * (1f - gone);
        float want = Ankle * 1.7f * Max(_scale, 0.6f) * (1f - gone); _depth += (want - _depth) * (1f - Exp(-Tick * 1.5f));
        float most = 0.85f * _depth;
        for (int z = 1; z < N - 1; z++)
            for (int i = z * N + 1, end = z * N + N - 1; i < end; i++)
            {
                float full = Saturate((grown - _out[i]) * (Reach / 0.62f)) * (1f - Smooth(Saturate(_dry[i] * 2f)));
                _fill[i] += (full - _fill[i]) * 0.10f;
                float h = _h[i];
                _spare[i] = Math.Clamp((h + (_h[i - 1] + _h[i + 1] + _h[i - N] + _h[i + N] - 4f * h) * 0.007f) * 0.9880f, -most, 0.6f);
                _stir[i] *= 0.975f;
            }
        (_h, _spare) = (_spare, _h);
    }

    void Level()
    {
        for (int i = 0; i < _top.Length; i++)
        {
            float full = _fill[i], deep = _depth * (full <= 0f ? 0f : Sqrt(full * (2f - full)));
            _top[i] = _ground[i] + deep + Max(_h[i] * Min(1f, full * 1.5f), -0.85f * deep) - (full < 0.02f ? 0.03f : 0f);
        }
    }

    /// Presses the surface down to `to` (below 0) within about reach, and shoves what was there up round it.
    void Press(Vector3 at, float reach, float to, float part)
    {
        float a = at.X / Cell - _ox, b = at.Z / Cell - _oz, w = Max(reach, Cell * 0.9f) / Cell, r = w * 2.6f;
        for (int j = Math.Max(1, (int)(b - r)); j <= Math.Min(N - 2, (int)(b + r) + 1); j++)
            for (int i = Math.Max(1, (int)(a - r)); i <= Math.Min(N - 2, (int)(a + r) + 1); i++)
            {
                float q = ((i - a) * (i - a) + (j - b) * (j - b)) / (w * w), hole = Exp(-q * 1.2f), rim = Exp(-(Sqrt(q) - 1.65f) * (Sqrt(q) - 1.65f) * 3f); int k = j * N + i;
                float aim = to * hole - 0.42f * to * rim;
                // the rim of one hole does not fill the one beside it
                _h[k] += (aim - _h[k]) * part * Max(hole, rim) * (aim > _h[k] && _h[k] < 0f ? 0.08f : 1f); _stir[k] = Max(_stir[k], Max(hole, 0.6f * rim) * Min(1f, part * 3f));
            }
    }

    // ---- who treads in it ----

    void Tread(BodyPose body, float dt)
    {
        bool sunk = false;
        for (int k = 0; k < 2; k++)
        {
            Vector3 at = body[k == 0 ? Joint.FootL : Joint.FootR], moved = at - _foot[k]; _foot[k] = at;
            float full = Full(at), top = Top(at); bool leap = moved.Length() > 2f, under = full > 0.3f && at.Y < top + 0.09f * _scale && at.Y > top - 1f;
            if (leap) { _stuck[k] = _strung[k] = _trod[k] = at; for (int i = 0; i < Strings; i++) if (_strands[i].Foot == k) _strands[i].On = false; }
            if (under)
            {
                sunk = true;
                Press(at + body.Forward * (0.06f * _scale), 0.13f * _scale, -0.70f * _depth, 1f - Exp(-dt * 11f));
                // the longer they stand about in it the higher it gets
                _coat[k] += ((_coat[k] < 0.34f ? 0.36f : 0.80f) - _coat[k]) * (1f - Exp(-dt * (_coat[k] < 0.34f ? 2.2f : 0.06f)));
                if (Vector3.Distance(at, _strung[k]) > 0.17f * _scale) { String(k, _strung[k]); _strung[k] = at; }
            }
            else
            {
                _coat[k] = Max(0f, _coat[k] - dt * (full > 0.3f ? 0f : 0.055f));
                _strung[k] = Full(at) > 0.3f ? _strung[k] : at;
                // out of it, a foot that is put down leaves some behind
                if (full < 0.15f && _coat[k] > 0.06f && at.Y < _root.Y + 0.16f * _scale && moved.Length() < 0.6f * dt && Vector3.Distance(at, _trod[k]) > 0.35f * _scale)
                {
                    _trod[k] = at; Vector3 p = at + body.Forward * (0.05f * _scale); p.Y = _aura.View.GroundAt(p);
                    _prints[_next++ % Prints] = new() { At = p, Born = _f.Age, Seed = _f.Seed + _next * 37 };
                }
            }
            // where it holds the foot follows only slowly
            _stuck[k] = under || Strung(k) ? Vector3.Lerp(_stuck[k], at, 1f - Exp(-dt * 3.2f)) : at;
        }
        for (int i = 0; i < Strings; i++)
        {
            ref Strand s = ref _strands[i]; if (!s.On) continue;
            if (s.Cut < 0f && (Vector3.Distance(s.At, _foot[s.Foot]) > s.Most * _scale || _f.Age - s.Born > 1.6f + 1.6f * Hash01(s.Seed) || _f.Leave > 0.6f)) s.Cut = _f.Age;
            if (s.Cut >= 0f && _f.Age - s.Cut > 0.55f) s.On = false;
        }
        // as long as there is tar about their feet it holds them, also while it soaks away; the last thin film of it does not
        Has = _depth > 0.045f * _scale && (sunk || Has && Full(_root) > 0.3f && Abs(_root.Y - Top(_root)) < 0.8f);
    }

    bool Strung(int foot) { foreach (var s in _strands) if (s.On && s.Cut < 0f && s.Foot == foot) return true; return false; }

    void String(int foot, Vector3 at)
    {
        int free = -1; for (int i = 0; i < Strings; i++) if (!_strands[i].On) { free = i; break; }
        if (free < 0) return;
        int s = _f.Seed + 9100 + ++_strands[free].Seed % 997 * 31 + free * 7;
        at += new Vector3(HashRange(s, -0.05f, 0.05f), 0f, HashRange(s + 1, -0.05f, 0.05f)) * _scale; at.Y = Top(at) - 0.02f;
        _strands[free] = new() { On = true, Foot = foot, Seed = s, At = at, Born = _f.Age, Cut = -1f, Thick = HashRange(s + 2, 0.016f, 0.036f), Most = HashRange(s + 3, 0.50f, 0.95f), Up = HashRange(s + 4, 0.16f, 0.58f) };
    }

    /// Whoever is in it can only wade, and at each step the foot is held back a little.
    void Hold(EffectScene scene, BodyPose body, float strength)
    {
        var hold = scene.Hold; bool free = hold.Take == HoldTake.Haul, first = !hold.Any, any = false;
        for (int k = 0; k < 2; k++)
        {
            Vector3 want = Has ? (_stuck[k] - _foot[k]) * 0.55f : default; float l = want.Length(), most = 0.13f * _scale;
            if (l > most) want *= most / l;
            _drag[k] = Vector3.Lerp(_drag[k], want, 1f - Exp(-Min(_f.Dt, 0.05f) * 9f));
            if (!free || !Has || hold.Limbs[2 + k].Held) continue;
            hold.Limbs[2 + k] = new LimbPull { Held = true, Pull = _drag[k], Root = _stuck[k] with { Y = Top(_stuck[k]) } }; any = true;
        }
        if (any && first) { hold.Strength = strength; hold.Balance = 0.55f * _aura.Hurry + 0.15f; }
        hold.Slows |= Has && scene.Hardcore;
    }

    // ---- bubbles ----

    void Boil()
    {
        for (int i = 0; i < Bubbles; i++)
        {
            ref Bubble b = ref _bubbles[i];
            if (b.Born > 0f && _f.Age >= b.Born + b.Rise && !b.Burst)
            {
                b.Burst = true; Press(b.At, b.R * 0.9f, -0.80f * _depth, 0.9f);
                if (b.Great && Vector3.Distance(b.At, _root) < 4f && !_f.Leaving) _spat = b.Seed | 1;
            }
            if (b.Born > 0f && _f.Age < b.Born + b.Rise + 1.2f || _f.Leaving || _f.Age - _bornAt < 1.0f + i * 0.35f) continue;
            // the first is the great one: it comes by the character
            int s = _f.Seed + 12000 + i * 419 + (int)(_f.Age * 30f) * 13; bool great = i == 0; float a = Hash01(s) * Tau, d = great ? HashRange(s + 1, 1.0f, 2.1f) : 6.2f * Sqrt(HashRange(s + 1, 0.02f, 1f));
            Vector3 at = (great ? _root : _centre) + new Vector3(Cos(a) * d, 0f, Sin(a) * d); if (Full(at) < 0.85f || Vector3.Distance(at, _root) < 0.6f) { b.Born = 0f; continue; }
            at.Y = Top(at) - 0.03f;
            b = new() { At = at, Seed = s, Great = great, R = great ? HashRange(s + 2, 0.36f, 0.50f) : Lerp(0.07f, 0.26f, Pow(Hash01(s + 2), 1.8f)), Born = _f.Age + (great ? HashRange(s + 3, 5f, 9f) : HashRange(s + 3, 0.1f, 2.6f)), Rise = great ? HashRange(s + 4, 2.8f, 3.6f) : HashRange(s + 4, 1.1f, 2.6f) };
        }
    }

    // ================================================================ drawing

    void Rod(Vector3 a, float ra, Vector3 b, float rb) { _gel.Add(new(a, ra + 4f * _chain)); _gel.Add(new(b, rb)); }
    void Dome(Vector3 at, float reach, float high) { _chain++; _gel.Add(new(at, 4f * _chain)); _gel.Add(new(reach, high, 0f, -1f)); }

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: { } view } fx || _awaits || _aura is not { On: true }) return;
        // it soaks away by itself; what fades is only the last of it
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = strength * Saturate(alpha * ctx.Alpha) * (1f - Smooth(0.86f, 0.99f, _f.Leave)), left = 1f - Smooth(0.35f, 0.9f, _f.Leave);
        if (a <= 0.004f) return;
        bool tinted = _f.Color.HasValue; uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : TarColor.Body;
        if (fx.BeginTar(new(_ox * Cell, _oz * Cell), Cell, _own, _depth, a, tint, tinted, _f.Seed))
        {
            var grid = fx.TarGrid;
            for (int i = 0; i < grid.Length; i++) grid[i] = new(_top[i] - _own, _fill[i], _stir[i], _ground[i] - _own);
            fx.PlaceMeshes();
        }
        void Send(float blend, int seed) { if (_gel.Count > 0) fx.Gel(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_gel), blend, a, 0f, tint, tinted, seed, tar: true); _gel.Clear(); _chain = 0; }
        // the farthest first; the character's own last
        Span<int> order = stackalloc int[Bubbles]; Span<float> far = stackalloc float[Bubbles];
        for (int i = 0; i < Bubbles; i++) { float d = Vector3.Distance(_bubbles[i].At, view.Eye); int j = i; for (; j > 0 && far[j - 1] < d; j--) { far[j] = far[j - 1]; order[j] = order[j - 1]; } far[j] = d; order[j] = i; }
        _gel.Clear(); _chain = 0;
        foreach (int i in order) { ref readonly var b = ref _bubbles[i]; if (b.Born <= 0f || _f.Age < b.Born) continue; Blow(in b, left); Send(Min(0.09f, 0.03f + b.R * 0.2f), b.Seed); }
        for (int i = 0; i < Prints; i++)
        {
            ref readonly var p = ref _prints[i]; float t = _f.Age - p.Born; if (p.Born <= 0f || t > 9f) continue;
            float r = HashRange(p.Seed, 0.085f, 0.13f) * _scale * Smooth(Saturate(t / 0.2f)) * (1f - Smooth(Saturate((t - 5f) / 4f))) * left; if (r < 0.01f) continue;
            Dome(p.At, r, 0.022f); Dome(p.At + new Vector3(HashRange(p.Seed + 1, -0.08f, 0.08f), 0f, HashRange(p.Seed + 2, -0.08f, 0.08f)) * _scale, r * 0.7f, 0.018f); Send(0.03f, p.Seed);
        }
        Boots(left); Send(0.055f * _scale, _f.Seed);
    }

    /// A bubble: a dome that swells, trembles and goes thin, and then the gobs it throws.
    void Blow(in Bubble b, float left)
    {
        float t = _f.Age - b.Born;
        if (t < b.Rise)
        {
            float u = t / b.Rise, up = Smooth(Saturate(u * 1.15f)), r = b.R * (0.30f + 0.70f * up) * (1f + 0.03f * Sin(t * 7f) * up + 0.05f * Smooth(Saturate((u - 0.88f) / 0.12f))) * left;
            Dome(b.At, r, r * (0.25f + 0.72f * up));
            if (b.Great) { float d = b.Seed % 7; Dome(b.At + new Vector3(Cos(d), 0f, Sin(d)) * (r * 0.95f), r * 0.42f * up, r * 0.34f * up); }
            return;
        }
        t -= b.Rise; if (t > 1.2f) return;
        for (int i = 0; i < Gobs; i++)
        {
            int s = b.Seed + 60 + i * 23; float a = (i + HashRange(s, 0.1f, 0.9f)) / Gobs * Tau, big = Saturate(b.R / 0.4f), up = HashRange(s + 1, 1.2f, 3.1f) * Lerp(0.55f, 1f, big), speed = HashRange(s + 2, 0.3f, 1.3f) * Lerp(0.5f, 1f, big), land = up / 4.9f; if (t > land + 0.05f) continue;
            Vector3 dir = new(Cos(a), 0f, Sin(a)), from = b.At + dir * (b.R * 0.7f), at = from + dir * (speed * t) + new Vector3(0f, up * t - 4.9f * t * t, 0f);
            float r = HashRange(s + 3, 0.014f, 0.038f) * Lerp(0.6f, 1.15f, big) * left; Vector3 way = (dir * speed + new Vector3(0f, up - 9.8f * t, 0f)) * 0.020f;
            _chain++; Rod(at - way, r * 0.55f, at + way + new Vector3(0f, 0.002f, 0f), r);
            // a string of it still joins it to where it was, for a moment
            float thin = r * 0.40f * (1f - Smooth(Saturate(t / 0.24f))); if (thin > 0.002f) Rod(from, thin * 2f, at - way, thin);
        }
    }

    /// What is on their legs, and the strings from there to where they trod.
    void Boots(float left)
    {
        if (_aura.View.Body is not { } b) return;
        float s = _scale;
        for (int k = 0; k < 2; k++)
        {
            float c = _coat[k] * left; if (c < 0.03f) continue;
            Vector3 foot = b[k == 0 ? Joint.FootL : Joint.FootR], knee = b[k == 0 ? Joint.KneeL : Joint.KneeR], toe = foot + b.Forward * (0.13f * s) - new Vector3(0f, 0.03f * s, 0f), up = Vector3.Lerp(foot, knee, Saturate(c * 1.05f));
            float full = Smooth(Saturate(c / 0.25f)), r = 0.070f * s * full; _chain++;
            Rod(toe, r * 0.90f, foot, r * 1.10f); Rod(foot, r * 1.10f, up, r * 0.92f);
            // runs of it down from the edge of what has climbed
            for (int i = 0; i < 2; i++)
            {
                float a = Hash01(k * 5 + i + _f.Seed) * Tau, high = 0.05f + 0.05f * Hash01(k * 9 + i); Vector3 o = new Vector3(Cos(a), 0f, Sin(a)) * (0.045f * s), t = Vector3.Lerp(foot, knee, Saturate(c * 1.05f + high));
                Rod(up + o, 0.026f * s * full, t + o, 0.012f * s * full);
            }
        }
        for (int i = 0; i < Strings; i++)
        {
            ref readonly Strand q = ref _strands[i]; if (!q.On || _gel.Count + 12 > 2 * FxBatch.MostGel) continue;
            Vector3 foot = b[q.Foot == 0 ? Joint.FootL : Joint.FootR], knee = b[q.Foot == 0 ? Joint.KneeL : Joint.KneeR], from = Vector3.Lerp(foot, knee, q.Up), to = q.At;
            float far = Vector3.Distance(from, to), drawn = Saturate(far / (q.Most * s)), t = q.Cut >= 0f ? _f.Age - q.Cut : 0f, thick = q.Thick * s * left;
            float mid = thick * Lerp(0.85f, 0.20f, Smooth(drawn)); Vector3 low = (from + to) * 0.5f - new Vector3(0f, (0.02f + 0.07f * (1f - drawn)) * s, 0f);
            Vector3 P(float x) => Vector3.Lerp(Vector3.Lerp(from, low, x), Vector3.Lerp(low, to, x), x);
            float R(float x) => Lerp(mid, thick * 1.25f, Pow(Abs(2f * x - 1f), 2.2f));
            if (q.Cut < 0f) { _chain++; for (int j = 0; j < 4; j++) Rod(P(j / 4f), R(j / 4f), P((j + 1) / 4f), R((j + 1) / 4f)); continue; }
            // it has parted: one end springs back to the leg and hangs, the other sinks into the tar
            float back = 1f - Smooth(Saturate(t / 0.45f)), half = 0.46f * back; if (back < 0.04f) continue;
            _chain++; Rod(from, R(0f) * back, P(half) - new Vector3(0f, 0.5f * t * t, 0f), mid * 1.6f * back); _chain++; Rod(P(1f - half) - new Vector3(0f, 0.7f * t * t, 0f), mid * 1.6f * back, to, R(1f) * back);
        }
    }
}

/// Draws a TarPit; any other region is a plain wash of its tint.
internal sealed class RegionTarPit : RegionMaterial<TarPit>
{
    public override string Name => "region.tar-pit";
    protected override void Draw(TarPit state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
