// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Systems/Sigil.cs. Everything below the closing marker is byte-identical to the source. ----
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

/// 2.5D: flat layers stacked along one tilted axis and seen through a single perspective camera.
internal readonly struct LayerCamera
{
    /// Where the stack's origin lands on screen.
    public readonly Vector2 Center;

    /// Perspective distance in px: smaller = stronger; a layer at h = Distance would touch the lens.
    public readonly float Distance;

    readonly Vector3 _u, _v, _n;

    public LayerCamera(Vector2 center, float distance, float tilt, float azimuth)
    {
        Center = center;
        Distance = Max(1f, distance);

        // Rotate the plane basis about the axis perpendicular to the lean direction (Rodrigues)
        var k = new Vector3(-Sin(azimuth), Cos(azimuth), 0f);
        float c = Cos(tilt), s = Sin(tilt);
        _u = Rotate(Vector3.UnitX, k, c, s);
        _v = Rotate(Vector3.UnitY, k, c, s);
        _n = Rotate(Vector3.UnitZ, k, c, s);
    }

    static Vector3 Rotate(Vector3 v, Vector3 k, float c, float s) =>
        v * c + Vector3.Cross(k, v) * s + k * (Vector3.Dot(k, v) * (1f - c));

    /// Projects (u, v) on the layer at height h; scale is the perspective magnification there (1 at the origin plane).
    public Vector2 Project(float u, float v, float h, out float scale)
    {
        Vector3 p = _u * u + _v * v + _n * h;

        // Never let a point reach the lens: the divide blows up as h approaches Distance.
        float denom = Max(Distance * 0.12f, Distance - p.Z);
        scale = Distance / denom;
        return new(Center.X + p.X * scale, Center.Y + p.Y * scale);
    }

    /// Magnification at the middle of the layer at height h (a ring of radius r measures about r * this on screen).
    public float ScaleAt(float h) => Distance / Max(Distance * 0.12f, Distance - _n.Z * h);
}

/// A closed ring's radius wobble: two travelling harmonics, as a fraction of the radius.
internal readonly record struct RingWobble(float Amp1, int K1, float Phase1, float Amp2, int K2, float Phase2)
{
    public static RingWobble None => default;

    public float At(float angle) => Amp1 * Sin(K1 * angle + Phase1) + Amp2 * Sin(K2 * angle + Phase2);
}

/// Fills StrandPaths with rings and polygons on a layer of a LayerCamera, ready to hand to a stroke.
internal static class SigilGeometry
{
    /// A circle (or wobbly ring) of radius on the layer at height, starting at angle.
    public static void Ring(StrandPath path, int segments, in LayerCamera cam, float radius, float height, float angle,
                            in RingWobble wobble, float centerU = 0f, float centerV = 0f)
    {
        for (int i = 0; i < segments; i++)
        {
            float a = angle + Tau * i / segments;
            float r = radius * (1f + wobble.At(a));
            path.Points[i] = cam.Project(centerU + r * Cos(a), centerV + r * Sin(a), height, out _);
        }
        path.Points[segments] = path.Points[0];
        path.Count = segments + 1;
        path.BuildArc();
    }

    /// A regular polygon (a triangle for 3 sides), one corner at angle.
    public static void Polygon(StrandPath path, in LayerCamera cam, int sides, float radius, float height, float angle)
    {
        for (int i = 0; i < sides; i++)
        {
            float a = angle + Tau * i / sides;
            path.Points[i] = cam.Project(radius * Cos(a), radius * Sin(a), height, out _);
        }
        path.Points[sides] = path.Points[0];
        path.Count = sides + 1;
        path.BuildArc();
    }

    /// A star polygon {n/k}: n corners, each joined to the one k places on
    public static void Star(StrandPath path, in LayerCamera cam, int n, int k, float radius, float height, float angle)
    {
        for (int i = 0; i < n; i++)
        {
            float a = angle + Tau * ((i * k) % n) / n;
            path.Points[i] = cam.Project(radius * Cos(a), radius * Sin(a), height, out _);
        }
        path.Points[n] = path.Points[0];
        path.Count = n + 1;
        path.BuildArc();
    }

