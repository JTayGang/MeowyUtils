namespace RealDebuffs.Effects.Framework.Anatomy;

/// Ways of mixing up the four directions of movement input. 0 is none; 1 to 7 are the quarter turns and mirrorings, so opposite keys stay opposite, two keys at once never cancel out, and no step gets longer.
public static class Astray
{
    public const int Ways = 7;

    /// forward and left, each either way: what the input comes out as.
    public static (float Left, float Forward) Lead(int way, float left, float forward) => way switch
    {
        1 => (forward, -left),
        2 => (-left, -forward),
        3 => (-forward, left),
        4 => (-left, forward),
        5 => (left, -forward),
        6 => (forward, left),
        7 => (-forward, -left),
        _ => (left, forward),
    };

    /// Keys that turn on the spot go the wrong way with those that mirror or go about.
    public static float Turn(int way, float left) => way is 0 or 1 or 3 ? left : -left;

    /// Another way than this one.
    public static int Next(int way, float lot)
    {
        if (way == 0) return 1 + Math.Min(Ways - 1, (int)(lot * Ways));
        int n = 1 + Math.Min(Ways - 2, (int)(lot * (Ways - 1)));
        return n >= way ? n + 1 : n;
    }
}
