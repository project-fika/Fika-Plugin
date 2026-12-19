using System;
using System.Reflection;
using EFT.GlobalEvents;
using EFT.Interactive;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Flares;

/// <summary>
///     Protects the whole group from border snipers. The original only protects the player who fired the flare
/// </summary>
public class FlareShootDetectorZone_OnFlareEventRaised_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(FlareShootDetectorZone), nameof(FlareShootDetectorZone.OnFlareEventRaised));
    }

    [PatchPostfix]
    public static void Postfix(FlareShootDetectorZone __instance, FlareSuccessEvent flareEvent)
    {
        var shooter = flareEvent.FiredPlayer;
        if (!string.Equals(shooter.GroupId, FikaGlobals.FikaGroupId, StringComparison.Ordinal)
            || !__instance._shotPlayerProfiles.Contains(shooter.ProfileId)
            || !CoopHandler.TryGetCoopHandler(out var coopHandler))
        {
            return;
        }

        foreach (var player in FikaStoryTriggers.AliveHumanPlayers(coopHandler))
        {
            if (__instance._shotPlayerProfiles.Add(player.ProfileId))
            {
                GlobalEventsController.CreateEvent<FlareShootZoneEvent>().Invoke(__instance.flareTypeForHandle,
                    FlareShootZoneEvent.EZoneEventType.PlayerByPartyAddedInShotList, player.RaidId, __instance.zoneID);
            }
        }
    }
}
