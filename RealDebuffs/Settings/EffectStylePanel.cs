using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

/// "Effect generator": paste-in description tester plus a per-effect material editor.
internal sealed class EffectStylePanel
{
    private readonly Configuration _config;
    private string _testText = "";
    private DebuffKind _selectedKind = DebuffKind.Blind;
    private bool _advanced;

    // Cached once: both registries are fully populated before the first panel is built.
    private static readonly DebuffKind[] KindValues;
    private static readonly string[] KindNames;
    private static readonly string[] StrokeNames, StrokeLabels;
    private static readonly string[] ParticleNames, ParticleLabels;
    private static readonly string[] RegionNames, RegionLabels;
    private static readonly string[] EmitOptions, EmitOptionIds;

    // Stored value for "rainbow" is the canonical spelling; the parser also accepts "rgb".
    private static readonly string[] _colorNames = ColorLexicon.Named.Keys
        .Concat(new[] { "rainbow" })
        .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static readonly string[] _colorOptions = new[] { "(default)" }
        .Concat(_colorNames.Select(DisplayNameForColor))
        .ToArray();

    private static string DisplayNameForColor(string name) =>
        string.Equals(name, "rainbow", StringComparison.OrdinalIgnoreCase) ? "Rainbow/RGB" : name;

    static EffectStylePanel()
    {
        KindValues = EffectRegistry.KindsWithSlots;
        KindNames = KindValues.Select(k => k.ToString()).ToArray();

        StrokeNames = MaterialRegistry.StrokeNames.ToArray();
        StrokeLabels = StrokeNames.Select(FriendlyMaterialName).ToArray();
        ParticleNames = MaterialRegistry.ParticleNames.ToArray();
        ParticleLabels = ParticleNames.Select(FriendlyMaterialName).ToArray();
        RegionNames = MaterialRegistry.RegionNames.ToArray();
        RegionLabels = RegionNames.Select(FriendlyMaterialName).ToArray();

        var emitNames = new List<string>();
        var emitLabels = new List<string>();
        foreach (var name in ParticleNames)
        {
            var mat = MaterialRegistry.TryGetParticle(name);
            if (mat is null || mat.Emissions.Length == 0) continue;
            emitNames.Add(name);
            emitLabels.Add(FriendlyMaterialName(name));
        }
        EmitOptions = new[] { "(from material)", "(none)" }.Concat(emitLabels).ToArray();
        EmitOptionIds = new[] { "", "__none__" }.Concat(emitNames).ToArray();
    }

    public EffectStylePanel(Configuration config) { _config = config; }

    public bool Draw()
    {
        bool changed = false;

        ImGui.PushID("EffectStyles");
        try
        {
            ImGui.SetNextItemOpen(true, ImGuiCond.FirstUseEver);
            if (ImGui.CollapsingHeader("Effect generator###effectstyles"))
            {
                ImGui.TextWrapped("Paste a status description to test parsing, or edit an effect's materials and colours. Changes apply live.");

                DrawTester();

                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();

                changed |= DrawEffectEditor();
            }
        }
        finally { ImGui.PopID(); }

        return changed;
    }

    /// The look being edited, read back from the live overrides.
    private Look CurrentLook(DebuffKind kind) => LookApply.FromOverrides(kind, _config.MaterialOverrides, ColorOf(_config.ColorOverrides, kind), ColorOf(_config.ModifierColorOverrides, kind));

    private static LookColor? ColorOf(Dictionary<DebuffKind, string> map, DebuffKind kind) =>
        map.TryGetValue(kind, out var name) && ColorLexicon.TryLookColor(name, out var c) ? c : null;

    /// The phrase if the words can say it, else the code; what the tester is filled with after an edit.
    private string ExportText(DebuffKind kind)
    {
        var look = CurrentLook(kind);
        return LookText.Phrase(look, TooltipLanguage.For(_config)) ?? LookCode.Encode(look) ?? "";
    }

