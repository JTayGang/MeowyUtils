using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>The real Verlet strand + guide + skin wrap, driven by a limb that is lifted and turned upside down.</summary>
static class DriverTests
{
    sealed class Result
    {
        public bool Held;
        public float WorstBandDistance, MinBandDistance = float.MaxValue;
        public float MaxPhaseStepDeg;
        public float MaxNodeStep;
        public float MaxStrandLength;
    }

    static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }

    static Result Simulate(bool skin, bool invert, bool sweepThroughRoot = false)
    {
        var driver = new GrabTentacleDriver();
        driver.Start(new Vector3(2.0f, 0f, 0.4f), 0.5f, 0.3f, 0f);
        var forearm = LimbSkinProfile.Forearm();
        var settings = SkinWrapSettings.Default(0.03f);
        var result = new Result();

        Vector3 mid0 = new(0.45f, 0.95f, 0.1f);
        Vector3 axis0 = Vector3.Normalize(new Vector3(0.1f, -1f, 0.2f));
        const float half = 0.135f;
        Vector3[]? prevCoil = null;
        float? prevPhase = null;
        float now = 0f;
        const float dt = 1f / 60f;
        int holdFrames = 0;

        for (int frame = 0; frame < 60 * 9; frame++)
        {
            now += dt;
            // Motion starts once the grip is established: rise 1.6 yalms and (optionally) turn the limb end over end.
            float p = Smooth((now - 2.0f) / 4.0f);
            Quaternion turn = invert ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * p) : Quaternion.Identity;
            if (sweepThroughRoot)
            {
                // Swing the limb's axis in the plane that contains the direction to the root, through it and out the other side.
                Vector3 toRoot = Vector3.Normalize(new Vector3(2.0f, 0f, 0.4f) - mid0);
                Vector3 hinge = Vector3.Normalize(Vector3.Cross(axis0, toRoot));
                float full = MathF.Acos(Math.Clamp(Vector3.Dot(axis0, toRoot), -1f, 1f)) * 2.0f;
                turn = Quaternion.CreateFromAxisAngle(hinge, full * p);
            }
            Quaternion roll = Quaternion.CreateFromAxisAngle(axis0, 1.4f * p);
            Quaternion q = turn * roll;
            Vector3 mid = sweepThroughRoot ? mid0 : mid0 + Vector3.UnitY * (1.6f * p) + new Vector3(-0.25f * p, 0f, 0f);
            Vector3 axis = Vector3.Transform(axis0, q);
            Vector3 start = mid - axis * half, end = mid + axis * half;
            Vector3 front = Vector3.Transform(Vector3.UnitZ, q);

            if (skin) driver.SetSkin(front, forearm, settings);
            else driver.SetSkin(default, null, default);
            driver.Step(dt, now, Vector3.Zero, true, start, end, 2.8f, 6f, 0.04f, 0.065f);

            if (!driver.IsHolding) continue;
            holdFrames++;
            if (holdFrames < 40) continue; // let the grip close first

            ReadOnlySpan<Vector3> line = driver.Centerline;
            int first = Math.Min(driver.WrapStartIndex + 1, line.Length - 1);
            var coil = new Vector3[line.Length - first];
            for (int i = first; i < line.Length; i++) coil[i - first] = line[i];

            // Hugging: every coil node stays in a thin band around the limb segment (outside the bone, close to the skin).
            foreach (Vector3 node in coil)
            {
                float d = DistanceToSegment(node, start, end);
                result.WorstBandDistance = MathF.Max(result.WorstBandDistance, d);
                result.MinBandDistance = MathF.Min(result.MinBandDistance, d);
            }

            // Slip: how fast does the coil's first node slide around the limb, measured in the limb's own frame?
            Vector3 f = Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis));
            Vector3 w = Vector3.Cross(axis, f);
            Vector3 rel = coil[0] - start;
            Vector3 radial = rel - axis * Vector3.Dot(rel, axis);
            float phase = MathF.Atan2(Vector3.Dot(radial, w), Vector3.Dot(radial, f));
            if (prevPhase != null)
                result.MaxPhaseStepDeg = MathF.Max(result.MaxPhaseStepDeg, MathF.Abs(TentacleSkinWrap.WrapAngle(phase - prevPhase.Value)) * 180f / MathF.PI);
            prevPhase = phase;

            if (prevCoil != null && prevCoil.Length == coil.Length)
                for (int i = 0; i < coil.Length; i++) result.MaxNodeStep = MathF.Max(result.MaxNodeStep, Vector3.Distance(coil[i], prevCoil[i]));
            prevCoil = coil;
        }
        result.Held = holdFrames > 120;
        return result;
    }

    static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }

    public static void Run()
    {
        T.Section("S. Grab driver: the real strand hugging a limb that is lifted and turned over");

        Result skin = Simulate(true, invert: true);
        Result legacy = Simulate(false, invert: true);
        T.Check("the tentacle reaches the limb and keeps holding it through a lift + inversion", skin.Held && legacy.Held);
        T.Check("skin wrap: the coil stays on the skin the whole time (within 12 cm of the bone, never inside it)", skin.WorstBandDistance < 0.12f && skin.MinBandDistance > 0.02f,
            $"band {skin.MinBandDistance * 100:F1}–{skin.WorstBandDistance * 100:F1} cm");
        T.Info("coil slip around the limb", $"skin wrap {skin.MaxPhaseStepDeg:F1}°/frame vs legacy {legacy.MaxPhaseStepDeg:F1}°/frame");
        T.Check("skin wrap: the coil rides with the limb (slides <4° per frame around it)", skin.MaxPhaseStepDeg < 4f, $"{skin.MaxPhaseStepDeg:F1}°/frame");
        T.Info("coil node motion per frame", $"skin wrap {skin.MaxNodeStep * 100:F1} cm vs legacy {legacy.MaxNodeStep * 100:F1} cm");
        T.Check("skin wrap: no coil node jumps more than 8 cm in a frame while the limb is carried up and over", skin.MaxNodeStep < 0.08f, $"{skin.MaxNodeStep * 100:F1} cm");

        Result sweepSkin = Simulate(true, invert: false, sweepThroughRoot: true);
        Result sweepLegacy = Simulate(false, invert: false, sweepThroughRoot: true);
        T.Info("axis swung through the line to the root", $"coil node step: skin {sweepSkin.MaxNodeStep * 100:F1} cm vs legacy {sweepLegacy.MaxNodeStep * 100:F1} cm; slip: skin {sweepSkin.MaxPhaseStepDeg:F1}°/frame vs legacy {sweepLegacy.MaxPhaseStepDeg:F1}°/frame");
        T.Check("swinging the limb through the root direction: the skin coil stays steady", sweepSkin.Held && sweepSkin.MaxNodeStep < 0.08f && sweepSkin.MaxPhaseStepDeg < 4f,
            $"node step {sweepSkin.MaxNodeStep * 100:F1} cm, slip {sweepSkin.MaxPhaseStepDeg:F1}°/frame");
        T.Check("and it is at least as steady as the legacy wrap", sweepSkin.MaxNodeStep <= sweepLegacy.MaxNodeStep + 1e-4f && sweepSkin.MaxPhaseStepDeg <= sweepLegacy.MaxPhaseStepDeg + 0.05f,
            $"skin {sweepSkin.MaxNodeStep * 100:F1} cm/{sweepSkin.MaxPhaseStepDeg:F1}° vs legacy {sweepLegacy.MaxNodeStep * 100:F1} cm/{sweepLegacy.MaxPhaseStepDeg:F1}°");

        Result upright = Simulate(true, invert: false);
        T.Check("skin wrap, lift without inversion: hugging and steady", upright.Held && upright.WorstBandDistance < 0.12f && upright.MaxPhaseStepDeg < 4f,
            $"band ≤{upright.WorstBandDistance * 100:F1} cm, slip {upright.MaxPhaseStepDeg:F1}°/frame");
    }
}
