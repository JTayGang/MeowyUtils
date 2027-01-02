using System.Collections.Concurrent;

namespace RealWeathers.Sound;

/// How loud each part is 0..1.
public readonly record struct Mix(float Rain, float Wind, float Thunder, float Life);

/// Weather as sound, from arithmetic alone: no recordings. Noise shaped by filters for what is made of too many things to count, single short voices for what can be told apart.
/// Render on one thread; Set, Strike and Mix may come from another.
public sealed class Synth
{
    public const int Rate = 44100;
    const int Block = 64, Most = 96;

    // ---- parts ----

    struct Dice(uint seed)
    {
        uint _s = seed;
        public uint Next() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
        public float Unit() => (Next() >> 8) * (1f / 16777216f);
        public float White() => (int)Next() * (1f / 2147483648f);
    }

    /// Noise whose power falls by 3 dB an octave, as that of rain and wind roughly does (Kellet).
    struct Pink
    {
        float _a, _b, _c;
        public float Of(float w) { _a = 0.99765f * _a + w * 0.0990460f; _b = 0.96300f * _b + w * 0.2965164f; _c = 0.57000f * _c + w * 1.0526913f; return (_a + _b + _c + w * 0.1848f) * 0.25f; }
    }

    /// A state variable filter that stays steady however it is moved (Simper).
    struct Filter
    {
        float _s1, _s2, _a1, _a2, _a3, _k;
        public float Low, Band, High;
        public void Tune(float hz, float q) { float g = Tan(PI * Math.Clamp(hz, 15f, Rate * 0.45f) / Rate); _k = 1f / q; _a1 = 1f / (1f + g * (g + _k)); _a2 = g * _a1; _a3 = g * _a2; }
        public void Put(float x)
        {
            float v3 = x - _s2, v1 = _a1 * _s1 + _a2 * v3, v2 = _s2 + _a2 * _s1 + _a3 * v3;
            _s1 = 2f * v1 - _s1; _s2 = 2f * v2 - _s2;
            Low = v2; Band = v1 * _k; High = x - _k * v1 - v2;         // Band: 1 at its middle whatever the q
        }
    }

    /// A value that wanders smoothly between -1 and 1.
    struct Drift
    {
        float _from, _to, _t;
        public float Step(ref Dice d, float perSecond)
        {
            _t += perSecond * Block / Rate;
            if (_t >= 1f) { _t -= Floor(_t); _from = _to; _to = d.White(); }
            return _from + (_to - _from) * _t * _t * (3f - 2f * _t);
        }
    }

    /// A drop, a hailstone: a short ringing that dies away. Tone 1: a pure note (a bubble), 0: a tick of noise.
    struct Voice { public float Phase, Step, Rise, Amp, Fade, Tone, Left, Right; }

    /// A leaf that comes down: it scrapes and ticks a few times and lies still.
    struct Leaf { public int Left; public float Next, Loud, Hz, Pan; }

    struct Cricket { public float Hz, Pan, Gap, Pulse, Loud, T, Phase; public int Pulses; }

    struct Side { public Pink Pink, Hush; public Filter RainLow, RainHigh, Deep, Body, Whistle, Howl, Grit, Cicada; public Filter Roof; public Drift Shimmer, Turb, TurbFast, Meander; public float Grain; }

    sealed class Clap(float[] left, float[] right, long at) { public readonly float[] Left = left, Right = right; public long At = at; }

    // ---- state ----

    Dice _dice = new(0x9E3779B9);
    readonly Side[] _side = [new(), new()];
    readonly Voice[] _voices = new Voice[Most]; int _voicesOn;
    readonly Leaf[] _leaves = new Leaf[32]; Drift _stir;
    readonly Cricket[] _crickets = new Cricket[6];
    readonly List<Clap> _claps = new();
    readonly ConcurrentQueue<Clap> _coming = new();
    Drift _cicadaSwell, _cicadaSwell2; float _cicadaBeat;
    Soundscape _now = new() { Open = 1f }; Mix _mix = new(1f, 1f, 1f, 1f);
    readonly Lock _lock = new(); Soundscape _want = new() { Open = 1f }; Mix _wantMix = new(1f, 1f, 1f, 1f); bool _hush;
    readonly float[] _rest = new float[2];
    long _clock; int _pending; float _thunderGain = 1f;