    /// Changing the effect combo doesn't reset the previous effect; Reset is an explicit button.
    private bool DrawEffectEditor()
    {
        bool changed = false;

        if (KindValues.Length == 0)
        {
            ImGui.TextDisabled("  (no effects with customizable materials yet)");
            return false;
        }

        int idx = Array.IndexOf(KindValues, _selectedKind);
        if (idx < 0) idx = 0;

        ImGui.TextDisabled("Effect");
        ImGui.SetNextItemWidth(180f);
        if (ImGui.Combo("##effectselect", ref idx, KindNames, KindNames.Length))
        {
            _selectedKind = KindValues[idx];
            _testText = ExportText(_selectedKind);
        }

        var kind = _selectedKind;
        var lex = TooltipLanguage.For(_config);
        var look = CurrentLook(kind);
        string? phrase = LookText.Phrase(look, lex);
        string? code = LookCode.Encode(look);

        ImGui.SameLine();
        ImGui.BeginDisabled(phrase is null);
        if (ImGui.SmallButton("Copy phrase##effectcopy"))
        {
            ImGui.SetClipboardText(phrase!);
            _testText = phrase!;
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(phrase is null
                ? "Settings words can't express this look; copy the code instead."
                : $"Copies the phrase and fills the tester:\n\n{phrase}");

        ImGui.SameLine();
        ImGui.BeginDisabled(code is null);
        if (ImGui.SmallButton("Copy code##effectcode"))
        {
            ImGui.SetClipboardText(code!);
            _testText = code!;
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(code is null
                ? "A slot has no short-code ID yet; see CodeIds and the registry audit."
                : $"Copies the exact, case-sensitive code ({code.Length} characters) for use in a status description.");

        // Wide gap before Reset so a misclick on Copy can't land on the destructive button.
        ImGui.SameLine(0f, 32f);

        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.95f, 0.55f, 0.35f, 1f));
        if (ImGui.SmallButton("Reset##effectreset"))
        {
            if (ResetToDefaults(kind))
            {
                changed = true;
                _testText = ExportText(kind);
            }
        }
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Restores {kind}'s built-in defaults.");

        ImGui.Spacing();
        ImGui.TextDisabled(phrase is null ? "Phrase" : $"Phrase ({phrase.Length})");
        ImGui.SameLine();
        if (phrase is not null) ImGui.TextWrapped(phrase);
        else ImGui.TextDisabled("(code only)");
        ImGui.TextDisabled(code is null ? "Code" : $"Code ({code.Length})");
        ImGui.SameLine();
        if (code is not null) ImGui.TextWrapped(code);
        else ImGui.TextDisabled("(unavailable)");

        ImGui.Spacing();

        var body = EffectRegistry.BodyFor(kind);
        var modifier = EffectRegistry.ModifierFor(kind);
        string? modifierKey = LookApply.ModifierKey(kind);
        bool edited = false;

        // Both rows are drawn every frame even if only one reports a change, so evaluate in order.
        if (body is { } bodySlot)
            edited |= DrawSlotRow(kind, bodySlot, $"Made of ({bodySlot.Label})");

        if (modifier is { } modSlot)
            edited |= DrawSlotRow(kind, modSlot, $"With ({modSlot.Label})");
        else if (body is { Type: SlotType.Stroke } strokeBody)
            edited |= DrawEmitRow(kind, strokeBody, "With (what it sheds)");

        edited |= DrawColorRow(kind, "Colour", _config.ColorOverrides);
        if (modifierKey is not null)
            edited |= DrawColorRow(kind, "Modifier colour", _config.ModifierColorOverrides);

        ImGui.Spacing();
        ImGui.Checkbox("Advanced: every material slot##advanced", ref _advanced);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows all slots. Use the code to share looks that include them.");

        if (_advanced)
        {
            ImGui.Indent();
            foreach (var slot in EffectRegistry.SlotsFor(kind))
            {
                bool isBody = body is { } b && b.Type == slot.Type && b.Role == slot.Role && b.Region == slot.Region;
                bool isModifier = modifier is { } m && m.Type == slot.Type && m.Role == slot.Role;
                bool emitIsModifier = modifier is null && isBody;

                if (!isBody && !isModifier) edited |= DrawSlotRow(kind, slot, slot.Label);
                if (slot.Type == SlotType.Stroke && !emitIsModifier) edited |= DrawEmitRow(kind, slot, $"Emits ({slot.Label})");
            }
            ImGui.Unindent();
        }

        if (edited)
        {
            changed = true;
            _testText = ExportText(kind);
            RefreshActivePreview();
        }

        return changed;
    }

