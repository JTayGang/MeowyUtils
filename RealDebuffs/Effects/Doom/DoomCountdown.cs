namespace RealDebuffs.Effects;

// Doom in the world, and the time left: a ring of blood on the glass that burns away as it runs out, with the seconds daubed inside it.
public sealed partial class DoomEffect
{
    const float SigilAt = 0.185f, SigilRadius = 0.112f;     // of the screen's height
    const int SigilRunes = 12;

    readonly WorldAura _aura = new();
    readonly Hellscape _hell = new();
    readonly StrandPath _sigil = new(BloodSegments + 1), _sigilOut = new(RingSegments + 1), _sigilIn = new(RingSegments + 1);
    readonly StrandPath[] _digits = [.. Enumerable.Range(0, 2 * NumberPaths).Select(_ => new StrandPath(64))];

    float _told, _left, _total;      // what the host last said; our own running count; what it started from. 0: the status does not say
    int _shown = -1, _before = -1;
    float _shownAt;

    // The finale. Ends is the time left as it goes by: lifted or given more time, it runs back quickly instead of jumping, and the skull sinks away (Hold)
    const float GrowFrom = 8f, GrownAt = 3f, StrikeAt = 1f, GrownRadius = 0.325f;
    float _ends, _hold;

    public void SetTimeLeft(float seconds) => _told = seconds;

    void StepTimer(in CastFrame f)
    {
        if (f.Fresh) { _left = _total = 0f; _shown = _before = -1; _hell.Begin(f.Seed, _starN, _starK); }
        if (f.Leaving) { StepEnd(f.Dt, _ends <= StrikeAt ? 0f : 99f); return; }       // as it lifts the sigil keeps what it had; struck, it is too late
        _left = _told <= 0f ? 0f : _left <= 0f || Abs(_left - f.Dt - _told) > 0.3f ? _told : Max(0.01f, _left - f.Dt);
        if (_left > _total + 0.5f || _left <= 0f) _total = _left;
        int now = _left > 0f && _left <= 99f ? (int)Ceiling(_left) : _left > 99f ? Plenty : -1;
        if (now != _shown) { _before = _shown; _shown = now; _shownAt = f.Age; }
        if (f.Fresh) { _ends = _left > 0f ? _left : 99f; _hold = 1f; } else StepEnd(f.Dt, _left > 0f ? _left : 99f);
    }

    void StepEnd(float dt, float to)
    {
        bool back = to > _ends + 0.35f;
        _ends = back ? Min(to, Min(_ends, GrowFrom) + (_ends < GrownAt ? 3.5f : 9f) * dt) : Max(to, _ends - Max(dt, 0.0001f) * 1.5f - Max(0f, _ends - GrowFrom));
        _hold = Saturate(_hold + (back ? -5f : 2.5f) * dt);
    }

    /// How far the sigil has grown, how much of the skull is there, and how far its bite has come, 0..1 each.
    float Grow => Smooth(Saturate((GrowFrom - _ends) / (GrowFrom - GrownAt)));
    float Risen => Saturate((GrownAt - _ends) / 0.9f);
    float Bite => Saturate((StrikeAt - _ends) / 0.5f);

