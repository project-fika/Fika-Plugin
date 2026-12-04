using System.Reflection;
using CommonAssets.Scripts.Game.GameTriggers.Handlers;
using CommonAssets.Scripts.Game.Terminal;
using EFT.GameTriggers;
using EFT.GlobalEvents;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Triggers;

public static class TriggerAuthorityPatches
{
    public class HasAuthorityStatic : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BaseTriggerHandler), nameof(BaseTriggerHandler.HasAuthorityStatic));
        }

        [PatchPostfix]
        public static void Postfix(ref bool __result)
        {
            if (FikaTriggerSync.ActiveOnClient && !FikaTriggerSync.ForceAuthority)
            {
                __result = false;
            }
        }
    }
    
    public class CompleteQuestConditionStart : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerCompleteQuestCondition), nameof(HandlerCompleteQuestCondition.Start));
        }

        [PatchPrefix]
        public static void Prefix()
        {
            FikaTriggerSync.BeginForceAuthority();
        }

        [PatchFinalizer]
        public static void Finalizer()
        {
            FikaTriggerSync.EndForceAuthority();
        }
    }

    public class CompleteQuestConditionHandleTrigger : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerCompleteQuestCondition), nameof(HandlerCompleteQuestCondition.HandleTrigger));
        }

        [PatchPrefix]
        public static bool Prefix(TriggerEvent triggerEvent)
        {
            return triggerEvent == null || FikaTriggerSync.RunsForOwner(triggerEvent.OriginPlayerRaidId);
        }
    }

    public class RequirementsInput : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerRequirements), "OnInputTrigger");
        }

        [PatchPrefix]
        public static bool Prefix(HandlerRequirements __instance, TriggerEvent triggerEvent)
        {
            return triggerEvent == null || FikaTriggerSync.RunsRequirementCheck(__instance._triggerRequirement, triggerEvent.OriginPlayerRaidId);
        }
    }

    public class RequirementsWithFailedTriggerInput : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerRequirementsWithFailedTrigger), "OnInputTrigger");
        }

        [PatchPrefix]
        public static bool Prefix(HandlerRequirementsWithFailedTrigger __instance, TriggerEvent triggerEvent)
        {
            return triggerEvent == null || FikaTriggerSync.RunsRequirementCheck(__instance._triggerRequirement, triggerEvent.OriginPlayerRaidId);
        }
    }

    public class RemoveItem : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerRemoveItem), "OnTriggerEvent");
        }

        [PatchPrefix]
        public static bool Prefix(TriggerEvent triggerEvent)
        {
            return triggerEvent == null || FikaTriggerSync.RunsForOwner(triggerEvent.OriginPlayerRaidId);
        }
    }

    public class FlareSuccessStart : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerFlareSuccess), nameof(TriggerFlareSuccess.Start));
        }

        [PatchPrefix]
        public static void Prefix()
        {
            FikaTriggerSync.BeginForceAuthority();
        }

        [PatchFinalizer]
        public static void Finalizer()
        {
            FikaTriggerSync.EndForceAuthority();
        }
    }

    public class FlareSuccess : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggerFlareSuccess), nameof(TriggerFlareSuccess.OnFlareSuccess));
        }

        [PatchPrefix]
        public static bool Prefix(FlareSuccessEvent flareEvent)
        {
            return flareEvent != null && FikaTriggerSync.RunsForOwner(flareEvent._firedPlayer);
        }
    }

    public class RandomChance : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(HandlerRandomChance), "OnTriggerEvent");
        }

        [PatchPrefix]
        public static bool Prefix()
        {
            return !FikaTriggerSync.ActiveOnClient;
        }
    }

    public class ElectricalCabinetSelectorStart : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ElectricalCabinetSelector), nameof(ElectricalCabinetSelector.Start));
        }

        [PatchPrefix]
        public static bool Prefix()
        {
            return !FikaTriggerSync.ActiveOnClient;
        }
    }
}
