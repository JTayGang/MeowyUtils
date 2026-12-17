// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Language/Look.cs. Everything below the closing marker is byte-identical to the source. ----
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
using System.Text.RegularExpressions;
using System.Text;

namespace RealDebuffs.Effects.Framework;

/// What a status asks of one effect: a body swap, one modifier, two colours, and raw slot overrides (codes only).
public sealed record Look(
    DebuffKind Kind,
    string? Body = null,
    string? Modifier = null,
    LookColor? BodyColor = null,
    LookColor? ModifierColor = null,
    IReadOnlyDictionary<string, string>? Details = null)
{
    /// Modifier value meaning "a stroke body sheds nothing".
    public const string NoShed = "__none__";

    /// How much the status specified; the richer Look wins when statuses collide.
    public int Score =>
        (Body is null ? 0 : 1) + (Modifier is null ? 0 : 1) + (BodyColor is null ? 0 : 1) + (ModifierColor is null ? 0 : 1) + (Details?.Count ?? 0);

    /// This Look with gaps filled from other (first non-null wins per field).
    public Look Fill(Look other)
    {
        IReadOnlyDictionary<string, string>? details = Details;
        if (other.Details is { Count: > 0 } od)
        {
            var merged = new Dictionary<string, string>(od, StringComparer.Ordinal);
            if (Details is not null) foreach (var kv in Details) merged[kv.Key] = kv.Value;
            details = merged;
        }
        return this with
        {
            Body = Body ?? other.Body,
            Modifier = Modifier ?? other.Modifier,
            BodyColor = BodyColor ?? other.BodyColor,
            ModifierColor = ModifierColor ?? other.ModifierColor,
            Details = details,
        };
    }
}

/// Looks to the existing override keys, and back; everything below this layer is unchanged.
public static class LookApply
{
    /// Writes the override keys a Look implies: details, then body, then modifier.
    public static void Overrides(Look look, IDictionary<string, string> into)
    {
        var kind = look.Kind;
        if (look.Details is { } d)
            foreach (var kv in d) into[kv.Key] = kv.Value;

        if (look.Body is { } body && EffectRegistry.BodyFor(kind) is { } bodySlot)
            into[MaterialOverrideKey.For(kind, bodySlot)] = body;

        if (look.Modifier is { } mod)
        {
            if (EffectRegistry.ModifierFor(kind) is { } modSlot)
            {
                if (mod != Look.NoShed) into[MaterialOverrideKey.For(kind, modSlot)] = mod;
            }
            else if (EffectRegistry.BodyFor(kind) is { Type: SlotType.Stroke } strokeBody)
                into[MaterialOverrideKey.ForStrokeEmit(kind, strokeBody.Role)] = mod;
        }
    }

    /// The override key the modifier of this kind lands on, or null if the effect has nowhere to put one.
    public static string? ModifierKey(DebuffKind kind)
    {
        if (EffectRegistry.ModifierFor(kind) is { } modSlot) return MaterialOverrideKey.For(kind, modSlot);
        if (EffectRegistry.BodyFor(kind) is { Type: SlotType.Stroke } strokeBody) return MaterialOverrideKey.ForStrokeEmit(kind, strokeBody.Role);
        return null;
    }

    /// Reads a Look back out of live overrides (the generator edits overrides; the phrase and code derive from them).
    public static Look FromOverrides(DebuffKind kind, IReadOnlyDictionary<string, string> overrides, LookColor? bodyColor, LookColor? modifierColor)
    {
        string? body = null, modifier = null;
        var consumed = new HashSet<string>(StringComparer.Ordinal);

        if (EffectRegistry.BodyFor(kind) is { } bodySlot)
        {
            var key = MaterialOverrideKey.For(kind, bodySlot);
            if (overrides.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) body = v;
            consumed.Add(key);
        }
        if (ModifierKey(kind) is { } modKey)
        {
            if (overrides.TryGetValue(modKey, out var v) && !string.IsNullOrEmpty(v)) modifier = v;
            consumed.Add(modKey);
        }

        Dictionary<string, string>? details = null;
        foreach (var slot in EffectRegistry.SlotsFor(kind))
        {
            Collect(MaterialOverrideKey.For(kind, slot));
            if (slot.Type == SlotType.Stroke) Collect(MaterialOverrideKey.ForStrokeEmit(kind, slot.Role));
        }

        return new(kind, body, modifier, bodyColor, modifierColor, details);

        void Collect(string key)
        {
            if (consumed.Contains(key) || !overrides.TryGetValue(key, out var v) || string.IsNullOrEmpty(v)) return;
            (details ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] = v;
        }
    }
}

