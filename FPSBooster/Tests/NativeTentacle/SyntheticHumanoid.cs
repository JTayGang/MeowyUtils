using System;
using System.Collections.Generic;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

/// <summary>FFXIV-like standing skeleton in model space (feet at y=0, +Z forward, +X character-left) with randomized bone rotations.</summary>
enum LegLayout
{
    /// <summary>What a live Rue+ skeleton reports: a hip, b and c both at the knee (c a child of b), d ankle, e toe. c to d measured 0.41.</summary>
    KneeCalfPair,
    /// <summary>a hip, b knee, c ankle, d ball, e toe tip.</summary>
    Standard,
    /// <summary>b is a short thigh-top helper; c knee, d ankle, e ball.</summary>
    ThighHelper,
    /// <summary>a hip, b knee, c mid-calf helper, d ankle, e toe.</summary>
    CalfHelper,
    /// <summary>The measured live Rue report: a to b 0.356, b to c 0.062, c to d 0.394, d to e 0.118.</summary>
    RueLive,
}

/// <summary>Where j_sebo_a (the spine) hangs. The real skeleton forks it from the pelvis, both under n_hara.</summary>
enum SpineParent { NHara, Pelvis }

sealed class SyntheticHumanoid
{
    public readonly TentacleModelPose Pose;
    public readonly Dictionary<string, int> Names;
    public BodyRig Rig = null!;

    SyntheticHumanoid(TentacleModelPose pose, Dictionary<string, int> names) { Pose = pose; Names = names; }

    public int Find(string name) => Names.TryGetValue(name, out int i) ? i : -1;

