using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

/// Bind in the world. When it strikes a noose opens right under the character, and has them. Once they are out of it others lie here and there on the ground, each with its rope
/// running into a hole beside it; they are sown as Disease's holes are, a fifth as thickly. Whoever puts a
/// foot in one is caught: it snaps shut on the ankle, a bent pole springs up out of the hole with the rope over its end, and they are strung up by whatever the rope then has,
/// a foot, a wrist, an arm and a leg or all four, until it slips. The others go back into the ground meanwhile, and others lie elsewhere afterwards.
/// When the debuff runs out the one that has them holds on, and the others lie there for a while yet (BindEffect).
/// It says what it has hold of in EffectScene.Hold, which the host may pose the character by. RegionSnares draws it.
internal sealed class Snares : IRegionState
{
    /// Yalms: one snare to a square of ground this wide (Infestation's are 2.25), out to this far from the character, and none so near where the debuff struck.
    const float Cell = 5.2f, Far = 11f, Haven = 2.6f;
    const int Most = 40, Round_ = 30, Tail = 11;
    const float Ring = 0.34f, Thick = 0.0165f, HoleOff = 0.52f;
    /// Seconds from being let go until another can catch them.
    const float Rest = 6.5f;
    const float LetSeconds = 1.9f;
    const float LastHold = Captivity.LastHold;
    readonly Barren _barren = new();

    sealed class Snare
    {
        public bool On, Spent;
        public int X, Z, Seed, Asked;
        public Vector3 Foot, Hole;
        public float Born, Left;
        public readonly float[] Ground = new float[5];       // under the four sides of the noose, and the hole
    }

    enum Stage : byte { None, Snag, Hang, Let }

    readonly Snare[] _snares = new Snare[Most];
    WorldAura _aura = null!;
    CastFrame _f;
    Vector3 _root, _struck;
    int _seed;
    float _since, _strength, _rested, _scale = 1f;

    // the one that has them
    Stage _stage;
    Snare _by = null!;
    int _ankle, _mask, _catches;
    /// It may haul them up; else the noose only snags an ankle, tugs, and slips off.
    bool _keeps;
    /// The debuff has only just struck: one is to open right under them, and until it has had them, or cannot, there are no others.
    bool _strike;
    Snare? _under; float _tryAt, _tried;
    /// Seconds from when it opens until it snaps shut; and that no place for it is found before it is given up.
    const float Opens = 0.55f, GiveUp = 3f;
    /// Whoever still gets up from the last fall has no foot in it yet, and hauled up from there would swing into the pole. For those who sit or lie by choice it does not wait longer than this.
    const float Patience = 5f;
    const float TugSeconds = 0.85f, Never = 1e9f;
    float _at, _lift, _ends, _let, _tall, _arrive;
    bool _escaped;
    Vector3 _stood, _tip, _bow, _loose, _looseWas;
    readonly Vector3[] _mid = new Vector3[4], _axis = new Vector3[4], _to = new Vector3[4];
    readonly float[] _girth = new float[4];
    // which side of its limb each knot is on, and which way up the knots and the ropes between them are: carried on from frame to frame, or they would jump about whenever a limb
    // hangs in line with its rope, where neither can be told from how they lie
    readonly Vector3[] _side = new Vector3[4], _frame = new Vector3[11];
    const int NodeKnot = 4, LooseKnot = 5, FirstSpan = 6, MainSpan = 10;

    readonly Vector3[] _line = new Vector3[160];
    readonly float[] _wide = new float[160];
    static readonly LimbSkinProfile Shin = LimbSkinProfile.Shin(), Forearm = LimbSkinProfile.Forearm();

    /// For the viewer and the tests: the snares catch these limbs (0 or less: whichever).
    internal static int Set = -1;
    /// For the viewer: which way each limb's knot lies from the middle of the limb, and which way up each knot is (four limbs, the gathering, the empty noose); zero where there is none.
    internal readonly (Vector3 Axis, Vector3 Way, float Over)[] Probe = new (Vector3, Vector3, float)[4];      // the limb, the rope from its knot, and how far below the end of the pole that is
    internal Vector3 NodeWay = Vector3.UnitY;
    internal readonly Vector3[] TopWay = new Vector3[4], KnotUp = new Vector3[6];
    /// It may keep whom it has caught, and does not only tug at them.
    internal bool Keeps => _keeps;
    internal bool Caught => _stage is Stage.Snag or Stage.Hang;
    /// The pole is up, whether they still hang from it or not.
    internal bool Up => _stage != Stage.None;
    internal int Mask => _stage == Stage.Hang ? _mask : 0;
    internal int Lying { get { int n = 0; foreach (var s in _snares) if (s.On) n++; return n; } }

    public Snares() { for (int i = 0; i < Most; i++) _snares[i] = new(); }

    /// The debuff strikes, or strikes again. Whoever hangs already has nothing more to fear.
    public void Strike() { _strike = true; _under = null; _tryAt = _tried = 0f; }

