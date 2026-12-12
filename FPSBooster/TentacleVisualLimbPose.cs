using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace FPSBooster;

/// <summary>
/// Experimental local-player visual limb pull. The render detour runs after the game has posed the
/// character, then applies bounded clavicle assistance plus reference-pose-aligned two-bone IK
/// to the model-space skeleton for held forearms/shins. It never writes GameObject.Position,
/// movement state, collision, or physics.
/// </summary>
public sealed unsafe partial class TentacleVisualLimbPose : IDisposable
{
    private const string RenderSignature = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    private const int LivePoseScaleFactor1Offset = 0x2A0;
    private const int LivePoseScaleFactor2Offset = 0x2A4;
    private const int TargetCount = 4;
    private const float ReleaseEaseSeconds = 0.32f;
    private const float CaptureEaseSeconds = 0.22f;
    private const float ShoulderAssistRadians = 22f * MathF.PI / 180f;

    /// <summary>One held limb. RootWorld is the tentacle's ground root (drives the pre-lift tug direction); CoilTargetWorld is only used by the legacy limb IK.</summary>
    public readonly record struct PoseRequest(bool Active, bool IsForearm, bool IsLeft, Vector3 CoilTargetWorld, Vector3 RootWorld = default);

    private readonly record struct WrittenTransform(hkQsTransformf Base, hkQsTransformf Result);

    /// <summary>
    /// Immutable snapshot of the character's animation pose after our previous writes have been
    /// restored and before this frame's IK is applied. Framework updates use this snapshot to
    /// build tentacle wraps, so the tentacle never follows its own IK output.
    /// </summary>
    private sealed class BasePoseSnapshot
    {
        public readonly nint PlayerAddress;
        public readonly nint DrawObjectAddress;
        public readonly nint SkeletonAddress;
        public readonly nint PoseAddress;
        public readonly long TimestampTicks;
        public readonly Vector3[] ProximalWorld = new Vector3[TargetCount];
        public readonly Vector3[] DistalWorld = new Vector3[TargetCount];
        public int ValidMask;

        public BasePoseSnapshot(nint playerAddress, nint drawObjectAddress, nint skeletonAddress,
            nint poseAddress, long timestampTicks)
        {
            PlayerAddress = playerAddress;
            DrawObjectAddress = drawObjectAddress;
            SkeletonAddress = skeletonAddress;
            PoseAddress = poseAddress;
            TimestampTicks = timestampTicks;
        }
    }

