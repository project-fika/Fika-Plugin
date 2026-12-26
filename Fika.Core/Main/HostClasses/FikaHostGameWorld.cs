using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Airdrop;
using EFT.BufferZone;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.World;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.HostClasses;

/// <summary>
/// <see cref="ClientLocalGameWorld"/> used in Fika for hosts to override methods and logic
/// </summary>
public class FikaHostGameWorld : ClientLocalGameWorld
{
    public FikaHostGameWorld(IntPtr pointer) : base(pointer)
    {
    }

    private FikaServer Server
    {
        get
        {
            return Singleton<FikaServer>.Instance;
        }
    }

    public FikaHostWorld FikaHostWorld { get; private set; }
    public Dictionary<int, Turnable> TurnablesDict => (Turnables).ToManagedDictionary();

    public static FikaHostGameWorld Create(GameObject gameObject, ObjectsFactory objectsFactory, EUpdateQueue updateQueue, Il2CppSystem.Nullable<MongoID> currentProfileId)
    {
        var gameWorld = gameObject.AddComponent<FikaHostGameWorld>();
        gameWorld.ObjectsFactory = objectsFactory;
        gameWorld._updateQueue = updateQueue;
        gameWorld.SpeakerManager = gameObject.AddComponent<SpeakerManager>();
        gameWorld.ExfiltrationController = new ExfiltrationController();
        gameWorld.RaidDialogEntryController = new RaidDialogEntryController();
        gameWorld.BufferZoneController = new BufferZoneController();
        gameWorld.CurrentProfileId = currentProfileId;
        gameWorld.UnityTickListener = GameWorldUnityTickListener.Create(gameObject, gameWorld);
        gameWorld.AudioSourceCulling = gameObject.GetOrAddComponent<AudioSourceCulling>();
        gameWorld.FikaHostWorld = FikaHostWorld.Create(gameWorld);
        gameWorld.FikaHostWorld.RegisterNetworkInteractionObjects();
        Singleton<FikaHostGameWorld>.Create(gameWorld);
        FikaTriggerSync.Create();
        return gameWorld;
    }

    public override void PlayerTick(float dt)
    {
        for (var i = AllAlivePlayersList.Count - 1; i >= 0; i--)
        {
            var player = AllAlivePlayersList[i];

            if (!player.enabled)
            {
                continue;
            }

            try
            {
                player.UpdateTick();
            }
            catch (Exception ex)
            {
                FikaGlobals.LogError($"[{player.FullIdInfo}] tick operation exception: {ex}");
            }
        }
        ClientSynchronizableObjectLogicProcessor.RemoveNonActiveAndStaticObjects();
        ClientSynchronizableObjectLogicProcessor.ManualUpdate(dt);
    }