/// A Look as text: a stable one-line description (tests, logs) and the natural phrase the generator exports.
public static class LookText
{
    public static string Describe(Look l)
    {
        var sb = new StringBuilder();
        sb.Append(l.Kind).Append(" body=").Append(Mat(l.Body)).Append(" mod=").Append(Mat(l.Modifier))
          .Append(" c=").Append(Col(l.BodyColor)).Append(" mc=").Append(Col(l.ModifierColor));
        if (l.Details is { Count: > 0 } d)
            foreach (var kv in d.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(" x:").Append(kv.Key).Append('=').Append(Mat(kv.Value));
        return sb.ToString();
    }

    /// The Look as a sentence the parser reads back identically, or null when only a code can say it.
    public static string? Phrase(Look look, Lexicon lex)
    {
        if (look.Details is { Count: > 0 } || look.Modifier == Look.NoShed) return null;
        if (lex.TriggerWord(look.Kind) is not { } trigger) return null;

        string? bodyWord = null, modWord = null;
        if (look.Body is { } b && (bodyWord = lex.CanonicalWord(b)) is null) return null;
        if (look.Modifier is { } m && (modWord = lex.CanonicalWord(m)) is null) return null;

        var sb = new StringBuilder();
        if (bodyWord is not null) sb.Append(trigger).Append(" made of ").Append(Prefix(look.BodyColor)).Append(bodyWord);
        else sb.Append(Prefix(look.BodyColor)).Append(trigger);
        if (modWord is not null) sb.Append(" with ").Append(Prefix(look.ModifierColor)).Append(modWord);
        return sb.ToString();
    }

    static string Prefix(LookColor? c) => c is { } v ? ColorLexicon.NameOf(v) + " " : "";
    static string Mat(string? m) => m is null ? "-" : m == Look.NoShed ? "none" : LookCode.Compact(m);
    static string Col(LookColor? c) => c is { } v ? (v.Rainbow ? "rainbow" : ColorLexicon.HexOf(v.Rgb)) : "-";
}

internal enum AddrType { Stroke, Particle, Region, Emit }

/// Where a slot override lands: a stroke or particle role, a region kind, or a stroke role's emit axis.
internal readonly record struct Addr(AddrType Type, int Role);

/// Append-only: a position here is the number in short codes, so never reorder, insert or remove (the audit names any missing).
internal static class CodeIds
{
    public static readonly string[] Stroke =
    {
        "stroke.blood", "stroke.brand", "stroke.chain", "stroke.corona", "stroke.glow", "stroke.haunt",
        "stroke.hauntglow", "stroke.hellglow", "stroke.horn", "stroke.lightning", "stroke.magma", "stroke.parasite",
        "stroke.rope", "stroke.sigil", "stroke.simple", "stroke.wisp",
        "stroke.glasscrack", "stroke.gash",
    };

    public static readonly string[] Particle =
    {
        "particle.arc", "particle.blood", "particle.brimstone", "particle.candle", "particle.cinder",
        "particle.dust", "particle.ember", "particle.eye", "particle.fibre", "particle.flake", "particle.flare",
        "particle.fugue", "particle.glint", "particle.gloom", "particle.hellfire", "particle.hellmote",
        "particle.hellrune", "particle.lethe", "particle.miasma", "particle.mist", "particle.mote", "particle.omen",
        "particle.pearlfog", "particle.rosefog", "particle.rune", "particle.slime", "particle.smoke",
        "particle.snow", "particle.snowflake", "particle.spark", "particle.spirit", "particle.stardust",
        "particle.static", "particle.thunderhead", "particle.twinkle", "particle.water", "particle.whisper",
        "particle.shard",
    };

    public static readonly string[] Region =
    {
        "region.edge-glow", "region.firelight", "region.flat-fill", "region.frost-cover", "region.haunt-tunnel",
        "region.hellglow", "region.liquid", "region.vortex",
        "region.glass",
    };