    public static SyntheticHumanoid Create(float scale = 1f, int seed = 7, LegLayout layout = LegLayout.KneeCalfPair, bool armsBentHard = false,
        SpineParent spine = SpineParent.NHara, bool toes = true,
        bool shoulderHelpers = false, bool extremities = false)
    {
        var rng = new Random(seed);
        var names = new Dictionary<string, int>();
        var parents = new List<int>();
        var positions = new List<Vector3>();

        int Add(string name, string parent, Vector3 at)
        {
            int index = positions.Count;
            names[name] = index;
            parents.Add(parent.Length == 0 ? -1 : names[parent]);
            positions.Add(at * scale);
            return index;
        }

        Add("n_root", "", new Vector3(0, 0, 0));
        Add("n_hara", "n_root", new Vector3(0, 0.93f, 0));
        Add("j_kosi", "n_hara", new Vector3(0, 0.95f, 0));
        Add("n_sippo_a", "j_kosi", new Vector3(0, 0.92f, -0.08f));
        Add("j_sebo_a", spine == SpineParent.NHara ? "n_hara" : "j_kosi", new Vector3(0, 1.05f, 0.005f));
        Add("j_sebo_b", "j_sebo_a", new Vector3(0, 1.20f, 0.0f));
        Add("j_sebo_c", "j_sebo_b", new Vector3(0, 1.35f, -0.005f));
        Add("j_kubi", "j_sebo_c", new Vector3(0, 1.50f, 0.0f));
        Add("j_kao", "j_kubi", new Vector3(0, 1.59f, 0.01f));
        foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
        {
            Add("j_sako_" + side, "j_sebo_c", new Vector3(0.05f * sx, 1.43f, 0f));
            Add("j_ude_a_" + side, "j_sako_" + side, new Vector3(0.19f * sx, 1.42f, 0f));
            Vector3 elbow = armsBentHard ? new Vector3(0.24f * sx, 1.18f, -0.08f) : new Vector3(0.23f * sx, 1.14f, -0.02f);
            Vector3 wrist = armsBentHard ? new Vector3(0.24f * sx, 1.28f, 0.14f) : new Vector3(0.25f * sx, 0.88f, 0.05f);
            Add("j_ude_b_" + side, "j_ude_a_" + side, elbow);
            Add("n_hhiji_" + side, "j_ude_b_" + side, elbow + new Vector3(0, 0.005f, 0));
            Add("j_te_" + side, "j_ude_b_" + side, wrist);
            Add("n_hte_" + side, "j_te_" + side, wrist + new Vector3(0, -0.005f, 0));
            Add("j_naka_a_" + side, "j_te_" + side, wrist + new Vector3(0.0f, -0.08f, 0.03f));
        }
        foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
        {
            Add("j_asi_a_" + side, "j_kosi", new Vector3(0.09f * sx, 0.93f, 0f));
            switch (layout)
            {
                case LegLayout.KneeCalfPair:
                    Add("j_asi_b_" + side, "j_asi_a_" + side, new Vector3(0.10f * sx, 0.55f, 0.03f));
                    Add("j_asi_c_" + side, "j_asi_b_" + side, new Vector3(0.10f * sx, 0.55f, 0.03f));
                    Add("j_asi_d_" + side, "j_asi_c_" + side, new Vector3(0.10f * sx, 0.10f, -0.01f));
                    if (toes) Add("j_asi_e_" + side, "j_asi_d_" + side, new Vector3(0.10f * sx, 0.04f, 0.17f));
                    break;
                case LegLayout.RueLive:
                    Add("j_asi_b_" + side, "j_asi_a_" + side, new Vector3(0.10f * sx, 0.574f, 0.02f));
                    Add("j_asi_c_" + side, "j_asi_b_" + side, new Vector3(0.10f * sx, 0.512f, 0.03f));
                    Add("j_asi_d_" + side, "j_asi_c_" + side, new Vector3(0.10f * sx, 0.118f, -0.01f));
                    Add("j_asi_e_" + side, "j_asi_d_" + side, new Vector3(0.10f * sx, 0.068f, 0.10f));
                    break;
                case LegLayout.Standard:
                    Add("j_asi_b_" + side, "j_asi_a_" + side, new Vector3(0.10f * sx, 0.55f, 0.03f));
                    Add("j_asi_c_" + side, "j_asi_b_" + side, new Vector3(0.10f * sx, 0.10f, -0.01f));
                    Add("j_asi_d_" + side, "j_asi_c_" + side, new Vector3(0.10f * sx, 0.04f, 0.17f));
                    Add("j_asi_e_" + side, "j_asi_d_" + side, new Vector3(0.10f * sx, 0.02f, 0.26f));
                    break;
                case LegLayout.ThighHelper:
                    Add("j_asi_b_" + side, "j_asi_a_" + side, new Vector3(0.095f * sx, 0.90f, 0.005f));
                    Add("j_asi_c_" + side, "j_asi_b_" + side, new Vector3(0.10f * sx, 0.55f, 0.03f));
                    Add("j_asi_d_" + side, "j_asi_c_" + side, new Vector3(0.10f * sx, 0.10f, -0.01f));
                    Add("j_asi_e_" + side, "j_asi_d_" + side, new Vector3(0.10f * sx, 0.04f, 0.17f));
                    break;
                default:
                    Add("j_asi_b_" + side, "j_asi_a_" + side, new Vector3(0.10f * sx, 0.55f, 0.03f));
                    Add("j_asi_c_" + side, "j_asi_b_" + side, new Vector3(0.10f * sx, 0.33f, 0.01f));
                    Add("j_asi_d_" + side, "j_asi_c_" + side, new Vector3(0.10f * sx, 0.10f, -0.01f));
                    Add("j_asi_e_" + side, "j_asi_d_" + side, new Vector3(0.10f * sx, 0.04f, 0.17f));
                    break;
            }
        }

        // Added last, so the other bones keep their indices and orientations.
        if (shoulderHelpers)
            foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
                Add("n_hkata_" + side, "j_ude_a_" + side, new Vector3(0.20f * sx, 1.42f, 0f));

        // Whole fingers and a whole tail, for the parts that pose them. Also added last.
        if (extremities)
        {
            foreach (var (side, sx) in new[] { ("l", 1f), ("r", -1f) })
            {
                Vector3 wrist = new(0.25f * sx, 0.88f, 0.05f);
                foreach (var (finger, z, length) in new[] { ("j_hito", 0.028f, 0.085f), ("j_kusu", -0.018f, 0.082f), ("j_ko", -0.038f, 0.070f), ("j_oya", 0.035f, 0.040f) })
                {
                    Add(finger + "_a_" + side, "j_te_" + side, wrist + new Vector3(0f, -length, z));
                    Add(finger + "_b_" + side, finger + "_a_" + side, wrist + new Vector3(0f, -length - 0.035f, z));
                }
                Add("j_naka_b_" + side, "j_naka_a_" + side, wrist + new Vector3(0f, -0.115f, 0.03f));
            }
            string parent = "n_sippo_a";
            foreach (var (letter, at) in new[] { ('b', new Vector3(0, 0.86f, -0.20f)), ('c', new Vector3(0, 0.76f, -0.30f)), ('d', new Vector3(0, 0.64f, -0.36f)), ('e', new Vector3(0, 0.52f, -0.40f)) })
            {
                Add("n_sippo_" + letter, parent, at);
                parent = "n_sippo_" + letter;
            }
        }

        var pose = new TentacleModelPose(positions.Count, parents.ToArray());
        for (int i = 0; i < positions.Count; i++)
        {
            pose.Position[i] = positions[i];
            // Arbitrary but fixed bone orientations: nothing in the retargeter may assume identity rotations.
            var axis = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f);
            pose.Rotation[i] = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis + Vector3.UnitY * 0.1f), (float)rng.NextDouble() * 2.5f);
        }
        return new SyntheticHumanoid(pose, names);
    }

    public bool Resolve(LegConvention convention, out string failure)
    {
        bool ok = TentacleBodyRigResolver.TryResolve(Pose, Find, convention, out BodyRig rig, out failure);
        if (ok) Rig = rig;
        return ok;
    }

    public Vector3[] Joints(TentacleModelPose pose)
    {
        var joints = new Vector3[TentacleJoints.Count];
        for (int i = 0; i < joints.Length; i++) joints[i] = pose.Position[Rig.Bone[i]];
        return joints;
    }
}

