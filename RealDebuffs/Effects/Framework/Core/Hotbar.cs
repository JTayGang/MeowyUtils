namespace RealDebuffs.Effects.Framework;

/// A hotbar slot that has something in it, as it stands on the screen this frame: the icon's top left corner and its side in pixels, how opaque the game draws it, a number that stays with that slot, and whether what is in it heals and is being stopped (HealBlocker).
public readonly record struct HotbarSlot(Vector2 Min, float Side, float Alpha, int Key, bool Heals = false)
{
    /// Keys stay below this: sixteen slots to a bar.
    public const int Keys = 256;
}

/// An effect whose hardcore part covers the icons on the hotbars. The host fills EffectScene.Hotbar before it emits. Only a picture over them: the buttons, and what the game keeps about them, are never touched.
public interface IUsesHotbar;

/// How far gone each slot is, 0..1, eased toward what is wanted; the effect decides what that looks like.
public sealed class SlotSpell
{
    readonly float[] _at = new float[HotbarSlot.Keys];

    public void Clear() => Array.Clear(_at);

    /// Moves a slot toward `to`, at most this much of the way a second, and returns where it is.
    public float Step(int key, float to, float dt, float rise, float fall)
    {
        ref float at = ref _at[key & (HotbarSlot.Keys - 1)];
        return at = to > at ? Min(to, at + rise * dt) : Max(to, at - fall * dt);
    }
}
