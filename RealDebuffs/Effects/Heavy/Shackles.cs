using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Effects.Framework.Materials;

/// Heavy in the world. One stake is driven into the ground by the character; out of it a long thick chain flies up and shuts a cuff on an ankle. The
/// chain lies and drags on the ground, and nothing pulls the stake out: they can go as far as it lets them (EffectScene.Hold's tether) and no farther,
/// while the weight of it all bows them. Carried farther all the same (in combat the controls are left alone; knockbacks), more chain runs out, and past
/// that the cuff springs open and a new stake is driven in where they are. When the debuff ends the cuff opens and the chain is drawn back down the hole
/// it came from. RegionShackles draws it.
internal sealed class Shackles : IRegionState
{
    const int Nodes = 40, Rounds = 44, MostLinks = 84, Pieces = MostLinks + 1, Under = 7;
    /// A link's outer length, yalms, and how much of it the next one does not overlap.
    const float Link = 0.144f, Pitch = 0.600f, Wide = 0.345f;
    const float FlySeconds = 0.30f, DropSeconds = 0.13f;
    /// The chain, yalms; how far short of its end the middle of the character is stopped; how many times its length may run out.
    const float Long = 2.95f, Stride = 0.14f, MostOut = 2f;
    /// How long it takes to go back down when the cuff has sprung open with the debuff still on.
    const float LetSeconds = 1.6f;
    const float StakeHigh = 0.24f, StakeThick = 0.036f;

    enum Mode : byte { Wait, Fly, On, Free }

    sealed class Chain
    {
        public readonly Vector3[] X = new Vector3[Nodes], Was = new Vector3[Nodes];
        public readonly float[] Ground = new float[Under];
        public int Seed, Asked;
        public Mode Mode;
        public float Born, Began, Length, Out;          // Out: how much of it is out of the ground
        public Vector3 Stake, Lean, From;               // Lean: the stake's way up
        public bool Down;
        public float Bit, Taut, Clasped, Let, More;      // Let: when it sprang open by itself, or below 0; More: what has run out beyond its length
        // the cuff
        public Vector3 At, Axis, Toward;
        public float Radius, Open;
    }

    readonly Chain _chain = new();
    /// What drags at each limb, smoothed; and the limb that wears the cuff.
    readonly Vector3[] _pull = new Vector3[TentacleHoldController.Limbs];
    int _limb = 2, _times;
    readonly Vector3[] _line = new Vector3[Nodes];
    readonly Vector4[] _pieces = new Vector4[Pieces * 4];
    readonly float[] _arc = new float[Nodes];
    readonly ChainTwist _twist = new(MostLinks);
    float _laidAt, _seek;       // _seek: no ground for the stake, and looked for again then
    WorldAura _aura = null!;
    CastFrame _f;
    Vector3 _root, _ahead;
    float _scale = 1f, _strength;

    static readonly LimbSkinProfile Shin = LimbSkinProfile.Shin();
    /// For the tests.
    internal bool Shut => _chain.Mode == Mode.On;
    internal Vector3 Stake => _chain.Stake;
    internal float Stretch { get { float l = 0f; for (int k = 1; k < Nodes; k++) l += Vector3.Distance(_chain.X[k], _chain.X[k - 1]); return l / Max(_chain.Out, 0.01f); } }
    internal float RunOut => _chain.More;
    /// How many links are out of the ground, and so to be drawn.
    internal int LinksOut => (int)(_chain.Out / (_chain.Length / Math.Max(4, (int)Round(_chain.Length / (Link * Pitch)))));
    internal ReadOnlySpan<Vector3> Nodes3 => _chain.X;

