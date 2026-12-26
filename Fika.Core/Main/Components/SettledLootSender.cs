using EFT;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;
using System.Collections.Generic;

namespace Fika.Core.Main.Components;

/// <summary>
/// The loose loot of the map falls into place on every machine on its own at the start, with its own random rotation, and ends up
/// to a meter apart. Once it lies still on the host the others get the host's result.
/// </summary>
internal sealed class SettledLootSender
{
    private const int ItemsPerPacket = 150;
    private const float FirstDelay = 20f;
    private const float SecondDelay = 60f;

    private readonly HashSet<int> _sent = [];
    private readonly Dictionary<string, Vector3> _spawns = [];
    private float _startTime = -1f;
    private int _passes;

    public void Update(GameWorld gameWorld, FikaServer server)
    {
        if (_passes >= 2)
        {
            return;
        }

        if (_startTime < 0f)
        {
            if (FikaGlobals.FikaGame is AbstractGame { Status: GameStatus.Started })
            {
                _startTime = Time.time;
            }
            return;
        }

        if (Time.time - _startTime < (_passes == 0 ? FirstDelay : SecondDelay))
        {
            return;
        }

        if (_passes++ == 0)
        {
            // The start position the game keeps in the item is not always the one of the map
            foreach (var loot in FikaGlobals.FikaGame.GameController.Location.Loot)
            {
                if (loot.Item != null && !loot.IsContainer)
                {
                    _spawns[loot.Item.Id] = loot.Position;
                }
            }
        }

        Send(gameWorld, server, null, _sent, _spawns);
        if (_passes >= 2)
        {
            _spawns.Clear();
        }
    }

    /// <param name="peer">Only to this peer, or null for everyone</param>
    /// <param name="sent">Leaves out the items in here and adds the ones that are sent, or null for all items</param>
    /// <param name="spawns">Where the map put the items, or null</param>
    public static void Send(GameWorld gameWorld, FikaServer server, NetPeer peer, HashSet<int> sent, Dictionary<string, Vector3> spawns = null)
    {
        SettledLootPacket packet = new();
        var lootItems = gameWorld.LootItems;
        for (var i = 0; i < lootItems.Count; i++)
        {
            var lootItem = lootItems.GetByIndex(i);
            // Falling ones have their own sync or are sent in the next pass, ones on a train or lift move with it
            if (lootItem == null || lootItem is Corpse || lootItem.RigidBody != null || lootItem.Platform != null)
            {
                continue;
            }

            var netId = lootItem.GetNetId();
            if (sent != null && !sent.Add(netId))
            {
                continue;
            }

            var start = lootItem._startPosition;
            if (spawns != null && spawns.TryGetValue(lootItem.ItemId, out var spawn))
            {
                start = spawn;
            }
            // Only when everybody gets the new place, not for a single player who rejoins
            if (peer == null)
            {
                LootRecovery.TryRecover(lootItem, start, start);
            }

            var transform = lootItem.transform;
            packet.Items.Add((netId, transform.position, transform.rotation));
            if (packet.Items.Count >= ItemsPerPacket)
            {
                SendPacket(server, peer, ref packet);
                packet = new();
            }
        }

        if (packet.Items.Count > 0)
        {
            SendPacket(server, peer, ref packet);
        }
    }

    private static void SendPacket(FikaServer server, NetPeer peer, ref SettledLootPacket packet)
    {
        if (peer == null)
        {
            server.SendData(ref packet, DeliveryMethod.ReliableOrdered);
            return;
        }

        server.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
    }

    public static void Receive(GameWorld gameWorld, SettledLootPacket packet)
    {
        var lootItems = gameWorld.LootItems;
        foreach (var (netId, position, rotation) in packet.Items)
        {
            if (!lootItems.TryGetByKey(netId, out var lootItem) || lootItem == null || lootItem is Corpse || lootItem.Platform != null)
            {
                continue;
            }

            var transform = lootItem.transform;
            if (((transform.position - position).sqrMagnitude < 0.0001f && Quaternion.Angle(transform.rotation, rotation) < 1.6f)
                || lootItem.GetComponent<ItemPositionSyncer>() != null)
            {
                continue;
            }

            if (lootItem.RigidBody != null)
            {
                lootItem.StopPhysics();
            }
            transform.SetPositionAndRotation(position, rotation);
        }
    }
}

/// <summary>
/// Items fall through the map on every machine now and then, one or two of the loose loot on most maps, and the game leaves them a
/// kilometer below it. Now that everyone gets the position of one machine, that one has to put them back.
/// </summary>
internal static class LootRecovery
{
    private const float MinDrop = 10f;

    /// <param name="start">Where it fell from</param>
    /// <param name="ground">Where to put it</param>
    public static bool TryRecover(LootItem lootItem, Vector3 start, Vector3 ground)
    {
        var position = lootItem.transform.position;
        // The start is zero for an item that never moved by physics
        if (start == Vector3.zero || start.y - position.y <= MinDrop
            || Physics.Raycast(position + (Vector3.up * 0.5f), Vector3.down, 3f, LayersMaskController.LootCollisionMask))
        {
            return false;
        }

        lootItem.transform.position = ground + (Vector3.up * 0.05f);
        return true;
    }
}
