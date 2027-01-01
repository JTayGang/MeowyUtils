using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework;

/// What a nest's arms know of the character, shared so that no two are after the same limb.
internal sealed class Prey
{
    public const int Limbs = TentacleHoldController.Limbs;   // left forearm, right forearm, left shin, right shin
    public readonly Vector3[] From = new Vector3[Limbs], To = new Vector3[Limbs];
    public readonly Feeler?[] Holder = new Feeler?[Limbs];
    public Vector3 Root, Chest, Forward, Velocity;
    public float Scale = 1f, Speed;
    public bool Known, Running;
    /// In the middle of a jump, or barely down from one: nothing slows them until they land, so whoever has hold gives, and hangs on.
    public bool Leaping;
    public int Taken, Free;
    /// The limbs any of them may go for, a bit each.
    public int Sought = 15;
    /// The character is being lifted or held down: whoever has hold keeps it. Drop: everyone lets go, together.
    public bool Kept, Drop;
    /// How thick each limb is, where that was measured.
    public LimbSkinProfile?[]? Skin;
    /// An arm of theirs is held already; and a leg.
    public bool Armed, Legged;
}

/// One tentacle waiting under a hole in the ground. It bursts out when someone comes within its reach (Swell) and slides back in when they are gone
/// (Shrink). Left alone it sways, coils and gropes; near someone it turns its suckers to them, uncurls and makes a grab.
/// Once it is round a limb it hauls the way a living thing does: a yank, a strain, a rest. Walked away from it goes taut, slips and recoils.
internal sealed class Feeler
{
    public const int Heaves = 3;
    const int Nodes = 24, Fine = 116;
    const float WithdrawSecs = 0.75f;

    enum Mode : byte { Idle, Reach, Hold, LetGo }

    /// It is an arm with a hand at its end (Hysteria's), which grips rather than winds itself round, and goes for the legs first.
    public bool Hand;
    /// It is a rope of slime (Poison's): it goes for limbs as a hand does, and closes over them.
    public bool Slime;
    /// How far the hand is closed on the limb it has, 0..1; and where the grip is.
    float _shut; Vector3 _gripAt, _gripAxis, _gripAway; float _gripGirth;
    /// A hand's length.
    float Palm => Thick * 3.9f;

    readonly Sinew _sinew = new(Nodes);
    /// Its line for the others to keep clear of; see Elbowroom.
    public readonly Rope Rope = new(Nodes);
    readonly TentacleSkinWrap _wrap = new();
    readonly TentacleBodyCollider _collider = new();
    readonly Vector3[] _guide = new Vector3[Nodes], _line = new Vector3[Nodes], _belly = new Vector3[ArmShape.Rows], _at = new Vector3[ArmShape.Rows], _want = new Vector3[ArmShape.Rows];
    readonly float[] _radius = new float[ArmShape.Rows], _along = new float[ArmShape.Rows];
    /// How far it can take hold, and how far it draws out, in its own lengths.
    const float Grasp = 0.92f, Drawn = 1.40f;
    static readonly LimbSkinProfile Forearm = LimbSkinProfile.Forearm(), Shin = LimbSkinProfile.Shin();

    float _length, _big, _burst, _shrunk, _from0, _stretch, _pace, _since, _ready, _until, _left, _rest, _over, _tension, _rouse, _agitation, _now, _grab, _bunch, _bite, _shift, _keen;
    int _coil, _bout, _facedRows, _ordered = -1, _first;
    bool _begun, _faced, _clings, _striking, _turned;
    Mode _mode;
    LimbSkinProfile? _skin;

    public Vector3 Root { get; private set; }
    public float Born { get; private set; }
    /// When it last burst into its full size, far in the past if it never has; and whether it is that size or on its way there.
    public float Burst => _burst;
    public bool Big { get; private set; }
    /// How long it is when full grown.
    public float Span => _big;
    public float Thick { get; private set; }
    public int Seed { get; private set; }
    /// The limb it is after or has hold of, or -1.
    public int After { get; private set; } = -1;
    public bool Holding => _mode == Mode.Hold;
    /// How far it drags the limb it has hold of, world.
    public Vector3 Pull { get; private set; }
    /// How much of it is out of the ground, 0..1. Hidden: nothing is, and it costs nothing.
    public float Grown { get; private set; }
    public bool Hidden => Grown < 0.015f;
    /// Back under long enough to come up again.
    public bool Rested => Hidden && !Big && _now > Born + 0.3f && _now > _shrunk + 3f;
    /// Told to take over a limb from another that has to stretch for it, and has not yet.
    public bool Relieving => _ordered >= 0;
    /// The limb it was sent up for.
    public int Ordered => _ordered;

    public void Begin(Vector3 root, float length, float thick, float born, int seed, int stance)
    {
        _first = stance;
        Root = root; _length = _big = length; Thick = thick; Born = born; _pace = 1f; Seed = seed;
        _burst = -99f; _shrunk = -99f; _from0 = 0f; _stretch = 1f; Big = false; _ordered = -1; _clings = false;
        _striking = false;
        _shut = 0f; _gripAway = default;
        _mode = Mode.Idle; After = -1; Pull = default; Grown = 0f; _left = 0f; _begun = _faced = false; _tension = _over = _rouse = _bunch = 0f; _agitation = 1f;
        _ready = born + HashRange(seed + 4, 1.0f, 3.0f); _bout = 0;
        _wrap.Reset(); _collider.Reset();
    }

    /// Bursts up to its full size; pace below 1 is quicker.
    public void Swell(float pace)
    {
        if (Big || _left > 0f || !Hidden) return;
        Big = true; _begun = _faced = false; _mode = Mode.Idle; _collider.Reset(); _burst = _now; _pace = pace; _agitation = 1f; _ready = _now + HashRange(Seed + 4, 0.35f, 0.9f) * pace;
    }

    /// Bursts up under someone running by, and grabs at once.
    public void Strike(float now) { _now = now; Swell(0.30f); _striking = true; _ready = now; }

    /// Bursts up, for the one purpose of taking over a limb another holds.
    public void Relieve(int limb, float now) { _now = now; Swell(0.6f); _ordered = limb; }

    /// It keeps the hold it has until everything lets go.
    public void Cling(bool on) => _clings = on && _mode == Mode.Hold;

