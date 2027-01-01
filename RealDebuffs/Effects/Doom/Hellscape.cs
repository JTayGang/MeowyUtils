namespace RealDebuffs.Effects.Framework.Materials;

/// Doom's things in the world. The burning circle and its candles stay where the character was doomed. Horns break out of the ground before
/// them, sink back once passed, and others come up ahead. Skulls come up once, tear loose, and from then on drift about the character in the air, each by itself. RegionHellscape draws it, beneath the sigil on the glass.
internal sealed class Hellscape : IRegionState
{
    public const float Radius = 1.65f;                          // the star's, yalms
    const float RingsFrom = 0.10f, RingsSecs = 1.30f, StarFrom = 0.65f, StarSecs = 1.25f, Ignite = StarFrom + StarSecs;
    const float SinkSecs = 1.0f, LoftSecs = 1.3f;
    const int Surges = 5;

    /// Where each one comes up: degrees from straight ahead, yalms from the character, size (a skull's height; a horn's is about its reach).
    static readonly (bool Skull, float Angle, float Away, float Size)[] Places =
    [
        (true, 25f, 3.7f, 0.95f), (false, -31f, 3.5f, 1.75f), (false, 38f, 3.6f, 1.60f), (false, -66f, 3.2f, 1.20f),
        (false, 70f, 3.2f, 1.30f), (true, -42f, 4.1f, 0.78f), (true, 62f, 3.9f, 0.62f), (false, 14f, 5.4f, 1.10f), (false, -98f, 3.3f, 0.80f), (false, 101f, 3.4f, 0.75f),
    ];

    public struct Relic
    {
        public bool On, Skull;
        public Vector3 Foot;
        public float Born, Left, Size, Facing, Lean, Span, Root, Behind, Distance, Pace;
        // a skull that has come loose: where its snout is and how fast it goes, which side of the character it keeps to, how far it is into its flight
        public Vector3 At, Speed;
        public float Bearing, Aloft;
        public bool Turning;
        public int Seed;
        public float Retry;      // no ground for it: looked for again then
    }

    struct Circle { public bool On; public Vector3 Centre; public Vector2 Slope; public float Born, Turn; public int Seed; }

    public readonly Relic[] Relics = new Relic[Places.Length];
    Circle _c;
    readonly float[] _candleY = new float[9];
    readonly StrandPath[] _paths = [.. Places.Select(_ => new StrandPath(20))];
    readonly List<ParticlePrimitive> _soft = new(64), _sharp = new(96), _wax = new(9);
    readonly List<Vector3> _waxAt = new(9);
    readonly List<(float Dist, int Relic, int Candle)> _order = new(24);
    int _made, _starN, _starK, _castSeed;
    float _redraw;
    Vector3 _root;

    // this frame
    EffectScene _scene = null!;
    WorldAura _aura = null!;
    CastFrame _f;
    float _heat, _rings, _star, _spread, _circleAlpha, _charge, _hit, _urgency;
    bool _solidHorns, _solidCandles;

    public void Begin(int seed, int starN, int starK)
    {
        _castSeed = seed; _starN = starN; _starK = starK; _made = 0;
        _c = default; _redraw = 0f;
        Array.Clear(Relics);
    }

