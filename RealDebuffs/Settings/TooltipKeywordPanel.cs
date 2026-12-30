using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

/// "Tooltip keywords" section: master toggle, each effect's built-in words (switch off an effect or single words) and the user's extras.
internal sealed class TooltipKeywordPanel
{
    private const float KeywordWidth = 240f;
    private const float KindWidth = 130f;

    private readonly Configuration _config;
    private readonly EffectRoster _roster;
    private readonly IReadOnlyList<ISceneEffect> _effects;

    private string _newKeywords = "";
    private int _newKind;

    private bool _clearAllRequested;
    private bool _resetDefaultsRequested;

    public TooltipKeywordPanel(Configuration config, EffectRoster roster, IReadOnlyList<ISceneEffect> effects)
    {
        _config = config;
        _roster = roster;
        _effects = effects;
        _newKind = roster.DefaultIndex;
    }

    public bool Draw()
    {
        bool changed = false;
        var rules = _config.TooltipKeywordRules;

        ImGui.PushID("TooltipKeywords");
        try
        {
            bool enabled = _config.ParseCustomStatusTooltips;
            if (ImGui.Checkbox("Also scan tooltip text for keywords", ref enabled))
            {
                _config.ParseCustomStatusTooltips = enabled;
                changed = true;
            }

            ImGui.TextWrapped("Scan status tooltips for trigger words. Effects include built-in words and common forms; add extras below.");

            ImGui.Spacing();

            changed |= DrawBuiltIn();

            ImGui.Spacing();

            string rulesLabel = rules.Count == 1 ? "Extra words (1)###rules" : $"Extra words ({rules.Count})###rules";
            if (ImGui.CollapsingHeader(rulesLabel))
            {
                ImGui.BeginDisabled(rules.Count == 0);
                if (ImGui.Button("Clear all##rulesclear")) _clearAllRequested = true;
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.Button("Reset all word settings##rulesreset")) _resetDefaultsRequested = true;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Removes extra words and re-enables built-in words.");

                ImGui.Spacing();

                if (rules.Count == 0)
                    ImGui.TextDisabled("  (none)");

                int removeAt = -1;
                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    ImGui.PushID(i);

                    bool ruleEnabled = rule.Enabled;
                    if (ImGui.Checkbox("##on", ref ruleEnabled)) { rule.Enabled = ruleEnabled; changed = true; }

                    ImGui.SameLine();
                    string keywords = rule.Keywords;
                    ImGui.SetNextItemWidth(KeywordWidth);
                    if (ImGui.InputTextWithHint("##keywords", "flame, burning, scorch...", ref keywords, 512)) { rule.Keywords = keywords; changed = true; }

                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(KindWidth);
                    if (_roster.RuleCombo(rule.Kind) is { } picked) { rule.Kind = picked; changed = true; }

                    ImGui.SameLine();
                    if (ImGui.Button("X##rm")) removeAt = i;

                    ImGui.PopID();
                }
                if (removeAt >= 0) { rules.RemoveAt(removeAt); changed = true; }

                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
                ImGui.TextDisabled("Add");

                ImGui.SetNextItemWidth(KeywordWidth);
                ImGui.InputTextWithHint("##newkeywords", "flame, burning, scorch...", ref _newKeywords, 512);

                ImGui.SameLine();
                ImGui.SetNextItemWidth(KindWidth);
                var newKind = _roster.NewKindCombo(ref _newKind);

                var parsedNew = TooltipKeywordRule.ParseKeywords(_newKeywords);

                bool duplicate = parsedNew.Length > 0 && rules.Any(r =>
                    r.Kind == newKind &&
                    r.ParsedKeywords.Intersect(parsedNew, StringComparer.OrdinalIgnoreCase).Any());

                ImGui.SameLine();
                ImGui.BeginDisabled(parsedNew.Length == 0 || duplicate);
                if (ImGui.Button("Add##addkeyword"))
                {
                    rules.Add(new TooltipKeywordRule { Keywords = string.Join(", ", parsedNew), Kind = newKind });
                    _newKeywords = "";
                    changed = true;
                }
                ImGui.EndDisabled();

                if (duplicate)
                    ImGui.TextDisabled("  A word is already assigned to this effect.");
            }

            if (_clearAllRequested)
            {
                _clearAllRequested = false;
                rules.Clear();
                changed = true;
            }
            if (_resetDefaultsRequested)
            {
                _resetDefaultsRequested = false;
                TooltipKeywordRule.ResetToDefaults(_config);
                changed = true;
            }
        }
        finally { ImGui.PopID(); }

        return changed;
    }

    /// Built-in words per effect: switch an effect's words off, or mute single words.
    private bool DrawBuiltIn()
    {
        bool changed = false;

        if (!ImGui.CollapsingHeader("Built-in words###builtin")) return false;

        foreach (var effect in _effects)
        {
            if (effect.TriggerKeywords.Count == 0) continue;
            var kind = effect.Kind;

            ImGui.PushID((int)kind);
            if (ImGui.TreeNode($"{kind}###bi"))
            {
                bool on = !_config.TooltipOffKinds.Contains(kind);
                if (ImGui.Checkbox("Trigger from these words##on", ref on))
                {
                    if (on) _config.TooltipOffKinds.Remove(kind);
                    else    _config.TooltipOffKinds.Add(kind);
                    changed = true;
                }

                _config.MutedWords.TryGetValue(kind, out var muted);

                ImGui.BeginDisabled(!on);
                for (int i = 0; i < effect.TriggerKeywords.Count; i++)
                {
                    string word = effect.TriggerKeywords[i];
                    bool wordOn = muted is null || !muted.Contains(word, StringComparer.OrdinalIgnoreCase);
                    if (ImGui.Checkbox($"{word}##w{i}", ref wordOn))
                    {
                        if (wordOn)
                        {
                            muted?.RemoveAll(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase));
                            if (muted is { Count: 0 }) _config.MutedWords.Remove(kind);
                        }
                        else
                        {
                            if (muted is null) _config.MutedWords[kind] = muted = new List<string>();
                            muted.Add(word);
                        }
                        changed = true;
                    }
                    if (i % 3 != 2 && i < effect.TriggerKeywords.Count - 1) ImGui.SameLine(0f, 14f);
                }
                ImGui.EndDisabled();

                ImGui.TreePop();
            }
            ImGui.PopID();
        }

        return changed;
    }
}
