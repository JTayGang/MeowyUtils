// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/Registry/Registry.cs. Everything below the closing marker is byte-identical to the source. ----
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
using System.Collections.Concurrent;
using System.Reflection;

namespace RealDebuffs.Effects.Framework;

public enum SlotType { Stroke, Particle, Region }

/// Which region layer a slot drives: regions with an edge mask are EdgeGlow, the rest FlatFill.
public enum RegionKind { FlatFill, EdgeGlow }

/// One material slot an effect exposes to the UI; Hero is what a "made of X" body replaces, Modifier the particle layer "with X" replaces.
public readonly record struct SwappableSlot(SlotType Type, PrimitiveRole Role, string Label, string DefaultMaterial, RegionKind Region = default, bool Hero = false, bool Modifier = false)
{
    /// Role for strokes and particles, region layer for regions.
    public int Key => Type == SlotType.Region ? (int)Region : (int)Role;
}

/// E.g. Slot.Particle(PrimitiveRole.Ember, "Flames", "particle.ember", hero: true); at most one hero and one modifier per effect.
public static class Slot
{
    public static SwappableSlot Stroke(PrimitiveRole role, string label, string material, bool hero = false) => new(SlotType.Stroke, role, label, material, Hero: hero);
    public static SwappableSlot Particle(PrimitiveRole role, string label, string material, bool hero = false, bool modifier = false) => new(SlotType.Particle, role, label, material, Hero: hero, Modifier: modifier);
    public static SwappableSlot Region(RegionKind kind, string label, string material, bool hero = false) => new(SlotType.Region, PrimitiveRole.MainStroke, label, material, kind, hero);
}

public interface IHasSwappableSlots
{
    IReadOnlyList<SwappableSlot> Slots { get; }
}

/// Every effect's slots and defaults, registered once by Plugin.
public static class EffectRegistry
{
    static readonly Dictionary<(DebuffKind, SlotType, int), string> Defaults = new();
    static readonly Dictionary<DebuffKind, SwappableSlot[]> SlotsByKind = new();
    static readonly Dictionary<DebuffKind, SwappableSlot> BodyByKind = new();
    static readonly Dictionary<DebuffKind, SwappableSlot> ModifierByKind = new();
    static DebuffKind[]? _kinds;

    public static void Register(ISceneEffect effect)
    {
        if (effect is not IHasSwappableSlots withSlots) return;

        var slots = withSlots.Slots.ToArray();
        if (slots.Length == 0) return;

        SlotsByKind[effect.Kind] = slots;
        BodyByKind.Remove(effect.Kind);
        ModifierByKind.Remove(effect.Kind);
        foreach (var s in slots)
        {
            if (s.Hero) BodyByKind.TryAdd(effect.Kind, s);
            if (s.Modifier) ModifierByKind.TryAdd(effect.Kind, s);
        }
        _kinds = null;

        foreach (var slot in slots)
            Defaults[(effect.Kind, slot.Type, slot.Key)] = slot.DefaultMaterial;
    }

    public static string? DefaultFor(DebuffKind kind, SlotType type, PrimitiveRole role) =>
        Defaults.GetValueOrDefault((kind, type, (int)role));

    public static string? DefaultFor(DebuffKind kind, RegionKind region) =>
        Defaults.GetValueOrDefault((kind, SlotType.Region, (int)region));

    /// The slot "made of X" replaces.
    public static SwappableSlot? BodyFor(DebuffKind kind) => BodyByKind.TryGetValue(kind, out var s) ? s : null;

    /// The particle slot "with X" replaces; null means a stroke body's shed (emit axis) takes the modifier instead.
    public static SwappableSlot? ModifierFor(DebuffKind kind) => ModifierByKind.TryGetValue(kind, out var s) ? s : null;

    public static SwappableSlot[] SlotsFor(DebuffKind kind) =>
        SlotsByKind.GetValueOrDefault(kind) ?? Array.Empty<SwappableSlot>();

    public static DebuffKind[] KindsWithSlots =>
        _kinds ??= SlotsByKind.Keys.OrderBy(k => k.ToString(), StringComparer.OrdinalIgnoreCase).ToArray();
}

/// Finds every ISceneEffect with a public parameterless constructor, sorted by DrawOrder, then Kind; call once from Plugin.
public static class EffectDiscovery
{
    static IReadOnlyList<ISceneEffect>? _cached;

