using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.GameTriggers;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Fika.Core.Main.Patches.Triggers;

public static class TriggerZonePatches
{
    public class Enter : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerZone), nameof(TriggerZone.OnTriggerEnter));
        }

        [PatchPrefix]
        public static bool Prefix(TriggerZone __instance, Collider other)
        {
            var sync = FikaTriggerSync.Instance;
            return sync == null || sync.HandleZoneCollision(__instance, other, true);
        }
    }

    public class Exit : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerZone), nameof(TriggerZone.OnTriggerExit));
        }

        [PatchPrefix]
        public static bool Prefix(TriggerZone __instance, Collider other)
        {
            var sync = FikaTriggerSync.Instance;
            return sync == null || sync.HandleZoneCollision(__instance, other, false);
        }
    }

    // This zone watches each player's hands, so the machine owning the player runs it and sends what it emits
    public class TakeWeaponEnter : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerTakeWeaponInHandsZone), nameof(TriggerTakeWeaponInHandsZone.OnTriggerEnter));
        }

        [PatchPrefix]
        public static bool Prefix(Collider other)
        {
            return IsOwnedCollider(other);
        }
    }

    public class TakeWeaponExit : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerTakeWeaponInHandsZone), nameof(TriggerTakeWeaponInHandsZone.OnTriggerExit));
        }

        [PatchPrefix]
        public static bool Prefix(Collider other)
        {
            return IsOwnedCollider(other);
        }
    }

    private static bool IsOwnedCollider(Collider other)
    {
        var player = Singleton<GameWorld>.Instance?.GetPlayerByCollider(other);
        return player == null || FikaTriggerSync.RunsForOwner(player);
    }
}
