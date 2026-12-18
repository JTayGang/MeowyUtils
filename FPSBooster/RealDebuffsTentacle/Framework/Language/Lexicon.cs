// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Language/Lexicon.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
namespace RealDebuffs.Effects.Framework;

public readonly record struct EffectHit(DebuffKind Kind, bool Noun);
public readonly record struct MaterialHit(string Name, SlotType Type, bool Adj);

internal enum PhraseKind { Effect, Link }
internal sealed record Phrase(string[] Words, PhraseKind Kind, bool Made, EffectHit[] Effects);

/// Every word the parser knows: effect triggers, material words (with generated inflections), links, fillers.
public sealed class Lexicon
{
    static readonly HashSet<string> Det = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "this", "these", "those", "your", "his", "her", "their", "its", "my", "our",
        "some", "many", "several", "countless", "every", "each", "all", "any", "another", "one", "two", "three",
    };

    static readonly HashSet<string> Breaker = new(StringComparer.OrdinalIgnoreCase)
    {
        "by", "around", "over", "under", "into", "onto", "upon", "through", "across", "between", "against", "toward", "towards",
        "near", "beside", "behind", "above", "below", "along", "within", "without", "which", "who", "that", "when", "while", "until",
        "you", "is", "are", "was", "were", "be", "been", "being", "has", "have", "had", "will", "can", "may", "to", "for", "at",
        "not", "no", "it", "they", "them", "he", "she", "i", "we", "if", "then", "than", "so", "or",
    };

    static readonly (string[] Words, bool Made)[] LinkPhrases =
    {
        (new[] { "made", "of" }, true), (new[] { "made", "from" }, true), (new[] { "made", "out", "of" }, true), (new[] { "made", "with" }, true),
        (new[] { "covered", "in" }, false), (new[] { "covered", "with" }, false), (new[] { "covered", "by" }, false),
        (new[] { "coated", "in" }, false), (new[] { "coated", "with" }, false), (new[] { "wreathed", "in" }, false), (new[] { "wreathed", "with" }, false),
        (new[] { "wrapped", "in" }, false), (new[] { "wrapped", "with" }, false), (new[] { "laced", "with" }, false),
        (new[] { "dripping", "with" }, false), (new[] { "dripping", "in" }, false), (new[] { "engulfed", "in" }, false), (new[] { "engulfed", "by" }, false),
        (new[] { "enveloped", "in" }, false), (new[] { "enveloped", "by" }, false), (new[] { "shrouded", "in" }, false), (new[] { "cloaked", "in" }, false),
        (new[] { "bathed", "in" }, false), (new[] { "soaked", "in" }, false), (new[] { "studded", "with" }, false), (new[] { "crawling", "with" }, false),
        (new[] { "adorned", "with" }, false), (new[] { "out", "of" }, true),
    };

    static readonly (string Word, bool Made)[] LinkWords =
    {
        ("of", true), ("from", true), ("as", true), ("with", false), ("in", false), ("on", false),
        ("dripping", false), ("shedding", false), ("spewing", false), ("spitting", false), ("leaking", false), ("trailing", false),
    };

    /// Generated forms that mean something else in plain speech, so they never trigger an effect.
    static readonly HashSet<string> NeverTrigger = new(StringComparer.OrdinalIgnoreCase) { "icing", "frosting", "charming", "charms" };

    readonly Dictionary<string, List<EffectHit>> _effects = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, MaterialHit> _materials = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Phrase>> _phrases = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _links = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<DebuffKind, string> _trigger = new();
    readonly Dictionary<string, string> _canonical = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _problems = new();
    string[] _suggest = [];

    public IReadOnlyList<string> Problems => _problems;

    public Lexicon(
        IEnumerable<ISceneEffect> effects,
        IEnumerable<(DebuffKind Kind, string Word)>? extras = null,
        ISet<DebuffKind>? offKinds = null,
        IEnumerable<(DebuffKind Kind, string Word)>? muted = null)
    {
        var mutedSet = new HashSet<(DebuffKind, string)>();
        if (muted is not null)
            foreach (var (k, w) in muted) mutedSet.Add((k, w.Trim().ToLowerInvariant()));

        foreach (var e in effects)
        {
            bool off = offKinds?.Contains(e.Kind) == true;
            foreach (var raw in e.TriggerKeywords)
            {
                var kw = raw.Trim().ToLowerInvariant();
                if (kw.Length == 0) continue;
                if (!_trigger.ContainsKey(e.Kind) && !kw.Contains(' ') && !Inflect.LooksParticiple(kw)) _trigger[e.Kind] = kw;
                if (off || mutedSet.Contains((e.Kind, kw))) continue;
                AddKeyword(e.Kind, kw, inflect: true);
            }
        }

        if (extras is not null)
            foreach (var (k, w) in extras)
            {
                var kw = w.Trim().ToLowerInvariant();
                if (kw.Length > 0) AddKeyword(k, kw, inflect: false);
            }

        BuildMaterials();
        BuildLinks();
        CheckVocabulary();
        BuildSuggestions();
    }

    public IReadOnlyList<EffectHit> EffectsFor(string word) =>
        _effects.TryGetValue(word, out var l) ? l : Array.Empty<EffectHit>();

    public bool TryMaterial(string word, out MaterialHit hit) => _materials.TryGetValue(word, out hit);
    public bool IsDet(string word) => Det.Contains(word);
    public bool IsBreaker(string word) => Breaker.Contains(word);
    public bool TryLink(string word, out bool made) => _links.TryGetValue(word, out made);
    internal IReadOnlyList<Phrase> PhrasesStarting(string word) =>
        _phrases.TryGetValue(word, out var l) ? l : Array.Empty<Phrase>();

    /// A noun the status text can use to trigger this effect (the first non-participle keyword), or null if it has none.
    public string? TriggerWord(DebuffKind kind) => _trigger.GetValueOrDefault(kind);

    /// The shortest plural noun for a material (else shortest noun), for phrases the generator writes.
    public string? CanonicalWord(string materialName) => _canonical.GetValueOrDefault(materialName);

    /// The nearest known word to a typo, or null; suggestions are only ever shown, never applied.
    public string? Suggest(string word)
    {
        if (word.Length < 4) return null;
        int limit = word.Length >= 8 ? 2 : 1;
        string? best = null;
        int bestD = limit + 1;
        foreach (var c in _suggest)
        {
            if (Math.Abs(c.Length - word.Length) > limit) continue;
            int d = Distance(word, c, bestD);
            if (d < bestD || (d == bestD && best is not null && string.CompareOrdinal(c, best) < 0)) { best = c; bestD = d; }
        }
        return bestD <= limit ? best : null;
    }

    void AddKeyword(DebuffKind kind, string kw, bool inflect)
    {
        if (kw.Contains(' '))
        {
            AddPhrase(new(kw.Split(' ', StringSplitOptions.RemoveEmptyEntries), PhraseKind.Effect, false, new[] { new EffectHit(kind, true) }));
            return;
        }

        if (!inflect) { AddEffect(kind, kw, !Inflect.LooksParticiple(kw)); return; }

        AddEffect(kind, kw, !Inflect.LooksParticiple(kw));
        if (Inflect.LooksParticiple(kw) || kw.EndsWith("is") || kw.EndsWith("us") || kw.EndsWith("ss")) return;

        string b = Inflect.Singular(kw);
        AddEffect(kind, b, true);
        AddEffect(kind, Inflect.Plural(b), true);
        AddEffect(kind, Inflect.Past(b), false);
        AddEffect(kind, Inflect.Ing(b), false);
    }

    void AddEffect(DebuffKind kind, string word, bool noun)
    {
        if (NeverTrigger.Contains(word)) return;
        if (!_effects.TryGetValue(word, out var list)) _effects[word] = list = new();
        foreach (var h in list) if (h.Kind == kind) return;
        list.Add(new(kind, noun));
    }

    void AddPhrase(Phrase p)
    {
        if (!_phrases.TryGetValue(p.Words[0], out var list)) _phrases[p.Words[0]] = list = new();
        list.Add(p);
        list.Sort((a, b) => b.Words.Length.CompareTo(a.Words.Length));
    }

    void BuildLinks()
    {
        foreach (var (w, made) in LinkWords) _links[w] = made;
        foreach (var (words, made) in LinkPhrases) AddPhrase(new(words, PhraseKind.Link, made, []));
    }

    void BuildMaterials()
    {
        var words = new List<(string Word, IMaterial M, SlotType Type)>();
        foreach (var m in MaterialRegistry.AllMaterials)
        {
            SlotType? type = m switch { IStrokeMaterial => SlotType.Stroke, IParticleMaterial => SlotType.Particle, _ => null };
            if (type is null) continue;
            foreach (var w in m.NaturalLanguageWords)
            {
                var lw = w.Trim().ToLowerInvariant();
                if (lw.Length > 0 && !lw.Contains(' ')) words.Add((lw, m, type.Value));
            }
        }

        // Authored words first so a generated form can never take one over.
        foreach (var (w, m, type) in words)
            _materials.TryAdd(w, new(m.Name, type, Inflect.LooksAdjectival(w)));

        foreach (var (w, m, type) in words)
        {
            string b = Inflect.Singular(w);
            if (b != w) { Gen(b, m, type, false); continue; }

            Gen(Inflect.Plural(w), m, type, false);
            if (type != SlotType.Particle || w.Length < 4 || Inflect.LooksAdjectival(w)) continue;
            Gen(Inflect.Past(w), m, type, true);
            Gen(Inflect.Ing(w), m, type, true);
            Gen(Inflect.Y(w), m, type, true);
        }

        foreach (var g in words.GroupBy(x => x.M.Name))
        {
            var nouns = g.Select(x => x.Word).Where(w => !Inflect.LooksAdjectival(w)).ToList();
            var plurals = nouns.Where(w => Inflect.Singular(w) != w).ToList();
            string? best = (plurals.Count > 0 ? plurals : nouns)
                .OrderBy(w => w.Length).ThenBy(w => w, StringComparer.Ordinal).FirstOrDefault();
            if (best is not null) _canonical[g.Key] = best;
        }

        void Gen(string w, IMaterial m, SlotType type, bool adj) => _materials.TryAdd(w, new(m.Name, type, adj));
    }

    void CheckVocabulary()
    {
        foreach (var w in ColorLexicon.Named.Keys)
        {
            if (_materials.ContainsKey(w)) _problems.Add($"colour word \"{w}\" is also a material word");
            if (_effects.ContainsKey(w)) _problems.Add($"colour word \"{w}\" is also an effect trigger");
        }
        foreach (var (w, _) in LinkWords)
            if (_effects.ContainsKey(w) || _materials.ContainsKey(w)) _problems.Add($"link word \"{w}\" is also an effect or material word");
        foreach (var (words, _) in LinkPhrases)
            if (_effects.ContainsKey(words[0]) || _materials.ContainsKey(words[0])) _problems.Add($"link phrase \"{string.Join(' ', words)}\" starts with an effect or material word");
        foreach (var w in Det)
            if (_effects.ContainsKey(w) || _materials.ContainsKey(w)) _problems.Add($"filler word \"{w}\" is also an effect or material word");
        foreach (var w in Breaker)
            if (_effects.ContainsKey(w) || _materials.ContainsKey(w)) _problems.Add($"filler word \"{w}\" is also an effect or material word");
        _problems.AddRange(LookCode.VocabularyProblems());
    }

    void BuildSuggestions()
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in _effects.Keys) all.Add(w);
        foreach (var w in _materials.Keys) all.Add(w);
        foreach (var w in ColorLexicon.Named.Keys) all.Add(w);
        _suggest = all.Where(w => w.Length >= 4).OrderBy(w => w, StringComparer.Ordinal).ToArray();
    }

    static int Distance(string a, string b, int cap)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int rowMin = cur[0];
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                rowMin = Math.Min(rowMin, cur[j]);
            }
            if (rowMin >= cap) return cap;
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}

