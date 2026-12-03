namespace RealDebuffs;

/// Visual debuff families (several vanilla statuses can share one). Saved configs serialize this type: add at the END, keep the namespace.
public enum DebuffKind
{
    Blind,
    Paralysis,
    Silence,
    Stun,
    Sleep,
    Poison,
    Bind,
    Heavy,
    Petrification,
    Amnesia,
    Bleeding,
    Weakness,
    Burns,
    Charm,
    Frost,
    Disease,
    Doom,
    Dropsy,
    Electrocution,
    Hysteria,
    Infirmity,
    Misery,
    Pacification,
    Slow,
    Sludge,
    Vulnerability,
    Windburn,
}
