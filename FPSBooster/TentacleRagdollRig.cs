using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>
/// Maps a skeleton onto the ragdoll and back. Anatomical segment frames are taken from the bind pose once and then
/// carried by each bone's rotation, so bone twist (and therefore foot, hand and head direction) is never re-derived
/// from joint positions.
/// </summary>
public sealed class TentacleRagdollRig
{
    private readonly BodyRig _rig;
    private readonly Quaternion[] _local = new Quaternion[TentacleRagdoll.Segments];   // bone rotation -> segment frame
    private readonly Quaternion[] _neutral = new Quaternion[TentacleRagdoll.Segments]; // joint neutral, parent-relative

    /// <summary>Largest radial shoulder shift (model units) applied on top of the clavicle swing so a hung wrist stays on its anchor.</summary>
    private const float MaxShoulderShift = 0.03f;

    public TentacleRagdollRig(BodyRig rig, TentacleModelPose bind)
    {
        _rig = rig;
        Vector3 P(int joint) => bind.Position[rig.Bone[joint]];
        Span<Quaternion> frame = stackalloc Quaternion[TentacleRagdoll.Segments];
        for (int i = 0; i < TentacleRagdoll.Segments; i++)
        {
            Vector3 front = Vector3.UnitZ;
            Vector3 along = i switch
            {
                >= 1 and <= 4 => P(i + 1) - P(i),
                5 => P(5) - P(4),
                10 or 11 => P(i) - P(i - 2),          // the hand continues the forearm
                16 or 17 => P(i + 2) - P(i),
                _ => i == 0 ? Vector3.UnitY : P(i + 2) - P(i),
            };
            if (i is 16 or 17)
            {
                if (along.LengthSquared() < 1e-6f) along = Vector3.UnitZ; // no toe bone
                front = Vector3.UnitY;
            }
            frame[i] = i == 0
                ? TentaclePoseMath.FrameRotation(P(1) - (P(12) + P(13)) * 0.5f, P(12) - P(13))
                : Frame(along, front);
            _local[i] = Quaternion.Normalize(Quaternion.Conjugate(bind.Rotation[rig.Bone[i]]) * frame[i]);
        }

        for (int i = 1; i < TentacleRagdoll.Segments; i++)
        {
            Quaternion parent = Quaternion.Conjugate(frame[TentacleRagdoll.ParentOf[i]]);
            if (i is 8 or 9 or 14 or 15) _neutral[i] = Quaternion.Identity; // elbows and knees: neutral is straight
            else if (i is 6 or 7)
            {
                // Shoulders: measure from the middle of the range (out, down, forward) so the unreachable side is opposite.
                Vector3 middle = Vector3.Normalize(new Vector3(i == 6 ? 0.65f : -0.65f, -0.35f, 0.65f));
                Quaternion swing = TentaclePoseMath.Swing(Vector3.Transform(Vector3.UnitY, frame[i]), middle, Vector3.UnitZ);
                _neutral[i] = Quaternion.Normalize(parent * swing * frame[i]);
            }
            else _neutral[i] = Quaternion.Normalize(parent * frame[i]);
        }
    }