/// Deterministic word forms: no stemmer, just generated variants of listed words.
internal static class Inflect
{
    static readonly HashSet<string> Irregular = new(StringComparer.OrdinalIgnoreCase)
    {
        "bound", "forgot", "insane", "hysterical", "forgetful", "voiceless", "demonic", "icy", "aflame", "ablaze", "damned",
    };

    static readonly HashSet<string> NounY = new(StringComparer.OrdinalIgnoreCase) { "memory", "glory", "fury", "envy" };

    public static bool LooksParticiple(string w) =>
        w.EndsWith("ed") || w.EndsWith("ing") || (w.EndsWith("en") && w.Length > 4) || Irregular.Contains(w);

    public static bool LooksAdjectival(string w)
    {
        if (LooksParticiple(w) || w.EndsWith("ish")) return true;
        if (w.Length > 3 && w.EndsWith("y") && !NounY.Contains(w) && !"aeo".Contains(w[^2])) return true;
        return false;
    }

    public static string Singular(string w)
    {
        if (w.EndsWith("ies") && w.Length > 4) return w[..^3] + "y";
        if (w.EndsWith("ches") || w.EndsWith("shes") || w.EndsWith("xes") || w.EndsWith("zes") || w.EndsWith("sses")) return w[..^2];
        if (w.EndsWith('s') && !w.EndsWith("ss") && !w.EndsWith("is") && !w.EndsWith("us")) return w[..^1];
        return w;
    }

