using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

/// Disease in the world. The ground for some way round is riddled with holes. They stay where they are: walking on uncovers more ahead and
/// leaves the rest behind. Out of one whose reach the character comes into bursts a tentacle (Feeler), feels about and takes hold; left behind,
/// it slides back in. When they have hold of enough of someone they lift them off the ground; one that has to stretch for that is relieved by
/// another that comes up beneath the limb. When the debuff ends no more come up, and those there are linger, going back under one after another;
/// whoever they hold just then stays held until the last moment.
/// It says what it has hold of in EffectScene.Hold, which the host may pose the character by. RegionInfestation draws it.
/// With hands (Hysteria) they are the arms of shadows coming out of blots: they take the legs first, and hold whoever they have down on the ground.
/// As slime (Poison) they are pools with ropes of it rising out of them: they go about it as the hands do, but it closes over what it touches, all of it runs together, and whoever is down in it is stuck.
internal sealed class Infestation(bool hands = false, bool slime = false) : IRegionState
{
    /// It pins people to the ground, as hands and slime do; and it is slime.
    readonly bool _hands = hands || slime, _slime = slime;
    /// The limbs of which one must be held before they can do that, and the one after which there is no more to do.
    int Needs => _hands ? 12 : 3;
    HoldTake Taken => _hands ? HoldTake.Pin : HoldTake.Lift;
    /// How far the eyes in the blots and the palms are open, 0..1: the effect's to say.
    public float Eyes = 1f;
    /// Some have hold of them now, and keep them down or up.
    public bool Has => _take != HoldTake.Haul;
    /// Yalms: one nest to a square of ground this wide, out to this far from the character.
    const float Cell = 2.25f, Far = 11f;
    /// Full-grown arms at a time, and how near the character must come for one to burst up, and how far off it gives up again.
    const int MostBig = 6, MostRelief = 1;
    /// A holder rooted farther than this from the limb of someone lifted is relieved, at the earliest this long into the lift.
    const float Stretched = 2.4f, ReliefAfter = 2.4f;
    /// Seconds with too few of them on someone standing or walking before another is sent.
    const float LonelyFor = 1.4f;
    const float LastHold = Captivity.LastHold;
    /// How wide a place one needs to come up.
    const float Hole = 0.35f;
    readonly Barren _barren = new();
    /// Arms of Hysteria's that stand about farther off, out to so far, long before anyone comes near; and past where they go under again.
    const int MostAfar = 9;
    const float Afar = 9f, BeyondAfar = 10.5f;
    const float Near = 3.1f, Beyond = 4.8f, TooNear = 0.75f;
    /// Round the spot where the debuff struck there are no holes for this far, which is farther than an arm can grab; and whoever keeps within Still of it
    /// is not grabbed at all. The holes at the rim stir all the same (NearRim, BeyondRim in place of Near and Beyond).
    const float Haven = 4.3f, Still = 1f, NearRim = 5.6f, BeyondRim = 6.8f;
    const int MostNests = 128;
    const float Start = 0.30f;

    sealed class Nest
    {
        public bool On;
        public int X, Z;
        public Vector3 Foot;
        public float Born, Left, Bored;
        public int Seed;
        public readonly Feeler Arm = new();
    }

    readonly Nest[] _nests = Make(hands || slime, slime);
    readonly List<Rope> _ropes = new();
    readonly TentacleBodyShape _shape = new();
    readonly Vector3[] _joints = new Vector3[TentacleJoints.Count];
    readonly Prey _prey = new();
    WorldAura _aura = null!;
    CastFrame _f;
    Vector3 _root, _struck;
    bool _safe;
    /// They may keep someone; else they only grab at them, and whoever walks on is free.
    bool _keeps, _slows, _escaped;
    /// How they go over the ground, and how long since they were last off it in a jump.
    Vector3 _way;
    float _leapt = 9f;
    bool _aloft;
    float _since, _fast;
    int _seed;

    // being lifted, or dragged down
    HoldTake _take;
    int _choice, _takes;
    float _nextAfar, _nextStrike, _ripe, _nextTake, _breather, _liftedAt;
    bool _wasLeaving;
    int _reliefs;
    float _lonely, _summoned;
    readonly float[] _limbRests = new float[Prey.Limbs];

    static Nest[] Make(bool hands, bool slime) { var all = new Nest[MostNests]; for (int i = 0; i < all.Length; i++) { all[i] = new(); all[i].Arm.Hand = hands; all[i].Arm.Slime = slime; } return all; }

