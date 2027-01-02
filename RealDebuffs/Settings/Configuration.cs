using Dalamud.Configuration;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;

    public bool Enabled { get; set; } = true;
    public bool HideDuringCutscenes { get; set; } = true;
    /// Hotbars, chat and names lie over the effects.
    public bool KeepInterface { get; set; } = true;

    /// Multiplies every effect's alpha/intensity, between MinIntensity and MaxIntensity.
    public float GlobalIntensity { get; set; } = MaxIntensity;

    public const float MinIntensity = 0.1f;
    public const float MaxIntensity = 1.75f;

    /// Effects the user has toggled off: membership means disabled, absence enabled.
    public HashSet<DebuffKind> DisabledKinds { get; set; } = new();

    public bool IsEnabled(DebuffKind kind) => !DisabledKinds.Contains(kind);

    public void SetEnabled(DebuffKind kind, bool enabled)
    {
        if (enabled) DisabledKinds.Remove(kind);
        else         DisabledKinds.Add(kind);
    }

    /// Which half of an effect is shown, on the screen or in the world; absent means both.
    public Dictionary<DebuffKind, Shown> ShownHalves { get; set; } = new();

    public Shown ShownOf(DebuffKind kind) => ShownHalves.GetValueOrDefault(kind);

    public void SetShown(DebuffKind kind, Shown shown)
    {
        if (shown == Shown.Both) ShownHalves.Remove(kind);
        else                     ShownHalves[kind] = shown;
    }

    /// Effects that may do more than look (ISceneEffect.HardcoreNote): none until the user says so.
    public HashSet<DebuffKind> HardcoreKinds { get; set; } = new();

    public bool IsHardcore(DebuffKind kind) => HardcoreKinds.Contains(kind);

    public void SetHardcore(DebuffKind kind, bool on)
    {
        if (on) HardcoreKinds.Add(kind);
        else    HardcoreKinds.Remove(kind);
    }

    /// To version 3: one switch for all that holds the player, one for what soaks them and one for chat became one per effect.
    public bool MigrateHardcore(IReadOnlyList<ISceneEffect> effects)
    {
        if (Version >= 3) return false;
        foreach (var e in effects)
            if (e.HardcoreNote != null) SetHardcore(e.Kind, e.Kind switch { DebuffKind.Silence => SilenceBlocksChat, DebuffKind.Sleep or DebuffKind.Infirmity => false, DebuffKind.Dropsy or DebuffKind.Misery => SoakCharacter, _ => PoseCharacter && HoldMovement });
        Version = 3;
        return true;
    }

    /// Material overrides: "{Kind}.{Stroke|Particle}.{Role}" or "{Kind}.Region.{EdgeGlow|FlatFill}" to a registry name.
    public Dictionary<string, string> MaterialOverrides { get; set; } = new();

    /// Per-effect colour overrides, keyed by DebuffKind; value is a ColorLexicon.Named word.
    public Dictionary<DebuffKind, string> ColorOverrides { get; set; } = new();

    /// Per-effect colour for the modifier layer (the generator's second colour); absent follows ColorOverrides.
    public Dictionary<DebuffKind, string> ModifierColorOverrides { get; set; } = new();

    /// "While I have this custom status, show this effect" links.
    public List<CustomStatusRule> CustomStatusRules { get; set; } = new();

    /// Also scan each active status's tooltip for TooltipKeywordRules. Off by default.
    public bool ParseCustomStatusTooltips { get; set; }

    /// Extra trigger words on top of each effect's built-in ones: a status whose tooltip contains one shows that effect.
    public List<TooltipKeywordRule> TooltipKeywordRules { get; set; } = new();

    /// Effects whose built-in trigger words are off; their extra words still apply.
    public HashSet<DebuffKind> TooltipOffKinds { get; set; } = new();

    /// Built-in trigger words the user switched off, per effect.
    public Dictionary<DebuffKind, List<string>> MutedWords { get; set; } = new();

    /// Version 1 only: kinds whose default rule was seeded into TooltipKeywordRules; read once by TooltipKeywordRule.Migrate.
    public HashSet<DebuffKind> SeededKinds { get; set; } = new();

    /// Up to version 2, read once by MigrateHardcore: whether Silence stops outgoing chat.
    public bool SilenceBlocksChat { get; set; }

    /// Up to version 2, read once by MigrateHardcore: whether what takes hold of the character pulls its limbs about.
    public bool PoseCharacter { get; set; } = true;

    /// Up to version 2, read once by MigrateHardcore: whether what has hold of the character holds them back.
    public bool HoldMovement { get; set; } = true;

    /// Up to version 2, read once by MigrateHardcore: whether Dropsy and Misery soak the character.
    public bool SoakCharacter { get; set; } = true;

    /// OFF by default: while the character is lifted or held down, show others the pose through SimpleHeels. See Posing/PoseShare.cs.
    public bool SharePose { get; set; }
}

