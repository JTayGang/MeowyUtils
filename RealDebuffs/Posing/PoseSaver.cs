using System.IO;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using RealDebuffs.Effects.Framework.Anatomy;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace RealDebuffs.Posing;

/// Writes down how the character is drawn right now, LivePose's changes and all, as what one of the postures (Posture) is to look like. Only reads. RealDebuffs-dev/poses.cmd
/// makes lines for Postures.cs out of the files.
internal sealed unsafe class PoseSaver(IDalamudPluginInterface pi, IObjectTable objects, IPluginLog log)
{
    public sealed record Slot(string List, int Index, string Name)
    {
        public string File => $"{List}-{Index:00}.json";
    }

    /// Every posture there is, in the order of the file.
    public static readonly Slot[] Slots =
    [
        .. Posture.All.Select((p, i) => new Slot("All", i, p.Name)),
        .. Posture.Hung.Select((p, i) => new Slot("Hung", i, p.Name)),
        .. Posture.Pins.Select((p, i) => new Slot("Pins", i, p.Way.Name)),
    ];

    public string Folder => Path.Combine(pi.GetPluginConfigDirectory(), "poses");

    public const int LongestName = 48;
    readonly Dictionary<string, (DateTime At, string Name)> _names = [];

    /// What the pose saved for this one is to be called; null when there is none.
    public string? Saved(Slot slot)
    {
        string path = Path.Combine(Folder, slot.File);
        if (!File.Exists(path)) return null;
        try
        {
            DateTime at = File.GetLastWriteTimeUtc(path);
            if (_names.TryGetValue(path, out var known) && known.At == at) return known.Name;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string name = doc.RootElement.TryGetProperty("rename", out var to) && to.GetString() is { Length: > 0 } given ? given : slot.Name;
            _names[path] = (at, name); return name;
        }
        catch (Exception) { return slot.Name; }     // just being written or taken away
    }

    /// What may stand in a name: it is written into the source.
    static string Clean(string name) => string.Join(' ', new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or ',' or '-' or '\'').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// Shows poses.cmd, in the folder of tools beside the plugin's own, in the file explorer.
    public string OpenTools()
    {
        try
        {
            for (var at = pi.AssemblyLocation.Directory; at != null; at = at.Parent)
            {
                string tool = Path.Combine(at.FullName, "RealDebuffs-dev", "poses.cmd");
                if (!File.Exists(tool)) continue;
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{tool}\"")?.Dispose();
                return "";
            }
            return "RealDebuffs-dev, with poses.cmd in it, was not found beside the plugin's folder.";
        }
        catch (Exception ex) { log.Warning(ex, "RealDebuffs: the folder could not be opened."); return "The folder could not be opened: " + ex.GetBaseException().Message; }
    }

    public void Forget(Slot slot)
    {
        try { File.Delete(Path.Combine(Folder, slot.File)); }
        catch (Exception ex) { log.Warning(ex, "RealDebuffs: the saved pose could not be deleted."); }
    }

    /// What became of it, for the window.
    public string Save(Slot slot, string name)
    {
        name = Clean(name); if (name.Length == 0) name = slot.Name;
        if (name != slot.Name && Slots.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && s != slot || s != slot && string.Equals(Saved(s), name, StringComparison.OrdinalIgnoreCase)))
            return $"Not saved: there is another pose called \"{name}\".";
        try { return Write(slot, name); }
        catch (Exception ex) { log.Warning(ex, "RealDebuffs: the pose could not be saved."); return "Not saved: " + ex.GetBaseException().Message; }
    }

    string Write(Slot slot, string rename)
    {
        nint address = objects.LocalPlayer?.Address ?? 0;
        if (address == 0) return "Not saved: no character found.";
        DrawObject* draw = ((GameObjectStruct*)address)->DrawObject;
        if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase) return "Not saved: the character is not drawn.";
        var skeleton = ((CharacterBase*)draw)->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount == 0) return "Not saved: the character has no skeleton.";
        HavokPose* pose = null;
        for (int k = 0; k < 4 && pose == null; k++)
        {
            HavokPose* candidate = skeleton->PartialSkeletons[0].GetHavokPose(k);
            if (BodyPoser.Usable(candidate) && candidate->ModelInSync != 0) pose = candidate;
        }
        if (pose == null) return "Not saved: the pose could not be read. Try again.";

        int count = pose->Skeleton->Bones.Length;
        var bones = new List<object>(count); var joint = new Dictionary<string, Vector3>();
        for (int i = 0; i < count; i++)
        {
            Vector3 at = BodyPoser.At(pose->ModelPose.Data[i]); Quaternion turn = BodyPoser.Turn(pose->ModelPose.Data[i]);
            if (!TentaclePoseMath.IsFinite(at) || !BodyPoser.Reference(pose, i, count, out Vector3 bindAt, out Quaternion bindTurn)) return "Not saved: the skeleton could not be read.";
            joint.TryAdd(pose->Skeleton->Bones[i].Name.String ?? "", at);
            bones.Add(new { name = pose->Skeleton->Bones[i].Name.String ?? "", parent = (int)pose->Skeleton->ParentIndices[i], at = V(at), turn = Q(turn), bindAt = V(bindAt), bindTurn = Q(bindTurn) });
        }
        Directory.CreateDirectory(Folder);
        // nothing about who it is
        File.WriteAllText(Path.Combine(Folder, slot.File), JsonSerializer.Serialize(new { version = 1, list = slot.List, index = slot.Index, name = slot.Name, rename, turn = Q((Quaternion)draw->Rotation), bones }));
        string Bend(string top, string mid, string end)
            => joint.TryGetValue(top, out var a) && joint.TryGetValue(mid, out var b) && joint.TryGetValue(end, out var c)
                ? $"{Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(b - a), Vector3.Normalize(c - b)), -1f, 1f)) * 180f / PI:F0}" : "?";
        return $"Saved for \"{slot.Name}\"{(rename != slot.Name ? $", to be called \"{rename}\"" : "")}. Read: elbows bent {Bend("j_ude_a_l", "j_ude_b_l", "j_te_l")} (left) and {Bend("j_ude_a_r", "j_ude_b_r", "j_te_r")} degrees, "
            + $"knees {Bend("j_asi_a_l", "j_asi_c_l", "j_asi_d_l")} (left) and {Bend("j_asi_a_r", "j_asi_c_r", "j_asi_d_r")}. If that is not how you posed, it was the animation that was read.";
    }

    static float[] V(Vector3 v) => [v.X, v.Y, v.Z];
    static float[] Q(Quaternion q) => [q.X, q.Y, q.Z, q.W];
}
