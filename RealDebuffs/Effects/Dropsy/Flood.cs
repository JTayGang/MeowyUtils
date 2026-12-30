namespace RealDebuffs.Effects.Framework.Materials;

/// Dropsy in the world: water pours out of the air round the character and stands about their shins. The surface is a height field fixed to the
/// world (a wave equation on a grid that is carried along in whole cells), so streams, drops and feet disturb the same water. It lies over the ground
/// as the ground runs, spreads and drains cell by cell, and is drawn as meshes: the flood, streams, crowns, drops (Flood.hlsl). RegionFlood draws it.
internal sealed class Flood : IRegionState
{
    const int N = FxBatch.WaterSide;
    const float Cell = 0.16f, Reach = 8.4f;       // yalms: the grid's spacing, and how far out the water stands
    const float Tick = 1f / 60f, G = 9.8f;
    const float Shin = 0.185f;                    // how deep it gets, of the character's height
    const int LatticeStep = 8, Lattice = N / LatticeStep + 4, RaysPerFrame = 20;
    const int MaxSpouts = 7, History = 128, SpoutRows = 48, MaxDrops = 400, MaxCrowns = 24;

    // ---- the surface ----
    float[] _h = new float[N * N], _v = new float[N * N], _foam = new float[N * N], _fill = new float[N * N], _spare = new float[N * N];
    readonly float[] _ground = new float[N * N], _dry = new float[N * N], _ragged = new float[N * N];   // the ground's height, 1 where there is none, and how far the water's edge runs out there
    readonly float[] _top = new float[N * N];                               // the water's height as it was last drawn
    int _ox, _oz;                                                           // the grid's first cell, in cells of the world
    // the ground, asked for at one point in LatticeStep cells, nearest first
    struct Probe { public int X, Z; public float Y; public bool Known, Dry; }
    readonly Probe[] _probes = new Probe[Lattice * Lattice];
    static readonly (int X, int Z)[] ProbeOrder = Enumerable.Range(0, Lattice * Lattice).Select(i => (X: i % Lattice - Lattice / 2, Z: i / Lattice - Lattice / 2)).OrderBy(p => p.X * p.X + p.Z * p.Z).ToArray();
    // where the ground falls away the water runs down it: the current (yalms a second), and how much of it is white water, 0..1
    readonly float[] _runX = new float[N * N], _runZ = new float[N * N], _froth = new float[N * N];
    bool _runs;
    float _own;
    bool _relay;

    // ---- what falls into it ----
    struct Spout
    {
        public bool On, Closing;
        public Vector3 Source, Aim;
        public float Born, Life, Radius, Base, Gush, Wander, Phase, Fall, Spray, NextCrown;
        public int Seed, Kind;                    // 0 a gush, 1 a stream, 2 a jet from a pinhole
    }
    readonly Spout[] _spouts = new Spout[MaxSpouts];
    readonly Vector4[] _past = new Vector4[MaxSpouts * History];   // at each tick: the way it was thrown, and how strongly it flowed
    struct Drop { public Vector3 At, Way; public float R; public bool Fat; }
    readonly Drop[] _drops = new Drop[MaxDrops];
    int _dropCount;
    struct Crown { public Vector3 At; public float R, Height, Age, Life; public int Seed; }
    readonly Crown[] _crowns = new Crown[MaxCrowns];
    int _crownCount;
    readonly Vector3[] _feet = new Vector3[2];
    readonly bool[] _wet = new bool[2];

    WorldAura _aura = null!;
    CastFrame _f;
    Liquid _liquid = Liquid.Water;
    float _level, _left, _nextSpout, _rain;
    long _tick;
    int _opened, _target;
    uint _rng;

    float Rand() { _rng = _rng * 1664525u + 1013904223u; return (_rng >> 8) * (1f / 16777216f); }
    float Rand(float lo, float hi) => lo + Rand() * (hi - lo);
    float Now => _tick * Tick;

    /// How deep it stands, yalms.
    public float Level => _level;
    internal int Drops => _dropCount;
    internal Drench Glass { get; } = new();
    /// The current and the white water at a place.
    internal (Vector2 Run, float Froth, float Foam) Current(float x, float z) => Find(x, z, out int i, out _, out _) ? (new(_runX[i], _runZ[i]), _froth[i], _foam[i]) : default;
    internal (float Lowest, float Highest, bool Finite) Waves()
    {
        float lo = 0f, hi = 0f; bool fine = true;
        foreach (float h in _h) { lo = Min(lo, h); hi = Max(hi, h); fine &= float.IsFinite(h); }
        return (lo, hi, fine);
    }

    // ================================================================ each frame

    public void Update(in CastFrame f, WorldAura aura, Liquid liquid)
    {
        bool lost = Vector3.Distance(aura.Root, _aura == null ? aura.Root : _root) > 30f;
        _f = f; _aura = aura; _liquid = liquid;
        if (f.Fresh || lost || _rng == 0) Begin();
        _root = aura.Root;
        Carry();
        Survey();
        if (_relay) LayGround();
        Feet(f.Dt);
        Drip(f.Dt);
        Glass.Update(in f);

        _left = Min(_left + f.Dt, 0.1f);          // after a hitch it goes on from where it was
        while (_left >= Tick) { _left -= Tick; Step(); }
        Top();
    }
    Vector3 _root;