    /// Removes every override belonging to kind: colours, materials and emit axes.
    private bool ResetToDefaults(DebuffKind kind)
    {
        bool removedAny = false;

        if (_config.ColorOverrides.Remove(kind)) removedAny = true;
        if (_config.ModifierColorOverrides.Remove(kind)) removedAny = true;

        foreach (var slot in EffectRegistry.SlotsFor(kind))
        {
            if (_config.MaterialOverrides.Remove(KeyFor(kind, slot)))
                removedAny = true;

            if (slot.Type == SlotType.Stroke
                && _config.MaterialOverrides.Remove(MaterialOverrideKey.ForStrokeEmit(kind, slot.Role)))
                removedAny = true;
        }

        return removedAny;
    }

    /// Paste-in tester: shows what each effect was understood to be; Preview forces every matched look on screen for a while.
    private void DrawTester()
    {
        ImGui.PushID("GeneratorTester");
        try
        {
            ImGui.TextDisabled("Test a status description");

            ImGui.InputTextMultiline("##testtext", ref _testText, 1024, new Vector2(-1, 60));

            var result = TooltipLanguage.Parse(_testText, _config);
            long now = Environment.TickCount64;

            if (_testText.Trim().Length == 0)
            {
                ImGui.TextDisabled("  (paste a description above)");
            }
            else if (result.Looks.Count == 0)
            {
                ImGui.TextDisabled("  No effect recognised.");
            }
            else
            {
                foreach (var look in result.Looks)
                    DrawLookLine(look, now);
            }

            foreach (var note in result.Notes) ImGui.TextDisabled("  " + note);
            foreach (var hint in result.Hints) ImGui.TextDisabled("  " + hint);

            ImGui.Spacing();
            ImGui.BeginDisabled(result.Looks.Count == 0);
            if (ImGui.Button("Preview", new Vector2(-1, 0)))
            {
                foreach (var look in result.Looks)
                    EffectPreview.ForceLook(look);
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Previews matched effects for {EffectPreview.Seconds:0}s with their materials and colours.");
        }
        finally { ImGui.PopID(); }
    }

    /// "[swatch] Heavy  made of Silk  with [swatch] Ember".
    private static void DrawLookLine(Look look, long now)
    {
        if (look.BodyColor is { } c)
        {
            var rgb = c.Resolve(now);
            ImGui.TextColored(new Vector4(rgb.X, rgb.Y, rgb.Z, 1f), "\u25a0");
            ImGui.SameLine();
            ImGui.Text(look.Kind.ToString());
        }
        else
        {
            ImGui.Text("    " + look.Kind);
        }

        if (look.Body is { } body)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"  made of {FriendlyMaterialName(body)}");
        }

