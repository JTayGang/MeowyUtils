using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class RetargetTests
{
    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
    static float Deg(float r) => r * 180f / MathF.PI;

    static TentacleModelPose Apply(SuspensionSim sim, float blend = 1f)
    {
        var work = sim.Anim.Clone();
        sim.Map.Apply(work, sim.Anim, sim.Ragdoll, sim.Animation, Quaternion.Identity, Vector3.One, blend);
        return work;
    }

    /// <summary>Worst change of any parent-child distance. The body root may slide and the shoulders may shrug.</summary>
    static float Stretch(SuspensionSim sim, TentacleModelPose work, bool shoulders)
    {
        float worst = 0f;
        for (int i = 0; i < work.Count; i++)
        {
            int p = work.Parent[i];
            if (p < 0 || i == sim.Body.Rig.Root) continue;
            bool shoulder = i == sim.Body.Rig[BodyJoint.ShoulderL] || i == sim.Body.Rig[BodyJoint.ShoulderR];
            if (shoulder != shoulders) continue;
            float a = Vector3.Distance(work.Position[i], work.Position[p]), b = Vector3.Distance(sim.Anim.Position[i], sim.Anim.Position[p]);
            worst = MathF.Max(worst, MathF.Abs(a - b));
        }
        return worst;
    }

    /// <summary>Sine of the angle by which a foot points sideways out of its own shin's front-back plane.</summary>
    static float FootYaw(SuspensionSim sim, TentacleModelPose work, bool left)
    {
        BodyRig rig = sim.Body.Rig;
        int knee = rig[left ? BodyJoint.KneeL : BodyJoint.KneeR], ankle = rig[left ? BodyJoint.AnkleL : BodyJoint.AnkleR];
        int toe = rig[left ? BodyJoint.ToeL : BodyJoint.ToeR];
        Quaternion gained = work.Rotation[knee] * Quaternion.Inverse(sim.Anim.Rotation[knee]);
        Vector3 lateral = Vector3.Transform(Vector3.UnitX, gained);
        return MathF.Abs(Vector3.Dot(Vector3.Normalize(work.Position[toe] - work.Position[ankle]), lateral));
    }

    static void ArmGeometry()
    {
        Vector3 shoulder = new(0.1f, 1.2f, -0.05f);
        Vector3 requested = shoulder + new Vector3(0.26f, -0.22f, 0.17f);
        Vector3 preferred = shoulder + new Vector3(0.18f, -0.20f, 0.11f);
        const float upper = 0.31f, lower = 0.25f;
        bool solved = TentacleHingeMath.TrySolveTwoBoneArm(shoulder, requested, preferred, Vector3.UnitZ,
            upper, lower, out TentacleArmSolution result);
        float upperError = solved ? MathF.Abs(Vector3.Distance(shoulder, result.Elbow) - upper) : float.MaxValue;
        float lowerError = solved ? MathF.Abs(Vector3.Distance(result.Elbow, result.Wrist) - lower) : float.MaxValue;
        Vector3 axis = solved ? Vector3.Normalize(result.Wrist - shoulder) : Vector3.UnitY;
        Vector3 wantedPole = solved ? Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(preferred - shoulder, axis)) : Vector3.UnitX;
        Vector3 actualPole = solved ? Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(result.Elbow - shoulder, axis)) : Vector3.UnitX;
        T.Check("two-bone arm: feasible targets preserve both measured bone lengths and the preferred elbow side",
            solved && upperError < 1e-5f && lowerError < 1e-5f && Vector3.Dot(wantedPole, actualPole) > 0.999f,
            $"upper={upperError:E1} lower={lowerError:E1} pole={(solved ? Vector3.Dot(wantedPole, actualPole) : 0f):F3}");
        T.Check("two-bone arm: elbow flex stays inside the retargeter's 0–145° hinge range",
            solved && result.FlexionRadians >= -1e-5f && result.FlexionRadians <= 145f * MathF.PI / 180f + 1e-5f,
            solved ? $"flex={Deg(result.FlexionRadians):F1}°" : "solver rejected a feasible arm");

        bool farSolved = TentacleHingeMath.TrySolveTwoBoneArm(shoulder, shoulder + new Vector3(0f, 1.2f, 0f),
            preferred, Vector3.UnitZ, upper, lower, out TentacleArmSolution far);
        T.Check("two-bone arm: an overextended wrist is projected to full reach without stretching",
            farSolved && MathF.Abs(Vector3.Distance(shoulder, far.Wrist) - (upper + lower)) < 1e-5f
                && far.ReachError > 0.5f && far.FlexionRadians < 1e-4f,
            farSolved ? $"reach error={far.ReachError:F3}m" : "solver rejected an overextended target");

        bool nearSolved = TentacleHingeMath.TrySolveTwoBoneArm(shoulder, shoulder, preferred, Vector3.UnitZ,
            upper, lower, out TentacleArmSolution near);
        T.Check("two-bone arm: a wrist target inside the elbow-clearance radius clamps to the maximum bend",
            nearSolved && near.ReachError > 0.1f && MathF.Abs(Deg(near.FlexionRadians) - 145f) < 0.02f,
            nearSolved ? $"flex={Deg(near.FlexionRadians):F2}° error={near.ReachError:F3}m" : "solver rejected a folded target");
        T.Check("two-bone arm: degenerate bone lengths return a safe failure",
            !TentacleHingeMath.TrySolveTwoBoneArm(shoulder, requested, preferred, Vector3.UnitZ, 0f, lower, out _));
    }

    static void AsymmetricSkeletons()
    {
        foreach (float scale in new[] { 0.6f, 1.35f })
        {
            var body = SyntheticHumanoid.Create(scale: scale, seed: 19, armsBentHard: true, shoulderHelpers: true);
            int leftShoulder = body.Find("j_ude_a_l"), leftElbow = body.Find("j_ude_b_l");
            Vector3 upper = Vector3.Normalize(body.Pose.Position[leftElbow] - body.Pose.Position[leftShoulder]);
            body.Pose.TranslateSubtree(leftElbow, upper * (0.05f * scale)); // distinctly longer left upper arm
            int rightElbow = body.Find("j_ude_b_r"), rightWrist = body.Find("j_te_r");
            Vector3 forearm = Vector3.Normalize(body.Pose.Position[rightWrist] - body.Pose.Position[rightElbow]);
            body.Pose.TranslateSubtree(rightWrist, forearm * (0.01f * scale)); // slightly longer right forearm
            bool resolved = body.Resolve(LegConvention.Auto, out string failure);
            if (!resolved)
            {
                T.Check($"asymmetric scale {scale:F2}: modified skeleton still resolves", false, failure);
                continue;
            }
            BodyMetrics metrics = BodyMetrics.FromJoints(body.Joints(body.Pose));
            float measuredLeft = Vector3.Distance(body.Pose.Position[body.Rig[BodyJoint.ShoulderL]], body.Pose.Position[body.Rig[BodyJoint.ElbowL]])
                + Vector3.Distance(body.Pose.Position[body.Rig[BodyJoint.ElbowL]], body.Pose.Position[body.Rig[BodyJoint.WristL]]);
            float measuredRight = Vector3.Distance(body.Pose.Position[body.Rig[BodyJoint.ShoulderR]], body.Pose.Position[body.Rig[BodyJoint.ElbowR]])
                + Vector3.Distance(body.Pose.Position[body.Rig[BodyJoint.ElbowR]], body.Pose.Position[body.Rig[BodyJoint.WristR]]);
            T.Check($"asymmetric scale {scale:F2}: hold metrics retain each arm's independent reach",
                MathF.Abs(metrics.ArmLengthFor(0) - measuredLeft) < 1e-5f
                    && MathF.Abs(metrics.ArmLengthFor(1) - measuredRight) < 1e-5f
                    && MathF.Abs(metrics.ArmLengthFor(0) - metrics.ArmLengthFor(1)) > 0.02f * scale,
                $"left={metrics.ArmLengthFor(0):F3}m right={metrics.ArmLengthFor(1):F3}m mean={metrics.ArmLength:F3}m");

            var sim = new SuspensionSim(body);
            var pins = new[]
            {
                (BodyJoint.WristL, sim.Base(BodyJoint.WristL) + new Vector3(0.12f * scale, 0.42f * scale, 0.04f * scale)),
                (BodyJoint.WristR, sim.Base(BodyJoint.WristR) + new Vector3(-0.12f * scale, 0.42f * scale, 0.04f * scale)),
            };
            var holds = SuspensionTests.Lift(sim, pins);
            sim.Run(8f, holds, t => Smooth((t - 0.4f) / 1.5f));
            TentacleModelPose work = Apply(sim);
            float lengthError = 0f, endpointMiss = 0f;
            foreach (bool left in new[] { true, false })
            {
                BodyJoint shoulder = left ? BodyJoint.ShoulderL : BodyJoint.ShoulderR;
                BodyJoint elbow = left ? BodyJoint.ElbowL : BodyJoint.ElbowR;
                BodyJoint wrist = left ? BodyJoint.WristL : BodyJoint.WristR;
                int s = body.Rig[shoulder], e = body.Rig[elbow], w = body.Rig[wrist];
                lengthError = MathF.Max(lengthError, MathF.Abs(Vector3.Distance(work.Position[s], work.Position[e])
                    - Vector3.Distance(sim.Anim.Position[s], sim.Anim.Position[e])));
                lengthError = MathF.Max(lengthError, MathF.Abs(Vector3.Distance(work.Position[e], work.Position[w])
                    - Vector3.Distance(sim.Anim.Position[e], sim.Anim.Position[w])));
                endpointMiss = MathF.Max(endpointMiss, Vector3.Distance(work.Position[w], sim.Now(wrist)));
            }
            T.Check($"asymmetric scale {scale:F2}: retarget preserves each arm's own segment lengths",
                lengthError < 4e-4f, $"worst segment error={lengthError:E1}");
            T.Check($"asymmetric scale {scale:F2}: both retargeted wrists follow the simulated skeleton",
                endpointMiss < 0.05f * scale + 0.003f, $"worst wrist miss={endpointMiss * 100:F2}cm");
        }
    }

    public static void Run()
    {
        T.Section("P. Skeleton output");
        ArmGeometry();
        AsymmetricSkeletons();

        var still = SuspensionSim.New();
        still.Ragdoll.Step(0f, still.Animation, Array.Empty<SuspensionHold>(), 0f, 0f, still.Settings);
        var same = Apply(still);
        float pos = 0f, rot = 0f;
        for (int i = 0; i < same.Count; i++)
        {
            pos = MathF.Max(pos, Vector3.Distance(same.Position[i], still.Anim.Position[i]));
            rot = MathF.Max(rot, TentaclePoseMath.AngleBetween(same.Rotation[i], still.Anim.Rotation[i]));
        }
        T.Check("an unmoved ragdoll leaves the skeleton unchanged", pos < 1e-4f && Deg(rot) < 0.1f, $"pos={pos:E1} rot={Deg(rot):F3}°");

        foreach (var (label, joints, struggle) in new[]
        {
            ("wrists", new[] { BodyJoint.WristL, BodyJoint.WristR }, 0f),
            ("ankles (inversion)", new[] { BodyJoint.AnkleL, BodyJoint.AnkleR }, 0f),
            ("one wrist + opposite ankle", new[] { BodyJoint.WristL, BodyJoint.AnkleR }, 0f),
            ("wrists, struggling hard", new[] { BodyJoint.WristL, BodyJoint.WristR }, 1f),
        })
        {
            var sim = SuspensionSim.New();
            sim.Settings.Struggle = struggle;
            var pins = new (BodyJoint, Vector3)[joints.Length];
            for (int i = 0; i < joints.Length; i++)
                pins[i] = (joints[i], new Vector3(joints[i] is BodyJoint.WristL or BodyJoint.AnkleL ? 0.18f : -0.18f, 2.5f, 0f));
            var holds = SuspensionTests.Lift(sim, pins);
            TentacleModelPose? previous = null;
            float step = 0f, stretch = 0f, shrug = 0f, yaw = 0f;
            sim.Run(12f, holds, t => Smooth((t - 0.4f) / 1.5f), each: () =>
            {
                var work = Apply(sim);
                stretch = MathF.Max(stretch, Stretch(sim, work, false));
                shrug = MathF.Max(shrug, Stretch(sim, work, true));
                yaw = MathF.Max(yaw, MathF.Max(FootYaw(sim, work, true), FootYaw(sim, work, false)));
                if (previous != null)
                    for (int i = 0; i < work.Count; i++) step = MathF.Max(step, TentaclePoseMath.AngleBetween(previous.Rotation[i], work.Rotation[i]));
                previous = work;
            });
            float miss = 0f;
            foreach (var (j, target) in pins) miss = MathF.Max(miss, Vector3.Distance(previous!.Position[sim.Body.Rig[j]], target));
            T.Check($"{label}: held bones sit on the anchors", miss < 0.03f, $"worst={miss * 100:F2} cm");
            T.Check($"{label}: bones keep their length (shoulders shrug at most 3 cm)", stretch < 3e-4f && shrug < 0.032f, $"other={stretch:E1} shoulder={shrug * 100:F1} cm");
            T.Check($"{label}: no bone rotation jumps between frames", Deg(step) < 20f, $"worst={Deg(step):F1}°/frame");
            T.Check($"{label}: feet stay pointing along their shins", yaw < 0.45f, $"worst yaw={Deg(MathF.Asin(MathF.Min(1f, yaw))):F1}°");
            var off = Apply(sim, 0f);
            float residue = 0f;
            for (int i = 0; i < off.Count; i++) residue = MathF.Max(residue, Vector3.Distance(off.Position[i], sim.Anim.Position[i]));
            T.Check($"{label}: blend 0 is exactly the animation", residue < 1e-4f, $"residue={residue:E1}");
        }

        HungSkeleton();
    }

    /// <summary>The face is its own skeleton whose root copies the body's head bone before we pose.</summary>
    static void HungSkeleton()
    {
        var sim = SuspensionSim.New();
        var pins = new[] { (BodyJoint.AnkleL, new Vector3(0.12f, 2.5f, 0f)), (BodyJoint.AnkleR, new Vector3(-0.12f, 2.5f, 0f)) };
        sim.Run(8f, SuspensionTests.Lift(sim, pins), t => Smooth(t));
        var work = Apply(sim);
        int head = sim.Body.Rig[BodyJoint.Head];
        Vector3 was = sim.Anim.Position[head], now = work.Position[head];
        Quaternion wasTurn = sim.Anim.Rotation[head], nowTurn = work.Rotation[head];

        Vector3 root = was; Quaternion rootTurn = wasTurn;
        TentacleRagdollRig.Follow(was, wasTurn, now, nowTurn, ref root, ref rootTurn);
        T.Check("hung skeleton: its root lands exactly on the posed head bone", Vector3.Distance(root, now) < 1e-5f && TentaclePoseMath.AngleBetween(rootTurn, nowTurn) < 2e-3f,
            $"head moved {Vector3.Distance(was, now) * 100:F0} cm; err={Vector3.Distance(root, now):E1}");

        Vector3 nose = was + new Vector3(0f, 0.04f, 0.09f); Quaternion noseTurn = wasTurn;
        Vector3 local = Vector3.Transform(nose - was, Quaternion.Inverse(wasTurn));
        TentacleRagdollRig.Follow(was, wasTurn, now, nowTurn, ref nose, ref noseTurn);
        Vector3 expected = now + Vector3.Transform(local, nowTurn);
        T.Check("hung skeleton: face bones keep their place on the head", Vector3.Distance(nose, expected) < 1e-4f, $"err={Vector3.Distance(nose, expected):E1}");
    }
}
