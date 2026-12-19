using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Game;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

// Moodles/Loci return a status over IPC as (Version, GUID, IconID, Title, Description, ...)
using StatusHead = (int Version, System.Guid GUID, long IconID, string Title, string Description);
namespace RealDebuffs;

/// Resolves vanilla status IDs to DebuffKinds via each effect's TriggerStatuses and the English Status sheet.
public sealed class StatusCatalog
{
    // Kind and strength together: looked up per status per frame, so one hash lookup instead of two.
    private readonly Dictionary<uint, (DebuffKind Kind, float Strength, int MaxStacks)> _idToInfo = new();
    private readonly IDataManager _dataManager;

    public StatusCatalog(IDataManager dataManager, IReadOnlyList<ISceneEffect> effects, IPluginLog log)
    {
        _dataManager = dataManager;

        var nameMap = new Dictionary<string, DebuffKind>(StringComparer.OrdinalIgnoreCase);
        var strengths = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        foreach (var effect in effects)
        {
            foreach (var (name, strength) in effect.TriggerStatuses)
            {
                if (nameMap.TryGetValue(name, out var existing))
                {
                    log.Warning($"RealDebuffs: status name \"{name}\" claimed by both " +
                                 $"{existing} and {effect.Kind}; using {existing}.");
                    continue;
                }
                nameMap[name] = effect.Kind;
                if (strength < 0.999f)
                    strengths[name] = strength;
            }
        }

        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // the roster names that some Status row carries
        foreach (var row in dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>(ClientLanguage.English))
        {
            var name = row.Name.ToString();
            if (string.IsNullOrEmpty(name)) continue;
            if (nameMap.TryGetValue(name, out var kind))
            {
                matched.Add(name);
                float strength = strengths.TryGetValue(name, out var s) ? s : 1f;
                _idToInfo[row.RowId] = (kind, strength, row.MaxStacks);
            }
        }

        var foundKinds = _idToInfo.Values.Select(v => v.Kind).ToHashSet();
        int found = foundKinds.Count;
        int expected = nameMap.Values.Distinct().Count();
        log.Debug($"RealDebuffs: resolved {_idToInfo.Count} row(s) covering {found}/{expected} kinds.");

        // Names that matched no row, by kind: a kind with none never triggers; one with some only lost an alias.
        var neverTriggers = new List<string>(); var lostAlias = new List<string>();
        foreach (var group in nameMap.Where(p => !matched.Contains(p.Key)).GroupBy(p => p.Value))
        {
            string text = $"{group.Key} ({string.Join(", ", group.Select(p => $"\"{p.Key}\""))})";
            (foundKinds.Contains(group.Key) ? lostAlias : neverTriggers).Add(text);
        }
        if (lostAlias.Count > 0)
            log.Debug($"RealDebuffs: names with no Status row, though their kind still resolves: {string.Join("; ", lostAlias)}.");

        if (found < expected)
            log.Warning("RealDebuffs: not every name in the effect roster's TriggerStatuses was found " +
                         "in the Status sheet, so some effects may never trigger. A status's English " +
                         "name may have changed in a recent patch. Never triggers: " +
                         string.Join("; ", neverTriggers) + ".");
    }

    public bool TryGetEffect(uint statusId, out DebuffKind kind, out float strength) => TryGetEffect(statusId, out kind, out strength, out _);

    public bool TryGetEffect(uint statusId, out DebuffKind kind, out float strength, out int maxStacks)
    {
        if (_idToInfo.TryGetValue(statusId, out var info))
        {
            kind = info.Kind;
            strength = info.Strength;
            maxStacks = info.MaxStacks;
            return true;
        }
        kind = default;
        strength = 1f;
        maxStacks = 0;
        return false;
    }

    /// The stack count a status shows: its Param when the sheet says it stacks, otherwise 1.
    public static int StacksOf(ushort param, int maxStacks) => maxStacks > 1 ? Math.Clamp((int)param, 1, maxStacks) : 1;

    /// Human-readable name for any status ID, for /realdebuffs statuses.
    public string GetName(uint statusId)
    {
        var sheet = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>(ClientLanguage.English);
        var name = sheet.TryGetRow(statusId, out var row) ? row.Name.ToString() : "";
        return name.Length > 0 ? name : $"#{statusId}";
    }
}

[Flags]
public enum StatusSource { None = 0, Moodles = 1, Loci = 2 }

