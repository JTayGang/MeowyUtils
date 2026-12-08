using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class LimbIkMathTests
{
    public static void Run()
    {
        T.Section("M. Bounded limb IK geometry and bend-plane stability");

        bool folded = TentacleLimbIkMath.TrySolve(
            Vector3.Zero,
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 1f, 1f),
            new Vector3(0.02f, 0.03f, 0.02f),
            Vector3.UnitY,
            78f,
            168f,
            out TentacleLimbIkMath.Solution foldedSolution);
        T.Check("near-root target clamps to the minimum safe elbow/knee angle",
            folded && foldedSolution.JointAngleRadians * (180f / MathF.PI) >= 77.99f
            && foldedSolution.JointAngleRadians * (180f / MathF.PI) <= 78.05f,
            $"angle={foldedSolution.JointAngleRadians * (180f / MathF.PI):F2}°");

        bool extended = TentacleLimbIkMath.TrySolve(
            Vector3.Zero,
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 1f, 1f),
            new Vector3(0f, 0f, 6f),
            Vector3.UnitY,
            78f,
            168f,
            out TentacleLimbIkMath.Solution extendedSolution);
        T.Check("far target clamps before the elbow/knee hyperextends",
            extended && extendedSolution.JointAngleRadians * (180f / MathF.PI) <= 168.05f
            && extendedSolution.SolvedDistance <= extendedSolution.MaximumReach + 1e-5f,
            $"angle={extendedSolution.JointAngleRadians * (180f / MathF.PI):F2}°, reach={extendedSolution.SolvedDistance:F3}");

        bool stablePole = TentacleLimbIkMath.TrySolve(
            Vector3.Zero,
            new Vector3(0f, -1f, 0f),
            new Vector3(0f, -1f, 1f),
            new Vector3(1f, 0f, 0f),
            Vector3.UnitY,
            78f,
            168f,
            out TentacleLimbIkMath.Solution poleSolution);
        T.Check("bend pole keeps its previous side when the animated pole reverses",
            stablePole && Vector3.Dot(poleSolution.Pole, Vector3.UnitY) > 0.99f,
            $"pole={poleSolution.Pole}");

        bool easedPole = TentacleLimbIkMath.TrySolve(
            Vector3.Zero,
            new Vector3(1f, 0f, 0f),
            new Vector3(1f, 0f, 1f),
            new Vector3(0f, 0f, 6f),
            Vector3.UnitY,
            78f,
            168f,
            out TentacleLimbIkMath.Solution easedPoleSolution);
        T.Check("bend pole eases toward new animation bend instead of snapping",
            easedPole && easedPoleSolution.Pole.X > 0f && easedPoleSolution.Pole.Y > 0f,
            $"pole={easedPoleSolution.Pole}");

        bool kneeBounded = TentacleLimbIkMath.TrySolve(
            Vector3.Zero,
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 1f, 1f),
            new Vector3(0.01f, 0.01f, 0.01f),
            Vector3.UnitY,
            100f,
            172f,
            out TentacleLimbIkMath.Solution kneeSolution);
        T.Check("near-hip shin target respects the more conservative knee flexion limit",
            kneeBounded && kneeSolution.JointAngleRadians * (180f / MathF.PI) >= 99.99f
            && kneeSolution.JointAngleRadians * (180f / MathF.PI) <= 100.05f,
            $"angle={kneeSolution.JointAngleRadians * (180f / MathF.PI):F2}°");

        bool lengthsPreserved = folded && MathF.Abs(Vector3.Distance(Vector3.Zero, foldedSolution.DesiredJoint)
                - foldedSolution.UpperLength) < 1e-4f
            && MathF.Abs(Vector3.Distance(foldedSolution.DesiredJoint, foldedSolution.ReachedEndpoint)
                - foldedSolution.LowerLength) < 1e-4f;
        T.Check("bounded IK preserves both segment lengths exactly", lengthsPreserved);

        T.Check("signed hinge alignment returns a finite angle around its bone axis",
            TentacleLimbIkMath.TryGetSignedPlaneAngle(Vector3.UnitZ, Vector3.UnitY,
                Vector3.UnitX, out float roll) && float.IsFinite(roll)
                && MathF.Abs(MathF.Abs(roll) - MathF.PI / 2f) < 1e-4f,
            $"roll={roll:F4}");

        T.Check("degenerate segment chains are rejected without producing an IK solution",
            !TentacleLimbIkMath.TrySolve(Vector3.Zero, Vector3.Zero, Vector3.UnitY,
                Vector3.UnitX, Vector3.UnitZ, 78f, 168f, out _));
    }
}
