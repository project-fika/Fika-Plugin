using System.Reflection;
using EFT;
using Fika.Core.Main.Utils;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Reconnect;

public sealed class TarkovApplication_ShowSessionResultOrMainMenu_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication).GetMethod(nameof(TarkovApplication.ShowSessionResultOrMainMenu));
    }

    [PatchPrefix]
    public static bool Prefix(TarkovApplication __instance, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        if (!FikaReconnect.IsRejoining)
        {
            return true;
        }

        __result = FikaReconnect.RejoinAfterGameEnd(__instance).ToIl2Cpp();
        return false;
    }
}
