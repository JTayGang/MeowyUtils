using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>A single grab must leave the rest of the body to its animation; a full lift must look different every time.</summary>
static class PoseTests
{
    const float Rad = MathF.PI / 180f;

    /// <summary>A walk-like animation: legs and arms swing, knees bend, the pelvis bobs.</summary>
    static Func<float, TentacleModelPose> Walk(SyntheticHumanoid body)
    {
        int root = body.Rig.Root;
        return t =>
        {
            TentacleModelPose pose = body.Pose.Clone();
            float phase = t * MathF.Tau * 1.6f;
            void Swing(string bone, float degrees)
            {
                int b = body.Find(bone);
                pose.RotateSubtree(b, pose.Position[b], Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * Rad));
            }
            Swing("j_asi_a_l", 28f * MathF.Sin(phase)); Swing("j_asi_a_r", -28f * MathF.Sin(phase));
            Swing("j_asi_c_l", -35f * MathF.Max(0f, MathF.Sin(phase + 0.8f))); Swing("j_asi_c_r", -35f * MathF.Max(0f, MathF.Sin(phase + 0.8f + MathF.PI)));
            Swing("j_ude_a_l", -25f * MathF.Sin(phase)); Swing("j_ude_a_r", 25f * MathF.Sin(phase));
            Swing("j_ude_b_l", 18f); Swing("j_ude_b_r", 18f);
            pose.TranslateSubtree(root, new Vector3(0f, 0.02f * MathF.Abs(MathF.Sin(phase)), 0f));
            return pose;
        };
    }

    static PipelineSim Walking(bool fullBody = false)
    {
        var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f));
        sim.Animate = Walk(sim.Body);
        sim.FullBodyAlways = fullBody;
        return sim;
    }

    static readonly BodyJoint[] Legs = { BodyJoint.HipL, BodyJoint.HipR, BodyJoint.KneeL, BodyJoint.KneeR, BodyJoint.AnkleL, BodyJoint.AnkleR, BodyJoint.ToeL, BodyJoint.ToeR };
    static readonly BodyJoint[] Core = { BodyJoint.Pelvis, BodyJoint.Spine1, BodyJoint.Spine2, BodyJoint.Chest, BodyJoint.Neck, BodyJoint.Head };

    /// <summary>Holds one limb on a walking body; returns how far the parts that are not held stray from the animation.</summary>
    static (float far, float core, float anchor, float swing, float swingAnimated) Tug(int limb, bool fullBody)
    {
        PipelineSim sim = Walking(fullBody);
        sim.Run(1f);
        sim.Holding[limb] = true;
        sim.Run(1.2f);
        bool arm = TentacleHoldController.IsForearm(limb);
        // What must stay on its animation: the other arm and every leg when an arm is held; both arms and the supporting foot
        // (not the knee or hip, which follow the lean) when a leg is held.
        var far = new List<BodyJoint>();
        if (arm) { far.AddRange(Legs); far.AddRange(new[] { BodyJoint.ShoulderR, BodyJoint.ElbowR, BodyJoint.WristR }); }
        else
        {
            far.AddRange(new[] { BodyJoint.ShoulderL, BodyJoint.ShoulderR, BodyJoint.ElbowL, BodyJoint.ElbowR, BodyJoint.WristL, BodyJoint.WristR });
            far.AddRange(TentacleHoldController.IsLeft(limb) ? new[] { BodyJoint.AnkleR, BodyJoint.ToeR } : new[] { BodyJoint.AnkleL, BodyJoint.ToeL });
        }

        float worstFar = 0f, worstCore = 0f, anchor = 0f;
        float lo = float.MaxValue, hi = float.MinValue, aLo = float.MaxValue, aHi = float.MinValue;
        BodyJoint probe = arm ? BodyJoint.WristR : (TentacleHoldController.IsLeft(limb) ? BodyJoint.AnkleR : BodyJoint.AnkleL);
        int frames = (int)(4f / PipelineSim.Dt);
        for (int f = 0; f < frames; f++)
        {
            sim.Step();
            foreach (BodyJoint j in far) worstFar = MathF.Max(worstFar, Vector3.Distance(sim.PostedOf(j), sim.AnimWorld(j)));
            foreach (BodyJoint j in Core) worstCore = MathF.Max(worstCore, Vector3.Distance(sim.PostedOf(j), sim.AnimWorld(j)));
            anchor = MathF.Max(anchor, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(limb)), sim.Controller.Holds[limb].Anchor));
            float z = sim.ToModel(sim.PostedOf(probe)).Z, za = sim.ToModel(sim.AnimWorld(probe)).Z;
            lo = MathF.Min(lo, z); hi = MathF.Max(hi, z); aLo = MathF.Min(aLo, za); aHi = MathF.Max(aHi, za);
        }
        T.Check("solver never produced a non-finite value (one grab, walking)", sim.Ragdoll.Resets == 0, $"{sim.Ragdoll.Resets} resets");
        return (worstFar, worstCore, anchor, hi - lo, aHi - aLo);
    }

    public static void Run()
    {
        T.Section("Q. A single grab leaves the rest of the body animated");
        foreach (var (limb, label) in new[] { (0, "one forearm"), (3, "one shin") })
        {
            var tracked = Tug(limb, false);
            var full = Tug(limb, true);
            T.Check($"{label} on a walking body: the parts not held keep playing their animation", tracked.far < 0.05f,
                $"worst stray {tracked.far * 100:F1} cm (if the whole body were free: {full.far * 100:F0} cm)");
            T.Check($"{label}: the body leans toward the pull, only modestly", tracked.core < 0.20f, $"spine/head stray {tracked.core * 100:F1} cm");
            T.Check($"{label}: the walk cycle keeps its full range (nothing is stiff or lagging)", tracked.swing > 0.9f * tracked.swingAnimated,
                $"range {tracked.swing * 100:F1} cm of {tracked.swingAnimated * 100:F1} cm animated");
            T.Check($"{label}: the held limb is still pulled to its anchor", tracked.anchor < 0.03f, $"miss {tracked.anchor * 100:F2} cm");
        }
        Handover();
        Release();
        Variety();
    }

    /// <summary>One grip tugs; a second grip lifts. Influence must climb smoothly to the whole body without a jump.</summary>
    static void Handover()
    {
        PipelineSim sim = Walking();
        sim.Run(0.5f);
        sim.Holding[0] = true;
        sim.Run(1.5f);
        float farInfluence = 0f;
        for (int seg = 12; seg < TentacleRagdoll.Segments; seg++) farInfluence = MathF.Max(farInfluence, sim.Controller.Influence[seg]);
        T.Check("one grip: legs are left to the animation", farInfluence < 0.1f && sim.Controller.Influence[8] > 0.95f, $"leg influence {farInfluence:F2}, held forearm {sim.Controller.Influence[8]:F2}");

        sim.Holding[1] = true;
        TentacleModelPose? previous = null;
        float step = 0f;
        for (int f = 0; f < 60 * 8; f++)
        {
            sim.Step();
            if (previous != null) for (int i = 0; i < sim.Work.Count; i++) step = MathF.Max(step, TentaclePoseMath.AngleBetween(previous.Rotation[i], sim.Work.Rotation[i]));
            previous = sim.Work.Clone();
        }
        float least = 1f;
        for (int seg = 0; seg < TentacleRagdoll.Segments; seg++) least = MathF.Min(least, sim.Controller.Influence[seg]);
        T.Check("second grip: the whole body takes over once lifted", sim.Controller.Phase == HoldPhase.Suspended && least > 0.99f, $"phase {sim.Controller.Phase}, least influence {least:F2}");
        T.Check("second grip: no bone jumps while control passes to the solver", step * 180f / MathF.PI < 18f, $"worst {step * 180f / MathF.PI:F1}°/frame");
    }

    /// <summary>A released tug hands the limb back to the animation smoothly.</summary>
    static void Release()
    {
        PipelineSim sim = Walking();
        sim.Run(0.5f);
        sim.Holding[2] = true;
        sim.Run(4f);
        sim.Holding[2] = false;
        var deviation = new float[sim.Work.Count];
        bool first = true;
        float change = 0f, early = 0f;
        for (int f = 0; f < 60 * 2; f++)
        {
            sim.Step();
            for (int i = 0; i < sim.Work.Count; i++)
            {
                // How far the solver has taken this bone from the animation; its frame-to-frame change is the tentacle's doing alone.
                float now = TentaclePoseMath.AngleBetween(sim.Work.Rotation[i], sim.Anim.Rotation[i]);
                if (!first) { change = MathF.Max(change, MathF.Abs(now - deviation[i])); if (f < 20) early = MathF.Max(early, MathF.Abs(now - deviation[i])); }
                deviation[i] = now;
            }
            first = false;
        }
        float stray = 0f;
        for (int j = 0; j < TentacleJoints.Count; j++) stray = MathF.Max(stray, Vector3.Distance(sim.PostedOf((BodyJoint)j), sim.AnimWorld((BodyJoint)j)));
        T.Check("released tug: solver stayed finite throughout", sim.Ragdoll.Resets == 0, $"{sim.Ragdoll.Resets} resets");
        T.Check("released tug: back on the animation within two seconds", stray < 0.02f && !sim.Controller.Active, $"stray {stray * 100:F2} cm, active={sim.Controller.Active}");
        T.Check("released tug: the limb eases back, it does not snap", change * 180f / MathF.PI < 8f, $"worst change of deviation {change * 180f / MathF.PI:F1}°/frame ({early * 180f / MathF.PI:F1}° in the first third of a second)");
    }

    // ------------------------------------------------------------------ variety

    static PipelineSim Hung(int seed, int[] limbs, float variety = 0.85f, float scale = 1f, HoldStyle style = HoldStyle.Suspend)
    {
        var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f), scale);
        sim.Controller.Config.PoseVariety = variety;
        sim.Controller.Config.PoseSeed = seed;
        sim.Controller.Config.Style = style;
        sim.Settings.Struggle = 0f;
        sim.Run(0.4f);
        foreach (int l in limbs) sim.Holding[l] = true;
        return sim;
    }

    static readonly int[] Four = { 0, 1, 2, 3 };

    /// <summary>What a body ended up as, judged from the chest: which way its front and head point.</summary>
    static string Outcome(PipelineSim sim)
    {
        Vector3 up = Vector3.Transform(Vector3.UnitY, sim.Ragdoll.Orientation(3)), front = Vector3.Transform(Vector3.UnitZ, sim.Ragdoll.Orientation(3));
        if (up.Y < -0.5f) return "inverted";
        if (up.Y > 0.8f) return "upright";
        if (MathF.Abs(front.Y) > 0.5f) return front.Y > 0f ? "on back" : "on tummy";
        return up.Y > 0.5f ? "upright" : "on side";
    }

    static void Variety()
    {
        T.Section("R. Every lift looks different");

        // Reproducible by seed, different between seeds.
        LiftPose A(int seed) { var s = Hung(seed, Four); s.Run(1.2f); return s.Controller.Pose; }
        T.Check("the same seed rolls the same pose", A(7).ToString() == A(7).ToString(), A(7).ToString());
        T.Check("different seeds roll different poses", A(7).ToString() != A(8).ToString() && A(8).ToString() != A(9).ToString(), $"{A(7).Kind}, {A(8).Kind}, {A(9).Kind}");
        var fixedPose = Hung(7, Four, 0f); fixedPose.Run(1.2f);
        T.Check("variety 0 always gives the original fixed layout", fixedPose.Controller.Pose.ToString() == LiftPose.Identity.ToString(), fixedPose.Controller.Pose.ToString());

        // What gets rolled.
        var kinds = new Dictionary<LiftArchetype, int>();
        float armLo = 9f, armHi = 0f, yawLo = 9f, yawHi = -9f, heightLo = 9f, heightHi = 0f;
        const int seeds = 120;
        for (int seed = 1; seed <= seeds; seed++)
        {
            LiftPose pose = A(seed);
            kinds[pose.Kind] = (kinds.TryGetValue(pose.Kind, out int n) ? n : 0) + 1;
            armLo = MathF.Min(armLo, pose.ArmSpread); armHi = MathF.Max(armHi, pose.ArmSpread);
            yawLo = MathF.Min(yawLo, pose.Yaw); yawHi = MathF.Max(yawHi, pose.Yaw);
            heightLo = MathF.Min(heightLo, pose.HeightScale); heightHi = MathF.Max(heightHi, pose.HeightScale);
        }
        string mix = string.Join(", ", kinds);
        bool all = true;
        foreach (LiftArchetype k in Enum.GetValues<LiftArchetype>()) all &= kinds.TryGetValue(k, out int c) && c >= 8;
        T.Check($"four limbs: upright, on the back, on the tummy, inverted and on a side all turn up ({seeds} lifts)", all, mix);
        T.Check("arm spread, facing and height vary widely", armLo < 0.75f && armHi > 1.4f && (yawHi - yawLo) > 60f * Rad && heightHi - heightLo > 0.3f,
            $"arms ×{armLo:F2}–{armHi:F2}, yaw {(yawHi - yawLo) / Rad:F0}° span, height ×{heightLo:F2}–{heightHi:F2}");

        // Whatever is rolled must be physically sound.
        var outcomes = new Dictionary<string, int>();
        float worstAnchor = 0f, worstGap = 0f, worstLow = 9f, worstStep = 0f, worstRest = 0f, worstFoot = 0f;
        int resets = 0, failures = 0;
        const int lifts = 48;
        for (int seed = 1; seed <= lifts; seed++)
        {
            float scale = seed % 3 == 0 ? 0.7f : seed % 3 == 1 ? 1f : 1.3f;
            PipelineSim sim = Hung(seed, Four, 0.85f, scale);
            TentacleModelPose? previous = null;
            float step = 0f, low = 9f;
            for (int f = 0; f < 60 * 14; f++)
            {
                sim.Step();
                if (previous != null) for (int i = 0; i < sim.Work.Count; i++) step = MathF.Max(step, TentaclePoseMath.AngleBetween(previous.Rotation[i], sim.Work.Rotation[i]));
                previous = sim.Work.Clone();
                low = MathF.Min(low, sim.LowestJointY() - sim.Player.Position.Y);
            }
            TentacleModelPose before = sim.Work.Clone();
            sim.Step();
            float rest = 0f;
            for (int i = 0; i < sim.Work.Count; i++) rest = MathF.Max(rest, Vector3.Distance(before.Position[i], sim.Work.Position[i]));
            float anchor = 0f;
            // Wrists tied behind the back are held to the body, not to a world anchor; ArmPoseTests judges those.
            for (int i = 0; i < 4; i++)
                if (!sim.Controller.Holds[i].TiedToBack)
                    anchor = MathF.Max(anchor, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
            float foot = 0f;
            for (int side = 0; side < 2; side++)
            {
                int shin = 14 + side, ankle = 16 + side;
                Quaternion neutral = sim.Ragdoll.Orientation(shin) * sim.Animation.Neutral[ankle];
                Vector3 angles = TentacleRagdoll.Decompose(Quaternion.Conjugate(neutral) * sim.Ragdoll.Orientation(ankle));
                foot = MathF.Max(foot, MathF.Max(MathF.Abs(angles.Y), MathF.Abs(angles.Z)));
            }
            string outcome = Outcome(sim);
            outcomes[outcome] = (outcomes.TryGetValue(outcome, out int n) ? n : 0) + 1;
            worstAnchor = MathF.Max(worstAnchor, anchor / scale); worstGap = MathF.Max(worstGap, sim.MaxGap / scale); worstLow = MathF.Min(worstLow, low / scale);
            worstStep = MathF.Max(worstStep, step); worstRest = MathF.Max(worstRest, rest / scale); worstFoot = MathF.Max(worstFoot, foot);
            resets += sim.Resets;
            if (anchor > 0.02f * scale || sim.MaxGap > 0.015f * scale) failures++;
        }
        T.Check($"{lifts} random four-limb lifts: every held limb reaches its anchor", worstAnchor < 0.02f && failures == 0, $"worst miss {worstAnchor * 100:F2} cm (per unit size)");
        T.Check($"{lifts} random lifts: joints stay together", worstGap < 0.015f, $"worst gap {worstGap * 100:F2} cm");
        T.Check($"{lifts} random lifts: nothing goes through the floor", worstLow > -0.02f, $"lowest joint {worstLow * 100:F1} cm above the floor");
        T.Check($"{lifts} random lifts: no bone snaps between frames", worstStep * 180f / MathF.PI < 20f, $"worst {worstStep * 180f / MathF.PI:F1}°/frame");
        T.Check($"{lifts} random lifts: every body comes to rest", worstRest < 0.004f, $"worst {worstRest * 1000:F2} mm in the last frame");
        T.Check($"{lifts} random lifts: feet never twist or roll sideways", worstFoot * 180f / MathF.PI < 24f, $"worst {worstFoot * 180f / MathF.PI:F1}°");
        T.Check($"{lifts} random lifts: the solver never falls back", resets == 0, $"{resets} resets");
        T.Check($"{lifts} random lifts: the bodies really end up in at least four different attitudes", outcomes.Count >= 4, string.Join(", ", outcomes));

        // Fewer limbs: gravity decides the orientation, the spread and facing still vary.
        foreach (var (label, limbs) in new[] { ("two wrists", new[] { 0, 1 }), ("two ankles", new[] { 2, 3 }), ("wrist and opposite ankle", new[] { 0, 3 }), ("three limbs", new[] { 0, 1, 2 }) })
        {
            float anchorErr = 0f, gap = 0f, rest = 0f;
            var xs = new List<float>();
            int bad = 0;
            for (int seed = 1; seed <= 12; seed++)
            {
                PipelineSim sim = Hung(seed, limbs);
                sim.Run(14f);
                TentacleModelPose before = sim.Work.Clone();
                sim.Step();
                float r = 0f;
                for (int i = 0; i < sim.Work.Count; i++) r = MathF.Max(r, Vector3.Distance(before.Position[i], sim.Work.Position[i]));
                float e = 0f;
                foreach (int l in limbs) e = MathF.Max(e, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(l)), sim.Controller.Holds[l].Anchor));
                anchorErr = MathF.Max(anchorErr, e); gap = MathF.Max(gap, sim.MaxGap); rest = MathF.Max(rest, r); bad += sim.Resets;
                xs.Add(sim.ToModel(sim.Controller.Holds[limbs[0]].Anchor).X);
            }
            float spread = xs.Max() - xs.Min();
            T.Check($"{label}: random layouts are sound and varied", anchorErr < 0.02f && gap < 0.015f && rest < 0.004f && bad == 0 && spread > 0.05f,
                $"anchor miss {anchorErr * 100:F2} cm, gap {gap * 100:F2} cm, still within {rest * 1000:F2} mm, anchors vary by {spread * 100:F0} cm");
        }

        Ground();
        GroundShapes();
        GroundSpacingStruggleAndVariety();
        KneeShare();
        Reroll();
    }

    static void Ground()
    {
        int supine = 0, prone = 0, flat = 0, held = 0;
        float miss = 0f, low = 9f;
        const int seeds = 40;
        for (int seed = 1; seed <= seeds; seed++)
        {
            PipelineSim sim = Pinned(seed, GroundShape.Flat);
            sim.Run(11f);
            Vector3 front = Vector3.Transform(Vector3.UnitZ, sim.Ragdoll.Orientation(3));
            if (front.Y > 0.6f) supine++; else if (front.Y < -0.6f) prone++;
            if (sim.PostedOf(BodyJoint.Pelvis).Y - sim.Player.Position.Y < 0.35f) flat++;
            float e = 0f;
            for (int i = 0; i < 4; i++)
                if (!sim.Controller.Holds[i].TiedToBack) // a wrist tied to the back is held to the body, not to its anchor
                    e = MathF.Max(e, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
            if (e < 0.04f) held++;
            miss = MathF.Max(miss, e);
            low = MathF.Min(low, sim.LowestJointY() - sim.Player.Position.Y);
        }
        T.Check($"pinned flat ({seeds} lifts): on the back and on the tummy both turn up", supine >= 6 && prone >= 6, $"{supine} on the back, {prone} on the tummy");
        T.Check("pinned flat: always down on the floor, limbs on their anchors, nothing underground", flat == seeds && held == seeds && low > -0.02f,
            $"{flat}/{seeds} flat, {held}/{seeds} held (worst miss {miss * 100:F1} cm), lowest {low * 100:F1} cm");
    }

    static readonly GroundShape[] Shapes = Enum.GetValues<GroundShape>().Where(s => s != GroundShape.Auto).ToArray();

    static PipelineSim Pinned(int seed, GroundShape shape, float scale = 1f, int[]? limbs = null)
    {
        PipelineSim sim = Hung(seed, limbs ?? Four, 0.85f, scale, HoldStyle.PinToGround);
        sim.Controller.Config.GroundShape = shape; // Hung only lets the grips start; nothing has been rolled yet
        return sim;
    }

    /// <summary>The farthest any anchored or supported joint is from where the hold wants it, at body scale 1.</summary>
    static float Stray(PipelineSim sim)
    {
        float worst = 0f;
        foreach (SuspensionHold h in sim.Controller.Holds)
            if (h.Active && !h.TiedToBack) worst = MathF.Max(worst, Vector3.Distance(sim.PostedOf(h.Joint), h.Anchor) / sim.Metrics.Scale);
        return worst;
    }

    /// <summary>The largest one-frame turn of any body bone while running.</summary>
    static float Turn(PipelineSim sim, float seconds)
    {
        float worst = 0f;
        TentacleModelPose previous = sim.Work.Clone();
        for (int f = 0; f < (int)(seconds * 60f); f++)
        {
            sim.Step();
            foreach (int b in sim.Body.Rig.Bone) worst = MathF.Max(worst, TentaclePoseMath.AngleBetween(previous.Rotation[b], sim.Work.Rotation[b]));
            previous = sim.Work.Clone();
        }
        return worst / Rad;
    }

    /// <summary>Whether the body shows the thing each shape is named for.</summary>
    static bool Shows(PipelineSim sim, GroundShape shape)
    {
        float Y(BodyJoint j) => (sim.PostedOf(j).Y - sim.Player.Position.Y) / sim.Metrics.Scale;
        float pelvis = Y(BodyJoint.Pelvis), chest = Y(BodyJoint.Chest);
        float ankles = MathF.Min(Y(BodyJoint.AnkleL), Y(BodyJoint.AnkleR)), knees = MathF.Max(Y(BodyJoint.KneeL), Y(BodyJoint.KneeR));
        return shape switch
        {
            GroundShape.Flat => pelvis < 0.35f && chest < 0.3f,
            GroundShape.LegsRaised => ankles > 0.6f && pelvis > 0.2f && chest < pelvis && chest < 0.3f,
            GroundShape.TorsoRaised => chest > 0.25f && pelvis < 0.25f,
            GroundShape.HipsRaised => pelvis > 0.25f && chest < pelvis && ankles < 0.17f,
            GroundShape.Kneeling => chest > 0.5f && pelvis > 0.25f && knees < 0.15f,
            GroundShape.HandsAndKnees => pelvis > 0.25f && chest > 0.25f && knees < 0.19f,
            _ => false,
        };
    }

    static void GroundShapes()
    {
        const int seeds = 30;
        foreach (GroundShape shape in Shapes)
        {
            int shown = 0, rolled = 0;
            float stray = 0f, low = 9f;
            for (int seed = 1; seed <= seeds; seed++)
            {
                PipelineSim sim = Pinned(seed, shape, seed % 3 == 0 ? 0.7f : seed % 3 == 1 ? 1f : 1.3f);
                sim.Run(12f);
                if (sim.Controller.Pose.Ground == shape) rolled++;
                if (Shows(sim, shape)) shown++;
                stray = MathF.Max(stray, Stray(sim));
                low = MathF.Min(low, sim.LowestJointY() - sim.Player.Position.Y);
            }
            T.Check($"ground shape {shape}: {seeds} pins across three sizes take the shape and reach it", rolled == seeds && shown == seeds && stray < 0.1f && low > -0.02f,
                $"{shown}/{seeds} show it, farthest from its hold {stray * 100:F1} cm, lowest {low * 100:F1} cm");
        }

        var seen = new Dictionary<GroundShape, int>();
        int still = 0;
        for (int seed = 1; seed <= 120; seed++)
        {
            PipelineSim sim = Pinned(seed, GroundShape.Auto);
            sim.Run(1.2f);
            GroundShape g = sim.Controller.Pose.Ground;
            seen[g] = seen.GetValueOrDefault(g) + 1;
            var plain = Hung(seed, Four, 0f, 1f, HoldStyle.PinToGround);
            plain.Run(1.2f);
            if (plain.Controller.Pose.Ground == GroundShape.Flat) still++;
        }
        T.Check("rolled ground pins: every shape turns up (120 pins)", Shapes.All(s => seen.GetValueOrDefault(s) >= 5), string.Join(", ", seen));
        T.Check("rolled ground pins: variety 0 is always flat", still == 120, $"{still}/120");

        PipelineSim two = Pinned(3, GroundShape.Kneeling, 1f, new[] { 0, 1 });
        two.Run(6f);
        T.Check("a shape the held limbs cannot make shows as flat", two.Controller.Pose.Ground == GroundShape.Flat, two.Controller.Pose.ToString());

        // Changing shape while down goes back up through standing; sliding straight across used to wring the body.
        float turn = 0f, lost = 0f, dropped = 0f, far = 0f;
        foreach (GroundShape a in Shapes)
            foreach (GroundShape b in Shapes)
            {
                if (a == b) continue;
                for (int seed = 3; seed <= 6; seed += 3)
                {
                    PipelineSim sim = Pinned(seed, a);
                    sim.Run(9f);
                    sim.Controller.Config.GroundShape = b;
                    sim.Controller.Config.RerollRequest++;
                    turn = MathF.Max(turn, Turn(sim, 15f));
                    far = MathF.Max(far, Stray(sim));
                    sim.Holding[seed % 4] = false;
                    lost = MathF.Max(lost, Turn(sim, 6f));
                    Array.Clear(sim.Holding);
                    dropped = MathF.Max(dropped, Turn(sim, 6f));
                }
            }
        T.Check("changing ground shape while pinned arrives from every shape to every other, without a snap", far < 0.1f && turn < 40f,
            $"farthest from its hold {far * 100:F1} cm, worst {turn:F1}°/frame");
        // The limit on a lost grip leaves room for a hand striking the floor as a kneeling body drops.
        T.Check("losing a grip and then letting go of a ground shape do not snap the body", lost < 50f && dropped < 40f,
            $"grip lost {lost:F1}°/frame, released {dropped:F1}°/frame");
    }

    static void GroundSpacingStruggleAndVariety()
    {
        // Ankles and knees keep apart, even with the splay turned right down.
        float ankles = 9f, knees = 9f;
        foreach (GroundShape shape in Shapes)
            for (int seed = 1; seed <= 8; seed++)
            {
                PipelineSim sim = Pinned(seed, shape);
                sim.Controller.Config.Splay = 0f;
                sim.Run(10f);
                ankles = MathF.Min(ankles, Vector3.Distance(sim.PostedOf(BodyJoint.AnkleL), sim.PostedOf(BodyJoint.AnkleR)));
                knees = MathF.Min(knees, Vector3.Distance(sim.PostedOf(BodyJoint.KneeL), sim.PostedOf(BodyJoint.KneeR)));
            }
        T.Check("ground pins keep the ankles and knees apart with no splay at all", ankles > 0.4f && knees > 0.14f,
            $"ankles ≥{ankles * 100:F0} cm, knees ≥{knees * 100:F0} cm");

        // Struggling shows in the hips and chest; with it off the body rests.
        foreach (GroundShape shape in Shapes)
        {
            float Travel(float struggle)
            {
                PipelineSim sim = Pinned(5, shape);
                sim.Settings.Struggle = struggle;
                sim.Run(8f);
                Vector3 pelvis = sim.PostedOf(BodyJoint.Pelvis), chest = sim.PostedOf(BodyJoint.Chest);
                float most = 0f;
                for (int f = 0; f < 480; f++)
                {
                    sim.Step();
                    most = MathF.Max(most, MathF.Max(Vector3.Distance(pelvis, sim.PostedOf(BodyJoint.Pelvis)), Vector3.Distance(chest, sim.PostedOf(BodyJoint.Chest))));
                }
                return most;
            }
            float calm = Travel(0f), fighting = Travel(0.3f);
            T.Check($"ground pin {shape}: the default struggle visibly heaves the hips or chest", fighting > 0.05f && calm < 0.02f,
                $"{fighting * 100:F1} cm struggling, {calm * 100:F1} cm calm");
        }

        // Height above the floor is what the setting says.
        float LowestAt(float raise)
        {
            PipelineSim sim = Pinned(2, GroundShape.Flat);
            sim.Controller.Config.GroundRaise = raise;
            sim.Settings.Struggle = 0f;
            sim.Run(10f);
            return sim.PostedOf(BodyJoint.Pelvis).Y - sim.Player.Position.Y;
        }
        float bare = LowestAt(0f), raised = LowestAt(0.045f);
        T.Check("ground pins sit above the bare floor by the height setting", raised - bare > 0.03f && raised - bare < 0.06f, $"pelvis {bare * 100:F1} → {raised * 100:F1} cm");

        // The distinct ways of being on hands and knees all come up and all differ.
        var ways = new Dictionary<int, Vector3>();
        for (int seed = 1; seed <= 60; seed++)
        {
            PipelineSim sim = Pinned(seed, GroundShape.HandsAndKnees);
            sim.Run(10f);
            int way = Math.Clamp((int)(sim.Controller.Pose.GroundStyle * 5f), 0, 4);
            if (ways.ContainsKey(way)) continue;
            float Y(BodyJoint j) => sim.PostedOf(j).Y - sim.Player.Position.Y;
            ways[way] = new Vector3(Y(BodyJoint.Chest), MathF.Max(Y(BodyJoint.WristL), Y(BodyJoint.WristR)), Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.PostedOf(BodyJoint.AnkleL)));
        }
        T.Check("hands and knees: all five ways turn up", ways.Count == 5, $"{ways.Count}/5");

        // Raised hips go both ways up.
        var up = new HashSet<LiftArchetype>();
        for (int seed = 1; seed <= 20; seed++)
        {
            PipelineSim sim = Pinned(seed, GroundShape.HipsRaised);
            sim.Run(1.2f);
            up.Add(sim.Controller.Pose.Kind);
        }
        T.Check("hips raised: rolls face up and face down", up.Contains(LiftArchetype.OnBack) && up.Contains(LiftArchetype.OnTummy), string.Join(", ", up));
    }

    static void KneeShare()
    {
        // Which skeletons have a knee bone to share with.
        foreach (var (layout, has) in new[] { (LegLayout.RueLive, true), (LegLayout.KneeCalfPair, true), (LegLayout.ThighHelper, false), (LegLayout.Standard, false) })
        {
            var h = SyntheticHumanoid.Create(layout: layout);
            bool ok = h.Resolve(LegConvention.Auto, out string why);
            T.Check($"{layout} legs: the knee bend is {(has ? "shared with the knee bone" : "left at the one knee bone")}",
                ok && (h.Rig.KneeBoneL >= 0) == has && (h.Rig.KneeBoneR >= 0) == has, ok ? h.Rig.Report : why);
        }

        foreach (LegLayout layout in new[] { LegLayout.RueLive, LegLayout.KneeCalfPair })
        {
            float shareLo = 9f, shareHi = 0f, drift = 0f, most = 0f;
            foreach (GroundShape shape in new[] { GroundShape.Kneeling, GroundShape.HandsAndKnees, GroundShape.HipsRaised, GroundShape.LegsRaised })
                for (int seed = 1; seed <= 6; seed++)
                {
                    var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f), 1f, layout);
                    var c = sim.Controller.Config;
                    c.Style = HoldStyle.PinToGround; c.PoseSeed = seed; c.GroundShape = shape;
                    sim.Run(0.4f);
                    foreach (int l in Four) sim.Holding[l] = true;
                    sim.Run(10f);

                    TentacleModelPose Posed(float share)
                    {
                        TentacleModelPose pose = sim.Anim.Clone();
                        sim.Map.Apply(pose, sim.Anim, sim.Ragdoll, sim.Animation, sim.Player.Rotation, Vector3.One, 1f, kneeShare: share);
                        return pose;
                    }
                    TentacleModelPose single = Posed(0f), shared = Posed(sim.Settings.KneeBoneShare);
                    foreach (string side in new[] { "_l", "_r" })
                    {
                        int hip = sim.Body.Find("j_asi_a" + side), knee = sim.Body.Find("j_asi_b" + side), calf = sim.Body.Find("j_asi_c" + side);
                        // How far a bone has turned against its parent, compared with the animation.
                        float Bend(int bone, int parent) => TentaclePoseMath.AngleBetween(
                            Quaternion.Conjugate(sim.Anim.Rotation[parent]) * sim.Anim.Rotation[bone],
                            Quaternion.Conjugate(shared.Rotation[parent]) * shared.Rotation[bone]);
                        float upper = Bend(knee, hip), lower = Bend(calf, knee);
                        int ankle = sim.Body.Find("j_asi_d" + side);
                        drift = MathF.Max(drift, Vector3.Distance(single.Position[ankle], shared.Position[ankle]));
                        if (upper + lower < 30f * Rad) continue;
                        most = MathF.Max(most, upper + lower);
                        shareLo = MathF.Min(shareLo, upper / (upper + lower));
                        shareHi = MathF.Max(shareHi, upper / (upper + lower));
                    }
                }
            T.Check($"{layout}: a little under half of a deep knee bend is made at the knee bone", shareLo > 0.42f && shareHi < 0.48f && most > 90f * Rad,
                $"share {shareLo:F2} to {shareHi:F2}, bends up to {most / Rad:F0}°");
            T.Check($"{layout}: sharing the bend leaves the ankles where the grips have them", drift < 0.008f, $"moved {drift * 100:F2} cm at most");
        }
    }

    static void Reroll()
    {
        PipelineSim sim = Hung(11, Four);
        sim.Run(10f);
        string first = sim.Controller.Pose.ToString();
        sim.Controller.Config.RerollRequest++;
        TentacleModelPose? previous = null;
        float step = 0f;
        for (int f = 0; f < 60 * 12; f++)
        {
            sim.Step();
            if (previous != null) for (int i = 0; i < sim.Work.Count; i++) step = MathF.Max(step, TentaclePoseMath.AngleBetween(previous.Rotation[i], sim.Work.Rotation[i]));
            previous = sim.Work.Clone();
        }
        float miss = 0f;
        for (int i = 0; i < 4; i++)
            if (!sim.Controller.Holds[i].TiedToBack)
                miss = MathF.Max(miss, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
        T.Check("re-roll while lifted: the body moves on to a new pose", sim.Controller.Pose.ToString() != first, $"{first}  →  {sim.Controller.Pose}");
        T.Check("re-roll while lifted: the change is smooth and the grips hold", step * 180f / MathF.PI < 20f && miss < 0.02f && sim.Resets == 0, $"worst {step * 180f / MathF.PI:F1}°/frame, miss {miss * 100:F2} cm");

        // A new grab after letting go gets a new pose.
        PipelineSim again = Hung(5, Four);
        again.Run(3f);
        string one = again.Controller.Pose.ToString();
        foreach (int l in Four) again.Holding[l] = false;
        again.Run(8f);
        foreach (int l in Four) again.Holding[l] = true;
        again.Run(3f);
        T.Check("a second grab rolls a fresh pose", again.Controller.Pose.ToString() != one, $"{one}  →  {again.Controller.Pose}");
    }
}
