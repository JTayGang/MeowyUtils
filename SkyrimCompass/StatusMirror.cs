using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using System.Text.Json;

using MoodlesStatusInfo = (int Version, System.Guid GUID, int IconID, string Title, string Description, string CustomVFXPath,
    long ExpireTicks, int Type, int Stacks, int StackSteps, uint Modifiers, System.Guid ChainedStatus,
    int ChainTrigger, string Applier, string Dispeller, bool Permanent);
using LociStatusInfo = (int Version, System.Guid GUID, uint IconID, string Title, string Description, string CustomVFXPath,
    long ExpireTicks, byte Type, int Stacks, int StackSteps, int StackToChain, uint Modifiers,
    System.Guid ChainedGUID, byte ChainType, int ChainTrigger, string Applier, string Dispeller);

namespace SkyrimCompass;

internal enum LociApiEc
{
    Success = 0, NoChange = 1, PartialSuccess = 2, TargetNotFound = 3, TargetInvalid = 4,
    DataNotFound = 5, DataInvalid = 6, ItemLocked = 7, InvalidKey = 8, ItemIsPersistent = 9,
    ClientForbidden = 10, FSPathFaulted = 11, UnkError = int.MaxValue,
}

internal readonly record struct MirrorSignature(
    long IconID, string Title, string Description, string CustomVFXPath, long ExpireTicks,
    int Type, int Stacks, int StackSteps, uint Modifiers, string Applier, string Dispeller)
{
    public static MirrorSignature FromMoodles(MoodlesStatusInfo m) => new(
        m.IconID, m.Title, m.Description, m.CustomVFXPath, m.ExpireTicks,
        m.Type, m.Stacks, m.StackSteps, m.Modifiers, m.Applier, m.Dispeller);

    public static MirrorSignature FromLoci(LociStatusInfo l) => new(
        l.IconID, l.Title, l.Description, l.CustomVFXPath, l.ExpireTicks,
        l.Type, l.Stacks, l.StackSteps, l.Modifiers, l.Applier, l.Dispeller);
}

internal static class MirrorConverter
{
    public static LociStatusInfo ToLoci(MoodlesStatusInfo m) => (
        Version: 1,
        GUID: m.GUID,
        IconID: (uint)Math.Max(0, m.IconID),
        Title: m.Title,
        Description: m.Description,
        CustomVFXPath: m.CustomVFXPath,
        ExpireTicks: m.ExpireTicks,
        Type: (byte)Math.Clamp(m.Type, 0, 2),
        Stacks: m.Stacks,
        StackSteps: m.StackSteps,
        StackToChain: 0,
        Modifiers: m.Modifiers,
        ChainedGUID: System.Guid.Empty,
        ChainType: (byte)0,
        ChainTrigger: 0,
        Applier: m.Applier,
        Dispeller: m.Dispeller);

    public static MoodlesStatusInfo ToMoodles(LociStatusInfo l) => (
        Version: 1,
        GUID: l.GUID,
        IconID: (int)l.IconID,
        Title: l.Title,
        Description: l.Description,
        CustomVFXPath: l.CustomVFXPath,
        ExpireTicks: l.ExpireTicks,
        Type: Math.Clamp((int)l.Type, 0, 2),
        Stacks: l.Stacks,
        StackSteps: l.StackSteps,
        Modifiers: l.Modifiers,
        ChainedStatus: System.Guid.Empty,
        ChainTrigger: 0,
        Applier: l.Applier,
        Dispeller: l.Dispeller,
        Permanent: false);
}

internal sealed class MirrorState
{
    public Dictionary<System.Guid, MirrorSignature> MirroredIntoLoci { get; set; } = new();
    public Dictionary<System.Guid, MirrorSignature> MirroredIntoMoodles { get; set; } = new();

    private static string FilePath(IDalamudPluginInterface pi) =>
        Path.Combine(pi.ConfigDirectory.FullName, "status_mirror_state.json");

    private static MirrorState? TryRead(string path)
    {
        try { return JsonSerializer.Deserialize<MirrorState>(File.ReadAllText(path)); }
        catch { return null; }
    }

    private void Normalize()
    {
        // Explicit JSON nulls are legal JSON even though these properties are non-nullable in C#.
        MirroredIntoLoci ??= new Dictionary<System.Guid, MirrorSignature>();
        MirroredIntoMoodles ??= new Dictionary<System.Guid, MirrorSignature>();
    }

    public static MirrorState Load(IDalamudPluginInterface pi, IPluginLog log)
    {
        var path = FilePath(pi);
        var tmp = path + ".tmp";
        var primary = File.Exists(path) ? TryRead(path) : null;
        var preferTemp = false;
        try
        {
            preferTemp = File.Exists(tmp) &&
                (primary == null || File.GetLastWriteTimeUtc(tmp) >= File.GetLastWriteTimeUtc(path));
        }
        catch { preferTemp = primary == null && File.Exists(tmp); }
        var tempState = preferTemp ? TryRead(tmp) : null;
        var recoveredTemp = tempState != null;
        var loaded = recoveredTemp ? tempState : primary;

        // A valid temp file at least as new as the primary may be the completed write from a
        // crash between Flush(true) and the atomic replace. A partial temp file is ignored.
        if (recoveredTemp)
        {
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                // The recovered in-memory state is still usable; a later save can retry the swap.
                log.Warning(ex, "Recovered mirror ledger from its temp file but could not promote it.");
            }
        }