    public static readonly string[] Color =
    {
        "black", "blue", "cyan", "grayscale", "green", "magenta", "navy", "orange", "pink", "purple", "red", "teal",
        "white", "yellow", "amber", "azure", "beige", "bronze", "brown", "burgundy", "charcoal", "copper", "coral",
        "cream", "crimson", "emerald", "fuchsia", "gold", "gray", "grey", "indigo", "ivory", "jade", "lavender",
        "lilac", "lime", "maroon", "mint", "olive", "peach", "platinum", "rose", "ruby", "salmon", "sapphire",
        "scarlet", "silver", "tan", "turquoise", "violet",
    };

    public static readonly Addr[] Slot =
    {
        S(PrimitiveRole.MainStroke), S(PrimitiveRole.Inscription), S(PrimitiveRole.Halo), S(PrimitiveRole.Edge),
        S(PrimitiveRole.Horn), S(PrimitiveRole.Trail), P(PrimitiveRole.Spark), P(PrimitiveRole.Ember),
        P(PrimitiveRole.Snowflake), P(PrimitiveRole.Snow), P(PrimitiveRole.Smoke), P(PrimitiveRole.Cinder),
        P(PrimitiveRole.Dust), P(PrimitiveRole.Fibre), P(PrimitiveRole.Glint), P(PrimitiveRole.Mist),
        P(PrimitiveRole.Goop), P(PrimitiveRole.Rune), P(PrimitiveRole.Mote), P(PrimitiveRole.Miasma),
        P(PrimitiveRole.Arc), P(PrimitiveRole.Haze), P(PrimitiveRole.Flash), P(PrimitiveRole.Candle),
        P(PrimitiveRole.Eye), P(PrimitiveRole.Whisper), R(RegionKind.FlatFill), R(RegionKind.EdgeGlow),
        E(PrimitiveRole.MainStroke), E(PrimitiveRole.Inscription), E(PrimitiveRole.Halo), E(PrimitiveRole.Edge),
        E(PrimitiveRole.Horn), E(PrimitiveRole.Trail),
        P(PrimitiveRole.Shard),
    };

    static Addr S(PrimitiveRole r) => new(AddrType.Stroke, (int)r);
    static Addr P(PrimitiveRole r) => new(AddrType.Particle, (int)r);
    static Addr E(PrimitiveRole r) => new(AddrType.Emit, (int)r);
    static Addr R(RegionKind k) => new(AddrType.Region, (int)k);
}

/// Exact, copyable form of a Look: "RD" + base62 (case-sensitive, checksummed); only pasted, never typed.
public static class LookCode
{
    const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    const int FormatVersion = 0, CheckBits = 6;

    enum Family { Stroke, Particle, Region }

