using System.Reflection;
using EFT.GameTriggers;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Triggers;

public static class TriggerSyncPatches
{
    public class OnTriggerEvent : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TriggersEmitter), nameof(TriggersEmitter.OnTriggerEvent));
        }

        [PatchPrefix]
        public static void Prefix(TriggerEvent triggerEvent)
        {
            if (FikaBackendUtils.IsServer && triggerEvent != null)
            {
                FikaTriggerSync.Instance?.OnHostTrigger(triggerEvent);
            }
        }
    }

    public class Emit : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(LocalTriggersEmitter), nameof(LocalTriggersEmitter.Emit));
        }

        [PatchPrefix]
        public static bool Prefix(string triggerId, int originPlayerRaidId)
        {
            if (!FikaTriggerSync.ActiveOnClient)
            {
                return true;
            }

            FikaTriggerSync.Instance.RequestFromClient(triggerId, originPlayerRaidId);
            return false;
        }
    }
}