    /// An open curve between two anchors on the layer at height: a quadratic bow whose middle sits bow off the chord.
    public static void Span(StrandPath path, int segments, in LayerCamera cam, Vector2 from, Vector2 to, Vector2 bow, float height, in RingWobble wobble)
    {
        Vector2 chord = to - from;
        float cl = chord.Length();
        Vector2 side = cl > 1e-4f ? new Vector2(-chord.Y, chord.X) / cl : Vector2.UnitY;
        Vector2 control = (from + to) * 0.5f + bow * 2f;  // a quadratic's middle is halfway to its control point

        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            float k = 1f - t;
            Vector2 q = k * k * from + 2f * k * t * control + t * t * to;
            q += side * (wobble.At(t * Tau) * Sin(t * PI));
            path.Points[i] = cam.Project(q.X, q.Y, height, out _);
        }
        path.Count = segments + 1;
        path.BuildArc();
    }

    /// A point on a ring, with the perspective scale there (multiply sizes by it) and the outward screen direction.
    public static Vector2 PointOn(in LayerCamera cam, float radius, float height, float angle, out float scale, out Vector2 outward)
    {
        float c = Cos(angle), s = Sin(angle);
        Vector2 p = cam.Project(radius * c, radius * s, height, out scale);
        Vector2 q = cam.Project((radius + 8f) * c, (radius + 8f) * s, height, out _);
        Vector2 d = q - p;
        float l = d.Length();
        outward = l > 1e-5f ? d / l : new Vector2(c, s);
        return p;
    }

    /// The plane radius that lands a ring at screenRadius px on a layer at height (before any tilt).
    public static float PlaneRadius(float screenRadius, float height, float distance) =>
        screenRadius * Max(0.12f, 1f - height / distance);
}

/// A small alphabet of angular runes as polylines in a [-1, 1] box (+Y down, "up" is -Y).
internal static class RuneGlyphs
{
    /// First glyph of the Silence-flavoured set (stitched seam, crossed circle, closed eye).
    public const int FirstSilence = 14;

    /// How many glyphs the general script spans.
    public const int LegacyCount = 18;

    /// First glyph of the infernal set: occult marks such as a leviathan cross, horned sigil, eye in a triangle.
    public const int FirstInfernal = 18;

    /// How many glyphs the infernal set has.
    public const int InfernalCount = 13;

    /// The strokes of glyph index (wrapped into range), each a polyline.
    public static Vector2[][] Strokes(int index) => All[(int)((uint)index % (uint)All.Length)];

    /// A stable glyph for a seed from the count glyphs starting at first (a themed set such as the infernal one).
    public static int Pick(int seed, int first, int count) => first + (int)(Hash01(seed * 31 + 7) * count) % count;

    static Vector2[] L(params float[] xy)
    {
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = new(xy[i * 2], xy[i * 2 + 1]);
        return pts;
    }

    static Vector2[] Arc(float cx, float cy, float rx, float ry, float a0, float a1, int segs)
    {
        var pts = new Vector2[segs + 1];
        for (int i = 0; i <= segs; i++)
        {
            float a = a0 + (a1 - a0) * i / segs;
            pts[i] = new(cx + Cos(a) * rx, cy + Sin(a) * ry);
        }
        return pts;
    }

    /// A figure eight (lemniscate of Bernoulli) centred at (cx, cy), half-width a.
    static Vector2[] Eight(float cx, float cy, float a, int segs)
    {
        var pts = new Vector2[segs + 1];
        for (int i = 0; i <= segs; i++)
        {
            float t = Tau * i / segs;
            float sn = Sin(t), d = 1f + sn * sn;
            pts[i] = new(cx + a * Cos(t) / d, cy + a * sn * Cos(t) / d);
        }
        return pts;
    }

    /// An outward spiral from the centre (cx, cy), turns turns, ending at radius r1.
    static Vector2[] Spiral(float cx, float cy, float r0, float r1, float turns, float a0, int segs)
    {
        var pts = new Vector2[segs + 1];
        for (int i = 0; i <= segs; i++)
        {
            float k = i / (float)segs;
            float a = a0 + Tau * turns * k, r = Lerp(r0, r1, k);
            pts[i] = new(cx + Cos(a) * r, cy + Sin(a) * r);
        }
        return pts;
    }