        if (loaded == null)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            if (!File.Exists(path)) log.Information("No mirror ledger on disk yet - starting empty.");
            else log.Warning("Failed to load persisted status-mirror state (and no valid temp copy exists) - starting fresh.");
            return new MirrorState();
        }

        loaded.Normalize();
        if (!recoveredTemp)
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        log.Information("{Recovery}Loaded mirror ledger: {ToLoci} twin(s) in Loci, {ToMoodles} in Moodles (file last written {When:yyyy-MM-dd HH:mm:ss}).",
            recoveredTemp ? "Recovered mirror ledger from temp file. " : "",
            loaded.MirroredIntoLoci.Count, loaded.MirroredIntoMoodles.Count,
            File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MinValue);
        return loaded;
    }

    public bool Save(IDalamudPluginInterface pi, IPluginLog log)
    {
        try
        {
            var path = FilePath(pi);
            Directory.CreateDirectory(pi.ConfigDirectory.FullName);
            var json = JsonSerializer.Serialize(this);
            // Write to a temp file, flush, then swap it in, so a kill mid-save (/xlkill, crash) can't leave a truncated ledger.
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(json);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to save status-mirror state; the in-memory ledger remains dirty and will be retried.");
            return false;
        }
    }
}

internal sealed class MoodlesMirrorIpc : IDisposable
{
    private const int MinApiVersion = 4;
    private readonly IPluginLog _log;
    private readonly ICallGateSubscriber<int> _ver;
    private readonly ICallGateSubscriber<nint, object> _modified;
    private readonly ICallGateSubscriber<List<MoodlesStatusInfo>> _get;
    private readonly ICallGateSubscriber<MoodlesStatusInfo, IPlayerCharacter, object> _add;
    private readonly ICallGateSubscriber<System.Guid, IPlayerCharacter, object> _remove;
    private bool _subscribed;
    private DateTime _nextReadWarn = DateTime.MinValue;
    public bool Available { get; private set; }
    public event Action<nint>? LocalStatusesChanged;

    public MoodlesMirrorIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        _ver = pi.GetIpcSubscriber<int>("Moodles.Version");
        _modified = pi.GetIpcSubscriber<nint, object>("Moodles.StatusManagerModified");
        _get = pi.GetIpcSubscriber<List<MoodlesStatusInfo>>("Moodles.GetClientStatusManagerInfoV2");
        _add = pi.GetIpcSubscriber<MoodlesStatusInfo, IPlayerCharacter, object>("Moodles.AddOrUpdateMoodleByDataByPlayerV2");
        _remove = pi.GetIpcSubscriber<System.Guid, IPlayerCharacter, object>("Moodles.RemoveMoodleByPlayerV2");
        TrySubscribe();
        Refresh();
    }

    public void RefreshAvailability() => Refresh();
    private void Refresh()
    {
        var was = Available;
        try { Available = _ver.InvokeFunc() >= MinApiVersion; } catch { Available = false; }
        if (Available)
        {
            if (!was) _log.Information("Moodles IPC became available.");
            // A provider can appear before its event gate is ready; keep retrying until subscribed.
            TrySubscribe();
        }
        else
        {
            if (was) _log.Information("Moodles IPC became unavailable.");
            ResetSubscription();
        }
    }

    private void TrySubscribe()
    {
        if (_subscribed) return;
        try { _modified.Subscribe(OnModified); _subscribed = true; }
        catch (Exception ex) { _log.Debug(ex, "Could not subscribe to Moodles.StatusManagerModified yet."); }
    }

    private void ResetSubscription()
    {
        if (!_subscribed) return;
        try { _modified.Unsubscribe(OnModified); } catch { }
        // A plugin reload can invalidate the provider-side registration without updating this subscriber.
        _subscribed = false;
    }

    private void OnModified(nint addr) => LocalStatusesChanged?.Invoke(addr);

    // null means the read FAILED, which is not the same as an empty list; callers must not sync or delete off a null.
    public List<MoodlesStatusInfo>? GetLocalStatuses()
    {
        if (!Available) return null;
        try { return _get.InvokeFunc(); }
        catch (Exception ex)
        {
            var now = DateTime.UtcNow;
            if (now >= _nextReadWarn)
            {
                _nextReadWarn = now.AddSeconds(30);
                _log.Warning(ex, "Failed to read local Moodles statuses - skipping this mirror pass.");
            }
            return null;
        }
    }

    public bool TryApply(MoodlesStatusInfo status, IPlayerCharacter local)
    {
        if (!Available) return false;
        try { _add.InvokeAction(status, local); return true; }
        catch (Exception ex) { _log.Warning(ex, "Failed to apply a mirrored Moodle."); return false; }
    }

    public bool TryRemove(System.Guid guid, IPlayerCharacter local)
    {
        if (!Available) return false;
        try { _remove.InvokeAction(guid, local); return true; }
        catch (Exception ex) { _log.Warning(ex, "Failed to remove a mirrored Moodle."); return false; }
    }

    public void Dispose() => ResetSubscription();
}

internal sealed class LociMirrorIpc : IDisposable
{
    private readonly IPluginLog _log;
    private readonly ICallGateSubscriber<(int, int)> _ver;
    private readonly ICallGateSubscriber<bool> _enabled;
    private readonly ICallGateSubscriber<nint, int, object?> _modified;
    private readonly ICallGateSubscriber<List<LociStatusInfo>> _get;
    private readonly ICallGateSubscriber<LociStatusInfo, uint, int> _apply;
    private readonly ICallGateSubscriber<System.Guid, uint, int> _remove;
    private bool _subscribed;
    private DateTime _nextReadWarn = DateTime.MinValue;
    public bool Available { get; private set; }
    public event Action<nint>? LocalStatusesChanged;

