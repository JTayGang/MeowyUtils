using System.Runtime.InteropServices;
namespace RealWeathers.Weathers;

/// Carries the sky from one Atmosphere to the next and moves what is in it: wind that sways and gusts, rain that comes in spells, ground that wets and dries.
/// Step once a frame, then Data is what Weather.hlsl reads (cbuffer Frame, in the same order).
public sealed class Conductor
{
    public const int Vectors = 41 + WorldView.MostOthers + ShelterMap.Wide * ShelterMap.Wide / 4;
    /// How long one weather takes to turn into another.
    public const float TurnSeconds = 25f;

    public readonly Vector4[] Data = new Vector4[Vectors];
    public readonly ShelterMap Shelter = new();
    public readonly StormClock Storm = new();

    Atmosphere _from = Atmosphere.Calm, _to = Atmosphere.Calm;
    float _turned = 1f, _turnSeconds = TurnSeconds, _angle = 0.7f, _toAngle = 0.7f, _wet, _cover, _open = 1f, _floor = float.NaN;
    float _rainFell, _snowFell, _hailFell, _time, _life;
    Vector2 _carried, _whirl;
    float _whirlAge = 99f, _whirlLasts = 1f, _whirlWide = 1f;
    int _seed, _born;
    int _wander;
    float _sunlight = 1f;
    // Sand running along the ground is drawn along the way of the wind. Should that way turn, all the yalms it has run would swing round with it, and it would race. So it runs in two lanes that keep their way
    // for life, one fading in while the other fades out, and each new one takes the way the wind blows by then
    const float LaneLife = 7f;
    readonly Vector2[] _lane = [Vector2.UnitX, Vector2.UnitX]; readonly float[] _run = new float[2], _laneAge = [LaneLife, LaneLife * 1.5f];
    float _dripped;         // a clock for drips off the eaves, quicker in hard rain
    int _lanes;

    /// What the sky is now, before spells and gusts.
    public Atmosphere Now { get; private set; } = Atmosphere.Calm;
    public Vector2 Wind { get; private set; }
    /// What there is to hear of it.
    public Soundscape Sound { get; private set; } = new();
    /// How many of the game's own shooting stars fall now, 1 for a shower: see StarFall.
    public float Stars { get; private set; }
    /// Whether anything would show. Wet ground and lying snow outlast the weather that brought them.
    public bool Visible => Now.Visible || _wet > 0.01f || _cover > 0.01f || Storm.Flash > 0.0005f;
    /// Whether anything asks which places are under a roof.
    public bool NeedsShelter => Visible;

    /// How much of the light of sun or moon comes through the cloud, 1 all of it: a gap that passes before the sun lets it out.
    public float Sunlight => _sunlight;
    /// How bright the game's northern lights are to be, and how far night has come.
    public float Lights { get; private set; }
    public float Dark { get; private set; }
    /// Whether the game's own sun is dimmed by Sunlight. If it is, there are no patches of shade on the ground while the sun is hidden.
    public bool DimsSun { get; set; }

    /// Turn into another state over some seconds; 0 is at once, as after a loading screen: then the ground already looks as if it had lasted a while.
    public void Turn(Atmosphere to, int seed, float seconds = TurnSeconds)
    {
        _from = Now; _to = to; _turned = 0f; _turnSeconds = Max(seconds, 0.001f);
        _toAngle = Forecast.Unit(seed, 11, 0) * Tau; _seed = seed;
        if (seconds > 0f) return;
        _sunlight = -1f;
        Now = _from = to; _turned = 1f; _angle = _toAngle; _wet = to.Wet; _cover = to.Cover;
        Storm.Begin(seed);
        _wander = (seed & 0xFFFFF) * 16;      // another arrival, other gusts; never while it blows, or the wind would jump
    }

    /// Smooth noise in time, 0..1 round about a half.
    float Wander(float t, int salt)
    {
        salt += _wander; int i = (int)Floor(t); float f = t - i; f = f * f * (3f - 2f * f);
        return Forecast.Unit(i, salt, 1) * (1f - f) + Forecast.Unit(i + 1, salt, 1) * f;
    }
    static float Smooth(float a, float b, float x) { x = Math.Clamp((x - a) / (b - a), 0f, 1f); return x * x * (3f - 2f * x); }
    static float Toward(float v, float to, float step) => Abs(to - v) <= step ? to : v + Sign(to - v) * step;