    /// A star polygon {n/k} inscribed in radius r, one point straight down (inverted), as one closed polyline.
    static Vector2[] Star(float cx, float cy, float r, int n, int k)
    {
        var pts = new Vector2[n + 1];
        for (int i = 0; i <= n; i++)
        {
            float a = PI * 0.5f + Tau * ((i * k) % n) / n;
            pts[i] = new(cx + Cos(a) * r, cy + Sin(a) * r);
        }
        return pts;
    }

    static readonly Vector2[][][] All =
    {
        // 0 trident-fork: a staff splitting into two arms
        new[] { L(0f, 1f, 0f, -1f), L(0f, -0.05f, -0.7f, -0.8f), L(0f, -0.05f, 0.7f, -0.8f) },
        // 1 horned: a staff with a triangle bowed off it
        new[] { L(-0.3f, 1f, -0.3f, -1f), L(-0.3f, -0.65f, 0.55f, -0.15f, -0.3f, 0.35f) },
        // 2 two barbs
        new[] { L(-0.3f, 1f, -0.3f, -1f), L(-0.3f, -0.9f, 0.6f, -0.3f), L(-0.3f, -0.15f, 0.6f, 0.45f) },
        // 3 open wedge with a seed
        new[] { L(0.5f, -0.75f, -0.45f, 0f, 0.5f, 0.75f), L(0.62f, -0.02f, 0.62f, 0.02f) },
        // 4 cross
        new[] { L(-0.7f, -0.8f, 0.7f, 0.8f), L(0.7f, -0.8f, -0.7f, 0.8f) },
        // 5 diamond on legs
        new[] { L(0f, -0.95f, 0.6f, -0.4f, 0f, 0.15f, -0.6f, -0.4f, 0f, -0.95f), L(0f, 0.15f, 0.6f, 0.95f), L(0f, 0.15f, -0.6f, 0.95f) },
        // 6 bowtie
        new[] { L(-0.7f, -0.8f, 0.7f, 0.8f, 0.7f, -0.8f, -0.7f, 0.8f, -0.7f, -0.8f) },
        // 7 staff with notches
        new[] { L(0f, -1f, 0f, 1f), L(-0.3f, -0.55f, 0.3f, -0.55f), L(-0.3f, 0.55f, 0.3f, 0.55f) },
        // 8 lightning
        new[] { L(0.5f, -1f, -0.4f, -0.25f, 0.4f, 0.25f, -0.5f, 1f) },
        // 9 hooked staff
        new[] { L(0f, -1f, 0f, 1f), L(0f, -1f, 0.55f, -0.5f), L(0f, 1f, -0.55f, 0.5f) },
        // 10 double bow
        new[] { L(-0.35f, -1f, -0.35f, 1f), L(-0.35f, -1f, 0.45f, -0.5f, -0.35f, 0f), L(-0.35f, 0f, 0.5f, 0.5f, -0.35f, 1f) },
        // 11 ringed slash
        new[] { Arc(0f, 0f, 0.62f, 0.62f, 0f, Tau, 14), L(-0.45f, 0.75f, 0.45f, -0.75f) },
        // 12 eye
        new[] { L(-0.85f, 0f, 0f, -0.5f, 0.85f, 0f, 0f, 0.5f, -0.85f, 0f), L(0f, -0.08f, 0f, 0.08f) },
        // 13 horned crescent
        new[] { Arc(0f, 0.1f, 0.6f, 0.6f, 0.15f * PI, 0.85f * PI, 8), L(-0.5f, -0.1f, -0.7f, -0.8f), L(0.5f, -0.1f, 0.7f, -0.8f) },

        // Silence set: 14 stitched seam: a sealed mouth
        new[] { L(-0.85f, 0f, 0.85f, 0f), L(-0.6f, -0.32f, -0.6f, 0.32f), L(-0.3f, -0.32f, -0.3f, 0.32f), L(0f, -0.32f, 0f, 0.32f), L(0.3f, -0.32f, 0.3f, 0.32f), L(0.6f, -0.32f, 0.6f, 0.32f) },
        // 15 muted: a ring struck through, with a stilled wave inside
        new[] { Arc(0f, 0f, 0.8f, 0.8f, 0f, Tau, 16), L(-0.56f, -0.56f, 0.56f, 0.56f), L(-0.4f, 0.12f, 0.4f, 0.12f) },
        // 16 closed eye: a lid with lashes
        new[] { Arc(0f, -0.35f, 0.85f, 0.7f, 0.15f * PI, 0.85f * PI, 8), L(-0.55f, 0.3f, -0.65f, 0.7f), L(0f, 0.38f, 0f, 0.85f), L(0.55f, 0.3f, 0.65f, 0.7f) },
        // 17 hush: a bar over a falling mark
        new[] { L(-0.8f, -0.55f, 0.8f, -0.55f), L(0f, -0.55f, 0f, 0.9f), L(-0.35f, 0.35f, 0f, 0.9f, 0.35f, 0.35f) },

        // Infernal set: 18 leviathan cross: a double cross over an infinity
        new[] { L(0f, -1f, 0f, 0.46f), L(-0.42f, -0.72f, 0.42f, -0.72f), L(-0.64f, -0.30f, 0.64f, -0.30f), Eight(0f, 0.74f, 0.66f, 20) },
        // 19 the horned one: an inverted triangle, horned, with a single eye
        new[] { L(-0.74f, -0.34f, 0.74f, -0.34f, 0f, 0.96f, -0.74f, -0.34f), L(-0.74f, -0.34f, -0.96f, -0.96f), L(0.74f, -0.34f, 0.96f, -0.96f), L(-0.22f, -0.02f, 0f, 0.1f, 0.22f, -0.02f, 0f, -0.14f, -0.22f, -0.02f) },
        // 20 inverted cross
        new[] { L(0f, -1f, 0f, 1f), L(-0.55f, 0.34f, 0.55f, 0.34f) },
        // 21 eye in a triangle
        new[] { L(0f, -0.96f, 0.88f, 0.8f, -0.88f, 0.8f, 0f, -0.96f), L(-0.46f, 0.24f, 0f, -0.02f, 0.46f, 0.24f, 0f, 0.5f, -0.46f, 0.24f), L(0f, 0.14f, 0f, 0.34f) },
        // 22 ram-horn spiral
        new[] { Spiral(0f, 0f, 0.06f, 0.92f, 1.55f, 0.6f, 22) },
        // 23 serpent: an S with a forked tongue
        new[] { L(0.5f, -0.78f, 0.1f, -0.98f, -0.4f, -0.78f, -0.4f, -0.4f, 0.4f, -0.04f, 0.5f, 0.4f, 0.2f, 0.8f, -0.4f, 0.96f), L(0.5f, -0.78f, 0.66f, -0.9f), L(0.5f, -0.78f, 0.7f, -0.7f) },
        // 24 trident
        new[] { L(0f, -0.96f, 0f, 1f), L(-0.6f, -0.96f, -0.6f, -0.22f), L(0.6f, -0.96f, 0.6f, -0.22f), Arc(0f, -0.22f, 0.6f, 0.56f, 0f, PI, 8), L(-0.8f, -0.72f, -0.6f, -0.96f, -0.4f, -0.72f), L(0.4f, -0.72f, 0.6f, -0.96f, 0.8f, -0.72f), L(-0.2f, -0.74f, 0f, -0.96f, 0.2f, -0.74f) },
        // 25 skull
        new[] { Arc(0f, -0.2f, 0.74f, 0.72f, PI, Tau, 12), L(-0.74f, -0.2f, -0.6f, 0.34f, -0.34f, 0.46f, -0.34f, 0.94f, 0.34f, 0.94f, 0.34f, 0.46f, 0.6f, 0.34f, 0.74f, -0.2f), L(-0.46f, -0.28f, -0.14f, -0.28f, -0.3f, 0.06f, -0.46f, -0.28f), L(0.46f, -0.28f, 0.14f, -0.28f, 0.3f, 0.06f, 0.46f, -0.28f), L(0f, 0.12f, -0.08f, 0.32f, 0.08f, 0.32f, 0f, 0.12f), L(-0.17f, 0.66f, -0.17f, 0.94f), L(0f, 0.62f, 0f, 0.94f), L(0.17f, 0.66f, 0.17f, 0.94f) },
        // 26 ouroboros: a ring that has begun to eat itself
        new[] { Arc(0f, 0f, 0.8f, 0.8f, 0.3f, 5.9f, 20), L(0.9f, 0.4f, 0.76f, 0.26f, 0.98f, 0.18f), L(0f, -0.06f, 0f, 0.06f) },
        // 27 spade: a barbed tail-tip on its stem
        new[] { L(0f, -0.96f, 0.52f, -0.3f, 0f, 0.14f, -0.52f, -0.3f, 0f, -0.96f), L(0f, 0.14f, 0f, 0.4f, 0.22f, 0.7f, 0f, 0.96f) },
        // 28 hellfire: three flames
        new[] { L(-0.6f, 0.96f, -0.82f, 0.4f, -0.6f, 0.0f, -0.38f, 0.4f, -0.6f, 0.96f), L(0f, 0.96f, -0.26f, 0.2f, 0f, -0.96f, 0.26f, 0.2f, 0f, 0.96f), L(0.6f, 0.96f, 0.38f, 0.4f, 0.6f, 0.0f, 0.82f, 0.4f, 0.6f, 0.96f) },
        // 29 the sealed star: a pentagram in its circle
        new[] { Arc(0f, 0f, 0.92f, 0.92f, 0f, Tau, 18), Star(0f, 0f, 0.78f, 5, 2) },
        // 30 the claw: three barbed strokes torn from one point
        new[] { L(-0.7f, -0.9f, -0.1f, 0.0f, -0.5f, 0.95f), L(0f, -0.96f, 0.14f, 0.1f, -0.06f, 0.96f), L(0.7f, -0.9f, 0.34f, 0.0f, 0.4f, 0.95f) },
    };
}

