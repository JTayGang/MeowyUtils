namespace RealDebuffs.Effects.Framework.Anatomy;

/// What other systems may do to a held body without knowing how it is solved: shove it, or tether part of its trunk.
/// Safe to call from the framework thread; the render hook picks the values up on its next frame. Nothing here reaches
/// the game: it only changes how the body is drawn while the hold already has it.
public interface IHeldBody
{
    /// True while any part of the body is being simulated, which is the only time pins and shoves act.
    bool IsBodyHeld { get; }

    /// Adds a velocity (metres per second, world) at a joint: a hit, a yank, a jolt.
    void Nudge(BodyJoint joint, Vector3 velocity);

    /// Ties a trunk joint (pelvis, spine1, chest, neck or head) to a world point, or moves an existing tie of the same
    /// key. grip is 0 to 1. False when the joint cannot be pinned or all pin slots are taken.
    bool SetPin(string key, BodyJoint joint, Vector3 world, float grip);

    void ClearPin(string key);
}

/// The thread-safe mailbox behind IHeldBody.
public sealed class HeldBodyInputs
{
    public const int MaxPins = 3;       // the solver has room for this many beyond the hold's own
    const int MaxPendingNudges = 32;
    const float MaxNudge = 8f;          // metres per second; anything faster only fights the joint limits

    readonly object _gate = new();
    readonly Dictionary<string, SuspensionHold> _pins = new();
    readonly Queue<(BodyJoint Joint, Vector3 Velocity)> _nudges = new();

    /// Spine2 belongs to the hold's own back support, and limb ends belong to the limb holds.
    public static bool CanPin(BodyJoint joint)
        => joint is BodyJoint.Pelvis or BodyJoint.Spine1 or BodyJoint.Chest or BodyJoint.Neck or BodyJoint.Head;

    public void Nudge(BodyJoint joint, Vector3 velocity)
    {
        if ((uint)joint >= (uint)TentacleJoints.Count || !TentaclePoseMath.IsFinite(velocity)) return;
        float speed = velocity.Length();
        if (speed > MaxNudge) velocity *= MaxNudge / speed;
        lock (_gate)
            if (_nudges.Count < MaxPendingNudges) _nudges.Enqueue((joint, velocity));
    }

    public bool SetPin(string key, BodyJoint joint, Vector3 world, float grip)
    {
        if (string.IsNullOrEmpty(key) || !CanPin(joint) || !TentaclePoseMath.IsFinite(world) || !float.IsFinite(grip)) return false;
        lock (_gate)
        {
            if (!_pins.ContainsKey(key) && _pins.Count >= MaxPins) return false;
            foreach (var other in _pins)
                if (other.Key != key && other.Value.Joint == joint) return false; // one pin per joint
            _pins[key] = new SuspensionHold { Active = grip > 0f, Joint = joint, Anchor = world, Grip = Saturate(grip) };
            return true;
        }
    }

    public void ClearPin(string key)
    {
        lock (_gate) _pins.Remove(key ?? string.Empty);
    }

    public void Clear()
    {
        lock (_gate) { _pins.Clear(); _nudges.Clear(); }
    }

    /// The hold's own grips followed by the external pins; returns how many were written.
    public int Compose(ReadOnlySpan<SuspensionHold> own, Span<SuspensionHold> into)
    {
        own.CopyTo(into);
        int n = own.Length;
        lock (_gate)
            foreach (var pin in _pins)
            {
                if (!pin.Value.Active || n >= into.Length) continue;
                // A tether on a joint the hold is also supporting replaces the support: the solver takes one pin per joint.
                for (int i = 0; i < own.Length; i++)
                    if (into[i].Active && into[i].Joint == pin.Value.Joint) into[i] = default;
                into[n++] = pin.Value;
            }
        return n;
    }

    /// Hands queued shoves to the solver; with no held body they are simply dropped.
    public void Deliver(TentacleRagdoll? body)
    {
        lock (_gate)
            while (_nudges.TryDequeue(out var nudge))
                body?.Nudge(nudge.Joint, nudge.Velocity);
    }
}
