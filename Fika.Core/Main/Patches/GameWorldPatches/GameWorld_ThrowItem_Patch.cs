using System.Linq;
using System.Reflection;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.GameWorldPatches;

/// <summary>
/// The overload that creates the item. The one with three parameters calls it, but the magazine of a quick reload, a thrown out
/// round and the grenade of a tripwire come here directly and were synced by nobody.
/// </summary>
public sealed class GameWorld_ThrowItem_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(GameWorld).GetMethods()
            .First(x => x.Name == nameof(GameWorld.ThrowItem) && x.GetParameters().Length == 9);
    }

    [PatchPostfix]
    public static void Postfix(LootItem __result, IPlayer player)
    {
        if (FikaBackendUtils.IsTutorial)
        {
            return;
        }

        if (__result is ObservedLootItem observedLootItem)
        {
            // Without a player it is the world's, so the host's
            if (player == null ? FikaBackendUtils.IsServer : player.IsYourPlayer || player.IsAI)
            {
                ItemPositionSyncer.Create(observedLootItem.gameObject, FikaBackendUtils.IsServer, observedLootItem);
                observedLootItem._isNetworkGame = false;
                return;
            }

            observedLootItem._isNetworkGame = true;
        }
    }
}