    public void Update(EffectScene scene, in CastFrame f, WorldAura aura, float strength)
    {
        bool lost = f.Fresh || Vector3.Distance(aura.Root, _root) > 12f;
        _f = f; _aura = aura; _root = aura.Root; _strength = strength;
        if (aura.View.Body is not { } b) return;
        _scale = b.Scale; _ahead = b.Forward;
        var c = _chain;
        if (lost)
        {
            aura.View.MeasureLimbs?.Invoke();
            _times = 0; Array.Clear(_pull);
            Begin(c, b);
        }
        else if (c.Let >= 0f && !f.Leaving && f.Age > c.Let + LetSeconds && (aura.Velocity.Length() < 1f || f.Age > c.Let + LetSeconds + 2f)) { _times++; Begin(c, b); }
        else if (c.Born > f.Age + 1e5f && !f.Leaving && f.Age > _seek) Begin(c, b);
        float dt = Min(f.Dt, 0.05f);
        Wear(c, b, dt);
        Tauten(c, dt);      // first, so that the chain runs out in the same frame
        Step(c, dt);

        // what it does to whoever wears it; anything else that has a limb keeps it, and someone lifted is left to what lifts them
        var hold = scene.Hold;
        if (hold.Take != HoldTake.Haul) return;
        bool first = !hold.Any, any = false;
        for (int i = 0; i < _pull.Length; i++)
        {
            bool weighed = c.Mode == Mode.On && (i < 2 || i == _limb);
            _pull[i] = Vector3.Lerp(_pull[i], weighed ? Weight(c, i) : default, 1f - Exp(-dt * (c.Taut > 0.9f ? 14f : 6f)));
            if (!weighed || hold.Limbs[i].Held) continue;
            hold.Limbs[i] = new LimbPull { Held = true, Pull = _pull[i], Root = i == _limb ? c.Stake : b.Root };
            any = true;
        }
        if (any && first) { hold.Strength = strength; hold.Balance = 0.10f; }
        if (c.Mode != Mode.On || !scene.Hardcore) return;     // else they walk off, and it springs open once they are too far (Tauten)
        hold.Slows = true;
        hold.Tether = c.Stake; hold.Reach = Reach(c);
    }

    /// How far from the stake the character gets, level.
    float Reach(Chain c)
    {
        float drop = c.Stake.Y - _root.Y;
        return Max(0.6f, Sqrt(Max(0.25f, c.Length * c.Length - drop * drop)) - Stride * _scale);
    }

    // ---- where they are ----

    void Begin(Chain c, BodyPose b)
    {
        int s = unchecked(_f.Seed + _times * 7919 + 31);
        _limb = 2 + (s >> 3 & 1);
        c.Seed = s; c.Mode = Mode.Wait; c.Born = _f.Age + 0.05f + 0.10f * Hash01(s + 1);
        c.Down = false; c.Taut = c.More = 0f; c.Bit = c.Clasped = -9f; c.Let = -1f; c.Open = 1f; c.Out = 0f; c.Radius = 0f;
        // out to the side the ankle is on, where the ground is neither much higher nor lower
        Vector3 way = b.Forward; float near = float.MaxValue, side = _limb == 2 ? 1f : -1f;
        for (int k = 0; k < (near < 9f ? 6 : 14) && near > 0.35f; k++)
        {
            float turn = side * ((k & 1) == 0 ? 1f : -1f) * HashRange(s + 2 + k, 45f, 125f) * PI / 180f, reach = HashRange(s + 12 + k, 1.25f, 1.55f) * Lerp(0.6f, 1f, Saturate(_scale));
            Vector3 w = b.Forward * Cos(turn) + b.Left * Sin(turn), at = b.Root + w * reach;
            if (_aura.View.Solid(at, 0.15f) is not { } floor) continue;
            at.Y = floor;
            float off = Abs(at.Y - b.Root.Y);
            if (off < near) { near = off; way = w; c.Stake = at; }
        }
        if (near > 9f) { c.Stake = b.Root; c.Born = _f.Age + 1e6f; _seek = _f.Age + 0.6f; }
        c.Lean = Vector3.Normalize(way * HashRange(s + 4, 0.16f, 0.32f) + Vector3.UnitY);
        c.Length = Long * HashRange(s + 5, 0.96f, 1.04f) * Lerp(0.7f, 1f, Saturate(_scale));
        Array.Fill(c.X, c.Stake); Array.Fill(c.Was, c.Stake); _twist.Reset(); _laidAt = _f.Age;
        c.At = c.From = c.Stake; c.Axis = Vector3.UnitY; c.Toward = way;
        for (int k = 0; k < Under; k++) c.Ground[k] = Lerp(c.Stake.Y, b.Root.Y, k / (Under - 1f));
    }

    /// How far it is on its way back into the ground, 0..1.
    float Gone(Chain c) => _f.Leaving ? _f.Leave : c.Let >= 0f ? Saturate((_f.Age - c.Let) / LetSeconds) : 0f;