    /// Lets go and slides back under.
    public void Shrink()
    {
        if (!Big) return;
        Big = false; _striking = false; _shrunk = _now; _from0 = Grown; _ordered = -1;
        if (_mode is Mode.Reach or Mode.Hold) Turn(Mode.LetGo);
    }

    public void Withdraw()
    {
        if (_left > 0f) return;
        _left = Max(_now, 1e-3f);
        if (_mode is Mode.Reach or Mode.Hold) Turn(Mode.LetGo);
    }

    public float Heave(int k) => k == 0 ? 0f : k == 1 ? HashRange(Seed + 61, 0.16f, 0.30f) * _pace : HashRange(Seed + 62, 0.42f, 0.70f) * _pace;

    /// It shoulders its way out: half of it at once, then again, and again.
    float Out(float t)
    {
        float g = 0f;
        for (int k = 0; k < Heaves; k++) { float x = t - Heave(k); if (x > 0f) g += (k == 0 ? 0.50f : k == 1 ? 0.28f : 0.22f) * (1f - Exp(-x * (k == 0 ? 13f : 9f))); }
        return g;
    }

    void Turn(Mode to)
    {
        if (_mode == to) return;
        _mode = to; _since = _now; _turned = true;
    }

    public void Step(float dt, float now, Prey prey, TentacleBodyShape body)
    {
        _now = now; _body = prey.Known ? body : null;
        float last = Grown;
        _length = _big * _stretch;
        Grown = (Big ? Out(now - _burst) : _from0 * (1f - Smooth(Saturate((now - _shrunk - 0.15f) / 0.95f)))) * (_left > 0f ? 1f - Smooth(Saturate((now - _left) / WithdrawSecs)) : 1f);
        if (Hidden) { Release(prey); _mode = Mode.Idle; return; }
        _agitation = Max(_agitation * Exp(-dt / 0.8f), Saturate(Abs(Grown - last) / Max(dt, 1e-4f) * 0.5f));

        Think(dt, prey);
        _shut += ((_mode == Mode.Hold ? 1f : 0f) - _shut) * (1f - Exp(-dt * (_mode == Mode.Hold ? 16f : 7f)));
        _bunch += ((_mode == Mode.Hold ? 0.8f + 0.2f * _tension : 0f) - _bunch) * (1f - Exp(-dt * 6f));
        float length = Max(0.10f, _length * Grown);
        float root, tip, glue = 0f;
        switch (_mode)
        {
            case Mode.Reach: Reach(prey, length); root = 24f; tip = 15f; break;
            // it closes quickly, and from then on goes wherever the limb does
            case Mode.Hold when Wrap(prey, dt): root = 18f; tip = 17f; glue = Smooth(Saturate((now - _since) / 0.45f)); break;
            case Mode.LetGo: Free(length, prey); root = 13f; tip = 8f; break;
            default: Free(length, prey); root = 13f; tip = 7f; break;
        }
        _guide[0] = Root;
        if (!_begun) { _sinew.Place(_guide); Rope.Rest(); _begun = true; }
        float floor = Root.Y + 0.35f * Thick;
        _sinew.Step(_guide, dt, root, tip, glue, _coil, _turned, floor);
        _turned = false;
        // round the body rather than through it
        _sinew.Pos.CopyTo(_line, 0);
        if (prey.Known && Vector3.DistanceSquared(prey.Root, Root) < 25f)
        {
            _collider.Prepare(body, Nodes, _mode == Mode.Hold ? _coil : Nodes, After, Thick, Root);
            _collider.Route(_line, floor, dt);
        }
        else _collider.Reset();

        float taper = Lerp(ArmShape.Slim, ArmShape.Bunched, _bunch), whole = 0f;
        for (int i = 1; i < Nodes; i++) whole += Vector3.Distance(_line[i], _line[i - 1]);
        for (int i = 0; i < Nodes; i++)
        {
            Rope.Tube[i] = ArmShape.Radius(whole * (1f - i / (Nodes - 1f)), Thick, _length, taper);
            Rope.Give[i] = Smooth(Saturate(i / 5f)) * (_mode == Mode.Hold ? Smooth(Saturate((_coil - i) / 4f)) : 1f);
        }
        _line.CopyTo(Rope.Line, 0); Rope.Floor = floor;
    }

    /// After the others have been made room for: where it is drawn.
    public void Settle(float dt, Prey prey)
    {
        if (Hidden) return;
        for (int i = 1; i < Nodes; i++) { _line[i] += Rope.Aside[i]; if (_line[i].Y < Rope.Floor) _line[i].Y = Rope.Floor; }
        Face(dt, prey);
    }

    void Release(Prey prey) { if (After >= 0) { if (prey.Holder[After] == this) prey.Holder[After] = null; After = -1; } Pull = default; }

    // ---- what it does ----

    float Rouse(float dt, Prey prey)
    {
        float near = prey.Known ? Vector3.Distance(prey.Root, Root) : 99f;
        _rouse += ((near < _big * 1.25f ? 1f : near < _big * 2.2f ? 0.45f : 0f) - _rouse) * (1f - Exp(-dt * 1.8f));
        return near;
    }

