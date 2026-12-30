namespace RealDebuffs.Effects;

/// Every effect's place in the stack, back to front: lower draws first, ties break by DebuffKind. The one place to look when two effects meet.
/// A pass that rewrites pixels works from the captured game picture and so undoes whatever was drawn there before it. Hence: whole-picture
/// passes first (below 0), stone after everything that colours the body, and the eye's own passes (Stun, Sleep) last.
/// An affliction's vignette also takes this as its priority.
internal static class PaintOrder
{
    // whole-picture passes
    public const int Weakness = -3;
    public const int Infirmity = -2;
    public const int Misery = -1, Windburn = -1;

    // around the frame and on the body
    public const int Blind = 0;
    public const int Burns = 1;
    public const int Bind = 2, Heavy = 2, Pacification = 2, Slow = 2;
    public const int Frost = 3;
    public const int Poison = 4, Disease = 4, Sludge = 4;
    public const int Petrification = 5, Vulnerability = 5;

    // in front of everything physical
    public const int Silence = 6, Bleeding = 6;
    public const int Paralysis = 7, Electrocution = 7;
    public const int Doom = 8;
    public const int Dropsy = 9, Hysteria = 9;

    // sight and mind
    public const int Stun = 10, Charm = 10;
    public const int Sleep = 11, Amnesia = 11;
}