public sealed record ActiveCustomStatus(
    string Key, string Name, string Description, StatusSource Sources,
    ParseResult Language);

public sealed class CustomStatusSnapshot
{
    public static readonly CustomStatusSnapshot Empty = new(
        Array.Empty<ActiveCustomStatus>(),
        new HashSet<DebuffKind>(),
        new Dictionary<DebuffKind, Vector4>(),
        new Dictionary<DebuffKind, Vector4>(),
        new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly HashSet<string> _keys;

    public IReadOnlyList<ActiveCustomStatus> Statuses { get; }
    public IReadOnlyCollection<DebuffKind> TooltipKinds { get; }
    public IReadOnlyDictionary<DebuffKind, Vector4> TooltipColors { get; }

    /// The second colour (modifier layer) from description text.
    public IReadOnlyDictionary<DebuffKind, Vector4> TooltipModifierColors { get; }

    /// Body and modifier substitutions from description text, keyed as the renderer expects.
    public IReadOnlyDictionary<string, string> TooltipMaterialOverrides { get; }

    private CustomStatusSnapshot(
        ActiveCustomStatus[] statuses,
        HashSet<DebuffKind> tooltipKinds,
        Dictionary<DebuffKind, Vector4> tooltipColors,
        Dictionary<DebuffKind, Vector4> tooltipModifierColors,
        Dictionary<string, string> tooltipMaterials)
    {
        Statuses = statuses;
        _keys = new HashSet<string>(statuses.Select(s => s.Key), StringComparer.Ordinal);
        TooltipKinds = tooltipKinds;
        TooltipColors = tooltipColors;
        TooltipModifierColors = tooltipModifierColors;
        TooltipMaterialOverrides = tooltipMaterials;
    }

    /// True if a status with this key is active.
    public bool Contains(string key) => key.Length > 0 && _keys.Contains(key);

    /// Merges both plugins' statuses by name, then reads each merged description (when tooltipConfig is given) for the Looks it asks for.
    internal static CustomStatusSnapshot Build(
        IEnumerable<StatusHead> moodlesStatuses,
        IEnumerable<StatusHead> lociStatuses,
        Configuration? tooltipConfig)
    {
        var merged = new Dictionary<string, (string Name, string Description, StatusSource Sources)>(StringComparer.Ordinal);

        void Add(string? title, string? description, StatusSource source)
        {
            var name = StatusNames.Clean(title);
            if (name.Length == 0) return;
            var key = StatusNames.Key(name);
            var desc = description ?? "";
            // A non-empty description already on record wins (Loci and Moodles may duplicate a name).
            merged[key] = merged.TryGetValue(key, out var seen)
                ? (seen.Name, seen.Description.Length > 0 ? seen.Description : desc, seen.Sources | source)
                : (name, desc, source);
        }

        foreach (var status in moodlesStatuses) Add(status.Title, status.Description, StatusSource.Moodles);
        foreach (var status in lociStatuses) Add(status.Title, status.Description, StatusSource.Loci);

        if (merged.Count == 0) return Empty;

        var built = new List<ActiveCustomStatus>(merged.Count);
        foreach (var kv in merged)
        {
            var language = tooltipConfig is not null && kv.Value.Description.Length > 0
                ? TooltipLanguage.Parse(kv.Value.Description, tooltipConfig)
                : ParseResult.Empty;
            built.Add(new ActiveCustomStatus(kv.Key, kv.Value.Name, kv.Value.Description, kv.Value.Sources, language));
        }

        var statuses = built
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Key, StringComparer.Ordinal)
            .ToArray();

        // one Look per effect: the most informative wins, ties to the earlier name, so dictionary order never matters
        var chosen = new Dictionary<DebuffKind, Look>();
        foreach (var status in statuses)
            foreach (var look in status.Language.Looks)
                if (!chosen.TryGetValue(look.Kind, out var have) || look.Score > have.Score)
                    chosen[look.Kind] = look;

        var tooltipKinds = new HashSet<DebuffKind>();
        var tooltipColors = new Dictionary<DebuffKind, Vector4>();
        var tooltipModifierColors = new Dictionary<DebuffKind, Vector4>();
        var tooltipMaterials = new Dictionary<string, string>(StringComparer.Ordinal);
        long now = Environment.TickCount64;

        foreach (var look in chosen.Values)
        {
            tooltipKinds.Add(look.Kind);
            if (look.BodyColor is { } body) tooltipColors[look.Kind] = body.Resolve(now);
            if (look.ModifierColor is { } mod) tooltipModifierColors[look.Kind] = mod.Resolve(now);
            LookApply.Overrides(look, tooltipMaterials);
        }

        return new CustomStatusSnapshot(statuses, tooltipKinds, tooltipColors, tooltipModifierColors, tooltipMaterials);
    }
}

