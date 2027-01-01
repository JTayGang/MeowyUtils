using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using RealDebuffs.Effects.Framework.Anatomy;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HavokPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using Skeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace RealDebuffs.Posing;

/// Draws the local character hauled about by whatever an effect says is holding it (EffectScene.Hold). Runs after the game has posed the
/// character, changes only the pose that is drawn on this PC, and undoes every change before the next frame: position, movement, hitbox
/// and what other players see stay the game's. The hook is installed the first time something takes hold; any fault turns it off for the session.
/// From FPSBooster's Tentacle Grab lab.
internal sealed unsafe class BodyPoser : IDisposable
{
    const string RenderSignature = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    /// The one function that calls the one above, from its first byte. It does nothing before that call but look up an argument for it.
    const string CallerSignature = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 ?? 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B D0 48 8B CB E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    const int MostTries = 6;
    const double RetrySeconds = 5;
    const int ScaleFactor1Offset = 0x2A0, ScaleFactor2Offset = 0x2A4;   // CharacterBase, private in ClientStructs
    const int MaxBones = 2048, MaxPartials = 32;

    delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);
    delegate nint CallerDelegate(nint a1);
    readonly record struct Written(nint Pose, hkQsTransformf Base, hkQsTransformf Result);

    readonly IObjectTable _objects;
    readonly IGameInteropProvider _interop;
    readonly ISigScanner _scanner;
    readonly IPluginLog _log;
    readonly object _gate = new();
    Hook<RenderDelegate>? _hook;
    Hook<CallerDelegate>? _outer;     // instead of _hook, never as well as it
    bool _faulted, _disposed;
    int _tries;
    long _triedAt;

    // what is asked for, handed over under _askGate; the hook may run on another thread
    readonly object _askGate = new();
    readonly BodyHold _asked = new(), _hold = new();
    long _askedAt;

    readonly HauledBody _body = new();
    readonly Dictionary<(int Partial, int Bone), Written> _journal = new();
    readonly Dictionary<string, int> _bones = new(StringComparer.OrdinalIgnoreCase);
    TentacleModelPose? _animated, _work;
    hkQsTransformf[] _scratch = new hkQsTransformf[256];
    nint _character, _skeleton, _boneData;
    string? _useless;   // why this skeleton cannot be posed
    long _lastTicks;

    readonly PoseShareSchedule _schedule = new();
    string?[] _names = [];
    /// Where the models the character wears come from once they are read (LimbReader), for how thick they are all over.
    public Func<IReadOnlyList<ModelVertex>?>? Worn { get; set; }
    TentacleModelPose? _bind;
    Vector3[] _scales = [];
    volatile Dressed? _dressed; volatile bool _dressing;
    sealed record Dressed(nint Skeleton, SkinShape Skin);
    volatile string _skin = "rounded";

    /// Measures the skin on a worker when there is something new to measure, and puts it on.
    void Dress(HavokPose* pose, int count)
    {
        if (_scales.Length != count) _scales = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            var s = pose->ModelPose.Data[i].Scale; var v = Vector3.Abs(new Vector3(s.X, s.Y, s.Z));
            _scales[i] = TentaclePoseMath.IsFinite(v) ? Vector3.Clamp(v, new Vector3(0.3f), new Vector3(3f)) : Vector3.One;
        }
        _body.BoneScales = _scales;
        if (_dressed is { } ready) { _dressed = null; if (ready.Skeleton == _boneData) _body.Skin = ready.Skin; }
        if (_dressing || _bind == null || _body.Skin == null || Worn?.Invoke() is not { Count: > 0 } worn) return;
        nint skeleton = _boneData; TentacleModelPose bind = _bind; var bones = new Dictionary<string, int>(_bones, StringComparer.OrdinalIgnoreCase);
        _dressing = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                int Find(string n) => bones.TryGetValue(n, out int i) ? i : -1;
                var skin = SkinShape.Worn(SkinShape.Rounded(bind, Find), bind, worn, Find);
                _dressed = new Dressed(skeleton, skin); _skin = $"measured {skin.MeasuredBones} bones";
            }
            catch (Exception ex) { _skin = "rounded, measuring failed: " + ex.Message; _log.Warning(ex, "RealDebuffs: the character's skin could not be measured; rounded shapes are used."); }
            finally { _dressing = false; }
        });
    }
    public string SkinStatus => _skin;
    volatile bool _share;
    volatile string? _shared;
    /// Copy the pose for others to see (Shared); PoseShare passes it on.
    public bool Share { set => _share = value; }
    public string? Shared => _shared;
    volatile bool _aloft;
    /// The character is drawn off their feet, or falling, or getting up.
    public bool Aloft => _aloft && !_faulted;

    public string Status { get; private set; } = "not used yet";

    public BodyPoser(IObjectTable objects, IGameInteropProvider interop, ISigScanner scanner, IPluginLog log)
    {
        _objects = objects; _interop = interop; _scanner = scanner; _log = log;
    }

    /// Once a frame: what has hold of the character now. Null or an empty hold lets go.
    public void Set(BodyHold? hold)
    {
        lock (_askGate)
        {
            if (hold is { Poses: true }) _asked.CopyFrom(hold); else _asked.Clear();
            _askedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        if (hold is { Poses: true }) Ready();
    }

    void Ready()
    {
        if (_hook == null && _outer == null && !_faulted && !_disposed && _tries < MostTries
            && (_tries == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(_triedAt).TotalSeconds > RetrySeconds)) Install();
    }

    // what is only being looked at (PosePreview): handed over like the hold, and in its place
    Posture? _look; HoldTake _lookTake; int _lookMask, _lookChoice; long _lookAt;
    Posture? _looking; float _looked;
    /// Seconds a posture takes to be reached and settled in, and how many of them pass in one frame until then.
    const float Reached = 7f, Hurry = 0.2f;

    /// For as long as this is called every frame the character is shown held in this posture, whatever else has hold of them. Never shared.
    public void Preview(Posture way, HoldTake take, int mask, int choice)
    {
        lock (_askGate) { _look = way; _lookTake = take; _lookMask = mask; _lookChoice = choice; _lookAt = System.Diagnostics.Stopwatch.GetTimestamp(); }
        Ready();
    }

    /// The posture being looked at takes the place of what holds the character; whenever that changes the body starts afresh.
    void Look()
    {
        Posture? now = _look != null && System.Diagnostics.Stopwatch.GetElapsedTime(_lookAt).TotalSeconds < 0.15 ? _look : null;
        if (now != _looking) { _body.Drop(); _looking = _body.Shown = now; _looked = 0f; }
        if (now == null) return;
        _hold.Clear(); _hold.Choice = _lookChoice; _hold.Take = _looked < 0.5f ? HoldTake.Haul : _lookTake;
        for (int i = 0; i < _hold.Limbs.Length; i++) if ((_lookMask >> i & 1) != 0) _hold.Limbs[i].Held = true;
    }

    /// Another posing plugin may have hooked the same function first. Dalamud then hooks that plugin's jump, wherever in memory it lies, and there
    /// may be no room left near it ("Unable to find memory location to fit MemoryBuffer"). The caller has no such jump, so it is tried next.
    void Install()
    {
        _tries++; _triedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Exception? first = null;
        try
        {
            _hook = _interop.HookFromAddress<RenderDelegate>(_scanner.ScanText(RenderSignature), OnRender);
            _hook.Enable();
            Status = "installed";
            return;
        }
        catch (Exception ex) { first = ex; try { _hook?.Dispose(); } catch { } _hook = null; }
        try
        {
            _outer = _interop.HookFromAddress<CallerDelegate>(_scanner.ScanText(CallerSignature), OnCaller);
            _outer.Enable();
            Status = "installed, one call further out";
            _log.Information("RealDebuffs: the usual place to pose the character was taken (" + first.GetBaseException().Message + "); using the one before it.");
        }
        catch (Exception ex)
        {
            try { _outer?.Dispose(); } catch { }
            _outer = null;
            Status = (_tries < MostTries ? "not possible yet, will try again: " : "not possible; restarting the game may help: ") + first.GetBaseException().Message + " / " + ex.GetBaseException().Message;
            if (_tries is 1 or MostTries) _log.Warning(first, "RealDebuffs: the character cannot be posed; effects will not pull at it. " + Status);
        }
    }

    nint OnRender(nint a1, nint a2, nint a3, int a4)
    {
        lock (_gate)
        {
            if (_hook is not { } hook) return 0;
            Guarded();
            return hook.Original(a1, a2, a3, a4);
        }
    }

    nint OnCaller(nint a1)
    {
        lock (_gate)
        {
            if (_outer is not { } hook) return 0;
            Guarded();
            return hook.Original(a1);
        }
    }

    void Guarded()
    {
        if (_faulted || _disposed) return;
        try { Pose(); }
        catch (Exception ex)
        {
            _faulted = true; _shared = null;
            try { if (Current(out _, out var s)) Undo(s); } catch { }
            _journal.Clear();
            Status = "stopped: " + ex.GetBaseException().Message;
            _log.Warning(ex, "RealDebuffs: posing the character failed and is off for this session.");
            try { _hook?.Disable(); _outer?.Disable(); } catch { }
        }
    }

    /// The local character's model and skeleton. Everything remembered about another one is dropped, never written back.
    bool Current(out CharacterBase* body, out Skeleton* skeleton)
    {
        body = null; skeleton = null;
        var player = _objects.LocalPlayer;
        if (player != null && player.Address != 0)
        {
            DrawObject* draw = ((GameObjectStruct*)player.Address)->DrawObject;
            if (draw != null && draw->GetObjectType() == ObjectType.CharacterBase)
            {
                body = (CharacterBase*)draw;
                skeleton = body->Skeleton;
            }
        }
        bool there = skeleton != null && skeleton->PartialSkeletons != null && skeleton->PartialSkeletonCount > 0;
        if (!there || _character != (nint)body || _skeleton != (nint)skeleton)
        {
            _journal.Clear(); _body.Reset(); _bones.Clear();
            _animated = null; _boneData = 0; _useless = null;
            _schedule.Reset(); _shared = null; _aloft = false;
            _character = there ? (nint)body : 0; _skeleton = there ? (nint)skeleton : 0;
        }
        return there;
    }

    void Pose()
    {
        if (!Current(out var character, out var skeleton)) return;
        Undo(skeleton);

        lock (_askGate)
        {
            // an effect that stopped reporting (the plugin's drawing is off) holds nothing
            bool stale = System.Diagnostics.Stopwatch.GetElapsedTime(_askedAt).TotalSeconds > 0.3;
            if (stale) _hold.Clear(); else _hold.CopyFrom(_asked);
            Look();
        }
        if (!_hold.Poses && !_body.Active) { _lastTicks = 0; _schedule.Reset(); _shared = null; _aloft = false; return; }

        HavokPose* pose = null;
        for (int slot = 0; slot < 4 && pose == null; slot++)
        {
            HavokPose* candidate = skeleton->PartialSkeletons[0].GetHavokPose(slot);
            if (Usable(candidate) && candidate->ModelInSync != 0) pose = candidate;
        }
        if (pose == null || !ModelToWorld(character, out Vector3 root, out Quaternion rotation, out Vector3 scale)) return;
        int count = pose->Skeleton->Bones.Length;
        if (_animated == null || _boneData != (nint)pose->Skeleton || _animated.Count != count) { if (!Learn(pose, count)) return; }
        else if (_useless != null) return;

        Read(pose, _animated!);
        _work ??= _animated!.Clone();
        Dress(pose, count);
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _lastTicks == 0 ? 1f / 60f : Math.Clamp((float)System.Diagnostics.Stopwatch.GetElapsedTime(_lastTicks, now).TotalSeconds, 0f, 0.05f);
        _lastTicks = now;
        float feet = _objects.LocalPlayer!.Position.Y, ground = Abs(root.Y - feet) <= 0.75f ? feet : root.Y;   // a heel offset draws the model higher than it stands
        if (_looking != null)
        {
            // pulled at from round about, as by any effect; and quickly got into
            for (int i = 0; i < _hold.Limbs.Length; i++)
                if (_hold.Limbs[i].Held) { var way = new Vector3(Cos(i * 1.57f + 0.8f), 0f, Sin(i * 1.57f + 0.8f)); _hold.Limbs[i] = new LimbPull { Held = true, Root = root + way * 2.4f, Pull = way * 0.12f }; }
            for (float left = _looked < Reached ? Hurry : 0f; left > 0f; left -= 1f / 60f)
            {
                _looked += 1f / 60f; if (_looked >= 0.5f) lock (_askGate) _hold.Take = _lookTake;
                _body.Step(1f / 60f, _animated!, _work, _hold, root, rotation, scale, ground);
            }
        }
        if (!_body.Step(dt, _animated!, _work, _hold, root, rotation, scale, ground)) { _aloft = false; return; }
        _aloft = _body.Aloft && _looking == null;
        Write(pose, _work);
        Follow(skeleton, _animated!, _work);
        // only what is worth showing: lifted or held down, not every tug at an arm
        if (_share && _looking == null) _schedule.Tick(dt, PoseShare.Interval, _body.Lift > 0.02f && !_body.Releasing, _body.Settled, false, _body.Settled, _animated!, _work, _names);
        else _schedule.Reset();
        _shared = _schedule.Current;
    }

    bool Learn(HavokPose* pose, int count)
    {
        _boneData = (nint)pose->Skeleton; _useless = null; _work = null; _bones.Clear();
        var parents = new int[count];
        _names = new string?[count];
        for (int i = 0; i < count; i++)
        {
            parents[i] = pose->Skeleton->ParentIndices[i];
            if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name) { _names[i] = name; _bones.TryAdd(name, i); }
        }
        _animated = new TentacleModelPose(count, parents);
        Read(pose, _animated);
        // joint axes come from the pose the skeleton was modelled in, not from whatever it is playing
        TentacleModelPose bind = _animated.Clone();
        for (int i = 0; i < count; i++)
            if (Reference(pose, i, count, out Vector3 at, out Quaternion turn)) { bind.Position[i] = at; bind.Rotation[i] = turn; }
        _bind = bind; _skin = "rounded";
        _useless = _body.Learn(_animated, bind, n => _bones.TryGetValue(n, out int i) ? i : -1);
        Status = _useless == null ? "running" : "this skeleton cannot be posed: " + _useless;
        if (_useless != null) _log.Information("RealDebuffs: " + Status);
        return _useless == null;
    }

    internal static bool Usable(HavokPose* pose) => pose != null && pose->Skeleton != null && pose->Skeleton->Bones.Data != null
        && pose->Skeleton->Bones.Length is > 0 and <= MaxBones && pose->Skeleton->ParentIndices.Data != null
        && pose->Skeleton->ParentIndices.Length >= pose->Skeleton->Bones.Length
        && pose->ModelPose.Data != null && pose->ModelPose.Length >= pose->Skeleton->Bones.Length;

    static bool ModelToWorld(CharacterBase* character, out Vector3 root, out Quaternion rotation, out Vector3 scale)
    {
        DrawObject* draw = (DrawObject*)character;
        root = draw->Position; rotation = draw->Rotation;
        float factor = *(float*)((byte*)character + ScaleFactor1Offset) * *(float*)((byte*)character + ScaleFactor2Offset);
        scale = (Vector3)draw->Scale * factor;
        return factor is > 0f and <= 8f && TentaclePoseMath.IsFinite(root) && TentaclePoseMath.IsFinite(rotation) && TentaclePoseMath.IsFinite(scale)
            && scale.X > 1e-4f && scale.Y > 1e-4f && scale.Z > 1e-4f;
    }

    internal static Vector3 At(in hkQsTransformf t) => new(t.Translation.X, t.Translation.Y, t.Translation.Z);
    internal static Quaternion Turn(in hkQsTransformf t)
    {
        var q = new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W);
        return TentaclePoseMath.IsFinite(q) && q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    static void Read(HavokPose* pose, TentacleModelPose into)
    {
        for (int i = 0; i < into.Count; i++) { into.Position[i] = At(pose->ModelPose.Data[i]); into.Rotation[i] = Turn(pose->ModelPose.Data[i]); }
        into.ClearDirty();
    }

    /// A bone in the pose the skeleton was modelled in, model space.
    internal static bool Reference(HavokPose* pose, int bone, int count, out Vector3 at, out Quaternion turn)
    {
        at = Vector3.Zero; turn = Quaternion.Identity;
        var reference = pose->Skeleton->ReferencePose;
        if (reference.Data == null || reference.Length < count) return false;
        Span<int> chain = stackalloc int[128];
        int depth = 0;
        for (int b = bone; b >= 0; b = pose->Skeleton->ParentIndices[b]) { if (b >= count || depth == chain.Length) return false; chain[depth++] = b; }
        Vector3 scale = Vector3.One;
        while (depth-- > 0)
        {
            hkQsTransformf local = reference.Data[chain[depth]];
            at += Vector3.Transform(At(local) * scale, turn);
            turn = Quaternion.Normalize(turn * Turn(local));
            scale *= new Vector3(local.Scale.X, local.Scale.Y, local.Scale.Z);
        }
        return TentaclePoseMath.IsFinite(at) && TentaclePoseMath.IsFinite(turn);
    }

    void Write(HavokPose* pose, TentacleModelPose work)
    {
        // all or nothing: one bad number and the frame is left to the animation
        for (int i = 0; i < work.Count; i++)
            if (work.Dirty[i] && !(TentaclePoseMath.IsFinite(work.Position[i]) && TentaclePoseMath.IsFinite(work.Rotation[i]))) return;
        for (int i = 0; i < work.Count; i++) if (work.Dirty[i]) Put(pose, 0, i, pose->ModelPose.Data[i], work.Position[i], work.Rotation[i]);
    }

    void Put(HavokPose* pose, int partial, int bone, hkQsTransformf before, Vector3 at, Quaternion turn)
    {
        hkQsTransformf* target = pose->AccessBoneModelSpace(bone, HavokPose.PropagateOrNot.DontPropagate);
        if (target == null) return;
        hkQsTransformf after = before;
        turn = Quaternion.Normalize(turn);
        after.Translation.X = at.X; after.Translation.Y = at.Y; after.Translation.Z = at.Z;
        after.Rotation.X = turn.X; after.Rotation.Y = turn.Y; after.Rotation.Z = turn.Z; after.Rotation.W = turn.W;
        *target = after;
        _journal[(partial, bone)] = new Written((nint)pose, before, after);
    }

    /// Face, hair, ears and hats are skeletons of their own hung on the body's bones; the game has already placed them, so they are carried along.
    void Follow(Skeleton* skeleton, TentacleModelPose was, TentacleModelPose now)
    {
        for (int p = 1; p < skeleton->PartialSkeletonCount && p < MaxPartials; p++)
        {
            int on = skeleton->PartialSkeletons[p].ConnectedParentBoneIndex;
            HavokPose* hung = skeleton->PartialSkeletons[p].GetHavokPose(0);
            if ((uint)on >= (uint)now.Count || !now.Dirty[on] || !Usable(hung) || hung->ModelInSync == 0) continue;
            int count = hung->Skeleton->Bones.Length;
            if (_scratch.Length < count) _scratch = new hkQsTransformf[count];
            for (int i = 0; i < count; i++) _scratch[i] = hung->ModelPose.Data[i];   // all of it first: a written parent must not change what a child reads
            for (int i = 0; i < count; i++)
            {
                Vector3 at = At(_scratch[i]); Quaternion turn = Turn(_scratch[i]);
                TentacleRagdollRig.Follow(was.Position[on], was.Rotation[on], now.Position[on], now.Rotation[on], ref at, ref turn);
                _body.Statue.Seize(p * MaxBones + i, now.Position[on], now.Rotation[on], ref at, ref turn);
                if (TentaclePoseMath.IsFinite(at) && TentaclePoseMath.IsFinite(turn)) Put(hung, p, i, _scratch[i], at, turn);
            }
        }
    }

    /// Puts back every bone written last frame that the game has not already posed anew.
    void Undo(Skeleton* skeleton)
    {
        if (_journal.Count == 0) return;
        foreach (var ((partial, bone), w) in _journal)
        {
            if (partial >= skeleton->PartialSkeletonCount) continue;
            for (int slot = 0; slot < 4; slot++)
            {
                HavokPose* pose = skeleton->PartialSkeletons[partial].GetHavokPose(slot);
                if (pose == null || (nint)pose != w.Pose) continue;
                if (Usable(pose) && bone < pose->Skeleton->Bones.Length && Same(pose->ModelPose.Data[bone], w.Result))
                {
                    hkQsTransformf* target = pose->AccessBoneModelSpace(bone, HavokPose.PropagateOrNot.DontPropagate);
                    if (target != null) *target = w.Base;
                }
                break;
            }
        }
        _journal.Clear();
    }

    static bool Same(in hkQsTransformf a, in hkQsTransformf b)
        => Vector3.DistanceSquared(At(a), At(b)) < 1e-8f && Abs(Quaternion.Dot(Turn(a), Turn(b))) > 0.99999f;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _hook?.Disable(); _outer?.Disable(); if (Current(out _, out var skeleton)) Undo(skeleton); }
            catch (Exception ex) { _log.Warning(ex, "RealDebuffs: could not put the character's last pose back."); }
            _hook?.Dispose(); _hook = null;
            _outer?.Dispose(); _outer = null;
        }
    }
}
