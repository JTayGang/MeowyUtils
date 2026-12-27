using System;
using System.Collections.Generic;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>The tentacle crew with real driver strands: four tentacles grab a standing player, lift them, and the far ones are swapped for closer ones.</summary>
static class CrewTests
{
    const float Dt = 1f / 60f;

    /// <summary>A scripted player: standing, then lifted into a spread-eagle (wrists up and out, ankles down and out). Limbs are 0 and 1 the wrists, 2 and 3 the ankles.</summary>
    sealed class Rig
    {
        public readonly TentacleCrew Crew = new();
        public readonly HandoffSettings Settings = new();
        public readonly Vector3[] Prox = new Vector3[4], Dist = new Vector3[4];
        public readonly bool[] Valid = { true, true, true, true };
        public Func<Vector3, Vector3?> Ground = p => new Vector3(p.X, 0f, p.Z);
        public float Now, Lift, RingRadius;
        public int UngrippedFrames;
        public readonly bool[] EverHeld = new bool[4];
        public readonly Dictionary<int, float> ReliefHoldStart = new(), PrimaryReleasedAt = new();
        public readonly List<string> Violations = new();
        public int MaxEnabled, MaxInProgress;
        /// <summary>The presence each relief had on the first frame it was seen running.</summary>
        public readonly List<float> FirstPresence = new();
        readonly bool[] _primaryWasHolding = new bool[8];
        readonly bool[] _wasEnabled = new bool[8];

        public Rig(float ringRadius = 2.4f)
        {
            RingRadius = ringRadius;
            for (int i = 0; i < 4; i++)
            {
                float a = 0.6f + i * (MathF.PI / 2f);
                var root = new Vector3(MathF.Sin(a), 0f, MathF.Cos(a)) * ringRadius;
                Crew.Drivers[i].Start(root, a + MathF.PI, i * 1.5f, 0f);
            }
            SetLimbs(0f);
        }

        public void SetLimbs(float lift)
        {
            Lift = lift;
            float e = lift * lift * (3f - 2f * lift);
            Vector3 wristStanding = new(0.28f, 0.95f, 0.05f), wristLifted = new(0.55f, 2.3f, 0f);
            Vector3 ankleStanding = new(0.12f, 0.08f, 0f), ankleLifted = new(0.5f, 0.75f, 0.05f);
            for (int i = 0; i < 4; i++)
            {
                float side = (i & 1) == 0 ? 1f : -1f;
                Vector3 a = i < 2 ? wristStanding : ankleStanding, b = i < 2 ? wristLifted : ankleLifted;
                Vector3 p = Vector3.Lerp(a, b, e);
                p.X *= side;
                Dist[i] = p;
                Prox[i] = p + new Vector3(0.05f * side, -0.27f, 0f);
            }
        }

        public void Run(float seconds, bool lifted)
        {
            int frames = (int)(seconds * 60f);
            for (int f = 0; f < frames; f++)
            {
                Now += Dt;
                Crew.Step(Settings, Dt, Now, Lift, lifted, Vector3.Zero, Prox, Dist, Valid, 2.8f, 5.0f, 0.05f, Ground);
                Observe();
            }
        }

        public void Lifting(float seconds)
        {
            int frames = (int)(seconds * 60f);
            for (int f = 0; f < frames; f++)
            {
                SetLimbs((f + 1f) / frames);
                Now += Dt;
                Crew.Step(Settings, Dt, Now, Lift, Lift > 0.05f, Vector3.Zero, Prox, Dist, Valid, 2.8f, 5.0f, 0.05f, Ground);
                Observe();
            }
        }

        public int Holders(int limb)
        {
            int n = 0;
            for (int i = 0; i < TentacleCrew.DriverCount; i++)
                if (Crew.Drivers[i].IsHolding && Crew.AssignedLimb[i] == limb) n++;
            return n;
        }

        public float RootDistance(int driver, int limb) => Horizontal(Crew.Drivers[driver].RootWorld - (Prox[limb] + Dist[limb]) * 0.5f);

        static float Horizontal(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);

        void Observe()
        {
            int enabled = 0;
            for (int i = 0; i < TentacleCrew.DriverCount; i++)
            {
                if (Crew.Drivers[i].IsEnabled) enabled++;
                if (i >= TentacleCrew.PrimaryCount && Crew.Drivers[i].IsEnabled && !_wasEnabled[i]) FirstPresence.Add(Crew.Drivers[i].Presence);
                _wasEnabled[i] = Crew.Drivers[i].IsEnabled;
                bool holding = Crew.Drivers[i].IsHolding;
                if (i >= TentacleCrew.PrimaryCount && holding && !ReliefHoldStart.ContainsKey(i)) ReliefHoldStart[i] = Now;
                if (i < TentacleCrew.PrimaryCount && _primaryWasHolding[i] && !holding && !PrimaryReleasedAt.ContainsKey(i)) PrimaryReleasedAt[i] = Now;
                _primaryWasHolding[i] = holding;
            }
            MaxEnabled = Math.Max(MaxEnabled, enabled);
            MaxInProgress = Math.Max(MaxInProgress, Crew.ReliefsInProgress);
            for (int limb = 0; limb < 4; limb++)
            {
                int holders = Holders(limb);
                if (holders > 0) EverHeld[limb] = true;
                else if (EverHeld[limb] && Valid[limb] && Violations.Count < 6)
                    Violations.Add($"limb {limb} had no holder at t={Now:F2}s");
            }
        }
    }