    public Synth()
    {
        for (int i = 0; i < _crickets.Length; i++)
            _crickets[i] = new() { Hz = 3900f + 1400f * _dice.Unit(), Pan = 1.8f * (i + _dice.Unit()) / _crickets.Length - 0.9f, Gap = 0.45f + 0.7f * _dice.Unit(), Pulse = 0.026f + 0.016f * _dice.Unit(), Loud = 0.25f + 0.75f * _dice.Unit(), Pulses = 3 + (int)(_dice.Unit() * 2.99f), T = _dice.Unit() };
    }

    public void Set(in Soundscape s, in Mix mix) { lock (_lock) { _want = s; _wantMix = mix; _hush = false; } }
    /// Nothing is to be heard any more; what sounds dies away.
    public void Hush() { lock (_lock) { _want = new() { Open = _want.Open }; _hush = true; } }
    /// Thunder for a stroke: it is worked out aside, and arrives when sound would have crossed the distance.
    public void Hear(Strike s)
    {
        if (Interlocked.Increment(ref _pending) > 4) { Interlocked.Decrement(ref _pending); return; }
        long seen = Interlocked.Read(ref _clock);
        Task.Run(() => { try { Add(s, seen); } catch (Exception) { Interlocked.Decrement(ref _pending); } });
    }
    /// The same at once, for the tests.
    public void HearNow(Strike s) { Interlocked.Increment(ref _pending); Add(s, Interlocked.Read(ref _clock)); }
    void Add(Strike s, long seen) { var (l, r) = Thunder.Make(s); _coming.Enqueue(new(l, r, seen + (long)(s.Distance / Thunder.Speed * Rate))); }

    /// Whether anything still sounds or is on its way.
    public bool Idle { get { Soundscape w; lock (_lock) w = _want; return Quiet(w) && Quiet(_now) && _voicesOn == 0 && Volatile.Read(ref _pending) == 0; } }
    static bool Quiet(in Soundscape s) => s.Rain + s.Hail + s.Snow + s.Leaves + s.Dust + s.Crickets + s.Cicadas + Max(s.Wind - 1f, 0f) + s.Wet < 0.002f;

    static float Curve(float a, float b, float x) { x = Math.Clamp((x - a) / (b - a), 0f, 1f); return x * x * (3f - 2f * x); }

    /// Fills left, right, left, right ...; the length a multiple of 128.
    public void Render(Span<float> o)
    {
        for (int i = 0; i + Block * 2 <= o.Length; i += Block * 2) RenderBlock(o.Slice(i, Block * 2));
    }

