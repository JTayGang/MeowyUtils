using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>Drives the pure ragdoll the way the render hook does, with anchors defined by a callback.</summary>
sealed class SuspensionSim
{
    public const float Dt = 1f / 60f;
    public readonly SyntheticHumanoid Body;
    public readonly TentacleRagdoll Ragdoll = new();
    public readonly TentacleRagdollRig Map;
    public readonly RagdollAnimation Animation = new();
    public readonly TentacleSuspensionSettings Settings = new() { Struggle = 0f };
    public readonly TentacleModelPose Anim;
    public float Time, MaxGap;

    public SuspensionSim(SyntheticHumanoid body, TentacleModelPose? animated = null)
    {
        Body = body;
        Anim = animated ?? body.Pose;
        Map = new TentacleRagdollRig(body.Rig, body.Pose);
        Map.Sample(Anim, Vector3.Zero, Quaternion.Identity, Vector3.One, Animation);
    }

    public static SuspensionSim New(float scale = 1f)
    {
        var body = SyntheticHumanoid.Create(scale);
        body.Resolve(LegConvention.Auto, out _);
        return new SuspensionSim(body);
    }

    public Vector3 Base(BodyJoint j) => Animation.Joint[(int)j];
    public Vector3 Now(BodyJoint j) => Ragdoll.JointPosition(j);

    public void Step(SuspensionHold[] holds, float limp, float dt = Dt)
    {
        Time += dt;
        Ragdoll.Step(dt, Animation, holds, 0f, limp, Settings);
        MaxGap = MathF.Max(MaxGap, Ragdoll.MaxJointGap());
    }

    public void Run(float seconds, Func<float, SuspensionHold[]> holdsAt, Func<float, float> limpAt, float dt = Dt, Action? each = null)
    {
        int frames = (int)MathF.Round(seconds / dt);
        for (int f = 0; f < frames; f++)
        {
            Step(holdsAt(Time), limpAt(Time), dt);
            each?.Invoke();
        }
    }

    public Vector3[] Snapshot()
    {
        var joints = new Vector3[TentacleJoints.Count];
        for (int i = 0; i < joints.Length; i++) joints[i] = Now((BodyJoint)i);
        return joints;
    }

    /// <summary>(flex, twist, side) of segment c against its parent, in degrees.</summary>
    public Vector3 JointAngles(int c)
    {
        Quaternion neutral = Ragdoll.Orientation(TentacleRagdoll.ParentOf[c]) * Animation.Neutral[c];
        return TentacleRagdoll.Decompose(Quaternion.Conjugate(neutral) * Ragdoll.Orientation(c)) * (180f / MathF.PI);
    }
}

static class SuspensionTests
{
    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
    static float Limp(float t) => Smooth((t - 0.4f) / 1.5f);
    static SuspensionHold[] None(float t) => Array.Empty<SuspensionHold>();

    public static Func<float, SuspensionHold[]> Lift(SuspensionSim sim, params (BodyJoint joint, Vector3 target)[] pins)
        => t =>
        {
            var holds = new SuspensionHold[pins.Length];
            float p = Smooth((t - 0.6f) / 3.2f);
            for (int i = 0; i < pins.Length; i++)
                holds[i] = new SuspensionHold
                {
                    Active = true, Joint = pins[i].joint, Grip = Math.Clamp(t / 0.4f, 0f, 1f),
                    Anchor = Vector3.Lerp(sim.Base(pins[i].joint), pins[i].target, p),
                };
            return holds;
        };

    static (BodyJoint, Vector3)[] Wrists(float y = 2.5f) => new[] { (BodyJoint.WristL, new Vector3(0.22f, y, 0f)), (BodyJoint.WristR, new Vector3(-0.22f, y, 0f)) };
    static (BodyJoint, Vector3)[] Ankles(float y = 2.5f) => new[] { (BodyJoint.AnkleL, new Vector3(0.12f, y, 0f)), (BodyJoint.AnkleR, new Vector3(-0.12f, y, 0f)) };
    static (BodyJoint, Vector3)[] Four() => new[]
    {
        (BodyJoint.WristL, new Vector3(0.55f, 2.35f, 0f)), (BodyJoint.WristR, new Vector3(-0.55f, 2.35f, 0f)),
        (BodyJoint.AnkleL, new Vector3(0.48f, 0.65f, 0f)), (BodyJoint.AnkleR, new Vector3(-0.48f, 0.65f, 0f)),
    };

