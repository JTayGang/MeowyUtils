using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using RealWeathers.Game;
using RealWeathers.Gpu;
using RealWeathers.Sound;

namespace RealWeathers;

/// Watches the game's weather, asks Forecast what it turns into, and has it drawn. One Draw a frame.
internal sealed class WeatherDirector : IDisposable
{
    /// Squares of the map of roofs and water asked about in a frame, at four collision rays each.
    const int Rays = 40;

    readonly IClientState _client;
    readonly ICondition _condition;
    readonly IGameGui _gui;
    readonly IPluginLog _log;
    readonly Configuration _config;
    readonly WeatherCatalog _catalog;
    readonly WorldReader _reader;
    readonly GameFrame _frame;
    readonly WeatherRenderer _renderer;
    readonly SceneCapture _capture;
    readonly Conductor _sky = new();
    readonly GameVolume _volume;
    readonly Synth _synth = new();
    readonly Speaker _speaker;
    readonly GameWeather _theirs;
    readonly GameSky _skies;
    readonly GameHush _hush;
    readonly GameStars _stars;
    Borrowed? _borrowed;                // the real sky of what is shown, or of what is just going
    float _fade;                        // how long one sky takes to melt into the next
    readonly Stopwatch _clock = Stopwatch.StartNew();

    float _last, _ease = 1f;
    uint _territory;
    bool _arrived = true, _captureNext, _errorLogged;
    string? _shown;                     // the variation the sky is turning into, null for the game's own weather
    bool _real;                         // with a real sky
    RealEffect? _effect;                // the game's own effect that goes with what is shown
    int _seed;                          // of this one visit of it: see Atmosphere.Once
    long _previewUntil;
    int _previewSeed;
    readonly Func<Variant, float> _chanceOf;    // kept, not made anew each frame
    float _looked;

    public WeatherDirector(IDalamudPluginInterface pi, IClientState client, ICondition condition, IGameGui gui, IObjectTable objects, IDataManager data, IGameConfig gameConfig, IGameInteropProvider interop, ISigScanner scanner, IPluginLog log, Configuration config)
    {
        _client = client; _condition = condition; _gui = gui; _log = log; _config = config; _chanceOf = config.ChanceOf;
        _catalog = new(data, log); _reader = new(objects); _frame = new(pi); _capture = new(pi, _frame); _volume = new(gameConfig);
        _renderer = new(_frame, Path.Combine(pi.GetPluginConfigDirectory(), "shaders"));
        _speaker = new(_synth);
        _theirs = new(interop, scanner, log);
        _skies = new(interop, scanner, data, log);
        _stars = new(scanner, log);
        _hush = new(interop, scanner, log);
    }

    // ---- for the settings window ----

    public string GameWeather { get; private set; } = "";
    public WeatherKind Kind { get; private set; }
    public Biome Biome { get; private set; }
    public Variant? Current => _shown == null ? null : Roster.Find(_shown);
    public Variant? Preview { get; private set; }
    /// Why nothing is shown, or null.
    public string? Quiet { get; private set; }
    public string? Error => _renderer.Error;
    /// Why the variation that is due is not shown although it should be, or null.
    public string? Fault { get; private set; }
    /// What else does not work, beside what is shown or due: the game's own weather that cannot be kept out of sight or hearing, shooting stars missing from a sky that has more to it.
    public IEnumerable<string> LeftOver => new[] { _theirs.Fault, _hush.Fault, _stars.Fault is { } stars && Current is { Air.Meteors: > 0f } ? $"There are no shooting stars, because the game's cannot be reached: {stars}" : null }.OfType<string>();

    /// Shows one variation whatever the weather, for a minute and a half; null ends it.
    public void Show(Variant? v) { Preview = v; _previewSeed = Random.Shared.Next(1, int.MaxValue); _previewUntil = Environment.TickCount64 + 90_000; }
    public void Capture() => _captureNext = true;

