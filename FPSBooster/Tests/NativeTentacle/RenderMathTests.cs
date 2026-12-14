using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class RenderMathTests
{
    public static void Run()
    {
        Frames();
        Camera();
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

    static void Camera()
    {
        T.Section("Overlay camera");
        var eye = new Vector3(104f, 23f, -244f);
        Matrix4x4 view = Matrix4x4.CreateLookAt(eye, new Vector3(100f, 21f, -250f), Vector3.UnitY);
        var reversed = new Matrix4x4(1.4f, 0, 0, 0, 0, 2.4f, 0, 0, 0, 0, 0, -1, 0, 0, 0.1f, 0);
        Matrix4x4 jittered = reversed;
        jittered.M31 = 0.0004f;
        jittered.M32 = -0.0003f;
        Matrix4x4 affine = view;
        affine.M44 = 0f;   // as the game's render camera leaves it
        Matrix4x4 control = view * reversed;

        OverlayCamera camera = OverlayCamera.From(affine, reversed, jittered, control);
        T.Check("empty M44 is filled in", Vector3.Distance(camera.Position, eye) < 0.01f, $"eye {camera.Position}");
        var point = new Vector4(100f, 21f, -250f, 1f);
        Vector4 screen = Vector4.Transform(point, camera.ViewProjection), depth = Vector4.Transform(point, camera.DepthViewProjection);
        T.Check("jitter moves x/y only, not device depth", MathF.Abs(screen.Z / screen.W - depth.Z / depth.W) < 1e-7f
            && MathF.Abs(screen.X / screen.W - depth.X / depth.W) > 1e-5f);
        T.Check("reversed-Z accepted", camera.DepthFromRenderCamera);

        Matrix4x4 standard = Matrix4x4.CreatePerspectiveFieldOfView(0.8f, 16f / 9f, 0.1f, 1000f);
        OverlayCamera fallback = OverlayCamera.From(affine, reversed, standard, control);
        T.Check("standard-Z depth projection falls back to the Control matrix",
            !fallback.DepthFromRenderCamera && fallback.DepthViewProjection == control);

        var viewport = new Vector2(1920f, 1080f);
        T.Check("no drag reported while both sources agree", camera.ControlDisagreementPixels(new(100f, 21f, -250f), viewport) < 0.05f);
        OverlayCamera trailing = OverlayCamera.From(affine, reversed, jittered, Matrix4x4.CreateRotationY(0.01f, eye) * control);
        float drag = trailing.ControlDisagreementPixels(new(100f, 21f, -250f), viewport);
        T.Check("a trailing Control matrix shows up in pixels", drag > 5f, $"{drag:F1} px for 0.01 rad");
        T.Check("comparison toggle uses the Control matrix for both",
            trailing.UsingControlMatrix().ViewProjection == trailing.ControlViewProjection
            && trailing.UsingControlMatrix().DepthViewProjection == trailing.ControlViewProjection);
    }
}
