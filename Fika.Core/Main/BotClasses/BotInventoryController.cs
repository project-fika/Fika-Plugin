// © 2026 Lacyway All Rights Reserved

using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using Fika.Core.Main.BaseClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Pooling;
using JetBrains.Annotations;
using Diz.LanguageExtensions;
using static EFT.Player;
using System;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.BotClasses;

public sealed class BotInventoryController : BaseInventoryController
{
    public BotInventoryController(IntPtr pointer) : base(pointer)
    {
    }

    public override bool HasDiscardLimits
    {
        get
        {
            return false;
        }
    }
    /// <summary>
    /// The game's own code is going on with what its operations did: they run at once, as they do in the game, not a frame later. <br/>
    /// Set by <see cref="Patches.AI.BotReload_AddAmmoToMagazines_Patch"/>
    /// </summary>
    internal static bool RunAtOnce;

    private readonly FikaBot _fikaBot;
    private readonly BotInventoryOperationHandlerPool _botInventoryOperationHandlerPool;

    public BotInventoryController(Player player, Profile profile, bool examined, MongoID currentId, ushort nextOperationId) : base(ClassInjector.DerivedConstructorPointer<BotInventoryController>(), player, profile, examined, false)
    {
        _fikaBot = (FikaBot)player;
        IdSource = currentId;
        _nextOperationId = nextOperationId;
        PlayerSearchController = new BotSearchController(profile);
        _botInventoryOperationHandlerPool = BotInventoryOperationHandlerPool.Instance;
    }

    public override IPlayerSearchController PlayerSearchController { get; }

    public override void CallMalfunctionRepaired(Weapon weapon)
    {
        // Do nothing
    }

    /// <summary>
    /// Gets an inventory handler
    /// </summary>
    /// <returns>A pooled handler</returns>
    public BotInventoryOperationHandler GetHandler()
    {
        return _botInventoryOperationHandlerPool.Get();
    }

    /// <summary>
    /// Returns a handler
    /// </summary>
    /// <param name="handler">The handler to return</param>
    public void ReturnHandler(BotInventoryOperationHandler handler)
    {
        _botInventoryOperationHandlerPool.ReturnHandler(handler);
    }

    public override void Execute(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        HandleOperation(operation, callback).Forget();
    }

    /// <summary>
    /// Override to not replicate the tripwire
    /// </summary>
    public override void PlantTripwire(ThrowWeap grenade, PlantingKit plantingKit, Vector3 fromPosition, Vector3 toPosition, Callback callback = null)
    {
        var gstruct = ItemManipulator.SimulatePlantTripwire(this, grenade, plantingKit);
        if (!gstruct.Failed)
        {
            RunBotOperation(new PlantTripwireOperation(GetAndIncrementNextOperationId(), this, gstruct.Value, fromPosition, toPosition, _fikaBot), callback, false);
            return;
        }
        callback?.Invoke(gstruct.ToResult());
    }

    private async Task HandleOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback)
    {
        if (!RunAtOnce && _fikaBot.HealthController.IsAlive)
        {
            await Task.Yield();
        }
        if (FailIfHandsGone(_fikaBot, operation, callback))
        {
            return;
        }
        RunBotOperation(operation, callback, true);
    }

    private void RunBotOperation(EFT.InventoryLogic.Operations.AbstractOperation operation, Callback callback, bool replicate)
    {
        // The handler goes back when the operation has finished, which can be long after Execute returned
        var handler = _botInventoryOperationHandlerPool.Get();
        handler.Set(this, operation, callback);
        if (CanExecute(operation))
        {
            if (replicate)
            {
#if DEBUG
                FikaGlobals.LogInfo($"Sending bot operation {operation.GetType()} from {_fikaBot.Profile.Nickname}");
#endif
                var packet = new InventoryPacket(_fikaBot.NetId, operation);
                _fikaBot.PacketSender.NetworkManager.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true);
            }

            handler.Operation.Execute(new System.Action<Comfort.Common.IResult>(handler.HandleResult));
            return;
        }

        handler.Operation.Dispose();
        handler.Callback?.Fail($"Can't execute {handler.Operation}", 1);
        ReturnHandler(handler);
    }

    public override SearchContentOperation CreateSearchOperation(SearchableItem item)
    {
        return new SinglePlayerSearchContentOperation(GetAndIncrementNextOperationId(), this, PlayerSearchController, Profile, item);
    }
}
