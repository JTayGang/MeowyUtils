using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Gpu;
using RealDebuffs.Posing;

namespace RealDebuffs;

/// Maps the player's statuses to DebuffKinds each frame and draws enabled effects in DrawOrder.
public sealed class EffectManager
{
    private readonly ISceneEffect[] _order;

    /// How long an effect takes to fade fully in from nothing.
    private const float FadeInPerSecond = 1f / CastTracker.FadeInSeconds;

    /// Effects that have thrown this session; skipped until reload. Config is left untouched.
    private readonly HashSet<DebuffKind> _crashedKinds = new();

    private readonly Dictionary<DebuffKind, float> _currentAlpha = new();
    private readonly HashSet<DebuffKind> _wanted = new();
    private readonly Dictionary<DebuffKind, float> _targetStrength = new();
    /// The strength an effect last had, which it keeps while it fades out.
    private readonly Dictionary<DebuffKind, float> _shownStrength = new();
    private readonly Dictionary<DebuffKind, int> _stacks = new();
    private readonly Dictionary<DebuffKind, float> _timeLeft = new();
    /// The same, but of several the last to run out; without end if any of them is.
    private readonly Dictionary<DebuffKind, float> _longest = new();
    /// The most any of the character's statuses does to their movement in the game itself.
    private GameHold _gameHold;
    /// When each effect's status would run out by itself (_clock's seconds): gone well before that, it was taken off. One that does not say when never runs out.
    private readonly Dictionary<DebuffKind, float> _runsOut = new();
    private readonly HashSet<DebuffKind> _cleansed = new();
    /// Seconds early that still count as running out: the last of a status's time is the server's to say.
    private const float Early = 1f;
    /// The effects that had the player fast in the last frame, and the way out of that.
    private readonly HashSet<DebuffKind> _captors = new();
    private readonly EscapeTrial _trial = new();
    private readonly EscapePopup _popup;
    private int _clicks;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private float _lastTime;

    // Per-heartbeat inputs; dictionaries are replaced, never mutated (the scene caches by instance).
    private static readonly IReadOnlyDictionary<string, string> NoOverrides = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<DebuffKind, Vector4> NoModifierColors = new Dictionary<DebuffKind, Vector4>();
    private int _resolvedTick = -1;
    private volatile bool _inputsStale = true;
    private CustomStatusSnapshot _snapshot = CustomStatusSnapshot.Empty;
    private DebuffKind[] _ruleKinds = Array.Empty<DebuffKind>();
    private IReadOnlyDictionary<string, string> _materialOverrides = NoOverrides;
    private IReadOnlyDictionary<DebuffKind, Vector4> _modifierColors = NoModifierColors;
    private int _seenPreviewVersion;
    private bool _worldSampled;
    private Dictionary<DebuffKind, Vector4> _configColors = new();

    /// Per-frame buffer effects emit into, then the shed and presenter work through.
    private readonly EffectScene _scene = new();
    private readonly StrokeShed _shed = new();

    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly ICondition _condition;
    private readonly IGameGui _gameGui;
    private readonly StatusCatalog _catalog;
    private readonly Configuration _config;
    private readonly ChatBlocker _chatBlocker;
    private readonly HealBlocker _healBlocker;
    private readonly BodyPoser _poser;
    private readonly PoseShare _share;
    private readonly MovementGrip _grip;
    private readonly BodyWetness _wetness;
    private readonly ShadowCaster _shadows;
    private readonly FxRenderer _fx;
    private int _seenBlocked, _seenRefused;
    private readonly CustomStatusWatcher _customStatuses;
    private readonly IPluginLog _log;
    private readonly FramePresenter _presenter;
    private readonly BodySampler _body;
    private readonly HotbarReader _hotbars;
    private bool _hotbarsRead, _healingRefused;
    private Func<WorldView?, string>? _captureNext;

    /// Runs on the next frame with the camera and character, whatever is or is not showing.
    internal void CaptureNextFrame(Func<WorldView?, string> take) => _captureNext = take;