/// How a sigil stack moves: the lean wanders and lurches when the cast lands, swings slowly round, and breathes.
internal readonly record struct SigilSway(float BaseTilt, float TiltSway, float Precession, float LurchTilt, float LurchSeconds, float BreathBase, float BreathAmp)
{
    /// The lean in radians; it tips further as the status lifts. Effects add their own extras after.
    public float Tilt(float age, float leave)
        => BaseTilt + TiltSway * Sin(age * 0.23f + 1.3f) + LurchTilt * Exp(-age / LurchSeconds) + 0.10f * leave;

    public float Azimuth(float start, float dir, float age) => start + dir * Precession * age;

    public float Breath(float age) => BreathBase + BreathAmp * Sin(age * 1.9f + 0.7f);
}

/// A sigil stack's camera for one cast: SigilSway plus the cast's swing direction. Update once per Emit.
internal sealed class SigilView
{
    readonly SigilSway _sway;
    readonly float _distance;
    float _azimuth, _dir = 1f;

    public LayerCamera Cam;
    public float Breath = 1f;

    public SigilView(in SigilSway sway, float distance = 1500f) { _sway = sway; _distance = distance; }

    public void Begin(int seed)
    {
        _azimuth = Hash01(seed + 1) * Tau;
        _dir = Sign(seed + 2);
    }

