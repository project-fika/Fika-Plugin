using EFT;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using JsonType;

namespace Fika.Core.Main.Utils;

public static class GameWorldExtensions
{
    /// <summary>
    /// Spawns a battle pass document from <paramref name="lootItem"/> belonging to <paramref name="profileId"/>
    /// </summary>
    /// <param name="gameWorld">World to spawn the document in</param>
    /// <param name="lootItem">Spawn point of the document</param>
    /// <param name="item">Document to spawn</param>
    /// <param name="profileId">Profile the document belongs to</param>
    /// <param name="position">World position to use instead of the spawn point's</param>
    /// <param name="rotation">World rotation in euler angles to use instead of the spawn point's</param>
    public static void SpawnBattlePassDocument(this GameWorld gameWorld, JsonLootItem lootItem, Item item, string profileId,
        Vector3? position = null, Vector3? rotation = null)
    {
        var originalItem = lootItem.Item;
        var originalProfiles = lootItem.ValidProfiles;
        var originalPosition = lootItem.Position;
        var originalRotation = lootItem.Rotation;

        lootItem.Item = item;
        lootItem.ValidProfiles = new Il2CppReferenceArray<MongoID>(1L)
        {
            [0] = new MongoID(profileId)
        };
        if (position.HasValue)
        {
            lootItem.Position = position.Value;
        }
        if (rotation.HasValue)
        {
            lootItem.Rotation = rotation.Value;
        }

        var firstIndex = gameWorld.LootItems.Count;

        try
        {
            gameWorld.SpawnLootItem(lootItem, true, null, null);
        }
        finally
        {
            lootItem.Item = originalItem;
            lootItem.ValidProfiles = originalProfiles;
            lootItem.Position = originalPosition;
            lootItem.Rotation = originalRotation;
        }

        HideFromOtherPlayers(gameWorld, firstIndex, profileId);
    }

    private static void HideFromOtherPlayers(GameWorld gameWorld, int firstIndex, string profileId)
    {
        var mainPlayer = gameWorld.MainPlayer;
        if (mainPlayer == null || mainPlayer.ProfileId == profileId)
        {
            return;
        }

        var lootItems = gameWorld.LootItems;
        for (var i = firstIndex; i < lootItems.Count; i++)
        {
            lootItems.GetByIndex(i).gameObject.SetActive(false);
        }
    }

    public static IObserverToPlayerBridge GetAlivePlayerBridgeByProfileID(this GameWorld gameWorld, string profileId)
    {
        foreach (var player in gameWorld.AllAlivePlayersList)
        {
            if (player.ProfileId == profileId)
            {
                return gameWorld.GetAlivePlayerBridgeByRaidID(player.RaidId);
            }
        }
        
        return null;
    }
}
