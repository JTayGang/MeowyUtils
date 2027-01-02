using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace RealDebuffs.Gpu;

/// Where the icons on the game's hotbars are this frame, and which of them heal (stops). It only reads: nothing of the game's is written, so there is nothing to put back.
internal sealed unsafe class HotbarReader(IGameGui gui, Func<ActionType, uint, bool> stops)
{
    static readonly string[] Bars =
    [
        "_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03", "_ActionBar04", "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09",
        "_ActionCross", "_ActionDoubleCrossL", "_ActionDoubleCrossR",
    ];
    static readonly string[] Cards = ["ActionDetail", "ItemDetail", "ContextMenu"];
    const int PlainBars = 10, SlotsPerBar = 16, Ancestors = 24;

    readonly List<(Vector2 Lo, Vector2 Hi)> _above = new();

    public string Status { get; private set; } = "not used yet";

    public void Read(List<HotbarSlot> to)
    {
        to.Clear();
        FindWindows();
        int bars = 0;
        for (int b = 0; b < Bars.Length; b++)
        {
            var bar = (AddonActionBarBase*)gui.GetAddonByName(Bars[b]).Address;
            if (bar == null || !bar->AtkUnitBase.IsVisible || bar->AtkUnitBase.RootNode == null) continue;
            bars++;
            int count = Math.Min((int)bar->ActionBarSlotVector.LongCount, SlotsPerBar);
            for (int i = 0; i < count; i++)
            {
                ref var slot = ref bar->ActionBarSlotVector[i];
                if (slot.Icon == null || b < PlainBars && !bar->DisplayPetBar && IsEmpty(bar->RaptureHotbarId, i)) continue;
                if (Place(Picture(slot.Icon), b * SlotsPerBar + i) is { } at && !Covered(at)) to.Add(at with { Heals = Heals(bar, b, i) });
            }
        }
        Status = $"{to.Count} icons on {bars} bars";
    }

    bool Heals(AddonActionBarBase* bar, int b, int i)
    {
        var module = RaptureHotbarModule.Instance();
        if (module == null || bar->DisplayPetBar) return false;
        ref var slot = ref bar->ActionBarSlotVector[i];
        if (b < PlainBars) return module->GetSlotById(bar->RaptureHotbarId, (uint)i) is var held && held != null && Stops(held);
        // a cross hotbar may show half of another one: found by what is in it
        if (slot.ActionId <= 0) return false;
        uint set = slot.HotbarId >= 0 ? (uint)slot.HotbarId : bar->RaptureHotbarId;
        for (uint k = 0; k < SlotsPerBar; k++)
            if (module->GetSlotById(set, k) is var other && other != null && (other->ApparentActionId == (uint)slot.ActionId || other->CommandId == (uint)slot.ActionId) && Stops(other)) return true;
        return false;
    }

    bool Stops(RaptureHotbarModule.HotbarSlot* held) => held->ApparentSlotType switch
    {
        RaptureHotbarModule.HotbarSlotType.Action or RaptureHotbarModule.HotbarSlotType.PhantomAction or RaptureHotbarModule.HotbarSlotType.PvPCombo => stops(ActionType.Action, held->ApparentActionId),
        RaptureHotbarModule.HotbarSlotType.Item => stops(ActionType.Item, held->ApparentActionId),
        RaptureHotbarModule.HotbarSlotType.GeneralAction => stops(ActionType.GeneralAction, held->ApparentActionId),
        _ => false,
    };

    static bool IsEmpty(int bar, int slot)
    {
        var module = RaptureHotbarModule.Instance();
        var held = module == null ? null : module->GetSlotById((uint)bar, (uint)slot);
        return held != null && held->CommandType == RaptureHotbarModule.HotbarSlotType.Empty;
    }

    /// The picture inside an icon; the icon's own node is a little larger, with its frame.
    static AtkResNode* Picture(AtkComponentNode* icon)
    {
        var c = icon->Component;
        if (c != null && c->GetComponentType() == ComponentType.Icon && ((AtkComponentIcon*)c)->IconImage is var image && image != null) return &image->AtkResNode;
        return &icon->AtkResNode;
    }

    static HotbarSlot? Place(AtkResNode* node, int key)
    {
        float scale = 1f, alpha = 1f;
        int up = 0;
        for (var n = node; n != null && up < Ancestors; n = n->ParentNode, up++)
        {
            if (!n->IsVisible()) return null;
            scale *= n->ScaleX; alpha *= n->Color.A / 255f;
        }
        float side = node->Width * scale;
        return side is > 4f and < 400f && alpha > 0.01f && float.IsFinite(node->ScreenX + node->ScreenY) ? new HotbarSlot(new Vector2(node->ScreenX, node->ScreenY), side, alpha, key) : null;
    }

    /// The game's own windows and tooltips, which lie over the hotbars: an icon beneath one is left alone, or its cover would be painted over them.
    void FindWindows()
    {
        _above.Clear();
        var manager = RaptureAtkUnitManager.Instance();
        if (manager != null)
            foreach (var entry in manager->AtkUnitManager.AllLoadedUnitsList.Entries)
                if (entry.Value != null && entry.Value->WindowNode != null) Above(entry.Value);
        foreach (var name in Cards) Above((AtkUnitBase*)gui.GetAddonByName(name).Address);
    }

    void Above(AtkUnitBase* unit)
    {
        if (unit == null || !unit->IsVisible || unit->RootNode == null || !unit->RootNode->IsVisible()) return;
        Vector2 lo = new(unit->X, unit->Y);
        _above.Add((lo, lo + new Vector2(unit->RootNode->Width, unit->RootNode->Height) * unit->Scale));
    }

    bool Covered(in HotbarSlot s)
    {
        foreach (var (lo, hi) in _above)
            if (s.Min.X < hi.X && s.Min.Y < hi.Y && s.Min.X + s.Side > lo.X && s.Min.Y + s.Side > lo.Y) return true;
        return false;
    }
}
