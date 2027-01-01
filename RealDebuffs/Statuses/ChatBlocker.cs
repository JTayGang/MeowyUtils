using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.Shell;
using Lumina.Excel.Sheets;

namespace RealDebuffs;

/// Hardcore Silence and Sleep: swallows outgoing chat while silenced, and turns it into snoring while asleep (SleepTalk).
public sealed unsafe class ChatBlocker : IDisposable
{
    private const string ProcessChatInputSignature = "E8 ?? ?? ?? ?? FE 87 ?? ?? ?? ?? C7 87";

    private delegate void ProcessChatInputDelegate(ShellCommandModule* self, Utf8String* message, UIModule* uiModule);

    private readonly IPluginLog _log;
    private readonly Hook<ProcessChatInputDelegate>? _hook;

    /// A silence holds only this long unless renewed: if drawing ever stops (an error, a hidden UI), chat must not stay locked.
    private const long LeaseMs = 1000;
    private long _silencedUntil, _asleepUntil;
    private int _blockedCount;

    private readonly HashSet<string> _spoken = [.. SleepTalk.Spoken], _whispered = [.. SleepTalk.Whispered];
    private string? _lastBreath;

    public ChatBlocker(IGameInteropProvider hooks, IDataManager data, IPluginLog log)
    {
        _log = log;
        try { LearnCommands(data); }
        catch (Exception ex) { _log.Warning(ex, "RealDebuffs: couldn't read the chat commands' names; Sleep knows only the English ones."); }
        try
        {
            _hook = hooks.HookFromSignature<ProcessChatInputDelegate>(ProcessChatInputSignature, Detour);
            _hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RealDebuffs: couldn't hook the chat-input function (game may have updated). " +
                              "The hardcore chat options of Silence and Sleep will do nothing.");
            _hook = null;
        }
    }

    /// Set every frame by EffectManager from config + active statuses; lapses by itself when it stops being set.
    public void SetSilenced(bool silenced) => Volatile.Write(ref _silencedUntil, silenced ? Environment.TickCount64 + LeaseMs : 0);

    /// The same for sleep.
    public void SetAsleep(bool asleep) => Volatile.Write(ref _asleepUntil, asleep ? Environment.TickCount64 + LeaseMs : 0);

    /// The names this client's language has for the chat commands. Not every language's: the same few letters can be another command elsewhere.
    private void LearnCommands(IDataManager data)
    {
        static IEnumerable<string> Names(TextCommand c) =>
            new[] { c.Command.ExtractText(), c.ShortCommand.ExtractText(), c.Alias.ExtractText(), c.ShortAlias.ExtractText() }.Where(n => n.Length > 1 && n[0] == '/').Select(n => n.ToLowerInvariant());

        Dictionary<uint, HashSet<string>> rows = new();
        foreach (var c in data.GetExcelSheet<TextCommand>(ClientLanguage.English))
            if (Names(c).FirstOrDefault() is { } name && (_whispered.Contains(name) ? _whispered : _spoken.Contains(name) ? _spoken : null) is { } set) rows[c.RowId] = set;
        foreach (var c in data.GetExcelSheet<TextCommand>(data.Language))
            if (rows.TryGetValue(c.RowId, out var set)) set.UnionWith(Names(c));
    }

    /// What a sleeper says instead, or null if nothing is being said. To be freed by the caller.
    private Utf8String* Snore(Utf8String* message)
    {
        try
        {
            if (message == null) return null;
            var typed = message->AsSpan();
            int at = SleepTalk.WordsAt(typed, _spoken, _whispered);
            if (at < 0) return null;
            _lastBreath = SleepTalk.Breath(Random.Shared, _lastBreath);
            return Utf8String.FromSequence([.. typed[..at], .. System.Text.Encoding.UTF8.GetBytes(_lastBreath), 0]);
        }
        catch (Exception ex) { _log.Error(ex, "RealDebuffs: couldn't change a chat message; it was sent as typed."); return null; }
    }

    public int BlockedCount => Volatile.Read(ref _blockedCount);

    private void Detour(ShellCommandModule* self, Utf8String* message, UIModule* uiModule)
    {
        // Slash commands go through this same function, so they're blocked too.
        if (Environment.TickCount64 < Volatile.Read(ref _silencedUntil))
        {
            Interlocked.Increment(ref _blockedCount);
            return;
        }
        if (Environment.TickCount64 < Volatile.Read(ref _asleepUntil) && Snore(message) is var snore && snore != null)
        {
            try { _hook!.Original(self, snore, uiModule); }
            finally { snore->Dtor(true); }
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
