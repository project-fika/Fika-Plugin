using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.PlayerPatches;

/// <summary>
///     Sends the rangefinder and the radio transmitter through <see cref="FikaPlayer"/>. The game calls a generic method
///     for them and does not reach the override, so other players never see the item
/// </summary>
public static class Player_ProceedUsableItem_Patches
{
    public class Player_ProceedPortableRangeFinder_Patch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(Player).GetMethod(nameof(Player.ProceedPortableRangeFinder));
        }

        [PatchPrefix]
        public static bool Prefix(Player __instance, PortableRangeFinder item, Callback<IHandsController> completeCallback, bool scheduled)
        {
            return RunOriginal<PortableRangeFinderController>(__instance, item, completeCallback, scheduled);
        }
    }

    public class Player_ProceedRadioTransmitter_Patch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(Player).GetMethod(nameof(Player.ProceedRadioTransmitter));
        }

        [PatchPrefix]
        public static bool Prefix(Player __instance, RadioTransmitter item, Callback<IHandsController> completeCallback, bool scheduled)
        {
            return RunOriginal<RadioTransmitterController>(__instance, item, completeCallback, scheduled);
        }
    }

    private static bool RunOriginal<T>(Player player, Item item, Callback<IHandsController> completeCallback, bool scheduled)
        where T : Player.UsableItemController
    {
        if (player is not FikaPlayer fikaPlayer)
        {
            return true;
        }

        fikaPlayer.Proceed<T>(item, new Action<Result<IUsableItemController>>(result => Player.Call(result, completeCallback)), scheduled);
        return false;
    }
}