    void Think(float dt, Prey prey)
    {
        float t = _now - _since, near = Rouse(dt, prey);
        // never two at one limb, but for the moment in which one takes over from another during a lift
        if (_mode is Mode.Reach or Mode.Hold && prey.Holder[After] != this && !(_ordered >= 0 && prey.Kept)) { LetGo(prey); return; }
        _keen += ((prey.Free > 0 || prey.Taken == 0 ? 1f : 0f) - _keen) * (1f - Exp(-dt * 1.6f));
        // muscle gives: reaching, or hauling someone up, it draws out longer and thinner than it stands
        float need = _mode == Mode.Reach || (prey.Kept || prey.Leaping) && _mode == Mode.Hold ? Math.Clamp(Vector3.Distance(Root, prey.To[After]) * (_mode == Mode.Reach ? 1.28f : 1.16f) / _big, 1f, prey.Leaping ? 1.5f * Drawn : Drawn) : 1f;
        _stretch += (need - _stretch) * (1f - Exp(-dt * (prey.Leaping ? 12f : 5f)));
        switch (_mode)
        {
            case Mode.Idle:
                if (_ordered >= 0)
                {
                    if (!prey.Known || prey.Drop || Grown < 0.75f) break;
                    // sent to a free limb rather than to take one over: another may have got there first
                    if (!prey.Kept)
                    {
                        int free = prey.Holder[_ordered] == null && (prey.Sought >> _ordered & 1) != 0 ? _ordered : Pick(prey);
                        _ordered = -1;
                        if (free < 0) { _ready = _now + 0.4f; break; }
                        prey.Holder[free] = this; prey.Free--;
                        After = free; _grab = 0.42f; _bout++; _agitation = 1f;
                        Turn(Mode.Reach);
                        break;
                    }
                    After = _ordered; _grab = 0.42f; _bout++; _agitation = 1f;
                    Turn(Mode.Reach);
                    break;
                }
                if (!Big || _left > 0f || !prey.Known || prey.Drop || prey.Free <= 0 || _now < _ready || Grown < (_striking || prey.Running ? 0.70f : 0.93f)) break;
                int limb = Pick(prey);
                if (limb < 0) { _ready = _now + 0.4f; break; }
                After = limb; prey.Holder[limb] = this; prey.Free--;
                _grab = HashRange(Seed + ++_bout * 17, 0.42f, 0.62f) * (prey.Running ? 0.40f : 1f); _agitation = 1f; _striking = false;
                Turn(Mode.Reach);
                break;
            case Mode.Reach:
                // it has the limb when any of its outer half lies against it: the tip itself swings on past
                float miss = Miss(prey);
                if (near > _big * (prey.Leaping ? 1.7f : 1.25f) || prey.Drop) LetGo(prey);
                else if (t > _grab && miss < (prey.Running ? 0.60f : 0.22f) || t > 0.85f && miss < 0.45f || t > 1.25f && miss < 0.80f)
                {
                    _skin = prey.Skin?[After];        // the same for as long as it holds on
                    _wrap.Reset(); _rest = Vector3.Distance(Root, prey.To[After]); _over = 0f; _tension = 0f; _agitation = 1f;
                    _bite = prey.Leaping ? 0.15f : 1f; _shift = 0f;
                    _until = _now + HashRange(Seed + _bout * 29, 7f, 14f);
                    Turn(Mode.Hold);
                }
                else if (t > 1.6f) { LetGo(prey); _ready = _now + 0.45f; }     // it closed on nothing, and tries again
                break;
            case Mode.Hold:
                if (_ordered >= 0 && t > 0.15f)     // the one that had to stretch gives it up almost at once
                {
                    Feeler? far = prey.Holder[After];
                    prey.Holder[After] = this; _ordered = -1;
                    if (far != null && far != this) far.Shrink();
                }
                Haul(dt, t, prey);
                break;
            case Mode.LetGo:
                if (t > 0.8f) { _mode = Mode.Idle; _since = _now; }
                break;
        }
    }

    /// How far its outer half is from the limb it is after.
    float Miss(Prey prey)
    {
        Vector3 a = prey.From[After], d = prey.To[After] - a;
        float least = 99f, l2 = Max(d.LengthSquared(), 1e-6f);
        for (int i = 9; i < Nodes; i++)
        {
            Vector3 p = _line[i];
            least = Min(least, Vector3.Distance(p, a + d * Saturate(Vector3.Dot(p - a, d) / l2)));
        }
        return least;
    }

    /// The limb that suits it best of those nothing is after and it can reach: a near one, on its own side, and an arm rather than a leg.
    int Pick(Prey prey)
    {
        int best = -1; float least = 99f;
        for (int i = 0; i < Prey.Limbs; i++)
        {
            if (prey.Holder[i] != null || (prey.Sought >> i & 1) == 0) continue;
            // someone running is grabbed where they are about to be
            float d = Vector3.Distance(Root, prey.Running ? prey.To[i] + prey.Velocity * 0.25f : prey.To[i]);
            if (d > _big * Grasp) continue;
            d += (Hand ? i >= 2 ? 0f : prey.Legged ? 0.1f : 0.7f : i < 2 ? 0f : prey.Armed ? 0.1f : 0.7f) + 0.4f * Hash01(Seed + _bout * 7 + i);
            // not from across the body
            if (Vector3.Dot(prey.To[i] - prey.Root, Root - prey.Root) < -0.02f) d += 0.5f;
            if (d < least) { least = d; best = i; }
        }
        return best;
    }

    void Haul(float dt, float t, Prey prey)
    {
        Vector3 to = Root + new Vector3(0f, 0.25f, 0f) - prey.To[After];
        float dist = Vector3.Distance(Root, prey.To[After]);
        // a yank, a strain that trembles, and a rest to get its breath
        float every = HashRange(Seed + 71, 1.7f, 2.9f), x = t / every, bout = Floor(x), p = x - bout, hard = HashRange(Seed + (int)bout * 37, 0.55f, 1f);
        float work = p < 0.10f ? Smooth(p / 0.10f) : p < 0.55f ? 0.86f + 0.07f * Sin(_now * 21f) + 0.05f * Sin(_now * 34f) : 0.86f * (1f - Smooth(Saturate((p - 0.55f) / 0.22f)));
        work = 0.22f + 0.78f * work * hard;
        // someone walking off stretches it, and it gives nothing back
        _rest = Min(_rest, dist + 0.10f);
        float stretch = Max(0f, dist - _rest);
        _tension += (Saturate(Max(work, stretch * 2.2f)) - _tension) * (1f - Exp(-dt * 16f));
        _agitation = Max(_agitation, _tension * 0.8f);
        float ease = Smooth(Saturate((t - 0.25f) / 0.45f)), leg = After >= 2 ? 0.85f : 1f;
        _bite += ((prey.Leaping ? 0.15f : 1f) - _bite) * (1f - Exp(-dt * (prey.Leaping ? 14f : 4f)));     // on someone flying past it can only trail along
        Pull = Vector3.Normalize(to) * (_bite * (0.045f + 0.185f * _tension + 0.10f * Saturate(stretch)) * leg * ease * prey.Scale);
        if (prey.Kept) _until = Max(_until, _now + 0.5f);
        _over = prey.Leaping ? 0f : !prey.Kept && (stretch > 0.90f || dist > _length * 0.90f) || prey.Speed > 2.6f && t > 1.3f ? _over + dt : Max(0f, _over - dt);
        if (prey.Drop || _over > 0.55f || dist > _length * (prey.Leaping ? 1.6f : prey.Kept ? 1.15f : 0.96f) || _now > _until && !_clings) { _agitation = 1f; LetGo(prey); }
    }