    void RenderBlock(Span<float> o)
    {
        Soundscape w; Mix m; bool hush; lock (_lock) { w = _want; m = _wantMix; hush = _hush; }
        const float dt = Block / (float)Rate; float k = 1f - Exp(-dt / (hush ? 0.18f : 0.30f));
        static void To(ref float v, float t, float k) { v += (t - v) * k; if (Abs(t - v) < 1e-5f) v = t; }
        To(ref _now.Rain, w.Rain, k); To(ref _now.Drop, w.Drop, k); To(ref _now.Hail, w.Hail, k); To(ref _now.Snow, w.Snow, k); To(ref _now.Wind, w.Wind, k); To(ref _now.Leaves, w.Leaves, k);
        To(ref _now.Dust, w.Dust, k); To(ref _now.Wet, w.Wet, k); To(ref _now.Open, w.Open, k); To(ref _now.Crickets, w.Crickets, k); To(ref _now.Cicadas, w.Cicadas, k); To(ref _thunderGain, hush ? 0f : 1f, k);
        _mix = new(_mix.Rain + (m.Rain - _mix.Rain) * k, _mix.Wind + (m.Wind - _mix.Wind) * k, _mix.Thunder + (m.Thunder - _mix.Thunder) * k, _mix.Life + (m.Life - _mix.Life) * k);
        var s = _now;
        float under = 1f - s.Open, rain = Math.Clamp(s.Rain, 0f, 1f), wind = Max(s.Wind, 0f);

        Drops(s, rain, under, dt);
        Litter(s.Leaves * _mix.Wind, wind, under, dt);

        Span<float> cicada = stackalloc float[Block]; cicada.Clear();
        float hot = s.Cicadas * _mix.Life;
        if (hot > 0.001f)
        {
            float a = Curve(-0.5f, 0.7f, _cicadaSwell.Step(ref _dice, 0.13f)), b = Curve(-0.2f, 0.8f, _cicadaSwell2.Step(ref _dice, 0.09f));
            for (int i = 0; i < Block; i++) { _cicadaBeat += 118f / Rate; _cicadaBeat -= Floor(_cicadaBeat); float beat = 1f - _cicadaBeat; cicada[i] = hot * (0.25f + 0.75f * a + 0.4f * b) * beat * beat; }
        }

        for (int side = 0; side < 2; side++)
        {
            ref var c = ref _side[side];
            // ---- a bed of countless drops: heavier rain is fuller below and reaches higher
            float flutter = 1f + 0.16f * c.Shimmer.Step(ref _dice, 1.7f);
            float bed = rain <= 0f ? 0f : Pow(rain, 1.25f) * (0.55f + 0.45f * Min(s.Drop, 1.5f)) * 0.34f * flutter * _mix.Rain * (1f - 0.45f * under);
            c.RainLow.Tune((2600f + 6400f * rain) * (1f - 0.88f * under), 0.6f); c.RainHigh.Tune(Math.Clamp(520f - 330f * rain * s.Drop, 110f, 520f), 0.7f);
            float drum = rain * under * 0.34f * s.Drop * _mix.Rain; c.Roof.Tune(310f + 60f * side, 0.9f);
            // ---- wind: breath, body and, when it blows hard, a whistle round corners and a howl
            float turb = c.Turb.Step(ref _dice, 2.6f), quick = c.TurbFast.Step(ref _dice, 9f), bend = c.Meander.Step(ref _dice, 0.45f);
            float v = wind * (1f + 0.16f * turb + 0.07f * quick), breath = v <= 0.9f ? 0f : Pow((v - 0.9f) / 11f, 1.45f) * 0.8f * _mix.Wind * (1f - 0.55f * under);
            c.Deep.Tune(95f + 7f * v, 0.7f); c.Body.Tune((190f + 34f * v + 70f * bend) * (1f - 0.3f * under), 0.9f); c.Whistle.Tune(520f + 48f * v + 190f * bend, 5f); c.Howl.Tune(310f + 26f * v + 95f * bend + 20f * side, 16f);
            float whistle = Curve(4.5f, 13f, v) * 0.55f, howl = Curve(7f, 15f, v) * 1.5f * (0.5f + 0.5f * turb);
            // ---- sand hisses; snow is next to silent
            float grit = s.Dust * Curve(2.5f, 11f, v) * (0.75f + 0.35f * turb) * 0.13f * _mix.Wind * (1f - 0.8f * under), hush_ = s.Snow * 0.080f * _mix.Wind * (1f - 0.5f * under);
            c.Grit.Tune(5200f + 900f * bend, 0.6f); c.Cicada.Tune(5300f + 350f * side, 7f);
            bool rains = bed + drum > 1e-5f, blows = breath > 1e-5f, grinds = grit > 1e-6f;
            for (int i = 0; i < Block; i++)
            {
                float white = _dice.White(), sum = 0f;
                if (rains)
                {
                    c.RainLow.Put(c.Pink.Of(white)); c.RainHigh.Put(c.RainLow.Low); sum += c.RainHigh.High * bed;
                    if (drum > 1e-5f) { c.Roof.Put(_dice.White()); sum += c.Roof.Band * drum * 0.5f; }
                }
                if (blows)
                {
                    float p = c.Hush.Of(_dice.White());
                    c.Deep.Put(p); c.Body.Put(p); c.Whistle.Put(p); c.Howl.Put(p);
                    sum += (c.Deep.Band * 0.42f + c.Body.Band * 1.35f + c.Whistle.Band * whistle + c.Howl.Band * howl) * breath;
                }
                if (grinds)
                {
                    // dry things touch one another in little bursts
                    float g = Abs(_dice.White()); c.Grain += (g * g * g - c.Grain) * 0.02f; float n = _dice.White() * (0.25f + 3f * c.Grain);
                    c.Grit.Put(n); sum += c.Grit.Band * grit;
                }
                if (hush_ > 1e-5f) { c.Cicada.Low += (white - c.Cicada.Low) * 0.06f; sum += c.Cicada.Low * hush_; }
                if (cicada[i] > 1e-6f) { c.Cicada.Put(_dice.White()); sum += c.Cicada.Band * cicada[i] * 0.20f; }
                o[i * 2 + side] = sum;
            }
        }

        Ring(o);
        Chirp(o, s.Crickets * _mix.Life * (1f - 0.6f * under) * Curve(6f, 2f, wind), dt);
        Roll(o, under);
        for (int i = 0; i < o.Length; i++)
        {
            // nothing below hearing: it would only push the speaker about
            ref float rest = ref _rest[i & 1]; rest += (o[i] - rest) * (Tau * 32f / Rate); if (Abs(rest) < 1e-12f) rest = 0f;
            o[i] = Soft(o[i] - rest);
        }
        Interlocked.Add(ref _clock, Block);
    }

