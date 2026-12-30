namespace RealDebuffs.Effects.Framework.Anatomy;

/// Reduced humanoid the suspension solver works on (positions only; twist is recovered by the retargeter).
public enum BodyJoint
{
    Pelvis, Spine1, Spine2, Chest, Neck, Head,
    ShoulderL, ShoulderR, ElbowL, ElbowR, WristL, WristR,
    HipL, HipR, KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR,
    Count,
}

/// Which j_asi_* bones are hip/knee/ankle/toe. Auto tries each in order and keeps the first whose measured segment lengths look like a leg. The knee being j_asi_b is well supported (SlappyGrabby Interaction.cs, TouchPresets.cs); where the ankle is (c or d) is not settled, hence three candidates.
public enum LegConvention
{
    Auto,
    /// a=hip, b=knee, c=ankle, d=ball of foot.
    KneeIsB,
    /// a=hip, b=knee, (c = mid-calf helper, skipped), d=ankle, e=toe. Fits SlappyGrabby's FightPose grouping {b,c} {d,e} and the live "c is calf, d is foot" report.
    KneeIsBAnkleIsD,
    /// a=hip, c=knee, d=ankle, e=toe. Bends the leg at mid-shin if c is a calf helper, so Auto tries it last.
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

    /// Joint that a tentacle holds for a forearm/shin target (the wrist or the ankle).
    public static BodyJoint HeldJoint(bool isForearm, bool isLeft)
        => isForearm ? (isLeft ? BodyJoint.WristL : BodyJoint.WristR) : (isLeft ? BodyJoint.AnkleL : BodyJoint.AnkleR);

    /// Proximal joint of the held segment (elbow for a forearm, knee for a shin).
    public static BodyJoint SegmentStart(bool isForearm, bool isLeft)
        => isForearm ? (isLeft ? BodyJoint.ElbowL : BodyJoint.ElbowR) : (isLeft ? BodyJoint.KneeL : BodyJoint.KneeR);
}

/// Resolved bone indices for every BodyJoint plus optional helper bones.
public sealed class BodyRig
{
    public readonly int[] Bone = new int[TentacleJoints.Count];
    public int ClavicleL = -1, ClavicleR = -1;
    /// Shoulder skin helpers (n_hkata), when the skeleton has them.
    public int HelperL = -1, HelperR = -1;
    /// The knee bone (j_asi_b) when it sits at the knee above a calf bone that is the real hinge: it takes part of the bend.
    public int KneeBoneL = -1, KneeBoneR = -1;
    /// Whole-body root (n_hara when it is an ancestor of the pelvis, else the pelvis bone).
    public int Root = -1;
    public LegConvention Convention;
    public string Report = string.Empty;

    public int this[BodyJoint j] => Bone[(int)j];
}

public static class TentacleBodyRigResolver
{
    static string[] Concat2(this string[] a, string[] b)
    {
        var all = new string[a.Length + b.Length];
        a.CopyTo(all, 0);
        b.CopyTo(all, a.Length);
        return all;
    }

    const float MinSegment = 0.02f;

    /// Reads each joint's bone name for a leg convention.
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

    /// Plausible human leg: the shin is about as long as the thigh (0.69x to 1.67x of it) and the foot, when there is one (foot < 0 means no toe bone), is clearly shorter than both. A half-shin segment fails the ratio; hip-to-ankle as a "thigh" fails it badly.
    public static bool IsPlausibleLeg(float thigh, float shin, float foot, out string why)
    {
        why = foot >= 0f ? $"thigh={thigh:F3} shin={shin:F3} foot={foot:F3}" : $"thigh={thigh:F3} shin={shin:F3} foot=none";
        if (!(thigh > 0.12f && shin > 0.12f)) return false;
        float ratio = thigh / shin;
        if (ratio < 0.6f || ratio > 1.45f) return false;
        return foot < 0f || (foot > 0.02f && foot < Min(thigh, shin) * 0.8f);
    }

    /// Upper arm and forearm should be of the same order of length.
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

