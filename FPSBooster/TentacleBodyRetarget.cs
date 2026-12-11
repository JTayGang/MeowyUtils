using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Turns solved joint positions into bone transforms using only rigid subtree rotations/translations, so bone lengths
/// and skinning stay valid by construction. Aims are swing-only (shortest arc); twist is added only where it is
/// determined: along the torso from the hip/shoulder lines, and at elbows/knees in proportion to how bent they are.
/// A nearly straight limb therefore keeps its inherited twist instead of flipping, which was the old hinge-roll glitch.
/// </summary>
public sealed class TentacleBodyRetargeter
{
    public struct Result
    {
        public bool Ok;
        public float MaxJointError;
        public string Failure;
    }

    public float ClavicleMaxDegrees = 40f;
    /// <summary>Presentation limit on how fast the whole body may turn between frames; larger solver spikes are eased.</summary>
    public float MaxBodyTurnDegreesPerSecond = 900f;

    // Last frame's model-space rotation and aim direction of each upper limb bone. Aiming incrementally from these
    // (rotation-minimizing) is continuous everywhere; a shortest arc from the baseline direction is not near 180 deg.
    private readonly Quaternion[] _prevUpper = new Quaternion[4];
    private readonly Vector3[] _prevUpperDir = new Vector3[4];
    // Child rotation relative to its parent, last frame (lower limb segments and feet): start from it and swing only the change.
    private readonly Quaternion[] _prevLowerLocal = new Quaternion[4];
    private readonly Quaternion[] _prevFootLocal = new Quaternion[2];
    private Vector3 _prevNeckDir;
    private Quaternion _prevBodyTurn = Quaternion.Identity;
    private bool _hasPrev;
    private float _dt = 1f / 60f;

    /// <summary>Forget temporal state (call when the hold starts or the skeleton changes).</summary>
    public void Reset() => _hasPrev = false;