    public static string Plural(string b)
    {
        if (b.EndsWith('s') || b.EndsWith('x') || b.EndsWith('z') || b.EndsWith("ch") || b.EndsWith("sh")) return b + "es";
        if (b.EndsWith('y') && b.Length > 1 && !"aeiou".Contains(b[^2])) return b[..^1] + "ies";
        return b + "s";
    }

    public static string Past(string b) =>
        b.EndsWith('e') ? b + "d" : b.EndsWith('y') && b.Length > 1 && !"aeiou".Contains(b[^2]) ? b[..^1] + "ied" : b + "ed";

    public static string Ing(string b) => b.EndsWith('e') && !b.EndsWith("ee") ? b[..^1] + "ing" : b + "ing";

    public static string Y(string b) => b.EndsWith('e') ? b[..^1] + "y" : b.EndsWith('y') ? b : b + "y";
}

/// A colour as written: fixed RGB, or the cycling rainbow resolved when used.
public readonly record struct LookColor(Vector4 Rgb, bool Rainbow = false)
{
    public Vector4 Resolve(long nowMs) => Rainbow ? ColorLexicon.RainbowAt(nowMs) : Rgb;
}

/// Colour words, shades, hex and rainbow; the one table the parser, the settings dropdown and codes share.
public static class ColorLexicon
{
    public static readonly IReadOnlyDictionary<string, Vector4> Named = new Dictionary<string, Vector4>(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = Rgb(0.06f, 0.06f, 0.06f), ["blue"] = Rgb(0.20f, 0.45f, 0.90f), ["cyan"] = Rgb(0.20f, 0.85f, 0.90f),
        ["grayscale"] = Rgb(0.55f, 0.55f, 0.55f), ["green"] = Rgb(0.20f, 0.80f, 0.25f), ["magenta"] = Rgb(0.85f, 0.15f, 0.75f),
        ["navy"] = Rgb(0.08f, 0.15f, 0.45f), ["orange"] = Rgb(0.95f, 0.50f, 0.10f), ["pink"] = Rgb(0.95f, 0.45f, 0.70f),
        ["purple"] = Rgb(0.55f, 0.20f, 0.75f), ["red"] = Rgb(0.85f, 0.15f, 0.15f), ["teal"] = Rgb(0.10f, 0.65f, 0.65f),
        ["white"] = Rgb(0.95f, 0.95f, 0.95f), ["yellow"] = Rgb(0.95f, 0.85f, 0.15f),

        ["amber"] = Rgb(1.00f, 0.75f, 0.00f), ["azure"] = Rgb(0.15f, 0.55f, 0.95f), ["beige"] = Rgb(0.90f, 0.85f, 0.70f),
        ["bronze"] = Rgb(0.70f, 0.48f, 0.20f), ["brown"] = Rgb(0.55f, 0.33f, 0.15f), ["burgundy"] = Rgb(0.50f, 0.00f, 0.13f),
        ["charcoal"] = Rgb(0.20f, 0.20f, 0.22f), ["copper"] = Rgb(0.75f, 0.45f, 0.25f), ["coral"] = Rgb(0.97f, 0.45f, 0.38f),
        ["cream"] = Rgb(1.00f, 0.97f, 0.82f), ["crimson"] = Rgb(0.78f, 0.08f, 0.20f), ["emerald"] = Rgb(0.10f, 0.70f, 0.40f),
        ["fuchsia"] = Rgb(0.95f, 0.20f, 0.65f), ["gold"] = Rgb(0.95f, 0.75f, 0.15f), ["gray"] = Rgb(0.55f, 0.55f, 0.55f),
        ["grey"] = Rgb(0.55f, 0.55f, 0.55f), ["indigo"] = Rgb(0.30f, 0.10f, 0.55f), ["ivory"] = Rgb(0.97f, 0.95f, 0.85f),
        ["jade"] = Rgb(0.00f, 0.66f, 0.42f), ["lavender"] = Rgb(0.72f, 0.65f, 0.95f), ["lilac"] = Rgb(0.78f, 0.62f, 0.85f),
        ["lime"] = Rgb(0.60f, 0.95f, 0.15f), ["maroon"] = Rgb(0.50f, 0.05f, 0.10f), ["mint"] = Rgb(0.60f, 0.97f, 0.75f),
        ["olive"] = Rgb(0.50f, 0.50f, 0.12f), ["peach"] = Rgb(1.00f, 0.75f, 0.60f), ["platinum"] = Rgb(0.90f, 0.89f, 0.88f),
        ["rose"] = Rgb(0.95f, 0.30f, 0.45f), ["ruby"] = Rgb(0.88f, 0.07f, 0.30f), ["salmon"] = Rgb(0.97f, 0.55f, 0.48f),
        ["sapphire"] = Rgb(0.06f, 0.32f, 0.73f), ["scarlet"] = Rgb(0.95f, 0.15f, 0.10f), ["silver"] = Rgb(0.78f, 0.80f, 0.85f),
        ["tan"] = Rgb(0.82f, 0.70f, 0.55f), ["turquoise"] = Rgb(0.20f, 0.85f, 0.78f), ["violet"] = Rgb(0.60f, 0.30f, 0.90f),
    };

