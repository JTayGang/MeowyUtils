using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace FPSBooster;

/// Finds the models the local character is wearing and measures their outline on the character's own skeleton. The model
/// list is taken on the render thread; files are read and measured on a worker. Whatever cannot be read is left to the
/// rounded stand-in shape.
sealed unsafe class TentacleSkinReader
{
    const int MaxVertices = 80_000;
    const string DeformerPath = "chara/xls/boneDeformer/human.pbd";
    static readonly Regex RaceInName = new(@"c(\d{4})[a-z]\d{4}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    readonly IDataManager _data;
    readonly IPluginLog _log;
    int _signature;
    volatile int _generation;
    volatile SkinShape? _result;
    volatile bool _busy;
    volatile string _status = "not measured yet";
    TentacleRaceDeformer? _deformer;

    public TentacleSkinReader(IDataManager data, IPluginLog log) { _data = data; _log = log; }

    public string Status => _status;
    /// The measured shape for the last model set, or null while there is none.
    public SkinShape? Shape => _result;

    public void Forget() { _generation++; _signature = 0; _result = null; }

    /// Call now and then from the render thread. Starts a new measurement when what is worn (or the skeleton) has changed.
    public void Look(CharacterBase* character, TentacleModelPose bind, Dictionary<string, int> bones, SkinShape rounded, int skeletonKey)
    {
        if (_busy || character == null || character->Models == null) return;
        var paths = new List<string>();
        var signature = new HashCode();
        signature.Add(skeletonKey);
        for (int slot = 0; slot < character->SlotCount && slot < 32; slot++)
        {
            var model = character->Models[slot];
            if (model == null || model->ModelResourceHandle == null) continue;
            signature.Add((nint)model->ModelResourceHandle);
        }
        int key = signature.ToHashCode();
        if (key == _signature) return;
        _signature = key;

        for (int slot = 0; slot < character->SlotCount && slot < 32; slot++)
        {
            var model = character->Models[slot];
            if (model == null || model->ModelResourceHandle == null) continue;
            string name = model->ModelResourceHandle->ResourceHandle.FileName.ToString();
            // A redirected file is written as |settings|real path.
            if (name.StartsWith('|') && name.LastIndexOf('|') is var bar and > 0) name = name[(bar + 1)..];
            if (name.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) paths.Add(name);
        }

        ushort race = character->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)character)->RaceSexId : (ushort)0;
        var copy = new Dictionary<string, int>(bones);
        _busy = true;
        int generation = _generation;
        _status = $"measuring {paths.Count} models";
        Task.Run(() =>
        {
            try { Measure(paths, race, bind, copy, rounded, generation); }
            catch (Exception ex)
            {
                _status = "measuring failed, using the rounded shape: " + ex.GetBaseException().Message;
                _log.Warning(ex, "FPSBooster: skin measurement failed.");
            }
            finally { _busy = false; }
        });
    }

    byte[]? Read(string path) => Path.IsPathRooted(path) ? (File.Exists(path) ? File.ReadAllBytes(path) : null) : _data.GetFile(path)?.Data;

    void Measure(List<string> paths, ushort race, TentacleModelPose bind, Dictionary<string, int> bones, SkinShape rounded, int generation)
    {
        _deformer ??= Read(DeformerPath) is { } pbd ? TentacleRaceDeformer.TryRead(pbd) : null;
        var vertices = new List<SkinVertex>();
        int read = 0, unreadable = 0;
        int head = bones.GetValueOrDefault("j_kao", -1);
        int ankle = bones.GetValueOrDefault("j_asi_d_l", -1);
        float k = head >= 0 && ankle >= 0 ? Math.Clamp((bind.Position[head].Y - bind.Position[ankle].Y) / 1.42f, 0.4f, 1.8f) : 1f;

        foreach (string path in paths)
        {
            if (path.Contains("/hair/", StringComparison.OrdinalIgnoreCase)) continue;
            if (Read(path) is not { } data || !TentacleModelFile.TryRead(data, MaxVertices, out var found, out _)) { unreadable++; continue; }
            read++;

            var match = RaceInName.Match(Path.GetFileName(path));
            ushort made = match.Success && ushort.TryParse(match.Groups[1].Value, out ushort code) ? code : (ushort)0;
            if (race != 0 && _deformer != null)
            {
                if (made == 0) made = BestFit(found, race, bind, bones);
                if (made != race) _deformer.TryReshape(found, made, race);
            }

            foreach (ModelVertex v in found)
            {
                int bone = BoneFor(v.Bone, bones, head);
                if (bone >= 0) vertices.Add(new SkinVertex(bone, v.Position));
            }
        }

        var shape = SkinShape.Measured(rounded, bind, vertices, b => Near(b, bind, bones) * k);
        if (generation != _generation) return;
        _result = shape.MeasuredBones > 0 ? shape : null;
        _status = shape.MeasuredBones > 0
            ? $"measured {shape.MeasuredBones} bones from {read} models ({unreadable} unreadable)"
            : $"nothing usable in {paths.Count} models ({unreadable} unreadable); using the rounded shape";
    }

    /// A file with no race in its name (a mod's own) is taken for whichever common race puts it closest round the bones.
    ushort BestFit(List<ModelVertex> found, ushort race, TentacleModelPose bind, Dictionary<string, int> bones)
    {
        ushort best = race;
        float closest = float.MaxValue;
        foreach (ushort candidate in new ushort[] { race, 101, 201 })
        {
            var sample = new List<ModelVertex>();
            for (int i = 0; i < found.Count; i += Math.Max(1, found.Count / 400)) sample.Add(found[i]);
            if (!_deformer!.TryReshape(sample, candidate, race)) continue;
            float total = 0f;
            int n = 0;
            foreach (var v in sample)
                if (bones.TryGetValue(v.Bone, out int bone) && bone < bind.Count) { total += Vector3.Distance(v.Position, bind.Position[bone]); n++; }
            if (n > 0 && total / n < closest - 0.002f) { closest = total / n; best = candidate; }
        }
        return best;
    }

    static int BoneFor(string name, Dictionary<string, int> bones, int head)
    {
        // Hair, skirts, capes and other loose cloth move on their own and must not hold the body off the floor.
        if (name.StartsWith("j_kami", StringComparison.Ordinal) || name.StartsWith("j_sk", StringComparison.Ordinal)
            || name.StartsWith("j_ex", StringComparison.Ordinal) || name.StartsWith("n_sippo", StringComparison.Ordinal))
            return -1;
        if (bones.TryGetValue(name, out int bone)) return bone;
        // Face bones live in their own skeleton, hung on the head.
        return name.StartsWith("j_f_", StringComparison.Ordinal) || name.StartsWith("j_ago", StringComparison.Ordinal) ? head : -1;
    }

    /// The farthest skin can plausibly be from a bone, in metres for a middling body.
    static float Near(int bone, TentacleModelPose bind, Dictionary<string, int> bones)
    {
        bool Under(string name) => bones.TryGetValue(name, out int top) && top < bind.Count && bind.IsDescendant(top, bone);
        if (Under("j_te_l") || Under("j_te_r")) return 0.10f;
        if (Under("j_kao")) return 0.27f;
        if (Under("j_asi_d_l") || Under("j_asi_d_r")) return 0.22f;
        if (Under("j_ude_a_l") || Under("j_ude_a_r")) return 0.30f;
        return 0.45f;
    }
}
