using System;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace FPSBooster;

/// <summary>
/// Optional, local-only movement-input suppression for the Tentacle Grab research test.
/// This filters normal player movement axes after the game's own input sampling; it does not
/// write GameObject.Position, velocity, collision, or server state. Additive/scripted movement
/// paths are intentionally preserved.
/// </summary>
public sealed unsafe class TentacleMovementInputLock : IDisposable
{
    private const string RmiWalkCallSiteSignature = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
    private const string RmiFlyCallSiteSignature = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";
    private const string RmiWalkInputEnabled1Signature = "E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C";
    private const string RmiWalkInputEnabled2Signature = "E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F";

    [StructLayout(LayoutKind.Explicit, Size = 0x18)]
    private struct PlayerMoveControllerFlyInput
    {
        [FieldOffset(0x00)] public float Forward;
        [FieldOffset(0x04)] public float Left;
        [FieldOffset(0x08)] public float Up;
        [FieldOffset(0x0C)] public float Turn;
        [FieldOffset(0x10)] public float Unknown10;
        [FieldOffset(0x14)] public byte DirectionMode;
        [FieldOffset(0x15)] public byte HaveBackwardOrStrafe;
    }

    private delegate bool RmiWalkInputEnabledDelegate(void* self);
    private delegate void RmiWalkDelegate(
        void* self,
        float* sumLeft,
        float* sumForward,
        float* sumTurnLeft,
        byte* haveBackwardOrStrafe,
        byte* unknownA6,
        byte additiveInput);
    private delegate void RmiFlyDelegate(void* self, PlayerMoveControllerFlyInput* result);

    private readonly IGameInteropProvider _interop;
    private readonly ISigScanner _sigScanner;
    private readonly IPluginLog _log;

    private Hook<RmiWalkDelegate>? _rmiWalkHook;
    private Hook<RmiFlyDelegate>? _rmiFlyHook;
    private RmiWalkInputEnabledDelegate? _walkInputEnabled1;
    private RmiWalkInputEnabledDelegate? _walkInputEnabled2;
    private bool _initializationAttempted;
    private int _lockActive;
    private int _scaleBits = BitConverter.SingleToInt32Bits(1f);
    private long _suppressedWalkFrames;
    private long _suppressedFlyFrames;
    private bool _disposed;

    public bool IsLocked => Volatile.Read(ref _lockActive) != 0;
    /// <summary>Current ground/flight input multiplier (1 = unchanged). Only applied while not fully locked.</summary>
    public float InputScale => BitConverter.Int32BitsToSingle(Volatile.Read(ref _scaleBits));
    public bool IsAvailable => _rmiWalkHook != null && _rmiFlyHook != null;
    public long SuppressedWalkFrames => Interlocked.Read(ref _suppressedWalkFrames);
    public long SuppressedFlyFrames => Interlocked.Read(ref _suppressedFlyFrames);
    public string Status { get; private set; } = "Not initialized; hooks install only when all-four restraint is enabled and all four tentacles hold.";

    public TentacleMovementInputLock(IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log)
    {
        _interop = interop;
        _sigScanner = sigScanner;
        _log = log;
    }

    /// <summary>Enable or disable normal movement-input filtering. Safe to call each framework tick.</summary>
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

        if (!EnsureHooks())
            return false;

        Volatile.Write(ref _lockActive, 1);
        Status = "Active; ground normal directional/turn axes are suppressed when ordinary-input gates pass, and flight directional/vertical/turn axes are suppressed. Forced/server displacement is not blocked.";
        return true;
    }

    /// <summary>
    /// Experimental: scales (rather than zeroes) ordinary movement input, e.g. 0.5 while a tentacle holds a limb.
    /// Fail-open: 1 removes all filtering. Whether the game turns reduced magnitude into reduced speed is unverified.
    /// </summary>
    public bool SetInputScale(float scale)
    {
        if (_disposed) return false;
        scale = Math.Clamp(float.IsFinite(scale) ? scale : 1f, 0f, 1f);
        if (scale >= 0.999f)
        {
            Volatile.Write(ref _scaleBits, BitConverter.SingleToInt32Bits(1f));
            return true;
        }
        if (!EnsureHooks()) return false;
        Volatile.Write(ref _scaleBits, BitConverter.SingleToInt32Bits(scale));
        return true;
    }

    private bool EnsureHooks()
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
            Status = "Hooks installed; inactive until all four tentacles are holding.";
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

    /// <summary>
    /// Dalamud's ScanText resolves signatures beginning with E8/E9 to their relative call/jump
    /// target. Do not decode the rel32 displacement a second time.
    /// </summary>
    private nint ResolveSignatureTarget(string signature)
    {
        nint target = _sigScanner.ScanText(signature);
        if (target == 0)
            throw new InvalidOperationException("Could not resolve movement signature: " + signature);
        return target;
    }

    private void RmiWalkDetour(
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
        {
            float scale = InputScale;
            if (scale < 0.999f)
            {
                try
                {
                    if (_walkInputEnabled1 != null && _walkInputEnabled2 != null
                        && _walkInputEnabled1(self) && _walkInputEnabled2(self))
                    {
                        *sumLeft *= scale;
                        *sumForward *= scale;
                    }
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "FPSBooster: movement-input scale check failed; passing input through.");
                }
            }
            return;
        }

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

    private void RmiFlyDetour(void* self, PlayerMoveControllerFlyInput* result)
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
        try { _rmiWalkHook?.Dispose(); } catch { }
        try { _rmiFlyHook?.Dispose(); } catch { }
        _rmiWalkHook = null;
        _rmiFlyHook = null;
        _walkInputEnabled1 = null;
        _walkInputEnabled2 = null;
        Status = "Disposed; movement input is no longer intercepted.";
    }
}
