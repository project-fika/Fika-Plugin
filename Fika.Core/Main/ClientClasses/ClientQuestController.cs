using Diz.LanguageExtensions;
using JsonType;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Backend;
using Fika.Core.Networking.Packets.Communication;
using Diz.Utils;
using System;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.ClientClasses;

public class ClientQuestController : QuestControllerClientLocalGame
{
    public ClientQuestController(IntPtr pointer) : base(pointer)
    {
    }

    protected ClientQuestController(IntPtr pointer, Profile profile, InventoryController inventoryController, IPlayerSearchController searchController, IQuestSession session, FikaPlayer player) : base(pointer)
    {
        ClassInjector.DerivedConstructorBody(this);
        _player = player;
        ClassInjector.InvokeBaseConstructor<QuestControllerClientLocalGame>(this, profile, inventoryController, searchController, session);
    }

    public ClientQuestController(Profile profile, InventoryController inventoryController, IPlayerSearchController searchController, IQuestSession session, FikaPlayer player) : this(ClassInjector.DerivedConstructorPointer<ClientQuestController>(), profile, inventoryController, searchController, session, player)
    {
    }

    protected readonly FikaPlayer _player;
    protected bool _canSendAndReceive;
    private readonly bool _isClient = FikaBackendUtils.IsClient;
    private bool _sendQuestSync = true;
    private bool _sendStatusChanges;

    /// <summary>
    /// Used to prevent errors when subscribing to the event
    /// </summary>
    public virtual void LateInit()
    {
        _sendStatusChanges = true;
        _player.Profile.OnItemZoneDropped += Profile_OnItemZoneDropped;
        _player.OnSpecialPlaceVisited += Player_OnSpecialPlaceVisited;
        _player.InventoryController.AddItemEvent += InventoryController_AddItemEvent;
        _player.InventoryController.RemoveItemEvent += InventoryController_RemoveItemEvent;
        _player.Profile.OnCompletableItemValueChanged += Profile_OnCompletableItemValueChanged;
    }

    public void ToggleSend(bool enabled)
    {
        _sendQuestSync = enabled;
    }

    private void InventoryController_AddItemEvent(AddItemEventArgs eventArgs)
    {
        if (eventArgs.Status == CommandStatus.Succeed && eventArgs.Item.QuestItem)
        {
            SendHeldQuestItems();
        }
    }

    private void InventoryController_RemoveItemEvent(RemoveItemEventArgs eventArgs)
    {
        if (eventArgs.Status == CommandStatus.Succeed && eventArgs.Item.QuestItem)
        {
            SendHeldQuestItems();
        }
    }