/// Reads Moodles/Loci over IPC into a CustomStatusSnapshot about once a second (sooner on settings change)
public sealed class CustomStatusWatcher : IDisposable
{
    private const int HeartbeatMs = 1000;
    private const int ProbeMs = 2000;
    private const int MoodlesMinVersion = 4;

    private sealed class Source
    {
        public required string Name { get; init; }
        public required Func<bool> Probe { get; init; }
        public required Func<List<StatusHead>> Read { get; init; }
        public bool Available;
        public bool Failing;
        public long NextProbeAt;
    }

    private readonly IFramework _framework;
    private readonly IObjectTable _objectTable;
    private readonly IPluginLog _log;
    private readonly Configuration _config;
    private readonly Source _moodles;
    private readonly Source _loci;

    private volatile CustomStatusSnapshot _snapshot = CustomStatusSnapshot.Empty;
    private bool _updateErrorLogged;
    private long _nextReadAt;
    private volatile bool _refreshRequested;
    private volatile int _tick;

    public CustomStatusSnapshot Snapshot => _snapshot;

    /// Advances once per heartbeat; read BEFORE Snapshot so a beat in between re-syncs next frame.
    public int Tick => _tick;

    public void RequestRefresh() => _refreshRequested = true;
    public bool MoodlesAvailable => _moodles.Available;
    public bool LociAvailable => _loci.Available;

    public CustomStatusWatcher(IDalamudPluginInterface pi, IFramework framework, IObjectTable objectTable, IPluginLog log, Configuration config)
    {
        _framework = framework;
        _objectTable = objectTable;
        _log = log;
        _config = config;

        var moodlesVersion = pi.GetIpcSubscriber<int>("Moodles.Version");
        var moodlesGet = pi.GetIpcSubscriber<List<StatusHead>>("Moodles.GetClientStatusManagerInfoV2");
        var lociApiVersion = pi.GetIpcSubscriber<(int, int)>("Loci.ApiVersion");
        var lociEnabled = pi.GetIpcSubscriber<bool>("Loci.IsEnabled");
        var lociGet = pi.GetIpcSubscriber<List<StatusHead>>("Loci.GetManagerInfo");

        _moodles = new Source
        {
            Name = "Moodles",
            Probe = () => moodlesVersion.InvokeFunc() >= MoodlesMinVersion,
            Read = () => moodlesGet.InvokeFunc(),
        };
        _loci = new Source
        {
            Name = "Loci",
            Probe = () => { lociApiVersion.InvokeFunc(); return lociEnabled.InvokeFunc(); },
            Read = () => lociGet.InvokeFunc(),
        };

        _framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework framework)
    {
        long now = Environment.TickCount64;
        if (now < _nextReadAt && !_refreshRequested) return;
        _refreshRequested = false;
        _nextReadAt = now + HeartbeatMs;

        try { Refresh(now); _updateErrorLogged = false; }
        catch (Exception ex)
        {
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                _log.Error(ex, "RealDebuffs: updating custom (Moodles/Loci) statuses failed.");
            }
        }
        finally { _tick++; }
    }

    private void Refresh(long now)
    {
        if (_objectTable.LocalPlayer == null) { _snapshot = CustomStatusSnapshot.Empty; return; }

        _snapshot = CustomStatusSnapshot.Build(ReadSource(_moodles, now), ReadSource(_loci, now), _config.ParseCustomStatusTooltips ? _config : null);
    }

    /// Never throws; logs one warning per failure streak.
    private IReadOnlyList<StatusHead> ReadSource(Source s, long now)
    {
        if (!s.Available)
        {
            if (now < s.NextProbeAt) return Array.Empty<StatusHead>();
            s.NextProbeAt = now + ProbeMs;

            bool found;
            try { found = s.Probe(); } catch { found = false; }
            if (!found) return Array.Empty<StatusHead>();

            s.Available = true;
            if (!s.Failing)
                _log.Information($"RealDebuffs: {s.Name} detected.");
        }

        try
        {
            var heads = (IReadOnlyList<StatusHead>?)s.Read() ?? Array.Empty<StatusHead>();
            if (s.Failing) { s.Failing = false; _log.Information($"RealDebuffs: reading {s.Name} statuses works again."); }
            return heads;
        }
        catch (Exception ex)
        {
            s.Available = false;
            s.NextProbeAt = s.Failing ? now + ProbeMs : now;
            if (!s.Failing)
            {
                s.Failing = true;
                _log.Warning(ex, $"RealDebuffs: couldn't read {s.Name} statuses; will keep retrying quietly.");
            }
            return Array.Empty<StatusHead>();
        }
    }

    public void Dispose() => _framework.Update -= OnUpdate;
}

