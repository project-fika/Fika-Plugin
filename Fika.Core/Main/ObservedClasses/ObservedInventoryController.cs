// © 2026 Lacyway All Rights Reserved

using Diz.LanguageExtensions;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using Fika.Core.Main.ObservedClasses.HandsControllers;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using System;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.ObservedClasses;

public sealed class ObservedInventoryController : Player.PlayerInventoryController, IOperationHandler
{
    public ObservedInventoryController(IntPtr pointer) : base(pointer)
    {
    }

    private readonly FikaPlayer _fikaPlayer;

    public override bool HasDiscardLimits
    {
        get
        {
            return false;
        }
    }

    public override IPlayerSearchController PlayerSearchController { get; }

    public ObservedInventoryController(Player player, Profile profile, bool examined, MongoID firstId, ushort firstOperationId, bool aiControl) : base(ClassInjector.DerivedConstructorPointer<ObservedInventoryController>())
    {
        ClassInjector.DerivedConstructorBody(this);
        PlayerSearchController = new ObservedPlayerSearchController();
        _fikaPlayer = (FikaPlayer)player;
        ClassInjector.InvokeBaseConstructor<Player.PlayerInventoryController>(this, player, profile, examined);
        IdSource = firstId;
        _nextOperationId = firstOperationId;
    }

    public override void AddDiscardLimits(Item rootItem, Il2CppSystem.Collections.Generic.IEnumerable<ItemsCount> destroyedItems)
    {
        // Do nothing
    }

    public override Il2CppSystem.Collections.Generic.IEnumerable<ItemsCount> GetItemsOverDiscardLimit(Item item)
    {
        return new Il2CppSystem.Collections.Generic.List<ItemsCount>();
    }

    public override bool HasDiscardLimit(Item item, out int limit)
    {
        limit = 0;
        return false;
    }

    public override Option<bool> TryThrowItem(Item item, Callback callback = null, bool silent = false)
    {
        ThrowItem(item, false, callback);
        return true;
    }

    internal static void ClearActiveEvents(ItemController controller)
    {
        var events = controller.ActiveEvents;
        if (events.Count == 0)
        {
            return;
        }

        List<string> cleared = new(events.Count);
        for (var i = events.Count - 1; i >= 0; i--)
        {
            cleared.Add(DescribeEvent(events[i]));
            controller.RemoveActiveEvent(events[i]);
        }

        FikaGlobals.LogInfo($"Cleared {cleared.Count} unfinished inventory processes after a reconnect: {string.Join(", ", cleared)}");
    }

    private static string DescribeEvent(ItemEventArgs args)
    {
        return $"{args.GetIl2CppType().Name} {args.Status} for {args.Item?.TemplateId} {args.Item?.Id}";
    }