    public static IReadOnlyList<ISceneEffect> Discover()
    {
        if (_cached != null) return _cached;

        var found = new List<ISceneEffect>();
        var assembly = typeof(EffectDiscovery).Assembly;

        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract || type.IsInterface) continue;
            if (!typeof(ISceneEffect).IsAssignableFrom(type)) continue;
            if (type.GetConstructor(Type.EmptyTypes) == null) continue;

            if (Activator.CreateInstance(type) is ISceneEffect effect)
                found.Add(effect);
        }

        _cached = found.OrderBy(e => e.DrawOrder).ThenBy(e => e.Kind).ToArray();
        return _cached;
    }
}

/// Materials by name, found by reflection (IMaterialPacks plus public parameterless materials); Vocabulary maps a NaturalLanguageWord to a name.
public static class MaterialRegistry
{
    public const string FallbackStroke = "stroke.simple";
    const string FallbackParticleName = "particle.spark";

    static readonly Dictionary<string, IStrokeMaterial>   Strokes   = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, IParticleMaterial> Particles = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, IRegionMaterial>   Regions   = new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] RoleFallbacks = BuildRoleFallbacks();

    public static IReadOnlyList<IMaterial> AllMaterials { get; }
    public static IReadOnlyDictionary<string, string> Vocabulary { get; }
    public static IReadOnlyList<string> StrokeNames { get; }
    public static IReadOnlyList<string> ParticleNames { get; }
    public static IReadOnlyList<string> RegionNames { get; }

    /// Duplicate names and words found while registering.
    public static IReadOnlyList<string> Problems { get; }

    static MaterialRegistry()
    {
        var problems = new List<string>();
        var found = new List<IMaterial>();

        foreach (var type in typeof(MaterialRegistry).Assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null) continue;

            if (typeof(IMaterialPack).IsAssignableFrom(type))
                found.AddRange(((IMaterialPack)Activator.CreateInstance(type)!).Materials);
            else if (typeof(IMaterial).IsAssignableFrom(type))
                found.Add((IMaterial)Activator.CreateInstance(type)!);
        }

        found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        var all = new List<IMaterial>(found.Count);
        foreach (var m in found)
        {
            bool added = m switch
            {
                IStrokeMaterial s   => Strokes.TryAdd(s.Name, s),
                IParticleMaterial p => Particles.TryAdd(p.Name, p),
                IRegionMaterial r   => Regions.TryAdd(r.Name, r),
                _                   => false,
            };
            if (added) all.Add(m);
            else problems.Add($"material \"{m.Name}\" is registered twice or has no material kind");
        }

        var vocabulary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in all)
            foreach (var word in m.NaturalLanguageWords)
                if (!vocabulary.TryAdd(word, m.Name))
                    problems.Add($"word \"{word}\" is claimed by both \"{vocabulary[word]}\" and \"{m.Name}\"");

        AllMaterials = all;
        Vocabulary = vocabulary;
        StrokeNames = Strokes.Keys.ToArray();
        ParticleNames = Particles.Keys.ToArray();
        RegionNames = Regions.Keys.ToArray();
        Problems = problems;
    }

    public static IStrokeMaterial? TryGetStroke(string name) => Strokes.GetValueOrDefault(name);
    public static IParticleMaterial? TryGetParticle(string name) => Particles.GetValueOrDefault(name);
    public static IRegionMaterial? TryGetRegion(string name) => Regions.GetValueOrDefault(name);

    /// The particle drawn for a role when no slot names one.
    public static string FallbackParticle(PrimitiveRole role) =>
        (uint)role < (uint)RoleFallbacks.Length && RoleFallbacks[(int)role] is { } name ? name : FallbackParticleName;

    public static string FallbackRegion(RegionKind kind) =>
        kind == RegionKind.EdgeGlow ? "region.edge-glow" : "region.flat-fill";

    static string[] BuildRoleFallbacks()
    {
        var table = new string[(int)Enum.GetValues<PrimitiveRole>().Max() + 1];
        foreach (var field in typeof(PrimitiveRole).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetCustomAttribute<FallbackAttribute>() is { } fallback)
                table[(int)field.GetValue(null)!] = fallback.Material;
        return table;
    }
}

