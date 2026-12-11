using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class RetargetTests
{
    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
    static float Deg(float r) => r * 180f / MathF.PI;

    static float WorstRigidityError(TentacleModelPose work, TentacleModelPose baseline, int rootBone)
    {
        float worst = 0f;
        for (int i = 0; i < work.Count; i++)
        {
            int p = work.Parent[i];
            if (p < 0 || i == rootBone) continue; // the body root legitimately slides relative to n_root
            float a = Vector3.Distance(work.Position[i], work.Position[p]);
            float b = Vector3.Distance(baseline.Position[i], baseline.Position[p]);
            worst = MathF.Max(worst, MathF.Abs(a - b));
        }
        return worst;
    }

    static readonly BodyJoint[] Structural =
    {
        BodyJoint.Pelvis, BodyJoint.Chest, BodyJoint.ShoulderL, BodyJoint.ShoulderR, BodyJoint.ElbowL, BodyJoint.ElbowR,
        BodyJoint.WristL, BodyJoint.WristR, BodyJoint.HipL, BodyJoint.HipR, BodyJoint.KneeL, BodyJoint.KneeR, BodyJoint.AnkleL, BodyJoint.AnkleR,
    };

    /// <summary>Worst miss on the structural joints (the head, neck and toes are deliberately aimed by direction and low-passed).</summary>
    static float StructuralError(TentacleModelPose work, BodyRig rig, ReadOnlySpan<Vector3> solved)
    {
        float worst = 0f;
        foreach (BodyJoint j in Structural) worst = MathF.Max(worst, Vector3.Distance(work.Position[rig[j]], solved[(int)j]));
        return worst;
    }

    static float WorstRotationStep(TentacleModelPose a, TentacleModelPose b)
    {
        float worst = 0f;
        for (int i = 0; i < a.Count; i++) worst = MathF.Max(worst, TentaclePoseMath.AngleBetween(a.Rotation[i], b.Rotation[i]));
        return worst;
    }

    static bool UnitRotations(TentacleModelPose pose)
    {
        for (int i = 0; i < pose.Count; i++)
        {
            float l = pose.Rotation[i].Length();
            if (!float.IsFinite(l) || MathF.Abs(l - 1f) > 1e-3f) return false;
        }
        return true;
    }

    public static void Run()
    {
        T.Section("P. Retargeter: rigid, continuous, lands on the solved pose");
        Identity();
        Hanging();
        Sweep();
        BendSweep();
        MirroredAndScaled();
    }

    static void Identity()
    {
        var body = SyntheticHumanoid.Create(); body.Resolve(LegConvention.Auto, out _);
        var work = body.Pose.Clone();
        var retarget = new TentacleBodyRetargeter();
        var res = retarget.Apply(work, body.Pose, body.Rig, body.Joints(body.Pose));
        float posDrift = 0f, rotDrift = 0f;
        for (int i = 0; i < work.Count; i++)
        {
            posDrift = MathF.Max(posDrift, Vector3.Distance(work.Position[i], body.Pose.Position[i]));
            rotDrift = MathF.Max(rotDrift, TentaclePoseMath.AngleBetween(work.Rotation[i], body.Pose.Rotation[i]));
        }
        T.Check("solving to the animated pose changes nothing", res.Ok && posDrift < 1e-4f && rotDrift < 2e-3f,
            $"pos drift={posDrift:E1} rot drift={Deg(rotDrift):F3}°");
    }

    static void Hanging()
    {
        foreach (var (label, pinJoints, y) in new[]
        {
            ("wrists", new[] { BodyJoint.WristL, BodyJoint.WristR }, 2.5f),
            ("ankles", new[] { BodyJoint.AnkleL, BodyJoint.AnkleR }, 2.5f),
        })
        {
            var body = SyntheticHumanoid.Create(); body.Resolve(LegConvention.Auto, out _);
            var sim = new SuspensionSim(body);
            var targets = new Vector3[pinJoints.Length];
            for (int i = 0; i < pinJoints.Length; i++) targets[i] = new Vector3(i == 0 ? 0.15f : -0.15f, y, 0f);
            for (int f = 0; f < 600; f++)
            {
                sim.Time += SuspensionSim.Dt;
                float t = sim.Time, p = Smooth((t - 0.6f) / 3f);
                var holds = new SuspensionHold[pinJoints.Length];
                for (int i = 0; i < holds.Length; i++)
                    holds[i] = new SuspensionHold { Active = true, Joint = pinJoints[i], Grip = Math.Clamp(t / 0.4f, 0f, 1f), Anchor = Vector3.Lerp(sim.Base(pinJoints[i]), targets[i], p) };
                sim.Solver.Step(SuspensionSim.Dt, sim.Baseline, Vector3.UnitZ, holds, 0f, Smooth((t - 0.6f) / 1.5f), sim.Settings);
            }
            var work = body.Pose.Clone();
            var res = new TentacleBodyRetargeter().Apply(work, body.Pose, body.Rig, sim.Solver.Solved);
            float structural = StructuralError(work, body.Rig, sim.Solver.Solved);
            T.Check($"{label}: structural joints land on the solved pose", res.Ok && structural < 0.04f, $"worst={structural * 100:F2} cm {res.Failure}");
            float anchorErr = 0f;
            for (int i = 0; i < pinJoints.Length; i++) anchorErr = MathF.Max(anchorErr, Vector3.Distance(work.Position[body.Rig[pinJoints[i]]], targets[i]));
            T.Check($"{label}: held bones sit on the tentacle anchors", anchorErr < 0.02f, $"worst={anchorErr * 100:F2} cm");
            T.Check($"{label}: every bone keeps its length (skinning stays valid)", WorstRigidityError(work, body.Pose, body.Rig.Root) < 2e-4f, $"worst={WorstRigidityError(work, body.Pose, body.Rig.Root):E1}");
            T.Check($"{label}: rotations stay unit and finite", UnitRotations(work));
            // Helper bones in a rigid group keep their relative transform (hand follows forearm untouched).
            int te = body.Find("j_te_l"), naka = body.Find("j_naka_a_l");
            Quaternion relBase = Quaternion.Inverse(body.Pose.Rotation[te]) * body.Pose.Rotation[naka];
            Quaternion relNow = Quaternion.Inverse(work.Rotation[te]) * work.Rotation[naka];
            T.Check($"{label}: untouched child bones keep their relative orientation", TentaclePoseMath.AngleBetween(relBase, relNow) < 1e-3f);
        }
    }

    /// <summary>The headline stability claim: during a whole ankle lift no bone rotation jumps between frames.</summary>
    static void Sweep()
    {
        foreach (var (label, joints, y, bent) in new[]
        {
            ("ankle lift (inversion)", new[] { BodyJoint.AnkleL, BodyJoint.AnkleR }, 2.5f, false),
            ("wrist hoist", new[] { BodyJoint.WristL, BodyJoint.WristR }, 2.5f, false),
            ("wrist hoist, hard-bent arms", new[] { BodyJoint.WristL, BodyJoint.WristR }, 2.5f, true),
            ("one wrist + opposite ankle", new[] { BodyJoint.WristL, BodyJoint.AnkleR }, 2.2f, false),
        })
        {
            var body = SyntheticHumanoid.Create(armsBentHard: bent); body.Resolve(LegConvention.Auto, out _);
            var sim = new SuspensionSim(body);
            var retarget = new TentacleBodyRetargeter();
            TentacleModelPose? prev = null;
            float worstStep = 0f, worstTime = 0f, worstJointErr = 0f, worstRigid = 0f;
            for (int f = 0; f < 720; f++)
            {
                sim.Time += SuspensionSim.Dt;
                float t = sim.Time, p = Smooth((t - 0.6f) / 3.5f);
                var holds = new SuspensionHold[joints.Length];
                for (int i = 0; i < holds.Length; i++)
                {
                    Vector3 target = new(joints[i] is BodyJoint.WristL or BodyJoint.AnkleL ? 0.15f : -0.15f, y, 0f);
                    holds[i] = new SuspensionHold { Active = true, Joint = joints[i], Grip = Math.Clamp(t / 0.4f, 0f, 1f), Anchor = Vector3.Lerp(sim.Base(joints[i]), target, p) };
                }
                sim.Solver.Step(SuspensionSim.Dt, sim.Baseline, Vector3.UnitZ, holds, 0f, Smooth((t - 0.6f) / 1.5f), sim.Settings);
                var work = body.Pose.Clone();
                var res = retarget.Apply(work, body.Pose, body.Rig, sim.Solver.Solved);
                worstJointErr = MathF.Max(worstJointErr, StructuralError(work, body.Rig, sim.Solver.Solved));
                worstRigid = MathF.Max(worstRigid, WorstRigidityError(work, body.Pose, body.Rig.Root));
                if (prev != null && t > 0.3f)
                {
                    float step = WorstRotationStep(prev, work);
                    if (step > worstStep) { worstStep = step; worstTime = t; }
                }
                prev = work;
            }
            // 20°/frame = 1200°/s: a real swing, not a flip. The old hinge roll could jump by 100°+ near a straight limb.
            T.Check($"{label}: no bone rotation jumps between frames", Deg(worstStep) < 30f, $"worst step={Deg(worstStep):F1}° at t={worstTime:F2}s");
            T.Check($"{label}: structural joints stay near the solved pose all the way", worstJointErr < 0.05f, $"worst={worstJointErr * 100:F2} cm");
            T.Check($"{label}: rigid at every frame", worstRigid < 3e-4f, $"worst={worstRigid:E1}");
        }
    }

    /// <summary>Slowly bends one elbow from straight to 100° and back; the upper-arm twist must vary smoothly even through straight.</summary>
    static void BendSweep()
    {
        var body = SyntheticHumanoid.Create(); body.Resolve(LegConvention.Auto, out _);
        var retarget = new TentacleBodyRetargeter();
        Vector3[] baseJoints = body.Joints(body.Pose);
        Vector3 shoulder = baseJoints[(int)BodyJoint.ShoulderL];
        float upper = Vector3.Distance(shoulder, baseJoints[(int)BodyJoint.ElbowL]);
        float lower = Vector3.Distance(baseJoints[(int)BodyJoint.ElbowL], baseJoints[(int)BodyJoint.WristL]);
        TentacleModelPose? prev = null;
        float worst = 0f;
        for (int step = 0; step <= 400; step++)
        {
            float bend = (step <= 200 ? step : 400 - step) * 0.5f * MathF.PI / 180f; // 0..100°, there and back
            Vector3[] solved = (Vector3[])baseJoints.Clone();
            // Upper arm straight down; forearm folds forward by `bend`.
            Vector3 elbow = shoulder + new Vector3(0f, -upper, 0f);
            Vector3 wrist = elbow + new Vector3(0f, -MathF.Cos(bend), MathF.Sin(bend)) * lower;
            solved[(int)BodyJoint.ElbowL] = elbow;
            solved[(int)BodyJoint.WristL] = wrist;
            var work = body.Pose.Clone();
            retarget.Apply(work, body.Pose, body.Rig, solved);
            if (prev != null) worst = MathF.Max(worst, TentaclePoseMath.AngleBetween(prev.Rotation[body.Rig[BodyJoint.ShoulderL]], work.Rotation[body.Rig[BodyJoint.ShoulderL]]));
            prev = work;
        }
        T.Check("upper-arm twist is smooth through a straight→bent→straight cycle", Deg(worst) < 1.2f, $"worst step per 0.5° of bend={Deg(worst):F2}°");
    }

    static void MirroredAndScaled()
    {
        var body = SyntheticHumanoid.Create(scale: 1.3f, seed: 21); body.Resolve(LegConvention.Auto, out _);
        var sim = new SuspensionSim(body);
        var pins = new[] { BodyJoint.WristL, BodyJoint.WristR };
        for (int f = 0; f < 540; f++)
        {
            sim.Time += SuspensionSim.Dt;
            float p = Smooth((sim.Time - 0.5f) / 3f);
            var holds = new SuspensionHold[2];
            for (int i = 0; i < 2; i++)
                holds[i] = new SuspensionHold { Active = true, Joint = pins[i], Grip = Math.Clamp(sim.Time / 0.4f, 0f, 1f), Anchor = Vector3.Lerp(sim.Base(pins[i]), new Vector3(i == 0 ? 0.4f : -0.4f, 3.2f, 0.1f), p) };
            sim.Solver.Step(SuspensionSim.Dt, sim.Baseline, Vector3.UnitZ, holds, 0f, Smooth((sim.Time - 0.5f) / 1.5f), sim.Settings);
        }
        var work = body.Pose.Clone();
        var res = new TentacleBodyRetargeter().Apply(work, body.Pose, body.Rig, sim.Solver.Solved);
        float err13 = StructuralError(work, body.Rig, sim.Solver.Solved);
        T.Check("a 1.3x character with different bone orientations hangs correctly", res.Ok && err13 < 0.045f && WorstRigidityError(work, body.Pose, body.Rig.Root) < 3e-4f,
            $"structural err={err13 * 100:F2} cm");
        // Partial blend (the ease-in at grab time) must also be a valid skeleton.
        var blended = new Vector3[TentacleJoints.Count];
        TentacleSuspensionSolver.Blend(sim.Baseline, sim.Solver.Solved, 0.4f, blended);
        var work2 = body.Pose.Clone();
        var res2 = new TentacleBodyRetargeter().Apply(work2, body.Pose, body.Rig, blended);
        float err2 = StructuralError(work2, body.Rig, blended);
        T.Check("a 40% blend toward the solved pose is still a rigid skeleton", res2.Ok && WorstRigidityError(work2, body.Pose, body.Rig.Root) < 3e-4f && err2 < 0.06f,
            $"structural err={err2 * 100:F2} cm");
    }
}
