using System.Diagnostics.CodeAnalysis;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;

namespace RealWeathers.Game;

/// Turns down the game's own falling rain, splashes and snow where they contradict the weather shown. It writes three numbers of the game's picture,
/// on this PC alone: nothing is sent, and the weather itself stays what it is.
///
/// Each frame the game works out its weather (Compute) and then draws from the result. The numbers are turned down right after Compute, and the game's own put back right before the next one,
/// which blends on from what it finds there. Splashes and wet clothes read them later in the frame, so putting them back any sooner would leave those.
internal sealed unsafe class GameWeather(IGameInteropProvider interop, ISigScanner scanner, IPluginLog log) : IDisposable
{
    delegate void ComputeDelegate(EnvManager* env, float time, float dt);

    // the call to Compute in EnvManager's update; seen in the game of December 2026
    const string Signature = "E8 ?? ?? ?? ?? F3 0F 10 4B 10 0F 28 D6 48 8B CB E8 ?? ?? ?? ?? 0F 28 74 24 20 C6 43 30 00";
    // in EnvState, as Ktisis and Brio have them. What they call dust is snow as well as leaves and sand: which, its texture says
    const int Splash = 0x170, Rain = 0x174, Drift = 0x1A8, DriftTexture = 0x1D4, Snow = 1;
    /// Without word from Draw for this long the game has its own weather back, as when its interface is hidden.
    const long Patience = 1000;

    static readonly int[] Places = [Splash, Rain, Drift];
    readonly float[] _theirs = new float[3], _ours = new float[3];
    Hook<ComputeDelegate>? _hook;
    bool _changed;
    volatile float _rain = 1f, _splash = 1f, _snow = 1f, _dust = 1f;
    long _told;

    /// What is wrong, or null.
    public string? Fault { get; private set; }
    public string Status => Fault ?? (_hook == null ? "left alone" : "turned down where it does not fit");

    /// How much of each to leave, 0 to 1. Call every frame; the game is not touched before the first call.
    public void Leave(float rain, float splash, float snow, float dust)
    {
        if (_hook == null && Fault == null) Begin();
        _rain = rain; _splash = splash; _snow = snow; _dust = dust;
        Volatile.Write(ref _told, Environment.TickCount64);
    }

    /// Everything as the game has it.
    public void LeaveAll() => Volatile.Write(ref _told, 0);

    [SuppressMessage("Design", "CA1031", Justification = "Whatever goes wrong is told to the player as a fault.")]
    void Begin()
    {
        try
        {
            _hook = interop.HookFromAddress<ComputeDelegate>(scanner.ScanText(Signature), Compute);
            _hook.Enable();
        }
        catch (Exception ex) { Fault = "The game's own rain and snow cannot be hidden where they don't fit: the place where it works out its weather was not reached."; log.Error(ex, "RealWeathers: " + Fault); }
    }

    void Compute(EnvManager* env, float time, float dt)
    {
        bool mine = env != null && env == EnvManager.Instance();
        byte* state = mine ? (byte*)&env->EnvState : null;
        if (mine) PutBack(state);
        _hook!.Original(env, time, dt);
        if (!mine || Environment.TickCount64 - Volatile.Read(ref _told) > Patience) return;

        float drift = *(uint*)(state + DriftTexture) == Snow ? _snow : _dust;
        for (int i = 0; i < 3; i++)
        {
            float* at = (float*)(state + Places[i]);
            _theirs[i] = *at;
            // none of these is ever outside 0 to 1 by much: if one is, it is not what it is taken for
            if (float.IsFinite(*at) && *at is > 0f and < 16f) *at *= i == 0 ? _splash : i == 1 ? _rain : drift;
            _ours[i] = *at;
        }
        _changed = true;
    }

    /// The game's own numbers again. What someone else has written since is theirs.
    void PutBack(byte* state)
    {
        if (!_changed) return;
        _changed = false;
        for (int i = 0; i < 3; i++) { float* at = (float*)(state + Places[i]); if (*at == _ours[i]) *at = _theirs[i]; }
    }

    public void Dispose()
    {
        _hook?.Disable(); _hook?.Dispose();
        if (_hook != null && EnvManager.Instance() is var env && env != null) PutBack((byte*)&env->EnvState);
    }
}