        if (look.Modifier is { } mod)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(mod == Look.NoShed ? "  shedding nothing" : "  with");
            if (mod != Look.NoShed)
            {
                if (look.ModifierColor is { } mc)
                {
                    var rgb = mc.Resolve(now);
                    ImGui.SameLine();
                    ImGui.TextColored(new Vector4(rgb.X, rgb.Y, rgb.Z, 1f), "\u25a0");
                }
                ImGui.SameLine();
                ImGui.Text(FriendlyMaterialName(mod));
            }
        }

        if (look.Details is { Count: > 0 } d)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"  +{d.Count} advanced slot{(d.Count == 1 ? "" : "s")}");
        }
    }

    private bool DrawSlotRow(DebuffKind kind, in SwappableSlot slot, string label)
    {
        var (names, labels) = MaterialTables(slot.Type);
        if (names.Length == 0) return false;

        string key = KeyFor(kind, slot);
        string defaultName = slot.DefaultMaterial;

        string current = _config.MaterialOverrides.TryGetValue(key, out var o) ? o : defaultName;
        int idx = Array.IndexOf(names, current);
        if (idx < 0) idx = 0;

        ImGui.SetNextItemWidth(200f);
        bool changed = ImGui.Combo(label, ref idx, labels, labels.Length);
        if (changed)
        {
            string picked = names[idx];
            if (picked == defaultName) _config.MaterialOverrides.Remove(key);
            else                       _config.MaterialOverrides[key] = picked;
        }
        return changed;
    }

    private static (string[] Names, string[] Labels) MaterialTables(SlotType type) => type switch
    {
        SlotType.Stroke   => (StrokeNames, StrokeLabels),
        SlotType.Particle => (ParticleNames, ParticleLabels),
        _                 => (RegionNames, RegionLabels),
    };

    /// After an edit, refresh the preview of the selected effect if it is on screen.
    private void RefreshActivePreview() => EffectPreview.UpdateForcedLook(CurrentLook(_selectedKind));

    private bool DrawColorRow(DebuffKind kind, string label, Dictionary<DebuffKind, string> store)
    {
        bool changed = false;

        string current = store.TryGetValue(kind, out var name) ? name : "";

        // Older configs stored "rgb"; map it so the dropdown shows the right selection.
        if (string.Equals(current, "rgb", StringComparison.OrdinalIgnoreCase))
            current = "rainbow";

        int idx = 0;
        if (current.Length > 0)
        {
            int found = Array.FindIndex(_colorNames, n => string.Equals(n, current, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) idx = found + 1;
        }

        ImGui.SetNextItemWidth(200f);
        if (ImGui.Combo(label, ref idx, _colorOptions, _colorOptions.Length))
        {
            if (idx == 0)
            {
                if (store.Remove(kind)) changed = true;
            }
            else
            {
                store[kind] = _colorNames[idx - 1];
                changed = true;
            }
        }

        // Read-only swatch (not ColorButton): a custom picked color has no name to store back.
        if (current.Length > 0 && ColorLexicon.TryToken(current, out Vector4 swatchRgb))
        {
            ImGui.SameLine();
            Vector2 swatchMin  = ImGui.GetCursorScreenPos();
            Vector2 swatchSize = new(16f, ImGui.GetTextLineHeight());
            ImGui.GetWindowDrawList().AddRectFilled(
                swatchMin, swatchMin + swatchSize,
                ImGui.ColorConvertFloat4ToU32(swatchRgb), 3f);
            ImGui.Dummy(swatchSize);
        }

        return changed;
    }

    /// Emit dropdown for stroke slots: "(from material)", "(none)", or a particle material.
    private bool DrawEmitRow(DebuffKind kind, in SwappableSlot slot, string label)
    {
        if (EmitOptions.Length == 2) return false;  // no particle material declares emissions

        string key = MaterialOverrideKey.ForStrokeEmit(kind, slot.Role);

        string current = _config.MaterialOverrides.TryGetValue(key, out var o) ? o : "";
        int idx = Array.IndexOf(EmitOptionIds, current);
        if (idx < 0) idx = 0;

        ImGui.SetNextItemWidth(200f);
        bool changed = ImGui.Combo($"{label}##emit{kind}{slot.Role}", ref idx, EmitOptions, EmitOptions.Length);

        if (changed)
        {
            string picked = EmitOptionIds[idx];
            if (picked.Length == 0) _config.MaterialOverrides.Remove(key);
            else                    _config.MaterialOverrides[key] = picked;
        }
        return changed;
    }

    private static string KeyFor(DebuffKind kind, in SwappableSlot slot) => MaterialOverrideKey.For(kind, slot);

    private static string FriendlyMaterialName(string name)
    {
        int dot = name.IndexOf('.');
        string tail = dot >= 0 ? name[(dot + 1)..] : name;
        var parts = tail.Split('-');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        }
        return string.Join(' ', parts);
    }
}