    /// The middle of a limb where its cuff sits, the way the limb runs, and how thick it is there.
    void Cuff(BodyPose b, out Vector3 at, out Vector3 axis, out float radius)
    {
        Vector3 from = b[_limb == 2 ? Joint.KneeL : Joint.KneeR], to = b[_limb == 2 ? Joint.FootL : Joint.FootR];
        const float t = 0.80f; float length = Max(Vector3.Distance(from, to), 0.05f);
        at = Vector3.Lerp(from, to, t); axis = (to - from) / length;
        var skin = _aura.View.Limbs?[_limb] ?? Shin;
        float by = skin.ScaleFor(length, 1f);
        radius = Max(skin.Deep(t, by), skin.Wide(t, by)) + 0.006f * _scale;
    }

    /// The cuff: on its limb, on its way to it, or loose at the chain's end.
    void Wear(Chain c, BodyPose b, float dt)
    {
        float age = _f.Age;
        Cuff(b, out Vector3 at, out Vector3 axis, out float radius);
        c.Radius = c.Radius <= 0f ? radius : c.Radius + (radius - c.Radius) * (1f - Exp(-dt * 8f));
        bool leave = _f.Leaving && _f.Leave > 0.04f;
        switch (c.Mode)
        {
            case Mode.Wait:
                if (!_f.Leaving && age >= c.Born + DropSeconds + 0.05f) { c.Mode = Mode.Fly; c.Began = age; c.From = c.X[^1]; }
                break;
            case Mode.Fly:
                if (leave) { c.Mode = Mode.Free; c.Began = age; break; }
                if (age >= c.Began + FlySeconds) { c.Mode = Mode.On; c.Clasped = age; }
                break;
            case Mode.On:
                if (leave) { c.Mode = Mode.Free; c.Began = age; for (int k = 0; k < Nodes; k++) c.Was[k] = c.X[k]; }
                break;
            case Mode.Free:
                if (!_f.Leaving && c.Let < 0f) { c.Mode = Mode.Fly; c.Began = age; c.From = c.X[^1]; }       // put on again while it was going
                break;
        }

        if (c.Mode == Mode.Fly)
        {
            float u = Saturate((age - c.Began) / FlySeconds), e = u * u * (1.6f - 0.6f * u);
            Vector3 bow = new(0f, 0.55f * Sin(PI * e) * _scale, 0f), side = Vector3.Cross(Vector3.UnitY, at - c.From) * (0.10f * (Hash01(c.Seed + 7) - 0.5f) * Sin(PI * e) * 2f);
            c.At = Vector3.Lerp(c.From, at, e) + bow + side;
            c.Axis = TentaclePoseMath.NormalizeOr(Vector3.Lerp(c.Axis, axis, e * e), axis);
            c.Out = Max(c.Out, Min(c.Length, Vector3.Distance(c.At, c.Stake) * 1.06f + 0.05f)); if (c.Out > c.Length) c.Out = c.Length;
            c.Open = 1f;
        }
        else if (c.Mode == Mode.On)
        {
            c.At = at; c.Axis = axis;
            // at the edge of the circle nothing is left lying: what the foot does not need goes back to the stake, and comes out again as it swings
            float all = c.Length + c.More, need = Lerp(all, Min(all, Vector3.Distance(Eye(c), Fast(c)) * 1.0005f), Edge(c));
            c.Out = need > c.Out ? c.Out + (need - c.Out) * (1f - Exp(-dt * 9f)) : c.Out + (need - c.Out) * (1f - Exp(-dt * 2.5f));
            c.Open = 1f - Smooth(Saturate((age - c.Clasped) / 0.07f));
        }
        else if (c.Mode == Mode.Free)
        {
            c.Open = Smooth(Saturate((age - c.Began) / 0.10f));
            c.At = c.X[^1];
            c.Out = (c.Length + c.More) * (1f - Smooth(Saturate((Gone(c) - 0.30f) / 0.46f)));
        }

        Vector3 pull = c.X[^3] - c.At;
        pull -= c.Axis * Vector3.Dot(pull, c.Axis);
        Vector3 toward = TentaclePoseMath.NormalizeOr(pull, c.Toward);
        c.Toward = TentaclePoseMath.NormalizeOr(Vector3.Lerp(c.Toward, toward, 1f - Exp(-dt * 12f)), toward);
        c.Toward = TentaclePoseMath.NormalizeOr(c.Toward - c.Axis * Vector3.Dot(c.Toward, c.Axis), Vector3.UnitX);
    }