    void LetGo(Prey prey)
    {
        Release(prey); _ordered = -1; _clings = false;
        _ready = _now + HashRange(Seed + _bout * 41, 0.9f, 2.6f) + (prey.Drop ? 3f : 0f);
        Turn(Mode.LetGo);
    }

    // ---- the shape it wants ----

    /// The ways of standing about, no two neighbours alike and none kept for long: how much of the arm is out of the ground, and at each place along it
    /// how far it leans from upright, which way (from the character round), and how far it is bent to the side.
    enum Stance { Rearing, Crawling, Corkscrew, Arching, Peeking, Sweeping, Hooked, Coiled, Grasping, Groping, Elbowed, Clawing, Beckoning, Swaying, Peeping, Fanning }
    const int Stances = 8;
    static readonly Stance[] HandStances = [Stance.Grasping, Stance.Clawing, Stance.Swaying, Stance.Groping, Stance.Peeping, Stance.Elbowed, Stance.Fanning, Stance.Beckoning];
    /// Slime's: nothing in it can bend sharply or stand up straight for long.
    static readonly Stance[] SlimeStances = [Stance.Swaying, Stance.Peeping, Stance.Groping, Stance.Arching, Stance.Peeking, Stance.Fanning, Stance.Peeping, Stance.Swaying];
    /// How a hand is held in each of those: fingers spread, and curled.
    static readonly Vector2[] HandHeld = [new(1.0f, 0.10f), new(0.9f, 0.62f), new(0.55f, 0.42f), new(0.95f, 0.16f), new(0.85f, 0.30f), new(0.35f, 0.34f), new(1.0f, 0.06f), new(0.40f, 0.50f)];
    static readonly float[] StanceOut = [0.58f, 0.92f, 0.66f, 0.92f, 0.27f, 0.62f, 0.60f, 0.78f, 0.58f, 0.78f, 0.72f, 0.92f, 0.62f, 0.68f, 0.30f, 0.70f];

    Vector3 Bend(Stance k, float u, float t, float ph, float w)
    {
        float end = Saturate((u - 0.5f) / 0.5f), sway = Sin(w * t - 3.4f * u + ph), lively = 0.7f + 0.3f * Sin(w * 0.63f * t + ph * 2f);
        switch (k)
        {
            // drawn back like a snake about to strike, its end bent forward over the bow
            case Stance.Rearing: return new(-0.75f * Sin(PI * Min(1f, u * 1.35f)) + 2.5f * Smooth(end) + 0.15f * sway, 0.35f * Sin(w * 0.5f * t + ph), 0.22f * u * sway);
            // up and straight down again, then along the ground in slow bends with its tip lifted, tasting
            case Stance.Crawling: return new(Lerp(0.15f, 1.62f, Smooth(Saturate(u / 0.16f))) - 1.15f * lively * Smooth(Saturate((u - 0.80f) / 0.20f)), 0.75f * u * Sin(7.5f * u - 1.3f * w * t + ph), 0f);
            // wound about nothing, turning
            case Stance.Corkscrew: return new(0.25f + 0.70f * Smooth(Saturate(u / 0.3f)) * (0.8f + 0.2f * lively), 10.5f * u + 0.55f * w * t + ph, 0f);
            // over in a low hoop and back to the ground, where the end lies feeling about
            case Stance.Arching: return new(u < 0.68f ? 2.75f * Smooth(u / 0.68f) : 2.75f - 1.15f * Smooth(Saturate((u - 0.68f) / 0.14f)), 0.9f * Smooth(end) * Sin(w * t + ph), 0.10f * sway);
            // only its end out, looking round
            case Stance.Peeking: return new(0.15f + 1.5f * u * u + 0.35f * u * Sin(2.6f * w * t + ph), 1.3f * Sin(1.1f * w * t + ph) + 0.8f * u * Sin(2.1f * w * t), 0f);
            // laid over and swung from side to side, the end trailing
            case Stance.Sweeping: return new(0.35f + 0.85f * Smooth(Saturate(u / 0.45f)) + 0.4f * end * lively, 1.25f * Sin(0.9f * w * t + ph - 1.5f * u), 0.35f * u * Cos(0.9f * w * t + ph - 1.5f * u));
            // over at the top, its end curled in
            case Stance.Hooked: return new(-0.20f * (1f - u) + 1.25f * u * u + 5.0f * lively * end * end + 0.3f * u * Sin(1.35f * w * t - 5.2f * u + ph), 0.2f * Sin(ph), 0.35f * (0.25f + u) * sway);
            // a hand's. Straight up, stretching for something overhead
            case Stance.Grasping: return new(0.10f + 0.16f * sway * u, 0.8f * Sin(0.5f * w * t + ph), 0.16f * Sin(0.8f * w * t + ph));
            // low and nearly straight out, feeling its way forward
            case Stance.Groping: return new(Lerp(0.45f, 1.42f, Smooth(Saturate(u / 0.40f))) - 0.30f * end * lively, 0.55f * Sin(0.8f * w * t + ph), 0.12f * sway);
            // up to an elbow, and the forearm level from there with the hand cocked back
            case Stance.Elbowed: return new(Lerp(-0.18f, 1.50f, Smooth(Saturate((u - 0.40f) / 0.14f))) + 0.12f * sway - 0.95f * lively * Smooth(Saturate((u - 0.84f) / 0.12f)), 0.7f * Smooth(end) * Sin(0.7f * w * t + ph) + (Seed % 2 == 0 ? 0.6f : -0.6f), 0f);
            // the elbow up, the hand flat on the ground and dragging at it
            case Stance.Clawing: return new(u < 0.42f ? 0.55f : Lerp(0.55f, 2.35f, Smooth(Saturate((u - 0.42f) / 0.14f))) - 0.80f * Smooth(Saturate((u - 0.80f) / 0.14f)), 0.35f * Sin(0.6f * w * t + ph), 0.05f * sway);
            // leaning away, the wrist calling them nearer
            case Stance.Beckoning: return new(-0.42f + 0.25f * u + (0.75f + 0.55f * Sin(2.4f * w * t + ph)) * Smooth(Saturate((u - 0.80f) / 0.16f)), 0.3f * Sin(0.5f * w * t + ph), 0.10f * sway);
            // upright in an S, like weed in a current
            case Stance.Swaying: return new(0.12f, 0.4f * Sin(ph), 0.95f * Sin(6.6f * u - 0.9f * w * t + ph) * (0.45f + 0.55f * u));
            // little more than the hand out of the hole, looking about
            case Stance.Peeping: return new(0.15f + 0.45f * u * (1f + Sin(1.2f * w * t + ph)), 1.3f * Sin(0.9f * w * t + ph), 0f);
            // laid over to one side at a slant, straight, waving slowly
            case Stance.Fanning: return new(0.62f + 0.30f * Sin(0.8f * w * t + ph), (Seed % 2 == 0 ? 1.35f : -1.35f) + 0.35f * u * sway, 0f);
            // down flat, rolled up like a spring, tightening and slackening
            default: return new(Lerp(0.3f, 1.50f, Smooth(Saturate(u / 0.14f))), (6.5f + 2.2f * lively) * u * (0.55f + 0.75f * u) + ph, 0f);
        }
    }

