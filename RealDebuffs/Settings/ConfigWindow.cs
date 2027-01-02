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
    private readonly PoseSavePanel _poses;
    private readonly ISceneEffect[] _sortedEffects;

    internal ConfigWindow(Configuration config, Action save, CustomStatusWatcher customStatuses, IReadOnlyList<ISceneEffect> effects, Posing.PoseSaver poses, Posing.PosePreview preview)
        : base("Real Debuffs Settings###RealDebuffsConfig")
    {
        _config = config;
        _save = save;
        var roster = new EffectRoster(effects);
        _sortedEffects = roster.Sorted;
        _customStatuses = new CustomStatusPanel(config, customStatuses, roster);
        _tooltipKeywords = new TooltipKeywordPanel(config, roster, effects);
        _effectStyles = new EffectStylePanel(config);
        _poses = new PoseSavePanel(poses, preview);
        Size = new Vector2(500, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(480, 300), MaximumSize = new Vector2(float.MaxValue) };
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

        ImGui.SameLine(0f, ImGui.GetFrameHeight());
        bool keepInterface = _config.KeepInterface;
        if (ImGui.Checkbox("Keep the interface clear", ref keepInterface)) { _config.KeepInterface = keepInterface; changed = true; }
        Tip("Effects stay behind the game's hotbars, chat and nameplates. What takes your sight itself (Blind, Sleep and the swirl of Amnesia) still covers everything, and so do hardcore effects that are meant for your hotbar icons.");

        ImGui.SameLine(0f, ImGui.GetFrameHeight());
        bool share = _config.SharePose;
        if (ImGui.Checkbox("Simple Heels Liveposing", ref share)) { _config.SharePose = share; changed = true; }
        Tip("Lets the people you sync with see it when an effect lifts you or holds you down: a still of the pose goes out through SimpleHeels' LivePose data, at most every 5 seconds. Your own LivePose data is put back afterwards. Needs SimpleHeels.");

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
        ImGui.SameLine();
        ImGui.BeginDisabled(!EffectPreview.AnyRunning);
        if (ImGui.SmallButton("Stop tests")) EffectPreview.StopAll();
        ImGui.EndDisabled();
        ImGui.SameLine(TestColumn());
        ImGui.TextDisabled(TestTitle);
        Tip($"Dev only: runs an effect for {EffectPreview.Seconds:0} s without the debuff. Its hardcore effects come along if they are ticked, except those on your chat.");
        ImGui.SameLine(RightEdge() - ImGui.CalcTextSize(HardcoreTitle).X);
        ImGui.TextDisabled(HardcoreTitle);
        Tip("What an effect does to you beyond being seen: holding you back, lifting you, soaking you, blocking your chat. Off, whatever grabs at you lets you walk or run past.");
        ImGui.Spacing();

        // Alphabetical for scanning; EffectManager's own order is a separate (layering) concern.
        float names = 0f;
        foreach (var effect in _sortedEffects) names = Math.Max(names, ImGui.CalcTextSize(effect.DisplayName).X);
        foreach (var effect in _sortedEffects)
            changed |= EffectRow(effect, names);

        ImGui.Separator();
        _poses.Draw();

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

    /// One effect: on or off, which half of it is shown, a test run, and whether it may do more than look.
    private bool EffectRow(ISceneEffect effect, float names)
    {
        bool changed = false;
        var kind = effect.Kind;
        var style = ImGui.GetStyle();
        float right = RightEdge(), test = TestColumn(), box = ImGui.GetFrameHeight();
        ImGui.PushID((int)kind);

        bool on = _config.IsEnabled(kind);
        if (ImGui.Checkbox(effect.DisplayName, ref on)) { _config.SetEnabled(kind, on); changed = true; }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        Tip(effect.Description);

        var shown = effect.HasWorldHalf ? _config.ShownOf(kind) : Shown.Screen;
        int at = (int)shown + 1;
        float from = ImGui.GetCursorStartPos().X + box + style.ItemInnerSpacing.X + names + style.ItemSpacing.X * 3f + ImGui.CalcTextSize("(?)").X;
        ImGui.SameLine(from);
        ImGui.SetNextItemWidth(Math.Clamp(test - style.ItemSpacing.X * 2f - from, box * 4f, box * 7f));
        ImGui.BeginDisabled(!on || !effect.HasWorldHalf);
        if (ImGui.SliderInt("##shown", ref at, 0, 2, ShownNames[at], ImGuiSliderFlags.NoInput | ImGuiSliderFlags.AlwaysClamp)) { _config.SetShown(kind, (Shown)(at - 1)); changed = true; }
        ImGui.EndDisabled();
        Tip(effect.HasWorldHalf ? "Left: only what is on your screen. Middle: both. Right: only what stands in the world." : "This one is only on your screen.");

        ImGui.SameLine(test);
        TestCell(effect, _config.Enabled && on, right - box - style.ItemSpacing.X);

        bool can = effect.HardcoreNote != null, reaches = !effect.HardcoreNeedsWorld || shown != Shown.Screen, hard = can && _config.IsHardcore(kind);
        ImGui.SameLine(right - box);
        ImGui.BeginDisabled(!on || !can || !reaches);
        if (ImGui.Checkbox("##hardcore", ref hard)) { _config.SetHardcore(kind, hard); changed = true; }
        ImGui.EndDisabled();
        Tip(!can ? "This one has no hardcore effects." : reaches ? effect.HardcoreNote! : effect.HardcoreNote + "\n\nNeeds the world half: move the slider to the middle or the right.");

        ImGui.PopID();
        return changed;
    }

    /// Runs the effect without its debuff: a box, and while it runs the seconds left and, for one that stacks, how many, up to end.
    private static void TestCell(ISceneEffect effect, bool showing, float end)
    {
        var kind = effect.Kind;
        bool running = EffectPreview.IsForced(kind);
        ImGui.BeginDisabled(!showing && !running);
        if (ImGui.Checkbox("##test", ref running)) EffectPreview.Force(kind, running);
        ImGui.EndDisabled();
        Tip(showing ? $"Test {effect.DisplayName} for {EffectPreview.Seconds:0} s." : "Switched off, so a test would not show.");
        if (!running) return;

        ImGui.SameLine();
        float after = ImGui.GetCursorPosX() + ImGui.CalcTextSize("100s").X + ImGui.GetStyle().ItemSpacing.X;
        ImGui.TextDisabled($"{Math.Max(0, EffectPreview.EndsAtMs(kind) - Environment.TickCount64 + 999) / 1000}s");
        if (effect is not IReceivesStacks) return;

        int stacks = EffectPreview.GetForcedStacks(kind);
        ImGui.SameLine(after);
        ImGui.SetNextItemWidth(end - after);
        if (ImGui.SliderInt("##stacks", ref stacks, 1, 16, "x%d")) EffectPreview.SetForcedStacks(kind, stacks);
        Tip("How many stacks to test with.");
    }

    private const string TestTitle = "Test", HardcoreTitle = "Hardcore effects";

    /// Where the test boxes start: left of the title of the hardcore ones, so that the two titles have room.
    private static float TestColumn() => RightEdge() - ImGui.CalcTextSize(HardcoreTitle).X - ImGui.CalcTextSize(TestTitle).X - ImGui.GetStyle().ItemSpacing.X * 2f;

    private static readonly string[] ShownNames = ["Screen only", "Both", "World only"];

    /// Where a line of the window ends, as SameLine counts.
    private static float RightEdge() => ImGui.GetWindowContentRegionMax().X;

    /// A tooltip on the item just drawn, wrapped, also where that is greyed out.
    private static void Tip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 26f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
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
