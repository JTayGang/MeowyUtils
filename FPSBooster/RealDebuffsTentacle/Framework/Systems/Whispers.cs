// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Systems/Whispers.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
namespace RealDebuffs.Effects.Framework;

/// Phrases on a breeze: Begin per cast, Update per frame, Emit per depth (0 near, 1 mid, 2 far); belowVeil draws under Veil regions.
internal sealed class WhisperField
{
    const int Max = 3, Calm = 2;                              // never more than Max on screen; Calm is the usual ceiling, a chorus may reach Max
    static readonly float[] DepthSize  = { 50f, 29f, 18f };   // x-height px at 1080p: near, mid, far
    static readonly float[] DepthAlpha = { 1.00f, 0.88f, 0.60f };
    static readonly (float Lo, float Hi)[] DepthLife = { (5.2f, 6.6f), (6.2f, 8.0f), (7.6f, 9.6f) };
    static readonly (float Lo, float Hi) Gap = (3.0f, 4.6f), EarlyGap = (1.6f, 2.3f), ChorusEvery = (22f, 36f);   // seconds between words, early on, and between chorus
    static readonly float[] DepthDrift = { 16f, 10f, 6f };   // px a second downwind at 1080p: near words drift faster than far

    struct Whisper { public bool On; public int Phrase, Seed, Depth; public Vector2 At, Half, Breath; public float Size, Tilt, Spin, Born, Life; public int In, Out; }

    readonly string[] _phrases;
    readonly float _opacity;
    readonly bool _belowVeil;
    readonly Whisper[] _w = new Whisper[Max];
    readonly int[] _bag;
    int _seed, _bagAt, _spawned, _ticks, _lastIn, _lastOut;
    float _gustA, _gustB, _windSpeed, _nextWhisper, _nextChorus, _chorusEnds;
    Vector2 _chorusAt;

    public WhisperField(string[] phrases, float opacity = 1f, bool belowVeil = false)
    {
        _phrases = phrases;
        _opacity = opacity;
        _belowVeil = belowVeil;
        _bag = new int[phrases.Length];
    }

    /// The bearing of the breeze, radians.
    public float WindAngle { get; private set; }

    /// Drops every phrase on screen (after a resize, say).
    public void Clear() => Array.Clear(_w);