    /// How much of an arm's idle length shows during one stance: most are short, a few still tall.
    float Brief(float stance) { float h = Hash01(Seed + 13); return Lerp(0.40f, 0.82f, h * h) * HashRange(Seed + 14 + ((int)stance & 1023) * 31, 0.86f, 1.16f); }

    void Free(float length, Prey prey)
    {
        float t = _now, ph = Hash01(Seed + 7) * Tau, w = HashRange(Seed + 8, 0.55f, 0.95f);
        Vector3 to = prey.Known ? prey.Root - Root : default; to.Y = 0f;
        float home = Hash01(Seed + 9) * Tau;
        Vector3 own = new(Sin(home), 0f, Cos(home)), toward = to.LengthSquared() > 1e-4f ? Vector3.Normalize(to) : own;
        // with nothing left to take hold of it turns elsewhere
        own = Vector3.Lerp(own, -toward, 0.6f * (1f - _keen));
        toward = Vector3.Normalize(Vector3.Lerp(own, toward, (0.30f + 0.60f * _rouse) * _keen) + new Vector3(1e-4f, 0f, 0f));
        Vector3 side = Vector3.Cross(Vector3.UnitY, toward);
        float turn = t / HashRange(Seed + 10, 5.5f, 9f) + Hash01(Seed + 11), whole = Floor(turn), into = Smooth(Saturate((turn - whole) / 0.24f));
        int Held(float n) => ((_first + (int)n * 3) % HandStances.Length + HandStances.Length) % HandStances.Length;
        Stance At(float n) => Slime ? SlimeStances[Held(n)] : Hand ? HandStances[Held(n)] : (Stance)(((_first + (int)n * 3) % Stances + Stances) % Stances);
        Stance was = At(whole - 1f), now = At(whole);
        if (Hand) _held = Vector2.Lerp(HandHeld[Held(whole - 1f)], HandHeld[Held(whole)], into);
        // now and then it feels for something in short jabs
        float b = turn * 2f + 0.3f - Floor(turn * 2f + 0.3f), jab = Smooth(Saturate(b / 0.06f)) * (1f - Smooth(Saturate((b - 0.22f) / 0.10f))) * (0.6f + 0.4f * Sin(t * 9f + ph));
        float recoil = _mode == Mode.LetGo ? 3.0f * (1f - Smooth(Saturate((_now - _since) / 0.8f))) : 0f;
        float outside = Lerp(StanceOut[(int)was], StanceOut[(int)now], into) * HashRange(Seed + 12, 0.85f, 1.12f);

        // an arm that is only looking about keeps short, each to its own length and never quite the same; it draws out when it goes for someone
        if (Hand) outside *= Lerp(Brief(whole - 1f), Brief(whole), into) * (1f + 0.06f * Sin(0.8f * w * t + ph));

        Vector3 p = Root;
        float shown = length * Min(1f, outside), step = shown / (Nodes - 1f);
        for (int i = 0; i < Nodes; i++)
        {
            _guide[i] = p;
            float u = (i + 0.5f) / (Nodes - 1f), end = Saturate((u - 0.46f) / 0.54f);
            Vector3 c = Vector3.Lerp(Bend(was, u, t, ph, w), Bend(now, u, t, ph, w), into);
            float lean = c.X + 0.35f * jab * _keen * u + recoil * end * end, s = c.Z + 0.10f * u * Sin(2.3f * w * t - 6.5f * u + ph);
            Vector3 d = (Vector3.UnitY * Cos(lean) + (toward * Cos(c.Y) + side * Sin(c.Y)) * Sin(lean)) * Cos(s) + side * Sin(s);
            p += Vector3.Normalize(d + new Vector3(0f, 1e-5f, 0f)) * step;
            float floor = Root.Y + ArmShape.Radius((1f - u) * shown, Thick, _length) * 0.9f;
            if (p.Y < floor && i > 1) p.Y = Lerp(p.Y, floor, 0.9f);
        }
    }

    /// Straightening from the root outward and unrolling at the end, as an octopus reaches.
    void Reach(Prey prey, float length)
    {
        if (Hand) { Seize(prey, Smooth(Saturate((_now - _since) / _grab)), Smooth(Saturate((_now - _since) / _grab))); return; }
        float k = Smooth(Saturate((_now - _since) / _grab));
        Vector3 aim = Vector3.Lerp(prey.From[After], prey.To[After], 0.72f) + prey.Velocity * (prey.Running ? 0.18f : 0.10f), d = aim - Root;
        float l = d.Length();
        Vector3 dir = d / Max(l, 1e-3f), side = Vector3.Cross(dir, Vector3.UnitY) * (Hash01(Seed + _bout) < 0.5f ? 1f : -1f);
        // it comes in past the limb on one side, so that closing carries it round
        aim += side * 0.10f - dir * (0.55f * (1f - k));
        Vector3 p1 = Root + new Vector3(0f, 0.36f * l + 0.25f, 0f) + dir * (0.12f * l), p2 = aim - dir * (0.32f * l) + new Vector3(0f, 0.20f * l * (1f - 0.5f * k), 0f) + side * 0.12f;
        const int hinge = 15;
        float over = Max(0.25f, (length - l) * 0.55f) * (1f - 0.55f * k), roll = 5.2f * (1f - k) + 0.7f;
        for (int i = 0; i <= hinge; i++) _guide[i] = TentaclePoseMath.CubicBezier(Root, p1, p2, aim, i / (float)hinge);
        Vector3 way = TentaclePoseMath.NormalizeOr(_guide[hinge] - _guide[hinge - 1], dir), up = TentaclePoseMath.NormalizeOr(Vector3.Cross(side, way), Vector3.UnitY);
        for (int i = hinge + 1; i < Nodes; i++)
        {
            float e = (i - hinge) / (float)(Nodes - 1 - hinge), a = roll * e;
            _guide[i] = _guide[i - 1] + (way * Cos(a) + up * Sin(a)) * (over / (Nodes - 1 - hinge));
        }
    }

