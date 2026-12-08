using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class WrapSolverTests
{
    public static void Run()
    {
        T.Section("J. Procedural limb wrap geometry");
        var guide = new Vector3[24];
        Vector3 root = new(-1.8f, 0.15f, 0.2f);
        Vector3 foot = new(0.08f, 0.18f, 0.04f);
        Vector3 calf = new(0.08f, 0.62f, 0.04f);
        bool built = TentacleGrabWrapSolver.TryBuild(root, foot, calf, 0.045f, 0.050f,
            guide, out float orbitRadius, out int wrapStartIndex);

        T.Check("wrap solver builds a finite guide for a foot-to-calf shin pair", built
            && AllFinite(guide), $"wrapStart={wrapStartIndex}, orbit={orbitRadius:F3}");
        T.Check("orbit radius includes both body surface and tube radius", built
            && MathF.Abs(orbitRadius - (0.045f + 0.050f * 0.98f)) < 1e-4f,
            $"orbit={orbitRadius:F3}");
        T.Check("approach begins exactly at the fixed world root", built
            && Vector3.Distance(guide[0], root) < 1e-5f);

        if (built)
        {
            Vector3 axis = Vector3.Normalize(calf - foot);
            Vector3 startCenter = foot + axis * (Vector3.Distance(foot, calf) * 0.13f);
            Vector3 startRadial = guide[wrapStartIndex] - startCenter;
            float radialDistance = startRadial.Length();
            T.Check("first wrap point is outside the sampled limb centerline", radialDistance > 0.085f,
                $"radial distance={radialDistance:F3}");

            Vector3 endCenter = foot + axis * (Vector3.Distance(foot, calf) * 0.87f);
            Vector3 endRadial = guide[^1] - endCenter;
            float angularChange = Vector3.Dot(Vector3.Normalize(startRadial), Vector3.Normalize(endRadial));
            T.Check("coil advances around the limb instead of making a one-sided hook", angularChange < 0.95f,
                $"start/end radial dot={angularChange:F3}");

            float maxStep = 0f;
            for (int i = 1; i < guide.Length; i++)
                maxStep = MathF.Max(maxStep, Vector3.Distance(guide[i - 1], guide[i]));
            T.Check("wrap guide has no single catastrophic point jump", maxStep < 0.5f,
                $"max adjacent step={maxStep:F3}");
        }

        // The strand supports different link lengths so a long approach cannot stretch a short coil open.
        var strand = new VerletStrand3(guide.Length);
        strand.SetRestLengths(guide);
        T.Check("Verlet strand accepts per-link guide spacing", strand.UseCustomRestLengths);
        float expectedFirst = Vector3.Distance(guide[0], guide[1]);
        float expectedCoil = Vector3.Distance(guide[wrapStartIndex + 1], guide[wrapStartIndex + 2]);
        T.Check("per-link constraints preserve the longer approach and shorter coil spacing",
            MathF.Abs(strand.GetLinkRestLength(0) - expectedFirst) < 1e-5f
            && MathF.Abs(strand.GetLinkRestLength(wrapStartIndex + 1) - expectedCoil) < 1e-5f
            && expectedFirst > expectedCoil,
            $"approach={expectedFirst:F3}, coil={expectedCoil:F3}");
        strand.ClearCustomRestLengths();
        T.Check("standard free-strand rigs can return to uniform constraints", !strand.UseCustomRestLengths);

        var verticalArmGuide = new Vector3[24];
        bool verticalBuilt = TentacleGrabWrapSolver.TryBuild(
            new Vector3(1.5f, 0.1f, -0.2f),
            new Vector3(0.0f, 1.0f, 0.0f),
            new Vector3(0.0f, 1.33f, 0.0f),
            0.04f, 0.05f, verticalArmGuide, out _, out _);
        T.Check("root-facing frame also builds for a near-vertical forearm", verticalBuilt
            && AllFinite(verticalArmGuide));
    }

    private static bool AllFinite(Vector3[] values)
    {
        foreach (Vector3 value in values)
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
                return false;
        return true;
    }
}
