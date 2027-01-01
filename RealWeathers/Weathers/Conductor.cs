namespace RealWeathers.Weathers;

/// Carries the sky from one Atmosphere to the next and moves what is in it: wind that sways and gusts, rain that comes in spells, ground that wets and dries.
/// Step once a frame, then Data is what Weather.hlsl reads (cbuffer Frame, in the same order).
public sealed class Conductor
{
    public const int Vectors = 32;
    /// How long one weather takes to turn into another.
    public const float TurnSeconds = 25f;

    public readonly Vector4[] Data = new Vector4[Vectors];
    public readonly ShelterMap Shelter = new();
    public readonly StormClock Storm = new();

    Atmosphere _from = Atmosphere.Calm, _to = Atmosphere.Calm;
    float _turned = 1f, _turnSeconds = TurnSeconds, _angle = 0.7f, _toAngle = 0.7f, _wet, _cover, _open = 1f, _floor = float.NaN;
    float _rainFell, _snowFell, _hailFell, _time;
    Vector2 _carried;

    /// What the sky is now, before spells and gusts.
    public Atmosphere Now { get; private set; } = Atmosphere.Calm;
    public Vector2 Wind { get; private set; }
    /// Whether anything would show. Wet ground and lying snow outlast the weather that brought them.
    public bool Visible => Now.Visible || _wet > 0.01f || _cover > 0.01f || Storm.Flash > 0.0005f;
    /// Whether anything asks which places are under a roof.
    public bool NeedsShelter => Visible;

    /// Turn into another state over some seconds; 0 is at once, as after a loading screen: then the ground already looks as if it had lasted a while.
    public void Turn(Atmosphere to, int seed, float seconds = TurnSeconds)
    {
        _from = Now; _to = to; _turned = 0f; _turnSeconds = Max(seconds, 0.001f);
        _toAngle = Forecast.Unit(seed, 11, 0) * Tau;
        if (seconds > 0f) return;
        Now = _from = to; _turned = 1f; _angle = _toAngle; _wet = to.Wet; _cover = to.Cover;
    }

    /// Smooth noise in time, 0..1 round about a half.
    static float Wander(float t, int salt)
    {
        int i = (int)Floor(t); float f = t - i; f = f * f * (3f - 2f * f);
        return Forecast.Unit(i, salt, 1) * (1f - f) + Forecast.Unit(i + 1, salt, 1) * f;
    }
    static float Smooth(float a, float b, float x) { x = Math.Clamp((x - a) / (b - a), 0f, 1f); return x * x * (3f - 2f * x); }
    static float Toward(float v, float to, float step) => Abs(to - v) <= step ? to : v + Sign(to - v) * step;