    public LociMirrorIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        _ver = pi.GetIpcSubscriber<(int, int)>("Loci.ApiVersion");
        _enabled = pi.GetIpcSubscriber<bool>("Loci.IsEnabled");
        _modified = pi.GetIpcSubscriber<nint, int, object?>("Loci.ManagerChanged");
        _get = pi.GetIpcSubscriber<List<LociStatusInfo>>("Loci.GetManagerInfo");
        _apply = pi.GetIpcSubscriber<LociStatusInfo, uint, int>("Loci.ApplyStatusInfo");
        _remove = pi.GetIpcSubscriber<System.Guid, uint, int>("Loci.RemoveStatus");
        TrySubscribe();
        Refresh();
    }

    public void RefreshAvailability() => Refresh();
    private void Refresh()
    {
        var was = Available;
        try { _ver.InvokeFunc(); Available = _enabled.InvokeFunc(); }
        catch { Available = false; }
        if (Available)
        {
            if (!was) _log.Information("Loci IPC became available.");
            TrySubscribe();
        }
        else
        {
            if (was) _log.Information("Loci IPC became unavailable.");
            ResetSubscription();
        }
    }

    private void TrySubscribe()
    {
        if (_subscribed) return;
        try { _modified.Subscribe(OnModified); _subscribed = true; }
        catch (Exception ex) { _log.Debug(ex, "Could not subscribe to Loci.ManagerChanged yet."); }
    }

    private void ResetSubscription()
    {
        if (!_subscribed) return;
        try { _modified.Unsubscribe(OnModified); } catch { }
        _subscribed = false;
    }

    private void OnModified(nint addr, int type) => LocalStatusesChanged?.Invoke(addr);

    // null means the read FAILED; see MoodlesMirrorIpc.GetLocalStatuses.
    public List<LociStatusInfo>? GetLocalStatuses()
    {
        if (!Available) return null;
        try { return _get.InvokeFunc(); }
        catch (Exception ex)
        {
            var now = DateTime.UtcNow;
            if (now >= _nextReadWarn)
            {
                _nextReadWarn = now.AddSeconds(30);
                _log.Warning(ex, "Failed to read local Loci statuses - skipping this mirror pass.");
            }
            return null;
        }
    }

    public LociApiEc TryApply(LociStatusInfo status)
    {
        if (!Available) return LociApiEc.TargetInvalid;
        try
        {
            var ec = (LociApiEc)_apply.InvokeFunc(status, 0u);
            if (ec is not (LociApiEc.Success or LociApiEc.NoChange))
                _log.Warning($"Loci rejected a mirrored status: {ec}");
            return ec;
        }
        catch (Exception ex) { _log.Warning(ex, "Failed to apply a mirrored Loci status."); return LociApiEc.UnkError; }
    }

    public LociApiEc TryRemove(System.Guid guid)
    {
        if (!Available) return LociApiEc.TargetInvalid;
        try
        {
            var ec = (LociApiEc)_remove.InvokeFunc(guid, 0u);
            if (ec is not (LociApiEc.Success or LociApiEc.NoChange or LociApiEc.DataNotFound))
                _log.Warning($"Loci rejected removing a mirrored status: {ec}");
            return ec;
        }
        catch (Exception ex) { _log.Warning(ex, "Failed to remove a mirrored Loci status."); return LociApiEc.UnkError; }
    }

    public void Dispose() => ResetSubscription();
}

public sealed class StatusMirrorEngine : IDisposable
{
    private readonly Configuration _cfg;
    private readonly IDalamudPluginInterface _pi;
    private readonly IObjectTable _ot;
    private readonly IPluginLog _log;
    private readonly IFramework _fw;
    private readonly MoodlesMirrorIpc _moodles;
    private readonly LociMirrorIpc _loci;
    private readonly MirrorState _state;
    private bool _dirty;
    private Dictionary<System.Guid, MirrorSignature> MirroredIntoLoci => _state.MirroredIntoLoci;
    private Dictionary<System.Guid, MirrorSignature> MirroredIntoMoodles => _state.MirroredIntoMoodles;
    private readonly HashSet<System.Guid> _locked = new();
    private readonly Dictionary<System.Guid, DateTime> _moodlesRejected = new();
    private readonly Dictionary<System.Guid, DateTime> _lociRejected = new();
    private readonly Dictionary<System.Guid, DateTime> _recentRemoved = new();
    private const double RemovedGraceSecs = 1;
    private const double MoodlesRejectRetrySecs = 5.0;
    private readonly HashSet<System.Guid> _supersededMoodleGhosts = new();
    private readonly HashSet<System.Guid> _supersededLociGhosts = new();
    private const float MinReconcileInterval = 0.6f;
    private const double ReapplyCooldownSecs = 1.5;
    private readonly Dictionary<System.Guid, DateTime> _lastAppliedToLoci = new();
    private readonly Dictionary<System.Guid, DateTime> _lastAppliedToMoodles = new();
    private DateTime _nextSave = DateTime.UtcNow;
    private const float SaveIntervalSecs = 5.0f;
    private bool _mirrorsNeedRefresh;