    void Begin()
    {
        _rng = (uint)_f.Seed * 2654435761u | 1u;
        Array.Clear(_h); Array.Clear(_v); Array.Clear(_foam); Array.Clear(_fill); Array.Clear(_past); Array.Clear(_spouts); Array.Clear(_probes); Array.Clear(_wet);
        _dropCount = _crownCount = _opened = 0; _tick = 0; _level = _left = _rain = 0f; _nextSpout = 0f;
        _target = 4 + (int)(Rand() * 2f);
        _ox = (int)Floor(_aura.Root.X / Cell) - N / 2; _oz = (int)Floor(_aura.Root.Z / Cell) - N / 2;
        _own = _aura.Root.Y; _relay = true;
        if (_aura.View.Body is { } b) { _feet[0] = b[Joint.FootL]; _feet[1] = b[Joint.FootR]; }
    }

    /// Moves the grid along with the character, by whole cells: the water itself stays where it is in the world.
    void Carry()
    {
        int x = (int)Floor(_aura.Root.X / Cell) - N / 2, z = (int)Floor(_aura.Root.Z / Cell) - N / 2, dx = x - _ox, dz = z - _oz;
        if (Math.Abs(dx) < 4 && Math.Abs(dz) < 4) return;
        Shift(ref _h); Shift(ref _v); Shift(ref _foam); Shift(ref _fill);
        _ox = x; _oz = z; _relay = true;

        void Shift(ref float[] a)
        {
            Array.Clear(_spare);
            int from = Math.Max(0, dx), count = N - Math.Abs(dx);
            if (count > 0)
                for (int r = Math.Max(0, -dz); r < Math.Min(N, N - dz); r++) Array.Copy(a, (r + dz) * N + from, _spare, r * N + Math.Max(0, -dx), count);
            (a, _spare) = (_spare, a);
        }
    }

    // ---- the ground ----

    static int Mod(int a, int n) => (a % n + n) % n;
    ref Probe At(int x, int z) => ref _probes[Mod(z, Lattice) * Lattice + Mod(x, Lattice)];

    /// Asks after the ground at a few more points, the nearest first.
    void Survey()
    {
        var ask = _aura.View.Ground;
        _own = ask?.Invoke(_aura.Root) ?? _aura.Root.Y;
        int cx = (int)Floor(_aura.Root.X / (Cell * LatticeStep)), cz = (int)Floor(_aura.Root.Z / (Cell * LatticeStep)), left = ask == null ? int.MaxValue : RaysPerFrame;
        foreach (var (px, pz) in ProbeOrder)
        {
            ref Probe p = ref At(cx + px, cz + pz);
            if (p.Known && p.X == cx + px && p.Z == cz + pz) continue;
            float? y = ask == null ? _own : ask(new((cx + px) * Cell * LatticeStep, _own, (cz + pz) * Cell * LatticeStep));
            p = new() { X = cx + px, Z = cz + pz, Known = true, Dry = y == null, Y = y ?? _own };
            _relay = true;
            if (--left <= 0) break;
        }
    }

    readonly float[] _around = new float[9];
    /// The middle one of a point and its neighbours: slopes and stairs stay, while a crate or a post that one ray hit does not lift the water.
    float Smoothed(int x, int z)
    {
        int n = 0;
        for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { ref Probe p = ref At(x + a, z + b); if (p.Known && !p.Dry && p.X == x + a && p.Z == z + b) _around[n++] = p.Y; }
        if (n == 0) return _own;
        Array.Sort(_around, 0, n);
        return _around[n / 2];
    }

