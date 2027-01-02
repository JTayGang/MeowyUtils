using System.Diagnostics.CodeAnalysis;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using RealWeathers.Weathers;

namespace RealWeathers.Game;

/// Has the game let its own shooting stars fall more often. On a starry night the game launches one (we_star01f_y.avfx) whenever the hour is not the one it remembers, which is once in three minutes;
/// each time one should fall, the hour it remembers is made none, and it launches another. That number is all that is written. The game uses it for nothing else, sets it again in the same frame,
/// and makes, places and clears away the star itself: behind the clouds, and fixed in the sky.
internal sealed unsafe class GameStars(ISigScanner scanner, IPluginLog log)
{
    // in EnvManager's computing: is the hour the remembered one, may there be stars, launch; seen in the game of December 2026
    const string Signature = "39 1D ?? ?? ?? ?? 0F 84 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 83 78 38 00 0F 85 ?? ?? ?? ?? 80 BE ?? ?? ?? ?? 00 0F 85 ?? ?? ?? ?? 33 D2 E8";
    /// In EnvState: how bright the game's stars are. Without stars it launches none.
    const int Stars = 0x9C;
    const int None = -1;
    /// The game must have taken note of the hour again after so many seconds of frames.
    const float Patience = 5f;

    readonly StarFall _fall = new(Environment.TickCount);
    int* _hour;
    float _unheard;
    bool _asked;

    /// What is wrong, or null. It stays until the plugin is loaded again.
    public string? Fault { get; private set; }
    public string Status { get; private set; } = "not used yet";

    /// Whether stars can be made to fall. Looks for the number the first time it is asked.
    [SuppressMessage("Design", "CA1031", Justification = "Whatever goes wrong is told to the player as a fault.")]
    public bool Ready()
    {
        if (Fault != null) return false;
        if (_hour != null) return true;
        try
        {
            nint at = scanner.ScanText(Signature);
            int* hour = (int*)(at + 6 + *(int*)(at + 2));
            if (*hour is < None or > 23) throw new InvalidDataException($"the hour it remembers reads {*hour}");
            _hour = hour;
            return true;
        }
        catch (Exception ex) { Fail(ex.Message, ex); return false; }
    }

    void Fail(string what, Exception? ex = null) { Fault = Status = what; _hour = null; log.Error(ex, $"RealWeathers: shooting stars are broken: {what}"); }

    /// Call every frame. much: how many, 1 for a shower.
    public void Step(float much, float dt)
    {
        if (_hour == null) return;
        int now = *_hour;
        if (now is < None or > 23) { Fail($"the hour the game remembers reads {now}"); return; }
        if (_asked)
        {
            if (now != None) { _asked = false; _unheard = 0f; }
            else { if ((_unheard += dt) > Patience) Fail("the game does not look at the hour where it used to"); return; }
        }
        var env = EnvManager.Instance();
        bool starry = env != null && *(float*)((byte*)&env->EnvState + Stars) > 0f;
        Status = much <= 0.01f ? "none due" : starry ? "falling" : "none, for the game shows no stars now";
        if (!_fall.Step(starry ? much : 0f, dt)) return;
        *_hour = None; _asked = true;
    }
}
