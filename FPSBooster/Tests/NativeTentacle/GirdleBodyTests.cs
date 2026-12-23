using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// Shoulder girdle motion, the shoulder helper bone, and tentacle strands going round the body.
static class GirdleBodyTests
{
    const float Deg = 180f / MathF.PI;

    public static void Run()
    {
        T.Section("shoulder girdle");
        GirdleCurve();
        float with = Overhead(1f, out float relWith, out float helperShare);
        float without = Overhead(0f, out float relWithout, out _);
        T.Check("arms overhead: the clavicles rise with them", with > 25f && with < 55f && without < 18f,
            $"clavicle turns {with:F0}° (girdle off: {without:F0}°)");
        T.Check("arms overhead: the ball joint does less of the work", relWithout - relWith > 10f,
            $"upper arm against clavicle {relWith:F0}° (girdle off: {relWithout:F0}°)");
        T.Check("the shoulder helper bone goes half way from the clavicle to the arm", MathF.Abs(helperShare - 0.5f) < 0.03f,
            $"share {helperShare:F2}");

        ArmsOutSkeleton();

        T.Section("tentacles and the body");
        ColliderPushesOut();
        var (depthOff, _, _) = Strands(avoid: false);
        var (depthOn, jump, held) = Strands(avoid: true);
        T.Check("wrists overhead: no strand runs through the body", depthOn < 0.025f && depthOff > 0.04f,
            $"deepest {depthOn * 100:F1} cm (without avoidance {depthOff * 100:F1} cm)");
        T.Check("going round the body never snaps a settled strand", jump < 0.12f, $"largest node step {jump * 100:F1} cm");
        T.Check("every limb stays held while the strands avoid the body", held == 4, $"held {held}");
    }

    static void GirdleCurve()
    {
        Vector2 hang = TentacleShoulderGirdle.PoseFor(-Vector3.UnitY), side = TentacleShoulderGirdle.PoseFor(Vector3.UnitX);
        Vector2 up = TentacleShoulderGirdle.PoseFor(Vector3.UnitY), ahead = TentacleShoulderGirdle.PoseFor(Vector3.UnitZ);
        Vector2 behind = TentacleShoulderGirdle.PoseFor(-Vector3.UnitZ);
        T.Check("a hanging arm leaves the girdle alone; raising it lifts, reaching protracts, reaching back retracts",
            hang.Length() < 1e-4f && side.X > 0.1f && up.X > side.X && up.X <= TentacleShoulderGirdle.MaxElevation + 1e-5f
            && ahead.Y > 0.1f && behind.Y < -0.2f, $"side {side.X * Deg:F0}°, up {up.X * Deg:F0}°, ahead {ahead.Y * Deg:F0}°, back {behind.Y * Deg:F0}°");
        Vector3 left = Vector3.Transform(Vector3.UnitX, TentacleShoulderGirdle.Rotation(up, 1f));
        Vector3 right = Vector3.Transform(-Vector3.UnitX, TentacleShoulderGirdle.Rotation(up, -1f));
        T.Check("both clavicles lift, mirrored", left.Y > 0.3f && MathF.Abs(left.Y - right.Y) < 1e-4f && MathF.Abs(left.X + right.X) < 1e-4f);
    }

    /// Hangs a player by four limbs with the wrists overhead. Returns how far the left clavicle turned from the animation.
    static float Overhead(float girdle, out float armAgainstClavicle, out float helperShare)
    {
        var sim = new PipelineSim(0.4f, new Vector3(10, 2, 3));
        // The same skeleton with helper bones, which are appended so every other index still holds.
        SyntheticHumanoid body = SyntheticHumanoid.Create(shoulderHelpers: true);
        body.Resolve(LegConvention.Auto, out _);
        var map = new TentacleRagdollRig(body.Rig, body.Pose);
        var work = body.Pose.Clone();
        sim.Controller.Config.Arms = ArmPose.Overhead;
        sim.Settings.Girdle = girdle;
        Array.Fill(sim.Holding, true);
        sim.Run(9f);
        work.CopyTransformsFrom(body.Pose);
        map.Apply(work, body.Pose, sim.Ragdoll, sim.Animation, sim.Player.Rotation, Vector3.One, 1f);

        int chest = body.Rig[BodyJoint.Chest], arm = body.Rig[BodyJoint.ShoulderL], clavicle = body.Rig.ClavicleL, helper = body.Rig.HelperL;
        Quaternion Change(int bone) => Quaternion.Normalize(work.Rotation[bone] * Quaternion.Inverse(body.Pose.Rotation[bone]));
        float turned = TentaclePoseMath.AngleBetween(Change(chest), Change(clavicle));
        armAgainstClavicle = TentaclePoseMath.AngleBetween(Change(clavicle), Change(arm)) * Deg;
        helperShare = helper < 0 ? -1f : TentaclePoseMath.AngleBetween(Change(clavicle), Change(helper)) / MathF.Max(1e-4f, armAgainstClavicle / Deg);
        return turned * Deg;
    }