    float Thick => 0.0115f * _scale;
    /// The staple on a cuff that the chain hangs from: a small stout link, half of it in the band.
    const float Loop = 0.092f;
    /// Where the chain is made fast to its cuff, and to its stake.
    Vector3 Eye(Chain c) => c.Mode == Mode.Free ? c.X[^1] : c.At + c.Toward * (c.Radius + Thick + Loop * 0.62f);
    Vector3 Fast(Chain c) => c.Stake + c.Lean * (StakeHigh * 0.52f) - c.Lean * Sunk(c);
    /// How far a stake is above its place while it comes down (below 0), and below it when it goes.
    float Sunk(Chain c)
    {
        float t = Max(0f, (_f.Age - c.Born) / DropSeconds);
        return t < 1f ? -1.6f * (1f - t * t) : 0.45f * Smooth(Saturate((Gone(c) - 0.80f) / 0.16f));
    }

    float GroundUnder(Chain c, float u)
    {
        float x = u * (Under - 1f); int k = Math.Min((int)x, Under - 2);
        return Lerp(c.Ground[k], c.Ground[k + 1], x - k);
    }

    // ---- how they move ----

    void Step(Chain c, float dt)
    {
        if (c.Mode == Mode.Wait || dt <= 0f) { Array.Fill(c.X, Fast(c)); Array.Fill(c.Was, c.X[0]); return; }
        // the ground is asked about at one place a frame, in turn
        { int k = c.Asked++ % Under; Vector3 q = c.X[k * (Nodes - 1) / (Under - 1)]; float y = _aura.View.GroundBy(q) ?? Min(c.Ground[k], _root.Y); c.Ground[k] = Abs(y - c.Ground[k]) > 0.6f ? y : Lerp(c.Ground[k], y, 0.6f); }

        int steps = Math.Clamp((int)Ceiling(dt * 120f), 1, 6);
        float h = dt / steps, rest = Max(c.Out, 0.02f) / (Nodes - 1) * (c.Mode == Mode.On ? 1f - 0.03f * c.Taut : 1f), lie = Link * _lie, damp = Exp(-1.1f * h);
        // the solver gives a little under the weight of it; taut, that is taken back out, so that it runs straight
        Vector3 a = Fast(c), was = c.X[^1];
        for (int s = 1; s <= steps; s++)
        {
            bool free = c.Mode == Mode.Free;
            Vector3 end = Vector3.Lerp(was, Eye(c), s / (float)steps);
            for (int k = 1; k < Nodes; k++)
            {
                Vector3 v = (c.X[k] - c.Was[k]) * damp;
                float l = v.Length(); if (l > 0.14f) v *= 0.14f / l;
                c.Was[k] = c.X[k];
                c.X[k] += v + new Vector3(0f, -9.8f * h * h, 0f);
            }
            for (int r = 0; r < Rounds; r++)
            {
                c.X[0] = a; if (!free) c.X[^1] = end;
                // from the held ends inward by turns, so that neither is favoured
                for (int n = 1; n < Nodes; n++)
                {
                    int k = (r & 1) == 0 ? n : Nodes - n;
                    Vector3 d = c.X[k] - c.X[k - 1]; float l = d.Length();
                    if (l <= rest || l < 1e-6f) continue;          // a chain pushes nothing
                    d *= (l - rest) / l;
                    bool lo = k - 1 == 0, hi = k == Nodes - 1 && !free;
                    if (lo && hi) continue;
                    if (lo) c.X[k] -= d; else if (hi) c.X[k - 1] += d; else { c.X[k - 1] += d * 0.5f; c.X[k] -= d * 0.5f; }
                }
                for (int k = 1; k < Nodes; k++)
                {
                    float floor = GroundUnder(c, k / (Nodes - 1f)) + lie - (free ? 0.3f * Saturate((Gone(c) - 0.6f) * 6f) * Saturate(1f - Vector3.Distance(c.X[k], c.Stake) / 0.2f) : 0f);
                    if (c.X[k].Y < floor)
                    {
                        c.X[k].Y = floor;
                        // iron on stone hardly slides
                        c.Was[k] = Vector3.Lerp(c.Was[k], c.X[k], 0.10f);
                    }
                    // and it goes round the legs, not through them; the limb that wears it is let be
                    float clear = 0.13f * _scale * Saturate((Nodes - 1 - k) / 9f);
                    Vector3 off = c.X[k] - _root;
                    if (clear > 0f && off.Y < 1.5f * _scale)
                    {
                        float l = Sqrt(off.X * off.X + off.Z * off.Z);
                        if (l < clear && l > 1e-4f) { float p = clear / l; c.X[k].X = _root.X + off.X * p; c.X[k].Z = _root.Z + off.Z * p; }
                    }
                }
            }
            c.X[0] = a; if (!free) c.X[^1] = end;
        }
    }
    const float _lie = 0.24f;