    /// Maps the humanoid rig onto a skeleton without assuming how it is parented: the root is the lowest common ancestor of every rig bone, the leg layout is chosen by geometry and topology, toes and clavicles are optional. A failure lists every rig bone's real parent so one pasted report diagnoses it.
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

        int helperL = find("n_hkata_l"), helperR = find("n_hkata_r");
        if (helperL >= 0 && helperL < pose.Count && pose.IsDescendant(r[BodyJoint.Chest], helperL)) r.HelperL = helperL;
        if (helperR >= 0 && helperR < pose.Count && pose.IsDescendant(r[BodyJoint.Chest], helperR)) r.HelperR = helperR;

        // With the knee at j_asi_c, j_asi_b beside it shares the bend. A j_asi_b far up the thigh is some other helper.
        if (r.Convention == LegConvention.KneeIsC)
        {
            int KneeBone(string name, BodyJoint hip, BodyJoint knee)
            {
                int b = find(name);
                return b >= 0 && b < pose.Count && b != r[knee] && pose.IsDescendant(r[hip], b)
                    && Dist(pose, b, r[knee]) < 0.3f * Dist(pose, r[hip], r[knee]) ? b : -1;
            }
            r.KneeBoneL = KneeBone("j_asi_b_l", BodyJoint.HipL, BodyJoint.KneeL);
            r.KneeBoneR = KneeBone("j_asi_b_r", BodyJoint.HipR, BodyJoint.KneeR);
        }

        // What else hangs on the left girdle, with parents: modded skeletons add skin bones here that a pose edit should know about.
        var girdleBones = new System.Collections.Generic.List<string>();
        foreach (int bone in pose.Subtree(r.ClavicleL >= 0 ? r.ClavicleL : r[BodyJoint.ShoulderL]))
        {
            string name = Name(bone);
            if (name.StartsWith("j_te", StringComparison.Ordinal) || name.StartsWith("j_naka", StringComparison.Ordinal)
                || name.StartsWith("j_hito", StringComparison.Ordinal) || name.StartsWith("j_ko", StringComparison.Ordinal)
                || name.StartsWith("j_kusu", StringComparison.Ordinal) || name.StartsWith("j_oya", StringComparison.Ordinal)
                || name.StartsWith("iv_", StringComparison.Ordinal) && pose.IsDescendant(r[BodyJoint.WristL], bone))
                continue; // fingers
            if (girdleBones.Count < 24) girdleBones.Add(pose.Parent[bone] < 0 ? name : $"{name}<-{Name(pose.Parent[bone])}");
        }

        string forks = pose.IsDescendant(r[BodyJoint.Pelvis], r[BodyJoint.Spine1]) ? "spine under pelvis" : $"spine and pelvis fork at {Name(root)}";
        r.Report = $"legs={r.Convention} [{legLog.Trim()}] arms [L {armWhy}] root={Name(root)} ({forks}) clavicles={(r.ClavicleL >= 0 ? "L" : "-")}{(r.ClavicleR >= 0 ? "R" : "-")} shoulderHelpers={(r.HelperL >= 0 ? "L" : "-")}{(r.HelperR >= 0 ? "R" : "-")} knee={Name(r[BodyJoint.KneeL])} kneeBone={Name(r.KneeBoneL)} ankle={Name(r[BodyJoint.AnkleL])} toe={(r[BodyJoint.ToeL] == r[BodyJoint.AnkleL] ? "none" : Name(r[BodyJoint.ToeL]))} leftGirdle=[{string.Join(", ", girdleBones)}]";
        return true;
    }

    static bool TryAssignLegs(TentacleModelPose pose, Func<string, int> find, LegConvention convention, BodyRig r, out string why)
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

    static float Dist(TentacleModelPose pose, int a, int b) => Vector3.Distance(pose.Position[a], pose.Position[b]);
}

/// A feasible result from the anatomical two-bone arm solve. ReachError is the distance by which the requested wrist target
/// had to be projected onto the arm's reachable annulus.
public readonly record struct TentacleArmSolution(Vector3 Elbow, Vector3 Wrist, float FlexionRadians, float ReachError);

