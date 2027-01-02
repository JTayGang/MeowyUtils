using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;

namespace RealWeathers.Game;

/// Gives the game the sky, light and fog of a weather its zone does not have. Each frame the game copies the numbers of its weather into its state, or blends toward them, and then loads the
/// skies and clouds they name; here it is handed a copy of its numbers with ours among them. Nothing of the game's own is changed, so when this stops it is back by itself.
///
/// When anything is not as expected Fault says so, and whatever wanted a real sky shows nothing at all: a fault should be seen, not papered over.
internal sealed unsafe class GameSky(IGameInteropProvider interop, ISigScanner scanner, IDataManager data, IPluginLog log) : IDisposable
{
    delegate nint CopyDelegate(byte* to, byte* from);
    delegate nint BlendDelegate(byte* to, byte* from, float t);
    delegate void ComputeDelegate(byte* manager, float hour, float dt);

    // in EnvManager's computing: a call to Blend, a jump over, a call to Copy
    const string Signature = "48 8D 4B 58 48 8B D6 E8 ?? ?? ?? ?? EB 0C 48 8D 4B 58 48 8B D6 E8 ?? ?? ?? ??";
    // the start of that computing, which ends by telling the sky what to show
    const string Computing = "4C 8B DC 55 53 41 54 49 8D 6B A8 48 81 EC 40 01 00 00 45 0F 29 4B 88";
    const int StateSize = 0x2F8;
    /// In EnvManager: how long the change of weather takes that is under way, 0 without one, and how far it is.
    const int Takes = 0x14, Progress = 0x1C;
    /// So long a new sky may take to load.
    const long Loading = 6000;
    /// Without word from Draw for this long the game has its own sky back; without a call from the game for this long something is wrong.
    const long Patience = 1000, Silence = 5000;

    readonly Dictionary<(string File, int Weather), RealSky> _read = new();
    readonly float[] _goal = new float[RealSky.Floats], _last = new float[RealSky.Floats], _before = new float[RealSky.Floats];
    readonly byte* _copy = (byte*)NativeMemory.AllocZeroed(StateSize);
    Hook<CopyDelegate>? _onCopy;
    Hook<BlendDelegate>? _onBlend;
    Hook<ComputeDelegate>? _onCompute;
    volatile float _sunlight = 1f, _fade = 5f;
    (uint Sky, uint Cloud, uint Side) _asked;       // what the game was last handed
    bool _ours, _lent;                              // whether that was of ours; whether the time the game's own change takes is ours for now
    long _until; float _takes, _progress;
    volatile RealSky? _sky;
    volatile float _much;
    volatile bool _there;              // whether its pictures are up, and not only its numbers
    long _told, _heard, _since, _quietFrom;
    uint _theirSky;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> _paths = new();   // as the game wants them, never freed: it tells effects apart by where their path stands
    volatile RealEffect? _effect;
    volatile bool _fits; volatile float _rain, _snow, _dust;     // whether the zone's own effects have to fit what is shown, and how much of its rain, snow and dust does
    volatile float _level, _effectFade;
    long _effectUntil;

    // files that could not be used, and why: only what needs one goes without
    readonly Dictionary<(string File, int Weather), string> _bad = new();

    /// What is wrong with all of it, or null. It stays until the plugin is loaded again.
    public string? Fault { get; private set; }
    public string Status => Fault ?? (_onCopy == null ? "not used yet" : _sky is { } s && _much > 0f ? $"{_much * 100f:0}% of sky {s.Sky} over the game's {_theirSky}" : "ready");

    /// Null if these effects can be shown, or else why not.
    public string? CannotPlay(RealEffect want)
    {
        if (Cannot(null) is { } why) return why;
        foreach (string file in want.Files)
        {
            if (_paths.ContainsKey(file)) continue;
            if (_bad.TryGetValue((file, 0), out string? known)) return known;
            if (!data.FileExists(file)) return Bad((file, 0), "it is not among the game's files");
            _paths[file] = Marshal.StringToCoTaskMemUTF8(file);
        }
        return null;
    }

    /// Call every frame, after Show. night: how bright an effect of the night is. air: what is shown, so that the zone's own effects that contradict it go; null leaves them all.
    public void Play(RealEffect? want, float night, Atmosphere? air, float seconds)
    {
        if (Fault != null || _onCopy == null) { _effect = null; _fits = false; return; }
        if (want != _effect) { _effectFade = seconds; Volatile.Write(ref _effectUntil, Environment.TickCount64 + (long)(seconds * 1000f) + Loading); }
        _level = Math.Clamp(want is { Night: true } ? night : 1f, 0f, 1f); _effect = want; _fits = air != null;
        if (air is { } a) { _rain = a.GameRain; _snow = a.GameSnow; _dust = a.GameDust; }
        long now = Environment.TickCount64;
        if (want != null && now - _quietFrom > Silence && now - Volatile.Read(ref _heard) > Silence) Fail("the game does not ask for its weather's effects where it used to");
    }