    public void Begin(int seed, float firstAt)
    {
        _seed = seed;

        // The wind: mostly along the screen, either way, steady with slow gusts.
        WindAngle = HashRange(seed + 1, -0.8f, 0.8f) + (Hash01(seed + 2) < 0.5f ? 0f : PI);
        _windSpeed = HashRange(seed + 3, 0.75f, 1.30f);
        _gustA = Hash01(seed + 4) * Tau;
        _gustB = Hash01(seed + 5) * Tau;

        Array.Clear(_w);
        for (int i = 0; i < _bag.Length; i++) _bag[i] = i;
        for (int i = _bag.Length - 1; i > 0; i--)
        {
            int j = (int)(Hash01(seed + 900 + i) * (i + 1));
            (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
        }
        _bagAt = 0; _spawned = 0; _ticks = 0; _lastIn = _lastOut = -1;

        _nextWhisper = firstAt;
        _nextChorus = HashRange(seed + 7, 1.7f, 2.4f);
        _chorusEnds = 0f;
    }

    /// How far the wind has carried something by age t (arbitrary units): a steady breeze with slow gusts, integrated.
    public float Wind(float t)
        => _windSpeed * (t - 0.35f / 0.37f * (Cos(0.37f * t + _gustA) - Cos(_gustA)) - 0.18f / 0.91f * (Cos(0.91f * t + _gustB) - Cos(_gustB)));

    public void Update(in CastFrame f)
    {
        float age = f.Age;
        for (int i = 0; i < Max; i++)
            if (_w[i].On && age >= _w[i].Born + _w[i].Life) _w[i].On = false;

        if (f.Leaving) return;

        // Now and then a few are spoken at once, close together, as if from one mouth.
        if (age >= _nextChorus && age >= _chorusEnds)
        {
            _chorusAt = new(HashRange(_seed + _spawned * 31 + 11, 0.2f, 0.8f) * f.Size.X, HashRange(_seed + _spawned * 31 + 12, 0.25f, 0.75f) * f.Size.Y);
            _chorusEnds = age + HashRange(_seed + _spawned * 31 + 13, 1.0f, 1.5f);
            _nextChorus = _chorusEnds + HashRange(_seed + _spawned * 31 + 14, ChorusEvery.Lo, ChorusEvery.Hi);
            _nextWhisper = Min(_nextWhisper, age);
        }

        if (age < _nextWhisper) return;

        bool chorus = age < _chorusEnds;
        int n = _seed + _ticks++ * 53;
        if (Showing() < (chorus ? Max : Calm)) Spawn(in f, chorus);
        float gap = chorus ? HashRange(n + 1, 0.30f, 0.55f)
                  : age < 4f ? HashRange(n + 2, EarlyGap.Lo, EarlyGap.Hi)
                  : HashRange(n + 3, Gap.Lo, Gap.Hi);
        _nextWhisper = age + gap;
    }

    int Showing()
    {
        int n = 0;
        for (int i = 0; i < Max; i++) if (_w[i].On) n++;
        return n;
    }

    void Spawn(in CastFrame f, bool chorus)
    {
        float age = f.Age;
        int slot = Array.FindIndex(_w, w => !w.On);
        if (slot < 0) return;

        int s = _seed + _spawned * 6151;
        _spawned++;

        float r = Hash01(s + 1);
        int depth = r < 0.22f ? 0 : r < 0.72f ? 1 : 2;
        float size = DepthSize[depth] * HashRange(s + 2, 0.85f, 1.10f) * f.Px;
        int phrase = _bag[_bagAt++ % _bag.Length];
        int arrive = Fresh(ref _lastIn, ParticleWhisper.Arrivals, s + 8), depart = Fresh(ref _lastOut, ParticleWhisper.Departures, s + 9);
        float width = ScriptFont.Width(_phrases[phrase]) * size, height = ScriptFont.Height * size;
        float life = HashRange(s + 4, DepthLife[depth].Lo, DepthLife[depth].Hi);

        // Mostly nearly level, often askew, now and then steeply so; and turning slowly as it hangs.
        float lean = Hash01(s + 5);
        float tilt = (Hash01(s + 11) < 0.5f ? -1f : 1f) * (lean < 0.40f ? HashRange(s + 12, 0f, 0.08f) : lean < 0.85f ? HashRange(s + 12, 0.08f, 0.24f) : HashRange(s + 12, 0.24f, 0.42f));
        float spin = (Hash01(s + 13) < 0.5f ? -1f : 1f) * HashRange(s + 14, 0.008f, 0.022f);

        // The room it takes once tilted (at its most turned), and where the wind will have carried it by the end.
        float reach = Abs(tilt) + Abs(spin) * life;
        var half = new Vector2(0.5f * (width * Cos(reach) + height * Sin(reach)), 0.5f * (width * Sin(reach) + height * Cos(reach)));
        var downwind = Dir(WindAngle);
        Vector2 travel = downwind * (DepthDrift[depth] * _windSpeed * life * f.Px);

        // Somewhere clear: not on top of another phrase, and (mostly) wholly on screen, now and when it has drifted.
        float bleed = depth == 0 ? 0.12f : 0f;
        for (int attempt = 0; attempt < 14; attempt++)
        {
            Vector2 at;
            if (chorus)
                at = _chorusAt + new Vector2(HashRange(s + 20 + attempt, -0.26f, 0.26f) * f.Size.X, HashRange(s + 40 + attempt, -0.20f, 0.20f) * f.Size.Y);
            else
                at = new(Hash01(s + 20 + attempt) * f.Size.X, Hash01(s + 40 + attempt) * f.Size.Y);

            float mx = MathF.Max(0f, half.X - width * bleed) + 20f * f.Px, my = half.Y + 20f * f.Px;
            at = new(Fit(at.X, mx - Min(0f, travel.X), f.Size.X - mx - MathF.Max(0f, travel.X)),
                             Fit(at.Y, my - Min(0f, travel.Y), f.Size.Y - my - MathF.Max(0f, travel.Y)));

            bool clear = true;
            for (int j = 0; j < Max && clear; j++)
            {
                ref readonly Whisper o = ref _w[j];
                if (!o.On) continue;
                clear = Abs(at.X - o.At.X) > (half.X + o.Half.X) * 0.9f || Abs(at.Y - o.At.Y) > (half.Y + o.Half.Y) * 1.05f;
            }
            if (!clear && attempt < 13) continue;
            if (!clear) return;

            float bearing = WindAngle + HashRange(s + 3, -0.5f, 0.5f);
            _w[slot] = new()
            {
                On = true, Phrase = phrase, Seed = s, Depth = depth, At = at, Half = half, Size = size, Born = age, In = arrive, Out = depart,
                Life = life, Tilt = tilt, Spin = spin,
                Breath = Dir(bearing) * HashRange(s + 6, 28f, 64f) * f.Px,
            };
            return;
        }
    }

    /// v kept within lo..hi; centred if there is no room.
    static float Fit(float v, float lo, float hi) => hi <= lo ? 0.5f * (lo + hi) : Math.Clamp(v, lo, hi);

    /// A style that isn't the one just used, so neighbouring phrases never move alike.
    static int Fresh(ref int last, int count, int seed)
    {
        int pick = (int)(Hash01(seed) * count) % count;
        if (pick == last) pick = (pick + 1 + (int)(Hash01(seed + 1) * (count - 1))) % count;
        return last = pick;
    }

    public void Emit(EffectScene scene, in CastFrame f, int depth)
    {
        float intro = Smooth(f.Age / 0.8f);
        var downwind = Dir(WindAngle);
        for (int i = 0; i < Max; i++)
        {
            ref readonly Whisper w = ref _w[i];
            if (!w.On || w.Depth != depth) continue;

            // Words hang in the fog: carried downwind with it, and rocking gently.
            float age = f.Age - w.Born;
            Vector2 drift = downwind * ((Wind(f.Age) - Wind(w.Born)) * DepthDrift[depth] * f.Px);
            Vector2 rock = new Vector2(Sin(age * 0.53f + w.Seed), Sin(age * 0.37f + w.Seed * 0.7f)) * (0.14f * w.Size);
            scene.AddParticle(new ParticlePrimitive
            {
                Position = w.At + drift + rock, Velocity = w.Breath, Size = w.Size, AgeRatio = age / w.Life,
                Brightness = f.Alpha * DepthAlpha[depth] * intro * (1f - f.Leave) * _opacity, Seed = w.Seed, Rotation = w.Tilt + w.Spin * age + 0.03f * Sin(age * 0.41f + w.Seed * 1.3f),
                Variant = (w.Phrase + 1) | (depth << ParticleWhisper.DepthShift) | (w.In << ParticleWhisper.ArriveShift) | (w.Out << ParticleWhisper.DepartShift), Role = PrimitiveRole.Whisper, ColorOverride = f.Color, BelowVeil = _belowVeil,
            });
        }
    }
}

/// A single-stroke cursive alphabet: lowercase, a little punctuation and a heart (♥). Units: x-height 1, baseline 0, +Y down.
internal static class ScriptFont
{
    /// Ascender to descender, in x-heights.
    public const float Height = 2.7f;

