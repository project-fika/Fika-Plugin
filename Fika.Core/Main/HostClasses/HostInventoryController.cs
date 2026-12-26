using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using EFT.Settings;
using EFT.UI;
using Fika.Core.Main.BaseClasses;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.World;
using Fika.Core.Networking.Pooling;
using System;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.HostClasses;

public sealed class HostInventoryController : BaseInventoryController
{
    public HostInventoryController(IntPtr pointer) : base(pointer)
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
    private readonly HostInventoryOperationHandlerPool _hostInventoryOperationHandlerPool;

    public HostInventoryController(Player player, Profile profile, bool examined, bool strictSync) : base(ClassInjector.DerivedConstructorPointer<HostInventoryController>(), player, profile, examined, strictSync)
    {
        _player = player;
        FikaPlayer = (FikaPlayer)player;
        PlayerSearchController = new ActiveSearchController(profile, this);

        _hostInventoryOperationHandlerPool = new HostInventoryOperationHandlerPool(8, HostInventoryOperationHandler.CreateInstance);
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
            Singleton<FikaClient>.Instance.SendData(ref request, DeliveryMethod.ReliableOrdered);
            return;
        }

        FikaPlayer.UpdateTradersServiceData(traderId).HandleExceptions();
    }

    public override void CallMalfunctionRepaired(Weapon weapon)
    {
        if (Singleton<SettingsManager>.Instance.Game.Settings.MalfunctionVisability)
        {
            MonoBehaviourSingleton<PreloaderUI>.Instance.MalfunctionGlow.ShowGlow(BattleUIMalfunctionGlow.EGlowType.Repaired, true, GetGlowAlphaMultiplier());
        }
    }

    public override void Execute(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        HandleOperation(operation, callback).Forget();
    }

    private async Task HandleOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        // Quest operations are not sent to anyone, there is nothing to wait for. One that the end of the raid sets off (a quest that
        // hands itself in on extract) would find the player gone a frame later
        if (_player.HealthController.IsAlive && operation is not BaseQuestOperation)
        {
            await Task.Yield();
        }
        if (FailIfHandsGone(_player, operation, callback))
        {
            return;
        }
        RunHostOperation(operation, callback);
    }

    /// <summary>
    /// Gets an inventory handler
    /// </summary>
    /// <returns>A pooled handler</returns>
    public HostInventoryOperationHandler GetHandler()
    {
        return _hostInventoryOperationHandlerPool.Get();
    }

    /// <summary>
    /// Returns a handler
    /// </summary>
    /// <param name="handler">The handler to return</param>
    public void ReturnHandler(HostInventoryOperationHandler handler)
    {
        _hostInventoryOperationHandlerPool.ReturnHandler(handler);
    }

    private void RunHostOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        // Do not replicate picking up quest items, throws an error on the other clients            
        if (operation is MoveOperation moveOperation)
        {
            var lootedItem = moveOperation.Item;
            if (lootedItem.QuestItem)
            {
                if (FikaPlayer.QuestController is ClientSharedQuestController sharedQuestController && sharedQuestController.ContainsAcceptedType("FindItem"))
                {
                    if (!sharedQuestController.CheckForTemplateId(lootedItem.TemplateId))
                    {
                        sharedQuestController.AddLootedTemplateId(lootedItem.TemplateId);

                        // We use templateId because each client gets a unique itemId
                        QuestItemPacket packet = new()
                        {
                            Nickname = FikaPlayer.Profile.Info.MainProfileNickname,
                            ItemId = lootedItem.TemplateId,
                        };
                        FikaPlayer.PacketSender.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
                    }
                }
                base.Execute(operation, callback);
                return;
            }
        }

        // Do not replicate stashing quest items
        if (operation is RemoveOperation discardOperation)
        {
            if (discardOperation.Item.QuestItem)
            {
                base.Execute(operation, callback);
                return;
            }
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

        // Do not replicate various client side quest operations
        if (operation is SetDialogProgressOperation or BaseQuestOperation or ReadQuestNoteOperation or ReadQuestLinkOperation or ReadQuestConditionOperation or ReadChapterConditionsOperation)
        {
            base.Execute(operation, callback);
            return;
        }

#if DEBUG
        ConsoleScreen.Log($"InvOperation: {operation.GetType().Name}, Id: {operation.Id}");
#endif
        // Check for GClass increments, TraderServices
        if (operation is PurchaseTraderServiceOperation)
        {
            base.Execute(operation, callback);
            return;
        }

        var handler = _hostInventoryOperationHandlerPool.Get();
        handler.Set(this, operation, callback);
        try
        {
            if (CanExecute(handler.Operation))
            {
                handler.Operation.Execute(handler.HandleResultDelegate);
                var packet = new InventoryPacket(FikaPlayer.NetId, operation);
                FikaPlayer.PacketSender.NetworkManager.SendGenericPacket(in packet, deliveryMethod: DeliveryMethod.ReliableOrdered, true);
                return;
            }
            handler.Operation.Dispose();
            handler.Callback?.Fail($"Can't execute {handler.Operation}", 1);
        }
        finally
        {
            _hostInventoryOperationHandlerPool.ReturnHandler(handler);
        }
    }

    public override bool HasCultistAmulet(out CultistAmulet amulet)
    {
        amulet = null;
        using var enumerator = Inventory.GetItemsInSlots(new[] { EquipmentSlot.Pockets }.ToIl2CppList()).GetEnumerator();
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

    public override SearchContentOperation CreateSearchOperation(SearchableItem item)
    {
        return new SinglePlayerSearchContentOperation(GetAndIncrementNextOperationId(), this, PlayerSearchController, Profile, item);
    }

    public void ClearPool()
    {
        _hostInventoryOperationHandlerPool.Dispose();
    }
}