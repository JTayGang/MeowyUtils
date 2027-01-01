using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Posing;

namespace RealDebuffs;

/// Picks one of the postures, shows it while its button is held, and saves how the character stands now as what it should look like, under a new name if it is given one (PoseSaver).
internal sealed class PoseSavePanel(PoseSaver saver, PosePreview preview)
{
    int _slot = Array.FindIndex(PoseSaver.Slots, s => s.List == "Pins"), _named = -1;
    string _name = "", _said = "";
    readonly Dictionary<int, string> _saved = [];     // and what each is to be called
    double _looked = -10;

    static string Group(PoseSaver.Slot s) => s.List switch { "Pins" => s.Index < RealDebuffs.Effects.Framework.Anatomy.Posture.FirstMired ? "Hysteria, held down" : "Poison, stuck in slime", "Hung" => "Bind, hung on a line", _ => "Disease, lifted or dragged down" };

    public void Draw()
    {
        if (!ImGui.CollapsingHeader("Save a pose (dev only)")) return;
        var slots = PoseSaver.Slots;
        if (ImGui.GetTime() - _looked > 1) Look();

        ImGui.TextWrapped("Choose the pose to replace, pose your character with LivePose, name it and save. Then run poses.cmd: it writes every saved pose that passes the tests into Postures.cs.");
        ImGui.SetNextItemWidth(300);
        if (ImGui.BeginCombo("##poseslot", Label(_slot)))
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if (i == 0 || Group(slots[i]) != Group(slots[i - 1])) ImGui.TextDisabled(Group(slots[i]));
                if (ImGui.Selectable($"{Label(i)}##slot{i}", i == _slot)) _slot = i;
            }
            ImGui.EndCombo();
        }
        if (_named != _slot) { _named = _slot; _name = _saved.GetValueOrDefault(_slot, slots[_slot].Name); }

        ImGui.Button("Preview");
        if (ImGui.IsItemActive()) preview.Show(slots[_slot].List, slots[_slot].Index);
        else if (ImGui.IsItemHovered()) ImGui.SetTooltip("Hold to see the pose that would be replaced. Only you see it.");
        ImGui.SameLine();
        if (ImGui.Button("Save current pose")) { _said = saver.Save(slots[_slot], _name); Look(); }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##posename", "name", ref _name, PoseSaver.LongestName);

        if (ImGui.Button("Open folder")) _said = saver.OpenTools();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shows poses.cmd in the file explorer.");
        if (_saved.ContainsKey(_slot))
        {
            ImGui.SameLine();
            if (ImGui.Button("Forget this one")) { saver.Forget(slots[_slot]); _said = $"Forgot \"{slots[_slot].Name}\"."; Look(); _named = -1; }
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"{_saved.Count} saved");
        if (_said.Length > 0) ImGui.TextWrapped(_said);
        if (preview.Status.StartsWith("not possible") || preview.Status.StartsWith("stopped") || preview.Status.StartsWith("this skeleton")) ImGui.TextWrapped("Preview: " + preview.Status);
    }

    string Label(int i)
    {
        string name = PoseSaver.Slots[i].Name;
        return !_saved.TryGetValue(i, out string? now) ? name : now == name ? "[saved] " + name : $"[saved] {name} -> {now}";
    }

    void Look()
    {
        _looked = ImGui.GetTime(); _saved.Clear();
        for (int i = 0; i < PoseSaver.Slots.Length; i++) if (saver.Saved(PoseSaver.Slots[i]) is { } name) _saved[i] = name;
    }
}
