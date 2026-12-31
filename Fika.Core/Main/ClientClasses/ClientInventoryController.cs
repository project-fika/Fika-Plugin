using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using EFT.Settings;
using EFT.UI;
using Fika.Core.Main.BaseClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.World;
using Fika.Core.Networking.Pooling;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.ClientClasses;

public sealed class ClientInventoryController : BaseInventoryController
{
    public ClientInventoryController(IntPtr pointer) : base(pointer)
    {
    }

    public FikaPlayer FikaPlayer { get; }

    public override bool HasDiscardLimits
    {
        get
        {
            return false;
        }
    }
    private readonly Player _player;
    private readonly ClientInventoryOperationHandlerPool _clientInventoryOperationHandlerPool;
    private readonly HashSet<string> _restoredCompletables = [];

    public ClientInventoryController(Player player, Profile profile, bool examined, bool strictSync) : base(ClassInjector.DerivedConstructorPointer<ClientInventoryController>(), player, profile, examined, strictSync)
    {
        _player = player;
        FikaPlayer = (FikaPlayer)player;
        IdSource = MongoID.Generate(true);
        PlayerSearchController = new ActiveSearchController(profile, this);
        _clientInventoryOperationHandlerPool = new ClientInventoryOperationHandlerPool(8, ClientInventoryOperationHandler.CreateInstance);
    }

    public override IPlayerSearchController PlayerSearchController { get; }

    public override void GetTraderServicesDataFromServer(string traderId)
    {
        if (FikaBackendUtils.IsClient)
        {
            RequestPacket request = new()
            {
                Type = ERequestSubPacketType.TraderServices,
                RequestSubPacket = new RequestSubPackets.TraderServicesRequest()
                {
                    NetId = FikaPlayer.NetId,
                    TraderId = traderId
                }
            };

            FikaGlobals.NetworkManager.SendData(ref request, DeliveryMethod.ReliableOrdered);
            return;
        }

        FikaPlayer.UpdateTradersServiceData(traderId).HandleExceptions();
    }

    /// <summary>
    ///     Skip the collect notification for a note or tape given back after a reconnect
    /// </summary>
    /// <param name="item">Item being given back</param>
    public void SkipCollectNotification(Item item)
    {
        if (item is CompletableItem)
        {
            _restoredCompletables.Add(item.Id);
        }
    }

    public override void CollectCompletableItem(CompletableItem completable)
    {
        // The handbook kept it through the reconnect, so collecting it again only repeats the notification
        if (_restoredCompletables.Remove(completable.Id))
        {
            return;
        }

        base.CollectCompletableItem(completable);
    }

    public override void CallMalfunctionRepaired(Weapon weapon)
    {
        if (Singleton<SettingsManager>.Instance.Game.Settings.MalfunctionVisability)
        {
            MonoBehaviourSingleton<PreloaderUI>.Instance.MalfunctionGlow.ShowGlow(BattleUIMalfunctionGlow.EGlowType.Repaired, true, GetGlowAlphaMultiplier());
        }
    }

    public override void ExecuteStationaryOperation(StationaryWeapon stationaryWeapon, Callback callback = null)
    {
        FikaPlayer.OperationStationaryCallbackId = NextOperationId;
        base.ExecuteStationaryOperation(stationaryWeapon, callback);
    }

    public override void Execute(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        HandleOperation(operation, callback).Forget();
    }