    public override void ChangeLampState(Turnable turnable, Turnable.EState state)
    {
        base.ChangeLampState(turnable, state);
        var packet = new SyncableItemPacket(turnable.NetId, state);
        Server.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true);
    }

    public override void AfterPlayerTick(float dt)
    {
        // Do nothing
    }

    public override GrenadeFactory CreateGrenadeFactory()
    {
        return new HostGrenadeFactory();
    }

    public override Il2CppSystem.Threading.Tasks.Task InitLevel(ItemFactory itemFactory, ObjectsFactoryConfig config, bool loadBundlesAndCreatePools = true, Il2CppSystem.Collections.Generic.List<ResourceKey> resources = null, Il2CppSystem.IProgress<InitLevelProgress> progress = null, Il2CppSystem.Threading.CancellationToken ct = default)
    {
        return InitLevelAsync(itemFactory, config, loadBundlesAndCreatePools, resources, progress, ct).ToIl2Cpp();
    }

    private async Task InitLevelAsync(ItemFactory itemFactory, ObjectsFactoryConfig config, bool loadBundlesAndCreatePools, Il2CppSystem.Collections.Generic.List<ResourceKey> resources, Il2CppSystem.IProgress<InitLevelProgress> progress, Il2CppSystem.Threading.CancellationToken ct)
    {
        await base.InitLevel(itemFactory, config, loadBundlesAndCreatePools, resources, progress, ct);
        MineManager.OnExplosion += OnMineExplode;
    }

    /// <summary>
    /// Triggers when a <see cref="MineDirectional"/> explodes
    /// </summary>
    /// <param name="directional"></param>
    private void OnMineExplode(MineDirectional directional)
    {
        if (!directional.gameObject.activeSelf)
        {
            return;
        }

        var packet = new MineEventPacket(directional.transform.position);
        Server.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true);
    }

    public override void Dispose()
    {
        // The game never removes its flare handlers, so they would keep every finished raid in memory
        Singleton<GlobalEventDispatcher>.Instance?.OnFlareDelegateField = null;
        base.Dispose();
        Singleton<FikaHostGameWorld>.Release(this);
        Fika.Core.Main.Patches.Airdrops.AirdropFlare.Clear();
        FikaTriggerSync.Instance?.Dispose();
        MineManager.OnExplosion -= OnMineExplode;
        NetManagerUtils.DestroyNetManager(true);
    }

    public override void InitAirdrop(string lootTemplateId = null, bool takeNearbyPoint = false, Vector3 position = default)
    {
        var gameObject = TakeAirdropPoint(takeNearbyPoint, position);
        if (gameObject == null)
        {
            FikaGlobals.LogError("There are no airdrop points here!");
            return;
        }
        var synchronizableObject = ClientSynchronizableObjectLogicProcessor.TakeFromPool(SynchronizableObjectType.AirPlane);
        if (synchronizableObject.Logic is ClientAirPlane airplaneLogicClass && airplaneLogicClass.offlineMode)
        {
            airplaneLogicClass.OfflineServerLogic.ContainerTemplateId = lootTemplateId;
        }
        ClientSynchronizableObjectLogicProcessor.InitSyncObject(synchronizableObject, gameObject.transform.position, Vector3.forward, -1);
    }

    public override SynchronizableObjectLogicProcessor SyncObjectProcessorFactory()
    {
        ClientSynchronizableObjectLogicProcessor = new ClientSynchronizableObjectLogicProcessor
        {
            TripwireManager = new(Singleton<GameWorld>.Instance)
        };
        return ClientSynchronizableObjectLogicProcessor;
    }

    public override void PlantTripwire(Item item, int playerRaidId, Vector3 fromPosition, Vector3 toPosition)
    {
        if (item is not ThrowWeap grenadeClass)
        {
            return;
        }

        if (SynchronizableObjectLogicProcessor.TripwireManager == null)
        {
            FikaGlobals.LogError("TripwireManager was null! Creating new...");
            SynchronizableObjectLogicProcessor.TripwireManager = new TripwireManager(this);
        }

        var tripwireSynchronizableObject = (TripwireSynchronizableObject)SynchronizableObjectLogicProcessor.TakeFromPool(SynchronizableObjectType.Tripwire);
        tripwireSynchronizableObject.transform.SetPositionAndRotation(fromPosition, Quaternion.identity);
        SynchronizableObjectLogicProcessor.InitSyncObject(tripwireSynchronizableObject, fromPosition, Vector3.forward, -1);
        tripwireSynchronizableObject.SetupGrenade(grenadeClass, playerRaidId, fromPosition, toPosition);
        SynchronizableObjectLogicProcessor.TripwireManager.AddTripwire(tripwireSynchronizableObject);
        var vector = (fromPosition + toPosition) * 0.5f;
        Singleton<GlobalEventDispatcher>.Instance.PlantTripwire(tripwireSynchronizableObject, vector);

        SpawnSyncObjectPacket packet = new()
        {
            ObjectType = SynchronizableObjectType.Tripwire,
            SubPacket = new SpawnSyncObjectSubPackets.SpawnTripwire()
            {
                ObjectId = tripwireSynchronizableObject.ObjectId,
                IsStatic = tripwireSynchronizableObject.IsStatic,
                GrenadeTemplate = grenadeClass.TemplateId,
                GrenadeId = grenadeClass.Id,
                PlayerRaidId = playerRaidId,
                Position = fromPosition,
                ToPosition = toPosition,
                Rotation = tripwireSynchronizableObject.transform.rotation
            }
        };

        Server.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public override void TriggerTripwire(TripwireSynchronizableObject tripwire)
    {
        SynchronizableObjectPacket packet = new()
        {
            ObjectType = SynchronizableObjectType.Tripwire,
            ObjectId = tripwire.ObjectId,
            PacketData = new()
            {
                TripwireDataPacket = new()
                {
                    State = ETripwireState.Active
                }
            },
            Position = tripwire.transform.position,
            Rotation = tripwire.transform.rotation.eulerAngles,
            IsActive = true
        };
        FikaHostWorld.WorldPacket.SyncObjectPackets.Add(packet);
        FikaHostWorld.SetCritical();

        base.TriggerTripwire(tripwire);
    }

    public override void DeActivateTripwire(TripwireSynchronizableObject tripwire)
    {
        SynchronizableObjectPacket packet = new()
        {
            ObjectType = SynchronizableObjectType.Tripwire,
            ObjectId = tripwire.ObjectId,
            PacketData = new()
            {
                TripwireDataPacket = new()
                {
                    State = ETripwireState.Inert
                }
            },
            Position = tripwire.transform.position,
            Rotation = tripwire.transform.rotation.eulerAngles,
            IsActive = true
        };
        FikaHostWorld.WorldPacket.SyncObjectPackets.Add(packet);
        FikaHostWorld.SetCritical();

        base.DeActivateTripwire(tripwire);
    }
}
