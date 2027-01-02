using System.Text.RegularExpressions;

namespace RealDebuffs;

/// What a status does to the character's movement in the game itself, so that no hold of ours is laid on top of it.
public enum GameHold : byte
{
    None,
    /// They run more slowly.
    Slows,
    /// They cannot move, or something else moves them.
    Takes,
}

public static class GameHolds
{
    /// The sheet's locks say it for most. Some rows of Bind, Hysteria and Fetters have none, though the game holds them all the same: there the English tooltip says it.
    public static GameHold Of(bool lockMovement, bool lockControl, byte category, string tooltip)
    {
        if (lockMovement || lockControl) return GameHold.Takes;
        if (category != Detrimental) return GameHold.None;
        string text = tooltip.Replace('\n', ' ');
        return Takes.IsMatch(text) ? GameHold.Takes : Slows.IsMatch(text) ? GameHold.Slows : GameHold.None;
    }

    const byte Detrimental = 2;

    /// Not what will only happen later ("a stack of 2 will render you unable to move"), now and then, or at a price ("without taking fire damage").
    static readonly Regex Takes = new(@"(?<!render you |become |becoming )unable to (move|act)\b(?! without)|\bown (free will|volition)\b|\bpreventing movement\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex Slows = new(@"\bmovement speed\b[^.]*\b(reduced|decreased|dropping)\b|\b(reducing|slowing|decreasing) movement speed\b|\bmovement is slowed\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