    /// Space between letters, in x-heights.
    public const float Tracking = 0.14f;

    /// One flattened letter: per stroke the points, outward normals, a width factor (broad nib, tapered ends) and the curve radius at each point.
    public sealed class Glyph
    {
        public float Advance;
        public Vector2[][] Points = [];
        public Vector2[][] Normals = [];
        public float[][] Width = [];
        public float[][] Room = [];
    }

    // The bowl shared by a, d, g and q.
    static readonly float[] Bowl = S(0.90f, -0.80f, 0.62f, -1.00f, 0.27f, -0.92f, 0.05f, -0.60f, 0.10f, -0.22f, 0.40f, 0.00f, 0.72f, -0.14f, 0.92f, -0.50f);
    // The bowl shared by b and p.
    static readonly float[] Belly = S(0.05f, -0.58f, 0.34f, -0.98f, 0.74f, -0.88f, 0.96f, -0.52f, 0.80f, -0.14f, 0.42f, 0.00f, 0.06f, -0.20f);

    static readonly Glyph Blank = new() { Advance = 0.55f };
    static readonly Glyph[] Table = Build();

    public static Glyph Of(char c) => c == '\u2665' ? Table[1] : c > 32 && c < 127 ? Table[c] : Blank;

    public static float Width(string s)
    {
        float w = 0f;
        foreach (char c in s) w += Of(c).Advance + Tracking;
        return Max(0f, w - Tracking);
    }

    static float[] S(params float[] xy) => xy;

