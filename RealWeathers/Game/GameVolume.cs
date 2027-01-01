using System.Runtime.InteropServices;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;

namespace RealWeathers.Game;

/// How loud the player has set the game to play ambient sound, 0 to 1: muted, turned down, or in the background. Read only, a few times a second.
internal sealed class GameVolume(IGameConfig config)
{
    long _next;
    public float Now { get; private set; }

    public float Read()
    {
        long now = Environment.TickCount64;
        if (now < _next) return Now;
        _next = now + 200;
        return Now = Ask();
    }

    float Ask()
    {
        // these two are on when the sound is muted
        if (On(SystemConfigOption.IsSndMaster) || On(SystemConfigOption.IsSndEnv)) return 0f;
        if (!InFront() && !(On(SystemConfigOption.IsSoundAlways) && On(SystemConfigOption.IsSoundEnvAlways))) return 0f;
        return Percent(SystemConfigOption.SoundMaster) * Percent(SystemConfigOption.SoundEnv);
    }

    bool On(SystemConfigOption option) => config.TryGet(option, out bool on) && on;
    float Percent(SystemConfigOption option) => config.TryGet(option, out uint v) ? Math.Clamp(v / 100f, 0f, 1f) : 1f;

    static bool InFront() { GetWindowThreadProcessId(GetForegroundWindow(), out uint process); return process == (uint)Environment.ProcessId; }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