    /// extraTilt adds to the lean (times tiltScale), shift moves the origin, distanceScale zooms.
    public void Update(in CastFrame f, float extraTilt = 0f, Vector2 shift = default, float distanceScale = 1f, float tiltScale = 1f)
    {
        float tilt = (_sway.Tilt(f.Age, 0f) + extraTilt) * tiltScale + 0.10f * f.Leave;
        Cam = new(f.Center + shift, _distance * f.Px * distanceScale, tilt, _sway.Azimuth(_azimuth, _dir, f.Age));
        Breath = _sway.Breath(f.Age);
    }
}

/// Shared by the strokes drawn out of light: resamples a path evenly by arc length and computes brightness per sample.
internal sealed class LightStrand
{
    public const int MaxSamples = 1100;

    public readonly Vector2[] Pts = new Vector2[MaxSamples];
    public readonly Vector2[] Nrm = new Vector2[MaxSamples];
    public readonly float[]   Arc = new float[MaxSamples];
    public readonly float[]   Lum = new float[MaxSamples];
    public readonly float[]   Half = new float[MaxSamples];
    public readonly uint[]    Col = new uint[MaxSamples];
    public int Count;

    /// Samples along the first visibleLen px of the path: every original corner is kept
    public void Resample(StrandPath path, float visibleLen, float stepPx)
    {
        float total = path.Length;
        visibleLen = Min(visibleLen, total);
        stepPx = Max(1f, stepPx);

        // Coarsen rather than overflow: a very long path just gets a larger step.
        if (visibleLen / stepPx + path.Count > MaxSamples - 2) stepPx = visibleLen / (MaxSamples - 2 - path.Count);

        int n = 0;
        Pts[n] = path.Points[0]; Arc[n] = 0f; n++;
        for (int i = 1; i < path.Count && n < MaxSamples - 1; i++)
        {
            float a0 = path.Arc[i - 1], a1 = path.Arc[i];
            float len = a1 - a0;
            if (len < 1e-4f) continue;

            bool last = a1 >= visibleLen;
            if (last) { a1 = visibleLen; len = a1 - a0; if (len < 1e-3f) break; }

            int pieces = Math.Max(1, (int)Ceiling(len / stepPx));
            Vector2 p0 = path.Points[i - 1], p1 = path.Points[i];
            float full = path.Arc[i] - a0;
            for (int k = 1; k <= pieces && n < MaxSamples; k++)
            {
                float t = k / (float)pieces;
                Pts[n] = Vector2.Lerp(p0, p1, t * len / full);
                Arc[n] = a0 + len * t;
                n++;
            }
            if (last) break;
        }
        Count = n;
        MeshBuilder.MiterNormals(Pts.AsSpan(0, Count), Nrm.AsSpan(0, Count));
    }

