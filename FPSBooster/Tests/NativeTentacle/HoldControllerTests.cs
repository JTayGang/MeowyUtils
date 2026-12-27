using System;
using System.Collections.Generic;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>The render-hook pipeline in pure form: controller → solver → blend → retarget, in world space with a rotated, offset player.</summary>
sealed class PipelineSim
{
    public const float Dt = 1f / 60f;
    public readonly SyntheticHumanoid Body;
    public readonly TentacleHoldController Controller = new();
    public readonly TentacleRagdoll Ragdoll = new();
    public TentacleRagdollRig Map;
    public readonly RagdollAnimation Animation = new();
    public readonly TentacleSuspensionSettings Settings = new();
    public readonly Vector3[] BaselineWorld = new Vector3[TentacleJoints.Count];
    public readonly BodyMetrics Metrics;
    public PlayerFrame Player;
    /// <summary>How far above the game's position the model is drawn (a heel offset).</summary>
    public float DrawOffset;
    public Vector3 Origin => Player.Position + new Vector3(0f, DrawOffset, 0f);
    /// <summary>The animation the player is playing, as a function of time. Null means standing still.</summary>
    public Func<float, TentacleModelPose>? Animate;
    /// <summary>What the game's animation says this frame (before the solver touches it).</summary>
    public TentacleModelPose Anim;
    /// <summary>Simulate the whole body at full strength regardless of what is held (how version 0.3.0.140 behaved).</summary>
    public bool FullBodyAlways;
    public TentacleModelPose Work;
    public Vector3[] PostedWorld = new Vector3[TentacleJoints.Count];
    public float Time;
    public float MaxGap;
    /// <summary>Times the solver fell back to the animation because it produced a non-finite value (must stay 0).</summary>
    public int Resets;
    public float MaxAnchorStep;
    public readonly bool[] Holding = new bool[4];
    /// <summary>As the plugin's render hook does it: keep the drawn body facing the way it was while movement is stopped.</summary>
    public bool HoldFacing;
    /// <summary>External pins, composed with the hold's own as the render hook does.</summary>
    public HeldBodyInputs? ExtraPins;
    private readonly SuspensionHold[] _composed = new SuspensionHold[TentacleHoldController.HoldCount + HeldBodyInputs.MaxPins];
    FacingLatch _facing;
    private readonly Vector3[] _prevAnchors = new Vector3[4];
    private readonly bool[] _hadAnchor = new bool[4];