static class RigTests
{
    static bool Is(SyntheticHumanoid h, LegConvention c, string knee, string ankle)
        => h.Rig.Convention == c && h.Rig[BodyJoint.KneeL] == h.Find(knee + "_l") && h.Rig[BodyJoint.AnkleR] == h.Find(ankle + "_r");

    public static void Run()
    {
        T.Section("N. Body rig resolution: any plausible humanoid hierarchy and leg layout");

        // The skeleton a live Rue+ report describes: spine and pelvis fork under n_hara, b and c at the knee, d ankle.
        var real = SyntheticHumanoid.Create();
        bool ok = real.Resolve(LegConvention.Auto, out string why);
        T.Check("the observed hierarchy resolves (spine and pelvis are siblings under n_hara)", ok, why);
        T.Check("the whole-body root is n_hara, found as the common ancestor", ok && real.Rig.Root == real.Find("n_hara"));
        T.Check("auto picks the deeper knee bone: hip a, knee c, ankle d, toe e", ok && Is(real, LegConvention.KneeIsC, "j_asi_c", "j_asi_d"), real.Rig.Report);
        T.Check("finds both clavicles", ok && real.Rig.ClavicleL >= 0 && real.Rig.ClavicleR >= 0);

        // Every combination of spine parent and leg layout must resolve to the right bones.
        foreach (SpineParent spine in new[] { SpineParent.NHara, SpineParent.Pelvis })
        foreach (var (layout, convention, knee, ankle) in new[]
        {
            (LegLayout.KneeCalfPair, LegConvention.KneeIsC, "j_asi_c", "j_asi_d"),
            (LegLayout.Standard, LegConvention.KneeIsB, "j_asi_b", "j_asi_c"),
            (LegLayout.CalfHelper, LegConvention.KneeIsBAnkleIsD, "j_asi_b", "j_asi_d"),
            (LegLayout.ThighHelper, LegConvention.KneeIsC, "j_asi_c", "j_asi_d"),
            (LegLayout.RueLive, LegConvention.KneeIsC, "j_asi_c", "j_asi_d"),
        })
        {
            var h = SyntheticHumanoid.Create(layout: layout, spine: spine);
            bool resolved = h.Resolve(LegConvention.Auto, out string w);
            T.Check($"{layout} legs with the spine under {spine}: auto picks {convention}", resolved && Is(h, convention, knee, ankle), resolved ? h.Rig.Report : w);
        }

        T.Check("a size-1.35 character resolves the same way", SyntheticHumanoid.Create(scale: 1.35f).Resolve(LegConvention.Auto, out _));
        T.Check("a size-0.6 character (Lalafell-sized) resolves the same way", SyntheticHumanoid.Create(scale: 0.6f).Resolve(LegConvention.Auto, out _));

        var toeless = SyntheticHumanoid.Create(toes: false);
        bool toelessOk = toeless.Resolve(LegConvention.Auto, out string toelessWhy);
        T.Check("a missing toe bone degrades to a point foot instead of failing",
            toelessOk && toeless.Rig[BodyJoint.ToeL] == toeless.Rig[BodyJoint.AnkleL], toelessWhy);

        // The a→c→d chain on the *standard* layout is hip→ankle→ball: rejected as a leg.
        var std = SyntheticHumanoid.Create(layout: LegLayout.Standard);
        float wrongThigh = Vector3.Distance(std.Pose.Position[std.Find("j_asi_a_l")], std.Pose.Position[std.Find("j_asi_c_l")]);
        float wrongShin = Vector3.Distance(std.Pose.Position[std.Find("j_asi_c_l")], std.Pose.Position[std.Find("j_asi_d_l")]);
        T.Check("hip→ankle→ball is not mistaken for a leg", !TentacleBodyRigResolver.IsPlausibleLeg(wrongThigh, wrongShin, 0.1f, out _), $"'thigh'={wrongThigh:F2} 'shin'={wrongShin:F2}");
        var calf = SyntheticHumanoid.Create(layout: LegLayout.CalfHelper);
        T.Check("a half-shin (hip, knee, calf helper) is not mistaken for a leg", !TentacleBodyRigResolver.IsPlausibleLeg(
            Vector3.Distance(calf.Pose.Position[calf.Find("j_asi_a_l")], calf.Pose.Position[calf.Find("j_asi_b_l")]),
            Vector3.Distance(calf.Pose.Position[calf.Find("j_asi_b_l")], calf.Pose.Position[calf.Find("j_asi_c_l")]),
            Vector3.Distance(calf.Pose.Position[calf.Find("j_asi_c_l")], calf.Pose.Position[calf.Find("j_asi_d_l")]), out _));

        T.Check("forcing the right layout is honored", SyntheticHumanoid.Create().Resolve(LegConvention.KneeIsC, out _));
        T.Check("forcing a degenerate layout (knee and ankle at the same spot) is refused with a reason",
            !SyntheticHumanoid.Create().Resolve(LegConvention.KneeIsB, out string degenerate) && degenerate.Contains("co-located"), degenerate);

        // Failures must explain themselves with the real hierarchy.
        var names = SyntheticHumanoid.Create();
        var inverse = new string[names.Pose.Count]; foreach (var kv in names.Names) inverse[kv.Value] = kv.Key;
        var missing = new Dictionary<string, int>(names.Names); missing.Remove("j_sebo_b");
        T.Check("a missing spine bone is named in the failure",
            !TentacleBodyRigResolver.TryResolve(names.Pose, n => missing.TryGetValue(n, out int i) ? i : -1, i => inverse[i], LegConvention.Auto, out _, out string reason)
            && reason.Contains("j_sebo_b"), reason);

        // Re-parent the left clavicle chain so the arm no longer hangs under the chest.
        var broken = SyntheticHumanoid.Create();
        var parents = (int[])broken.Pose.Parent.Clone();
        parents[broken.Find("j_ude_a_l")] = broken.Find("n_hara");
        var odd = new TentacleModelPose(broken.Pose.Count, parents);
        for (int i = 0; i < odd.Count; i++) { odd.Position[i] = broken.Pose.Position[i]; odd.Rotation[i] = broken.Pose.Rotation[i]; }
        bool oddOk = TentacleBodyRigResolver.TryResolve(odd, broken.Find, i => inverse[i], LegConvention.Auto, out _, out string oddWhy);
        T.Check("an arm that does not hang under the chest is rejected with the real hierarchy listed", !oddOk && oddWhy.Contains("j_ude_a_l<-n_hara") && oddWhy.Contains("j_sebo_a<-n_hara"), oddWhy);

        T.Check("fold references: arms fold forward, shins backward when straight",
            Vector3.Dot(TentacleHingeMath.FoldReference(new Vector3(0, 1, 0), new Vector3(0, 0.5f, 0), new Vector3(0, 0, 0), TentacleHingeMath.DefaultFold(true), out _), Vector3.UnitZ) > 0.99f
            && Vector3.Dot(TentacleHingeMath.FoldReference(new Vector3(0, 1, 0), new Vector3(0, 0.5f, 0), new Vector3(0, 0, 0), TentacleHingeMath.DefaultFold(false), out _), -Vector3.UnitZ) > 0.99f);
        Vector3 bentFold = TentacleHingeMath.FoldReference(new Vector3(0, 1, 0), new Vector3(0, 0.5f, 0), new Vector3(0.45f, 0.5f, 0), TentacleHingeMath.DefaultFold(true), out float conf);
        T.Check("a clearly bent animated limb overrides the anatomical default", Vector3.Dot(bentFold, Vector3.UnitX) > 0.95f && conf > 0.95f, $"conf={conf:F2}");
    }
}