    private async Task HandleOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        if (_player.HealthController.IsAlive)
        {
            await Task.Yield();
        }
        RunClientOperation(operation, callback);
    }

    /// <summary>
    /// Gets an inventory handler
    /// </summary>
    /// <returns>A pooled handler</returns>
    public ClientInventoryOperationHandler GetHandler()
    {
        return _clientInventoryOperationHandlerPool.Get();
    }

    /// <summary>
    /// Returns a handler
    /// </summary>
    /// <param name="handler">The handler to return</param>
    public void ReturnHandler(ClientInventoryOperationHandler handler)
    {
        _clientInventoryOperationHandlerPool.ReturnHandler(handler);
    }

    private void RunClientOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        if (!CanExecute(operation))
        {
            operation.Dispose();
            callback?.Fail("LOCAL: hands controller can't perform this operation");
            return;
        }

        // Do not replicate picking up quest items, throws an error on the other clients            
        if (operation is MoveOperation moveOperation)
        {
            var lootedItem = moveOperation.Item;
            if (lootedItem.QuestItem)
            {
                if (FikaPlayer.QuestController is ClientSharedQuestController sharedQuestController
                    && sharedQuestController.ContainsAcceptedType("FindItem")
                    && !sharedQuestController.CheckForTemplateId(lootedItem.TemplateId))
                {
                    sharedQuestController.AddLootedTemplateId(lootedItem.TemplateId);

                    // We use templateId because each client gets a unique itemId
                    QuestItemPacket questPacket = new()
                    {
                        Nickname = FikaPlayer.Profile.Info.MainProfileNickname,
                        ItemId = lootedItem.TemplateId
                    };
                    FikaPlayer.PacketSender.NetworkManager.SendData(ref questPacket, DeliveryMethod.ReliableOrdered, true);
                }
                base.Execute(operation, callback);
                return;
            }
        }

        // Do not replicate stashing quest items
        if (operation is RemoveOperation discardOperation && discardOperation.Item.QuestItem)
        {
            base.Execute(operation, callback);
            return;
        }

        // Do not replicate client side quest items
        if (operation is ExamineOperation examineOperation && examineOperation._item.QuestItem)
        {
            base.Execute(operation, callback);
            return;
        }

        // Do not replicate search operations or studying tapes
        if (operation is SinglePlayerSearchContentOperation or StudyItemPlayerOperation)
        {
            base.Execute(operation, callback);
            return;
        }

        // SetDialogProgressOperation executes nested PurchaseTraderServiceOperation directly, bypassing Execute
        if (operation is SetDialogProgressOperation dialogOperation)
        {
            HandleSetDialogProgress(dialogOperation, callback);
            return;
        }

        // Do not replicate various client side quest operations
        if (operation is BaseQuestOperation or ReadQuestNoteOperation or ReadQuestLinkOperation or ReadQuestConditionOperation or ReadChapterConditionsOperation)
        {
            base.Execute(operation, callback);
            return;
        }

        var handler = _clientInventoryOperationHandlerPool.Get();
        handler.Set(this, operation, callback);
        var operationNum = AddOperationCallback(operation, handler.ServerStatusDelegate);
        var packet = new InventoryPacket(FikaPlayer.NetId, operation);
        // The host relays the operation once it has accepted it.
        // Broadcasting here as well runs it twice on the other clients
        FikaPlayer.PacketSender.NetworkManager.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered);
#if DEBUG
        ConsoleScreen.Log($"InvOperation: {operation.GetType().Name}, Id: {operation.Id}");
#endif
    }

    private void HandleSetDialogProgress(SetDialogProgressOperation dialogOperation, Callback callback)
    {
        var nestedResult = dialogOperation.DialogLineActionResult?.TryCast<PurchaseTraderServiceOperationResult>();
        if (nestedResult == null)
        {
            base.Execute(dialogOperation, callback);
            return;
        }

        var purchaseOp = ConvertOperationResultToOperation(nestedResult);
        if (purchaseOp == null)
        {
            base.Execute(dialogOperation, callback);
            return;
        }

        // Send the purchase to the host first; clear DialogLineActionResult before advancing the dialog
        // so the nested purchase is not executed a second time or raised twice locally.
        var handler = _clientInventoryOperationHandlerPool.Get();
        handler.Set(this, purchaseOp, new Action<IResult>(result =>
        {
            if (result.Succeed)
            {
                dialogOperation._DialogLineActionResult_k__BackingField = null;
                if (dialogOperation._simulatedResult != null)
                {
                    dialogOperation._simulatedResult.ActionResult = null;
                }
                base.Execute(dialogOperation, callback);
                return;
            }

            dialogOperation.Dispose();
            callback?.Invoke(result);
        }));
        AddOperationCallback(purchaseOp, handler.ServerStatusDelegate);
        var packet = new InventoryPacket(FikaPlayer.NetId, purchaseOp);
        FikaPlayer.PacketSender.NetworkManager.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered);
#if DEBUG
        ConsoleScreen.Log($"InvOperation (nested): {purchaseOp.GetType().Name}, Id: {purchaseOp.Id}");
#endif
    }

    public override bool HasCultistAmulet(out CultistAmulet amulet)
    {
        amulet = null;
        using var enumerator = Inventory.GetItemsInSlots(new[] { EquipmentSlot.Pockets }.ToIl2CppList())
            .GetEnumerator();

        while (enumerator.MoveNext())
        {
            if (enumerator.Current is CultistAmulet cultistAmuletClass)
            {
                amulet = cultistAmuletClass;
                return true;
            }
        }
        return false;
    }

    public ushort AddOperationCallback(EFT.InventoryLogic.Operations.AbstractOperation operation, Action<ServerOperationStatus> callback)
    {
        var id = operation.Id;
        FikaPlayer.OperationCallbacks.Add(id, callback);
        return id;
    }

    public override SearchContentOperation CreateSearchOperation(SearchableItem item)
    {
        return new SinglePlayerSearchContentOperation(GetAndIncrementNextOperationId(), this, PlayerSearchController, Profile, item);
    }

    public readonly struct ServerOperationStatus(EOperationStatus status, string error)
    {
        public readonly EOperationStatus Status = status;
        public readonly string Error = error;
    }

    public void ClearPool()
    {
        _clientInventoryOperationHandlerPool.Dispose();
    }
}