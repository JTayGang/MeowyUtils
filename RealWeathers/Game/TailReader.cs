using System.Diagnostics.CodeAnalysis;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;

namespace RealWeathers.Game;

/// Where the character's tail hangs and how high their knees are, from the bones of their model. Strictly read-only; the way RealDebuffs' BodySampler reads them.
internal sealed unsafe class TailReader
{
    const int ScaleFactor1Offset = 0x2A0, ScaleFactor2Offset = 0x2A4;   // CharacterBase, private in ClientStructs
    /// A tail's thickness with its fur, in a model of scale 1.
    const float Girth = 0.16f;
    /// For so many frames the last tail stands in when the bones cannot be read, as between two animations.
    const int Patience = 30;

    static readonly string[] Names = ["n_sippo_a", "n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e", "j_asi_c_l", "j_asi_d_l"];
    readonly int[] _bone = new int[Names.Length];
    readonly Vector3[] _at = new Vector3[Names.Length];
    readonly Vector4[] _kept = new Vector4[WorldView.MostTail];
    int _keptPoints, _missed;
    Vector3 _was; float _slack;
    nint _mapped;
    int _mappedCount;

    [SuppressMessage("Design", "CA1031", Justification = "Without bones the weather goes on, only the tail may get snow on it.")]
    public void Read(nint character, WorldView view)
    {
        bool read = false;
        try { read = character != 0 && Bones((GameObjectStruct*)character, view); } catch (Exception) { }
        if (read) _missed = 0;
        else if (character == 0 || ++_missed > Patience) _keptPoints = 0;
        // the picture may be a frame older than the bones: wider by how far that is when they run, and slow to shrink, or it would pulse
        float moved = Vector3.Distance(view.Root, _was); _was = view.Root;
        _slack = Max(moved < 1f ? Min(moved, 0.15f) : 0f, _slack * 0.92f);
        // kept against the root, so that a tail a few frames old still goes along
        view.TailPoints = _keptPoints;
        for (int i = 0; i < _keptPoints; i++) view.Tail[i] = _kept[i] + new Vector4(view.Root, _slack);
    }

    bool Bones(GameObjectStruct* obj, WorldView view)
    {
        DrawObject* draw = obj->DrawObject;
        if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase) return false;
        var body = (CharacterBase*)draw; Skeleton* skeleton = body->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount == 0) return false;
        HavokPose* pose = null;
        for (int slot = 0; slot < 4 && pose == null; slot++)
        {
            HavokPose* p = skeleton->PartialSkeletons[0].GetHavokPose(slot);
            if (p != null && p->Skeleton != null && p->ModelInSync != 0 && p->Skeleton->Bones.Data != null && p->ModelPose.Data != null && p->ModelPose.Length >= p->Skeleton->Bones.Length) pose = p;
        }
        if (pose == null) return false;
        int count = Math.Min(pose->Skeleton->Bones.Length, 2048);
        if (_mapped != (nint)pose->Skeleton || _mappedCount != count)
        {
            Array.Fill(_bone, -1);
            for (int i = 0; i < count; i++) if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name && Array.IndexOf(Names, name) is >= 0 and var k) _bone[k] = i;
            _mapped = (nint)pose->Skeleton; _mappedCount = count;
        }
        float factor = *(float*)((byte*)body + ScaleFactor1Offset) * *(float*)((byte*)body + ScaleFactor2Offset);
        if (!float.IsFinite(factor) || factor is <= 0.05f or > 8f) return false;
        Vector3 at = draw->Position, scale = (Vector3)draw->Scale * factor; Quaternion turn = draw->Rotation;
        for (int k = 0; k < Names.Length; k++)
        {
            if (_bone[k] < 0) { _at[k] = new(float.NaN); continue; }
            var t = pose->ModelPose.Data[_bone[k]].Translation;
            _at[k] = at + Vector3.Transform(new Vector3(t.X, t.Y, t.Z) * scale, turn);
            if (!float.IsFinite(_at[k].X + _at[k].Y + _at[k].Z) || Vector3.DistanceSquared(_at[k], view.Root) > 36f) return false;
        }
        // the shin is as long in every pose; the knee stands a little higher than it is long, for the foot under it
        float shin = Vector3.Distance(_at[5], _at[6]);
        view.Knee = shin is > 0.05f and < 1.5f ? Math.Clamp(shin * 1.2f, 0.15f, 1.2f) : 0.45f;
        int n = 0;
        for (int k = 0; k < 5 && !float.IsNaN(_at[k].X); k++) _kept[n++] = new(_at[k] - view.Root, Girth * Math.Clamp(scale.Y, 0.3f, 3f));
        // the fur goes on past the last bone
        if (n >= 2) { Vector4 tip = _kept[n - 1]; Vector3 on = tip.AsVector3() - _kept[n - 2].AsVector3(); float l = on.Length(); _kept[n++] = tip + new Vector4(l > 1e-4f ? on / l * Math.Clamp(l, 0.10f, 0.25f) : default, 0f); }
        _keptPoints = n >= 3 ? n : 0;
        return true;
    }
}
