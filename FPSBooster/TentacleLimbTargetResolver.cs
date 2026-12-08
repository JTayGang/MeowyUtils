using System;
using System.Collections.Generic;

namespace FPSBooster;

/// <summary>A named bone in the current character's LivePose-compatible partial-skeleton map.</summary>
public readonly record struct TentacleLimbBone(int PartialIndex, int BoneIndex, int PoseSlot, string Name);

/// <summary>A pair of bones delimiting a forearm or shin segment suitable for a procedural tentacle wrap.</summary>
public readonly record struct TentacleLimbTarget(string Label, TentacleLimbBone Proximal, TentacleLimbBone Distal);

/// <summary>
/// Discovers only the four preferred first-pass grab regions: left/right forearms and left/right shins.
/// It deliberately uses live bone names rather than fixed indices, so race/gender skeleton ordering
/// and additional modded bones do not invalidate the mapping. Upper arms and thighs are intentionally
/// excluded until the tentacle skin/wrap solver can handle larger, more complex body regions.
/// </summary>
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

    private static bool TryGet(Dictionary<string, TentacleLimbBone> byName, string name, out TentacleLimbBone bone)
        => byName.TryGetValue(name, out bone);

    private static void Add(List<TentacleLimbTarget> result, string label, TentacleLimbBone proximal, TentacleLimbBone distal)
    {
        if (proximal.PartialIndex == distal.PartialIndex && proximal.BoneIndex == distal.BoneIndex)
            return;
        result.Add(new TentacleLimbTarget(label, proximal, distal));
    }

    private static bool IsPreferred(TentacleLimbBone candidate, TentacleLimbBone current)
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
