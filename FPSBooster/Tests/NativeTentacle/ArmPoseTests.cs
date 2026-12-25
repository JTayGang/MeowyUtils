using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;
using System.Text;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>Arm poses end to end: the wrists gathered overhead or held behind the back must be reachable by the solver without folding the arms through the body.</summary>
static class ArmPoseTests
{
    static readonly BodyJoint[] Spine = { BodyJoint.Pelvis, BodyJoint.Spine1, BodyJoint.Spine2, BodyJoint.Chest, BodyJoint.Neck };

    /// <summary>A lift with the given limbs held and arm style, run until it has settled.</summary>
    static float _forwardSign = 1f;

    static PipelineSim Lift(ArmPose arms, int[] limbs, float seconds = 10f, int seed = 0, float variety = 0f, LiftArchetype? kind = null, float yaw = 0.8f)
    {
        var sim = new PipelineSim(yaw, new Vector3(100f, 12f, -40f));
        sim.Controller.Config.Arms = arms;
        sim.Controller.Config.PoseVariety = variety;
        sim.Controller.Config.PoseSeed = seed;
        sim.Controller.Config.ForceKind = kind;
        sim.Run(0.5f);
        _forwardSign = ForwardSign(sim);
        foreach (int l in limbs) sim.Holding[l] = true;
        sim.Run(seconds);
        return sim;
    }

    /// <summary>Metrics describing whether a posed body looks right, all in metres at body scale 1.</summary>
    sealed class Report
    {
        public float LowestCore, WristAnchorErr, AnkleAnchorErr, WristGap, ElbowFlexL, ElbowFlexR, HeadClearance, TorsoClearanceL, TorsoClearanceR, MaxGap;
        public float WristsBehindBackBy;    // how far behind the spine plane the wrists are (positive = behind)
        public int Resets;
    }

    static Vector3 Local(PipelineSim sim, BodyJoint j) => sim.ToModel(sim.PostedOf(j));

    static float SegmentDistance(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(1e-6f, ab.LengthSquared()), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }

    static float ToSpine(PipelineSim sim, Vector3 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i + 1 < Spine.Length; i++) best = MathF.Min(best, SegmentDistance(p, sim.PostedOf(Spine[i]), sim.PostedOf(Spine[i + 1])));
        return best;
    }

    static float Flexion(Vector3 shoulder, Vector3 elbow, Vector3 wrist)
    {
        Vector3 up = Vector3.Normalize(shoulder - elbow), fore = Vector3.Normalize(wrist - elbow);
        return MathF.PI - MathF.Acos(Math.Clamp(Vector3.Dot(up, fore), -1f, 1f));   // 0 = straight
    }

    /// <summary>+1 or -1: which way cross(left - right shoulder, neck - pelvis) points relative to the body's own front, taken from the standing pose where the toes lead the ankles.</summary>
    static float ForwardSign(PipelineSim sim)
    {
        Vector3 across = sim.PostedOf(BodyJoint.HipL) - sim.PostedOf(BodyJoint.HipR), up = sim.PostedOf(BodyJoint.Spine1) - sim.PostedOf(BodyJoint.Pelvis);
        Vector3 toe = (sim.PostedOf(BodyJoint.ToeL) - sim.PostedOf(BodyJoint.AnkleL)) + (sim.PostedOf(BodyJoint.ToeR) - sim.PostedOf(BodyJoint.AnkleR));
        return MathF.Sign(Vector3.Dot(Vector3.Cross(across, up), toe));
    }

    static Report Measure(PipelineSim sim, float forwardSign)
    {
        var r = new Report();
        r.WristAnchorErr = MathF.Max(Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.Controller.Holds[0].Anchor), Vector3.Distance(sim.PostedOf(BodyJoint.WristR), sim.Controller.Holds[1].Anchor));
        // the ankles are what carries a bound body, so they must sit on their anchors
        for (int i = 2; i < 4; i++)
            if (sim.Controller.Holds[i].Active)
                r.AnkleAnchorErr = MathF.Max(r.AnkleAnchorErr, Vector3.Distance(sim.PostedOf(i == 2 ? BodyJoint.AnkleL : BodyJoint.AnkleR), sim.Controller.Holds[i].Anchor));
        // a free foot may dangle near the floor; what must stay clear of it is the torso and the head
        r.LowestCore = MathF.Min(MathF.Min(Local(sim, BodyJoint.Pelvis).Y, Local(sim, BodyJoint.Chest).Y), MathF.Min(Local(sim, BodyJoint.Neck).Y, Local(sim, BodyJoint.Head).Y));
        r.WristGap = Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.PostedOf(BodyJoint.WristR));
        r.ElbowFlexL = Flexion(sim.PostedOf(BodyJoint.ShoulderL), sim.PostedOf(BodyJoint.ElbowL), sim.PostedOf(BodyJoint.WristL)) * 180f / MathF.PI;
        r.ElbowFlexR = Flexion(sim.PostedOf(BodyJoint.ShoulderR), sim.PostedOf(BodyJoint.ElbowR), sim.PostedOf(BodyJoint.WristR)) * 180f / MathF.PI;
        // the head's centre sits above the Head joint along the neck direction
        Vector3 headAxis = Vector3.Normalize(sim.PostedOf(BodyJoint.Head) - sim.PostedOf(BodyJoint.Neck));
        Vector3 headCentre = sim.PostedOf(BodyJoint.Head) + headAxis * 0.10f * sim.Metrics.Scale;
        r.HeadClearance = float.MaxValue;
        for (int s = 0; s < 2; s++)
        {
            var e = s == 0 ? BodyJoint.ElbowL : BodyJoint.ElbowR; var w = s == 0 ? BodyJoint.WristL : BodyJoint.WristR; var sh = s == 0 ? BodyJoint.ShoulderL : BodyJoint.ShoulderR;
            r.HeadClearance = MathF.Min(r.HeadClearance, MathF.Min(SegmentDistance(headCentre, sim.PostedOf(sh), sim.PostedOf(e)), SegmentDistance(headCentre, sim.PostedOf(e), sim.PostedOf(w))));
        }
        r.TorsoClearanceL = MinToTorso(sim, BodyJoint.ElbowL, BodyJoint.WristL);
        r.TorsoClearanceR = MinToTorso(sim, BodyJoint.ElbowR, BodyJoint.WristR);
        r.MaxGap = sim.MaxGap; r.Resets = sim.Resets;
        // behind the back: the body's own +Z is forward; the chest-to-pelvis axis gives its up
        // the lumbar frame (hips across, lower spine up): the wrists belong on the back of the waist, and a hanging spine curves
        Vector3 up = Vector3.Normalize(sim.PostedOf(BodyJoint.Spine1) - sim.PostedOf(BodyJoint.Pelvis));
        Vector3 across = Vector3.Normalize(sim.PostedOf(BodyJoint.HipL) - sim.PostedOf(BodyJoint.HipR));
        Vector3 forward = forwardSign * Vector3.Normalize(Vector3.Cross(across, up));
        Vector3 mid = 0.5f * (sim.PostedOf(BodyJoint.WristL) + sim.PostedOf(BodyJoint.WristR));
        r.WristsBehindBackBy = -Vector3.Dot(mid - sim.PostedOf(BodyJoint.Spine1), forward);
        return r;
    }

    static float MinToTorso(PipelineSim sim, BodyJoint elbow, BodyJoint wrist)
    {
        float best = float.MaxValue;
        Vector3 a = sim.PostedOf(elbow), b = sim.PostedOf(wrist);
        for (int k = 0; k <= 8; k++) best = MathF.Min(best, ToSpine(sim, Vector3.Lerp(a, b, k / 8f)));
        return best;
    }

    static string Describe(Report r)
        => $"torsoLowest={r.LowestCore * 100:F0}cm wristErr={r.WristAnchorErr * 100:F1}cm ankleErr={r.AnkleAnchorErr * 100:F1}cm gap={r.WristGap * 100:F0}cm elbowFlex={r.ElbowFlexL:F0}°/{r.ElbowFlexR:F0}° headClear={r.HeadClearance * 100:F0}cm torsoClear={MathF.Min(r.TorsoClearanceL, r.TorsoClearanceR) * 100:F0}cm backBy={r.WristsBehindBackBy * 100:F0}cm jointGap={r.MaxGap * 100:F1}cm resets={r.Resets}";

    static void Dump(string dir, string name, PipelineSim sim)
    {
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        for (int j = 0; j < (int)BodyJoint.Count; j++)
        {
            Vector3 p = Local(sim, (BodyJoint)j);
            sb.AppendLine($"{(BodyJoint)j},{p.X:F4},{p.Y:F4},{p.Z:F4}");
        }
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = sim.ToModel(sim.Controller.Holds[i].Anchor);
            sb.AppendLine($"Anchor{i},{a.X:F4},{a.Y:F4},{a.Z:F4}");
        }
        File.WriteAllText(Path.Combine(dir, name + ".csv"), sb.ToString());
    }

    /// <summary>Behind the back with all four limbs: the wrists are tied, so the ankles are the anchors that matter.</summary>
    static bool IsBound(ArmPose arms, int[] limbs) => arms == ArmPose.BehindBack && limbs.Length == 4;

    /// <summary>Runs many random rolls of one arm style and reports the worst case of each measure, plus which seed produced it.</summary>
    static void Sweep(string label, ArmPose arms, int[] limbs, int seeds, Func<Report, PipelineSim, string?> verdict, string outDir)
    {
        string? firstBad = null; int bad = 0;
        float worstErr = 0, worstGap = 0, minHead = 9, minTorso = 9, worstJoint = 0; int resets = 0, notSuspended = 0;
        var kinds = new Dictionary<LiftArchetype, int>();
        for (int seed = 1; seed <= seeds; seed++)
        {
            var sim = Lift(arms, limbs, variety: 1f, seed: seed, yaw: 0.37f * seed);
            var r = Measure(sim, _forwardSign);
            worstErr = MathF.Max(worstErr, IsBound(arms, limbs) ? r.AnkleAnchorErr : r.WristAnchorErr); worstGap = MathF.Max(worstGap, r.WristGap);
            minHead = MathF.Min(minHead, r.HeadClearance); minTorso = MathF.Min(minTorso, MathF.Min(r.TorsoClearanceL, r.TorsoClearanceR));
            worstJoint = MathF.Max(worstJoint, r.MaxGap); resets += r.Resets;
            if (sim.Controller.Phase != HoldPhase.Suspended) notSuspended++;
            kinds[sim.Controller.Pose.Kind] = kinds.GetValueOrDefault(sim.Controller.Pose.Kind) + 1;
            string? why = r.LowestCore < 0.35f ? $"collapsed: torso or head only {r.LowestCore * 100:F0}cm above the floor" : verdict(r, sim);
            if (why != null) { bad++; firstBad ??= $"seed {seed} ({sim.Controller.Pose.Kind}): {why}"; Dump(outDir, $"bad_{label}_{seed}", sim); }
        }
        string mix = string.Join(" ", kinds.Select(k => $"{k.Key}={k.Value}"));
        T.Check($"{label}: {seeds} random lifts all settle suspended, on their anchors, joints intact",
            bad == 0 && notSuspended == 0 && resets == 0,
            $"worst {(IsBound(arms, limbs) ? "ankle anchor (wrists are tied to the back)" : "anchor")} {worstErr * 100:F1}cm, joint gap {worstJoint * 100:F1}cm, min head clearance {minHead * 100:F0}cm, min torso clearance {minTorso * 100:F0}cm, resets {resets}; {mix}" + (firstBad != null ? $"; {bad} bad, first {firstBad}" : ""));
    }

    /// <summary>How much further left the left joint is than the right, in the body's own shoulder line; negative is crossed.</summary>
    static float Apart(PipelineSim sim, BodyJoint left, BodyJoint right)
        => Vector3.Dot(sim.PostedOf(left) - sim.PostedOf(right), Vector3.Normalize(sim.PostedOf(BodyJoint.ShoulderL) - sim.PostedOf(BodyJoint.ShoulderR)));

    static float ForearmDistance(PipelineSim sim)
        => TentacleBodyShape.Closest(sim.PostedOf(BodyJoint.ElbowL), sim.PostedOf(BodyJoint.WristL),
            sim.PostedOf(BodyJoint.ElbowR), sim.PostedOf(BodyJoint.WristR), out _, out _);

    /// <summary>Bound arms in every shape of lift, limp and struggling, judged on every frame after the grips close.</summary>
    static void Orientations()
    {
        foreach (LiftArchetype kind in Enum.GetValues<LiftArchetype>())
        {
            float elbows = 9f, wrists = 9f, forearms = 9f, torso = 9f, core = 9f, ankle = 0f, gap = 0f;
            bool shape = true, settled = true;
            for (int seed = 1; seed <= 8; seed++)
            {
                var sim = new PipelineSim(0.37f * seed, new Vector3(100f, 12f, -40f));
                sim.Controller.Config.Arms = ArmPose.BehindBack;
                sim.Controller.Config.PoseVariety = 1f; sim.Controller.Config.PoseSeed = seed; sim.Controller.Config.ForceKind = kind;
                sim.Settings.Struggle = seed % 2 == 0 ? 0f : 0.3f;
                sim.Run(0.5f);
                for (int l = 0; l < 4; l++) sim.Holding[l] = true;
                for (int f = 0; f < 60 * 12; f++)
                {
                    sim.Step();
                    if (f < 60) continue;
                    elbows = MathF.Min(elbows, Apart(sim, BodyJoint.ElbowL, BodyJoint.ElbowR));
                    wrists = MathF.Min(wrists, Apart(sim, BodyJoint.WristL, BodyJoint.WristR));
                    forearms = MathF.Min(forearms, ForearmDistance(sim));
                }
                torso = MathF.Min(torso, MathF.Min(MinToTorso(sim, BodyJoint.ElbowL, BodyJoint.WristL), MinToTorso(sim, BodyJoint.ElbowR, BodyJoint.WristR)));
                foreach (var j in new[] { BodyJoint.Pelvis, BodyJoint.Chest, BodyJoint.Neck, BodyJoint.Head }) core = MathF.Min(core, Local(sim, j).Y);
                for (int i = 2; i < 4; i++) ankle = MathF.Max(ankle, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
                gap = MathF.Max(gap, sim.MaxGap);
                shape &= sim.Controller.Pose.Kind == kind && sim.Controller.ArmsInEffect == ArmPose.BehindBack;
                settled &= sim.Controller.Phase == HoldPhase.Suspended && sim.Resets == 0
                    && sim.Controller.Holds[TentacleHoldController.BackSupport].Active == (kind != LiftArchetype.Inverted);
            }
            T.Check($"behind the back, {kind}: elbows and wrists never cross and forearms never pass through each other",
                elbows > 0.15f && wrists > 0.02f && forearms > 0.04f, $"elbows ≥{elbows * 100:F0}cm, wrists ≥{wrists * 100:F0}cm, forearm axes ≥{forearms * 100:F1}cm apart");
            T.Check($"behind the back, {kind}: the shape asked for is used, held up clear of the floor, arms outside the torso",
                shape && settled && core > 0.35f && torso > 0.1f && ankle < 0.03f && gap < 0.03f,
                $"torso/head ≥{core * 100:F0}cm up, forearms ≥{torso * 100:F0}cm off the spine, ankle err {ankle * 100:F1}cm, joint gap {gap * 100:F1}cm");
        }

        {
            var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
            sim.Controller.Config.Arms = ArmPose.BehindBack;
            sim.Controller.Config.Style = HoldStyle.PinToGround;
            sim.Settings.Struggle = 0f; // a struggling pin heaves on purpose
            sim.Run(0.5f);
            for (int l = 0; l < 4; l++) sim.Holding[l] = true;
            sim.Run(12f);
            var before = (Vector3[])sim.PostedWorld.Clone();
            sim.Run(0.5f);
            float motion = 0f;
            for (int j = 0; j < before.Length; j++) motion = MathF.Max(motion, Vector3.Distance(before[j], sim.PostedWorld[j]));
            T.Check("behind the back while pinned to the ground: face down, held down and at rest", sim.Controller.ArmsInEffect == ArmPose.BehindBack
                && Local(sim, BodyJoint.Chest).Y < 0.35f && Local(sim, BodyJoint.Pelvis).Y < 0.35f && Apart(sim, BodyJoint.ElbowL, BodyJoint.ElbowR) > 0.15f && motion < 0.02f,
                $"chest {Local(sim, BodyJoint.Chest).Y * 100:F0}cm, pelvis {Local(sim, BodyJoint.Pelvis).Y * 100:F0}cm up, moved {motion * 100:F1}cm in 0.5 s");
        }
    }

    /// <summary>Binding, losing a grip part way (back to spread arms) and being dropped must all be continuous.</summary>
    static void Transitions()
    {
        float worst = 0f; string where = "";
        foreach (LiftArchetype kind in Enum.GetValues<LiftArchetype>())
        {
            var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
            sim.Controller.Config.Arms = ArmPose.BehindBack;
            sim.Controller.Config.PoseVariety = 1f; sim.Controller.Config.PoseSeed = 5; sim.Controller.Config.ForceKind = kind;
            sim.Run(0.5f);
            TentacleModelPose? previous = null;
            void Watch(float seconds, string phase)
            {
                for (int f = 0; f < (int)(seconds * 60f); f++)
                {
                    sim.Step();
                    if (previous != null)
                        foreach (int bone in sim.Body.Rig.Bone)
                        {
                            float step = TentaclePoseMath.AngleBetween(previous.Rotation[bone], sim.Work.Rotation[bone]) * 180f / MathF.PI;
                            if (step > worst) { worst = step; where = $"{kind}, {phase}"; }
                        }
                    previous = sim.Work.Clone();
                }
            }
            for (int l = 0; l < 4; l++) sim.Holding[l] = true;
            Watch(6f, "binding");
            sim.Holding[3] = false;
            Watch(3f, "one ankle let go");
        }
        T.Check("binding in any shape, then losing an ankle grip, never snaps a bone", worst < 25f, $"worst {worst:F1}°/frame ({where})");
    }

    /// <summary>Turning the character under a held body (right-mouse drag) must not turn what is drawn.</summary>
    static void Facing()
    {
        var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f)) { HoldFacing = true };
        sim.Settings.Struggle = 0f;
        sim.Run(0.5f);
        for (int l = 0; l < 4; l++) sim.Holding[l] = true;
        sim.Run(10f);
        var before = (Vector3[])sim.PostedWorld.Clone();
        for (int f = 0; f < 120; f++)
        {
            sim.Player = new PlayerFrame { Position = sim.Player.Position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f + f * 0.03f) };
            sim.Step();
        }
        float moved = 0f;
        for (int j = 0; j < before.Length; j++) moved = MathF.Max(moved, Vector3.Distance(before[j], sim.PostedWorld[j]));
        T.Check("a held body keeps its facing while the character turns underneath it", moved < 0.03f, $"worst joint moved {moved * 100:F1} cm over 206° of turning");

        // Dropped: it eases round to where the character now faces instead of snapping.
        for (int l = 0; l < 4; l++) sim.Holding[l] = false;
        TentacleModelPose? previous = null;
        float worst = 0f;
        for (int f = 0; f < 60 * 8; f++)
        {
            sim.Step();
            var world = (Vector3[])sim.PostedWorld.Clone();
            if (previous != null)
                foreach (int bone in sim.Body.Rig.Bone)
                    worst = MathF.Max(worst, TentaclePoseMath.AngleBetween(previous.Rotation[bone], sim.Work.Rotation[bone]) * 180f / MathF.PI);
            previous = sim.Work.Clone();
        }
        float off = Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.AnimWorld(BodyJoint.WristL));
        T.Check("and after release it returns to the animation at the character's new facing without snapping",
            worst < 25f && off < 0.01f && !sim.Controller.Active, $"worst {worst:F1}°/frame, left wrist {off * 100:F1} cm from the animation");
    }

    static void Variety()
    {
        foreach (var (legs, motion) in new[] { (LegStyle.Together, HoldMotion.Sway), (LegStyle.Tucked, HoldMotion.Twirl), (LegStyle.Apart, HoldMotion.Sway), (LegStyle.Tucked, HoldMotion.Bounce) })
        {
            var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
            sim.Controller.Config.LegStyle = legs; sim.Controller.Config.Motion = motion;
            sim.Run(0.4f);
            for (int l = 0; l < 4; l++) sim.Holding[l] = true;
            float anchor = 0f, low = 9f;
            Vector3 lo = new(9999f), hi = new(-9999f);
            for (int f = 0; f < 60 * 14; f++)
            {
                sim.Step();
                if (f < 60 * 6) continue;
                for (int i = 0; i < 4; i++) anchor = MathF.Max(anchor, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
                low = MathF.Min(low, sim.LowestJointY() - sim.Player.Position.Y);
                lo = Vector3.Min(lo, sim.PostedOf(BodyJoint.Pelvis)); hi = Vector3.Max(hi, sim.PostedOf(BodyJoint.Pelvis));
            }
            float travel = (hi - lo).Length();
            float ankles = Vector3.Distance(sim.PostedOf(BodyJoint.AnkleL), sim.PostedOf(BodyJoint.AnkleR));
            bool shape = legs != LegStyle.Together || ankles < 0.3f;
            T.Check($"legs {legs}, motion {motion}: the body moves as one, on its anchors, clear of the floor",
                travel > 0.1f && anchor < 0.03f && low > 0.05f && shape && sim.Resets == 0 && sim.MaxGap < 0.03f,
                $"pelvis travels {travel * 100:F0}cm, anchor lag {anchor * 100:F1}cm, lowest {low * 100:F0}cm, ankles {ankles * 100:F0}cm apart");
        }

        var again = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
        again.Controller.Config.PoseVariety = 1f; again.Controller.Config.PoseSeed = 3; again.Controller.Config.AutoRerollSeconds = 4f;
        again.Run(0.4f);
        for (int l = 0; l < 4; l++) again.Holding[l] = true;
        var seen = new HashSet<string>();
        for (int f = 0; f < 60 * 20; f++) { again.Step(); seen.Add(again.Controller.Pose.ToString()); }
        T.Check("auto re-pose moves on to new poses while held", seen.Count >= 3 && again.Resets == 0, $"{seen.Count} poses in 20 s");
    }

    static void Integration()
    {
        var inputs = new HeldBodyInputs();
        var rejected = !inputs.SetPin("a", BodyJoint.WristL, default, 1f) && !inputs.SetPin("a", BodyJoint.Spine2, default, 1f)
            && !inputs.SetPin("a", BodyJoint.Head, new Vector3(float.NaN), 1f);
        var limited = inputs.SetPin("a", BodyJoint.Head, default, 1f) && inputs.SetPin("b", BodyJoint.Neck, default, 1f)
            && !inputs.SetPin("c", BodyJoint.Neck, default, 1f) && inputs.SetPin("c", BodyJoint.Pelvis, default, 1f)
            && !inputs.SetPin("d", BodyJoint.Chest, default, 1f);
        T.Check("external pins: limb ends, the back support joint and bad values are refused, and slots are limited", rejected && limited, "");

        var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
        sim.Settings.Struggle = 0f;
        sim.Run(0.4f);
        for (int l = 0; l < 4; l++) sim.Holding[l] = true;
        sim.Run(10f);
        Vector3 chest = sim.PostedOf(BodyJoint.Chest);
        sim.Ragdoll.Nudge(BodyJoint.Chest, new Vector3(0f, 0f, 3f));
        float swung = 0f;
        for (int f = 0; f < 30; f++) { sim.Step(); swung = MathF.Max(swung, Vector3.Distance(chest, sim.PostedOf(BodyJoint.Chest))); }
        sim.Run(8f);
        float after = Vector3.Distance(chest, sim.PostedOf(BodyJoint.Chest));
        T.Check("a nudge shoves the held body and it settles back", swung > 0.03f && after < 0.02f && sim.Resets == 0 && sim.MaxGap < 0.03f,
            $"swung {swung * 100:F1}cm, {after * 100:F1}cm from rest 8 s later");

        // A tether pulls its joint toward the point, starting from where it is.
        var pins = new HeldBodyInputs();
        Vector3 head = sim.PostedOf(BodyJoint.Head), target = head + new Vector3(0.25f, 0f, 0f);
        pins.SetPin("leash", BodyJoint.Head, target, 1f);
        var holds = new SuspensionHold[TentacleHoldController.HoldCount + HeldBodyInputs.MaxPins];
        float step = 0f;
        Vector3 last = head;
        for (int f = 0; f < 120; f++)
        {
            sim.ExtraPins = pins;
            sim.Step();
            step = MathF.Max(step, Vector3.Distance(last, sim.PostedOf(BodyJoint.Head)));
            last = sim.PostedOf(BodyJoint.Head);
        }
        float toward = Vector3.Distance(head, target) - Vector3.Distance(sim.PostedOf(BodyJoint.Head), target);
        T.Check("a tether pin draws the joint toward its point without a jump", toward > 0.08f && step < 0.05f, $"moved {toward * 100:F1}cm closer, {step * 100:F1}cm/frame at most");
    }

    public static void Run(string outDir = "")
    {
        T.Section("S. Arm poses: wrists gathered overhead and held behind the back");
        var cases = new (string name, ArmPose arms, int[] limbs, float variety, LiftArchetype? kind, int seed)[]
        {
            ("2x_spread", ArmPose.Spread, new[] { 0, 1 }, 0f, null, 11),
            ("2x_overhead", ArmPose.Overhead, new[] { 0, 1 }, 0f, null, 11),
            ("2x_behind_fallback", ArmPose.BehindBack, new[] { 0, 1 }, 1f, null, 11),
            ("4x_spread", ArmPose.Spread, new[] { 0, 1, 2, 3 }, 0f, null, 11),
            ("4x_overhead", ArmPose.Overhead, new[] { 0, 1, 2, 3 }, 0f, null, 11),
            ("4x_behind", ArmPose.BehindBack, new[] { 0, 1, 2, 3 }, 1f, null, 11),
            ("4x_behind_shape_forced_upright", ArmPose.BehindBack, new[] { 0, 1, 2, 3 }, 1f, LiftArchetype.Upright, 11),
            ("3x_overhead", ArmPose.Overhead, new[] { 0, 1, 2 }, 0f, null, 11),
            ("3x_behind_fallback", ArmPose.BehindBack, new[] { 0, 1, 2 }, 1f, null, 11),
            ("4x_behind_s3", ArmPose.BehindBack, new[] { 0, 1, 2, 3 }, 1f, null, 3),
            ("4x_behind_s5", ArmPose.BehindBack, new[] { 0, 1, 2, 3 }, 1f, null, 5),
        };
        foreach (var (name, arms, limbs, variety, kind, seed) in cases)
        {
            var sim = Lift(arms, limbs, variety: variety, kind: kind, seed: seed, yaw: seed == 11 ? 0.8f : 0.37f * seed);
            var r = Measure(sim, _forwardSign);
            T.Info(name, Describe(r) + $" phase={sim.Controller.Phase} arms={sim.Controller.ArmsInEffect} pose={sim.Controller.Pose.Kind} pitch={sim.Controller.Pose.Pitch * 180f / MathF.PI:F0}°");
            Dump(outDir, name, sim);
        }

        Orientations();
        Transitions();
        Facing();
        Variety();
        Integration();

        // Every random archetype, yaw and spread, not just the fixed layouts above.
        Func<Report, PipelineSim, string?> overhead = (r, sim) =>
            r.WristAnchorErr > 0.03f ? $"wrist {r.WristAnchorErr * 100:F1}cm off its anchor"
            : r.WristGap > 0.2f ? $"wrists {r.WristGap * 100:F0}cm apart"
            : r.HeadClearance < 0.08f ? $"arm {r.HeadClearance * 100:F0}cm from the head"
            : r.MaxGap > 0.03f ? $"joint gap {r.MaxGap * 100:F1}cm" : null;
        Sweep("overhead, two wrists", ArmPose.Overhead, new[] { 0, 1 }, 30, overhead, outDir);
        Sweep("overhead, three limbs", ArmPose.Overhead, new[] { 0, 1, 2 }, 30, overhead, outDir);
        Sweep("overhead, four limbs", ArmPose.Overhead, new[] { 0, 1, 2, 3 }, 30, overhead, outDir);
        // Bound wrists are tied to the back, not pinned in the world: judge them by where they sit on the body.
        Func<Report, PipelineSim, string?> bound = (r, sim) =>
            r.AnkleAnchorErr > 0.03f ? $"ankle {r.AnkleAnchorErr * 100:F1}cm off its anchor"
            : r.WristGap > 0.16f ? $"wrists {r.WristGap * 100:F0}cm apart"
            // Head down the elbows fold 60° and more; lying or sitting the sag between the holds opens them a little (≥ 55°).
            : MathF.Min(r.ElbowFlexL, r.ElbowFlexR) < 50f || MathF.Max(r.ElbowFlexL, r.ElbowFlexR) > 140f ? $"elbows not folded behind the back ({r.ElbowFlexL:F0}°/{r.ElbowFlexR:F0}°)"
            : r.WristsBehindBackBy < 0.08f || r.WristsBehindBackBy > 0.25f ? $"wrists {r.WristsBehindBackBy * 100:F0}cm behind the lumbar spine"
            : MathF.Min(r.TorsoClearanceL, r.TorsoClearanceR) < 0.07f ? $"forearm {MathF.Min(r.TorsoClearanceL, r.TorsoClearanceR) * 100:F0}cm from the spine"
            : r.MaxGap > 0.03f ? $"joint gap {r.MaxGap * 100:F1}cm" : null;
        Sweep("behind the back, four limbs", ArmPose.BehindBack, new[] { 0, 1, 2, 3 }, 30, bound, outDir);
        // With a free leg the pose must not be used: the arms stay spread and the lift is still sound.
        Sweep("behind the back asked of two wrists and one ankle falls back to spread arms", ArmPose.BehindBack, new[] { 0, 1, 2 }, 20, (r, sim) =>
            sim.Controller.ArmsInEffect != ArmPose.Spread ? $"arms {sim.Controller.ArmsInEffect}"
            : r.WristAnchorErr > 0.03f ? $"wrist {r.WristAnchorErr * 100:F1}cm off its anchor"
            : r.MaxGap > 0.03f ? $"joint gap {r.MaxGap * 100:F1}cm" : null, outDir);
    }
}
