using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using ControlStruct = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace RealDebuffs.Gpu;

/// Fills a WorldView from the game once a frame: the camera that matches the depth image, and the local character's joints.
/// Strictly read-only. The pose method (ModelPose while in sync, DrawObject transform times the two CharacterBase scale
/// factors) is the one FPSBooster's LivePose readers use; an unreadable or implausible skeleton falls back to the last good
/// pose, then to a plain standing figure at the character's position.
internal sealed unsafe class BodySampler
{
    const int ScaleFactor1Offset = 0x2A0, ScaleFactor2Offset = 0x2A4;   // CharacterBase, private in ClientStructs

    static readonly string[] Names =
    {
        "j_kao", "j_kubi", "j_sebo_c", "j_kosi",
        "j_ude_a_l", "j_ude_a_r", "j_ude_b_l", "j_ude_b_r", "j_te_l", "j_te_r",
        "j_asi_c_l", "j_asi_c_r", "j_asi_d_l", "j_asi_d_r",   // in Joint order
        "j_asi_b_l", "j_asi_b_r",                             // the other knee candidate
    };

    readonly WorldView _view = new();
    readonly BodyPose _pose = new(), _good = new();
    readonly int[] _bone = new int[Names.Length];
    readonly Vector3[] _at = new Vector3[Names.Length];
    nint _mapped;
    int _mappedCount;
    bool _haveGood;

    /// For '/realdebuffs gpu'.
    public string Status { get; private set; } = "Not used yet.";

    public WorldView? Sample(nint character)
    {
        try
        {
            ControlStruct* control = ControlStruct.Instance();
            if (control == null || !_view.SetCamera(control->ViewProjectionMatrix)) { Status = "No camera."; return null; }
            _view.Body = character == 0 ? null : SampleBody((GameObjectStruct*)character);
            return _view;
        }
        catch (Exception ex) { Status = "World sampling failed: " + ex.Message; return null; }
    }

    BodyPose SampleBody(GameObjectStruct* obj)
    {
        Vector3 root = obj->Position;
        float yaw = obj->Rotation;
        if (ReadSkeleton(obj, root, yaw))
        {
            _good.CopyFrom(_pose); _haveGood = true;
            Status = "Skeleton read.";
            return _pose;
        }
        if (_haveGood)
        {
            // carry the last good pose along with the character
            Vector3 shift = root - _good.Root;
            _pose.CopyFrom(_good);
            _pose.Root = root; _pose.Yaw = yaw;
            for (int i = 0; i < _pose.J.Length; i++) _pose.J[i] += shift;
            return _pose;
        }
        _pose.SetStanding(root, yaw, 1.7f);
        return _pose;
    }

    bool ReadSkeleton(GameObjectStruct* obj, Vector3 root, float yaw)
    {
        DrawObject* draw = obj->DrawObject;
        if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase) return Fail("No character model.");
        CharacterBase* body = (CharacterBase*)draw;
        Skeleton* skeleton = body->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount == 0) return Fail("No skeleton.");

        HavokPose* pose = null;
        for (int slot = 0; slot < 4; slot++)
        {
            HavokPose* candidate = skeleton->PartialSkeletons[0].GetHavokPose(slot);
            if (candidate == null || candidate->Skeleton == null || candidate->ModelInSync == 0) continue;
            if (candidate->Skeleton->Bones.Data == null || candidate->ModelPose.Data == null) continue;
            if (candidate->ModelPose.Length < candidate->Skeleton->Bones.Length) continue;
            pose = candidate;
            break;
        }
        if (pose == null) return Fail("Pose not in sync.");

        int count = Math.Min(pose->Skeleton->Bones.Length, 2048);
        if (_mapped != (nint)pose->Skeleton || _mappedCount != count)
        {
            Array.Fill(_bone, -1);
            for (int i = 0; i < count; i++)
            {
                string? name = pose->Skeleton->Bones[i].Name.String;
                int k = name == null ? -1 : Array.IndexOf(Names, name);
                if (k >= 0) _bone[k] = i;
            }
            _mapped = (nint)pose->Skeleton;
            _mappedCount = count;
        }

        float factor = *(float*)((byte*)body + ScaleFactor1Offset) * *(float*)((byte*)body + ScaleFactor2Offset);
        if (!float.IsFinite(factor) || factor <= 0.05f || factor > 8f) return Fail("Implausible model scale.");
        Vector3 at = draw->Position;
        Quaternion turn = draw->Rotation;
        Vector3 scale = (Vector3)draw->Scale * factor;

        for (int k = 0; k < Names.Length; k++)
        {
            int i = _bone[k];
            if (i < 0 || i >= count)
            {
                if (k is 10 or 11 or 14 or 15) { _at[k] = new(float.NaN); continue; }   // either knee bone will do
                return Fail("Not a humanoid skeleton.");
            }
            var t = pose->ModelPose.Data[i].Translation;
            Vector3 w = at + Vector3.Transform(new Vector3(t.X, t.Y, t.Z) * scale, turn);
            if (!float.IsFinite(w.X + w.Y + w.Z) || Vector3.DistanceSquared(w, root) > 36f) return Fail("Implausible bone position.");
            _at[k] = w;
        }

        for (int k = 0; k <= (int)Joint.FootR; k++) _pose.J[k] = _at[k];
        // the knee is whichever of the b and c bones sits nearer the middle of the leg (b can be a thigh helper)
        for (int side = 0; side < 2; side++)
        {
            Vector3 foot = _at[(int)Joint.FootL + side], c = _at[10 + side], b = _at[14 + side];
            Vector3 hipish = _at[(int)Joint.Pelvis];
            float Off(Vector3 p) => float.IsNaN(p.X) ? float.MaxValue : Abs(Vector3.Distance(p, hipish) - Vector3.Distance(p, foot));
            float ob = Off(b), oc = Off(c);
            if (ob == float.MaxValue && oc == float.MaxValue) return Fail("No knee bone.");
            _pose.J[(int)Joint.KneeL + side] = ob <= oc ? b : c;
        }

        Vector3 head = _pose[Joint.Head], neck = _pose[Joint.Neck];
        // bone lengths do not change with animation, so they give the height whatever the stance
        float tall = Vector3.Distance(head, neck) + Vector3.Distance(neck, _pose[Joint.Chest]) + Vector3.Distance(_pose[Joint.Chest], _pose[Joint.Pelvis])
                   + Vector3.Distance(_pose[Joint.Pelvis], _pose[Joint.KneeL]) + Vector3.Distance(_pose[Joint.KneeL], _pose[Joint.FootL]);
        float height = Math.Clamp(tall * 1.16f, 0.6f, 4f);
        Vector3 up = head - neck;
        up = up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitY;
        _pose[Joint.Head] = head + up * (0.045f + 0.015f * height / 1.7f);   // j_kao is the base of the skull

        _pose.Root = root; _pose.Yaw = yaw; _pose.Height = height; _pose.FromBones = true;
        return true;
    }

    bool Fail(string why) { Status = why; return false; }
}