    public override Option CheckItemAction(Item item, ItemAddress location)
    {
        if (item.CurrentAddress == null)
        {
            return new Option();
        }
        if (!item.CheckForLockable(out var lockableComponent))
        {
            return new ItemManipulator.ContainerLockedError(lockableComponent);
        }
        if (location != null && !location.Container.ParentItem.CheckForLockable(out lockableComponent))
        {
            return new ItemManipulator.ContainerLockedError(lockableComponent);
        }
        var flag = false;
        if (item is CompoundItem compoundItem)
        {
            foreach (var item2 in compoundItem.GetAllItems())
            {
                foreach (var geventArgs in ActiveEvents)
                {
                    if (geventArgs.IsOutdated())
                    {
                        continue;
                    }
                    // this block is redundant during this check and isn't really meant to be used as it triggers a deny if player drags currently equipped item out of a slot
                    /*if (item2 == geventArgs.Item)
                    {
                        FikaGlobals.LogError($"{item2.LocalizedShortName()} was same as queued process: {geventArgs.Item.LocalizedShortName()}");
                        flag = true;
                    }*/
                    if (geventArgs.Location != null && geventArgs.Location.Container.ParentItem == item2)
                    {
#if DEBUG
                        FikaGlobals.LogError($"{item2.LocalizedShortName()} was parentItem of: {geventArgs.Item.LocalizedShortName()}");
#endif
                        flag = true;
                    }
                    if (location != null && geventArgs.Location != null && CheckLocation(item2, location, geventArgs.Item, geventArgs.Location))
                    {
#if DEBUG
                        FikaGlobals.LogError($"{item2.LocalizedShortName()} failed to process on CheckLocation");
#endif
                        flag = true;
                    }
                    if (flag)
                    {
#if DEBUG
                        FikaGlobals.LogError($"Flag hit, gevent was {geventArgs.GetType().Name}");
#endif
                        return new PlayerIsBusyError(item, ParentItem.GetRootItem());
                    }
                }
            }
        }
        foreach (var geventArgs2 in ActiveEvents)
        {
            if (geventArgs2.IsOutdated())
            {
                continue;
            }
            if (geventArgs2 is LoadMagazineEventArgs geventArgs3 && (geventArgs3.TargetItem == item || geventArgs3.Item == item))
            {
#if DEBUG
                FikaGlobals.LogError($"{item.LocalizedShortName()} was in a GEventArgs7");
#endif
                flag = true;
            }
            if (geventArgs2 is UnloadMagazineEventArgs geventArgs4 && (geventArgs4.FromItem == item || geventArgs4.Item == item || geventArgs4.TargetItem == item))
            {
#if DEBUG
                FikaGlobals.LogError($"{item.LocalizedShortName()} was in a GEventArgs8");
#endif
                flag = true;
            }
            if (geventArgs2 is AddItemEventArgs geventArgs5 && item == geventArgs5.To.Container.ParentItem)
            {
#if DEBUG
                FikaGlobals.LogError($"{item.LocalizedShortName()} was in a GEventArgs2");
#endif
                flag = true;
            }
            if (geventArgs2 is RemoveItemEventArgs geventArgs6)
            {
                if (item.Parent.Container.ParentItem == geventArgs6.Item)
                {
#if DEBUG
                    FikaGlobals.LogError($"{item.LocalizedShortName()} was in a GEventArgs3 and ParentItem was event Item");
#endif
                    flag = true;
                }
                if (Equals(geventArgs6.From, location))
                {
#if DEBUG
                    FikaGlobals.LogError($"{item.LocalizedShortName()} was in a GEventArgs6 and From was same as Location");
#endif
                    flag = true;
                }
            }
            if (geventArgs2 is InOutHandsProcessEventArgs inOutHandsProcess)
            {
                if (item.GetAllParentItemsAndSelf(false).Any(i => i == inOutHandsProcess.Item))
                {
#if DEBUG
                    FikaGlobals.LogError($"{item.LocalizedShortName()} failed to pass GetAllParentItemsAndSelf");
#endif
                    flag = true;
                }
                if (location?.Container.ParentItem.GetAllParentItemsAndSelf(false).Any(i => i == inOutHandsProcess.Item) == true)
                {
#if DEBUG
                    FikaGlobals.LogError($"{item.LocalizedShortName()} location failed to pass GetAllParentItemsAndSelf");
#endif
                    flag = true;
                }
            }
            if (item == geventArgs2.Item)
            {
#if DEBUG
                FikaGlobals.LogError($"{item.LocalizedShortName()} item was same as GEventArgs2.Item");
#endif
                flag = true;
            }
            if (location != null && geventArgs2.Location != null && CheckLocation(item, location, geventArgs2.Item, geventArgs2.Location))
            {
#if DEBUG
                FikaGlobals.LogError($"{item.LocalizedShortName()} failed to process CheckLocation v2");
#endif
                flag = true;
            }
            if (flag)
            {
#if DEBUG
                FikaGlobals.LogError($"Blocked by {DescribeEvent(geventArgs2)}");
#endif
                return new PlayerIsBusyError(item, ParentItem.GetRootItem());
            }
        }
        if (!CheckRestrictions(item, location))
        {
            return new Option();
        }
        return new ItemRestrictionsError(item, location);
    }

    public override bool CheckOverLimit(Il2CppSystem.Collections.Generic.IEnumerable<Item> items, ItemAddress to, bool useItemCountInEquipment, out ItemManipulator.CountLimitError error)
    {
        error = null;
        return true;
    }

    public override bool IsLimitedAtAddress(Item item, ItemAddress address, out int limit)
    {
        return IsLimitedAtAddress(item.TemplateId, address, out limit);
    }

    public override bool IsLimitedAtAddress(string templateId, ItemAddress address, out int limit)
    {
        limit = -1;
        return false;
    }

    public override void StrictCheckMagazine(Magazine magazine, bool status, int skill = 0, bool notify = false, bool useOperation = true)
    {
        // Do nothing
    }

    public override void OnAmmoLoadedCall(int count)
    {
        // Do nothing
    }

    public override void OnAmmoUnloadedCall(int count)
    {
        // Do nothing
    }

    public override void OnMagazineCheckCall()
    {
        // Do nothing
    }

    public override bool IsInventoryBlocked()
    {
        return false;
    }

    public override bool CanExecute(EFT.InventoryLogic.Operations.AbstractOperation operation)
    {
        return true;
    }

    public override SearchContentOperation CreateSearchOperation(SearchableItem item)
    {
        return null;
    }

    public override void OutProcess(ItemController executor, Item item, ItemAddress from, ItemAddress to, IInventoryOperation operation, Callback callback)
    {
        // Whoever owns this player has already asked their own hands. The hands here only show it and can be behind, and the game's answer to
        // that is "hands controller can't perform this operation": the backpack stayed on the player on the host and was gone for its
        // owner. So the hands finish what they are doing, and an operation never fails because of them
        var hands = _fikaPlayer.HandsController;
        if (hands != null && _fikaPlayer.HealthController.IsAlive && !hands.CanExecute(operation))
        {
            if (hands is ObservedFirearmController firearmController)
            {
                firearmController.FastForwardCurrentState();
            }

            if (!hands.CanExecute(operation) && executor.CheckTransferOwners(item, to, out _))
            {
                callback.Succeed();
                return;
            }
        }

        base.OutProcess(executor, item, from, to, operation, callback);
    }

