namespace RealDebuffs.Effects;

// Doom in the world, and the time left: a ring of blood on the glass that burns away as it runs out, with the seconds daubed inside it.
public sealed partial class DoomEffect
{
    const float SigilAt = 0.185f, SigilRadius = 0.112f;     // of the screen's height
    const int SigilRunes = 12;

    readonly WorldAura _aura = new();
    readonly Hellscape _hell = new();
    readonly StrandPath _sigil = new(BloodSegments + 1), _sigilOut = new(RingSegments + 1), _sigilIn = new(RingSegments + 1);
    readonly StrandPath[] _digits = [.. Enumerable.Range(0, 8).Select(_ => new StrandPath(64))];

    float _told, _left, _total;      // what the host last said; our own running count; what it started from. 0: the status does not say
    int _shown = -1, _before = -1;
    float _shownAt;

    public void SetTimeLeft(float seconds) => _told = seconds;

    void StepTimer(in CastFrame f)
    {
        if (f.Fresh) { _left = _total = 0f; _shown = _before = -1; _hell.Begin(f.Seed, _starN, _starK); }
        if (f.Leaving) return;       // as it lifts the sigil keeps what it had
        _left = _told <= 0f ? 0f : _left <= 0f || Abs(_left - f.Dt - _told) > 0.3f ? _told : Max(0.01f, _left - f.Dt);
        if (_left > _total + 0.5f || _left <= 0f) _total = _left;
        int now = _left > 0f && _left < 99.5f ? (int)Ceiling(_left) : -1;
        if (now != _shown) { _before = _shown; _shown = now; _shownAt = f.Age; }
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
        float R = SigilRadius * f.Size.Y, beat = _left > 0f ? Exp(-(f.Age - _shownAt) * 5f) : 0.4f * _toll.Hit, tremble = last * last * 0.022f * R;
        Vector2 c = new Vector2(f.Size.X * 0.5f, SigilAt * f.Size.Y) + new Vector2(Sin(f.Age * 41f), Cos(f.Age * 37f)) * tremble;
        R *= 1f + (0.012f + 0.045f * last) * beat;
        float full = f.Alpha * _view.Breath, drawn = Prog(f.Age, BloodStart, BloodSecs), left = _total > 0f ? Saturate(_left / _total) : 1f;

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
        float width = R * 0.21f;
        if (left < 0.999f)
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.MainStroke, Reveal = 1f, WidthHint = width * 0.72f, Brightness = full * 0.26f, Seed = _seed + 22, Depth = 0.9f, Closed = true, EmitEdgeReach = 0.01f, ColorOverride = f.Color });
        float shown = Min(drawn, left);
        if (shown > 0.004f)
        {
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.Halo, Reveal = shown, WidthHint = width * 2.6f, Brightness = full * (0.50f + 0.40f * last), Seed = _seed + 21, Phase = 2f, Agitation = beat * 0.5f, Closed = shown >= 0.999f, ColorOverride = f.Color });
            scene.AddStroke(new StrokePrimitive { Path = _sigil, Role = PrimitiveRole.MainStroke, Reveal = shown, WidthHint = width, Brightness = full, Seed = _seed + 22, Agitation = Saturate(0.15f + 0.5f * last * beat + 0.4f * _toll.Hit), TipFlare = shown < 0.999f ? 1f : 0f, Closed = true, ColorOverride = f.Color });
        }

        // the seconds, daubed with a finger; the last one runs and fades as the next is drawn
        float since = f.Age - _shownAt;
        if (_before >= 0 && since < 0.45f && f.Age > IgniteAt * 0.5f) Number(scene, _before, 4, c + new Vector2(0f, R * 0.22f * since), R, 1f, full * (1f - Smooth(since / 0.45f)) * 0.7f, last);
        if (_shown >= 0) Number(scene, _shown, 0, c, R * (1f + 0.10f * beat * last), Smooth(Saturate(since / 0.30f)), full * Smooth(Saturate(f.Age / 0.6f)), last);
        else scene.AddParticle(new ParticlePrimitive { Position = c, AgeRatio = 0.5f, Size = R * 0.46f, Brightness = Min(1f, full * drawn * (0.75f + 0.25f * _toll.Hit)), Seed = _seed + 77, Role = PrimitiveRole.Rune, ColorOverride = f.Color, Variant = 1 });
    }

    void Number(EffectScene scene, int value, int slot, Vector2 c, float R, float reveal, float alpha, float last)
    {
        int count = value >= 10 ? 2 : 1;
        float half = R * (count == 2 ? 0.42f : 0.52f), step = half * 1.28f;
        for (int d = 0; d < count; d++)
        {
            int digit = count == 2 && d == 0 ? value / 10 : value % 10;
            Vector2 at = c + new Vector2(count == 2 ? (d - 0.5f) * step : 0f, 0f);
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

    /// 0..9 as finger strokes, 1 tall either way from the middle.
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
