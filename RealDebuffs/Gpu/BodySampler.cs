using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using RealDebuffs.Effects.Framework.Anatomy;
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
    readonly LimbReader _limbs;
    bool _measure;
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
            // the picture's own camera when it is known, and then the character where they stood in it
            bool own = ImageCamera.TryGet(out var camera, out Vector3 stood, out long step);
            if (control == null || !_view.SetCamera(own ? camera : control->ViewProjectionMatrix)) { Status = "No camera."; return null; }
            _character = character; _back = Vector3.Zero; _sinceSampled = 0; _pictured = null;
            if (character != 0)
            {
                // the live one is kept too, as the step that is being made: that is the picture's own camera's as often as not
                var live = SampleBody((GameObjectStruct*)character); long now = ImageCamera.Latest + 1; if (!own) step = now;
                if (_read) { var e = _trail.Put(now, character, live); if (_sinceLoose <= Idle) { e.Loose.AddRange(ReadLoose(character, live)); e.HasLoose = true; } if (_sinceWorn <= Idle) e.HasWorn = ReadWorn(character, ref e.Worn); }
                _pictured = _trail.Shown(own ? camera : control->ViewProjectionMatrix, _view.Eye, step, character, Age);
                if (_pictured is { } k) { _view.Body = k.Body; _back = k.Body.Root - live.Root; _view.Limbs = _limbs.Found; return _view; }
                _view.Body = live;
            }
            else _view.Body = null;
            if (own && _view.Body is { } b && Vector3.DistanceSquared(stood, b.Root) < 4f)
            {
                _back = stood - b.Root; b.Root = stood;
                for (int i = 0; i < b.J.Length; i++) b.J[i] += _back;
            }
            _view.Limbs = _limbs.Found;
            return _view;
        }
        catch (Exception ex) { Status = "World sampling failed: " + ex.Message; return null; }
    }

    const int Idle = 60;
    readonly BodyTrail _trail = new();
    BodyTrail.Entry? _pictured;                         // whom the view shows, when that is one that was kept
    bool _read;                                         // whether the last look at the skeleton gave one
    int _sinceSampled = Idle + 1, _sinceLoose = Idle + 1, _sinceWorn = Idle + 1;

    /// How many steps before the camera's the body in the picture is.
    public BodyAge Age { get; } = new();

    /// At every step of the game's logic, before the next begins: the character as the last one left them, for the picture that is drawn from it (ImageCamera). Only while somebody asks for them.
    /// What cannot be read is not kept, and Sample goes by the live ones.
    public void Keep(long step, nint character)
    {
        if (character == 0 || _sinceSampled > Idle) return;
        _sinceSampled++; _sinceLoose++; _sinceWorn++;
        try
        {
            var obj = (GameObjectStruct*)character;
            if (!ReadSkeleton(obj, obj->Position, obj->Rotation)) return;
            Status = "Skeleton read."; _good.CopyFrom(_pose); _haveGood = true;
            var k = _trail.Put(step, character, _pose);
            if (_sinceLoose <= Idle) { k.Loose.AddRange(ReadLoose(character, _pose)); k.HasLoose = true; }
            if (_sinceWorn <= Idle) k.HasWorn = ReadWorn(character, ref k.Worn);
        }
        catch (Exception ex) { Status = "The body could not be kept: " + ex.Message; }
    }

    IReadOnlyList<Vector4> Loose()
    {
        _sinceLoose = 0;
        if (_pictured is { HasLoose: true } k) return k.Loose;
        if (_view.Body is not { } b) { _loose.Clear(); return _loose; }
        ReadLoose(_character, b);
        if (_back != Vector3.Zero) for (int i = 0; i < _loose.Count; i++) _loose[i] += new Vector4(_back, 0f);
        return _loose;
    }

    /// The worn models' bones, of the same step as the body that is shown.
    WornPose? Worn()
    {
        _sinceWorn = 0;
        if (_pictured is { HasWorn: true } k) return k.Worn;
        if (_view.Body is not { FromBones: true } || !ReadWorn(_character, ref _worn)) return null;
        if (_back != Vector3.Zero) for (int i = 0; i < _worn!.Bones.Length; i++) _worn.Bones[i].Translation += _back;
        return _worn;
    }
    WornPose? _worn;
    readonly Dictionary<(nint, int), int[]> _carry = new(); WornMesh? _carryFor;      // for each bone of a skeleton, the mesh's

    bool ReadWorn(nint character, ref WornPose? into)
    {
        try
        {
            if (character == 0) return false;
            DrawObject* draw = ((GameObjectStruct*)character)->DrawObject;
            if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase) return false;
            CharacterBase* body = (CharacterBase*)draw; Skeleton* skeleton = body->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletons == null) return false;
            LookRound(body, skeleton);
            if (_limbs.Mesh is not { } mesh) return false;
            if (_carryFor != mesh || _carry.Count > 64) { _carryFor = mesh; _carry.Clear(); }
            if (into?.Mesh != mesh) into = new(mesh);
            float factor = *(float*)((byte*)body + ScaleFactor1Offset) * *(float*)((byte*)body + ScaleFactor2Offset);
            Matrix4x4 world = Matrix4x4.CreateScale((Vector3)draw->Scale * factor) * Matrix4x4.CreateFromQuaternion(draw->Rotation) * Matrix4x4.CreateTranslation(draw->Position);
            Span<bool> set = stackalloc bool[mesh.Bones.Length]; set.Clear(); int first = -1;
            for (int p = 0; p < Math.Min((int)skeleton->PartialSkeletonCount, 32); p++)
            {
                HavokPose* pose = Live(skeleton, p); if (pose == null) { if (p == 0) return false; continue; }
                int count = pose->Skeleton->Bones.Length;
                if (!_carry.TryGetValue(((nint)pose->Skeleton, p), out var here) || here.Length != count)
                {
                    here = new int[count]; for (int i = 0; i < count; i++) here[i] = pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name ? Array.IndexOf(mesh.Bones, name) : -1;
                    _carry[((nint)pose->Skeleton, p)] = here;
                }
                for (int i = 0; i < count; i++)
                {
                    int b = here[i]; if (b < 0 || set[b]) continue;      // one that two skeletons share is the body's
                    var t = pose->ModelPose.Data[i]; var m = mesh.Unpose[b] * Matrix4x4.CreateScale(t.Scale.X, t.Scale.Y, t.Scale.Z) * Matrix4x4.CreateFromQuaternion(Posing.BodyPoser.Turn(t)) * Matrix4x4.CreateTranslation(Posing.BodyPoser.At(t)) * world;
                    if (!float.IsFinite(m.M11 + m.M22 + m.M33 + m.M41 + m.M42 + m.M43)) continue;
                    into.Bones[b] = m; set[b] = true; if (first < 0) first = b;
                }
            }
            if (first < 0) return false;
            for (int b = 0; b < set.Length; b++) if (!set[b]) into.Bones[b] = into.Bones[first];
            return true;
        }
        catch (Exception ex) { Status = "The worn models' bones could not be read: " + ex.Message; return false; }
    }

    /// Has what is worn looked at anew whenever something begins to ask, and now and then after that.
    void LookRound(CharacterBase* body, Skeleton* skeleton)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_looseAt == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(_looseAt, now).TotalSeconds > 2.0) { _looseAt = now; _limbs.LookRound(body, () => Modelled(skeleton)); }
    }

    public BodySampler(LimbReader limbs) { _limbs = limbs; _view.Worn = Worn; _view.WornPending = () => _limbs.Reading; _view.Ground = GroundUnder; _view.MeasureLimbs = () => _measure = true; _view.Loose = Loose; }
    Vector3 _back;      // from where the character is by now to where the picture has them
    public string LimbStatus => _limbs.Status + "; outline: " + _limbs.OutlineStatus + "; skin mesh: " + _limbs.MeshStatus + $"; body: {(_pictured != null ? "kept" : "live")}, {Age.Status}";

    /// The collision floor under a point: from a little above a character's head down to a drop of a few yalms.
    static float? GroundUnder(Vector3 p)
    {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (framework == null) return null;
        var module = framework->BGCollisionModule;
        if (module == null || module->ShuttingDown) return null;
        FFXIVClientStructs.FFXIV.Common.Component.BGCollision.RaycastHit hit = default;
        Vector3 origin = p + new Vector3(0f, 2f, 0f), down = new(0f, -1f, 0f);
        int* flags = stackalloc int[] { 0x4000, 0, 0x4000, 0 };
        if (!module->RaycastMaterialFilter(&hit, &origin, &down, 5f, 1, flags)) return null;
        return float.IsFinite(hit.Point.Y) ? hit.Point.Y : null;
    }

    BodyPose SampleBody(GameObjectStruct* obj)
    {
        Vector3 root = obj->Position;
        float yaw = obj->Rotation;
        if (_read = ReadSkeleton(obj, root, yaw))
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

        if (_measure) { _measure = false; Measure(body, pose, count); }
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

    // hair, tail, ears and skirts: which bones they are, one skeleton after another, and where those are now
    nint _character;
    readonly List<Vector4> _loose = new();
    readonly Dictionary<nint, (float[] Girth, int[] Parent)> _kinds = new();
    Vector3[] _where = [];
    // which of the measured parts ride on which bones of each skeleton
    readonly Dictionary<(nint, int), (int Part, int Bone)[]> _placed = new();
    IReadOnlyList<OutlinePart>? _placedFor;

    long _looseAt;

    static HavokPose* Live(Skeleton* skeleton, int partial)
    {
        for (int slot = 0; slot < 4; slot++)
            if (skeleton->PartialSkeletons[partial].GetHavokPose(slot) is var pose && Posing.BodyPoser.Usable(pose) && pose->ModelInSync != 0) return pose;
        return null;
    }

    /// Every bone they have in the pose it was modelled in. Hair, face and the like are skeletons of their own, set on the body's by the bone they share.
    LimbReader.Figure? Modelled(Skeleton* skeleton)
    {
        var bones = new Dictionary<string, (Vector3 At, Quaternion Turn)>(StringComparer.Ordinal);
        HavokPose* main = Live(skeleton, 0);
        if (main == null) return null;
        for (int p = 0; p < Math.Min((int)skeleton->PartialSkeletonCount, 32); p++)
        {
            HavokPose* pose = Live(skeleton, p);
            if (pose == null) { if (p == 0) return null; continue; }
            int count = pose->Skeleton->Bones.Length; Vector3 shift = Vector3.Zero, about = Vector3.Zero; Quaternion turned = Quaternion.Identity;
            if (p > 0)
            {
                int on = skeleton->PartialSkeletons[p].ConnectedParentBoneIndex, own = skeleton->PartialSkeletons[p].ConnectedBoneIndex, all = main->Skeleton->Bones.Length;
                if ((uint)on >= (uint)all || (uint)own >= (uint)count || !Posing.BodyPoser.Reference(main, on, all, out shift, out var there) || !Posing.BodyPoser.Reference(pose, own, count, out about, out var here)) continue;
                turned = Quaternion.Normalize(there * Quaternion.Conjugate(here));
            }
            for (int i = 0; i < count; i++)
                if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name && !bones.ContainsKey(name) && Posing.BodyPoser.Reference(pose, i, count, out var at, out var turn))
                    bones[name] = (shift + Vector3.Transform(at - about, turned), Quaternion.Normalize(turned * turn));
        }
        // the same capsules the drawing uses, round the body as it was modelled
        var b = new BodyPose { FromBones = true };
        for (int j = 0; j < b.J.Length; j++)
        {
            string name = j is (int)Joint.KneeL or (int)Joint.KneeR ? Names[j].Replace("_c_", "_b_") : Names[j];
            if (!bones.TryGetValue(name, out var at)) return null;
            b.J[j] = at.At;
        }
        float tall = Vector3.Distance(b[Joint.Head], b[Joint.Neck]) + Vector3.Distance(b[Joint.Neck], b[Joint.Chest]) + Vector3.Distance(b[Joint.Chest], b[Joint.Pelvis])
                   + Vector3.Distance(b[Joint.Pelvis], b[Joint.KneeL]) + Vector3.Distance(b[Joint.KneeL], b[Joint.FootL]);
        b.Height = Math.Clamp(tall * 1.16f, 0.4f, 4f); b.J[(int)Joint.Head].Y += 0.045f + 0.015f * b.Height / 1.7f;
        var body = new Vector4[BodyPose.Capsules * 2]; b.Rig(body);
        return new(bones, b, body, 0.028f * b.Scale, b.Scale);
    }

    IReadOnlyList<Vector4> ReadLoose(nint character, BodyPose b)
    {
        _loose.Clear();
        try
        {
            if (character == 0 || !b.FromBones) return _loose;
            DrawObject* draw = ((GameObjectStruct*)character)->DrawObject;
            if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase) return _loose;
            CharacterBase* body = (CharacterBase*)draw; Skeleton* skeleton = body->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletons == null) return _loose;
            float factor = *(float*)((byte*)body + ScaleFactor1Offset) * *(float*)((byte*)body + ScaleFactor2Offset);
            Vector3 at = draw->Position, scale = (Vector3)draw->Scale * factor; Quaternion turn = draw->Rotation;
            if (_kinds.Count > 64) { _kinds.Clear(); _placed.Clear(); }
            LookRound(body, skeleton);
            if (_limbs.Outline is { } outline)
            {
                if (_placedFor != outline) { _placedFor = outline; _placed.Clear(); }
                for (int p = 0; p < Math.Min((int)skeleton->PartialSkeletonCount, 32); p++)
                {
                    HavokPose* pose = Live(skeleton, p);
                    if (pose == null) continue;
                    int count = pose->Skeleton->Bones.Length;
                    if (!_placed.TryGetValue(((nint)pose->Skeleton, p), out var here))
                    {
                        // a bone that two skeletons share is the body's
                        var names = new Dictionary<string, int>(StringComparer.Ordinal);
                        for (int i = 0; i < count; i++) if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name) names.TryAdd(name, i);
                        HavokPose* main = p > 0 ? Live(skeleton, 0) : null;
                        if (main != null) for (int i = 0; i < main->Skeleton->Bones.Length; i++) if (main->Skeleton->Bones[i].Name.String is { Length: > 0 } name) names.Remove(name);
                        var list = new List<(int, int)>();
                        for (int o = 0; o < outline.Count; o++) if (names.TryGetValue(outline[o].Bone, out int bone)) list.Add((o, bone));
                        _placed[((nint)pose->Skeleton, p)] = here = list.ToArray();
                    }
                    foreach (var (part, bone) in here)
                    {
                        if (bone >= count) continue;
                        var t = pose->ModelPose.Data[bone]; var stretch = Vector3.Abs(new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));
                        if (!float.IsFinite(stretch.X + stretch.Y + stretch.Z)) continue;
                        Outline.Place(outline[part], Posing.BodyPoser.At(t), Posing.BodyPoser.Turn(t), Vector3.Clamp(stretch, new(0.05f), new(6f)), at, turn, scale, out var a, out var z);
                        if (!float.IsFinite(a.X + a.Y + a.Z + a.W + z.X + z.Y + z.Z + z.W) || Vector3.DistanceSquared(new(a.X, a.Y, a.Z), b.Root) > 64f) continue;
                        _loose.Add(a); _loose.Add(z);
                    }
                }
                if (_loose.Count > 0) return _loose;
            }
            for (int p = 0; p < Math.Min((int)skeleton->PartialSkeletonCount, 32) && _loose.Count < LooseParts.Most * 2; p++)
            {
                HavokPose* pose = null;
                for (int slot = 0; slot < 4 && pose == null; slot++)
                    if (skeleton->PartialSkeletons[p].GetHavokPose(slot) is var candidate && Posing.BodyPoser.Usable(candidate) && candidate->ModelInSync != 0) pose = candidate;
                if (pose == null) continue;
                int count = pose->Skeleton->Bones.Length;
                if (!_kinds.TryGetValue((nint)pose->Skeleton, out var kind) || kind.Girth.Length != count)
                {
                    kind = (new float[count], new int[count]);
                    for (int i = 0; i < count; i++) { kind.Girth[i] = LooseParts.Girth(pose->Skeleton->Bones[i].Name.String); int up = pose->Skeleton->ParentIndices[i]; kind.Parent[i] = up >= 0 && up < count && up != i ? up : -1; }
                    _kinds[(nint)pose->Skeleton] = kind;
                }
                if (_where.Length < count) _where = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    if (kind.Girth[i] <= 0f) continue;
                    var t = pose->ModelPose.Data[i].Translation; Vector3 w = at + Vector3.Transform(new Vector3(t.X, t.Y, t.Z) * scale, turn);
                    _where[i] = float.IsFinite(w.X + w.Y + w.Z) && Vector3.DistanceSquared(w, b.Root) < 36f ? w : new(float.NaN);
                }
                LooseParts.Add(_loose, kind.Girth, kind.Parent, _where.AsSpan(0, count), b.Scale);
            }
        }
        catch (Exception ex) { Status = "Hair and tail could not be read: " + ex.Message; _loose.Clear(); }
        return _loose;
    }

    /// Notes how long the forearms and shins were modelled and what has been made of them since, and has them measured.
    void Measure(CharacterBase* body, HavokPose* pose, int count)
    {
        var length = new float[LimbGauge.Limbs]; var girth = new float[LimbGauge.Limbs];
        for (int i = 0; i < length.Length; i++)
        {
            // elbow to wrist, and calf to ankle (indices into Names)
            int upper = _bone[(i < 2 ? 6 : 10) + (i & 1)], lower = _bone[(i < 2 ? 8 : 12) + (i & 1)];
            if (upper < 0 || lower < 0 || upper >= count || lower >= count
                || !Posing.BodyPoser.Reference(pose, upper, count, out Vector3 a, out _) || !Posing.BodyPoser.Reference(pose, lower, count, out Vector3 b, out _)) return;
            length[i] = Vector3.Distance(a, b);
            var from = pose->ModelPose.Data[upper]; var to = pose->ModelPose.Data[lower];
            // the profile already grows with the limb's length: what is left is how much thicker than longer a bone was scaled (Customize+)
            float now = Vector3.Distance(new(from.Translation.X, from.Translation.Y, from.Translation.Z), new(to.Translation.X, to.Translation.Y, to.Translation.Z));
            float thick = Sqrt(Abs(from.Scale.Y * from.Scale.Z)) * length[i] / Max(now, 1e-3f);
            girth[i] = float.IsFinite(thick) ? Math.Clamp(thick, 0.5f, 2f) : 1f;
            if (Abs(girth[i] - 1f) < 0.02f) girth[i] = 1f;
        }
        _limbs.Look(body, length, girth);
    }

    bool Fail(string why) { Status = why; return false; }
}