    /// Never past 0.9 however much comes together, and nothing below half of it is touched.
    static float Soft(float x) { float a = Abs(x); return a <= 0.45f ? x : Sign(x) * (0.45f + 0.45f * Tanh((a - 0.45f) / 0.45f)); }

    // ---- what can be told apart ----

    void Drops(in Soundscape s, float rain, float under, float dt)
    {
        int Came(float perSecond) { float n = perSecond * dt; int i = (int)n; return i + (_dice.Unit() < n - i ? 1 : 0); }
        float r = _mix.Rain;
        if (r < 0.001f) return;
        // ticks on stone and leaf: many faint, few loud
        for (int n = Came(rain * 420f * (1f - 0.95f * under)); n > 0; n--) { float u = _dice.Unit(), loud = u * u * u * u; Drop(1500f + 4200f * _dice.Unit() * (1.2f - 0.5f * loud), 0.0022f + 0.004f * loud, (0.012f + 0.15f * loud) * s.Drop * r, 0.15f, 0f, 1f); }
        // a drop in a puddle shuts a bubble in, and that rings: small ones high, its note rising as it nears the surface (Minnaert)
        for (int n = Came(rain * s.Wet * 26f * (1f - 0.85f * under)); n > 0; n--) { float u = _dice.Unit(); Drop(1100f + 2900f * (1f - u * u), 0.008f + 0.016f * u, (0.008f + 0.035f * u * u) * s.Drop * r, 1f, 0.55f, 0.9f); }
        // on a roof overhead
        for (int n = Came(rain * under * 150f); n > 0; n--) { float u = _dice.Unit(), loud = u * u * u; Drop(260f + 900f * _dice.Unit(), 0.007f + 0.016f * _dice.Unit(), (0.012f + 0.12f * loud) * s.Drop * r, 0.8f, 0f, 0.7f); }
        // after the rain it drips
        for (int n = Came(Curve(0.25f, 0.9f, s.Wet) * (1f - Curve(0.05f, 0.5f, rain)) * 2.2f); n > 0; n--) { float u = _dice.Unit(); Drop(800f + 1500f * u, 0.030f, (0.010f + 0.035f * _dice.Unit()) * r, 1f, 0.8f, 1f); }
        // ice: hard and dry
        for (int n = Came(s.Hail * 190f); n > 0; n--) { float u = _dice.Unit(), loud = u * u * u; Drop((under > 0.5f ? 500f : 2100f) + 3600f * _dice.Unit(), 0.0025f + 0.007f * _dice.Unit(), (0.014f + 0.20f * loud) * r, 0.55f, 0f, 1f); }
    }

