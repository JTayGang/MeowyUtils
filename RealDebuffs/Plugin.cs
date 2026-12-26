using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Gpu;

namespace RealDebuffs;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/realdebuffs";

    private readonly IDalamudPluginInterface _pi;
    private readonly ICommandManager _cmd;
    private readonly IPluginLog _log;

    private readonly Configuration _config;
    private readonly ChatBlocker _chatBlocker;
    private readonly CustomStatusWatcher _customStatuses;
    private readonly GpuRenderer _gpu;
    private readonly FxRenderer _fx;
    private readonly EffectManager _effects;
    private readonly WindowSystem _windowSystem = new("RealDebuffs");
    private readonly ConfigWindow _configWindow;
    private bool _configWasOpen;
    private bool _drawFailed;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IFramework framework,
        IObjectTable objectTable,
        IDataManager dataManager,
        ICondition condition,
        IGameGui gameGui,
        IGameInteropProvider hooks,
        IPluginLog log)
    {
        _pi = pluginInterface;
        _cmd = commandManager;
        _log = log;

        _config = _pi.GetPluginConfig() as Configuration ?? new Configuration();

        // Generator overrides present at load are leftovers from a previous preview (see ClearGeneratorOverrides).
        ClearGeneratorOverrides();

        // One discovery pass builds the roster; cached so every consumer shares the same stateful effect instances.
        IReadOnlyList<ISceneEffect> effects = EffectDiscovery.Discover();

        foreach (var effect in effects)
            EffectRegistry.Register(effect);

        TooltipLanguage.Init(effects);

        if (TooltipKeywordRule.Migrate(_config, effects))
            SaveConfig();

        var catalog = new StatusCatalog(dataManager, effects, log);
        _chatBlocker = new ChatBlocker(hooks, log);
        _customStatuses = new CustomStatusWatcher(_pi, framework, objectTable, log, _config);
        _gpu = new GpuRenderer(_pi);
        _fx = new FxRenderer(_pi);
        _effects = new EffectManager(effects, clientState, objectTable, condition, gameGui, catalog, _config, _chatBlocker, _customStatuses, log, _gpu, _fx);

        _configWindow = new ConfigWindow(_config, OnConfigEdited, _customStatuses, effects);
        _windowSystem.AddWindow(_configWindow);

        _cmd.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens Real Debuffs settings. '/realdebuffs toggle' to enable/disable everything, '/realdebuffs statuses' to log your current statuses (including custom Moodles/Loci ones) for troubleshooting.",
        });

        // The audit builds the material registry, so it runs before a draw callback can reach it first.
        foreach (var problem in RegistryAudit.Run(effects))
            _log.Warning($"RealDebuffs: {problem}");

        _pi.UiBuilder.Draw += OnDraw;
        _pi.UiBuilder.OpenConfigUi += OnOpenConfig;

        _log.Information($"RealDebuffs loaded. {effects.Count} effect(s) discovered.");
    }

    public void Dispose()
    {
        _pi.UiBuilder.Draw -= OnDraw;
        _pi.UiBuilder.OpenConfigUi -= OnOpenConfig;
        _windowSystem.RemoveAllWindows();
        _cmd.RemoveHandler(CommandName);
        _customStatuses.Dispose();
        _chatBlocker.Dispose();
        _gpu.Dispose();
        _fx.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "toggle":
                _config.Enabled = !_config.Enabled;
                SaveConfig();
                break;
            case "statuses":
                _effects.LogCurrentStatuses();
                break;
            case "gpu":
                _log.Information($"RealDebuffs GPU: {_effects.GpuStatus}");
                break;
            case "gpu sweep":  // holds each render scale in turn (about 6 s with something on screen); '/realdebuffs gpu' then reports the fit
                _effects.StartGpuSweep();
                _log.Information("RealDebuffs GPU: sweep started. Keep the effects on screen, then run '/realdebuffs gpu' after about 10 seconds.");
                break;
            case "probe":  // first call starts recording frame costs, the second stops and logs them
                if (FrameProbe.Armed)
                {
                    FrameProbe.Disarm();
                    foreach (var line in FrameProbe.Report()) _log.Information($"RealDebuffs: {line}");
                }
                else
                {
                    FrameProbe.Arm();
                    _log.Information("RealDebuffs: frame probe armed (last 600 frames). Run '/realdebuffs probe' again to stop and log the report.");
                }
                break;
            default:
                _configWindow.IsOpen = !_configWindow.IsOpen;
                break;
        }
    }

    private void OnOpenConfig() => _configWindow.IsOpen = true;

    private void SaveConfig() => _pi.SavePluginConfig(_config);

    /// Settings-window save callback: persist, then re-read statuses and settings next frame.
    private void OnConfigEdited()
    {
        SaveConfig();
        _customStatuses.RequestRefresh();
        _effects.Invalidate();
    }

    /// Wipes live-preview generator overrides (they'd silently re-skin a vanilla debuff) on window close and at load.
    private bool ClearGeneratorOverrides()
    {
        if (_config.MaterialOverrides.Count == 0 && _config.ColorOverrides.Count == 0 && _config.ModifierColorOverrides.Count == 0)
            return false;

        _config.MaterialOverrides.Clear();
        _config.ColorOverrides.Clear();
        _config.ModifierColorOverrides.Clear();
        SaveConfig();
        return true;
    }

    private void OnDraw()
    {
        try
        {
            _windowSystem.Draw();

            // On the settings window's open -> closed edge
            bool isOpen = _configWindow.IsOpen;
            if (_configWasOpen && !isOpen && ClearGeneratorOverrides())
                _effects.Invalidate();
            _configWasOpen = isOpen;

            _effects.Draw();
            _drawFailed = false;
        }
        catch (Exception ex)
        {
            // Once per failure streak, not once per frame.
            if (!_drawFailed)
                _log.Error(ex, "RealDebuffs: unhandled exception in draw (repeats are suppressed until a draw succeeds).");
            _drawFailed = true;
        }
    }
}