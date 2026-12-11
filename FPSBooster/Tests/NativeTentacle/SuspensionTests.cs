using System;
using System.Collections.Generic;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>Drives the pure solver over time the way the render hook does, with anchors defined by a callback.</summary>
sealed class SuspensionSim
{
    public const float Dt = 1f / 60f;
    public readonly SyntheticHumanoid Body;
    public readonly TentacleSuspensionSolver Solver = new();
    public readonly TentacleSuspensionSettings Settings = new();
    public readonly Vector3[] Baseline;
    public float Floor;
    public float Time;
    public Vector3 Forward = Vector3.UnitZ;
    public float MaxSpeed, MaxStepError;
    public Vector3[] PrevSolved = new Vector3[TentacleJoints.Count];

    public SuspensionSim(SyntheticHumanoid body)
    {
        Body = body;
        Baseline = body.Joints(body.Pose);
        Solver.Reset(Baseline);
        Array.Copy(Baseline, PrevSolved, Baseline.Length);
    }

    public Vector3 Base(BodyJoint j) => Baseline[(int)j];
    public Vector3 Now(BodyJoint j) => Solver.X[(int)j];

    public void Run(float seconds, Func<float, float, SuspensionHold[]> holdsAt, Func<float, float> limpAt)
    {
        int frames = (int)MathF.Round(seconds / Dt);
        for (int f = 0; f < frames; f++)
        {
            Time += Dt;
            SuspensionHold[] holds = holdsAt(Time, Dt);
            Solver.Step(Dt, Baseline, Forward, holds, Floor, limpAt(Time), Settings);
            for (int i = 0; i < Baseline.Length; i++)
            {
                MaxSpeed = MathF.Max(MaxSpeed, Vector3.Distance(Solver.X[i], PrevSolved[i]) / Dt);
                PrevSolved[i] = Solver.X[i];
            }
            MaxStepError = MathF.Max(MaxStepError, Solver.MaxBoneError());
        }
    }

    public float FrameDelta()
    {
        float worst = 0f;
        for (int i = 0; i < Baseline.Length; i++) worst = MathF.Max(worst, Vector3.Distance(Solver.X[i], PrevSolved[i]));
        return worst;
    }
}