    static Glyph[] Build()
    {
        var t = new Glyph[128];
        void G(char c, float adv, params float[][] strokes) => t[c] = Make(adv, strokes);

        G('a', 1.22f, Bowl, S(0.96f, -1.02f, 0.94f, -0.55f, 0.95f, -0.14f, 1.14f, 0.00f));
        G('b', 1.15f, S(0.06f, -1.84f, 0.05f, -0.90f, 0.05f, 0.00f), Belly);
        G('c', 1.00f, S(0.90f, -0.82f, 0.58f, -1.00f, 0.22f, -0.86f, 0.04f, -0.50f, 0.22f, -0.14f, 0.58f, 0.00f, 0.90f, -0.20f));
        G('d', 1.22f, Bowl, S(0.97f, -1.84f, 0.95f, -0.90f, 0.94f, -0.14f, 1.14f, 0.00f));
        G('e', 1.05f, S(0.06f, -0.52f, 0.50f, -0.58f, 0.88f, -0.64f, 0.80f, -0.90f, 0.50f, -1.00f, 0.16f, -0.82f, 0.04f, -0.48f, 0.18f, -0.15f, 0.52f, 0.00f, 0.88f, -0.18f));
        G('f', 0.70f, S(0.84f, -1.72f, 0.56f, -1.88f, 0.32f, -1.62f, 0.24f, -1.00f, 0.20f, -0.20f, 0.06f, 0.52f, -0.14f, 0.74f), S(-0.08f, -1.02f, 0.62f, -1.04f));
        G('g', 1.22f, Bowl, S(0.96f, -1.02f, 0.95f, -0.10f, 0.86f, 0.46f, 0.52f, 0.80f, 0.12f, 0.70f));
        G('h', 1.15f, S(0.06f, -1.84f, 0.05f, -0.90f, 0.05f, 0.00f), S(0.05f, -0.54f, 0.34f, -0.94f, 0.72f, -0.94f, 0.90f, -0.52f, 0.90f, 0.00f));
        G('i', 0.52f, S(0.12f, -1.02f, 0.12f, -0.14f, 0.30f, 0.00f), S(0.16f, -1.48f, 0.18f, -1.43f));
        G('j', 0.55f, S(0.28f, -1.02f, 0.28f, 0.30f, 0.14f, 0.72f, -0.14f, 0.78f), S(0.32f, -1.48f, 0.34f, -1.43f));
        G('k', 1.05f, S(0.06f, -1.84f, 0.05f, 0.00f), S(0.82f, -1.02f, 0.50f, -0.76f, 0.06f, -0.40f), S(0.28f, -0.58f, 0.58f, -0.30f, 0.88f, 0.00f));
        G('l', 0.56f, S(0.04f, -1.40f, 0.18f, -1.80f, 0.34f, -1.86f, 0.34f, -1.55f, 0.16f, -0.90f, 0.10f, -0.20f, 0.30f, 0.00f));
        G('m', 1.58f, S(0.05f, -1.02f, 0.05f, 0.00f), S(0.05f, -0.56f, 0.28f, -0.96f, 0.58f, -0.94f, 0.70f, -0.50f, 0.70f, 0.00f), S(0.70f, -0.56f, 0.94f, -0.96f, 1.24f, -0.94f, 1.36f, -0.50f, 1.36f, 0.00f));
        G('n', 1.12f, S(0.05f, -1.02f, 0.05f, 0.00f), S(0.05f, -0.56f, 0.30f, -0.96f, 0.68f, -0.96f, 0.86f, -0.52f, 0.86f, 0.00f));
        G('o', 1.10f, Closed(0.50f, -1.00f, 0.14f, -0.86f, 0.02f, -0.50f, 0.14f, -0.14f, 0.50f, 0.00f, 0.86f, -0.14f, 0.98f, -0.50f, 0.86f, -0.86f));
        G('p', 1.15f, S(0.06f, -1.02f, 0.05f, 0.00f, 0.05f, 0.84f), Belly);
        G('q', 1.22f, Bowl, S(0.96f, -1.02f, 0.96f, 0.80f, 1.14f, 0.90f));
        G('r', 0.82f, S(0.05f, -1.02f, 0.05f, 0.00f), S(0.05f, -0.56f, 0.28f, -0.94f, 0.60f, -1.02f, 0.78f, -0.88f));
        G('s', 0.95f, S(0.80f, -0.94f, 0.52f, -1.02f, 0.22f, -0.90f, 0.18f, -0.64f, 0.50f, -0.50f, 0.82f, -0.34f, 0.80f, -0.10f, 0.46f, 0.02f, 0.10f, -0.10f));
        G('t', 0.78f, S(0.26f, -1.55f, 0.22f, -0.32f, 0.40f, 0.00f, 0.64f, -0.10f), S(-0.02f, -1.02f, 0.62f, -1.04f));
        G('u', 1.15f, S(0.05f, -1.02f, 0.06f, -0.30f, 0.30f, 0.00f, 0.62f, -0.10f, 0.88f, -0.52f), S(0.92f, -1.02f, 0.92f, -0.10f, 1.10f, 0.00f));
        G('v', 0.95f, S(0.00f, -1.00f, 0.22f, -0.42f, 0.42f, 0.00f, 0.66f, -0.50f, 0.88f, -1.02f));
        G('w', 1.28f, S(0.00f, -1.00f, 0.20f, -0.40f, 0.36f, 0.00f, 0.56f, -0.52f, 0.76f, 0.00f, 0.94f, -0.40f, 1.12f, -1.02f));
        G('x', 0.98f, S(0.00f, -1.00f, 0.45f, -0.50f, 0.92f, 0.00f), S(0.92f, -1.00f, 0.45f, -0.50f, 0.00f, 0.00f));
        G('y', 1.18f, S(0.05f, -1.02f, 0.08f, -0.30f, 0.32f, 0.00f, 0.62f, -0.10f, 0.90f, -0.52f), S(0.94f, -1.02f, 0.94f, 0.10f, 0.80f, 0.56f, 0.46f, 0.82f, 0.10f, 0.72f));
        G('z', 0.98f, S(0.06f, -0.98f, 0.50f, -1.02f, 0.86f, -1.00f, 0.50f, -0.50f, 0.06f, -0.04f, 0.50f, 0.00f, 0.90f, -0.04f));
        G('\'', 0.34f, S(0.10f, -1.84f, 0.02f, -1.44f));
        G(',', 0.38f, S(0.10f, -0.06f, 0.12f, 0.12f, 0.00f, 0.38f));
        G('.', 0.34f, S(0.10f, -0.04f, 0.12f, 0.00f));
        G('!', 0.36f, S(0.10f, -1.84f, 0.10f, -0.60f), S(0.10f, -0.06f, 0.11f, 0.00f));
        G('?', 0.90f, S(0.02f, -1.45f, 0.22f, -1.84f, 0.64f, -1.80f, 0.78f, -1.44f, 0.54f, -1.06f, 0.32f, -0.70f, 0.30f, -0.46f), S(0.30f, -0.06f, 0.31f, 0.00f));
        G('-', 0.60f, S(0.00f, -0.55f, 0.46f, -0.55f));
        // The heart (♥) lives at index 1.
        t[1] = Make(1.10f, new[] { S(0.50f, 0.02f, 0.18f, -0.34f, 0.02f, -0.68f, 0.06f, -0.98f, 0.27f, -1.10f, 0.50f, -0.86f, 0.73f, -1.10f, 0.94f, -0.98f, 0.98f, -0.68f, 0.82f, -0.34f, 0.50f, 0.02f) });

        for (int i = 0; i < t.Length; i++) t[i] ??= Blank;
        return t;
    }

