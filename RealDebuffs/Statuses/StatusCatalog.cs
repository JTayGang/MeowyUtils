using Dalamud.Game;
using Dalamud.Plugin.Services;
using RealDebuffs.Effects;

namespace RealDebuffs;

/// Resolves vanilla status IDs to DebuffKinds via each effect's TriggerStatuses and the English Status sheet.
public sealed class StatusCatalog
{
    // Kind and strength together: looked up per status per frame, so one hash lookup instead of two.
    private readonly Dictionary<uint, (DebuffKind Kind, float Strength, int MaxStacks)> _idToInfo = new();
    /// The statuses with which the game itself holds, moves or slows the character, whether or not an effect goes with them.
    private readonly Dictionary<uint, GameHold> _holds = new();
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
            var hold = GameHolds.Of(row.LockMovement, row.LockControl, row.StatusCategory, row.Description.ToString());
            if (hold != GameHold.None) _holds[row.RowId] = hold;     // some that lock have no name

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

    /// What the game itself does to the movement of whoever has this status.
    public GameHold HoldOf(uint statusId) => _holds.GetValueOrDefault(statusId);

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
