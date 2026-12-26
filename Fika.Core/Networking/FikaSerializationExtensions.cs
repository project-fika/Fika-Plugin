using Diz.Jobs;
using EFT.Weather;
using JsonType;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Airdrop;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.Networking.Packets.FirearmController;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using static PhysicalBase;
using static Fika.Core.Networking.Packets.World.RequestSubPackets;

namespace Fika.Core.Networking;

/// <summary>
/// Serialization extensions for Unity/EFT classes to ease writing of packets in Fika
/// </summary>
public static class FikaSerializationExtensions
{
    private static readonly NetDataWriter _bufferWriter = new(true, 1024);
    private static readonly NetDataReader _bufferReader = new();

    /// <summary>
    /// Serializes a <see cref="PhysicalBase.StaminaStruct"/> struct to the <paramref name="writer"/>
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> to write data to</param>
    /// <param name="physical">The <see cref="PhysicalBase.StaminaStruct"/> to serialize</param>
    public static void PutPhysical(this NetDataWriter writer, PhysicalBase.StaminaStruct physical)
    {
        byte flags = 0;

        if (physical.StaminaExhausted)
        {
            flags |= 1 << 0;
        }

        if (physical.OxygenExhausted)
        {
            flags |= 1 << 1;
        }

        if (physical.HandsExhausted)
        {
            flags |= 1 << 2;
        }

        writer.Put(flags);
    }

    /// <summary>
    /// Deserializes a <see cref="PhysicalBase.StaminaStruct"/> struct from the <paramref name="reader"/>
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> to read data from</param>
    /// <returns>The deserialized <see cref="PhysicalBase.StaminaStruct"/></returns>
    public static PhysicalBase.StaminaStruct GetPhysical(this NetDataReader reader)
    {
        var flags = reader.GetByte();
        return new()
        {
            StaminaExhausted = (flags & (1 << 0)) != 0,
            OxygenExhausted = (flags & (1 << 1)) != 0,
            HandsExhausted = (flags & (1 << 2)) != 0
        };
    }

    /// <summary>
    /// Serialize a <see cref="byte"/> array
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="bytes"></param>
    public static void PutByteArray(this NetDataWriter writer, byte[] bytes)
    {
        var length = bytes.Length;
        writer.Put(length);
        if (length > 0)
        {
            writer.Put(bytes);
        }
    }

