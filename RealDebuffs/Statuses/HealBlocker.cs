using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace RealDebuffs;

/// Hardcore Infirmity: an action or item that is there to heal anyone is not used at all. The game is stopped before it asks the server for anything, so nothing is sent.
public sealed unsafe class HealBlocker : IDisposable
{
    private const uint HighQuality = 1_000_000, LimitBreak = 3;
    private const byte HealerRole = 4;
    /// As with ChatBlocker: if drawing ever stops, healing must not stay locked.
    private const long LeaseMs = 1000;

    private readonly IGameInteropProvider _hooks;
    private readonly IDataManager _data;
    private readonly IPluginLog _log;
    private Hook<ActionManager.Delegates.UseAction>? _use;
    private Hook<ActionManager.Delegates.UseActionLocation>? _useAt;
    private bool _tried;
    private string _fault = "";

    private long _until;
    private uint _job;
    private int _level;
    private bool _healer;
    private readonly Dictionary<(ActionType, uint), bool> _verdicts = new();

    public HealBlocker(IGameInteropProvider hooks, IDataManager data, IPluginLog log) { _hooks = hooks; _data = data; _log = log; }

    /// Heals that were stopped so far.
    public int BlockedCount { get; private set; }

    public bool Active => Environment.TickCount64 < _until;
    public string Status => _fault.Length > 0 ? _fault : Active ? $"healing blocked ({BlockedCount} stopped)" : "healing free";

    /// Every frame, like ChatBlocker; lapses by itself.
    public void Set(bool on, IPlayerCharacter? player)
    {
        if (!on || player == null || !EnsureHooks()) { _until = 0; return; }
        if (_job != player.ClassJob.RowId || _level != player.Level)
        {
            _job = player.ClassJob.RowId; _level = player.Level; _verdicts.Clear();
            _healer = player.ClassJob.ValueNullable?.Role == HealerRole;
        }
        _until = Environment.TickCount64 + LeaseMs;
    }

    /// Whether this would be stopped now, for the hotbar's covers too; id as a hotbar or the game gives it.
    public bool Stops(ActionType type, uint id)
    {
        if (!Active || id == 0) return false;
        if (type == ActionType.GeneralAction) return id == LimitBreak && _healer;
        if (type == ActionType.Action) { var manager = ActionManager.Instance(); if (manager != null) id = manager->GetAdjustedActionId(id); }
        else if (type == ActionType.Item) id %= HighQuality;
        else return false;
        if (!_verdicts.TryGetValue((type, id), out var verdict)) _verdicts[(type, id)] = verdict = Judge(type, id);
        return verdict;
    }

    private bool Judge(ActionType type, uint id)
    {
        try
        {
            string? words = type == ActionType.Action
                ? _data.GetExcelSheet<ActionTransient>(ClientLanguage.English).GetRowOrDefault(id)?.Description.ToMacroString()
                : _data.GetExcelSheet<Item>(ClientLanguage.English).GetRowOrDefault(id) is { } item && item.ItemAction.RowId != 0 ? item.Description.ToMacroString() : null;
            return words != null && HealingWords.IsHeal(words, _job, _level);
        }
        catch (Exception ex) { _log.Warning(ex, $"RealDebuffs: couldn't read what {type} {id} does; it is not blocked."); return false; }
    }

    private bool EnsureHooks()
    {
        if (_tried) return _use != null && _useAt != null;
        _tried = true;
        try
        {
            _use = _hooks.HookFromAddress<ActionManager.Delegates.UseAction>(ActionManager.Addresses.UseAction.Value, UseDetour);
            _useAt = _hooks.HookFromAddress<ActionManager.Delegates.UseActionLocation>(ActionManager.Addresses.UseActionLocation.Value, UseAtDetour);
            _use.Enable(); _useAt.Enable();
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RealDebuffs: couldn't hook the use of actions (game may have updated). Hardcore Infirmity will not stop healing.");
            _fault = "healing can't be blocked: the game's action functions weren't found";
            _use?.Dispose(); _useAt?.Dispose(); _use = null; _useAt = null;
            return false;
        }
    }

    private bool Refuse(ActionType type, uint id)
    {
        try { if (!Stops(type, id)) return false; }
        catch (Exception ex) { _log.Error(ex, "RealDebuffs: couldn't judge an action; it was let through."); return false; }
        BlockedCount++;
        return true;
    }

    private bool UseDetour(ActionManager* self, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted)
    {
        if (!Refuse(actionType, actionId)) return _use!.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        // one that was waiting its turn when the curse landed would be tried again every frame
        if (mode == ActionManager.UseActionMode.Queue) self->ActionQueued = false;
        if (outOptAreaTargeted != null) *outOptAreaTargeted = false;
        return false;
    }

    /// What is aimed at the ground goes off here, at the second click: the curse may have landed in between.
    private bool UseAtDetour(ActionManager* self, ActionType actionType, uint actionId, ulong targetId, Vector3* location, uint extraParam, byte a7) =>
        !Refuse(actionType, actionId) && _useAt!.Original(self, actionType, actionId, targetId, location, extraParam, a7);

    public void Dispose() { _until = 0; _use?.Dispose(); _useAt?.Dispose(); }
}