/// Elbow/knee fold direction handling shared by the solver and the retargeter.
public static class TentacleHingeMath
{
    /// Anatomical default fold direction in model space: forearms fold forward (+Z), shins fold backward (−Z).
    public static Vector3 DefaultFold(bool isArm) => isArm ? Vector3.UnitZ : -Vector3.UnitZ;

    /// Unit vector perpendicular to the proximal axis toward which the distal segment folds. Uses the animated bend when it is clear, and the anatomical default when the limb is nearly straight (where the animated value is noise).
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

    /// Interior angle (radians) at the joint; π is straight.
    public static float InteriorAngle(Vector3 shoulder, Vector3 elbow, Vector3 wrist)
    {
        Vector3 a = TentaclePoseMath.NormalizeOr(shoulder - elbow, Vector3.UnitY);
        Vector3 b = TentaclePoseMath.NormalizeOr(wrist - elbow, Vector3.UnitY);
        return Acos(Math.Clamp(Vector3.Dot(a, b), -1f, 1f));
    }

    /// Solves an arm as a true two-link chain. Segment lengths and the existing ragdoll's 145° maximum elbow flexion are
    /// hard limits; the preferred elbow selects the bend plane only after those limits have been applied. This keeps the
    /// hand on the closest reachable point without stretching either bone, including when clavicle motion shifts the
    /// shoulder away from the ragdoll's idealized joint position.
    public static bool TrySolveTwoBoneArm(Vector3 shoulder, Vector3 requestedWrist, Vector3 preferredElbow, Vector3 fallbackFold,
        float upperLength, float lowerLength, out TentacleArmSolution solution)
    {
        solution = default;
        if (!TentaclePoseMath.IsFinite(shoulder) || !TentaclePoseMath.IsFinite(requestedWrist)
            || !TentaclePoseMath.IsFinite(preferredElbow) || !TentaclePoseMath.IsFinite(fallbackFold)
            || !float.IsFinite(upperLength) || !float.IsFinite(lowerLength)
            || upperLength <= 1e-4f || lowerLength <= 1e-4f)
            return false;

        const float maximumFlexion = 145f * (PI / 180f);
        float minimumInterior = PI - maximumFlexion;
        float minimumReachSquared = upperLength * upperLength + lowerLength * lowerLength
            - 2f * upperLength * lowerLength * Cos(minimumInterior);
        float minimumReach = Sqrt(Max(1e-10f, minimumReachSquared));
        float maximumReach = upperLength + lowerLength;

        Vector3 wanted = requestedWrist - shoulder;
        float wantedDistance = wanted.Length();
        Vector3 axis = TentaclePoseMath.NormalizeOr(wanted,
            TentaclePoseMath.NormalizeOr(preferredElbow - shoulder, -Vector3.UnitY));
        float reach = Math.Clamp(wantedDistance, minimumReach, maximumReach);
        Vector3 wrist = shoulder + axis * reach;

        // Law of cosines gives the elbow's projection along the shoulder-to-wrist axis. Its remaining component is
        // selected from the simulated elbow, preserving the ragdoll's chosen side of the arm rather than flipping to a
        // fixed analytic branch whenever the wrist crosses the shoulder plane.
        float along = (upperLength * upperLength - lowerLength * lowerLength + reach * reach) / (2f * reach);
        float height = Sqrt(Max(0f, upperLength * upperLength - along * along));
        Vector3 pole = TentaclePoseMath.ProjectOnPlane(preferredElbow - shoulder, axis);
        if (pole.LengthSquared() < 1e-10f)
            pole = TentaclePoseMath.ProjectOnPlane(fallbackFold, axis);
        pole = TentaclePoseMath.NormalizeOr(pole, TentaclePoseMath.SafePerpendicular(axis));
        Vector3 elbow = shoulder + axis * along + pole * height;

        float cosine = Math.Clamp((upperLength * upperLength + lowerLength * lowerLength - reach * reach)
            / (2f * upperLength * lowerLength), -1f, 1f);
        float flexion = PI - Acos(cosine);
        solution = new TentacleArmSolution(elbow, wrist, flexion, Abs(wantedDistance - reach));
        return TentaclePoseMath.IsFinite(elbow) && TentaclePoseMath.IsFinite(wrist);
    }
}