    /// From three seconds on: the skull gathers in the middle of the sigil, looks up, lets its jaw sink, and with one second left comes down over you. The dark it
    /// leaves thins again toward the edges.
    void EmitCurse(EffectScene scene)
    {
        if (_ends >= GrownAt || _hold <= 0f || scene.Gpu.Fx is not { } fx) return;
        ref readonly CastFrame f = ref _f;
        float bite = Bite, risen = Risen, past = Saturate((0.38f - _ends) / 0.38f), t = f.Age, wait = Smooth(Saturate((GrownAt - 0.7f - _ends) / 1.2f));
        float lunge = bite * bite * bite, H = f.Size.Y, unit = H * (0.345f + 0.035f * wait) * (1f + 0.10f * (1f - Smooth(risen))) * (1f + 11f * lunge);
        // it draws back a breath before it comes
        unit *= 1f - 0.07f * Sin(PI * Saturate((1.35f - _ends) / 0.55f));
        float jaw = 0.02f + 0.13f * wait + 0.85f * Smooth(Saturate((1.30f - _ends) / 0.55f)), shake = wait * (1f - bite) * 0.012f;
        Vector3 turn = new((0.34f * (_seed % 2 == 0 ? 1f : -1f) * (1f - Smooth(Saturate((1.7f - _ends) / 0.7f))) + 0.10f * Sin(t * 0.9f + _seed % 7)) * (1f - bite) + shake * Sin(t * 29f), 0.45f * (1f - Smooth(risen)) + 0.24f * (1f - Smooth(Saturate((1.3f - _ends) / 0.55f))) - 0.16f * Smooth(bite) + 0.05f * Sin(t * 1.3f), 0.05f * Sin(t * 0.7f + 1f) * (1f - bite) + shake * Sin(t * 23f));
        // the mouth, not the brow, is what comes over you
        Vector2 at = f.Size * 0.5f + new Vector2(0f, -0.11f * unit * (1f - bite) - 0.62f * unit * Smooth(bite));
        float dark = 0.34f * wait * (1f - bite) + 0.96f * Smooth(Saturate(bite * 1.15f - 0.10f)) * (1f - 0.30f * Smooth(past));
        float there = bite < 1f ? Smooth(risen) : 0f;
        fx.Over = true;       // before the fire, the candles and the sigil
        fx.Curse(at, unit, f.Alpha * _hold, there, jaw, (0.25f + 0.75f * wait) * Smooth(Saturate((risen - 0.55f) / 0.45f)) * (1f + 0.5f * bite), Smooth(bite), bite, dark, turn, _seed,
                 f.Color is { } c ? Pack(c.X, c.Y, c.Z) : 0xFFFFFFFF, f.Color.HasValue);
        fx.Over = false;
    }

    public override string? HardcoreNote => "Infernal seals burn themselves over your hotbar icons, one by one as your time runs out, until the last of them is shut. Cooldowns are hidden with them. The buttons still work. That lasts in combat too.";

    const float SealedBy = 0.80f;      // of the time gone: the last icon is sealed
    readonly SlotSpell _seals = new();

    /// Which icon goes when is drawn by lot for each cast. Given more time, the last ones to go are let go again.
    void EmitSeals(EffectScene scene)
    {
        if (_f.Fresh) _seals.Clear();
        if (!scene.Hardcore || scene.Gpu.Fx is not { } fx) return;
        float gone = Gone, late = Smooth(Saturate((gone - 0.6f) / 0.4f));
        foreach (var slot in scene.Hotbar)
        {
            int s = _seed + 80021 + slot.Key * 977;
            bool shut = !_f.Leaving && _f.Age > 0.6f && gone >= 0.02f + (SealedBy - 0.02f) * Hash01(s);
            float k = _seals.Step(slot.Key, shut ? 1f : 0f, _f.Dt, 0.95f, 1.6f);
            fx.Slot(FxSlot.Sealed, slot, Min(1f, _f.Alpha * 1.5f), k, Min(1f, 4f * k * (1f - k) + 0.55f * late + 0.5f * _toll.Hit), s, _f.Color);
        }
    }

    /// 0..1 of the time gone; a status that does not say holds at a low simmer.
    float Gone => _total > 0f ? Saturate(1f - _left / _total) : 0.25f;

    /// With a clock to go by, the toll falls at each quarter, and at five seconds and one.
    void TimeToll(float age)
    {
        if (age >= _tollAt - ChargeSecs && age <= _tollAt + TollSpan) return;
        float best = 0f;
        ReadOnlySpan<float> marks = [_total * 0.75f, _total * 0.5f, _total * 0.25f, 5f, 1f];
        foreach (float m in marks) if (m < _left - ChargeSecs - 0.05f && m > best && age + _left - m > IgniteAt + 1f) best = m;
        _tollAt = best > 0f ? age + _left - best : age + 1000f;
        _tollEcho = false;
    }