    /// How much of the painted cloud stands before the sun: Cloud() of the shader, asked at the sun and close round it.
    float Hidden(Atmosphere a, Vector3 sun)
    {
        if (a.Cloud < 0.004f) return 0f;
        float foot = Smooth(0.22f, 0f, sun.Y), cover = Math.Clamp(a.Cloud, 0f, 1f), edge = 0.78f - 0.68f * cover, body = 0f;
        if (Noise.Made.Value is { IsCompletedSuccessfully: true } made)
        {
            for (int k = 0; k < 5; k++)
            {
                var rd = sun + (k == 0 ? default : new Vector3(k < 3 ? 0.03f * (2 * k - 3) : 0f, 0f, k < 3 ? 0f : 0.03f * (2 * k - 7)));
                var q = new Vector2(rd.X, rd.Z) / (Max(rd.Y, 0f) + 0.17f) * 0.060f + _carried * 0.00055f + new Vector2(0.0011f, 0.0007f) * _time;
                Vector2 N(Vector2 uv) => Noise.At(made.Result, uv);
                var bend = (N(q * 0.55f) - new Vector2(0.5f)) * 0.16f; float n = N(q + bend).X * 0.58f + N(q * 2.3f + bend * 1.7f + new Vector2(0.37f)).Y * 0.27f + N(q * 5.9f - bend + new Vector2(0.71f)).X * 0.15f;
                body += Smooth(edge, edge + 0.15f, n) / 5f;
            }
        }
        else body = cover;
        return (body + (Min(cover * 1.15f, 1f) - body) * foot) * Smooth(0f, 0.25f, cover);
    }