    /// The other tests' bodies are modelled with their arms hanging. A skeleton modelled with its arms out sees overhead roll quite differently, and that is the one that wrung the shoulders.
    static void ArmsOutSkeleton()
    {
        float worst = 0f, angle = 0f;
        foreach (LiftArchetype? kind in new LiftArchetype?[] { null, LiftArchetype.Upright, LiftArchetype.Inverted, LiftArchetype.OnTummy, LiftArchetype.OnBack })
        {
            var sim = new PipelineSim(0.4f, new Vector3(10, 2, 3));
            TentacleModelPose bind = sim.Body.Pose.Clone();
            foreach (var (shoulder, elbow, side) in new[] { (BodyJoint.ShoulderL, BodyJoint.ElbowL, 1f), (BodyJoint.ShoulderR, BodyJoint.ElbowR, -1f) })
            {
                int bone = sim.Body.Rig[shoulder];
                Vector3 along = Vector3.Normalize(bind.Position[sim.Body.Rig[elbow]] - bind.Position[bone]);
                bind.RotateSubtree(bone, bind.Position[bone], TentaclePoseMath.Swing(along, Vector3.UnitX * side, Vector3.UnitZ));
            }
            sim.Map = new TentacleRagdollRig(sim.Body.Rig, bind);
            angle = sim.Map.BindArmAngle;
            sim.Controller.Config.Arms = ArmPose.Overhead;
            sim.Controller.Config.ForceKind = kind;
            if (kind == null) { sim.Holding[0] = true; sim.Holding[1] = true; }
            else Array.Fill(sim.Holding, true);
            sim.Run(9f);
            worst = MathF.Max(worst, MathF.Max(sim.Map.UpperArmRoll(sim.Work, 0), sim.Map.UpperArmRoll(sim.Work, 1)));
        }
        T.Check("arms-out skeleton, wrists overhead: the upper arms keep their modelled roll", worst < 30f && MathF.Abs(angle - 90f) < 1f,
            $"worst {worst:F0}° (180° is fully wrung), arms modelled {angle:F0}° from hanging");
    }

    static void ColliderPushesOut()
    {
        var body = new TentacleBodyShape();
        body.Add(new Vector3(0, 0.5f, 0), new Vector3(0, 1.5f, 0), 0.12f);
        var strand = new VerletStrand3(16) { PinStart = true, PinEnd = true, Gravity = default, Length = 2f, Drag = 5f };
        var collider = new TentacleBodyCollider();
        var guide = new Vector3[16];
        for (int i = 0; i < 16; i++) guide[i] = Vector3.Lerp(new Vector3(-0.8f, 1f, 0.03f), new Vector3(0.8f, 1f, 0.03f), i / 15f);
        strand.Place(guide);
        collider.Prepare(body, 16, 16, -1, 0.05f, new Vector3(-0.8f, 1f, 0.5f));
        collider.Gather(strand.Pos, guide);
        strand.Collider = collider;
        for (int f = 0; f < 120; f++) { strand.SetEnds(guide[0], guide[15]); strand.Step(1f / 60f); }
        float deepest = 0f;
        for (int i = 0; i < 15; i++) deepest = MathF.Max(deepest, body.Penetration(strand.Pos[i], strand.Pos[i + 1], 0f, -1));
        T.Check("a strand laid through a solid ends up outside it", deepest < 0.005f, $"deepest {deepest * 100:F1} cm");
    }

