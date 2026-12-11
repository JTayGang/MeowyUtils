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
/// only the bones that changed back through the same journaled accessor the legacy limb IK uses.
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

    public sealed record HoldStatus(HoldPhase Phase, float Lift, float Limp, float Blend, float SpeedScale, bool MovementLocked,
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
    private readonly TentacleSuspensionSolver _solver = new();
    private readonly TentacleBodyRetargeter _retargeter = new();
    private readonly Vector3[] _sBaselineWorld = new Vector3[TentacleJoints.Count];
    private readonly Vector3[] _sPostedWorld = new Vector3[TentacleJoints.Count];
    private readonly Vector3[] _sBlendedWorld = new Vector3[TentacleJoints.Count];
    private readonly Vector3[] _sModelJoints = new Vector3[TentacleJoints.Count];
    private readonly float[] _sPinLoad = new float[TargetCount];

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
        _solver.Invalidate();
        _retargeter.Reset();
        _sRig = null;
        _sRigTried = false;
        _sBaseline = null;
        _sWork = null;
        _sSkeleton = 0;
        _sBoneCount = 0;
        _sWasActive = false;
        Volatile.Write(ref _posedSnapshot, null);
    }

    /// <summary>Returns true when the suspension path owned this frame (the legacy per-limb IK must then be skipped).</summary>
    private bool TryApplySuspension(nint playerAddress, nint drawObjectAddress, Skeleton* skeleton, HavokPose* pose,
        Dictionary<string, int> boneMap, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale,
        PoseRequest[] requests, float dt)
    {
        SuspensionOptions? options = Volatile.Read(ref _suspensionOptions);
        if (options == null || !options.Enabled)
        {
            if (_sBaseline != null || _posedSnapshot != null) ResetSuspension();
            return false;
        }

        int count = pose->Skeleton->Bones.Length;
        if (count <= 0 || count > 4096) return false;
        if (_sBaseline == null || _sWork == null || _sSkeleton != (nint)pose->Skeleton || _sBoneCount != count)
        {
            var parents = new int[count];
            for (int i = 0; i < count; i++) parents[i] = pose->Skeleton->ParentIndices[i];
            _sBaseline = new TentacleModelPose(count, parents);
            _sWork = new TentacleModelPose(count, parents);
            _sSkeleton = (nint)pose->Skeleton;
            _sBoneCount = count;
            _sRig = null;
            _sRigTried = false;
            _controller.Reset();
            _solver.Invalidate();
            _retargeter.Reset();
        }

        TentacleModelPose baseline = _sBaseline, work = _sWork;
        for (int i = 0; i < count; i++)
        {
            hkQsTransformf* bone = ReadBoneModelSpace(pose, i);
            if (bone == null) { Volatile.Write(ref _holdStatus, FailureStatus("model-space transform unavailable for a bone")); return false; }
            baseline.Position[i] = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
            baseline.Rotation[i] = ReadRotation(*bone);
        }

        if (_sRig == null || _sRigSkeleton != _sSkeleton || _sRigConvention != options.Legs)
        {
            if (_sRigTried && _sRigSkeleton == _sSkeleton && _sRigConvention == options.Legs)
            {
                Volatile.Write(ref _holdStatus, FailureStatus(_sRigFailure));
                return false;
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
                _sRigFailure = string.Empty;
            }
            else
            {
                _sRig = null;
                _sRigFailure = failure;
                Volatile.Write(ref _holdStatus, FailureStatus(failure));
                return false;
            }
        }
        BodyRig rigMap = _sRig!;

        for (int j = 0; j < TentacleJoints.Count; j++)
        {
            _sBaselineWorld[j] = ModelToWorld(baseline.Position[rigMap.Bone[j]], rootPosition, rootRotation, rootScale);
            if (!IsFinite(_sBaselineWorld[j])) return false;
        }
        BodyMetrics metrics = BodyMetrics.FromJoints(_sBaselineWorld);

        // Requests: one per held limb; the controller owns grip, tug, lift and release timing.
        Span<LimbHoldInput> input = stackalloc LimbHoldInput[TentacleHoldController.Limbs];
        Span<Vector3> ends = stackalloc Vector3[TentacleHoldController.Limbs];
        for (int limb = 0; limb < TentacleHoldController.Limbs; limb++)
        {
            BodyJoint joint = TentacleHoldController.JointOf(limb);
            ends[limb] = _sWasActive ? _sPostedWorld[(int)joint] : _sBaselineWorld[(int)joint];
        }
        for (int slot = 0; slot < requests.Length; slot++)
        {
            PoseRequest request = requests[slot];
            if (!request.Active || !IsFinite(request.RootWorld)) continue;
            int limb = (request.IsForearm ? 0 : 2) + (request.IsLeft ? 0 : 1);
            input[limb] = new LimbHoldInput { Holding = true, RootWorld = request.RootWorld };
        }

        _controller.Config = options.Hold;
        _controller.Update(dt, new PlayerFrame { Position = rootPosition, Rotation = rootRotation }, metrics, input, ends);
        PublishHoldStatus(true, string.Empty);

        bool wrote = false;
        string detail = _controller.Phase.ToString();
        if (_controller.Active)
        {
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, rootRotation);
            _solver.Step(dt, _sBaselineWorld, forward, _controller.Holds, rootPosition.Y, _controller.LimpScale, options.Solver);
            TentacleSuspensionSolver.Blend(_sBaselineWorld, _solver.Solved, _controller.BlendWeight, _sBlendedWorld);
            for (int j = 0; j < TentacleJoints.Count; j++)
                _sModelJoints[j] = WorldToModel(_sBlendedWorld[j], rootPosition, rootRotation, rootScale);

            work.CopyTransformsFrom(baseline);
            TentacleBodyRetargeter.Result result = _retargeter.Apply(work, baseline, rigMap, _sModelJoints, dt);
            if (result.Ok)
            {
                wrote = WriteSuspensionPose(pose, work);
                for (int j = 0; j < TentacleJoints.Count; j++)
                    _sPostedWorld[j] = ModelToWorld(work.Position[rigMap.Bone[j]], rootPosition, rootRotation, rootScale);
                for (int limb = 0; limb < TargetCount; limb++)
                    _sPinLoad[limb] = _solver.PinLoad[(int)TentacleHoldController.JointOf(limb)];
                detail = $"{_controller.Phase} · bone error {_solver.MaxBoneError() * 100f:F2}% · joint error {result.MaxJointError * 100f:F1} cm";
            }
            else
            {
                work.CopyTransformsFrom(baseline);
                detail = "retarget failed: " + result.Failure;
            }
        }
        else
        {
            _solver.Invalidate();
            _retargeter.Reset();
            work.CopyTransformsFrom(baseline);
        }
        _sWasActive = wrote;
        if (!wrote) Array.Copy(_sBaselineWorld, _sPostedWorld, _sBaselineWorld.Length);

        PublishPosedSnapshot(playerAddress, drawObjectAddress, skeleton, pose, rigMap, baseline, work, rootPosition, rootRotation, rootScale);
        PublishHoldStatus(true, detail);
        Interlocked.Increment(ref _sFrames);
        if (wrote) Interlocked.Increment(ref _poseFrames);
        Volatile.Write(ref _status, wrote
            ? $"Suspension pose active · {detail} · {_frameTouched.Count} model-space bones journaled."
            : "Suspension pipeline idle; the animation pose is untouched.");
        return true;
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
            _controller.SpeedScale, _controller.MovementLocked, _controller.GrippedCount, load, rigOk,
            _sRig?.Report ?? string.Empty, detail, Interlocked.Read(ref _sFrames)));
    }

    private static HoldStatus FailureStatus(string reason)
        => new(HoldPhase.Idle, 0f, 0f, 0f, 1f, false, 0, new float[TargetCount], false, string.Empty, "suspension unavailable: " + reason, 0);
}
