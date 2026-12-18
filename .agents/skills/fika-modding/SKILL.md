---
name: fika-modding
description: Reference guide for building Fika-compatible SPT/EFT mods against Fika.Core.dll for SPT 5.0 (IL2CPP). Use when implementing Fika networking, custom packets (INetSerializable / INetReusable), FikaEventDispatcher hooks, inventory replication, custom inventory operations (EFTSerializationExtensions.RegisterPolymorphicType), ThrottledMono, or PlayerSnapshotter<T> interpolation.
---

# Fika Networking & Modding Reference for AI Agents

This document explains how Fika's in-raid UDP networking and modding API work in `Fika.Core.dll` for SPT 5.0. It is written specifically for AI agents building **external Fika-compatible mods** against `Fika.Core.dll`.

The game runs on IL2CPP. Read [Working With IL2CPP](https://wiki.sp-tushonka.com/modding/SPT_50_Modding/Working_With_IL2CPP) for the parts that have nothing to do with Fika. Mods for SPT 4.1 need the version of this document on Fika's 4.1 branch.

---

## 1. Non-Negotiable Rules (Common AI Mistakes to Avoid)

Read these before writing a single line of code:

1. **NEVER implement `IGenericPacket`, `IPlayerPacket`, or `IFirearmPacket` for custom mod packets.**
   Even though `SendGenericPacket`, `SendPlayerPacket`, and `SendFirearmPacket` are `public` on `IFikaNetworkManager`, their receive paths (`HandleGenericPacket`, `HandlePlayerPacket`, `HandleFirearmPacket`) are closed `switch` statements over Fika's internal enums (`EGenericPacketType`, `EPlayerPacketType`, `EFirearmPacketType`). External mods cannot register handlers for them. Always use `INetSerializable` (or `INetReusable` for high-frequency collection packets).
2. **NEVER bypass `InventoryController.Execute` for inventory changes.**
   `FikaServer` is authoritative over all inventory operations. Mutating items, grids, stacks, or slots directly—or executing an operation's result directly instead of passing the operation through `EFT.Player.InventoryController.Execute`—bypasses authority and replication and **will cause inventory desync**.
3. **NEVER reference upstream `LiteNetLib`.**
   Fika embeds a customized fork under `Fika.Core.Networking.LiteNetLib` and `Fika.Core.Networking.LiteNetLib.Utils`. Types like `INetSerializable`, `NetDataWriter`, `NetDataReader`, `NetPeer`, and `DeliveryMethod` come from Fika's namespaces.
4. **ALWAYS register every custom packet on BOTH `FikaServer` and `FikaClient`.**
   Register inside `FikaNetworkManagerCreatedEvent`. Receiving an unregistered packet throws `ParseException` on every packet arrival.
5. **NEVER double-send on the server when a client sends with `broadcast: true`.**
   When a client sends with `broadcast: true`, `FikaServer.OnNetworkReceive` automatically forwards the raw packet bytes to all other clients **before** invoking the server's own packet callback. Calling `SendData` again inside the server callback will send duplicates to every other client.
6. **NEVER assume clients can talk peer-to-peer.**
   A `FikaClient` only ever has **one** `NetPeer` (`ServerConnection`), and it is always the server. Clients are never directly aware of other clients.
7. **NEVER spam packets every `Update()`.**
   Throttle periodic updates using `ThrottledMono` (e.g., 20 Hz) and smooth continuous state on receivers using `PlayerSnapshotter<T>` + `NetworkTimeSync.NetworkTime`.
8. **ALWAYS respect Headless hosts (`FikaBackendUtils.IsHeadless`).**
   A Headless client is always a raid host (`FikaBackendUtils.IsServer == true`), has no local human player/camera/UI, and should not run rendering, input, or local-player-only logic.
9. **NEVER use `Singleton<IFikaNetworkManager>`.**
   Nothing creates it on SPT 5.0. Use `FikaGlobals.NetworkManager`. It is `null` while no network manager is active.
10. **ALWAYS give classes that derive from a game or Unity class a public `IntPtr` constructor.**
    This includes `MonoBehaviour` and `ThrottledMono`. The game cannot create the object without it. Packets do not need one.

---

## 2. Network Architecture & Topology

Fika uses a **star topology** over UDP via its embedded `LiteNetLib` stack:

- **One authoritative host (`FikaServer`)**: Runs on either a hosting player or a Headless instance. Always assigned `NetId = 1` (remote peers are assigned sequential `NetId`s starting at `2`).
- **Zero or more clients (`FikaClient`)**: Each connects exclusively to `FikaServer`.
- **Unified interface (`IFikaNetworkManager`)**: Both `FikaServer` and `FikaClient` implement `IFikaNetworkManager` and are MonoBehaviours attached to `NetManagerUtils.FikaGameObject` (`DontDestroyOnLoad`).
- **Polling**: Both `FikaServer.Update()` and `FikaClient.Update()` call `PollEvents()` on the Unity main thread every frame, so all packet callbacks execute on the **Unity main thread**.

### Accessing the Network Manager

```csharp
using Fika.Core.Main.Utils;
using Fika.Core.Networking;

// Null while no Fika raid network manager is active
IFikaNetworkManager netManager = FikaGlobals.NetworkManager;
if (netManager != null)
{
    int myNetId = netManager.NetId;
}

// Role checks
bool isServer = FikaBackendUtils.IsServer;         // true on Host and Headless
bool isClient = FikaBackendUtils.IsClient;         // true on joined Clients
bool isHeadless = FikaBackendUtils.IsHeadless;     // true only on Headless host
bool isSoloHost = FikaBackendUtils.IsSinglePlayer; // host with 0 connected peers
```

When you need class-specific methods not on `IFikaNetworkManager` (such as `FikaServer.SendNetReusableToPeer` or `FikaClient.SendReusable` / `FikaServer.SendReusableToAll`), access the concrete singleton (`using Comfort.Common;`):

- `Singleton<FikaServer>.Instance` (only when `FikaBackendUtils.IsServer`)
- `Singleton<FikaClient>.Instance` (only when `FikaBackendUtils.IsClient`)

---

## 3. Wire Format & Broadcast Routing

Understanding the exact wire framing prevents almost all routing bugs:

| Direction | Wire Framing |
|---|---|
| **Client → Server** | `[byte broadcast (0 or 1)]` `[byte EPacketType]` `[payload...]` |
| **Server → Client** | `[byte EPacketType]` `[payload...]` *(no broadcast byte)* |

### How `FikaServer.OnNetworkReceive` Routes Packets

```mermaid
flowchart LR
    C1["Client 1 calls SendData(..., broadcast)"] -->|"broadcast byte + EPacketType + payload"| S["FikaServer.OnNetworkReceive"]
    S --> B{"broadcast byte == 1?"}
    B -->|"Yes"| F["Server immediately forwards remaining bytes to Client 2..N (excludes Client 1)"]
    B -->|"No"| L
    F --> L["Server dispatches packet to its own local handler"]
```

Key implications for modders:

- **Client sending with `broadcast: true`**:
  1. Server automatically relays the exact bytes to all other clients (excluding sender).
  2. Server **also** deserializes and runs its own registered callback for that packet.
  3. **Do NOT call `SendData` inside the server callback** for a packet sent with `broadcast: true`, or other clients receive it twice.
- **Client sending with `broadcast: false` (default)**:
  1. Only the server receives and handles the packet.
  2. Use this for client-to-server requests where the server validates/authorizes and then responds with `SendDataToPeer(..., senderPeer)` or broadcasts a result with `SendData(...)`.
- **Server sending**:
  - `SendData(ref packet, deliveryMethod)` always sends to **all** connected clients (the `broadcast` parameter is ignored on `FikaServer`).
  - `SendData(ref packet, deliveryMethod, peerToIgnore)` sends to all connected clients except `peerToIgnore`.
  - `SendDataToPeer(ref packet, deliveryMethod, peer)` sends only to `peer`. (Never use this on a client to target another client—clients only know the server.)

---

## 4. Packet System (What to Use & What Not to Use)

When `EPacketType.Serializable` is received, both `FikaServer` and `FikaClient` pass the reader to `NetPacketProcessor.ReadAllPackets(reader, peer)`.

### How `NetPacketProcessor` Identifies Packets

- Fika's `NetPacketProcessor` writes a **2-byte CRC-16-CCITT hash** (`ushort`) of `typeof(T).ToString()` before the payload.
- Because the hash is computed from the full CLR type name, **server and client must use the exact same namespace and type name** for any packet type.
- If a received hash is not in `_callbacks`, `NetPacketProcessor` throws `ParseException("Undefined packet in NetDataReader: <hash>")`.

### Option 1: `INetSerializable` (Default for Most Mod Packets)

Implement `Fika.Core.Networking.LiteNetLib.Utils.INetSerializable`.

- Use a **`struct`** for packets sent frequently (avoids heap allocations on send).
- Use a **`class`** only for infrequent/complex packets.
- Make fields `public`, and read/write them in the **exact same order** in `Serialize` and `Deserialize`.

```csharp
using Fika.Core.Networking.LiteNetLib.Utils;

namespace MyMod.Packets;

public struct CustomActionPacket : INetSerializable
{
    public int PlayerNetId;
    public byte ActionId;
    public float Value;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(PlayerNetId);
        writer.Put(ActionId);
        writer.Put(Value);
    }

    public void Deserialize(NetDataReader reader)
    {
        PlayerNetId = reader.GetInt();
        ActionId = reader.GetByte();
        Value = reader.GetFloat();
    }
}
```

#### Registering `INetSerializable`

```csharp
// Client (or when you don't need sender NetPeer)
manager.RegisterPacket<CustomActionPacket>(OnCustomActionReceived);

// Server (when you need the sender's NetPeer, e.g. to reply with SendDataToPeer)
manager.RegisterPacket<CustomActionPacket, NetPeer>(OnCustomActionReceivedServer);
```

> **Important Reuse Caveat (`RegisterPacket`)**:
> Internally, `NetPacketProcessor.SubscribeNetSerializable<T>` creates **one** cached instance (`var reference = new T();`) and reuses it on every receive (`reference.Deserialize(reader); onReceive(reference);`).
> - If `T` is a `struct`, `onReceive` receives a value copy, but any field not overwritten in `Deserialize` will retain its value from the previous packet!
> - If `T` is a `class`, the **exact same object reference** is mutated on every receive—never store that reference for later use without copying its data.

#### Sending `INetSerializable`

```csharp
var packet = new CustomActionPacket
{
    PlayerNetId = myNetId,
    ActionId = 1,
    Value = 42.5f
};

// Broadcast from client to server + all other clients, or from server to all clients
FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);

// Server replying to a specific peer
FikaGlobals.NetworkManager.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, senderPeer);
```

### Option 2: `INetReusable` (Recommended for High-Frequency Packets with Collections)

Do **not** allocate new `List<T>` or `T[]` inside packets sent frequently—GC pressure will tank raid performance. Instead, implement `Fika.Core.Networking.Packets.INetReusable` on a `sealed class`, keep a single persistent instance, mutate its collections, and use manual `Serialize`/`Deserialize` with zero reflection overhead.

Why `INetReusable` is preferred over `IReusable`:
- Manual `Serialize(NetDataWriter)` / `Deserialize(NetDataReader)` (no reflection, no `RegisterCustomType` required for nested types).
- Available directly on `IFikaNetworkManager` (`RegisterNetReusable`, `SendNetReusable`, `UnregisterNetReusable`), with full `broadcast` and `peerToIgnore` support.
- Separate lifecycle hooks:
  - `Clear()` is called automatically on the **sender** immediately after `SendNetReusable` / `SendNetReusableToPeer` finishes writing.
  - `Flush()` is called automatically on the **receiver** immediately after your receive callback returns.

> **Subtle Gotcha**: `NetPacketProcessor.SubscribeNetReusable<T>` internally calls `_netSerializer.Register<T>()`, which inspects public read/write (`{ get; set; }`) properties. Store your collections/data in **fields** (e.g., `public readonly List<T> Entries = new(16);`) rather than `{ get; set; }` properties so `NetSerializer` does not reject custom types.

```csharp
using System.Collections.Generic;
using Fika.Core.Networking.LiteNetLib.Utils;
using Fika.Core.Networking.Packets;

namespace MyMod.Packets;

public sealed class CustomBatchPacket : INetReusable
{
    // Use fields (not public { get; set; } properties) for manual serialization
    public readonly List<int> Ids = new(16);

    public bool HasData => Ids.Count > 0;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Ids.Count);
        for (int i = 0; i < Ids.Count; i++)
        {
            writer.Put(Ids[i]);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        int count = reader.GetInt();
        for (int i = 0; i < count; i++)
        {
            Ids.Add(reader.GetInt());
        }
    }

    // Called automatically after SendNetReusable / SendNetReusableToPeer
    public void Clear()
    {
        Ids.Clear();
    }

    // Called automatically on the receiver after the handle callback returns
    public void Flush()
    {
        Ids.Clear();
    }
}
```

#### Registering & Sending `INetReusable`

```csharp
// Register inside FikaNetworkManagerCreatedEvent
if (FikaBackendUtils.IsServer)
{
    e.Manager.RegisterNetReusable<CustomBatchPacket, NetPeer>(OnBatchReceivedServer);
}
else
{
    e.Manager.RegisterNetReusable<CustomBatchPacket>(OnBatchReceivedClient);
}

// Send from either server or client via IFikaNetworkManager (automatically calls Clear())
if (_batchPacket.HasData)
{
    FikaGlobals.NetworkManager.SendNetReusable(
        ref _batchPacket,
        DeliveryMethod.ReliableOrdered,
        broadcast: true);
}

// Or send to a specific peer from FikaServer (automatically calls Clear())
Singleton<FikaServer>.Instance.SendNetReusableToPeer(
    ref _batchPacket,
    DeliveryMethod.ReliableOrdered,
    targetPeer);
```

> **Note on `IReusable` (older wiki pattern)**: Older docs mention `IReusable` (`RegisterReusable` + `FikaClient.SendReusable` / `FikaServer.SendReusableToAll`). `IReusable` relies on LiteNetLib's reflection-based `NetSerializer`, requires all serialized members to be `public { get; set; }` properties, requires calling `RegisterCustomType<T>` for any non-primitive property/element types, and forces `broadcast: true` on `FikaClient.SendReusable`. Prefer `INetReusable` for new mods.

### Internal Packet Interfaces — DO NOT USE in Mods

The following exist on `IFikaNetworkManager` strictly for Fika's own internal networking:

| Interface / Method | Why Mods Must Not Use It |
|---|---|
| `IGenericPacket` / `SendGenericPacket` | Dispatched by hardcoded `EGenericPacketType` switch in `FikaServer`/`FikaClient`. |
| `IPlayerPacket` / `SendPlayerPacket` | Dispatched by hardcoded `EPlayerPacketType` switch in `FikaServer`/`FikaClient`. |
| `IFirearmPacket` / `SendFirearmPacket` | Dispatched by hardcoded `EFirearmPacketType` switch in `FikaServer`/`FikaClient`. |
| `SendPlayerState` / `SendBTRPacket` / `SendVOIPData` | Dedicated raw wire paths for Fika's built-in player snapshots, BTR, and Dissonance VOIP. |

---

## 5. Lifecycle & Fika Events (`FikaEventDispatcher`)

Subscribe and unsubscribe via `Fika.Core.Modding.FikaEventDispatcher`:

```csharp
using Fika.Core.Modding;
using Fika.Core.Modding.Events;

FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetworkManagerCreated);
FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetworkManagerCreated);
```

### Available Events (`Fika.Core.Modding.Events`)

| Event | Members | When It Fires / Usage |
|---|---|---|
| `FikaNetworkManagerCreatedEvent` | `IFikaNetworkManager Manager` | Fires in `NetManagerUtils.InitNetManager` after `FikaServer.Init()` or `FikaClient.Init()` completes. **Register all custom types and packets here.** |
| `FikaNetworkManagerDestroyedEvent` | `IFikaNetworkManager Manager` | Fires in `FikaServer.OnDestroy()` / `FikaClient.OnDestroy()`. Clean up raid-scoped state here. |
| `PeerConnectedEvent` | `NetPeer Peer`, `IFikaNetworkManager NetworkManager` | Fires on server when a client connects, and on client when connected to server. Good for sending initial sync state to a newly joined peer. |
| `PeerDisconnectedEvent` | `NetPeer Peer`, `IFikaNetworkManager NetworkManager` | Fires when a peer disconnects. |
| `FikaGameCreatedEvent` | `IFikaGame Game` | Fires when the Fika game instance is created. |
| `AbstractGameCreatedEvent` | `AbstractGame Game` | Fires when EFT's `AbstractGame` is created. |
| `GameWorldStartedEvent` | `GameWorld GameWorld` | Fires when `GameWorld` starts. |
| `FikaRaidStartedEvent` | `bool IsServer` *(field)* | Fires when the raid starts. |
| `FikaGameEndedEvent` | `bool IsServer`, `ExitStatus ExitStatus`, `string ExitName` | Fires when the raid ends. |

### Transit & Reconnect Caveat

- During map **transit** (`FikaBackendUtils.IsTransit == true`), `NetManagerUtils.DestroyNetManager` does **not** destroy `FikaServer`/`FikaClient`; instead it calls `CoopHandler.CleanUpForTransit()` and keeps the network manager alive. Do not assume `FikaNetworkManagerDestroyedEvent` fires between transited raids—also listen to `FikaGameEndedEvent` or `GameWorldStartedEvent` to reset per-map state.
- During **reconnect** (`FikaBackendUtils.IsReconnect == true`), a client joins an already-running raid. If your mod holds world state, sync it to reconnecting peers (e.g., on `PeerConnectedEvent` or via a client request packet).

---

## 6. Serialization & Delivery Methods

### Customized `NetDataWriter` / `NetDataReader` Methods

Fika extends LiteNetLib's `NetDataWriter` and `NetDataReader` with zero-allocation unmanaged helpers:

- `writer.PutUnmanaged<T>(value)` / `reader.GetUnmanaged<T>()` — for any `unmanaged` struct (e.g., `Vector3`, `Vector2`, `Quaternion`).
- `writer.PutEnum<T>(enumVal)` / `reader.GetEnum<T>()` — for any `unmanaged, Enum` type (writes exact underlying size, e.g., 1 byte for `enum : byte`).
- `writer.PutUnmanagedArray<T>(arr)` / `reader.GetUnmanagedArray<T>()`.

### Built-In `FikaSerializationExtensions` (`Fika.Core.Networking`)

Use Fika's existing extension methods instead of reinventing serialization:

- **Bit-packed primitives** (use whenever full float precision isn't needed):
  - `PutPackedFloat(value, min, max, EFloatCompression.High | Low)` / `GetPackedFloat(...)` — `High` = 8-bit (1 byte), `Low` = 16-bit (2 bytes).
  - `PutPackedInt(value, min, max)` / `GetPackedInt(min, max)` — scales into 1 byte.
  - `PutRotation` / `GetRotation`, `PutHeadRotation` / `GetHeadRotation`, `PutMovementDirection` / `GetMovementDirection`.
- **EFT & common types**:
  - `PutMongoID` / `GetMongoID` and `PutNullableMongoID` / `GetNullableMongoID` / `TryGetNullableMongoId` (updates `MongoID` counters properly).
  - `PutItem` / `GetItem` (uses EFT `ItemBinarySerializer`).
  - `PutItemDescriptor` / `GetItemDescriptor` (LZ4-compressed).
  - `PutProfile` / `GetProfile` (LZ4-compressed).
  - `PutByteArray` / `GetByteArray` and `CompressAndPutByteArray` / `DecompressAndGetByteArray` (LZ4).
  - `PutTimeSpan` / `GetTimeSpan`, `PutGameDateTime` / `GetGameDateTime`. `PutTimeSpan` takes a .NET `TimeSpan`. Convert one from the game with `ToManaged()` (`using SPTushonka.Reflection.Il2Cpp;`).
- **`EFTSerializationExtensions`** also provides direct `NetDataWriter`/`NetDataReader` extensions for EFT descriptors.
- **Do NOT use `WriterPoolManager`** (Mirror's `NetworkWriter`)—it is `[Obsolete("Use EFTSerializationExtensions instead", true)]`.

### Choosing a `DeliveryMethod`

- `DeliveryMethod.ReliableOrdered`: State transitions, one-off events, interactions, requests/responses where order and delivery matter.
- `DeliveryMethod.ReliableUnordered`: Reliable notifications/updates where arrival order doesn't matter.
- `DeliveryMethod.Unreliable` (or `Sequenced`): High-frequency continuous state (positions, animations, progress bars) paired with `PlayerSnapshotter<T>` where the next tick supersedes dropped packets.

---

## 7. Inventory Authority & Replication (CRITICAL)

Fika enforces **server-authoritative inventory replication**:

1. Every player has an `EFT.Player.InventoryController`.
2. When an operation is executed through `InventoryController.Execute`:
   - On a **client**, Fika intercepts the operation, serializes its EFT descriptor into an `InventoryPacket` (with `NetId` and `CallbackId`), and sends it to `FikaServer`.
   - On the **server** (`FikaServer.Callbacks.cs` → `OnInventoryPacketReceived`), Fika reconstructs the operation via `IOperationHandler.CreateOperationFromDescriptor(packet.Descriptor)`.
   - If valid, the server sends `OperationCallbackPacket(Started)` to the sender, broadcasts the `InventoryPacket` to all other clients, executes the operation on the server, and sends `OperationCallbackPacket(Succeeded)` back to the sender.
   - If invalid or an error occurs, the server sends `OperationCallbackPacket(Failed)` **and** `ResyncInventoryIdPacket` to the sender to recover.
3. On other clients, `FikaClient` reconstructs the operation from the descriptor and queues it in `_inventoryOperations`, executing in strict order once foreign events settle.

### Rules for Modders Touching Inventory

- **ALWAYS** build the change with `EFT.InventoryLogic.ItemManipulator` (`Move`, `Remove`, `Merge`, `QuickFindAppropriatePlace`) and `simulate: true`, then pass the result to `player.InventoryController.TryRunNetworkTransaction(...)`. It turns the result into an operation and runs it through `InventoryController.Execute`.
- **NEVER** call the result's `Execute()` directly or mutate `Grid`, `Slot`, `StackObjectsCount`, or item states directly to skip the controller.
- **NEVER** invent custom "sync my inventory mutation" packets as a substitute for going through `InventoryController.Execute` when a standard or custom EFT operation can be used—Fika already replicates every operation that goes through `Execute`.

### Custom Inventory Operations (`EFTSerializationExtensions.RegisterPolymorphicType`)

When your mod introduces a **brand-new inventory action** (like merging meds/food in [MergeConsumables](https://github.com/Lacyway/MergeConsumables)), do **not** bypass `InventoryController` with custom packets. Instead, follow the two-part architecture of **MergeConsumables**. Its source is written for SPT 4.1, the examples below are the SPT 5.0 version.

1. **Base mod (SP + Fika compatible, no `Fika.Core` dependency required):**
   - Implement an `ISyncOperationResult` with `CanExecute`, `Execute`, `RollBack` and `RaiseEvents`. The method that builds it takes `simulate: true` (validate & roll back without side effects).
   - Implement an `AbstractAsyncOperation<TResult>` whose `ToDescriptor()` returns a custom `InventoryOperationDescriptor` subclass (populating `Operation = this`, `OwnerId = OwnerId`, `OperationId = Id`, plus your custom fields).
   - Implement the `InventoryOperationDescriptor` subclass with `ToInventoryOperation(IPlayer player)` that resolves items via `player.FindItemById(...)`, simulates the action (`simulate: true`), and returns a new instance of your operation with `OperationId`.
   - Patch `ItemController.ConvertOperationResultToOperation` to map your result to your operation using `__instance.GetAndIncrementNextOperationId()` and call `Enable()` on the patch in `Load()`.
   - Put `[GameClass]` (`using SPTushonka.GameClasses;`) on these classes, make them `partial` and declare the constructors you call as `partial`. The analyzers write the rest. Fields only your mod reads can stay ordinary C# fields.
2. **Thin Fika compatibility plugin (hard-depends on `com.fika.core` + your base mod):**
   - You do **not** need any custom `INetSerializable` packets or `FikaEventDispatcher` hooks!
   - Register each custom `InventoryOperationDescriptor` once during `Load()` via `EFTSerializationExtensions.RegisterPolymorphicType<T>(serializer, deserializer)`.
   - Fika's built-in `InventoryPacket` pipeline will automatically serialize your descriptor, execute it authoritatively on `FikaServer`, broadcast it to all clients, and handle callbacks/rollbacks.

```csharp
// In your base mod: the simulated or executed change
[GameClass]
public sealed partial class MergeFoodResult : Il2CppSystem.Object, ISyncOperationResult
{
    public FoodDrink Source;
    public FoodDrink Target;
    public float Count;
    public ItemController Controller;

    public partial MergeFoodResult();

    public bool CanExecute(ItemController itemController) => Source.TemplateId == Target.TemplateId;

    public OperationResult Execute()
    {
        // MergeFood returns null and sets the result when the merge is allowed
        var error = MergeFoodHelper.MergeFood(Source, Target, Count, Controller, simulate: false, out var result);
        return error != null ? new OperationResult(error) : new OperationResult(result);
    }

    public void RollBack() => MergeFoodHelper.MergeFood(Target, Source, Count, Controller, simulate: false, out _);

    public void RaiseEvents(IItemOwner controller, CommandStatus status)
    {
        Source.RaiseRefreshEvent(false, true);
        Target.RaiseRefreshEvent(false, true);
    }
}
```

```csharp
// In your base mod: the operation the inventory controller runs
[GameClass]
public sealed partial class MergeFoodOperation : AbstractAsyncOperation<MergeFoodResult>
{
    private MergeFoodResult _result;

    public partial MergeFoodOperation(ushort id, ItemController controller, MergeFoodResult simulatedResult);

    partial void OnCreated(ushort id, ItemController controller, MergeFoodResult simulatedResult)
    {
        _result = simulatedResult;
    }

    // The game waits for its own task type
    public override Il2CppSystem.Threading.Tasks.Task<IResult> ExecuteInternal() => ExecuteAsync().ToIl2Cpp();

    private async Task<IResult> ExecuteAsync()
    {
        var source = _result.Source;
        var target = _result.Target;
        var targetAddress = target.Parent;

        await OutProcess(source, source.Parent, targetAddress, new RemoveSuboperation(source, this)).AsManaged();
        Execute();
        await InProcess(target, targetAddress, new AddSuboperation(target, targetAddress, this)).AsManaged();
        return FinishExecution();
    }

    public override InventoryOperationDescriptor ToDescriptor() => new MergeFoodDescriptor
    {
        Operation = this,
        OwnerId = OwnerId,
        OperationId = Id,
        SourceItem = _result.Source.Id,
        TargetItem = _result.Target.Id,
        Count = _result.Count
    };
}
```

```csharp
// In your base mod: custom InventoryOperationDescriptor
[GameClass]
public sealed partial class MergeFoodDescriptor : InventoryOperationDescriptor
{
    public string SourceItem;
    public string TargetItem;
    public float Count;

    public partial MergeFoodDescriptor();

    public override OperationCreationResult<AbstractOperation> ToInventoryOperation(IPlayer player)
    {
        var sourceResult = player.FindItemById(SourceItem);
        if (sourceResult.Failed) return sourceResult.Error;
        if (sourceResult.Value is not FoodDrink sourceFood) return new StringError("The source item is not food");

        var targetResult = player.FindItemById(TargetItem);
        if (targetResult.Failed) return targetResult.Error;
        if (targetResult.Value is not FoodDrink targetFood) return new StringError("The target item is not food");

        // Always pass simulate: true when reconstructing from a descriptor
        var error = MergeFoodHelper.MergeFood(sourceFood, targetFood, Count, player.InventoryController, simulate: true, out var result);
        if (error != null) return error;

        return new MergeFoodOperation(OperationId, player.InventoryController, result);
    }
}
```

```csharp
// In your base mod: map custom IOperationResult -> AbstractOperation
public sealed class ConvertOperationResultToOperation_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        typeof(ItemController).GetMethod(nameof(ItemController.ConvertOperationResultToOperation));

    [PatchPrefix]
    public static bool Prefix(ItemController __instance, IOperationResult operationResult, ref AbstractOperation __result)
    {
        if (operationResult is MergeFoodResult mergeFoodResult)
        {
            __result = new MergeFoodOperation(__instance.GetAndIncrementNextOperationId(), __instance, mergeFoodResult);
            return false;
        }
        return true;
    }
}
```

```csharp
// In your thin Fika compatibility plugin (hard-depends on "com.fika.core" and base mod):
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib.Utils;

[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
[BepInDependency("com.author.basemod", BepInDependency.DependencyFlags.HardDependency)]
[BepInPlugin("com.author.basemod.fika", "BaseModFika", "1.0.0")]
internal sealed class BaseModFikaPlugin : BasePlugin
{
    public override void Load()
    {
        EFTSerializationExtensions.RegisterPolymorphicType<MergeFoodDescriptor>(
            PutMergeFoodDescriptor,
            ReadMergeFoodDescriptor);
    }

    private static void PutMergeFoodDescriptor(NetDataWriter writer, MergeFoodDescriptor descriptor)
    {
        // Always serialize base InventoryOperationDescriptor fields first
        writer.Put(descriptor.OperationId);
        writer.PutMongoID(descriptor.OwnerId);
        writer.Put(descriptor.SourceItem);
        writer.Put(descriptor.TargetItem);
        writer.Put(descriptor.Count);
    }

    private static MergeFoodDescriptor ReadMergeFoodDescriptor(NetDataReader reader) => new()
    {
        OperationId = reader.GetUShort(),
        OwnerId = reader.GetMongoID(),
        SourceItem = reader.GetString(),
        TargetItem = reader.GetString(),
        Count = reader.GetFloat()
    };
}
```

> **Custom Operation Caveats**:
> - `RegisterPolymorphicType<T>` adds `typeof(T)` to the end of Fika's type list and assigns the next sequential `byte` ID (256 types max).
> - Because IDs are positional, **server and all clients must register the same types in the exact same order** (register deterministically in `Load()`).
> - Always serialize `OperationId` (`ushort`) and `OwnerId` (`MongoID`) from `InventoryOperationDescriptor` alongside your custom fields.
> - `RemoveSuboperation` belongs to the item that leaves its place and `AddSuboperation` to the one that receives. SPT 4.1 uses these two names the other way round.
> - `Comfort.Common` has its own `AbstractOperation`. Add `using AbstractOperation = EFT.InventoryLogic.Operations.AbstractOperation;` when a file uses both namespaces.
> - `ToIl2Cpp()` and `AsManaged()` come from `using SPTushonka.Reflection.Il2Cpp;`.

---

## 8. Throttling, Bandwidth & Snapshotting

### Bandwidth Reality Check

Every UDP datagram adds ~29–72 bytes of header overhead (20–60B IP + 8B UDP + 1–4B LiteNetLib). Sending a 12-byte `Vector3` every frame at 120 FPS wastes ~5 KB/s (~300 KB/min) for a single value.

### Throttling with `ThrottledMono`

Inherit `Fika.Core.Main.Custom.ThrottledMono` to send periodic updates at a fixed tick rate (e.g., `20f` = 20 ticks/sec):

```csharp
using System;
using Fika.Core.Main.Custom;

public sealed class MySyncSender : ThrottledMono
{
    public MySyncSender(IntPtr pointer) : base(pointer)
    {
    }

    public override float UpdateRate => 20f; // 20 Hz

    protected override void Awake()
    {
        base.Awake(); // REQUIRED: initializes _secondsPerTick
        // your init
    }

    public override void Tick()
    {
        // Send throttled packet here
    }
}
```

> **Gotcha**: If you override `Awake()`, you **must** call `base.Awake()`, otherwise `_secondsPerTick` remains `0` and `Tick()` will run every single frame!

### Zero-Allocation Interpolation with `PlayerSnapshotter<T>`

For smooth continuous synchronization (positions, rotations, physics/animation parameters), use `Fika.Core.Networking.Snapshotting.PlayerSnapshotter<T>` with `NetworkTimeSync.NetworkTime` (`Time.unscaledTimeAsDouble`).

> **Naming Note**: Older wiki documentation refers to this class as `Snapshotter<T>`. The actual class name in `Fika.Core.dll` is **`PlayerSnapshotter<T>`** (`namespace Fika.Core.Networking.Snapshotting`).

Key properties of `PlayerSnapshotter<T>`:
- `where T : struct, ISnapshot` — 0-byte allocation ring buffer (power-of-two capacity, default `32`).
- Built-in `TimeSyncEMA` (aligns remote and local clocks) and `AdaptiveJitterBuffer` (default 50ms base delay, 250ms max delay).
- Monotonic render-time clamping (prevents backwards snaps on jitter spikes) and automatic out-of-order / duplicate packet rejection.
- Velocity-based extrapolation up to `maxExtrapolationTime` (default `0.1s`), then `EBufferState.Stale`.

```csharp
using System;
using Fika.Core.Networking.Snapshotting;
using UnityEngine;

public struct EntitySnapshot : ISnapshot
{
    public double RemoteTime { get; }
    public double LocalTime { get; }

    public Vector3 Position;
    public Vector3 Velocity;
    public Quaternion Rotation;

    public EntitySnapshot(Vector3 pos, Vector3 vel, Quaternion rot, double remoteTime, double localTime)
    {
        Position = pos;
        Velocity = vel;
        Rotation = rot;
        RemoteTime = remoteTime;
        LocalTime = localTime;
    }
}

public sealed class EntityInterpolator : MonoBehaviour
{
    private readonly PlayerSnapshotter<EntitySnapshot> _snapshotter = new();

    public EntityInterpolator(IntPtr pointer) : base(pointer)
    {
    }

    // Call when packet arrives (packet carries sender's NetworkTimeSync.NetworkTime as remoteTime)
    public void OnSnapshotPacket(Vector3 pos, Vector3 vel, Quaternion rot, double remoteTime)
    {
        var snap = new EntitySnapshot(pos, vel, rot, remoteTime, NetworkTimeSync.NetworkTime);
        _snapshotter.AddSnapshot(in snap);
    }

    private void Update()
    {
        var state = _snapshotter.GetInterpolationIndices(
            NetworkTimeSync.NetworkTime, out int from, out int to, out float t);

        if (state == EBufferState.Stale)
        {
            return;
        }

        // Always use 'ref readonly var' to avoid copying the snapshot struct
        ref readonly var snapFrom = ref _snapshotter.GetSnapshot(from);

        if (state == EBufferState.Interpolating)
        {
            ref readonly var snapTo = ref _snapshotter.GetSnapshot(to);
            transform.position = Vector3.LerpUnclamped(snapFrom.Position, snapTo.Position, t);
            transform.rotation = Quaternion.SlerpUnclamped(snapFrom.Rotation, snapTo.Rotation, t);
        }
        else if (state == EBufferState.Extrapolating)
        {
            // In Extrapolating, 'from' is the newest snapshot and 't' is elapsed seconds since it
            transform.position = snapFrom.Position + (snapFrom.Velocity * t);
            transform.rotation = snapFrom.Rotation;
        }
    }
}
```

---

## 9. Essential Fika Helper Classes

### `CoopHandler` (`Fika.Core.Main.Components.CoopHandler`)

Access via `FikaGlobals.NetworkManager.CoopHandler` or `CoopHandler.TryGetCoopHandler(out var coopHandler)`:

- `Players` (`Dictionary<int, FikaPlayer>`): All synced players (human + AI) keyed by `FikaPlayer.NetId`.
- `HumanPlayers` (`List<FikaPlayer>`): All human players in the raid.
- `MyPlayer` (`FikaPlayer`): The local player (may be `null` on Headless).
- `LocalGameInstance` (`IFikaGame`): The active Fika game instance.
- `ExtractedPlayers` (`List<int>`): `NetId`s of players who have extracted.
- `QuitState` (`EQuitState`): `None`, `Dead`, or `Extracted`.

### `FikaBackendUtils` (`Fika.Core.Main.Utils.FikaBackendUtils`)

- `IsServer`, `IsClient`, `IsHeadless`, `IsSinglePlayer`
- `IsScav`, `IsReconnect`, `IsTransit`, `IsSpectator`, `IsHeadlessGame`, `IsHeadlessRequester`
- `Profile`, `PMCName`, `GroupId`, `ServerGuid`, `RaidCode`

### `FikaGlobals` (`Fika.Core.Main.Utils.FikaGlobals`)

- General utility and logging helpers used across `Fika.Core`.

---

## 10. Minimal End-to-End Mod Pattern

```csharp
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Fika.Core.Main.Components;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace MyFikaMod;

public struct PingEffectPacket : INetSerializable
{
    public int SenderNetId;
    public Vector3 Position;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(SenderNetId);
        writer.PutUnmanaged(Position);
    }

    public void Deserialize(NetDataReader reader)
    {
        SenderNetId = reader.GetInt();
        Position = reader.GetUnmanaged<Vector3>();
    }
}

[BepInPlugin("com.author.myfikamod", "MyFikaMod", "1.0.0")]
[BepInDependency("com.fika.core")]
public sealed class MyFikaModPlugin : BasePlugin
{
    public override void Load()
    {
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetManagerCreated);
    }

    public override bool Unload()
    {
        FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetManagerCreated);
        return true;
    }

    private void OnNetManagerCreated(FikaNetworkManagerCreatedEvent e)
    {
        if (FikaBackendUtils.IsServer)
        {
            e.Manager.RegisterPacket<PingEffectPacket, NetPeer>(OnPingEffectServer);
        }
        else
        {
            e.Manager.RegisterPacket<PingEffectPacket>(OnPingEffectClient);
        }
    }

    public static void SendPingEffect(Vector3 position)
    {
        var netManager = FikaGlobals.NetworkManager;
        if (netManager == null)
        {
            return;
        }

        var packet = new PingEffectPacket
        {
            SenderNetId = netManager.NetId,
            Position = position
        };

        // broadcast: true -> server relays to all other clients AND invokes OnPingEffectServer locally
        netManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
    }

    private void OnPingEffectServer(PingEffectPacket packet, NetPeer senderPeer)
    {
        // Do NOT re-send here because SendPingEffect used broadcast: true!
        if (!FikaBackendUtils.IsHeadless)
        {
            ApplyEffectLocally(packet);
        }
    }

    private void OnPingEffectClient(PingEffectPacket packet)
    {
        ApplyEffectLocally(packet);
    }

    private void ApplyEffectLocally(PingEffectPacket packet)
    {
        if (CoopHandler.TryGetCoopHandler(out var coop) &&
            coop.Players.TryGetValue(packet.SenderNetId, out var sender))
        {
            // Apply effect using sender + packet.Position
        }
    }
}
```
