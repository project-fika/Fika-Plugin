using System.Reflection;
using EFT;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.GameWorldPatches;

public sealed class GameWorld_ManageQuestLoot_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GameWorld), nameof(GameWorld.ManageQuestLoot));
    }

    [PatchPrefix]
    public static void Prefix(Player player)
    {
        if (!FikaBackendUtils.IsReconnect || !player.IsYourPlayer
            || FikaGlobals.FikaGame?.GameController is not ClientGameController gameController)
        {
            return;
        }

        var templates = gameController.ReconnectQuestItems;
        gameController.ReconnectQuestItems = null;
        if (templates != null && player.QuestController is ClientQuestController questController)
        {
            questController.RestoreQuestItems(templates);
        }
    }
}