    public string Status => $"{_catalog.NameOf(WorldReader.WeatherId())} -> {Current?.Name ?? "unchanged"}{(Preview != null ? " (preview)" : "")}; climate {Biome}; {(Quiet == null ? "showing" : Quiet)}; "
        + $"renderer {_renderer.Error ?? _renderer.Status}, GPU {_renderer.GpuMs:0.00} ms; roofs {(_sky.Shelter.Complete ? "mapped" : "being mapped")}; sound {(_config.Sound ? _speaker.Status : "off")}, the game's volume {_volume.Now * 100f:0}%; the game's own rain and snow {_theirs.Status}; {_reader.Body}; shooting stars {_stars.Status}; real skies {_skies.Status}{(Fault == null ? "" : $"; FAULT: {Fault}")}";

    // ---- the frame ----

    public void Draw()
    {
        float now = (float)_clock.Elapsed.TotalSeconds, dt = Math.Clamp(now - _last, 0f, 0.25f);
        _last = now;
        if (Preview != null && Environment.TickCount64 > _previewUntil) Preview = null;

        if (_client.TerritoryType != _territory) { _territory = _client.TerritoryType; _arrived = true; _sky.Shelter.Clear(); }
        var zone = _catalog.ZoneOf(_territory);
        Quiet = WhyQuiet(zone);
        if (_condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51]) _arrived = true;
        if (Quiet != null) { _theirs.LeaveAll(); _skies.Rest(); }
        if (Quiet != null && !_captureNext) return;

        // snow and puddles are what other players have to be kept out of
        var world = _reader.Sample(_sky.Now.Cover > 0.01f || _sky.Now.Wet > 0.01f);
        if (world == null) return;
        if (_captureNext)
        {
            _captureNext = false;
            try { _log.Information($"RealWeathers: capturing to {_capture.Take(world, m => _log.Information("RealWeathers: " + m))}"); }
            catch (Exception ex) { _log.Error(ex, "RealWeathers: capture failed."); }
            if (Quiet != null) return;
        }

        // until it can draw, nothing of the game's is touched either
        if (!_renderer.Warm()) return;
        var size = ImGui.GetIO().DisplaySize;
        if (_renderer.Fault is { } broken)
        {
            if (!_errorLogged) { _errorLogged = true; _log.Error($"RealWeathers: the weather cannot be drawn: {broken}"); }
            if ((_looked += dt) > 1f) { _looked = 0f; _renderer.Look((int)size.X, (int)size.Y); }
        }
        else _errorLogged = false;

        Decide(zone);
        _ease += ((_config.EaseInCombat && _condition[ConditionFlag.InCombat] ? 0.5f : 1f) - _ease) * Math.Min(1f, dt * 0.8f);
        _sky.DimsSun = _skies.Fault == null;
        _sky.Step(world, dt, _config.Strength * _ease, _config.LensDrops);
        float real = _sky.Now.Real;
        _skies.Show(real > 0f ? _borrowed : null, real * _config.Strength, _real, _sky.Sunlight, _fade);
        _skies.Play(_effect, _sky.Lights, _shown != null ? _sky.Now : null, _fade);
        _stars.Step(_sky.Stars, dt);
        // by the player's strength, but not by combat: rain should not come back into a dry storm for a fight
        var air = _sky.Now; float Left(float v) => 1f + (v - 1f) * _config.Strength;
        _theirs.Leave(Left(air.GameRain), Left(air.GameSplash), Left(air.GameSnow), Left(air.GameDust));
        _hush.Quiet(_catalog.Wet, _shown != null && air.GameSplash < 0.15f ? air.Cloud > 0.5f || _real ? zone.Dull : zone.Fair : -1);
        Listen();
        if (!_sky.Visible) return;
        _sky.Shelter.Update(world.Eye, WorldReader.Under, Rays, WorldReader.Over);

