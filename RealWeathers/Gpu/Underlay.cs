using Dalamud.Bindings.ImGui;

namespace RealWeathers.Gpu;

/// Puts the weather at the very bottom of ImGui's background list. Other plugins draw there too, toolbars (UmbraXIV) among them, and who comes first is chance:
/// the picture stands in for the game's own pixels and would paint away what is there already. Effects of the whole screen (RealDebuffs) belong over the weather as well.
internal static unsafe class Underlay
{
    public static void Lay(ImDrawListPtr list, ImTextureID picture, Vector2 size)
    {
        list.AddImage(picture, Vector2.Zero, size, Vector2.Zero, Vector2.One, 0xFFFFFFFF);
        ref var commands = ref list.Handle->CmdBuffer;
        // the picture has a command to itself, and an empty one comes after it. Each says by itself where its corners are, so they may change places
        int at = commands.Size - 2;
        if (at <= 0) return;
        var ours = commands.Data[at];
        for (int i = at; i > 0; i--) commands.Data[i] = commands.Data[i - 1];
        commands.Data[0] = ours;
    }
}
