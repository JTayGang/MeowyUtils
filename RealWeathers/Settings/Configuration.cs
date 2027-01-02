using Dalamud.Configuration;

namespace RealWeathers;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled { get; set; } = true;
    public bool HideDuringCutscenes { get; set; } = true;
    /// Duties use weather to say things, and need a clear view: off unless asked for.
    public bool ShowInDuties { get; set; }
    /// Half as strong while fighting.
    public bool EaseInCombat { get; set; } = true;
    /// Leave the game's own interface unpainted.
    public bool KeepInterface { get; set; } = true;

    /// Turn down the game's own rain, splashes and snow where they contradict what is shown. The one thing that writes to the game, so nothing is hooked until it is switched on.
    public bool HideGameWeather { get; set; }

    /// On trial: most variations of bad weather take their sky, light and fog from the game's own weathers of other zones (Borrowed). When that fails they show nothing, so that it is noticed.
    public bool RealSkies { get; set; }

    /// On trial: northern lights and blowing sand from the game's own effect files (RealEffect), and none of the zone's own that contradict what is shown. Broken, they show nothing.
    public bool RealEffects { get; set; }

    /// How strong it all is, MinStrength to 1.
    public float Strength { get; set; } = 1f;
    public const float MinStrength = 0.2f;
    /// Drops on the lens, 0 to 1.
    public float LensDrops { get; set; } = 0.6f;

    /// Weather is heard as well as seen. Volumes 0 to 1, on top of the game's own master and ambient volume.
    public bool Sound { get; set; } = true;
    public float Volume { get; set; } = 0.5f;
    public float RainSound { get; set; } = 1f;
    public float WindSound { get; set; } = 1f;
    public float ThunderSound { get; set; } = 1f;
    public float LifeSound { get; set; } = 1f;

    /// Weathers that are always left as the game made them.
    public HashSet<WeatherKind> DisabledKinds { get; set; } = new();
    /// Percent by Variant.Id, where it differs from the variation's own default.
    public Dictionary<string, float> Chances { get; set; } = new();
    /// Changed by "Roll again"; at 0 everyone with the plugin and the same chances sees the same.
    public int Salt { get; set; }

    public float ChanceOf(Variant v) => DisabledKinds.Contains(v.Kind) ? 0f : Chances.GetValueOrDefault(v.Id, v.Chance);
    public void SetChance(Variant v, float percent) { if (Abs(percent - v.Chance) < 0.01f) Chances.Remove(v.Id); else Chances[v.Id] = percent; }
}