    static readonly Regex Rx = new(@"(?<![A-Za-z0-9])RD[A-Za-z0-9]{5,}(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// Test hook: write the wide (8-bit) fields as if a table had outgrown the narrow ones.
    internal static bool ForceWide { get; set; }

    public static IEnumerable<Match> Find(string text) => Rx.Matches(text);

    /// A material name without its family prefix or hyphens, lowercased: how test descriptions spell materials.
    public static string Compact(string materialName)
    {
        int dot = materialName.IndexOf('.');
        return (dot >= 0 ? materialName[(dot + 1)..] : materialName).Replace("-", "").ToLowerInvariant();
    }

    // MSB first, leading 1 marks the start: kind 5, wide 1, flags 5, body, modifier, colours, slots (list/bitmap), check 6; ids widen to 8 bits.

    /// Null when a material, colour or slot has no number in CodeIds yet (the audit says which).
    public static string? Encode(Look look)
    {
        var kind = look.Kind;
        if ((int)kind > 63) return null;

        var bodySlot = EffectRegistry.BodyFor(kind);
        int body = -1, mod = -1, bodyColor = 0, modColor = 0;
        if (look.Body is { } b)
        {
            if (bodySlot is not { } bs || (body = IdOf(FamilyOf(bs.Type), b)) < 0) return null;
        }
        if (look.Modifier is { } m && (mod = m == Look.NoShed ? int.MaxValue : IdOf(Family.Particle, m)) < 0) return null;
        if (look.BodyColor is { } bc) bodyColor = ColorId(bc);
        if (look.ModifierColor is { } mc) modColor = ColorId(mc);

        var slots = new SortedDictionary<int, (Family Fam, int Id)>();
        if (look.Details is { Count: > 0 } d)
            foreach (var slot in EffectRegistry.SlotsFor(kind))
            {
                if (d.TryGetValue(MaterialOverrideKey.For(kind, slot), out var v))
                {
                    var addr = slot.Type == SlotType.Region ? new Addr(AddrType.Region, (int)slot.Region)
                        : new Addr(slot.Type == SlotType.Stroke ? AddrType.Stroke : AddrType.Particle, (int)slot.Role);
                    if (!Add(addr, FamilyOf(slot.Type), v)) return null;
                }
                if (slot.Type == SlotType.Stroke && d.TryGetValue(MaterialOverrideKey.ForStrokeEmit(kind, slot.Role), out var e))
                    if (!Add(new(AddrType.Emit, (int)slot.Role), Family.Particle, e)) return null;
            }

        bool Add(Addr addr, Family fam, string material)
        {
            int index = Array.IndexOf(CodeIds.Slot, addr);
            int id = material == Look.NoShed ? int.MaxValue : IdOf(fam, material);
            if (index < 0 || id < 0) return false;
            slots[index] = (fam, id);
            return true;
        }

        // int.MaxValue marks "none" / rainbow / custom, which every width can say.
        static bool Over(int id, int capacity) => id != int.MaxValue && id >= capacity;
        bool wide = ForceWide
            || (body >= 0 && Over(body, Cap(FamilyOf(bodySlot!.Value.Type), false)))
            || (mod >= 0 && Over(mod, Cap(Family.Particle, false)))
            || Over(bodyColor, ColorCap(false)) || Over(modColor, ColorCap(false))
            || slots.Any(s => s.Key >= 1 << AddrBits(false) || Over(s.Value.Id, Cap(s.Value.Fam, false)));

        var w = new BitWriter();
        if ((int)kind < 31) w.Write((int)kind, 5); else { w.Write(31, 5); w.Write((int)kind, 6); }
        w.Write(wide ? 1 : 0, 1);
        w.Write((look.Body is null ? 0 : 16) | (look.Modifier is null ? 0 : 8) | (look.BodyColor is null ? 0 : 4) | (look.ModifierColor is null ? 0 : 2) | (slots.Count > 0 ? 1 : 0), 5);

        if (look.Body is not null) w.Write(body, Bits(FamilyOf(bodySlot!.Value.Type), wide));
        if (look.Modifier is not null) w.Write(mod == int.MaxValue ? Cap(Family.Particle, wide) : mod, Bits(Family.Particle, wide));
        if (look.BodyColor is { } bcol) WriteColor(w, bcol, bodyColor, wide);
        if (look.ModifierColor is { } mcol) WriteColor(w, mcol, modColor, wide);

        if (slots.Count > 0)
        {
            int ab = AddrBits(wide);
            int matBits = slots.Sum(s => Bits(s.Value.Fam, wide));
            int top = slots.Keys.Max();
            int listCost = 5 + slots.Count * ab + matBits, bitmapCost = ab + top + matBits;
            bool bitmap = slots.Count > 31 || bitmapCost < listCost;

            w.Write(bitmap ? 1 : 0, 1);
            if (bitmap)
            {
                w.Write(top, ab);
                for (int i = 0; i < top; i++) w.Write(slots.ContainsKey(i) ? 1 : 0, 1);
            }
            else w.Write(slots.Count, 5);

            if (!bitmap)
                foreach (int index in slots.Keys) w.Write(index, ab);
            foreach (var (fam, id) in slots.Values)
                w.Write(id == int.MaxValue ? Cap(fam, wide) : id, Bits(fam, wide));
        }

        int p = w.Count;
        w.Write(Check(w.Bits, p), CheckBits);
        return "RD" + ToBase62(w.Bits);
    }

    /// Decodes one code; Look is null if it is cut short, edited or from a newer plugin, and Warnings say why or what was skipped.
    public static (Look? Look, List<string> Warnings) Decode(string code)
    {
        var warn = new List<string>();
        (Look?, List<string>) Damaged()
        {
            if (code.Length >= 10) warn.Add($"\"{code}\" looks like a Real Debuffs code but isn't valid (cut short, edited, or made by a newer version)");
            return (null, warn);
        }

        if (code.Length < 3 || !code.StartsWith("RD", StringComparison.Ordinal)) { warn.Add($"\"{code}\" isn't a Real Debuffs code"); return (null, warn); }
        var bits = FromBase62(code[2..]);
        if (bits is null) return Damaged();
        var r = new BitReader(bits);

        try
        {
            int kindId = r.Read(5);
            if (kindId == 31) kindId = r.Read(6);
            if (!Enum.IsDefined(typeof(DebuffKind), kindId)) return Damaged();
            var kind = (DebuffKind)kindId;
            bool wide = r.Read(1) == 1;
            int flags = r.Read(5);

            int body = -1, mod = -1, bodyColor = 0, modColor = 0;
            long bodyRgb = -1, modRgb = -1;
            var bodySlot = EffectRegistry.BodyFor(kind);

            if ((flags & 16) != 0)
            {
                if (bodySlot is not { } bs) return Damaged();
                body = r.Read(Bits(FamilyOf(bs.Type), wide));
            }
            if ((flags & 8) != 0) mod = r.Read(Bits(Family.Particle, wide));
            if ((flags & 4) != 0) bodyColor = ReadColor(r, wide, out bodyRgb);
            if ((flags & 2) != 0) modColor = ReadColor(r, wide, out modRgb);

            var raw = new List<(int Index, int Id)>();
            if ((flags & 1) != 0)
            {
                int ab = AddrBits(wide);
                var indices = new List<int>();
                if (r.Read(1) == 1)
                {
                    int top = r.Read(ab);
                    for (int i = 0; i < top; i++) if (r.Read(1) == 1) indices.Add(i);
                    indices.Add(top);
                }
                else
                {
                    int count = r.Read(5);
                    for (int i = 0; i < count; i++) indices.Add(r.Read(ab));
                }
                foreach (int index in indices)
                {
                    var fam = index < CodeIds.Slot.Length ? FamilyOf(CodeIds.Slot[index].Type) : Family.Particle;
                    raw.Add((index, r.Read(Bits(fam, wide))));
                }
            }

            int p = r.Position;
            if (bits.Count - p != CheckBits || r.Read(CheckBits) != Check(bits, p)) return Damaged();

            // The check held, so anything that doesn't resolve now was made against a different list of materials.
            string? bodyName = null, modName = null;
            LookColor? bodyCol = null, modCol = null;
            Dictionary<string, string>? details = null;

            if (body >= 0 && (bodyName = NameOf(FamilyOf(bodySlot!.Value.Type), body, wide)) is null) warn.Add("a material in this code isn't known to this version");
            if (mod >= 0)
            {
                modName = mod == Cap(Family.Particle, wide) ? Look.NoShed : NameOf(Family.Particle, mod, wide);
                if (modName is null) warn.Add("a modifier in this code isn't known to this version");
            }
            if ((flags & 4) != 0 && (bodyCol = ColorOf(bodyColor, bodyRgb, wide)) is null) warn.Add("a colour in this code isn't known to this version");
            if ((flags & 2) != 0 && (modCol = ColorOf(modColor, modRgb, wide)) is null) warn.Add("a colour in this code isn't known to this version");

            foreach (var (index, id) in raw)
            {
                string? key = null, mat = null;
                if (index < CodeIds.Slot.Length)
                {
                    var addr = CodeIds.Slot[index];
                    var fam = FamilyOf(addr.Type);
                    key = SlotKey(kind, addr);
                    mat = addr.Type == AddrType.Emit && id == Cap(Family.Particle, wide) ? Look.NoShed : NameOf(fam, id, wide);
                }
                if (key is null || mat is null) warn.Add($"a slot in this code isn't available for {kind}");
                else (details ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] = mat;
            }

            return (new Look(kind, bodyName, modName, bodyCol, modCol, details), warn);
        }
        catch (InvalidOperationException) { return Damaged(); }
    }

    /// Problems that would make codes unstable: a material, colour or slot without a number, a repeated entry, a number too big to pack.
    public static IEnumerable<string> VocabularyProblems()
    {
        foreach (var (label, table, names) in new[] { ("Stroke", CodeIds.Stroke, MaterialRegistry.StrokeNames), ("Particle", CodeIds.Particle, MaterialRegistry.ParticleNames), ("Region", CodeIds.Region, MaterialRegistry.RegionNames) })
        {
            foreach (var n in names.Where(n => Array.FindIndex(table, t => string.Equals(t, n, StringComparison.OrdinalIgnoreCase)) < 0))
                yield return $"{n} has no short-code number: append \"{n}\" to CodeIds.{label}";
            foreach (var g in table.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                yield return $"CodeIds.{label} lists {g.Key} twice";
            if (table.Length > 254) yield return $"CodeIds.{label} is full (254 entries)";
        }

        foreach (var c in ColorLexicon.Named.Keys.Where(c => Array.IndexOf(CodeIds.Color, c) < 0))
            yield return $"colour {c} has no short-code number: append \"{c}\" to CodeIds.Color";
        if (CodeIds.Color.Length > 253) yield return "CodeIds.Color is full (253 entries)";

        foreach (var kind in EffectRegistry.KindsWithSlots)
            foreach (var slot in EffectRegistry.SlotsFor(kind))
            {
                var addr = slot.Type == SlotType.Region ? new Addr(AddrType.Region, (int)slot.Region) : new Addr(slot.Type == SlotType.Stroke ? AddrType.Stroke : AddrType.Particle, (int)slot.Role);
                if (Array.IndexOf(CodeIds.Slot, addr) < 0) yield return $"{kind}: a slot has no short-code number: append {AddrText(addr)} to CodeIds.Slot";
                var emit = new Addr(AddrType.Emit, (int)slot.Role);
                if (slot.Type == SlotType.Stroke && Array.IndexOf(CodeIds.Slot, emit) < 0)
                    yield return $"{kind}: a slot has no short-code number: append {AddrText(emit)} to CodeIds.Slot";
            }
        if (CodeIds.Slot.Distinct().Count() != CodeIds.Slot.Length) yield return "CodeIds.Slot lists an address twice";
        if (CodeIds.Slot.Length > 255) yield return "CodeIds.Slot is full (255 entries)";

        if (Enum.GetValues<PrimitiveRole>().Any(r => (int)r > 63)) yield return "a PrimitiveRole is above 63, which short codes can't hold";
        if (Enum.GetValues<DebuffKind>().Any(k => (int)k > 63)) yield return "a DebuffKind is above 63, which short codes can't hold";
    }

    static string AddrText(Addr a) => a.Type switch
    {
        AddrType.Stroke => $"S(PrimitiveRole.{(PrimitiveRole)a.Role})",
        AddrType.Particle => $"P(PrimitiveRole.{(PrimitiveRole)a.Role})",
        AddrType.Emit => $"E(PrimitiveRole.{(PrimitiveRole)a.Role})",
        _ => $"R(RegionKind.{(RegionKind)a.Role})",
    };

    static Family FamilyOf(SlotType t) => t switch { SlotType.Stroke => Family.Stroke, SlotType.Particle => Family.Particle, _ => Family.Region };

    static Family FamilyOf(AddrType t) => t switch { AddrType.Stroke => Family.Stroke, AddrType.Region => Family.Region, _ => Family.Particle };

    static string[] Table(Family f) => f switch { Family.Stroke => CodeIds.Stroke, Family.Particle => CodeIds.Particle, _ => CodeIds.Region };

    static int IdOf(Family f, string name) => Array.FindIndex(Table(f), n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    static string? NameOf(Family f, int id, bool wide) => id >= 0 && id < Table(f).Length && id != Cap(f, wide) ? Table(f)[id] : null;

    static int AddrBits(bool wide) => wide ? 8 : 6;

    static int Bits(Family f, bool wide) => wide ? 8 : f switch { Family.Stroke => 5, Family.Particle => 6, _ => 4 };

    /// The all-ones value is reserved ("sheds nothing"), so it is also the capacity of a width.
    static int Cap(Family f, bool wide) => (1 << Bits(f, wide)) - 1;

    /// Named colours take 0 to this minus one; the two values above are custom and rainbow.
    static int ColorCap(bool wide) => (wide ? 255 : 63) - 1;

    static int ColorId(LookColor c)
    {
        if (c.Rainbow) return int.MaxValue;
        for (int i = 0; i < CodeIds.Color.Length; i++)
            if (ColorLexicon.Named.TryGetValue(CodeIds.Color[i], out var rgb) && rgb == c.Rgb) return i;
        return -1;
    }

    static void WriteColor(BitWriter w, LookColor c, int id, bool wide)
    {
        int bits = wide ? 8 : 6, rainbow = (1 << bits) - 1, custom = rainbow - 1;
        if (id == int.MaxValue) { w.Write(rainbow, bits); return; }
        if (id >= 0 && id < custom) { w.Write(id, bits); return; }
        w.Write(custom, bits);
        w.Write((int)Round(c.Rgb.X * 255f), 8); w.Write((int)Round(c.Rgb.Y * 255f), 8); w.Write((int)Round(c.Rgb.Z * 255f), 8);
    }

    static int ReadColor(BitReader r, bool wide, out long rgb)
    {
        int bits = wide ? 8 : 6, v = r.Read(bits);
        rgb = v == (1 << bits) - 2 ? r.Read(24) : -1;
        return v;
    }

    static LookColor? ColorOf(int id, long rgb, bool wide)
    {
        int rainbow = (wide ? 255 : 63);
        if (id == rainbow) return new LookColor(ColorLexicon.RainbowAt(0), true);
        if (id == rainbow - 1) return new LookColor(new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f));
        return id < CodeIds.Color.Length && ColorLexicon.Named.TryGetValue(CodeIds.Color[id], out var named) ? new LookColor(named) : null;
    }

    static string? SlotKey(DebuffKind kind, Addr addr)
    {
        foreach (var slot in EffectRegistry.SlotsFor(kind))
        {
            switch (addr.Type)
            {
                case AddrType.Stroke when slot.Type == SlotType.Stroke && (int)slot.Role == addr.Role:
                case AddrType.Particle when slot.Type == SlotType.Particle && (int)slot.Role == addr.Role:
                case AddrType.Region when slot.Type == SlotType.Region && (int)slot.Region == addr.Role:
                    return MaterialOverrideKey.For(kind, slot);
                case AddrType.Emit when slot.Type == SlotType.Stroke && (int)slot.Role == addr.Role:
                    return MaterialOverrideKey.ForStrokeEmit(kind, slot.Role);
            }
        }
        return null;
    }

    static int Check(List<bool> bits, int p)
    {
        uint h = unchecked((2166136261u ^ (uint)FormatVersion) * 16777619u);
        h = unchecked((h ^ (uint)p) * 16777619u);
        for (int i = 0; i < p; i += 8)
        {
            int b = 0;
            for (int k = 0; k < 8; k++) b = (b << 1) | (i + k < p && bits[i + k] ? 1 : 0);
            h = unchecked((h ^ (uint)b) * 16777619u);
        }
        h ^= h >> 15; h = unchecked(h * 0x2c1b3c6du); h ^= h >> 12;
        return (int)(h & ((1u << CheckBits) - 1));
    }

    static string ToBase62(List<bool> bits)
    {
        var n = BigInteger.One;
        foreach (bool bit in bits) n = (n << 1) | (bit ? BigInteger.One : BigInteger.Zero);

        var sb = new StringBuilder();
        while (n > 0)
        {
            n = BigInteger.DivRem(n, 62, out var digit);
            sb.Insert(0, Alphabet[(int)digit]);
        }
        return sb.ToString();
    }

    static List<bool>? FromBase62(string s)
    {
        var n = BigInteger.Zero;
        foreach (char c in s)
        {
            int v = Alphabet.IndexOf(c);
            if (v < 0) return null;
            n = n * 62 + v;
        }
        long length = n.GetBitLength() - 1;
        if (length < 14 || length > 1200) return null;

        var bits = new List<bool>((int)length);
        for (long i = length - 1; i >= 0; i--) bits.Add(!(n & (BigInteger.One << (int)i)).IsZero);
        return bits;
    }

    sealed class BitWriter
    {
        public readonly List<bool> Bits = new();
        public int Count => Bits.Count;
        public void Write(int value, int bits) { for (int k = bits - 1; k >= 0; k--) Bits.Add(((value >> k) & 1) == 1); }
    }

    sealed class BitReader
    {
        readonly List<bool> _bits;
        public int Position { get; private set; }
        public BitReader(List<bool> bits) { _bits = bits; }
        public int Read(int n)
        {
            if (Position + n > _bits.Count) throw new InvalidOperationException("out of bits");
            int v = 0;
            for (int k = 0; k < n; k++) v = (v << 1) | (_bits[Position++] ? 1 : 0);
            return v;
        }
    }
}
