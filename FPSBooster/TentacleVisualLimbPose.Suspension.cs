using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace FPSBooster;

/// <summary>
/// Whole-body suspension path of the post-animation pose hook. Reads the animated model-space pose into the pure
/// <see cref="TentacleModelPose"/>, runs controller → body solver → retargeter (all Dalamud-free and unit tested), then writes
/// only the bones that changed back through a journaled accessor, so every write is undone before the next frame.
/// </summary>
public sealed unsafe partial class TentacleVisualLimbPose
{
    /// <summary>Tunables the lab hands to the hook. Replace the reference to change them; the hook never mutates it.</summary>
    public sealed class SuspensionOptions
    {
        public bool Enabled = true;
        public HoldConfig Hold = new();
        public TentacleSuspensionSettings Solver = new();
        public LegConvention Legs = LegConvention.Auto;
    }

    public sealed record HoldStatus(HoldPhase Phase, float Lift, float Limp, float Blend, bool MovementLocked,
        int Gripped, float[] PinLoad, bool RigOk, string Rig, string Detail, long Frames);

    /// <summary>The limb segments as actually posed this frame (after our own writes), for the tentacles to wrap.</summary>
    private sealed class PosedSnapshot
    {
        public readonly nint PlayerAddress, DrawObjectAddress, SkeletonAddress, PoseAddress;
        public readonly long TimestampTicks;
        public readonly Vector3[] Start = new Vector3[TargetCount];
        public readonly Vector3[] End = new Vector3[TargetCount];
        public readonly Vector3[] Front = new Vector3[TargetCount];
        public int ValidMask;

        public PosedSnapshot(nint player, nint drawObject, nint skeleton, nint pose, long ticks)
        {
            PlayerAddress = player; DrawObjectAddress = drawObject; SkeletonAddress = skeleton; PoseAddress = pose; TimestampTicks = ticks;
        }
    }

    private SuspensionOptions? _suspensionOptions;
    private PosedSnapshot? _posedSnapshot;
    private HoldStatus? _holdStatus;
    private TentacleModelPose? _sBaseline, _sWork;
    private nint _sSkeleton;
    private int _sBoneCount;
    private BodyRig? _sRig;
    private nint _sRigSkeleton;
    private LegConvention _sRigConvention;
    private bool _sRigTried;
    private string _sRigFailure = string.Empty;
    private bool _sWasActive;
    private long _sFrames;
    private readonly TentacleHoldController _controller = new();
    private readonly TentacleRagdoll _ragdoll = new();
    private TentacleRagdollRig? _sRagdollRig;
    private readonly RagdollAnimation _sAnimation = new();
    private readonly Vector3[] _sPostedWorld = new Vector3[TentacleJoints.Count];
    private readonly float[] _sPinLoad = new float[TargetCount];
    private string _sHungReport = string.Empty;
    private string _sDetail = string.Empty;
    private HoldPhase _sDetailPhase;

    // Face, hair, ears and hats are separate partial skeletons hung on body bones; their writes are journaled like the body's.
    private readonly record struct HungWrite(nint Pose, hkQsTransformf Base, hkQsTransformf Result);
    private readonly Dictionary<(int Partial, int Bone), HungWrite> _hungWrites = new();
    private hkQsTransformf[] _hungScratch = new hkQsTransformf[256];

    public void SetSuspensionOptions(SuspensionOptions? options) => Volatile.Write(ref _suspensionOptions, options);

    public HoldStatus? GetHoldStatus() => Volatile.Read(ref _holdStatus);