    private static Quaternion Frame(Vector3 along, Vector3 frontHint)
    {
        Vector3 y = TentaclePoseMath.NormalizeOr(along, Vector3.UnitY);
        Vector3 z = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(frontHint, y),
            TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(Vector3.UnitY, y), Vector3.UnitX));
        return TentaclePoseMath.FrameRotation(y, Vector3.Cross(y, z));
    }

    /// <summary>Reads one animated model-space pose for the solver, relative to <paramref name="rootPosition"/> (see <see cref="RagdollAnimation"/>).</summary>
    public void Sample(TentacleModelPose pose, Vector3 rootPosition, Quaternion rootRotation, Vector3 rootScale, RagdollAnimation into)
    {
        into.Origin = rootPosition;
        for (int j = 0; j < TentacleJoints.Count; j++)
            into.Joint[j] = Vector3.Transform(pose.Position[_rig.Bone[j]] * rootScale, rootRotation);
        for (int i = 0; i < TentacleRagdoll.Segments; i++)
        {
            into.Frame[i] = Quaternion.Normalize(rootRotation * pose.Rotation[_rig.Bone[i]] * _local[i]);
            into.Neutral[i] = _neutral[i];
        }
    }

    /// <summary>
    /// Writes the solved body onto <paramref name="work"/> (which must start equal to <paramref name="baseline"/>).
    /// <paramref name="blend"/> fades the whole result in and out. Returns the worst wrist/ankle miss in model units.
    /// </summary>
    public float Apply(TentacleModelPose work, TentacleModelPose baseline, TentacleRagdoll body, RagdollAnimation animation,
        Quaternion rootRotation, Vector3 rootScale, float blend)
    {
        blend = Math.Clamp(blend, 0f, 1f);
        Quaternion toModel = Quaternion.Conjugate(rootRotation);
        Vector3 ToModel(Vector3 local) => Vector3.Transform(local, toModel) / rootScale;
        Quaternion Turn(int i)
        {
            Quaternion delta = Quaternion.Normalize(toModel * body.Orientation(i) * Quaternion.Conjugate(animation.Frame[i]) * rootRotation);
            if (delta.W < 0f) delta = Quaternion.Negate(delta);
            return blend >= 0.9999f ? delta : Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, delta, blend));
        }

        int pelvis = _rig[BodyJoint.Pelvis];
        Vector3 pelvisWas = baseline.Position[pelvis];
        Vector3 pelvisNow = Vector3.Lerp(pelvisWas, ToModel(body.JointPosition(BodyJoint.Pelvis)), blend);
        work.RotateSubtree(_rig.Root, pelvisWas, Turn(0));
        work.TranslateSubtree(_rig.Root, pelvisNow - work.Position[pelvis]);

        for (int i = 1; i < TentacleRagdoll.Segments; i++) // parents come before children
        {
            int bone = _rig.Bone[i];
            if (i is 6 or 7) Shrug(work, i == 6 ? _rig.ClavicleL : _rig.ClavicleR, bone,
                Vector3.Transform(body.Shrug(i), toModel) / rootScale * blend);
            Quaternion wanted = Quaternion.Normalize(Turn(i) * baseline.Rotation[bone]);
            work.RotateSubtree(bone, work.Position[bone], Quaternion.Normalize(wanted * Quaternion.Conjugate(work.Rotation[bone])));
        }

        if (blend < 0.9999f) return 0f;
        float worst = 0f;
        foreach (BodyJoint j in new[] { BodyJoint.WristL, BodyJoint.WristR, BodyJoint.AnkleL, BodyJoint.AnkleR })
            worst = MathF.Max(worst, Vector3.Distance(work.Position[_rig[j]], ToModel(body.JointPosition(j))));
        return worst;
    }

    private static void Shrug(TentacleModelPose work, int clavicle, int shoulder, Vector3 offset)
    {
        Vector3 target = work.Position[shoulder] + offset;
        if (clavicle >= 0)
        {
            Vector3 pivot = work.Position[clavicle];
            work.RotateSubtree(clavicle, pivot, TentaclePoseMath.Swing(work.Position[shoulder] - pivot, target - pivot));
        }
        Vector3 rest = target - work.Position[shoulder];
        float length = rest.Length();
        if (length > MaxShoulderShift) rest *= MaxShoulderShift / length;
        work.TranslateSubtree(shoulder, rest);
    }

    /// <summary>
    /// Carries one bone of a hung partial skeleton (face, hair, ears, hat) along with the body bone it hangs from.
    /// The game places those skeletons before our post-animation edit, so they do not follow on their own.
    /// </summary>
    public static void Follow(Vector3 wasPosition, Quaternion wasRotation, Vector3 nowPosition, Quaternion nowRotation,
        ref Vector3 position, ref Quaternion rotation)
    {
        Quaternion turn = Quaternion.Normalize(nowRotation * Quaternion.Conjugate(wasRotation));
        position = nowPosition + Vector3.Transform(position - wasPosition, turn);
        rotation = Quaternion.Normalize(turn * rotation);
    }
}