    /// Fills Lum (about 0.5 to 1.7): a slow shimmer, three pulses running along the line, a flicker while agitated.
    public void Light(in StrokePrimitive s, float time, float total, float width, float px, float dashPeriod)
    {
        bool closed = s.Closed;
        float agit = Saturate(s.Agitation);
        float pulseW = Max(34f * px, width * 2.4f);

        Span<float> at = stackalloc float[3];
        Span<float> gain = stackalloc float[3];
        for (int k = 0; k < 3; k++)
        {
            float h = Hash01(s.Seed * 13 + k * 101 + 5);
            float speed = (110f + 120f * Hash01(s.Seed + k * 37 + 9)) * px * (h < 0.5f ? 1f : -1f);
            float p = (Hash01(s.Seed + k * 17 + 3) + s.Phase * 0.173f + time * speed / Max(total, 1f)) % 1f;
            at[k] = (p < 0f ? p + 1f : p) * total;
            gain[k] = 0.62f + 0.38f * Hash01(s.Seed + k * 29 + 1);
        }

        float shimmerPhase = s.Phase * 2.1f + time * 1.15f;
        for (int i = 0; i < Count; i++)
        {
            float a = Arc[i];
            float lum = 0.60f + 0.10f * Sin(shimmerPhase + a * 0.0042f) + 0.05f * Sin(time * 3.1f + a * 0.011f);

            for (int k = 0; k < 3; k++)
            {
                float d = Abs(a - at[k]);
                if (closed) d = Min(d, total - d);
                float g = d / pulseW;
                if (g < 3f) lum += gain[k] * 0.95f * Exp(-g * g);
            }

            if (agit > 0.001f) lum += agit * (0.35f + 0.25f * Sin(time * 37f + a * 0.05f));

            if (dashPeriod > 0f)
            {
                float u = a / dashPeriod;
                u -= Floor(u);
                const float duty = 0.58f, soft = 0.10f;
                float mask = Smooth(u / soft) * (1f - Smooth((u - (duty - soft)) / soft));
                lum *= mask;
            }
            Lum[i] = lum;
        }
    }

    /// The dash period that fits a whole number of times into a closed loop (no stub at the seam), or the plain period.
    public static float FitDash(float period, float total, bool closed) =>
        closed && period > 1f ? total / Max(1f, Round(total / period)) : period;
}

/// Light drawn as a line: a wide soft bloom, an orchid glow, a hot-pink body and a pale core
public sealed class StrokeSigil : IStrokeMaterial
{
    readonly string _name;
    readonly Palette _palette;
    readonly StrokeEmission[] _shed;
    readonly ImpactEmission[] _hit;