    /// One frame. charge and hit are the toll's; urgency runs 0..1 as the time runs out.
    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float charge, float hit, float urgency)
    {
        _scene = scene; _aura = aura; _f = f; _charge = charge; _hit = hit; _urgency = urgency;
        _solidHorns = string.Equals(scene.Materials.Stroke(DebuffKind.Doom, PrimitiveRole.Horn).Material?.Name, "stroke.horn", StringComparison.Ordinal);
        _solidCandles = scene.Materials.Particle(new ParticlePrimitive { Role = PrimitiveRole.Candle, Owner = DebuffKind.Doom }) is ParticleCandle;
        _soft.Clear(); _sharp.Clear(); _wax.Clear(); _waxAt.Clear(); _order.Clear();
        UpdateCircle();
        UpdateRelics();
        if (_c.On) { Candles(); Smoke(); }
        Embers();
        if (!_solidHorns) HornStrokes();
    }

    // ---- the circle ----

    void UpdateCircle()
    {
        float age = _f.Age;
        // it is drawn once and stays; only being carried off to another place altogether draws it anew
        bool carried = _c.On && Vector3.Distance(_aura.Root, _root) > 30f;
        _root = _aura.Root;
        if (carried) { _c.On = false; _redraw = 0f; }
        if (!_c.On && !_f.Leaving && age >= _redraw && !Draw()) _redraw = age + 0.5f;

        float t = age - _c.Born, leave = Smooth(_f.Leave * 1.5f);
        _rings = Smooth(Saturate((t - RingsFrom) / RingsSecs)); _star = Smooth(Saturate((t - StarFrom) / StarSecs));
        float lit = t - Ignite;
        _spread = Smooth(Saturate(lit / 1.0f));
        float roar = lit > 0f ? 0.45f * Exp(-lit * 2.0f) * Smooth(Saturate(lit / 0.2f)) : 0f;
        _heat = !_c.On || lit <= 0f ? 0f : Max(0f, (Smooth(Saturate(lit / 0.7f)) + roar - 0.25f * _charge + 0.50f * _hit + 0.25f * _urgency) * (1f - leave));
        _circleAlpha = _c.On ? _f.Alpha : 0f;
    }

    /// Round the character; near an edge to one side of them, so that all of it is on solid ground. False where there is no room for it.
    bool Draw()
    {
        int s = _castSeed + 501 + _made * 7919;
        var w = _aura.View; Vector3 at = default; bool room = false;
        for (int k = 0; k < 17 && !room; k++)
        {
            float way = k * Tau / 8f, off = k == 0 ? 0f : k < 9 ? 0.45f * Radius : 0.9f * Radius;
            at = _aura.Root + new Vector3(Cos(way) * off, 0f, Sin(way) * off); room = w.GroundBy(at) != null;
            for (int i = 0; i < 8 && room && w.Ground != null; i++) { float a = i * Tau / 8f; room = w.GroundBy(at + new Vector3(Cos(a), 0f, Sin(a)) * (1.1f * Radius)) is { } y && Abs(y - _aura.Root.Y) < 1.5f; }
        }
        if (!room) return false;
        _c = new() { On = true, Centre = at, Born = _f.Age, Seed = s };
        // a point of the star toward the camera's left or right of straight away, never the same way twice
        _c.Turn = Hash01(s) * Tau;
        // the ground under each candle, and the slope they add up to (a circle's points are balanced, so each axis fits alone)
        _c.Centre.Y = w.GroundBy(at) ?? at.Y;
        float gx = 0f, gz = 0f;
        for (int i = 0; i < _starN; i++)
        {
            Vector3 p = Corner(i) with { Y = at.Y };
            _candleY[i] = w.GroundBy(p) ?? _c.Centre.Y;
            gx += (p.X - at.X) * (_candleY[i] - _c.Centre.Y); gz += (p.Z - at.Z) * (_candleY[i] - _c.Centre.Y);
        }
        float norm = _starN * 0.5f * Radius * Radius;
        _c.Slope = new(Math.Clamp(gx / norm, -0.8f, 0.8f), Math.Clamp(gz / norm, -0.8f, 0.8f));
        _made++;
        return true;
    }

    Vector3 Corner(int i)
    {
        float a = _c.Turn + Tau * i / _starN;
        return new(_c.Centre.X + Cos(a) * Radius, i < _starN ? _candleY[i] : _c.Centre.Y, _c.Centre.Z + Sin(a) * Radius);
    }

    void Candles()
    {
        for (int j = 0; j < _starN; j++)
        {
            int m = j * _starK % _starN;
            float appear = Saturate((_star * _starN - j) / 0.6f);
            if (appear <= 0.001f) continue;
            int seed = _c.Seed + m * 4513 + 29;
            float t = _f.Age - _c.Born, lit = Saturate((t - Ignite - 0.10f - 0.12f * j) / 0.9f), size = 0.054f * HashRange(seed + 5, 0.88f, 1.18f);
            float out01 = Smooth(_f.Leave * 2.2f);
            var p = new ParticlePrimitive
            {
                AgeRatio = lit, Brightness = _circleAlpha * appear * (1f - 0.5f * out01), Seed = seed, Role = PrimitiveRole.Candle, Owner = DebuffKind.Doom, ColorOverride = _f.Color,
                Variant = (int)(255f * (1f - out01) * (1f - Saturate(0.30f * _charge + 0.55f * _hit))) | 0x100,
            };
            if (!_aura.Place(ref p, Corner(m), size, 2f)) continue;
            p.Sway = (0.5f * Sin(_f.Age * 0.8f + seed * 0.1f) + 1.4f * _hit * (Hash01(seed + 9) - 0.5f)) * p.Size;
            _order.Add((p.ViewDepth, -1, _wax.Count)); _wax.Add(p); _waxAt.Add(Corner(m));
        }
    }

    // ---- what drifts in the air ----

    void Smoke()
    {
        if (_heat <= 0.02f) return;
        for (int i = 0; i < 16; i++)
        {
            float x = _f.Age / HashRange(_c.Seed + i * 31, 2.8f, 4.2f) + Hash01(_c.Seed + i * 17), life = x - Floor(x);
            int s = _c.Seed + i * 977 + (int)Floor(x) * 104729;
            float a = Hash01(s) * Tau, r = Radius * HashRange(s + 1, 0.55f, 1.05f);
            Vector3 at = _c.Centre + new Vector3(Cos(a) * r + 0.35f * life * (Hash01(s + 2) - 0.5f), 0.35f + 1.9f * life, Sin(a) * r + 0.35f * life * (Hash01(s + 3) - 0.5f));
            Add(_soft, at, 0.34f * HashRange(s + 4, 0.8f, 1.4f), PrimitiveRole.Smoke, life, Min(1f, _heat) * _circleAlpha * 0.45f, s);
        }
    }

    void Embers()
    {
        float level = _f.Alpha * (1f - _f.Leave) * Smooth(Saturate((_f.Age - Ignite) / 1.2f));
        if (level <= 0.01f) return;
        for (int i = 0; i < 46; i++)
        {
            float x = _f.Age / HashRange(_castSeed + i * 31, 2.4f, 5.2f) + Hash01(_castSeed + i * 17), life = x - Floor(x);
            int s = _castSeed + i * 977 + (int)Floor(x) * 104729;
            Vector3 at = new(HashRange(s, -4.2f, 4.2f), 0f, HashRange(s + 1, -4.2f, 4.2f));
            at = _aura.Nearest(at, new(8.4f, 3f, 8.4f), out float outward);
            float swirl = s * 0.7f + life * 5f;
            at.Y = _aura.Root.Y + 0.05f + 3.0f * life; at.X += 0.16f * Sin(swirl); at.Z += 0.16f * Cos(swirl * 1.3f);
            Add(_sharp, at, HashRange(s + 5, 0.007f, 0.015f), PrimitiveRole.Mote, life, level * (1f - Smooth(Saturate((outward - 0.6f) / 0.4f))), s);
        }
    }

    void Add(List<ParticlePrimitive> list, Vector3 at, float radius, PrimitiveRole role, float life, float brightness, int seed)
    {
        var p = new ParticlePrimitive { AgeRatio = life, Brightness = brightness, Seed = seed, Role = role, Owner = DebuffKind.Doom, ColorOverride = _f.Color };
        if (brightness > 0.01f && _aura.Place(ref p, at, radius, 0.9f * _f.Px)) list.Add(p);
    }

    // ---- horns and skulls ----

    void UpdateRelics()
    {
        var w = _aura.View;
        Vector3 ahead = _aura.Velocity.Length() > 1.5f ? _aura.Velocity : w.Forward;
        ahead.Y = 0f;
        ahead = ahead.LengthSquared() > 1e-4f ? Vector3.Normalize(ahead) : Vector3.UnitZ;
        for (int i = 0; i < Relics.Length; i++)
        {
            ref Relic r = ref Relics[i];
            if (!r.On)
            {
                if (_f.Leaving || _f.Age < r.Retry) continue;
                bool first = r.Seed == 0;
                Raise(ref r, i, ahead, _f.Age + (first ? Ignite + 0.25f + 0.16f * i : 0.05f + 0.35f * Hash01(_castSeed + i + _f.Age.GetHashCode())));
                continue;
            }
            if (r.Skull) { Fly(ref r, i); continue; }
            // sinks when walked away from, and when the camera has come round so that it stands between the eye and the character
            Vector3 d = r.Foot - _aura.Root; d.Y = 0f;
            float away = d.Length();
            r.Behind = _aura.Hurry < 0.3f && Vector3.Dot(d, ahead) < -0.55f * away ? r.Behind + _f.Dt : 0f;
            if (r.Left == 0f && (_aura.Passed(r.Foot, 5.5f) || r.Behind > 1.0f)) r.Left = _f.Age;
            if (r.Left > 0f && _f.Age - r.Left > SinkSecs || r.Left > 0f && _f.Age < r.Born) r.On = false;
            r.Distance = Vector3.Distance(w.Eye, r.Foot + new Vector3(0f, 0.5f * r.Size, 0f));
        }
    }

    void Raise(ref Relic r, int i, Vector3 ahead, float born)
    {
        int s = (_castSeed + i * 7919 + _made++ * 104729) | 1;
        var (skull, angle, away, size) = Places[i];
        if (Abs(angle) < 40f) angle += (angle < 0f ? -34f : 34f) * _aura.Hurry;   // out of a runner's way
        float a = Atan2(ahead.X, ahead.Z) - (angle + HashRange(s + 1, -7f, 7f)) * PI / 180f;
        Vector3 off = new Vector3(Sin(a), 0f, Cos(a)) * (away * HashRange(s + 2, 0.94f, 1.12f)), foot = default; float? floor = null;
        for (int k = 0; k < 4 && floor == null; k++) { foot = Vector3.Lerp(_aura.Root, _aura.Ahead(1f), 1f - k / 3f) + off * (1f - 0.12f * k); floor = _aura.View.Solid(foot, 0.30f * size); }
        if (floor == null) { r.Retry = _f.Age + 0.6f; return; }
        foot.Y = floor.Value;
        r = new()
        {
            On = true, Skull = skull, Foot = foot, Born = born, Seed = s, Size = size * HashRange(s + 3, 0.88f, 1.12f),
            Facing = Atan2(-off.X, -off.Z) + HashRange(s + 4, -0.30f, 0.30f), Lean = skull ? HashRange(s + 5, 0.10f, 0.26f) : HashRange(s + 5, -0.28f, 0.28f),
            Span = skull ? HashRange(s + 6, 1.55f, 1.95f) : HashRange(s + 6, 1.35f, 1.80f), Root = HashRange(s + 7, 0.105f, 0.135f),
            Pace = skull ? 2.4f : 1f - 0.4f * _aura.Hurry,   // horns burst out; a skull works itself free
        };
        r.At = foot; r.Bearing = Atan2(off.X, off.Z);
        r.Distance = Vector3.Distance(_aura.View.Eye, foot);
    }

    static float Around(float a) => a - Tau * Floor(a / Tau + 0.5f);

    /// A skull after it is out: it hangs a moment, tears loose, and floats along with the character. It lags when they run and drifts back to
    /// its place before them; small turns of the camera leave it where it is, larger ones bring it slowly round. Each has its own pace and
    /// its own mind about where that place is, so no two of them keep the same distance for long; only too close together they part.
    void Fly(ref Relic r, int i)
    {
        var w = _aura.View;
        float t = _f.Age - r.Born - Heave(in r, Surges - 1, out _) - 0.45f, dt = Min(_f.Dt, 0.05f);
        r.Aloft = Max(0f, t);
        r.Distance = Vector3.Distance(w.Eye, r.At + new Vector3(0f, 0.6f * r.Size, 0f));
        if (t <= 0f || dt <= 0f) return;

        var (_, angle, away, _) = Places[i];
        float off = Around(Atan2(w.Forward.X, w.Forward.Z) - angle * PI / 180f - r.Bearing);
        int s = r.Seed + 500;
        r.Turning = Abs(off) > (r.Turning ? 0.08f : HashRange(s, 0.35f, 0.85f));
        if (r.Turning) r.Bearing += off * (1f - Exp(-HashRange(s + 1, 0.8f, 1.9f) * dt));
        float loose = Smooth(Saturate(t / LoftSecs)), pull = 0.4f + HashRange(s + 2, 1.3f, 2.5f) * loose;
        float way = r.Bearing + 0.42f * loose * Wander(s + 10, t / HashRange(s + 3, 4.5f, 7.5f)), far = away * (1f + 0.24f * loose * Wander(s + 11, t / HashRange(s + 4, 3.8f, 6.5f)));
        // its middle over their head, whoever they are, and over most of the horns: it looks on from above
        float over = Max(1.62f * (0.95f + 0.30f * r.Size + 0.25f * Hash01(r.Seed + 8)), (w.Body?.Height ?? 1.7f) + 0.30f) - 0.55f * r.Size;
        Vector3 goal = _aura.Root + _aura.Velocity * HashRange(s + 5, 0.35f, 0.80f) + new Vector3(Sin(way) * far, over + 0.26f * loose * Wander(s + 12, t / HashRange(s + 6, 3.0f, 5.5f)), Cos(way) * far);
        for (int j = 0; j < Relics.Length; j++)
        {
            ref readonly Relic o = ref Relics[j]; if (j == i || !o.On || !o.Skull || o.Aloft <= 0f) continue;
            Vector3 from = r.At - o.At; from.Y = 0f; float gap = from.Length(), room = 0.95f * (r.Size + o.Size);
            if (gap < room) goal += (gap > 0.05f ? from / gap : new Vector3(Cos(i), 0f, Sin(i))) * (1.6f * (room - gap));
        }
        if (Vector3.Distance(goal, r.At) > 16f) { r.At = goal; r.Speed = Vector3.Zero; }
        r.Speed += (pull * pull * (goal - r.At) - 2f * pull * r.Speed) * dt;
        r.At += r.Speed * dt;
        // never through the character
        Vector2 d = new(r.At.X - _aura.Root.X, r.At.Z - _aura.Root.Z);
        float l = d.Length();
        if (l < 1.4f) { d = l > 0.01f ? d / l : new(Sin(r.Bearing), Cos(r.Bearing)); r.At.X = _aura.Root.X + d.X * 1.4f; r.At.Z = _aura.Root.Z + d.Y * 1.4f; }
        // it watches whoever is doomed, and whoever is looking
        Vector3 look = Vector3.Lerp(_aura.Root, w.Eye, 0.5f) - r.At;
        r.Facing += Around(Atan2(look.X, look.Z) - r.Facing) * (1f - Exp(-2.2f * loose * dt));
    }

    /// A way between -1 and 1 that never repeats: to somewhere new at each whole x, easing in and out.
    static float Wander(int seed, float x)
    {
        int n = (int)Floor(x); float a = 2f * Hash01(seed * 31 + n * 7919) - 1f, b = 2f * Hash01(seed * 31 + (n + 1) * 7919) - 1f;
        return Lerp(a, b, Smooth(x - n));
    }

    /// How one that floats is turned: glancing aside, tilting back and forth, rolling; and it leans into the way it goes.
    (float Twist, float Tilt, float Roll) Tumble(in Relic r)
    {
        float k = Smooth(Saturate(r.Aloft / LoftSecs)), t = r.Aloft; if (k <= 0f) return default;
        int s = r.Seed + 700; Vector3 z = new(Sin(r.Facing), 0f, Cos(r.Facing)), x = new(z.Z, 0f, -z.X);
        float ahead = Math.Clamp(Vector3.Dot(r.Speed, z) * 0.07f, -0.25f, 0.25f), aside = Math.Clamp(Vector3.Dot(r.Speed, x) * 0.09f, -0.30f, 0.30f);
        return (k * (0.34f * Wander(s, t / HashRange(s + 1, 2.6f, 4.6f)) + 0.05f * Sin(t * HashRange(s + 2, 0.9f, 1.5f) + s % 7)),
                k * (0.17f * Wander(s + 3, t / HashRange(s + 4, 2.0f, 3.6f)) + 0.05f * Sin(t * HashRange(s + 5, 1.0f, 1.7f) + s % 11) - ahead - 0.17f),      // and it looks down at them
                k * (0.24f * Wander(s + 6, t / HashRange(s + 7, 2.2f, 4.0f)) + 0.06f * Sin(t * HashRange(s + 8, 0.8f, 1.4f) + s % 13) - aside));
    }

    /// The bob and sway of one that floats, and its fall as the doom lifts.
    Vector3 Bob(in Relic r)
    {
        float k = Smooth(Saturate(r.Aloft / LoftSecs)), ph = r.Seed % 89, t = _f.Age; int s = r.Seed + 900;
        // from side to side as it looks at you, and a little to and fro
        float side = 0.11f * Sin(t * HashRange(s, 0.75f, 1.25f) + ph) + 0.08f * Wander(s + 1, t / 1.9f), deep = 0.05f * Cos(t * HashRange(s + 2, 0.5f, 0.8f) + ph);
        float high = HashRange(s + 3, 0.06f, 0.10f) * Sin(t * HashRange(s + 4, 1.25f, 1.85f) + ph) + 0.02f * Sin(t * 2.7f + ph * 1.7f) + 0.05f * Wander(s + 5, t / 2.3f), sin = Sin(r.Facing), cos = Cos(r.Facing);
        return new Vector3(cos * side + sin * deep, high, cos * deep - sin * side) * k
             - new Vector3(0f, r.Aloft > 0f ? 0.8f * _f.Leave * _f.Leave : 0f, 0f);
    }

    /// Which way the light of the fire comes from at a place, and how strong it is: the circle's, and a little that goes with the character.
    Vector2 FireAt(Vector3 at)
    {
        Vector3 c = _c.Centre - at, b = _aura.Root - at; c.Y = b.Y = 0f;
        Vector3 sum = c * (Min(_heat, 1.6f) * 3.4f / ((1f + 0.28f * c.LengthSquared()) * Max(c.Length(), 0.1f))) + b * (0.22f * (1f - _f.Leave) / Max(b.Length(), 0.1f));
        return new(Atan2(sum.X, sum.Z), sum.Length());
    }

    /// When heave k of a relic comes, seconds after its birth, and what share of its height it gains.
    static float Heave(in Relic r, int k, out float share)
    {
        float at = 0f, sum = 0f; share = 0f;
        for (int j = 0; j < Surges; j++)
        {
            float gain = HashRange(r.Seed + 40 + j, 0.5f, 1.6f);
            if (j < k) at += HashRange(r.Seed + 60 + j, 0.06f, 0.20f) * r.Pace;
            if (j == k) share = gain;
            sum += gain;
        }
        share /= sum;
        return at;
    }

    /// How much of it is out of the ground, and how it shudders: it does not rise, it is forced up, a heave at a time.
    float Grown(in Relic r, out float shudder)
    {
        float t = _f.Age - r.Born, g = 0f;
        shudder = 0f;
        if (t <= 0f) return 0f;
        for (int k = 0; k < Surges; k++)
        {
            float x = t - Heave(in r, k, out float share);
            shudder += x < 0f ? 0.5f * Saturate(1f + x / 0.16f) : Exp(-x * 9f);
            if (x > 0f) g += share * (1f - Exp(-x * 26f) * Cos(x * 40f)) * 0.94f + share * 0.06f * Saturate(x / 0.5f);
        }
        if (r.Left > 0f)
        {
            float y = Saturate((_f.Age - r.Left) / SinkSecs), step = (Floor(y * 5f) + Smooth(Saturate((y * 5f - Floor(y * 5f)) * 2.2f))) / 5f;
            g *= 1f - step; shudder += 0.6f * (1f - y);
        }
        shudder += 0.5f * _hit;
        return Max(0f, g * (1f - Smooth(_f.Leave * 1.2f)));
    }

    /// The horns in another material: strokes along the same arcs.
    void HornStrokes()
    {
        for (int i = 0; i < Relics.Length; i++)
        {
            ref readonly Relic r = ref Relics[i];
            if (!r.On || r.Skull) continue;
            float g = Grown(in r, out _);
            if (g < 0.05f) continue;
            var path = _paths[i];
            Vector3 z = new(Sin(r.Facing), 0f, Cos(r.Facing)), x = new(z.Z, 0f, -z.X), up = new Vector3(0f, Cos(r.Lean), 0f) - x * Sin(r.Lean);
            int n = 0; float dist = 1f;
            for (; n < 20; n++)
            {
                float a = r.Span * g * n / 19f;
                if (!_aura.View.TryProject(r.Foot + (z * (1f - Cos(a)) + up * Sin(a)) * r.Size, _f.Size, out path.Points[n], out float d)) break;
                if (n == 0) dist = d;
            }
            if (n < 20) continue;
            path.Count = n; path.BuildArc();
            _scene.AddStroke(new StrokePrimitive
            {
                Path = path, InWorld = true, Role = PrimitiveRole.Horn, Reveal = 1f, WidthHint = 2f * r.Root * r.Size * _aura.View.PixelsAt(dist, _f.Size), Brightness = _f.Alpha,
                Seed = r.Seed & 0xFFFF, Agitation = Saturate(_heat * 0.5f), ColorOverride = _f.Color,
            });
        }
    }

    // ---- drawing ----

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: not null } fx) { _order.Clear(); return; }
        bool tinted = _f.Color.HasValue;
        uint tint = _f.Color is { } c ? Pack(c.X, c.Y, c.Z) : 0xFFFFFFFF;
        float eyeToCentre = Vector3.Distance(_aura.View.Eye, _c.Centre), k = ctx.Alpha;

        if (_circleAlpha > 0.003f)
        {
            fx.HexCircle(_c.Centre, Radius, _c.Slope, _circleAlpha * k, _rings, _star, _heat, _charge > 0.01f ? _charge : -1f, _starN, _starK, _c.Turn, tint, tinted, _c.Seed);
            fx.Pyre(_c.Centre, Radius, _c.Slope, Saturate(_circleAlpha * k) * Saturate(_heat * 1.6f), (0.30f + 0.14f * Min(_heat, 1.8f)) * (1f + 0.45f * _urgency), _spread, _starN, _starK, _c.Turn, tint, tinted, _c.Seed);
        }
        for (int i = 0; i < Relics.Length; i++) if (Relics[i].On) _order.Add((Relics[i].Distance, i, -1));
        _order.Sort(static (a, b) => b.Dist.CompareTo(a.Dist));

        foreach (var (_, relic, _) in _order)
        {
            if (relic < 0) continue;
            ref readonly Relic r = ref Relics[relic];
            float g = Grown(in r, out _);
            if (_f.Age > r.Born - 0.25f) fx.HexRift(r.Foot, 0.75f * (0.5f + 0.5f * r.Size), Saturate(_f.Alpha * k), 0.55f + 0.5f * Saturate(_heat) + 0.3f * _hit, Smooth(Saturate((_f.Age - r.Born + 0.25f) / 0.4f)) * (0.4f + 0.6f * Saturate(g * 1.6f)), tint, tinted, r.Seed);
        }
        foreach (var (dist, relic, candle) in _order)
        {
            if (candle >= 0) { Candle(fx, candle, in ctx, tint, tinted); continue; }
            ref readonly Relic r = ref Relics[relic];
            float g = Grown(in r, out float shudder);
            if (g > 0.004f && (r.Skull || _solidHorns))
            {
                float jolt = Min(1.2f, shudder), t = _f.Age * 31f + r.Seed % 97;
                if (r.Aloft > 0f) { g = 1f; jolt *= Exp(-r.Aloft * 2f); }
                Vector3 foot = r.At + Bob(in r) + new Vector3(Sin(t), 0f, Cos(t * 1.31f)) * (0.013f * jolt * r.Size);
                float ground = r.Skull ? 1f - Smooth(Saturate(r.Aloft / 0.45f)) : 1f, gone = r.Aloft > 0f ? Smooth(Saturate(_f.Leave * 1.3f)) : 0f;
                float eyes = Saturate((_f.Age - r.Born - 1.2f) / 1.0f) * (0.55f + 0.25f * Sin(_f.Age * 1.7f + r.Seed % 13) + 0.9f * _hit + 0.7f * _urgency) * (1f - Smooth(_f.Leave));
                var (twist, tilt, roll) = Tumble(in r); float face = r.Facing + twist + 0.03f * jolt * Sin(t * 0.83f), lean = r.Lean * (0.35f + 0.65f * ground) + tilt + 0.035f * jolt * Sin(t * 0.71f);
                if (r.Aloft > 0f)
                {
                    // it turns about its middle, not about its snout
                    Vector3 z = new(Sin(face), 0f, Cos(face)), x = new(z.Z, 0f, -z.X), up = (Vector3.UnitY * Cos(lean) - z * Sin(lean)) * Cos(roll) - x * Sin(roll);
                    foot += (Vector3.UnitY - up) * (0.55f * r.Size * Smooth(Saturate(r.Aloft / LoftSecs)));
                }
                fx.Relic(r.Skull, foot, r.Size, face, lean, Min(g, 1.05f), Saturate(_f.Alpha * k) * (1f - gone) * Smooth(Saturate((dist - 0.9f) / 0.9f)),
                         FireAt(foot), 0.35f + 0.65f * Min(_heat, 1.6f), ground, r.Skull ? eyes : 0f, r.Span, r.Skull ? roll : r.Root, tint, tinted, r.Seed, front: dist < eyeToCentre);
            }
            Debris(fx, in r, k);
            if (r.Aloft > 0f) Trail(fx, in r, k);
        }
        foreach (var p in _soft) Particle(fx, in p, in ctx);
        foreach (var p in _sharp) Particle(fx, in p, in ctx);
        Ash(fx, k);
        fx.ViewDepth = 0f;
        _order.Clear();
    }

    void Particle(FxBatch fx, in ParticlePrimitive p, in MaterialContext ctx)
    {
        fx.ViewDepth = p.ViewDepth;
        _scene.Materials.Particle(in p)?.Draw(in p, in ctx);
        fx.ViewDepth = 0f;
    }

    void Candle(FxBatch fx, int i, in MaterialContext ctx, uint tint, bool tinted)
    {
        var p = _wax[i];
        if (!_solidCandles) { Particle(fx, in p, in ctx); return; }
        ParticleCandle.Burning(in p, ctx.Time, out float burn, out float flick, out float height, out float push);
        float a = Saturate(p.Brightness * ctx.Alpha), wind = Hash01(_c.Seed + 3) * Tau, size = 0.054f * HashRange(p.Seed + 5, 0.88f, 1.18f);
        ParticlePrimitive glow = p;
        glow.Size = size * _aura.View.PixelsAt(p.ViewDepth, _f.Size);
        fx.ViewDepth = p.ViewDepth;
        ParticleCandle.Light(fx, in glow, a, burn, flick, height, new(0f, -1f));
        fx.ViewDepth = 0f;
        fx.CandleSolid(_waxAt[i], size, height, a, burn, flick, new Vector2(Cos(wind), Sin(wind)) * push, Min(_heat, 1.6f), tint, tinted, p.Seed);
    }

    /// What a floating skull sheds: the last of the earth as it tears loose, then a thread of smoke and sparks out of its jaw.
    void Trail(FxBatch fx, in Relic r, float k)
    {
        float a = _f.Alpha * k * (1f - Smooth(Saturate(_f.Leave * 1.3f)));
        if (a <= 0.01f) return;
        Vector3 jaw = r.At + Bob(in r);
        for (int i = 0; i < 26 && r.Aloft < 2.4f; i++)
        {
            int s = r.Seed + i * 97 + 5;
            float x = r.Aloft - 1.3f * Hash01(s) * Hash01(s + 1);
            float fall = 4.9f * x * x, high = jaw.Y + 0.35f * r.Size * Hash01(s + 2) - r.Foot.Y;
            if (x < 0f || fall > high + 0.1f) continue;
            Vector3 at = new(jaw.X + 0.32f * r.Size * (Hash01(s + 3) - 0.5f), r.Foot.Y + Max(0.01f, high - fall), jaw.Z + 0.32f * r.Size * (Hash01(s + 4) - 0.5f));
            fx.Spark(FxSpark.Chip, at, at, HashRange(s + 6, 0.008f, 0.026f) * r.Size, 0.02f, Rgb(0.20f, 0.155f, 0.125f, a), 1f, s);
        }
        float on = Smooth(Saturate((r.Aloft - 0.4f) / 1.2f));
        for (int i = 0; i < 9; i++)
        {
            float x = _f.Age / (i < 4 ? 1.9f : 1.3f) + Hash01(r.Seed + i * 7), life = x - Floor(x);
            int s = r.Seed + i * 41 + (int)Floor(x) * 131;
            Vector3 at = jaw - r.Speed * (0.55f * life) + new Vector3(0.20f * r.Size * (Hash01(s) - 0.5f), (0.12f - 0.50f * life) * r.Size, 0.20f * r.Size * (Hash01(s + 1) - 0.5f));
            float shown = a * on * Smooth(Saturate(life / 0.15f)) * (1f - Smooth(Saturate((life - 0.3f) / 0.7f)));
            if (i < 4) { float size = (0.07f + 0.20f * life) * r.Size; fx.Spark(FxSpark.Vapor, at, at, size, size, Rgb(0.10f, 0.085f, 0.085f, shown * 0.40f), 0.6f, s, softness: 0.25f); }
            else
            {
                var p = new ParticlePrimitive { AgeRatio = life, Brightness = shown, Seed = s, Role = PrimitiveRole.Mote, Owner = DebuffKind.Doom, ColorOverride = _f.Color };
                if (shown > 0.02f && _aura.Place(ref p, at, 0.009f, 0.9f * _f.Px)) _sharp.Add(p);
            }
        }
    }

    static uint Rgb(float r, float g, float b, float a) => WithAlpha(Pack(r, g, b), Saturate(a));

    /// Clods and dust thrown out by each heave, and the smoke that keeps seeping from the hole.
    void Debris(FxBatch fx, in Relic r, float k)
    {
        float t = _f.Age - r.Born, a = _f.Alpha * k;
        if (t < 0f) return;
        float ring = 0.16f * r.Size + 0.05f;
        for (int h = 0; h < Surges; h++)
        {
            float x = t - Heave(in r, h, out float share), force = 0.6f + 2.4f * share;
            if (x < 0f || x > 2.2f) continue;
            for (int i = 0; i < 9; i++)
            {
                int s = r.Seed + h * 331 + i * 53;
                float dir = Hash01(s) * Tau, speed = HashRange(s + 1, 0.25f, 1.15f) * force, up = HashRange(s + 2, 1.2f, 3.4f) * force;
                float y = up * x - 4.9f * x * x, land = up / 4.9f, fly = Min(x, land);
                if (x > land + 0.9f) continue;
                Vector3 at = r.Foot + new Vector3(Cos(dir), 0f, Sin(dir)) * (ring + speed * fly) + new Vector3(0f, Max(0.015f, y), 0f);
                fx.Spark(FxSpark.Chip, at, at, HashRange(s + 3, 0.012f, 0.038f) * r.Size, 0.02f, Rgb(0.20f, 0.155f, 0.125f, a * Saturate((land + 0.9f - x) / 0.5f)), 1f, s);
            }
            for (int i = 0; i < 4; i++)
            {
                int s = r.Seed + h * 331 + i * 59 + 7;
                float dir = Hash01(s) * Tau, grow = 1f - Exp(-x * 2.6f), size = (0.10f + 0.34f * grow) * r.Size * (0.7f + force * 0.4f);
                Vector3 at = r.Foot + new Vector3(Cos(dir), 0f, Sin(dir)) * (ring + 0.45f * grow) + new Vector3(0f, 0.08f + 0.30f * grow, 0f);
                fx.Spark(FxSpark.Vapor, at, at, size, size, Rgb(0.33f, 0.27f, 0.23f, a * 0.34f * Saturate(x / 0.05f) * (1f - Smooth(Saturate(x / 1.5f)))), 0.55f, s, softness: 0.25f);
            }
        }
        float seep = a * Saturate(t / 0.6f) * (1f - _f.Leave) * (r.Left > 0f ? 0.4f : 1f);
        for (int i = 0; i < 3; i++)
        {
            float x = _f.Age / 2.9f + Hash01(r.Seed + i * 7), life = x - Floor(x);
            int s = r.Seed + i * 41 + (int)Floor(x) * 131;
            float dir = Hash01(s) * Tau, size = (0.10f + 0.30f * life) * r.Size;
            Vector3 at = r.Foot + new Vector3(Cos(dir) * ring, 0.05f + 0.95f * life * r.Size, Sin(dir) * ring);
            float hot = 1f - Smooth(Saturate(life * 2.2f));
            fx.Spark(FxSpark.Vapor, at, at, size, size, Rgb(0.20f + 0.45f * hot, 0.15f + 0.08f * hot, 0.14f, seep * 0.34f * Smooth(Saturate(life / 0.15f)) * (1f - Smooth(Saturate((life - 0.35f) / 0.65f)))), 0.6f, s, softness: 0.25f);
        }
    }

    /// Ash coming down over all of it.
    void Ash(FxBatch fx, float k)
    {
        float level = _f.Alpha * k * Smooth(Saturate((_f.Age - Ignite) / 2f)) * (1f - _f.Leave);
        if (level <= 0.01f) return;
        for (int i = 0; i < 40; i++)
        {
            int s = _castSeed + 9000 + i * 71;
            float fall = _f.Age * HashRange(s, 0.16f, 0.34f), t = _f.Age * HashRange(s + 1, 0.5f, 1.1f) + i;
            Vector3 at = _aura.Nearest(new(HashRange(s + 2, 0f, 9f) + 0.25f * Sin(t), HashRange(s + 3, 0f, 3.6f) - fall, HashRange(s + 4, 0f, 9f) + 0.25f * Cos(t * 0.8f)), new(9f, 3.6f, 9f), out float outward);
            float shown = level * Smooth(Saturate((Vector3.Distance(at, _aura.View.Eye) - 1f) / 1.2f)) * (1f - Smooth(Saturate((outward - 0.7f) / 0.3f))), size = HashRange(s + 5, 0.010f, 0.022f);
            if (shown > 0.02f) fx.Spark(FxSpark.Ash, at, at, size, size, Rgb(0.30f, 0.27f, 0.26f, shown), 0.45f, s);
        }
    }
}

/// Draws a Hellscape; any other region is a plain wash of its tint.
internal sealed class RegionHellscape : RegionMaterial<Hellscape>
{
    public override string Name => "region.hellscape";
    protected override void Draw(Hellscape state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