    static float AnchorError(SuspensionSim sim, (BodyJoint joint, Vector3 target)[] pins)
    {
        float worst = 0f;
        foreach (var (joint, target) in pins) worst = MathF.Max(worst, Vector3.Distance(sim.Now(joint), target));
        return worst;
    }

    static float Motion(Vector3[] a, Vector3[] b)
    {
        float worst = 0f;
        for (int i = 0; i < a.Length; i++) worst = MathF.Max(worst, Vector3.Distance(a[i], b[i]));
        return worst;
    }

    static float Lowest(SuspensionSim sim)
    {
        float y = float.MaxValue;
        foreach (Vector3 p in sim.Snapshot()) y = MathF.Min(y, p.Y);
        return y;
    }

    /// <summary>Runs a hold and checks everything that must be true of any suspended body.</summary>
    static SuspensionSim Common(string label, (BodyJoint, Vector3)[] pins, float seconds = 10f)
    {
        var sim = SuspensionSim.New();
        float kneeBack = 0f, elbowBack = 0f, footTwist = 0f, footSide = 0f;
        sim.Run(seconds, Lift(sim, pins), Limp, each: () =>
        {
            for (int side = 0; side < 2; side++)
            {
                kneeBack = MathF.Max(kneeBack, sim.JointAngles(14 + side).X);
                elbowBack = MathF.Max(elbowBack, -sim.JointAngles(8 + side).X);
                footTwist = MathF.Max(footTwist, MathF.Abs(sim.JointAngles(16 + side).Y));
                footSide = MathF.Max(footSide, MathF.Abs(sim.JointAngles(16 + side).Z));
            }
        });
        Vector3[] before = sim.Snapshot();
        sim.Step(Lift(sim, pins)(sim.Time), 1f);
        T.Check($"{label}: held joints sit on their anchors", AnchorError(sim, pins) < 0.012f, $"err={AnchorError(sim, pins) * 100:F2} cm");
        T.Check($"{label}: joints never come apart", sim.MaxGap < 0.015f, $"worst gap={sim.MaxGap * 100:F2} cm");
        T.Check($"{label}: knees and elbows never bend backward", kneeBack < 12f && elbowBack < 12f, $"knee={kneeBack:F1}° elbow={elbowBack:F1}°");
        T.Check($"{label}: feet never twist or roll sideways", footTwist < 22f && footSide < 20f, $"twist={footTwist:F1}° side={footSide:F1}°");
        T.Check($"{label}: comes to rest", Motion(before, sim.Snapshot()) < 0.003f, $"delta={Motion(before, sim.Snapshot()) * 1000:F2} mm/frame");
        return sim;
    }

    public static void Run()
    {
        T.Section("O. Ragdoll solver");

        var idle = SuspensionSim.New();
        idle.Run(3f, None, _ => 0f);
        float drift = Motion(idle.Snapshot(), idle.Animation.Joint);
        T.Check("no holds and no limpness leaves the animated pose in place", drift < 0.01f, $"max drift={drift * 100:F2} cm");

        var posedBody = SyntheticHumanoid.Create(); posedBody.Resolve(LegConvention.Auto, out _);
        var posed = posedBody.Pose.Clone();
        foreach (var (name, degrees) in new[] { ("j_ude_b_l", -95f), ("j_ude_a_r", -150f), ("j_asi_a_l", -80f), ("j_asi_c_l", 90f), ("j_kubi", 25f) })
        {
            int bone = posedBody.Find(name);
            posed.RotateSubtree(bone, posed.Position[bone], Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180f));
        }
        var follow = new SuspensionSim(posedBody, posed);
        Array.Fill(follow.Ragdoll.Influence, 0.6f); // the body as the controller leaves it while only part of it is held
        follow.Run(3f, None, _ => 0f);
        drift = Motion(follow.Snapshot(), follow.Animation.Joint);
        T.Check("a very different animation (raised arm, lifted leg) is followed, not fought", drift < 0.015f, $"max drift={drift * 100:F2} cm");

