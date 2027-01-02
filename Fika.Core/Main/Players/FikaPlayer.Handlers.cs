// © 2026 Lacyway All Rights Reserved

using System;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.NetworkPackets;
using Fika.Core.Main.ClientClasses.HandsControllers;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.FirearmController;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;

namespace Fika.Core.Main.Players;

public partial class FikaPlayer
{
    private abstract class HandsControllerHandler<TController, TResult>(FikaPlayer fikaPlayer)
        where TController : AbstractHandsController, TResult
    {
        protected readonly FikaPlayer _fikaPlayer = fikaPlayer;
        public Process<TController, TResult> Process;
        public Action ConfirmCallback;

        protected abstract EProceedType ProceedType { get; }

        protected virtual MongoID ItemId => default;

        internal virtual void SendPacket()
        {
            var packet = new ProceedPacket(default, ItemId, 0f, 0, ProceedType, false);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }

        internal void HandleCallbackResponse(bool succeed)
        {
            if (succeed)
            {
                SendPacket();
            }
            Process.Confirm(succeed);
        }

        internal void SendCallbackRequest()
        {
            var client = Singleton<FikaClient>.Instance;
            var id = _fikaPlayer.CreateProceedCallback(HandleCallbackResponse);
            var packet = new ProceedRequestPacket
            {
                NetId = _fikaPlayer.NetId,
                CallbackId = id,
                ProceedType = ProceedType,
                ItemId = ItemId
            };
            client.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        }

        internal void HandleResult(IResult result)
        {
            _fikaPlayer.PendingConsumable = null;

            if (!result.Succeed)
            {
                return;
            }

            ConfirmCallback();
            
            if (_fikaPlayer.Downed && !_fikaPlayer.HealthController.IsAlive)
            {
                Process.CreateController();
            }
        }
    }