        if (_renderer.Render((int)size.X, (int)size.Y, _sky))
        {
            // under every Dalamud window, and under what other plugins draw behind theirs
            nint picture = _renderer.Picture;
            Underlay.Lay(ImGui.GetBackgroundDrawList(), Unsafe.As<nint, ImTextureID>(ref picture), size);
        }
    }

    /// The same wind, rain and strikes, to be heard. Nothing is sent while nothing is shown, and then the speaker falls silent by itself.
    void Listen()
    {
        float volume = _config.Sound ? _config.Volume * _volume.Read() : 0f;
        if (volume > 0f && _sky.Storm.Struck is { } strike) _synth.Hear(strike);
        _speaker.Feed(_sky.Sound, new Mix(_config.RainSound, _config.WindSound, _config.ThunderSound, _config.LifeSound), volume);
    }

    /// Which variation this stretch of weather gets, and the turn toward it when that changes.
    void Decide(WeatherCatalog.Zone zone)
    {
        uint id = WorldReader.WeatherId();
        GameWeather = _catalog.NameOf(id); Kind = _catalog.KindOf(id); Biome = zone.Biome;
        long period = Forecast.PeriodAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var want = Preview ?? (Kind == WeatherKind.None ? null : Forecast.Roll(Kind, zone.Biome, period, _config.Salt, _chanceOf));
        // another stretch, another zone: the same weather comes a little different
        int seed = Preview != null ? _previewSeed : (int)((period * 2654435761L + _territory * 40503L) & 0x7FFFFFFF);
        var borrow = want != null ? Borrowed.For(want.Id) : null;
        bool broke = Fault != null; Fault = null;
        // without our weather the game keeps its own, sky, rain and sound
        if (want != null && _renderer.Fault is { } blind) { Fault = $"{want.Name} is not shown, because the weather cannot be drawn: {blind}"; want = null; borrow = null; }
        // cloud that is painted before the sun has to dim it, or the sea glitters under a grey sky
        if (borrow == null && want is { Air.Cloud: > 0.05f } && _skies.Cannot(null) is { } sun) { Fault = $"{want.Name} is not shown, because the sun cannot be dimmed for it: {sun}"; want = null; }
        if (borrow != null && _skies.Cannot(borrow) is { } sky) { Fault = $"{want!.Name} is not shown, because its real sky is broken: {sky}"; want = null; borrow = null; }
        var effect = want != null ? RealEffect.For(want.Id) : null;
        if (effect != null && _skies.CannotPlay(effect) is { } play) { Fault = $"{want!.Name} is not shown, because its real effect is broken: {play}"; want = null; borrow = null; effect = null; }
        else if (want != null) _skies.Cannot(null);
        if (want is { Air.Meteors: > 0f } && !_stars.Ready() && want.Air.Meteors >= 0.5f) { Fault = $"{want.Name} is not shown, because the game's shooting stars cannot be reached: {_stars.Fault}"; want = null; }
        if (want == null) effect = null;
        bool same = effect == _effect; _effect = effect;
        if (want?.Id == _shown && same && seed == _seed && !_arrived && (want == null || borrow != null == _real)) return;
        _shown = want?.Id; _seed = seed; _real = borrow != null;
        bool skies = borrow != null || _sky.Now.Real > 0f;
        if (borrow != null) _borrowed = borrow;
        // at once after a loading screen; quickly for someone trying one out
        var air = want == null ? Atmosphere.Calm : Atmosphere.Once(want.Air, seed);
        float seconds = _arrived ? 0f : Fault != null && !broke ? 1f : Preview == null ? Conductor.TurnSeconds : skies ? 5f : 3f;
        _fade = seconds;
        if (effect != null) air = effect.Under(air);
        _sky.Turn(borrow?.Under(air) ?? air, seed, seconds);
        _arrived = false;
    }

    string? WhyQuiet(WeatherCatalog.Zone zone)
    {
        if (!_config.Enabled) return "switched off";
        if (!_client.IsLoggedIn) return "not logged in";
        if (_gui.GameUiHidden) return "interface hidden";
        if (_client.IsGPosing) return "group pose";
        if (_condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51]) return "between areas";
        if (_condition[ConditionFlag.Diving]) return "under water";
        if (_config.HideDuringCutscenes && (_condition[ConditionFlag.WatchingCutscene] || _condition[ConditionFlag.WatchingCutscene78] || _condition[ConditionFlag.OccupiedInCutSceneEvent])) return "cutscene";
        if (zone.Room) return "indoors";
        if (!zone.Outdoor && !(_config.ShowInDuties && _condition[ConditionFlag.BoundByDuty])) return _condition[ConditionFlag.BoundByDuty] ? "in a duty" : "indoors";
        return null;
    }

    public void Dispose() { _hush.Dispose(); _skies.Dispose(); _theirs.Dispose(); _speaker.Dispose(); _renderer.Dispose(); _frame.Dispose(); }
}
