using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.SynchronizableObjects;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;
using System;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.ClientClasses;

/// <summary>
/// <see cref="World"/> used for the client to synchronize game logic
/// </summary>
public class FikaClientWorld : World
{
    public FikaClientWorld(IntPtr pointer) : base(pointer)
    {
    }

    public List<EFT.LootSyncPacket> LootSyncPackets;
    public List<SynchronizableObjectPacket> SyncObjectPackets;
    public WorldPacket WorldPacket;

    private FikaClientGameWorld _clientGameWorld;
    private FikaClient _client;
    private bool _hasCriticalData;

    public static FikaClientWorld Create(FikaClientGameWorld gameWorld)
    {
        var clientWorld = gameWorld.gameObject.AddComponent<FikaClientWorld>();
        clientWorld._clientGameWorld = gameWorld;
        clientWorld.LootSyncPackets = new(8);
        clientWorld.SyncObjectPackets = new(16);
        clientWorld.WorldPacket = new()
        {
            ArtilleryPackets = new(8),
            SyncObjectPackets = new(8),
            GrenadePackets = new(8),
            LootSyncStructs = new(8)
        };
        clientWorld._client = Singleton<FikaClient>.Instance;
        clientWorld._client.FikaClientWorld = clientWorld;
        return clientWorld;
    }

    /// <summary>
    ///     Drop the queued world packets and send through the current <see cref="FikaClient"/>
    /// </summary>
    public void BindClient()
    {
        LootSyncPackets.Clear();
        SyncObjectPackets.Clear();
        WorldPacket.Flush();
        _hasCriticalData = false;
        _client = Singleton<FikaClient>.Instance;
        _client.FikaClientWorld = this;
        enabled = true;
    }

    public void Update()
    {
        UpdateLootItems(_clientGameWorld.LootItems);
        DropStatesOfUnknownObjects();
        _clientGameWorld.ClientSynchronizableObjectLogicProcessor.ProcessSyncObjectPackets((SyncObjectPackets).ToIl2CppList());
        SyncObjectPackets.Clear();
    }

    /// <summary>
    /// The game takes a new object from the pool for a state with an unknown id. That is how planes appear, but crates and tripwires
    /// come with their own spawn packet: a state that is here before it (after a reconnect the world packets are) would leave
    /// a second, empty crate that then gets all the states of the real one.
    /// </summary>
    private void DropStatesOfUnknownObjects()
    {
        for (var i = SyncObjectPackets.Count - 1; i >= 0; i--)
        {
            var packet = SyncObjectPackets[i];
            if (packet.ObjectType != SynchronizableObjectType.AirPlane
                && _clientGameWorld.ClientSynchronizableObjectLogicProcessor.TryTakeActiveObject(packet.ObjectId) == null)
            {
                SyncObjectPackets.RemoveAt(i);
            }
        }
    }

    public void AddLootSyncStruct(EFT.LootSyncPacket syncStruct)
    {
        if (WorldPacket.LootSyncStructs.Count >= 8)
        {
            _client.SendReusable(WorldPacket,
                _hasCriticalData ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);

            _hasCriticalData = false;
        }

        WorldPacket.LootSyncStructs.Add(syncStruct);
    }

    /// <summary>
    /// Marks the current <see cref="WorldPacket"/> as critical
    /// </summary>
    internal void SetCritical()
    {
        _hasCriticalData = true;
    }

    protected void LateUpdate()
    {
        if (WorldPacket.HasData)
        {
            _client.SendReusable(WorldPacket,
                _hasCriticalData ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);

            _hasCriticalData = false;
        }
    }

    public void UpdateLootItems(DictionaryListHydra<int, LootItem> lootItems)
    {
        for (var i = LootSyncPackets.Count - 1; i >= 0; i--)
        {
            var lootSyncData = LootSyncPackets[i];
            if (lootItems.TryGetByKey(lootSyncData.Id, out var lootItem) && lootItem is ObservedLootItem observedLootItem)
            {
                observedLootItem.ApplyNetPacket(lootSyncData);
            }
        }
        LootSyncPackets.Clear();
    }

    /// <summary>
    /// Sets up all the <see cref="BorderZone"/>s on the map
    /// </summary>
    public override void SubscribeToBorderZones(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BorderZone> zones)
    {
        for (var i = 0; i < zones.Length; i++)
        {
            var borderZone = zones[i];
            borderZone.RemoveAuthority();
        }
    }
}