    /// <summary>The limb as posed this frame, including our own pose changes. The wrap follows this, never a stale or unmodified copy.</summary>
    public bool TryGetPosedLimb(nint expectedPlayerAddress, bool isForearm, bool isLeft, out WrapLimb limb, out string status)
    {
        limb = default;
        PosedSnapshot? snapshot = Volatile.Read(ref _posedSnapshot);
        if (snapshot == null) { status = "waiting for the render hook's posed-limb snapshot"; return false; }
        if (expectedPlayerAddress == 0 || snapshot.PlayerAddress != expectedPlayerAddress)
        { status = "posed snapshot belongs to a different local-player instance"; return false; }
        var player = _objects.LocalPlayer;
        if (player == null || player.Address != expectedPlayerAddress)
        { status = "local player changed before the posed snapshot could be consumed"; return false; }
        GameObjectStruct* obj = (GameObjectStruct*)expectedPlayerAddress;
        if (obj == null || obj->DrawObject == null || (nint)obj->DrawObject != snapshot.DrawObjectAddress)
        { status = "character DrawObject changed; waiting for a matching posed snapshot"; return false; }
        CharacterBase* characterBase = (CharacterBase*)obj->DrawObject;
        if (characterBase->Skeleton == null || (nint)characterBase->Skeleton != snapshot.SkeletonAddress)
        { status = "character skeleton changed; waiting for a matching posed snapshot"; return false; }
        if (!TentaclePoseFeedbackMath.IsSnapshotFresh(System.Diagnostics.Stopwatch.GetTimestamp(),
                snapshot.TimestampTicks, System.Diagnostics.Stopwatch.Frequency, 0.50))
        { status = "posed snapshot is stale; waiting for a fresh render frame"; return false; }

        int index = (isForearm ? 0 : 2) + (isLeft ? 0 : 1);
        if ((snapshot.ValidMask & (1 << index)) == 0)
        { status = $"the {(isLeft ? "left" : "right")} {(isForearm ? "forearm" : "shin")} is not resolved in the body rig"; return false; }

        limb = new WrapLimb { Start = snapshot.Start[index], End = snapshot.End[index], Front = snapshot.Front[index] };
        status = $"posed limb · sequence {Interlocked.Read(ref _sFrames)}";
        return IsFinite(limb.Start) && IsFinite(limb.End) && IsFinite(limb.Front);
    }

    private void ResetSuspension()
    {
        _controller.Reset();
        _ragdoll.Invalidate();
        _hungWrites.Clear();
        _sRig = null;
        _sRagdollRig = null;
        _sRigTried = false;
        _sBaseline = null;
        _sWork = null;
        _sSkeleton = 0;
        _sBoneCount = 0;
        _sWasActive = false;
        _sDeclinedReason = null;
        Volatile.Write(ref _posedSnapshot, null);
        Volatile.Write(ref _holdStatus, null);
    }

    private string? _sDeclinedReason;

    /// <summary>The suspension cannot run on this skeleton: leave the animation alone and say why (once, not every frame).</summary>
    private void Decline(string reason)
    {
        if (_sDeclinedReason != reason)
        {
            _sDeclinedReason = reason;
            _sDeclinedStatus = "The character is left in its animation pose: " + reason;
            Volatile.Write(ref _holdStatus, FailureStatus(reason));
        }
        Volatile.Write(ref _status, _sDeclinedStatus);
    }

    private string _sDeclinedStatus = string.Empty;

    /// <summary>Runs the suspension for this render frame. When it cannot, the animation pose is left alone and the status says why.</summary>
    private void ApplySuspension(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton, HavokPose* pose,
        Dictionary<string, int> boneMap, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale,
        PoseRequest[] requests, float dt)
    {
        SuspensionOptions? options = Volatile.Read(ref _suspensionOptions);
        if (options == null || !options.Enabled)
        {
            if (_sBaseline != null || _posedSnapshot != null) ResetSuspension();
            Volatile.Write(ref _status, "Installed; body posing is off, so the animation pose is untouched.");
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

        TentacleModelPose baseline = _sBaseline, work = _sWork;
        for (int i = 0; i < count; i++)
        {
            hkQsTransformf* bone = ReadBoneModelSpace(pose, i);
            if (bone == null) { Decline("a bone's model-space transform is unavailable"); return; }
            baseline.Position[i] = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
            baseline.Rotation[i] = ReadRotation(*bone);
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
        ragdollRig.Sample(baseline, rootPosition, rootRotation, rootScale, animation);
        for (int j = 0; j < TentacleJoints.Count; j++)
            if (!IsFinite(animation.Joint[j])) { Decline("the animation pose contains a non-finite joint"); return; }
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
            if (!request.Active || !IsFinite(request.RootWorld)) continue;
            int limb = (request.IsForearm ? 0 : 2) + (request.IsLeft ? 0 : 1);
            input[limb] = new LimbHoldInput { Holding = true, RootWorld = request.RootWorld };
        }

        _controller.Config = options.Hold;
        Span<Vector3> animated = stackalloc Vector3[TentacleHoldController.Limbs];
        for (int limb = 0; limb < TentacleHoldController.Limbs; limb++) animated[limb] = animation.World(TentacleHoldController.JointOf(limb));
        _controller.Update(dt, new PlayerFrame { Position = rootPosition, Rotation = rootRotation }, metrics, input, ends, animated);

        bool wrote = false;
        if (_controller.Active)
        {
            _controller.Influence.CopyTo(_ragdoll.Influence);
            _ragdoll.Step(dt, animation, _controller.Holds, rootPosition.Y, _controller.LimpScale, options.Solver);
            work.CopyTransformsFrom(baseline);
            float miss = ragdollRig.Apply(work, baseline, _ragdoll, animation, rootRotation, rootScale, _controller.BlendWeight);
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
                    _sDetail = $"{_controller.Phase} ({options.Hold.Style}) · pose {_controller.Pose} · simulating {TrackedSegments()}/18 segments · joint gap {_ragdoll.MaxJointGap() * 100f:F1} cm · limb miss {miss * rootScale.X * 100f:F1} cm · hung skeletons followed {hung} [{_sHungReport}]";
                    Volatile.Write(ref _status, $"Suspension pose active · {_sDetail} · {_frameTouched.Count} body bones journaled.");
                }
            }
        }
        else
        {
            _ragdoll.Invalidate();
            Array.Clear(_sPinLoad);
        }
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

