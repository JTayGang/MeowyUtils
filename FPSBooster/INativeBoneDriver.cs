using System;
using System.Numerics;

namespace FPSBooster;

// Pure (System.Numerics only): its own file so Tests/NativeTentacle compiles the very same interface the plugin does.

/// <summary>
/// Something that decides where the native test actor stands and what shape its 16 leash bones take. The probe keeps
/// owning the actor, the Penumbra mod and the Havok pose write; a driver only supplies numbers. Both calls happen on the
/// framework thread. Tentacle Lab is the one implementation.
/// </summary>
public interface INativeBoneDriver
{
    /// <summary>The actor's world position and yaw this frame; false leaves the probe's own placement (in front of the player).</summary>
    bool TryGetPlacement(out Vector3 position, out float yaw);

    /// <summary>
    /// Fills the model-space transform of each of the 16 bones, given the rest pose the probe captured from the live skeleton.
    /// False = write nothing this frame. Non-finite output is discarded by the probe, never written.
    /// </summary>
    bool Solve(float dt, ReadOnlySpan<Vector3> restPositions, ReadOnlySpan<Quaternion> restRotations, ReadOnlySpan<Vector3> restScales,
        Span<Vector3> positions, Span<Quaternion> rotations, Span<Vector3> scales);
}