    /// <summary>Grabs and lifts, leaving the player suspended with every tentacle holding.</summary>
    static Rig Suspended(Action<Rig>? configure = null, float ring = 2.4f)
    {
        var rig = new Rig(ring);
        configure?.Invoke(rig);
        rig.Run(3f, lifted: false);
        rig.Lifting(3.2f);
        return rig;
    }

    public static void Run()
    {
        T.Section("T. Tentacle crew: far tentacles are swapped for closer ones after the lift");

        // Nearest-limb selection must be identical to the previous linear-distance rule, including
        // the greedy claim order that prevents two primary tentacles taking the same target.
        var nearest = new Rig();
        var expected = new int[TentacleCrew.PrimaryCount];
        var claimed = new bool[TentacleCrew.PrimaryCount];
        for (int driver = 0; driver < TentacleCrew.PrimaryCount; driver++)
        {
            float bestDistance = 2.8f;
            expected[driver] = -1;
            for (int limb = 0; limb < TentacleCrew.PrimaryCount; limb++)
            {
                if (claimed[limb]) continue;
                Vector3 midpoint = (nearest.Prox[limb] + nearest.Dist[limb]) * 0.5f;
                float distance = nearest.Crew.Drivers[driver].DistanceToAnchor(midpoint);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    expected[driver] = limb;
                }
            }
            if (expected[driver] >= 0) claimed[expected[driver]] = true;
        }
        nearest.Run(Dt, lifted: false);
        bool sameNearestClaims = true;
        for (int driver = 0; driver < TentacleCrew.PrimaryCount; driver++)
            sameNearestClaims &= nearest.Crew.AssignedLimb[driver] == expected[driver];
        T.Check("squared-distance selection keeps the same nearest-free-limb claims", sameNearestClaims,
            $"expected {string.Join(",", expected)}; actual {string.Join(",", nearest.Crew.AssignedLimb[..TentacleCrew.PrimaryCount])}");

        // The scripted player is grabbed by the four ring tentacles before anything is lifted.
        var grab = new Rig();
        grab.Run(3f, lifted: false);
        T.Check("four tentacles each grab a different limb before the lift", grab.Holders(0) == 1 && grab.Holders(1) == 1 && grab.Holders(2) == 1 && grab.Holders(3) == 1,
            $"holders per limb: {grab.Holders(0)},{grab.Holders(1)},{grab.Holders(2)},{grab.Holders(3)}");
        T.Check("no relief is raised before the player is lifted", grab.Crew.Swaps == 0 && grab.Crew.Attempts == 0 && grab.MaxEnabled == 4, $"swaps {grab.Crew.Swaps}, attempts {grab.Crew.Attempts}");

        // Lift, then let the swaps happen.
        var rig = Suspended();
        rig.Run(12f, lifted: true);
        T.Check("every stretched tentacle is relieved by a closer one", rig.Crew.Swaps == 4, $"swaps {rig.Crew.Swaps}, attempts {rig.Crew.Attempts}, gave up {rig.Crew.GaveUp}");
        T.Check("no limb is ever left without a holder", rig.Violations.Count == 0 && rig.EverHeld[0] && rig.EverHeld[1] && rig.EverHeld[2] && rig.EverHeld[3],
            rig.Violations.Count == 0 ? "all four limbs held on every frame after the first grip" : string.Join("; ", rig.Violations));
        T.Check("never more than the allowed number of swaps at once, nor more than eight strands", rig.MaxInProgress <= rig.Settings.MaxAtOnce && rig.MaxEnabled <= TentacleCrew.DriverCount,
            $"most at once {rig.MaxInProgress} (limit {rig.Settings.MaxAtOnce}), most strands {rig.MaxEnabled}");

        // After the swaps each limb is held from near its own position, by a relief, and the far tentacles are idle again.
        float worst = 0f; bool allRelief = true;
        for (int limb = 0; limb < 4; limb++)
        {
            int holder = -1;
            for (int i = 0; i < TentacleCrew.DriverCount; i++) if (rig.Crew.Drivers[i].IsHolding && rig.Crew.AssignedLimb[i] == limb) holder = i;
            if (holder < TentacleCrew.PrimaryCount) { allRelief = false; continue; }
            worst = MathF.Max(worst, rig.RootDistance(holder, limb));
        }
        T.Check("each limb is now held by a relief rooted close beneath it", allRelief && worst < rig.Settings.RootOffset + 0.25f, $"farthest relief root {worst:F2} yalms from its limb (was about 2 before)");
        int idleFar = 0; for (int i = 0; i < 4; i++) if (rig.Crew.Drivers[i].CanAcquire) idleFar++;
        T.Check("the far tentacles have let go and returned to idle", idleFar == 4, $"{idleFar}/4 idle");