    /// How near they are to the end of it, 0..1.
    float Edge(Chain c)
    {
        Vector3 off = _root - c.Stake; off.Y = 0f;
        return Smooth(Saturate((off.Length() - Reach(c) + 0.50f) / 0.38f));
    }

    /// How taut it is, and what has to run out when they are carried farther than it reaches: neither the chain nor the stake ever gives.
    void Tauten(Chain c, float dt)
    {
        float age = _f.Age;
        if (!c.Down && age >= c.Born + DropSeconds) { c.Down = true; c.Bit = age; }
        if (c.Mode != Mode.On) { c.Taut = 0f; return; }
        Vector3 to = Eye(c) - Fast(c);
        float far = to.Length();
        c.Taut = Edge(c);
        c.More = Max(far - c.Length * 0.995f, Max(0f, c.More - 1.2f * dt));
        if (far > c.Out * 0.995f) c.Out = Max(c.Out, Min(far * 1.005f, c.Length + c.More));
        if (c.More > c.Length * (MostOut - 1f))
        {
            c.Mode = Mode.Free; c.Began = c.Let = age;
            for (int k = 0; k < Nodes; k++) c.Was[k] = c.X[k];
            return;
        }
        // straining, it leans to its prisoner a little, and stays where it is
        Vector3 way = TentaclePoseMath.NormalizeOr(new Vector3(to.X, 0f, to.Z), Vector3.UnitX), lean = Vector3.Normalize(-way * Lerp(0.26f, -0.10f, c.Taut) + Vector3.UnitY);
        if (age > c.Bit + 0.4f) c.Lean = TentaclePoseMath.NormalizeOr(Vector3.Lerp(c.Lean, lean, 1f - Exp(-dt * 5f)), lean);
    }

    /// How far a limb is drawn down by the weight, and the one in the cuff toward the stake.
    Vector3 Weight(Chain c, int i)
    {
        float on = Smooth(Saturate((_f.Age - c.Clasped) / 0.35f)), jerk = Exp(-Max(0f, _f.Age - c.Clasped) / 0.16f);
        // it tires of holding itself up, and gathers itself, over and over
        float tired = 1f + 0.22f * Sin(_f.Age * 0.9f + i * 1.7f) + 0.10f * Sin(_f.Age * 2.3f + i);
        if (i < 2) return (new Vector3(0f, -0.075f, 0f) + _ahead * 0.030f) * (tired * on * _scale);
        Vector3 to = TentaclePoseMath.NormalizeOr(c.Stake - c.At, -Vector3.UnitY), flat = TentaclePoseMath.NormalizeOr(new Vector3(to.X, 0f, to.Z), Vector3.UnitX);
        return (flat * ((0.020f + 0.115f * c.Taut) * on) + to * (0.06f * jerk)) * _scale;
    }

    // ---- what is drawn ----