    public override void InProcess(ItemController executor, Item item, ItemAddress to, bool succeed, IInventoryOperation operation, Callback callback)
    {
        if (!succeed)
        {
            callback.Succeed();
            return;
        }
        if (!executor.CheckTransferOwners(item, to, out var error))
        {
            callback.Fail(error.ToString());
            return;
        }
        HandleInProcess(item, to, operation, callback);
        _fikaPlayer.StatisticsManager.OnGrabLoot(item);
    }

    private void HandleInProcess(Item item, ItemAddress to, IInventoryOperation operation, Callback callback)
    {
        var player = _fikaPlayer;
        if (!player.HealthController.IsAlive)
        {
            callback.Succeed();
            return;
        }

        // The weapon in hands itself is moved (a looting bot swaps its slots, and here it still holds the old one until the proceed
        // packet). The hands have nothing to play for that: the game logs "not implemented" and succeeds
        if (operation is not FoldOperation && player.HandsController is ObservedFirearmController firearmController
            && firearmController.Item is { } heldItem && heldItem.Pointer == item.Pointer)
        {
            callback.Succeed();
            return;
        }

        if ((item.Parent != to || operation is FoldOperation) && player.HandsController.CanExecute(operation))
        {
            player._setInHandsCallback = callback;
            RaiseInOutProcessEvents(new InOutHandsProcessEventArgs(player.HandsController.Item, CommandStatus.Begin, this));
            player.HandsController.Execute(operation, new Action<IResult>(result =>
            {
                if (player._setInHandsCallback == callback)
                {
                    player._setInHandsCallback = null;
                }
                player.InventoryController.RaiseInOutProcessEvents(new InOutHandsProcessEventArgs(player.HandsController.Item, CommandStatus.Succeed, player.InventoryController));
                callback.Invoke(result);
            }));
            return;
        }

        if (operation is FoldOperation && !player.HandsController.CanExecute(operation))
        {
            callback.Fail("Can't perform operation");
            return;
        }

        callback.Succeed();
    }

    public override void GetTraderServicesDataFromServer(string traderId)
    {
        // Do nothing
    }

    public void SetNewID(MongoID newId)
    {
        IdSource = newId;
    }

    OperationCreationResult IOperationHandler.CreateOperationFromDescriptor(InventoryOperationDescriptor descriptor)
    {
        UpdateOperationId(descriptor);
        SyncIdSource(descriptor);
        if (descriptor is PurchaseTraderServiceOperationDescriptor purchaseDescriptor)
        {
            SetServiceAvailable(purchaseDescriptor.ServiceType);
        }
        else if (descriptor is TransferExfiltrationPaymentOperationDescriptor paymentDescriptor)
        {
            SetExfiltrationPayment(paymentDescriptor);
        }

        var result = descriptor.ToInventoryOperation(_fikaPlayer);
        if (result.Failed && _fikaPlayer.HandsController is ObservedFirearmController firearmController)
        {
            // The owner has finished the reload that moved this item, the hands here may still be in it. Nothing was changed yet
            firearmController.FinishOperation();
            result = descriptor.ToInventoryOperation(_fikaPlayer);
        }
        return result;
    }

    private void SyncIdSource(InventoryOperationDescriptor descriptor)
    {
        if (descriptor is MagOperationDescriptor magDescriptor)
        {
            descriptor = magDescriptor.InternalOperationDescriptor;
        }

        if (descriptor is not SplitOperationDescriptor splitDescriptor)
        {
            return;
        }

        // Only move forward. An older id can already belong to another item here
        MongoID cloneId = splitDescriptor.CloneId;
        if (cloneId > IdSource)
        {
            IdSource = cloneId;
        }
    }

    private void SetExfiltrationPayment(TransferExfiltrationPaymentOperationDescriptor descriptor)
    {
        if (_fikaPlayer is not ObservedPlayer observedPlayer)
        {
            return;
        }

        var amount = 0;
        for (var i = 0; i < descriptor.Items.Length; i++)
        {
            amount += descriptor.Items[i].NumberToDestroy;
        }

        observedPlayer.ExfiltrationPayment = amount;
    }

    private void SetServiceAvailable(ETraderServiceType serviceType)
    {
        if (!Singleton<GlobalConfiguration>.Instance.ServicesData.TryGetValue(serviceType, out var serviceData))
        {
            return;
        }

        if (Profile.TradersInfo.TryGetValue(serviceData.TraderId, out var traderInfo))
        {
            traderInfo.SetServiceAvailability(serviceType, true, traderInfo.IsServiceAlreadyPurchased(serviceType));
        }
    }
}
