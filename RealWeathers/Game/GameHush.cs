using System.Diagnostics.CodeAnalysis;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;

namespace RealWeathers.Game;

/// Keeps the game's own sound of rain out of a dry weather. Each frame the game looks up what its weather sounds like by the weather's number; here it is given the number of a dry weather the same
/// zone has, and fades over by itself. The weather stays what it is, and nothing is written.
internal sealed unsafe class GameHush(IGameInteropProvider interop, ISigScanner scanner, IPluginLog log) : IDisposable
{
    delegate void SoundDelegate(byte* state, byte weather, float time);

    // the start of EnvSoundState's update; seen in the game of December 2026
    const string Signature = "48 89 5C 24 10 48 89 6C 24 18 56 57 41 56 48 83 EC 30 45 33 F6 0F 29 74 24 20 4C 89 71 40 0F 28 F2 48";
    const int SoundState = 0x468;
    /// Without word from Draw for this long the game sounds as it likes again.
    const long Patience = 1000;

    Hook<SoundDelegate>? _hook;
    volatile HashSet<byte> _wet = new();
    volatile int _instead = -1;
    long _told;

    /// What is wrong, or null.
    public string? Fault { get; private set; }

    /// Call every frame. wet: the weathers that sound of rain. instead: the weather to sound like in their place, 0 for silence; -1 leaves them be.
    public void Quiet(HashSet<byte> wet, int instead)
    {
        if (_hook == null && Fault == null && instead >= 0) Begin();
        _wet = wet; _instead = instead;
        Volatile.Write(ref _told, Environment.TickCount64);
    }

    [SuppressMessage("Design", "CA1031", Justification = "Whatever goes wrong is told to the player as a fault.")]
    void Begin()
    {
        try { _hook = interop.HookFromAddress<SoundDelegate>(scanner.ScanText(Signature), Sound); _hook.Enable(); }
        catch (Exception ex) { Fault = "The game's own rain can still be heard in dry weather: the place where it picks its sounds was not found."; log.Error(ex, "RealWeathers: " + Fault); }
    }

    void Sound(byte* state, byte weather, float time)
    {
        var env = EnvManager.Instance(); int instead = _instead;
        if (instead >= 0 && env != null && state == (byte*)env + SoundState && _wet.Contains(weather) && Environment.TickCount64 - Volatile.Read(ref _told) < Patience) weather = (byte)instead;
        _hook!.Original(state, weather, time);
    }

    public void Dispose() { _hook?.Disable(); _hook?.Dispose(); }
}