    private sealed class EmptyHandsControllerHandler(FikaPlayer fikaPlayer, bool scheduled)
        : HandsControllerHandler<EmptyHandsController, IEmptyHandsController>(fikaPlayer)
    {
        private readonly bool _scheduled = scheduled;

        protected override EProceedType ProceedType => EProceedType.EmptyHands;

        internal EmptyHandsController ReturnController()
        {
            return EmptyHandsController.CreateController<EmptyHandsController>(_fikaPlayer);
        }

        internal override void SendPacket()
        {
            var packet = new ProceedPacket(default, default, 0f, 0, EProceedType.EmptyHands, _scheduled);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }

    private sealed class FirearmControllerHandler(FikaPlayer fikaPlayer, Weapon weapon)
        : HandsControllerHandler<FirearmController, IFirearmHandsController>(fikaPlayer)
    {
        public readonly Weapon Weapon = weapon;

        protected override EProceedType ProceedType => EProceedType.Weapon;

        protected override MongoID ItemId => Weapon.Id;

        internal FikaClientFirearmController ReturnController()
        {
            return FikaClientFirearmController.Create(_fikaPlayer, Weapon);
        }

        internal override void SendPacket()
        {
            var packet = new ProceedPacket(default, Weapon.Id, 0f, 0,
                Weapon.IsStationaryWeapon ? EProceedType.Stationary : EProceedType.Weapon, false);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }

    private sealed class UsableItemControllerHandler(FikaPlayer fikaPlayer, Item item)
        : HandsControllerHandler<UsableItemController, IUsableItemController>(fikaPlayer)
    {
        private readonly Item _item = item;

        protected override EProceedType ProceedType => EProceedType.UsableItem;

        protected override MongoID ItemId => _item.Id;

        internal FikaClientUsableItemController ReturnController()
        {
            return FikaClientUsableItemController.Create(_fikaPlayer, _item);
        }
    }

    private sealed class PortableRangeFinderControllerHandler(FikaPlayer fikaPlayer, Item item)
        : HandsControllerHandler<PortableRangeFinderController, IUsableItemController>(fikaPlayer)
    {
        private readonly Item _item = item;

        protected override EProceedType ProceedType => EProceedType.UsableItem;

        protected override MongoID ItemId => _item.Id;

        internal FikaClientPortableRangeFinderController ReturnController()
        {
            return FikaClientPortableRangeFinderController.Create(_fikaPlayer, _item);
        }
    }

    private sealed class QuickUseItemControllerHandler(FikaPlayer fikaPlayer, Item item)
        : HandsControllerHandler<QuickUseItemController, IQuickUseItem>(fikaPlayer)
    {
        private readonly Item _item = item;

        protected override EProceedType ProceedType => EProceedType.QuickUse;

        protected override MongoID ItemId => _item.Id;

        internal QuickUseItemController ReturnController()
        {
            return QuickUseItemController.CreateController<QuickUseItemController>(_fikaPlayer, _item);
        }
    }

    private sealed class MedsControllerHandler(FikaPlayer fikaPlayer, Meds meds, OneAndList<EBodyPart> bodyParts, int animationVariant)
        : HandsControllerHandler<MedsController, IMedsController>(fikaPlayer)
    {
        private readonly Meds _meds = meds;
        private readonly OneAndList<EBodyPart> _bodyParts = bodyParts;
        private readonly int _animationVariant = animationVariant;

        protected override EProceedType ProceedType => EProceedType.MedsClass;

        protected override MongoID ItemId => _meds.Id;

        internal MedsController ReturnController()
        {
            return MedsController.CreateController<MedsController>(_fikaPlayer, _meds, _bodyParts, 1f, _animationVariant);
        }

        internal override void SendPacket()
        {
            var packet = new ProceedPacket(_bodyParts, _meds.Id, 1f, _animationVariant,
                EProceedType.MedsClass, false);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }

    private sealed class FoodControllerHandler(FikaPlayer fikaPlayer, FoodDrink foodDrink, float amount, OneAndList<EBodyPart> bodyParts, int animationVariant)
        : HandsControllerHandler<MedsController, IMedsController>(fikaPlayer)
    {
        private readonly FoodDrink _foodDrink = foodDrink;
        private readonly float _amount = amount;
        private readonly OneAndList<EBodyPart> _bodyParts = bodyParts;
        private readonly int _animationVariant = animationVariant;

        protected override EProceedType ProceedType => EProceedType.FoodClass;

        protected override MongoID ItemId => _foodDrink.Id;

        internal MedsController ReturnController()
        {
            return MedsController.CreateController<MedsController>(_fikaPlayer, _foodDrink, _bodyParts, _amount, _animationVariant);
        }

        internal override void SendPacket()
        {
            var packet = new ProceedPacket(_bodyParts, _foodDrink.Id, _amount, _animationVariant,
                EProceedType.MedsClass, false);
            _fikaPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _fikaPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }

    private sealed class KnifeControllerHandler(FikaPlayer fikaPlayer, KnifeComponent knife)
        : HandsControllerHandler<KnifeController, IKnifeController>(fikaPlayer)
    {
        public readonly KnifeComponent Knife = knife;

        protected override EProceedType ProceedType => EProceedType.Knife;

        protected override MongoID ItemId => Knife.Item.Id;

        internal FikaClientKnifeController ReturnController()
        {
            return FikaClientKnifeController.Create(_fikaPlayer, Knife);
        }
    }

    private sealed class RecorderControllerHandler(FikaPlayer fikaPlayer, RecorderItem recorder)
        : HandsControllerHandler<RecorderHandsController, IRecorderController>(fikaPlayer)
    {
        public readonly RecorderItem Recorder = recorder;
        public RecorderHandler Handler;

        protected override EProceedType ProceedType => EProceedType.Recorder;

        protected override MongoID ItemId => Recorder.Id;

        internal RecorderHandsController ReturnController()
        {
            Handler = _fikaPlayer.RecorderController.CreateRecorderHandler(Recorder);
            return RecorderHandsController.CreateController<RecorderHandsController>(_fikaPlayer, Recorder, Handler);
        }

        internal override void SendPacket()
        {
            base.SendPacket();
            RecorderActionPacket.Send(_fikaPlayer, Recorder.Id, Handler);
        }
    }

    private sealed class QuickKnifeControllerHandler(FikaPlayer fikaPlayer, KnifeComponent knife)
        : HandsControllerHandler<QuickKnifeKickController, IQuickKnifeKickController>(fikaPlayer)
    {
        public readonly KnifeComponent Knife = knife;

        protected override EProceedType ProceedType => EProceedType.QuickKnifeKick;

        protected override MongoID ItemId => Knife.Item.Id;

        internal FikaClientQuickKnifeController ReturnController()
        {
            return FikaClientQuickKnifeController.Create(_fikaPlayer, Knife);
        }
    }

    private sealed class GrenadeControllerHandler(FikaPlayer fikaPlayer, ThrowWeap throwWeap)
        : HandsControllerHandler<GrenadeHandsController, IGrenadeController>(fikaPlayer)
    {
        private readonly ThrowWeap _throwWeap = throwWeap;

        protected override EProceedType ProceedType => EProceedType.GrenadeClass;

        protected override MongoID ItemId => _throwWeap.Id;

        internal FikaClientGrenadeController ReturnController()
        {
            return FikaClientGrenadeController.Create(_fikaPlayer, _throwWeap);
        }
    }

    private sealed class QuickGrenadeControllerHandler(FikaPlayer fikaPlayer, ThrowWeap throwWeap)
        : HandsControllerHandler<QuickGrenadeThrowHandsController, IQuickGrenadeThrowController>(fikaPlayer)
    {
        private readonly ThrowWeap _throwWeap = throwWeap;

        protected override EProceedType ProceedType => EProceedType.QuickGrenadeThrow;

        protected override MongoID ItemId => _throwWeap.Id;

        internal FikaClientQuickGrenadeController ReturnController()
        {
            return FikaClientQuickGrenadeController.Create(_fikaPlayer, _throwWeap);
        }
    }
}