    public void Render(float alpha, in MaterialContext ctx)
    {
        if (ctx.Gpu?.Fx is not { View: { } view } fx || _aura is not { On: true }) return;
        float a = _strength * Saturate(alpha * ctx.Alpha) * (1f - Smooth(Saturate((_f.Leave - 0.95f) / 0.05f)));
        if (a <= 0.004f) return;
        bool tinted = _f.Color.HasValue;
        uint tint = _f.Color is { } o ? Pack(o.X, o.Y, o.Z) : 0xFFFFFFFF;
        Span<Vector4> one = stackalloc Vector4[4];
        var c = _chain;
        if (_f.Age < c.Born) return;
        {
            float dist = Max(0.5f, Vector3.Distance(view.Eye, c.At) - 0.3f), px = Link * view.PixelsAt(dist, fx.Screen);
            float tone = HashRange(c.Seed + 11, 0.90f, 1.10f), rust = HashRange(c.Seed + 12, 0.35f, 0.70f);
            int n = Links(c, tone, rust);
            if (c.Mode != Mode.Wait && (c.Mode != Mode.Free || c.Out > 0.12f))
            {
                Vector3 band = c.Mode == Mode.Free ? c.At - c.Toward * (c.Radius + Thick) : c.At;
                int at = n++ * 4;
                _pieces[at] = new(band + c.Toward * (c.Radius + Thick * 0.6f + Loop * 0.22f), Loop); _pieces[at + 1] = new(c.Toward, c.Seed & 31);
                _pieces[at + 2] = new(c.Axis, rust * 0.8f); _pieces[at + 3] = new(0f, tone, 0f, 0f);
            }
            fx.Iron(FxBatch.IronKind.Link, _pieces.AsSpan(0, n * 4), false, a, c.Stake.Y, px, tint, tinted, 0xFFFFFFFF, c.Seed);

            // the stake
            Vector3 foot = c.Stake - c.Lean * Sunk(c), any = TentaclePoseMath.NormalizeOr(Vector3.Cross(c.Lean, new Vector3(0.3f, 0.1f, 0.9f)), Vector3.UnitX);
            one[0] = new(foot, StakeThick); one[1] = new(c.Lean, StakeHigh); one[2] = new(any, (c.Seed & 255) * 0.1f); one[3] = new(0f, tone, 0.30f, rust);
            fx.Iron(FxBatch.IronKind.Stake, one, false, a, c.Stake.Y, px, tint, tinted, 0xFFFFFFFF, c.Seed);

            if (c.Mode != Mode.Wait)
            {
                one[0] = new(c.Mode == Mode.Free ? c.At - c.Toward * (c.Radius + Thick) : c.At, c.Radius); one[1] = new(c.Axis, 0.080f * _scale);
                one[2] = new(c.Toward, c.Open); one[3] = new(0f, tone, Thick, rust * 0.8f);
                if (c.Mode != Mode.Free || c.Out > 0.12f) fx.Iron(FxBatch.IronKind.Cuff, one, false, a, _root.Y, px, tint, tinted, 0xFFFFFFFF, c.Seed);
            }
            if (c.Down)
            {
                float broken = Smooth(Saturate((_f.Age - c.Born - DropSeconds) / 0.12f)) * (1f - Smooth(Saturate((Gone(c) - 0.86f) / 0.1f)));
                fx.Shackle(c.Stake, 0.19f, a, broken, c.Seed);
            }
        }
        fx.PlaceMeshes();
        Flying(fx, c, a);
    }

    static Vector3 Spline(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        => 0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * (t * t) + (3f * b - a - 3f * c + d) * (t * t * t));

    /// Lays the links along the chain from its cuff back, so that what comes out of the ground is new iron and the rest keeps its place.
    int Links(Chain c, float tone, float rust)
    {
        float total = 0f; _arc[0] = 0f;
        for (int k = 1; k < Nodes; k++) { total += Vector3.Distance(c.X[k], c.X[k - 1]); _arc[k] = total; }
        int whole = Math.Max(4, (int)Round(c.Length / (Link * Pitch)));
        float pitch = c.Length / whole, slack = total / Max(c.Out, 1e-3f);
        int n = Math.Min(MostLinks, (int)Ceiling(c.Out / pitch));
        Vector3 At(float s)
        {
            s = Math.Clamp(s * slack, 0f, total);
            int k = 0; while (k < Nodes - 2 && _arc[k + 1] < s) k++;
            float t = Saturate((s - _arc[k]) / Max(_arc[k + 1] - _arc[k], 1e-5f));
            return Spline(c.X[Math.Max(k - 1, 0)], c.X[k], c.X[k + 1], c.X[Math.Min(k + 2, Nodes - 1)], t);
        }
        float dt = Math.Clamp(_f.Age - _laidAt, 0f, 0.05f); _laidAt = _f.Age;
        int laid = 0;
        for (int j = 0; j < n; j++)
        {
            Vector3 p = At(c.Out - j * pitch), q = At(c.Out - (j + 1) * pitch), d = p - q;
            float l = d.Length();
            if (j > 0 && c.Out - j * pitch < pitch * 0.35f) break;      // the rest of it is still down the hole
            // where the chain doubles back on itself its two ends come together, and say little of which way it lies: then it lies as it did
            float vague = pitch * 0.45f;
            if (l < vague) d += _twist.Along(j, c.Toward) * (vague - l);
            Vector3 along = TentaclePoseMath.NormalizeOr(d, _twist.Along(j, c.Toward));
            // each lies as it lay; a quarter turn from the last, and none quite true
            Vector3 across = _twist.Side(j, along, c.Axis, dt);
            int s = c.Seed + j * 131;
            float roll = PI * 0.25f + ((j & 1) == 0 ? 0f : PI * 0.5f) + HashRange(s, -0.20f, 0.20f) * (1f - 0.7f * c.Taut);
            Vector3 up = Vector3.Cross(along, across), side = across * Cos(roll) + up * Sin(roll);
            int at = laid++ * 4;
            _pieces[at] = new((p + q) * 0.5f, Link); _pieces[at + 1] = new(along, Hash01(s + 1) * 40f);
            _pieces[at + 2] = new(side, Saturate(rust + HashRange(s + 2, -0.22f, 0.22f))); _pieces[at + 3] = new(0f, tone * HashRange(s + 3, 0.88f, 1.10f), 0f, 0f);
        }
        return laid;
    }