    /// <param name="work">Pose to edit (starts equal to <paramref name="baseline"/>).</param>
    /// <param name="baseline">Untouched animated pose, used for attached reference directions.</param>
    /// <param name="solved">Target joint positions in model space, indexed by <see cref="BodyJoint"/>.</param>
    public Result Apply(TentacleModelPose work, TentacleModelPose baseline, BodyRig rig, ReadOnlySpan<Vector3> solved, float dt = 1f / 60f)
    {
        _dt = Math.Clamp(dt, 1f / 240f, 0.1f);
        var result = new Result { Ok = false, Failure = string.Empty };
        if (work.Count != baseline.Count || solved.Length < TentacleJoints.Count) { result.Failure = "size mismatch"; return result; }
        for (int i = 0; i < TentacleJoints.Count; i++)
            if (!TentaclePoseMath.IsFinite(solved[i])) { result.Failure = "non-finite solved joint"; return result; }

        Vector3 B(BodyJoint j) => baseline.Position[rig[j]];

        // 1. Whole body: pelvis frame turn about the animated pelvis, then slide to the solved pelvis.
        // {Pelvis, HipL, HipR, Spine1} is rigid in the solver, so its frame is exact; Spine2 may be curled away from it.
        Quaternion frame0 = PelvisClusterFrame(B(BodyJoint.Spine1), B(BodyJoint.HipL), B(BodyJoint.HipR));
        Quaternion frameS = PelvisClusterFrame(solved[(int)BodyJoint.Spine1], solved[(int)BodyJoint.HipL], solved[(int)BodyJoint.HipR]);
        Vector3 pelvis0 = B(BodyJoint.Pelvis);
        Quaternion bodyTurn = Quaternion.Normalize(frameS * Quaternion.Inverse(frame0));
        if (_hasPrev)
        {
            float step = TentaclePoseMath.AngleBetween(_prevBodyTurn, bodyTurn);
            float allowed = MaxBodyTurnDegreesPerSecond * (MathF.PI / 180f) * _dt;
            if (step > allowed && step > 1e-5f)
            {
                if (Quaternion.Dot(_prevBodyTurn, bodyTurn) < 0f) bodyTurn = new Quaternion(-bodyTurn.X, -bodyTurn.Y, -bodyTurn.Z, -bodyTurn.W);
                bodyTurn = Quaternion.Slerp(_prevBodyTurn, bodyTurn, allowed / step);
            }
        }
        _prevBodyTurn = bodyTurn;
        work.RotateSubtree(rig.Root, pelvis0, bodyTurn);
        work.TranslateSubtree(rig.Root, solved[(int)BodyJoint.Pelvis] - work.Position[rig[BodyJoint.Pelvis]]);

        // 2. Spine, neck: aim each bone at the next joint; twist is spread between the hip line and the shoulder line.
        Vector3 hipLine0 = Unit(B(BodyJoint.HipL) - B(BodyJoint.HipR), Vector3.UnitX);
        Vector3 shoulderLine0 = Unit(B(BodyJoint.ShoulderL) - B(BodyJoint.ShoulderR), Vector3.UnitX);
        Vector3 hipLineS = Unit(solved[(int)BodyJoint.HipL] - solved[(int)BodyJoint.HipR], Vector3.UnitX);
        Vector3 shoulderLineS = Unit(solved[(int)BodyJoint.ShoulderL] - solved[(int)BodyJoint.ShoulderR], Vector3.UnitX);

        AimWithSide(work, baseline, rig[BodyJoint.Spine1], rig[BodyJoint.Spine2], solved[(int)BodyJoint.Spine2],
            Mix(hipLine0, shoulderLine0, 1f / 3f), Mix(hipLineS, shoulderLineS, 1f / 3f));
        AimWithSide(work, baseline, rig[BodyJoint.Spine2], rig[BodyJoint.Chest], solved[(int)BodyJoint.Chest],
            Mix(hipLine0, shoulderLine0, 2f / 3f), Mix(hipLineS, shoulderLineS, 2f / 3f));
        AimWithSide(work, baseline, rig[BodyJoint.Chest], rig[BodyJoint.Neck], solved[(int)BodyJoint.Neck], shoulderLine0, shoulderLineS);
        // The neck bone is only ~9 cm long, so 1 cm of head flicker is ~12 degrees. Aim at the solver's direction but low-pass it
        // (about 40 ms) so the flicker does not reach the mesh; the neck inherits the chest's twist.
        {
            int neck = rig[BodyJoint.Neck], head = rig[BodyJoint.Head];
            Vector3 pivot = work.Position[neck];
            Vector3 raw = TentaclePoseMath.NormalizeOr(solved[(int)BodyJoint.Head] - solved[(int)BodyJoint.Neck], Vector3.UnitY);
            Vector3 aimDir = raw;
            if (_hasPrev)
            {
                float t = 1f - MathF.Exp(-25f * _dt);
                aimDir = TentaclePoseMath.NormalizeOr(Vector3.Transform(_prevNeckDir, Quaternion.Slerp(Quaternion.Identity, TentaclePoseMath.Swing(_prevNeckDir, raw), t)), raw);
            }
            _prevNeckDir = aimDir;
            work.RotateSubtree(neck, pivot, TentaclePoseMath.Swing(work.Position[head] - pivot, aimDir));
        }

        // 3. Clavicles follow the solved shoulders (shrug under load), clamped.
        AimSwing(work, rig.ClavicleL, rig[BodyJoint.ShoulderL], solved[(int)BodyJoint.ShoulderL], ClavicleMaxDegrees);
        AimSwing(work, rig.ClavicleR, rig[BodyJoint.ShoulderR], solved[(int)BodyJoint.ShoulderR], ClavicleMaxDegrees);

        // 4. Limbs.
        Hinge(work, baseline, rig, BodyJoint.ShoulderL, BodyJoint.ElbowL, BodyJoint.WristL, true, solved, 0);
        Hinge(work, baseline, rig, BodyJoint.ShoulderR, BodyJoint.ElbowR, BodyJoint.WristR, true, solved, 1);
        Hinge(work, baseline, rig, BodyJoint.HipL, BodyJoint.KneeL, BodyJoint.AnkleL, false, solved, 2);
        Hinge(work, baseline, rig, BodyJoint.HipR, BodyJoint.KneeR, BodyJoint.AnkleR, false, solved, 3);
        Foot(work, baseline, rig[BodyJoint.KneeL], rig[BodyJoint.AnkleL], rig[BodyJoint.ToeL], solved[(int)BodyJoint.ToeL] - solved[(int)BodyJoint.AnkleL], 0);
        Foot(work, baseline, rig[BodyJoint.KneeR], rig[BodyJoint.AnkleR], rig[BodyJoint.ToeR], solved[(int)BodyJoint.ToeR] - solved[(int)BodyJoint.AnkleR], 1);

        float worst = 0f;
        for (int i = 0; i < TentacleJoints.Count; i++)
        {
            Vector3 p = work.Position[rig.Bone[i]];
            if (!TentaclePoseMath.IsFinite(p) || !TentaclePoseMath.IsFinite(work.Rotation[rig.Bone[i]]))
            {
                result.Failure = "non-finite result";
                return result;
            }
            worst = MathF.Max(worst, Vector3.Distance(p, solved[i]));
        }
        _hasPrev = true;
        result.Ok = true;
        result.MaxJointError = worst;
        return result;
    }

