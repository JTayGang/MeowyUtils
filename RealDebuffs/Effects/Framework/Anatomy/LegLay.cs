namespace RealDebuffs.Effects.Framework.Anatomy;

/// Lays the legs of someone held down as they would come to lie: each rolled out from the body, the left to the left and the right to the right,
/// and of someone kneeling the feet stretched out behind on their insteps. The solver's legs are all but limp, and stay whichever way they fell.
/// A leg is rolled about the line from its hip to its ankle, so whatever holds the ankle keeps its hold.
public sealed class LegLay
{
    readonly BodyRig _rig;
    readonly Vector3[] _front = new Vector3[2];          // which way the front of the thigh faces, in its bone's space
    readonly Quaternion[] _foot = new Quaternion[2];     // the foot as modelled, in its bone's space: Y along the toes, Z out of the instep

    public LegLay(BodyRig rig, TentacleModelPose bind)
    {
        _rig = rig;
        for (int side = 0; side < 2; side++)
        {
            Vector3 toes = At(bind, BodyJoint.ToeL, side) - At(bind, BodyJoint.AnkleL, side), up = At(bind, BodyJoint.KneeL, side) - At(bind, BodyJoint.AnkleL, side);
            _front[side] = Vector3.Transform(TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(toes, up), Vector3.UnitZ), Quaternion.Conjugate(bind.Rotation[Bone(BodyJoint.HipL, side)]));
            _foot[side] = Quaternion.Normalize(Quaternion.Conjugate(bind.Rotation[Bone(BodyJoint.AnkleL, side)]) * Facing(toes, up));
        }
    }

    int Bone(BodyJoint left, int side) => _rig.Bone[(int)(side == 0 ? left : Right(left))];
    static BodyJoint Right(BodyJoint left) => left switch { BodyJoint.HipL => BodyJoint.HipR, BodyJoint.KneeL => BodyJoint.KneeR, BodyJoint.AnkleL => BodyJoint.AnkleR, _ => BodyJoint.ToeR };
    Vector3 At(TentacleModelPose pose, BodyJoint left, int side) => pose.Position[Bone(left, side)];

    static Quaternion Facing(Vector3 y, Vector3 z)
    {
        y = TentaclePoseMath.NormalizeOr(y, Vector3.UnitY);
        z = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(z, y), TentaclePoseMath.SafePerpendicular(y));
        Vector3 x = Vector3.Cross(y, z);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f)));
    }

    readonly float[] _turn = new float[2]; bool _turned;

    /// outward: how far each leg is to be rolled out, radians. weight 0 leaves the pose alone.
    public void Roll(TentacleModelPose pose, float outward, float weight, float dt)
    {
        if (weight <= 0f) { _turned = false; return; }
        Vector3 left = TentaclePoseMath.NormalizeOr(At(pose, BodyJoint.HipL, 0) - At(pose, BodyJoint.HipL, 1), Vector3.UnitX);
        Vector3 up = pose.Position[_rig.Bone[(int)BodyJoint.Chest]] - pose.Position[_rig.Bone[(int)BodyJoint.Pelvis]], front = TentaclePoseMath.NormalizeOr(Vector3.Cross(left, up), Vector3.UnitZ);
        for (int side = 0; side < 2; side++)
        {
            Vector3 hip = At(pose, BodyJoint.HipL, side), ankle = At(pose, BodyJoint.AnkleL, side);
            Vector3 along = TentaclePoseMath.NormalizeOr(ankle - hip, -Vector3.UnitY);
            Vector3 way = TentaclePoseMath.ProjectOnPlane(Vector3.Transform(_front[side], pose.Rotation[Bone(BodyJoint.HipL, side)]), along);
            Vector3 zero = TentaclePoseMath.ProjectOnPlane(front, along), aside = TentaclePoseMath.ProjectOnPlane(side == 0 ? left : -left, along);
            if (way.LengthSquared() < 0.01f || zero.LengthSquared() < 0.04f || aside.LengthSquared() < 0.04f) continue;
            zero = Vector3.Normalize(zero); aside = Vector3.Normalize(aside - zero * Vector3.Dot(aside, zero));
            float turn = outward - Atan2(Vector3.Dot(way, aside), Vector3.Dot(way, zero));
            if (turn > PI) turn -= Tau; else if (turn < -PI) turn += Tau;
            float sure = 1f - TentaclePoseMath.SmoothStep(2.3f, 3.0f, Abs(turn));      // half a turn away there is no telling which way round
            _turn[side] = _turned ? _turn[side] + Math.Clamp(turn - _turn[side], -9f * dt, 9f * dt) : turn; turn = _turn[side];
            float sense = Vector3.Dot(Vector3.Cross(zero, aside), along) >= 0f ? 1f : -1f;
            pose.RotateSubtree(Bone(BodyJoint.HipL, side), hip, Quaternion.CreateFromAxisAngle(along, sense * turn * weight * sure));
        }
        _turned = true;
    }

    /// Kneeling: the feet lie stretched out behind the shins, instep down, the toes a little to the outside.
    public void Trail(TentacleModelPose pose, float floor, float size, float weight)
    {
        if (weight <= 0f) return;
        Vector3 left = TentaclePoseMath.NormalizeOr(At(pose, BodyJoint.HipL, 0) - At(pose, BodyJoint.HipL, 1), Vector3.UnitX);
        left.Y = 0f; left = TentaclePoseMath.NormalizeOr(left, Vector3.UnitX);      // along the ground, however the hips are tilted
        for (int side = 0; side < 2; side++)
        {
            Vector3 ankle = At(pose, BodyJoint.AnkleL, side), back = ankle - At(pose, BodyJoint.KneeL, side), toe = At(pose, BodyJoint.ToeL, side); back.Y = 0f; back -= left * (0.8f * Vector3.Dot(back, left));      // a shin that slants in does not take the foot along
            float length = Max(Vector3.Distance(toe, ankle), 1e-3f);
            Vector3 way = TentaclePoseMath.NormalizeOr(TentaclePoseMath.NormalizeOr(back, Vector3.UnitZ) + (side == 0 ? left : -left) * 0.42f, Vector3.UnitZ);
            way.Y = Math.Clamp((floor + 0.03f * size - ankle.Y) / length, -0.7f, 0.2f);
            int bone = Bone(BodyJoint.AnkleL, side);
            Quaternion now = pose.Rotation[bone], want = Quaternion.Normalize(Facing(way, -Vector3.UnitY) * Quaternion.Conjugate(_foot[side]));
            pose.RotateSubtree(bone, ankle, Quaternion.Normalize(Quaternion.Slerp(now, want, weight) * Quaternion.Conjugate(now)));
        }
    }
}
