using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.PlayerPatches;

public class RecorderHandsController_SetTapeObject_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player.RecorderHandsController).GetMethod(nameof(Player.RecorderHandsController.SetTapeObject));
    }

    [PatchPrefix]
    public static bool Prefix(Item tapeItem)
    {
        // Picked up tapes are not sent to the other players, so their copy of the recorder has no tape to show
        return tapeItem != null;
    }
}