    /// Ours among the two effects of a state, and none that clash. The game loads them, fades from one to the other and lets go of them.
    void Effects(byte* state, bool clashing)
    {
        if (Environment.TickCount64 - Volatile.Read(ref _told) > Patience) return;
        if (clashing && _fits)
            foreach (int at in stackalloc int[] { RealEffect.FarAt, RealEffect.NearAt })
                if (*(byte**)(state + at) is var path && path != null && RealEffect.Clashes(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(path), _rain, _snow, _dust)) *(byte**)(state + at) = null;
        var e = _effect;
        if (e == null) { if (Environment.TickCount64 < Volatile.Read(ref _effectUntil)) *(float*)(state + RealEffect.FadeAt) = _effectFade; return; }
        float level = _level;
        if (e.Far is { } far && level > 0f)
        {
            *(nint*)(state + RealEffect.FarAt) = _paths[far]; *(Vector3*)(state + RealEffect.FarColourAt) = e.FarColour * level; *(float*)(state + RealEffect.FarPaceAt) = 1f;
        }
        if (e.Near is { } near)
        {
            *(nint*)(state + RealEffect.NearAt) = _paths[near]; *(Vector3*)(state + RealEffect.NearColourAt) = e.NearColour * level; *(float*)(state + RealEffect.NearPaceAt) = 1f;
            *(state + RealEffect.KindAt) = e.Kind;
        }
        *(float*)(state + RealEffect.FadeAt) = _effectFade;
    }

    /// Null if this sky can be shown, or without one if the sun can be dimmed; or else why not. Reads and hooks what it takes the first time it is asked.
    [SuppressMessage("Design", "CA1031", Justification = "Whatever goes wrong is told to the player as a fault.")]
    public string? Cannot(Borrowed? want)
    {
        if (Fault != null) return Fault;
        if (want != null && !_read.ContainsKey(want.Source))
        {
            if (_bad.TryGetValue(want.Source, out string? known)) return known;
            try { _read[want.Source] = RealSky.Read(data.GetFile(want.File)?.Data ?? throw new InvalidDataException("it is not among the game's files"), want.Weather); }
            catch (Exception ex) { return Bad(want.Source, ex.Message, ex); }
        }
        if (_onCopy != null) return null;
        try
        {
            nint at = scanner.ScanText(Signature);
            _onCompute = interop.HookFromAddress<ComputeDelegate>(scanner.ScanText(Computing), Compute);
            _onBlend = interop.HookFromAddress<BlendDelegate>(at + 12 + *(int*)(at + 8), Blend);
            _onCopy = interop.HookFromAddress<CopyDelegate>(at + 26 + *(int*)(at + 22), Copy);
            _onCompute.Enable(); _onBlend.Enable(); _onCopy.Enable();
            Volatile.Write(ref _heard, Environment.TickCount64);
            return null;
        }
        catch (Exception ex) { Fail(ex.Message, ex); return Fault; }
    }

    string Bad((string File, int Weather) what, string why, Exception? ex = null)
    {
        why = $"{what.File} cannot be used: {why}"; _bad[what] = why; log.Error(ex, $"RealWeathers: {why}");
        return why;
    }

    void Fail(string what, Exception? ex = null) { Fault = what; _much = 0f; log.Error(ex, $"RealWeathers: real skies are broken: {what}"); }

    /// Call every frame. much: how far its numbers go, 0 to 1. there: whether its sky and clouds are to be up; the game melts one into the other over
    /// so many seconds. sunlight: how much of the sun is let through, over whatever sky.
    public void Show(Borrowed? want, float much, bool there, float sunlight, float seconds)
    {
        long now = Environment.TickCount64;
        if (Fault != null || _onCopy == null) return;
        // a while without Draw is no fault of the game's: start listening anew
        if (now - Volatile.Read(ref _told) > Patience) _quietFrom = now;
        Volatile.Write(ref _told, now);
        if (want != null && _read.TryGetValue(want.Source, out var sky) && sky != _sky)
        {
            if (_sky != null && _much > 0f) { _last.CopyTo(_before, 0); _since = now; } else _since = 0;
            _sky = sky;
        }
        _sunlight = Math.Clamp(sunlight, 0f, 1f); _fade = seconds;
        _there = there; _much = want == null ? 0f : Math.Clamp(much, 0f, 1f);
        if ((_much > 0f || _sunlight < 0.999f) && now - _quietFrom > Silence && now - Volatile.Read(ref _heard) > Silence) Fail("the game does not ask for its sky where it used to");
    }

