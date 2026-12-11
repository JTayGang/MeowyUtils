using System;
using System.Numerics;

namespace FPSBooster;

/// <summary>Reduced humanoid the suspension solver works on (positions only; twist is recovered by the retargeter).</summary>
public enum BodyJoint
{
    Pelvis, Spine1, Spine2, Chest, Neck, Head,
    ShoulderL, ShoulderR, ElbowL, ElbowR, WristL, WristR,
    HipL, HipR, KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR,
    Count,
}

/// <summary>
/// Which j_asi_* bones are hip/knee/ankle/toe. Auto tries each in order and keeps the first whose measured segment lengths
/// look like a leg. The knee being j_asi_b is well supported (SlappyGrabby Interaction.cs, TouchPresets.cs); where the ankle is
/// (c or d) is not settled, hence three candidates.
/// </summary>
public enum LegConvention
{
    Auto,
    /// <summary>a=hip, b=knee, c=ankle, d=ball of foot.</summary>
    KneeIsB,
    /// <summary>a=hip, b=knee, (c = mid-calf helper, skipped), d=ankle, e=toe. Fits SlappyGrabby's FightPose grouping {b,c} {d,e} and the live "c is calf, d is foot" report.</summary>
    KneeIsBAnkleIsD,
    /// <summary>a=hip, c=knee, d=ankle, e=toe (the chain FPSBooster used before 0.3.0.138; bends the leg at mid-shin if c is a calf helper).</summary>
    KneeIsC,
}

public static class TentacleJoints
{
    public const int Count = (int)BodyJoint.Count;

    public static bool IsLeft(BodyJoint j) => j is BodyJoint.ShoulderL or BodyJoint.ElbowL or BodyJoint.WristL
        or BodyJoint.HipL or BodyJoint.KneeL or BodyJoint.AnkleL or BodyJoint.ToeL;

    public static BodyJoint Mirror(BodyJoint j) => j switch
    {
        BodyJoint.ShoulderL => BodyJoint.ShoulderR, BodyJoint.ShoulderR => BodyJoint.ShoulderL,
        BodyJoint.ElbowL => BodyJoint.ElbowR, BodyJoint.ElbowR => BodyJoint.ElbowL,
        BodyJoint.WristL => BodyJoint.WristR, BodyJoint.WristR => BodyJoint.WristL,
        BodyJoint.HipL => BodyJoint.HipR, BodyJoint.HipR => BodyJoint.HipL,
        BodyJoint.KneeL => BodyJoint.KneeR, BodyJoint.KneeR => BodyJoint.KneeL,
        BodyJoint.AnkleL => BodyJoint.AnkleR, BodyJoint.AnkleR => BodyJoint.AnkleL,
        BodyJoint.ToeL => BodyJoint.ToeR, BodyJoint.ToeR => BodyJoint.ToeL,
        _ => j,
    };

    /// <summary>Joint that a tentacle holds for a forearm/shin target (the wrist or the ankle).</summary>
    public static BodyJoint HeldJoint(bool isForearm, bool isLeft)
        => isForearm ? (isLeft ? BodyJoint.WristL : BodyJoint.WristR) : (isLeft ? BodyJoint.AnkleL : BodyJoint.AnkleR);

    /// <summary>Proximal joint of the held segment (elbow for a forearm, knee for a shin).</summary>
    public static BodyJoint SegmentStart(bool isForearm, bool isLeft)
        => isForearm ? (isLeft ? BodyJoint.ElbowL : BodyJoint.ElbowR) : (isLeft ? BodyJoint.KneeL : BodyJoint.KneeR);
}

/// <summary>Resolved bone indices for every <see cref="BodyJoint"/> plus optional helper bones.</summary>
public sealed class BodyRig
{
    public readonly int[] Bone = new int[TentacleJoints.Count];
    public int ClavicleL = -1, ClavicleR = -1;
    /// <summary>Whole-body root (n_hara when it is an ancestor of the pelvis, else the pelvis bone).</summary>
    public int Root = -1;
    public LegConvention Convention;
    public string Report = string.Empty;