    /// Many leaves, each so faint that it is hardly there: a crackle of dry little ticks with silence between them, and a soft pat as it lies down. More of them as the gust lets go.
    void Litter(float leaves, float wind, float under, float dt)
    {
        float stir = Curve(-0.7f, 0.8f, _stir.Step(ref _dice, 0.5f));
        float come = leaves < 0.002f ? 0f : leaves * Curve(0.8f, 7f, wind) * (0.3f + 0.7f * stir) * 65f * (1f - 0.8f * under) * dt;
        bool one = _dice.Unit() < come;
        for (int i = 0; i < _leaves.Length; i++)
        {
            ref var l = ref _leaves[i];
            if (l.Left == 0)
            {
                if (!one) continue;
                float u = _dice.Unit(); one = false;
                l = new() { Left = 2 + (int)(6f * _dice.Unit()), Loud = (0.024f + 0.125f * u * u * u) * Min(1f, 0.5f + leaves), Hz = 1900f + 2900f * _dice.Unit(), Pan = _dice.White() * 0.95f };
            }
            if ((l.Next -= dt) > 0f) continue;
            float r = _dice.Unit();
            if (--l.Left == 0) Drop(330f + 260f * r, 0.0055f, l.Loud * 0.9f, 0.92f, 0f, 0.05f, l.Pan);
            else Drop(l.Hz * (0.7f + 0.7f * r), 0.0006f + 0.0014f * _dice.Unit(), l.Loud * (0.35f + 0.65f * _dice.Unit()), 0.6f, 0f, 0.08f, l.Pan);
            l.Next = 0.005f + 0.045f * r * r;
        }
    }

    void Drop(float hz, float fade, float amp, float tone, float rise, float wide, float middle = 0f)
    {
        if (_voicesOn == Most) return;
        float pan = (Math.Clamp(middle + _dice.White() * wide, -1f, 1f) + 1f) * (PI / 4f);
        _voices[_voicesOn++] = new() { Step = Tau * hz / Rate, Rise = 1f + rise / (fade * 6f * Rate), Amp = amp, Fade = Exp(-1f / (fade * Rate)), Tone = tone, Left = Cos(pan), Right = Sin(pan) };
    }

    void Ring(Span<float> o)
    {
        for (int n = _voicesOn - 1; n >= 0; n--)
        {
            ref var v = ref _voices[n];
            for (int i = 0; i < Block; i++)
            {
                float x = (Sin(v.Phase) * v.Tone + _dice.White() * (1f - v.Tone)) * v.Amp;
                v.Phase += v.Step; if (v.Phase > Tau) v.Phase -= Tau;
                v.Step *= v.Rise; v.Amp *= v.Fade;
                o[i * 2] += x * v.Left; o[i * 2 + 1] += x * v.Right;
            }
            if (v.Amp < 4e-5f) _voices[n] = _voices[--_voicesOn];
        }
    }

    // ---- crickets: a few, each with a note, a pace and a place of its own ----

    void Chirp(Span<float> o, float loud, float dt)
    {
        if (loud < 0.001f) return;
        for (int n = 0; n < _crickets.Length; n++)
        {
            ref var c = ref _crickets[n]; float pan = (c.Pan + 1f) * (PI / 4f), l = Cos(pan), r = Sin(pan), song = c.Pulses * c.Pulse;
            for (int i = 0; i < Block; i++)
            {
                c.T += 1f / Rate;
                if (c.T >= song + c.Gap) { c.T = 0f; c.Gap = Math.Clamp(c.Gap * (0.9f + 0.2f * _dice.Unit()), 0.35f, 1.3f); if (_dice.Unit() < 0.06f) c.T = -1f - 4f * _dice.Unit(); }
                if (c.T < 0f || c.T >= song) continue;
                float u = c.T / c.Pulse; u -= Floor(u); if (u > 0.62f) continue;
                float e = Sin(PI * u / 0.62f); c.Phase += Tau * c.Hz * (1f - 0.02f * u) / Rate; if (c.Phase > Tau) c.Phase -= Tau;
                float x = Sin(c.Phase) * e * e * c.Loud * loud * 0.060f; o[i * 2] += x * l; o[i * 2 + 1] += x * r;
            }
        }
    }

    // ---- thunder that was worked out before it arrived ----

    void Roll(Span<float> o, float under)
    {
        while (_coming.TryDequeue(out var c)) _claps.Add(c);
        float gain = _mix.Thunder * _thunderGain * (1f - 0.35f * under);
        for (int n = _claps.Count - 1; n >= 0; n--)
        {
            var c = _claps[n]; long at = _clock - c.At;
            if (at >= c.Left.Length || _thunderGain < 0.002f) { _claps.RemoveAt(n); Interlocked.Decrement(ref _pending); continue; }
            for (int i = 0; i < Block; i++) { long j = at + i; if (j < 0 || j >= c.Left.Length) continue; o[i * 2] += c.Left[j] * gain; o[i * 2 + 1] += c.Right[j] * gain; }
        }
    }
}