    static readonly HashSet<string> RainbowWords = new(StringComparer.OrdinalIgnoreCase) { "rgb", "rainbow" };

    static readonly Dictionary<string, string> Alias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["golden"] = "gold", ["silvery"] = "silver", ["rosy"] = "rose", ["greyish"] = "grey", ["grayish"] = "gray",
    };

    /// Shade words in front of a colour: "dark red", "pale blue".
    static readonly Dictionary<string, Func<Vector4, Vector4>> Shades = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dark"] = c => Scale(c, 0.55f), ["deep"] = c => Scale(c, 0.65f), ["dim"] = c => Scale(c, 0.70f),
        ["light"] = c => ToWhite(c, 0.45f), ["pale"] = c => ToWhite(c, 0.55f), ["pastel"] = c => ToWhite(c, 0.60f),
        ["bright"] = c => Boost(c, 0.6f), ["vivid"] = c => Boost(c, 0.8f), ["neon"] = c => Boost(c, 1f),
    };

    /// "blood red", "ice blue": a noun in front of a colour that only names its shade.
    static readonly HashSet<string> Prefixes = new(StringComparer.OrdinalIgnoreCase)
        { "blood", "fire", "ice", "snow", "sky", "sea", "midnight", "steel", "jet", "pitch" };

    static Vector4 Rgb(float r, float g, float b) => new(r, g, b, 1f);
    static Vector4 Scale(Vector4 c, float k) => new(c.X * k, c.Y * k, c.Z * k, 1f);
    static Vector4 ToWhite(Vector4 c, float t) => new(Lerp(c.X, 1f, t), Lerp(c.Y, 1f, t), Lerp(c.Z, 1f, t), 1f);
    static Vector4 Boost(Vector4 c, float t)
    {
        float m = Max(c.X, Max(c.Y, c.Z));
        if (m < 0.01f) return c;
        return new(Lerp(c.X, c.X / m, t), Lerp(c.Y, c.Y / m, t), Lerp(c.Z, c.Z / m, t), 1f);
    }

    public static bool IsShade(string w) => Shades.ContainsKey(w);
    public static bool IsPrefix(string w) => Prefixes.Contains(w);

    /// A single colour word: named, an alias or "-ish" form of one, or rainbow.
    public static bool TryWord(string word, out LookColor color)
    {
        color = default;
        if (string.IsNullOrEmpty(word)) return false;
        if (RainbowWords.Contains(word)) { color = new(RainbowAt(0), true); return true; }
        if (Named.TryGetValue(word, out var rgb)) { color = new(rgb); return true; }
        if (Alias.TryGetValue(word, out var target) && Named.TryGetValue(target, out rgb)) { color = new(rgb); return true; }
        if (word.Length > 5 && word.EndsWith("ish", StringComparison.OrdinalIgnoreCase) && Named.TryGetValue(word[..^3], out rgb)) { color = new(rgb); return true; }
        return false;
    }

    public static LookColor ApplyShade(string shade, LookColor c) =>
        c.Rainbow || !Shades.TryGetValue(shade, out var f) ? c : new LookColor(f(c.Rgb));

    /// Hex (# / 0x / bare 3-8 digits), a colour word, or rainbow: what [color=] tags and the settings store.
    public static bool TryToken(string? token, out Vector4 rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var t = token.Trim();
        if (t.StartsWith('#')) t = t[1..];
        else if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];

        if (t.Length is (3 or 4 or 6 or 8) && IsAllHex(t))
        {
            if (t.Length is 3 or 4)
            {
                var e = new char[t.Length * 2];
                for (int i = 0; i < t.Length; i++) { e[i * 2] = t[i]; e[i * 2 + 1] = t[i]; }
                t = new(e);
            }
            rgb = new(Convert.ToInt32(t[..2], 16) / 255f, Convert.ToInt32(t[2..4], 16) / 255f, Convert.ToInt32(t[4..6], 16) / 255f, 1f);
            return true;
        }
        if (TryWord(t, out var c)) { rgb = c.Rainbow ? RainbowAt(Environment.TickCount64) : c.Rgb; return true; }
        return false;
    }

    public static bool TryLookColor(string? token, out LookColor color)
    {
        color = default;
        if (token is not null && TryWord(token.Trim(), out color)) return true;
        if (!TryToken(token, out Vector4 rgb)) return false;
        color = new(rgb);
        return true;
    }

    /// Hex digits only, as written in a plain description: #rgb or #rrggbb.
    public static bool TryHex(string token, out LookColor color)
    {
        color = default;
        if (token.Length is not (4 or 7) || token[0] != '#' || !IsAllHex(token[1..])) return false;
        if (!TryToken(token, out Vector4 rgb)) return false;
        color = new(rgb);
        return true;
    }

    /// The name for an exact named colour, else #RRGGBB.
    public static string NameOf(LookColor c)
    {
        if (c.Rainbow) return "rainbow";
        foreach (var kv in Named)
            if (kv.Value == c.Rgb && kv.Key is not ("grey" or "gray" or "grayscale")) return kv.Key;
        return "#" + HexOf(c.Rgb);
    }

    public static string HexOf(Vector4 c) =>
        $"{(int)Round(c.X * 255f):X2}{(int)Round(c.Y * 255f):X2}{(int)Round(c.Z * 255f):X2}";

    /// Hue advances one step per second across a 256-step wheel.
    public static Vector4 RainbowAt(long nowMs)
    {
        int hue = (int)((nowMs / 1000) % 256);
        if (hue < 0) hue += 256;
        float sector = hue / 256f * 6f;
        int i = (int)sector % 6;
        float f = sector - (int)sector, q = 1f - f;
        return i switch
        {
            0 => new Vector4(1f, f, 0f, 1f), 1 => new Vector4(q, 1f, 0f, 1f), 2 => new Vector4(0f, 1f, f, 1f),
            3 => new Vector4(0f, q, 1f, 1f), 4 => new Vector4(f, 0f, 1f, 1f), _ => new Vector4(1f, 0f, q, 1f),
        };
    }

    static bool IsAllHex(string s)
    {
        if (s.Length == 0) return false;
        foreach (char c in s) if (!Uri.IsHexDigit(c)) return false;
        return true;
    }
}