/// Persisted override keys: "{Kind}.{Stroke|Particle}.{Role}", "{Kind}.Region.{EdgeGlow|FlatFill}", "{Kind}.Stroke.{Role}.Emit".
public static class MaterialOverrideKey
{
    static readonly ConcurrentDictionary<(DebuffKind, SlotType, PrimitiveRole), string> ForKeys = new();
    static readonly ConcurrentDictionary<(DebuffKind, RegionKind), string> RegionKeys = new();
    static readonly ConcurrentDictionary<(DebuffKind, PrimitiveRole), string> EmitKeys = new();

    public static string For(DebuffKind kind, SlotType type, PrimitiveRole role) =>
        ForKeys.GetOrAdd((kind, type, role), static k => $"{k.Item1}.{k.Item2}.{k.Item3}");

    public static string ForRegion(DebuffKind kind, RegionKind region) =>
        RegionKeys.GetOrAdd((kind, region), static k => $"{k.Item1}.Region.{k.Item2}");

    public static string ForStrokeEmit(DebuffKind kind, PrimitiveRole role) =>
        EmitKeys.GetOrAdd((kind, role), static k => $"{k.Item1}.Stroke.{k.Item2}.Emit");

    /// The key a slot persists its override under.
    public static string For(DebuffKind kind, in SwappableSlot slot) =>
        slot.Type == SlotType.Region ? ForRegion(kind, slot.Region) : For(kind, slot.Type, slot.Role);
}

/// How a stroke role is drawn and shed: its material, and the particle emitter that replaces what it sheds, if the user chose one.
public readonly record struct StrokeRoute(IStrokeMaterial? Material, IParticleMaterial? Emitter, string? EmitName, bool Swapped);

/// Resolves (owner, role) to a material: user override, effect slot default, role fallback; cached until the override set changes.
public sealed class MaterialResolver
{
    IReadOnlyDictionary<string, string>? _overrides;
    readonly Dictionary<(DebuffKind, PrimitiveRole), StrokeRoute> _strokes = new();
    readonly Dictionary<(DebuffKind, PrimitiveRole), IParticleMaterial?> _particles = new();
    readonly Dictionary<(DebuffKind, RegionKind), IRegionMaterial?> _regions = new();

    /// Replace the dictionary instance to change overrides; the same instance keeps its cache.
    public IReadOnlyDictionary<string, string>? Overrides
    {
        get => _overrides;
        set
        {
            if (ReferenceEquals(value, _overrides)) return;
            _overrides = value;
            _strokes.Clear();
            _particles.Clear();
            _regions.Clear();
        }
    }

    public StrokeRoute Stroke(DebuffKind owner, PrimitiveRole role)
    {
        if (_strokes.TryGetValue((owner, role), out var route)) return route;

        string? emitName = _overrides?.GetValueOrDefault(MaterialOverrideKey.ForStrokeEmit(owner, role));
        string? declared = EffectRegistry.DefaultFor(owner, SlotType.Stroke, role);
        string name = _overrides?.GetValueOrDefault(MaterialOverrideKey.For(owner, SlotType.Stroke, role))
                      ?? declared ?? MaterialRegistry.FallbackStroke;

        route = new(
            MaterialRegistry.TryGetStroke(name) ?? MaterialRegistry.TryGetStroke(MaterialRegistry.FallbackStroke),
            emitName is null ? null : MaterialRegistry.TryGetParticle(emitName),
            emitName,
            Swapped: emitName is not null || (declared is not null && !string.Equals(name, declared, StringComparison.OrdinalIgnoreCase)));
        _strokes[(owner, role)] = route;
        return route;
    }

    public IParticleMaterial? Particle(DebuffKind owner, PrimitiveRole role)
    {
        if (_particles.TryGetValue((owner, role), out var material)) return material;

        string name = _overrides?.GetValueOrDefault(MaterialOverrideKey.For(owner, SlotType.Particle, role))
                      ?? EffectRegistry.DefaultFor(owner, SlotType.Particle, role)
                      ?? MaterialRegistry.FallbackParticle(role);
        material = Named(name, role);
        _particles[(owner, role)] = material;
        return material;
    }

    /// A particle's material: the one it names (set by emit-axis overrides), else its slot's.
    public IParticleMaterial? Particle(in ParticlePrimitive p) =>
        p.MaterialName is { } forced ? Named(forced, p.Role) : Particle(p.Owner, p.Role);