    /// An arm over to the limb and down on it from above, to where its hand closes; k: how much of the way it has come.
    void Seize(Prey prey, float k, float near)
    {
        Vector3 from = prey.From[After], d = prey.To[After] - from; float l = Max(d.Length(), 0.05f); Vector3 axis = d / l;
        float t = After < 2 ? 0.74f : 0.70f; Vector3 at = from + d * t + (_mode == Mode.Reach ? prey.Velocity * (prey.Running ? 0.18f : 0.08f) : default);
        Vector3 away = Root + new Vector3(0f, 0.75f + 0.35f * _big, 0f) - at; away -= axis * Vector3.Dot(away, axis);
        away = TentaclePoseMath.NormalizeOr(away, Vector3.UnitY);
        // from the open side: not from between the limb and the rest of the body, nor from under it
        if (_body is { } body)
        {
            Vector3 lean = new(0f, 0.9f * Smooth(Saturate(1f - (at.Y - Root.Y) / 0.30f)), 0f);
            for (int c = 0; c < body.Count; c++)
            {
                ref readonly var cap = ref body.Capsules[c]; if (cap.Limb == After || cap.Junction == After) continue;
                Vector3 e = cap.B - cap.A, off = at - (cap.A + e * Saturate(Vector3.Dot(at - cap.A, e) / Max(e.LengthSquared(), 1e-8f)));
                lean += TentaclePoseMath.NormalizeOr(off, Vector3.UnitY) * (0.9f * Smooth(Saturate(1f - (off.Length() - cap.Radius) / 0.24f)));
            }
            lean -= axis * Vector3.Dot(lean, axis);
            away = TentaclePoseMath.NormalizeOr(away + lean, away);
        }
        // the hand keeps the side it took hold on: it slides round the limb, and does not jump
        _gripAway = _gripAway == default || _mode != Mode.Hold ? away : TentaclePoseMath.NormalizeOr(Vector3.Lerp(_gripAway - axis * Vector3.Dot(_gripAway, axis), away, 0.06f), away);
        var skin = prey.Skin?[After] ?? (After < 2 ? Forearm : Shin); float by = skin.ScaleFor(l, 1f);
        _gripGirth = Max(skin.Deep(t, by), skin.Wide(t, by)); _gripAt = at; _gripAxis = axis;
        Vector3 wrist = ShadowHand.Wrist(at, _gripAway, _gripGirth, Palm) + _gripAway * (Palm * 0.55f * (1f - near)), over = wrist - Root; over.Y = 0f;
        float span = Vector3.Distance(Root, wrist);
        Vector3 flat = TentaclePoseMath.NormalizeOr(over, Vector3.UnitX), side = Vector3.Cross(Vector3.UnitY, flat) * (0.10f * span * Sin(_now * 0.9f + Seed % 11) * (1f - 0.8f * _tension));
        Vector3 p1 = Root + new Vector3(0f, 0.42f * span + 0.35f - 0.30f * _tension, 0f) - flat * (0.12f * span) + side, p2 = wrist + _gripAway * (0.34f * span * (1f - 0.35f * _tension)) - side * 0.6f;
        for (int i = 0; i < Nodes; i++) { Vector3 to = TentaclePoseMath.CubicBezier(Root, p1, p2, wrist, i / (Nodes - 1f)); _guide[i] = _mode == Mode.Reach ? Vector3.Lerp(_line[i], to, 0.35f + 0.65f * k) : to; }
        _guide[0] = Root;
    }

    bool Wrap(Prey prey, float dt)
    {
        if (Hand) { Seize(prey, 1f, 1f); _coil = Nodes - 3; return true; }
        bool arm = After < 2;
        var limb = new WrapLimb { Start = prey.From[After], End = prey.To[After] };
        // wrists brought together: one is wound about nearer the hand and the other nearer the elbow
        float near = arm ? 1f - Smooth(Saturate((Vector3.Distance(prey.To[0], prey.To[1]) / prey.Scale - 0.16f) / 0.22f)) : 0f;
        _shift += ((After == 0 ? -0.12f : 0.10f) * near - _shift) * (1f - Exp(-dt * 3f));
        var set = SkinWrapSettings.Default(ArmShape.Radius(0.45f, Thick, _length, Lerp(ArmShape.Slim, ArmShape.Bunched, _bunch))) with { Turns = arm ? 1.6f : 1.45f, StartT = arm ? 0.30f + _shift : 0.34f, EndT = arm ? 0.88f + _shift : 0.86f, Girth = _skin != null ? 1.02f : arm ? 1.15f : 1.12f, Embed = 0.18f + 0.14f * _tension };
        if (!_wrap.TryBuild(Root, in limb, _skin ?? (arm ? Forearm : Shin), in set, dt, _guide, out _coil)) { Reach(prey, _length); return false; }
        // hauling pulls the slack out of it; resting, it sags
        Vector3 from = Root, end = _guide[_coil];
        for (int i = 1; i < _coil; i++)
        {
            float u = i / (float)_coil;
            Vector3 straight = Vector3.Lerp(from, end, u) + new Vector3(0f, 0.10f * Sin(PI * u), 0f);
            float bite = Smooth(Saturate(u / 0.25f));                    // it still leaves the ground upright
            _guide[i] = Vector3.Lerp(_guide[i], straight, 0.75f * _tension * bite) + Vector3.Cross(Vector3.UnitY, end - from) * (0.035f * Sin(PI * u) * Sin(_now * 2.1f + Seed % 7 + 5f * u) * (1f - _tension));
        }
        return true;
    }

    // ---- drawing ----