    /// over: all that is left goes back into the ground now.
    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float strength, bool over)
    {
        _f = f; _aura = aura; _strength = strength;
        if (f.Fresh || Vector3.Distance(aura.Root, _root) > 30f)
        {
            _seed = f.Seed; _since = f.Age; _struck = aura.Root; _stage = Stage.None; _rested = 0f; _catches = 0;
            foreach (var s in _snares) s.On = false; _barren.Clear(); _under = null;
            aura.View.MeasureLimbs?.Invoke();
        }
        _root = aura.Root;
        if (aura.View.Body is not { } b) return;
        _scale = b.Scale;
        var hold = scene.Hold; _keeps = scene.Keeps; _escaped = scene.Escaped;
        if (Caught || f.Leaving) _strike = false;
        if (!over && _stage == Stage.None) { if (_strike) Ambush(b, hold); else Sow(); }
        foreach (var s in _snares)
        {
            if (!s.On) continue;
            if (s.Left == 0f && s != Held && (Flat(s.Foot, _root) > Far + 2.5f || over && f.Leave > Lerp(0.05f, 0.45f, Hash01(s.Seed + 9)))) s.Left = f.Age;
            if (s.Left > 0f && f.Age > s.Left + 0.9f) { s.On = false; continue; }
            // the ground is asked about at one place a frame, in turn
            int k = s.Asked++ % 5; if (s.Asked < 6 || s.Asked % 40 < 5) s.Ground[k] = aura.View.GroundBy(k == 4 ? s.Hole : s.Foot + Side(k) * Ring) ?? s.Ground[k];
        }
        if (_stage == Stage.None && !_strike && !over && f.Age > _rested && !hold.Any) Watch(b);
        if (_stage != Stage.None) Hang(b, hold);
    }

    Snare? Held => _stage == Stage.None ? null : _by;
    static Vector3 Side(int k) => k switch { 0 => Vector3.UnitX, 1 => Vector3.UnitZ, 2 => -Vector3.UnitX, _ => -Vector3.UnitZ };
    static float Flat(Vector3 a, Vector3 b) { a.Y = b.Y = 0f; return Vector3.Distance(a, b); }

    // ---- where they lie ----

    void Sow()
    {
        Vector3 middle = Vector3.Lerp(_root, _aura.Ahead(1f) with { Y = _root.Y }, 0.6f);
        int cx = (int)Floor(middle.X / Cell), cz = (int)Floor(middle.Z / Cell), span = (int)Ceiling(Far / Cell);
        bool first = _f.Age < _since + 0.1f;
        for (int x = cx - span; x <= cx + span; x++)
            for (int z = cz - span; z <= cz + span; z++)
            {
                int s = (_seed + x * 73856093 + z * 19349663) | 1;
                if (Hash01(s) > 0.90f) continue;
                Vector3 foot = new((x + HashRange(s + 1, 0.12f, 0.88f)) * Cell, _root.Y, (z + HashRange(s + 2, 0.12f, 0.88f)) * Cell);
                float away = Vector3.Distance(foot, middle);
                if (away > Far || Flat(foot, _struck) < Haven || _barren.Has(x, z, _root.Y)) continue;
                bool sown = false; foreach (var n in _snares) if (n.On && n.X == x && n.Z == z) { sown = true; break; }
                if (!sown && !Plant(x, z, foot, s, _f.Age + (first ? 0.35f + away * 0.09f + 0.35f * Hash01(s + 3) : 0.45f * Hash01(s + 3)))) return;
            }
    }

    /// False when there are as many as there may be. Where the ground cannot take one, none is laid.
    bool Plant(int x, int z, Vector3 foot, int s, float born)
    {
        Snare? n = null; foreach (var q in _snares) if (!q.On) { n = q; break; }
        if (n == null) return false;
        if (_aura.View.Solid(foot, Ring) is not { } floor) { _barren.Add(x, z, _root.Y); return true; }
        foot.Y = floor;
        // the pole is not to come up between the character and the camera
        Vector3 eye = _aura.View.Eye - _root; eye.Y = 0f; eye = eye.LengthSquared() > 0.01f ? Vector3.Normalize(eye) : default;
        float turn = Hash01(s + 4) * Tau;
        Vector3 Out(float a) => foot + new Vector3(Cos(a), 0f, Sin(a)) * (Ring + HoleOff);
        for (int k = 1; k < 8 && (Cos(turn) * eye.X + Sin(turn) * eye.Z > 0.25f || _aura.View.Solid(Out(turn), 0.12f) == null); k++) turn = Hash01(s + 4 + k * 41) * Tau;
        if (_aura.View.Solid(Out(turn), 0.12f) is not { } under) { _barren.Add(x, z, _root.Y); return true; }
        n.On = true; n.Spent = false; n.X = x; n.Z = z; n.Seed = s; n.Asked = 0; n.Born = born; n.Left = 0f; n.Foot = foot;
        n.Hole = Out(turn) with { Y = under };
        Array.Fill(n.Ground, foot.Y); n.Ground[4] = under;
        return true;
    }

    // ---- being caught ----

    /// The one that opens right under them. Who can be kept stands still for the moment it takes (bound by the game they do anyway); who has got away all the same, in a jump say, has it open under them again.
    void Ambush(BodyPose b, BodyHold hold)
    {
        if (_escaped || hold.Any) return;      // not on their feet, or something else has them
        if (_under is { On: true, Left: 0f } s)
        {
            if (_keeps) hold.Stops = true;
            if (_f.Age < s.Born + Opens) return;
            if (Flat(s.Foot, _root) < 0.8f && Abs(s.Foot.Y - _root.Y) < 0.5f)
            {
                int near = Flat(b[Joint.FootL], s.Foot) <= Flat(b[Joint.FootR], s.Foot) ? 2 : 3;
                if (_f.Age < s.Born + Patience && !InIt(b[near == 2 ? Joint.FootL : Joint.FootR], s, 0.15f)) return;
                Catch(s, near, b); _strike = false; return;
            }
            s.Left = _f.Age; _under = null;
            if (!_keeps) { _strike = false; return; }
        }
        if ((_tried += _f.Dt) > GiveUp) { _strike = false; return; }
        if (_f.Age < _tryAt) return;
        _tryAt = _f.Age + 0.15f;
        Vector3 at = _root;      // no nearer to either foot: the pole would come up against the tallest
        if (_aura.View.Solid(at, Ring) is not { } floor || Abs(floor - _root.Y) > 0.35f) return;
        int seed = unchecked(_seed + _catches * 7919 + (int)(_f.Age * 60f)) | 1;
        if (!Plant(int.MinValue, 0, at, seed, _f.Age + 0.05f)) return;
        foreach (var q in _snares) if (q.On && q.X == int.MinValue && q.Seed == seed && q.Left == 0f) _under = q;
    }

    bool InIt(Vector3 foot, Snare s, float beyond) => Flat(foot, s.Foot) <= Ring + beyond && foot.Y - s.Foot.Y <= 0.28f * _scale + 0.05f;

    /// A foot that comes down inside a noose.
    void Watch(BodyPose b)
    {
        foreach (var s in _snares)
        {
            if (!s.On || s.Spent || s.Left > 0f || _f.Age < s.Born + 0.55f || Abs(s.Foot.Y - _root.Y) > 0.5f) continue;
            for (int k = 0; k < 2; k++)
            {
                Vector3 foot = b[k == 0 ? Joint.FootL : Joint.FootR];
                if (!InIt(foot, s, 0.03f)) continue;
                Catch(s, 2 + k, b);
                return;
            }
        }
    }

    void Catch(Snare s, int ankle, BodyPose b)
    {
        int h = unchecked(_seed + ++_catches * 7919 + s.Seed);
        _by = s; s.Spent = true; _ankle = ankle; _stage = Stage.Snag; _at = _f.Age; _stood = _root; _let = 0f; Array.Clear(_side); Array.Clear(_frame);
        // one is enough, and nobody is to learn from up there where the others are
        foreach (var q in _snares) if (q.On && q != s && q.Left == 0f) { if (_f.Age < q.Born) q.On = false; else q.Left = _f.Age + 0.4f * Hash01(q.Seed + 13); }
        float pick = Hash01(h + 1); int foot = 1 << ankle, arm = 1 << (ankle - 2), other = Hash01(h + 2) < 0.5f ? 1 : 2;
        _mask = pick < 0.20f ? 3 : pick < 0.32f ? other : pick < 0.52f ? 12 : pick < 0.70f ? foot : pick < 0.85f ? foot | arm : 15;
        if (Set > 0) _mask = Set;
        // a foot goes straight up; anything else the rope must be flung round first
        _arrive = _mask == foot ? 0f : 0.28f;
        _lift = _at + 0.20f + _arrive; _ends = float.MaxValue;     // it keeps them until they fight free
        if (!_keeps) { _mask = foot; _arrive = 0f; _lift = Never; _ends = _at + TugSeconds; }
        _tall = Max(0.6f, Max(b[Joint.Head].Y - b.Root.Y, Stature(b)));
        for (int i = 0; i < 4; i++) Limb(b, i);
        _tip = s.Hole;
        s.Seed = h | 1;
    }

    /// How high the head is when they stand, by the lengths of the bones: whoever sits or lies when it catches them needs as long a pole.
    static float Stature(BodyPose b)
    {
        float L(Joint p, Joint q) => Vector3.Distance(b[p], b[q]);
        return L(Joint.Head, Joint.Neck) + L(Joint.Neck, Joint.Chest) + L(Joint.Chest, Joint.Pelvis) + 0.5f * (L(Joint.Pelvis, Joint.KneeL) + L(Joint.KneeL, Joint.FootL) + L(Joint.Pelvis, Joint.KneeR) + L(Joint.KneeR, Joint.FootR)) + 0.05f * b.Scale;
    }

    /// Where the rope sits on a limb: the middle of it there, the way it runs, how thick it is.
    void Limb(BodyPose b, int i)
    {
        Vector3 from = b[i switch { 0 => Joint.ElbowL, 1 => Joint.ElbowR, 2 => Joint.KneeL, _ => Joint.KneeR }], to = b[i switch { 0 => Joint.HandL, 1 => Joint.HandR, 2 => Joint.FootL, _ => Joint.FootR }];
        float t = i < 2 ? 0.90f : 0.84f, length = Max(Vector3.Distance(from, to), 0.05f);
        _mid[i] = Vector3.Lerp(from, to, t); _axis[i] = (to - from) / length;
        var skin = _aura.View.Limbs?[i] ?? (i < 2 ? Forearm : Shin); float by = skin.ScaleFor(length, 1f);
        float girth = Max(skin.Deep(t, by), skin.Wide(t, by)) + 0.002f * _scale;
        _girth[i] = _girth[i] <= 0f || _f.Age == _at ? girth : _girth[i] + (girth - _girth[i]) * (1f - Exp(-_f.Dt * 8f));
    }

    void Hang(BodyPose b, BodyHold hold)
    {
        float now = _f.Age, t = now - _at, dt = Min(_f.Dt, 0.05f);
        for (int i = 0; i < 4; i++) Limb(b, i);
        Spring(t, dt);
        if (_stage == Stage.Let)
        {
            // the empty rope swings from the end of the pole, and then all of it goes back down
            Vector3 v = (_loose - _looseWas) * Exp(-dt * 0.9f); _looseWas = _loose; _loose += v + new Vector3(0f, -9.8f * dt * dt, 0f);
            Vector3 d = _loose - _tip; float most = 0.95f * _scale, l = d.Length(); if (l > most) _loose = _tip + d * (most / l);
            _loose.Y = Max(_loose.Y, _by.Ground[4] + 0.02f);
            if (now > _let + LetSeconds) { _stage = Stage.None; _by.On = false; Shift(); }
            return;
        }
        if (_stage == Stage.Snag && now >= _lift) _stage = Stage.Hang;
        bool lost = Flat(_root, _stood) > 1.6f || Abs(_root.Y - _stood.Y) > 1.5f;       // carried off: knocked back, or moved by the game
        if (now > _ends || lost || _lift < Never && (_escaped || !_keeps) || _f.Leaving && _f.Leave > LastHold)
        {
            _stage = Stage.Let; _let = now; _rested = now + Rest; _loose = _looseWas = Gather(); _loose += new Vector3(Hash01(_by.Seed) - 0.5f, 0f, Hash01(_by.Seed + 1) - 0.5f) * 0.03f;
            return;
        }
        // nothing else has them while they hang here
        Array.Clear(hold.Limbs);
        hold.Strength = _strength; if (_keeps) hold.Slows = hold.Stops = true;
        if (_stage == Stage.Snag)
        {
            float jerk = Smooth(Saturate(t / 0.14f)); Vector3 way = _by.Hole - _mid[_ankle]; way.Y = 0f;
            hold.Take = HoldTake.Haul; hold.Balance = 1f;
            hold.Limbs[_ankle] = new LimbPull { Held = true, Root = _by.Hole, Pull = (TentaclePoseMath.NormalizeOr(way, Vector3.Zero) * 0.08f + new Vector3(0f, 0.17f, 0f)) * (jerk * _scale) };
            // what the rope is flung round next feels it before it is hauled up
            if (now > _lift - 0.16f) for (int i = 0; i < 4; i++) if (i != _ankle && (_mask >> i & 1) != 0) hold.Limbs[i] = new LimbPull { Held = true, Root = _tip, Pull = new Vector3(0f, 0.05f, 0f) * _scale };
            return;
        }
        hold.Take = HoldTake.Hang; hold.Choice = _by.Seed & 0xFFFF;
        for (int i = 0; i < 4; i++) if ((_mask >> i & 1) != 0) hold.Limbs[i] = new LimbPull { Held = true, Root = _tip };
    }

    /// They are free: from here on the snares lie in other places, and none right by them.
    void Shift() { _seed = unchecked(_seed * 31 + 104729 * _catches); _since = _f.Age; _struck = _root; }

    /// How high the pole goes: over the body, and clear of what hangs from it. They are lifted off the ground by as much whatever their size, so by a wrist it is longest for its size on the smallest. Not longer by all of HungHigher, which looks too tall: the rope is shorter instead, but for the smallest, who have none to spare.
    float Reach() => HauledBody.HungHigher - 0.20f * Saturate((_tall - 0.9f) / 0.6f) + Max(_tall * 1.86f, _mask switch { 1 or 2 => 0.60f + _tall * 1.64f, 3 => 0.50f + _tall * 1.64f, 4 or 8 or 12 => 0.48f + _tall * 1.46f, 15 => 1.00f + _tall * 1.10f, _ => 0f });

    /// The pole: whipped up out of the hole, over the character and past, and settling; dipping as it takes their weight; and back down when it is done.
    void Spring(float t, float dt)
    {
        float x = Max(0f, t - 0.07f), up = Saturate(1f - Exp(-x * 9f) * Cos(x * 11f)) + Min(0f, 0f), over = 1f - Exp(-x * 9f) * Cos(x * 11f);
        float gone = _stage == Stage.Let ? Smooth(Saturate((_f.Age - _let - 0.75f) / 0.95f)) : 0f, load = _f.Age - _lift;
        float dip = _stage == Stage.Let ? 0.17f * Exp(-(_f.Age - _let) * 5f) * Cos((_f.Age - _let) * 17f) : load > 0f ? 0.17f * (1f - Exp(-load * 2.2f)) + 0.07f * Exp(-load * 1.3f) * Sin(load * 6.5f) : 0f;
        Vector3 foot = _by.Hole with { Y = _by.Ground[4] }, way = TentaclePoseMath.NormalizeOr((_stood - foot) with { Y = 0f }, Vector3.UnitX);
        Vector3 full = _stood with { Y = foot.Y + Reach() - dip * _scale } + way * (0.05f * (over - 1f));
        full += new Vector3(Sin(_f.Age * 1.1f + _by.Seed % 7), 0f, Cos(_f.Age * 0.87f + _by.Seed % 5)) * (0.025f * _scale);
        float e = Lerp(over, 0f, gone);
        _tip = Vector3.Lerp(foot + way * 0.05f, full, e) - way * (0.45f * Sin(PI * Saturate(e)) * _scale);
        if (gone > 0f) _tip.Y -= 0.12f * gone;
        _bow = way;
    }

    /// Where the ropes from the limbs come together, under the end of the pole. Never close under it: what rope is left above would whip about, and turn the knot.
    Vector3 Gather()
    {
        Vector3 sum = Vector3.Zero; float top = -1e9f; int n = 0;
        for (int i = 0; i < 4; i++) if ((_mask >> i & 1) != 0) { sum += _mid[i]; top = Max(top, _mid[i].Y); n++; }
        sum /= Math.Max(n, 1); float spread = 0f;
        for (int i = 0; i < 4; i++) if ((_mask >> i & 1) != 0) spread = Max(spread, Vector3.Distance(_mid[i], sum));
        Vector3 at = sum with { Y = top + Min((0.16f + 0.9f * spread) * _scale, Max(0.08f * _scale, 0.45f * (_tip.Y - top))) }, line = TentaclePoseMath.NormalizeOr(_tip - at, Vector3.UnitY);
        return at + line * 0.02f;
    }

    // ---- what is drawn ----

    uint _tint; bool _tinted;

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx || _aura is not { On: true }) return;
        float a = _strength * Saturate(alpha * ctx.Alpha) * (1f - Smooth(Saturate((_f.Leave - 0.95f) / 0.05f)));
        if (a <= 0.004f) return;
        _tinted = _f.Color.HasValue; _tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        foreach (var s in _snares) if (s.On && _f.Age >= s.Born && s != Held) Lie(fx, s, a);
        if (_stage != Stage.None) Strung(fx, a);
        fx.PlaceMeshes();
        if (_stage != Stage.None) Dust(fx, a);
    }

    void Rope(FxBatch fx, int n, float a, Vector3 side, float ground, int seed, bool wood = false)
        => fx.Cord(_line.AsSpan(0, n), _wide.AsSpan(0, n), default, default, side, false, wood, wood ? 0 : (seed & 7) == 0 ? 1 : 0, a, ground, wood ? 0xFFFFFFFF : _tint, _tinted && !wood, 0xFFFFFFFF, seed);      // a colour is for the rope: the pole stays wood

    float Under(Snare s, Vector3 off)
    {
        float x = off.X / Ring, z = off.Z / Ring, mid = (s.Ground[0] + s.Ground[1] + s.Ground[2] + s.Ground[3]) * 0.25f;
        return mid + 0.5f * x * (s.Ground[0] - s.Ground[2]) + 0.5f * z * (s.Ground[1] - s.Ground[3]);
    }

    /// A noose on the ground: from its knot round and back, and off down the hole.
    void Lie(FxBatch fx, Snare s, float a)
    {
        float age = _f.Age - s.Born, out_ = Smooth(Saturate(age / 0.5f)) * (s.Left > 0f ? 1f - Smooth(Saturate((_f.Age - s.Left) / 0.8f)) : 1f), r = Thick;
        Vector3 way = TentaclePoseMath.NormalizeOr((s.Hole - s.Foot) with { Y = 0f }, Vector3.UnitX), hole = s.Hole with { Y = s.Ground[4] };
        float from = Atan2(way.Z, way.X); int n = 0;
        // what is farthest from the hole comes out of it first
        Vector3 Out(Vector3 p, float far) { float e = Smooth(Saturate(out_ * 1.7f - 0.7f * (1f - far))); return Vector3.Lerp(hole - new Vector3(0f, 0.10f, 0f), p, e) + new Vector3(0f, 0.22f * Sin(PI * e) * (out_ < 1f ? 1f : 0f), 0f); }
        for (int k = 0; k < Round_; k++)
        {
            float u = k / (Round_ - 1f), g = from + u * Tau, reach = Ring * (1f + 0.05f * Sin(g * 2f + s.Seed % 9) + 0.03f * Sin(g * 3f + s.Seed % 5));
            Vector3 off = new Vector3(Cos(g), 0f, Sin(g)) * reach;
            float lift = r * 0.9f + 0.010f * Saturate(Sin(g * 1.5f + s.Seed % 11)) + (k == 0 || k == Round_ - 1 ? r * 1.0f : 0f);
            _wide[n] = r; _line[n++] = Out(new Vector3(s.Foot.X + off.X, Under(s, off) + lift, s.Foot.Z + off.Z), 1f - Abs(u - 0.5f));
        }
        Vector3 knot = _line[n - 1], across = new(-way.Z, 0f, way.X);
        for (int k = 1; k <= Tail; k++)
        {
            float u = k / (float)Tail; Vector3 p = Vector3.Lerp(knot, hole + new Vector3(0f, r, 0f), Min(u * 1.12f, 1f)) + across * (0.055f * Sin(u * 5.2f + s.Seed % 6) * Sin(PI * u));
            if (u > 0.86f) p.Y -= (u - 0.86f) * 1.1f;
            _wide[n] = r; _line[n++] = Out(p, 0.3f * (1f - u));
        }
        Rope(fx, n, a, Vector3.UnitY, s.Foot.Y, s.Seed);
        if (out_ > 0.6f) Knot(fx, knot + way * 0.012f, way, r, a, s.Foot.Y, s.Seed);
        fx.Shackle(hole, 0.085f, a, out_, s.Seed);
    }

    /// Across `way`, as it was a frame ago as nearly as may be.
    Vector3 Steady(int slot, Vector3 way)
    {
        if (slot < 0) return TentaclePoseMath.SafePerpendicular(way);
        Vector3 y = TentaclePoseMath.ProjectOnPlane(_frame[slot], way);
        return _frame[slot] = y.LengthSquared() > 1e-4f ? Vector3.Normalize(y) : TentaclePoseMath.SafePerpendicular(way);
    }

    /// The side of a limb its knot is on. The rope draws it round toward itself, no faster than a wrap would slip, and hardly at all when it runs along the limb.
    Vector3 KnotSide(int limb, Vector3 axis, Vector3 to)
    {
        Vector3 want = TentaclePoseMath.ProjectOnPlane(TentaclePoseMath.NormalizeOr(to, Vector3.UnitY), axis), was = TentaclePoseMath.ProjectOnPlane(_side[limb], axis); float lean = want.Length();
        if (was.LengthSquared() < 1e-4f) return _side[limb] = lean > 0.02f ? want / lean : TentaclePoseMath.SafePerpendicular(axis);
        was = Vector3.Normalize(was);
        if (lean > 0.01f)
        {
            float dt = Min(_f.Dt, 0.05f), grip = Smooth(Saturate((lean - 0.08f) / 0.35f)), angle = Atan2(Vector3.Dot(Vector3.Cross(was, want), axis), Vector3.Dot(was, want));
            float most = 4.5f * grip * dt; was = Vector3.Transform(was, Quaternion.CreateFromAxisAngle(axis, Math.Clamp(angle * (1f - Exp(-dt * 7f)), -most, most)));
        }
        return _side[limb] = was;
    }

    /// The slip knot: three turns of the rope round itself.
    Vector3 Knot(FxBatch fx, Vector3 at, Vector3 way, float r, float a, float ground, int seed, int slot = -1)
    {
        Vector3 y = Steady(slot, way), z = Vector3.Cross(way, y); const int n = 34;
        for (int k = 0; k < n; k++)
        {
            float u = k / (n - 1f), g = u * Tau * 3f; bool end = k is 0 or n - 1;
            _wide[k] = r; _line[k] = at + way * ((u - 0.25f) * 3f * 2.05f * r) + (y * Cos(g) + z * Sin(g)) * (end ? r * 0.6f : r * 1.85f);
        }
        Rope(fx, n, a, way, ground, seed + 3);
        return y;
    }

    /// Turns of rope round a limb, made off toward `to`; open: how far it still stands off, 0 tight.
    Vector3 Coil(FxBatch fx, Vector3 mid, Vector3 axis, Vector3 to, float girth, float turns, float open, float r, float a, int seed, int limb = -1)
    {
        Vector3 y = TentaclePoseMath.ProjectOnPlane(to, axis); y = limb >= 0 ? KnotSide(limb, axis, to) : y.LengthSquared() > 0.02f ? Vector3.Normalize(y) : TentaclePoseMath.SafePerpendicular(axis);
        Vector3 z = Vector3.Cross(axis, y); int n = Math.Clamp((int)(turns * 20f), 20, 90); float reach = girth * (1f + open) + r * 0.80f;
        for (int k = 0; k < n; k++)
        {
            float u = k / (n - 1f), g = u * Tau * turns;
            _wide[k] = r; _line[k] = mid + axis * ((u - 0.5f) * turns * 2.02f * r) + (y * Cos(g) + z * Sin(g)) * (reach * (1f + 0.02f * Sin(g * 2.3f + seed % 7)));
        }
        Rope(fx, n, a, axis, _root.Y, seed);
        return mid + y * (reach + r * 0.4f);
    }

    /// A rope from one place to another, hanging a little when it is longer than it needs to be.
    void Span_(FxBatch fx, Vector3 p, Vector3 q, float sag, float r, float a, int seed, int slot)
    {
        const int n = 14; Vector3 d = q - p;
        for (int k = 0; k < n; k++) { float u = k / (n - 1f); _wide[k] = r; _line[k] = p + d * u - new Vector3(0f, sag * 4f * u * (1f - u), 0f); }
        Rope(fx, n, a, Steady(slot, TentaclePoseMath.NormalizeOr(d, Vector3.UnitY)), _by.Ground[4], seed);
    }

    void Strung(FxBatch fx, float a)
    {
        Array.Clear(TopWay); Array.Clear(KnotUp);
        float now = _f.Age, t = now - _at, r = Thick * Lerp(0.8f, 1f, Saturate(_scale)); Snare s = _by; int seed = s.Seed & 0xFFFFF;
        Vector3 foot = s.Hole with { Y = s.Ground[4] };
        float gone = _stage == Stage.Let ? Smooth(Saturate((now - _let - 0.75f) / 0.95f)) : 0f, broken = 1f - Smooth(Saturate((gone - 0.8f) / 0.2f));

        // the pole
        // it leans away from them as it rises and comes back over the top, by their height: hung lying, their knees and head reach far out
        float clear = 0.45f * _tall * Saturate((_tip.Y - foot.Y) / Max(Reach(), 0.1f)) * (1f - gone);
        int n = 0; Vector3 p1 = foot + new Vector3(0f, (_tip.Y - foot.Y) * 0.62f, 0f) - _bow * (0.30f * _scale + clear), p2 = _tip + new Vector3(0f, 0.20f * _scale * (1f - gone), 0f) - _bow * (0.42f * _scale * (1f - gone) + clear);
        const int pole = 22;
        for (int k = 0; k < pole; k++)
        {
            float u = k / (pole - 1f); Vector3 p = TentaclePoseMath.CubicBezier(foot - new Vector3(0f, 0.12f, 0f), p1, p2, _tip, u);
            _wide[n] = Lerp(0.036f, 0.0135f, Pow(u, 0.8f)) * _scale; _line[n++] = p;
        }
        Vector3 end = Vector3.Normalize(_line[pole - 1] - _line[pole - 2]);
        _line[n] = _tip + end * 0.05f; _wide[n++] = 0.0125f * _scale; _line[n] = _tip + end * 0.058f; _wide[n++] = 0.002f;
        Rope(fx, n, a, _bow, foot.Y, seed + 40, wood: true);
        Vector3[] shaft = _shaft; Array.Copy(_line, shaft, pole);

        // the rope goes up it, loosely round, and is lashed at its end
        n = 0; Vector3 over = Vector3.Cross(end, _bow); over = TentaclePoseMath.NormalizeOr(over, Vector3.UnitZ);
        for (int k = 0; k < 72; k++)
        {
            float u = k / 71f, x = u * (pole - 1); int i = Math.Min((int)x, pole - 2); float f = x - i; Vector3 p = Vector3.Lerp(shaft[i], shaft[i + 1], f), along = Vector3.Normalize(shaft[i + 1] - shaft[i]);
            Vector3 y = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(over, along), Vector3.UnitX), z = Vector3.Cross(along, y);
            float lash = Saturate((u - 0.90f) / 0.10f), g = u * Tau * 2.2f + lash * Tau * 3f, thick = Lerp(0.036f, 0.0135f, Pow(u, 0.8f)) * _scale + r * 0.95f;
            _wide[n] = r; _line[n++] = p + (y * Cos(g) + z * Sin(g)) * thick;
        }
        Rope(fx, n, a, _bow, foot.Y, seed + 41);
        Vector3 off = _line[n - 1];

        if (_stage == Stage.Let)
        {
            // what they fell out of
            Span_(fx, off, _loose, 0f, r, a, seed + 42, MainSpan);
            Vector3 hang = TentaclePoseMath.NormalizeOr(_loose - off, -Vector3.UnitY), wide = Vector3.Normalize(Vector3.Cross(hang, _bow) + _bow * 0.4f);
            Coil(fx, _loose + hang * 0.13f, Vector3.Cross(hang, wide), -hang, 0.11f * _scale, 1f, 0f, r, a, seed + 43);
            KnotUp[LooseKnot] = Knot(fx, _loose, -hang, r, a, foot.Y, seed + 44, LooseKnot);
        }
        else
        {
            // round the ankle; and from there, where the rope is to hold something else, flung on to that
            float shut = 1f - Smooth(Saturate(t / 0.13f)), fling = _arrive <= 0f ? 1f : Saturate((now - (_lift - _arrive)) / _arrive);
            int left = 0; for (int i = 0; i < 4; i++) left += _mask >> i & 1;
            bool many = left > 1; Vector3 gather = Gather(), node = Vector3.Lerp(off, gather, Smooth(Saturate((now - _lift + 0.12f) / 0.5f)));
            Span<Vector3> tops = stackalloc Vector3[4]; int c = 0;
            for (int i = 0; i < 4; i++)
            {
                bool wanted = (_mask >> i & 1) != 0, ankle = i == _ankle;
                if (!wanted && !(ankle && fling <= 0f)) continue;
                if (!ankle && fling <= 0f) continue;
                Vector3 mid = _mid[i], axis = _axis[i]; float open = 0f, turns = 2.6f;
                if (ankle)
                {
                    // the noose on the ground, drawn in
                    Vector3 lay = s.Foot with { Y = Under(s, Vector3.Zero) + r };
                    mid = Vector3.Lerp(mid, lay, shut * 0.8f); axis = TentaclePoseMath.NormalizeOr(Vector3.Lerp(axis, -Vector3.UnitY, shut), axis); open = shut * (Ring / _girth[i] - 1f); turns = Lerp(2.6f, 1f, Saturate(shut * 3f));
                }
                else if (fling < 1f)
                {
                    float e = Smooth(fling); mid = Vector3.Lerp(_mid[_ankle], mid, e) + new Vector3(0f, 0.25f * Sin(PI * e) * _scale, 0f); open = 1.5f * (1f - fling * fling); turns = Lerp(1.2f, 2.6f, fling);
                }
                Vector3 goal = many && fling > 0f ? node : off;
                Vector3 top = Coil(fx, mid, axis, goal - mid, _girth[i], turns, open, r, a, seed + 50 + i, i); tops[c++] = top; if (now > _lift) TopWay[i] = top - mid; Probe[i] = (axis, TentaclePoseMath.NormalizeOr(goal - top, Vector3.UnitY), off.Y - top.Y);
                if (open < 0.4f) KnotUp[i] = Knot(fx, top + TentaclePoseMath.NormalizeOr(goal - top, Vector3.UnitY) * 0.02f, TentaclePoseMath.NormalizeOr(goal - top, Vector3.UnitY), r * 0.9f, a, foot.Y, seed + 60 + i, i);
            }
            float slack = 0.12f * (1f - Smooth(Saturate((now - _lift) / 0.35f)));
            if (many && fling > 0f)
            {
                for (int i = 0; i < c; i++) Span_(fx, tops[i], node, slack * 0.5f, r * 0.95f, a, seed + 70 + i, FirstSpan + i);
                Span_(fx, node, off, slack, r, a, seed + 42, MainSpan);
                NodeWay = TentaclePoseMath.NormalizeOr(off - node, Vector3.UnitY); KnotUp[NodeKnot] = Knot(fx, node, TentaclePoseMath.NormalizeOr(off - node, Vector3.UnitY), r * 1.15f, a, foot.Y, seed + 44, NodeKnot);
            }
            else if (c > 0) Span_(fx, tops[0], off, slack, r, a, seed + 42, MainSpan);
        }
        fx.Shackle(foot, 0.15f, a, broken, seed);
    }
    readonly Vector3[] _shaft = new Vector3[22];
    /// For the viewer: the pole, as it was drawn last.
    internal ReadOnlySpan<Vector3> Shaft => _shaft;

    /// Earth thrown up as the pole breaks out, and the dust of it.
    void Dust(FxBatch fx, float a)
    {
        float t = _f.Age - _at - 0.07f; Vector3 at = _by.Hole with { Y = _by.Ground[4] };
        if (t is < 0f or > 1.6f) return;
        for (int i = 0; i < 16; i++)
        {
            int s = _by.Seed + i * 53; float dir = Hash01(s) * Tau, speed = HashRange(s + 1, 0.3f, 1.7f), up = HashRange(s + 2, 1.0f, 3.6f), land = up / 4.9f, fly = Min(t, land);
            if (t > land + 0.6f) continue;
            Vector3 p = at + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.05f + speed * fly) + new Vector3(0f, Max(0.010f, up * fly - 4.9f * fly * fly), 0f);
            fx.Spark(FxSpark.Chip, p, p, HashRange(s + 3, 0.010f, 0.032f), 0.02f, WithAlpha(Pack(0.17f, 0.125f, 0.09f), a * Saturate((land + 0.6f - t) / 0.35f)), 0.7f, s);
        }
        for (int i = 0; i < 4; i++)
        {
            int s = _by.Seed + i * 59 + 7; float dir = Hash01(s) * Tau, grow = 1f - Exp(-t * 2.4f), r = 0.08f + 0.26f * grow;
            Vector3 p = at + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.06f + 0.26f * grow) + new Vector3(0f, 0.05f + 0.20f * grow, 0f);
            fx.Spark(FxSpark.Vapor, p, p, r, r, WithAlpha(Pack(0.32f, 0.28f, 0.23f), a * 0.26f * Saturate(t / 0.05f) * (1f - Smooth(Saturate(t / 1.4f)))), 0.6f, s, softness: 0.25f);
        }
    }
}

/// Draws the Snares; any other region is a plain wash of its tint.
internal sealed class RegionSnares : RegionMaterial<Snares>
{
    public override string Name => "region.snares";
    protected override void Draw(Snares state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