    public IRegionMaterial? Region(DebuffKind owner, RegionKind kind)
    {
        if (_regions.TryGetValue((owner, kind), out var material)) return material;

        string name = _overrides?.GetValueOrDefault(MaterialOverrideKey.ForRegion(owner, kind))
                      ?? EffectRegistry.DefaultFor(owner, kind)
                      ?? MaterialRegistry.FallbackRegion(kind);
        material = MaterialRegistry.TryGetRegion(name) ?? MaterialRegistry.TryGetRegion(MaterialRegistry.FallbackRegion(kind));
        _regions[(owner, kind)] = material;
        return material;
    }

    static IParticleMaterial? Named(string name, PrimitiveRole role) =>
        MaterialRegistry.TryGetParticle(name) ?? MaterialRegistry.TryGetParticle(MaterialRegistry.FallbackParticle(role));
}

/// Cross-checks effects, slots and materials; returns what would silently misbehave at runtime.
public static class RegistryAudit
{
    public static List<string> Run(IEnumerable<ISceneEffect> effects)
    {
        var problems = new List<string>(MaterialRegistry.Problems);

        var registered = MaterialRegistry.AllMaterials.Select(m => m.GetType()).ToHashSet();
        foreach (var type in typeof(RegistryAudit).Assembly.GetTypes())
            if (type.IsClass && !type.IsAbstract && typeof(IMaterial).IsAssignableFrom(type) && !registered.Contains(type))
                problems.Add($"{type.Name} is a material nothing registers; give it a public parameterless constructor or add it to an IMaterialPack");

        foreach (var m in MaterialRegistry.AllMaterials)
        {
            if (m.NaturalLanguageWords.Length == 0 && m is not IRegionMaterial && m.Name != MaterialRegistry.FallbackStroke)
                problems.Add($"material \"{m.Name}\" declares no NaturalLanguageWords, so \"made of X\" can't select it");

            if (m is IStrokeMaterial s)
            {
                CheckEmissions(m.Name, s.Emissions, problems);
                foreach (var hit in s.ImpactEmissions) CheckRender(m.Name, hit.RenderMaterial, problems);
            }
            else if (m is IParticleMaterial p) CheckEmissions(m.Name, p.Emissions, problems);
        }

        foreach (var effect in effects)
            foreach (var slot in EffectRegistry.SlotsFor(effect.Kind))
            {
                bool exists = slot.Type switch
                {
                    SlotType.Stroke   => MaterialRegistry.TryGetStroke(slot.DefaultMaterial) is not null,
                    SlotType.Particle => MaterialRegistry.TryGetParticle(slot.DefaultMaterial) is not null,
                    _                 => MaterialRegistry.TryGetRegion(slot.DefaultMaterial) is not null,
                };
                if (!exists) problems.Add($"{effect.Kind}: slot \"{slot.Label}\" defaults to unknown {slot.Type.ToString().ToLowerInvariant()} material \"{slot.DefaultMaterial}\"");
            }

        var roster = effects.ToList();
        foreach (var effect in roster)
        {
            var slots = EffectRegistry.SlotsFor(effect.Kind);
            if (slots.Count(s => s.Hero) > 1) problems.Add($"{effect.Kind}: more than one hero (body) slot; words can only swap one");
            if (slots.Count(s => s.Modifier) > 1) problems.Add($"{effect.Kind}: more than one modifier slot; words can only swap one");
            if (slots.Any(s => s.Hero && s.Modifier)) problems.Add($"{effect.Kind}: a slot is both body and modifier");
        }

        problems.AddRange(new Lexicon(roster).Problems);

        foreach (var role in Enum.GetValues<PrimitiveRole>())
            if (MaterialRegistry.TryGetParticle(MaterialRegistry.FallbackParticle(role)) is null)
                problems.Add($"role {role} falls back to unknown particle \"{MaterialRegistry.FallbackParticle(role)}\"");

        return problems;
    }

    static void CheckEmissions(string owner, ReadOnlySpan<StrokeEmission> emissions, List<string> problems)
    {
        foreach (var e in emissions) CheckRender(owner, e.RenderMaterial, problems);
    }

    static void CheckRender(string owner, string? name, List<string> problems)
    {
        if (name is not null && MaterialRegistry.TryGetParticle(name) is null)
            problems.Add($"{owner} sheds unknown particle material \"{name}\"");
    }
}
