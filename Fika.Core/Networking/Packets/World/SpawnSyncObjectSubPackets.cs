using System;
using Comfort.Common;
using EFT;
using EFT.Airdrop;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;

namespace Fika.Core.Networking.Packets.World;

public class SpawnSyncObjectSubPackets
{
    private static SynchronizableObject FindActive(SynchronizableObjectLogicProcessor processor, int objectId)
    {
        return processor is ClientSynchronizableObjectLogicProcessor clientProcessor ? clientProcessor.TryTakeActiveObject(objectId) : null;
    }

    public class SpawnTripwire : ISubPacket
    {
        public int ObjectId;
        public bool IsStatic;
        public string GrenadeTemplate;
        public string GrenadeId;
        public int PlayerRaidId;
        public Vector3 ToPosition;
        public Vector3 Position;
        public Quaternion Rotation;

        public SpawnTripwire()
        {

        }

        public SpawnTripwire(NetDataReader reader)
        {
            ObjectId = reader.GetInt();
            IsStatic = reader.GetBool();
            GrenadeTemplate = reader.GetString();
            GrenadeId = reader.GetString();
            PlayerRaidId = reader.GetInt();
            Position = reader.GetUnmanaged<Vector3>();
            ToPosition = reader.GetUnmanaged<Vector3>();
            Rotation = reader.GetUnmanaged<Quaternion>();
        }

        public void Execute(FikaPlayer player)
        {
            var processor = Singleton<GameWorld>.Instance.SynchronizableObjectLogicProcessor;
            if (processor == null)
            {
                return;
            }

            // Sent to everybody when it was planted, and again to somebody who was just joining
            if (FindActive(processor, ObjectId) != null)
            {
                return;
            }

            if (Singleton<ItemFactory>.Instance.CreateItem(GrenadeId, GrenadeTemplate, null) is not ThrowWeap grenadeClass)
            {
                FikaGlobals.LogError("OnSpawnSyncObjectPacketReceived: Item with id " + GrenadeId + " is not a grenade!");
                return;
            }

            var syncObject = (TripwireSynchronizableObject)processor.TakeFromPool(SynchronizableObjectType.Tripwire);
            syncObject.ObjectId = ObjectId;
            syncObject.IsStatic = IsStatic;
            syncObject.transform.SetPositionAndRotation(Position, Rotation);
            processor.InitSyncObject(syncObject, syncObject.transform.position, syncObject.transform.rotation.eulerAngles, syncObject.ObjectId);

            syncObject.SetupGrenade(grenadeClass, PlayerRaidId, Position, ToPosition);
            RemoveGrenadeOfBot();
        }

        /// <summary>
        /// The operation of a bot that plants a tripwire is not replicated, it would keep the grenade here
        /// </summary>
        private void RemoveGrenadeOfBot()
        {
            if (!CoopHandler.TryGetCoopHandler(out var coopHandler))
            {
                return;
            }

            foreach (var player in coopHandler.Players.Values)
            {
                if (!player.IsObservedAI || player.RaidId != PlayerRaidId)
                {
                    continue;
                }

                var result = player.FindItemById(GrenadeId);
                if (result.Succeeded)
                {
                    ItemManipulator.Discard(result.Value, player.InventoryController);
                }
                return;
            }
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(ObjectId);
            writer.Put(IsStatic);
            writer.Put(GrenadeTemplate);
            writer.Put(GrenadeId);
            writer.Put(PlayerRaidId);
            writer.PutUnmanaged(Position);
            writer.PutUnmanaged(ToPosition);
            writer.PutUnmanaged(Rotation);
        }
    }

    [Obsolete("Not used in client", true)]
    public class SpawnAirplane : ISubPacket
    {
        public int ObjectId;
        public Vector3 Position;
        public Quaternion Rotation;

        public SpawnAirplane()
        {

        }

        public SpawnAirplane(NetDataReader reader)
        {
            ObjectId = reader.GetInt();
            Position = reader.GetUnmanaged<Vector3>();
            Rotation = reader.GetUnmanaged<Quaternion>();
        }

