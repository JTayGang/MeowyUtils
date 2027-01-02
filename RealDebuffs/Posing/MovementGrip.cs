using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using InputManager = FFXIVClientStructs.FFXIV.Client.Game.Control.InputManager;
using Control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace RealDebuffs.Posing;

/// Makes a hold felt in the controls, on this PC only: one that weighs on the character lets them only walk, not run or jump, one that has them
/// fast lets them neither move nor turn. It works on the player's own input, after the game has read it. Position, speed and collision are never written, and knockbacks,
/// duty mechanics and other scripted movement go through. While a status of the game's own holds or moves them, the host asks for nothing (GameHold). Facing is only ever written to put back what a right-mouse turn has just changed.
///
/// Made fast to a place, they go where they like within its reach: at the end of it only the part of a step that leads farther out is taken away,
/// so they slide round the circle and can always come back in.
///
/// Set says each frame what is wanted; without hearing from it for a moment (the game's UI is hidden, drawing stopped) everything is let go.
/// Every part is hooked by itself, the first time it is needed, and lets input through if anything about it fails.
///
/// Jumping: the keybind does not go through ActionManager (that is only the hotbar button and macros). The game asks InputData whether the Jump input is
/// pressed, held or down, so those questions are answered "no"; the general action is vetoed as well.
///
/// Turning: the right button is hidden from the walk and flight input functions for the length of their call, the game's own SetRotation is ignored for
/// the local player while the button is held, and whatever still gets through is put back on the next tick. The camera is left alone and still orbits.
/// Two things may turn them all the same, for this holds in a fight too: an action, which faces its target, and the game while it has taken ordinary input away.
/// From FPSBooster's TentacleMovementInputLock.
internal sealed unsafe class MovementGrip : IDisposable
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
    int _lockActive, _grounded;     // held where they are; kept from jumping
    bool _disposed;
    string _failed = "";

    const double Silence = 0.3;
    readonly IObjectTable _objects;
    readonly IFramework _framework;
    readonly IGameConfig _gameConfig;
    Vector3 _tether, _at;           // the place, and where the character is
    float _reach, _turned;          // 0: not tethered; which way the character faces
    bool _tethered, _legacy;
    int _lost, _astray;             // how their directions are mixed up (Astray): wanted, and in force
    bool _slow, _stop, _walks, _walking, _walkedBefore;
    bool _acting, _casting;         // an action is being used this moment; a cast is under way
    bool _listening; int _taps;     // taps on Jump are wanted, and have come in
    bool _scripted;                 // the game has taken ordinary input away
    long _heardAt;

    bool IsLocked => Volatile.Read(ref _lockActive) != 0;
    bool IsAvailable => _rmiWalkHook != null && _rmiFlyHook != null;
    public string Status { get; private set; } = "not used yet";

    public MovementGrip(IGameInteropProvider interop, ISigScanner sigScanner, IObjectTable objects, IFramework framework, IGameConfig gameConfig, IPluginLog log)
    {
        _gameConfig = gameConfig;
        _interop = interop; _sigScanner = sigScanner; _objects = objects; _framework = framework; _log = log;
        _framework.Update += Tick;
    }

    /// Once a frame. slow: they can only walk, and not jump; without walks, only not jump. stop: they are held where they are. reach: how far from tether they get, or 0. lost: how their directions are mixed up (Astray), or 0.
    public void Set(bool slow, bool stop, Vector3 tether = default, float reach = 0f, bool walks = true, int lost = 0)
    {
        _lost = lost;
        _walks = walks; _slow = slow; _stop = stop; _tether = tether; _reach = reach;
        _heardAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// Whether presses of the Jump input are to be counted, which while they are held do nothing else; and how many there have been since this was last asked.
    public int Listen(bool on)
    {
        int taps = on ? _taps : 0;
        _taps = 0; _listening = on;
        return taps;
    }

    /// The game is only asked what was pressed. Not while something is being typed, nor for the button that breaks off a cast.
    bool Tapped()
    {
        var input = (InputData*)UIInputData.Instance();
        var atk = RaptureAtkModule.Instance();
        if (input == null || _pressedHook == null || atk == null || atk->AtkModule.IsTextInputActive()) return false;
        return _pressedHook.Original(input, InputId.JUMP) || !_casting && _pressedHook.Original(input, InputId.PAD_JUMPANDCANCELCAST);
    }

    void Tick(IFramework framework)
    {
        try
        {
            var player = _objects.LocalPlayer;
            bool heard = player != null && System.Diagnostics.Stopwatch.GetElapsedTime(_heardAt).TotalSeconds < Silence;
            bool stopped = heard && _stop, grounded = heard && (_slow || _stop);
            // a jump carries on at the speed it began with, whatever has hold: someone who may only walk may not jump either
            if (grounded) EnsureExtraHooks();
            _casting = player is { IsCasting: true };
            Volatile.Write(ref _grounded, grounded ? 1 : 0);
            if (_listening && stopped && Tapped()) _taps++;
            if (stopped || IsLocked) stopped = SetLocked(stopped) && stopped;
            if (stopped) KeepFacing(player!.Address);
            bool tethered = heard && _reach > 0f && !stopped && EnsureHooks();
            int astray = heard && _lost > 0 && !stopped && EnsureHooks() ? _lost : 0;
            if (tethered) { _at = player!.Position; _turned = player.Rotation; }
            if (tethered || astray > 0)
            {
                if (!_tethered && _astray == 0) _legacy = _gameConfig.UiControl.TryGetUInt("MoveMode", out uint mode) && mode == 1;
            }
            _tethered = tethered; _astray = astray;
            // held fast there is nothing to slow, and what they were doing before is theirs again
            Walk(heard && _slow && _walks && !stopped);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _lockActive, 0); Volatile.Write(ref _grounded, 0); _tethered = false; _astray = 0;
            try { Walk(false); } catch { }
            _log.Warning(ex, "RealDebuffs: holding the character's movement failed; it is let go.");
        }
    }

    /// The game's own walk switch, thrown for as long as it lasts and then put back.
    void Walk(bool on)
    {
        if (on == _walking && !on) return;
        Control* control = Control.Instance();
        if (control == null) { _walking = false; return; }
        if (on)
        {
            if (!_walking) { _walkedBefore = control->IsWalking; _walking = true; }
            control->IsWalking = true;
        }
        else
        {
            control->IsWalking = _walkedBefore;
            _walking = false;
        }
    }

    bool SetLocked(bool locked)
    {
        if (_disposed)
            return false;

        if (!locked)
        {
            Volatile.Write(ref _lockActive, 0);
            _facingKnown = _scripted = false;
            return true;
        }

        bool movement = EnsureHooks();
        EnsureExtraHooks();
        Volatile.Write(ref _lockActive, 1);
        Status = movement ? "ready" : "walking cannot be held; " + _failed;
        return true;
    }

    /// Call once per framework tick while locked. Remembers which way the character faces while the right button is up,
    /// and puts that back if a turn got through while it was down.
    void KeepFacing(nint localPlayer)
    {
        _localPlayer = localPlayer;
        var player = (GameObject*)localPlayer;
        if (player == null || !IsLocked)
        {
            _facingKnown = false;
            return;
        }

        if (!_facingKnown || _scripted || !RightButtonHeld())
        {
            _facing = player->Rotation;
            _facingKnown = true;
            return;
        }

        if (MathF.Abs(MathF.IEEERemainder(player->Rotation - _facing, MathF.Tau)) < 0.001f)
            return;
        if (_setRotationHook != null) _setRotationHook.Original(player, _facing);
        else player->SetRotation(_facing);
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
            _useActionHook = hook;     // before it is enabled: the detour may run at once
            hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RealDebuffs: could not hook ActionManager.UseAction; jumping will not be blocked.");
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
            _log.Warning(ex, "RealDebuffs: could not hook the InputData queries; the Jump key will not be blocked.");
        }

        try
        {
            var hook = _interop.HookFromAddress<GameObject.Delegates.SetRotation>(GameObject.Addresses.SetRotation.Value, SetRotationDetour);
            _setRotationHook = hook;
            hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RealDebuffs: could not hook GameObject.SetRotation; turns are still put back each tick.");
        }
    }

    /// On a gamepad the same button breaks off a cast, and that stays theirs.
    bool HidesJump(InputId id) => (id == InputId.JUMP || id == InputId.PAD_JUMPANDCANCELCAST && !_casting) && Volatile.Read(ref _grounded) != 0;

    bool PressedDetour(InputData* self, InputId id)
    {
        bool result = _pressedHook!.Original(self, id);
        return result && !HidesJump(id);
    }

    bool DownDetour(InputData* self, InputId id) => _downHook!.Original(self, id) && !HidesJump(id);

    bool HeldDetour(InputData* self, InputId id) => _heldHook!.Original(self, id) && !HidesJump(id);

    void SetRotationDetour(GameObject* self, float value)
    {
        // Called for every object in the game: only the local player, only while the button is actually down.
        if ((nint)self == _localPlayer && Volatile.Read(ref _lockActive) != 0 && RightButtonHeld())
        {
            if (!_acting && !_scripted) return;
            _facing = value;      // this turn is not the mouse's: KeepFacing keeps to it from here
        }
        _setRotationHook!.Original(self, value);
    }

    bool UseActionDetour(ActionManager* self, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted)
    {
        if (actionType == ActionType.GeneralAction && actionId == JumpGeneralActionId && Volatile.Read(ref _grounded) != 0) return false;
        bool outer = _acting; _acting = true;
        try { return _useActionHook!.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted); }
        finally { _acting = outer; }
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
            _rmiWalkHook = walkHook;
            _rmiFlyHook = flyHook;
            walkHook.Enable();
            flyHook.Enable();
            return true;
        }
        catch (Exception ex)
        {
            try { walkHook?.Disable(); walkHook?.Dispose(); } catch { }
            try { flyHook?.Disable(); flyHook?.Dispose(); } catch { }
            _rmiWalkHook = null;
            _rmiFlyHook = null;
            _walkInputEnabled1 = null;
            _walkInputEnabled2 = null;
            _failed = ex.GetBaseException().Message;
            _log.Warning(ex, "RealDebuffs: could not hook the movement input; the character can walk on while held.");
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
        using (new HiddenRightButton(Volatile.Read(ref _lockActive) != 0))
        {
            _rmiWalkHook!.Original(self, sumLeft, sumForward, sumTurnLeft,
                haveBackwardOrStrafe, unknownA6, additiveInput);
        }

        if (additiveInput != 0 || sumLeft == null || sumForward == null || sumTurnLeft == null)
            return;
        bool locked = Volatile.Read(ref _lockActive) != 0;
        int astray = _astray;
        if (!locked && !_tethered && astray == 0)
            return;

        try
        {
            // Match the game's normal-input gates used by the movement controller. If the game
            // has disabled ordinary input (scripted/forced movement, cutscene state, etc.), leave
            // the values alone rather than fighting that higher-priority movement path.
            if (_walkInputEnabled1 == null || _walkInputEnabled2 == null
                || !_walkInputEnabled1(self) || !_walkInputEnabled2(self))
            {
                _scripted = true;
                return;
            }
            _scripted = false;

            if (!locked)
            {
                if (astray > 0) Mislead(astray, ref *sumLeft, ref *sumForward, ref *sumTurnLeft, haveBackwardOrStrafe);
                if (_tethered) Tethered(ref *sumLeft, ref *sumForward);
                return;
            }

            *sumLeft = 0f;
            *sumForward = 0f;
            *sumTurnLeft = 0f;
            if (haveBackwardOrStrafe != null)
                *haveBackwardOrStrafe = 0;
        }
        catch (Exception ex)
        {
            // Fail open: never suppress input if a game-side predicate unexpectedly faults.
            _log.Warning(ex, "RealDebuffs: movement grip's ground-input check failed; passing input through.");
        }
    }

    /// Gives the game another direction than the keys did, as if other keys had been pressed: it goes at the speed the game allows for that one, so what comes of it is ordinary movement.
    void Mislead(int way, ref float left, ref float forward, ref float turn, byte* backwardOrStrafe)
    {
        turn = Effects.Framework.Anatomy.Astray.Turn(way, turn);
        if (left == 0f && forward == 0f) return;
        (left, forward) = Effects.Framework.Anatomy.Astray.Lead(way, left, forward);
        // without legacy movement they go backward more slowly, and the game must know that they do
        if (!_legacy && backwardOrStrafe != null) *backwardOrStrafe = (byte)(forward < 0f || left != 0f ? 1 : 0);
    }

    /// Takes the way out of a step at the end of the tether. The input is relative to the way the character faces, or with legacy movement to the way the camera looks.
    void Tethered(ref float left, ref float forward)
    {
        if (left == 0f && forward == 0f) return;
        float facing = _turned;
        if (_legacy)
        {
            var manager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
            var camera = manager == null ? null : manager->GetActiveCamera();
            if (camera == null) return;
            Vector3 eye = camera->CameraBase.SceneCamera.Object.Position, to = camera->CameraBase.SceneCamera.LookAtVector;
            facing = MathF.Atan2(to.X - eye.X, to.Z - eye.Z);
        }
        (left, forward) = Effects.Framework.Anatomy.Tether.Limit(left, forward, facing, _at - _tether, _reach);
    }

    void RmiFlyDetour(void* self, PlayerMoveControllerFlyInput* result)
    {
        using (new HiddenRightButton(Volatile.Read(ref _lockActive) != 0))
            _rmiFlyHook!.Original(self, result);
        if (Volatile.Read(ref _lockActive) == 0 || result == null)
            return;

        result->Forward = 0f;
        result->Left = 0f;
        result->Up = 0f;
        result->Turn = 0f;
        result->HaveBackwardOrStrafe = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _framework.Update -= Tick;
        _tethered = false; _astray = 0;
        Volatile.Write(ref _lockActive, 0); Volatile.Write(ref _grounded, 0);
        try { Walk(false); } catch { }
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
    }
}