    /// strength: 0..1, how much of it all to show. glass: the player's setting for drops on the lens.
    public void Step(WorldView w, float dt, float strength, float glass)
    {
        dt = Math.Clamp(dt, 0f, 0.25f);
        _time += dt; _life += dt;
        if (_turned < 1f) { _turned = Min(1f, _turned + dt / _turnSeconds); Now = Atmosphere.Lerp(_from, _to, Smooth(0f, 1f, _turned)); }
        // once all is over the clock starts afresh, before it is too large a number to tell one frame from the next
        if (!Visible) { _time = 0f; _carried = default; _rainFell = _snowFell = _hailFell = _dripped = 0f; }
        // the wind turns the short way round
        float turn = IEEERemainder(_toAngle - _angle, Tau); _angle += turn * Min(1f, dt * 0.12f);

        var a = Atmosphere.Lerp(Atmosphere.Calm, Now, strength);

        // the weather has moods of some minutes: it gathers and it slackens
        float mood = 0.80f + 0.32f * Wander(_life / 83f, 7), breath = 0.84f + 0.32f * Wander(_life / 131f, 8);
        a.Rain = Min(a.Rain * mood, 1f); a.Snow = Min(a.Snow * mood, 1f); a.Hail = Min(a.Hail * mood, 1f); a.Wind *= breath; a.Haze *= 0.5f + 0.5f * (mood + breath) * 0.5f;
        // spells: a slow swell with a quicker one in it. Gusts are quicker still, and lean on the spell
        float spell = 1f - a.Spells * (1f - Smooth(0.28f, 0.66f, 0.7f * Wander(_time / 23f, 1) + 0.3f * Wander(_time / 7f, 2)));
        float gust = 0.65f * Wander(_time / 3.7f, 3) + 0.35f * Wander(_time / 1.3f, 4);
        float speed = a.Wind * (1f + a.Gust * (1.5f * (gust - 0.5f) + 0.25f * (spell - 0.5f)));
        float way = _angle + 0.35f * (Wander(_time / 11f, 5) - 0.5f) + 0.5f * (Wander(_time / 41f, 6) - 0.5f);
        Wind = new Vector2(Cos(way), Sin(way)) * Max(speed, 0f);

        // what has fallen and drifted so far is the sum of how it moved, so that a drop always goes the way it is drawn
        _carried += Wind * dt; _rainFell += a.RainFall * dt; _snowFell += a.SnowFall * dt; _hailFell += 15f * dt;
        _dripped += (0.45f + 0.75f * a.Rain * spell) * dt;
        for (int k = 0; k < 2; k++)
        {
            _laneAge[k] += dt;
            if (_laneAge[k] >= LaneLife) { _laneAge[k] %= LaneLife; _lane[k] = new(Cos(way), Sin(way)); _run[k] = 60f * Forecast.Unit(_seed, ++_lanes, 43); }
            _run[k] += Vector2.Dot(Wind, _lane[k]) * dt;
            float seen = Sin(PI * _laneAge[k] / LaneLife); Data[39 + k] = new(_lane[k], _run[k], seen * seen);
        }

        // the ground follows slowly: a minute to get wet, minutes to dry; snow takes longer to lie than to melt under rain
        _wet = Toward(_wet, Now.Wet, dt / (Now.Wet > _wet ? 50f : 150f));
        _cover = Toward(_cover, Now.Cover, dt / (Now.Cover > _cover ? 260f : 120f));
        _open += (Shelter.Open(w.Eye) - _open) * Min(1f, dt * 2f);
        float comes = (1f - Hidden(a, w.ToSun) * (0.5f + 0.3f * Min(1f, a.CloudDark * 2.5f))) * (1f - 0.4f * a.Grey);
        _sunlight = _sunlight < 0f ? comes : _sunlight + (comes - _sunlight) * (1f - Exp(-dt / 1.2f));
        Storm.Step(a.Strikes, a.Near, a.Crawl, w.Forward, w.Right, dt);
        Whirl(w, a.Whirl, dt);

        float thick = 1f - 0.55f * a.Spells * (1f - spell);
        var m = w.ViewProj; var i = w.InvViewProj; var d = Data;
        // 0 screen, 1 misc and 11 depth are the renderer's
        d[1] = new(_time, 0f, dt, w.Knee);
        d[2] = new(m.M11, m.M12, m.M13, m.M14); d[3] = new(m.M21, m.M22, m.M23, m.M24); d[4] = new(m.M31, m.M32, m.M33, m.M34); d[5] = new(m.M41, m.M42, m.M43, m.M44);
        d[6] = new(i.M11, i.M12, i.M13, i.M14); d[7] = new(i.M21, i.M22, i.M23, i.M24); d[8] = new(i.M31, i.M32, i.M33, i.M34); d[9] = new(i.M41, i.M42, i.M43, i.M44);
        d[10] = new(w.Eye, 1f);
        d[12] = new(w.Root, w.Tall); d[11].W = w.OtherCount;
        for (int k = 0; k < w.OtherCount; k++) d[41 + k] = w.Others[k];
        d[13] = new(w.Right, w.ProjY); d[14] = new(w.Up, 0f); d[15] = new(w.Forward, 0f);
        d[16] = new(w.ToSun, w.Day);
        d[17] = new(a.Rain * spell, a.RainSize, a.RainFall, a.Sheets * (0.4f + 0.6f * spell));
        d[18] = new(_carried, _rainFell, _snowFell);
        d[19] = new(Wind, Math.Clamp(gust * a.Gust + 0.3f * spell, 0f, 1f), speed);
        d[20] = new(a.Snow * spell, a.SnowSize, a.SnowFall, _cover * strength);
        d[21] = new(a.Hail * spell, _hailFell, a.Dust * spell, a.Leaves * (0.35f + 0.65f * spell));
        d[22] = new(a.Haze * thick, a.HazeFrom, a.HazeLow, a.HazePatch);
        d[23] = new(a.HazeR, a.HazeG, a.HazeB, 0f);
        d[24] = new(a.Cloud, a.CloudDark, a.Billow, Storm.InCloud ? 1f : 0f);
        d[25] = new(a.Dim * thick, a.Drain, a.Warm, strength);
        d[26] = new(Storm.From, Storm.Flash * strength, Storm.Bolt);
        d[27] = new(_wet * strength, _open, a.Glass * glass * spell * Smooth(0.5f, 1f, _open), a.Rainbow * w.Day);
        d[28] = new(a.Shimmer * w.Day, a.Shafts * w.Day, a.Pollen * Min(1f, w.Day * 2f), a.Fireflies * (1f - Min(1f, w.Day * 6f)));
        // where the mist lies: on the ground, which does not jump when the character does. It follows them up a stair without a step, and at once when they are somewhere else
        float stands = w.Tall > 0f ? w.Root.Y : w.Eye.Y - 1.6f, floor = w.Floor ?? (float.IsNaN(_floor) || Abs(stands - _floor) > 15f ? stands : _floor);
        _floor = float.IsNaN(_floor) || Abs(floor - _floor) > 15f ? floor : _floor + (floor - _floor) * (1f - Exp(-dt / 0.5f));
        // the haze of a storm reaches up to whoever flies in it
        // but what stands or lies elsewhere goes by the ground there
        Shelter.Settle(w.Eye, _floor, dt); Shelter.Lie.CopyTo(MemoryMarshal.Cast<Vector4, float>(d.AsSpan(41 + WorldView.MostOthers)));
        float foot = Shelter.Foot(_whirl.X, _whirl.Y); _foot = _whirlAge < 0.5f || float.IsNaN(_foot) ? foot : _foot + (foot - _foot) * (1f - Exp(-dt / 0.6f));
        d[29] = new(_floor, ShelterMap.Side, Max(_floor, stands - 12f), _foot);
        // stars and northern lights wait until the sky is dark, and that is well after the sun has set
        float night = Smooth(0.34f, 0.08f, w.Light);
        Stars = a.Meteors * night; Dark = night;
        Lights = a.Aurora * night;
        d[30] = new(0f, _dripped, a.Ring, a.Shade * Smooth(0.05f, 0.35f, w.Day) * (DimsSun ? _sunlight : 1f));
        float stand = Smooth(0f, 5f, _whirlAge) * Smooth(_whirlLasts, _whirlLasts - 6f, _whirlAge);
        d[31] = new(_whirl, stand * Min(1f, strength), _whirlWide); d[32] = new(a.Petals * (0.45f + 0.55f * spell), Forecast.Unit(_seed, 12, 0), 1f - _sunlight, w.Light);

        // the last point again and again: pieces of no length, which change nothing
        for (int k = 0; k < WorldView.MostTail; k++) d[33 + k] = w.TailPoints < 2 ? default : w.Tail[Math.Min(k, w.TailPoints - 1)];

        Sound = new()
        {
            Rain = d[17].X, Drop = a.RainSize, Hail = d[21].X, Snow = d[20].X, Wind = speed, Leaves = Max(d[21].W, a.Petals * 0.25f), Dust = d[21].Z, Wet = _wet * strength, Open = _open,
            Crickets = a.Fireflies * night, Cicadas = a.Shimmer * Smooth(0.15f, 0.6f, w.Day),
        };
    }

