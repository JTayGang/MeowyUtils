using Dalamud.Plugin.Services;
using CharacterStruct = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using Effect = FFXIVClientStructs.FFXIV.Client.Game.Character.EffectContainer.StatusEffect;

namespace RealDebuffs.Posing;

/// Soaks the local character with the game's own wet look, by the flag group pose sets (Glamourer's "Force Wetness" sets the same one).
/// Only on this PC. A character who was wet already is left so afterwards.
internal sealed unsafe class BodyWetness(IObjectTable objects, IFramework framework, IPluginLog log) : IDisposable
{
    nint _ours;     // whose flag was set here

    public string Status { get; private set; } = "not used yet";

    /// Once a frame, on the game's thread. The game or Glamourer may clear the flag when it redraws the character, so it is set again as needed.
    public void Set(nint character, bool wet)
    {
        if (character == 0) return;
        if (_ours != character) _ours = 0;     // someone else now: what was set is gone with the last one
        var c = (CharacterStruct*)character;
        if (wet)
        {
            if ((c->Effects.StatusEffects & Effect.IsGPoseWet) != 0) return;
            c->Effects.StatusEffects |= Effect.IsGPoseWet; _ours = character; Status = "soaked";
        }
        else if (_ours != 0) { c->Effects.StatusEffects &= ~Effect.IsGPoseWet; _ours = 0; Status = "dry again"; }
    }

    public void Clear() { if (_ours != 0) Set(objects.LocalPlayer?.Address ?? 0, false); }

    public void Dispose()
    {
        if (_ours == 0) return;
        try { framework.RunOnFrameworkThread(Clear).Wait(500); }
        catch (Exception ex) { log.Debug(ex, "RealDebuffs: could not dry the character on unloading."); }
    }
}