    readonly float[] _ly = new float[Lattice * Lattice], _ld = new float[Lattice * Lattice], _lx = new float[Lattice * Lattice], _lz = new float[Lattice * Lattice];
    void LayGround()
    {
        _relay = false;
        int x0 = (int)Floor(_ox / (float)LatticeStep), z0 = (int)Floor(_oz / (float)LatticeStep), side = N / LatticeStep + 2;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                ref Probe p = ref At(x0 + x, z0 + z);
                _ly[z * Lattice + x] = Smoothed(x0 + x, z0 + z);
                _ld[z * Lattice + x] = p.Known && p.Dry && p.X == x0 + x && p.Z == z0 + z ? 1f : 0f;
            }
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int k = z * Lattice + x, l = x > 0 ? k - 1 : k, r = x < side - 1 ? k + 1 : k, u = z > 0 ? k - Lattice : k, d = z < side - 1 ? k + Lattice : k;
                _lx[k] = (_ly[r] - _ly[l]) / ((r - l) * Cell * LatticeStep); _lz[k] = (_ly[d] - _ly[u]) / ((d - u) / Lattice * Cell * LatticeStep);
            }
        _runs = false;
        for (int z = 0; z < N; z++)
        {
            float v = (_oz + z) / (float)LatticeStep - z0; int j = (int)v; v -= j;
            for (int x = 0; x < N; x++)
            {
                float u = (_ox + x) / (float)LatticeStep - x0; int i = (int)u; u -= i;
                int k = j * Lattice + i;
                _ground[z * N + x] = Lerp(Lerp(_ly[k], _ly[k + 1], u), Lerp(_ly[k + Lattice], _ly[k + Lattice + 1], u), v);
                float gx = Lerp(Lerp(_lx[k], _lx[k + 1], u), Lerp(_lx[k + Lattice], _lx[k + Lattice + 1], u), v), gz = Lerp(Lerp(_lz[k], _lz[k + 1], u), Lerp(_lz[k + Lattice], _lz[k + Lattice + 1], u), v);
                float steep = Sqrt(gx * gx + gz * gz), pace = steep > 0.05f ? Min(4.2f * Sqrt(steep - 0.05f), 4f) / steep : 0f;     // Flood.hlsl's RunOf
                _runX[z * N + x] = -gx * pace; _runZ[z * N + x] = -gz * pace; _froth[z * N + x] = Smooth(0.04f, 0.36f, steep);
                _runs |= pace > 0f;
                float wx = (_ox + x) * Cell, wz = (_oz + z) * Cell;
                _ragged[z * N + x] = 1f + 0.09f * Sin(wx * 0.83f + 1.7f * Sin(wz * 0.61f)) + 0.06f * Sin(wz * 1.57f - wx * 0.9f);     // no puddle is round
                _dry[z * N + x] = Lerp(Lerp(_ld[k], _ld[k + 1], u), Lerp(_ld[k + Lattice], _ld[k + Lattice + 1], u), v);
            }
        }
    }

    // ---- the surface ----

    /// The water's depth at a cell that is this full: it ends in a rounded lip, as water does.
    static float Lip(float fill) => fill <= 0f ? 0f : Sqrt(fill * (2f - fill));

    void Top()
    {
        for (int i = 0; i < _top.Length; i++)
        {
            float deep = _level * Lip(_fill[i]) * (1f - 0.35f * _froth[i]);     // what runs fast runs thin
            _top[i] = _ground[i] + deep + Max(_h[i] * Min(1f, _fill[i] * 1.5f), -0.75f * deep) - (_fill[i] < 0.02f ? 0.03f : 0f);
        }
    }

    bool Find(float x, float z, out int i, out float u, out float v)
    {
        float a = x / Cell - _ox, b = z / Cell - _oz;
        i = 0; u = v = 0f;
        if (!(a >= 1f && b >= 1f && a < N - 2 && b < N - 2)) return false;
        int c = (int)a, r = (int)b;
        u = a - c; v = b - r; i = r * N + c;
        return true;
    }

    /// The water's surface under a point, or the ground where none stands; false off the grid.
    bool Surface(Vector3 p, out float y, out bool water)
    {
        y = _own; water = false;
        if (!Find(p.X, p.Z, out int i, out float u, out float v)) return false;
        y = Lerp(Lerp(_top[i], _top[i + 1], u), Lerp(_top[i + N], _top[i + N + 1], u), v);
        water = _fill[i] > 0.25f && _level > 0.03f;
        return true;
    }

    /// Strikes the surface: push yalms a second at the middle (down is negative), and foam.
    void Strike(float x, float z, float reach, float push, float foam)
    {
        reach = Max(reach, Cell * 0.8f);
        float a = x / Cell - _ox, b = z / Cell - _oz, r = reach * 2.4f / Cell, k = Cell * Cell / (reach * reach);
        int x0 = Math.Max(1, (int)(a - r)), x1 = Math.Min(N - 2, (int)(a + r) + 1), z0 = Math.Max(1, (int)(b - r)), z1 = Math.Min(N - 2, (int)(b + r) + 1);
        for (int j = z0; j <= z1; j++)
            for (int i = x0; i <= x1; i++)
            {
                float q = ((i - a) * (i - a) + (j - b) * (j - b)) * k, e = Exp(-q);
                _v[j * N + i] += push * e * (1f - q);     // what is pushed down in the middle comes up round it: no water is made or lost
                _foam[j * N + i] = Min(1.3f, _foam[j * N + i] + foam * e);
            }
    }

    void Step()
    {
        _tick++;
        float gone = _f.Leave;
        // it rises quickly at first; once the debuff is over it runs off
        float height = _aura.View.Body?.Height ?? 1.7f, want = Shin * height * (1f - Smooth(0.05f, 0.9f, gone));
        _level += (want - _level) * (1f - Exp(-Tick / (want > _level ? 1.9f : 0.35f)));

        Spread(gone);
        Waves(_liquid.Phys.Viscosity);
        if (_runs) Run(_liquid.Phys.Viscosity);
        if (gone < 0.01f) Open();
        for (int i = 0; i < _spouts.Length; i++) Pour(i, gone);
        if (gone < 0.5f) Rain();
        Fall();
        int w = 0;
        for (int i = 0; i < _crownCount; i++) { var c = _crowns[i]; c.Age += Tick; if (c.Age < c.Life) _crowns[w++] = c; }
        _crownCount = w;
    }

    /// Fills cells within reach of the character and drains the others: it runs ahead of someone who moves and lies behind them for a while.
    void Spread(float gone)
    {
        float t = Now, reach = Reach * (1f - Exp(-(t + 0.15f) / 1.5f)) * (1f - 0.35f * Smooth(gone));
        Vector3 mid = _aura.Ahead(0.35f);
        float cx = mid.X / Cell - _ox, cz = mid.Z / Cell - _oz, soft = 1.1f;
        const float In = Tick / 0.45f, Out = Tick / 1.7f;
        for (int z = 0; z < N; z++)
        {
            float dz = (z - cz) * Cell;
            for (int x = 0; x < N; x++)
            {
                int i = z * N + x;
                float dx = (x - cx) * Cell, d2 = dx * dx + dz * dz, goal = 0f, outer = reach * 1.2f, ragged = _ragged[i];
                if (d2 < outer * outer)
                {
                    goal = Saturate((reach * ragged - Sqrt(d2)) / soft) * (1f - Saturate(_dry[i] * 1.6f));
                }
                // left far behind it is gone by the edge of the grid, in the same rounded lip
                float room = Saturate((Math.Min(Math.Min(x, N - 1 - x), Math.Min(z, N - 1 - z)) * Cell - 0.4f + 0.5f * (ragged - 1f)) / 1.2f), have = _fill[i];
                _fill[i] = Min(room, have + Math.Clamp(goal - have, -Out, In));
            }
        }
    }

    /// Water on a slope: waves and foam go down it with the current, it tumbles and whitens as it goes, and throws up spray.
    void Run(float thick)
    {
        float free = 1f - 0.85f * thick, white = Tick * 0.55f * (1f - 0.8f * thick);
        if ((_tick & 1) == 0) { Carry(ref _h); Carry(ref _v); Carry(ref _foam); }     // every other step: each one blurs a little
        for (int i = 0; i < _foam.Length; i++) _foam[i] += white * _froth[i];
        for (int n = 0; n < 5; n++)
        {
            float a = Rand(0f, Tau), r = Reach * Sqrt(Rand()), x = _aura.Root.X + Cos(a) * r, z = _aura.Root.Z + Sin(a) * r;
            if (!Find(x, z, out int i, out _, out _) || _froth[i] < 0.05f || _fill[i] < 0.5f) continue;
            float rough = _froth[i] * free;
            Strike(x, z, Rand(0.15f, 0.32f), Rand(-1f, 1f) * 0.75f * rough, 0.22f * rough);
            if (Rand() < 0.22f * rough)
                Add(new(x, _top[i] + 0.03f, z), new Vector3(_runX[i] + Rand(-0.5f, 0.5f), Rand(0.7f, 1.9f), _runZ[i] + Rand(-0.5f, 0.5f)) * (0.6f + 0.4f * rough), Rand(0.006f, 0.020f));
        }

        void Carry(ref float[] a)
        {
            float back = 2f * Tick * free / Cell;
            for (int z = 0; z < N; z++)
                for (int x = 0; x < N; x++)
                {
                    int i = z * N + x;
                    if (_froth[i] <= 0f && _runX[i] == 0f && _runZ[i] == 0f) { _spare[i] = a[i]; continue; }
                    float fx = Math.Clamp(x - _runX[i] * back, 0f, N - 1.001f), fz = Math.Clamp(z - _runZ[i] * back, 0f, N - 1.001f);
                    int c = (int)fx, r = (int)fz, k = r * N + c; fx -= c; fz -= r;
                    _spare[i] = Lerp(Lerp(a[k], a[k + 1], fx), Lerp(a[k + N], a[k + N + 1], fx), fz);
                }
            (a, _spare) = (_spare, a);
        }
    }

    /// One step of the wave equation; thick liquids hardly carry waves.
    void Waves(float thick)
    {
        float c2 = G * Max(_level, 0.05f) * Lerp(1f, 0.25f, thick), k = Min(c2 * Tick / (Cell * Cell), 0.4f / Tick), keep = Exp(-Tick * Lerp(0.75f, 5f, thick)), back = 0.9f * Tick, smear = Lerp(0.010f, 0.10f, thick);
        int step = Vector<float>.Count;
        var vk = new Vector<float>(k); var vKeep = new Vector<float>(keep); var vBack = new Vector<float>(back); var four = new Vector<float>(4f); var vSmear = new Vector<float>(smear);
        for (int z = 1; z < N - 1; z++)
        {
            int row = z * N, x = 1;
            for (; x + step <= N - 1; x += step)
            {
                int i = row + x;
                var h = new Vector<float>(_h, i);
                var lap = new Vector<float>(_h, i - 1) + new Vector<float>(_h, i + 1) + new Vector<float>(_h, i - N) + new Vector<float>(_h, i + N) - four * h;
                ((new Vector<float>(_v, i) + vk * lap - vBack * h) * vKeep).CopyTo(_v, i);
                (h + vSmear * lap).CopyTo(_spare, i);
            }
            for (; x < N - 1; x++)
            {
                int i = row + x;
                float h = _h[i], lap = _h[i - 1] + _h[i + 1] + _h[i - N] + _h[i + N] - 4f * h;
                _v[i] = (_v[i] + k * lap - back * h) * keep;
                _spare[i] = h + smear * lap;
            }
        }
        float limit = 0.75f * _level + 0.02f, fade = Exp(-Tick / Lerp(1.5f, 0.6f, thick));
        for (int z = 1; z < N - 1; z++)
            for (int i = z * N + 1; i < z * N + N - 1; i++)
            {
                float open = Min(1f, _fill[i] * 2f);           // waves die where the water ends
                _h[i] = Math.Clamp(_spare[i] + _v[i] * Tick, -limit, limit) * (0.86f + 0.14f * open);
                _foam[i] *= fade;
            }
        // it is never quite still
        for (int n = 0; n < 2; n++)
        {
            float a = Rand(0f, Tau), r = Reach * Sqrt(Rand());
            Strike(_aura.Root.X + Cos(a) * r, _aura.Root.Z + Sin(a) * r, Rand(0.3f, 0.7f), Rand(-1f, 1f) * 0.24f * (1f - 0.7f * thick), 0f);
        }
    }

    // ---- streams ----

    void Open()
    {
        if (Now < _nextSpout) return;
        int live = 0, free = -1;
        for (int i = 0; i < _spouts.Length; i++) if (_spouts[i].On) { if (!_spouts[i].Closing) live++; } else free = i;
        if (live >= _target || free < 0) return;

        bool first = _opened < 2;
        float roll = Rand();
        int kind = first || roll < 0.30f ? 0 : roll < 0.72f ? 1 : 2;
        var view = _aura.View;
        Vector3 ahead = new(view.Forward.X, 0f, view.Forward.Z);
        ahead = ahead.LengthSquared() > 1e-4f ? Vector3.Normalize(ahead) : Vector3.UnitZ;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            // round the character, mostly where the camera looks, and never between it and them
            float side = first ? (_opened == 0 ? 1f : -1f) : Rand() < 0.5f ? -1f : 1f;
            float turn = side * (first ? Rand(0.6f, 1.2f) : Rand(0.25f, 2.3f)), away = Rand(first ? 2.4f : 1.9f, 6.0f);
            float a = Atan2(ahead.X, ahead.Z) + turn;
            Vector3 foot = _aura.Ahead(1f) + new Vector3(Sin(a), 0f, Cos(a)) * away;
            if (InTheWay(foot, kind == 0 ? 1.2f : 0.8f)) continue;
            foot.Y = Find(foot.X, foot.Z, out int cell, out _, out _) ? _ground[cell] : _own;
            float tilt = Rand(0f, Tau), throwSpeed = kind == 0 ? Rand(0.2f, 0.9f) : kind == 1 ? Rand(0.5f, 2.0f) : Rand(1.6f, 3.6f);
            Vector3 aim = new(Cos(tilt) * throwSpeed, -(kind == 0 ? Rand(1.5f, 2.4f) : Rand(0.4f, 1.6f)), Sin(tilt) * throwSpeed);
            float high = Rand(5.2f, 6.6f), fall = (aim.Y + Sqrt(aim.Y * aim.Y + 2f * G * high)) / G;
            _spouts[free] = new()
            {
                On = true, Kind = kind, Born = Now, Seed = _f.Seed + ++_opened * 977, Aim = aim, Fall = fall,
                Source = foot + new Vector3(-aim.X * fall, high, -aim.Z * fall),
                Radius = kind == 0 ? Rand(0.15f, 0.24f) : kind == 1 ? Rand(0.065f, 0.105f) : Rand(0.028f, 0.042f),
                Life = kind == 0 ? Rand(7f, 13f) : kind == 1 ? Rand(4f, 9f) : Rand(2f, 5f),
                Base = Rand(0.7f, 1f), Gush = Rand(0.6f, 1.3f), Wander = kind == 0 ? 0.12f : kind == 1 ? 0.25f : 0.45f, Phase = Rand(0f, 50f),
            };
            Array.Clear(_past, free * History, History);
            break;
        }
        _nextSpout = Now + (_opened < 3 ? Rand(0.05f, 0.25f) : Now < 2.5f ? Rand(0.2f, 0.6f) : Rand(0.7f, 2.0f));
    }

    bool InTheWay(Vector3 foot, float room)
    {
        Vector2 p = new(foot.X, foot.Z), a = new(_aura.Root.X, _aura.Root.Z), b = new(_aura.View.Eye.X, _aura.View.Eye.Z), ab = b - a;
        float t = Saturate(Vector2.Dot(p - a, ab) / Max(ab.LengthSquared(), 1e-3f)) * 1.15f;
        if (Vector2.Distance(p, a + ab * t) < room || Vector2.Distance(p, b) < 3f) return true;
        foreach (ref readonly var s in _spouts.AsSpan())
            if (s.On && Vector2.Distance(p, new(s.Source.X + s.Aim.X * s.Fall, s.Source.Z + s.Aim.Z * s.Fall)) < 1.5f) return true;
        return false;
    }

    ref Vector4 Past(int spout, long tick) => ref _past[spout * History + (int)(tick & (History - 1))];

    /// Where the water is that left spout i `age` seconds ago, how it moves, and how strongly it flowed as it left.
    Vector3 Along(int i, float now, float age, out Vector3 way, out float flow)
    {
        ref readonly Spout s = ref _spouts[i];
        float at = (now - age) / Tick; long k = (long)Floor(at);
        flow = 0f; way = s.Aim;
        if (at > 0f && k < _tick && _tick - k < History - 2) { Vector4 q = Vector4.Lerp(Past(i, k), Past(i, k + 1), at - k); way = new(q.X, q.Y, q.Z); flow = q.W; }
        else if (at > 0f && k >= _tick) { Vector4 q = Past(i, _tick); way = new(q.X, q.Y, q.Z); flow = q.W; }
        Vector3 p = s.Source + way * age - new Vector3(0f, 0.5f * G * age * age, 0f);
        way.Y -= G * age;
        return p;
    }

    void Pour(int i, float gone)
    {
        ref Spout s = ref _spouts[i];
        if (!s.On) return;
        float age = Now - s.Born;
        Vector3 foot = s.Source + s.Aim * s.Fall; foot.Y = _own;
        if (!s.Closing && (age > s.Life || gone > 0.02f || _aura.Passed(foot, 6.5f) || InSight(foot))) { s.Closing = true; s.Life = Min(s.Life, age); }
        float over = age - s.Life;
        if (s.Closing && over > 1.1f + s.Fall) { s.On = false; return; }

        // it bursts out, runs unevenly, and at the end sputters
        float flow = s.Base * Smooth(age / 0.10f) * (1f + s.Gush * Exp(-age / 0.7f)) * (1f + 0.14f * Sin(age * 1.1f + s.Phase) + 0.22f * Noise.Value(age * 6f + s.Phase, 2.3f));
        if (s.Closing) flow *= Saturate(1f - over / 1.1f) * (0.35f + 0.65f * Smooth(0.2f, 0.7f, 0.5f + 0.5f * Sin(over * 21f + s.Phase)));
        Vector3 aim = s.Aim + new Vector3(Noise.Value(age * 0.9f + s.Phase, 7.1f), 0f, Noise.Value(age * 0.8f + s.Phase, 11.9f)) * s.Wander;
        Past(i, _tick) = new(aim, Max(0f, flow));

        // where it lands
        Vector3 hit = Along(i, Now, s.Fall, out Vector3 way, out float landing);
        if (landing < 0.03f || !Surface(hit, out float y, out bool water)) return;
        hit += way * ((hit.Y - y) / Max(-way.Y, 1f)); hit.Y = y;
        float r = s.Radius * Sqrt(landing), size = r / 0.2f, thin = 1f - _liquid.Phys.Viscosity;
        if (water)
        {
            // it beats on the water, and each beat goes out as a ring
            Strike(hit.X, hit.Z, r * 1.1f + 0.10f, -(0.05f + 0.13f * Min(size, 1.4f)) * (0.3f + 0.8f * Rand() + 1.3f * Max(0f, Sin(Tau * 1.9f * Now + s.Phase))), Tick * (1.0f + 1.5f * size));
            float a = Rand(0f, Tau), o = r + 0.18f;
            Strike(hit.X + Cos(a) * o, hit.Z + Sin(a) * o, 0.16f, Rand(-0.6f, 1f) * (0.10f + 0.30f * size), Tick * 1.2f);
        }
        s.Spray += Tick * thin * (s.Kind == 0 ? 46f : s.Kind == 1 ? 24f : 9f) * Min(landing, 1.5f);
        for (; s.Spray >= 1f; s.Spray -= 1f) Splash(hit, r, 1f + 0.5f * size);
        if (s.Kind < 2 && Now >= s.NextCrown)
        {
            bool started = s.NextCrown == 0f;
            Throw(hit, r * 1.15f + 0.04f, (started ? 0.52f : Rand(0.20f, 0.36f)) * (0.55f + 0.5f * Min(size, 1.4f)) * (0.4f + 0.6f * thin), started ? 0.55f : Rand(0.34f, 0.46f));
            if (started) for (int n = 0; n < 16 * thin; n++) Splash(hit, r, 1.7f);
            s.NextCrown = Now + (s.Kind == 0 ? Rand(0.16f, 0.30f) : Rand(0.35f, 0.7f));
        }
    }

    /// A stream the camera has swung round to, so that it would hang right in front of the lens.
    bool InSight(Vector3 foot) => Vector2.Distance(new(foot.X, foot.Z), new(_aura.View.Eye.X, _aura.View.Eye.Z)) < 1.2f;

    // ---- drops and crowns ----

    void Add(Vector3 at, Vector3 way, float r, bool fat = false) { if (_dropCount < MaxDrops) _drops[_dropCount++] = new() { At = at, Way = way, R = r, Fat = fat }; }

    void Splash(Vector3 at, float from, float force)
    {
        float a = Rand(0f, Tau), u = Rand();
        at.Y = Max(at.Y, (Find(at.X, at.Z, out int cell, out _, out _) ? _ground[cell] : _own) + _level);   // off the rim of the hollow, not out of the bottom of it
        Vector3 o = new(Cos(a), 0f, Sin(a));
        Add(at + o * from * Rand(0.7f, 1.3f) + new Vector3(0f, 0.03f, 0f), o * (Rand(0.35f, 1.5f) * force) + new Vector3(0f, Rand(1.0f, 2.7f) * force, 0f), 0.008f + 0.026f * u * u * u);
    }

    void Throw(Vector3 at, float r, float height, float life) { if (_crownCount < MaxCrowns) _crowns[_crownCount++] = new() { At = at, R = r, Height = height, Life = life, Seed = (int)(_rng & 1023) }; }

    /// Fat drops out of the same air, one here and one there.
    void Rain()
    {
        _rain += Tick * 9f;
        for (; _rain >= 1f; _rain -= 1f)
        {
            float a = Rand(0f, Tau), r = 7f * Sqrt(Rand());
            Vector3 at = _aura.Ahead(0.6f) + new Vector3(Cos(a) * r, 5.5f, Sin(a) * r);
            if (Vector2.Distance(new(at.X, at.Z), new(_aura.View.Eye.X, _aura.View.Eye.Z)) > 1f) Add(at, new(0f, -3f, 0f), Rand(0.015f, 0.034f), fat: true);
        }
    }

    void Fall()
    {
        int kept = 0, count = _dropCount;
        for (int i = 0; i < count; i++)
        {
            Drop d = _drops[i];
            d.Way.Y -= G * Tick;
            d.At += d.Way * Tick;
            if (!Surface(d.At, out float y, out bool water)) continue;
            if (d.Way.Y < 0f && d.At.Y < y)
            {
                if (!water) continue;
                float hard = d.R * 40f * Min(-d.Way.Y / 6f, 1.5f);
                Strike(d.At.X, d.At.Z, 0.12f + d.R * 2f, -0.42f * hard, 0.10f * hard);
                if (d.Fat && d.R > 0.022f) Throw(d.At with { Y = y }, d.R * 1.7f, d.R * 5f, 0.32f);
                continue;
            }
            _drops[kept++] = d;
        }
        _dropCount = kept;
    }

    /// Wading: a foot shoves the water before it, leaves a hollow behind it, and splashes as it goes in and out.
    void Feet(float dt)
    {
        if (_aura.View.Body is not { } body || dt < 1e-4f) return;
        for (int k = 0; k < 2; k++)
        {
            Vector3 at = body[k == 0 ? Joint.FootL : Joint.FootR], way = (at - _feet[k]) / dt;
            _feet[k] = at;
            if (!Surface(at, out float y, out bool water) || way.Length() > 25f) { _wet[k] = false; continue; }
            bool under = water && at.Y < y;
            Vector3 flat = new(way.X, 0f, way.Z); float speed = Min(flat.Length(), 9f);
            if (under && speed > 0.3f)
            {
                Vector3 d = Vector3.Normalize(flat); float push = Min(speed, 5f) * Min(dt, 0.05f);
                Strike(at.X + d.X * 0.16f, at.Z + d.Z * 0.16f, 0.15f, 2.6f * push, 1.3f * push);
                Strike(at.X - d.X * 0.16f, at.Z - d.Z * 0.16f, 0.17f, -2.6f * push, 0.9f * push);
                if (speed > 1.2f && Rand() < speed * 5f * dt)
                    Add(new Vector3(at.X, y + 0.02f, at.Z) + d * 0.12f, d * (speed * Rand(0.3f, 0.7f)) + new Vector3(Rand(-0.7f, 0.7f), Rand(0.8f, 2.2f), Rand(-0.7f, 0.7f)), Rand(0.008f, 0.026f));
            }
            if (under != _wet[k])
            {
                float hard = Min(way.Length() / 4f, 1.6f);
                Strike(at.X, at.Z, 0.2f, (under ? -0.55f : 0.35f) * hard, 0.35f * hard);
                for (int n = 0; n < 9f * hard; n++) Splash(new(at.X, y, at.Z), 0.09f, 0.5f + 0.55f * hard);
                if (under && hard > 0.7f) Throw(new(at.X, y, at.Z), 0.12f, 0.16f * hard, 0.4f);
                _wet[k] = under;
            }
        }
    }

    float _dripping;
    /// Soaked to the skin: it runs off their hair, elbows and hands.
    void Drip(float dt)
    {
        if (_aura.View.Body is not { } body || _f.Leave > 0.7f) return;
        _dripping += dt * 22f * Smooth(_f.Age / 1.5f) * (1f - 0.8f * _liquid.Phys.Viscosity) * (1f - _f.Leave);
        for (; _dripping >= 1f; _dripping -= 1f)
        {
            float roll = Rand();
            Joint j = roll < 0.24f ? Joint.HandL : roll < 0.48f ? Joint.HandR : roll < 0.60f ? Joint.ElbowL : roll < 0.72f ? Joint.ElbowR : roll < 0.88f ? Joint.Head : Joint.Pelvis;
            float a = Rand(0f, Tau), wide = (j == Joint.Head ? 0.13f : j == Joint.Pelvis ? 0.15f : 0.05f) * body.Scale;
            Add(body[j] + new Vector3(Cos(a) * wide, -0.04f, Sin(a) * wide), new(Cos(a) * 0.12f, 0f, Sin(a) * 0.12f), Rand(0.006f, 0.015f));
        }
    }

    // ================================================================ drawing

    readonly Vector4[] _rows = new Vector4[SpoutRows * 2];

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx || _aura is not { On: true }) return;
        // the water runs off by itself; what fades is only the last of it
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = Saturate(strength * alpha * ctx.Alpha) * (1f - Smooth(0.80f, 0.98f, _f.Leave));
        if (a <= 0.004f) return;
        var look = _liquid.Look;
        Vector3 thin = look.Thin, deep = look.Deep;
        if (_f.Color is { } own)
        {
            Vector3 c = new Vector3(own.X, own.Y, own.Z); c *= c;
            thin = Vector3.Lerp(thin, c * 0.85f + new Vector3(0.04f), 0.9f); deep = Vector3.Lerp(deep, c * 0.12f, 0.9f);
        }
        if (!fx.BeginWater(new((_ox) * Cell, (_oz) * Cell), Cell, _own, _level, a, thin, deep, look.Opacity, _liquid.Phys.Viscosity)) return;
        var grid = fx.WaterGrid;
        for (int i = 0; i < grid.Length; i++) grid[i] = new(_top[i] - _own, _fill[i], _foam[i], _ground[i] - _own);

        float now = Now + _left;
        for (int i = 0; i < _spouts.Length; i++)
        {
            ref readonly Spout s = ref _spouts[i];
            if (!s.On) continue;
            float last = s.Fall + 0.06f, start = Sqrt(s.Aim.X * s.Aim.X + s.Aim.Z * s.Aim.Z + s.Aim.Y * s.Aim.Y) + 0.8f, period = Math.Clamp(s.Radius * 1.5f, 0.05f, 0.14f), most = 0f;
            for (int k = 0; k < SpoutRows; k++)
            {
                float age = last * k / (SpoutRows - 1f), left = now - age;
                Vector3 p = Along(i, now, age, out Vector3 way, out float flow);
                float speed = way.Length(), r = s.Radius * Sqrt(flow) * Sqrt(start / Max(speed, start)) * Smooth(0f, 0.16f, age + 0.03f);
                // ripples close on a thin stream until it is a string of beads; a thick one only lumps
                float neck = Min(0.96f, 0.05f * Exp(Min(age * 0.11f / s.Radius, 6f))) * (1f - 0.8f * _liquid.Phys.Viscosity);
                r *= Sqrt(Max(0f, 1f - neck * Cos(Tau * left / period))) * (1f + 0.16f * Noise.Value(left * 8f + s.Phase, 4.4f));
                r *= 1f + 0.45f * Smooth(0.10f, 0f, s.Fall - age);        // it spreads as it goes in
                most = Max(most, r);
                _rows[k * 2] = new(p, r); _rows[k * 2 + 1] = new(way, left);
            }
            if (most > 0.004f) fx.WaterStream(_rows, a, (s.Seed & 1023) * 0.0137f, s.Radius);
        }
        for (int i = 0; i < _crownCount; i++) { ref readonly var c = ref _crowns[i]; fx.WaterCrown(c.At, c.R, c.Height, c.Age / c.Life, (c.Seed & 1023) * 0.0137f); }
        for (int i = 0; i < _dropCount; i++) fx.WaterDrop(_drops[i].At + _drops[i].Way * _left, _drops[i].Way, _drops[i].R);
        fx.EndWater();
        fx.PlaceMeshes();
        Glass.Render(fx, a, _f.Leave, _f.Seed, thin, look.Opacity, _liquid.Phys.Viscosity);
    }
}

/// Draws a Flood; any other region is a plain wash of its tint (the flash as the water arrives).
internal sealed class RegionFlood : RegionMaterial<Flood>
{
    public override string Name => "region.flood";
    protected override void Draw(Flood state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
