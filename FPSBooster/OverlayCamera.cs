using System;
using System.Numerics;

namespace FPSBooster;

// Pure (System.Numerics only). The game reads live in CollisionProbe.TryCaptureOverlayCamera.

/// <summary>
/// The camera of the frame on screen, for overlays drawn at UiBuilder.Draw time.
/// Screen placement uses the render camera's view with its steady projection; depth tests use the same view with the
/// jittered projection the scene depth buffer was rendered with. Control.ViewProjectionMatrix, used before, trails the
/// render camera by one sample, which shows as the overlay dragging while the camera turns.
/// </summary>
internal readonly record struct OverlayCamera(
    Matrix4x4 ViewProjection,
    Matrix4x4 DepthViewProjection,
    Matrix4x4 ControlViewProjection,
    Vector3 Position,
    float ProjectionScaleY,
    bool DepthFromRenderCamera)
{
    public static OverlayCamera From(Matrix4x4 renderView, in Matrix4x4 projection, in Matrix4x4 jitteredProjection,
        in Matrix4x4 controlViewProjection)
    {
        // The render camera stores an affine view; its homogeneous element is not filled in.
        renderView.M44 = 1f;
        Vector3 position = Matrix4x4.Invert(renderView, out Matrix4x4 world) ? world.Translation : Vector3.Zero;

        // If the jittered projection is not the reversed-Z one the depth buffer uses, keep the matrix that is known to
        // match depth rather than producing a tentacle that is always hidden or never hidden.
        bool reversed = IsReversedZ(jitteredProjection);
        return new OverlayCamera(
            renderView * projection,
            reversed ? renderView * jitteredProjection : controlViewProjection,
            controlViewProjection,
            position,
            MathF.Abs(projection.M22),
            reversed);
    }

    /// <summary>The previous behaviour, for side-by-side comparison in game.</summary>
    public OverlayCamera UsingControlMatrix()
        => this with { ViewProjection = ControlViewProjection, DepthViewProjection = ControlViewProjection };

    /// <summary>True when nearer points get the larger device depth, within (0, 1].</summary>
    public static bool IsReversedZ(in Matrix4x4 projection)
    {
        // Whichever sign of view-space Z gives a positive clip W is "in front of the camera".
        float forward = -projection.M34 + projection.M44 > 0f ? -1f : 1f;
        float nearDepth = DeviceDepth(projection, forward * 1f);
        float farDepth = DeviceDepth(projection, forward * 10f);
        return farDepth > 0f && nearDepth > farDepth && nearDepth <= 1.0001f;
    }

    private static float DeviceDepth(in Matrix4x4 p, float viewZ)
    {
        float w = viewZ * p.M34 + p.M44;
        return w > 0f ? (viewZ * p.M33 + p.M43) / w : -1f;
    }

    /// <summary>How far, in pixels, the two camera sources place the same world point. Zero while the camera is still.</summary>
    public float ControlDisagreementPixels(Vector3 world, Vector2 viewportSize)
    {
        Vector4 a = Vector4.Transform(new Vector4(world, 1f), ViewProjection);
        Vector4 b = Vector4.Transform(new Vector4(world, 1f), ControlViewProjection);
        if (a.W <= 0.05f || b.W <= 0.05f)
            return 0f;
        var delta = new Vector2(a.X / a.W - b.X / b.W, a.Y / a.W - b.Y / b.W) * 0.5f * viewportSize;
        return delta.Length();
    }
}