static class SuspensionTests
{
    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }

    // Anchors that start at each held joint's baseline position and rise to (target) over `rise` seconds after `delay`.
    static Func<float, float, SuspensionHold[]> Lift(SuspensionSim sim, (BodyJoint joint, Vector3 target)[] pins, float delay, float rise, float gripTime = 0.4f)
    {
        return (t, _) =>
        {
            var holds = new SuspensionHold[pins.Length];
            float p = Smooth((t - delay) / rise);
            for (int i = 0; i < pins.Length; i++)
                holds[i] = new SuspensionHold
                {
                    Active = true, Joint = pins[i].joint, Grip = Math.Clamp(t / gripTime, 0f, 1f),
                    Anchor = Vector3.Lerp(sim.Base(pins[i].joint), pins[i].target, p),
                };
            return holds;
        };
    }

    static float Limp(float t) => Smooth(t / 0.8f);

    static float Deg(float r) => r * 180f / MathF.PI;

    static float AngleFromUp(Vector3 v) => Deg(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(v), Vector3.UnitY), -1f, 1f)));

    public static void Run()
    {
        T.Section("O. Suspension solver: scenarios on a synthetic humanoid");
        Idle();
        HangByWrists();
        HangByAnkles();
        MixedAndSingle();
        FourPoint();
        ReleaseDrop();
        Pulled();
        Scaled();
    }

    static SuspensionSim New(float scale = 1f, bool bentArms = false)
    {
        var body = SyntheticHumanoid.Create(scale, armsBentHard: bentArms);
        body.Resolve(LegConvention.Auto, out _);
        return new SuspensionSim(body);
    }

    static void Idle()
    {
        var sim = New();
        sim.Run(3f, (_, _) => Array.Empty<SuspensionHold>(), _ => 0f);
        float worst = 0f;
        for (int i = 0; i < TentacleJoints.Count; i++) worst = MathF.Max(worst, Vector3.Distance(sim.Solver.X[i], sim.Baseline[i]));
        T.Check("no holds and zero limpness leaves the animated pose in place", worst < 0.012f, $"max drift={worst * 100:F2} cm");
    }

    static void HangByWrists()
    {
        var sim = New();
        float y = 2.5f;
        var pins = new[] { (BodyJoint.WristL, new Vector3(0.22f, y, 0.0f)), (BodyJoint.WristR, new Vector3(-0.22f, y, 0.0f)) };
        sim.Run(9f, Lift(sim, pins, 0.6f, 3f), Limp);
        var s = sim.Solver;
        float anchorErr = MathF.Max(Vector3.Distance(sim.Now(BodyJoint.WristL), pins[0].Item2), Vector3.Distance(sim.Now(BodyJoint.WristR), pins[1].Item2));
        T.Check("wrists sit on their anchors", anchorErr < 0.002f, $"err={anchorErr * 100:F2} cm");
        float pelvisY = sim.Now(BodyJoint.Pelvis).Y, chestY = sim.Now(BodyJoint.Chest).Y, wristY = sim.Now(BodyJoint.WristL).Y;
        T.Check("body hangs below the wrists (chest below wrists, pelvis below chest)", chestY < wristY && pelvisY < chestY,
            $"wrist={wristY:F2} chest={chestY:F2} pelvis={pelvisY:F2}");
        float lowest = float.MaxValue;
        for (int i = 0; i < TentacleJoints.Count; i++) lowest = MathF.Min(lowest, s.X[i].Y);
        T.Check("the player is raised clear of the floor", lowest > 0.15f, $"lowest joint y={lowest:F2}");
        float tilt = AngleFromUp(sim.Now(BodyJoint.Neck) - sim.Now(BodyJoint.Pelvis));
        T.Check("torso hangs roughly upright", tilt < 30f, $"spine tilt={tilt:F1}°");
        float legAngle = AngleFromUp(sim.Now(BodyJoint.HipL) - sim.Now(BodyJoint.AnkleL));
        T.Check("legs dangle down (hip above ankle)", legAngle < 30f, $"leg tilt={legAngle:F1}°");
        float kneeDeg = Deg(TentacleHingeMath.InteriorAngle(sim.Now(BodyJoint.HipL), sim.Now(BodyJoint.KneeL), sim.Now(BodyJoint.AnkleL)));
        float elbowDeg = Deg(TentacleHingeMath.InteriorAngle(sim.Now(BodyJoint.ShoulderL), sim.Now(BodyJoint.ElbowL), sim.Now(BodyJoint.WristL)));
        T.Check("arms are taut overhead and knees are not folded", elbowDeg > 150f && kneeDeg > 120f, $"elbow={elbowDeg:F0}° knee={kneeDeg:F0}°");
        T.Check("bone lengths stay within 1%", sim.MaxStepError < 0.01f, $"worst={sim.MaxStepError * 100:F2}%");
        T.Check("motion is bounded while lifting", sim.MaxSpeed < 7f, $"peak joint speed={sim.MaxSpeed:F2}/s");
        T.Check("it settles (per-frame motion under 2 mm)", sim.FrameDelta() < 0.002f, $"delta={sim.FrameDelta() * 1000:F2} mm");
        T.Info("wrist hang", $"pelvis y={pelvisY:F2}, ankle y={sim.Now(BodyJoint.AnkleL).Y:F2}, head y={sim.Now(BodyJoint.Head).Y:F2}, load/wrist={s.PinLoad[(int)BodyJoint.WristL]:F2}");
    }

    static void HangByAnkles()
    {
        var sim = New();
        float y = 2.5f;
        var pins = new[] { (BodyJoint.AnkleL, new Vector3(0.12f, y, 0.0f)), (BodyJoint.AnkleR, new Vector3(-0.12f, y, 0.0f)) };
        sim.Run(10f, Lift(sim, pins, 0.6f, 3.5f), Limp);
        var s = sim.Solver;
        float anchorErr = MathF.Max(Vector3.Distance(sim.Now(BodyJoint.AnkleL), pins[0].Item2), Vector3.Distance(sim.Now(BodyJoint.AnkleR), pins[1].Item2));
        T.Check("ankles sit on their anchors", anchorErr < 0.002f, $"err={anchorErr * 100:F2} cm");
        float headY = sim.Now(BodyJoint.Head).Y, pelvisY = sim.Now(BodyJoint.Pelvis).Y, ankleY = sim.Now(BodyJoint.AnkleL).Y;
        T.Check("body is inverted: head lowest, pelvis between, ankles on top", headY < pelvisY && pelvisY < ankleY,
            $"head={headY:F2} pelvis={pelvisY:F2} ankle={ankleY:F2}");
        T.Check("head is clear of the floor", headY > 0.1f, $"head y={headY:F2}");
        float wristY = (sim.Now(BodyJoint.WristL).Y + sim.Now(BodyJoint.WristR).Y) * 0.5f;
        float shoulderY = (sim.Now(BodyJoint.ShoulderL).Y + sim.Now(BodyJoint.ShoulderR).Y) * 0.5f;
        T.Check("arms hang down under gravity (wrists below shoulders)", wristY < shoulderY - 0.25f, $"wrist={wristY:F2} shoulder={shoulderY:F2}");
        float kneeDeg = Deg(TentacleHingeMath.InteriorAngle(sim.Now(BodyJoint.HipL), sim.Now(BodyJoint.KneeL), sim.Now(BodyJoint.AnkleL)));
        T.Check("legs are taut between ankle anchors and pelvis", kneeDeg > 130f, $"knee={kneeDeg:F0}°");
        T.Check("bone lengths stay within 1%", sim.MaxStepError < 0.01f, $"worst={sim.MaxStepError * 100:F2}%");
        T.Check("it settles (per-frame motion under 2 mm)", sim.FrameDelta() < 0.002f, $"delta={sim.FrameDelta() * 1000:F2} mm");
        T.Info("ankle hang", $"head y={headY:F2}, wrist y={wristY:F2}, shoulder y={shoulderY:F2}, peak speed={sim.MaxSpeed:F2}/s");
    }

    static void MixedAndSingle()
    {
        var one = New();
        var pinOne = new[] { (BodyJoint.WristL, new Vector3(0.1f, 2.5f, 0f)) };
        one.Run(9f, Lift(one, pinOne, 0.6f, 3f), Limp);
        T.Check("one wrist: anchored and the body dangles from it", Vector3.Distance(one.Now(BodyJoint.WristL), pinOne[0].Item2) < 0.002f
            && one.Now(BodyJoint.Pelvis).Y < one.Now(BodyJoint.WristL).Y - 0.6f,
            $"pelvis y={one.Now(BodyJoint.Pelvis).Y:F2}");
        T.Check("one wrist: bones intact and finite", one.MaxStepError < 0.015f && float.IsFinite(one.Now(BodyJoint.Head).Y), $"worst={one.MaxStepError * 100:F2}%");

        var mixed = New();
        var pinMixed = new[] { (BodyJoint.WristL, new Vector3(0.2f, 2.2f, 0f)), (BodyJoint.AnkleR, new Vector3(-0.2f, 2.0f, 0.1f)) };
        mixed.Run(10f, Lift(mixed, pinMixed, 0.6f, 3f), Limp);
        T.Check("wrist + opposite ankle: both held on anchors",
            Vector3.Distance(mixed.Now(BodyJoint.WristL), pinMixed[0].Item2) < 0.002f && Vector3.Distance(mixed.Now(BodyJoint.AnkleR), pinMixed[1].Item2) < 0.002f);
        T.Check("wrist + opposite ankle: the other limbs hang loose (free ankle lower than held ankle)",
            mixed.Now(BodyJoint.AnkleL).Y < mixed.Now(BodyJoint.AnkleR).Y + 0.05f,
            $"free ankle y={mixed.Now(BodyJoint.AnkleL).Y:F2}, held ankle y={mixed.Now(BodyJoint.AnkleR).Y:F2}");
        T.Check("wrist + ankle: bones intact", mixed.MaxStepError < 0.02f, $"worst={mixed.MaxStepError * 100:F2}%");

        var oneAnkle = New();
        var pinAnkle = new[] { (BodyJoint.AnkleL, new Vector3(0.1f, 2.6f, 0f)) };
        oneAnkle.Run(10f, Lift(oneAnkle, pinAnkle, 0.6f, 3.5f), Limp);
        T.Check("one ankle: dangles upside down with the head below the pelvis", oneAnkle.Now(BodyJoint.Head).Y < oneAnkle.Now(BodyJoint.Pelvis).Y
            && Vector3.Distance(oneAnkle.Now(BodyJoint.AnkleL), pinAnkle[0].Item2) < 0.002f,
            $"head y={oneAnkle.Now(BodyJoint.Head).Y:F2} pelvis y={oneAnkle.Now(BodyJoint.Pelvis).Y:F2}");
    }

    static void FourPoint()
    {
        var sim = New();
        float h = 2.0f;
        var pins = new[]
        {
            (BodyJoint.WristL, new Vector3(0.9f, h + 0.3f, 0.0f)), (BodyJoint.WristR, new Vector3(-0.9f, h + 0.3f, 0.0f)),
            (BodyJoint.AnkleL, new Vector3(0.6f, h - 0.5f, 0.1f)), (BodyJoint.AnkleR, new Vector3(-0.6f, h - 0.5f, 0.1f)),
        };
        sim.Run(10f, Lift(sim, pins, 0.6f, 3f), Limp);
        float err = 0f;
        foreach (var (j, t) in pins) err = MathF.Max(err, Vector3.Distance(sim.Now(j), t));
        T.Check("four-point spread: every limb reaches its anchor within 1 cm", err < 0.01f, $"worst={err * 100:F2} cm");
        T.Check("four-point spread: floor clear", sim.Now(BodyJoint.Pelvis).Y > 0.5f, $"pelvis y={sim.Now(BodyJoint.Pelvis).Y:F2}");
        T.Check("four-point spread: bones intact", sim.MaxStepError < 0.02f, $"worst={sim.MaxStepError * 100:F2}%");
        T.Check("four-point spread: stays finite and settles", sim.FrameDelta() < 0.003f, $"delta={sim.FrameDelta() * 1000:F2} mm");
    }

    static void ReleaseDrop()
    {
        var sim = New();
        var pins = new[] { (BodyJoint.WristL, new Vector3(0.22f, 2.5f, 0f)), (BodyJoint.WristR, new Vector3(-0.22f, 2.5f, 0f)) };
        sim.Run(6f, Lift(sim, pins, 0.6f, 3f), Limp);
        float before = sim.Now(BodyJoint.Pelvis).Y;
        sim.Run(4f, (_, _) => Array.Empty<SuspensionHold>(), _ => 1f);
        float minY = float.MaxValue;
        for (int i = 0; i < TentacleJoints.Count; i++) minY = MathF.Min(minY, sim.Now((BodyJoint)i).Y);
        T.Check("releasing the holds drops the body to the floor and it stays finite", sim.Now(BodyJoint.Pelvis).Y < before - 0.5f && minY >= -0.001f,
            $"pelvis {before:F2}→{sim.Now(BodyJoint.Pelvis).Y:F2}, min joint y={minY:F3}");
        T.Check("after the drop it has come to rest", sim.FrameDelta() < 0.003f, $"delta={sim.FrameDelta() * 1000:F2} mm");
    }

    static void Pulled()
    {
        var sim = New();
        // One wrist is tugged 0.6 outward and 0.2 up; the feet are planted and nothing else holds.
        Vector3 target = sim.Base(BodyJoint.WristL) + new Vector3(0.6f, 0.2f, 0f);
        var pins = new[] { (BodyJoint.WristL, target) };
        sim.Run(5f, Lift(sim, pins, 0.2f, 1.5f), t => 0.35f * Smooth(t / 0.8f));
        var s = sim.Solver;
        float footSlide = MathF.Max(Vector3.Distance(sim.Now(BodyJoint.AnkleL), sim.Base(BodyJoint.AnkleL)), Vector3.Distance(sim.Now(BodyJoint.AnkleR), sim.Base(BodyJoint.AnkleR)));
        float lean = Vector3.Distance(sim.Now(BodyJoint.Chest), sim.Base(BodyJoint.Chest));
        T.Check("partial pull: the held wrist follows the tug", Vector3.Distance(sim.Now(BodyJoint.WristL), target) < 0.002f);
        T.Check("partial pull: planted feet do not skate", footSlide < 0.15f, $"max ankle slide={footSlide * 100:F1} cm");
        T.Check("partial pull: the torso is dragged toward the pull but stays upright", lean > 0.01f && AngleFromUp(sim.Now(BodyJoint.Neck) - sim.Now(BodyJoint.Pelvis)) < 40f,
            $"chest moved {lean * 100:F1} cm, tilt={AngleFromUp(sim.Now(BodyJoint.Neck) - sim.Now(BodyJoint.Pelvis)):F1}°");
        T.Check("partial pull: bones intact", sim.MaxStepError < 0.015f, $"worst={sim.MaxStepError * 100:F2}%");
    }

    static void Scaled()
    {
        var sim = New(scale: 0.6f);
        float y = 2.5f * 0.6f;
        var pins = new[] { (BodyJoint.WristL, new Vector3(0.13f, y, 0)), (BodyJoint.WristR, new Vector3(-0.13f, y, 0)) };
        sim.Run(9f, Lift(sim, pins, 0.6f, 3f), Limp);
        T.Check("a small character (0.6x) hangs without clipping or blow-up", sim.MaxStepError < 0.015f
            && sim.Now(BodyJoint.Pelvis).Y < sim.Now(BodyJoint.Chest).Y && float.IsFinite(sim.Now(BodyJoint.Head).Y),
            $"pelvis y={sim.Now(BodyJoint.Pelvis).Y:F2} worst bone err={sim.MaxStepError * 100:F2}%");
    }
}