    /// Everything as the game has it.
    public void Rest() { _effect = null; _fits = false; _much = 0f; _sunlight = 1f; _fade = 1f; Volatile.Write(ref _told, 0); }

    nint Copy(byte* to, byte* from) => _onCopy!.Original(to, Ours(to, from));
    nint Blend(byte* to, byte* from, float t)
    {
        nint result = _onBlend!.Original(to, Ours(to, from), t);
        // where two paths differ the game puts out both until its change is over
        var env = EnvManager.Instance();
        if (Fault == null && env != null && to == (byte*)&env->EnvState) Effects(to, false);
        return result;
    }

    [SuppressMessage("Design", "CA1031", Justification = "Nothing may be thrown into the game.")]
    byte* Ours(byte* to, byte* from)
    {
        var env = EnvManager.Instance();
        if (env == null || from == null || to != (byte*)&env->EnvState) return from;
        long now = Environment.TickCount64;
        Volatile.Write(ref _heard, now); _theirSky = *(uint*)(from + RealSky.SkyAt);
        float much = now - Volatile.Read(ref _told) > Patience ? 0f : _much, sunlight = now - Volatile.Read(ref _told) > Patience ? 1f : _sunlight;
        byte* state = from;
        try
        {
            bool ours = _sky != null && much > 0f;
            bool effects = _effect != null || _fits || now < Volatile.Read(ref _effectUntil);
            if (ours || effects || sunlight < 0.999f) { Buffer.MemoryCopy(from, _copy, StateSize, StateSize); state = _copy; }
            if (ours)
            {
                var sky = _sky!;
                sky.At(Math.Clamp(env->DayTimeSeconds, 0f, 86399f), _goal, out uint cloud, out uint side);
                float turn = _since == 0 ? 1f : Math.Clamp((now - _since) / (Math.Max(_fade, 0.001f) * 1000f), 0f, 1f);
                uint theirCloud = *(uint*)(from + RealSky.CloudAt), theirSide = *(uint*)(from + RealSky.SideCloudAt);
                int n = 0;
                foreach (var (line, at, count) in RealSky.Parts)
                {
                    var v = new Span<float>(_copy + at, count); var numbers = _last.AsSpan(n, count); n += count;
                    RealSky.Blend(line, _before.AsSpan(n - count, count), cloud, side, _goal.AsSpan(n - count, count), cloud, side, turn, numbers);
                    RealSky.Blend(line, v, theirCloud, theirSide, numbers, cloud, side, much, v);
                }
                if (_there) { *(uint*)(_copy + RealSky.SkyAt) = sky.Sky; *(uint*)(_copy + RealSky.CloudAt) = cloud; *(uint*)(_copy + RealSky.SideCloudAt) = side; }
            }
            if (sunlight < 0.999f)
            {
                // sun and moon; some of what they lose comes back from all sides
                float* light = (float*)(_copy + RealSky.Parts[0].At);
                for (int i = 0; i < 6; i++) light[i] *= sunlight;
                light[10] *= 1f + 0.35f * (1f - sunlight);
            }
            if (effects) Effects(_copy, true);
            Melt((byte*)env, state, ours && _there, now);
            return state;
        }
        catch (Exception ex) { Fail(ex.Message, ex); return from; }
    }

    /// The game melts one sky into another by itself, in the time its change of weather takes. Ours change while it knows of none, and then it would swap them at a blow: so for as long as ours takes to load
    /// it is lent a time, and has its own numbers back as soon as it has told the sky.
    void Melt(byte* manager, byte* state, bool ours, long now)
    {
        var asks = (*(uint*)(state + RealSky.SkyAt), *(uint*)(state + RealSky.CloudAt), *(uint*)(state + RealSky.SideCloudAt));
        if (asks != _asked && (ours || _ours)) _until = now + Loading;
        _asked = asks; _ours = ours;
        if (now >= _until || _fade <= 0f) return;
        _takes = *(float*)(manager + Takes); _progress = *(float*)(manager + Progress); _lent = true;
        *(float*)(manager + Takes) = _fade;
        if (_takes <= 0f) *(float*)(manager + Progress) = 1f;       // not as if its weather had just begun to change
    }

    void Compute(byte* manager, float hour, float dt)
    {
        _lent = false;
        _onCompute!.Original(manager, hour, dt);
        if (!_lent) return;
        _lent = false;
        *(float*)(manager + Takes) = _takes; *(float*)(manager + Progress) = _progress;
    }

    public void Dispose()
    {
        _onCopy?.Disable(); _onBlend?.Disable(); _onCompute?.Disable(); _onCopy?.Dispose(); _onBlend?.Dispose(); _onCompute?.Dispose();
        NativeMemory.Free(_copy);
    }
}
