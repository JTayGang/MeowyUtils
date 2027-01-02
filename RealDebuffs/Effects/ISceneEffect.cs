namespace RealDebuffs.Effects;

public interface ISceneEffect
{
    DebuffKind Kind { get; }

    /// User-facing label. Shown in the settings list, dev tester, and rule editor combos.
    string DisplayName { get; }

    /// One-line description shown as the settings toggle's tooltip.
    string Description { get; }

    /// Layering: lower draws first; ties break by Kind. Taken from PaintOrder.
    int DrawOrder { get; }

    /// FFXIV status names (case-insensitive, English sheet) mapped to a strength in (0, 1].
    IReadOnlyDictionary<string, float> TriggerStatuses { get; }

    /// Words a status tooltip can contain to trigger this effect; seeds the default TooltipKeywordRule.
    IReadOnlyList<string> TriggerKeywords => [];

    /// The materials this effect draws with, each replaceable by the user or by a status's words.
    IReadOnlyList<SwappableSlot> Slots { get; }

    /// It has a half that stands in the world, apart from the one on the screen, so that either can be shown without the other.
    bool HasWorldHalf => this is IUsesWorld;

    /// It takes hold of the player's own sight (shuts their eyes, or swirls all they see), so it covers the game's interface too, which everything else stays behind.
    bool CoversInterface => false;

    /// What it does to the player beyond being seen, in a sentence for the settings; null: nothing. It may only while EffectScene.Hardcore says so.
    string? HardcoreNote => null;
    /// That is done by what stands in the world, so there is none of it without that half.
    bool HardcoreNeedsWorld => false;

    /// How long the effect takes to go once its status is over. When everything is hidden (a cutscene, switched off) it goes in QuickFade however long this is.
    float FadeOutSeconds => QuickFade;
    const float QuickFade = 0.6f;

    /// Emit this frame's primitives; called only while alpha &gt; 0 (including fades); dt is clamped to [0, 0.25] s.
    void Emit(EffectScene scene, Vector2 screenSize, float alpha, float time, float dt, Vector4? colorOverride);
}

/// Base of every effect: identity and trigger data go in the constructor call, materials in Slots, drawing in Emit.
/// Effects made of one full-screen look derive from AfflictionEffect instead.
public abstract class SceneEffect : ISceneEffect
{
    readonly CastTracker _cast;

    /// <param name="envelope">Time the effect's alpha ramp against the cast (see CastEnvelope).</param>
    protected SceneEffect(DebuffKind kind, string name, string description, int drawOrder, IReadOnlyDictionary<string, float> statuses, string[]? keywords = null, bool envelope = false)
    {
        Kind = kind; DisplayName = name; Description = description; DrawOrder = drawOrder;
        TriggerStatuses = statuses;
        TriggerKeywords = keywords ?? [];
        _cast = new(envelope);
    }

    protected SceneEffect(DebuffKind kind, string name, string description, int drawOrder, string status, string[]? keywords = null, bool envelope = false)
        : this(kind, name, description, drawOrder, new Dictionary<string, float> { [status] = 1f }, keywords, envelope) { }

    public DebuffKind Kind { get; }
    public string DisplayName { get; }
    public string Description { get; }
    public int DrawOrder { get; }
    public IReadOnlyDictionary<string, float> TriggerStatuses { get; }
    public IReadOnlyList<string> TriggerKeywords { get; }
    public abstract IReadOnlyList<SwappableSlot> Slots { get; }
    public virtual float FadeOutSeconds => ISceneEffect.QuickFade;
    public virtual bool HasWorldHalf => this is IUsesWorld;
    public virtual bool CoversInterface => false;
    public virtual string? HardcoreNote => null;
    public virtual bool HardcoreNeedsWorld => false;

    public void Emit(EffectScene scene, Vector2 screenSize, float alpha, float time, float dt, Vector4? colorOverride) =>
        Emit(scene, _cast.Frame(screenSize, alpha, time, Min(dt, MaxStep), colorOverride));

    /// Emit this frame's primitives; f carries the clock, screen, cast age and the tint.
    protected abstract void Emit(EffectScene scene, in CastFrame f);

    /// Longest step an effect integrates in one go, so a hitch can't become a leap.
    protected virtual float MaxStep => float.PositiveInfinity;
}

/// Effects that place things in the game world. The host reads the camera and the character's pose only while one is visible.
public interface IUsesWorld
{
}

/// Optional: reacts when the chat blocker swallows a message, so the player can see why nothing was sent.
public interface IReactsToBlockedChat
{
    /// One or more messages were swallowed since the last frame. time is the same clock Emit gets.
    void OnChatBlocked(float time);
}

/// Optional: reacts when something that heals was not let through, so the player can see why nothing happened.
public interface IReactsToBlockedHealing
{
    /// One or more were stopped since the last frame.
    void OnHealingBlocked();
}

/// Optional: wants to know how long its status still has; called before each Emit while the effect is on.
public interface IReceivesTimer
{
    /// Seconds left, or 0 for a status that does not say (Moodles, Loci, custom rules).
    void SetTimeLeft(float seconds);
}

/// Optional: wants its status's stack count; called before each Emit while the effect is on. 1 for a status that doesn't stack.
public interface IReceivesStacks
{
    void SetStacks(int stacks);
}