    // No twin is removed in the first seconds after login, when Moodles/Loci may still be loading and report a short list.
    private const double StartupRemovalHoldSecs = 10.0;
    private DateTime _nextReconcile = DateTime.MinValue;
    private volatile bool _pendingReconcile = true;

    // Mirror writes are logged to /xllog with time since first reconcile, rate-limited to once per 10s per (status, action).
    private DateTime? _firstReconcileAt;
    private bool _startupLogged;
    private readonly Dictionary<(System.Guid, string), (DateTime At, int Suppressed)> _logGate = new();

    private void LogMirror(string direction, string action, System.Guid guid, string? title, string why)
    {
        var now = DateTime.UtcNow;
        var key = (guid, action);
        var suppressed = 0;
        if (_logGate.TryGetValue(key, out var gate))
        {
            if ((now - gate.At).TotalSeconds < 10) { _logGate[key] = (gate.At, gate.Suppressed + 1); return; }
            suppressed = gate.Suppressed;
        }
        if (_logGate.Count > 512) _logGate.Clear();
        _logGate[key] = (now, 0);
        // ':l' = literal: Dalamud/Serilog otherwise wraps string arguments in double quotes. (Dalamud already prefixes the plugin name.)
        _log.Information("Mirror {Direction:l}: {Action:l} '{Title:l}' ({Guid}) - {Why:l}{Repeats:l}{Phase:l}",
            direction, action, (title ?? "").ReplaceLineEndings(" "), guid, why,
            suppressed > 0 ? $" (+{suppressed} identical repeat(s) suppressed)" : "",
            _firstReconcileAt is { } t0 ? $" [+{FormatElapsed(now - t0)} since first reconcile]" : "");
    }