    // A closed loop: marked with a leading NaN and ended on its first point, so the spline wraps without a kink.
    static float[] Closed(params float[] xy)
    {
        var r = new float[xy.Length + 3];
        r[0] = float.NaN;
        Array.Copy(xy, 0, r, 1, xy.Length);
        r[^2] = xy[0]; r[^1] = xy[1];
        return r;
    }

    const int Sub = 2;

    static Glyph Make(float advance, float[][] strokes)
    {
        var g = new Glyph { Advance = advance };
        g.Points = new Vector2[strokes.Length][]; g.Normals = new Vector2[strokes.Length][]; g.Width = new float[strokes.Length][]; g.Room = new float[strokes.Length][];
        for (int s = 0; s < strokes.Length; s++)
        {
            var c = strokes[s];
            bool loop = float.IsNaN(c[0]);
            int off = loop ? 1 : 0, n = (c.Length - off) / 2;
            var ctl = new Vector2[n];
            for (int i = 0; i < n; i++) ctl[i] = new(c[off + i * 2], c[off + i * 2 + 1]);

            // Catmull-Rom through the control points, Sub steps a segment.
            Vector2 At(int j) => loop ? ctl[(j + (n - 1) * 4) % (n - 1)] : ctl[Math.Clamp(j, 0, n - 1)];
            var pts = new Vector2[(n - 1) * Sub + 1];
            for (int i = 0; i < n - 1; i++)
            {
                Vector2 p0 = At(i - 1), p1 = ctl[i], p2 = ctl[i + 1], p3 = At(i + 2);
                for (int k = 0; k < Sub; k++)
                {
                    float u = k / (float)Sub, u2 = u * u, u3 = u2 * u;
                    pts[i * Sub + k] = 0.5f * (2f * p1 + (p2 - p0) * u + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u2 + (-p0 + 3f * p1 - 3f * p2 + p3) * u3);
                }
            }
            pts[^1] = ctl[n - 1];

            int m = pts.Length;
            var nrm = new Vector2[m]; var wid = new float[m]; var arc = new float[m]; var room = new float[m];
            for (int i = 1; i < m; i++) arc[i] = arc[i - 1] + Vector2.Distance(pts[i - 1], pts[i]);
            for (int i = 0; i < m; i++)
            {
                Vector2 d = pts[Math.Min(m - 1, i + 1)] - pts[Math.Max(0, i - 1)];
                float l = d.Length();
                Vector2 tan = l > 1e-5f ? d / l : Vector2.UnitX;
                nrm[i] = new(-tan.Y, tan.X);

                // A broad nib held up and to the right: down-strokes are full, rising hairlines thin.
                float cross = Abs(tan.X * -0.643f - tan.Y * 0.766f);
                float u = arc[m - 1] > 1e-4f ? arc[i] / arc[m - 1] : 0.5f;
                wid[i] = (0.42f + 0.58f * cross) * (0.55f + 0.45f * Smooth(Min(u, 1f - u) / 0.22f));
            }
            // How far either side of the stroke can be offset before the offset folds over itself.
            for (int i = 0; i < m; i++)
            {
                room[i] = 99f;
                if (i == 0 || i == m - 1) continue;
                Vector2 a = pts[i] - pts[i - 1], b = pts[i + 1] - pts[i];
                float la = a.Length(), lb = b.Length();
                if (la < 1e-5f || lb < 1e-5f) continue;
                float turn = Acos(Math.Clamp(Vector2.Dot(a, b) / (la * lb), -1f, 1f));
                if (turn > 1e-3f) room[i] = 0.5f * (la + lb) / turn;
            }
            g.Points[s] = pts; g.Normals[s] = nrm; g.Width[s] = wid; g.Room[s] = room;
        }
        return g;
    }
}

/// A whispered phrase in glowing script: Size = x-height px; Variant = phrase+1 (10 bits) | depth 2 | arrival 3 | departure 3; Velocity = breath-off.
public sealed class ParticleWhisper : IParticleMaterial
{
    readonly string _name;
    readonly Palette _glow;
    readonly uint _ink;
    readonly string[] _phrases;