    /// A whirl of dust gets up somewhere ahead, wanders off with the wind in curves, and falls apart; after a while comes another.
    float _foot = float.NaN;     // of the whirl
    void Whirl(WorldView w, float much, float dt)
    {
        _whirlAge += dt;
        if (_whirlAge >= _whirlLasts)
        {
            if (much < 0.02f) { _whirlAge = _whirlLasts = 99f; return; }
            if (_whirlAge < _whirlLasts + 4f + 26f * (1f - much) && _born > 0) return;
            _born++;
            float U(int n) => Forecast.Unit(_seed + _born * 7919L, n, 41);
            float a = Atan2(w.Forward.Z, w.Forward.X) + (U(1) - 0.5f) * 1.5f;
            _whirl = new Vector2(w.Eye.X, w.Eye.Z) + new Vector2(Cos(a), Sin(a)) * (20f + 26f * U(2)) - Wind * 5f;
            _whirlAge = 0f; _whirlLasts = 20f + 18f * U(3); _whirlWide = 0.55f + 0.75f * U(4);
        }
        // one that has lost its weather goes at once into falling apart
        if (much < 0.02f) _whirlLasts = Min(_whirlLasts, Max(_whirlAge + 6f, 6f));
        float bend = (Wander(_life / 4.3f, 9) - 0.5f) * 2.6f; var along = Wind * 0.42f;
        _whirl += new Vector2(along.X * Cos(bend) - along.Y * Sin(bend), along.X * Sin(bend) + along.Y * Cos(bend)) * dt;
    }
}