    /// Four limbs, hung upright with the wrists overhead: relief tentacles come up close beneath the body.
    static (float depth, float jump, int held) Strands(bool avoid)
    {
        var sim = new PipelineSim(0.8f, new Vector3(100, 12, -40));
        sim.Controller.Config.Arms = ArmPose.Overhead;
        sim.Controller.Config.ForceKind = LiftArchetype.Upright;
        var crew = new TentacleCrew();
        var handoff = new HandoffSettings();
        var shape = new TentacleBodyShape();
        var check = new TentacleBodyShape();
        Vector3 player = sim.Player.Position;
        for (int i = 0; i < 4; i++)
        {
            float a = 0.8f + i * MathF.Tau / 4;
            Vector3 root = player + new Vector3(MathF.Sin(a), 0, MathF.Cos(a)) * 2f;
            crew.Drivers[i].Start(root, MathF.Atan2(player.X - root.X, player.Z - root.Z), i * MathF.Tau / 4, 0);
        }
        sim.Run(0.5f);

        var near = new Vector3[4]; var far = new Vector3[4]; var valid = new[] { true, true, true, true };
        var joints = new Vector3[TentacleJoints.Count];
        var last = new Vector3[TentacleCrew.DriverCount][];
        float now = 0f, depth = 0f, jump = 0f;
        for (int f = 0; f < 720; f++)
        {
            now += PipelineSim.Dt;
            for (int l = 0; l < 4; l++)
            {
                near[l] = sim.PostedOf(TentacleJoints.SegmentStart(l < 2, (l & 1) == 0));
                far[l] = sim.PostedOf(TentacleJoints.HeldJoint(l < 2, (l & 1) == 0));
            }
            for (int j = 0; j < TentacleJoints.Count; j++) joints[j] = sim.PostedOf((BodyJoint)j);
            check.Build(joints, 1f);
            if (avoid) { shape.Build(joints, 1f); crew.Body = shape; }
            crew.Step(handoff, PipelineSim.Dt, now, sim.Controller.Lift, sim.Controller.Lift > 0.02f, player, near, far, valid,
                2.8f, 5f, 0.065f, p => new Vector3(p.X, player.Y, p.Z), (d, l) =>
                {
                    var s = SkinWrapSettings.Default(0.05f);
                    if (l < 2) { s.StartT = l == 0 ? 0.08f : 0.52f; s.EndT = s.StartT + 0.4f; }
                    crew.Drivers[d].SetSkin(sim.Forward, l < 2 ? LimbSkinProfile.Forearm() : LimbSkinProfile.Shin(), s);
                });
            Array.Clear(sim.Holding);
            for (int d = 0; d < TentacleCrew.DriverCount; d++)
                if (crew.Drivers[d].IsHolding && crew.AssignedLimb[d] >= 0) sim.Holding[crew.AssignedLimb[d]] = true;
            sim.Step();

            for (int d = 0; d < TentacleCrew.DriverCount; d++)
            {
                GrabTentacleDriver driver = crew.Drivers[d];
                if (f < 360 || !driver.IsHolding || !driver.HasWrapTarget) { last[d] = null!; continue; }
                ReadOnlySpan<Vector3> line = driver.Centerline;
                int limb = crew.AssignedLimb[d], coil = driver.WrapStartIndex;
                for (int i = 0; i < coil - 1; i++)
                    for (int c = 0; c < check.Count; c++)
                    {
                        TentacleBodyShape.Capsule cap = check.Capsules[c];
                        if (cap.Limb == limb || cap.Junction == limb && i >= coil - 4) continue;
                        depth = MathF.Max(depth, cap.Radius - TentacleBodyShape.Closest(line[i], line[i + 1], cap.A, cap.B, out _, out _));
                    }
                if (f > 600 && last[d] != null)
                    for (int i = 1; i < coil; i++) jump = MathF.Max(jump, Vector3.Distance(last[d][i], line[i]));
                last[d] = line.ToArray();
            }
        }
        int held = 0;
        foreach (bool h in sim.Holding) if (h) held++;
        return (depth, jump, held);
    }
}