    /// The script in another palette and phrase book: one registered per theme (see particle.fugue).
    internal ParticleWhisper(string name, Palette glow, uint ink, string[] phrases, params string[] words)
    {
        _name = name; _glow = glow; _ink = ink; _phrases = phrases; NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    public const int PhraseBits = 10, DepthShift = 10, ArriveShift = 12, DepartShift = 15;

    // arrival/departure: letter order, spread over the phrase's life, and each letter's duration (Spread + Span = whole move)
    public const int Arrivals = 6, Departures = 6;
    enum Order { Forward, Backward, CentreOut, EdgesIn, Random, Together }
    static readonly (Order Order, float Spread, float Span)[] Arrive =
    {
        (Order.Forward, 0.20f, 0.20f),   // 0 rises from below, letter by letter
        (Order.Together, 0.06f, 0.34f),  // 1 blooms into focus from a heavy blur, all at once
        (Order.Random, 0.22f, 0.18f),    // 2 surfaces from the fog in no order
        (Order.CentreOut, 0.18f, 0.22f), // 3 unfolds from the middle outward
        (Order.Forward, 0.18f, 0.22f),   // 4 slides in on the wind
        (Order.Forward, 0.30f, 0.10f),   // 5 is spoken, each letter with a flare
    };
    static readonly (Order Order, float Spread, float Span)[] Depart =
    {
        (Order.Forward, 0.16f, 0.22f),   // 0 is breathed away downwind, letter by letter
        (Order.Random, 0.16f, 0.22f),    // 1 sinks
        (Order.Together, 0.05f, 0.33f),  // 2 evaporates where it hangs
        (Order.Together, 0.06f, 0.32f),  // 3 rushes toward you and dissolves
        (Order.Random, 0.18f, 0.20f),    // 4 scatters
        (Order.EdgesIn, 0.16f, 0.22f),   // 5 folds in to the middle
    };
    const float DepartAt = 0.62f;

    /// One letter's moment: how opaque it is, how soft, how it is displaced, the glow's slow pulse, and the flare of being spoken.
    struct Letter { public float Focus, Soft, Pop, Glimmer, Spread, Rise; public Vector2 Shift; }

    const float Slant = 0.20f, Weight = 0.072f;
    static readonly MeshBuilder Mb = new();

    // Offsets across a stroke, in sigmas: a soft glowing line that falls off like a gaussian.
    static readonly float[] LineAt = { -2.6f, -1.45f, -0.7f, 0f, 0.7f, 1.45f, 2.6f };
    static readonly (float C, float S)[] Ring = BuildRing();

    static (float, float)[] BuildRing()
    {
        var r = new (float, float)[24];
        for (int i = 0; i < r.Length; i++) r[i] = (Cos(Tau * i / r.Length), Sin(Tau * i / r.Length));
        return r;
    }

    /// Where and how a phrase sits: its centre, size, turn about its vertical axis and rotation on screen.
    readonly struct Pose
    {
        public readonly Vector2 At;
        public readonly float Unit, CosYaw, SinYaw, InvDist, CosR, SinR;

        public Pose(Vector2 at, float unit, float yaw, float width, float rotation)
        {
            At = at; Unit = unit; CosYaw = Cos(yaw); SinYaw = Sin(yaw);
            InvDist = 1f / (2.4f * Max(width, 2f));
            CosR = Cos(rotation); SinR = Sin(rotation);
        }

        /// A point in letter space (x-heights) to the screen; the end turned toward us is the larger.
        public Vector2 Map(float lx, float ly, float spread, Vector2 away)
        {
            float sc = spread / (1f - lx * SinYaw * InvDist);
            float gx = lx * CosYaw * sc, gy = ly * sc;
            return At + away + new Vector2(gx * CosR - gy * SinR, gx * SinR + gy * CosR) * Unit;
        }

        public Vector2 Turn(Vector2 v) => new(v.X * CosR - v.Y * SinR, v.X * SinR + v.Y * CosR);
    }

    public void Draw(ImDrawListPtr dl, in ParticlePrimitive p, in MaterialContext ctx)
    {
        float k = p.Brightness * ctx.Alpha;
        if (k <= 0.004f || p.Size <= 2f) return;

        var phrases = _phrases;
        int pick = (p.Variant & ((1 << PhraseBits) - 1)) - 1;
        if (pick < 0) pick = (int)(Hash01(p.Seed + 3) * phrases.Length);
        string text = phrases[pick % phrases.Length];
        int depth = (p.Variant >> DepthShift) & 3;
        int n = Math.Min(text.Length, 40);

        float unit = p.Size, px = ctx.ScreenScale, t = p.AgeRatio;
        float width = ScriptFont.Width(text);
        bool overridden = ColorOverrideActive;

        int inS = ((p.Variant >> ArriveShift) & 7) % Arrivals, outS = ((p.Variant >> DepartShift) & 7) % Departures;
        float seedPhase = Hash01(p.Seed + 4) * Tau;
        bool flip = Hash01(p.Seed + 9) < 0.5f;

        Span<Letter> letters = stackalloc Letter[n];
        float cursor = -width * 0.5f;
        for (int i = 0; i < n; i++)
        {
            var g = ScriptFont.Of(text[i]);
            float mid = cursor + g.Advance * 0.5f;  // x-heights from the phrase's centre
            cursor += g.Advance + ScriptFont.Tracking;

            var (ao, asp, adu) = Arrive[inS];
            if (inS == 4 && flip) ao = Order.Backward;
            float start = asp * OrderOf(ao, i, n, p.Seed);
            float rise = Saturate((t - start) / adu);
            float arrived = Smooth(rise), come = (1f - rise) * (1f - rise);  // it fades in evenly but slows as it settles

            var (dro, dsp, ddu) = Depart[outS];
            float dis = Smooth((t - DepartAt - dsp * OrderOf(dro, i, n, p.Seed + 77)) / ddu);

            int h = p.Seed * 131 + i * 17;
            var L = new Letter { Focus = arrived * (1f - dis), Spread = 1f, Glimmer = 1f + 0.15f * Sin(ctx.Time * 2.1f + seedPhase + i * 0.7f) };

            switch (inS)
            {
                case 0: L.Rise = 0.55f * come; break;
                case 1: L.Spread += 0.20f * come; break;
                case 2: L.Shift += new Vector2(HashRange(h + 2, -1f, 1f), HashRange(h + 3, -1f, 1f)) * (0.5f * unit * come); break;
                case 3: L.Shift.X -= mid * 0.30f * unit * come; break;
                case 4: L.Shift.X += (flip ? -1f : 1f) * 1.5f * unit * come; break;
                case 5: L.Pop = t >= start ? Exp(-(t - start) / 0.05f) : 0f; break;
            }

            switch (outS)
            {
                case 0: L.Shift += p.Velocity * (dis * 1.4f) + new Vector2(0f, -0.7f * unit * dis); L.Spread += 0.14f * dis; break;
                case 1: L.Shift += new Vector2(Sin(h) * 0.12f * unit * dis, unit * dis * dis); break;
                case 2: L.Shift.Y -= 0.12f * unit * dis; L.Spread += 0.05f * dis; break;
                case 3: L.Spread += 0.60f * dis; break;
                case 4: { float a = Hash01(h + 4) * Tau; L.Shift += new Vector2(Cos(a), Sin(a) - 0.3f) * (unit * dis); break; }
                case 5: L.Shift.X -= mid * 0.60f * unit * dis; break;
            }

            // The more transparent, the softer; blooming in and evaporating out go through an extra-soft blur.
            L.Soft = Min(1.5f, Max((1f - arrived) * (inS == 1 ? 1.5f : 1f), dis * (outS == 2 ? 1.5f : 1f)));
            letters[i] = L;
        }

        // The phrase hangs a little askew, turned about its vertical axis so one end is nearer, and swivels slowly.
        var pose = new Pose(p.DrawPos, unit, HashRange(p.Seed + 5, -0.70f, 0.70f) + 0.14f * Sin(ctx.Time * 0.35f + seedPhase), width, p.Rotation);
        // Shallow depth of field: the middle distance is in focus, the near and far are soft.
        float blur = depth == 0 ? 1.9f : depth == 1 ? 1.0f : 1.6f;
        uint plumC = _ink, haloC = _glow.Sample(0.34f), roseC = _glow.Sample(0.54f), blushC = _glow.Sample(0.80f), pearlC = _glow.Sample(0.99f);

        // Two passes over every letter (halos, then bodies), so one letter's glow never sits over another's core.
        Span<uint> line = stackalloc uint[7];
        Mb.Clear();
        for (int pass = 0; pass < 2; pass++)
        {
            float x = -width * 0.5f;
            for (int i = 0; i < n; i++)
            {
                var g = ScriptFont.Of(text[i]);
                float x0 = x;
                x += g.Advance + ScriptFont.Tracking;
                var L = letters[i];
                float f = L.Focus;
                if (f <= 0.02f || g.Points.Length == 0) continue;

                // A little handwriting in each letter, on top of however it is arriving or leaving.
                float lift = 0.5f + L.Rise + HashRange(p.Seed * 131 + i * 17 + 1, -0.05f, 0.05f);
                float spread = L.Spread;
                Vector2 away = L.Shift;
                float soft = L.Soft;
                float aCore = k * Pow(f, 1.5f), aBody = k * 0.92f * f * (1.1f - 0.12f * blur);
                float haloReach = unit * Min(1.1f, (0.34f + 0.55f * soft + 0.5f * L.Pop) * blur);

                if (pass == 0)
                {
                    if (depth < 2) Glow(g, in pose, x0, lift, spread, away, haloReach * 0.55f, Tint(plumC, aBody * 0.36f, overridden), Tint(plumC, aBody * 0.16f, overridden));
                    Glow(g, in pose, x0, lift, spread, away, haloReach, Tint(haloC, aBody * L.Glimmer * (0.20f + 0.5f * L.Pop), overridden), Tint(haloC, aBody * L.Glimmer * (0.09f + 0.25f * L.Pop), overridden));
                }
                else
                {
                    // Rose out at the edges, pearl at the heart; defocus fattens the line and thins its light.
                    uint clear = Tint(roseC, 0f, overridden);
                    uint o1 = Tint(roseC, aBody * 0.22f, overridden), o2 = Tint(blushC, aBody * 0.65f, overridden), mid = Tint(pearlC, aCore, overridden);
                    line[0] = line[6] = clear; line[1] = line[5] = o1; line[2] = line[4] = o2; line[3] = mid;
                    float sigma = unit * Weight * (1f + 0.9f * soft + 0.7f * L.Pop) * (0.88f + 0.16f * blur) + 0.35f * px;
                    Ribbons(g, in pose, x0, lift, spread, away, line, sigma);
                }
            }
        }
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));
    }