        // Overlap: each far tentacle lets go only after its relief has held for the overlap time.
        bool overlapOk = true; string overlapDetail = "";
        foreach (var (relief, start) in rig.ReliefHoldStart)
        {
            int from = -1;   // the primary that released within a second after this relief had held long enough
            foreach (var (primary, at) in rig.PrimaryReleasedAt)
                if (at >= start && at - start < rig.Settings.Overlap + 0.25f) from = primary;
            if (from < 0) continue;
            float held = rig.PrimaryReleasedAt[from] - start;
            overlapDetail += $"{held:F2}s ";
            if (held < rig.Settings.Overlap - 0.03f) overlapOk = false;
        }
        T.Check("a far tentacle lets go only after its relief has held for the overlap", overlapOk && overlapDetail.Length > 0, $"relief had held {overlapDetail}before the far one released (overlap {rig.Settings.Overlap}s)");

        // Switched off, or when nobody is stretched.
        var off = Suspended(r => r.Settings.Enabled = false); off.Run(8f, true);
        T.Check("with hand-offs disabled nothing is raised", off.Crew.Swaps == 0 && off.Crew.Attempts == 0 && off.MaxEnabled == 4, $"swaps {off.Crew.Swaps}, strands {off.MaxEnabled}");
        var close = Suspended(ring: 1.1f); close.Run(8f, true);
        T.Check("tentacles already close beneath the player are left alone", close.Crew.Swaps == 0, $"swaps {close.Crew.Swaps}, attempts {close.Crew.Attempts}");

        // No ground to raise a tentacle from: it must not retry every frame.
        var noGround = Suspended(r => r.Ground = _ => null); noGround.Run(8f, true);
        T.Check("with no ground to stand on no relief is raised, and the attempts are rate limited", noGround.Crew.Swaps == 0 && noGround.MaxEnabled == 4 && noGround.Crew.Attempts <= 4 * 8,
            $"attempts {noGround.Crew.Attempts} in 8 s over 4 limbs");

        // The hold ends: reliefs sink away instead of idling as a fifth to eighth tentacle.
        var ending = Suspended(); ending.Run(12f, true);
        Array.Fill(ending.Valid, false);
        ending.Run(4f, true);
        int stillOn = 0; for (int k = 4; k < 8; k++) if (ending.Crew.Drivers[k].IsEnabled) stillOn++;
        T.Check("when the limbs are let go every relief retires and stops", stillOn == 0, $"{stillOn} relief strands still enabled after 4 s");

        // Relief tentacles grow out of the ground rather than appearing.
        float loudest = 0f;
        foreach (float p in rig.FirstPresence) loudest = MathF.Max(loudest, p);
        T.Check("every relief is first seen nearly invisible and grows in", rig.FirstPresence.Count >= 4 && loudest < 0.2f, $"{rig.FirstPresence.Count} reliefs raised, the most visible on its first frame was {loudest:F2}");

        // The driver additions on their own.
        var d = new GrabTentacleDriver();
        d.Start(new Vector3(1.5f, 0f, 0f), 0f, 0f, 0f, emerge: true);
        float p0 = d.Presence; float t = 0f;
        while (d.Presence < 1f && t < 3f) { d.Step(Dt, t, Vector3.Zero, false, default, default, 2.8f, 5f, 0.05f); t += Dt; }
        T.Check("a driver started to emerge begins invisible and is fully there within half a second", p0 == 0f && d.Presence >= 1f && t < 0.5f, $"started at {p0:F2}, full after {t:F2}s");
        d.Retire(); float fade = 0f;
        while (d.IsEnabled && fade < 3f) { d.Step(Dt, t + fade, Vector3.Zero, false, default, default, 2.8f, 5f, 0.05f); fade += Dt; }
        T.Check("a retiring driver fades out and stops by itself", !d.IsEnabled && fade > 0.3f && fade < 1f, $"stopped after {fade:F2}s");

        // Releasing a tentacle that holds a limb makes it let go and return to idle.
        var h = new GrabTentacleDriver();
        h.Start(new Vector3(0.9f, 0f, 0f), 0f, 0f, 0f);
        Vector3 wrist = new(0.3f, 0.9f, 0f); float now = 0f;
        for (int f = 0; f < 120; f++, now += Dt) h.Step(Dt, now, Vector3.Zero, true, wrist + new Vector3(0f, -0.27f, 0f), wrist, 2.8f, 5f, 0.05f);
        bool grasped = h.IsHolding;
        h.Release();
        bool letGo = !h.IsHolding && !h.IsEngaged;
        for (int f = 0; f < 240; f++, now += Dt) h.Step(Dt, now, Vector3.Zero, false, default, default, 2.8f, 5f, 0.05f);
        T.Check("Release makes a holding tentacle let go and settle back to idle", grasped && letGo && h.CanAcquire, $"held {grasped}, let go {letGo}, idle after {h.CanAcquire}");
    }
}
