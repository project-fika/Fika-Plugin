using System.Reflection;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Players;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.PlayerPatches;

public class ExfiltrationPoint_ResolveTransferPaymentCount_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ExfiltrationPoint).GetMethod(nameof(ExfiltrationPoint.ResolveTransferPaymentCount));
    }

    [PatchPrefix]
    public static bool Prefix(IPlayer player, ref int __result)
    {
        if (player is not ObservedPlayer observedPlayer || observedPlayer.ExfiltrationPayment <= 0)
        {
            return true;
        }

        __result = observedPlayer.ExfiltrationPayment;
        return false;
    }
}
