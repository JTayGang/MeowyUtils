using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace FPSBooster;

/// Optional local-only suppression of the player's control while held, for the Tentacle Grab test: normal movement axes after the game's own input sampling, jumping, and turning with the right mouse button held. It never writes Position, velocity or collision, and additive or scripted movement is preserved. Facing is only ever written to put back what a right-mouse turn has just changed. Each part is hooked separately and fails open.
///
/// Jumping: the keybind does not go through ActionManager (that is only the hotbar button and macros). The game asks InputData whether the Jump input is pressed, held or down, so those questions are answered "no"; the general action is vetoed as well.
///
/// Turning: the right button is hidden from the walk and flight input functions for the length of their call, the game's own SetRotation is ignored for the local player while the button is held, and whatever still gets through is put back on the next framework tick. The render pose additionally keeps the drawn body facing where it was (see SuspensionOptions.HoldFacing), which holds however the game turns the character. The camera itself is left alone, so right-drag still orbits it.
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

    /// The right mouse button as the input code sees it, taken away for one call and put back.
    readonly ref struct HiddenRightButton
    {
        const int Right = 2; // MouseButtonHoldState.Right
        readonly InputManager* _manager;
        readonly UIInputData* _ui;
        readonly int _held;
        readonly MouseButtonFlags _raw, _filtered;

        public HiddenRightButton(bool hide)
        {
            _manager = hide ? InputManager.Instance() : null;
            _ui = hide ? UIInputData.Instance() : null;
            if (_manager != null)
            {
                _held = _manager->MouseButtonHoldStateRaw;
                _manager->MouseButtonHoldStateRaw = _held & ~Right;
            }
            if (_ui != null)
            {
                _raw = _ui->CursorInputs.MouseButtonHeldFlags;
                _filtered = _ui->UIFilteredCursorInputs.MouseButtonHeldFlags;
                _ui->CursorInputs.MouseButtonHeldFlags = _raw & ~MouseButtonFlags.RBUTTON;
                _ui->UIFilteredCursorInputs.MouseButtonHeldFlags = _filtered & ~MouseButtonFlags.RBUTTON;
            }
        }

        public void Dispose()
        {
            if (_manager != null) _manager->MouseButtonHoldStateRaw = _held;
            if (_ui != null)
            {
                _ui->CursorInputs.MouseButtonHeldFlags = _raw;
                _ui->UIFilteredCursorInputs.MouseButtonHeldFlags = _filtered;
            }
        }
    }

    readonly IGameInteropProvider _interop;
    readonly ISigScanner _sigScanner;
    readonly IPluginLog _log;

    Hook<RmiWalkDelegate>? _rmiWalkHook;
    Hook<RmiFlyDelegate>? _rmiFlyHook;
    Hook<ActionManager.Delegates.UseAction>? _useActionHook;
    Hook<InputData.Delegates.IsInputIdPressed>? _pressedHook;
    Hook<InputData.Delegates.IsInputIdDown>? _downHook;
    Hook<InputData.Delegates.IsInputIdHeld>? _heldHook;
    Hook<GameObject.Delegates.SetRotation>? _setRotationHook;
    nint _localPlayer;
    float _facing;
    bool _facingKnown;
    RmiWalkInputEnabledDelegate? _walkInputEnabled1;
    RmiWalkInputEnabledDelegate? _walkInputEnabled2;
    bool _initializationAttempted, _extrasAttempted;
    int _lockActive;
    long _suppressedWalkFrames;
    long _suppressedFlyFrames;
    long _vetoedJumps;
    long _blockedTurns;
    bool _disposed;

    /// Hide the Jump keybind and veto the Jump general action while locked.
    public bool BlockJump = true;
    /// Keep the character facing the same way while locked, however the right mouse button is used; the camera still orbits.
    public bool BlockMouseTurn = true;

    public bool IsLocked => Volatile.Read(ref _lockActive) != 0;
    public bool IsAvailable => _rmiWalkHook != null && _rmiFlyHook != null;
    public long SuppressedWalkFrames => Interlocked.Read(ref _suppressedWalkFrames);
    public long SuppressedFlyFrames => Interlocked.Read(ref _suppressedFlyFrames);
    public bool JumpBlockAvailable => _pressedHook != null || _useActionHook != null;
    public bool MouseTurnBlockAvailable => _setRotationHook != null || IsAvailable;
    public long VetoedJumps => Interlocked.Read(ref _vetoedJumps);
    public long BlockedTurns => Interlocked.Read(ref _blockedTurns);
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
            _facingKnown = false;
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
            + "; right-mouse turning " + (!BlockMouseTurn ? "allowed (option off)" : MouseTurnBlockAvailable ? "blocked" : "put back each tick")
            + ". Forced/server displacement is not blocked.";
        return movement || JumpBlockAvailable || MouseTurnBlockAvailable;
    }

    /// Call once per framework tick while locked. Remembers which way the character faces while the right button is up,
    /// and puts that back if a turn got through while it was down.
    public void KeepFacing(nint localPlayer)
    {
        _localPlayer = localPlayer;
        var player = (GameObject*)localPlayer;
        if (player == null || !IsLocked)
        {
            _facingKnown = false;
            return;
        }

        if (!_facingKnown || !BlockMouseTurn || !RightButtonHeld())
        {
            _facing = player->Rotation;
            _facingKnown = true;
            return;
        }

        if (MathF.Abs(MathF.IEEERemainder(player->Rotation - _facing, MathF.Tau)) < 0.001f)
            return;
        if (_setRotationHook != null) _setRotationHook.Original(player, _facing);
        else player->SetRotation(_facing);
        Interlocked.Increment(ref _blockedTurns);
    }

    static bool RightButtonHeld()
    {
        var input = InputManager.Instance();
        return input != null && (input->MouseButtonHoldStateRaw & 2) != 0;
    }

    /// The jump and turn hooks are separate from the movement ones, so a signature that stops resolving costs only that part.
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
            _pressedHook = _interop.HookFromAddress<InputData.Delegates.IsInputIdPressed>(InputData.Addresses.IsInputIdPressed.Value, PressedDetour);
            _downHook = _interop.HookFromAddress<InputData.Delegates.IsInputIdDown>(InputData.Addresses.IsInputIdDown.Value, DownDetour);
            _heldHook = _interop.HookFromAddress<InputData.Delegates.IsInputIdHeld>(InputData.Addresses.IsInputIdHeld.Value, HeldDetour);
            _pressedHook.Enable();
            _downHook.Enable();
            _heldHook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not hook the InputData queries; the Jump key will not be blocked.");
        }

        try
        {
            var hook = _interop.HookFromAddress<GameObject.Delegates.SetRotation>(GameObject.Addresses.SetRotation.Value, SetRotationDetour);
            hook.Enable();
            _setRotationHook = hook;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not hook GameObject.SetRotation; turns are still put back each tick.");
        }
    }

    bool HidesJump(InputId id) => BlockJump && id is InputId.JUMP or InputId.PAD_JUMPANDCANCELCAST && Volatile.Read(ref _lockActive) != 0;

    bool PressedDetour(InputData* self, InputId id)
    {
        bool result = _pressedHook!.Original(self, id);
        if (!result || !HidesJump(id)) return result;
        Interlocked.Increment(ref _vetoedJumps);
        return false;
    }

    bool DownDetour(InputData* self, InputId id) => _downHook!.Original(self, id) && !HidesJump(id);

    bool HeldDetour(InputData* self, InputId id) => _heldHook!.Original(self, id) && !HidesJump(id);

    void SetRotationDetour(GameObject* self, float value)
    {
        // Called for every object in the game: only the local player, only while the button is actually down.
        if ((nint)self == _localPlayer && BlockMouseTurn && Volatile.Read(ref _lockActive) != 0 && RightButtonHeld())
        {
            Interlocked.Increment(ref _blockedTurns);
            return;
        }

        _setRotationHook!.Original(self, value);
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
        using (new HiddenRightButton(BlockMouseTurn && Volatile.Read(ref _lockActive) != 0))
        {
            _rmiWalkHook!.Original(self, sumLeft, sumForward, sumTurnLeft,
                haveBackwardOrStrafe, unknownA6, additiveInput);
        }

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
        using (new HiddenRightButton(BlockMouseTurn && Volatile.Read(ref _lockActive) != 0))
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
        try { _pressedHook?.Disable(); } catch { }
        try { _downHook?.Disable(); } catch { }
        try { _heldHook?.Disable(); } catch { }
        try { _setRotationHook?.Disable(); } catch { }
        try { _rmiWalkHook?.Dispose(); } catch { }
        try { _rmiFlyHook?.Dispose(); } catch { }
        try { _useActionHook?.Dispose(); } catch { }
        try { _pressedHook?.Dispose(); } catch { }
        try { _downHook?.Dispose(); } catch { }
        try { _heldHook?.Dispose(); } catch { }
        try { _setRotationHook?.Dispose(); } catch { }
        _rmiWalkHook = null;
        _rmiFlyHook = null;
        _useActionHook = null;
        _pressedHook = null;
        _downHook = null;
        _heldHook = null;
        _setRotationHook = null;
        _facingKnown = false;
        _walkInputEnabled1 = null;
        _walkInputEnabled2 = null;
        Status = "Disposed; movement input is no longer intercepted.";
    }
}