    public int this[BodyJoint j] => Bone[(int)j];
}

public static class TentacleBodyRigResolver
{
    private static string[] Concat2(this string[] a, string[] b)
    {
        var all = new string[a.Length + b.Length];
        a.CopyTo(all, 0);
        b.CopyTo(all, a.Length);
        return all;
    }

    private const float MinSegment = 0.02f;

    /// <summary>Reads each joint's bone name for a leg convention.</summary>
    public static string LegBoneName(LegConvention convention, BodyJoint joint)
    {
        string side = TentacleJoints.IsLeft(joint) ? "_l" : "_r";
        // (knee, ankle, toe) letters per convention; the hip is always a.
        (char knee, char ankle, char toe) = convention switch
        {
            LegConvention.KneeIsC => ('c', 'd', 'e'),
            LegConvention.KneeIsBAnkleIsD => ('b', 'd', 'e'),
            _ => ('b', 'c', 'd'),
        };
        return joint switch
        {
            BodyJoint.HipL or BodyJoint.HipR => "j_asi_a" + side,
            BodyJoint.KneeL or BodyJoint.KneeR => "j_asi_" + knee + side,
            BodyJoint.AnkleL or BodyJoint.AnkleR => "j_asi_" + ankle + side,
            BodyJoint.ToeL or BodyJoint.ToeR => "j_asi_" + toe + side,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Plausible human leg: the shin is about as long as the thigh (0.69x to 1.67x of it) and the foot, when there is one
    /// (<paramref name="foot"/> &lt; 0 means no toe bone), is clearly shorter than both. A half-shin segment fails the ratio;
    /// hip-to-ankle as a "thigh" fails it badly.
    /// </summary>
    public static bool IsPlausibleLeg(float thigh, float shin, float foot, out string why)
    {
        why = foot >= 0f ? $"thigh={thigh:F3} shin={shin:F3} foot={foot:F3}" : $"thigh={thigh:F3} shin={shin:F3} foot=none";
        if (!(thigh > 0.12f && shin > 0.12f)) return false;
        float ratio = thigh / shin;
        if (ratio < 0.6f || ratio > 1.45f) return false;
        return foot < 0f || (foot > 0.02f && foot < MathF.Min(thigh, shin) * 0.8f);
    }

    /// <summary>Upper arm and forearm should be of the same order of length.</summary>
    public static bool IsPlausibleArm(float upper, float lower, out string why)
    {
        why = $"upper={upper:F3} lower={lower:F3}";
        if (!(upper > 0.08f && lower > 0.08f)) return false;
        float ratio = upper / lower;
        return ratio >= 0.5f && ratio <= 2.2f;
    }

    public static bool TryResolve(TentacleModelPose pose, Func<string, int> find, LegConvention requested,
        out BodyRig rig, out string failure)
        => TryResolve(pose, find, null, requested, out rig, out failure);

    /// <summary>
    /// Maps the humanoid rig onto a skeleton without assuming how it is parented: the whole-body root is the lowest common
    /// ancestor of every rig bone (so a spine that forks from the pelvis is fine), the leg layout is chosen by geometry and
    /// topology, and toes/clavicles are optional. A failure lists the real parent of every rig bone so one pasted report is
    /// enough to diagnose it.
    /// </summary>
    public static bool TryResolve(TentacleModelPose pose, Func<string, int> find, Func<int, string>? nameOf, LegConvention requested,
        out BodyRig rig, out string failure)
    {
        rig = new BodyRig();
        failure = string.Empty;
        var r = rig;
        string Name(int bone) => bone < 0 ? "none" : nameOf?.Invoke(bone) ?? ("#" + bone);

        string[] core =
        {
            "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao",
            "j_ude_a_l", "j_ude_a_r", "j_ude_b_l", "j_ude_b_r", "j_te_l", "j_te_r",
        };
        string missing = string.Empty;
        for (int i = 0; i < core.Length; i++)
        {
            r.Bone[i] = find(core[i]);
            if (r.Bone[i] < 0 || r.Bone[i] >= pose.Count) missing += (missing.Length > 0 ? ", " : "") + core[i];
        }
        if (missing.Length > 0) { failure = "missing bones: " + missing; return false; }

        string Dump()
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (string n in core.Concat2(new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_c_l", "j_asi_d_l", "j_asi_e_l", "j_sako_l", "n_hara" }))
            {
                int b = find(n);
                parts.Add(b < 0 ? n + "=absent" : $"{n}<-{(pose.Parent[b] < 0 ? "root" : Name(pose.Parent[b]))}");
            }
            return string.Join(", ", parts);
        }

        // --- torso, neck, arms: each must be a real parent chain (the pelvis is NOT required to carry the spine).
        BodyJoint[][] chains =
        {
            new[] { BodyJoint.Spine1, BodyJoint.Spine2, BodyJoint.Chest, BodyJoint.Neck, BodyJoint.Head },
            new[] { BodyJoint.Chest, BodyJoint.ShoulderL, BodyJoint.ElbowL, BodyJoint.WristL },
            new[] { BodyJoint.Chest, BodyJoint.ShoulderR, BodyJoint.ElbowR, BodyJoint.WristR },
        };
        foreach (var chain in chains)
            for (int i = 1; i < chain.Length; i++)
                if (!pose.IsDescendant(r[chain[i - 1]], r[chain[i]]))
                {
                    failure = $"{chain[i]} ({Name(r[chain[i]])}) is not below {chain[i - 1]} ({Name(r[chain[i - 1]])}); hierarchy: {Dump()}";
                    return false;
                }

        float upperL = Dist(pose, r[BodyJoint.ShoulderL], r[BodyJoint.ElbowL]), lowerL = Dist(pose, r[BodyJoint.ElbowL], r[BodyJoint.WristL]);
        float upperR = Dist(pose, r[BodyJoint.ShoulderR], r[BodyJoint.ElbowR]), lowerR = Dist(pose, r[BodyJoint.ElbowR], r[BodyJoint.WristR]);
        bool armLeftOk = IsPlausibleArm(upperL, lowerL, out string armWhy);
        bool armRightOk = IsPlausibleArm(upperR, lowerR, out string armWhyR);
        if (!armLeftOk || !armRightOk)
        {
            failure = $"arm lengths do not look like a human arm (L {armWhy}, R {armWhyR}); hierarchy: {Dump()}";
            return false;
        }

        // --- legs: try each layout; keep the first whose topology and segment lengths look like a leg.
        LegConvention[] order = requested switch
        {
            LegConvention.KneeIsB => new[] { LegConvention.KneeIsB },
            LegConvention.KneeIsBAnkleIsD => new[] { LegConvention.KneeIsBAnkleIsD },
            LegConvention.KneeIsC => new[] { LegConvention.KneeIsC },
            // c before b/d: when b and c both sit at the knee (b the thigh's end, c the calf's start) the deeper one is the true hinge.
            _ => new[] { LegConvention.KneeIsB, LegConvention.KneeIsC, LegConvention.KneeIsBAnkleIsD },
        };
        string legLog = string.Empty;
        bool legOk = false;
        foreach (LegConvention convention in order)
        {
            if (!TryAssignLegs(pose, find, convention, r, out string why)) { legLog += $"{convention}: {why}; "; continue; }
            float thigh = Dist(pose, r[BodyJoint.HipL], r[BodyJoint.KneeL]);
            float shin = Dist(pose, r[BodyJoint.KneeL], r[BodyJoint.AnkleL]);
            float foot = r[BodyJoint.ToeL] == r[BodyJoint.AnkleL] ? -1f : Dist(pose, r[BodyJoint.AnkleL], r[BodyJoint.ToeL]);
            bool plausible = IsPlausibleLeg(thigh, shin, foot, out string geom);
            // A forced layout is trusted once its bones exist and form a chain; Auto must also look like a leg.
            if (requested == LegConvention.Auto && !plausible) { legLog += $"{convention}: implausible ({geom}); "; continue; }
            legLog += $"{convention}: {(plausible ? "ok" : "forced")} ({geom}); ";
            r.Convention = convention;
            legOk = true;
            break;
        }
        if (!legOk) { failure = $"leg chain unresolved: {legLog}hierarchy: {Dump()}"; return false; }

        for (int i = 0; i < TentacleJoints.Count; i++)
            if (!TentaclePoseMath.IsFinite(pose.Position[r.Bone[i]])) { failure = "non-finite joint position"; return false; }

        // Segment-length sanity (the pelvis and spine base may legitimately coincide, and a missing toe is the ankle itself).
        (BodyJoint a, BodyJoint b)[] mustHaveLength =
        {
            (BodyJoint.Spine1, BodyJoint.Spine2), (BodyJoint.Spine2, BodyJoint.Chest), (BodyJoint.Chest, BodyJoint.Neck), (BodyJoint.Neck, BodyJoint.Head),
            (BodyJoint.ShoulderL, BodyJoint.ElbowL), (BodyJoint.ElbowL, BodyJoint.WristL), (BodyJoint.ShoulderR, BodyJoint.ElbowR), (BodyJoint.ElbowR, BodyJoint.WristR),
            (BodyJoint.HipL, BodyJoint.KneeL), (BodyJoint.KneeL, BodyJoint.AnkleL), (BodyJoint.HipR, BodyJoint.KneeR), (BodyJoint.KneeR, BodyJoint.AnkleR),
        };
        foreach (var (a2, b2) in mustHaveLength)
            if (Dist(pose, r[a2], r[b2]) < MinSegment)
            {
                failure = $"{a2}→{b2} ({Name(r[a2])}→{Name(r[b2])}) is shorter than {MinSegment} (co-located bones); hierarchy: {Dump()}";
                return false;
            }

        // The whole-body root is the lowest common ancestor of every rig bone; n_hara is preferred when it sits at or above it.
        Span<int> all = stackalloc int[TentacleJoints.Count];
        for (int i = 0; i < all.Length; i++) all[i] = r.Bone[i];
        int root = pose.CommonAncestor(all);
        if (root < 0) { failure = "the rig bones do not share a common root bone; hierarchy: " + Dump(); return false; }
        int hara = find("n_hara");
        if (hara >= 0 && hara < pose.Count && pose.IsDescendant(hara, root)) root = hara;
        r.Root = root;

        int clavL = find("j_sako_l"), clavR = find("j_sako_r");
        if (clavL >= 0 && clavL < pose.Count && pose.IsDescendant(r[BodyJoint.Chest], clavL) && pose.IsDescendant(clavL, r[BodyJoint.ShoulderL]))
            r.ClavicleL = clavL;
        if (clavR >= 0 && clavR < pose.Count && pose.IsDescendant(r[BodyJoint.Chest], clavR) && pose.IsDescendant(clavR, r[BodyJoint.ShoulderR]))
            r.ClavicleR = clavR;

        string forks = pose.IsDescendant(r[BodyJoint.Pelvis], r[BodyJoint.Spine1]) ? "spine under pelvis" : $"spine and pelvis fork at {Name(root)}";
        r.Report = $"legs={r.Convention} [{legLog.Trim()}] arms [L {armWhy}] root={Name(root)} ({forks}) clavicles={(r.ClavicleL >= 0 ? "L" : "-")}{(r.ClavicleR >= 0 ? "R" : "-")} knee={Name(r[BodyJoint.KneeL])} ankle={Name(r[BodyJoint.AnkleL])} toe={(r[BodyJoint.ToeL] == r[BodyJoint.AnkleL] ? "none" : Name(r[BodyJoint.ToeL]))}";
        return true;
    }

    private static bool TryAssignLegs(TentacleModelPose pose, Func<string, int> find, LegConvention convention, BodyRig r, out string why)
    {
        why = string.Empty;
        foreach (BodyJoint j in new[]
        {
            BodyJoint.HipL, BodyJoint.HipR, BodyJoint.KneeL, BodyJoint.KneeR, BodyJoint.AnkleL, BodyJoint.AnkleR,
        })
        {
            string name = LegBoneName(convention, j);
            int index = find(name);
            if (index < 0 || index >= pose.Count) { why = "missing " + name; return false; }
            r.Bone[(int)j] = index;
        }
        // The toe is optional: without one the foot is a point and the ankle stands in for it.
        foreach (var (toe, ankle) in new[] { (BodyJoint.ToeL, BodyJoint.AnkleL), (BodyJoint.ToeR, BodyJoint.AnkleR) })
        {
            int index = find(LegBoneName(convention, toe));
            r.Bone[(int)toe] = index >= 0 && index < pose.Count && pose.IsDescendant(r[ankle], index) && index != r[ankle] ? index : r[ankle];
        }
        foreach (var chain in new[]
        {
            new[] { BodyJoint.HipL, BodyJoint.KneeL, BodyJoint.AnkleL },
            new[] { BodyJoint.HipR, BodyJoint.KneeR, BodyJoint.AnkleR },
        })
            for (int i = 1; i < chain.Length; i++)
                if (!pose.IsDescendant(r[chain[i - 1]], r[chain[i]]))
                {
                    why = $"{LegBoneName(convention, chain[i])} is not below {LegBoneName(convention, chain[i - 1])}";
                    return false;
                }
        return true;
    }

    private static float Dist(TentacleModelPose pose, int a, int b) => Vector3.Distance(pose.Position[a], pose.Position[b]);
}

/// <summary>Elbow/knee fold direction handling shared by the solver and the retargeter.</summary>
public static class TentacleHingeMath
{
    /// <summary>Anatomical default fold direction in model space: forearms fold forward (+Z), shins fold backward (−Z).</summary>
    public static Vector3 DefaultFold(bool isArm) => isArm ? Vector3.UnitZ : -Vector3.UnitZ;

    /// <summary>
    /// Unit vector perpendicular to the proximal axis toward which the distal segment folds. Uses the animated bend
    /// when it is clear, and the anatomical default when the limb is nearly straight (where the animated value is noise).
    /// </summary>
    public static Vector3 FoldReference(Vector3 shoulder, Vector3 elbow, Vector3 wrist, Vector3 defaultFold, out float confidence)
    {
        confidence = 0f;
        Vector3 axis = TentaclePoseMath.NormalizeOr(elbow - shoulder, Vector3.UnitY);
        Vector3 fallback = TentaclePoseMath.NormalizeOr(TentaclePoseMath.ProjectOnPlane(defaultFold, axis),
            TentaclePoseMath.NormalizeOr(Vector3.Cross(axis, Vector3.UnitX), Vector3.UnitZ));
        Vector3 forearm = wrist - elbow;
        float length = forearm.Length();
        if (length < 1e-5f) return fallback;
        Vector3 perp = TentaclePoseMath.ProjectOnPlane(forearm, axis);
        float fraction = perp.Length() / length; // sin(bend)
        confidence = TentaclePoseMath.SmoothStep(0.06f, 0.30f, fraction);
        if (confidence <= 0f || perp.LengthSquared() < 1e-12f) return fallback;
        Vector3 animated = Vector3.Normalize(perp);
        Vector3 blended = Vector3.Lerp(fallback, animated, confidence);
        return TentaclePoseMath.NormalizeOr(blended, fallback);
    }

    /// <summary>Interior angle (radians) at the joint; π is straight.</summary>
    public static float InteriorAngle(Vector3 shoulder, Vector3 elbow, Vector3 wrist)
    {
        Vector3 a = TentaclePoseMath.NormalizeOr(shoulder - elbow, Vector3.UnitY);
        Vector3 b = TentaclePoseMath.NormalizeOr(wrist - elbow, Vector3.UnitY);
        return MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1f, 1f));
    }
}
