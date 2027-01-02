// © 2026 Lacyway All Rights Reserved

using System.Reflection;
using EFT;
using EFT.UI.DragAndDrop;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.UI.Patches;

/// <summary>
/// Skips updating a slot after another player moved its item into a container you haven't searched. <br/>
/// Slots have no image for unsearched items
/// </summary>
public class SlotItemView_UpdateInfo_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(SlotItemView).GetMethod(nameof(SlotItemView.UpdateInfo));
    }

    [PatchPrefix]
    public static bool Prefix(SlotItemView __instance)
    {
        var item = __instance.Item;
        return item?.CurrentAddress?.Container is not ISearchableContainer
            || __instance.ItemController.SearchController.IsItemKnown(item);
    }
}
