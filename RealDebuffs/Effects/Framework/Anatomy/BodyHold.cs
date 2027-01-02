namespace RealDebuffs.Effects.Framework.Anatomy;

/// How one limb is being hauled on: how far it is dragged from where the character's animation wants it (yalms, world), and from where.
public struct LimbPull
{
    public bool Held;
    public Vector3 Pull, Root;
}

/// What is being done with a body: hauled on where it stands; with at least two limbs held, lifted or taken to the ground; or hung on a line by whatever has hold, be it one foot.
public enum HoldTake : byte { Haul, Lift, Pin, Hang }

/// What has hold of the character this frame. An effect fills EffectScene.Hold; the host poses the body by it (HauledBody), or ignores it.
public sealed class BodyHold
{
    /// Left forearm, right forearm, left shin, right shin (TentacleHoldController's order).
    public readonly LimbPull[] Limbs = new LimbPull[TentacleHoldController.Limbs];
    /// Scales every pull.
    public float Strength = 1f;
    /// They are trying to get free just now: how hard, 0..1, over the struggling they do anyway. The host's to say (EscapeTrial.Effort).
    public float Effort;
    /// How much free arms go out for balance, 0..1.
    public float Balance = 1f;

    /// Only hauled on, taken up into the air, or taken down to the ground; and which posture of those there are (Postures): the same number is the same one.
    public HoldTake Take;
    public int Choice;
    /// It weighs on the character enough that they can only walk; or they are held fast and go nowhere. The host may make that so (MovementGrip).
    public bool Slows, Stops;
    /// Their feet do not go where they are told: in which way (Astray), 0 if they do.
    public int Lost;
    /// They are made fast to a place, and get no farther from it than Reach (yalms, level); 0: they are not.
    public Vector3 Tether;
    public float Reach;
    /// They are turning to stone (Statue): how high it has come, of their height, and how far up the arms from the wrists, yalms. 0: they are not. The seed settles what they do about it.
    public float Stone, Hands;
    public int StoneSeed;

    public bool Any
    {
        get { foreach (var l in Limbs) if (l.Held) return true; return false; }
    }

    /// Limbs held or not, there is something to pose the body for.
    public bool Poses => Stone > 0f || Any;

    public void Clear() { Lost = 0; Effort = 0f; Stone = Hands = 0f; StoneSeed = 0; Array.Clear(Limbs); Strength = Balance = 1f; Take = HoldTake.Haul; Choice = 0; Slows = Stops = false; Tether = default; Reach = 0f; }
    public void CopyFrom(BodyHold o) { Lost = o.Lost; Effort = o.Effort; Stone = o.Stone; Hands = o.Hands; StoneSeed = o.StoneSeed; o.Limbs.CopyTo(Limbs, 0); Strength = o.Strength; Balance = o.Balance; Take = o.Take; Choice = o.Choice; Slows = o.Slows; Stops = o.Stops; Tether = o.Tether; Reach = o.Reach; }
}