    internal EffectManager(
        IReadOnlyList<ISceneEffect> effects,
        IClientState clientState, IObjectTable objectTable, ICondition condition, IGameGui gameGui,
        StatusCatalog catalog, Configuration config, ChatBlocker chatBlocker, HealBlocker healBlocker,
        CustomStatusWatcher customStatuses, IPluginLog log, GpuRenderer gpu, FxRenderer fx, BodyPoser poser, PoseShare share, MovementGrip grip, BodyWetness wetness, ShadowCaster shadows, IDataManager data, EscapePopup popup)
    {
        _popup = popup;
        _presenter = new FramePresenter(gpu, fx);
        _order = effects.ToArray();
        _clientState = clientState;
        _objectTable = objectTable;
        _condition = condition;
        _gameGui = gameGui;
        _catalog = catalog;
        _config = config;
        _chatBlocker = chatBlocker;
        _healBlocker = healBlocker;
        _poser = poser;
        _share = share;
        _grip = grip;
        _shadows = shadows; _fx = fx;
        _wetness = wetness;
        var limbs = new LimbReader(data, log);
        _hotbars = new HotbarReader(gameGui, healBlocker.Stops);
        _body = new BodySampler(limbs); _poser.Worn = limbs.TakeWorn; _fx.Age = _body.Age;
        _customStatuses = customStatuses;
        _log = log;
        DrawGuard.Log = msg => _log.Warning(msg);

        foreach (var effect in _order)
            _currentAlpha[effect.Kind] = 0f;
    }

    /// One frame: resolve inputs, see which effects are wanted, let each emit into the scene, then shed and present.
    public void Draw()
    {
        float time = (float)_clock.Elapsed.TotalSeconds;
        float dt = _lastTime <= 0f ? 0f : Math.Clamp(time - _lastTime, 0f, 0.25f);
        _lastTime = time;

        ImageCamera.Next();
        bool suppressed = IsSuppressed();
        RefreshInputs();

        var player = _objectTable.LocalPlayer;
        bool live = !suppressed && player != null;
        if (_captureNext is { } take)
        {
            _captureNext = null;
            try { _log.Information($"RealDebuffs: capturing to {take(_body.Sample(player?.Address ?? 0))}"); }
            catch (Exception ex) { _log.Error(ex, "RealDebuffs: capture failed."); }
        }
        GatherWanted(live ? player : null);
        NoteCleansed(time);

        bool Gags(DebuffKind kind) => _config.IsHardcore(kind) && _config.IsEnabled(kind) && _wanted.Contains(kind);
        _chatBlocker.SetSilenced(Gags(DebuffKind.Silence));
        _chatBlocker.SetAsleep(Gags(DebuffKind.Sleep));

        // Read even when nothing listens, so a block is never replayed later.
        int blockedNow = _chatBlocker.BlockedCount;
        bool chatBlocked = blockedNow != _seenBlocked;
        _seenBlocked = blockedNow;

        // A test stops healing too, or there would be no trying it out. Only ever before the game asks the server.
        _healBlocker.Set(live && (Gags(DebuffKind.Infirmity) || _config.IsHardcore(DebuffKind.Infirmity) && _config.IsEnabled(DebuffKind.Infirmity) && EffectPreview.IsForced(DebuffKind.Infirmity)), player);
        _healingRefused = _healBlocker.BlockedCount != _seenRefused;
        _seenRefused = _healBlocker.BlockedCount;

        var screenSize = ImGui.GetIO().DisplaySize;
        if (screenSize.X < 64f || screenSize.Y < 64f) return;

        _fx.Batch.Shadows = _shadows.Update(true);
        _presenter.Begin(_scene, screenSize);
        _scene.Overrides = live ? _materialOverrides : NoOverrides;
        _scene.ModifierColors = live ? _modifierColors : NoModifierColors;
        _scene.World = null;
        _scene.Escaped = _trial.Freed || !CanBeHauled();
        _worldSampled = false;
        _hotbarsRead = false;
        float shut = 0f;      // how far the player's own eyes are covered

        foreach (var effect in _order)
        {
            if (_crashedKinds.Contains(effect.Kind)) continue;

            float alpha = Fade(effect, suppressed, dt);
            if (alpha <= 0.001f) continue;
            if (effect.CoversInterface) shut = MathF.Max(shut, alpha);

            try { Emit(effect, alpha, screenSize, time, dt, live, chatBlocked, player?.Address ?? 0); }
            catch (Exception ex)
            {
                _crashedKinds.Add(effect.Kind);
                _log.Error(ex, $"RealDebuffs: {effect.Kind} effect threw during Emit or OnChatBlocked - skipping it for the rest of this session.");
            }
        }

        _captors.Clear();
        _captors.UnionWith(_scene.Captors);

        bool held = live && CanBeHauled();
        int taps = _grip.Listen(_trial.Open);
        _trial.Update(dt, held && _captors.Count > 0, _gameHold != GameHold.Takes, Math.Min(taps + _clicks, 3));
        _clicks = live ? _popup.Draw(_trial, screenSize, dt, taps > 0) : 0;
        _scene.Hold.Effort = _trial.Effort;
        _poser.Set(held ? _scene.Hold : null);
        // In a fight as out of it. What the game holds or moves by itself is left to it, and whom it slows already is not put to a walk as well.
        bool grips = held && _gameHold != GameHold.Takes;
        _grip.Set(grips && _scene.Hold.Slows, grips && _scene.Hold.Stops, _scene.Hold.Tether, grips ? _scene.Hold.Reach : 0f, walks: _gameHold == GameHold.None, lost: grips ? _scene.Hold.Lost : 0);
        _poser.Share = _config.SharePose;
        _share.Update(_poser.Shared);
        _wetness.Set(player?.Address ?? 0, live && _scene.Soaked);

        _shed.Update(_scene, time, dt);
        _presenter.KeepClear = _config.KeepInterface ? 1f - shut : 0f;
        _presenter.Present(_scene, time, _config.GlobalIntensity);
    }

