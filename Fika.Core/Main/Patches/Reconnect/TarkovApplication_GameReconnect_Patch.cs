using System.Reflection;
using System.Threading.Tasks;
using EFT;
using Fika.Core.Main.Utils;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Reconnect;

public sealed class TarkovApplication_GameReconnect_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication).GetMethod(nameof(TarkovApplication.GameReconnect));
    }

    [PatchPrefix]
    public static bool Prefix(TarkovApplication __instance, bool isPet, bool inTransition, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        if (inTransition)
        {
            return true;
        }

        var status = isPet ? __instance.Session.ActivePetStatus : __instance.Session.ActiveProfileStatus;
        __result = Rejoin(__instance, status.sid, isPet).ToIl2Cpp();
        return false;
    }

    private static async Task Rejoin(TarkovApplication app, string serverId, bool isScav)
    {
        if (!await FikaReconnect.Rejoin(app, serverId, isScav))
        {
            await app.ComebackToMainMenu(false, false).AsManaged();
        }
    }
}