    // Where a letter sits in the order its phrase goes in, 0 to 1.
    static float OrderOf(Order order, int i, int n, int seed)
    {
        float s = n > 1 ? i / (float)(n - 1) : 0f, c = Abs(2f * s - 1f);
        return order switch
        {
            Order.Forward => s,
            Order.Backward => 1f - s,
            Order.CentreOut => c,
            Order.EdgesIn => 1f - c,
            Order.Random => Hash01(seed + i * 7 + 1),
            _ => Hash01(seed + i * 7 + 1) * 0.3f,
        };
    }

    // Soft round glows strung along a letter's strokes: a ribbon as wide as a glow would fold over itself at every tight curve.
    static void Glow(ScriptFont.Glyph g, in Pose pose, float x0, float lift, float spread, Vector2 away, float radius, uint centre, uint shoulder)
    {
        int rings = radius > 36f ? 2 : 1, segs = rings == 2 ? 12 : 8, step = Ring.Length / segs;
        uint clear = centre & 0x00FFFFFFu;
        float gap = radius * 0.8f;

        for (int s = 0; s < g.Points.Length; s++)
        {
            var pts = g.Points[s];
            float walked = gap;
            for (int i = 0; i < pts.Length; i++)
            {
                if (i > 0) walked += Vector2.Distance(pts[i], pts[i - 1]) * pose.Unit;
                if (walked < gap) continue;
                walked = 0f;

                Vector2 c = pose.Map(x0 + pts[i].X - Slant * pts[i].Y, pts[i].Y + lift, spread, away);
                Mb.Reserve(1 + rings * segs, segs * 3 + (rings - 1) * segs * 6);
                int hub = Mb.VertexReserved(c, centre);
                for (int r = 0; r < rings; r++)
                {
                    float reach = radius * (r + 1) / rings;
                    uint col = r == rings - 1 ? clear : shoulder;
                    for (int j = 0; j < segs; j++) Mb.VertexReserved(c + new Vector2(Ring[j * step].C, Ring[j * step].S) * reach, col);
                }
                for (int j = 0; j < segs; j++) Mb.TriReserved(hub, hub + 1 + j, hub + 1 + (j + 1) % segs);
                for (int r = 0; r < rings - 1; r++)
                {
                    int a = hub + 1 + r * segs, b = a + segs;
                    for (int j = 0; j < segs; j++) Mb.QuadReserved(a + j, a + (j + 1) % segs, b + j, b + (j + 1) % segs);
                }
            }
        }
    }