    public PipelineSim(float yaw, Vector3 position, float scale = 1f, LegLayout layout = LegLayout.KneeCalfPair,
        SpineParent spine = SpineParent.NHara, bool extremities = false, SyntheticHumanoid? bodyOverride = null)
    {
        Body = bodyOverride ?? SyntheticHumanoid.Create(scale, layout: layout, spine: spine, extremities: extremities);
        Body.Resolve(LegConvention.Auto, out _);
        Controller.Config.PoseVariety = 0f; // the fixed layout, unless a test asks for variety
        Player = new PlayerFrame { Position = position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) };
        Map = new TentacleRagdollRig(Body.Rig, Body.Pose);
        Map.Sample(Body.Pose, position, Player.Rotation, Vector3.One, Animation);
        for (int i = 0; i < BaselineWorld.Length; i++) BaselineWorld[i] = Animation.World((BodyJoint)i);
        Metrics = BodyMetrics.FromJoints(Body.Joints(Body.Pose));
        Anim = Body.Pose;
        Work = Body.Pose.Clone();
        Array.Copy(BaselineWorld, PostedWorld, BaselineWorld.Length);
    }

    public Vector3 ToWorld(Vector3 model) => Origin + Vector3.Transform(model, Player.Rotation);
    public Vector3 ToModel(Vector3 world) => Vector3.Transform(world - Origin, Quaternion.Inverse(Player.Rotation));
    public Vector3 Forward => Vector3.Transform(Vector3.UnitZ, Player.Rotation);
    public Vector3 RootFor(int limb)
    {
        float angle = MathF.PI * 0.25f + limb * MathF.PI * 0.5f;
        return Player.Position + new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * 2.0f;
    }

    public Vector3 WorldOf(BodyJoint j) => ToWorld(Work.Position[Body.Rig[j]]);

    public Vector3 AnimWorld(BodyJoint j) => ToWorld(Anim.Position[Body.Rig[j]]);

    public void Step()
    {
        Time += Dt;
        if (Animate != null) Anim = Animate(Time);
        Quaternion facing = _facing.Update(Dt, Player.Rotation, Player.Position, HoldFacing && (Controller.MovementLocked || Controller.Phase == HoldPhase.Releasing), Controller.Active);
        Map.Sample(Anim, Origin, facing, Vector3.One, Animation);
        Span<LimbHoldInput> input = stackalloc LimbHoldInput[4];
        Span<Vector3> ends = stackalloc Vector3[4];
        for (int i = 0; i < 4; i++)
        {
            input[i] = new LimbHoldInput { Holding = Holding[i], RootWorld = RootFor(i) };
            ends[i] = WorldOf(TentacleHoldController.JointOf(i));
        }
        Span<Vector3> animated = stackalloc Vector3[4];
        for (int i = 0; i < 4; i++) animated[i] = AnimWorld(TentacleHoldController.JointOf(i));
        Controller.Struggle = Settings.Struggle;
        Controller.Update(Dt, new PlayerFrame { Position = Player.Position, Rotation = facing }, Metrics, input, ends, animated);

        for (int i = 0; i < 4; i++)
        {
            var h = Controller.Holds[i];
            if (h.Active)
            {
                if (_hadAnchor[i]) MaxAnchorStep = MathF.Max(MaxAnchorStep, Vector3.Distance(h.Anchor, _prevAnchors[i]));
                _prevAnchors[i] = h.Anchor; _hadAnchor[i] = true;
            }
            else _hadAnchor[i] = false;
        }

        if (!Controller.Active)
        {
            Ragdoll.Invalidate();
            Work.CopyTransformsFrom(Anim);
            for (int i = 0; i < PostedWorld.Length; i++) PostedWorld[i] = ToWorld(Anim.Position[Body.Rig.Bone[i]]);
            return;
        }

        Controller.Influence.CopyTo(Ragdoll.Influence);
        if (FullBodyAlways) Array.Fill(Ragdoll.Influence, 1f);
        int holds = ExtraPins?.Compose(Controller.Holds, _composed) ?? 0;
        Ragdoll.Step(Dt, Animation, ExtraPins == null ? Controller.Holds : _composed.AsSpan(0, holds), TentacleMath.GroundHeight(Origin.Y, Player.Position.Y), Controller.LimpScale, Settings);
        MaxGap = MathF.Max(MaxGap, Ragdoll.MaxJointGap());
        Resets = Ragdoll.Resets;
        Work.CopyTransformsFrom(Anim);
        Map.Apply(Work, Anim, Ragdoll, Animation, Player.Rotation, Vector3.One, Controller.BlendWeight, sampledRotation: facing);
        for (int i = 0; i < PostedWorld.Length; i++) PostedWorld[i] = ToWorld(Work.Position[Body.Rig.Bone[i]]);
    }

    public void Run(float seconds) { int n = (int)MathF.Round(seconds / Dt); for (int i = 0; i < n; i++) Step(); }

    public float LowestJointY()
    {
        float y = float.MaxValue;
        for (int i = 0; i < PostedWorld.Length; i++) y = MathF.Min(y, PostedWorld[i].Y);
        return y;
    }

    public Vector3 PostedOf(BodyJoint j) => PostedWorld[(int)j];
}

static class HoldControllerTests
{
    static PipelineSim New(float yaw = 0.8f) => new(yaw, new Vector3(100f, 12f, -40f));

    static void Hold(PipelineSim sim, params int[] limbs) { foreach (int l in limbs) sim.Holding[l] = true; }

