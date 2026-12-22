using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace FPSBooster;

/// Optional local-only suppression of the player's control while held, for the Tentacle Grab test: normal movement axes after the game's own input sampling, jumping, and turning with the right mouse button held. It never writes Position, velocity, collision or server state, and additive or scripted movement is preserved. Each part is hooked separately and fails open.
public sealed unsafe class TentacleMovementInputLock : IDisposable
{
    const uint JumpGeneralActionId = 2;
    const string RmiWalkCallSiteSignature = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
    const string RmiFlyCallSiteSignature = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";
    const string RmiWalkInputEnabled1Signature = "E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C";
    const string RmiWalkInputEnabled2Signature = "E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F";

    [StructLayout(LayoutKind.Explicit, Size = 0x18)]
    struct PlayerMoveControllerFlyInput
    {
        [FieldOffset(0x00)] public float Forward;
        [FieldOffset(0x04)] public float Left;
        [FieldOffset(0x08)] public float Up;
        [FieldOffset(0x0C)] public float Turn;
        [FieldOffset(0x10)] public float Unknown10;
        [FieldOffset(0x14)] public byte DirectionMode;
        [FieldOffset(0x15)] public byte HaveBackwardOrStrafe;
    }

    delegate bool RmiWalkInputEnabledDelegate(void* self);
    delegate void RmiWalkDelegate(
        void* self,
        float* sumLeft,
        float* sumForward,
        float* sumTurnLeft,
        byte* haveBackwardOrStrafe,
        byte* unknownA6,
        byte additiveInput);
    delegate void RmiFlyDelegate(void* self, PlayerMoveControllerFlyInput* result);

    readonly IGameInteropProvider _interop;
    readonly ISigScanner _sigScanner;
    readonly IPluginLog _log;

    Hook<RmiWalkDelegate>? _rmiWalkHook;
    Hook<RmiFlyDelegate>? _rmiFlyHook;
    Hook<ActionManager.Delegates.UseAction>? _useActionHook;
    Hook<InputManager.Delegates.GetInputStatus>? _inputStatusHook;
    RmiWalkInputEnabledDelegate? _walkInputEnabled1;
    RmiWalkInputEnabledDelegate? _walkInputEnabled2;
    bool _initializationAttempted, _extrasAttempted;
    int _lockActive;
    long _suppressedWalkFrames;
    long _suppressedFlyFrames;
    long _vetoedJumps;
    long _maskedMouseTurn;
    bool _disposed;

    /// Veto the Jump general action while locked.
    public bool BlockJump = true;
    /// Hide the right mouse button's camera input while locked, so holding it no longer turns the character with the camera; left-drag orbiting is untouched.
    public bool BlockMouseTurn = true;

    public bool IsLocked => Volatile.Read(ref _lockActive) != 0;
    public bool IsAvailable => _rmiWalkHook != null && _rmiFlyHook != null;
    public long SuppressedWalkFrames => Interlocked.Read(ref _suppressedWalkFrames);
    public long SuppressedFlyFrames => Interlocked.Read(ref _suppressedFlyFrames);
    public bool JumpBlockAvailable => _useActionHook != null;
    public bool MouseTurnBlockAvailable => _inputStatusHook != null;
    public long VetoedJumps => Interlocked.Read(ref _vetoedJumps);
    public long MaskedMouseTurnQueries => Interlocked.Read(ref _maskedMouseTurn);
    public string Status { get; private set; } = "Not initialized; hooks install only when movement is first stopped.";

    public TentacleMovementInputLock(IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log)
    {
        _interop = interop;
        _sigScanner = sigScanner;
        _log = log;
    }

    /// Enable or disable normal movement-input filtering. Safe to call each framework tick.
    public bool SetLocked(bool locked)
    {
        if (_disposed)
            return false;

        if (!locked)
        {
            Volatile.Write(ref _lockActive, 0);
            if (IsAvailable)
                Status = "Inactive; movement input passes through unchanged.";
            return true;
        }

        bool movement = EnsureHooks();
        EnsureExtraHooks();
        if (!movement && !JumpBlockAvailable && !MouseTurnBlockAvailable)
            return false;

        Volatile.Write(ref _lockActive, 1);
        Status = "Active; " + (movement ? "ground directional/turn axes are suppressed when ordinary-input gates pass and flight axes are suppressed" : "movement hooks unavailable")
            + "; jump " + (JumpBlockAvailable ? (BlockJump ? "blocked" : "allowed (option off)") : "hook unavailable")
            + "; right-mouse turning " + (MouseTurnBlockAvailable ? (BlockMouseTurn ? "blocked" : "allowed (option off)") : "hook unavailable")
            + ". Forced/server displacement is not blocked.";
        return movement || JumpBlockAvailable || MouseTurnBlockAvailable;
    }

    /// The jump and mouse-turn hooks are separate from the movement ones, so a signature that stops resolving costs only that part.
    void EnsureExtraHooks()
    {
        if (_extrasAttempted)
            return;

        _extrasAttempted = true;
        try
        {
            var hook = _interop.HookFromAddress<ActionManager.Delegates.UseAction>(ActionManager.Addresses.UseAction.Value, UseActionDetour);
            hook.Enable();
            _useActionHook = hook;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not hook ActionManager.UseAction; jumping will not be blocked.");
        }

        try
        {
            var hook = _interop.HookFromAddress<InputManager.Delegates.GetInputStatus>(InputManager.Addresses.GetInputStatus.Value, InputStatusDetour);
            hook.Enable();
            _inputStatusHook = hook;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not hook InputManager.GetInputStatus; right-mouse turning will not be blocked.");
        }
    }