        var wrists = Common("two wrists", Wrists());
        T.Check("two wrists: hangs upright below the hands", wrists.Now(BodyJoint.WristL).Y > wrists.Now(BodyJoint.Chest).Y
            && wrists.Now(BodyJoint.Chest).Y > wrists.Now(BodyJoint.Pelvis).Y && wrists.Now(BodyJoint.Pelvis).Y > wrists.Now(BodyJoint.AnkleL).Y && Lowest(wrists) > 0.1f,
            $"chest={wrists.Now(BodyJoint.Chest).Y:F2} pelvis={wrists.Now(BodyJoint.Pelvis).Y:F2} lowest={Lowest(wrists):F2}");
        T.Check("two wrists: each carries roughly half the body", wrists.Ragdoll.PinLoad[(int)BodyJoint.WristL] is > 0.3f and < 0.75f,
            $"load={wrists.Ragdoll.PinLoad[(int)BodyJoint.WristL]:F2}");

        var ankles = Common("two ankles", Ankles(), 14f);
        T.Check("two ankles: upside down, head lowest and clear of the floor", ankles.Now(BodyJoint.Head).Y < ankles.Now(BodyJoint.Pelvis).Y
            && ankles.Now(BodyJoint.Head).Y > 0.2f, $"head={ankles.Now(BodyJoint.Head).Y:F2} pelvis={ankles.Now(BodyJoint.Pelvis).Y:F2}");
        Common("four-point spread", Four());
        Common("one wrist", new[] { (BodyJoint.WristL, new Vector3(0.1f, 2.5f, 0f)) }, 16f);
        Common("one ankle", new[] { (BodyJoint.AnkleL, new Vector3(0.1f, 2.6f, 0f)) }, 16f);
        Common("wrist + opposite ankle", new[] { (BodyJoint.WristL, new Vector3(0.2f, 2.2f, 0f)), (BodyJoint.AnkleR, new Vector3(-0.2f, 2.0f, 0.1f)) }, 14f);

        // Release.
        float high = wrists.Now(BodyJoint.Pelvis).Y;
        wrists.Run(5f, None, _ => 1f);   // the head is held firmly (limpness 0.25), so the fold on landing takes about half a second longer to finish than it did at 0.65
        T.Check("released: falls, stays above the floor and finite", wrists.Now(BodyJoint.Pelvis).Y < high - 0.5f && Lowest(wrists) > -0.01f,
            $"pelvis {high:F2}→{wrists.Now(BodyJoint.Pelvis).Y:F2}, lowest={Lowest(wrists):F3}");
        Vector3[] rest = wrists.Snapshot();
        wrists.Run(0.2f, None, _ => 1f);
        T.Check("released: settles on the ground instead of jittering", Motion(rest, wrists.Snapshot()) < 0.02f, $"moved {Motion(rest, wrists.Snapshot()) * 100:F1} cm in 0.2 s");