    private void SendHeldQuestItems()
    {
        if (!_isClient || !_sendQuestSync)
        {
            return;
        }

        var packet = new QuestSyncPacket
        {
            NetId = _player.NetId,
            Type = QuestSyncPacket.EQuestSyncType.HeldQuestItems,
            HeldItems = GetHeldQuestItems()
        };

        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private List<HeldQuestItem> GetHeldQuestItems()
    {
        List<HeldQuestItem> items = [];
        foreach (var item in _player.Inventory.GetPlayerItems(EPlayerItems.InRaidItems))
        {
            if (item.QuestItem)
            {
                items.Add(new(item.Id, item.TemplateId));
            }
        }

        return items;
    }

    private void Profile_OnCompletableItemValueChanged(MongoID templateId, bool completed)
    {
        if (!_isClient || !_sendQuestSync)
        {
            return;
        }

        var packet = new QuestSyncPacket
        {
            NetId = _player.NetId,
            Type = QuestSyncPacket.EQuestSyncType.CompletableItem,
            ItemId = templateId,
            Completed = completed
        };

        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public override void Dispose()
    {
        base.Dispose();
        _player.Profile.OnItemZoneDropped -= Profile_OnItemZoneDropped;
        _player.OnSpecialPlaceVisited -= Player_OnSpecialPlaceVisited;
        _player.InventoryController.AddItemEvent -= InventoryController_AddItemEvent;
        _player.InventoryController.RemoveItemEvent -= InventoryController_RemoveItemEvent;
        _player.Profile.OnCompletableItemValueChanged -= Profile_OnCompletableItemValueChanged;
    }

    private void Player_OnSpecialPlaceVisited(string zoneId, int experience)
    {
        if (!_isClient || !_sendQuestSync)
        {
            return;
        }

        var packet = new QuestSyncPacket
        {
            NetId = _player.NetId,
            Type = QuestSyncPacket.EQuestSyncType.PlaceVisited,
            ZoneId = zoneId
        };
        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    protected void Profile_OnItemZoneDropped(string itemId, string zoneId)
    {
        if (!_isClient || !_sendQuestSync)
        {
            return;
        }

        var packet = new QuestSyncPacket
        {
            NetId = _player.NetId,
            Type = QuestSyncPacket.EQuestSyncType.ItemDrop,
            ItemId = !string.IsNullOrWhiteSpace(itemId) ? itemId : null,
            ZoneId = zoneId
        };
        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public override void OnConditionValueChanged(Quest conditional, EQuestStatus status, Condition condition, bool notify = true)
    {
        base.OnConditionValueChanged(conditional, status, condition, notify);
        if (_isClient && _sendQuestSync)
        {
            var counter = conditional.ConditionCountersManager.GetCounter(condition.id);
            if (counter == null)
            {
#if DEBUG
                FikaGlobals.LogWarning($"There was no counter for condition [{condition.id}]");
#endif
                return;
            }

            var packet = new QuestSyncPacket
            {
                NetId = _player.NetId,
                Type = QuestSyncPacket.EQuestSyncType.Conditional,
                QuestId = conditional.Id.GetHashCode(),
                ConditionId = condition.id,
                Value = counter.Value
            };
            Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        }
    }

    public override void OnConditionalStatusChangedEvent(Quest conditional, bool notify)
    {
        base.OnConditionalStatusChangedEvent(conditional, notify);
        if (!_isClient || !_sendQuestSync || !_sendStatusChanges)
        {
            return;
        }

        // Started, failed and finished quests never reach the host's copy of this profile otherwise, and a reconnect loads that copy
        var statusData = conditional._statusData;
        var packet = new QuestSyncPacket
        {
            NetId = _player.NetId,
            Type = QuestSyncPacket.EQuestSyncType.QuestStatus,
            QuestData = new QuestStatusData
            {
                Id = conditional.Id.ToString(),
                StartTime = conditional.StartTime,
                Status = conditional.QuestStatus,
                StatusStartTimestamps = conditional.StatusStartTimestamps ?? new Il2CppSystem.Collections.Generic.Dictionary<EQuestStatus, double>(),
                CompletedConditions = statusData?.CompletedConditions ?? new Il2CppSystem.Collections.Generic.HashSet<MongoID>(),
                AvailableAfter = statusData?.AvailableAfter ?? 0
            }
        };

        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public override Il2CppSystem.Threading.Tasks.Task<OperationResult<ConditionalFinishResult<Quest>>> FinishQuest(Quest quest, bool runNetworkTransaction)
    {
        return FinishQuestAsync(quest, runNetworkTransaction).ToIl2Cpp();
    }

    private async Task<OperationResult<ConditionalFinishResult<Quest>>> FinishQuestAsync(Quest quest, bool runNetworkTransaction)
    {
        List<FlatItem[]> items = [];
        var hasRewards = false;
        if (quest.Rewards.TryGetValue(EQuestStatus.Success, out var list))
        {
            hasRewards = true;
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (item.type != ERewardType.Item)
                {
                    continue;
                }
                items.Add(item.items);
            }
        }
        var finishResult = await base.FinishQuest(quest, runNetworkTransaction);
        // A quest can finish while the raid is closing, after the player's sender is gone
        var sender = _player.PacketSender;
        if (finishResult.Succeeded && hasRewards && sender != null && sender.NetworkManager != null)
        {
            InRaidQuestPacket packet = new()
            {
                NetId = _player.NetId,
                Type = InRaidQuestPacket.InraidQuestType.Finish,
                Items = items
            };

            sender.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
        }
        return finishResult;
    }

    public override OperationResult<QuestHandoverResult> HandoverItem(Quest quest, ConditionItem condition, Il2CppSystem.Collections.Generic.IReadOnlyCollection<ItemsCount> items, bool simulate)
    {
        List<MongoID> itemIds = [];
        foreach (var count in items)
        {
            if (!count.Item.QuestItem)
            {
                itemIds.Add(count.Item.Id);
            }
        }

        var hasNonQuestItem = itemIds.Count > 0;
        var handoverResult = base.HandoverItem(quest, condition, items, simulate);
        if (handoverResult.Succeeded && hasNonQuestItem && !simulate)
        {

            InRaidQuestPacket packet = new()
            {
                NetId = _player.NetId,
                Type = InRaidQuestPacket.InraidQuestType.Handover,
                ItemIdsToRemove = itemIds
            };

            _player.PacketSender.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
        }
        return handoverResult;
    }

    internal void ReceiveReconnectQuestSync(List<QuestSyncPacket> packets)
    {
        var shouldReset = _canSendAndReceive;
        _canSendAndReceive = false;
        _sendQuestSync = false;

        for (var i = 0; i < packets.Count; i++)
        {
            var packet = packets[i];
            switch (packet.Type)
            {
                case QuestSyncPacket.EQuestSyncType.Conditional:
                    QuestConditionValueChanged(packet.QuestId, packet.ConditionId, packet.Value);
                    break;
                case QuestSyncPacket.EQuestSyncType.ItemDrop:
                    Profile.ItemDroppedAtPlace(packet.ItemId, packet.ZoneId);
                    break;
                case QuestSyncPacket.EQuestSyncType.PlaceVisited:
                    _player.SpecialPlaceVisited(packet.ZoneId, 0);
                    break;
            }
        }

        _canSendAndReceive = shouldReset;
        _sendQuestSync = true;
    }

    /// <summary>
    ///     Give back the quest items the player carried before reconnecting
    /// </summary>
    /// <param name="items">Every quest item the player carried</param>
    public void RestoreQuestItems(List<HeldQuestItem> items)
    {
        var held = GetHeldQuestItems();
        var gameWorld = (FikaClientGameWorld)_player.GameWorld;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            // The profile from the host already holds the quest items the player brought into the raid
            if (IsHeld(held, item.Id))
            {
                continue;
            }

            // Taking a quest item out of a container never reaches the host, so its container still holds it
            var inWorld = gameWorld.FindItemById(item.Id);
            if (inWorld.Succeeded)
            {
                PickUpQuestItem(inWorld.Value);
                continue;
            }

            LootReconnectQuestItem(item.TemplateId);
        }
    }

    private static bool IsHeld(List<HeldQuestItem> held, MongoID itemId)
    {
        for (var i = 0; i < held.Count; i++)
        {
            if (held[i].Id == itemId)
            {
                return true;
            }
        }

        return false;
    }

    private void LootReconnectQuestItem(MongoID templateId)
    {
        var gameWorld = (FikaClientGameWorld)_player.GameWorld;
        var lootItems = gameWorld._questLootItems;
        for (var i = lootItems.Count - 1; i >= 0; i--)
        {
            var lootItem = lootItems[i];
            if (lootItem.Item.TemplateId == templateId)
            {
                PickUpQuestItem(gameWorld.CreateReconnectQuestItem(lootItem, true, _player));
                lootItems.RemoveAt(i);
                return;
            }
        }

        FikaGlobals.LogError($"Could not find item [{templateId}] during resync");
    }

    private void PickUpQuestItem(Item item)
    {
        var playerInventory = _player.InventoryController;
        var pickupResult = ItemManipulator.QuickFindAppropriatePlace(item, playerInventory,
            playerInventory.Inventory.Equipment.AsIl2CppEnumerable<CompoundItem>(),
            ItemManipulator.EMoveItemOrder.PickUp, true);

        if (pickupResult.Succeeded && playerInventory.CanExecute(pickupResult.Value))
        {
            if (playerInventory is ClientInventoryController clientInventory)
            {
                clientInventory.SkipCollectNotification(item);
            }

            // Teammates already got the shared pick up before the reconnect
            if (this is ClientSharedQuestController sharedQuestController)
            {
                sharedQuestController.AddLootedTemplateId(item.TemplateId);
            }

            playerInventory.RunNetworkTransaction(pickupResult.Value);
        }
        else
        {
            FikaGlobals.LogError($"There was an error when looting the quest item [{item.LocalizedShortName()}] during resync: {pickupResult.Error}");
        }
    }

    public void QuestConditionValueChanged(int questId, MongoID conditionId, double value)
    {
        var conditional = ConditionalBook.GetConditional(questId);
        if (conditional == null)
        {
            FikaGlobals.LogError("Quest with id (" + questId.ToString() + ") is null!");
            return;
        }
        var counter = conditional.ConditionCountersManager.GetCounter(conditionId);
        if (counter != null)
        {
            counter.Value = (int)value;
            return;
        }

        FikaGlobals.LogError($"Could not find counter [{conditionId}]");
    }
}
