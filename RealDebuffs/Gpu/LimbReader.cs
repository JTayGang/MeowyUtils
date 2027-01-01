using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using RealDebuffs.Effects.Framework.Anatomy;

namespace RealDebuffs.Gpu;

/// Measures the character's forearms and shins as they are dressed, once each time it is asked to: which models are worn is noted at once, and the files
/// (a mod's own ones too) are read and measured on a worker, a few milliseconds of its time. Nine radii a limb are kept, so using them costs nothing.
/// The vertices themselves are handed to the poser (TakeWorn), which keeps the skin of whoever is pinned out of the floor with them.
/// A limb whose models cannot be read, or that comes out another length than its bones are, stays null: the rounded shape is used for it.
internal sealed unsafe class LimbReader(IDataManager data, IPluginLog log)
{
    const int MaxVertices = 80_000;
    static readonly Regex RaceInName = new(@"c(\d{4})[a-z]\d{4}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    volatile LimbSkinProfile?[]? _found;
    volatile bool _busy;
    RaceDeformer? _deformer;

    List<ModelVertex>? _worn;
    /// What was last read, once: on the character's own race's skeleton as it was modelled.
    public IReadOnlyList<ModelVertex>? TakeWorn() => Interlocked.Exchange(ref _worn, null);

    public LimbSkinProfile?[]? Found => _found;
    public string Status { get; private set; } = "not measured yet";

    /// length: of each limb between its joints as the skeleton was modelled; girth: how much thicker than modelled another plugin has made it for that length.
    public void Look(CharacterBase* character, float[] length, float[] girth)
    {
        if (_busy || character == null || character->Models == null) return;
        var paths = new List<string>();
        // body, hands, legs and feet; what is on the head hangs over none of this
        for (int slot = 1; slot < Math.Min(character->SlotCount, 5); slot++)
        {
            var model = character->Models[slot];
            if (model == null || model->ModelResourceHandle == null) continue;
            string name = model->ModelResourceHandle->ResourceHandle.FileName.ToString();
            if (name.StartsWith('|') && name.LastIndexOf('|') is var bar and > 0) name = name[(bar + 1)..];     // redirected: |settings|real path
            if (name.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) paths.Add(name);
        }
        ushort race = character->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)character)->RaceSexId : (ushort)0;
        _busy = true;
        Task.Run(() =>
        {
            try { Measure(paths, race, length, girth); }
            catch (Exception ex)
            {
                _found = null; Status = "failed, using rounded shapes: " + ex.GetBaseException().Message;
                log.Warning(ex, "RealDebuffs: the character's limbs could not be measured; rounded shapes are used.");
            }
            finally { _busy = false; }
        });
    }

    /// A model that is worn, whether it swings by itself (hair, tail, ears), and the bones of all the character's skeletons in the pose they were modelled in.
    public sealed record Figure(Dictionary<string, (Vector3 At, Quaternion Turn)> Bones, Vector4[] Body, float Margin, float K);

    volatile List<OutlinePart>? _outline; volatile bool _outlining; string _outlined = "";
    /// Where the models reach beyond the body's capsules, once that is measured.
    public IReadOnlyList<OutlinePart>? Outline => _outline;
    public string OutlineStatus { get; private set; } = "not measured yet";

    /// Has the outline measured on a worker if they wear something else than when it last was. figure is only asked for then.
    public void LookRound(CharacterBase* character, Func<Figure?> figure)
    {
        if (_outlining || character == null || character->Models == null) return;
        var paths = new List<(string Path, bool Loose)>();
        // head, body, hands, legs, feet; rings and the like are too small to miss; then hair, face, tail or ears and what is worn on the face
        for (int slot = 0; slot < character->SlotCount; slot++)
        {
            if (slot is > 4 and < 10) continue;
            var model = character->Models[slot];
            if (model == null || model->ModelResourceHandle == null) continue;
            string name = model->ModelResourceHandle->ResourceHandle.FileName.ToString();
            if (name.StartsWith('|') && name.LastIndexOf('|') is var bar and > 0) name = name[(bar + 1)..];
            if (name.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) paths.Add((name, slot is 10 or 12));
        }
        ushort race = character->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)character)->RaceSexId : (ushort)0;
        string key = race + "\n" + string.Join('\n', paths.Select(p => p.Path));
        if (key == _outlined || paths.Count == 0 || figure() is not { } f) return;
        _outlined = key; _outline = null; _outlining = true;
        Task.Run(() =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                _deformer ??= Read("chara/xls/boneDeformer/human.pbd") is { } pbd ? RaceDeformer.TryRead(pbd) : null;
                var models = new List<(IReadOnlyList<ModelVertex>, bool)>();
                foreach (var (path, loose) in paths)
                {
                    if (Read(path) is not { } file || !ModelFile.TryRead(file, MaxVertices, out var skin, out _)) continue;
                    var match = RaceInName.Match(Path.GetFileName(path));
                    if (race != 0 && match.Success && ushort.TryParse(match.Groups[1].Value, out ushort made) && made != race) _deformer?.TryReshape(skin, made, race);
                    models.Add((skin, loose));
                }
                var parts = Effects.Framework.Anatomy.Outline.Measure(models, n => f.Bones.TryGetValue(n, out var b) ? b : null, f.Body, f.Margin, f.K);
                if (parts.Count > 0) _outline = parts;
                OutlineStatus = $"{parts.Count} parts on {parts.Select(p => p.Bone).Distinct().Count()} bones from {models.Count} of {paths.Count} models, {clock.ElapsedMilliseconds} ms";
            }
            catch (Exception ex) { OutlineStatus = "failed, using a guess: " + ex.GetBaseException().Message; log.Warning(ex, "RealDebuffs: the character's hair, tail and clothes could not be measured; a guess is used."); }
            finally { _outlining = false; }
        });
    }

    byte[]? Read(string path) => Path.IsPathRooted(path) ? File.Exists(path) ? File.ReadAllBytes(path) : null : data.GetFile(path)?.Data;

    void Measure(List<string> paths, ushort race, float[] length, float[] girth)
    {
        _deformer ??= Read("chara/xls/boneDeformer/human.pbd") is { } pbd ? RaceDeformer.TryRead(pbd) : null;
        var parts = new List<(ushort Made, List<ModelVertex> Skin)>();
        foreach (string path in paths)
        {
            if (Read(path) is not { } file || !ModelFile.TryRead(file, MaxVertices, out var skin, out _)) continue;
            var match = RaceInName.Match(Path.GetFileName(path));
            parts.Add((match.Success && ushort.TryParse(match.Groups[1].Value, out ushort made) ? made : (ushort)0, skin));
        }

        // a mod's file need not say which race it was made for: whichever makes the limbs the right length
        ushort own = (ushort)(race % 200 / 100 == 1 ? 101 : 201);
        LimbSkinProfile?[]? best = null; int most = 0; List<ModelVertex>? worn = null;
        foreach (ushort unnamed in parts.Any(p => p.Made == 0) && race != own ? new[] { race, own } : [race])
        {
            var all = new List<ModelVertex>();
            foreach (var (made, skin) in parts)
            {
                var copy = new List<ModelVertex>(skin);
                ushort from = made == 0 ? unnamed : made;
                if (race != 0 && from != race && _deformer?.TryReshape(copy, from, race) != true) continue;
                all.AddRange(copy);
            }
            var limbs = LimbGauge.Measure(all, length);
            int n = limbs.Count(l => l != null);
            if (n > most) { most = n; best = limbs; worn = all; }
        }
        for (int i = 0; best != null && i < best.Length; i++) best[i] = best[i]?.Thicker(girth[i]);
        _found = best; Interlocked.Exchange(ref _worn, worn);
        static string Mm(LimbSkinProfile? p, float t) => p == null ? "rounded" : $"{p.Wide(t, 1f) * 2000f:0} mm";
        Status = best == null ? $"nothing usable in {parts.Count} of {paths.Count} models, using rounded shapes"
            : $"measured {most} of {best.Length} from {parts.Count} models (wrists {Mm(best[0], 1f)}, {Mm(best[1], 1f)}; ankles {Mm(best[2], 1f)}, {Mm(best[3], 1f)})";
    }
}
