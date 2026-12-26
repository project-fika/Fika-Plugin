using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using System;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.Components;

public class ItemPositionSyncer : MonoBehaviour
{
    public ItemPositionSyncer(IntPtr pointer) : base(pointer)
    {
    }

    private FikaServer _server;
    private FikaClient _client;
    private bool _isServer;
    private ObservedLootItem _lootItem;
    private EFT.LootSyncPacket _data;

    private bool PhysicsDone
    {
        get
        {
            return _lootItem.RigidBody == null;
        }
    }

    public static void Create(GameObject gameObject, bool isServer, ObservedLootItem lootItem)
    {
        var posSync = gameObject.AddComponent<ItemPositionSyncer>();
        posSync._isServer = isServer;
        if (isServer)
        {
            posSync._server = Singleton<FikaServer>.Instance;
        }
        else
        {
            posSync._client = Singleton<FikaClient>.Instance;
        }
        posSync._lootItem = lootItem;
        posSync._data = new()
        {
            Id = lootItem.GetNetId()
        };
    }

    public void Start()
    {
        if (_lootItem == null)
        {
            FikaGlobals.LogError("ItemPositionSyncer::Start: LootItem was null!");
            Destroy(this);
            return;
        }

        if (_lootItem.RigidBody == null)
        {
            FikaGlobals.LogError("ItemPositionSyncer::Start: Rigidbody was null!");
            Destroy(this);
            return;
        }

        _data.Position = _lootItem.transform.position;
        _data.Rotation = _lootItem.transform.rotation;
        _data.Velocity = _lootItem.RigidBody.linearVelocity;
        _data.AngularVelocity = _lootItem.RigidBody.angularVelocity;
        if (_isServer)
        {
            _server.FikaHostWorld.AddLootSyncStruct(_data);
            return;
        }

        _client.FikaClientWorld.AddLootSyncStruct(_data);
        _lootItem.ItemOwner.RemoveItemEvent += ItemOwner_RemoveItemEvent;
    }

    private void ItemOwner_RemoveItemEvent(RemoveItemEventArgs obj)
    {
        NotifyDone();
    }

    public void FixedUpdate()
    {
        // Picked up before it came to rest, a pooled magazine keeps this component
        if (_lootItem == null || _lootItem.ItemOwner == null)
        {
            Destroy(this);
            return;
        }

        if (PhysicsDone)
        {
            NotifyDone();
            return;
        }

        _data.Position = _lootItem.transform.position;
        _data.Rotation = _lootItem.transform.rotation;
        _data.Velocity = _lootItem.RigidBody.linearVelocity;
        _data.AngularVelocity = _lootItem.RigidBody.angularVelocity;

        if (_isServer)
        {
            _server.FikaHostWorld.AddLootSyncStruct(_data);
            return;
        }

        _client.FikaClientWorld.AddLootSyncStruct(_data);
    }

    private void NotifyDone()
    {
#if DEBUG
        FikaGlobals.LogInfo($"{_lootItem.Item.LocalizedShortName()} rigid body done");
#endif

        _data.Position = _lootItem.transform.position;
        _data.Rotation = _lootItem.transform.rotation;
        _data.Velocity = Vector3.zero;
        _data.AngularVelocity = Vector3.zero;
        _data.Done = true;

        if (_isServer)
        {
            _server.FikaHostWorld.WorldPacket.LootSyncStructs.Add(_data);
            _server.FikaHostWorld.SetCritical();
        }
        else
        {
            _client.FikaClientWorld.WorldPacket.LootSyncStructs.Add(_data);
            _client.FikaClientWorld.SetCritical();
        }

        _lootItem.ItemOwner.RemoveItemEvent -= ItemOwner_RemoveItemEvent;
        Destroy(this);
    }
}
