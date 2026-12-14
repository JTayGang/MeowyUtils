using System.Numerics;

namespace FPSBooster;

/// <summary>
/// What the tentacle renderers need from the camera. <see cref="ViewProjection"/> places geometry on screen and encodes
/// its depth. Filled by CollisionProbe.TryCaptureOverlayCamera at draw time.
/// </summary>
internal readonly record struct OverlayCamera(
    Matrix4x4 ViewProjection,
    Vector3 Position,
    float ProjectionScaleY);   // |M22| of the projection: turns a world radius into pixels