    /// Earth thrown up where the stake goes in, sparks where a cuff snaps shut.
    void Flying(FxBatch fx, Chain c, float a)
    {
        float now = _f.Age;
        Burst(c.Bit, 1f, c.Seed);
        float x = now - c.Clasped;
        if (x is >= 0f and < 0.42f)
            for (int i = 0; i < 12; i++)
            {
                int s = c.Seed + 500 + i * 17;
                float life = HashRange(s, 0.14f, 0.42f); if (x > life) continue;
                Vector3 v = TentaclePoseMath.NormalizeOr(new Vector3(Hash01(s + 1) - 0.5f, Hash01(s + 2) - 0.25f, Hash01(s + 3) - 0.5f), Vector3.UnitY) * HashRange(s + 4, 0.9f, 2.9f);
                Vector3 P(float t) => c.At + c.Toward * c.Radius + v * t + new Vector3(0f, -4.9f * t * t, 0f);
                float fade = 1f - x / life;
                fx.Spark(FxSpark.Arc, P(Max(0f, x - 0.022f)), P(x), 0.0010f, 0.0022f, WithAlpha(Pack(1f, 0.62f, 0.24f), a * fade), 0.75f * fade, s, glow: 2.2f, minPx: 0.5f);
            }
        void Burst(float when, float force, int seed)
        {
            float t = now - when;
            if (t is < 0f or > 1.5f) return;
            for (int i = 0; i < 13; i++)
            {
                int s = seed + i * 53;
                float dir = Hash01(s) * Tau, out_ = HashRange(s + 1, 0.3f, 1.5f) * force, up = HashRange(s + 2, 1.0f, 3.2f) * force, land = up / 4.9f, fly = Min(t, land), y = up * fly - 4.9f * fly * fly;
                if (t > land + 0.5f) continue;
                Vector3 at = c.Stake + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.05f + out_ * fly) + new Vector3(0f, Max(0.010f, y), 0f);
                fx.Spark(FxSpark.Chip, at, at, HashRange(s + 3, 0.008f, 0.026f), 0.016f, WithAlpha(Pack(0.17f, 0.135f, 0.105f), a * Saturate((land + 0.5f - t) / 0.3f)), 0.7f, s);
            }
            for (int i = 0; i < 4; i++)
            {
                int s = seed + i * 59 + 7;
                float dir = Hash01(s) * Tau, grow = 1f - Exp(-t * 2.4f), r = (0.07f + 0.26f * grow) * force;
                Vector3 at = c.Stake + new Vector3(Cos(dir), 0f, Sin(dir)) * (0.06f + 0.26f * grow) + new Vector3(0f, 0.05f + 0.20f * grow, 0f);
                fx.Spark(FxSpark.Vapor, at, at, r, r, WithAlpha(Pack(0.32f, 0.28f, 0.23f), a * 0.26f * Saturate(t / 0.05f) * (1f - Smooth(Saturate(t / 1.3f)))), 0.6f, s, softness: 0.25f);
            }
        }
    }
}

/// Draws the Shackles; any other region is a plain wash of its tint.
internal sealed class RegionShackles : RegionMaterial<Shackles>
{
    public override string Name => "region.shackles";
    protected override void Draw(Shackles state, in RegionPrimitive r, in MaterialContext ctx) => state.Render(r.Alpha, in ctx);
    protected override void DrawWithoutState(in RegionPrimitive r, in MaterialContext ctx) => FlatFill(in r, in ctx);
}