        Struggle();
        Muscle();
        Press();
        FrameRate();
        Sizes();
        Cost();
        CostConfigurations();
    }

    static void Struggle()
    {
        float Range(float strength, out float anchor, out float gap)
        {
            var sim = SuspensionSim.New();
            sim.Settings.Struggle = strength;
            var pins = Wrists();
            sim.Run(6f, Lift(sim, pins), Limp);
            float lo = float.MaxValue, hi = float.MinValue, worst = 0f;
            sim.MaxGap = 0f;
            sim.Run(8f, Lift(sim, pins), Limp, each: () =>
            {
                float knee = sim.JointAngles(14).X;
                lo = MathF.Min(lo, knee); hi = MathF.Max(hi, knee);
                worst = MathF.Max(worst, AnchorError(sim, pins));
            });
            anchor = worst; gap = sim.MaxGap;
            return hi - lo;
        }
        float calm = Range(0f, out _, out _), fighting = Range(1f, out float err, out float g);
        T.Check("struggle off: the hung body is still", calm < 2f, $"knee range={calm:F1}°");
        T.Check("struggle on: the legs work against the hold", fighting > 15f, $"knee range={fighting:F1}°");
        T.Check("struggle on: grips and joints stay intact", err < 0.015f && g < 0.02f, $"anchor={err * 100:F2} cm gap={g * 100:F2} cm");
    }

    static void Muscle()
    {
        float Sag(float muscle)
        {
            var sim = SuspensionSim.New();
            sim.Settings.Muscle = muscle;
            sim.Run(12f, Lift(sim, Ankles()), Limp);
            float total = 0f;
            for (int c = 1; c < TentacleRagdoll.Segments; c++)
            {
                Quaternion animated = Quaternion.Conjugate(sim.Animation.Frame[TentacleRagdoll.ParentOf[c]]) * sim.Animation.Frame[c];
                Quaternion now = Quaternion.Conjugate(sim.Ragdoll.Orientation(TentacleRagdoll.ParentOf[c])) * sim.Ragdoll.Orientation(c);
                total += TentaclePoseMath.AngleBetween(animated, now) * 180f / MathF.PI;
            }
            return total;
        }
        float weak = Sag(0.3f), strong = Sag(2.2f);
        T.Check("muscle strength resists being folded by gravity", strong < weak * 0.8f, $"total joint deflection weak={weak:F0}° strong={strong:F0}°");
    }

    static void Press()
    {
        var sim = SuspensionSim.New();
        var pins = new[] { (BodyJoint.Chest, new Vector3(0f, 0.2f, 0.45f)) };
        sim.Run(6f, Lift(sim, pins), Limp);
        T.Check("chest pushed to the ground: the body folds down without sinking in", sim.Now(BodyJoint.Chest).Y < 0.3f && Lowest(sim) > -0.01f && sim.MaxGap < 0.02f,
            $"chest={sim.Now(BodyJoint.Chest).Y:F2} lowest={Lowest(sim):F3} gap={sim.MaxGap * 100:F2} cm");
    }

    static void FrameRate()
    {
        foreach (var (label, pins) in new[] { ("two wrists", Wrists()), ("two ankles", Ankles()), ("four-point", Four()) })
        {
            Vector3[] At(float fps)
            {
                var sim = SuspensionSim.New();
                sim.Run(12f, Lift(sim, pins), Limp, 1f / fps);
                return sim.Snapshot();
            }
            Vector3[] reference = At(60f);
            float worst = 0f;
            foreach (float fps in new[] { 20f, 30f, 45f, 144f }) worst = MathF.Max(worst, Motion(reference, At(fps)));
            T.Check($"{label}: 20 to 144 fps all settle into the same pose", worst < 0.04f, $"worst joint Δ={worst * 100:F1} cm");
        }
    }

    static void Sizes()
    {
        foreach (float scale in new[] { 0.55f, 1.35f })
        {
            var sim = SuspensionSim.New(scale);
            var pins = Wrists(2.5f * scale);
            sim.Run(9f, Lift(sim, pins), Limp);
            T.Check($"size ×{scale}: hangs cleanly", AnchorError(sim, pins) < 0.02f && sim.MaxGap < 0.02f && sim.Now(BodyJoint.Chest).Y > sim.Now(BodyJoint.Pelvis).Y,
                $"anchor={AnchorError(sim, pins) * 100:F2} cm gap={sim.MaxGap * 100:F2} cm");
        }
    }

    static void Cost()
    {
        var sim = SuspensionSim.New();
        sim.Settings.Struggle = 0.5f;
        var holds = Lift(sim, Four());
        sim.Run(2f, holds, Limp);
        SuspensionHold[] fixedHolds = holds(5f);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 600; i++) sim.Ragdoll.Step(SuspensionSim.Dt, sim.Animation, fixedHolds, 0f, 1f, sim.Settings);
        double ms = clock.Elapsed.TotalMilliseconds / 600;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        T.Check("solver cost per 60 fps frame stays small", ms < 1.5, $"{ms:F3} ms");
        T.Check("solver does not allocate per frame", allocated < 4096, $"{allocated} bytes over 600 frames");
    }

    /// <summary>Measures equal simulated durations at different frame deltas and representative hold/influence layouts.</summary>
    static void CostConfigurations()
    {
        // The partial profile mirrors the controller's TugArm influence. The final fixture deliberately makes
        // the distal leg chain kinematic as well, so the fixed/fixed no-op path is exercised directly.
        float[] tugArmInfluence = { .20f, .30f, .38f, .50f, .28f, .22f, 1f, .15f, 1f, .08f, 1f, .08f, .06f, .06f, .06f, .06f, 0f, 0f };
        float[] kinematicLegInfluence = { 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 0f, 0f, 0f, 0f };
        var cases = new (string Label, (BodyJoint, Vector3)[] Pins, int InfluenceProfile)[]
        {
            ("two wrists", Wrists(), 0),
            ("four-point", Four(), 0),
            ("TugArm influence", Wrists(), 1),
            ("kinematic lower chain", Wrists(), 2),
        };
        const float measuredSeconds = 2f;

        foreach (var (label, pins, influenceProfile) in cases)
        {
            Vector3[]? at20 = null, at60 = null, at144 = null;
            foreach (float fps in new[] { 20f, 60f, 144f })
            {
                var sim = SuspensionSim.New();
                if (influenceProfile == 1) Array.Copy(tugArmInfluence, sim.Ragdoll.Influence, tugArmInfluence.Length);
                else if (influenceProfile == 2) Array.Copy(kinematicLegInfluence, sim.Ragdoll.Influence, kinematicLegInfluence.Length);
                sim.Settings.Struggle = 0.5f;
                var holds = Lift(sim, pins);
                sim.Run(2f, holds, Limp); // initialise, establish grips and warm up before timing
                SuspensionHold[] fixedHolds = holds(5f);

                float dt = 1f / fps;
                int frames = (int)MathF.Round(measuredSeconds * fps);
                int substeps = Math.Clamp((int)MathF.Ceiling(dt * Math.Clamp(sim.Settings.SubstepHz, 240, 2400)), 2, 48);
                long beforeAllocation = GC.GetAllocatedBytesForCurrentThread();
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < frames; i++)
                    sim.Ragdoll.Step(dt, sim.Animation, fixedHolds, 0f, 1f, sim.Settings);
                clock.Stop();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAllocation;

                Vector3[] snapshot = sim.Snapshot();
                bool finite = true;
                foreach (Vector3 point in snapshot)
                    finite &= float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
                float jointGap = sim.Ragdoll.MaxJointGap();

                double msPerFrame = clock.Elapsed.TotalMilliseconds / frames;
                double usPerSubstep = clock.Elapsed.TotalMicroseconds / (frames * substeps);
                T.Check($"solver profile {label} at {fps:F0} fps", finite && sim.Ragdoll.Resets == 0 && allocated < 4096 && jointGap < 0.02f,
                    $"SubstepHz={sim.Settings.SubstepHz}; substeps/frame={substeps}; ms/frame={msPerFrame:F3}; µs/substep={usPerSubstep:F2}; alloc={allocated} B; resets={sim.Ragdoll.Resets}; joint gap={jointGap * 100:F2} cm");

                if (fps == 20f) at20 = snapshot;
                else if (fps == 60f) at60 = snapshot;
                else at144 = snapshot;
            }

            float worstDelta = MathF.Max(Motion(at60!, at20!), Motion(at60!, at144!));
            T.Check($"solver profile {label}: 20/60/144 fps converge", worstDelta < 0.04f,
                $"worst joint Δ={worstDelta * 100:F1} cm over {measuredSeconds:F1} s");
        }
    }
}