    private delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);

    private readonly IObjectTable _objects;
    private readonly object _poseLock = new();
    private readonly IGameInteropProvider _interop;
    private readonly ISigScanner _sigScanner;
    private readonly IPluginLog _log;
    private readonly float[] _weights = new float[TargetCount];
    private readonly Vector3[] _lastPullTargets = new Vector3[TargetCount];
    private readonly bool[] _hasPullTarget = new bool[TargetCount];
    private readonly Vector3[] _lastStablePoles = new Vector3[TargetCount];
    private readonly bool[] _hasStablePole = new bool[TargetCount];
    private readonly Dictionary<int, WrittenTransform> _lastWrites = new();
    private readonly Dictionary<int, hkQsTransformf> _frameStarts = new();
    private readonly HashSet<int> _frameTouched = new();
    private readonly Dictionary<int, int[]> _subtreeCache = new();
    private readonly Dictionary<string, int> _bodyBoneMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _targetStatus = new string[TargetCount];
    private readonly bool[] _lastIsForearm = { true, false, true, false };
    private readonly bool[] _lastIsLeft = { true, true, false, false };
    private readonly bool[] _hasTargetKind = new bool[TargetCount];

    private PoseRequest[] _requests = Array.Empty<PoseRequest>();
    private BasePoseSnapshot? _basePoseSnapshot;
    private Hook<RenderDelegate>? _renderHook;
    private nint _lastPlayerAddress;
    private nint _lastDrawObjectAddress;
    private nint _lastSkeletonAddress;
    private nint _lastPoseAddress;
    private nint _boneMapSkeletonAddress;
    private long _lastRenderTicks;
    private float _pullDistance = 0.48f;
    private bool _initializationAttempted;
    private volatile bool _hookFaulted;
    private volatile bool _disposed;
    private long _poseFrames;
    private long _skippedFrames;
    private long _failedTargets;
    private long _baselinePoseFrames;
    private int _baselinePoseValidTargets;
    private string _baselinePoseStatus = "Waiting for the post-animation hook to publish an unmodified animation-pose snapshot.";
    private string _status = "Not initialized; the post-animation pose hook installs when Tentacle Grab starts.";

    public string Status => Volatile.Read(ref _status);
    public bool IsAvailable => _renderHook != null && !_hookFaulted;
    public long PoseFrames => Interlocked.Read(ref _poseFrames);
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);
    public long FailedTargets => Interlocked.Read(ref _failedTargets);
    public long BaselinePoseFrames => Interlocked.Read(ref _baselinePoseFrames);
    public int BaselinePoseValidTargets => Volatile.Read(ref _baselinePoseValidTargets);
    public string BaselinePoseStatus => Volatile.Read(ref _baselinePoseStatus);

    /// <summary>Reads only the base animation pose published before our IK writes for this render frame.</summary>
    public bool TryGetUnmodifiedLimbWorldPositions(nint expectedPlayerAddress, bool isForearm, bool isLeft,
        out Vector3 proximalWorld, out Vector3 distalWorld, out string status)
    {
        proximalWorld = default;
        distalWorld = default;
        BasePoseSnapshot? snapshot = Volatile.Read(ref _basePoseSnapshot);
        if (snapshot == null)
        {
            status = "waiting for the render hook's unmodified animation-pose snapshot";
            return false;
        }

        if (expectedPlayerAddress == 0 || snapshot.PlayerAddress != expectedPlayerAddress)
        {
            status = "baseline pose belongs to a different local-player instance";
            return false;
        }

        var currentPlayer = _objects.LocalPlayer;
        if (currentPlayer == null || currentPlayer.Address != expectedPlayerAddress)
        {
            status = "local player changed before the baseline pose could be consumed";
            return false;
        }
        GameObjectStruct* currentObject = (GameObjectStruct*)expectedPlayerAddress;
        if (currentObject == null || currentObject->DrawObject == null
            || (nint)currentObject->DrawObject != snapshot.DrawObjectAddress)
        {
            status = "character DrawObject changed; waiting for a matching baseline pose";
            return false;
        }
        CharacterBase* currentCharacterBase = (CharacterBase*)currentObject->DrawObject;
        Skeleton* currentSkeleton = currentCharacterBase->Skeleton;
        if (currentSkeleton == null || (nint)currentSkeleton != snapshot.SkeletonAddress)
        {
            status = "character skeleton changed; waiting for a matching baseline pose";
            return false;
        }
        HavokPose* currentPose = GetBodyPose(currentSkeleton, snapshot.PoseAddress);
        if (currentPose == null || (nint)currentPose != snapshot.PoseAddress)
        {
            status = "active Havok pose slot changed; waiting for a matching baseline pose";
            return false;
        }

        if (!TentaclePoseFeedbackMath.IsSnapshotFresh(System.Diagnostics.Stopwatch.GetTimestamp(),
                snapshot.TimestampTicks, System.Diagnostics.Stopwatch.Frequency, 0.50))
        {
            status = "baseline animation-pose snapshot is stale; waiting for a fresh render frame";
            return false;
        }

        int index = TentaclePoseFeedbackMath.GetTargetIndex(isForearm, isLeft);
        if ((snapshot.ValidMask & (1 << index)) == 0)
        {
            status = $"baseline pose could not resolve the {(isLeft ? "left" : "right")} {(isForearm ? "forearm" : "shin")} pair in the body skeleton";
            return false;
        }

        proximalWorld = snapshot.ProximalWorld[index];
        distalWorld = snapshot.DistalWorld[index];
        status = $"pre-IK animation pose · P0 · sequence {Interlocked.Read(ref _baselinePoseFrames)}";
        return IsFinite(proximalWorld) && IsFinite(distalWorld);
    }

    public float PullDistance
    {
        get => Volatile.Read(ref _pullDistance);
        set => Volatile.Write(ref _pullDistance, Math.Clamp(value, 0.08f, 0.75f));
    }

    public TentacleVisualLimbPose(IObjectTable objects, IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log)
    {
        _objects = objects;
        _interop = interop;
        _sigScanner = sigScanner;
        _log = log;
        Array.Fill(_targetStatus, "not held");
    }

    public bool EnsureInstalled()
    {
        if (_disposed || _hookFaulted) return false;
        if (_renderHook != null) return true;
        if (_initializationAttempted) return false;
        _initializationAttempted = true;

        try
        {
            // SlappyGrabby uses this same post-animation render call so edits happen after the
            // character pose is evaluated, rather than competing with the animation controller.
            nint address = _sigScanner.ScanText(RenderSignature);
            if (address == 0)
                throw new InvalidOperationException("Could not resolve the post-animation character render signature.");

            _renderHook = _interop.HookFromAddress<RenderDelegate>((void*)address, OnRender);
            _renderHook.Enable();
            Volatile.Write(ref _status, "Installed; waiting for a held forearm/shin. Pose writes are visual-only and bounded.");
            return true;
        }
        catch (Exception ex)
        {
            try { _renderHook?.Disable(); _renderHook?.Dispose(); } catch { }
            _renderHook = null;
            Volatile.Write(ref _status, "Visual limb pose unavailable; no skeleton edits will be applied: " + ex.GetBaseException().Message);
            _log.Warning(ex, "FPSBooster: Tentacle Grab could not install the post-animation visual limb-pose hook.");
            return false;
        }
    }

    public void SetRequests(PoseRequest[] requests)
    {
        if (_disposed) return;
        if (requests == null || requests.Length == 0)
        {
            Volatile.Write(ref _requests, Array.Empty<PoseRequest>());
            return;
        }

        var copy = new PoseRequest[TargetCount];
        Array.Copy(requests, copy, Math.Min(requests.Length, TargetCount));
        Volatile.Write(ref _requests, copy);
    }

    public void ClearRequests() => Volatile.Write(ref _requests, Array.Empty<PoseRequest>());

    private nint OnRender(nint a1, nint a2, nint a3, int a4)
    {
        // Serialize pose access with disposal. The hook is only disabled/disposed after any
        // in-flight render callback has completed, so we never race the game's Havok pose.
        lock (_poseLock)
        {
            Hook<RenderDelegate>? hook = _renderHook;
            if (hook == null)
                return 0;

            try
            {
                ApplyVisualPose();
            }
            catch (Exception ex)
            {
                try { RestoreLastWrites(); } catch { }
                Volatile.Write(ref _requests, Array.Empty<PoseRequest>());
                ClearBasePoseSnapshot("Pose hook faulted; baseline snapshot invalidated and visual IK stopped.");
                _hookFaulted = true;
                Volatile.Write(ref _status, "Pose update faulted; the hook has been disabled for safety: " + ex.GetBaseException().Message);
                _log.Warning(ex, "FPSBooster: Tentacle Grab visual limb-pose update failed; disabling its render hook.");
                try { hook.Disable(); } catch { }
            }

            return hook.Original(a1, a2, a3, a4);
        }
    }

    private void ApplyVisualPose()
    {
        if (_disposed) return;
        var player = _objects.LocalPlayer;
        if (player == null || player.Address == 0)
        {
            _lastWrites.Clear();
            _hungWrites.Clear();
            _lastPlayerAddress = 0;
            _lastDrawObjectAddress = 0;
            _lastSkeletonAddress = 0;
            _lastPoseAddress = 0;
            Array.Clear(_hasStablePole, 0, _hasStablePole.Length);
            ClearBasePoseSnapshot("Local player unavailable; waiting for a new animation-pose snapshot.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Waiting for the local player; no pose changes were made.");
            return;
        }

        GameObjectStruct* gameObject = (GameObjectStruct*)player.Address;
        if (gameObject == null || gameObject->DrawObject == null)
        {
            _lastWrites.Clear();
            _hungWrites.Clear();
            _lastDrawObjectAddress = 0;
            _lastSkeletonAddress = 0;
            _lastPoseAddress = 0;
            Array.Clear(_hasStablePole, 0, _hasStablePole.Length);
            ClearBasePoseSnapshot("Character DrawObject unavailable; baseline pose snapshot cleared.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Waiting for the local character DrawObject; its previous pose journal was discarded safely.");
            return;
        }

        nint drawObjectAddress = (nint)gameObject->DrawObject;
        CharacterBase* characterBase = (CharacterBase*)gameObject->DrawObject;
        Skeleton* skeleton = characterBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount == 0)
        {
            _lastWrites.Clear();
            _hungWrites.Clear();
            _lastDrawObjectAddress = drawObjectAddress;
            _lastSkeletonAddress = 0;
            _lastPoseAddress = 0;
            ClearBasePoseSnapshot("Body skeleton unavailable; baseline pose snapshot cleared.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Waiting for the local character body skeleton; the previous pose journal was discarded safely.");
            return;
        }

        if (_lastPlayerAddress != player.Address || _lastDrawObjectAddress != drawObjectAddress
            || _lastSkeletonAddress != (nint)skeleton)
        {
            // Never dereference a previous actor/skeleton after the game replaces it. Any
            // character change naturally discards the old write journal.
            _lastWrites.Clear();
            _lastPoseAddress = 0;
            _subtreeCache.Clear();
            _bodyBoneMap.Clear();
            _boneMapSkeletonAddress = 0;
            Array.Clear(_weights, 0, _weights.Length);
            Array.Clear(_hasPullTarget, 0, _hasPullTarget.Length);
            Array.Clear(_hasStablePole, 0, _hasStablePole.Length);
            Array.Clear(_hasTargetKind, 0, _hasTargetKind.Length);
            ResetSuspension();
            ClearBasePoseSnapshot("Character identity changed; rebuilding the unmodified animation-pose snapshot.");
            _lastPlayerAddress = player.Address;
            _lastDrawObjectAddress = drawObjectAddress;
            _lastSkeletonAddress = (nint)skeleton;
        }

        HavokPose* pose = GetBodyPose(skeleton, _lastPoseAddress);
        if (pose == null || pose->Skeleton == null
            || pose->Skeleton->Bones.Data == null || pose->Skeleton->ParentIndices.Data == null
            || pose->ModelPose.Data == null || pose->ModelPose.Length < pose->Skeleton->Bones.Length)
        {
            ClearBasePoseSnapshot("Body Havok pose storage unavailable; baseline snapshot cleared.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Body Havok model-pose storage is unavailable; skipped this render frame.");
            return;
        }

        // A character can expose several partial Havok pose slots. Keep using the same slot while
        // the write journal is live; never restore one slot's bone indices into another slot.
        if (_lastPoseAddress != 0 && _lastPoseAddress != (nint)pose)
        {
            _lastWrites.Clear();
            Array.Clear(_hasStablePole, 0, _hasStablePole.Length);
        }
        _lastPoseAddress = (nint)pose;

        // Restore our previous render's transforms even if this pose is currently marked unsynced.
        // ReadBoneModelSpace mirrors SlappyGrabby's read strategy: peek ModelPose while synchronized,
        // and use AccessBoneModelSpace only as the necessary unsynchronized fallback.
        RestoreLastWrites(pose);
        RestoreHungWrites(skeleton);
        if (pose->ModelInSync == 0)
        {
            ClearBasePoseSnapshot("Body Havok model pose is not synchronized; waiting for a clean animation pose.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Body Havok model pose is not in sync yet; prior owned transforms were restored where possible.");
            return;
        }

        if (!TryGetModelToWorld(characterBase, out Vector3 rootPosition, out Quaternion rootRotation, out Vector3 rootScale))
        {
            ClearBasePoseSnapshot("DrawObject transform/scale unavailable; no baseline limb positions published.");
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "DrawObject transform/scale invalid; visual limb pull skipped this frame.");
            return;
        }

        Dictionary<string, int> boneMap = GetBodyBoneMap(pose);
        PublishBasePoseSnapshot(player.Address, drawObjectAddress, skeleton, pose, boneMap,
            rootPosition, rootRotation, rootScale);

        PoseRequest[] requests = Volatile.Read(ref _requests);
        float dt = GetRenderDeltaTime();

        // Whole-body suspension path (controller -> solver -> retargeter). When it owns the frame the legacy per-limb IK is skipped.
        if (TryApplySuspension(player.Address, drawObjectAddress, skeleton, pose, boneMap,
                rootPosition, rootRotation, rootScale, requests, dt))
            return;

        bool hasWeightedTargets = false;
        for (int i = 0; i < TargetCount; i++)
        {
            bool active = requests.Length > i && requests[i].Active;
            bool validCurrentTarget = active && IsFinite(requests[i].CoilTargetWorld);
            if (validCurrentTarget)
            {
                _lastPullTargets[i] = _hasPullTarget[i]
                    ? TentaclePoseFeedbackMath.SmoothTarget(_lastPullTargets[i], requests[i].CoilTargetWorld, dt)
                    : requests[i].CoilTargetWorld;
                _hasPullTarget[i] = true;
            }

            // Keep the last valid coil point while fading out. A transient invalid strand frame
            // therefore eases back instead of snapping the limb immediately to the game pose.
            float targetWeight = validCurrentTarget ? 1f : 0f;
            float duration = targetWeight > _weights[i] ? CaptureEaseSeconds : ReleaseEaseSeconds;
            float blend = Math.Clamp(dt / duration, 0f, 1f);
            _weights[i] += (targetWeight - _weights[i]) * blend;
            if (MathF.Abs(targetWeight - _weights[i]) < 0.002f)
                _weights[i] = targetWeight;
            if (_weights[i] <= 0.002f && !validCurrentTarget)
            {
                _hasPullTarget[i] = false;
                _hasStablePole[i] = false;
            }
            hasWeightedTargets |= _weights[i] > 0.002f && _hasPullTarget[i];
            if (active && !validCurrentTarget && !_hasPullTarget[i])
                _targetStatus[i] = "held; waiting for a valid point on the tentacle coil";
        }

        if (!hasWeightedTargets)
        {
            bool waitingForCoil = false;
            for (int i = 0; i < TargetCount; i++)
                waitingForCoil |= requests.Length > i && requests[i].Active
                    && !IsFinite(requests[i].CoilTargetWorld) && !_hasPullTarget[i];
            Volatile.Write(ref _status, waitingForCoil
                ? "A held tentacle has no valid nearby coil point; visual IK is safely skipped for that limb. " + string.Join("; ", _targetStatus)
                : "Installed; no limbs currently held. Character pose is restored to the game's animation.");
            return;
        }

        _frameStarts.Clear();
        _frameTouched.Clear();
        int applied = 0;

        try
        {
            for (int slot = 0; slot < TargetCount; slot++)
            {
                float weight = _weights[slot];
                if (weight <= 0.002f || !_hasPullTarget[slot])
                {
                    if (!(requests.Length > slot && requests[slot].Active
                        && !IsFinite(requests[slot].CoilTargetWorld) && !_hasPullTarget[slot]))
                        _targetStatus[slot] = "not held";
                    continue;
                }

                if (requests.Length > slot && requests[slot].Active)
                {
                    _lastIsForearm[slot] = requests[slot].IsForearm;
                    _lastIsLeft[slot] = requests[slot].IsLeft;
                    _hasTargetKind[slot] = true;
                }
                bool isForearm = _hasTargetKind[slot] ? _lastIsForearm[slot] : slot is 0 or 2;
                bool isLeft = _hasTargetKind[slot] ? _lastIsLeft[slot] : slot is 0 or 1;

                string targetLabel = (isLeft ? "Left " : "Right ") + (isForearm ? "forearm" : "shin");
                Vector3 previousPole = _hasStablePole[slot] ? _lastStablePoles[slot] : Vector3.Zero;
                if (!TryApplyLimbPull(pose, boneMap, isForearm, isLeft, _lastPullTargets[slot], weight,
                        previousPole, rootPosition, rootRotation, rootScale, _frameStarts, _frameTouched,
                        out Vector3 solvedPole, out string issue))
                {
                    _targetStatus[slot] = targetLabel + ": " + issue;
                    Interlocked.Increment(ref _failedTargets);
                    continue;
                }
                _lastStablePoles[slot] = solvedPole;
                _hasStablePole[slot] = true;
                _targetStatus[slot] = targetLabel + ": visual IK active (" + issue + ")";
                applied++;
            }
        }
        catch
        {
            // Roll back this frame's partial write set before the outer detour disables itself.
            foreach (var entry in _frameStarts)
            {
                if (!_frameTouched.Contains(entry.Key)) continue;
                hkQsTransformf* bone = AccessBone(pose, entry.Key);
                if (bone != null) *bone = entry.Value;
            }
            throw;
        }

        foreach (var entry in _frameStarts)
        {
            if (!_frameTouched.Contains(entry.Key)) continue;
            hkQsTransformf* bone = ReadBoneModelSpace(pose, entry.Key);
            if (bone == null) continue;
            _lastWrites[entry.Key] = new WrittenTransform(entry.Value, *bone);
        }

        Interlocked.Increment(ref _poseFrames);
        string targetSummary = string.Join("; ", _targetStatus);
        Volatile.Write(ref _status, applied > 0
            ? $"Visual IK active · {applied} limb(s) pulled · gap-based target cap {_pullDistance:F2} yalms · clavicle assist ≤22° · reference-pose hinge aligned · bounded elbow/knee flex · {_frameTouched.Count} model-space bones journaled. {targetSummary}"
            : "Held targets found, but no matching IK chain could be applied. " + targetSummary);
    }

    private void PublishBasePoseSnapshot(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton,
        HavokPose* pose, Dictionary<string, int> boneMap, Vector3 rootPosition,
        Quaternion rootRotation, Vector3 rootScale)
    {
        var snapshot = new BasePoseSnapshot(playerAddress, drawObjectAddress, (nint)skeleton,
            (nint)pose, System.Diagnostics.Stopwatch.GetTimestamp());

        for (int side = 0; side < 2; side++)
        {
            bool isLeft = side == 0;
            string suffix = isLeft ? "_l" : "_r";
            int forearmIndex = TentaclePoseFeedbackMath.GetTargetIndex(isForearm: true, isLeft: isLeft);
            int shinIndex = TentaclePoseFeedbackMath.GetTargetIndex(isForearm: false, isLeft: isLeft);

            // Match automatic discovery exactly: elbow helper -> wrist helper for forearms,
            // foot j_asi_d -> calf j_asi_c for shins. The j_ude_b fallback mirrors the resolver.
            bool hasForearmProximal = boneMap.TryGetValue("n_hhiji" + suffix, out int forearmProximal);
            if (!hasForearmProximal)
                hasForearmProximal = boneMap.TryGetValue("j_ude_b" + suffix, out forearmProximal);
            if (hasForearmProximal && boneMap.TryGetValue("n_hte" + suffix, out int forearmDistal))
                TryWriteSnapshotTarget(snapshot, forearmIndex, pose, forearmProximal, forearmDistal,
                    rootPosition, rootRotation, rootScale);

            if (boneMap.TryGetValue("j_asi_d" + suffix, out int shinProximal)
                && boneMap.TryGetValue("j_asi_c" + suffix, out int shinDistal))
                TryWriteSnapshotTarget(snapshot, shinIndex, pose, shinProximal, shinDistal,
                    rootPosition, rootRotation, rootScale);
        }

        Volatile.Write(ref _basePoseSnapshot, snapshot);
        Interlocked.Increment(ref _baselinePoseFrames);
        int validCount = System.Numerics.BitOperations.PopCount((uint)snapshot.ValidMask);
        Volatile.Write(ref _baselinePoseValidTargets, validCount);
        Volatile.Write(ref _baselinePoseStatus,
            $"Pre-IK animation pose snapshot active · {validCount}/4 forearm/shin segments · P0 pose 0x{(nint)pose:X} · IK output excluded");
    }

    private static bool TryWriteSnapshotTarget(BasePoseSnapshot snapshot, int targetIndex, HavokPose* pose,
        int proximalBone, int distalBone, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
    {
        if (snapshot == null || targetIndex < 0 || targetIndex >= TargetCount
            || !TryReadBonePosition(pose, proximalBone, out Vector3 proximalModel)
            || !TryReadBonePosition(pose, distalBone, out Vector3 distalModel))
            return false;

        Vector3 proximalWorld = ModelToWorld(proximalModel, rootPosition, rootRotation, rootScale);
        Vector3 distalWorld = ModelToWorld(distalModel, rootPosition, rootRotation, rootScale);
        float segmentLength = Vector3.Distance(proximalWorld, distalWorld);
        if (!IsFinite(proximalWorld) || !IsFinite(distalWorld)
            || !float.IsFinite(segmentLength) || segmentLength < 0.07f || segmentLength > 1.35f)
            return false;

        snapshot.ProximalWorld[targetIndex] = proximalWorld;
        snapshot.DistalWorld[targetIndex] = distalWorld;
        snapshot.ValidMask |= 1 << targetIndex;
        return true;
    }

    private void ClearBasePoseSnapshot(string reason)
    {
        Volatile.Write(ref _basePoseSnapshot, null);
        Volatile.Write(ref _posedSnapshot, null);
        Volatile.Write(ref _baselinePoseValidTargets, 0);
        Volatile.Write(ref _baselinePoseStatus, reason);
    }

    private bool TryApplyLimbPull(
        HavokPose* pose,
        Dictionary<string, int> boneMap,
        bool isForearm,
        bool isLeft,
        Vector3 coilTargetWorld,
        float weight,
        Vector3 previousPole,
        Vector3 rootPosition,
        Quaternion rootRotation,
        Vector3 rootScale,
        Dictionary<int, hkQsTransformf> starts,
        HashSet<int> touched,
        out Vector3 solvedPole,
        out string issue)
    {
        solvedPole = Vector3.Zero;
        issue = "unknown IK failure";
        // Arms use the same j_ude_a -> j_ude_b -> j_te chain as SlappyGrabby. The
        // user-confirmed lower-leg chain is j_asi_a -> j_asi_c -> j_asi_d.
        string suffix = isLeft ? "_l" : "_r";
        string upperName = isForearm ? "j_ude_a" + suffix : "j_asi_a" + suffix;
        string middleName = isForearm ? "j_ude_b" + suffix : "j_asi_c" + suffix;
        string endName = isForearm ? "j_te" + suffix : "j_asi_d" + suffix;

        bool hasUpper = boneMap.TryGetValue(upperName, out int upper);
        bool hasEnd = boneMap.TryGetValue(endName, out int end);
        bool hasMiddle = boneMap.TryGetValue(middleName, out int middle);
        if (!isForearm && hasUpper && hasEnd
            && (!hasMiddle || !IsDescendant(pose, upper, middle) || !IsDescendant(pose, middle, end))
            && boneMap.TryGetValue("j_asi_b" + suffix, out int kneeCandidate)
            && IsDescendant(pose, upper, kneeCandidate) && IsDescendant(pose, kneeCandidate, end))
        {
            middleName = "j_asi_b" + suffix;
            middle = kneeCandidate;
            hasMiddle = true;
        }

        if (!hasUpper || !hasMiddle || !hasEnd)
        {
            issue = $"IK chain missing ({upperName} → {middleName} → {endName})";
            return false;
        }
        if (!IsDescendant(pose, upper, middle) || !IsDescendant(pose, middle, end))
        {
            issue = $"IK bones are not a parent chain ({upperName} → {middleName} → {endName})";
            return false;
        }

        int[] upperTree = GetSubtree(pose, upper);
        int[] middleTree = GetSubtree(pose, middle);
        if (upperTree.Length == 0 || middleTree.Length == 0)
        {
            issue = "IK bone subtree could not be enumerated";
            return false;
        }

        // A clavicle helper is used for arms only. It gives the shoulder a small share of the
        // reach instead of asking the elbow to manufacture all displacement by itself.
        int shoulderAssistBone = -1;
        int[] shoulderAssistTree = Array.Empty<int>();
        if (isForearm && boneMap.TryGetValue("j_sako" + suffix, out int shoulderCandidate)
            && IsDescendant(pose, shoulderCandidate, upper))
        {
            int[] candidateTree = GetSubtree(pose, shoulderCandidate);
            if (candidateTree.Length > 0)
            {
                shoulderAssistBone = shoulderCandidate;
                shoulderAssistTree = candidateTree;
            }
        }

        // Validate every transform that may be touched before the first write. Also cache the
        // original frame-start transforms, including the clavicle subtree, so the render journal
        // restores the animation pose rather than an intermediate IK state.
        if (!CaptureSubtreeStarts(pose, upperTree, starts, out issue)
            || !CaptureSubtreeStarts(pose, middleTree, starts, out issue)
            || (shoulderAssistBone >= 0 && !CaptureSubtreeStarts(pose, shoulderAssistTree, starts, out issue)))
            return false;

        if (!TryReadBonePosition(pose, upper, out Vector3 shoulder)
            || !TryReadBonePosition(pose, middle, out Vector3 elbow)
            || !TryReadBonePosition(pose, end, out Vector3 wrist))
        {
            issue = "one or more IK joint positions could not be read";
            return false;
        }

        Vector3 originalEndModel = wrist;
        hkQsTransformf* upperStart = ReadBoneModelSpace(pose, upper);
        if (upperStart == null)
        {
            issue = $"upper bone transform unavailable for {upperName}";
            return false;
        }
        Quaternion upperRotationBefore = ReadRotation(*upperStart);

        Vector3 endWorld = ModelToWorld(wrist, rootPosition, rootRotation, rootScale);
        if (!TentaclePoseFeedbackMath.TryComputePullGoal(endWorld, coilTargetWorld, _pullDistance, weight,
                out Vector3 desiredEndWorld, out float requestedDistance))
        {
            issue = "coil point is too close, invalid, or has no usable pull direction";
            return false;
        }
        Vector3 desiredEnd = WorldToModel(desiredEndWorld, rootPosition, rootRotation, rootScale);

        float shoulderAssistDegrees = 0f;
        Quaternion shoulderTurnApplied = Quaternion.Identity;
        if (shoulderAssistBone >= 0
            && TryReadBonePosition(pose, shoulderAssistBone, out Vector3 collarPosition))
        {
            Vector3 currentShoulderVector = shoulder - collarPosition;
            Vector3 desiredShoulderVector = desiredEnd - collarPosition;
            // Match SlappyGrabby's downward-reach attenuation: the clavicle contributes to a
            // downward pull, but does not collapse the shoulder toward the character's torso.
            if (desiredShoulderVector.Y < currentShoulderVector.Y)
                desiredShoulderVector.Y = currentShoulderVector.Y
                    + (desiredShoulderVector.Y - currentShoulderVector.Y) * 0.20f;

            Quaternion shoulderTurn = ClampTurn(FromTo(currentShoulderVector, desiredShoulderVector),
                ShoulderAssistRadians);
            shoulderAssistDegrees = GetTurnDegrees(shoulderTurn);
            if (shoulderAssistDegrees > 0.05f)
            {
                shoulderTurnApplied = shoulderTurn;
                RotateSubtree(pose, shoulderAssistBone, collarPosition, shoulderTurn, shoulderAssistTree, touched);
                // Re-read the chain after the collar contribution. The endpoint goal stays in
                // the same model-space location; the shoulder now supplies part of the movement.
                if (!TryReadBonePosition(pose, upper, out shoulder)
                    || !TryReadBonePosition(pose, middle, out elbow)
                    || !TryReadBonePosition(pose, end, out wrist))
                {
                    RestoreSubtreeFromStarts(pose, shoulderAssistTree, starts, touched);
                    issue = "limb chain could not be reread after clavicle assistance; clavicle edit rolled back";
                    return false;
                }
                upperStart = ReadBoneModelSpace(pose, upper);
                if (upperStart == null)
                {
                    RestoreSubtreeFromStarts(pose, shoulderAssistTree, starts, touched);
                    issue = "upper bone transform unavailable after clavicle assistance; clavicle edit rolled back";
                    return false;
                }
                upperRotationBefore = ReadRotation(*upperStart);
            }
        }

        // These are interior joint angles (180° = straight). The previous 44°/52° minimums
        // allowed 136°/128° of flexion, which looked like a collapsed elbow or knee when the
        // coil was close to the shoulder/hip. Keep a more natural reserve of bend instead.
        float minimumJointAngle = isForearm ? 78f : 100f;
        float maximumJointAngle = isForearm ? 168f : 172f;
        if (!TentacleLimbIkMath.TrySolve(shoulder, elbow, wrist, desiredEnd, previousPole,
                minimumJointAngle, maximumJointAngle, out TentacleLimbIkMath.Solution solution))
        {
            if (shoulderAssistBone >= 0 && shoulderAssistDegrees > 0.05f)
                RestoreSubtreeFromStarts(pose, shoulderAssistTree, starts, touched);
            issue = "IK geometry invalid or outside the safe joint-angle range";
            return false;
        }

        // The bounded IK solution already guarantees a safe interior joint angle and reachable
        // endpoint. Apply the full geometric swing; capping this independently made the upper
        // joint stop short of DesiredJoint and forced the elbow/knee to compensate.
        Quaternion upperTurn = FromTo(elbow - shoulder, solution.DesiredJoint - shoulder, solution.Pole);
        Vector3 movedJoint = shoulder + Vector3.Transform(elbow - shoulder, upperTurn);
        Vector3 movedEnd = shoulder + Vector3.Transform(wrist - shoulder, upperTurn);
        Vector3 movedAxis = movedJoint - shoulder;
        if (movedAxis.LengthSquared() < 1e-8f)
        {
            if (shoulderAssistBone >= 0 && shoulderAssistDegrees > 0.05f)
                RestoreSubtreeFromStarts(pose, shoulderAssistTree, starts, touched);
            issue = "upper limb axis collapsed during IK solve; clavicle edit rolled back";
            return false;
        }
        movedAxis = Vector3.Normalize(movedAxis);

        Quaternion upperRotationAfterTurn = Quaternion.Normalize(upperTurn * upperRotationBefore);
        Quaternion hingeRoll = Quaternion.Identity;
        bool hingeAlignedToReference = false;
        // Use the skeleton's bind/reference pose to find the anatomical front of the upper
        // segment. Aligning that front toward the lower segment is the same elbow-hinge fix
        // SlappyGrabby uses; deriving it from the current animation twist makes the elbow keep
        // whatever sideways roll the idle animation happened to have this frame.
        if (TryGetReferenceModelTransform(pose, upper, out Vector3 referenceUpperAt, out Quaternion referenceUpperTurn)
            && TryGetReferenceModelTransform(pose, middle, out Vector3 referenceMiddleAt, out _))
        {
            Vector3 referenceAxis = referenceMiddleAt - referenceUpperAt;
            Vector3 referenceFront = TentacleLimbIkMath.ProjectOnPlane(Vector3.UnitZ, referenceAxis);
            if (referenceFront.LengthSquared() < 1e-6f)
                referenceFront = TentacleLimbIkMath.ProjectOnPlane(Vector3.UnitY, referenceAxis);
            if (referenceFront.LengthSquared() < 1e-6f)
                referenceFront = TentacleLimbIkMath.ProjectOnPlane(Vector3.UnitX, referenceAxis);

            if (referenceFront.LengthSquared() > 1e-6f)
            {
                Vector3 localFront = Vector3.Transform(Vector3.Normalize(referenceFront),
                    Quaternion.Inverse(referenceUpperTurn));
                Vector3 currentFront = Vector3.Transform(localFront, upperRotationAfterTurn);
                Vector3 wantedBend = solution.ReachedEndpoint - movedJoint;
                if (TentacleLimbIkMath.TryGetSignedPlaneAngle(currentFront, wantedBend, movedAxis,
                        out float rollRadians))
                {
                    hingeAlignedToReference = true;
                    // This is the one-time anatomical hinge alignment, not an extra limb bend.
                    // SlappyGrabby aligns the rest-pose elbow front fully to the solved forearm
                    // plane; a small arbitrary cap leaves the elbow twisting sideways.
                    rollRadians = Math.Clamp(rollRadians, -MathF.PI, MathF.PI);
                    if (MathF.Abs(rollRadians) > 1e-4f)
                        hingeRoll = Quaternion.CreateFromAxisAngle(movedAxis, rollRadians);
                }
            }
        }

        // Apply upper swing and hinge-plane alignment as separate rotations around the same
        // shoulder/hip pivot. This keeps the elbow/knee on its anatomical bend side while
        // allowing the forearm/calf to reach the coil target.
        RotateSubtree(pose, upper, shoulder, upperTurn, upperTree, touched);
        if (MathF.Abs(hingeRoll.W - 1f) > 1e-6f || new Vector3(hingeRoll.X, hingeRoll.Y, hingeRoll.Z).LengthSquared() > 1e-10f)
            RotateSubtree(pose, upper, shoulder, hingeRoll, upperTree, touched);

        Vector3 finalJoint = movedJoint;
        Vector3 finalEnd = shoulder + Vector3.Transform(movedEnd - shoulder, hingeRoll);
        Vector3 lowerFrom = finalEnd - finalJoint;
        Vector3 lowerTo = solution.ReachedEndpoint - finalJoint;
        // The joint-angle bound above limits actual elbow/knee flexion. Do not add a second
        // angular cap here: the forearm/calf must align with the solved lower segment exactly.
        Quaternion lowerTurn = FromTo(lowerFrom, lowerTo, movedAxis);
        RotateSubtree(pose, middle, finalJoint, lowerTurn, middleTree, touched);

        solvedPole = Vector3.Transform(solution.Pole, Quaternion.Inverse(shoulderTurnApplied));
        Vector3 reachedEndModel = finalJoint + Vector3.Transform(lowerFrom, lowerTurn);
        float achievedDistance = Vector3.Distance(
            ModelToWorld(originalEndModel, rootPosition, rootRotation, rootScale),
            ModelToWorld(reachedEndModel, rootPosition, rootRotation, rootScale));
        issue = $"{upperName} → {middleName} → {endName}; pull={requestedDistance:F2} yalms, "
            + $"joint={solution.JointAngleRadians * (180f / MathF.PI):F0}°, clavicle={shoulderAssistDegrees:F0}°, "
            + $"hinge={(hingeAlignedToReference ? "reference-aligned" : "pole fallback")}, "
            + $"achieved≈{achievedDistance:F2} yalms";
        return true;
    }

    private static bool CaptureSubtreeStarts(HavokPose* pose, int[] subtree,
        Dictionary<int, hkQsTransformf> starts, out string issue)
    {
        issue = string.Empty;
        foreach (int index in subtree)
        {
            hkQsTransformf* bone = ReadBoneModelSpace(pose, index);
            if (bone == null)
            {
                issue = $"model-space transform unavailable for bone index {index}";
                return false;
            }
            if (!starts.ContainsKey(index)) starts.Add(index, *bone);
        }
        return true;
    }

    private static void RestoreSubtreeFromStarts(HavokPose* pose, int[] subtree,
        Dictionary<int, hkQsTransformf> starts, HashSet<int> touched)
    {
        foreach (int index in subtree)
        {
            if (!starts.TryGetValue(index, out hkQsTransformf original)) continue;
            hkQsTransformf* bone = AccessBone(pose, index);
            if (bone != null) *bone = original;
            touched.Remove(index);
        }
    }

    private static bool TryGetReferenceModelTransform(HavokPose* pose, int boneIndex,
        out Vector3 modelPosition, out Quaternion modelRotation)
    {
        modelPosition = Vector3.Zero;
        modelRotation = Quaternion.Identity;
        if (pose == null || pose->Skeleton == null || boneIndex < 0)
            return false;

        var skeleton = pose->Skeleton;
        var parents = skeleton->ParentIndices;
        var reference = skeleton->ReferencePose;
        int count = Math.Min(skeleton->Bones.Length, Math.Min(parents.Length, reference.Length));
        if (boneIndex >= count || reference.Data == null || parents.Data == null)
            return false;

        // Build only this bone's ancestry on the stack; normal player skeletons are far below
        // this depth. No per-frame heap allocation is needed for the four held limbs.
        Span<int> chain = stackalloc int[256];
        int depth = 0;
        int current = boneIndex;
        while (current >= 0 && depth < chain.Length)
        {
            if (current >= count) return false;
            chain[depth++] = current;
            current = parents[current];
        }
        if (current >= 0 || depth == 0) return false;

        Vector3 position = Vector3.Zero;
        Vector3 accumulatedScale = Vector3.One;
        Quaternion rotation = Quaternion.Identity;
        for (int i = depth - 1; i >= 0; i--)
        {
            hkQsTransformf local = reference.Data[chain[i]];
            Vector3 localTranslation = new(local.Translation.X, local.Translation.Y, local.Translation.Z);
            Vector3 localScale = new(local.Scale.X, local.Scale.Y, local.Scale.Z);
            Quaternion localRotation = ReadRotation(local);
            position += Vector3.Transform(localTranslation * accumulatedScale, rotation);
            // System.Numerics uses parent * local for a composed model-space rotation.
            // This matches SlappyGrabby's reference-model turn accumulation.
            rotation = Quaternion.Normalize(rotation * localRotation);
            accumulatedScale *= localScale;
        }

        if (!IsFinite(position) || !float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
            || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)
            || rotation.LengthSquared() < 1e-8f)
            return false;

        modelPosition = position;
        modelRotation = Quaternion.Normalize(rotation);
        return true;
    }

    private static Quaternion ReadRotation(hkQsTransformf transform)
    {
        var rotation = new Quaternion(transform.Rotation.X, transform.Rotation.Y,
            transform.Rotation.Z, transform.Rotation.W);
        return float.IsFinite(rotation.X) && float.IsFinite(rotation.Y)
            && float.IsFinite(rotation.Z) && float.IsFinite(rotation.W)
            && rotation.LengthSquared() > 1e-8f
            ? Quaternion.Normalize(rotation) : Quaternion.Identity;
    }

    private static void RotateSubtree(
        HavokPose* pose, int root, Vector3 pivot, Quaternion turn, int[] subtree, HashSet<int> touched)
    {
        if (MathF.Abs(turn.W) > 0.999999f && new Vector3(turn.X, turn.Y, turn.Z).LengthSquared() < 1e-10f)
            return;

        foreach (int index in subtree)
        {
            hkQsTransformf* bone = AccessBone(pose, index);
            if (bone == null) continue;

            Vector3 at = new(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
            at = pivot + Vector3.Transform(at - pivot, turn);
            bone->Translation.X = at.X;
            bone->Translation.Y = at.Y;
            bone->Translation.Z = at.Z;

            Quaternion rotation = new(bone->Rotation.X, bone->Rotation.Y, bone->Rotation.Z, bone->Rotation.W);
            rotation = Quaternion.Normalize(turn * rotation);
            bone->Rotation.X = rotation.X;
            bone->Rotation.Y = rotation.Y;
            bone->Rotation.Z = rotation.Z;
            bone->Rotation.W = rotation.W;
            touched.Add(index);
        }
    }

    private int[] GetSubtree(HavokPose* pose, int root)
    {
        if (pose == null || pose->Skeleton == null || root < 0)
            return Array.Empty<int>();
        if (_subtreeCache.TryGetValue(root, out int[]? cached))
            return cached;

        int[] subtree = BuildSubtree(pose, root);
        _subtreeCache[root] = subtree;
        return subtree;
    }

    private Dictionary<string, int> GetBodyBoneMap(HavokPose* pose)
    {
        nint skeletonAddress = pose != null ? (nint)pose->Skeleton : 0;
        if (skeletonAddress == 0)
            return _bodyBoneMap;
        if (_boneMapSkeletonAddress == skeletonAddress && _bodyBoneMap.Count > 0)
            return _bodyBoneMap;

        _bodyBoneMap.Clear();
        _subtreeCache.Clear();
        int count = Math.Min(pose->Skeleton->Bones.Length, 2048);
        for (int i = 0; i < count; i++)
        {
            string? name = pose->Skeleton->Bones[i].Name.String;
            if (!string.IsNullOrWhiteSpace(name) && !_bodyBoneMap.ContainsKey(name))
                _bodyBoneMap.Add(name, i);
        }
        _boneMapSkeletonAddress = skeletonAddress;
        return _bodyBoneMap;
    }

    private static int[] BuildSubtree(HavokPose* pose, int root)
    {
        if (pose == null || pose->Skeleton == null || root < 0) return Array.Empty<int>();
        var parents = pose->Skeleton->ParentIndices;
        int count = Math.Min(pose->Skeleton->Bones.Length, parents.Length);
        if (root >= count) return Array.Empty<int>();

        var included = new bool[count];
        included[root] = true;
        var result = new List<int> { root };
        // Havok skeletons store parents before children. Repeat until stable as a guard against
        // unusual ordering in a modified skeleton.
        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < count; i++)
            {
                if (included[i]) continue;
                int parent = parents[i];
                if (parent < 0 || parent >= count || !included[parent]) continue;
                included[i] = true;
                result.Add(i);
                changed = true;
            }
        } while (changed);
        return result.ToArray();
    }

    private static bool IsDescendant(HavokPose* pose, int parent, int candidate)
    {
        if (pose == null || pose->Skeleton == null) return false;
        var parents = pose->Skeleton->ParentIndices;
        int count = Math.Min(pose->Skeleton->Bones.Length, parents.Length);
        if (parent < 0 || candidate < 0 || parent >= count || candidate >= count) return false;
        int current = candidate;
        for (int i = 0; i < count && current >= 0; i++)
        {
            if (current == parent) return true;
            current = parents[current];
        }
        return false;
    }

    private static HavokPose* GetBodyPose(Skeleton* skeleton, nint preferredPoseAddress = 0)
    {
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount <= 0)
            return null;

        var body = &skeleton->PartialSkeletons[0];
        HavokPose* firstSynchronized = null;
        for (int slot = 0; slot < 4; slot++)
        {
            HavokPose* candidate = body->GetHavokPose(slot);
            if (candidate == null || !HasPoseStorage(candidate))
                continue;

            // If the preferred pose still exists, keep it even while it is temporarily unsynced.
            // The caller can restore its journal through AccessBoneModelSpace and wait for sync.
            if (preferredPoseAddress != 0 && (nint)candidate == preferredPoseAddress)
                return candidate;

            if (firstSynchronized == null && candidate->ModelInSync != 0)
                firstSynchronized = candidate;
        }
        return firstSynchronized;
    }

    private static bool HasPoseStorage(HavokPose* pose)
        => pose != null && pose->Skeleton != null
            && pose->Skeleton->Bones.Data != null && pose->Skeleton->Bones.Length > 0
            && pose->Skeleton->ParentIndices.Data != null
            && pose->ModelPose.Data != null && pose->ModelPose.Length >= pose->Skeleton->Bones.Length;

    private void RestoreLastWrites(HavokPose* pose = null)
    {
        if (_lastWrites.Count == 0 && _hungWrites.Count == 0) return;
        if (pose == null)
        {
            var player = _objects.LocalPlayer;
            if (player == null || player.Address == 0) { _lastWrites.Clear(); _hungWrites.Clear(); _lastPoseAddress = 0; return; }
            GameObjectStruct* obj = (GameObjectStruct*)player.Address;
            if (obj == null || obj->DrawObject == null) { _lastWrites.Clear(); _hungWrites.Clear(); _lastPoseAddress = 0; return; }
            CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
            Skeleton* currentSkeleton = characterBase->Skeleton;
            if (player.Address != _lastPlayerAddress || (nint)obj->DrawObject != _lastDrawObjectAddress
                || currentSkeleton == null || (nint)currentSkeleton != _lastSkeletonAddress)
            {
                _lastWrites.Clear();
                _hungWrites.Clear();
                _lastDrawObjectAddress = (nint)obj->DrawObject;
                _lastPoseAddress = 0;
                return;
            }
            RestoreHungWrites(currentSkeleton);
            pose = GetBodyPose(currentSkeleton, _lastPoseAddress);
        }
        if (pose == null) return;
        if (_lastPoseAddress != 0 && _lastPoseAddress != (nint)pose)
        {
            // The old pose slot no longer belongs to this skeleton. Do not write its journal into
            // a replacement slot; the game owns that new pose's starting transforms.
            _lastWrites.Clear();
            _lastPoseAddress = (nint)pose;
            return;
        }
        _lastPoseAddress = (nint)pose;

        foreach (var entry in _lastWrites)
        {
            hkQsTransformf* current = ReadBoneModelSpace(pose, entry.Key);
            if (current == null || !NearlyEqual(*current, entry.Value.Result))
                continue;

            // ReadBoneModelSpace may return the read-only ModelPose entry. Reacquire through the
            // accessor for the actual write so Havok's dirty bookkeeping is updated correctly.
            hkQsTransformf* writable = AccessBone(pose, entry.Key);
            if (writable != null) *writable = entry.Value.Base;
        }
        _lastWrites.Clear();
    }

    private static hkQsTransformf* AccessBone(HavokPose* pose, int index)
    {
        if (pose == null || pose->Skeleton == null || index < 0 || index >= pose->Skeleton->Bones.Length)
            return null;
        return pose->AccessBoneModelSpace(index, HavokPose.PropagateOrNot.DontPropagate);
    }

    private static hkQsTransformf* ReadBoneModelSpace(HavokPose* pose, int index)
    {
        if (pose == null || pose->Skeleton == null || index < 0 || index >= pose->Skeleton->Bones.Length)
            return null;

        // AccessBoneModelSpace is a mutation accessor: it marks the bone as changed. While the
        // model pose is synchronized, read the backing hkArray directly without dirtying it.
        if (pose->ModelInSync != 0 && pose->ModelPose.Data != null && index < pose->ModelPose.Length)
            return &pose->ModelPose.Data[index];

        // Match SlappyGrabby's fallback for the brief unsynchronized window: the accessor is the
        // only available way to obtain the current model-space transform in that state.
        return AccessBone(pose, index);
    }

    private static bool TryReadBonePosition(HavokPose* pose, int index, out Vector3 position)
    {
        position = default;
        hkQsTransformf* bone = ReadBoneModelSpace(pose, index);
        if (bone == null) return false;
        position = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
        return IsFinite(position);
    }

    private static bool TryGetModelToWorld(CharacterBase* characterBase, out Vector3 rootPosition,
        out Quaternion rootRotation, out Vector3 rootScale)
    {
        rootPosition = default;
        rootRotation = Quaternion.Identity;
        rootScale = Vector3.One;
        if (characterBase == null || characterBase->Skeleton == null) return false;

        DrawObject* drawObject = (DrawObject*)characterBase;
        rootPosition = drawObject->Position;
        rootRotation = drawObject->Rotation;
        Vector3 drawScale = drawObject->Scale;
        float factor1 = *((float*)((byte*)characterBase + LivePoseScaleFactor1Offset));
        float factor2 = *((float*)((byte*)characterBase + LivePoseScaleFactor2Offset));
        float factor = factor1 * factor2;
        rootScale = drawScale * factor;

        return IsFinite(rootPosition) && IsFinite(rootScale)
            && rootScale.X > 1e-4f && rootScale.Y > 1e-4f && rootScale.Z > 1e-4f
            && float.IsFinite(rootRotation.X) && float.IsFinite(rootRotation.Y)
            && float.IsFinite(rootRotation.Z) && float.IsFinite(rootRotation.W)
            && float.IsFinite(factor) && factor > 0f && factor <= 8f;
    }

    private static Vector3 ModelToWorld(Vector3 model, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
        => rootPosition + Vector3.Transform(model * rootScale, rootRotation);

    private static Vector3 WorldToModel(Vector3 world, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
    {
        Vector3 rotated = Vector3.Transform(world - rootPosition, Quaternion.Inverse(rootRotation));
        return new Vector3(rotated.X / rootScale.X, rotated.Y / rootScale.Y, rotated.Z / rootScale.Z);
    }

    private static Quaternion FromTo(Vector3 from, Vector3 to, Vector3 preferredAxis = default)
    {
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f)
            return Quaternion.Identity;
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            // A 180-degree turn has infinitely many valid axes. Prefer the IK pole / limb hinge
            // axis so the result stays on the same anatomical bend side instead of choosing an
            // arbitrary world axis that can flip at the singularity.
            Vector3 axis = Vector3.Cross(from, preferredAxis);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(from, Vector3.UnitY);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(from, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-8f) return Quaternion.Identity;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }

    private static Quaternion ClampTurn(Quaternion turn, float maximumRadians)
    {
        if (!float.IsFinite(turn.W) || !float.IsFinite(maximumRadians) || maximumRadians <= 0f)
            return Quaternion.Identity;
        turn = Quaternion.Normalize(turn);
        float angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(turn.W), 0f, 1f));
        if (angle <= maximumRadians || angle < 1e-5f) return turn;
        return Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, turn, maximumRadians / angle));
    }

    private static float GetTurnDegrees(Quaternion turn)
    {
        if (!float.IsFinite(turn.W)) return 0f;
        float angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Normalize(turn).W), 0f, 1f));
        return float.IsFinite(angle) ? angle * (180f / MathF.PI) : 0f;
    }

    private static bool NearlyEqual(hkQsTransformf a, hkQsTransformf b)
    {
        Vector3 atA = new(a.Translation.X, a.Translation.Y, a.Translation.Z);
        Vector3 atB = new(b.Translation.X, b.Translation.Y, b.Translation.Z);
        Vector3 scaleA = new(a.Scale.X, a.Scale.Y, a.Scale.Z);
        Vector3 scaleB = new(b.Scale.X, b.Scale.Y, b.Scale.Z);
        Quaternion rotA = new(a.Rotation.X, a.Rotation.Y, a.Rotation.Z, a.Rotation.W);
        Quaternion rotB = new(b.Rotation.X, b.Rotation.Y, b.Rotation.Z, b.Rotation.W);
        if (Vector3.DistanceSquared(atA, atB) > 1e-8f || Vector3.DistanceSquared(scaleA, scaleB) > 1e-8f)
            return false;
        return MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotA), Quaternion.Normalize(rotB))) > 0.99999f;
    }

    private float GetRenderDeltaTime()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long previous = Interlocked.Exchange(ref _lastRenderTicks, now);
        if (previous == 0) return 1f / 60f;
        return Math.Clamp((float)((now - previous) / (double)System.Diagnostics.Stopwatch.Frequency), 0f, 0.05f);
    }

    private static bool IsFinite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearRequests();
        ClearBasePoseSnapshot("Disposed; baseline pose snapshot cleared.");
        lock (_poseLock)
        {
            // Wait for a current render detour to finish before restoring/discarding its pose journal.
            try { _renderHook?.Disable(); } catch { }
            try { RestoreLastWrites(); }
            catch (Exception ex) { _log.Warning(ex, "FPSBooster: could not restore the last visual limb pose during disposal."); }
            try { _renderHook?.Dispose(); } catch { }
            _renderHook = null;
            _lastWrites.Clear();
            _hungWrites.Clear();
            _lastDrawObjectAddress = 0;
            _lastPoseAddress = 0;
        }
        Volatile.Write(ref _status, "Disposed; visual limb-pose hook removed and prior model-space transforms restored where still owned by this test.");
    }
}