        PublishPosedSnapshot(playerAddress, drawObjectAddress, skeleton, pose, rigMap, baseline, work, rootPosition, rootRotation, rootScale);
        PublishHoldStatus(true, wrote ? _sDetail : _controller.Phase.ToString());
        Interlocked.Increment(ref _sFrames);
        if (wrote) Interlocked.Increment(ref _poseFrames);
        _sDeclinedReason = null;
    }

    /// <summary>Segments the solver is simulating to any degree right now; fewer than 18 means part of the body is playing its animation.</summary>
    private int TrackedSegments()
    {
        int n = 0;
        foreach (float influence in _controller.Influence) if (influence > 0.01f) n++;
        return n;
    }

    /// <summary>The skeleton's bind pose for the rig bones; anatomical joint axes come from it, not from the animation.</summary>
    private static TentacleModelPose ReadBindPose(HavokPose* pose, BodyRig rig, TentacleModelPose animated)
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

    private static string DescribeHungSkeletons(Skeleton* skeleton, string?[] bodyNames)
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

    private int FollowHungSkeletons(Skeleton* skeleton, TentacleModelPose baseline, TentacleModelPose work)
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
                if (!IsFinite(position) || !TentaclePoseMath.IsFinite(rotation)) continue;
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

    /// <summary>Undoes last frame's hung-skeleton writes wherever the game has not already replaced them.</summary>
    private void RestoreHungWrites(Skeleton* skeleton)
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

    /// <summary>Writes every changed bone through the journaled accessor. Validates first so a bad frame writes nothing.</summary>
    private bool WriteSuspensionPose(HavokPose* pose, TentacleModelPose work)
    {
        for (int i = 0; i < work.Count; i++)
        {
            if (!work.Dirty[i]) continue;
            if (!IsFinite(work.Position[i]) || !TentaclePoseMath.IsFinite(work.Rotation[i])) return false;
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

    private void PublishPosedSnapshot(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton, HavokPose* pose, BodyRig rig,
        TentacleModelPose baseline, TentacleModelPose work, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale)
    {
        var snapshot = new PosedSnapshot(playerAddress, drawObjectAddress, (nint)skeleton, (nint)pose,
            System.Diagnostics.Stopwatch.GetTimestamp());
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
            if (!IsFinite(startWorld) || !IsFinite(endWorld) || !IsFinite(frontWorld) || !float.IsFinite(length) || length < 0.07f || length > 1.35f)
                continue;
            snapshot.Start[limb] = startWorld;
            snapshot.End[limb] = endWorld;
            snapshot.Front[limb] = frontWorld;
            snapshot.ValidMask |= 1 << limb;
        }
        Volatile.Write(ref _posedSnapshot, snapshot);
    }

    private void PublishHoldStatus(bool rigOk, string detail)
    {
        var load = new float[TargetCount];
        Array.Copy(_sPinLoad, load, TargetCount);
        Volatile.Write(ref _holdStatus, new HoldStatus(_controller.Phase, _controller.Lift, _controller.LimpScale, _controller.BlendWeight,
            _controller.MovementLocked, _controller.GrippedCount, load, rigOk,
            _sRig?.Report ?? string.Empty, detail, Interlocked.Read(ref _sFrames)));
    }

    private static HoldStatus FailureStatus(string reason)
        => new(HoldPhase.Idle, 0f, 0f, 0f, false, 0, new float[TargetCount], false, string.Empty, "suspension unavailable: " + reason, 0);
}