    // One letter's strokes as a soft line, narrowed wherever the stroke curves too tightly for its full width.
    static void Ribbons(ScriptFont.Glyph g, in Pose pose, float x0, float lift, float spread, Vector2 away, ReadOnlySpan<uint> col, float sigma)
    {
        int per = LineAt.Length;

        for (int s = 0; s < g.Points.Length; s++)
        {
            var pts = g.Points[s]; var nrm = g.Normals[s]; var wid = g.Width[s]; var room = g.Room[s];
            int m = pts.Length, first = -1;
            Mb.Reserve(m * per, (m - 1) * (per - 1) * 6);

            for (int i = 0; i < m; i++)
            {
                Vector2 c = pose.Map(x0 + pts[i].X - Slant * pts[i].Y, pts[i].Y + lift, spread, away);
                Vector2 nv = pose.Turn(nrm[i]);
                float sc = sigma * wid[i];
                sc *= Math.Clamp(room[i] * pose.Unit / (LineAt[per - 1] * sc), 0.35f, 1f);

                for (int q = 0; q < per; q++)
                {
                    int v = Mb.VertexReserved(c + nv * (LineAt[q] * sc), col[q]);
                    if (first < 0) first = v;
                }
            }

            for (int i = 0; i + 1 < m; i++)
            {
                int a = first + i * per, b = a + per;
                for (int q = 0; q < per - 1; q++) Mb.QuadReserved(a + q, a + q + 1, b + q, b + q + 1);
            }
        }
    }
}
