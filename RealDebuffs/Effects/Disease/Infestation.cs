using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

/// Disease in the world. The ground for some way round is riddled with holes. They stay where they are: walking on uncovers more ahead and
/// leaves the rest behind. Out of one whose reach the character comes into bursts a tentacle (Feeler), feels about and takes hold; left behind,
/// it slides back in. When they have hold of enough of someone they lift them off the ground; one that has to stretch for that is relieved by
/// another that comes up beneath the limb. When the debuff ends no more come up, and those there are linger, going back under one after another;
/// whoever they hold just then stays held until the last moment.
/// It says what it has hold of in EffectScene.Hold, which the host may pose the character by. RegionInfestation draws it.
internal sealed class Infestation : IRegionState
{
    /// Yalms: one nest to a square of ground this wide, out to this far from the character.
    const float Cell = 2.25f, Far = 11f;
    /// Full-grown arms at a time, and how near the character must come for one to burst up, and how far off it gives up again.
    const int MostBig = 6, MostRelief = 1;
    /// A holder rooted farther than this from the limb of someone lifted is relieved, at the earliest this long into the lift.
    const float Stretched = 2.4f, ReliefAfter = 2.4f;
    /// Seconds with too few of them on someone standing or walking before another is sent.
    const float LonelyFor = 1.4f;
    /// How far into its going away everything lets go of whoever is still held.
    const float LastHold = 0.92f;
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

    readonly Nest[] _nests = new Nest[MostNests];
    readonly List<Rope> _ropes = new();
    readonly int[] _firsts = new int[1];
    readonly TentacleBodyShape _shape = new();
    readonly Vector3[] _joints = new Vector3[TentacleJoints.Count];
    readonly Prey _prey = new();
    WorldAura _aura = null!;
    CastFrame _f;
    Vector3 _root, _struck;
    bool _safe;
    /// How they go over the ground, and how long since they were last off it in a jump.
    Vector3 _way;
    float _leapt = 9f;
    bool _aloft;
    float _since, _fast;
    int _seed;

    // being lifted, or dragged down
    HoldTake _take;
    int _choice, _takes;
    float _nextStrike, _ripe, _takeEnds, _nextTake, _breather, _liftedAt;
    bool _wasLeaving;
    int _reliefs;
    float _lonely, _summoned;
    readonly float[] _limbRests = new float[Prey.Limbs];

    public Infestation() { for (int i = 0; i < _nests.Length; i++) _nests[i] = new(); }

