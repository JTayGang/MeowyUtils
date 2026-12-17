using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>One short-lived, anchor-bound liquid filament. Fixed-size arrays keep the update allocation-free.</summary>
internal sealed class LiquidStrand
{
    public const int NodeCount = 12;
    public readonly Vector3[] Current = new Vector3[NodeCount];
    public readonly Vector3[] Previous = new Vector3[NodeCount];
    public bool Alive;
    public int AnchorId;
    public int Material;
    public float Age, Life, Radius, MaxLength;
    public Vector3 LastAnchor, InitialVelocity, TipVelocity;
}

/// <summary>
/// Small Verlet + position-based distance-constraint solver for cohesive liquid threads.
/// It is intentionally material-agnostic: Water remains free droplets, while Drool and Slime
/// share this bounded filament simulation with different material parameters.
/// No per-frame allocations and no game-owned state are accessed here.
/// </summary>
internal static class LiquidStrandSolver
{
    public static void Initialize(LiquidStrand strand, int anchorId, int material, Vector3 anchor,
        Vector3 initialVelocity, float radius, float maxLength, float life)
    {
        strand.Alive = true;
        strand.AnchorId = anchorId;
        strand.Material = material;
        strand.Age = 0f;
        strand.Life = Math.Clamp(life, 0.2f, 3f);
        strand.Radius = Math.Clamp(radius, 0.0015f, 0.04f);
        strand.MaxLength = Math.Clamp(maxLength, 0.05f, 2f);
        strand.LastAnchor = anchor;
        strand.InitialVelocity = initialVelocity;
        strand.TipVelocity = initialVelocity;

        for (int i = 0; i < LiquidStrand.NodeCount; i++)
        {
            float along = i / (float)(LiquidStrand.NodeCount - 1);
            Vector3 point = anchor + new Vector3(0f, -0.004f * along, 0f);
            strand.Current[i] = point;
            strand.Previous[i] = point - initialVelocity * (0.016f * along);
        }
    }

    public static void Step(LiquidStrand strand, float deltaSeconds, Vector3 anchor, float gravity, float damping)
    {
        if (!strand.Alive) return;
        float dt = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 30f);
        strand.Age += dt;
        strand.LastAnchor = anchor;
        strand.Current[0] = anchor;
        strand.Previous[0] = anchor;

        float velocityRetention = MathF.Exp(-Math.Clamp(damping, 0.1f, 20f) * dt);
        Vector3 acceleration = new(0f, -Math.Clamp(gravity, 0.1f, 20f), 0f);
        float dt2 = dt * dt;
        for (int i = 1; i < LiquidStrand.NodeCount; i++)
        {
            Vector3 current = strand.Current[i];
            Vector3 velocity = (current - strand.Previous[i]) * velocityRetention;
            strand.Previous[i] = current;
            strand.Current[i] = current + velocity + acceleration * dt2;
        }

        float phase = Math.Clamp(strand.Age / Math.Max(0.01f, strand.Life), 0f, 1f);
        float grow = phase * phase * (3f - 2f * phase);
        float targetSegmentLength = MathF.Max(0.002f, strand.MaxLength * grow / (LiquidStrand.NodeCount - 1));

        // Six short PBD passes preserve a smooth, cohesive filament without allowing it to stretch like a chain of beads.
        // Every positional correction is also applied to Previous so the constraint solve does not inject false velocity.
        for (int pass = 0; pass < 6; pass++)
        {
            strand.Current[0] = anchor;
            for (int i = 0; i < LiquidStrand.NodeCount - 1; i++)
            {
                Vector3 delta = strand.Current[i + 1] - strand.Current[i];
                float distance = delta.Length();
                Vector3 direction = distance > 1e-5f ? delta / distance : -Vector3.UnitY;
                float error = distance - targetSegmentLength;
                Vector3 correction = direction * error;
                if (i == 0)
                {
                    strand.Current[i + 1] -= correction;
                    strand.Previous[i + 1] -= correction;
                }
                else
                {
                    Vector3 halfCorrection = correction * 0.5f;
                    strand.Current[i] += halfCorrection;
                    strand.Previous[i] += halfCorrection;
                    strand.Current[i + 1] -= halfCorrection;
                    strand.Previous[i + 1] -= halfCorrection;
                }
            }
        }

        strand.Current[0] = anchor;
        strand.Previous[0] = anchor;
        int tip = LiquidStrand.NodeCount - 1;
        strand.TipVelocity = (strand.Current[tip] - strand.Previous[tip]) / dt;
        if (!float.IsFinite(strand.TipVelocity.X) || !float.IsFinite(strand.TipVelocity.Y) || !float.IsFinite(strand.TipVelocity.Z))
            strand.TipVelocity = strand.InitialVelocity + acceleration * dt;
    }
}
