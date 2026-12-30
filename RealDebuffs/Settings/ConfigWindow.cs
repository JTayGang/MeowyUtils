using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

/// Settings window: Effects tab, and Moodles/Loci Support tab (custom statuses, tooltip keywords, effect styles).
public sealed class ConfigWindow : Window
{
    private readonly Configuration _config;
    private readonly Action _save;
    private readonly CustomStatusPanel _customStatuses;
    private readonly TooltipKeywordPanel _tooltipKeywords;
    private readonly EffectStylePanel _effectStyles;
    private readonly IReadOnlyList<ISceneEffect> _effects;
    private readonly ISceneEffect[] _sortedEffects;

    public ConfigWindow(Configuration config, Action save, CustomStatusWatcher customStatuses, IReadOnlyList<ISceneEffect> effects)
        : base("Real Debuffs Settings###RealDebuffsConfig")
    {
        _config = config;
        _save = save;
        _effects = effects;
        var roster = new EffectRoster(effects);
        _sortedEffects = roster.Sorted;
        _customStatuses = new CustomStatusPanel(config, customStatuses, roster);
        _tooltipKeywords = new TooltipKeywordPanel(config, roster, effects);
        _effectStyles = new EffectStylePanel(config);
        Size = new Vector2(470, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        bool changed = false;

        if (ImGui.BeginTabBar("##RealDebuffsTabs"))
        {
            if (ImGui.BeginTabItem("Effects"))
            {
                changed |= DrawEffectsTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Moodles/Loci Support"))
            {
                changed |= DrawMoodlesTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        if (changed)
            _save();
    }

    private bool DrawEffectsTab()
    {
        bool changed = false;

        bool enabled = _config.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled)) { _config.Enabled = enabled; changed = true; }

        bool hideCutscenes = _config.HideDuringCutscenes;
        if (ImGui.Checkbox("Hide during cutscenes", ref hideCutscenes)) { _config.HideDuringCutscenes = hideCutscenes; changed = true; }

        float intensity = _config.GlobalIntensity;
        float percent = (intensity - Configuration.MinIntensity) / (Configuration.MaxIntensity - Configuration.MinIntensity) * 100f;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat("Overall intensity", ref percent, 0f, 100f, "%.0f%%"))
        {
            _config.GlobalIntensity = Configuration.MinIntensity + (percent / 100f) * (Configuration.MaxIntensity - Configuration.MinIntensity);
            changed = true;
        }

        ImGui.Separator();
        ImGui.TextDisabled("Per-debuff effects");
        ImGui.Spacing();

        // Alphabetical for scanning; EffectManager's own order is a separate (layering) concern.
        foreach (var effect in _sortedEffects)
            changed |= EffectToggle(effect.Kind, effect.DisplayName, effect.Description);

        ImGui.Separator();
        ImGui.TextDisabled("Advanced");
        ImGui.Spacing();

        bool blockChat = _config.SilenceBlocksChat;
        if (ImGui.Checkbox("Silence also blocks sending chat", ref blockChat)) { _config.SilenceBlocksChat = blockChat; changed = true; }
        ImGui.TextWrapped(
            "Uses a deeper game hook to block chat while silenced. Disable it first if a game update " +
            "causes issues; visual effects are unaffected.");

        bool soak = _config.SoakCharacter;
        if (ImGui.Checkbox("Dropsy and Misery soak your character", ref soak)) { _config.SoakCharacter = soak; changed = true; }
        ImGui.TextWrapped(
            "Gives your character the game's own wet look while they last, the way Glamourer's wetness does. Only you see it.");

        bool pose = _config.PoseCharacter;
        if (ImGui.Checkbox("Disease, Hysteria, Heavy and Bind pull at your character", ref pose)) { _config.PoseCharacter = pose; changed = true; }
        ImGui.TextWrapped(
            "Bends your character's arms, legs and body while tentacles, chains or ropes have hold of them; Disease and Bind also lift you off the ground. It is only drawn that way: " +
            "where you really stand doesn't change. Turn it off if a game update or another posing plugin causes issues.");

        bool hold = _config.HoldMovement;
        if (ImGui.Checkbox("Disease, Hysteria, Heavy and Bind hold you back", ref hold)) { _config.HoldMovement = hold; changed = true; }
        ImGui.TextWrapped(
            "While a tentacle or chain has hold of you, you can only walk, and can't jump. Heavy's chain keeps you in a circle round its pin until the debuff ends. While tentacles or one of Bind's snares lift you, you can't move, jump or turn. " +
            "If Disease or Bind ends while they hold you, they hang on for almost 30 seconds more. In combat your controls are always left alone.");

        if (pose)
        {
            bool share = _config.SharePose;
            if (ImGui.Checkbox("Let others see it (needs SimpleHeels)", ref share)) { _config.SharePose = share; changed = true; }
            ImGui.TextWrapped(
                "Off, only you see it. On, a still of the pose you are held in goes out through SimpleHeels' LivePose data, " +
                "at most every 5 seconds, to the people you sync with. Your own LivePose data is put back afterwards.");
        }

        EffectPreviewPanel.Draw(kind => _config.Enabled && _config.IsEnabled(kind), _effects);

        return changed;
    }

    private bool DrawMoodlesTab()
    {
        bool changed = false;
        changed |= _customStatuses.Draw();
        ImGui.Separator();
        changed |= _tooltipKeywords.Draw();
        ImGui.Separator();
        changed |= _effectStyles.Draw();
        return changed;
    }

    private bool EffectToggle(DebuffKind kind, string label, string description)
    {
        bool value = _config.IsEnabled(kind);
        bool didChange = ImGui.Checkbox(label, ref value);
        if (didChange) _config.SetEnabled(kind, value);

        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(description);

        return didChange;
    }
}

/// The effect roster sorted by display name, plus the kind pickers the rule panels share.
internal sealed class EffectRoster
{
    public readonly ISceneEffect[] Sorted;
    private readonly DebuffKind[] _kinds;
    private readonly string[] _names;

    /// Index of Bind (the add-row's starting pick), or 0.
    public readonly int DefaultIndex;

    public EffectRoster(IReadOnlyList<ISceneEffect> effects)
    {
        Sorted = effects.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        _kinds = Sorted.Select(e => e.Kind).ToArray();
        _names = Sorted.Select(e => e.DisplayName).ToArray();
        DefaultIndex = Math.Max(0, Array.IndexOf(_kinds, DebuffKind.Bind));
    }

    /// Kind picker for an existing rule; returns the new kind when the user changed it.
    public DebuffKind? RuleCombo(DebuffKind current)
    {
        int i = Math.Max(0, Array.IndexOf(_kinds, current));
        return ImGui.Combo("##kind", ref i, _names, _names.Length) ? _kinds[i] : null;
    }

    /// Kind picker for an add-row; index is the caller's selection state.
    public DebuffKind NewKindCombo(ref int index)
    {
        ImGui.Combo("##newkind", ref index, _names, _names.Length);
        return _kinds[Math.Clamp(index, 0, _kinds.Length - 1)];
    }
}