    /// strength 0..1 of the debuff, which is how hard they pull.
    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float strength)
    {
        _f = f; _aura = aura;
        if (f.Fresh || Vector3.Distance(aura.Root, _root) > 30f)
        {
            _seed = f.Seed; _since = f.Age; _fast = 0f;
            _take = HoldTake.Haul; _ripe = 0f; _takes = 0; _breather = _nextStrike = 0f; _nextTake = f.Age + 2.5f; _wasLeaving = false; _reliefs = 0; _lonely = 0f; _summoned = -9f;
            Array.Clear(_limbRests); _leapt = 9f;
            foreach (var n in _nests) n.On = false;
            Array.Clear(_prey.Holder);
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
        if (f.Leaving != _wasLeaving) { _wasLeaving = f.Leaving; foreach (var n in _nests) if (n.On) n.Arm.Cling(f.Leaving); }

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

        // what they have hold of
        for (int i = 0; i < Prey.Limbs; i++)
            if (_prey.Holder[i] is { Holding: true } h) scene.Hold.Limbs[i] = new LimbPull { Held = true, Pull = h.Pull, Root = h.Root };
        scene.Hold.Strength = strength;
        scene.Hold.Balance = 1f - 0.7f * aura.Hurry;    // a runner's arms are busy
        scene.Hold.Take = _take; scene.Hold.Choice = _choice;
        scene.Hold.Slows = scene.Hold.Any;
        scene.Hold.Stops = _take != HoldTake.Haul || !f.Leaving && _ripe > 0.35f && f.Age > _nextTake;
    }

    /// Where a runner will be; a jump's rise and fall is not on the way there.
    Vector3 Ahead => _aura.Ahead(1f) with { Y = _root.Y };

    /// The ground's height near the character; the height they stand at where nothing can say.
    float Ground(Vector3 p)
    {
        float y = _aura.View.GroundAt(p);
        return _aloft && Abs(y - _aura.Root.Y) < 1e-3f ? _root.Y : y;
    }

    /// Two limbs held for a while are enough to take someone off their feet. It lasts some ten seconds, or until they run; then all let go at once and rest.
    void Take(float dt, float speed)
    {
        _prey.Drop = false;
        int mask = 0, held = 0;
        for (int i = 0; i < Prey.Limbs; i++) if (_prey.Holder[i] is { Holding: true }) { mask |= 1 << i; held++; }
        float now = _f.Age;
        if (_take == HoldTake.Haul)
        {
            _ripe = held >= 2 && (mask & 3) != 0 && speed < 3f && !_f.Leaving ? _ripe + dt * (held > 2 ? 1.6f : 1f) : 0f;
            if (_ripe > 0.9f && now > _nextTake && !_aloft)
            {
                int s = _seed + ++_takes * 6151;
                _take = HoldTake.Lift; _liftedAt = now;
                _choice = s & 0xFFFF; _takeEnds = now + HashRange(s + 1, 11f, 16f);
            }
        }
        else if ((_f.Leaving ? _f.Leave > LastHold : now > _takeEnds) || held < 2 || (mask & 3) == 0 || _fast > 0.3f)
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
                if (away > Far || Flat(foot, _struck) < Haven) continue;
                Nest? free = null; bool sown = false;
                foreach (var n in _nests)
                {
                    if (n.On && n.X == x && n.Z == z) { sown = true; break; }
                    if (!n.On) free ??= n;
                }
                if (sown) continue;
                if (free == null) return;
                Plant(free, x, z, foot, s, _f.Age + (first ? Start + away * 0.09f + 0.35f * Hash01(s + 3) : 0.45f * Hash01(s + 3)));
            }
    }

    void Plant(Nest n, int x, int z, Vector3 foot, int s, float born)
    {
        foot.Y = Ground(foot);
        n.On = true; n.X = x; n.Z = z; n.Foot = foot; n.Seed = s; n.Born = born; n.Left = 0f; n.Bored = 0f;
        float size = HashRange(s + 4, 0.80f, 1f);
        n.Arm.Begin(foot, HashRange(s + 6, 3.6f, 4.3f) * (0.4f + 0.6f * size), HashRange(s + 7, 0.088f, 0.116f) * size, born, s, ((x * 3 + z * 2) % 8 + 8) % 8);
    }

    /// Someone lifted by a tentacle rooted far off to the side gets another beneath that limb, which wraps on before the far one lets go.
    void Relieve()
    {
        if (_take != HoldTake.Lift || _f.Age < _liftedAt + ReliefAfter || _f.Leave > 0.75f)
        {
            foreach (var n in _nests) if (n.On && n.Arm.Relieving && _f.Age > _summoned + 2.5f) n.Arm.Shrink();
            Summon();
            return;
        }
        int under = 0;
        foreach (var n in _nests) if (n.On && n.Arm.Relieving) under++;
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

    /// One or two that cannot lift someone by themselves, with nothing else in reach, are joined by another that comes up beneath a free limb.
    void Summon()
    {
        int held = 0; bool arm = false;
        for (int i = 0; i < Prey.Limbs; i++) if (_prey.Holder[i] is { Holding: true }) { held++; arm |= i < 2; }
        _lonely = _take == HoldTake.Haul && !_safe && !_f.Leaving && !_aloft && !_prey.Running && _f.Age > _nextTake && (held < 2 || !arm) ? _lonely + _f.Dt : 0f;
        if (_lonely < LonelyFor || _f.Age < _summoned + 2.5f) return;
        int limb = -1;
        for (int i = 0; i < Prey.Limbs && limb < 0; i++) if (_prey.Holder[i] == null) limb = i;
        Nest? free = null;
        foreach (var n in _nests) if (!n.On) { free = n; break; }
        Vector3 on = _way * 0.8f;       // where a walker will have got to
        if (limb < 0 || free == null || Beneath(limb, _root + _way, on) is not { } foot) return;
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
                foot.Y = Ground(foot with { Y = _root.Y });
                if (Abs(foot.Y - _root.Y) > 1.2f || Crowded(foot)) continue;
                Vector3 p1 = foot + new Vector3(0f, 0.6f, 0f), p2 = at + dir * 0.3f, last = foot;
                float through = 0f;
                for (int i = 1; i <= 12; i++) { Vector3 next = TentaclePoseMath.CubicBezier(foot, p1, p2, at, i / 12f); through += _shape.Penetration(last, next, 0.03f, limb); last = next; }
                Vector3 out_ = foot - _root; out_.Y = 0f;
                float score = through * 20f + Abs(angle) / PI * 0.3f + ring * 0.25f + 0.8f * Max(0f, Vector3.Dot(TentaclePoseMath.NormalizeOr(out_, Vector3.Zero), eye) - 0.5f);
                if (score < least) { least = score; best = foot; }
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
        int big = 0;
        // a runner is met by what is ahead
        Vector3 soon = Vector3.Lerp(_root, Ahead, 0.55f);
        Vector3 eye = _aura.View.Eye - _root; eye.Y = 0f;
        eye = eye.LengthSquared() > 0.01f ? Vector3.Normalize(eye) : default;
        foreach (var n in _nests)
        {
            if (!n.On) continue;
            float d = Min(Flat(n.Foot, _root), Flat(n.Foot, soon));
            n.Bored = d > (_safe ? BeyondRim : Beyond) ? n.Bored + _f.Dt : 0f;
            if (_prey.Running && !n.Arm.Holding && Vector3.Dot(n.Foot - _root, _way) < -1.5f * _way.Length()) n.Bored = 1f;      // run past
            if (n.Bored > 0.35f) n.Arm.Shrink();
            if (n.Arm.Big || n.Arm.Grown > 0.6f) big++;     // one sliding back under makes room for the next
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
        _prey.Armed = _prey.Holder[0] != null || _prey.Holder[1] != null;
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
        _shape.Build(_joints, 1.1f);
    }

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx || _aura is not { On: true }) return;
        float strength = _f.Leave < 0.999f ? Saturate(_f.Alpha / (1f - _f.Leave)) : 0f, a = strength * Saturate(alpha * ctx.Alpha) * (1f - Smooth(Saturate((_f.Leave - 0.95f) / 0.05f))), sink = 1f - Smooth(Saturate((_f.Leave - 0.94f) / 0.06f));
        bool tinted = _f.Color.HasValue;
        uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;

        // first every arm, so that the holes know whose shadows fall on them
        foreach (var n in _nests)
        {
            if (!n.On || _f.Age < n.Born) continue;
            Array.Fill(_firsts, -1);
            _firsts[0] = n.Arm.Draw(fx, a, n.Foot.Y, tint, tinted);
            float full = n.Arm.Grown, thick = n.Arm.Thick;
            float age = _f.Age - n.Born, shut = n.Left > 0f ? 1f - Smooth(Saturate((_f.Age - n.Left - 0.5f) / 0.7f)) : 1f;
            fx.Burrow(n.Foot, thick * Lerp(1.35f, 2.35f, Smooth(Saturate(full * 1.6f))), a * sink * shut, Smooth(Saturate(age / 0.4f)) * (0.80f + 0.20f * full), (1f - Exp(-age / 1.6f)) * (0.70f + 0.30f * full), _firsts, tint, tinted, n.Seed);
        }
        fx.PlaceTentacles();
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

/// Draws an Infestation; any other region is a plain wash of its tint.
internal sealed class RegionInfestation : RegionMaterial<Infestation>
{
    public override string Name => "region.infestation";
    protected override void Draw(Infestation state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