    /// Nothing at all should show: switched off, no game UI, group pose or a cutscene.
    private bool IsSuppressed() =>
        !_config.Enabled
        || _gameGui.GameUiHidden
        || _clientState.IsGPosing
        || (_config.HideDuringCutscenes && (
            _condition[ConditionFlag.WatchingCutscene] ||
            _condition[ConditionFlag.WatchingCutscene78] ||
            _condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            _condition[ConditionFlag.CreatingCharacter]));

    /// Whether the character stands on their own feet, so that something may haul on them.
    private bool CanBeHauled() => !(
        _condition[ConditionFlag.Mounted] || _condition[ConditionFlag.RidingPillion] || _condition[ConditionFlag.InFlight]
        || _condition[ConditionFlag.Swimming] || _condition[ConditionFlag.Diving] || _condition[ConditionFlag.Unconscious]
        || _condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51]);

    /// Re-resolves statuses, settings and previews when any of them has changed.
    private void RefreshInputs()
    {
        // Tick before snapshot: if a beat lands in between we re-sync next frame, never miss one.
        int tick = _customStatuses.Tick;
        EffectPreview.ExpirePreviews();
        if (EffectPreview.Version != _seenPreviewVersion)
        {
            _seenPreviewVersion = EffectPreview.Version;
            _inputsStale = true;
        }
        if (!_inputsStale && tick == _resolvedTick) return;

        _inputsStale = false;
        _resolvedTick = tick;
        ResolveInputs(_customStatuses.Snapshot);
    }

    /// Which effects the character's statuses ask for, how strongly and at how many stacks. A null player asks for none.
    private void GatherWanted(IPlayerCharacter? player)
    {
        _wanted.Clear();
        _targetStrength.Clear();
        _stacks.Clear();
        _timeLeft.Clear();
        _longest.Clear();
        _gameHold = GameHold.None;
        if (player == null) return;

        foreach (var status in player.StatusList)
        {
            if (status.StatusId == 0) continue;
            if (_catalog.HoldOf(status.StatusId) is var hold && hold > _gameHold) _gameHold = hold;
            if (!_catalog.TryGetEffect(status.StatusId, out var kind, out var strength, out var maxStacks)) continue;

            _wanted.Add(kind);
            if (!_targetStrength.TryGetValue(kind, out var soFar) || strength > soFar)
                _targetStrength[kind] = strength;

            // The game shows a freshly applied status's time as negative until the server confirms it. Of several, the first to run out counts.
            float left = MathF.Abs(status.RemainingTime);
            if (left > 0f) _timeLeft[kind] = _timeLeft.TryGetValue(kind, out float other) ? MathF.Min(other, left) : left;

            _longest[kind] = MathF.Max(_longest.GetValueOrDefault(kind), left > 0f ? left : float.PositiveInfinity);

            // Every status that maps to a kind adds its stacks: two vulnerabilities are worse than one.
            _stacks[kind] = _stacks.GetValueOrDefault(kind) + StatusCatalog.StacksOf(status.Param, maxStacks);
        }

        // Custom rules join the real debuffs, so a custom Silence also locks chat.
        foreach (var kind in _ruleKinds)
        {
            _wanted.Add(kind);
            _targetStrength[kind] = 1f;
            _longest[kind] = float.PositiveInfinity;
        }

        foreach (var kind in _snapshot.TooltipKinds)
        {
            _wanted.Add(kind);
            _longest[kind] = float.PositiveInfinity;
        }
    }

    /// Tells a status that was taken off early from one that ran out. Custom statuses do not say how long they last, so they too count as taken off: nobody is held on to past those.
    private void NoteCleansed(float time)
    {
        foreach (var effect in _order)
        {
            var kind = effect.Kind;
            if (EffectPreview.IsForced(kind))
                _runsOut[kind] = time + (EffectPreview.EndsAtMs(kind) - Environment.TickCount64) / 1000f;
            else if (!_wanted.Contains(kind))
            {
                if (_runsOut.Remove(kind, out float due) && time < due - Early) _cleansed.Add(kind);
                continue;
            }
            else _runsOut[kind] = _longest.TryGetValue(kind, out float left) ? time + left : float.PositiveInfinity;
            _cleansed.Remove(kind);
        }
    }

    /// Moves an effect's alpha toward on or off and returns it.
    private float Fade(ISceneEffect effect, bool suppressed, float dt)
    {
        var kind = effect.Kind;
        // a status that ran out may go slowly; anything hidden or switched off goes at once
        bool hidden = suppressed || !_config.IsEnabled(kind);
        bool active = !suppressed && _config.IsEnabled(kind) && (_wanted.Contains(kind) || EffectPreview.IsForced(kind));
        if (active) _shownStrength[kind] = _targetStrength.GetValueOrDefault(kind, 1f);
        float rate = active ? FadeInPerSecond : 1f / (hidden ? ISceneEffect.QuickFade : effect.FadeOutSeconds);
        float alpha = _currentAlpha[kind], next = MoveTowards(alpha, active ? 1f : 0f, rate * dt);
        // while it still has hold of the player it goes only so far
        if (!active && !hidden && _captors.Contains(kind)) next = MathF.Max(next, MathF.Min(alpha, 1f - Captivity.Stays));
        return _currentAlpha[kind] = next;
    }

    /// Hands an effect whatever it opted into, then lets it emit.
    private void Emit(ISceneEffect effect, float alpha, Vector2 screenSize, float time, float dt, bool live, bool chatBlocked, nint character)
    {
        var kind = effect.Kind;

        if (chatBlocked && effect is IReactsToBlockedChat reactsToChat)
            reactsToChat.OnChatBlocked(time);

        if (_healingRefused && effect is IReactsToBlockedHealing reactsToHealing)
            reactsToHealing.OnHealingBlocked();

        if (effect is IReceivesStacks stacked)
            stacked.SetStacks(EffectPreview.IsForced(kind) ? EffectPreview.GetForcedStacks(kind) : Math.Max(1, _stacks.GetValueOrDefault(kind)));

        if (effect is IReceivesTimer timed)
            timed.SetTimeLeft(EffectPreview.IsForced(kind) ? (EffectPreview.EndsAtMs(kind) - Environment.TickCount64) / 1000f : _timeLeft.GetValueOrDefault(kind));

        // The camera and skeleton are read once a frame, and only when something wants them.
        if (effect is IUsesWorld && !_worldSampled)
        {
            _worldSampled = true;
            _scene.World = _body.Sample(character);
        }

        // So are the hotbars, which only a hardcore effect covers.
        if (effect is IUsesHotbar && !_hotbarsRead && _config.IsHardcore(kind))
        {
            _hotbarsRead = true;
            _hotbars.Read(_scene.Hotbar);
        }

        long probe = FrameProbe.Start();
        _scene.Begin(kind, effect.HasWorldHalf ? _config.ShownOf(kind) : Shown.Both, _config.IsHardcore(kind), _cleansed.Contains(kind));
        try { effect.Emit(_scene, screenSize, alpha * _shownStrength.GetValueOrDefault(kind, 1f), time, dt, ResolveColorOverride(kind, live)); }
        finally { _scene.End(); }
        FrameProbe.Emit(kind, probe);
    }

    /// At every step of the game's logic: the character as that step left them (BodySampler.Keep).
    public void KeepBody(long step, nint character) => _body.Keep(step, character);

    /// One line for '/realdebuffs gpu': whether the GPU renderers are running, why not, and their last GPU times.
    public string GpuStatus => _presenter.Status(_scene.Gpu) + $"; character: {_body.Status}; limbs: {_body.LimbStatus}; posing: {_poser.Status}; skin: {_poser.SkinStatus}; pose sync: {_share.Status}; infirmity: {_healBlocker.Status}; movement: {_grip.Status}{(_gameHold switch { GameHold.Takes => ", left to the game's own hold", GameHold.Slows => ", slowed by the game already", _ => "" })}; shadows: {_shadows.Status}; hotbars: {_hotbars.Status}; wetness: {_wetness.Status}";

    /// Starts the render-scale sweep (see GpuRenderer.StartSweep); read the result with GpuStatus.
    public void StartGpuSweep() => _presenter.StartSweep();

    /// Call after any settings edit so the next frame re-resolves instead of waiting for the heartbeat.
    public void Invalidate() => _inputsStale = true;

    /// Rebuilds everything derived from the Moodles/Loci snapshot and the settings.
    private void ResolveInputs(CustomStatusSnapshot snapshot)
    {
        _snapshot = snapshot;

        var ruleKinds = new List<DebuffKind>();
        foreach (var rule in _config.CustomStatusRules)
        {
            if (rule.Enabled && snapshot.Contains(rule.GetKey()) && !ruleKinds.Contains(rule.Kind))
                ruleKinds.Add(rule.Kind);
        }
        _ruleKinds = ruleKinds.ToArray();

        var overrides = new Dictionary<string, string>(_config.MaterialOverrides, StringComparer.Ordinal);
        foreach (var kv in snapshot.TooltipMaterialOverrides)
            overrides[kv.Key] = kv.Value;

        // A preview from the generator shows its whole look (materials and both colours), over anything a status asks for.
        var previewColors = new Dictionary<DebuffKind, Vector4>();
        long now = Environment.TickCount64;
        foreach (var look in EffectPreview.ActiveLooks())
        {
            LookApply.Overrides(look, overrides);
            if (look.ModifierColor is { } previewModifier) previewColors[look.Kind] = previewModifier.Resolve(now);
        }
        _materialOverrides = overrides;

        var colors = new Dictionary<DebuffKind, Vector4>();
        foreach (var (kind, name) in _config.ColorOverrides)
        {
            if (ColorLexicon.TryToken(name, out Vector4 rgb))
                colors[kind] = rgb;
        }
        _configColors = colors;

        var modifierColors = new Dictionary<DebuffKind, Vector4>();
        foreach (var (kind, name) in _config.ModifierColorOverrides)
        {
            if (ColorLexicon.TryToken(name, out Vector4 rgb))
                modifierColors[kind] = rgb;
        }
        foreach (var kv in snapshot.TooltipModifierColors)
            modifierColors[kv.Key] = kv.Value;
        foreach (var kv in previewColors)
            modifierColors[kv.Key] = kv.Value;
        _modifierColors = modifierColors;
    }

    /// Colour priority: tooltip (live only), preview, config override; null = the effect's own palette.
    private Vector4? ResolveColorOverride(DebuffKind kind, bool live)
    {
        if (live && _snapshot.TooltipColors.TryGetValue(kind, out var tooltipColor))
            return tooltipColor;

        if (EffectPreview.GetForcedColor(kind) is { } forcedColor)
            return forcedColor;

        return _configColors.TryGetValue(kind, out var configColor) ? configColor : null;
    }

    private static float MoveTowards(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta) return target;
        return current + MathF.Sign(target - current) * maxDelta;
    }

    /// Backs /realdebuffs statuses: logs every active status and whether it maps to an effect.
    public void LogCurrentStatuses()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _log.Information("RealDebuffs: no local player right now (not logged in / zoning?).");
            return;
        }

        var lines = new List<string>();
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == 0) continue;
            string mapped;
            if (_catalog.TryGetEffect(status.StatusId, out var kind, out var strength, out var maxStacks))
            {
                mapped = strength < 0.999f ? $"{kind} ({strength:P0} intensity)" : kind.ToString();
                if (maxStacks > 1) mapped += $", {StatusCatalog.StacksOf(status.Param, maxStacks)} of {maxStacks} stacks (param {status.Param})";
            }
            else
                mapped = "unmapped";
            lines.Add($"  #{status.StatusId} \"{_catalog.GetName(status.StatusId)}\" -> {mapped}");
        }

        _log.Information(lines.Count == 0
            ? "RealDebuffs: no active statuses on the local player right now."
            : $"RealDebuffs: {lines.Count} active status(es):\n{string.Join("\n", lines)}");

        LogCustomStatuses();
    }

    /// Moodles/Loci half of /realdebuffs statuses: active custom statuses and their matches.
    private void LogCustomStatuses()
    {
        var sources = $"Moodles: {(_customStatuses.MoodlesAvailable ? "connected" : "not found")}, " +
                      $"Loci: {(_customStatuses.LociAvailable ? "connected" : "not found")}";

        var statuses = _customStatuses.Snapshot.Statuses;
        if (statuses.Count == 0)
        {
            _log.Information($"RealDebuffs: no custom statuses active ({sources}).");
            return;
        }

        var lines = new List<string>();
        foreach (var status in statuses)
        {
            var kinds = new List<string>();
            foreach (var rule in _config.CustomStatusRules)
            {
                var kind = rule.Kind.ToString();
                if (rule.Enabled && rule.GetKey() == status.Key && !kinds.Contains(kind))
                    kinds.Add(kind);
            }

            lines.Add($"  \"{status.Name}\" [{status.Sources}] -> {(kinds.Count == 0 ? "no rule" : string.Join(", ", kinds))}");

            if (!_config.ParseCustomStatusTooltips) continue;

            if (status.Description.Length == 0)
            {
                lines.Add("    (no tooltip text)");
                continue;
            }

            if (status.Language.Looks.Count == 0)
                lines.Add("    tooltip: nothing recognised");

            foreach (var look in status.Language.Looks)
                lines.Add($"    tooltip -> {LookText.Describe(look)}");
            foreach (var note in status.Language.Notes)
                lines.Add($"    note: {note}");
            foreach (var hint in status.Language.Hints)
                lines.Add($"    hint: {hint}");
        }

        _log.Information($"RealDebuffs: {lines.Count} custom status line(s) ({sources}):\n{string.Join("\n", lines)}");
    }
}
