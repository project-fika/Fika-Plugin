using System.Reflection;
using CommonAssets.Scripts.Cutscenes;
using CommonAssets.Scripts.Game.GameTriggers.Handlers;
using CommonAssets.Scripts.Game.Terminal;
using EFT.GameTriggers;
using EFT.GlobalEvents;
using Fika.Core.Main.Components;
using Fika.Core.Main.Patches.Cutscenes;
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

    /// <summary>
    ///     Breaks the Terminal cabinets on the host when the base attack cutscene ends, like the dedicated server. The
    ///     client build breaks them while the scene loads, before its cabinet handlers listen and before any player
    ///     counts towards the group size
    /// </summary>
    public class ElectricalCabinetSelectorStart : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ElectricalCabinetSelector), nameof(ElectricalCabinetSelector.Start));
        }

        // Runs before the SPTushonka solo prefix on the same method, which then leaves the selector alone
        [PatchPrefix]
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(ElectricalCabinetSelector __instance)
        {
            if (FikaTriggerSync.ActiveOnClient)
            {
                return false;
            }

            var events = GlobalEventsController.Instance;
            if (events == null)
            {
                return true;
            }

            var selector = __instance;
            var setUp = false;
            selector._unsubscribeAction = events.SubscribeOnEvent<CutSceneEndEvent>(new System.Action<CutSceneEndEvent>(endEvent =>
            {
                if (setUp || endEvent.cutsceneId != ElectricalCabinetSelector.CUTSCENE_ID)
                {
                    return;
                }

                setUp = true;
                // The cutscene ends while observed players are set aside, which would count every group as solo
                ObservedPlayersAside.RunAfter(() =>
                {
                    selector._unsubscribeAction?.Invoke();
                    selector.SetupCabinets();
                });
            }));
            return false;
        }
    }
}