    private static string FormatElapsed(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private string LedgerNote(System.Guid g, bool inMoodles)
    {
        var (twinOf, originalOf) = inMoodles ? (MirroredIntoMoodles, MirroredIntoLoci) : (MirroredIntoLoci, MirroredIntoMoodles);
        if (twinOf.ContainsKey(g)) return inMoodles ? "ledger: twin created from a Loci status" : "ledger: twin created from a Moodles status";
        if (originalOf.ContainsKey(g)) return inMoodles ? "ledger: original, mirrored into Loci" : "ledger: original, mirrored into Moodles";
        return "NOT in ledger (will be treated as a newly applied status)";
    }

    private void LogStartupSnapshot(List<MoodlesStatusInfo> moodleList, List<LociStatusInfo> lociList)
    {
        _log.Information("First mirror reconcile after launch: Moodles reports {Moodles} status(es), Loci reports {Loci}; " +
            "ledger tracks {ToLoci} twin(s) in Loci and {ToMoodles} in Moodles. Statuses seen now were restored by Moodles/Loci from their " +
            "last save (after /xlkill that is older than the state you left). Loci may still be loading if its count looks too low.",
            moodleList.Count, lociList.Count, MirroredIntoLoci.Count, MirroredIntoMoodles.Count);
        foreach (var m in moodleList)
            _log.Information("  Moodles has '{Title:l}' ({Guid}) - {Note:l}", (m.Title ?? "").ReplaceLineEndings(" "), m.GUID, LedgerNote(m.GUID, true));
        foreach (var l in lociList)
            _log.Information("  Loci has '{Title:l}' ({Guid}) - {Note:l}", (l.Title ?? "").ReplaceLineEndings(" "), l.GUID, LedgerNote(l.GUID, false));
    }

    public bool MoodlesAvailable => _moodles.Available;
    public bool LociAvailable => _loci.Available;
    public int MirroredIntoLociCount => MirroredIntoLoci.Count;
    public int MirroredIntoMoodlesCount => MirroredIntoMoodles.Count;
    public int LockedMirrorCount => _locked.Count;
    public int MoodlesRejectedCount => _moodlesRejected.Count;
    public int LociRejectedCount => _lociRejected.Count;

    public StatusMirrorEngine(IDalamudPluginInterface pi, IFramework fw, IObjectTable ot, IPluginLog log, Configuration cfg)
    {
        _pi = pi; _fw = fw; _ot = ot; _log = log; _cfg = cfg;
        _moodles = new MoodlesMirrorIpc(pi, log);
        _loci = new LociMirrorIpc(pi, log);
        _state = MirrorState.Load(pi, log);
        _moodles.LocalStatusesChanged += OnMoodlesStatusesChanged;
        _loci.LocalStatusesChanged += OnLociStatusesChanged;
        fw.Update += OnUpdate;
    }

    private void OnMoodlesStatusesChanged(nint addr)
    {
        if (_ot.LocalPlayer?.Address != addr) return;
        _pendingReconcile = true;
        _mirrorsNeedRefresh = true;
    }

    private void OnLociStatusesChanged(nint addr)
    {
        if (_ot.LocalPlayer?.Address != addr) return;
        _pendingReconcile = true;
        _mirrorsNeedRefresh = true;
    }

    private bool IsRecentlyRemoved(System.Guid g)
    {
        if (!_recentRemoved.TryGetValue(g, out var t)) return false;
        if ((DateTime.UtcNow - t).TotalSeconds <= RemovedGraceSecs) return true;
        _recentRemoved.Remove(g);
        return false;
    }

    private static bool IsReapplyOnCooldown(Dictionary<System.Guid, DateTime> lastApplied, System.Guid guid, DateTime now)
        => lastApplied.TryGetValue(guid, out var last) && (now - last).TotalSeconds < ReapplyCooldownSecs;

    private void PruneRecent()
    {
        var now = DateTime.UtcNow;
        if (_recentRemoved.Count > 0)
        {
            var expired = new List<System.Guid>();
            foreach (var kv in _recentRemoved)
                if ((now - kv.Value).TotalSeconds > RemovedGraceSecs)
                    expired.Add(kv.Key);
            foreach (var g in expired) _recentRemoved.Remove(g);
        }
        PruneApplyTimestamps(_lastAppliedToLoci, now);
        PruneApplyTimestamps(_lastAppliedToMoodles, now);
    }

    private static void PruneApplyTimestamps(Dictionary<System.Guid, DateTime> applied, DateTime now)
    {
        if (applied.Count == 0) return;
        var expired = new List<System.Guid>();
        foreach (var kv in applied)
            if ((now - kv.Value).TotalSeconds > ReapplyCooldownSecs)
                expired.Add(kv.Key);
        foreach (var g in expired) applied.Remove(g);
    }

    private void MarkDirty() => _dirty = true;

    private bool RemovalAllowed(DateTime now) =>
        _firstReconcileAt is { } t0 && (now - t0).TotalSeconds >= StartupRemovalHoldSecs;

    private void OnUpdate(IFramework fw)
    {
        var now = DateTime.UtcNow;
        if (now < _nextReconcile) return;
        if (!_pendingReconcile && now < _nextReconcile + TimeSpan.FromSeconds(1)) return;
        _pendingReconcile = false;
        _nextReconcile = now + TimeSpan.FromSeconds(MinReconcileInterval);
        try { Reconcile(); }
        catch (Exception ex) { _log.Error(ex, "Reconcile threw."); }
        if (_dirty && now >= _nextSave)
        {
            if (_state.Save(_pi, _log)) _dirty = false;
            _nextSave = now + TimeSpan.FromSeconds(SaveIntervalSecs);
        }
    }

    private void Reconcile()
    {
        _moodles.RefreshAvailability();
        _loci.RefreshAvailability();
        PruneRecent();
        if (!_cfg.MirrorMoodlesLoci) return;
        if (_ot.LocalPlayer is not { } local) return;
        if (!_moodles.Available || !_loci.Available) return;
        var moodleList = _moodles.GetLocalStatuses();
        var lociList = _loci.GetLocalStatuses();
        if (moodleList == null || lociList == null)
        {
            // A failed read is not "no statuses": sync nothing this pass, and try again on the next one.
            return;
        }
        if (!_startupLogged)
        {
            _startupLogged = true;
            _firstReconcileAt = DateTime.UtcNow;
            LogStartupSnapshot(moodleList, lociList);
        }
        // Build the GUID indexes once and share them across both directions of this pass.
        var moodleDict = new Dictionary<Guid, MoodlesStatusInfo>(moodleList.Count);
        foreach (var m in moodleList) moodleDict[m.GUID] = m;
        var lociDict = new Dictionary<Guid, LociStatusInfo>(lociList.Count);
        foreach (var l in lociList) lociDict[l.GUID] = l;
        SyncMoodlesToLoci(moodleList, moodleDict, lociDict, _mirrorsNeedRefresh);
        SyncLociToMoodles(lociList, lociDict, moodleDict, local, _mirrorsNeedRefresh);
        _mirrorsNeedRefresh = false;
    }

    private static Dictionary<MirrorSignature, List<Guid>> BuildStaleTwinIndex<TSource, TTarget>(
        Dictionary<Guid, MirrorSignature> ledger,
        Dictionary<Guid, TSource> sourceByGuid,
        Dictionary<Guid, TTarget> targetByGuid,
        Dictionary<Guid, MirrorSignature> oppositeDirectionLedger,
        Func<TTarget, MirrorSignature> targetSignature)
    {
        var index = new Dictionary<MirrorSignature, List<Guid>>();
        foreach (var kv in ledger)
        {
            if (!sourceByGuid.ContainsKey(kv.Key) || oppositeDirectionLedger.ContainsKey(kv.Key)) continue;
            // Do not classify a target that has since been edited as the old mirrored twin.
            if (targetByGuid.TryGetValue(kv.Key, out var target) && targetSignature(target) != kv.Value) continue;
            if (!index.TryGetValue(kv.Value, out var guids)) index[kv.Value] = guids = new List<Guid>();
            guids.Add(kv.Key);
        }
        return index;
    }

    private static void MarkSupersededTwins(
        Dictionary<MirrorSignature, List<Guid>> index, MirrorSignature signature,
        Guid currentGuid, HashSet<Guid> superseded)
    {
        if (!index.TryGetValue(signature, out var candidates)) return;
        foreach (var guid in candidates)
            if (guid != currentGuid) superseded.Add(guid);
    }

    private static bool IsSuccessfulLociRemoval(LociApiEc ec) =>
        ec is LociApiEc.Success or LociApiEc.NoChange or LociApiEc.DataNotFound;

    private void SyncMoodlesToLoci(List<MoodlesStatusInfo> moodleList,
        Dictionary<Guid, MoodlesStatusInfo> moodleDict, Dictionary<Guid, LociStatusInfo> lociDict, bool force)
    {
        var now = DateTime.UtcNow;

        _supersededMoodleGhosts.RemoveWhere(g => !moodleDict.ContainsKey(g));
        if (_lociRejected.Count > 0)
            foreach (var g in new List<Guid>(_lociRejected.Keys))
                if (!moodleDict.ContainsKey(g)) _lociRejected.Remove(g);
        if (_locked.Count > 0)
            foreach (var g in new List<Guid>(_locked))
                if (!moodleDict.ContainsKey(g) && !MirroredIntoLoci.ContainsKey(g)) _locked.Remove(g);

        if (force)
        {
            var keys = new List<Guid>(MirroredIntoLoci.Keys);
            foreach (var g in keys)
            {
                if (!moodleDict.TryGetValue(g, out var src)) continue;
                var sig = MirrorSignature.FromMoodles(src);
                var hasTarget = lociDict.TryGetValue(g, out var target);
                var targetMatches = hasTarget && MirrorSignature.FromLoci(target) == sig;
                // If the Moodle source has not changed but an existing Loci twin has been
                // edited independently, leave that destination edit alone. Only propagate
                // when the source signature changes; a missing twin can still be restored.
                if (MirroredIntoLoci.TryGetValue(g, out var trackedSource) && trackedSource == sig &&
                    hasTarget && !targetMatches)
                    continue;
                if (targetMatches)
                {
                    if (MirroredIntoLoci[g] != sig) { MirroredIntoLoci[g] = sig; MarkDirty(); }
                    _lociRejected.Remove(g);
                    _locked.Remove(g);
                    continue;
                }
                if (IsReapplyOnCooldown(_lastAppliedToLoci, g, now)) continue;
                if (_lociRejected.TryGetValue(g, out var retryAt) && now < retryAt) continue;

                var ec = _loci.TryApply(MirrorConverter.ToLoci(src));
                if (ec is LociApiEc.Success or LociApiEc.NoChange)
                {
                    MirroredIntoLoci[g] = sig; MarkDirty(); _lastAppliedToLoci[g] = now;
                    _lociRejected.Remove(g); _locked.Remove(g);
                    if (ec == LociApiEc.Success) LogMirror("Moodles -> Loci", "re-applied", g, src.Title, "source or target status changed");
                }
                else if (ec == LociApiEc.ItemLocked)
                {
                    if (_locked.Add(g)) _log.Warning($"Loci status locked: {g}");
                    _lastAppliedToLoci[g] = now;
                }
                else
                {
                    if (!_lociRejected.ContainsKey(g))
                        _log.Warning($"Loci rejected mirrored status '{src.Title}' ({g}) as invalid data ({ec}) - likely a bad icon ID, empty title, zero duration, or text-formatting error, not a permission setting.");
                    _lociRejected[g] = now + TimeSpan.FromSeconds(MoodlesRejectRetrySecs);
                }
            }
        }

        var staleIndex = BuildStaleTwinIndex(MirroredIntoLoci, moodleDict, lociDict, MirroredIntoMoodles, MirrorSignature.FromLoci);

        // Only regard a same-GUID entry as a twin when its actual content matches the source.
        // A reused/colliding GUID with different content must be updated, not silently adopted.
        foreach (var m in moodleList)
        {
            if (MirroredIntoMoodles.ContainsKey(m.GUID) || IsRecentlyRemoved(m.GUID) || _supersededMoodleGhosts.Contains(m.GUID))
                continue;

            var sig = MirrorSignature.FromMoodles(m);
            var already = MirroredIntoLoci.TryGetValue(m.GUID, out var known);
            if (already && known == sig && lociDict.TryGetValue(m.GUID, out var trackedTwin) &&
                MirrorSignature.FromLoci(trackedTwin) != sig)
            {
                // The source is unchanged and the destination still exists, so treat this as
                // an external destination-side edit rather than overwriting it on every pass.
                _lociRejected.Remove(m.GUID);
                continue;
            }
            if (lociDict.TryGetValue(m.GUID, out var existingTwin) && MirrorSignature.FromLoci(existingTwin) == sig)
            {
                if (!already || known != sig)
                {
                    MirroredIntoLoci[m.GUID] = sig; MarkDirty();
                    LogMirror("Moodles -> Loci", "adopted existing Loci copy (no write)", m.GUID, m.Title,
                        already ? "existing same-GUID copy already matches the current source" : "same GUID and content already present in Loci");
                }
                _lociRejected.Remove(m.GUID);
                _locked.Remove(m.GUID);
                MarkSupersededTwins(staleIndex, sig, m.GUID, _supersededMoodleGhosts);
                continue;
            }

            if (IsReapplyOnCooldown(_lastAppliedToLoci, m.GUID, now)) continue;
            if (_lociRejected.TryGetValue(m.GUID, out var retryAt) && now < retryAt) continue;

            var ec = _loci.TryApply(MirrorConverter.ToLoci(m));
            if (ec is LociApiEc.Success or LociApiEc.NoChange)
            {
                MirroredIntoLoci[m.GUID] = sig; MarkDirty(); _lastAppliedToLoci[m.GUID] = now;
                _lociRejected.Remove(m.GUID); _locked.Remove(m.GUID);
                if (ec == LociApiEc.Success)
                    LogMirror("Moodles -> Loci", already ? "re-applied" : "applied", m.GUID, m.Title,
                        already ? "twin was missing from Loci or differed from the source" : "Moodles status not yet mirrored");
                // Defer stale-twin removal until a later successful read confirms this new GUID/content.
            }
            else if (ec == LociApiEc.ItemLocked)
            {
                if (_locked.Add(m.GUID)) _log.Warning($"Loci status locked: {m.GUID}");
                _lastAppliedToLoci[m.GUID] = now;
            }
            else
            {
                if (!_lociRejected.ContainsKey(m.GUID))
                    _log.Warning($"Loci rejected mirrored status '{m.Title}' ({m.GUID}) as invalid data ({ec}) - likely a bad icon ID, empty title, zero duration, or text-formatting error, not a permission setting.");
                _lociRejected[m.GUID] = now + TimeSpan.FromSeconds(MoodlesRejectRetrySecs);
            }
        }

        // A replacement is only removed after its new twin is observed with matching content.
        // Keep the ledger until the old target is confirmed absent; this also makes failed/locked
        // removals retryable without risking deletion of the only surviving copy.
        foreach (var g in new List<Guid>(_supersededMoodleGhosts))
        {
            if (!lociDict.TryGetValue(g, out var oldTwin))
            {
                if (MirroredIntoLoci.Remove(g)) { MarkDirty(); _recentRemoved[g] = now; }
                _locked.Remove(g);
                continue;
            }
            if (!MirroredIntoLoci.TryGetValue(g, out var oldSignature) || MirrorSignature.FromLoci(oldTwin) != oldSignature)
                continue; // The destination copy has diverged; do not delete it as a stale twin.

            var staleEc = _loci.TryRemove(g);
            if (staleEc == LociApiEc.ItemLocked)
            {
                if (_locked.Add(g)) _log.Warning($"Loci status locked: {g}");
            }
            else if (IsSuccessfulLociRemoval(staleEc))
            {
                _locked.Remove(g);
                LogMirror("Moodles -> Loci", "removed stale twin", g, oldTwin.Title, "replacement with identical content is confirmed in Loci");
            }
        }

        var toRemove = new List<Guid>();
        foreach (var kv in MirroredIntoLoci)
            if (!moodleDict.ContainsKey(kv.Key)) toRemove.Add(kv.Key);
        foreach (var g in toRemove)
        {
            if (!RemovalAllowed(now)) continue;
            if (lociDict.TryGetValue(g, out var twin))
            {
                if (MirroredIntoLoci.TryGetValue(g, out var expected) && MirrorSignature.FromLoci(twin) != expected)
                {
                    // The target was edited after mirroring. Relinquish ownership instead of deleting it.
                    MirroredIntoLoci.Remove(g); MarkDirty(); _locked.Remove(g);
                    LogMirror("Moodles -> Loci", "preserved changed status", g, twin.Title, "target content no longer matches the tracked Moodle twin");
                    continue;
                }
                var ec = _loci.TryRemove(g);
                if (ec == LociApiEc.ItemLocked)
                {
                    if (_locked.Add(g)) _log.Warning($"Loci status locked: {g}");
                }
                else if (IsSuccessfulLociRemoval(ec))
                {
                    _locked.Remove(g);
                    LogMirror("Moodles -> Loci", "removed twin", g, twin.Title, $"source status is no longer in Moodles ({ec})");
                }
                continue;
            }
            _log.Debug("Ledger entry dropped for {Guid} (Loci twin confirmed gone).", g);
            if (MirroredIntoLoci.Remove(g)) MarkDirty();
            _locked.Remove(g); _recentRemoved[g] = now;
        }
    }

    private void SyncLociToMoodles(List<LociStatusInfo> lociList,
        Dictionary<Guid, LociStatusInfo> lociDict, Dictionary<Guid, MoodlesStatusInfo> moodleDict,
        IPlayerCharacter local, bool force)
    {
        var now = DateTime.UtcNow;

        _supersededLociGhosts.RemoveWhere(g => !lociDict.ContainsKey(g));
        if (_moodlesRejected.Count > 0)
            foreach (var g in new List<Guid>(_moodlesRejected.Keys))
                if (!lociDict.ContainsKey(g)) _moodlesRejected.Remove(g);

        if (force)
        {
            var keys = new List<Guid>(MirroredIntoMoodles.Keys);
            foreach (var g in keys)
            {
                if (!lociDict.TryGetValue(g, out var src)) continue;
                var sig = MirrorSignature.FromLoci(src);
                var hasTarget = moodleDict.TryGetValue(g, out var target);
                var targetMatches = hasTarget && MirrorSignature.FromMoodles(target) == sig;
                // Preserve destination-side edits while the tracked Loci source is unchanged.
                // A missing Moodles twin can still be restored by the normal reconciliation pass.
                if (MirroredIntoMoodles.TryGetValue(g, out var trackedSource) && trackedSource == sig &&
                    hasTarget && !targetMatches)
                    continue;
                if (targetMatches)
                {
                    if (MirroredIntoMoodles[g] != sig) { MirroredIntoMoodles[g] = sig; MarkDirty(); }
                    _moodlesRejected.Remove(g);
                    continue;
                }
                if (IsReapplyOnCooldown(_lastAppliedToMoodles, g, now)) continue;
                if (_moodlesRejected.TryGetValue(g, out var retryAt) && now < retryAt) continue;

                if (_moodles.TryApply(MirrorConverter.ToMoodles(src), local))
                {
                    MirroredIntoMoodles[g] = sig; MarkDirty(); _lastAppliedToMoodles[g] = now;
                    _moodlesRejected.Remove(g);
                    LogMirror("Loci -> Moodles", "re-applied", g, src.Title, "source or target status changed");
                }
                else _lastAppliedToMoodles[g] = now; // Avoid hammering a temporarily failing IPC gate.
            }
        }

        var staleIndex = BuildStaleTwinIndex(MirroredIntoMoodles, lociDict, moodleDict, MirroredIntoLoci, MirrorSignature.FromMoodles);

        foreach (var l in lociList)
        {
            if (MirroredIntoLoci.ContainsKey(l.GUID) || _locked.Contains(l.GUID) || IsRecentlyRemoved(l.GUID) || _supersededLociGhosts.Contains(l.GUID))
                continue;

            var sig = MirrorSignature.FromLoci(l);
            var already = MirroredIntoMoodles.TryGetValue(l.GUID, out var known);
            if (already && known == sig && moodleDict.TryGetValue(l.GUID, out var trackedTwin) &&
                MirrorSignature.FromMoodles(trackedTwin) != sig)
            {
                // The source is unchanged and the destination still exists, so preserve
                // modifications made by another plugin instead of writing over them.
                _moodlesRejected.Remove(l.GUID);
                continue;
            }
            if (moodleDict.TryGetValue(l.GUID, out var existingTwin) && MirrorSignature.FromMoodles(existingTwin) == sig)
            {
                if (!already || known != sig)
                {
                    MirroredIntoMoodles[l.GUID] = sig; MarkDirty();
                    LogMirror("Loci -> Moodles", "adopted existing Moodles copy (no write)", l.GUID, l.Title,
                        already ? "existing same-GUID copy already matches the current source" : "same GUID and content already present in Moodles");
                }
                _moodlesRejected.Remove(l.GUID);
                MarkSupersededTwins(staleIndex, sig, l.GUID, _supersededLociGhosts);
                continue;
            }

            // A prior successful IPC call whose GUID is still absent means Moodles rejected it.
            // A present-but-different target is instead reconciled from the current Loci source.
            if (already && known == sig && !moodleDict.ContainsKey(l.GUID))
            {
                // Do not call a just-issued Add rejected until the manager has had time to publish it.
                if (IsReapplyOnCooldown(_lastAppliedToMoodles, l.GUID, now)) continue;
                MirroredIntoMoodles.Remove(l.GUID); MarkDirty();
                if (!_moodlesRejected.ContainsKey(l.GUID))
                    _log.Warning($"Moodles rejected mirrored status '{l.Title}' ({l.GUID}) - check 'Allow other plugins apply Moodles' and 'Allow applying moodles from everyone' in Moodles' settings.");
                _moodlesRejected[l.GUID] = now + TimeSpan.FromSeconds(MoodlesRejectRetrySecs);
                already = false;
            }

            if (_moodlesRejected.TryGetValue(l.GUID, out var retryAt) && now < retryAt) continue;
            if (IsReapplyOnCooldown(_lastAppliedToMoodles, l.GUID, now)) continue;

            if (_moodles.TryApply(MirrorConverter.ToMoodles(l), local))
            {
                MirroredIntoMoodles[l.GUID] = sig; MarkDirty(); _lastAppliedToMoodles[l.GUID] = now;
                _moodlesRejected.Remove(l.GUID);
                LogMirror("Loci -> Moodles", already ? "re-applied" : "applied", l.GUID, l.Title,
                    already ? "twin was missing from Moodles or differed from the source" : "Loci status not yet mirrored");
                // As above, stale copies are retired only once the new copy is visible and matches.
            }
            else _lastAppliedToMoodles[l.GUID] = now;
        }

        foreach (var g in new List<Guid>(_supersededLociGhosts))
        {
            if (!moodleDict.TryGetValue(g, out var oldTwin))
            {
                if (MirroredIntoMoodles.Remove(g)) { MarkDirty(); _recentRemoved[g] = now; }
                continue;
            }
            if (!MirroredIntoMoodles.TryGetValue(g, out var oldSignature) || MirrorSignature.FromMoodles(oldTwin) != oldSignature)
                continue; // Preserve a destination status that no longer matches the tracked mirrored copy.

            if (_moodles.TryRemove(g, local))
                LogMirror("Loci -> Moodles", "removed stale twin", g, oldTwin.Title, "replacement with identical content is confirmed in Moodles");
        }

        var toRemove = new List<Guid>();
        foreach (var kv in MirroredIntoMoodles)
            if (!lociDict.ContainsKey(kv.Key)) toRemove.Add(kv.Key);
        foreach (var g in toRemove)
        {
            if (!RemovalAllowed(now)) continue;
            if (moodleDict.TryGetValue(g, out var twin))
            {
                if (MirroredIntoMoodles.TryGetValue(g, out var expected) && MirrorSignature.FromMoodles(twin) != expected)
                {
                    MirroredIntoMoodles.Remove(g); MarkDirty();
                    LogMirror("Loci -> Moodles", "preserved changed status", g, twin.Title, "target content no longer matches the tracked Loci twin");
                    continue;
                }
                if (_moodles.TryRemove(g, local))
                    LogMirror("Loci -> Moodles", "removed twin", g, twin.Title, "source status is no longer in Loci");
                continue;
            }
            _log.Debug("Ledger entry dropped for {Guid} (Moodles twin confirmed gone).", g);
            if (MirroredIntoMoodles.Remove(g)) MarkDirty();
            _recentRemoved[g] = now;
        }
    }

    public void Dispose()
    {
        _fw.Update -= OnUpdate;
        _moodles.LocalStatusesChanged -= OnMoodlesStatusesChanged;
        _loci.LocalStatusesChanged -= OnLociStatusesChanged;
        if (_dirty) _state.Save(_pi, _log);
        _moodles.Dispose();
        _loci.Dispose();
    }
}