        public void Execute(FikaPlayer player)
        {
            var processor = Singleton<GameWorld>.Instance.SynchronizableObjectLogicProcessor;
            if (processor == null)
            {
                return;
            }

            var syncObject = (AirplaneSynchronizableObject)processor.TakeFromPool(SynchronizableObjectType.AirPlane);
            syncObject.ObjectId = ObjectId;
            syncObject.transform.SetPositionAndRotation(Position, Rotation);
            processor.InitSyncObject(syncObject, Position, Rotation.eulerAngles, ObjectId);
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(ObjectId);
            writer.PutUnmanaged(Position);
            writer.PutUnmanaged(Rotation);
        }
    }

    public class SpawnAirdrop : ISubPacket
    {
        public int ObjectId;
        public bool IsStatic;
        public Vector3 Position;
        public Quaternion Rotation;
        public EAirdropType AirdropType;
        public Item AirdropItem;
        public MongoID ContainerId;
        public int NetId;
        public byte ContainerState = (byte)EDoorState.Shut;

        public SpawnAirdrop()
        {

        }

        public SpawnAirdrop(NetDataReader reader)
        {
            ObjectId = reader.GetInt();
            IsStatic = reader.GetBool();
            Position = reader.GetUnmanaged<Vector3>();
            Rotation = reader.GetUnmanaged<Quaternion>();
            AirdropType = reader.GetEnum<EAirdropType>();
            AirdropItem = reader.GetAirdropItem();
            ContainerId = reader.GetMongoID();
            NetId = reader.GetInt();
            ContainerState = reader.GetByte();
        }

        public void Execute(FikaPlayer player)
        {
            var processor = Singleton<GameWorld>.Instance.SynchronizableObjectLogicProcessor;
            if (processor == null)
            {
                return;
            }

            // Again, with what is in it later than the loot. A crate that burnt out since then sends no states any more
            var existing = FindActive(processor, ObjectId);
            if (existing != null)
            {
                if (IsStatic && !existing.IsStatic)
                {
                    existing.transform.SetPositionAndRotation(Position, Rotation);
                    existing.IsStatic = true;
                    processor.InitStaticObject(existing);
                }
                return;
            }

#if DEBUG
            FikaGlobals.LogWarning($"Spawning airdrop at {Position} with id {ObjectId}");
#endif

            var syncObject = (AirdropSynchronizableObject)processor.TakeFromPool(SynchronizableObjectType.AirDrop);
            syncObject.ObjectId = ObjectId;
            syncObject.transform.position = Position;
            syncObject.transform.rotation = Rotation;
            if (syncObject.Logic is ClientAirDrop airdropLogicClass)
            {
                airdropLogicClass._destinationPosition = Position;
            }
            else
            {
                FikaGlobals.LogWarning("AirdropSynchronizableObject logic was not of type ClientAirDrop!");
            }
            syncObject.AirdropType = AirdropType;
            var container = syncObject.GetComponentInChildren<LootableContainer>().gameObject.GetComponentInChildren<LootableContainer>();
            container.enabled = true;
            container.Id = ContainerId;
            if (NetId > 0)
            {
                container.NetId = NetId;
            }
            Singleton<GameWorld>.Instance.RegisterWorldInteractionObject(container);
            LootItem.CreateLootContainer(container, AirdropItem, AirdropItem.ShortName.Localized(null),
                    Singleton<GameWorld>.Instance, null);
            // Crates are not in the list of objects the reconnect packet has the states of
            if (ContainerState != (byte)EDoorState.Shut)
            {
                container.SetInitialSyncState(new()
                {
                    NetId = NetId,
                    State = ContainerState
                });
            }

            // Static once its smoke is burnt out, no states come for it any more
            syncObject.IsStatic = IsStatic;
            if (!syncObject.IsStatic)
            {
                processor.InitSyncObject(syncObject, syncObject.transform.position, syncObject.transform.rotation.eulerAngles, syncObject.ObjectId);
                return;
            }
            processor.InitStaticObject(syncObject);
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(ObjectId);
            writer.Put(IsStatic);
            writer.PutUnmanaged(Position);
            writer.PutUnmanaged(Rotation);
            writer.PutEnum(AirdropType);
            writer.PutItem(AirdropItem);
            writer.PutMongoID(ContainerId);
            writer.Put(NetId);
            writer.Put(ContainerState);
        }
    }
}
