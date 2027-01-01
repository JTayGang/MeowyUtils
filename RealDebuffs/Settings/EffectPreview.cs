using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

/// Preview an effect without a debuff: visual only (never triggers the chat lockout), temporary, nothing saved.
internal static class EffectPreview
{
    public const float Seconds = 100f;

    private static readonly Dictionary<DebuffKind, long> EndsAt = new();
    private static readonly Dictionary<DebuffKind, Vector4?> ForcedColor = new();
    private static readonly Dictionary<DebuffKind, Look> ForcedLooks = new();
    private static readonly Dictionary<DebuffKind, int> ForcedStacks = new();

    /// Bumps when a forced look changes, so the manager re-resolves its inputs.
    public static int Version { get; private set; }

    /// The looks of previews still on screen.
    public static IEnumerable<Look> ActiveLooks()
    {
        foreach (var kv in ForcedLooks)
            if (IsForced(kv.Key)) yield return kv.Value;
    }

    /// Previews a full look (materials and both colours), not just a colour.
    public static void ForceLook(Look look)
    {
        Force(look.Kind, true, look.BodyColor?.Resolve(Environment.TickCount64));
        ForcedLooks[look.Kind] = look;
        Version++;
    }

    /// Re-applies a look to a running preview without restarting its timer.
    public static void UpdateForcedLook(Look look)
    {
        if (!IsForced(look.Kind)) return;
        ForcedColor[look.Kind] = look.BodyColor?.Resolve(Environment.TickCount64);
        ForcedLooks[look.Kind] = look;
        Version++;
    }

    /// Removes expired previews and invalidates cached material/modifier overrides once.
    public static void ExpirePreviews()
    {
        long now = Environment.TickCount64;
        List<DebuffKind>? expired = null;
        foreach (var (kind, end) in EndsAt)
            if (end > 0 && end <= now)
                (expired ??= new List<DebuffKind>()).Add(kind);

        if (expired is null) return;
        foreach (var kind in expired)
        {
            EndsAt.Remove(kind);
            ForcedColor.Remove(kind);
            ForcedLooks.Remove(kind);
        }
        Version++;
    }

    public static bool IsForced(DebuffKind kind) =>
        EndsAt.TryGetValue(kind, out long end) && end > Environment.TickCount64;

    public static Vector4? GetForcedColor(DebuffKind kind) =>
        IsForced(kind) && ForcedColor.TryGetValue(kind, out var c) ? c : null;

    /// When a running preview ends (Environment.TickCount64), or 0.
    public static long EndsAtMs(DebuffKind kind) => EndsAt.GetValueOrDefault(kind);

    public static void SetForcedStacks(DebuffKind kind, int stacks) => ForcedStacks[kind] = stacks;

    public static int GetForcedStacks(DebuffKind kind) => ForcedStacks.GetValueOrDefault(kind, 1);

    public static void Force(DebuffKind kind, bool on) => Force(kind, on, null);

    public static void Force(DebuffKind kind, bool on, Vector4? color)
    {
        if (!on)
        {
            EndsAt.Remove(kind);
            ForcedColor.Remove(kind);
            if (ForcedLooks.Remove(kind)) Version++;
            return;
        }

        EndsAt[kind] = Environment.TickCount64 + (long)(Seconds * 1000f);
        ForcedColor[kind] = color;
        if (ForcedLooks.Remove(kind)) Version++;
    }

    public static void StopAll()
    {
        if (EndsAt.Count == 0 && ForcedColor.Count == 0 && ForcedLooks.Count == 0) return;
        EndsAt.Clear();
        ForcedColor.Clear();
        ForcedLooks.Clear();
        Version++;
    }
}

/// "Test effects" section: switches a preview on per effect, with a stack slider for those that stack.
internal static class EffectPreviewPanel
{
    public static void Draw(Func<DebuffKind, bool> isShowing, IReadOnlyList<ISceneEffect> effects)
    {
        ImGui.Separator();
        if (!ImGui.CollapsingHeader("Test effects (dev only)")) return;

        // Own ID scope: labels repeat the settings checkboxes and ImGui would otherwise sync them.
        ImGui.PushID("TestTools");
        try
        {
            ImGui.TextWrapped($"Previews each effect for {EffectPreview.Seconds:0}s. Visual only; effects disabled above stay hidden.");

            long now = Environment.TickCount64;
            foreach (var effect in effects)
            {
                var kind = effect.Kind;
                bool on = EffectPreview.IsForced(kind);
                if (ImGui.Checkbox(effect.DisplayName, ref on))
                    EffectPreview.Force(kind, on);

                if (EffectPreview.EndsAtMs(kind) is var end && end > now)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"{(end - now + 999) / 1000}s");

                    if (effect is IReceivesStacks)
                    {
                        int stacks = EffectPreview.GetForcedStacks(kind);
                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(120f);
                        if (ImGui.SliderInt($"stacks##{kind}", ref stacks, 1, 16)) EffectPreview.SetForcedStacks(kind, stacks);
                    }
                }

                if (!isShowing(kind))
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("(off in settings)");
                }
            }

            if (ImGui.Button("All off"))
                EffectPreview.StopAll();
        }
        finally
        {
            ImGui.PopID();
        }
    }
}