    void EmitInWorld(EffectScene scene)
    {
        ref readonly CastFrame f = ref _f;
        float last = _left > 0f ? Saturate((6f - _left) / 6f) : 0f, urgency = Max(0.6f * Gone * Gone, last);
        EmitAtmosphere(scene);
        _hell.Update(scene, in f, _aura, _toll.Charge * _toll.Power, _toll.Power * _toll.Hit + _toll.Echo, urgency);
        scene.AddRegion(new RegionPrimitive { Min = Vector2.Zero, Max = f.Size, Alpha = f.Alpha, ColorOverride = f.Color, State = _hell });
        EmitSigil(scene, last);
    }

    void EmitSigil(EffectScene scene, float last)
    {
        ref readonly CastFrame f = ref _f;
        float grow = Grow, bite = Bite, R = Lerp(SigilRadius, GrownRadius, grow) * f.Size.Y, beat = _left > 0f ? Exp(-(f.Age - _shownAt) * 5f) : 0.4f * _toll.Hit, tremble = last * last * 0.022f * R * (1f - 0.75f * grow);
        Vector2 c = new Vector2(f.Size.X * 0.5f, Lerp(SigilAt, 0.5f, grow) * f.Size.Y) + new Vector2(Sin(f.Age * 41f), Cos(f.Age * 37f)) * tremble;
        R *= 1f + (0.012f + 0.045f * last * (1f - 0.6f * grow)) * beat;
        R *= 1f + 1.9f * bite * bite;      // and as the curse falls the ring is thrown open, past the edges
        float full = f.Alpha * _view.Breath * (1f - Smooth(bite)), drawn = Prog(f.Age, BloodStart, BloodSecs), left = _total > 0f ? Saturate(_left / _total) : 1f;

        void Round(StrandPath path, int n, float r, float wobble)
        {
            for (int i = 0; i <= n; i++)
            {
                float a = -PI * 0.5f - Tau * i / n, w = r * (1f + wobble * (0.6f * Sin(3f * a + _seed * 0.01f) + 0.4f * Sin(5f * a + _seed * 0.023f)));
                path.Points[i] = c + new Vector2(Cos(a), Sin(a)) * w;
            }
            path.Count = n + 1; path.BuildArc();
        }

        // two burning hairlines hold the runes; a rune goes out as the blood behind it does
        Round(_sigilOut, RingSegments, R * 1.46f, 0f); Round(_sigilIn, RingSegments, R * 1.17f, 0f);
        float outer = Prog(f.Age, BandStart, BandSecs);
        scene.Ring(_sigilOut, PrimitiveRole.Inscription, _seed, 3, 5f * f.Px, full * 0.50f, 0.10f, beat * 0.4f, outer, 0f, f.Color);
        scene.Ring(_sigilIn, PrimitiveRole.Inscription, _seed, 4, 4f * f.Px, full * 0.38f, 0.10f, beat * 0.4f, outer, 0f, f.Color);
        for (int i = 0; i < SigilRunes; i++)
        {
            float at = (i + 0.5f) / SigilRunes, a = -PI * 0.5f - Tau * at, alight = Saturate((left - at) * SigilRunes + 0.5f), lit = Saturate(outer * SigilRunes - i);
            if (lit <= 0.001f) continue;
            float dying = 4f * alight * (1f - alight);
            Vector2 way = new(Cos(a), Sin(a));
            scene.AddParticle(new ParticlePrimitive
            {
                Position = c + way * (R * 1.315f), AgeRatio = 0.14f + 0.36f * lit, Size = R * 0.105f, Brightness = Min(1f, full * lit * (0.10f + 0.80f * alight + 0.6f * dying)),
                Seed = _seed + i * 7919 + 13, Role = PrimitiveRole.Rune, ColorOverride = f.Color, Variant = 1, Rotation = Atan2(way.X, -way.Y),
            });
        }

        // the blood: laid on once, then burning back from its end like a fuse; what it leaves is a dry stain
        Round(_sigil, BloodSegments, R, 0.014f);
        float width = R * Lerp(0.21f, 0.125f, grow);
        if (left < 0.999f)
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.MainStroke, Reveal = 1f, WidthHint = width * 0.72f, Brightness = full * 0.26f, Seed = _seed + 22, Depth = 0.9f, Closed = true, EmitEdgeReach = 0.01f, ColorOverride = f.Color });
        float shown = Min(drawn, left);
        if (shown > 0.004f)
        {
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.Halo, Reveal = shown, WidthHint = width * 2.6f, Brightness = full * (0.50f + 0.40f * last), Seed = _seed + 21, Phase = 2f, Agitation = beat * 0.5f, Closed = shown >= 0.999f, ColorOverride = f.Color });
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.MainStroke, Reveal = shown, WidthHint = width, Brightness = full, Seed = _seed + 22, Agitation = Saturate(0.15f + 0.5f * last * beat + 0.4f * _toll.Hit), TipFlare = shown < 0.999f ? 1f : 0f, Closed = true, ColorOverride = f.Color });
        }

        // the seconds, daubed with a finger; the last one runs and fades as the next is drawn. In the end the skull takes their place
        full *= 1f - Smooth(Saturate(Risen * 2f)); if (full <= 0.004f) return;
        float since = f.Age - _shownAt;
        if (_before >= 0 && since < 0.45f && f.Age > IgniteAt * 0.5f) Number(scene, _before, NumberPaths, c + new Vector2(0f, R * 0.22f * since), R, 1f, full * (1f - Smooth(since / 0.45f)) * 0.7f, last);
        if (_shown >= 0) Number(scene, _shown, 0, c, R * (1f + 0.10f * beat * last) * (1f - 0.22f * grow), Smooth(Saturate(since / 0.30f)), full * Smooth(Saturate(f.Age / 0.6f)), last);
        else scene.AddParticle(new ParticlePrimitive { Position = c, AgeRatio = 0.5f, Size = R * 0.46f, Brightness = Min(1f, full * drawn * (0.75f + 0.25f * _toll.Hit)), Seed = _seed + 77, Role = PrimitiveRole.Rune, ColorOverride = f.Color, Variant = 1 });
    }

    /// More than two figures can say: "99+". And how many strokes a number has at most: two to a figure.
    const int Plenty = 100, NumberPaths = 6;

    void Number(EffectScene scene, int value, int slot, Vector2 c, float R, float reveal, float alpha, float last)
    {
        int count = value >= Plenty ? 3 : value >= 10 ? 2 : 1;
        float half = R * (count == 3 ? 0.35f : count == 2 ? 0.42f : 0.52f), step = half * 1.28f;
        for (int d = 0; d < count; d++)
        {
            int digit = count == 3 ? d == 2 ? 10 : 9 : count == 2 && d == 0 ? value / 10 : value % 10;
            Vector2 at = c + new Vector2(count == 3 ? (d - 0.90f) * step : count == 2 ? (d - 0.5f) * step : 0f, 0f);
            var strokes = BloodDigits[digit];
            for (int s = 0; s < strokes.Length; s++)
            {
                float part = Saturate(reveal * strokes.Length - s);
                if (part <= 0.01f) continue;
                var path = _digits[slot + d * 2 + s]; var pts = strokes[s];
                for (int i = 0; i < pts.Length; i++) path.Points[i] = at + new Vector2(pts[i].X - 0.10f * pts[i].Y, pts[i].Y) * half;
                path.Count = pts.Length; path.BuildArc();
                scene.AddStroke(new StrokePrimitive { Path = path, Role = PrimitiveRole.MainStroke, Reveal = part, WidthHint = half * 0.40f, Brightness = alpha, Seed = _seed + 300 + digit * 11 + s, Agitation = 0.25f + 0.6f * last, EmitEdgeReach = 0.01f, ColorOverride = _f.Color });
            }
        }
    }

    /// 0..9 and a plus as finger strokes, 1 tall either way from the middle.
    static readonly Vector2[][][] BloodDigits =
    [
        [Daub(0.05f, -0.98f, -0.42f, -0.62f, -0.52f, 0.05f, -0.34f, 0.74f, 0.04f, 0.98f, 0.42f, 0.66f, 0.52f, -0.02f, 0.36f, -0.70f, 0.02f, -0.94f)],
        [Daub(-0.34f, -0.60f, -0.06f, -0.82f, 0.10f, -1.00f, 0.09f, -0.20f, 0.06f, 0.98f)],
        [Daub(-0.46f, -0.58f, -0.22f, -0.94f, 0.22f, -0.92f, 0.42f, -0.52f, 0.20f, 0.02f, -0.24f, 0.54f, -0.50f, 0.92f, 0.00f, 0.86f, 0.52f, 0.92f)],
        [Daub(-0.42f, -0.82f, 0.02f, -0.98f, 0.40f, -0.66f, 0.26f, -0.20f, -0.10f, -0.06f, 0.32f, 0.12f, 0.48f, 0.52f, 0.14f, 0.94f, -0.44f, 0.80f)],
        [Daub(0.10f, -0.98f, -0.20f, -0.34f, -0.52f, 0.28f, 0.00f, 0.26f, 0.54f, 0.22f), Daub(0.26f, -0.26f, 0.23f, 0.34f, 0.20f, 0.98f)],
        [Daub(0.44f, -0.94f, 0.02f, -0.92f, -0.36f, -0.92f, -0.40f, -0.50f, -0.42f, -0.12f, 0.06f, -0.24f, 0.44f, 0.10f, 0.42f, 0.62f, 0.04f, 0.96f, -0.46f, 0.80f)],
        [Daub(0.32f, -0.96f, -0.16f, -0.60f, -0.46f, 0.02f, -0.44f, 0.60f, -0.06f, 0.96f, 0.38f, 0.76f, 0.44f, 0.30f, 0.08f, 0.02f, -0.36f, 0.26f)],
        [Daub(-0.48f, -0.90f, 0.02f, -0.88f, 0.50f, -0.94f, 0.22f, -0.32f, 0.00f, 0.30f, -0.14f, 0.98f)],
        [Daub(0.34f, -0.70f, 0.00f, -0.96f, -0.36f, -0.66f, -0.18f, -0.24f, 0.24f, 0.10f, 0.44f, 0.54f, 0.04f, 0.96f, -0.42f, 0.60f, -0.20f, 0.12f, 0.20f, -0.22f, 0.36f, -0.60f)],
        [Daub(0.40f, -0.46f, 0.12f, -0.08f, -0.32f, -0.20f, -0.40f, -0.66f, -0.04f, -0.96f, 0.36f, -0.70f, 0.42f, -0.20f, 0.30f, 0.40f, 0.02f, 0.98f)],
        [Daub(-0.40f, 0.03f, -0.06f, -0.03f, 0.40f, 0.02f), Daub(0.03f, -0.42f, -0.03f, 0.02f, 0.01f, 0.44f)],
    ];

    static Vector2[] Daub(params float[] xy)
    {
        const int sub = 5;
        int n = xy.Length / 2;
        Vector2 P(int i) { i = Math.Clamp(i, 0, n - 1); return new(xy[i * 2], xy[i * 2 + 1]); }
        var pts = new Vector2[(n - 1) * sub + 1];
        for (int i = 0; i < pts.Length; i++)
        {
            int k = Math.Min(i / sub, n - 2);
            float u = (i - k * sub) / (float)sub, u2 = u * u, u3 = u2 * u;
            Vector2 a = P(k - 1), b = P(k), c = P(k + 1), d = P(k + 2);
            pts[i] = 0.5f * (2f * b + (c - a) * u + (2f * a - 5f * b + 4f * c - d) * u2 + (-a + 3f * b - 3f * c + d) * u3);
        }
        return pts;
    }
}