    public StrokeSigil() : this("stroke.sigil", CurseColor.Glow, "particle.mote", "sigil", "sigils", "arcane", "neon") { }

    /// The same line of light in another palette: one per theme (see stroke.brand); moteMaterial is what it sheds.
    internal StrokeSigil(string name, Palette palette, string moteMaterial, params string[] words)
    {
        _name = name;
        _palette = palette;
        NaturalLanguageWords = words;

        // Sheds a faint trickle of light, mostly up and a little away from the line; a slamming seal throws a burst.
        _shed = new StrokeEmission[]
        {
            new(Role: PrimitiveRole.Mote,
                DensityPer100px: 0.30f,
                SpeedMin: 6f, SpeedMax: 26f,
                LifespanMin: 1.3f, LifespanMax: 2.6f,
                SizeMin: 1.6f, SizeMax: 3.6f,
                SpreadRadians: 1.5f,
                BiasVelocity: new Vector2(0f, -16f),
                RenderMaterial: moteMaterial),
        };
        _hit = new ImpactEmission[]
        {
            new(Role: PrimitiveRole.Mote,
                CountMin: 9, CountMax: 18,
                SpeedMin: 140f, SpeedMax: 560f,
                LifespanMin: 0.7f, LifespanMax: 1.6f,
                SizeMin: 3f, SizeMax: 7f,
                ConeRadians: 1.0f,
                Gravity: new Vector2(0f, -30f),
                RenderMaterial: moteMaterial),
        };
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    static readonly LightStrand Strand = new();
    static readonly MeshBuilder Mb = new();

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        if (!s.Visible(in ctx, out float alpha, out float reveal)) return;

        float total = path.Length;
        if (total < 4f) return;

        float px = ctx.ScreenScale;
        float width = Max(3f * px, s.WidthHint);
        float depth = Saturate(s.Depth);
        float visibleLen = total * reveal;

        float dash = s.Dash > 0f ? LightStrand.FitDash(s.Dash * px, total, s.Closed) : 0f;
        float step = Math.Clamp(width * 1.4f, 12f * px, 20f * px);
        if (dash > 0f) step = Min(step, dash * 0.2f);

        var st = Strand;
        st.Resample(path, visibleLen, step);
        st.Light(in s, ctx.Time, total, width, px, dash);
        int n = st.Count;

        // Far light is dimmer, softer and cooler (its hot end of the ramp is the first thing the haze takes).
        float near = 1f - 0.55f * depth;
        float soften = 1f + 0.9f * depth;
        float heat = 0.18f * depth;

        var pts = st.Pts.AsSpan(0, n);
        var nrm = st.Nrm.AsSpan(0, n);
        var half = st.Half.AsSpan(0, n);
        var col = st.Col.AsSpan(0, n);
        var lum = st.Lum.AsSpan(0, n);
        bool overridden = ColorOverrideActive;

        Mb.Clear();

        // 1. Bloom: a wide, faint tent, strongest where the light is (stronger on a thin line, which has no glow ribbon).
        bool fat = width >= 13f * px;
        float reach = Max(8f * px, width * 0.9f * soften);
        float bloom = fat ? 0.17f : 0.27f;
        for (int i = 0; i < n; i++)
        {
            half[i] = reach;
            col[i] = Tint(_palette.Sample(0.20f), alpha * bloom * near * Min(lum[i], 1.6f), overridden);
        }
        Mb.Tent(pts, nrm, half, col);

        // 2. Glow.
        if (fat)
        {
            float glowHalf = Max(0.8f * px, width * 0.10f);
            float glowFeather = Max(3f * px, width * 0.34f * soften);
            for (int i = 0; i < n; i++)
            {
                half[i] = glowHalf;
                col[i] = Tint(_palette.Sample(0.36f + 0.12f * lum[i] - heat), alpha * 0.46f * near * Min(lum[i], 1.5f), overridden);
            }
            Mb.Ribbon(pts, nrm, half, col, glowFeather);
        }

        // 3. Body.
        float bodyHalf = Max(0.8f * px, width * 0.060f);
        for (int i = 0; i < n; i++)
        {
            half[i] = bodyHalf;
            col[i] = Tint(_palette.Sample(0.50f + 0.34f * (lum[i] - 0.55f) - heat), alpha * 0.92f * near * Min(lum[i], 1.25f), overridden);
        }
        Mb.Ribbon(pts, nrm, half, col, 1.0f * px);

        // 4. Core: the hot line down the middle, only where the light is up (not on a line too faint to show one).
        if (alpha * near > 0.35f)
        {
            float coreHalf = Max(0.5f * px, width * 0.024f);
            for (int i = 0; i < n; i++)
            {
                half[i] = coreHalf;
                float k = Saturate((lum[i] - 0.35f) / 0.9f);
                col[i] = Tint(_palette.Sample(0.88f), alpha * near * (0.30f + 0.70f * k), overridden);
            }
            Mb.Ribbon(pts, nrm, half, col, 0.8f * px);
        }

        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));

        // The pen: a bright pip where the line is still drawing itself.
        if (reveal < 0.999f && s.TipFlare > 0.001f)
            DrawTip(dl, pts[n - 1], width, Saturate(s.TipFlare) * alpha, ctx);
    }

    static uint Tint(uint rgb, float a, bool overridden) => DrawHelpers.Tint(rgb, a, overridden);

    void DrawTip(ImDrawListPtr dl, Vector2 tip, float width, float k, in MaterialContext ctx)
    {
        if (k <= 0.004f) return;
        Span<float> rr = stackalloc float[2] { width * 0.35f, width * 1.1f };
        Span<uint> cc = stackalloc uint[2]
        {
            WithAlpha(_palette.Sample(0.62f), 0.40f * k),
            WithAlpha(_palette.Sample(0.35f), 0f),
        };
        MeshDraw.Radial(dl, tip, MeshDraw.WhiteUv(ctx.Time), WithAlpha(_palette.Sample(1f), 0.95f * k),
                        10, rr, cc, 0f, 1f, 0, 0f);
    }

    public ReadOnlySpan<StrokeEmission> Emissions => _shed;

    public ReadOnlySpan<ImpactEmission> ImpactEmissions => _hit;
}

