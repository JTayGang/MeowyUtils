using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace FPSBooster;

/// Experimental local-player render pose. The render detour runs after the game has posed the character, then the whole-body suspension (below) tugs, lifts or hangs the model-space skeleton by the held forearms and shins. It never writes GameObject.Position, movement state, collision, or physics.
public sealed unsafe class TentacleVisualLimbPose : IDisposable, IHeldBody
{
    const string RenderSignature = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    const int LivePoseScaleFactor1Offset = 0x2A0;
    const int LivePoseScaleFactor2Offset = 0x2A4;
    const int TargetCount = 4;

    /// One held limb. RootWorld is the tentacle's ground root (drives the pre-lift tug direction).
    public readonly record struct PoseRequest(bool Active, bool IsForearm, bool IsLeft, Vector3 RootWorld = default);

    readonly record struct WrittenTransform(hkQsTransformf Base, hkQsTransformf Result);

    delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);

    readonly IObjectTable _objects;
    readonly object _poseLock = new();
    readonly IGameInteropProvider _interop;
    readonly ISigScanner _sigScanner;
    readonly IPluginLog _log;
    readonly Dictionary<int, WrittenTransform> _lastWrites = new();
    readonly Dictionary<int, hkQsTransformf> _frameStarts = new();
    readonly HashSet<int> _frameTouched = new();
    readonly Dictionary<string, int> _bodyBoneMap = new(StringComparer.OrdinalIgnoreCase);

    // SetRequests copies into an owned immutable snapshot; callers may safely reuse their input buffers.
    PoseRequest[] _requests = Array.Empty<PoseRequest>();
    Hook<RenderDelegate>? _renderHook;
    nint _lastPlayerAddress;
    nint _lastDrawObjectAddress;
    nint _lastSkeletonAddress;
    nint _lastPoseAddress;
    nint _boneMapSkeletonAddress;
    long _lastRenderTicks;
    bool _initializationAttempted;
    volatile bool _hookFaulted;
    volatile bool _disposed;
    long _poseFrames;
    long _skippedFrames;
    string _status = "Not initialized; the post-animation pose hook installs when Tentacle Grab starts.";

    public string Status => Volatile.Read(ref _status);
    public bool IsAvailable => _renderHook != null && !_hookFaulted;
    public long PoseFrames => Interlocked.Read(ref _poseFrames);
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    public TentacleVisualLimbPose(IObjectTable objects, IGameInteropProvider interop, ISigScanner sigScanner, IPluginLog log, IDataManager data)
    {
        _skinReader = new TentacleSkinReader(data, log);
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

    /// Publishes an immutable request snapshot. The caller may reuse or mutate its input array after this call.
    public void SetRequests(PoseRequest[] requests)
    {
        if (_disposed) return;
        if (requests == null || requests.Length == 0)
        {
            Volatile.Write(ref _requests, Array.Empty<PoseRequest>());
            return;
        }

        // The render hook reads this snapshot on another thread. Take ownership so a caller's
        // reusable frame buffer cannot be cleared or rewritten while the hook is consuming it.
        var copy = new PoseRequest[TargetCount];
        Array.Copy(requests, copy, Math.Min(requests.Length, TargetCount));
        Volatile.Write(ref _requests, copy);
    }

    readonly TentacleSkinReader _skinReader;
    volatile TailSettings _tail = new();
    TentacleModelPose? _sBind;
    SkinShape? _sRounded;
    SkinContact? _sContact;
    HandPose? _sHands;
    TailSim? _sTail;
    string?[] _sNames = Array.Empty<string?>();
    Vector3[] _sScales = Array.Empty<Vector3>();
    string? _shareJson;
    readonly PoseShareSchedule _shareSchedule = new();
    // The tail on its own, while nothing is holding the character.
    TentacleModelPose? _idlePose;
    TailSim? _idleTail;
    nint _idleSkeleton;

    volatile string _extrasFault = "";

    /// Why hands, skin contact, tail or sharing were switched off, if one of them failed; posing itself carries on.
    public string ExtrasFault => _extrasFault;
    public void SetTail(TailSettings settings) => _tail = settings;
    /// The settled pose in LivePose's form, or null when nothing should be shared.
    public string? SharePose => Volatile.Read(ref _shareJson);
    public string SkinStatus => _skinReader.Status;
    float _drawOffset, _skinMoved, _skinBend;
    string _skinDeepest = "nothing";
    public string SkinModels => _skinReader.Models;
    /// How far the model is drawn from the ground, and how far skin contact last moved the body.
    public string GroundStatus => $"model drawn {_drawOffset * 100f:+0.0;-0.0;0.0} cm from the ground, skin contact moved the body {_skinMoved * 100f:+0.0;-0.0;0.0} cm and bent the back {_skinBend * 180f / PI:+0;-0;0}°, deepest before {_skinDeepest}";

    public void ClearRequests() => Volatile.Write(ref _requests, Array.Empty<PoseRequest>());

    nint OnRender(nint a1, nint a2, nint a3, int a4)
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
                ClearRequests();
                ClearPosedSnapshot();
                _hookFaulted = true;
                Volatile.Write(ref _status, "Pose update faulted; the hook has been disabled for safety: " + ex.GetBaseException().Message);
                _log.Warning(ex, "FPSBooster: Tentacle Grab visual limb-pose update failed; disabling its render hook.");
                try { hook.Disable(); } catch { }
            }

            return hook.Original(a1, a2, a3, a4);
        }
    }

    void ApplyVisualPose()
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
        float groundY = TentacleMath.GroundHeight(rootPosition.Y, player.Position.Y);
        ApplySuspension(player.Address, drawObjectAddress, skeleton, pose, boneMap,
            rootPosition, rootRotation, rootScale, groundY, Volatile.Read(ref _requests), GetRenderDeltaTime());
    }

    static bool TryGetReferenceModelTransform(HavokPose* pose, int boneIndex,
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

        if (!TentaclePoseMath.IsFinite(position) || !TentaclePoseMath.IsFinite(rotation)
            || rotation.LengthSquared() < 1e-8f)
            return false;

        modelPosition = position;
        modelRotation = Quaternion.Normalize(rotation);
        return true;
    }

    static Quaternion ReadRotation(hkQsTransformf transform)
    {
        var rotation = new Quaternion(transform.Rotation.X, transform.Rotation.Y,
            transform.Rotation.Z, transform.Rotation.W);
        return TentaclePoseMath.IsFinite(rotation) && rotation.LengthSquared() > 1e-8f
            ? Quaternion.Normalize(rotation) : Quaternion.Identity;
    }

    Dictionary<string, int> GetBodyBoneMap(HavokPose* pose)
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

    static HavokPose* GetBodyPose(Skeleton* skeleton, nint preferredPoseAddress = 0)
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

    static bool HasPoseStorage(HavokPose* pose)
        => pose != null && pose->Skeleton != null
            && pose->Skeleton->Bones.Data != null && pose->Skeleton->Bones.Length > 0
            && pose->Skeleton->ParentIndices.Data != null
            && pose->ModelPose.Data != null && pose->ModelPose.Length >= pose->Skeleton->Bones.Length;

    void RestoreLastWrites(HavokPose* pose = null)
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

    static hkQsTransformf* AccessBone(HavokPose* pose, int index)
    {
        if (pose == null || pose->Skeleton == null || index < 0 || index >= pose->Skeleton->Bones.Length)
            return null;
        return pose->AccessBoneModelSpace(index, HavokPose.PropagateOrNot.DontPropagate);
    }

    static hkQsTransformf* ReadBoneModelSpace(HavokPose* pose, int index)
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

    static bool TryReadBonePosition(HavokPose* pose, int index, out Vector3 position)
    {
        position = default;
        hkQsTransformf* bone = ReadBoneModelSpace(pose, index);
        if (bone == null) return false;
        position = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
        return TentaclePoseMath.IsFinite(position);
    }

    static bool TryGetModelToWorld(CharacterBase* characterBase, out Vector3 rootPosition,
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

        return TentaclePoseMath.IsFinite(rootPosition) && TentaclePoseMath.IsFinite(rootScale)
            && rootScale.X > 1e-4f && rootScale.Y > 1e-4f && rootScale.Z > 1e-4f
            && TentaclePoseMath.IsFinite(rootRotation)
            && float.IsFinite(factor) && factor > 0f && factor <= 8f;
    }

    static Vector3 ModelToWorld(Vector3 model, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
        => rootPosition + Vector3.Transform(model * rootScale, rootRotation);

    static bool NearlyEqual(hkQsTransformf a, hkQsTransformf b)
    {
        Vector3 atA = new(a.Translation.X, a.Translation.Y, a.Translation.Z);
        Vector3 atB = new(b.Translation.X, b.Translation.Y, b.Translation.Z);
        Vector3 scaleA = new(a.Scale.X, a.Scale.Y, a.Scale.Z);
        Vector3 scaleB = new(b.Scale.X, b.Scale.Y, b.Scale.Z);
        Quaternion rotA = new(a.Rotation.X, a.Rotation.Y, a.Rotation.Z, a.Rotation.W);
        Quaternion rotB = new(b.Rotation.X, b.Rotation.Y, b.Rotation.Z, b.Rotation.W);
        if (Vector3.DistanceSquared(atA, atB) > 1e-8f || Vector3.DistanceSquared(scaleA, scaleB) > 1e-8f)
            return false;
        return Abs(Quaternion.Dot(Quaternion.Normalize(rotA), Quaternion.Normalize(rotB))) > 0.99999f;
    }

    float GetRenderDeltaTime()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long previous = Interlocked.Exchange(ref _lastRenderTicks, now);
        if (previous == 0) return 1f / 60f;
        return Math.Clamp((float)((now - previous) / (double)System.Diagnostics.Stopwatch.Frequency), 0f, 0.05f);
    }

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

    // ---- whole-body suspension: reads the animated pose into TentacleModelPose, runs controller -> body solver -> retargeter
    // (all Dalamud-free and unit tested), then writes only the bones that changed through a journaled accessor, so every
    // write is undone before the next frame ----

    /// Tunables the lab hands to the hook. Replace the reference to change them; the hook never mutates it.
    public sealed class SuspensionOptions
    {
        public bool Enabled = true;
        public HoldConfig Hold = new();
        public TentacleSuspensionSettings Solver = new();
        public LegConvention Legs = LegConvention.Auto;
        /// While movement is stopped, keep the drawn body facing the way it was, whatever the character does underneath.
        public bool HoldFacing;
        /// False once the test has stopped: after the body has settled back, the hook stops doing anything at all.
        public bool Running = true;
        /// Keep the body's surface, not just its joints, above the floor; and measure it from the worn models.
        public bool SkinContact = true, MeasureSkin = true;
        public bool FlatHands = true;
        public bool SharePose;
        public float ShareInterval = 15f;
    }

    public sealed record HoldStatus(HoldPhase Phase, float Lift, float Limp, float Blend, bool MovementLocked,
        int Gripped, float[] PinLoad, bool RigOk, string Rig, string Detail, long Frames, ArmPose Arms = ArmPose.Spread);

    /// The limb segments as actually posed this frame (after our own writes), for the tentacles to wrap.
    /// Its storage is reused under _snapshotLock; readers copy only the values they need while holding that lock.
    sealed class PosedSnapshot
    {
        public nint PlayerAddress, DrawObjectAddress, SkeletonAddress, PoseAddress;
        public long TimestampTicks;
        public readonly Vector3[] Start = new Vector3[TargetCount];
        public readonly Vector3[] End = new Vector3[TargetCount];
        public readonly Vector3[] Front = new Vector3[TargetCount];
        public int ValidMask;
        /// Every body joint in world space, indexed by BodyJoint.
        public readonly Vector3[] Joints = new Vector3[TentacleJoints.Count];
    }

    const double HoldStatusIntervalSeconds = 0.10;
    static readonly long HoldStatusIntervalTicks = (long)(System.Diagnostics.Stopwatch.Frequency * HoldStatusIntervalSeconds);

    SuspensionOptions? _suspensionOptions;
    readonly object _snapshotLock = new();
    readonly PosedSnapshot _posedSnapshot = new();
    bool _hasPosedSnapshot;
    HoldStatus? _holdStatus;
    long _nextHoldStatusTicks;
    bool _holdPublishedDetailed;
    TentacleModelPose? _sBaseline, _sWork;
    nint _sSkeleton;
    int _sBoneCount;
    BodyRig? _sRig;
    nint _sRigSkeleton;
    LegConvention _sRigConvention;
    bool _sRigTried;
    string _sRigFailure = string.Empty;
    bool _sWasActive;
    FacingLatch _sFacing;
    long _sFrames;
    readonly TentacleHoldController _controller = new();
    readonly TentacleRagdoll _ragdoll = new();
    TentacleRagdollRig? _sRagdollRig;
    readonly RagdollAnimation _sAnimation = new();
    readonly Vector3[] _sPostedWorld = new Vector3[TentacleJoints.Count];
    readonly float[] _sPinLoad = new float[TargetCount];
    string _sHungReport = string.Empty;
    string _sDetail = string.Empty;
    HoldPhase _sDetailPhase;

    // Face, hair, ears and hats are separate partial skeletons hung on body bones; their writes are journaled like the body's.
    readonly record struct HungWrite(nint Pose, hkQsTransformf Base, hkQsTransformf Result);
    readonly Dictionary<(int Partial, int Bone), HungWrite> _hungWrites = new();
    hkQsTransformf[] _hungScratch = new hkQsTransformf[256];

    public void SetSuspensionOptions(SuspensionOptions? options) => Volatile.Write(ref _suspensionOptions, options);

    readonly HeldBodyInputs _inputs = new();
    readonly SuspensionHold[] _sHolds = new SuspensionHold[TentacleHoldController.HoldCount + HeldBodyInputs.MaxPins];
    volatile bool _bodyHeld;

    public bool IsBodyHeld => _bodyHeld;
    public void Nudge(BodyJoint joint, Vector3 velocity) => _inputs.Nudge(joint, velocity);
    public bool SetPin(string key, BodyJoint joint, Vector3 world, float grip) => _inputs.SetPin(key, joint, world, grip);
    public void ClearPin(string key) => _inputs.ClearPin(key);

    public HoldStatus? GetHoldStatus() => Volatile.Read(ref _holdStatus);

    /// The limb as posed this frame, including our own pose changes. The wrap follows this, never a stale or unmodified copy.
    public bool TryGetPosedLimb(nint expectedPlayerAddress, bool isForearm, bool isLeft, out WrapLimb limb, out string status)
    {
        limb = default;
        nint snapshotPlayerAddress, snapshotDrawObjectAddress, snapshotSkeletonAddress;
        long snapshotTicks;
        int validMask;
        int index = (isForearm ? 0 : 2) + (isLeft ? 0 : 1);
        Vector3 start, end, front;
        lock (_snapshotLock)
        {
            if (!_hasPosedSnapshot) { status = "waiting for the render hook's posed-limb snapshot"; return false; }
            snapshotPlayerAddress = _posedSnapshot.PlayerAddress;
            snapshotDrawObjectAddress = _posedSnapshot.DrawObjectAddress;
            snapshotSkeletonAddress = _posedSnapshot.SkeletonAddress;
            snapshotTicks = _posedSnapshot.TimestampTicks;
            validMask = _posedSnapshot.ValidMask;
            start = _posedSnapshot.Start[index];
            end = _posedSnapshot.End[index];
            front = _posedSnapshot.Front[index];
        }

        if (expectedPlayerAddress == 0 || snapshotPlayerAddress != expectedPlayerAddress)
        { status = "posed snapshot belongs to a different local-player instance"; return false; }
        var player = _objects.LocalPlayer;
        if (player == null || player.Address != expectedPlayerAddress)
        { status = "local player changed before the posed snapshot could be consumed"; return false; }
        GameObjectStruct* obj = (GameObjectStruct*)expectedPlayerAddress;
        if (obj == null || obj->DrawObject == null || (nint)obj->DrawObject != snapshotDrawObjectAddress)
        { status = "character DrawObject changed; waiting for a matching posed snapshot"; return false; }
        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        if (characterBase->Skeleton == null || (nint)characterBase->Skeleton != snapshotSkeletonAddress)
        { status = "character skeleton changed; waiting for a matching posed snapshot"; return false; }
        if (!TentaclePoseMath.IsSnapshotFresh(System.Diagnostics.Stopwatch.GetTimestamp(),
                snapshotTicks, System.Diagnostics.Stopwatch.Frequency, 0.50))
        { status = "posed snapshot is stale; waiting for a fresh render frame"; return false; }

        if ((validMask & (1 << index)) == 0)
        { status = $"the {(isLeft ? "left" : "right")} {(isForearm ? "forearm" : "shin")} is not resolved in the body rig"; return false; }

        limb = new WrapLimb { Start = start, End = end, Front = front };
        status = $"posed limb · sequence {Interlocked.Read(ref _sFrames)}";
        return TentaclePoseMath.IsFinite(limb.Start) && TentaclePoseMath.IsFinite(limb.End) && TentaclePoseMath.IsFinite(limb.Front);
    }

    void ResetSuspension()
    {
        _controller.Reset();
        _ragdoll.Invalidate();
        _hungWrites.Clear();
        _sRig = null;
        _sRagdollRig = null;
        _sRigTried = false;
        _sBaseline = null;
        _sWork = null;
        _sBind = null;
        _sTail?.Reset();
        _sTail = null;
        _skinReader.Forget();
        _sSkeleton = 0;
        _sBoneCount = 0;
        _sWasActive = false;
        _sFacing.Reset();
        _inputs.Clear();
        _bodyHeld = false;
        _sDeclinedReason = null;
        ClearPosedSnapshot();
        Volatile.Write(ref _holdStatus, null);
        _nextHoldStatusTicks = 0;
        _holdPublishedDetailed = false;
    }

    string? _sDeclinedReason;

    /// The suspension cannot run on this skeleton: leave the animation alone and say why (once, not every frame).
    void Decline(string reason)
    {
        if (_sDeclinedReason != reason)
        {
            _sDeclinedReason = reason;
            _sDeclinedStatus = "The character is left in its animation pose: " + reason;
            Volatile.Write(ref _holdStatus, FailureStatus(reason));
            _nextHoldStatusTicks = 0;
            _holdPublishedDetailed = false;
        }
        Volatile.Write(ref _status, _sDeclinedStatus);
    }

    string _sDeclinedStatus = string.Empty;

    /// Runs the suspension for this render frame. When it cannot, the animation pose is left alone and the status says why.
    void ApplySuspension(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton, HavokPose* pose,
        Dictionary<string, int> boneMap, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale, float groundY,
        PoseRequest[] requests, float dt)
    {
        SuspensionOptions? options = Volatile.Read(ref _suspensionOptions);
        bool finished = options is { Running: false } && !_controller.Active;
        if (options == null || !options.Enabled || finished)
        {
            _bodyHeld = false;
            if (_sBaseline != null || HasPosedSnapshot()) ResetSuspension();
            Volatile.Write(ref _status, finished ? "Installed; idle until the test is started again." : "Installed; body posing is off, so the animation pose is untouched.");
            Volatile.Write(ref _shareJson, null);
            _shareSchedule.Reset();
            try { ApplyIdleTail(skeleton, pose, boneMap, rootPosition, rootRotation, rootScale, groundY, dt); }
            catch (Exception ex) { FailExtras(ex); }
            return;
        }

        int count = pose->Skeleton->Bones.Length;
        if (count <= 0 || count > 4096) return;
        if (_sBaseline == null || _sWork == null || _sSkeleton != (nint)pose->Skeleton || _sBoneCount != count)
        {
            var parents = new int[count];
            for (int i = 0; i < count; i++) parents[i] = pose->Skeleton->ParentIndices[i];
            _sBaseline = new TentacleModelPose(count, parents);
            _sWork = new TentacleModelPose(count, parents);
            _sSkeleton = (nint)pose->Skeleton;
            _sBoneCount = count;
            _sRig = null;
            _sRagdollRig = null;
            _sRigTried = false;
            _controller.Reset();
            _ragdoll.Invalidate();
        }

        // The rotation everything is simulated against: the character's own, or the one it was caught with.
        Quaternion facing = _sFacing.Update(dt, rootRotation, rootPosition,
            options.HoldFacing && (_controller.MovementLocked || _controller.Phase == HoldPhase.Releasing), _controller.Active);

        TentacleModelPose baseline = _sBaseline, work = _sWork;
        for (int i = 0; i < count; i++)
        {
            hkQsTransformf* bone = ReadBoneModelSpace(pose, i);
            if (bone == null) { Decline("a bone's model-space transform is unavailable"); return; }
            baseline.Position[i] = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
            baseline.Rotation[i] = ReadRotation(*bone);
            // Chest size is a scale on the breast bones; the skin has to grow with it.
            if (_sScales.Length != count) _sScales = new Vector3[count];
            Vector3 stretch = new(bone->Scale.X, bone->Scale.Y, bone->Scale.Z);
            _sScales[i] = TentaclePoseMath.IsFinite(stretch) ? Vector3.Clamp(stretch, new Vector3(0.4f), new Vector3(2.5f)) : Vector3.One;
        }

        if (_sRig == null || _sRigSkeleton != _sSkeleton || _sRigConvention != options.Legs)
        {
            if (_sRigTried && _sRigSkeleton == _sSkeleton && _sRigConvention == options.Legs)
            {
                Decline(_sRigFailure);
                return;
            }
            _sRigTried = true;
            _sRigSkeleton = _sSkeleton;
            _sRigConvention = options.Legs;
            // Names by index, so a failure can print the skeleton's real parent structure.
            var boneNames = new string?[count];
            foreach (var entry in boneMap)
                if ((uint)entry.Value < (uint)count) boneNames[entry.Value] = entry.Key;
            if (TentacleBodyRigResolver.TryResolve(baseline, n => boneMap.TryGetValue(n, out int index) ? index : -1,
                    i => boneNames[i] ?? ("#" + i), options.Legs, out BodyRig rig, out string failure))
            {
                _sRig = rig;
                _sRagdollRig = new TentacleRagdollRig(rig, ReadBindPose(pose, rig, baseline));
                _sHungReport = DescribeHungSkeletons(skeleton, boneNames);
                _ragdoll.Invalidate();
                _sNames = boneNames;
                _sBind = ReadWholeBindPose(pose, baseline);
                Func<string, int> find = n => boneMap.TryGetValue(n, out int index) && index < count ? index : -1;
                _sRounded = SkinShape.Rounded(_sBind, find);
                _sContact = new SkinContact(_sBind, find);
                _sHands = new HandPose(_sBind, find);
                _sTail = TailSim.Find(baseline, find);
                _skinReader.Forget();
                _sRigFailure = string.Empty;
            }
            else
            {
                _sRig = null;
                _sRigFailure = failure;
                Decline(failure);
                return;
            }
        }
        BodyRig rigMap = _sRig!;
        TentacleRagdollRig ragdollRig = _sRagdollRig!;

        RagdollAnimation animation = _sAnimation;
        ragdollRig.Sample(baseline, rootPosition, facing, rootScale, animation);
        for (int j = 0; j < TentacleJoints.Count; j++)
            if (!TentaclePoseMath.IsFinite(animation.Joint[j])) { Decline("the animation pose contains a non-finite joint"); return; }
        BodyMetrics metrics = BodyMetrics.FromJoints(animation.Joint);

        // Requests: one per held limb; the controller owns grip, tug, lift and release timing.
        Span<LimbHoldInput> input = stackalloc LimbHoldInput[TentacleHoldController.Limbs];
        Span<Vector3> ends = stackalloc Vector3[TentacleHoldController.Limbs];
        for (int limb = 0; limb < TentacleHoldController.Limbs; limb++)
        {
            BodyJoint joint = TentacleHoldController.JointOf(limb);
            ends[limb] = _sWasActive ? _sPostedWorld[(int)joint] : animation.World(joint);
        }
        for (int slot = 0; slot < requests.Length; slot++)
        {
            PoseRequest request = requests[slot];
            if (!request.Active || !TentaclePoseMath.IsFinite(request.RootWorld)) continue;
            int limb = (request.IsForearm ? 0 : 2) + (request.IsLeft ? 0 : 1);
            input[limb] = new LimbHoldInput { Holding = true, RootWorld = request.RootWorld };
        }

        _controller.Config = options.Hold;
        _controller.Struggle = options.Solver.Struggle;
        Span<Vector3> animated = stackalloc Vector3[TentacleHoldController.Limbs];
        for (int limb = 0; limb < TentacleHoldController.Limbs; limb++) animated[limb] = animation.World(TentacleHoldController.JointOf(limb));
        _drawOffset = rootPosition.Y - groundY;
        // Anchors and floor are measured from the ground itself, not from where the model happens to be drawn.
        _controller.Update(dt, new PlayerFrame { Position = new Vector3(rootPosition.X, groundY, rootPosition.Z), Rotation = facing }, metrics, input, ends, animated);

        bool wrote = false;
        if (_controller.Active)
        {
            _controller.Influence.CopyTo(_ragdoll.Influence);
            _inputs.Deliver(_ragdoll);
            int holds = _inputs.Compose(_controller.Holds, _sHolds);
            _ragdoll.Step(dt, animation, _sHolds.AsSpan(0, holds), groundY, _controller.LimpScale, options.Solver);
            work.CopyTransformsFrom(baseline);
            float miss = ragdollRig.Apply(work, baseline, _ragdoll, animation, rootRotation, rootScale, _controller.BlendWeight,
                options.Solver.ShoulderHelper, facing, options.Solver.KneeBoneShare);
            try { FinishPose((CharacterBase*)drawObjectAddress, boneMap, work, options, metrics, rootPosition, rootRotation, rootScale, groundY, dt); }
            catch (Exception ex) { FailExtras(ex); }
            wrote = WriteSuspensionPose(pose, work);
            if (wrote)
            {
                int hung = FollowHungSkeletons(skeleton, baseline, work);
                for (int j = 0; j < TentacleJoints.Count; j++)
                    _sPostedWorld[j] = ModelToWorld(work.Position[rigMap.Bone[j]], rootPosition, rootRotation, rootScale);
                for (int limb = 0; limb < TargetCount; limb++)
                    _sPinLoad[limb] = _ragdoll.PinLoad[(int)TentacleHoldController.JointOf(limb)];
                // Formatting allocates, so the diagnostic text is refreshed a few times a second only.
                if (_sFrames % 30 == 0 || _sDetailPhase != _controller.Phase || _sDetail.Length == 0)
                {
                    _sDetailPhase = _controller.Phase;
                    _sDetail = $"{_controller.Phase} ({options.Hold.Style}) · pose {_controller.Pose} · simulating {TrackedSegments()}/18 segments · joint gap {_ragdoll.MaxJointGap() * 100f:F1} cm · upper-arm roll L/R {ragdollRig.UpperArmRoll(work, 0):F0}°/{ragdollRig.UpperArmRoll(work, 1):F0}° (arms modelled {ragdollRig.BindArmAngle:F0}° from hanging) · limb miss {miss * rootScale.X * 100f:F1} cm · hung skeletons followed {hung} [{_sHungReport}]";
                    Volatile.Write(ref _status, $"Suspension pose active · {_sDetail} · {_frameTouched.Count} body bones journaled.");
                }
            }
        }
        else
        {
            _inputs.Deliver(null); // nothing to shove
            _ragdoll.Invalidate();
            Array.Clear(_sPinLoad);
        }
        _bodyHeld = wrote;
        if (!wrote)
        {
            work.CopyTransformsFrom(baseline);
            for (int j = 0; j < TentacleJoints.Count; j++) _sPostedWorld[j] = animation.Joint[j] + animation.Origin;
            if (_sWasActive || _sFrames % 30 == 0)
            {
                _sDetail = string.Empty;
                Volatile.Write(ref _status, "Suspension pipeline idle; the animation pose is untouched.");
            }
        }
        _sWasActive = wrote;
        try { UpdateShare(options, wrote, baseline, work, dt); }
        catch (Exception ex) { FailExtras(ex); }

        PublishPosedSnapshot(playerAddress, drawObjectAddress, skeleton, pose, rigMap, baseline, work, rootPosition, rootRotation, rootScale);
        PublishHoldStatus(true, wrote ? _sDetail : null);
        Interlocked.Increment(ref _sFrames);
        if (wrote) Interlocked.Increment(ref _poseFrames);
        _sDeclinedReason = null;
    }

    /// Segments the solver is simulating to any degree right now; fewer than 18 means part of the body is playing its animation.
    int TrackedSegments()
    {
        int n = 0;
        foreach (float influence in _controller.Influence) if (influence > 0.01f) n++;
        return n;
    }

    /// The skeleton's bind pose for the rig bones; anatomical joint axes come from it, not from the animation.
    static TentacleModelPose ReadBindPose(HavokPose* pose, BodyRig rig, TentacleModelPose animated)
    {
        TentacleModelPose bind = animated.Clone();
        foreach (int bone in rig.Bone)
        {
            if (!TryGetReferenceModelTransform(pose, bone, out Vector3 position, out Quaternion rotation))
                return animated.Clone();
            bind.Position[bone] = position;
            bind.Rotation[bone] = rotation;
        }
        return bind;
    }

    /// What is done to the solved pose before it is written: hands laid flat, the skin kept out of the floor, the tail swung.
    void FinishPose(CharacterBase* character, Dictionary<string, int> boneMap, TentacleModelPose work, SuspensionOptions options,
        BodyMetrics metrics, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale, float groundY, float dt)
    {
        if (_sBind == null || _sRounded == null || _sContact == null || _extrasFault.Length > 0) return;
        // Faded with the hold, so that a standing body is left exactly as it was animated.
        float gate = _controller.BlendWeight * TentaclePoseMath.SmoothStep(0f, 0.5f, _controller.Lift);
        // The ground in model space: below zero when the model is drawn raised, as with heels.
        float floor = (groundY - rootPosition.Y) / Math.Max(0.1f, rootScale.Y);
        _skinMoved = 0f;

        if (options.FlatHands && _sHands != null && options.Hold.Style == HoldStyle.PinToGround)
        {
            LiftPose held = _controller.Pose;
            bool palmsDown = held.Kind != LiftArchetype.OnBack || held.Ground is GroundShape.HandsAndKnees or GroundShape.TorsoRaised;
            _sHands.Apply(work, floor, gate, palmsDown, metrics.Scale / Math.Max(0.1f, rootScale.Y), Math.Clamp(dt, 0.001f, 0.1f));
        }
        else _sHands?.Reset();

        if (options.SkinContact)
        {
            if (options.MeasureSkin && _sFrames % 60 == 0) _skinReader.Look(character, _sBind, boneMap, _sRounded, (int)_sSkeleton);
            SkinShape shape = options.MeasureSkin ? _skinReader.Shape ?? _sRounded : _sRounded;
            // A shape measured for an earlier skeleton does not fit this one.
            if (shape.Points.Length != work.Count) shape = _sRounded;
            int tied = (_controller.Holds[0].Active && _controller.Holds[0].TiedToBack ? 1 : 0)
                | (_controller.Holds[1].Active && _controller.Holds[1].TiedToBack ? 2 : 0);
            _sContact.BoneScales = _sScales;
            // Lying shapes rest the chest and face on the floor as well as the hips; the others hold them up on purpose.
            bool lying = _controller.Pose.Ground is GroundShape.Flat or GroundShape.LegsRaised or GroundShape.HipsRaised;
            float settle = options.Hold.Style == HoldStyle.PinToGround ? TentaclePoseMath.SmoothStep(0.85f, 1f, _controller.Lift) : 0f;
            _sContact.Resolve(work, shape, floor, gate, settle, tied, lying,
                _controller.Heave / Math.Max(0.1f, rootScale.Y));
            _skinMoved = _sContact.LastLift;
            _skinBend = _sContact.LastBend;
            int deepest = _sContact.DeepestBone;
            _skinDeepest = deepest >= 0 && deepest < _sNames.Length ? $"{_sNames[deepest]} {_sContact.DeepestDepth * 100f:F1} cm" : "nothing";
        }

        TailSettings tail = _tail;
        if (tail.Enabled && _sTail != null) SwingTail(_sTail, work, boneMap, tail, rootPosition, rootRotation, rootScale, groundY, dt);
        else _sTail?.Reset();
    }

    static void SwingTail(TailSim sim, TentacleModelPose pose, Dictionary<string, int> boneMap, TailSettings settings,
        Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale, float groundY, float dt)
    {
        Vector3 World(Vector3 model) => ModelToWorld(model, rootPosition, rootRotation, rootScale);
        Quaternion back = Quaternion.Inverse(rootRotation);
        Vector3 Model(Vector3 world) => Vector3.Transform(world - rootPosition, back) / rootScale;

        // The tail goes round the legs.
        Span<(Vector3, Vector3, float)> capsules = stackalloc (Vector3, Vector3, float)[4];
        int n = 0;
        foreach (string s in new[] { "_l", "_r" })
        {
            if (!boneMap.TryGetValue("j_asi_a" + s, out int hip) || !boneMap.TryGetValue("j_asi_c" + s, out int knee)
                || !boneMap.TryGetValue("j_asi_d" + s, out int ankle) || Math.Max(hip, Math.Max(knee, ankle)) >= pose.Count)
                continue;
            capsules[n++] = (World(pose.Position[hip]), World(pose.Position[knee]), 0.08f * rootScale.Y);
            capsules[n++] = (World(pose.Position[knee]), World(pose.Position[ankle]), 0.055f * rootScale.Y);
        }

        sim.Step(pose, World, Model, groundY, dt, settings, capsules[..n]);
    }

    void ApplyIdleTail(Skeleton* skeleton, HavokPose* pose, Dictionary<string, int> boneMap, Vector3 rootPosition,
        Quaternion rootRotation, Vector3 rootScale, float groundY, float dt)
    {
        TailSettings settings = _tail;
        int count = pose->Skeleton->Bones.Length;
        if (_extrasFault.Length > 0 || !settings.Enabled || !settings.Always || count <= 0 || count > 4096)
        {
            _idleTail?.Reset();
            return;
        }

        if (_idlePose == null || _idleSkeleton != (nint)pose->Skeleton || _idlePose.Count != count)
        {
            var parents = new int[count];
            for (int i = 0; i < count; i++) parents[i] = pose->Skeleton->ParentIndices[i];
            _idlePose = new TentacleModelPose(count, parents);
            _idleSkeleton = (nint)pose->Skeleton;
            _idleTail = null;
        }

        for (int i = 0; i < count; i++)
        {
            hkQsTransformf* bone = ReadBoneModelSpace(pose, i);
            if (bone == null) return;
            _idlePose.Position[i] = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
            _idlePose.Rotation[i] = ReadRotation(*bone);
        }
        _idlePose.ClearDirty();
        _idleTail ??= TailSim.Find(_idlePose, n => boneMap.TryGetValue(n, out int index) && index < count ? index : -1);
        if (_idleTail == null) return;
        SwingTail(_idleTail, _idlePose, boneMap, settings, rootPosition, rootRotation, rootScale, groundY, dt);
        WriteSuspensionPose(pose, _idlePose);
    }

    void UpdateShare(SuspensionOptions options, bool wrote, TentacleModelPose baseline, TentacleModelPose work, float dt)
    {
        if (!options.SharePose)
        {
            _shareSchedule.Reset();
        }
        else
        {
            _shareSchedule.Tick(dt, options.ShareInterval, wrote && _controller.Phase != HoldPhase.Releasing,
                _controller.Lift >= 0.95f, _controller.Repositioning, _controller.Heave <= 0.005f, baseline, work, _sNames);
        }

        Volatile.Write(ref _shareJson, _shareSchedule.Current);
    }

    void FailExtras(Exception ex)
    {
        _extrasFault = ex.GetBaseException().Message;
        Volatile.Write(ref _shareJson, null);
        _log.Warning(ex, "FPSBooster: a finishing step (hands, skin, tail or sharing) failed and was switched off.");
    }

    /// The reference pose of every bone, for measuring skin and straightening fingers. A bone without one keeps its animation.
    static TentacleModelPose ReadWholeBindPose(HavokPose* pose, TentacleModelPose animated)
    {
        TentacleModelPose bind = animated.Clone();
        for (int bone = 0; bone < bind.Count; bone++)
            if (TryGetReferenceModelTransform(pose, bone, out Vector3 position, out Quaternion rotation))
            {
                bind.Position[bone] = position;
                bind.Rotation[bone] = rotation;
            }
        return bind;
    }

    static string DescribeHungSkeletons(Skeleton* skeleton, string?[] bodyNames)
    {
        var parts = new List<string>();
        for (int p = 1; p < skeleton->PartialSkeletonCount && p < 32; p++)
        {
            int on = skeleton->PartialSkeletons[p].ConnectedParentBoneIndex;
            HavokPose* hung = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if (hung == null || hung->Skeleton == null) continue;
            string name = (uint)on < (uint)bodyNames.Length ? bodyNames[on] ?? ("#" + on) : "none";
            parts.Add($"#{p} on {name}, {hung->Skeleton->Bones.Length} bones");
        }
        return parts.Count == 0 ? "no partials" : string.Join("; ", parts);
    }

    int FollowHungSkeletons(Skeleton* skeleton, TentacleModelPose baseline, TentacleModelPose work)
    {
        int followed = 0;
        for (int p = 1; p < skeleton->PartialSkeletonCount && p < 32; p++)
        {
            int on = skeleton->PartialSkeletons[p].ConnectedParentBoneIndex;
            if ((uint)on >= (uint)work.Count || !work.Dirty[on]) continue;
            HavokPose* hung = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if (hung == null || !HasPoseStorage(hung)) continue;
            int count = hung->Skeleton->Bones.Length;
            if (count <= 0 || count > 4096) continue;
            if (_hungScratch.Length < count) _hungScratch = new hkQsTransformf[count];

            // Read everything first: writing a parent must not change what a child reads back.
            bool readable = true;
            for (int i = 0; i < count && readable; i++)
            {
                hkQsTransformf* bone = ReadBoneModelSpace(hung, i);
                if (bone == null) readable = false;
                else _hungScratch[i] = *bone;
            }
            if (!readable) continue;

            for (int i = 0; i < count; i++)
            {
                hkQsTransformf before = _hungScratch[i], after = before;
                var position = new Vector3(before.Translation.X, before.Translation.Y, before.Translation.Z);
                Quaternion rotation = ReadRotation(before);
                TentacleRagdollRig.Follow(baseline.Position[on], baseline.Rotation[on], work.Position[on], work.Rotation[on],
                    ref position, ref rotation);
                if (!TentaclePoseMath.IsFinite(position) || !TentaclePoseMath.IsFinite(rotation)) continue;
                after.Translation.X = position.X; after.Translation.Y = position.Y; after.Translation.Z = position.Z;
                after.Rotation.X = rotation.X; after.Rotation.Y = rotation.Y; after.Rotation.Z = rotation.Z; after.Rotation.W = rotation.W;
                hkQsTransformf* target = AccessBone(hung, i);
                if (target == null) continue;
                *target = after;
                _hungWrites[(p, i)] = new HungWrite((nint)hung, before, after);
            }
            followed++;
        }
        return followed;
    }

    /// Undoes last frame's hung-skeleton writes wherever the game has not already replaced them.
    void RestoreHungWrites(Skeleton* skeleton)
    {
        if (_hungWrites.Count == 0) return;
        if (skeleton != null && skeleton->PartialSkeletons != null)
            foreach (var entry in _hungWrites)
            {
                (int p, int i) = entry.Key;
                if (p >= skeleton->PartialSkeletonCount) continue;
                HavokPose* hung = skeleton->PartialSkeletons[p].GetHavokPose(0);
                if ((nint)hung != entry.Value.Pose || !HasPoseStorage(hung) || i >= hung->Skeleton->Bones.Length) continue;
                hkQsTransformf* current = ReadBoneModelSpace(hung, i);
                if (current == null || !NearlyEqual(*current, entry.Value.Result)) continue;
                hkQsTransformf* writable = AccessBone(hung, i);
                if (writable != null) *writable = entry.Value.Base;
            }
        _hungWrites.Clear();
    }

    /// Writes every changed bone through the journaled accessor. Validates first so a bad frame writes nothing.
    bool WriteSuspensionPose(HavokPose* pose, TentacleModelPose work)
    {
        for (int i = 0; i < work.Count; i++)
        {
            if (!work.Dirty[i]) continue;
            if (!TentaclePoseMath.IsFinite(work.Position[i]) || !TentaclePoseMath.IsFinite(work.Rotation[i])) return false;
        }

        _frameStarts.Clear();
        _frameTouched.Clear();
        try
        {
            for (int i = 0; i < work.Count; i++)
            {
                if (!work.Dirty[i]) continue;
                hkQsTransformf* bone = AccessBone(pose, i);
                if (bone == null) continue;
                if (!_frameStarts.ContainsKey(i)) _frameStarts.Add(i, *bone);
                Vector3 p = work.Position[i];
                Quaternion q = Quaternion.Normalize(work.Rotation[i]);
                bone->Translation.X = p.X; bone->Translation.Y = p.Y; bone->Translation.Z = p.Z;
                bone->Rotation.X = q.X; bone->Rotation.Y = q.Y; bone->Rotation.Z = q.Z; bone->Rotation.W = q.W;
                _frameTouched.Add(i);
            }
        }
        catch
        {
            // Roll this frame's partial writes back before the detour disables itself.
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
        return _frameTouched.Count > 0;
    }

    void PublishPosedSnapshot(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton, HavokPose* pose, BodyRig rig,
        TentacleModelPose baseline, TentacleModelPose work, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
    {
        // Build into stack storage first so the render thread holds the publication lock only while copying the result.
        // Consumers never retain this object: they copy their needed values under the same lock. This is bounded and
        // avoids the reader-lifetime assumptions a lock-free frame ring would require.
        Span<Vector3> starts = stackalloc Vector3[TargetCount];
        Span<Vector3> ends = stackalloc Vector3[TargetCount];
        Span<Vector3> fronts = stackalloc Vector3[TargetCount];
        Span<Vector3> joints = stackalloc Vector3[TentacleJoints.Count];
        starts.Clear();
        ends.Clear();
        fronts.Clear();
        int validMask = 0;

        for (int limb = 0; limb < TargetCount; limb++)
        {
            bool isForearm = limb < 2, isLeft = (limb & 1) == 0;
            int lower = rig[TentacleJoints.SegmentStart(isForearm, isLeft)];
            int end = rig[TentacleJoints.HeldJoint(isForearm, isLeft)];
            Vector3 startModel = work.Position[lower], endModel = work.Position[end];

            // The limb's front-back axis is attached to the lower bone: the animated +Z projected off the segment axis,
            // carried by the rotation the bone has gained since the animation. It therefore follows twist and inversion.
            Vector3 baselineAxis = TentaclePoseMath.NormalizeOr(baseline.Position[end] - baseline.Position[lower], Vector3.UnitY);
            Vector3 front0 = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(Vector3.UnitZ, baselineAxis), Vector3.UnitX);
            Quaternion gained = Quaternion.Normalize(work.Rotation[lower] * Quaternion.Inverse(baseline.Rotation[lower]));
            Vector3 frontWorld = Vector3.Transform(Vector3.Transform(front0, gained), rootRotation);

            Vector3 startWorld = ModelToWorld(startModel, rootPosition, rootRotation, rootScale);
            Vector3 endWorld = ModelToWorld(endModel, rootPosition, rootRotation, rootScale);
            float length = Vector3.Distance(startWorld, endWorld);
            if (!TentaclePoseMath.IsFinite(startWorld) || !TentaclePoseMath.IsFinite(endWorld) || !TentaclePoseMath.IsFinite(frontWorld) || !float.IsFinite(length) || length < 0.07f || length > 1.35f)
                continue;
            starts[limb] = startWorld;
            ends[limb] = endWorld;
            fronts[limb] = frontWorld;
            validMask |= 1 << limb;
        }
        for (int j = 0; j < TentacleJoints.Count; j++)
            joints[j] = ModelToWorld(work.Position[rig.Bone[j]], rootPosition, rootRotation, rootScale);

        lock (_snapshotLock)
        {
            PosedSnapshot snapshot = _posedSnapshot;
            snapshot.PlayerAddress = playerAddress;
            snapshot.DrawObjectAddress = drawObjectAddress;
            snapshot.SkeletonAddress = (nint)skeleton;
            snapshot.PoseAddress = (nint)pose;
            snapshot.TimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            starts.CopyTo(snapshot.Start);
            ends.CopyTo(snapshot.End);
            fronts.CopyTo(snapshot.Front);
            joints.CopyTo(snapshot.Joints);
            snapshot.ValidMask = validMask;
            _hasPosedSnapshot = true;
        }
    }

    /// The posed body's joints in world space; false when the snapshot is missing, stale or another player's.
    public bool TryGetPosedJoints(nint expectedPlayerAddress, Span<Vector3> joints)
    {
        lock (_snapshotLock)
        {
            if (!_hasPosedSnapshot || _posedSnapshot.PlayerAddress != expectedPlayerAddress || joints.Length < TentacleJoints.Count
                || !TentaclePoseMath.IsSnapshotFresh(System.Diagnostics.Stopwatch.GetTimestamp(),
                    _posedSnapshot.TimestampTicks, System.Diagnostics.Stopwatch.Frequency, 0.50))
                return false;
            _posedSnapshot.Joints.CopyTo(joints);
            return true;
        }
    }

    void PublishHoldStatus(bool rigOk, string? detail)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        HoldStatus? previous = Volatile.Read(ref _holdStatus);
        HoldPhase phase = _controller.Phase;
        bool movementLocked = _controller.MovementLocked;
        int gripped = _controller.GrippedCount;
        ArmPose arms = _controller.ArmsInEffect;
        string rig = _sRig?.Report ?? string.Empty;
        bool detailed = detail != null;

        // Keep the diagnostic snapshot current at a stable 10 Hz. Publish state edges immediately so
        // lock/grip/phase changes are never hidden behind the cadence; missed periods are skipped, not replayed.
        bool edgeChanged = previous == null || previous.Phase != phase || previous.MovementLocked != movementLocked
            || previous.Gripped != gripped || previous.RigOk != rigOk || previous.Arms != arms
            || _holdPublishedDetailed != detailed || !string.Equals(previous.Rig, rig, StringComparison.Ordinal)
            || (detail != null && !string.Equals(previous.Detail, detail, StringComparison.Ordinal));
        if (!edgeChanged && _nextHoldStatusTicks != 0 && now < _nextHoldStatusTicks)
            return;

        if (edgeChanged || _nextHoldStatusTicks == 0)
            _nextHoldStatusTicks = now + HoldStatusIntervalTicks;
        else
            _nextHoldStatusTicks += ((now - _nextHoldStatusTicks) / HoldStatusIntervalTicks + 1) * HoldStatusIntervalTicks;

        string publishedDetail = detail ?? phase.ToString();
        // Keep each published load array detached: consumers may retain a status snapshot across frames.
        var loads = new float[TargetCount];
        Array.Copy(_sPinLoad, loads, TargetCount);
        Volatile.Write(ref _holdStatus, new HoldStatus(phase, _controller.Lift, _controller.LimpScale, _controller.BlendWeight,
            movementLocked, gripped, loads, rigOk, rig, publishedDetail, Interlocked.Read(ref _sFrames), arms));
        _holdPublishedDetailed = detailed;
    }

    static HoldStatus FailureStatus(string reason)
        => new(HoldPhase.Idle, 0f, 0f, 0f, false, 0, new float[TargetCount], false, string.Empty, "suspension unavailable: " + reason, 0);

    bool HasPosedSnapshot()
    {
        lock (_snapshotLock) return _hasPosedSnapshot;
    }

    void ClearPosedSnapshot()
    {
        lock (_snapshotLock) _hasPosedSnapshot = false;
    }
}
