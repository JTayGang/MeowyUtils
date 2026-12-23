using System.Collections.Generic;
using FPSBooster;

namespace NativeTentacleTests;

static class LimbTargetTests
{
    public static void Run()
    {
        T.Section("I. Automatic forearm and shin target discovery");
        var bones = new List<TentacleLimbBone>
        {
            // Upper-arm bones are present but must never become grab targets.
            new(0, 10, 0, "j_ude_a_l"),
            new(2, 11, 0, "n_hhiji_l"), // duplicate accessory partial; P0 should win below
            new(0, 12, 0, "n_hhiji_l"),
            new(0, 13, 0, "n_hte_l"),
            new(0, 14, 0, "j_ude_b_l"),
            new(0, 15, 0, "j_ude_a_r"),
            new(0, 16, 0, "n_hhiji_r"),
            new(0, 17, 0, "n_hte_r"),
            new(0, 18, 0, "j_ude_b_r"),
            new(0, 20, 0, "j_asi_a_l"),
            new(0, 21, 0, "j_asi_b_l"),
            new(0, 22, 0, "j_asi_c_l"),
            new(0, 26, 0, "j_asi_d_l"), new(0, 27, 0, "j_asi_e_l"),
            new(0, 23, 0, "j_asi_a_r"),
            new(0, 24, 0, "j_asi_b_r"),
            new(0, 25, 0, "j_asi_c_r"),
            new(0, 28, 0, "j_asi_d_r"), new(0, 29, 0, "j_asi_e_r"),
        };

        TentacleLimbTarget[] targets = TentacleLimbTargetResolver.Discover(bones);
        T.Check("discovers exactly left/right forearms and left/right shins", targets.Length == 4, $"{targets.Length} targets");
        T.Check("uses elbow-to-wrist for left forearm wrapping",
            Find(targets, "Left forearm")?.Proximal.Name == "n_hhiji_l"
            && Find(targets, "Left forearm")?.Distal.Name == "n_hte_l");
        T.Check("prefers the main P0 body bone when a duplicate name exists",
            Find(targets, "Left forearm")?.Proximal.PartialIndex == 0,
            Find(targets, "Left forearm")?.Proximal.PartialIndex.ToString() ?? "missing");
        T.Check("uses elbow-to-wrist for right forearm wrapping",
            Find(targets, "Right forearm")?.Proximal.Name == "n_hhiji_r"
            && Find(targets, "Right forearm")?.Distal.Name == "n_hte_r");
        T.Check("uses the character-resolved foot-to-calf j_asi_d/c pair for both shins",
            Find(targets, "Left shin")?.Proximal.Name == "j_asi_d_l"
            && Find(targets, "Left shin")?.Distal.Name == "j_asi_c_l"
            && Find(targets, "Right shin")?.Proximal.Name == "j_asi_d_r"
            && Find(targets, "Right shin")?.Distal.Name == "j_asi_c_r");
        T.Check("never assigns upper arms or thighs",
            !ContainsLabel(targets, "upper")
            && !Contains(targets, "j_ude_a_l")
            && !Contains(targets, "j_asi_a_l")
            && !Contains(targets, "j_asi_a_r"));
        T.Check("uses d only as the foot endpoint and never targets the e foot/toe bones",
            Contains(targets, "j_asi_d_l") && Contains(targets, "j_asi_d_r")
            && !Contains(targets, "j_asi_e_l") && !Contains(targets, "j_asi_e_r"));

        var fallbackBones = new List<TentacleLimbBone>
        {
            new(0, 1, 0, "j_ude_b_l"), new(0, 2, 0, "n_hte_l"),
        };
        TentacleLimbTarget[] fallback = TentacleLimbTargetResolver.Discover(fallbackBones);
        T.Check("supports a reduced skeleton exposing forearm joint plus wrist helper",
            fallback.Length == 1 && fallback[0].Label == "Left forearm"
            && fallback[0].Proximal.Name == "j_ude_b_l" && fallback[0].Distal.Name == "n_hte_l");

        var ambiguousArmBones = new List<TentacleLimbBone>
        {
            new(0, 1, 0, "j_ude_a_l"), new(0, 2, 0, "j_ude_b_l"),
        };
        T.Check("does not fall back to a broad upper-arm segment when forearm boundaries are unavailable",
            TentacleLimbTargetResolver.Discover(ambiguousArmBones).Length == 0);

        T.Check("returns no candidates for unrelated/custom bone names",
            TentacleLimbTargetResolver.Discover(new[] { new TentacleLimbBone(0, 0, 0, "custom_arm_root") }).Length == 0);
    }

    private static TentacleLimbTarget? Find(TentacleLimbTarget[] targets, string label)
    {
        foreach (var target in targets)
            if (target.Label == label) return target;
        return null;
    }

    private static bool Contains(TentacleLimbTarget[] targets, string name)
    {
        foreach (var target in targets)
            if (target.Proximal.Name == name || target.Distal.Name == name) return true;
        return false;
    }

    private static bool ContainsLabel(TentacleLimbTarget[] targets, string text)
    {
        foreach (var target in targets)
            if (target.Label.Contains(text, System.StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
