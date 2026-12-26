using EFT.Airdrop;
using System.Reflection;
using Comfort.Common;
using Fika.Core.Main.HostClasses;
using SPTushonka.Reflection.Patching;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.Patches.Airdrops;

public class ServerAirDrop_UpdateOfflineClientLogic_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ServerAirDrop)
            .GetMethod(nameof(ServerAirDrop.UpdateOfflineClientLogic));
    }

    [PatchPostfix]
    public static void Postfix(EFT.Airdrop.ServerAirDrop __instance)
    {
        if (FikaBackendUtils.IsTutorial)
        {
            return;
        }

        // Released while the raid is torn down
        var gameWorld = Singleton<FikaHostGameWorld>.Instance;
        if (gameWorld == null || gameWorld.FikaHostWorld == null)
        {
            return;
        }

        gameWorld.FikaHostWorld.AddAirdropState(__instance);
    }
}