    /// Its suckers turn to what it holds, or to whoever it is interested in, or to the inside of its own curl.
    void Face(float dt, Prey prey)
    {
        _look = prey.Known ? prey.Chest : Root + Vector3.UnitY;
        Span<Vector3> line = stackalloc Vector3[Fine];
        for (int i = 0; i < Fine - 1; i++) line[i] = TentacleStrandFrames.SampleCatmullRom(_line, 1f - i / (Fine - 2f));
        line[Fine - 1] = Root - new Vector3(0f, 0.30f, 0f);             // on down into the hole
        int n = ArmShape.Cut(line, Thick, _length, _at, _radius, _along, Lerp(ArmShape.Slim, ArmShape.Bunched, _bunch));
        if (n == 0) { _faced = false; return; }
        Vector3 axis = default, start = default;
        if (_mode == Mode.Hold) { start = prey.From[After]; axis = TentaclePoseMath.NormalizeOr(prey.To[After] - start, Vector3.UnitY); }
        for (int r = 0; r < n; r++)
        {
            float node = (1f - Min(1f, _along[r] / (Fine - 2f))) * (Nodes - 1);
            Vector3 p = _at[r], look = prey.Known ? prey.Chest - p : Vector3.UnitY, bend = _at[Math.Min(n - 1, r + 2)] + _at[Math.Max(0, r - 2)] - p * 2f;
            float bl = bend.Length(), arc = Vector3.Distance(_at[Math.Min(n - 1, r + 2)], _at[Math.Max(0, r - 2)]);
            Vector3 want = TentaclePoseMath.NormalizeOr(look, Vector3.UnitY) * (0.35f + 0.4f * _rouse) - new Vector3(0f, 0.25f, 0f);
            if (bl > 1e-5f) want += bend / bl * Saturate(bl / Max(arc, 1e-4f) * 5f) * 1.6f;
            if (_mode == Mode.Hold && node > _coil - 3)
            {
                Vector3 inward = start + axis * Vector3.Dot(p - start, axis) - p;
                want = Vector3.Lerp(want, TentaclePoseMath.NormalizeOr(inward, want) * 3f, Smooth(Saturate((node - _coil + 3f) / 3f)));
            }
            _want[r] = want;
        }
        ArmShape.Face(_at.AsSpan(0, n), _want.AsSpan(0, n));
        if (n != _facedRows) { _faced = false; _facedRows = n; }
        float follow = _faced ? 1f - Exp(-dt * 11f) : 1f;
        for (int r = 0; r < n; r++) _belly[r] = TentaclePoseMath.NormalizeOr(Vector3.Lerp(_belly[r], _want[r], follow), _want[r]);
        _faced = true;
    }

    /// Adds it to the frame's meshes; its place there for the shadows, or -1.
    public int Draw(FxBatch fx, float alpha, float ground, uint tint, bool tinted)
        => _faced && Grown > 0.02f ? fx.Tentacle(_at, _radius, _belly, false, alpha, 0.85f, _agitation, ground, tint, tinted, 0xFFFFFFFF, 0f, Seed, 0.012f) : -1;

    Vector3 _look, _thumb;
    Vector2 _held = new(0.55f, 0.42f);

    const int HandRows = 30;
    TentacleBodyShape? _body;

    /// Draws it as an arm with a hand. eyes: how open the one in its palm is.
    public void DrawHand(FxBatch fx, float alpha, uint tint, bool tinted, float eyes)
    {
        if (!_faced || Grown < 0.02f || fx.View is not { } view) return;
        Span<Vector3> line = stackalloc Vector3[HandRows], hand = stackalloc Vector3[ShadowHand.Points];
        float size = Lay(line, hand, view.Eye, 0.15f);
        ShadowHand.Draw(fx, line, hand, size, alpha, tint, tinted, Seed, eyes * (1f - _shut), Seed % 5);
    }

    /// The places along it that Gel gives.
    public const int GelRows = 8;

    /// As slime: where it is and how thick, from below the ground to its end. Lumps travel along it to whatever it holds; drawn out it thins, and left alone it ends in a heavy drop.
    public bool Gel(Span<Vector4> into)
    {
        if (!_faced || Grown < 0.02f) return false;
        Span<Vector3> line = stackalloc Vector3[HandRows];
        line[0] = Root - new Vector3(0f, 0.08f, 0f);
        for (int i = 1; i < HandRows; i++) line[i] = TentacleStrandFrames.SampleCatmullRom(_line, (i - 1) / (HandRows - 2f));
        if (_body is { Count: > 0 } body) ClearArm(line, body, Palm);
        float whole = Palm * Lerp(0.55f, 1f, Smooth(Saturate(Grown * 2f))) / Sqrt(Max(1f, _stretch)), ph = Hash01(Seed + 7) * Tau, held = Smooth(_shut);
        for (int i = 0; i < GelRows; i++)
        {
            float u = i / (GelRows - 1f), at = u * (HandRows - 1); int k = Math.Min((int)at, HandRows - 2);
            float lump = 0.20f * Sin(8.5f * u - (1.6f + 1.2f * held) * _now + ph) + 0.10f * Sin(15f * u + 0.9f * _now + 2f * ph);
            float thick = Lerp(0.36f, 0.135f, Pow(u, 0.6f)) * (1f + lump * Smooth(Saturate(u * 4f))) * (1f - 0.22f * _tension * held * Sin(PI * u)) + 0.105f * Smooth(Saturate((u - 0.80f) / 0.20f)) * (1f - held);
            into[i] = new(Vector3.Lerp(line[k], line[k + 1], at - k), thick * whole);
        }
        return true;
    }