/// One "while I have THIS custom status, show THAT effect" link.
public class CustomStatusRule
{
    private string _name = "";
    private string? _key;

    /// The status title to watch for, as the user typed or picked it.
    public string Name
    {
        get => _name;
        set { _name = value ?? ""; _key = null; }
    }

    public DebuffKind Kind { get; set; } = DebuffKind.Bind;

    public bool Enabled { get; set; } = true;

    /// Cached key; EffectManager asks every frame.
    public string GetKey() => _key ??= StatusNames.Key(_name);
}

/// One "tooltip contains any of these words, show that effect" link: the user's extras on top of the built-in words.
public sealed class TooltipKeywordRule
{
    private string _keywords = "";
    private string[]? _parsed;

    /// Comma/newline/semicolon-separated whole-word, case-insensitive matches; blanks and duplicates dropped.
    public string Keywords
    {
        get => _keywords;
        set { _keywords = value ?? ""; _parsed = null; }
    }

    public DebuffKind Kind { get; set; } = DebuffKind.Bind;

    public bool Enabled { get; set; } = true;

    public IReadOnlyList<string> ParsedKeywords => _parsed ??= ParseKeywords(_keywords);

    public static string[] ParseKeywords(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw
            .Split(new[] { ',', '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// Migrates v1 rules: deleted/disabled rules become switched off, removed words muted, added words extras.
    public static bool Migrate(Configuration config, IReadOnlyList<ISceneEffect> effects)
    {
        if (config.Version >= 2) return false;

        foreach (var effect in effects)
        {
            if (effect.TriggerKeywords.Count == 0 || !config.SeededKinds.Contains(effect.Kind)) continue;

            var mine = config.TooltipKeywordRules.Where(r => r.Kind == effect.Kind).ToList();
            var builtIn = new HashSet<string>(effect.TriggerKeywords, StringComparer.OrdinalIgnoreCase);
            config.TooltipKeywordRules.RemoveAll(r => r.Kind == effect.Kind);

            bool off = mine.Count == 0 || mine.All(r => !r.Enabled);
            if (off) config.TooltipOffKinds.Add(effect.Kind);

            var kept = new HashSet<string>(mine.Where(r => r.Enabled || off).SelectMany(r => r.ParsedKeywords), StringComparer.OrdinalIgnoreCase);
            var extras = kept.Where(w => !builtIn.Contains(w)).ToList();
            if (extras.Count > 0)
                config.TooltipKeywordRules.Add(new TooltipKeywordRule { Keywords = string.Join(", ", extras), Kind = effect.Kind, Enabled = !mine.All(r => !r.Enabled) });

            if (!off && builtIn.Where(w => !kept.Contains(w)).ToList() is { Count: > 0 } removed)
                config.MutedWords[effect.Kind] = removed;
        }

        config.SeededKinds.Clear();
        config.Version = 2;
        return true;
    }

    /// Drops every extra word, switch-off and mute, leaving only the built-in words.
    public static void ResetToDefaults(Configuration config)
    {
        config.TooltipKeywordRules.Clear();
        config.TooltipOffKinds.Clear();
        config.MutedWords.Clear();
    }
}
