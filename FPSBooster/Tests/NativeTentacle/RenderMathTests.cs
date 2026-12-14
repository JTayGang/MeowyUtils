using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class RenderMathTests
{
    public static void Run()
    {
        Frames();
    }

    // The frame math moved out of the CPU mesh renderer; compare with that renderer's original loop.
    static void Frames()
    {
        T.Section("Shared tentacle frames (CPU fallback and GPU renderer)");
        var random = new Random(7);
        float worst = 0f, worstSkew = 0f;
        for (int trial = 0; trial < 40; trial++)
        {
            var path = new Vector3[24];
            Vector3 p = new(120f, 4f, -300f);
            Vector3 step = new(0f, 0.09f, 0f);
            for (int i = 0; i < path.Length; i++)
            {
                path[i] = p;
                step += new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * 0.05f;
                p += step;
            }
            bool holding = trial % 2 == 0;
            var centers = new Vector3[TentacleStrandFrames.Count];
            var tangents = new Vector3[TentacleStrandFrames.Count];
            var sides = new Vector3[TentacleStrandFrames.Count];
            var radii = new float[TentacleStrandFrames.Count];
            TentacleStrandFrames.Build(path, 0.065f, holding, centers, tangents, sides, radii);

            Vector3 previousSide = default;
            for (int i = 0; i <= 48; i++)
            {
                float u = i / 48f;
                Vector3 center = TentacleStrandFrames.SampleCatmullRom(path, u);
                Vector3 direction = TentacleStrandFrames.SampleCatmullRom(path, MathF.Min(1f, u + 1f / 48f))
                    - TentacleStrandFrames.SampleCatmullRom(path, MathF.Max(0f, u - 1f / 48f));
                Vector3 tangent = TentacleStrandFrames.NormalizeOr(direction, Vector3.UnitY);
                Vector3 side = i == 0 ? TentacleStrandFrames.SafePerpendicular(tangent)
                    : Vector3.Normalize(previousSide - tangent * Vector3.Dot(previousSide, tangent));
                previousSide = side;
                float held = 0.84f - 0.08f * u;
                if (u > 0.94f) held *= 1f - 0.58f * ((u - 0.94f) / 0.06f);
                float radius = 0.065f * (holding ? held : TentacleProfile.Taper(u));

                worst = MathF.Max(worst, Vector3.Distance(center, centers[i]));
                worst = MathF.Max(worst, MathF.Abs(radius - radii[i]));
                worstSkew = MathF.Max(worstSkew, MathF.Max(Vector3.Distance(tangent, tangents[i]), Vector3.Distance(side, sides[i])));
                worstSkew = MathF.Max(worstSkew, MathF.Abs(Vector3.Dot(sides[i], tangents[i])));
            }
        }
        T.Check("centres and radii match the original mesh code", worst < 1e-4f, $"worst {worst:E1} yalm");
        // float positions near 300 yalms: neighbour differences carry about 1e-3 relative rounding
        T.Check("frames match and stay perpendicular", worstSkew < 6e-3f, $"worst {worstSkew:E1}");
    }
}
