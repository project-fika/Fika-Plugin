using System.Collections.Generic;
using Comfort.Common;
using EFT.Airdrop;
using EFT;
using EFT.Ballistics;
using EFT.Interactive;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.World;
using Fika.Core.Networking.Snapshotting;
using System;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.HostClasses;

/// <summary>
/// <see cref="World"/> used for the host to synchronize game logic
/// </summary>
public class FikaHostWorld : World
{
    public FikaHostWorld(IntPtr pointer) : base(pointer)
    {
    }

    public List<EFT.LootSyncPacket> LootSyncPackets;
    public WorldPacket WorldPacket;

    private FikaServer _server;
    private GameWorld _gameWorld;
    private List<GrenadeSyncPacket> _grenadeData;
    private bool _hasCriticalData;
    private Dictionary<IntPtr, AirdropFilter> _airdrops;
    private Dictionary<IntPtr, (StillFilter Filter, Vector3 Position)> _restingGrenades;

    public static FikaHostWorld Create(FikaHostGameWorld gameWorld)
    {
        var hostWorld = gameWorld.gameObject.AddComponent<FikaHostWorld>();
        hostWorld._server = Singleton<FikaServer>.Instance;
        hostWorld._server.FikaHostWorld = hostWorld;
        hostWorld._gameWorld = gameWorld;
        hostWorld.LootSyncPackets = new List<EFT.LootSyncPacket>(8);
        hostWorld.WorldPacket = new()
        {
            ArtilleryPackets = new(8),
            SyncObjectPackets = new(8),
            GrenadePackets = new(8),
            LootSyncStructs = new(8)
        };
        hostWorld._grenadeData = new(16);
        hostWorld._airdrops = [];
        hostWorld._restingGrenades = [];
        WindowBreaker.OnWindowHitAction += hostWorld.WindowBreaker_OnWindowHitAction;
        return hostWorld;
    }

    public override void OnDestroy()
    {
        WindowBreaker.OnWindowHitAction -= WindowBreaker_OnWindowHitAction;
        base.OnDestroy();
    }

    private void WindowBreaker_OnWindowHitAction(WindowBreaker windowBreaker, DamageInfo damageInfo, WindowBreakingConfig.Crack crack, float angle)
    {
        var packet = new SyncableItemPacket(windowBreaker.NetId, damageInfo.HitPoint);
        _server.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered);
    }

    protected void Update()
    {
        UpdateLootItems(_gameWorld.LootItems);
    }

    public void AddLootSyncStruct(EFT.LootSyncPacket syncStruct)
    {
        if (WorldPacket.LootSyncStructs.Count >= 8)
        {
            _server.SendReusableToAll(WorldPacket,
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

    /// <summary>
    /// Queues the state of an airdrop crate if there is something new in it, see <see cref="AirdropFilter"/>
    /// </summary>
    internal void AddAirdropState(ServerAirDrop airdrop)
    {
        if (!_airdrops.TryGetValue(airdrop.Pointer, out var filter))
        {
            filter = new();
            _airdrops.Add(airdrop.Pointer, filter);
        }

        var packet = airdrop._offlineSyncPacket;
        var data = packet.PacketData.AirdropDataPacket;
        AirdropState state = new(packet.Position, packet.Rotation, (int)data.FallingStage, (int)data.AirdropType, data.UniqueId,
            data.SignalFire, packet.IsStatic, packet.Outdated);
        if (!filter.ShouldSend(in state, NetworkTimeSync.NetworkTime, out var stateChanged))
        {
            return;
        }

        WorldPacket.SyncObjectPackets.Add(packet);
        if (stateChanged || data.FallingStage is EAirdropFallingStage.Landed)
        {
            SetCritical();
        }
    }

    /// <summary>
    /// A grenade that came to rest stays in the world until it is gone, a smoke for minutes
    /// </summary>
    private void AddGrenadeState(Throwable throwable, double now)
    {
        var packet = throwable.GetNetPacket();
        if (packet.Done)
        {
            _restingGrenades.TryGetValue(throwable.Pointer, out var resting);
            var send = resting.Filter.ShouldSend(packet.Position != resting.Position, now);
            _restingGrenades[throwable.Pointer] = (resting.Filter, packet.Position);
            if (!send)
            {
                return;
            }
        }
        else
        {
            _restingGrenades.Remove(throwable.Pointer);
        }

        _grenadeData.Add(packet);
    }

    protected void FixedUpdate()
    {
        var now = NetworkTimeSync.NetworkTime;
        var grenadesCount = _gameWorld.Grenades.Count;
        for (var i = 0; i < grenadesCount; i++)
        {
            var throwable = _gameWorld.Grenades.GetByIndex(i);
            if (throwable.HasNetData)
            {
                AddGrenadeState(throwable, now);
            }
        }

        if (_gameWorld.GrenadesCriticalStates.Count > 0)
        {
            _grenadeData.AddRange(_gameWorld.GrenadesCriticalStates);
            _gameWorld.GrenadesCriticalStates.Clear();
            SetCritical();
        }

        WorldPacket.GrenadePackets.AddRange(_grenadeData);
        WorldPacket.ArtilleryPackets.AddRange(_gameWorld.ArtilleryProjectilesStates);

        if (WorldPacket.HasData)
        {
            _server.SendReusableToAll(WorldPacket,
                _hasCriticalData ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);

            _hasCriticalData = false;
        }

        _grenadeData.Clear();
        _gameWorld.ArtilleryProjectilesStates.Clear();
    }

    public void UpdateLootItems(DictionaryListHydra<int, LootItem> lootItems)
    {
        for (var i = LootSyncPackets.Count - 1; i >= 0; i--)
        {
            var gstruct = LootSyncPackets[i];
            if (lootItems.TryGetByKey(gstruct.Id, out var lootItem) && lootItem is ObservedLootItem observedLootItem)
            {
                observedLootItem.ApplyNetPacket(gstruct);
            }
        }
        LootSyncPackets.Clear();
    }

    /// <summary>
    /// Sets up all the <see cref="BorderZone"/>s on the map
    /// </summary>
    public override void SubscribeToBorderZones(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BorderZone> zones)
    {
        foreach (var borderZone in zones)
        {
            borderZone.PlayerShotEvent += OnBorderZoneShot;
        }
    }

    /// <summary>
    /// Triggered when a <see cref="BorderZone"/> triggers (only runs on host)
    /// </summary>
    /// <param name="player"></param>
    /// <param name="zone"></param>
    /// <param name="arg3"></param>
    /// <param name="arg4"></param>
    private void OnBorderZoneShot(IObserverToPlayerBridge player, BorderZone zone, float arg3, bool arg4)
    {
        var packet = new BorderZoneEventPacket(player.iPlayer.ProfileId, zone.Id);
        _server.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered);
    }
}
