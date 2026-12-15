using System.Net.Sockets;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using static EFT.Player;

namespace Fika.Core.Main.ClientClasses.HandsControllers;

public class FikaClientUsableItemController : UsableItemController
{
    protected FikaPlayer _fikaPlayer;

    public static FikaClientUsableItemController Create(FikaPlayer player, Item item)
    {
        var controller = CreateController<FikaClientUsableItemController>(player, item);
        controller._fikaPlayer = player;
        return controller;
    }

    private void OnDestroy()
    {
        // this is a workaround for a base game bug where if an operation gets rejected in an online game,
        // the gameObject is forcefully removed and delegates remain forever which causes NREs
        UnsubEvents();
    }

    /// <summary>
    /// Unsubscribes from all events
    /// </summary>
    private void UnsubEvents()
    {
#if DEBUG
        FikaGlobals.LogInfo("Clearing delegates");
#endif
        _player.MovementContext.OnStateChanged -= StateChangedHandler;
        _player.Physical.OnSprintStateChangedEvent -= SprintStateChangedEvent;
    }

    public override void CompassStateHandler(bool isActive)
    {
        base.CompassStateHandler(isActive);
        var packet = new UsableItemPacket(true, isActive, false, false, false);
        _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
    }

    public override bool ExamineWeapon()
    {
        var flag = base.ExamineWeapon();
        if (flag)
        {
            var packet = new UsableItemPacket(false, false, true, false, false);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
        return flag;
    }

    public override void SetAim(bool value)
    {
        var isAiming = IsAiming;
        base.SetAim(value);
        if (IsAiming != isAiming)
        {
            var packet = new UsableItemPacket(false, false, false, true, isAiming);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }
}
