using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace RealWeathers;

/// Settings window: how it is shown, and what each weather may turn into.
internal sealed class ConfigWindow : Window
{
    static readonly Vector4 Good = new(0.60f, 0.85f, 0.65f, 1f), Bad = new(1f, 0.55f, 0.45f, 1f);
    readonly Configuration _config;
    readonly WeatherDirector _director;
    readonly Action _save;

    public ConfigWindow(Configuration config, WeatherDirector director, Action save) : base("Real Weathers Settings###RealWeathersConfig")
    {
        _config = config; _director = director; _save = save;
        Size = new Vector2(500, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnClose() => _director.Show(null);

    public override void Draw()
    {
        DrawNow();
        ImGui.Separator();
        if (!ImGui.BeginTabBar("##RealWeathersTabs")) return;
        bool changed = false;
        if (ImGui.BeginTabItem("Weathers")) { changed |= DrawWeathers(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Sound")) { changed |= DrawSound(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Settings")) { changed |= DrawSettings(); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
        if (changed) _save();
    }

    void DrawNow()
    {
        if (_director.Error is { } error) { ImGui.TextColored(Bad, "Drawing stopped for this session."); ImGui.TextWrapped(error); return; }
        if (_director.Fault is { } fault) { ImGui.PushStyleColor(ImGuiCol.Text, Bad); ImGui.TextWrapped(fault); ImGui.PopStyleColor(); }
        if (_director.SoundFault is { } unheard) { ImGui.PushStyleColor(ImGuiCol.Text, Bad); ImGui.TextWrapped(unheard); ImGui.PopStyleColor(); }
        if (_director.Quiet is { } quiet) ImGui.TextDisabled($"Nothing is shown: {quiet}.");
        else if (_director.Preview is { } trial)
        {
            ImGui.TextColored(Good, $"Preview: {trial.Name}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop")) _director.Show(null);
        }
        else
        {
            ImGui.TextUnformatted($"{(_director.GameWeather.Length == 0 ? "No weather" : _director.GameWeather)}:");
            ImGui.SameLine();
            if (_director.Current is { } now) ImGui.TextColored(Good, now.Name); else ImGui.TextDisabled("as the game made it");
            ImGui.SameLine();
            if (ImGui.SmallButton("Roll again")) { _config.Salt = Random.Shared.Next(1, int.MaxValue); _save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Draws another outcome for this weather and all that follow.\nUntil you do, everyone with the same chances sees the same weather.");
        }
    }

    bool DrawWeathers()
    {
        bool changed = false;
        ImGui.TextWrapped("The chance that a weather turns into each of these, where and when it can happen. What is left over stays as the game made it. It is decided anew every eight hours of Eorzea, when the weather may change.");
        ImGui.Spacing();
        foreach (var kind in Enum.GetValues<WeatherKind>())
        {
            var all = Roster.Of(kind);
            if (all.Count == 0) continue;
            bool on = !_config.DisabledKinds.Contains(kind);
            ImGui.PushID((int)kind);
            if (ImGui.Checkbox("##on", ref on)) { if (on) _config.DisabledKinds.Remove(kind); else _config.DisabledKinds.Add(kind); changed = true; }
            ImGui.SameLine();
            float sum = Forecast.Most(kind, _config.ChanceOf);
            if (ImGui.CollapsingHeader($"{WeatherNames.Title(kind)}   ({(on ? $"up to {MathF.Min(sum, 100f):0}% changed" : "left alone")})###{kind}", kind == _director.Kind ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            {
                ImGui.Indent();
                foreach (var v in all) changed |= DrawVariant(v, on);
                if (sum > 100f) ImGui.TextDisabled("Together they pass 100% in some places, and are scaled down there.");
                if (ImGui.SmallButton("Reset these")) { foreach (var v in all) _config.Chances.Remove(v.Id); changed = true; }
                ImGui.Unindent();
                ImGui.Spacing();
            }
            ImGui.PopID();
        }
        return changed;
    }

    bool DrawVariant(Variant v, bool on)
    {
        ImGui.PushID(v.Id);
        bool changed = false;
        float chance = _config.Chances.GetValueOrDefault(v.Id, v.Chance);
        ImGui.BeginDisabled(!on);
        ImGui.SetNextItemWidth(130);
        if (ImGui.SliderFloat("##chance", ref chance, 0f, 100f, "%.0f%%")) { _config.SetChance(v, Math.Clamp(chance, 0f, 100f)); changed = true; }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("Show")) _director.Show(v);
        ImGui.SameLine();
        ImGui.TextUnformatted(v.Name);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(v.About + Where(v));
        ImGui.PopID();
        return changed;
    }

    static string Where(Variant v)
    {
        string s = "";
        if (v.Only.Length > 0) s += "\nOnly in zones that are " + string.Join(" or ", v.Only.Select(b => b.ToString().ToLowerInvariant())) + ".";
        if (v.Hours != Hours.Any) s += v.Hours == Hours.Day ? "\nNot from midnight to 8 in the morning." : "\nNot from 8 in the morning to 4 in the afternoon.";
        return s;
    }

    bool DrawSound()
    {
        bool changed = false, on = _config.Sound;
        if (ImGui.Checkbox("Weather sounds", ref on)) { _config.Sound = on; changed = true; }
        ImGui.TextDisabled("Made as you listen, from the same gusts, drops and lightning you see.");
        ImGui.Spacing();
        bool Slide(string label, float value, Action<float> set, string about)
        {
            float percent = value * 100f;
            ImGui.SetNextItemWidth(220);
            bool hit = ImGui.SliderFloat(label, ref percent, 0f, 100f, "%.0f%%");
            if (hit) set(Math.Clamp(percent / 100f, 0f, 1f));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(about);
            return hit;
        }
        ImGui.BeginDisabled(!on);
        changed |= Slide("Volume", _config.Volume, v => _config.Volume = v, "On top of the game's own master and ambient volume.");
        ImGui.Separator();
        changed |= Slide("Rain and hail", _config.RainSound, v => _config.RainSound = v, "Also the drumming on a roof over you, and dripping afterwards.");
        changed |= Slide("Wind", _config.WindSound, v => _config.WindSound = v, "Also rustling leaves, hissing sand and the hush of snow.");
        changed |= Slide("Thunder", _config.ThunderSound, v => _config.ThunderSound = v, "It follows the flash by as long as sound takes to arrive.");
        changed |= Slide("Insects", _config.LifeSound, v => _config.LifeSound = v, "Crickets on firefly nights, cicadas in the heat.");
        ImGui.EndDisabled();
        ImGui.Spacing();
        ImGui.TextWrapped("The game's sound settings count here too: mute it, or its ambient sounds, and this is silent. In the background it plays only if the game does.");
        return changed;
    }

    bool DrawSettings()
    {
        bool changed = false;
        bool Check(string label, bool value, Action<bool> set, string about)
        {
            bool hit = ImGui.Checkbox(label, ref value);
            if (hit) set(value);
            ImGui.TextDisabled(about);
            ImGui.Spacing();
            return hit;
        }
        changed |= Check("Enabled", _config.Enabled, v => _config.Enabled = v, "Also /realweathers toggle.");

        float strength = _config.Strength * 100f;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat("Strength", ref strength, Configuration.MinStrength * 100f, 100f, "%.0f%%")) { _config.Strength = Math.Clamp(strength / 100f, Configuration.MinStrength, 1f); changed = true; }
        float drops = _config.LensDrops * 100f;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat("Drops on the lens", ref drops, 0f, 100f, "%.0f%%")) { _config.LensDrops = Math.Clamp(drops / 100f, 0f, 1f); changed = true; }
        ImGui.Spacing();

        changed |= Check("Hide the game's rain and snow where they don't fit", _config.HideGameWeather, v => _config.HideGameWeather = v, "No vanilla rain in a dry thunderstorm, seen or heard, and no gentle snow in a blizzard. Changes the game's picture on your PC only.");
        changed |= Check("Real skies (trial)", _config.RealSkies, v => _config.RealSkies = v, "Storms, rain, fog, gloom, heat, dust, sand, snow and blizzards borrow the game's own skies, light and fog from zones that have them.\nIf that breaks they show nothing, and the reason appears at the top of this window.");
        changed |= Check("Real effects (trial)", _config.RealEffects, v => _config.RealEffects = v, "Northern lights, and sand blowing past you, from the game's own effect files; effects of the zone's weather that don't fit go away.\nIf that breaks those weathers show nothing, and the reason appears at the top of this window.");
        changed |= Check("Keep the interface clear", _config.KeepInterface, v => _config.KeepInterface = v, "Weather stays behind the hotbars, chat and nameplates.");
        changed |= Check("Ease off in combat", _config.EaseInCombat, v => _config.EaseInCombat = v, "Half as strong while you fight.");
        changed |= Check("Show in duties", _config.ShowInDuties, v => _config.ShowInDuties = v, "Can hide what a fight wants you to see.");
        changed |= Check("Hide during cutscenes", _config.HideDuringCutscenes, v => _config.HideDuringCutscenes = v, "Group pose never shows it.");
        return changed;
    }
}