    /// strength: 0..1, how much of it all to show. glass: the player's setting for drops on the lens.
    public void Step(WorldView w, float dt, float strength, float glass)
    {
        dt = Math.Clamp(dt, 0f, 0.25f);
        _time += dt;
        if (_turned < 1f) { _turned = Min(1f, _turned + dt / _turnSeconds); Now = Atmosphere.Lerp(_from, _to, Smooth(0f, 1f, _turned)); }
        // the wind turns the short way round
        float turn = IEEERemainder(_toAngle - _angle, Tau); _angle += turn * Min(1f, dt * 0.12f);

        var a = Atmosphere.Lerp(Atmosphere.Calm, Now, strength);

        // spells: a slow swell with a quicker one in it. Gusts are quicker still, and lean on the spell
        float spell = 1f - a.Spells * (1f - Smooth(0.28f, 0.66f, 0.7f * Wander(_time / 23f, 1) + 0.3f * Wander(_time / 7f, 2)));
        float gust = 0.65f * Wander(_time / 3.7f, 3) + 0.35f * Wander(_time / 1.3f, 4);
        float speed = a.Wind * (1f + a.Gust * (1.5f * (gust - 0.5f) + 0.25f * (spell - 0.5f)));
        float way = _angle + 0.35f * (Wander(_time / 11f, 5) - 0.5f) + 0.5f * (Wander(_time / 41f, 6) - 0.5f);
        Wind = new Vector2(Cos(way), Sin(way)) * Max(speed, 0f);

        // what has fallen and drifted so far is the sum of how it moved, so that a drop always goes the way it is drawn
        _carried += Wind * dt; _rainFell += a.RainFall * dt; _snowFell += a.SnowFall * dt; _hailFell += 15f * dt;
        if (Now.Rain + Now.Snow + Now.Hail + Now.Dust + Now.Leaves + Now.Pollen + Now.Fireflies < 0.001f) { _carried = default; _rainFell = _snowFell = _hailFell = 0f; }

        // the ground follows slowly: a minute to get wet, minutes to dry; snow takes longer to lie than to melt under rain
        _wet = Toward(_wet, Now.Wet, dt / (Now.Wet > _wet ? 50f : 150f));
        _cover = Toward(_cover, Now.Cover, dt / (Now.Cover > _cover ? 260f : 120f));
        _open += (Shelter.Open(w.Eye) - _open) * Min(1f, dt * 2f);
        Storm.Step(a.Strikes, a.Near, w.Forward, dt);

        float thick = 1f - 0.55f * a.Spells * (1f - spell);
        var m = w.ViewProj; var i = w.InvViewProj; var d = Data;
        // 0 screen, 1 misc and 11 depth are the renderer's
        d[1] = new(_time, 0f, dt, 0f);
        d[2] = new(m.M11, m.M12, m.M13, m.M14); d[3] = new(m.M21, m.M22, m.M23, m.M24); d[4] = new(m.M31, m.M32, m.M33, m.M34); d[5] = new(m.M41, m.M42, m.M43, m.M44);
        d[6] = new(i.M11, i.M12, i.M13, i.M14); d[7] = new(i.M21, i.M22, i.M23, i.M24); d[8] = new(i.M31, i.M32, i.M33, i.M34); d[9] = new(i.M41, i.M42, i.M43, i.M44);
        d[10] = new(w.Eye, 1f);
        d[12] = new(w.Root, w.Tall);
        d[13] = new(w.Right, w.ProjY); d[14] = new(w.Up, 0f); d[15] = new(w.Forward, 0f);
        d[16] = new(w.ToSun, w.Day);
        d[17] = new(a.Rain * spell, a.RainSize, a.RainFall, a.Sheets * (0.4f + 0.6f * spell));
        d[18] = new(_carried, _rainFell, _snowFell);
        d[19] = new(Wind, Math.Clamp(gust * a.Gust + 0.3f * spell, 0f, 1f), speed);
        d[20] = new(a.Snow * spell, a.SnowSize, a.SnowFall, _cover * strength);
        d[21] = new(a.Hail * spell, _hailFell, a.Dust * spell, a.Leaves * (0.35f + 0.65f * spell));
        d[22] = new(a.Haze * thick, a.HazeFrom, a.HazeLow, a.HazePatch);
        d[23] = new(a.HazeR, a.HazeG, a.HazeB, 0f);
        d[24] = new(a.Cloud, a.CloudDark, 0f, 0f);
        d[25] = new(a.Dim * thick, a.Drain, a.Warm, strength);
        d[26] = new(Storm.From, Storm.Flash * strength, Storm.Bolt);
        d[27] = new(_wet * strength, _open, a.Glass * glass * spell * Smooth(0.5f, 1f, _open), a.Rainbow * w.Day);
        d[28] = new(a.Shimmer * w.Day, a.Shafts * w.Day, a.Pollen * Min(1f, w.Day * 2f), a.Fireflies * (1f - Min(1f, w.Day * 6f)));
        // where the mist lies: on the ground, which does not jump when the character does. It follows them up a stair without a step, and at once when they are somewhere else
        float stands = w.Tall > 0f ? w.Root.Y : w.Eye.Y - 1.6f, floor = w.Floor ?? (float.IsNaN(_floor) || Abs(stands - _floor) > 15f ? stands : _floor);
        _floor = float.IsNaN(_floor) || Abs(floor - _floor) > 15f ? floor : _floor + (floor - _floor) * (1f - Exp(-dt / 0.5f));
        // the haze of a storm reaches up to whoever flies in it
        d[29] = new(_floor, ShelterMap.Side, Max(_floor, stands - 12f), 0f);
    }
}