    /// strength 0..1 of the debuff, which is how hard they pull.
    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float strength)
    {
        _f = f; _aura = aura; _slows = scene.Hardcore; _keeps = scene.Keeps; _escaped = scene.Escaped;
        if (f.Fresh || Vector3.Distance(aura.Root, _root) > 30f)
        {
            _seed = f.Seed; _since = f.Age; _fast = 0f;
            _take = HoldTake.Haul; _ripe = 0f; _takes = 0; _breather = _nextStrike = _nextAfar = 0f; _nextTake = f.Age + 2.5f; _wasLeaving = false; _reliefs = 0; _lonely = 0f; _summoned = _fetched = -9f;
            Array.Clear(_limbRests); _leapt = 9f; _barren.Clear();
            foreach (var n in _nests) n.On = false;
            Array.Clear(_prey.Holder); Array.Clear(_over); _sunk = 0f;
            aura.View.MeasureLimbs?.Invoke();       // how thick they are, as dressed: done long before anything reaches them
        }
        // someone in the middle of a jump is still over the ground they left, and that is where all of this goes on
        Vector3 at = aura.Root;
        float under = aura.View.GroundAt(at);
        _aloft = at.Y - under > 0.12f;
        _root = at with { Y = _aloft ? under : at.Y };
        _leapt = _aloft ? 0f : _leapt + f.Dt;
        if (_since == f.Age) _struck = _root;
        _safe = Flat(_root, _struck) < Still;
        _way = aura.Velocity with { Y = 0f };
        float speed = _way.Length();
        _fast = speed > 3f ? _fast + f.Dt : 0f;
        Sense(speed);
        Take(f.Dt, speed);
        if (!f.Leaving) Sow();
        Rouse();
        Relieve();
        // past the end only whoever is off their feet is kept; the rest are grabbed at as long as anything is left, and slowed by it
        bool clings = f.Leaving && _take != HoldTake.Haul; if (clings != _wasLeaving) { _wasLeaving = clings; foreach (var n in _nests) if (n.On) n.Arm.Cling(clings); }

        foreach (Nest n in _nests)
        {
            if (!n.On) continue;
            Vector3 d = n.Foot - Middle; d.Y = 0f;
            if (n.Left == 0f && d.Length() > Far + 1.2f) n.Left = f.Age;
            // the holes close first; a tentacle goes under before its hole does, and not while it has hold of someone
            if (f.Leaving && f.Leave > (n.Arm.Holding ? LastHold + 0.01f : n.Arm.Big ? Lerp(0.46f, 0.88f, Hash01(n.Seed + 9)) : Lerp(0.06f, 0.84f, Hash01(n.Seed + 9)))) { n.Arm.Shrink(); if (n.Left == 0f && n.Arm.Grown < 0.12f) n.Left = f.Age; }
            if (n.Left > 0f) n.Arm.Withdraw();
            n.Arm.Step(f.Dt, f.Age, _prey, _shape);
            if (n.Left > 0f && n.Arm.Hidden && f.Age > n.Left + (d.Length() > Far + 3f ? 0f : 1.2f)) n.On = false;
        }

        _ropes.Clear();
        foreach (Nest n in _nests) if (n.On && !n.Arm.Hidden) _ropes.Add(n.Arm.Rope);
        Elbowroom.Part(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_ropes), f.Dt);
        foreach (Nest n in _nests) if (n.On) n.Arm.Settle(f.Dt, _prey);

        if (_slime) Engulf(f.Dt);

        // what they have hold of; lifted, they alone have
        if (_take != HoldTake.Haul) Array.Clear(scene.Hold.Limbs);
        for (int i = 0; i < Prey.Limbs; i++)
            if (_prey.Holder[i] is { Holding: true } h) scene.Hold.Limbs[i] = new LimbPull { Held = true, Pull = h.Pull, Root = h.Root };
        scene.Hold.Strength = strength;
        scene.Hold.Balance = 1f - 0.7f * aura.Hurry;    // a runner's arms are busy
        scene.Hold.Take = _take; scene.Hold.Choice = _choice;
        scene.Hold.Slows |= _slows && scene.Hold.Any;
        if (_keeps && _take != HoldTake.Haul) scene.Captive();
        scene.Hold.Stops |= _keeps && (_take != HoldTake.Haul || !f.Leaving && _ripe > 0.35f && f.Age > _nextTake);
    }

    /// Where a runner will be; a jump's rise and fall is not on the way there.
    Vector3 Ahead => _aura.Ahead(1f) with { Y = _root.Y };

    /// The ground's height about where the character stands; null over a drop.
    float? Ground(Vector3 p) => _aura.View.GroundBy(p with { Y = _root.Y });

    int _had, _nextOf = int.MinValue, _nextHad, _next;      // which pins there have been, kept from one cast to the next
    /// How they will be laid out next: every way comes round before any does again.
    int Next()
    {
        int from = (_seed + (_takes + 1) * 6151) & 0xFFFF;
        if (from != _nextOf || _had != _nextHad) { _nextOf = from; _nextHad = _had; _next = Posture.Fresh(_slime ? from | Posture.Mired : from, _had); }
        return _next;
    }

    /// The ways they have been lifted so far, a bit for each of Posture.All.
    int _lifted;

    /// How they will be lifted by these limbs: every way that suits them comes round before any does again.
    int Lifting(int from, int mask)
    {
        for (int round = 0; round < 2; round++)
        {
            for (int k = 0; k < 64; k++)
            {
                int choice = from + k * 6151 & 0xFFFF, way = 1 << Array.IndexOf(Posture.All, Posture.Pick(HoldStyle.Suspend, mask, choice));
                if ((_lifted & way) == 0) { _lifted |= way; return choice; }
            }
            // all of them had: from the start, for these limbs
            for (int i = 0; i < Posture.All.Length; i++) if (Posture.All[i].Suits(mask)) _lifted &= ~(1 << i);
        }
        return from;
    }

    /// Two limbs held for a while are enough to take someone off their feet. It lasts until they fight free, are cleansed, or run; then all let go at once and rest.
    void Take(float dt, float speed)
    {
        _prey.Drop = false;
        int mask = 0, held = 0;
        for (int i = 0; i < Prey.Limbs; i++) if (_prey.Holder[i] is { Holding: true }) { mask |= 1 << i; held++; }
        float now = _f.Age;
        if (_take == HoldTake.Haul)
        {
            // hands have settled on how they will lay someone out, and take hold of just the limbs that needs
            int next = _hands ? Next() : 0, want = _hands ? Posture.Wanted(next) : 0; _prey.Sought = _hands ? want : 15;
            _ripe = held >= 2 && (mask & Needs) != 0 && speed < 3f && !_f.Leaving && _keeps ? _ripe + dt * (held > 2 ? 1.6f : 1f) : 0f;
            if (_ripe > (!_hands ? 0.9f : (mask & want) == want ? 0.55f : 3.4f) && now > _nextTake && !_aloft)
            {
                int s = _seed + ++_takes * 6151;
                if (_hands) { int pin = 1 << Posture.PinOf(next); _had |= pin; if (_had == Posture.Kin(next)) _had = pin; }
                _take = Taken; _liftedAt = now;
                _choice = _hands ? next : Lifting(s & 0xFFFF, mask);
            }
        }
        else if (_escaped || _f.Leaving && _f.Leave > LastHold || held < 2 || (mask & Needs) == 0 || _fast > 0.3f || !_keeps)
        {
            _take = HoldTake.Haul; _ripe = 0f; _prey.Drop = true; _breather = now + 5.8f;      // it lies there, and gets up
            _nextTake = now + HashRange(_seed + _takes * 71, 8.5f, 12f);
        }
        _prey.Kept = _take != HoldTake.Haul;
        if (_f.Leave > LastHold) _prey.Drop = true;
    }

    /// The middle of the sown ground: the character, or ahead of a runner.
    Vector3 Middle => Vector3.Lerp(_root, Ahead, 0.6f);

    /// Plants what squares round the character have none yet.
    void Sow()
    {
        float reach = Far / Cell;
        Vector3 middle = Middle;
        int cx = (int)Floor(middle.X / Cell), cz = (int)Floor(middle.Z / Cell), span = (int)Ceiling(reach);
        bool first = _f.Age < _since + 0.1f;
        for (int x = cx - span; x <= cx + span; x++)
            for (int z = cz - span; z <= cz + span; z++)
            {
                int s = (_seed + x * 73856093 + z * 19349663) | 1;
                if (Hash01(s) > 0.90f) continue;
                Vector3 foot = new((x + HashRange(s + 1, 0.12f, 0.88f)) * Cell, _root.Y, (z + HashRange(s + 2, 0.12f, 0.88f)) * Cell);
                float away = Vector3.Distance(foot, middle);
                if (away > Far || Flat(foot, _struck) < Haven || _barren.Has(x, z, _root.Y)) continue;
                Nest? free = null; bool sown = false;
                foreach (var n in _nests)
                {
                    if (n.On && n.X == x && n.Z == z) { sown = true; break; }
                    if (!n.On) free ??= n;
                }
                if (sown) continue;
                if (free == null) return;
                if (_aura.View.Solid(foot, Hole) is not { } floor) { _barren.Add(x, z, _root.Y); continue; }
                foot.Y = floor;
                Plant(free, x, z, foot, s, _f.Age + (first ? Start + away * 0.09f + 0.35f * Hash01(s + 3) : 0.45f * Hash01(s + 3)));
            }
    }

    /// foot is on solid ground.
    void Plant(Nest n, int x, int z, Vector3 foot, int s, float born)
    {
        n.On = true; n.X = x; n.Z = z; n.Foot = foot; n.Seed = s; n.Born = born; n.Left = 0f; n.Bored = 0f;
        float size = HashRange(s + 4, 0.80f, 1f);
        n.Arm.Begin(foot, HashRange(s + 6, 3.6f, 4.3f) * (0.4f + 0.6f * size), HashRange(s + 7, 0.088f, 0.116f) * size, born, s, ((x * 3 + z * 2) % 8 + 8) % 8);
    }

    /// Someone lifted by a tentacle rooted far off to the side gets another beneath that limb, which wraps on before the far one lets go.
    void Relieve()
    {
        if (_hands && _take == HoldTake.Haul) Fetch();
        if (_take != Taken || _f.Age < _liftedAt + (_hands ? 1.7f : ReliefAfter) || _f.Leave > 0.75f)
        {
            foreach (var n in _nests) if (n.On && n.Arm.Relieving && _f.Age > _summoned + 2.5f) n.Arm.Shrink();
            Summon();
            return;
        }
        int under = 0;
        foreach (var n in _nests) if (n.On && n.Arm.Relieving) under++;
        if (_hands) { if (under < 2) Neaten(); return; }
        if (under >= MostRelief) return;
        int limb = -1; float farthest = Stretched;
        for (int i = 0; i < Prey.Limbs; i++)
        {
            if (_f.Age < _limbRests[i] || _prey.Holder[i] is not { Holding: true } h) continue;
            Vector3 off = h.Root - _prey.To[i]; off.Y = 0f;
            if (off.Length() > farthest) { farthest = off.Length(); limb = i; }
        }
        if (limb < 0) return;
        _limbRests[limb] = _f.Age + 4f;     // whatever comes of it, that limb is left alone for a while
        Nest? free = null;
        foreach (var n in _nests) if (!n.On) { free = n; break; }
        if (free == null || Beneath(limb, _prey.Holder[limb]!.Root) is not { } foot) return;
        Vector3 gap = foot - _prey.To[limb]; gap.Y = 0f;
        if (gap.Length() > farthest * 0.6f) return;
        _reliefs++;
        Plant(free, int.MinValue + _reliefs, 0, foot, (_seed + _reliefs * 9173) | 1, _f.Age);
        free.Arm.Relieve(limb, _f.Age);
    }

    /// Once someone is down, a hand whose arm lies across them, or comes from the wrong side of the limb it holds, is relieved by one that comes up just outside it.
    void Neaten()
    {
        int limb = -1; float worst = 0.30f;
        for (int i = 0; i < Prey.Limbs; i++)
        {
            if (_f.Age < _limbRests[i] || _prey.Holder[i] is not { Holding: true } h) continue;
            float bad = Awkward(i, h.Root); if (bad > worst) { worst = bad; limb = i; }
        }
        if (limb < 0) return;
        _limbRests[limb] = _f.Age + 2.5f;
        Nest? free = null; foreach (var n in _nests) if (!n.On) { free = n; break; }
        if (free == null || Beneath(limb, _prey.Holder[limb]!.Root) is not { } foot || Awkward(limb, foot) > worst - 0.2f) return;
        _reliefs++;
        Plant(free, int.MinValue + _reliefs, 0, foot, (_seed + _reliefs * 9173) | 1, _f.Age);
        free.Arm.Relieve(limb, _f.Age);
    }

    /// How badly an arm rooted there would hold that limb: through the body, across it, or from far off.
    float Awkward(int limb, Vector3 foot)
    {
        Vector3 at = Vector3.Lerp(_prey.From[limb], _prey.To[limb], 0.7f), middle = (_joints[(int)BodyJoint.Pelvis] + _joints[(int)BodyJoint.Chest]) * 0.5f, off = foot - at, out_ = at - middle; off.Y = out_.Y = 0f;
        Vector3 p1 = foot + new Vector3(0f, 0.6f, 0f), p2 = at + TentaclePoseMath.NormalizeOr(off, Vector3.UnitX) * 0.15f + new Vector3(0f, 0.25f, 0f), last = foot; float through = 0f;
        for (int i = 1; i <= 10; i++) { Vector3 next = TentaclePoseMath.CubicBezier(foot, p1, p2, at, i / 10f); through += _shape.Penetration(last, next, 0.03f, limb); last = next; }
        float inner = Max(0f, -Vector3.Dot(TentaclePoseMath.NormalizeOr(off, Vector3.Zero), TentaclePoseMath.NormalizeOr(out_, Vector3.Zero)));
        return 5f * through + 0.5f * inner + 0.35f * Max(0f, off.Length() - 0.85f);
    }

    /// Someone hands have hold of is held fast; what the pin they settled on still wants, another comes up for, one after the other.
    void Fetch()
    {
        if (_ripe <= 0.05f || _f.Leaving || _f.Age < _fetched + 0.24f) return;
        int coming = 0; foreach (var n in _nests) if (n.On && n.Arm.Relieving) coming |= 1 << n.Arm.Ordered;
        Nest? free = null; foreach (var n in _nests) if (!n.On) { free = n; break; }
        for (int i = 0; i < Prey.Limbs && free != null; i++)
        {
            int limb = (i + 2) % Prey.Limbs;
            if ((_prey.Sought >> limb & 1) == 0 || _prey.Holder[limb] != null || (coming >> limb & 1) != 0 || Beneath(limb, _root + _prey.Forward) is not { } foot) continue;
            _fetched = _summoned = _f.Age; _reliefs++;
            Plant(free, int.MinValue + _reliefs, 0, foot, (_seed + _reliefs * 9173) | 1, _f.Age);
            free.Arm.Relieve(limb, _f.Age);
            return;
        }
    }
    float _fetched;

    /// One or two that cannot lift someone by themselves, with nothing else in reach, are joined by another that comes up beneath a free limb.
    void Summon()
    {
        int held = 0; bool arm = false;
        for (int i = 0; i < Prey.Limbs; i++) if (_prey.Holder[i] is { Holding: true }) { held++; arm |= (Needs >> i & 1) != 0; }
        _lonely = _take == HoldTake.Haul && !_safe && !_f.Leaving && !_aloft && !_prey.Running && _f.Age > _nextTake && (held < 2 || !arm) ? _lonely + _f.Dt : 0f;
        if (_lonely < LonelyFor || _f.Age < _summoned + 2.5f) return;
        int limb = -1;
        for (int k = 0; k < Prey.Limbs && limb < 0; k++) { int i = _hands ? (k + 2) % Prey.Limbs : k; if (_prey.Holder[i] == null) limb = i; }
        Nest? free = null;
        foreach (var n in _nests) if (!n.On) { free = n; break; }
        Vector3 on = _way * 0.8f;       // where a walker will have got to
        if (limb < 0 || free == null) return;
        if (Beneath(limb, _root + _way, on) is not { } foot) { _lonely = 0.8f * LonelyFor; return; }
        _summoned = _f.Age;
        _reliefs++;
        Plant(free, int.MinValue + _reliefs, 0, foot, (_seed + _reliefs * 9173) | 1, _f.Age);
        free.Arm.Relieve(limb, _f.Age);
    }

    /// The clearest place to come up for a limb: just outside it, round the body rather than through it, and not in front of the camera.
    Vector3? Beneath(int limb, Vector3 old, Vector3 on = default)
    {
        Vector3 at = Vector3.Lerp(_prey.From[limb], _prey.To[limb], 0.6f), way = at - _root; way.Y = 0f;
        if (way.LengthSquared() < 0.06f) { way = old - at; way.Y = 0f; }
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitZ;
        Vector3 eye = _aura.View.Eye - _root; eye.Y = 0f;
        eye = eye.LengthSquared() > 0.01f ? Vector3.Normalize(eye) : default;
        Vector3? best = null; float least = float.MaxValue;
        for (int ring = 0; ring < 3; ring++)
            for (int turn = 0; turn < 8; turn++)
            {
                float angle = (turn + 1) / 2 * (PI / 4f) * ((turn & 1) == 1 ? 1f : -1f);
                Vector3 dir = Vector3.Transform(way, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle)), foot = at + dir * (0.45f + 0.3f * ring) + on;
                if (Ground(foot) is not { } floor || Abs(floor - _root.Y) > 1.2f || Crowded(foot)) continue;
                foot.Y = floor;
                Vector3 p1 = foot + new Vector3(0f, 0.6f, 0f), p2 = at + dir * 0.3f, last = foot;
                float through = 0f;
                for (int i = 1; i <= 12; i++) { Vector3 next = TentaclePoseMath.CubicBezier(foot, p1, p2, at, i / 12f); through += _shape.Penetration(last, next, 0.03f, limb); last = next; }
                Vector3 out_ = foot - _root; out_.Y = 0f;
                float score = through * 20f + Abs(angle) / PI * 0.3f + ring * 0.25f + 0.8f * Max(0f, Vector3.Dot(TentaclePoseMath.NormalizeOr(out_, Vector3.Zero), eye) - 0.5f);
                if (score < least && _aura.View.Solid(foot, 0.6f * Hole) != null) { least = score; best = foot; }
            }
        return best;
    }

    static float Flat(Vector3 a, Vector3 b) { a.Y = b.Y = 0f; return Vector3.Distance(a, b); }

    /// Another hole is so near that two arms out of them would run through each other.
    bool Crowded(Vector3 foot)
    {
        foreach (var n in _nests) if (n.On && Flat(n.Foot, foot) < 0.50f) return true;
        return false;
    }

    /// Out of the nearest holes within reach they come, as many as may be out at once; the ones left behind go back under.
    void Rouse()
    {
        int big = 0, afar = 0; float near = _safe ? NearRim : Near;
        // a runner is met by what is ahead
        Vector3 soon = Vector3.Lerp(_root, Ahead, 0.55f);
        Vector3 eye = _aura.View.Eye - _root; eye.Y = 0f;
        eye = eye.LengthSquared() > 0.01f ? Vector3.Normalize(eye) : default;
        foreach (var n in _nests)
        {
            if (!n.On) continue;
            float d = Min(Flat(n.Foot, _root), Flat(n.Foot, soon));
            n.Bored = d > (_hands ? BeyondAfar : _safe ? BeyondRim : Beyond) ? n.Bored + _f.Dt : 0f;
            if (_prey.Running && !n.Arm.Holding && Vector3.Dot(n.Foot - _root, _way) < -1.5f * _way.Length()) n.Bored = 1f;      // run past
            if (n.Bored > 0.35f) n.Arm.Shrink();
            if (!(n.Arm.Big || n.Arm.Grown > 0.6f)) continue;
            if (_hands && d > near && !n.Arm.Holding) afar++; else big++;     // one sliding back under makes room for the next
        }
        if (_prey.Running && !_f.Leaving && _prey.Free > 0) Waylay();
        while (big < MostBig && !_f.Leaving && _f.Age > _since + 0.9f)
        {
            Feeler? next = null; float least = _safe ? NearRim : Near;
            foreach (var n in _nests)
            {
                if (!n.On || n.Left > 0f || Flat(n.Foot, _root) < TooNear || Abs(n.Foot.Y - _root.Y) > 1.5f) continue;
                if (Vector3.Dot(n.Foot - _root, eye) > 0.70f * Flat(n.Foot, _root)) continue;       // not between the character and the camera
                float d = Min(Flat(n.Foot, _root), Flat(n.Foot, soon));
                if (n.Arm.Rested && d < least) { least = d; next = n.Arm; }
            }
            if (next == null) break;
            next.Swell(1f - 0.5f * _aura.Hurry); big++;
            if (!next.Big) break;
        }
        if (!_hands || afar >= (_slime ? 5 : MostAfar) || _f.Leaving || _f.Age < _nextAfar) return;
        // one at a time, and any of those in sight rather than the nearest
        Feeler? far = null; float best = 0f; Vector3 look = _aura.View.Forward;
        foreach (var n in _nests)
        {
            if (!n.On || n.Left > 0f || !n.Arm.Rested || Abs(n.Foot.Y - _root.Y) > 3f) continue;
            float d = Min(Flat(n.Foot, _root), Flat(n.Foot, soon));
            if (d <= near || d > Afar || Vector3.Dot(n.Foot - _root, eye) > 0.70f * Flat(n.Foot, _root)) continue;
            if (_prey.Running && Vector3.Dot(n.Foot - _root, _way) < 0f) continue;
            Vector3 from = n.Foot - _aura.View.Eye; float score = Hash01(n.Seed + 27) + (Vector3.Dot(from, look) > 0.6f * from.Length() ? 1f : 0.01f);
            if (score > best) { best = score; far = n.Arm; }
        }
        if (far == null) return;
        far.Swell(1.1f); _nextAfar = _f.Age + (_prey.Running ? 0.10f : HashRange(_seed + (int)(_f.Age * 10f), 0.12f, 0.45f));
    }

    /// Someone running would be past before one could rise and look about: the hole they are about to pass closest to strikes, timed to meet them.
    void Waylay()
    {
        if (_f.Age < _nextStrike) return;
        float speed = _way.Length();
        Vector3 way = _way / Max(speed, 0.1f);
        Feeler? best = null; float least = 2.6f;
        foreach (var n in _nests)
        {
            if (!n.On || n.Left > 0f || !n.Arm.Rested || Abs(n.Foot.Y - _root.Y) > 1.5f) continue;
            Vector3 d = n.Foot - _root; d.Y = 0f;
            float along = Vector3.Dot(d, way), off = (d - way * along).Length(), until = along / Max(speed, 0.1f);
            if (until is < 0.45f or > 0.95f) continue;
            float score = off + 1.5f * Abs(until - 0.65f);
            if (score < least) { least = score; best = n.Arm; }
        }
        if (best == null) return;
        best.Strike(_f.Age); _nextStrike = _f.Age + 0.35f;
    }

    /// Where the character's limbs and bulk are.
    void Sense(float speed)
    {
        _prey.Known = _aura.View.Body is not null;
        _prey.Speed = speed; _prey.Velocity = _way; _prey.Leaping = _leapt < 0.9f; _prey.Running = _fast > 0.25f;
        _prey.Taken = 0;
        for (int i = 0; i < Prey.Limbs; i++) { if (_prey.Holder[i] is { After: var a } && a != i) _prey.Holder[i] = null; if (_prey.Holder[i] != null) _prey.Taken++; }
        _prey.Armed = _prey.Holder[0] != null || _prey.Holder[1] != null; _prey.Legged = _prey.Holder[2] != null || _prey.Holder[3] != null;
        // resting between two lifts only one goes on tugging, so that one can walk away
        int most = _f.Age < _breather || _safe ? 0 : _f.Leaving ? _f.Leave < 0.5f ? 1 : 0 : _take == HoldTake.Haul && _takes > 0 && _f.Age < _nextTake - 0.8f ? 1 : Prey.Limbs;
        _prey.Free = most - _prey.Taken;
        if (_aura.View.Body is not { } b) return;
        float s = b.Scale;
        _prey.Skin = _aura.View.Limbs;
        _prey.Scale = s; _prey.Root = _root; _prey.Chest = b[Joint.Chest];
        void Limb(int i, Joint from, Joint to) { _prey.From[i] = b[from]; _prey.To[i] = b[to]; }
        Limb(0, Joint.ElbowL, Joint.HandL); Limb(1, Joint.ElbowR, Joint.HandR); Limb(2, Joint.KneeL, Joint.FootL); Limb(3, Joint.KneeR, Joint.FootR);
        _prey.Forward = b.Forward;

        void At(BodyJoint j, Vector3 p) => _joints[(int)j] = p;
        Vector3 pelvis = b[Joint.Pelvis], chest = b[Joint.Chest], hip = b.Left * (0.085f * s);
        At(BodyJoint.Pelvis, pelvis); At(BodyJoint.Spine1, Vector3.Lerp(pelvis, chest, 0.35f)); At(BodyJoint.Spine2, Vector3.Lerp(pelvis, chest, 0.7f));
        At(BodyJoint.Chest, chest); At(BodyJoint.Neck, b[Joint.Neck]); At(BodyJoint.Head, b[Joint.Head]);
        At(BodyJoint.ShoulderL, b[Joint.ShoulderL]); At(BodyJoint.ShoulderR, b[Joint.ShoulderR]);
        At(BodyJoint.ElbowL, b[Joint.ElbowL]); At(BodyJoint.ElbowR, b[Joint.ElbowR]);
        At(BodyJoint.WristL, b[Joint.HandL]); At(BodyJoint.WristR, b[Joint.HandR]);
        At(BodyJoint.HipL, pelvis + hip); At(BodyJoint.HipR, pelvis - hip);
        At(BodyJoint.KneeL, b[Joint.KneeL]); At(BodyJoint.KneeR, b[Joint.KneeR]);
        At(BodyJoint.AnkleL, b[Joint.FootL]); At(BodyJoint.AnkleR, b[Joint.FootR]);
        At(BodyJoint.ToeL, b[Joint.FootL] + b.Forward * (0.13f * s)); At(BodyJoint.ToeR, b[Joint.FootR] + b.Forward * (0.13f * s));
        if (_hands)
        {
            // someone lying down has their hips and feet as their trunk is turned
            Vector3 left = TentaclePoseMath.NormalizeOr(b[Joint.ShoulderL] - b[Joint.ShoulderR], b.Left), front = TentaclePoseMath.NormalizeOr(Vector3.Cross(left, b[Joint.Neck] - pelvis), b.Forward);
            At(BodyJoint.HipL, pelvis + left * (0.085f * s)); At(BodyJoint.HipR, pelvis - left * (0.085f * s));
            void Toe(BodyJoint j, Joint knee, Joint foot)
            {
                Vector3 shin = TentaclePoseMath.NormalizeOr(b[foot] - b[knee], -Vector3.UnitY), way = TentaclePoseMath.NormalizeOr(front - shin * Vector3.Dot(front, shin) + shin * 0.35f, b.Forward);
                Vector3 toe = b[foot] + way * (0.13f * s); toe.Y = Max(toe.Y, _root.Y + 0.03f * s); At(j, toe);
            }
            Toe(BodyJoint.ToeL, Joint.KneeL, Joint.FootL); Toe(BodyJoint.ToeR, Joint.KneeR, Joint.FootR);
        }
        _shape.Build(_joints, 1.1f);
    }

    // ---- as slime ----

    /// How far it has closed over each limb it has, how far the whole of them is down in it, and where each string to a limb or the trunk is stuck to the ground.
    readonly float[] _over = new float[Prey.Limbs];
    float _sunk;
    readonly Vector3[] _stuck = new Vector3[Prey.Limbs + 1];
    readonly List<Vector4> _gel = new(2 * FxBatch.MostGel);
    int _chain;

    void Engulf(float dt)
    {
        for (int i = 0; i < Prey.Limbs; i++)
        {
            bool on = _prey.Holder[i] is { Holding: true };
            _over[i] = Saturate(_over[i] + (on ? dt / 1.9f : -dt / 1.1f));
        }
        bool down = Has;
        if (_sunk <= 0f) for (int i = 0; i <= Prey.Limbs; i++) _stuck[i] = Low(i);
        _sunk = Saturate(_sunk + (down ? dt / 2.6f : -dt / 1.6f));
        // what sticks to the ground creeps after the limb, so the strings slant and draw out whenever it is pulled away
        for (int i = 0; i <= Prey.Limbs; i++) _stuck[i] = Vector3.Lerp(Low(i), _stuck[i], Exp(-dt * (_sunk < 1f ? 2.2f : 0.45f)));
        Vector3 Low(int i) { Vector3 p = Lifted(i); return Ground(p) is { } y ? p with { Y = y } : _root; }
    }

    /// What a string hangs from: a limb near its end, or the trunk.
    Vector3 Lifted(int i) => i < Prey.Limbs ? Vector3.Lerp(_prey.From[i], _prey.To[i], 0.92f) : Vector3.Lerp(_joints[(int)BodyJoint.Pelvis], _joints[(int)BodyJoint.Chest], 0.55f);

    void Rod(Vector3 a, float ra, Vector3 b, float rb) { _gel.Add(new(a, ra + 4f * _chain)); _gel.Add(new(b, rb)); }
    /// A pool: so far across, and so high in the middle.
    void Pool(Vector3 at, float reach, float high) { _chain++; _gel.Add(new(at, 4f * _chain)); _gel.Add(new(reach, high, 0f, -1f)); }

    /// One nest's pool and the rope of slime standing in it; how much of it is there, 0..1.
    void Pour(Nest n, float there)
    {
        float full = Smooth(Saturate(n.Arm.Grown * 1.6f)), t = _f.Age, h = Hash01(n.Seed + 21), wide = Lerp(0.27f, 0.44f, h) * (1f + 0.35f * full) * (0.25f + 0.75f * there) * (1f + 0.03f * Sin(1.3f * t + 9f * h));
        float high = (0.045f + 0.055f * full + 0.008f * Sin(2.1f * t + 17f * h)) * there, turn = Tau * Hash01(n.Seed + 22);
        Pool(n.Foot, wide, high);
        Pool(n.Foot + new Vector3(Cos(turn), 0f, Sin(turn)) * (wide * 0.85f), wide * Lerp(0.42f, 0.70f, Hash01(n.Seed + 23)), high * 0.75f);
        Span<Vector4> line = stackalloc Vector4[Feeler.GelRows];
        if (!n.Arm.Gel(line)) return;
        _chain++;
        for (int i = 1; i < line.Length; i++) Rod(new(line[i - 1].X, line[i - 1].Y, line[i - 1].Z), line[i - 1].W, new(line[i].X, line[i].Y, line[i].Z), line[i].W);
    }

    /// Everything that has to do with the character, in one piece: what holds each limb, what has closed over it, the pool they lie in and the strings out of it.
    void Mire(Func<Nest, float> there, float sink)
    {
        foreach (var n in _nests) if (n.On && _f.Age >= n.Born && Holds(n)) Pour(n, there(n));
        float s = _prey.Scale, t = _f.Age, sunk = Smooth(_sunk) * sink;
        for (int i = 0; i < Prey.Limbs; i++)
        {
            float k = Smooth(_over[i]) * sink; if (k < 0.02f) continue;
            Vector3 from = _prey.From[i], to = _prey.To[i], axis = TentaclePoseMath.NormalizeOr(to - from, Vector3.UnitY); bool arm = i < 2;
            // it takes hold near the end, and creeps up the limb from there
            float thick = ((arm ? 0.040f : 0.056f) + 0.034f * k + 0.005f * Sin(2.6f * t + 2f * i)) * s;
            _chain++; Rod(Vector3.Lerp(from, to, Lerp(0.78f, arm ? 0.42f : 0.30f, k)), thick * Lerp(0.6f, 0.86f, k), to, thick * 1.12f);
            Rod(to, thick * 1.12f, to + axis * (0.07f * s * k + 0.01f), thick * 1.02f);
        }
        if (sunk < 0.02f) return;
        void Under(Vector3 p, float reach, float high, int k) { if (Ground(p) is { } y) Pool(p with { Y = y }, reach * s * sunk * (1f + 0.035f * Sin(1.1f * t + 2.3f * k)), high * s * sunk); }
        float hang = Lifted(Prey.Limbs).Y - _root.Y, near = Smooth(Saturate(1f - (hang / s - 0.15f) / 0.45f));
        Under(_joints[(int)BodyJoint.Pelvis], 0.50f, Lerp(0.06f, 0.115f, near), 0);
        Under(_joints[(int)BodyJoint.Chest], 0.44f, Lerp(0.05f, 0.105f, near), 1);
        for (int i = 0; i < Prey.Limbs; i++) Under(Vector3.Lerp(_prey.From[i], _prey.To[i], i < 2 ? 0.95f : 0.35f), i < 2 ? 0.27f : 0.33f, 0.075f, 2 + i);
        for (int i = 0; i <= Prey.Limbs; i++)
        {
            Vector3 top = Lifted(i), foot = _stuck[i]; bool trunk = i == Prey.Limbs; float up = top.Y - foot.Y;
            if (up < (trunk ? 0.30f : 0.15f) * s || !trunk && _over[i] < 0.3f) continue;
            // drawn out it thins in the middle to a thread, and sags to one side
            float long_ = Vector3.Distance(top, foot), thin = Max(0.013f, 0.052f * Exp(-1.9f * long_ / s)) * s * sunk;
            if (trunk) top += new Vector3(0f, -0.09f * s, 0f);
            Vector3 waist = Vector3.Lerp(foot, top, 0.52f) + new Vector3(0.018f * Sin(1.7f * t + i), -0.02f * long_, 0.018f * Cos(1.4f * t + 2f * i));
            _chain++; Rod(top, (trunk ? 0.055f : 0.040f) * s * sunk, waist, thin); Rod(waist, thin, foot, 0.062f * s * sunk);
        }
    }

    bool Holds(Nest n) => n.Arm.After >= 0 && _prey.Holder[n.Arm.After] == n.Arm && n.Arm.Holding;

    public void RenderSlime(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: { } view } fx || _aura is not { On: true }) return;
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = strength * Saturate(alpha * ctx.Alpha), sink = 1f - Smooth(Saturate((_f.Leave - 0.93f) / 0.07f));
        bool tinted = _f.Color.HasValue; uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : SlimeColor.Body;
        // it wells up, and soaks away
        float There(Nest n) { float age = _f.Age - n.Born; return Saturate(1f - Exp(-age * 3.2f) * Cos(age * 6f)) * (n.Left > 0f ? 1f - Smooth(Saturate((_f.Age - n.Left - 0.3f) / 0.8f)) : 1f) * sink; }
        // the farthest first; what is about the character counts as standing where they do
        Span<int> order = stackalloc int[MostNests + 1]; Span<float> far = stackalloc float[MostNests + 1]; int count = 0;
        void Put(int i, float d, Span<int> order, Span<float> far) { int j = count++; for (; j > 0 && far[j - 1] < d; j--) { far[j] = far[j - 1]; order[j] = order[j - 1]; } far[j] = d; order[j] = i; }
        for (int i = 0; i < _nests.Length; i++) { var n = _nests[i]; if (n.On && _f.Age >= n.Born && !Holds(n)) Put(i, Vector3.Distance(n.Foot, view.Eye), order, far); }
        Put(-1, Vector3.Distance(_root, view.Eye), order, far);
        for (int i = 0; i < count; i++)
        {
            _gel.Clear(); _chain = 0; bool all = order[i] < 0; var n = all ? null : _nests[order[i]];
            if (all) Mire(There, sink); else { float there = There(n!); if (there > 0.02f) { Pour(n!, there); Drips(n!, there); } }
            fx.Gel(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_gel), 0.10f * _prey.Scale, a, all ? 1f : 0f, tint, tinted, all ? _seed : n!.Seed);
        }
    }

    /// Drops flung up as one breaks out of its pool, and those that gather along it, hang by a thread and let go: of the same stuff, so that they are lit as it is.
    void Drips(Nest n, float there)
    {
        Feeler arm = n.Arm; float t = _f.Age - arm.Burst;
        if (t is >= 0f and < 1.6f)
            for (int i = 0; i < 12; i++)
            {
                int s = n.Seed + i * 53; float dir = Hash01(s) * Tau, speed = HashRange(s + 1, 0.3f, 1.5f), up = HashRange(s + 2, 1.4f, 3.8f), land = up / 4.9f; if (t > land) continue;
                Vector3 at = arm.Root + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.08f + speed * t) + new Vector3(0f, Max(0.012f, up * t - 4.9f * t * t), 0f), v = new Vector3(Cos(dir) * speed, up - 9.8f * t, Sin(dir) * speed) * 0.014f;
                float r = HashRange(s + 3, 0.013f, 0.030f) * there; _chain++; Rod(at - v, r, at + v + new Vector3(0f, 0.002f, 0f), r * 0.7f);
            }
        for (int i = 0; i < 2 && t > 0.8f && arm.Grown > 0.5f; i++)
        {
            int s = arm.Seed + i * 67; float every = HashRange(s, 1.3f, 2.9f), x = _f.Age / every + Hash01(s + 1), c = Floor(x), u = (x - c) * every;
            Vector3 tip = arm.At(0.15f + 0.8f * Hash01(s + (int)c * 13));
            float hang = Smooth(Saturate(u / 0.8f)), fall = Max(0f, u - 0.8f), y = tip.Y - 0.05f - 0.11f * hang - 4.9f * fall * fall, r = 0.021f * hang * there;
            if (y < n.Foot.Y + 0.02f || tip.Y < n.Foot.Y + 0.30f || r < 0.004f) continue;
            Vector3 at = tip with { Y = y };
            _chain++; Rod(at, r, at + new Vector3(0f, 0.018f + 0.05f * fall, 0f), r * 0.45f);
            if (fall <= 0f) Rod(at + new Vector3(0f, 0.018f, 0f), r * 0.45f, tip, 0.012f);
        }
    }

    /// As shadows: blots of ink with eyes in them, and out of some an arm.
    public void RenderHands(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: { } view } fx || _aura is not { On: true }) return;
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = strength * Saturate(alpha * ctx.Alpha), sink = 1f - Smooth(Saturate((_f.Leave - 0.94f) / 0.06f));
        bool tinted = _f.Color.HasValue; uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        float bearing = Atan2(view.Right.Z, view.Right.X);
        foreach (var n in _nests)
        {
            if (!n.On || _f.Age < n.Born) continue;
            float age = _f.Age - n.Born, shut = n.Left > 0f ? 1f - Smooth(Saturate((_f.Age - n.Left - 0.4f) / 0.6f)) : 1f, full = Smooth(Saturate(n.Arm.Grown * 1.6f));
            float open = (1f - Exp(-age * 5f) * Cos(age * 9f)) * shut * sink, size = Lerp(0.34f, 0.44f, Hash01(n.Seed + 21)) * Lerp(1f, 1.35f, full);
            // each opens its eye for a while, shuts it, and opens it again; none while an arm stands in it
            float beat = _f.Age * HashRange(n.Seed + 22, 0.10f, 0.19f) + Hash01(n.Seed + 23), u = beat - Floor(beat), blink = Smooth(Saturate(u / 0.03f)) * (1f - Smooth(Saturate((u - 0.62f) / 0.03f))) * (1f - Exp(-Abs(u - 0.33f) * 60f));
            Vector3 to = _root - n.Foot; Vector2 flat = new(to.X, to.Z), look = flat.LengthSquared() > 1e-4f ? Vector2.Normalize(flat) : default;
            float c = Cos(bearing), s = Sin(bearing);
            fx.ShadeBlot(n.Foot, size, a, Saturate(open), new(Hash01(n.Seed + 24) < 0.6f ? blink * Eyes * (1f - full) * Saturate(age - 0.8f) : 0f, look.X * c + look.Y * s, -look.X * s + look.Y * c, -bearing), n.Seed % 5, tint, tinted, n.Seed);
        }
        // the farthest arm first
        _ropes.Clear(); Span<int> order = stackalloc int[MostNests]; Span<float> far = stackalloc float[MostNests]; int count = 0;
        for (int i = 0; i < _nests.Length; i++)
        {
            var n = _nests[i]; if (!n.On || _f.Age < n.Born || n.Arm.Hidden) continue;
            float d = Vector3.Distance(n.Arm.At(0.4f), view.Eye); int j = count++;
            for (; j > 0 && far[j - 1] < d; j--) { far[j] = far[j - 1]; order[j] = order[j - 1]; }
            far[j] = d; order[j] = i;
        }
        for (int i = 0; i < count; i++)
        {
            var n = _nests[order[i]];
            n.Arm.DrawHand(fx, a, tint, tinted, Hash01(n.Seed + 25) < 0.45f ? Eyes : 0f);
        }
        foreach (var n in _nests)
        {
            if (!n.On) continue;
            // flakes of it thrown up as one comes out
            float t = _f.Age - n.Arm.Burst; if (t is < 0f or > 1.5f) continue;
            for (int i = 0; i < 12; i++)
            {
                int s = n.Seed + i * 53; float dir = Hash01(s) * Tau, up = HashRange(s + 2, 1.4f, 3.6f), out_ = HashRange(s + 1, 0.3f, 1.5f), drag = (1f - Exp(-t * 2.2f)) / 2.2f;
                Vector3 at = n.Foot + new Vector3(Cos(dir) * (0.08f + out_ * drag), Max(0.01f, up * drag - 0.9f * t * t), Sin(dir) * (0.08f + out_ * drag));
                if (!view.TryProject(at, fx.Screen, out var px, out float w) || w < 0.4f) continue;
                fx.ShadeScrap(px, HashRange(s + 3, 0.018f, 0.050f) * view.PixelsAt(w, fx.Screen), dir + t * HashRange(s + 4, -7f, 7f), Cos(t * HashRange(s + 5, 4f, 9f) + dir), a * (1f - Smooth(Saturate((t - 0.9f) / 0.6f))), w, tint, tinted, s);
            }
        }
    }

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx || _aura is not { On: true }) return;
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = strength * Saturate(alpha * ctx.Alpha) * (1f - Smooth(Saturate((_f.Leave - 0.95f) / 0.05f))), sink = 1f - Smooth(Saturate((_f.Leave - 0.94f) / 0.06f));
        bool tinted = _f.Color.HasValue;
        uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;

        foreach (var n in _nests)
        {
            if (!n.On || _f.Age < n.Born) continue;
            n.Arm.Draw(fx, a, n.Foot.Y, tint, tinted);
            float full = n.Arm.Grown, thick = n.Arm.Thick;
            float age = _f.Age - n.Born, shut = n.Left > 0f ? 1f - Smooth(Saturate((_f.Age - n.Left - 0.5f) / 0.7f)) : 1f;
            fx.Burrow(n.Foot, thick * Lerp(1.35f, 2.35f, Smooth(Saturate(full * 1.6f))), a * sink * shut, Smooth(Saturate(age / 0.4f)) * (0.80f + 0.20f * full), (1f - Exp(-age / 1.6f)) * (0.70f + 0.30f * full), tint, tinted, n.Seed);
        }
        fx.PlaceMeshes();
        foreach (var n in _nests)
            if (n.On) Debris(fx, n, n.Arm, a, tinted ? _f.Color : null);
    }

    static uint Of(Vector4? own, float r, float g, float b, float a)
        => own is { } c ? WithAlpha(Pack(Lerp(r, c.X * (r + g + b) * 0.6f, 0.6f), Lerp(g, c.Y * (r + g + b) * 0.6f, 0.6f), Lerp(b, c.Z * (r + g + b) * 0.6f, 0.6f)), Saturate(a)) : WithAlpha(Pack(r, g, b), Saturate(a));

    /// Clods and grit thrown up as one breaks through, dust, and slime dripping off it.
    void Debris(FxBatch fx, Nest n, Feeler arm, float a, Vector4? own)
    {
        float t = _f.Age - arm.Burst, size = arm.Thick / 0.10f;
        if (t > 2f && arm.Hidden) return;
        for (int h = 0; h < Feeler.Heaves; h++)
        {
            float x = t - arm.Heave(h), force = h == 0 ? 1.2f : 0.7f;
            if (x < 0f || x > 1.7f) continue;
            for (int i = 0; i < (h == 0 ? 15 : 7); i++)
            {
                int s = n.Seed + h * 331 + i * 53;
                float dir = Hash01(s) * Tau, speed = HashRange(s + 1, 0.4f, 2.0f) * force, up = HashRange(s + 2, 1.2f, 4.2f) * force, y = up * x - 4.9f * x * x, land = up / 4.9f, fly = Min(x, land);
                if (x > land + 0.6f) continue;
                Vector3 at = arm.Root + new Vector3(Cos(dir), 0f, Sin(dir)) * (arm.Thick + speed * fly) + new Vector3(0f, Max(0.012f, y), 0f);
                bool wet = i % 4 == 0;
                float fade = a * Saturate((land + 0.6f - x) / 0.35f);
                if (wet) { Vector3 v = new Vector3(Cos(dir) * speed, up - 9.8f * fly, Sin(dir) * speed) * (x < land ? 0.018f : 0f); fx.Spark(FxSpark.Mote, at - v, at + v, 0.012f * size, 0.008f * size, Of(own, 0.42f, 0.46f, 0.16f, fade * 0.8f), 0.55f, s); }
                else fx.Spark(FxSpark.Chip, at, at, HashRange(s + 3, 0.012f, 0.042f) * size, 0.02f, WithAlpha(Pack(0.17f, 0.115f, 0.085f), fade), 0.7f, s);
            }
            for (int i = 0; i < 4; i++)
            {
                int s = n.Seed + h * 331 + i * 59 + 7;
                float dir = Hash01(s) * Tau, grow = 1f - Exp(-x * 2.2f), r = (0.10f + 0.34f * grow) * size * force;
                Vector3 at = arm.Root + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.1f + 0.35f * grow) + new Vector3(0f, 0.08f + 0.30f * grow, 0f);
                fx.Spark(FxSpark.Vapor, at, at, r, r, WithAlpha(Pack(0.30f, 0.26f, 0.21f), a * 0.26f * Saturate(x / 0.05f) * (1f - Smooth(Saturate(x / 1.4f)))), 0.6f, s, softness: 0.25f);
            }
        }
        for (int i = 0; i < 2 && t > 0.8f && arm.Grown > 0.5f; i++)
        {
            int s = arm.Seed + i * 67;
            float every = HashRange(s, 1.1f, 2.6f), x = _f.Age / every + Hash01(s + 1), c = Floor(x), u = (x - c) * every;
            Vector3 tip = arm.At(Hash01(s + (int)c * 13));
            // it gathers, hangs by a thread, and lets go
            float hang = Saturate(u / 0.5f), fall = Max(0f, u - 0.5f), y = tip.Y - 0.05f * hang - 4.9f * fall * fall;
            if (y < n.Foot.Y + 0.01f || tip.Y < n.Foot.Y + 0.25f) continue;
            Vector3 at = tip with { Y = y };
            uint slime = Of(own, 0.50f, 0.52f, 0.24f, a * 0.75f * hang);
            fx.Spark(FxSpark.Mote, at, at + new Vector3(0f, 0.012f + 0.05f * fall, 0f), 0.011f, 0.005f, slime, 0.6f, s);
            if (fall <= 0f) fx.Spark(FxSpark.Mote, at, tip, 0.003f, 0.004f, slime, 0.5f, s);
        }
    }
}

/// Draws an Infestation as slime; any other region is a plain wash of its tint.
internal sealed class RegionSlimePit : RegionMaterial<Infestation>
{
    public override string Name => "region.slime-pit";
    protected override void Draw(Infestation state, in RegionPrimitive r, in MaterialContext ctx) => state.RenderSlime(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}

/// Draws an Infestation as shadows with hands; any other region is a plain wash of its tint.
internal sealed class RegionHaunting : RegionMaterial<Infestation>
{
    public override string Name => "region.haunting";
    protected override void Draw(Infestation state, in RegionPrimitive r, in MaterialContext ctx) => state.RenderHands(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}

/// Draws an Infestation; any other region is a plain wash of its tint.
internal sealed class RegionInfestation : RegionMaterial<Infestation>
{
    public override string Name => "region.infestation";
    protected override void Draw(Infestation state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}