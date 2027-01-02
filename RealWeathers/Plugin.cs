using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace RealWeathers;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/realweathers";

    private readonly IDalamudPluginInterface _pi;
    private readonly ICommandManager _cmd;
    private readonly IPluginLog _log;
    private readonly Configuration _config;
    private readonly WeatherDirector _director;
    private readonly WindowSystem _windowSystem = new("RealWeathers");
    private readonly ConfigWindow _configWindow;
    private bool _drawFailed;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IObjectTable objectTable,
        IDataManager dataManager,
        ICondition condition,
        IGameGui gameGui,
        IGameConfig gameConfig,
        IGameInteropProvider interop,
        ISigScanner scanner,
        IPluginLog log)
    {
        _pi = pluginInterface;
        _cmd = commandManager;
        _log = log;

        _config = _pi.GetPluginConfig() as Configuration ?? new Configuration();
        _director = new WeatherDirector(_pi, clientState, condition, gameGui, objectTable, dataManager, gameConfig, interop, scanner, log, _config);
        _configWindow = new ConfigWindow(_config, _director, SaveConfig);
        _windowSystem.AddWindow(_configWindow);

        _cmd.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens Real Weathers settings. '/realweathers toggle' to switch it on or off, 'reroll' for another outcome, 'status' to log what is shown and its cost, 'capture' to save the current scene, chat and names included, for working on weathers.",
        });

        _pi.UiBuilder.Draw += OnDraw;
        _pi.UiBuilder.OpenConfigUi += OpenSettings;
        _pi.UiBuilder.OpenMainUi += OpenSettings;

        _log.Information($"RealWeathers loaded. {Roster.All.Length} variation(s) of {Roster.All.Select(v => v.Kind).Distinct().Count()} weathers.");
    }

    public void Dispose()
    {
        _pi.UiBuilder.Draw -= OnDraw;
        _pi.UiBuilder.OpenConfigUi -= OpenSettings;
        _pi.UiBuilder.OpenMainUi -= OpenSettings;
        _windowSystem.RemoveAllWindows();
        _cmd.RemoveHandler(CommandName);
        _director.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "toggle":
                _config.Enabled = !_config.Enabled;
                SaveConfig();
                break;
            case "reroll":
                _config.Salt = Random.Shared.Next(1, int.MaxValue);
                SaveConfig();
                break;
            case "status":
                _log.Information($"RealWeathers: {_director.Status}");
                break;
            case "capture":
                _director.Capture();
                break;
            default:
                _configWindow.IsOpen = !_configWindow.IsOpen;
                break;
        }
    }

    private void OpenSettings() => _configWindow.IsOpen = true;

    private void SaveConfig() => _pi.SavePluginConfig(_config);

    private void OnDraw()
    {
        try
        {
            _windowSystem.Draw();
            _director.Draw();
            _drawFailed = false;
        }
        catch (Exception ex)
        {
            // Once per failure streak, not once per frame.
            if (!_drawFailed)
                _log.Error(ex, "RealWeathers: unhandled exception in draw (repeats are suppressed until a draw succeeds).");
            _drawFailed = true;
        }
    }
}
