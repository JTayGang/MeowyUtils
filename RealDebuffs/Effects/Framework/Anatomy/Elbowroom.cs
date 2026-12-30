namespace RealDebuffs.Effects.Framework.Anatomy;

/// One of several long things that must not run through each other: the line it would take by itself, how thick it is, and how far it has been moved aside.
public sealed class Rope(int count)
{
    public readonly Vector3[] Line = new Vector3[count], Aside = new Vector3[count];
    /// Radius at each point, and how freely the point may be moved, 0..1: not where it is rooted, nor where it is wound round something.
    public readonly float[] Tube = new float[count], Give = new float[count];
    public float Floor = float.NegativeInfinity;
    internal readonly Vector3[] Speed = new Vector3[count], Push = new Vector3[count], Sum = new Vector3[count];
    internal readonly float[] Weight = new float[count];
    internal Vector3 Low, High;

    public void Rest() { Array.Clear(Aside); Array.Clear(Speed); }
}

/// Moves ropes aside where they would run through each other. What is wanted is worked out from the lines they would take by themselves, never from where
/// they have been moved to, so it cannot chase itself; and of two that cross, each stays on the side it is on until they are well past each other.
public static class Elbowroom
{
    const float Gap = 0.015f, Rate = 13f;
    const int Passes = 3;

    public static void Part(ReadOnlySpan<Rope> ropes, float dt)
    {
        foreach (var r in ropes) Array.Clear(r.Push);
        for (int pass = 0; pass < Passes; pass++)
        {
            foreach (var r in ropes)
            {
                Array.Clear(r.Weight); Array.Clear(r.Sum);
                r.Low = new Vector3(float.MaxValue); r.High = new Vector3(float.MinValue);
                for (int i = 0; i < r.Line.Length; i++)
                {
                    Vector3 p = r.Line[i] + r.Push[i], thick = new(r.Tube[i] + Gap);
                    r.Low = Vector3.Min(r.Low, p - thick); r.High = Vector3.Max(r.High, p + thick);
                }
            }
            for (int a = 0; a < ropes.Length; a++)
                for (int b = a + 1; b < ropes.Length; b++)
                    Pair(ropes[a], ropes[b]);
            foreach (var r in ropes)
                for (int i = 0; i < r.Line.Length; i++)
                    if (r.Weight[i] > 0f) r.Push[i] += r.Sum[i] / Max(1f, r.Weight[i]);
        }
        // eased, by a critically damped follower solved exactly
        float fall = Exp(-Rate * dt);
        foreach (var r in ropes)
            for (int i = 0; i < r.Line.Length; i++)
            {
                Vector3 e = r.Aside[i] - r.Push[i], j = r.Speed[i] + e * Rate;
                r.Aside[i] = r.Push[i] + (e + j * dt) * fall;
                r.Speed[i] = (r.Speed[i] - j * (Rate * dt)) * fall;
            }
    }

    static void Pair(Rope a, Rope b)
    {
        if (a.Low.X > b.High.X || b.Low.X > a.High.X || a.Low.Y > b.High.Y || b.Low.Y > a.High.Y || a.Low.Z > b.High.Z || b.Low.Z > a.High.Z) return;
        for (int i = 0; i < a.Line.Length - 1; i++)
        {
            Vector3 a0 = a.Line[i] + a.Push[i], a1 = a.Line[i + 1] + a.Push[i + 1], mid = (a0 + a1) * 0.5f;
            float ra = a.Tube[i] + Gap, half = 0.5f * Vector3.Distance(a0, a1);
            if (mid.X + half + ra < b.Low.X || mid.X - half - ra > b.High.X || mid.Y + half + ra < b.Low.Y || mid.Y - half - ra > b.High.Y || mid.Z + half + ra < b.Low.Z || mid.Z - half - ra > b.High.Z) continue;
            for (int k = 0; k < b.Line.Length - 1; k++)
            {
                Vector3 b0 = b.Line[k] + b.Push[k], b1 = b.Line[k + 1] + b.Push[k + 1];
                float need = ra + b.Tube[k], reach = need + half + 0.5f * Vector3.Distance(b0, b1);
                if (Vector3.DistanceSquared(mid, (b0 + b1) * 0.5f) > reach * reach) continue;
                float apart = TentacleBodyShape.Closest(a0, a1, b0, b1, out float t, out Vector3 q);
                if (apart >= need) continue;
                Vector3 along = b1 - b0, off = Vector3.Lerp(a0, a1, t) - q;
                float u = Saturate(Vector3.Dot(q - b0, along) / Max(along.LengthSquared(), 1e-8f));

                // crossing, they pass over or under each other; side by side, they are just drawn apart
                Vector3 across = Vector3.Cross(Vector3.Normalize(a1 - a0 + new Vector3(1e-6f, 0f, 0f)), Vector3.Normalize(along + new Vector3(0f, 1e-6f, 0f)));
                float crossed = Smooth(Saturate((across.Length() - 0.25f) / 0.35f));
                across = TentaclePoseMath.NormalizeOr(across, Vector3.UnitY);
                Vector3 moved = Vector3.Lerp(a.Aside[i], a.Aside[i + 1], t) - Vector3.Lerp(b.Aside[k], b.Aside[k + 1], u);
                float side = Vector3.Dot(off, across), had = Vector3.Dot(moved, across);
                if (Abs(had) > 0.01f && side * had < 0f && Abs(side) < 0.8f * need) { across *= Sign(had); side = -Abs(side); }
                else { if (side < 0f) across = -across; side = Abs(side); }
                Vector3 beside = TentaclePoseMath.NormalizeOr(off + 0.25f * moved, across);
                Vector3 way = TentaclePoseMath.NormalizeOr(Vector3.Lerp(beside * (need - apart), across * (need - side), crossed), across);
                float much = Lerp(need - apart, need - side, crossed);

                float ga = Lerp(a.Give[i], a.Give[i + 1], t), gb = Lerp(b.Give[k], b.Give[k + 1], u);
                // what lies on the ground cannot go lower
                if (way.Y < -0.3f) ga *= Saturate((Lerp(a0.Y, a1.Y, t) - a.Floor) / need); else if (way.Y > 0.3f) gb *= Saturate((q.Y - b.Floor) / need);
                float both = ga + gb;
                if (both < 0.02f) continue;
                much *= Saturate(both / 0.25f);
                Spread(a, i + t, way * (much * ga / both)); Spread(b, k + u, way * (-much * gb / both));
            }
        }
    }

    /// A push at one place bends the rope there, rather than kinking it.
    static void Spread(Rope r, float at, Vector3 push)
    {
        const float Wide = 3.5f;
        for (int i = Math.Max(1, (int)(at - Wide) + 1); i <= Math.Min(r.Line.Length - 1, (int)(at + Wide)); i++)
        {
            float x = (i - at) / Wide, w = 1f - x * x; w *= w;
            r.Sum[i] += push * (w * Saturate(r.Give[i] * 4f)); r.Weight[i] += w;
        }
    }
}