    /// The arm from below the ground to the wrist, and the hand, clear of the body it has hold of. Returns the hand's length. turn: how quickly it comes round to face the eye.
    float Lay(Span<Vector3> line, Span<Vector3> open, Vector3 eyeAt, float turn)
    {
        const int rows = HandRows;
        Span<Vector3> grip = stackalloc Vector3[ShadowHand.Points];
        line[0] = Root - new Vector3(0f, 0.22f, 0f);
        for (int i = 1; i < rows; i++) line[i] = TentacleStrandFrames.SampleCatmullRom(_line, (i - 1) / (rows - 2f));
        float size = Palm * Lerp(0.55f, 1f, Smooth(Saturate(Grown * 2f)));
        Vector3 wrist = line[rows - 1], along = TentaclePoseMath.NormalizeOr(wrist - line[rows - 4], Vector3.UnitY);
        // it shows its flat to whoever looks, and the way it is turned does not flip as it sways
        Vector3 eye = TentaclePoseMath.NormalizeOr(eyeAt - wrist, Vector3.UnitZ), across = TentaclePoseMath.NormalizeOr(Vector3.Cross(along, eye), Vector3.UnitX) * ((Seed & 2) == 0 ? 1f : -1f);
        Vector3 thumb = _thumb == default ? across : TentaclePoseMath.NormalizeOr(Vector3.Lerp(_thumb - along * Vector3.Dot(_thumb, along), across, turn), across);
        if (turn > 0f) _thumb = thumb;
        Vector3 palm = Vector3.Cross(along, thumb); if (Vector3.Dot(palm, _look - wrist) < 0f) palm = -palm;
        float reach = _mode == Mode.Reach ? 1f : 0f, k = _gripAway != default && _shut > 0.01f ? Smooth(_shut) : 0f;
        ShadowHand.Open(open, wrist, along, thumb, palm, size, Lerp(_held.X, 1f, Max(reach, _agitation)), Lerp(_held.Y, 0.18f, reach) + 0.12f * Sin(_now * 0.8f + Seed % 5), 1f, _now, Seed);
        if (k > 0f)
        {
            ShadowHand.Grip(grip, _gripAt, _gripAxis, _gripAway, _gripGirth, size, _tension, Seed);
            // it closes where the limb is, but never comes away from its arm: the arm gives a little, and beyond that the hand goes with it
            Vector3 gap = wrist - ShadowHand.Wrist(_gripAt, _gripAway, _gripGirth, size); float apart = gap.Length(), give = Min(apart, 0.30f * size);
            Vector3 drawn = apart > 1e-4f ? gap * (1f - give / apart) : default, bent = (drawn - gap) * k;
            for (int i = 0; i < open.Length; i++) open[i] = Vector3.Lerp(open[i], grip[i] + drawn, k);
            for (int i = 0; i < 8; i++) line[rows - 1 - i] += bent * Smooth(1f - i / 8f);
        }
        if (_body is { Count: > 0 } body) { ClearArm(line, body, size); ClearHand(open, body, size, k); }
        return size;
    }

    /// What of p, so thick, is inside the capsule, as the way out of it: straight out from its axis, and rather up than down.
    static Vector3 Out(Vector3 p, float thick, in TentacleBodyShape.Capsule c)
    {
        Vector3 d = c.B - c.A; Vector3 off = p - (c.A + d * Saturate(Vector3.Dot(p - c.A, d) / Max(d.LengthSquared(), 1e-8f)));
        float deep = c.Radius + thick - off.Length();
        return deep <= 0f ? default : TentaclePoseMath.NormalizeOr(off + new Vector3(0f, 0.25f * c.Radius, 0f), Vector3.UnitY) * deep;
    }

    /// The arm goes round the whole of the body, the limb it holds too, in a bow rather than a kink.
    void ClearArm(Span<Vector3> line, TentacleBodyShape body, float size)
    {
        int n = line.Length; Span<Vector3> off = stackalloc Vector3[n];
        for (int pass = 0; pass < 4; pass++)
        {
            off.Clear(); bool any = false;
            for (int i = 2; i < n - 1; i++)
            {
                float thick = ShadowHand.Arm(i / (n - 1f)) * size, free = Saturate((n - 1 - i) / 4f);
                for (int c = 0; c < body.Count; c++)
                {
                    Vector3 o = Out(line[i], thick, body.Capsules[c]) * free;
                    if (o.LengthSquared() > off[i].LengthSquared()) { off[i] = o; any = true; }
                }
            }
            if (!any) return;
            for (int round = 0; round < 2; round++)
            {
                Vector3 last = off[0];
                for (int i = 1; i < n - 1; i++) { Vector3 here = off[i], mean = (last + here * 2f + off[i + 1]) * 0.25f; off[i] = here.LengthSquared() > mean.LengthSquared() ? here : mean; last = here; }
            }
            for (int i = 2; i < n - 1; i++) { line[i] += off[i]; if (line[i].Y < Root.Y + 0.01f) line[i].Y = Root.Y + 0.01f; }
        }
    }

    /// Its fingers lie on the limb they close round, and go into nothing else, nor into the ground.
    void ClearHand(Span<Vector3> hand, TentacleBodyShape body, float size, float shut)
    {
        for (int i = 0; i < hand.Length; i++)
        {
            int joint = i % ShadowHand.Joints; if (joint == 0) continue;
            float thick = ShadowHand.Radius(joint, i / ShadowHand.Joints) * size; Vector3 p = hand[i];
            for (int pass = 0; pass < 2; pass++)
                for (int c = 0; c < body.Count; c++)
                {
                    ref readonly var cap = ref body.Capsules[c];
                    p += Out(p, thick, in cap) * (cap.Limb >= 0 && cap.Limb == After ? 1f - shut : 1f);
                }
            float floor = Root.Y + 0.5f * thick + 0.004f; if (p.Y < floor) p.Y = floor;
            hand[i] = p;
        }
    }

    /// How deep any of it is in the body, for the meter: the arm, and the fingers (but for the limb they are closed round).
    internal (float Arm, float Hand) Through()
    {
        if (!_faced || Grown < 0.02f || _body is not { } body) return default;
        Span<Vector3> line = stackalloc Vector3[HandRows], hand = stackalloc Vector3[ShadowHand.Points];
        float size = Lay(line, hand, Root + new Vector3(3f, 3f, 0f), 0f), arm = 0f, fingers = 0f;
        for (int c = 0; c < body.Count; c++)
        {
            ref readonly var cap = ref body.Capsules[c]; bool own = cap.Limb >= 0 && cap.Limb == After;
            for (int i = 2; i < HandRows - (own ? 2 : 0); i++) arm = Max(arm, Out(line[i], ShadowHand.Arm(i / (HandRows - 1f)) * size, in cap).Length());
            if (!own) for (int i = 0; i < hand.Length; i++) if (i % ShadowHand.Joints > 0) fingers = Max(fingers, Out(hand[i], 0f, in cap).Length());
        }
        return (arm, fingers);
    }

    /// A point along it, 0 at the tip.
    public Vector3 At(float u) => _line[(int)((1f - Saturate(u) * 0.7f) * (Nodes - 1))];
}