    public static void Run()
    {
        T.Section("R. Hold controller + solver + retarget, end to end (player rotated and offset in the world)");
        TwoWrists();
        AsymmetricArmTargets();
        TwoAnkles();
        WristAndAnkle();
        FourPoint();
        SingleWrist();
        AddedMidLift();
        ReleaseFall();
        LoseOneWhileSuspended();
        YawInvariance();
        PinToGround();
        Smoothness();
        CalfHelperLayout();
        EverySkeletonVariant();
    }

    static void TwoWrists()
    {
        var sim = New();
        sim.Run(0.5f);
        Hold(sim, 0, 1);
        sim.Run(9f);
        var c = sim.Controller;
        T.Check("two wrists: suspended and locked", c.Phase == HoldPhase.Suspended && c.MovementLocked, $"phase={c.Phase} lift={c.Lift:F2}");
        float floor = sim.Player.Position.Y;
        float lowest = sim.LowestJointY() - floor;
        T.Check("two wrists: the body ends up about LiftHeight off the ground", lowest > 0.3f && lowest < 0.9f, $"lowest joint {lowest:F2} above the floor (target {c.Config.LiftHeight:F2} + foot)");
        float anchorErr = MathF.Max(Vector3.Distance(sim.PostedOf(BodyJoint.WristL), c.Holds[0].Anchor), Vector3.Distance(sim.PostedOf(BodyJoint.WristR), c.Holds[1].Anchor));
        T.Check("two wrists: the posed wrists sit on the tentacle anchors (so the coil follows the real limb)", anchorErr < 0.03f, $"worst={anchorErr * 100:F1} cm");
        float chestY = sim.PostedOf(BodyJoint.Chest).Y, pelvisY = sim.PostedOf(BodyJoint.Pelvis).Y, wristY = sim.PostedOf(BodyJoint.WristL).Y;
        T.Check("two wrists: hangs below the wrists, upright", wristY > chestY && chestY > pelvisY, $"wrist={wristY - floor:F2} chest={chestY - floor:F2} pelvis={pelvisY - floor:F2}");
        T.Check("two wrists: joints intact", sim.MaxGap < 0.015f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void AsymmetricArmTargets()
    {
        var body = SyntheticHumanoid.Create(seed: 31, armsBentHard: true, shoulderHelpers: true);
        int shoulderL = body.Find("j_ude_a_l"), elbowL = body.Find("j_ude_b_l");
        Vector3 upper = Vector3.Normalize(body.Pose.Position[elbowL] - body.Pose.Position[shoulderL]);
        body.Pose.TranslateSubtree(elbowL, upper * 0.075f); // a distinctly longer left upper arm
        int elbowR = body.Find("j_ude_b_r"), wristR = body.Find("j_te_r");
        Vector3 forearm = Vector3.Normalize(body.Pose.Position[wristR] - body.Pose.Position[elbowR]);
        body.Pose.TranslateSubtree(wristR, forearm * 0.01f); // a slightly longer right forearm

        var sim = new PipelineSim(0.8f, new Vector3(100f, 12f, -40f), bodyOverride: body);
        sim.Run(0.5f);
        Hold(sim, 0, 1);
        sim.Run(9f);
        float left = Vector3.Distance(sim.PostedOf(BodyJoint.ShoulderL), sim.Controller.Holds[0].Anchor);
        float right = Vector3.Distance(sim.PostedOf(BodyJoint.ShoulderR), sim.Controller.Holds[1].Anchor);
        float expectedLeft = sim.Metrics.ArmLengthFor(0) * 0.985f;
        float expectedRight = sim.Metrics.ArmLengthFor(1) * 0.985f;
        T.Check("asymmetric arms: each wrist target uses its own shoulder-to-wrist reach",
            left > right + 0.02f && MathF.Abs(left - expectedLeft) < 0.10f && MathF.Abs(right - expectedRight) < 0.10f,
            $"left={left:F3}m (target {expectedLeft:F3}), right={right:F3}m (target {expectedRight:F3})");
        T.Check("asymmetric arms: both wrists remain held while the shoulders settle",
            Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.Controller.Holds[0].Anchor) < 0.04f
                && Vector3.Distance(sim.PostedOf(BodyJoint.WristR), sim.Controller.Holds[1].Anchor) < 0.04f,
            $"miss L/R={Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.Controller.Holds[0].Anchor) * 100:F1}/"
                + $"{Vector3.Distance(sim.PostedOf(BodyJoint.WristR), sim.Controller.Holds[1].Anchor) * 100:F1}cm");
    }

    static void TwoAnkles()
    {
        var sim = New(-1.2f);
        sim.Run(0.5f);
        Hold(sim, 2, 3);
        sim.Run(10f);
        var c = sim.Controller;
        float floor = sim.Player.Position.Y;
        float headY = sim.PostedOf(BodyJoint.Head).Y, pelvisY = sim.PostedOf(BodyJoint.Pelvis).Y, ankleY = sim.PostedOf(BodyJoint.AnkleL).Y;
        T.Check("two ankles: hung upside down (head lowest, ankles highest)", c.Phase == HoldPhase.Suspended && headY < pelvisY && pelvisY < ankleY,
            $"phase={c.Phase} head={headY - floor:F2} pelvis={pelvisY - floor:F2} ankle={ankleY - floor:F2}");
        T.Check("two ankles: head clears the ground", headY - floor > 0.25f, $"head {headY - floor:F2} above the floor");
        float wristY = 0.5f * (sim.PostedOf(BodyJoint.WristL).Y + sim.PostedOf(BodyJoint.WristR).Y);
        float shoulderY = 0.5f * (sim.PostedOf(BodyJoint.ShoulderL).Y + sim.PostedOf(BodyJoint.ShoulderR).Y);
        T.Check("two ankles: arms hang down toward the ground", wristY < shoulderY - 0.25f, $"wrist={wristY - floor:F2} shoulder={shoulderY - floor:F2}");
        T.Check("two ankles: joints intact", sim.MaxGap < 0.02f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void WristAndAnkle()
    {
        var sim = New(2.1f);
        sim.Run(0.5f);
        Hold(sim, 0, 3);
        sim.Run(10f);
        var c = sim.Controller;
        float err = MathF.Max(Vector3.Distance(sim.PostedOf(BodyJoint.WristL), c.Holds[0].Anchor), Vector3.Distance(sim.PostedOf(BodyJoint.AnkleR), c.Holds[3].Anchor));
        T.Check("wrist + opposite ankle: suspended with both limbs on their anchors", c.Phase == HoldPhase.Suspended && err < 0.04f, $"phase={c.Phase} err={err * 100:F1} cm");
        T.Check("wrist + opposite ankle: the free limbs hang (free wrist and free ankle below their shoulder/hip)",
            sim.PostedOf(BodyJoint.WristR).Y < sim.PostedOf(BodyJoint.ShoulderR).Y + 0.05f && sim.PostedOf(BodyJoint.AnkleL).Y < sim.PostedOf(BodyJoint.HipL).Y + 0.05f);
        T.Check("wrist + opposite ankle: joints intact", sim.MaxGap < 0.02f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void FourPoint()
    {
        var sim = New(0.3f);
        sim.Run(0.5f);
        Hold(sim, 0, 1, 2, 3);
        sim.Run(10f);
        var c = sim.Controller;
        float err = 0f;
        for (int i = 0; i < 4; i++) err = MathF.Max(err, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), c.Holds[i].Anchor));
        T.Check("four limbs: spread and suspended, every limb on its anchor", c.Phase == HoldPhase.Suspended && err < 0.05f, $"phase={c.Phase} worst={err * 100:F1} cm");
        float span = Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.PostedOf(BodyJoint.WristR));
        T.Check("four limbs: the arms are splayed wider than the shoulders", span > 0.8f, $"wrist span={span:F2}");
        T.Check("four limbs: joints intact", sim.MaxGap < 0.03f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void SingleWrist()
    {
        var sim = New();
        sim.Run(0.5f);
        Hold(sim, 0);
        sim.Run(4f);
        var c = sim.Controller;
        T.Check("one wrist: tugged, not lifted, movement not stopped", (c.Phase == HoldPhase.Tugging) && c.Lift == 0f && !c.MovementLocked,
            $"phase={c.Phase} lift={c.Lift:F2} locked={c.MovementLocked}");
        float tug = Vector3.Distance(sim.PostedOf(BodyJoint.WristL), sim.BaselineWorld[(int)BodyJoint.WristL]);
        T.Check("one wrist: the arm is pulled toward its tentacle", tug > 0.1f, $"wrist moved {tug * 100:F0} cm");
        float slide = MathF.Max(Vector3.Distance(sim.PostedOf(BodyJoint.AnkleL), sim.BaselineWorld[(int)BodyJoint.AnkleL]), Vector3.Distance(sim.PostedOf(BodyJoint.AnkleR), sim.BaselineWorld[(int)BodyJoint.AnkleR]));
        T.Check("one wrist: feet stay planted", slide < 0.15f, $"ankle moved {slide * 100:F0} cm");
        T.Check("one wrist: joints intact", sim.MaxGap < 0.02f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void AddedMidLift()
    {
        var sim = New();
        sim.Run(0.5f);
        Hold(sim, 0, 1);
        sim.Run(3.0f);
        Hold(sim, 2);               // a third tentacle grabs an ankle while the player is rising
        sim.Run(1.0f);
        Hold(sim, 3);               // and a fourth
        sim.Run(8f);
        float maxStep = sim.Controller.Config.MaxAnchorSpeed * sim.Metrics.Scale * PipelineSim.Dt;
        T.Check("tentacles joining mid-lift never teleport a limb (anchor step <= speed limit)", sim.MaxAnchorStep <= maxStep * 1.02f + 1e-4f,
            $"max anchor step={sim.MaxAnchorStep * 100:F2} cm, limit={maxStep * 100:F2} cm");
        T.Check("joining mid-lift: ends suspended with intact bones", sim.Controller.Phase == HoldPhase.Suspended && sim.MaxGap < 0.03f, $"phase={sim.Controller.Phase} gap={sim.MaxGap * 100:F2} cm");
    }

    static void ReleaseFall()
    {
        var sim = New();
        sim.Run(0.5f);
        Hold(sim, 0, 1);
        sim.Run(8f);
        float high = sim.PostedOf(BodyJoint.Pelvis).Y;
        sim.Holding[0] = sim.Holding[1] = false;
        sim.Run(0.5f);
        float falling = sim.PostedOf(BodyJoint.Pelvis).Y;
        T.Check("releasing a suspended player: the body falls first", sim.Controller.Phase == HoldPhase.Releasing && falling < high - 0.2f, $"pelvis {high - sim.Player.Position.Y:F2}→{falling - sim.Player.Position.Y:F2}");
        sim.Run(3f);
        T.Check("then eases back to the animation and stops simulating", !sim.Controller.Active && sim.Controller.Phase == HoldPhase.Idle && !sim.Controller.MovementLocked,
            $"phase={sim.Controller.Phase} blend={sim.Controller.BlendWeight:F2}");
        float drift = 0f;
        for (int i = 0; i < sim.Work.Count; i++) drift = MathF.Max(drift, Vector3.Distance(sim.Work.Position[i], sim.Body.Pose.Position[i]));
        T.Check("after release the pose is exactly the animation again", drift < 1e-4f, $"drift={drift:E1}");
        T.Check("the fall stays finite and skeleton-valid", sim.MaxGap < 0.03f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    static void LoseOneWhileSuspended()
    {
        var sim = New();
        sim.Run(0.5f);
        Hold(sim, 0, 1);
        sim.Run(8f);
        sim.Holding[1] = false;
        sim.Run(4f);
        var c = sim.Controller;
        T.Check("losing one of two holds: the player is lowered, not dropped, and ends tugged by the remaining tentacle", c.Lift == 0f && c.Phase == HoldPhase.Tugging && !c.MovementLocked,
            $"phase={c.Phase} lift={c.Lift:F2}");
        float floor = sim.Player.Position.Y;
        T.Check("losing one hold: the body returns near the ground without clipping through it", sim.LowestJointY() >= floor - 0.002f && sim.LowestJointY() - floor < 0.2f,
            $"lowest={sim.LowestJointY() - floor:F2}");
        T.Check("losing one hold: joints intact", sim.MaxGap < 0.03f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    /// <summary>If j_asi_c is a mid-calf helper (and d is the ankle), the whole pipeline must work unchanged.</summary>
    static void CalfHelperLayout()
    {
        var sim = new PipelineSim(1.1f, new Vector3(-30f, 4f, 55f), 1f, LegLayout.CalfHelper);
        T.Check("calf-helper skeleton resolves to the b/d chain", sim.Body.Rig.Convention == LegConvention.KneeIsBAnkleIsD, sim.Body.Rig.Report);
        sim.Run(0.5f);
        Hold(sim, 2, 3);
        sim.Run(10f);
        float floor = sim.Player.Position.Y;
        float headY = sim.PostedOf(BodyJoint.Head).Y, pelvisY = sim.PostedOf(BodyJoint.Pelvis).Y, ankleY = sim.PostedOf(BodyJoint.AnkleL).Y;
        T.Check("calf-helper skeleton: hung by the ankles, head down, clear of the floor", sim.Controller.Phase == HoldPhase.Suspended && headY < pelvisY && pelvisY < ankleY && headY - floor > 0.2f,
            $"head={headY - floor:F2} pelvis={pelvisY - floor:F2} ankle={ankleY - floor:F2}");
        T.Check("calf-helper skeleton: joints intact and the helper bone rides rigidly with the shin", sim.MaxGap < 0.02f, $"worst={sim.MaxGap * 100:F2} cm");
    }

    /// <summary>The same two-wrist and two-ankle hangs must work on every plausible hierarchy and leg layout.</summary>
    static void EverySkeletonVariant()
    {
        int failures = 0; string first = string.Empty; int runs = 0;
        foreach (SpineParent spine in new[] { SpineParent.NHara, SpineParent.Pelvis })
        foreach (LegLayout layout in new[] { LegLayout.KneeCalfPair, LegLayout.Standard, LegLayout.CalfHelper, LegLayout.ThighHelper, LegLayout.RueLive })
        foreach (float scale in new[] { 0.6f, 1f, 1.3f })
        foreach (bool ankles in new[] { false, true })
        {
            runs++;
            var sim = new PipelineSim(0.7f, new Vector3(5f, 2f, -3f), scale, layout, spine);
            sim.Run(0.5f);
            if (ankles) Hold(sim, 2, 3); else Hold(sim, 0, 1);
            sim.Run(9f);
            float floor = sim.Player.Position.Y;
            bool good = sim.Controller.Phase == HoldPhase.Suspended && sim.MaxGap < 0.02f
                && sim.LowestJointY() - floor > 0.2f * scale
                && (ankles ? sim.PostedOf(BodyJoint.Head).Y < sim.PostedOf(BodyJoint.Pelvis).Y : sim.PostedOf(BodyJoint.Chest).Y > sim.PostedOf(BodyJoint.Pelvis).Y);
            if (!good && failures++ == 0) first = $"{spine}/{layout}/x{scale}/{(ankles ? "ankles" : "wrists")}: phase={sim.Controller.Phase} gap={sim.MaxGap * 100:F1} cm lowest={sim.LowestJointY() - floor:F2}";
        }
        T.Check($"all {runs} hierarchy × leg layout × size × hold combinations lift and hang correctly", failures == 0, failures == 0 ? "" : $"{failures} failed; first: {first}");
    }

    /// <summary>With the controller's own pacing no bone should ever snap from one frame to the next.</summary>
    static void Smoothness()
    {
        foreach (var (label, limbs) in new[] { ("two wrists", new[] { 0, 1 }), ("two ankles (inversion)", new[] { 2, 3 }), ("wrist + opposite ankle", new[] { 0, 3 }), ("all four", new[] { 0, 1, 2, 3 }) })
        {
            var sim = New();
            sim.Settings.Struggle = 0.5f;
            sim.Run(0.5f);
            Hold(sim, limbs);
            TentacleModelPose? previous = null;
            float worst = 0f;
            for (int f = 0; f < 60 * 10; f++)
            {
                sim.Run(PipelineSim.Dt);
                if (previous != null)
                    for (int i = 0; i < sim.Work.Count; i++)
                        worst = MathF.Max(worst, TentaclePoseMath.AngleBetween(previous.Rotation[i], sim.Work.Rotation[i]));
                previous = sim.Work.Clone();
            }
            worst *= 180f / MathF.PI;
            T.Check($"{label}: no bone turns more than 16° in one frame", worst < 16f, $"worst={worst:F1}°/frame");
        }
    }

    static void PinToGround()
    {
        foreach (var (label, limbs) in new[] { ("all four", new[] { 0, 1, 2, 3 }), ("both wrists", new[] { 0, 1 }), ("both ankles", new[] { 2, 3 }) })
        {
            var sim = New(1.4f);
            sim.Controller.Config.Style = HoldStyle.PinToGround;
            sim.Settings.Struggle = 0f;
            sim.Run(0.5f);
            Hold(sim, limbs);
            sim.Run(10f);
            float floor = sim.Player.Position.Y;
            float pelvis = sim.PostedOf(BodyJoint.Pelvis).Y - floor;
            float err = 0f;
            foreach (int i in limbs) err = MathF.Max(err, Vector3.Distance(sim.PostedOf(TentacleHoldController.JointOf(i)), sim.Controller.Holds[i].Anchor));
            T.Check($"ground pin, {label}: limbs are held on their ground anchors", err < 0.04f, $"worst={err * 100:F1} cm");
            T.Check($"ground pin, {label}: nothing sinks through the floor, joints intact", sim.LowestJointY() - floor > -0.02f && sim.MaxGap < 0.025f,
                $"lowest={sim.LowestJointY() - floor:F3} gap={sim.MaxGap * 100:F2} cm");
            if (limbs.Length == 4)
            {
                Quaternion turned = sim.Ragdoll.Orientation(3);
                float up = Vector3.Transform(Vector3.UnitZ, turned).Y;
                T.Check("ground pin, all four: lying flat on the back", pelvis < 0.3f && sim.PostedOf(BodyJoint.Head).Y - floor < 0.35f && up > 0.7f,
                    $"pelvis={pelvis:F2} head={sim.PostedOf(BodyJoint.Head).Y - floor:F2} chest-up={up:F2}");
            }
            else T.Check($"ground pin, {label}: the body is brought down", pelvis < 0.6f, $"pelvis={pelvis:F2}");
        }
    }

    static void YawInvariance()
    {
        var a = New(0f);
        var b = New(2.4f);
        foreach (var sim in new[] { a, b }) { sim.Run(0.5f); Hold(sim, 0, 1); sim.Run(9f); }
        Vector3 la = a.ToModel(a.PostedOf(BodyJoint.Pelvis)), lb = b.ToModel(b.PostedOf(BodyJoint.Pelvis));
        Vector3 ha = a.ToModel(a.PostedOf(BodyJoint.Head)), hb = b.ToModel(b.PostedOf(BodyJoint.Head));
        T.Check("the result in the player's own frame does not depend on which way the player faces", Vector3.Distance(la, lb) < 0.05f && Vector3.Distance(ha, hb) < 0.06f,
            $"pelvis Δ={Vector3.Distance(la, lb) * 100:F1} cm head Δ={Vector3.Distance(ha, hb) * 100:F1} cm");
    }
}