    private static Quaternion PelvisClusterFrame(Vector3 spine1, Vector3 hipL, Vector3 hipR)
        => TentaclePoseMath.FrameRotation(spine1 - (hipL + hipR) * 0.5f, hipL - hipR);

    private static Vector3 Unit(Vector3 v, Vector3 fallback) => TentaclePoseMath.NormalizeOr(v, fallback);

    private static Vector3 Mix(Vector3 a, Vector3 b, float t) => TentaclePoseMath.NormalizeOr(Vector3.Lerp(a, b, t), a);

    /// <summary>Accumulated world-space turn applied to a bone since the baseline.</summary>
    private static Quaternion Delta(TentacleModelPose work, TentacleModelPose baseline, int bone)
        => Quaternion.Normalize(work.Rotation[bone] * Quaternion.Inverse(baseline.Rotation[bone]));

    /// <summary>Swing the bone's subtree so bone→child points at the target, then twist about that axis to align an attached side vector.</summary>
    private static void AimWithSide(TentacleModelPose work, TentacleModelPose baseline, int bone, int child, Vector3 childTarget,
        Vector3 side0, Vector3 sideTarget)
    {
        Vector3 pivot = work.Position[bone];
        Vector3 toTarget = childTarget - pivot;
        if (toTarget.LengthSquared() < 1e-10f) return;
        work.RotateSubtree(bone, pivot, TentaclePoseMath.Swing(work.Position[child] - pivot, toTarget, side0));
        Vector3 axis = Vector3.Normalize(toTarget);
        Vector3 attached = Vector3.Transform(side0, Delta(work, baseline, bone));
        if (TentaclePoseMath.TrySignedAngle(attached, sideTarget, axis, out float angle))
            work.RotateSubtree(bone, pivot, Quaternion.CreateFromAxisAngle(axis, angle));
    }

    /// <summary>Turns a child subtree about its own origin so its rotation relative to the parent equals <paramref name="local"/>.</summary>
    private static void FollowLocal(TentacleModelPose work, int parent, int child, Quaternion local)
    {
        Quaternion wanted = Quaternion.Normalize(work.Rotation[parent] * local);
        work.RotateSubtree(child, work.Position[child], Quaternion.Normalize(wanted * Quaternion.Inverse(work.Rotation[child])));
    }

    private static Quaternion LocalOf(TentacleModelPose pose, int parent, int child)
        => Quaternion.Normalize(Quaternion.Inverse(pose.Rotation[parent]) * pose.Rotation[child]);

    /// <summary>
    /// Foot: keep last frame's orientation relative to the shin (so it rolls with the shin), then swing only the small change
    /// to reach the solved toe. A swing measured from the baseline foot direction can be near 180 degrees and ambiguous.
    /// </summary>
    private void Foot(TentacleModelPose work, TentacleModelPose baseline, int shinBone, int ankleBone, int toeBone, Vector3 solvedFootVector, int slot)
    {
        // Aim by the solver's ankle->toe direction, not at an absolute toe point: the foot is ~18 cm long, so a 2 cm forward-kinematics
        // ankle offset would otherwise swing it by ~10 degrees and flicker.
        Quaternion local = _hasPrev ? _prevFootLocal[slot] : LocalOf(baseline, shinBone, ankleBone);
        FollowLocal(work, shinBone, ankleBone, local);
        AimSwing(work, ankleBone, toeBone, work.Position[ankleBone] + solvedFootVector, 180f);
        _prevFootLocal[slot] = LocalOf(work, shinBone, ankleBone);
    }

