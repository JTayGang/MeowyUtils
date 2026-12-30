using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.Shell;

namespace RealDebuffs;

/// Optional (see Configuration.SilenceBlocksChat): swallows outgoing chat while silenced
public sealed unsafe class ChatBlocker : IDisposable
{
    private const string ProcessChatInputSignature = "E8 ?? ?? ?? ?? FE 87 ?? ?? ?? ?? C7 87";

    private delegate void ProcessChatInputDelegate(ShellCommandModule* self, Utf8String* message, UIModule* uiModule);

    private readonly IPluginLog _log;
    private readonly Hook<ProcessChatInputDelegate>? _hook;

    /// A silence holds only this long unless renewed: if drawing ever stops (an error, a hidden UI), chat must not stay locked.
    private const long LeaseMs = 1000;
    private long _silencedUntil;
    private int _blockedCount;

    public ChatBlocker(IGameInteropProvider hooks, IPluginLog log)
    {
        _log = log;
        try
        {
            _hook = hooks.HookFromSignature<ProcessChatInputDelegate>(ProcessChatInputSignature, Detour);
            _hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RealDebuffs: couldn't hook the chat-input function (game may have updated). " +
                              "The hard chat-block option will stay a no-op.");
            _hook = null;
        }
    }

    /// Set every frame by EffectManager from config + active statuses; lapses by itself when it stops being set.
    public void SetSilenced(bool silenced) => Volatile.Write(ref _silencedUntil, silenced ? Environment.TickCount64 + LeaseMs : 0);

    public int BlockedCount => Volatile.Read(ref _blockedCount);

    private void Detour(ShellCommandModule* self, Utf8String* message, UIModule* uiModule)
    {
        // Slash commands go through this same function, so they're blocked too.
        if (Environment.TickCount64 < Volatile.Read(ref _silencedUntil))
        {
            Interlocked.Increment(ref _blockedCount);
            return;
        }
        _hook!.Original(self, message, uiModule);
    }

    public void Dispose()
    {
        _hook?.Disable();
        _hook?.Dispose();
    }
}
