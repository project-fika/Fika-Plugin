using JsonType;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Communications;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Http;
using Fika.Core.Networking.Models;
using Fika.Core.UI.Models;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.LocalGame;

public sealed class TarkovApplication_LocalGamePreparer_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication).GetMethod(nameof(TarkovApplication.LocalGameMatching));
    }

    [PatchPrefix]
    public static async void Prefix(TarkovApplication __instance)
    {
        ForceLoading(true);
        FikaBackendUtils.IsTutorial = FikaBackendUtils.IsTutorialLocation(__instance._raidSettings?.LocationId);
        if (FikaBackendUtils.IsTutorial)
        {
            FikaBackendUtils.RequestTutorialWorld = true;
            return;
        }
        
        try
        {
            await PrepareRaid(__instance);
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError($"LocalGameMatching: {ex}");
        }
    }

    [PatchPostfix]
    public static void Postfix(TarkovApplication __instance, Il2CppSystem.Threading.Tasks.Task __result)
    {
        _ = EndForceLoading(__result);
        if (FikaBackendUtils.IsTutorial || FikaBackendUtils.IsTransit || __result == null)
        {
            return;
        }

        // The game skips unloading when this is still set from an earlier cancelled raid. The leftover game world would
        // then close the connection of the next raid
        __instance._postRaidUnloadGameCompleted = false;

        // Disposing the game world on cancel resets the client type, so it is read before the matching runs
        _ = LeaveIfCancelled(__result, FikaBackendUtils.IsServer);
    }

    /// <summary>
    /// Pool creation, loot spawning and most other steps of a raid load run as <see cref="JobScheduler"/> continuations.
    /// Outside force mode those only get half a frame (4 ms at 120 fps), and while frames run longer than the target only
    /// every 7th one; in force mode every frame, 50 ms. The game wraps its own matching calls in SetForceMode, but joining
    /// from the main menu and reconnecting start LocalGameMatching directly and loaded at the background rate.
    /// </summary>
    private static void ForceLoading(bool enable)
    {
        if (Singleton<JobScheduler>.Instantiated)
        {
            Singleton<JobScheduler>.Instance.SetForceMode(enable);
        }
    }

    private static async Task EndForceLoading(Il2CppSystem.Threading.Tasks.Task matching)
    {
        try
        {
            if (matching != null)
            {
                await matching.AsManaged();
            }
        }
        catch (Exception)
        {
            // a cancelled or failed matching is handled by its caller and LeaveIfCancelled
        }
        finally
        {
            ForceLoading(false);
        }
    }

    private static async Task LeaveIfCancelled(Il2CppSystem.Threading.Tasks.Task matching, bool isServer)
    {
        try
        {
            await matching.AsManaged();
            return;
        }
        catch (Exception)
        {
            // A game that was created stops itself and tells the server
            if (FikaGlobals.FikaGame != null)
            {
                return;
            }
        }

        // Backing out of the loading screen ends the matching before a game exists. The host's pinger would keep its
        // match listed on the server with nobody in it
        Logger.LogInfo("Raid loading was cancelled, leaving the match");
        if (isServer)
        {
            NetManagerUtils.StopPinger();
        }

        try
        {
            FikaRequestHandler.RaidLeave(new PlayerLeftRequest(FikaBackendUtils.Profile.ProfileId));
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError($"Unable to leave the cancelled match: {ex.Message}");
        }

        if (isServer ? Singleton<FikaServer>.Instantiated : Singleton<FikaClient>.Instantiated)
        {
            NetManagerUtils.DestroyNetManager(isServer);
        }

        FikaBackendUtils.CleanUpVariables();
    }

    private static async Task PrepareRaid(TarkovApplication __instance)
    {
        Logger.LogDebug("TarkovApplication_LocalGamePreparer_Patch:Prefix");

        FikaBackendUtils.RequestFikaWorld = true;

        var isServer = FikaBackendUtils.IsServer;
        if (!isServer && !string.IsNullOrEmpty(FikaBackendUtils.HostLocationId))
        {
            if (string.Equals(__instance._raidSettings.LocationId, "sandbox", StringComparison.OrdinalIgnoreCase)
                && string.Equals(FikaBackendUtils.HostLocationId, "sandbox_high", StringComparison.OrdinalIgnoreCase))
            {
                __instance._raidSettings.SelectedLocation = __instance.Session.LocationSettings.locations.Values
                    .FirstOrDefault(IsSandboxHigh);

                FikaGlobals.DisplayMessage("Notification/HighLevelQueue".Localized(null),
                    ENotificationDurationType.Default, ENotificationIconType.Default, null);
            }

            if (string.Equals(__instance._raidSettings.LocationId, "sandbox_high", StringComparison.OrdinalIgnoreCase)
                && string.Equals(FikaBackendUtils.HostLocationId, "sandbox", StringComparison.OrdinalIgnoreCase))
            {
                __instance._raidSettings.SelectedLocation = __instance.Session.LocationSettings.locations.Values
                    .FirstOrDefault(IsSandbox);
            }
        }

        if (!FikaBackendUtils.IsTransit)
        {
#if DEBUG
            FikaGlobals.LogInfo("Creating net manager");
#endif
            NetManagerUtils.CreateNetManager(isServer);
            if (isServer)
            {
                NetManagerUtils.StartPinger();
            }
            await NetManagerUtils.InitNetManager(isServer);

            if (isServer)
            {
                var status = new SetStatusModel(FikaBackendUtils.GroupId, LobbyEntry.ELobbyStatus.COMPLETE);
                await FikaRequestHandler.UpdateSetStatus(status);
            }
        }
    }

    private static bool IsSandboxHigh(LocationSettings.Location location)
    {
        return string.Equals(location.Id, "sandbox_high", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSandbox(LocationSettings.Location location)
    {
        return string.Equals(location.Id, "sandbox", StringComparison.OrdinalIgnoreCase);
    }
}