    bool UseActionDetour(ActionManager* self, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted)
    {
        if (actionType == ActionType.GeneralAction && actionId == JumpGeneralActionId && BlockJump && Volatile.Read(ref _lockActive) != 0)
        {
            Interlocked.Increment(ref _vetoedJumps);
            return false;
        }

        return _useActionHook!.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
    }

    bool InputStatusDetour(InputManager* self, InputCode code)
    {
        bool result = _inputStatusHook!.Original(self, code);
        if (result && code == InputCode.CAMERA_MOUSE_CANCEL && BlockMouseTurn && Volatile.Read(ref _lockActive) != 0)
        {
            Interlocked.Increment(ref _maskedMouseTurn);
            return false;
        }

        return result;
    }

    bool EnsureHooks()
    {
        if (_initializationAttempted)
            return IsAvailable;

        _initializationAttempted = true;
        Hook<RmiWalkDelegate>? walkHook = null;
        Hook<RmiFlyDelegate>? flyHook = null;

        try
        {
            nint walkTarget = ResolveSignatureTarget(RmiWalkCallSiteSignature);
            nint flyTarget = ResolveSignatureTarget(RmiFlyCallSiteSignature);
            nint inputEnabled1Target = ResolveSignatureTarget(RmiWalkInputEnabled1Signature);
            nint inputEnabled2Target = ResolveSignatureTarget(RmiWalkInputEnabled2Signature);

            _walkInputEnabled1 = Marshal.GetDelegateForFunctionPointer<RmiWalkInputEnabledDelegate>(inputEnabled1Target);
            _walkInputEnabled2 = Marshal.GetDelegateForFunctionPointer<RmiWalkInputEnabledDelegate>(inputEnabled2Target);
            walkHook = _interop.HookFromAddress<RmiWalkDelegate>((void*)walkTarget, RmiWalkDetour);
            flyHook = _interop.HookFromAddress<RmiFlyDelegate>((void*)flyTarget, RmiFlyDetour);
            walkHook.Enable();
            flyHook.Enable();

            _rmiWalkHook = walkHook;
            _rmiFlyHook = flyHook;
            Status = "Hooks installed; inactive until enough limbs are gripped.";
            return true;
        }
        catch (Exception ex)
        {
            try { walkHook?.Disable(); walkHook?.Dispose(); } catch { }
            try { flyHook?.Disable(); flyHook?.Dispose(); } catch { }
            _walkInputEnabled1 = null;
            _walkInputEnabled2 = null;
            Status = "Movement lock unavailable; no movement hooks were left enabled: " + ex.GetBaseException().Message;
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not install the optional local movement-input hooks.");
            return false;
        }
    }

    /// Dalamud's ScanText resolves signatures beginning with E8/E9 to their relative call/jump target. Do not decode the rel32 displacement a second time.
    nint ResolveSignatureTarget(string signature)
    {
        nint target = _sigScanner.ScanText(signature);
        if (target == 0)
            throw new InvalidOperationException("Could not resolve movement signature: " + signature);
        return target;
    }

    void RmiWalkDetour(
        void* self,
        float* sumLeft,
        float* sumForward,
        float* sumTurnLeft,
        byte* haveBackwardOrStrafe,
        byte* unknownA6,
        byte additiveInput)
    {
        _rmiWalkHook!.Original(self, sumLeft, sumForward, sumTurnLeft,
            haveBackwardOrStrafe, unknownA6, additiveInput);

        if (additiveInput != 0 || sumLeft == null || sumForward == null || sumTurnLeft == null)
            return;
        if (Volatile.Read(ref _lockActive) == 0)
            return;

        try
        {
            // Match the game's normal-input gates used by the movement controller. If the game
            // has disabled ordinary input (scripted/forced movement, cutscene state, etc.), leave
            // the values alone rather than fighting that higher-priority movement path.
            if (_walkInputEnabled1 == null || _walkInputEnabled2 == null
                || !_walkInputEnabled1(self) || !_walkInputEnabled2(self))
                return;

            *sumLeft = 0f;
            *sumForward = 0f;
            *sumTurnLeft = 0f;
            if (haveBackwardOrStrafe != null)
                *haveBackwardOrStrafe = 0;
            Interlocked.Increment(ref _suppressedWalkFrames);
        }
        catch (Exception ex)
        {
            // Fail open: never suppress input if a game-side predicate unexpectedly faults.
            _log.Warning(ex, "FPSBooster: movement-input lock's ground-input check failed; passing input through.");
        }
    }

    void RmiFlyDetour(void* self, PlayerMoveControllerFlyInput* result)
    {
        _rmiFlyHook!.Original(self, result);
        if (Volatile.Read(ref _lockActive) == 0 || result == null)
            return;

        result->Forward = 0f;
        result->Left = 0f;
        result->Up = 0f;
        result->Turn = 0f;
        result->HaveBackwardOrStrafe = 0;
        Interlocked.Increment(ref _suppressedFlyFrames);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _lockActive, 0);
        try { _rmiWalkHook?.Disable(); } catch { }
        try { _rmiFlyHook?.Disable(); } catch { }
        try { _useActionHook?.Disable(); } catch { }
        try { _inputStatusHook?.Disable(); } catch { }
        try { _rmiWalkHook?.Dispose(); } catch { }
        try { _rmiFlyHook?.Dispose(); } catch { }
        try { _useActionHook?.Dispose(); } catch { }
        try { _inputStatusHook?.Dispose(); } catch { }
        _rmiWalkHook = null;
        _rmiFlyHook = null;
        _useActionHook = null;
        _inputStatusHook = null;
        _walkInputEnabled1 = null;
        _walkInputEnabled2 = null;
        Status = "Disposed; movement input is no longer intercepted.";
    }
}
