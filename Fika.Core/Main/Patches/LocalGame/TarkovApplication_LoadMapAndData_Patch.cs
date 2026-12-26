using System.Reflection;
using System.Threading.Tasks;
using EFT;
using Fika.Core.Main.Utils;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using CancellationToken = Il2CppSystem.Threading.CancellationToken;

namespace Fika.Core.Main.Patches.LocalGame;

/// <summary>
///     Waits for the raid to be started while the stash can still be used. The game loads the player's gear and takes
///     the raid profile after this method, so changes made during the wait end up in the raid
/// </summary>
public class TarkovApplication_LoadMapAndData_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication).GetMethod(nameof(TarkovApplication.LoadMapAndData));
    }

    [PatchPostfix]
    public static void Postfix(TarkovApplication __instance, CancellationToken cancellationToken,
        ref Il2CppSystem.Threading.Tasks.Task<ClientGameWorld> __result)
    {
        if (FikaBackendUtils.IsTutorial || FikaBackendUtils.IsHeadless || FikaBackendUtils.IsTransit
            || FikaBackendUtils.IsReconnect)
        {
            return;
        }

        __result = WaitForStart(__instance, __result, cancellationToken).ToIl2Cpp();
    }

    private static async Task<ClientGameWorld> WaitForStart(TarkovApplication application,
        Il2CppSystem.Threading.Tasks.Task<ClientGameWorld> loading, CancellationToken cancellationToken)
    {
        var gameWorld = await loading.AsManaged();
        if (!cancellationToken.IsCancellationRequested)
        {
            await RaidLobby.WaitForStart(application, cancellationToken);
        }

        return gameWorld;
    }
}
