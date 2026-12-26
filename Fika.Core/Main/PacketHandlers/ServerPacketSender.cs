// © 2026 Lacyway All Rights Reserved

using System;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.UI;
using Fika.Core.Bundles;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.ClientClasses.HandsControllers;
using Fika.Core.Main.Factories;
using Fika.Core.Main.FreeCamera;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.Player;
using Fika.Core.UI.Custom;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.PacketHandlers;

public sealed class ServerPacketSender : MonoBehaviour, IPacketSender
{
    public ServerPacketSender(IntPtr pointer) : base(pointer)
    {
    }

    public bool Enabled { get; set; }
    public bool SendState { get; set; }
    public IFikaNetworkManager NetworkManager { get; set; }

    private FikaPlayer _player;
    private int _animHash;
    private bool IsMoving
    {
        get
        {
            return _player.MovementContext.PlayerAnimator.Animator.GetBool(_animHash);
        }
    }

    private bool CanPing
    {
        get
        {
            return FikaPlugin.Instance.Settings.UsePingSystem.Value && _player.IsYourPlayer && Input.GetKey(FikaPlugin.Instance.Settings.PingButton.Value.MainKey)
                && FikaGlobals.AreModifiersPressed(FikaPlugin.Instance.Settings.PingButton.Value) && !MonoBehaviourSingleton<PreloaderUI>.Instance.Console.IsConsoleVisible
                && _lastPingTime < DateTime.Now.AddSeconds(-3) && !FikaChatUIScript.IsActive && FikaGlobals.FikaGame != null &&
                FikaGlobals.FikaGame.GameController.GameInstance.Status is GameStatus.Started && !_player.IsInventoryOpened;
        }
    }

    private DateTime _lastPingTime;
    private float _updateRate;
    private float _updateCount;
    private float _updatesPerTick;

    public static Task<ServerPacketSender> Create(FikaPlayer player)
    {
        var sender = player.gameObject.AddComponent<ServerPacketSender>();
        sender._player = player;
        sender.NetworkManager = Singleton<FikaServer>.Instance;
        sender.enabled = false;
        sender._lastPingTime = DateTime.Now;
        sender._updateRate = sender.NetworkManager.SendRate;
        sender._updateCount = 0;
        sender._updatesPerTick = 1f / sender._updateRate;
        sender._animHash = PlayerAnimator.INERT_PARAM_HASH;
        return Task.FromResult(sender);
    }

    public void Init()
    {
        enabled = true;
        Enabled = true;
        SendState = true;
        if (_player.QuestController is ClientQuestController clientQuestController)
        {
            clientQuestController.LateInit();
        }
    }

    public void SendPacket<T>(ref T packet, bool forced = false) where T : INetSerializable
    {
        if (!Enabled && !forced)
        {
            return;
        }

        NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private void Update()
    {
        if (!SendState)
        {
            return;
        }

        _updateCount += Time.unscaledDeltaTime;
        if (_updateCount >= _updatesPerTick)
        {
            SendPlayerState();
            // Not -=, after a hitch that sends a state every frame until it caught up
            _updateCount %= _updatesPerTick;
        }
    }

    private void SendPlayerState()
    {
        var state = new PlayerStateData(_player, IsMoving);
        NetworkManager.SendPlayerState(ref state);
    }

    private void LateUpdate()
    {
        if (CanPing)
        {
            SendPing();
        }
    }

    private void SendPing()
    {
        Transform originTransform;
        Ray sourceRaycast;
        var freeCamController = Singleton<FreeCameraController>.Instance;
        if (freeCamController != null && freeCamController.IsScriptActive)
        {
            originTransform = freeCamController.CameraMain.gameObject.transform;
            sourceRaycast = new(originTransform.position + originTransform.forward / 2f, originTransform.forward);
        }
        else if (_player.HealthController.IsAlive)
        {
            if (_player.HandsController is FikaClientFirearmController controller && controller.IsAiming)
            {
                sourceRaycast = new(controller.FireportPosition, controller.WeaponDirection);
            }
            else
            {
                originTransform = _player.CameraPosition;
                sourceRaycast = new(originTransform.position + originTransform.forward / 2f, _player.LookDirection);
            }
        }
        else
        {
            return;
        }
        if (Physics.Raycast(sourceRaycast, out var hit, FikaGlobals.PingRange, FikaGlobals.PingMask))
        {
            _lastPingTime = DateTime.Now;
            Singleton<GUISounds>.Instance.PlayUISound(PingFactory.GetPingSound());
            var hitGameObject = hit.collider.gameObject;
            var hitLayer = hitGameObject.layer;

            var pingType = PingFactory.EPingType.Point;
            object userData = null;
            string localeId = null;

#if DEBUG
            ConsoleScreen.Log(statement: $"{hit.collider.GetFullPath()}: {LayerMask.LayerToName(hitLayer)}/{hitGameObject.name}");
#endif

            if (LayerMask.LayerToName(hitLayer) == "Player")
            {
                if (hitGameObject.TryGetComponent(out Player player))
                {
                    pingType = PingFactory.EPingType.Player;
                    userData = player;
                }
            }
            else if (LayerMask.LayerToName(hitLayer) == "Deadbody")
            {
                pingType = PingFactory.EPingType.DeadBody;
                userData = hitGameObject;
            }
            else if (hitGameObject.TryGetComponent(out LootableContainer container))
            {
                pingType = PingFactory.EPingType.LootContainer;
                userData = container;
                localeId = container.ItemOwner.Name;
            }
            else if (hitGameObject.TryGetComponent(out LootItem lootItem))
            {
                pingType = PingFactory.EPingType.LootItem;
                userData = lootItem;
                localeId = lootItem.Item.ShortName;
            }
            else if (hitGameObject.TryGetComponent(out Door door))
            {
                pingType = PingFactory.EPingType.Door;
                userData = door;
            }
            else if (hitGameObject.TryGetComponent(out InteractableObject interactable))
            {
                pingType = PingFactory.EPingType.Interactable;
                userData = interactable;
            }

            var basePingPrefab = InternalBundleLoader.Instance.GetFikaAsset(InternalBundleLoader.EFikaAsset.Ping);
            var basePing = GameObject.Instantiate(basePingPrefab);
            var hitPoint = hit.point;
            var abstractPing = PingFactory.FromPingType(pingType, basePing);
            var pingColor = FikaPlugin.Instance.Settings.PingColor.Value;
            pingColor = new(pingColor.r, pingColor.g, pingColor.b, 1);
            // ref so that we can mutate it if we want to, ex: if I ping a switch I want it at the switch.gameObject.position + Vector3.up
            abstractPing.Initialize(ref hitPoint, userData, pingColor);

            var packet = new PingPacket(hitPoint, pingType, pingColor, _player.Profile.Info.MainProfileNickname, localeId);
            NetworkManager.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true);

            if (FikaPlugin.Instance.Settings.PlayPingAnimation.Value && _player.HealthController.IsAlive)
            {
                _player.ShowGesture(EInteraction.ThereGesture);
            }
        }
    }

    public void DestroyThis()
    {
        NetworkManager = null;
        Destroy(this);
    }
}