    /// <summary>
    /// Serialize a <see cref="ReadOnlySpan{T}"/> array of <see cref="byte"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="bytes"></param>
    public static void PutByteArray(this NetDataWriter writer, ReadOnlySpan<byte> bytes)
    {
        var length = bytes.Length;
        writer.Put(length);
        if (length > 0)
        {
            writer.Put(bytes);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="byte"/> array
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="byte"/> array</returns>
    public static byte[] GetByteArray(this NetDataReader reader)
    {
        var length = reader.GetInt();
        if (length <= 0)
        {
            return [];
        }

        var bytes = new byte[length];
        reader.GetBytes(bytes, length);
        return bytes;
    }

    /// <summary>
    /// Compresses the provided byte array and writes it to the writer with its original length prefixed
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> to write the compressed data to</param>
    /// <param name="bytes">The byte array to compress and write</param>
    public static void CompressAndPutByteArray(this NetDataWriter writer, byte[] bytes)
    {
        writer.Put(bytes.Length);
        if (bytes.Length == 0)
        {
            return;
        }
        writer.PutByteArray(NetworkUtils.CompressBytes(bytes));
    }

    /// <summary>
    /// Reads a compressed byte array from the reader, decompresses it and returns the original byte array
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> to read the compressed data from</param>
    /// <returns>The decompressed original byte array or an empty array if length is zero</returns>
    public static byte[] DecompressAndGetByteArray(this NetDataReader reader)
    {
        var originalLength = reader.GetInt();
        if (originalLength == 0)
        {
            return [];
        }
        return NetworkUtils.DecompressBytes(reader.GetByteArray(), originalLength);
    }

    /// <summary>
    /// Serializes an <see cref="Item"/> to the <paramref name="writer"/>. <br/>
    /// Casting to inherited types should be handled inside the packet for consistency.
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> to write data to</param>
    /// <param name="item">The <see cref="Item"/> to serialize</param>
    public static void PutItem(this NetDataWriter writer, Item item)
    {
        var descriptor = ItemBinarySerializer.SerializeItem(item, FikaGlobals.SearchControllerSerializer);
        writer.PutEFTItemDescriptor(descriptor);
    }

    /// <summary>
    /// Deserializes an <see cref="Item"/> from the <paramref name="reader"/>. <br/>
    /// The returned <see cref="Item"/> is cast to the appropriate type inside the packet.
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> to read data from</param>
    /// <returns>The deserialized <see cref="Item"/></returns>
    public static Item GetItem(this NetDataReader reader)
    {
        return ItemBinarySerializer.DeserializeItem(reader.GetEFTItemDescriptor(), Singleton<ItemFactory>.Instance, []);
    }


    /// <summary>
    /// Reads an <see cref="InventoryEquipment"/> serialized from <see cref="PutItem(NetDataWriter, Item)"/> and converts it into an <see cref="Inventory"/>
    /// </summary>
    /// <returns>An <see cref="Inventory"/></returns>
    public static Inventory GetInventoryFromEquipment(this NetDataReader reader)
    {
        return new InventoryDescriptor()
        {
            Equipment = reader.GetEFTItemDescriptor()
        }.ToInventory();
    }

    /// <summary>
    /// Writes an <see cref="ItemDescriptor"/>
    /// </summary>
    /// <param name="writer">The writer to write data to</param>
    /// <param name="descriptor">The <see cref="ItemDescriptor"/> instance to serialize</param>
    public static void PutItemDescriptor(this NetDataWriter writer, ItemDescriptor descriptor)
    {
        _bufferWriter.PutEFTItemDescriptor(descriptor);
        writer.CompressAndPutByteArray(_bufferWriter.Data);
        _bufferWriter.Reset();
    }

    /// <summary>
    /// Reads and returns an <see cref="ItemDescriptor"/>
    /// </summary>
    /// <param name="reader">The reader to read the serialized inventory descriptor data from</param>
    /// <returns>The deserialized <see cref="ItemDescriptor"/> instance</returns>
    public static ItemDescriptor GetItemDescriptor(this NetDataReader reader)
    {
        _bufferReader.SetSource(reader.DecompressAndGetByteArray());
        return _bufferReader.GetEFTItemDescriptor();
    }

    /// <summary>
    /// Deserializes and retrieves an <see cref="Item"/>
    /// </summary>
    /// <param name="reader">The reader to read the serialized item data from</param>
    /// <returns>The deserialized <see cref="Item"/> instance representing the airdrop item</returns>
    public static Item GetAirdropItem(this NetDataReader reader)
    {
        var item = ItemBinarySerializer.DeserializeItem(reader.GetEFTItemDescriptor(), Singleton<ItemFactory>.Instance, []);

        LootData enumerable = [new JsonLootItem()];
        enumerable[0].Item = item;
        Item[] array = [.. enumerable.Select(FikaGlobals.GetLootItemPositionItem)];
        ResourceKey[] resourceKeys = [.. array.OfType<ContainerCollection>().ToIl2CppList().GetAllItemsFromCollections()
            .Concat(array.Where(x => x is not ContainerCollection))
            .SelectMany(x => x.Template.AllResources)];
        Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Online,
            resourceKeys.ToIl2CppList(), JobYieldPriority.Immediate, null, new Il2CppSystem.Threading.CancellationToken()).HandleExceptions();

        return item;
    }

    /// <summary>
    ///     Write a list of carried quest items
    /// </summary>
    /// <param name="writer">Writer to write to</param>
    /// <param name="items">Quest items to write</param>
    public static void PutHeldQuestItems(this NetDataWriter writer, List<HeldQuestItem> items)
    {
        writer.Put((ushort)items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            writer.PutMongoID(items[i].Id);
            writer.PutMongoID(items[i].TemplateId);
        }
    }

    /// <summary>
    ///     Read a list of carried quest items
    /// </summary>
    /// <param name="reader">Reader to read from</param>
    /// <returns>The quest items</returns>
    public static List<HeldQuestItem> GetHeldQuestItems(this NetDataReader reader)
    {
        int count = reader.GetUShort();
        List<HeldQuestItem> items = new(count);
        for (var i = 0; i < count; i++)
        {
            items.Add(new(reader.GetMongoID(), reader.GetMongoID()));
        }

        return items;
    }

    /// <summary>
    /// Serializes a <see cref="List{T}"/> of <see cref="SmokeGrenadeNetworkData"/>
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> to write data to</param>
    /// <param name="throwables">The list of <see cref="SmokeGrenadeNetworkData"/> to serialize</param>
    public static void PutThrowableData(this NetDataWriter writer, List<SmokeGrenadeNetworkData> throwables)
    {
        writer.Put(throwables.Count);
        foreach (var data in throwables)
        {
            writer.Put(data.Id);
            writer.PutUnmanaged(data.Position);
            writer.Put(data.Template);
            writer.Put(data.Time);
            writer.PutUnmanaged(data.Orientation);
            writer.Put(data.PlatformId);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="List{T}"/> of <see cref="SmokeGrenadeNetworkData"/>
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> to read data from</param>
    /// <returns>A <see cref="List{T}"/> of <see cref="SmokeGrenadeNetworkData"/></returns>
    public static List<SmokeGrenadeNetworkData> GetThrowableData(this NetDataReader reader)
    {
        var amount = reader.GetInt();
        List<SmokeGrenadeNetworkData> throwables = new(amount);
        for (var i = 0; i < amount; i++)
        {
            SmokeGrenadeNetworkData data = new()
            {
                Id = reader.GetString(),
                Position = reader.GetUnmanaged<Vector3>(),
                Template = reader.GetString(),
                Time = reader.GetInt(),
                Orientation = reader.GetUnmanaged<Quaternion>(),
                PlatformId = reader.GetShort()
            };
            throwables.Add(data);
        }

        return throwables;
    }

    /// <summary>
    /// Serializes a <see cref="Profile"/>
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> to write data to</param>
    /// <param name="profile">The <see cref="Profile"/> to serialize</param>
    public static void PutProfile(this NetDataWriter writer, Profile profile)
    {
        _bufferWriter.PutEFTProfileDescriptor(new(profile, FikaGlobals.SearchControllerSerializer));
        writer.CompressAndPutByteArray(_bufferWriter.Data);
        _bufferWriter.Reset();
    }

    /// <summary>
    /// Deserializes a <see cref="Profile"/>
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> to read data from</param>
    /// <returns>The deserialized <see cref="Profile"/></returns>
    public static Profile GetProfile(this NetDataReader reader)
    {
        _bufferReader.SetSource(reader.DecompressAndGetByteArray());
        return new Profile(_bufferReader.GetEFTProfileDescriptor());
    }

    /// <summary>
    /// Serializes a <see cref="List{WorldInteractiveObject.InteractiveObjectStatusInfo}"/> of <see cref="WorldInteractiveObject"/> data
    /// </summary>
    /// <param name="interactiveObjectsData">The interactive states to serialize</param>
    public static void PutInteractivesStates(this NetDataWriter writer, List<WorldInteractiveObject.InteractiveObjectStatusInfo> interactiveObjectsData)
    {
        writer.Put(interactiveObjectsData.Count);
        for (var i = 0; i < interactiveObjectsData.Count; i++)
        {
            writer.Put(interactiveObjectsData[i].NetId);
            writer.Put(interactiveObjectsData[i].State);
            writer.Put(interactiveObjectsData[i].IsBroken);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="List{WorldInteractiveObject.InteractiveObjectStatusInfo}"/> of <see cref="WorldInteractiveObject"/> data
    /// </summary>
    /// <returns>A <see cref="List{T}"/> of <see cref="WorldInteractiveObject.InteractiveObjectStatusInfo"/></returns>
    public static List<WorldInteractiveObject.InteractiveObjectStatusInfo> GetInteractivesStates(this NetDataReader reader)
    {
        var amount = reader.GetInt();
        List<WorldInteractiveObject.InteractiveObjectStatusInfo> interactivesStates = new(amount);
        for (var i = 0; i < amount; i++)
        {
            WorldInteractiveObject.InteractiveObjectStatusInfo data = new()
            {
                NetId = reader.GetInt(),
                State = reader.GetByte(),
                IsBroken = reader.GetBool()
            };
            interactivesStates.Add(data);
        }

        return interactivesStates;
    }

    /// <summary>
    /// Serializes a <see cref="Dictionary{int, byte}"/> of <see cref="LampController"/> information
    /// </summary>
    /// <param name="lampStates">The lamp states to serialize</param>
    public static void PutLampStates(this NetDataWriter writer, Dictionary<int, byte> lampStates)
    {
        var amount = lampStates.Count;
        writer.Put(amount);
        foreach (var lampState in lampStates)
        {
            writer.Put(lampState.Key);
            writer.Put(lampState.Value);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="Dictionary{int, byte}"/> of <see cref="LampController"/> information
    /// </summary>
    /// <returns>A <see cref="Dictionary{TKey, TValue}"/> of information for <see cref="LampController"/>s</returns>
    public static Dictionary<int, byte> GetLampStates(this NetDataReader reader)
    {
        var amount = reader.GetInt();
        Dictionary<int, byte> states = new(amount);
        for (var i = 0; i < amount; i++)
        {
            states.Add(reader.GetInt(), reader.GetByte());
        }

        return states;
    }

    /// <summary>
    /// Serializes a <see cref="Dictionary{int, Vector3}"/> of <see cref="WindowBreaker"/> information
    /// </summary>
    /// <param name="windowBreakerStates">The window breaker states to serialize</param>
    public static void PutWindowBreakerStates(this NetDataWriter writer, Dictionary<int, Vector3> windowBreakerStates)
    {
        var amount = windowBreakerStates.Count;
        writer.Put(amount);
        foreach (var windowBreakerState in windowBreakerStates)
        {
            writer.Put(windowBreakerState.Key);
            writer.PutUnmanaged(windowBreakerState.Value);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="Dictionary{int, Vector3}"/> of <see cref="WindowBreaker"/> information
    /// </summary>
    /// <returns>A <see cref="Dictionary{TKey, TValue}"/> of information for <see cref="WindowBreaker"/>s</returns>
    public static Dictionary<int, Vector3> GetWindowBreakerStates(this NetDataReader reader)
    {
        var amount = reader.GetInt();
        Dictionary<int, Vector3> states = new(amount);
        for (var i = 0; i < amount; i++)
        {
            states.Add(reader.GetInt(), reader.GetUnmanaged<Vector3>());
        }

        return states;
    }

    /// <summary>
    /// Serializes a <see cref="MongoID"/>
    /// </summary>
    /// <param name="mongoId">The <see cref="MongoID"/> to serialize</param>
    public static void PutMongoID(this NetDataWriter writer, MongoID mongoId)
    {
        writer.Put(mongoId?._timeStamp ?? 0u);
        writer.Put(mongoId?._counter ?? 0ul);
    }

    /// <summary>
    /// Deserializes a <see cref="MongoID"/>
    /// </summary>
    /// <returns>A new <see cref="MongoID"/></returns>
    public static MongoID GetMongoID(this NetDataReader reader)
    {
        MongoID id = new()
        {
            _timeStamp = reader.GetUInt(),
            _counter = reader.GetULong()
        };

        id._stringID = NetworkUtils.FormatMongoId(id._timeStamp, id._counter);
        id.InitMongoID();

        return id;
    }

    /// <summary>
    /// Serializes a <see cref="MongoID"/>? (nullable)
    /// </summary>
    /// <param name="mongoId">The nullable <see cref="MongoID"/> to serialize</param>
    public static void PutNullableMongoID(this NetDataWriter writer, MongoID? mongoId)
    {
        if (mongoId is not MongoID id)
        {
            writer.Put(false);
            return;
        }

        writer.Put(true);
        writer.PutMongoID(id);
    }

    /// <summary>
    /// Deserializes a <see cref="MongoID"/>? (nullable)
    /// </summary>
    /// <returns>A new <see cref="MongoID"/>? (nullable)</returns>
    public static MongoID? GetNullableMongoID(this NetDataReader reader)
    {
        if (!reader.GetBool())
        {
            return null;
        }

        return reader.GetMongoID();
    }

    /// <summary>
    /// Tries to read a nullable <see cref="MongoID"/> from the stream.
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> instance reading the data.</param>
    /// <param name="mongoId">
    /// When this method returns, contains the <see cref="MongoID"/> read from the stream if it exists;
    /// otherwise, <see langword="null"/>. This parameter is passed uninitialized.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if a <see cref="MongoID"/> was successfully read; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryGetNullableMongoId(this NetDataReader reader, out MongoID? mongoId)
    {
        if (!reader.GetBool())
        {
            mongoId = null;
            return false;
        }

        mongoId = reader.GetMongoID();
        return true;
    }

    /// <summary>
    /// Serializes a <see cref="TraderServiceAvailabilityData"/>
    /// </summary>
    /// <param name="traderService">The trader service to serialize</param>
    public static void PutTraderService(this NetDataWriter writer, TraderServiceAvailabilityData traderService)
    {
        writer.PutMongoID(traderService.TraderId);
        writer.PutEnum(traderService.ServiceType);
        writer.Put(traderService.CanAfford);
        writer.Put(traderService.WasPurchasedInThisRaid);
        writer.Put(traderService.ItemsToPay.Count);
        foreach (var itemToPay in traderService.ItemsToPay)
        {
            writer.PutMongoID(itemToPay.Key);
            writer.Put(itemToPay.Value);
        }
        var uniqueAmount = traderService.UniqueItems.Length;
        writer.Put(uniqueAmount);
        for (var i = 0; i < uniqueAmount; i++)
        {
            writer.PutMongoID(traderService.UniqueItems[i]);
        }
        writer.Put(traderService.SubServices.Count);
        foreach ((var key, var value) in traderService.SubServices)
        {
            writer.Put(key);
            writer.Put(value);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="TraderServiceAvailabilityData"/>
    /// </summary>
    /// <returns>A <see cref="TraderServiceAvailabilityData"/></returns>
    public static TraderServiceAvailabilityData GetTraderService(this NetDataReader reader)
    {
        TraderServiceAvailabilityData traderService = new()
        {
            TraderId = reader.GetMongoID(),
            ServiceType = reader.GetEnum<ETraderServiceType>(),
            CanAfford = reader.GetBool(),
            WasPurchasedInThisRaid = reader.GetBool()
        };
        var toPayAmount = reader.GetInt();
        traderService.ItemsToPay = new(toPayAmount);
        for (var i = 0; i < toPayAmount; i++)
        {
            traderService.ItemsToPay[reader.GetMongoID()] = reader.GetInt();
        }
        var uniqueAmount = reader.GetInt();
        var uniqueItems = new Il2CppReferenceArray<MongoID>(uniqueAmount);
        for (var i = 0; i < uniqueAmount; i++)
        {
            uniqueItems[i] = reader.GetMongoID();
        }
        traderService.UniqueItems = uniqueItems;
        var subAmount = reader.GetInt();
        traderService.SubServices = new(subAmount);
        for (var i = 0; i < subAmount; i++)
        {
            traderService.SubServices[reader.GetString()] = reader.GetInt();
        }
        return traderService;
    }

    /// <summary>
    /// Writes a <see cref="Profile.HealthInfo"/> into a raw <see cref="byte"/>[]
    /// </summary>
    /// <param name="health">The health info to serialize</param>
    /// <returns><see cref="byte"/>[]</returns>
    public static byte[] SerializeHealthInfo(this Profile.HealthInfo health)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);

        writer.WriteValueInfo(health.Energy);
        writer.WriteValueInfo(health.Hydration);
        writer.WriteValueInfo(health.Temperature);
        writer.WriteValueInfo(health.Poison);
        const float standard = 1f;
        // Heal Rate
        writer.Write(standard);
        // Damage Rate
        writer.Write(standard);
        // Damage Multiplier
        writer.Write(standard);
        // Energy Rate
        writer.Write(standard);
        // Hydration Rate
        writer.Write(standard);
        // Temperate Rate
        writer.Write(standard);
        // Damage Coeff
        writer.Write(standard);
        // Stamina Coeff
        writer.Write(standard);

        // The reader goes through the parts in this order. The dictionary has the order it was filled in, which is another one after the
        // health controller stored it: a teammate of a reconnected player had the health of the wrong parts
        for (var i = EBodyPart.Head; i <= EBodyPart.RightLeg; i++)
        {
            var bodyPartInfo = health.BodyParts[i].Health;
            writer.Write(bodyPartInfo.Current <= bodyPartInfo.Minimum);
            writer.Write(bodyPartInfo.Current);
            writer.Write(bodyPartInfo.Maximum);
        }

        // Effect Amount - Set to 0 as it's a fresh profile
        const short effectAmount = 0;
        writer.Write(effectAmount);
        const byte end = 42;
        writer.Write(end);

        return stream.ToArray();
    }

    /// <summary>
    /// Writes a <see cref="Profile.HealthInfo.ValueInfo"/> into <see cref="byte"/>s
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="valueInfo"></param>
    public static void WriteValueInfo(this BinaryWriter writer, Profile.HealthInfo.ValueInfo valueInfo)
    {
        // The client reads these back as HealthValue(current, maximum, minimum)
        writer.Write(valueInfo.Current);
        writer.Write(valueInfo.Maximum);
        writer.Write(valueInfo.Minimum);
    }

    /// <summary>
    /// Serializes a <see cref="ArtilleryProjectileSyncPacket"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="artilleryStruct"></param>
    public static void PutArtilleryStruct(this NetDataWriter writer, ArtilleryProjectileSyncPacket artilleryStruct)
    {
        writer.Put(artilleryStruct.id);
        writer.PutUnmanaged(artilleryStruct.position);
        writer.Put(artilleryStruct.explosion);
    }

    /// <summary>
    /// Deserializes a <see cref="ArtilleryProjectileSyncPacket"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="ArtilleryProjectileSyncPacket"/> with data</returns>
    public static ArtilleryProjectileSyncPacket GetArtilleryStruct(this NetDataReader reader)
    {
        return new()
        {
            id = reader.GetInt(),
            position = reader.GetUnmanaged<Vector3>(),
            explosion = reader.GetBool()
        };
    }

    /// <summary>
    /// Serializes a <see cref="GrenadeSyncPacket"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="grenadeStruct"></param>
    public static void PutGrenadeStruct(this NetDataWriter writer, GrenadeSyncPacket grenadeStruct)
    {
        writer.Put(grenadeStruct.Id);
        writer.PutUnmanaged(grenadeStruct.Position);
        writer.PutUnmanaged(grenadeStruct.Rotation);
        writer.Put(grenadeStruct.CollisionNumber);
        writer.Put(grenadeStruct.Done);
        if (!grenadeStruct.Done)
        {
            writer.PutUnmanaged(grenadeStruct.Velocity);
            writer.PutUnmanaged(grenadeStruct.AngularVelocity);
        }
    }

    /// <summary>
    /// Deserializes a <see cref="GrenadeSyncPacket"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="GrenadeSyncPacket"/> with data</returns>
    public static GrenadeSyncPacket GetGrenadeStruct(this NetDataReader reader)
    {
        GrenadeSyncPacket grenadeStruct = new()
        {
            Id = reader.GetInt(),
            Position = reader.GetUnmanaged<Vector3>(),
            Rotation = reader.GetUnmanaged<Quaternion>(),
            CollisionNumber = reader.GetByte()
        };

        if (!reader.GetBool())
        {
            grenadeStruct.Velocity = reader.GetUnmanaged<Vector3>();
            grenadeStruct.AngularVelocity = reader.GetUnmanaged<Vector3>();
            return grenadeStruct;
        }

        grenadeStruct.Done = true;
        return grenadeStruct;
    }

    /// <summary>
    /// Serializes a <see cref="SynchronizableObjectPacket"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="airplaneDataPacketStruct"></param>
    public static void PutAirplaneDataPacketStruct(this NetDataWriter writer, SynchronizableObjectPacket airplaneDataPacketStruct)
    {
        writer.PutEnum(airplaneDataPacketStruct.ObjectType);
        writer.Put(airplaneDataPacketStruct.ObjectId);

        switch (airplaneDataPacketStruct.ObjectType)
        {
            case SynchronizableObjectType.AirDrop:
                writer.PutUnmanaged(airplaneDataPacketStruct.Position);
                writer.PutUnmanaged(airplaneDataPacketStruct.Rotation);
                writer.Put(airplaneDataPacketStruct.Outdated);
                writer.Put(airplaneDataPacketStruct.IsStatic);
                writer.PutEnum(airplaneDataPacketStruct.PacketData.AirdropDataPacket.AirdropType);
                writer.PutEnum(airplaneDataPacketStruct.PacketData.AirdropDataPacket.FallingStage);
                writer.Put(airplaneDataPacketStruct.PacketData.AirdropDataPacket.SignalFire);
                writer.Put(airplaneDataPacketStruct.PacketData.AirdropDataPacket.UniqueId);
                return;
            case SynchronizableObjectType.AirPlane:
                writer.PutUnmanaged(airplaneDataPacketStruct.Position);
                writer.PutUnmanaged(airplaneDataPacketStruct.Rotation);
                writer.Put(airplaneDataPacketStruct.PacketData.AirplaneDataPacket.AirplanePercent);
                writer.Put(airplaneDataPacketStruct.Outdated);
                writer.Put(airplaneDataPacketStruct.IsStatic);
                return;
            case SynchronizableObjectType.Tripwire:
                writer.PutEnum(airplaneDataPacketStruct.PacketData.TripwireDataPacket.State);
                writer.PutUnmanaged(airplaneDataPacketStruct.Position);
                writer.PutUnmanaged(airplaneDataPacketStruct.Rotation);
                writer.Put(airplaneDataPacketStruct.IsActive);
                return;
        }
    }

    /// <summary>
    /// Deserializes a <see cref="SynchronizableObjectPacket"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns></returns>
    public static SynchronizableObjectPacket GetAirplaneDataPacketStruct(this NetDataReader reader)
    {
        SynchronizableObjectPacket packet = new()
        {
            ObjectType = reader.GetEnum<SynchronizableObjectType>(),
            ObjectId = reader.GetInt(),
            PacketData = new()
        };

        switch (packet.ObjectType)
        {
            case SynchronizableObjectType.AirDrop:
                packet.Position = reader.GetUnmanaged<Vector3>();
                packet.Rotation = reader.GetUnmanaged<Vector3>();
                packet.Outdated = reader.GetBool();
                packet.IsStatic = reader.GetBool();
                var airdropData = packet.PacketData;
                airdropData.AirdropDataPacket = new()
                {
                    AirdropType = reader.GetEnum<EAirdropType>(),
                    FallingStage = reader.GetEnum<EAirdropFallingStage>(),
                    SignalFire = reader.GetBool(),
                    UniqueId = reader.GetInt()
                };
                packet.PacketData = airdropData;
                break;
            case SynchronizableObjectType.AirPlane:
                packet.Position = reader.GetUnmanaged<Vector3>();
                packet.Rotation = reader.GetUnmanaged<Vector3>();
                var airplaneData = packet.PacketData;
                airplaneData.AirplaneDataPacket = new()
                {
                    AirplanePercent = reader.GetInt()
                };
                packet.PacketData = airplaneData;
                packet.Outdated = reader.GetBool();
                packet.IsStatic = reader.GetBool();
                break;
            case SynchronizableObjectType.Tripwire:
                var tripwireData = packet.PacketData;
                tripwireData.TripwireDataPacket = new()
                {
                    State = reader.GetEnum<ETripwireState>()
                };
                packet.PacketData = tripwireData;
                packet.Position = reader.GetUnmanaged<Vector3>();
                packet.Rotation = reader.GetUnmanaged<Vector3>();
                packet.IsActive = reader.GetBool();
                break;
        }

        return packet;
    }

    /// <summary>
    /// Serializes a <see cref="PlayerInfoPacket"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="packet"></param>
    public static void PutPlayerInfoPacket(this NetDataWriter writer, PlayerInfoPacket packet)
    {
        writer.PutProfile(packet.Profile);
        writer.PutMongoID(packet.ControllerId);
        writer.PutNullableMongoID(packet.ItemId);
        writer.PutByteArray(packet.HealthByteArray ?? []);

        writer.Put(packet.FirstOperationId);
        writer.PutEnum(packet.ControllerType);

        byte flags = 0;
        if (packet.IsStationary)
        {
            flags |= 1;
        }

        if (packet.IsZombie)
        {
            flags |= 2;
        }

        writer.Put(flags);
    }

    /// <summary>
    /// Deserializes a <see cref="PlayerInfoPacket"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="PlayerInfoPacket"/> with data</returns>
    public static PlayerInfoPacket GetPlayerInfoPacket(this NetDataReader reader)
    {
        PlayerInfoPacket packet = new()
        {
            Profile = reader.GetProfile(),
            ControllerId = reader.GetMongoID(),
            ItemId = reader.GetNullableMongoID(),
            HealthByteArray = reader.GetByteArray(),

            FirstOperationId = reader.GetUShort(),
            ControllerType = reader.GetEnum<EHandsControllerType>(),
        };

        var flags = reader.GetByte();
        packet.IsStationary = (flags & 1) != 0;
        packet.IsZombie = (flags & 2) != 0;

        return packet;
    }

    /// <summary>
    /// Serializes a <see cref="WeatherNode"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="weatherClass"></param>
    public static void PutWeatherClass(this NetDataWriter writer, WeatherNode weatherClass)
    {
        writer.Put(weatherClass.Time);

        writer.PutUnmanaged(weatherClass.MainWindDirection);
        writer.PutUnmanaged(weatherClass.MainWindPosition);
        writer.PutUnmanaged(weatherClass.TopWindDirection);
        writer.PutUnmanaged(weatherClass.TopWindPosition);

        writer.Put(weatherClass.AtmospherePressure);
        writer.Put(weatherClass.Cloudness);
        writer.Put(weatherClass.GlobalFogDensity);
        writer.Put(weatherClass.GlobalFogHeight);
        writer.Put(weatherClass.LyingWater);
        writer.Put(weatherClass.Rain);
        writer.Put(weatherClass.RainRandomness);
        writer.Put(weatherClass.ScaterringFogDensity);
        writer.Put(weatherClass.ScaterringFogHeight);
        writer.Put(weatherClass.Temperature);
        writer.Put(weatherClass.Turbulence);
        writer.Put(weatherClass.Wind);

        writer.Put(weatherClass.WindDirection);
    }

    /// <summary>
    /// Deserializes a <see cref="WeatherNode"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="WeatherNode"/> with data</returns>
    public static WeatherNode GetWeatherClass(this NetDataReader reader)
    {
        return new WeatherNode()
        {
            Time = reader.GetLong(),

            MainWindDirection = reader.GetUnmanaged<Vector2>(),
            MainWindPosition = reader.GetUnmanaged<Vector2>(),
            TopWindDirection = reader.GetUnmanaged<Vector2>(),
            TopWindPosition = reader.GetUnmanaged<Vector2>(),

            AtmospherePressure = reader.GetFloat(),
            Cloudness = reader.GetFloat(),
            GlobalFogDensity = reader.GetFloat(),
            GlobalFogHeight = reader.GetFloat(),
            LyingWater = reader.GetFloat(),
            Rain = reader.GetFloat(),
            RainRandomness = reader.GetFloat(),
            ScaterringFogDensity = reader.GetFloat(),
            ScaterringFogHeight = reader.GetFloat(),
            Temperature = reader.GetFloat(),
            Turbulence = reader.GetFloat(),
            Wind = reader.GetFloat(),

            WindDirection = reader.GetInt(),
        };
    }

    /// <summary>
    /// Serializes a <see cref="CorpseSyncPackets"/>
    /// </summary>
    /// <param name="writer"></param>
    /// <param name="packet"></param>
    public static void PutCorpseSyncPacket(this NetDataWriter writer, CorpseSyncPackets packet)
    {
        writer.PutEFTItemDescriptor(packet.InventoryDescriptor);

        writer.PutUnmanaged(packet.Direction);
        writer.PutUnmanaged(packet.Point);
        writer.Put(packet.Force);

        writer.PutEnum(packet.BodyPartColliderType);
        writer.PutEnum(packet.ItemSlot);
    }

    /// <summary>
    /// Deserializes a <see cref="CorpseSyncPackets"/>
    /// </summary>
    /// <param name="reader"></param>
    /// <returns>A <see cref="CorpseSyncPackets"/> with data</returns>
    public static CorpseSyncPackets GetCorpseSyncPacket(this NetDataReader reader)
    {
        return new CorpseSyncPackets()
        {
            InventoryDescriptor = reader.GetEFTItemDescriptor(),

            Direction = reader.GetUnmanaged<Vector3>(),
            Point = reader.GetUnmanaged<Vector3>(),
            Force = reader.GetFloat(),

            BodyPartColliderType = reader.GetEnum<EBodyPartColliderType>(),
            ItemSlot = reader.GetEnum<EquipmentSlot>()
        };
    }

    /// <summary>
    /// Writes a <see cref="CorpseSyncPacket"/>
    /// </summary>
    /// <param name="writer">The writer to write data to</param>
    /// <param name="packet">The <see cref="CorpseSyncPacket"/> instance to serialize</param>
    public static void PutRagdollStruct(this NetDataWriter writer, CorpseSyncPacket packet)
    {
        writer.Put(packet.Id);
        writer.PutUnmanaged(packet.Position);
        writer.Put(packet.Done);

        if (packet.Done)
        {
            var transforms = packet.TransformSyncs;
            for (var i = 0; i < 12; i++)
            {
                var transform = transforms.Get(i);
                writer.PutUnmanaged(transform.Position);
                writer.PutUnmanaged(transform.Rotation);
            }
        }
    }

    /// <summary>
    /// Reads a <see cref="CorpseSyncPacket"/>
    /// </summary>
    /// <param name="reader">The reader to read data from.</param>
    /// <returns>The deserialized <see cref="CorpseSyncPacket"/></returns>
    public static CorpseSyncPacket GetRagdollStruct(this NetDataReader reader)
    {
        CorpseSyncPacket packet = new()
        {
            Id = reader.GetInt(),
            Position = reader.GetUnmanaged<Vector3>(),
            Done = reader.GetBool()
        };

        if (packet.Done)
        {
            CorpseTransformSyncs transforms = new();
            for (var i = 0; i < 12; i++)
            {
                transforms.Set(i, new()
                {
                    Position = reader.GetUnmanaged<Vector3>(),
                    Rotation = reader.GetUnmanaged<Quaternion>()
                });
            }

            packet.TransformSyncs = transforms;
        }

        return packet;
    }

    /// <summary>
    /// Writes a <see cref="EFT.LootSyncPacket"/>
    /// </summary>
    /// <param name="writer">The writer to write data to</param>
    /// <param name="packet">The <see cref="EFT.LootSyncPacket"/> to serialize</param>
    public static void PutLootSyncStruct(this NetDataWriter writer, EFT.LootSyncPacket packet)
    {
        writer.Put(packet.Id);
        writer.PutUnmanaged(packet.Position);
        writer.PutUnmanaged(packet.Rotation);
        writer.Put(packet.Done);

        if (!packet.Done)
        {
            writer.PutUnmanaged(packet.Velocity);
            writer.PutUnmanaged(packet.AngularVelocity);
        }
    }

    /// <summary>
    /// Reads a <see cref="EFT.LootSyncPacket"/>
    /// </summary>
    /// <param name="reader">The reader to read data from</param>
    /// <returns>The deserialized <see cref="EFT.LootSyncPacket"/></returns>
    public static EFT.LootSyncPacket GetLootSyncStruct(this NetDataReader reader)
    {
        EFT.LootSyncPacket data = new()
        {
            Id = reader.GetInt(),
            Position = reader.GetUnmanaged<Vector3>(),
            Rotation = reader.GetUnmanaged<Quaternion>(),
            Done = reader.GetBool()
        };

        if (!data.Done)
        {
            data.Velocity = reader.GetUnmanaged<Vector3>();
            data.AngularVelocity = reader.GetUnmanaged<Vector3>();
        }

        return data;
    }

    /// <summary>
    /// Compresses a float value into a fixed bit-width integer and writes it to the NetDataWriter. <br/>
    /// Supports 8 or 16 bit compression for network efficiency.
    /// </summary>
    /// <param name="writer">The network data writer</param>
    /// <param name="value">The float value to compress</param>
    /// <param name="min">Minimum expected float value (clamping lower bound)</param>
    /// <param name="max">Maximum expected float value (clamping upper bound)</param>
    /// <param name="compression">Number of bits to use for compression (8 or 16)</param>
    public static void PutPackedFloat(this NetDataWriter writer, float value, float min, float max, EFloatCompression compression = EFloatCompression.Low)
    {
        // Clamp input value to expected range
        var clamped = Mathf.Clamp(value, min, max);

        // Calculate max integer value for the bit width (e.g., 255 for 8 bits, 65535 for 16 bits)
        var maxInt = (1 << (int)compression) - 1;

        // Normalize and quantize using rounding for better precision
        var quantized = Mathf.RoundToInt((clamped - min) / (max - min) * maxInt);

        if (compression is EFloatCompression.High)
        {
            writer.Put((byte)quantized);
        }
        else
        {
            writer.Put((ushort)quantized);
        }
    }

    /// <summary>
    /// Reads a compressed float value from the NetDataReader that was packed with a fixed bit-width integer. <br/>
    /// Supports 8 or 16 bit decompression.
    /// </summary>
    /// <param name="reader">The network data reader</param>
    /// <param name="min">Minimum expected float value (used for decompression range)</param>
    /// <param name="max">Maximum expected float value (used for decompression range)</param>
    /// <param name="compression">Number of bits used during compression (8 or 16)</param>
    /// <returns>The decompressed float value.</returns>
    public static float GetPackedFloat(this NetDataReader reader, float min, float max, EFloatCompression compression = EFloatCompression.Low)
    {
        var maxInt = (1 << (int)compression) - 1;
        int quantized;

        if (compression is EFloatCompression.High)
        {
            quantized = reader.GetByte();
        }
        else
        {
            quantized = reader.GetUShort();
        }

        var normalized = (float)quantized / maxInt;
        return min + (normalized * (max - min));
    }

    /// <summary>
    /// Scales an integer value from a specified input range to a target byte range and writes it
    /// </summary>
    /// <param name="writer">The NetDataWriter to write to</param>
    /// <param name="value">The integer value to scale</param>
    /// <param name="minValue">The minimum value of the input integer range</param>
    /// <param name="maxValue">The maximum value of the input integer range</param>
    public static void PutPackedInt(this NetDataWriter writer, int value, int minValue, int maxValue)
    {
        const int minTarget = 0;
        const int maxTarget = byte.MaxValue;

        var clampedValue = Mathf.Clamp(value, minValue, maxValue) - minValue;
        var rangeInput = maxValue - minValue;
        const int rangeTarget = maxTarget - minTarget;

        var normalized = (float)clampedValue / rangeInput;
        var scaled = (int)(minTarget + (normalized * rangeTarget));

        var result = (byte)Mathf.Clamp(scaled, minTarget, maxTarget);
        writer.Put(result);
    }

    /// <summary>
    /// Scales a byte value from a specified input range to a target integer range
    /// </summary>
    /// <param name="reader">The NetDataReader to read from</param>
    /// <param name="minTarget">The minimum value of the target integer range</param>
    /// <param name="maxTarget">The maximum value of the target integer range</param>
    /// <returns>The scaled integer value within the target range</returns>
    public static int GetPackedInt(this NetDataReader reader, int minTarget, int maxTarget)
    {
        const int minValue = 0;
        const int maxValue = byte.MaxValue;

        var value = reader.GetByte();

        const int rangeInput = maxValue - minValue;
        var clampedValue = Mathf.Clamp(value, minValue, maxValue) - minValue;
        float rangeTarget = maxTarget - minTarget;

        var normalized = (float)clampedValue / rangeInput;
        return (int)(minTarget + (normalized * rangeTarget));
    }

    /// <summary>
    /// Writes the head rotation angles, compressing each <see cref="float"/> using high compression.
    /// </summary>
    /// <param name="writer">The network data writer to write to</param>
    /// <param name="rotation">The head rotation</param>
    public static void PutHeadRotation(this NetDataWriter writer, Vector2 rotation)
    {
        writer.PutPackedFloat(rotation.x, -50f, 20f, EFloatCompression.High);
        writer.PutPackedFloat(rotation.y, -40f, 40f, EFloatCompression.High);
    }

    /// <summary>
    /// Reads the head rotation angles, decompressing each <see cref="float"/> using high compression.
    /// </summary>
    /// <param name="reader">The network data reader to read from</param>
    /// <returns>A <see cref="Vector2"/> representing the head rotation</returns>
    public static Vector2 GetHeadRotation(this NetDataReader reader)
    {
        return new()
        {
            x = reader.GetPackedFloat(-50f, 20f, EFloatCompression.High),
            y = reader.GetPackedFloat(-40f, 40f, EFloatCompression.High)
        };
    }

    /// <summary>
    /// Writes the movement direction <see cref="Vector2"/>, compressing each <see cref="float"/> using high compression.
    /// </summary>
    /// <param name="writer">The network data writer to write to</param>
    /// <param name="movementDirection">The movement direction</param>
    public static void PutMovementDirection(this NetDataWriter writer, Vector2 movementDirection)
    {
        writer.PutPackedFloat(movementDirection.x, -1f, 1f, EFloatCompression.High);
        writer.PutPackedFloat(movementDirection.y, -1f, 1f, EFloatCompression.High);
    }

    /// <summary>
    /// Reads the movement direction <see cref="Vector2"/>, decompressing each <see cref="float"/> using high compression.
    /// </summary>
    /// <param name="reader">The network data reader to read from</param>
    /// <returns>A <see cref="Vector2"/> representing movement direction</returns>
    public static Vector2 GetMovementDirection(this NetDataReader reader)
    {
        return new()
        {
            x = reader.GetPackedFloat(-1f, 1f, EFloatCompression.High),
            y = reader.GetPackedFloat(-1f, 1f, EFloatCompression.High)
        };
    }

    /// <summary>
    /// Writes a <see cref="Vector2"/> of the players rotation
    /// </summary>
    /// <param name="writer">The <see cref="NetDataWriter"/> instance to write to</param>
    /// <param name="rotation">
    /// The <see cref="Vector2"/> representing the rotation, where:
    /// <list type="bullet">
    /// <item><description><c>x</c> is stored as a raw float</description></item>
    /// <item><description><c>y</c> is stored as a compressed float in the range [-90, 90] using <see cref="EFloatCompression.High"/></description></item>
    /// </list>
    /// </param>
    public static void PutRotation(this NetDataWriter writer, Vector2 rotation)
    {
        writer.Put(rotation.x);
        writer.PutPackedFloat(rotation.y, -90f, 90f, EFloatCompression.High);
    }

    /// <summary>
    /// Serializes a <see cref="GameDateTime"/>
    /// </summary>
    /// <param name="writer">The writer to write with</param>
    /// <param name="gameDateTime">The <see cref="GameDateTime"/> to serialize</param>
    public static void PutGameDateTime(this NetDataWriter writer, GameDateTime gameDateTime)
    {
        writer.Put(gameDateTime.StatedRealDateTime.ToBinary());
        // The clock on the other side starts counting from this time when it is read
        writer.Put(gameDateTime.Calculate().ToBinary());
        writer.Put(gameDateTime.TimeFactor);
        writer.Put(gameDateTime.TimeFactorMod);
    }

    /// <summary>
    /// Deserializes a <see cref="GameDateTime"/>
    /// </summary>
    /// <param name="reader">The reader to read with</param>
    /// <returns>A new <see cref="GameDateTime"/> with data</returns>
    public static GameDateTime GetGameDateTime(this NetDataReader reader)
    {
        return new GameDateTime((DateTime.FromBinary(reader.GetLong())).ToIl2Cpp(), (DateTime.FromBinary(reader.GetLong())).ToIl2Cpp(), reader.GetFloat())
        {
            TimeFactorMod = reader.GetFloat()
        };
    }

    /// <summary>
    /// Reads a <see cref="Vector2"/> of the players rotation
    /// </summary>
    /// <param name="reader">The <see cref="NetDataReader"/> instance to read from</param>
    /// <returns>
    /// A <see cref="Vector2"/> where:
    /// <list type="bullet">
    /// <item><description><c>x</c> is read as a raw float.</description></item>
    /// <item><description><c>y</c> is read as a compressed float in the range [-90, 90] using <see cref="EFloatCompression.High"/>.</description></item>
    /// </list>
    /// </returns>
    public static Vector2 GetRotation(this NetDataReader reader)
    {
        return new()
        {
            x = reader.GetFloat(),
            y = reader.GetPackedFloat(-90f, 90f, EFloatCompression.High)
        };
    }

    /// <summary>
    /// Serializes a TimeSpan structure as a 64-bit integer tick count into the writer stream.
    /// </summary>
    public static void PutTimeSpan(this NetDataWriter writer, TimeSpan target)
    {
        writer.Put(target.Ticks);
    }

    /// <summary>
    /// Deserializes a 64-bit integer tick count from the reader stream and reconstructs a TimeSpan structure.
    /// </summary>
    public static TimeSpan GetTimeSpan(this NetDataReader reader)
    {
        var ticks = reader.GetLong();
        return new TimeSpan(ticks);
    }
    
    public static IRequestPacket GetRequestSubPacket(this NetDataReader reader, ERequestSubPacketType type)
    {
        switch (type)
        {
            case ERequestSubPacketType.SpawnPoint:
                return new SpawnPointRequest(reader);
            case ERequestSubPacketType.Weather:
                return new WeatherRequest(reader);
            case ERequestSubPacketType.Exfiltration:
                return new ExfiltrationRequest(reader);
            case ERequestSubPacketType.TraderServices:
                return new TraderServicesRequest(reader);
            case ERequestSubPacketType.CharacterSync:
                return new RequestCharactersPacket(reader);
            case ERequestSubPacketType.BattlePassDocuments:
                return new BattlePassDocumentsRequest(reader);
            case ERequestSubPacketType.TransitPoints:
                return new TransitPointsRequest(reader);
            default:
                FikaGlobals.LogError("Type was outside of bounds!");
                return null;
        }
    }
}

/// <summary>
/// Specifies the number of bits used for packing a floating-point value.
/// </summary>
/// <remarks>
/// This enum is used to define the precision of the bit-packed float representation. <br/>
/// Higher bit counts provide greater precision but use more bandwidth.
/// </remarks>
public enum EFloatCompression : byte
{
    /// <summary>
    /// Pack the float using 8 bits (1 byte). <br/>
    /// Provides lower precision but reduces bandwidth usage.
    /// </summary>
    High = 8,

    /// <summary>
    /// Pack the float using 16 bits (2 bytes). <br/>
    /// Provides higher precision than 8 bits but uses more bandwidth.
    /// </summary>
    Low = 16
}