/// A bare band of soft light along a path, no line in it: lay it under any stroke (chain, rope) to wrap it in glow.
public sealed class StrokeGlow : IStrokeMaterial
{
    readonly string _name;
    readonly Palette _palette;

    public StrokeGlow() : this("stroke.glow", CurseColor.Glow, "glow", "halo", "aura") { }

    /// The same band of light in another palette: one registered per theme (see stroke.corona).
    internal StrokeGlow(string name, Palette palette, params string[] words)
    {
        _name = name;
        _palette = palette;
        NaturalLanguageWords = words;
    }

    public string Name => _name;
    public string[] NaturalLanguageWords { get; }

    static readonly LightStrand Strand = new();
    static readonly MeshBuilder Mb = new();

    public void Draw(ImDrawListPtr dl, in StrokePrimitive s, in MaterialContext ctx)
    {
        var path = s.Path;
        float alpha = s.Brightness * ctx.Alpha;
        if (path.Count < 2 || alpha <= 0.004f || s.Reveal <= 0.001f) return;

        float total = path.Length;
        if (total < 4f) return;

        float px = ctx.ScreenScale;
        float width = Max(6f * px, s.WidthHint);
        float depth = Saturate(s.Depth);

        // The glow is soft, so it can be sampled coarsely.
        var st = Strand;
        st.Resample(path, total * Saturate(s.Reveal), Math.Clamp(width * 0.6f, 12f * px, 24f * px));
        st.Light(in s, ctx.Time, total, width, px, 0f);
        int n = st.Count;

        float near = 1f - 0.5f * depth;
        var half = st.Half.AsSpan(0, n);
        var col = st.Col.AsSpan(0, n);
        bool overridden = ColorOverrideActive;

        for (int i = 0; i < n; i++)
        {
            half[i] = width * 0.5f;
            float l = Min(st.Lum[i], 1.7f);
            col[i] = DrawHelpers.Tint(_palette.Sample(0.26f + 0.22f * l), alpha * 0.30f * near * l, overridden);
        }

        Mb.Clear();
        Mb.Tent(st.Pts.AsSpan(0, n), st.Nrm.AsSpan(0, n), half, col);
        Mb.Flush(dl, MeshDraw.WhiteUv(ctx.Time));
    }
}