/// Status title comparison: strip markup, collapse whitespace, lowercase (Key); Clean has a per-frame fast path.
public static class StatusNames
{
    private static readonly Regex Markup = new(
        @"\[color=[0-9a-z]+\]|\[/color\]|\[glow=[0-9a-z]+\]|\[/glow\]|\[i\]|\[/i\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// Readable form: tags removed, whitespace tidied, original casing kept.
    public static string Clean(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";

        // Fast path: no markup char or whitespace means both regexes and Trim would be no-ops.
        bool maybe = false;
        for (int i = 0; i < title.Length; i++)
        {
            char c = title[i];
            if (c == '[' || char.IsWhiteSpace(c)) { maybe = true; break; }
        }
        if (!maybe) return title;

        return Spaces.Replace(Markup.Replace(title, ""), " ").Trim();
    }

    /// Comparison form: Clean plus lowercasing. Empty never matches.
    public static string Key(string? title) => Clean(title).ToLowerInvariant();
}

/// The live vocabulary (each effect's built-in words plus the user's extras) and a cache of parsed descriptions.
public static class TooltipLanguage
{
    private const int CacheLimit = 256;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ParseResult> Cache = new(StringComparer.Ordinal);
    private static IReadOnlyList<ISceneEffect> _effects = Array.Empty<ISceneEffect>();
    private static Lexicon? _lexicon;
    private static string _signature = "";

    public static void Init(IReadOnlyList<ISceneEffect> effects)
    {
        lock (Gate) { _effects = effects; _lexicon = null; Cache.Clear(); }
    }

    /// The vocabulary under the user's current extras, switched-off effects and muted words; rebuilt only when they change.
    public static Lexicon For(Configuration config)
    {
        lock (Gate) return ForLocked(config);
    }

    /// Cached by description text; a change to the vocabulary clears the cache.
    public static ParseResult Parse(string? text, Configuration config)
    {
        if (string.IsNullOrWhiteSpace(text)) return ParseResult.Empty;
        lock (Gate)
        {
            var lex = ForLocked(config);
            if (Cache.TryGetValue(text, out var hit)) return hit;
            if (Cache.Count >= CacheLimit) Cache.Clear();
            return Cache[text] = PhraseParser.Parse(text, lex);
        }
    }

    private static Lexicon ForLocked(Configuration config)
    {
        string signature = Signature(config);
        if (_lexicon is not null && signature == _signature) return _lexicon;

        var extras = config.TooltipKeywordRules.Where(r => r.Enabled).SelectMany(r => r.ParsedKeywords.Select(w => (r.Kind, w))).ToList();
        var muted = config.MutedWords.SelectMany(kv => kv.Value.Select(w => (kv.Key, w))).ToList();
        _lexicon = new Lexicon(_effects, extras, config.TooltipOffKinds, muted);
        _signature = signature;
        Cache.Clear();
        return _lexicon;
    }

    private static string Signature(Configuration config)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var r in config.TooltipKeywordRules)
            if (r.Enabled) sb.Append((int)r.Kind).Append('=').Append(r.Keywords).Append('|');
        sb.Append('#');
        foreach (var k in config.TooltipOffKinds.OrderBy(k => (int)k)) sb.Append((int)k).Append(',');
        sb.Append('#');
        foreach (var kv in config.MutedWords.OrderBy(kv => (int)kv.Key)) sb.Append((int)kv.Key).Append(':').AppendJoin(',', kv.Value).Append(';');
        return sb.ToString();
    }
}