    private static void AimSwing(TentacleModelPose work, int bone, int child, Vector3 childTarget, float maxDegrees)
    {
        if (bone < 0 || child < 0) return;
        Vector3 pivot = work.Position[bone];
        Vector3 from = work.Position[child] - pivot;
        Vector3 to = childTarget - pivot;
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return;
        Quaternion swing = TentaclePoseMath.Swing(from, to);
        float limit = maxDegrees * (MathF.PI / 180f);
        float angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(swing.W), 0f, 1f));
        if (angle > limit && angle > 1e-5f) swing = Quaternion.Slerp(Quaternion.Identity, swing, limit / angle);
        work.RotateSubtree(bone, pivot, swing);
    }

    /// <summary>
    /// Two-segment limb. The upper segment is aimed incrementally from last frame's rotation (rotation-minimizing, so a
    /// near-180 degree swing cannot flip its roll), its twist then eases toward the solved fold plane in proportion to the
    /// bend, and the lower segment is swung onto the solved end.
    /// </summary>
    private void Hinge(TentacleModelPose work, TentacleModelPose baseline, BodyRig rig, BodyJoint js, BodyJoint je, BodyJoint jw,
        bool isArm, ReadOnlySpan<Vector3> solved, int slot)
    {
        int upper = rig[js], mid = rig[je], end = rig[jw];
        Vector3 elbowTarget = solved[(int)je], endTarget = solved[(int)jw];

        Vector3 shoulder = work.Position[upper];
        Vector3 toElbow = elbowTarget - shoulder;
        if (toElbow.LengthSquared() < 1e-10f) return;
        Vector3 aim = Vector3.Normalize(toElbow);
        Vector3 defaultFold = TentacleHingeMath.DefaultFold(isArm);
        Vector3 fold0 = TentacleHingeMath.FoldReference(baseline.Position[upper], baseline.Position[mid], baseline.Position[end], defaultFold, out _);

        Quaternion previous = _hasPrev ? _prevUpper[slot] : baseline.Rotation[upper];
        Vector3 previousAim = _hasPrev ? _prevUpperDir[slot]
            : TentaclePoseMath.NormalizeOr(baseline.Position[mid] - baseline.Position[upper], aim);
        Quaternion wanted = Quaternion.Normalize(TentaclePoseMath.Swing(previousAim, aim, fold0) * previous);
        work.RotateSubtree(upper, shoulder, Quaternion.Normalize(wanted * Quaternion.Inverse(work.Rotation[upper])));
        // The rigid child offset makes this land exactly on the solved elbow direction; nudge away any residual.
        work.RotateSubtree(upper, shoulder, TentaclePoseMath.Swing(work.Position[mid] - shoulder, toElbow, fold0));

        // Fold plane: the animated fold direction (attached to the bone) eases toward the solved fold, weighted by the solved bend
        // and rate-limited so a fold flicker near straight cannot whip the roll.
        Vector3 elbow = work.Position[mid];
        Vector3 forearm = endTarget - elbow;
        float forearmLength = forearm.Length();
        if (forearmLength > 1e-6f)
        {
            Quaternion delta = Delta(work, baseline, upper);
            float bendSin = TentaclePoseMath.ProjectOnPlane(forearm, aim).Length() / forearmLength;
            float weight = TentaclePoseMath.SmoothStep(0.10f, 0.42f, bendSin);
            Vector3 attachedFold = Vector3.Transform(fold0, delta);
            Vector3 solvedFold = TentacleHingeMath.FoldReference(shoulder, elbowTarget, endTarget, Vector3.Transform(defaultFold, delta), out _);
            if (weight > 0f && TentaclePoseMath.TrySignedAngle(attachedFold, solvedFold, aim, out float angle))
            {
                float follow = 1f - MathF.Exp(-14f * _dt);
                float maxStep = 540f * (MathF.PI / 180f) * _dt;
                float step = Math.Clamp(angle * weight * follow, -maxStep, maxStep);
                work.RotateSubtree(upper, shoulder, Quaternion.CreateFromAxisAngle(aim, step));
            }
        }
        _prevUpper[slot] = work.Rotation[upper];
        _prevUpperDir[slot] = TentaclePoseMath.NormalizeOr(work.Position[mid] - work.Position[upper], aim);

        // Lower segment: follow the upper bone with last frame's relative rotation, then swing the small remaining change.
        FollowLocal(work, upper, mid, _hasPrev ? _prevLowerLocal[slot] : LocalOf(baseline, upper, mid));
        elbow = work.Position[mid];
        Vector3 from = work.Position[end] - elbow;
        Vector3 to = endTarget - elbow;
        if (from.LengthSquared() > 1e-10f && to.LengthSquared() > 1e-10f)
            work.RotateSubtree(mid, elbow, TentaclePoseMath.Swing(from, to, fold0));
        _prevLowerLocal[slot] = LocalOf(work, upper, mid);
    }
}
