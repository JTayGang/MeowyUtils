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
/// Experimental local-player render pose. The render detour runs after the game has posed the character, then the
/// whole-body suspension (see TentacleVisualLimbPose.Suspension.cs) tugs, lifts or hangs the model-space skeleton by
/// the held forearms and shins. It never writes GameObject.Position, movement state, collision, or physics.
/// </summary>
public sealed unsafe partial class TentacleVisualLimbPose : IDisposable
{
    private const string RenderSignature = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    private const int LivePoseScaleFactor1Offset = 0x2A0;
    private const int LivePoseScaleFactor2Offset = 0x2A4;
    private const int TargetCount = 4;

    /// <summary>One held limb. RootWorld is the tentacle's ground root (drives the pre-lift tug direction).</summary>
    public readonly record struct PoseRequest(bool Active, bool IsForearm, bool IsLeft, Vector3 RootWorld = default);

    private readonly record struct WrittenTransform(hkQsTransformf Base, hkQsTransformf Result);

    private delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);

    private readonly IObjectTable _objects;
    private readonly object _poseLock = new();
    private readonly IGameInteropProvider _interop;
    private readonly ISigScanner _sigScanner;
    private readonly IPluginLog _log;
    private readonly Dictionary<int, WrittenTransform> _lastWrites = new();
    private readonly Dictionary<int, hkQsTransformf> _frameStarts = new();
    private readonly HashSet<int> _frameTouched = new();
    private readonly Dictionary<string, int> _bodyBoneMap = new(StringComparer.OrdinalIgnoreCase);

    private PoseRequest[] _requests = Array.Empty<PoseRequest>();
    private Hook<RenderDelegate>? _renderHook;
    private nint _lastPlayerAddress;
    private nint _lastDrawObjectAddress;
    private nint _lastSkeletonAddress;
    private nint _lastPoseAddress;
    private nint _boneMapSkeletonAddress;
    private long _lastRenderTicks;
    private bool _initializationAttempted;
    private volatile bool _hookFaulted;
    private volatile bool _disposed;
    private long _poseFrames;
    private long _skippedFrames;
    private string _status = "Not initialized; the post-animation pose hook installs when Tentacle Grab starts.";

    public string Status => Volatile.Read(ref _status);
    public bool IsAvailable => _renderHook != null && !_hookFaulted;
    public long PoseFrames => Interlocked.Read(ref _poseFrames);
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    public TentacleVisualLimbPose(IObjectTable objects, IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log)
    {
        _objects = objects;
        _interop = interop;
        _sigScanner = sigScanner;
        _log = log;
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
                ClearPosedSnapshot();
                _hookFaulted = true;
                Volatile.Write(ref _status, "Pose update faulted; the hook has been disabled for safety: " + ex.GetBaseException().Message);
                _log.Warning(ex, "FPSBooster: Tentacle Grab visual limb-pose update failed; disabling its render hook.");
                try { hook.Disable(); } catch { }
            }

            return hook.Original(a1, a2, a3, a4);
        }
    }

    private void ClearPosedSnapshot() => Volatile.Write(ref _posedSnapshot, null);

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
            ClearPosedSnapshot();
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
            ClearPosedSnapshot();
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
            ClearPosedSnapshot();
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
            _bodyBoneMap.Clear();
            _boneMapSkeletonAddress = 0;
            ResetSuspension();
            ClearPosedSnapshot();
            _lastPlayerAddress = player.Address;
            _lastDrawObjectAddress = drawObjectAddress;
            _lastSkeletonAddress = (nint)skeleton;
        }

        HavokPose* pose = GetBodyPose(skeleton, _lastPoseAddress);
        if (pose == null || pose->Skeleton == null
            || pose->Skeleton->Bones.Data == null || pose->Skeleton->ParentIndices.Data == null
            || pose->ModelPose.Data == null || pose->ModelPose.Length < pose->Skeleton->Bones.Length)
        {
            ClearPosedSnapshot();
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Body Havok model-pose storage is unavailable; skipped this render frame.");
            return;
        }

        // A character can expose several partial Havok pose slots. Keep using the same slot while
        // the write journal is live; never restore one slot's bone indices into another slot.
        if (_lastPoseAddress != 0 && _lastPoseAddress != (nint)pose)
            _lastWrites.Clear();
        _lastPoseAddress = (nint)pose;

        // Restore our previous render's transforms even if this pose is currently marked unsynced.
        // ReadBoneModelSpace mirrors SlappyGrabby's read strategy: peek ModelPose while synchronized,
        // and use AccessBoneModelSpace only as the necessary unsynchronized fallback.
        RestoreLastWrites(pose);
        RestoreHungWrites(skeleton);
        if (pose->ModelInSync == 0)
        {
            ClearPosedSnapshot();
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "Body Havok model pose is not in sync yet; prior owned transforms were restored where possible.");
            return;
        }

        if (!TryGetModelToWorld(characterBase, out Vector3 rootPosition, out Quaternion rootRotation, out Vector3 rootScale))
        {
            ClearPosedSnapshot();
            Interlocked.Increment(ref _skippedFrames);
            Volatile.Write(ref _status, "DrawObject transform/scale invalid; body posing skipped this frame.");
            return;
        }

        Dictionary<string, int> boneMap = GetBodyBoneMap(pose);
        ApplySuspension(player.Address, drawObjectAddress, skeleton, pose, boneMap,
            rootPosition, rootRotation, rootScale, Volatile.Read(ref _requests), GetRenderDeltaTime());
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

    private Dictionary<string, int> GetBodyBoneMap(HavokPose* pose)
    {
        nint skeletonAddress = pose != null ? (nint)pose->Skeleton : 0;
        if (skeletonAddress == 0)
            return _bodyBoneMap;
        if (_boneMapSkeletonAddress == skeletonAddress && _bodyBoneMap.Count > 0)
            return _bodyBoneMap;

        _bodyBoneMap.Clear();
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
        ClearPosedSnapshot();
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