/// A named bone in the current character's LivePose-compatible partial-skeleton map.
public readonly record struct TentacleLimbBone(int PartialIndex, int BoneIndex, int PoseSlot, string Name);

/// A pair of bones delimiting a forearm or shin segment suitable for a procedural tentacle wrap.
public readonly record struct TentacleLimbTarget(string Label, TentacleLimbBone Proximal, TentacleLimbBone Distal);

/// Finds the four first-pass grab regions (left/right forearms and shins) by live bone name, not fixed index, so race and gender skeleton order and modded bones don't break the mapping. Upper arms and thighs are excluded until the wrap solver handles larger regions.
public static class TentacleLimbTargetResolver
{
    public static TentacleLimbTarget[] Discover(IReadOnlyList<TentacleLimbBone> bones)
    {
        if (bones == null || bones.Count == 0)
            return Array.Empty<TentacleLimbTarget>();

        var byName = new Dictionary<string, TentacleLimbBone>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bones.Count; i++)
        {
            TentacleLimbBone candidate = bones[i];
            if (string.IsNullOrWhiteSpace(candidate.Name))
                continue;

            if (!byName.TryGetValue(candidate.Name, out TentacleLimbBone current)
                || IsPreferred(candidate, current))
                byName[candidate.Name] = candidate;
        }

        var result = new List<TentacleLimbTarget>(4);
        foreach (char side in new[] { 'l', 'r' })
        {
            string sideLabel = side == 'l' ? "Left" : "Right";
            string suffix = "_" + side;

            // Forearm: use the elbow-to-wrist helper pair where present. Some skeleton variants
            // omit the elbow helper but retain the forearm joint and wrist helper.
            bool hasElbow = TryGet(byName, "n_hhiji" + suffix, out var elbow);
            bool hasWrist = TryGet(byName, "n_hte" + suffix, out var wrist);
            bool hasForearm = TryGet(byName, "j_ude_b" + suffix, out var forearm);

            if (hasElbow && hasWrist)
                Add(result, sideLabel + " forearm", elbow, wrist);
            else if (hasForearm && hasWrist)
                Add(result, sideLabel + " forearm", forearm, wrist);

            // This character exposes the lower-leg endpoints as foot (d) and calf (c).
            // Use the exact pair that resolves through LivePose on this skeleton; b/c was
            // discovered by name on some variants but did not yield valid world positions here.
            bool hasFoot = TryGet(byName, "j_asi_d" + suffix, out var foot);
            bool hasCalf = TryGet(byName, "j_asi_c" + suffix, out var calf);
            if (hasFoot && hasCalf)
                Add(result, sideLabel + " shin", foot, calf);
        }

        return result.ToArray();
    }

    static bool TryGet(Dictionary<string, TentacleLimbBone> byName, string name, out TentacleLimbBone bone)
        => byName.TryGetValue(name, out bone);

    static void Add(List<TentacleLimbTarget> result, string label, TentacleLimbBone proximal, TentacleLimbBone distal)
    {
        if (proximal.PartialIndex == distal.PartialIndex && proximal.BoneIndex == distal.BoneIndex)
            return;
        result.Add(new TentacleLimbTarget(label, proximal, distal));
    }

    static bool IsPreferred(TentacleLimbBone candidate, TentacleLimbBone current)
    {
        // Body bones normally live in P0. If a modded skeleton duplicates a name in an
        // accessory partial, prefer P0, then the lower partial index for deterministic ties.
        if (candidate.PartialIndex == 0 && current.PartialIndex != 0) return true;
        if (current.PartialIndex == 0 && candidate.PartialIndex != 0) return false;
        if (candidate.PartialIndex != current.PartialIndex)
            return candidate.PartialIndex < current.PartialIndex;
        return candidate.BoneIndex < current.BoneIndex;
    }
}
