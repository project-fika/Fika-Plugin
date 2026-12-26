using System;
using System.Collections.Generic;
using System.Linq;
using BitPacking;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.AssetsManager;
using EFT.Ballistics;
using EFT.BufferZone;
using EFT.Communications;
using EFT.GlobalEvents;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Vehicle;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Factories;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets;
using Fika.Core.Networking.Packets.Backend;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.Networking.Packets.Debug;
using Fika.Core.Networking.Packets.FirearmController;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.Player;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.World;
using HarmonyLib;
using ClientRunddansController = Fika.Core.Main.ClientClasses.ClientRunddansController;
using ClientTransitController = Fika.Core.Main.ClientClasses.ClientTransitController;
using Grid = EFT.InventoryLogic.Grid;
using Fika.Core.Main.Components;

namespace Fika.Core.Networking;

public sealed partial class FikaClient
{
    private void SpawnItemInInventoryPacketReceived(SpawnItemInInventoryPacket packet)
    {
        if (!CoopHandler.Players.TryGetValue(packet.NetId, out var player))
        {
            _logger.LogError($"Could not find player with id [{packet.NetId}] when trying to spawn item in inventoy");
            return;
        }

        var item = Singleton<ItemFactory>.Instance.CreateItem(packet.ItemId, packet.TemplateId, null);
        if (item == null)
        {
            _logger.LogError($"Failed to create item [{packet.ItemId}] with templateId [{packet.TemplateId}]");
            return;
        }

        if (packet.Amount > 1 && item.StackMaxSize > 1)
        {
            item.StackObjectsCount = Mathf.Clamp(packet.Amount, 1, item.StackMaxSize);
        }
        else
        {
            item.StackObjectsCount = 1;
        }

        var tempMove = TemporaryStash.Grid.AddAnywhere(item, EErrorHandlingType.Ignore);
        if (tempMove.Failed)
        {
            _logger.LogError($"Failed to move item to temporary stash: {tempMove.Error}");
            return;
        }

        new ItemController(TemporaryStash, player.InventoryController.ID, "temp item stash", false, EOwnerType.Profile);

        var inventoryController = player.InventoryController;
        var result = ItemManipulator.Move(item, packet.ItemAddress, inventoryController);
        if (result.Failed)
        {
            _logger.LogError($"Failed to move spawned item: {result.Error}");
        }

        Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Online,
            item.Template.AllResources.ToIl2CppList(), JobYieldPriority.Immediate, null, new Il2CppSystem.Threading.CancellationToken())
            .HandleExceptions();
    }

    private void OnProceedResponsePacketReceived(ProceedResponsePacket packet)
    {
        MyPlayer.HandleCallbackResponse(packet.CallbackId, packet.Error);
    }

    private void OnClearSnapshotterPacketReceived(ClearSnapshotterPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player) && player is ObservedPlayer observedPlayer)
        {
            // First of all: the states of a restarted game carry earlier times, and all of them are dropped until this is done
            observedPlayer.Snapshotter.Clear();
            // There are no health bars when the server does not allow name plates
            if (observedPlayer.HealthBar != null)
            {
                observedPlayer.HealthBar.RemoveAllActiveEffects();
            }

            return;
        }

        _logger.LogError($"Could not find player {packet.NetId} to reset snapshotter");
    }

    private void OnFinalMissionPacketReceived(FinalMissionPacket packet)
    {
        FikaFinalMissionDirector.Instance?.OnPacketReceived(packet);
    }

    private void OnSyncEventPacketReceived(SyncEventPacket packet)
    {
        _logger.LogInfo($"Received sync event: {packet.Type}");
        var reader = NetworkUtils.EventDataReader;
        reader.Reset();
        packet.Data.CopyTo(reader.Buffer.AsSpan());
        switch (packet.Type)
        {
            case 0:
                var initEvent = new TransitInitEvent();
                initEvent.Deserialize(ref reader);
                initEvent.Invoke();
                break;
            case 1:
                var updateEvent = new TransitUpdateEvent();
                updateEvent.Deserialize(ref reader);
                updateEvent.Invoke();
                break;
        }
    }

    private void OnLoadingScreenPlayersPacketReceived(LoadingScreenPlayersPacket packet)
    {
        if (LoadingScreenUI.Instance != null)
        {
            for (var i = 0; i < packet.NetIds.Length; i++)
            {
                LoadingScreenUI.Instance.AddPlayer(packet.NetIds[i], packet.Nicknames[i]);
            }
        }
    }

    private void OnLoadingScreenPacketReceived(LoadingScreenPacket packet)
    {
        if (LoadingScreenUI.Instance != null)
        {
            LoadingScreenUI.Instance.SetProgress(packet.NetId, packet.Progress);
        }
    }

    private void OnStashesPacketReceived(StashesPacket packet)
    {
#if DEBUG
        _logger.LogWarning($"Received [StashesPacket] from server! BTR: {packet.HasBTR}, Transit: {packet.HasTransit}");
#endif
        if (Singleton<GameWorld>.Instantiated)
        {
            var gameWorld = Singleton<GameWorld>.Instance;

            if (packet.HasBTR)
            {
                if (gameWorld.BtrController != null)
                {
                    for (var i = 0; i < packet.BTRStashes.Length; i++)
                    {
                        gameWorld.BtrController.TransferItemsController.InitTransferContainer(packet.BTRStashes[i], "BTR");
                        var array = new Grid[gameWorld.BtrController.TransferItemsController.Stash.Grids.Length + 1];
                        gameWorld.BtrController.TransferItemsController.Stash.Grids.CopyTo(array, 0);
                        array[^1] = new Grid(packet.BTRStashes[i].Id,
                            10, 10, true, false, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ItemFilter>(0),
                            gameWorld.BtrController.TransferItemsController.Stash, -1);
                        gameWorld.BtrController.TransferItemsController.Stash.Grids = array;
                    }
                }
                else
                {
                    _logger.LogError("Received 'StashesPacket' with BTRData but BTRController was null!");
                }
            }

            if (packet.HasTransit)
            {
                if (gameWorld.TransitController != null)
                {
                    for (var i = 0; i < packet.TransitStashes.Length; i++)
                    {
                        gameWorld.TransitController.TransferItemsController.InitTransferContainer(packet.TransitStashes[i], "BTR");
                        var array = new Grid[gameWorld.TransitController.TransferItemsController.Stash.Grids.Length + 1];
                        gameWorld.TransitController.TransferItemsController.Stash.Grids.CopyTo(array, 0);
                        array[^1] = new Grid(packet.TransitStashes[i].Id,
                            10, 10, true, false, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ItemFilter>(0),
                            gameWorld.TransitController.TransferItemsController.Stash, -1);
                        gameWorld.TransitController.TransferItemsController.Stash.Grids = array;
                    }
                }
                else
                {
                    _logger.LogError("Received 'StashesPacket' with TransitData but TransitController was null!");
                }
            }
        }
        else
        {
            _logger.LogError("Received 'StashesPacket' but GameWorld was null!");
        }
    }

    private void OnSyncTrapsPacketReceived(SyncTrapsPacket packet)
    {
        var reader = new BitReaderStream(packet.Data);
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld.SyncModule != null)
        {
            gameWorld.SyncModule.Deserialize(reader);
        }
        else
        {
            _logger.LogError("Received SyncTrapsPacket but the SyncModule was null!");
        }
    }

    private void OnEventControllerInteractPacketReceived(EventControllerInteractPacket packet)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld != null && gameWorld.RunddansController is ClientRunddansController clientController)
        {
            if (_coopHandler.Players.TryGetValue(packet.NetId, out var player))
            {
                clientController.DestroyItem(player);
            }
        }
    }

    private void OnEventControllerEventPacketReceived(EventControllerEventPacket packet)
    {
        if (packet.Type == EventControllerEventPacket.EEventType.StartedEvent)
        {
            var clientTransitController = (ClientTransitController)Singleton<GameWorld>.Instance.TransitController;
            if (clientTransitController != null)
            {
                clientTransitController.EnablePoints(false);
                clientTransitController.UpdateTimers();
            }
        }

        if (packet.Type == EventControllerEventPacket.EEventType.RemoveItem)
        {
            var runddansController = (ClientRunddansController)Singleton<GameWorld>.Instance.RunddansController;
            if (runddansController != null)
            {
                if (_coopHandler.Players.TryGetValue(packet.NetId, out var player))
                {
                    if (!runddansController.TryGetConsumableItem(player, out var item))
                    {
                        _logger.LogError("Could not find item to remove on player");
                    }

                    if (!runddansController.TryRemoveConsumableItem(item))
                    {
                        _logger.LogError("Remove consumable error");
                    }
                }
            }
        }

        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld != null && packet.Event != null && gameWorld.RunddansController is ClientRunddansController)
        {
#if DEBUG
            _logger.LogInfo($"Received event: {packet.Event}");
#endif
            if (packet.Event is RunddansStateEvent stateEvent)
            {
                stateEvent.PlayerRaidId = MyPlayer.NetId;
            }

            packet.Event.Invoke();
        }
    }

    private void OnPasscodeInitPacketReceived(PasscodeInitPacket packet)
    {
        if (packet.IsRequest)
        {
            return;
        }

        if (Singleton<GameWorld>.Instance.PasscodeController is FikaClientPasscodeController controller)
        {
            controller.ApplyHints(packet.Hints);
            return;
        }

        _logger.LogError("Received passcode hints but there was no PasscodeController");
    }

    private void OnPasscodeResultPacketReceived(PasscodeResultPacket packet)
    {
        if (Singleton<GameWorld>.Instance.PasscodeController is FikaClientPasscodeController controller)
        {
            controller.HandleResult(packet, MyPlayer.NetId);
            return;
        }

        _logger.LogError("Received a passcode result but there was no PasscodeController");
    }

    private void OnCutsceneStartPacketReceived(CutsceneStartPacket packet)
    {
        FikaCutsceneManager.Instance?.ApplyStartPacket(packet);
    }

    private void OnCutsceneSkipPacketReceived(CutsceneSkipPacket packet)
    {
        FikaCutsceneManager.Instance?.ReceiveSkipPacket(packet);
    }

    private void OnCutsceneEndPacketReceived(CutsceneEndPacket packet)
    {
        FikaCutsceneManager.Instance?.ReceiveEndPacket(packet);
    }

    private void OnRallyZoneTriggerPacketReceived(RallyZoneTriggerPacket packet)
    {
        FikaStoryTriggers.ReceiveRallyZoneTrigger(packet);
    }

    private void OnRallyZoneUpdatePacketReceived(RallyZoneUpdatePacket packet)
    {
        FikaStoryTriggers.ReceiveUpdate(packet);
    }

    private void OnTriggerEventPacketReceived(TriggerEventPacket packet)
    {
        FikaTriggerSync.Instance?.ReceiveTriggerEvent(packet);
    }

    private void OnInraidQuestPacketReceived(InRaidQuestPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player) && player.QuestController is ObservedQuestController controller)
        {
            controller.HandleInraidQuestPacket(packet);
        }
    }

    public void OnCharacterSyncPacketReceived(CharacterSyncPacket packet)
    {
        _missingIds.Clear();
        if (_coopHandler == null)
        {
            return;
        }

        // They come with the loot
        if (FikaBackendUtils.IsReconnect && !_coopHandler.ShouldSync)
        {
            return;
        }

        if (packet.PlayerIds == null)
        {
            return;
        }

        _coopHandler.CheckIds(packet.PlayerIds, _missingIds);

        if (_missingIds.Count > 0)
        {
            RequestPacket request = new()
            {
                Type = ERequestSubPacketType.CharacterSync,
                RequestSubPacket = new RequestSubPackets.RequestCharactersPacket(_missingIds)
            };

            SendData(ref request, DeliveryMethod.ReliableOrdered);
        }
    }

    private void OnRequestPacketReceived(RequestPacket packet)
    {
        packet.RequestSubPacket.HandleResponse();
    }

    private void OnWorldPacketReceived(WorldPacket packet)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld == null)
        {
            _logger.LogError("OnNewWorldPacketReceived: GameWorld was null!");
            return;
        }

        if (packet.ArtilleryPackets.Count > 0)
        {
            var packets = packet.ArtilleryPackets.ToIl2CppList();
            gameWorld.ClientShellingController.SyncProjectilesStates(ref packets);
        }

        for (var i = 0; i < packet.GrenadePackets.Count; i++)
        {
            var throwablePacket = packet.GrenadePackets[i];
            var grenades = gameWorld.Grenades;
            if (grenades.TryGetByKey(throwablePacket.Id, out var throwable))
            {
                throwable.ApplyNetPacket(throwablePacket, 0f);
            }
        }

        FikaClientWorld.SyncObjectPackets.AddRange(packet.SyncObjectPackets);
        FikaClientWorld.LootSyncPackets.AddRange(packet.LootSyncStructs);
        if (_coopHandler.IsRejoining)
        {
            foreach (var state in packet.LootSyncStructs)
            {
                if (state.Done)
                {
                    _heldLootStates[state.Id] = state;
                }
            }
        }

        packet.Flush();
    }

    private void OnSideEffectPacketReceived(SideEffectPacket packet)
    {
#if DEBUG
        _logger.LogWarning("OnSideEffectPacketReceived: Received");
#endif
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld == null)
        {
            _logger.LogError("OnSideEffectPacketReceived: GameWorld was null!");
            return;
        }

        var gstruct2 = gameWorld.FindItemById(packet.ItemId);
        if (gstruct2.Failed)
        {
            _logger.LogError("OnSideEffectPacketReceived: " + gstruct2.Error);
            return;
        }
        var item = gstruct2.Value;
        if (item.TryGetItemComponent(out SideEffectComponent sideEffectComponent))
        {
            sideEffectComponent.Value = packet.Value;
            item.RaiseRefreshEvent(false, false);
            return;
        }
        _logger.LogError("OnSideEffectPacketReceived: SideEffectComponent was not found!");
    }

    private void OnLoadingProfilePacketReceived(LoadingProfilePacket packet)
    {
        if (packet.Profiles != null)
        {
#if DEBUG
            _logger.LogWarning($"OnLoadingProfilePacketReceived: Received {packet.Profiles.Count} profiles");
#endif
            FikaBackendUtils.AddPartyMembers(packet.Profiles);
            return;
        }

        _logger.LogWarning("OnLoadingProfilePacketReceived: Profiles was null!");
    }

    private void OnBotStatePacketReceived(BotStatePacket packet)
    {
        if (_coopHandler == null)
        {
            return;
        }

        if (_coopHandler.Players.TryGetValue(packet.NetId, out var bot))
        {
            switch (packet.Type)
            {
                case BotStatePacket.EStateType.DisposeBot:
                    {
                        if (!bot.gameObject.activeSelf)
                        {
                            bot.gameObject.SetActive(true);
                        }

                        if (_coopHandler.Players.Remove(packet.NetId))
                        {
                            bot.Dispose();
                            AssetPoolObject.ReturnToPool(bot.gameObject, true);
#if DEBUG
                            _logger.LogInfo("Disposing bot: " + packet.NetId);
#endif
                        }
                        else
                        {
                            _logger.LogWarning("Unable to dispose of bot: " + packet.NetId);
                        }
                    }
                    break;
                case BotStatePacket.EStateType.EnableBot:
                    {
                        if (!bot.gameObject.activeSelf)
                        {
#if DEBUG
                            _logger.LogWarning("Enabling " + packet.NetId);
#endif
                            bot.gameObject.SetActive(true);
                        }
                        else
                        {
                            _logger.LogWarning($"Received packet to enable {bot.ProfileId}, netId {packet.NetId} but the bot was already enabled!");
                        }
                    }
                    break;
                case BotStatePacket.EStateType.DisableBot:
                    {
                        if (bot.gameObject.activeSelf)
                        {
#if DEBUG
                            _logger.LogWarning("Disabling " + packet.NetId);
#endif
                            bot.gameObject.SetActive(false);
                        }
                        else
                        {
                            _logger.LogWarning($"Received packet to disable {bot.ProfileId}, netId {packet.NetId} but the bot was already disabled!");
                        }
                    }
                    break;
            }
        }
    }

    private void OnTransitEventPacketReceived(TransitEventPacket packet)
    {
        if (!(packet.EventType is TransitEventPacket.ETransitEventType.Init or TransitEventPacket.ETransitEventType.Extract))
        {
            packet.TransitEvent.Invoke();
            return;
        }

        if (packet.EventType is TransitEventPacket.ETransitEventType.Init)
        {
            if (Singleton<GameWorld>.Instance.TransitController is ClientTransitController transitController)
            {
                transitController.Init();
                return;
            }
        }

        if (packet.EventType is TransitEventPacket.ETransitEventType.Extract)
        {
            if (Singleton<GameWorld>.Instance.TransitController is ClientTransitController transitController)
            {
                transitController.HandleClientExtract(packet.TransitId, packet.PlayerId);
                return;
            }
        }

        _logger.LogError("OnTransitEventPacketReceived: TransitController was not FikaClientTransitController!");
    }

    private void OnSyncTransitControllersPacketReceived(SyncTransitControllersPacket packet)
    {
        var transitController = Singleton<GameWorld>.Instance.TransitController;
        if (transitController != null)
        {
            transitController.summonedTransits[packet.ProfileId] = new(packet.RaidId, packet.Count, packet.Maps, packet.Events);
            return;
        }

        _logger.LogError("OnSyncTransitControllersPacketReceived: TransitController was null!");
    }

    private void OnSpawnItemPacketReceived(SpawnItemPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            FikaGlobals.SpawnItemInWorld(packet.Item, playerToApply);
        }
    }

    private void OnNetworkSettingsPacketReceived(NetworkSettingsPacket packet)
    {
        _logger.LogInfo($"Received settings from server. SendRate: {packet.SendRate}, NetId: {packet.NetId}, AllowVOIP: {packet.AllowVOIP}");
        _sendRate = packet.SendRate;
        NetId = packet.NetId;
        AllowVOIP = packet.AllowVOIP;
        StrictInventorySync = packet.StrictSync;

        LoadingScreenUI.Instance.AddPlayer(NetId, FikaBackendUtils.PMCName);
        var loadingPacket = new LoadingScreenPlayersPacket
        {
            NetIds = [NetId],
            Nicknames = [FikaBackendUtils.PMCName]
        };
        SendData(ref loadingPacket, DeliveryMethod.ReliableUnordered, true);
    }

    private void OnResyncInventoryIdPacketReceived(ResyncInventoryIdPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            if (playerToApply is ObservedPlayer observedPlayer)
            {
                if (observedPlayer.InventoryController is ObservedInventoryController observedController)
                {
                    observedController.SetNewID(packet.MongoId);
                }
                return;
            }

            if (playerToApply.IsYourPlayer)
            {
                ResyncInventoryIdPacket response = new(playerToApply.NetId)
                {
                    MongoId = playerToApply.InventoryController.CurrentId
                };
                SendData(ref response, DeliveryMethod.ReliableOrdered, true);
            }
        }
    }

    private void OnBufferZonePacketReceived(BufferZonePacket packet)
    {
        switch (packet.Status)
        {
            case EBufferZoneData.Availability:
            case EBufferZoneData.DisableByZryachiyDead:
            case EBufferZoneData.DisableByPlayerDead:
                {
                    BufferZoneController.Instance.SetInnerZoneAvailabilityStatus(packet.Available, packet.Status);
                }
                break;
            case EBufferZoneData.PlayerAccessStatus:
                {
                    BufferZoneController.Instance.SetPlayerAccessStatus(packet.PlayerRaidId, packet.Available);
                }
                break;
            case EBufferZoneData.PlayerInZoneStatusChange:
                {
                    BufferZoneController.Instance.SetPlayerInZoneStatus(packet.PlayerRaidId, packet.Available);
                }
                break;
        }
    }

    private void OnFlareSuccessPacketReceived(FlareSuccessPacket packet)
    {
        if (Singleton<GameWorld>.Instance.MainPlayer.ProfileId == packet.ProfileId && !packet.Success)
        {
            NotificationManager.DisplayNotification(new CustomNotification("AirplaneDelayMessage".Localized(null),
                        ENotificationDurationType.Default, ENotificationIconType.Default, null));
        }
    }

    private void OnBTRInteractionPacketReceived(BTRInteractionPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld.BtrController != null && gameWorld.BtrController.BtrView != null)
            {
                if (packet.IsResponse && packet.Status != EBtrInteractionStatus.Confirmed)
                {
                    if (packet.Status - EBtrInteractionStatus.Blacklisted <= 2 && playerToApply.IsYourPlayer)
                    {
                        GlobalEventsController.CreateEvent<BtrNotificationInteractionMessageEvent>().Invoke(playerToApply.RaidId, packet.Status);
                        return;
                    }

                    return;
                }

                gameWorld.BtrController.BtrView.Interaction(playerToApply, packet.Data);
            }
        }
    }

    private void OnSpawnSyncObjectPacketReceived(SpawnSyncObjectPacket packet)
    {
        // Rejoining: the world is still loading. The tripwires come again when it asks for the state of everything
        if (FikaBackendUtils.IsReconnect && !_worldReady)
        {
            if (packet.ObjectType == EFT.SynchronizableObjects.SynchronizableObjectType.AirDrop)
            {
                _earlyAirdrops.Add(packet);
            }
            return;
        }

        packet.SubPacket.Execute();
    }

    private readonly List<SpawnSyncObjectPacket> _earlyAirdrops = [];
    private bool _worldReady;

    /// <summary>
    /// The world of a rejoining client is loaded, before it asks for the state of everything
    /// </summary>
    internal void SpawnEarlyAirdrops()
    {
        _worldReady = true;
        foreach (var packet in _earlyAirdrops)
        {
            try
            {
                packet.SubPacket.Execute();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Could not spawn an airdrop crate: {ex}");
            }
        }
        _earlyAirdrops.Clear();
    }

    private void OnReconnectPacketReceived(ReconnectPacket packet)
    {
        if (!packet.IsRequest)
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame == null)
            {
                return;
            }

            switch (packet.Type)
            {
                case ReconnectPacket.EReconnectDataType.Throwable:
                    if (packet.ThrowableData != null)
                    {
#if DEBUG
                        _logger.LogWarning("Received reconnect packet for throwables: " + packet.ThrowableData.Count);
#endif
                        var localizedString = LocaleUtils.UI_SYNC_THROWABLES.Localized();
                        fikaGame.GameController.GameInstance.SetMatchmakerStatus(localizedString);
                        HashSet<string> burning = [];
                        foreach (var throwable in Singleton<GameWorld>.Instance.Grenades.GetValuesEnumerator())
                        {
                            if (throwable is SmokeGrenade smokeGrenade)
                            {
                                burning.Add(smokeGrenade.NetworkData.Id);
                            }
                        }

                        var smokes = packet.ThrowableData.Where(smoke => !burning.Contains(smoke.Id)).ToList();
                        Singleton<GameWorld>.Instance.OnSmokeGrenadesDeserialized(smokes.ToIl2CppList());
                    }
                    break;
                case ReconnectPacket.EReconnectDataType.Interactives:
                    {
                        if (packet.InteractivesData != null)
                        {
#if DEBUG
                            _logger.LogWarning("Received reconnect packet for interactives: " + packet.InteractivesData.Count);
#endif
                            var localizedString = LocaleUtils.UI_SYNC_INTERACTABLES.Localized();
                            var worldInteractiveObjects = Singleton<GameWorld>.Instance.World._interactableObjectsForNetSync;
                            Dictionary<int, WorldInteractiveObject.InteractiveObjectStatusInfo> netIdDictionary = [];
                            {
                                foreach (var data in packet.InteractivesData)
                                {
                                    netIdDictionary.Add(data.NetId, data);
                                }
                            }

                            float total = packet.InteractivesData.Count;
                            var progress = 0f;
                            foreach (var item in worldInteractiveObjects)
                            {
                                if (netIdDictionary.TryGetValue(item.NetId, out var value))
                                {
                                    progress++;
                                    fikaGame.GameController.GameInstance.SetMatchmakerStatus(localizedString, progress / total);
                                    item.SetInitialSyncState(value);
                                }
                            }
                        }
                        break;
                    }
                case ReconnectPacket.EReconnectDataType.LampControllers:
                    {
                        if (packet.LampStates != null)
                        {
#if DEBUG
                            _logger.LogWarning("Received reconnect packet for lampStates: " + packet.LampStates.Count);
#endif
                            var localizedString = LocaleUtils.UI_SYNC_LAMP_STATES.Localized();
                            var lampControllerDictionary = LocationScene.GetAllObjects<LampController>(true)
                                                    .Where(FikaGlobals.LampControllerNetIdNot0)
                                                    .ToDictionary(FikaGlobals.LampControllerGetNetId);

                            float total = packet.LampStates.Count;
                            var progress = 0f;
                            foreach (var lampState in packet.LampStates)
                            {
                                progress++;
                                fikaGame.GameController.GameInstance.SetMatchmakerStatus(localizedString, progress / total);
                                if (lampControllerDictionary.TryGetValue(lampState.Key, out var lampController))
                                {
                                    if (lampController.LampState != (Turnable.EState)lampState.Value)
                                    {
                                        lampController.Switch((Turnable.EState)lampState.Value);
                                    }
                                }
                            }
                        }
                        break;
                    }
                case ReconnectPacket.EReconnectDataType.Windows:
                    {
#if DEBUG
                        _logger.LogWarning("Received reconnect packet for windowBreakers: " + packet.WindowBreakerStates.Count);
#endif
                        if (packet.WindowBreakerStates != null)
                        {
                            var windowBreakerStates = packet.WindowBreakerStates;
                            var localizedString = LocaleUtils.UI_SYNC_WINDOWS.Localized();

                            float total = packet.WindowBreakerStates.Count;
                            var progress = 0f;
                            foreach (var windowBreaker in LocationScene.GetAllObjects<WindowBreaker>(true)
                                .Where(FikaGlobals.WindowBreakerAvailableToSync))
                            {
                                if (windowBreakerStates.TryGetValue(windowBreaker.NetId, out var hitPosition))
                                {
                                    progress++;

                                    fikaGame.GameController.GameInstance.SetMatchmakerStatus(localizedString, progress / total);
                                    try
                                    {
                                        var damageInfo = new DamageInfo();
                                        damageInfo.HitPoint = hitPosition;
                                        windowBreaker.MakeHit(ref damageInfo, true);
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogError("OnReconnectPacketReceived: Exception caught while setting up WindowBreakers: " + ex.Message);
                                    }
                                }
                            }
                        }
                        break;
                    }
                case ReconnectPacket.EReconnectDataType.OwnCharacter:
#if DEBUG
                    _logger.LogWarning("Received reconnect packet for own player");
#endif
                    fikaGame.GameController.GameInstance.SetMatchmakerStatus(LocaleUtils.UI_RECEIVE_OWN_PLAYERS.Localized());
                    if (fikaGame is CoopGame coopGame)
                    {
                        coopGame.Profile = packet.Profile;
                        coopGame.Profile.Health = packet.ProfileHealthClass;
                    }
                    FikaBackendUtils.ReconnectPosition = packet.PlayerPosition;
                    FikaBackendUtils.ReconnectRotation = packet.PlayerRotation;
                    break;
                case ReconnectPacket.EReconnectDataType.SessionStats:
                    FikaReconnect.ReceiveSessionStats(packet.SessionStats);
                    break;
                case ReconnectPacket.EReconnectDataType.QuestItems:
                    if (fikaGame.GameController is ClientGameController clientGameController)
                    {
                        clientGameController.ReconnectQuestItems = packet.QuestItems;
                    }
                    break;
                case ReconnectPacket.EReconnectDataType.Finished:
                    fikaGame.GameController.GameInstance.SetMatchmakerStatus(LocaleUtils.UI_FINISH_RECONNECT.Localized());
                    ReconnectDone = true;
                    break;
                case ReconnectPacket.EReconnectDataType.Quests:
                    if (MyPlayer != null && MyPlayer.QuestController is ClientQuestController clientQuestController)
                    {
                        clientQuestController.ReceiveReconnectQuestSync(packet.QuestSyncPackets);
                    }
                    else
                    {
                        _logger.LogError("Could not find own player to resync quests from host during reconnect");
                    }
                    break;
            }
        }
    }

    private void OnWorldLootPacketReceived(WorldLootPacket packet)
    {
        var fikaGame = FikaGlobals.FikaGame;
        var location = fikaGame?.GameController.Location;
        if (location != null && string.Equals(location.Id, packet.LocationId, StringComparison.OrdinalIgnoreCase))
        {
            var gameController = (ClientGameController)fikaGame.GameController;
            // Asked twice. The first loot is already in use and the players behind this one are known
            if (gameController.HasReceivedLoot && FikaBackendUtils.IsReconnect)
            {
                return;
            }

            var reader = new NetDataReader(packet.Data);
            var lootData = reader.GetEFTLootDataDescriptor();
            var lootItems = ItemBinarySerializer.DeserializeLootData(lootData);
            if (lootItems.Count < 1)
            {
                _logger.LogWarning("Received no world loot from the host, asking again");
                return;
            }

            if (FikaBackendUtils.IsReconnect)
            {
                _coopHandler.BeginRejoin();
                // The crates come again with this loot, and what is in them now belongs to it
                _earlyAirdrops.Clear();
            }

            gameController.LootItems = lootItems;
            gameController.HasReceivedLoot = true;
        }
    }

    private void OnCorpsePositionPacketReceived(CorpsePositionPacket packet)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld != null && gameWorld.ObservedPlayersCorpses.TryGetValue(packet.Data.Id, out var corpse)
            && corpse != null && corpse.HasRagdoll)
        {
            corpse.ApplyNetPacket(packet.Data, packet.RemoteTime);
        }
        else if (_coopHandler != null && _coopHandler.IsQueued(packet.Data.Id))
        {
            StorePendingCorpse(packet.Data);
        }
    }

    private void OnSettledLootPacketReceived(SettledLootPacket packet)
    {
        if (_coopHandler.IsRejoining)
        {
            _heldSettledLoot.Add(packet);
            return;
        }

        if (Singleton<GameWorld>.Instantiated)
        {
            SettledLootSender.Receive(Singleton<GameWorld>.Instance, packet);
        }
    }

    private void OnInteractiveStatePacketReceived(InteractiveStatePacket packet)
    {
        _restingStates.Receive(packet.Id, (packet.State, packet.IsBroken), Time.unscaledTime);
    }

    private void OnStatisticsPacketReceived(StatisticsPacket packet)
    {
        ServerFPS = packet.ServerFPS;
    }

    private void OnQuestTemplatesPacketReceived(QuestTemplatesPacket packet)
    {
        QuestTemplateSync.Receive(packet);
    }

    private void OnInteractableInitPacketReceived(InteractableInitPacket packet)
    {
        if (!packet.IsRequest)
        {
            var world = Singleton<GameWorld>.Instance.World;
            if (world.Interactables == null)
            {
                world.RegisterNetworkInteractionObjects(packet.Interactables.ToIl2CppDictionary());
                var fikaGame = FikaGlobals.FikaGame;
                if (fikaGame != null)
                {
                    (fikaGame.GameController as ClientGameController).InteractablesInitialized = true;
                }
            }
        }
    }

    private void OnQuestDropItemPacketReceived(QuestDropItemPacket packet)
    {
        if (MyPlayer == null)
        {
            return;
        }

        if (MyPlayer.HealthController.IsAlive && MyPlayer.QuestController is ClientSharedQuestController sharedQuestController)
        {
            sharedQuestController.ReceiveQuestDropItemPacket(packet);
        }
    }

    private void OnQuestItemPacketReceived(QuestItemPacket packet)
    {
        if (MyPlayer == null)
        {
            return;
        }

        if (MyPlayer.HealthController.IsAlive && MyPlayer.QuestController is ClientSharedQuestController sharedQuestController)
        {
            sharedQuestController.ReceiveQuestItemPacket(packet);
        }
    }

    private void OnQuestConditionPacketReceived(QuestConditionPacket packet)
    {
        if (MyPlayer == null)
        {
            return;
        }

        if (MyPlayer.HealthController.IsAlive && MyPlayer.QuestController is ClientSharedQuestController sharedQuestController)
        {
            sharedQuestController.ReceiveQuestPacket(packet);
        }
    }

    private void OnQuestRelayPacketReceived(QuestRelayPacket packet)
    {
        if (MyPlayer == null)
        {
            return;
        }

        if (MyPlayer.HealthController.IsAlive && MyPlayer.QuestController is ClientSharedQuestController sharedQuestController)
        {
            sharedQuestController.ReceiveQuestRelayPacket(packet);
        }
    }

    private void OnTextMessagePacketReceived(TextMessagePacket packet)
    {
        _logger.LogInfo($"Received message from: {packet.Nickname}, Message: {packet.Message}");

        if (_fikaChat != null)
        {
            _fikaChat.AddMessage(new(packet.Nickname, packet.Message), true);
            _fikaChat.OpenChat(true);
        }
    }

    private void OnOperationCallbackPacketReceived(OperationCallbackPacket packet)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player) && player.IsYourPlayer)
        {
            player.HandleCallbackFromServer(packet);
        }
    }

    private void OnInformationPacketReceived(InformationPacket packet)
    {
        if (_coopHandler != null)
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null)
            {
                fikaGame.GameController.RaidStarted = packet.RaidStarted;
                if (packet.HostReady)
                {
                    fikaGame.GameController.SetClientTime(packet.GameTime, packet.SessionTime, packet.GameDateTime);
                }
            }
        }
        ReadyClients = packet.ReadyPlayers;
        StartRequested = packet.StartRequested;
        HostReady = packet.HostReady;
        HostLoaded = packet.HostLoaded;
        HostReceivedLocation = packet.HostReceivedLocation;
        if (packet.AmountOfPeers > 0)
        {
            FikaGlobals.NetworkManager.PlayerAmount = packet.AmountOfPeers;
        }
    }

    private void OnHalloweenEventPacketReceived(HalloweenEventPacket packet)
    {
        var controller = HalloweenEventController.Instance;

        if (controller == null)
        {
            _logger.LogError("OnHalloweenEventPacketReceived: controller was null!");
            return;
        }

        if (packet.SyncEvent == null)
        {
            _logger.LogError("OnHalloweenEventPacketReceived: event was null!");
            return;
        }

        packet.SyncEvent.Invoke();
    }

    /// <summary>
    /// Used by server to notify of important events, usually errors
    /// </summary>
    /// <param name="packet">The packet containing the data</param>
    private void OnMessagePacketReceived(MessagePacket packet)
    {
        FikaGlobals.DisplayMessage(packet.Message.Localized(), packet.NotificationDurationType,
            packet.NotificationIconType, packet.Color);
    }
}
