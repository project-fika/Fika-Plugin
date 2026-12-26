using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.Communications;
using EFT.Interactive;
using EFT.InventoryLogic;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Factories;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.HostClasses;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Backend;
using Fika.Core.Networking.Packets.Communication;
#if DEBUG
using Fika.Core.Networking.Packets.Debug;
using EFT.UI;
using static Fika.Core.Networking.Packets.Debug.CommandPacket;
using Fika.Core.ConsoleCommands;
#endif
using Fika.Core.Networking.Packets.FirearmController;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Packets.Player;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using Fika.Core.Networking.Packets.World;
using System;
using System.Collections.Generic;
using System.Linq;
using static Fika.Core.Networking.Packets.World.ReconnectPacket;
using EFT.NetworkPackets;
using Diz.Jobs;
using Fika.Core.Main.Components;

namespace Fika.Core.Networking;

public sealed partial class FikaServer
{
    private void SpawnItemInInventoryPacketReceived(SpawnItemInInventoryPacket packet, NetPeer peer)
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

    private readonly Dictionary<int, List<QuestSyncPacket>> _pendingQuestSyncs = [];

    private void OnQuestSyncPacketReceived(QuestSyncPacket packet, NetPeer peer)
    {
        if (!CoopHandler.Players.TryGetValue(packet.NetId, out var player))
        {
            if (!_pendingQuestSyncs.TryGetValue(packet.NetId, out var pending))
            {
                pending = [];
                _pendingQuestSyncs.Add(packet.NetId, pending);
            }

            pending.Add(packet);
            return;
        }

        ApplyQuestSync(player, packet);
    }

    public void FlushQuestSyncs(FikaPlayer player)
    {
        if (!_pendingQuestSyncs.Remove(player.NetId, out var pending))
        {
            return;
        }

        foreach (var packet in pending)
        {
            ApplyQuestSync(player, packet);
        }
    }

    public void ClearQuestSyncs()
    {
        _pendingQuestSyncs.Clear();
        _sessionStats.Clear();
    }

    private readonly Dictionary<string, SessionStatsPacket> _sessionStats = [];

    private void OnSessionStatsPacketReceived(SessionStatsPacket packet, NetPeer peer)
    {
        _sessionStats[packet.ProfileId] = packet;
    }

    private void ApplyQuestSync(FikaPlayer player, QuestSyncPacket packet)
    {
        if (player.QuestController is ObservedQuestController observedQuestController)
        {
            observedQuestController.UpdateQuestStatusForClient(packet);
            return;
        }

        _logger.LogError($"QuestController on player [{player.Profile.GetCorrectedNickname()}] was not of type observed, was [{player.QuestController.GetType().Name}]");
    }

    private void OnKnifeHitPacketReceived(KnifeHitPacket packet, NetPeer _)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld == null)
        {
            FikaGlobals.LogError("GameWorld was null when receiving KnifeHitPacket");
            return;
        }

        if (gameWorld is not FikaHostGameWorld hostGameWorld)
        {
            FikaGlobals.LogError($"GameWorld not a FikaHostGameWorld, was: {gameWorld.GetType().Name}");
            return;
        }

        switch (packet.HitType)
        {
            case EHitType.Window:
                {
                    if (!hostGameWorld.Windows.TryGetByKey(packet.HitId, out var window))
                    {
                        FikaGlobals.LogError($"Could not find window with NetId {packet.HitId}");
                        return;
                    }

                    var damageInfo = new DamageInfo
                    {
                        HitPoint = packet.HitPoint
                    };
                    window.MakeHit(ref damageInfo);
                }
                break;
            case EHitType.Btr:
                {
                    if (!CoopHandler.Players.TryGetValue(packet.NetId, out var player))
                    {
                        FikaGlobals.LogError($"Could not find player with NetId {packet.NetId}");
                        return;
                    }

                    if (hostGameWorld.BtrController != null)
                    {
                        hostGameWorld.BtrController.HitFromPlayer(player);
                    }
                }
                break;
            case EHitType.Default:
            case EHitType.Lamp:
                {
                    if (!hostGameWorld.TurnablesDict.TryGetValue(packet.HitId, out var turnable))
                    {
                        FikaGlobals.LogError($"Could not find turnable with NetId {packet.HitId}");
                        return;
                    }

                    turnable.OnHit(new DamageInfo
                    {
                        HitPoint = packet.HitPoint
                    });
                }
                break;
            case EHitType.Tripwire:
            case EHitType.Event:
                break;
        }
    }

    private void OnProceedRequestPacketReceived(ProceedRequestPacket packet, NetPeer peer)
    {
        var response = new ProceedResponsePacket
        {
            CallbackId = packet.CallbackId
        };

        // The client's hands stay Scheduled until this reply arrives, so every path must answer, a throw included.
        try
        {
            CheckProceedRequest(packet, ref response);
        }
        catch (Exception exception)
        {
            _logger.LogError($"OnProceedRequestPacketReceived: {packet.ProceedType} item {packet.ItemId} from netId {packet.NetId} threw: {exception}");
            response.Error = $"Host exception: {exception.Message}";
        }

        SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
    }

    /// <summary>
    /// Decides a client's hands-change request; leaves <paramref name="response"/>.Error empty to accept it
    /// </summary>
    private void CheckProceedRequest(ProceedRequestPacket packet, ref ProceedResponsePacket response)
    {
#if DEBUG
        if (_rejectProceedOperations)
        {
            response.Error = "Automatic rejection";
            return;
        }
#endif

        if (!CoopHandler.Players.TryGetValue(packet.NetId, out _))
        {
            response.Error = $"Could not find player with id {packet.NetId}";
            return;
        }

        if (packet.ProceedType is EProceedType.EmptyHands) // always accept empty hands
        {
            return;
        }

        if (!TryFindItemForProceedPacket(packet.ItemId, out var item))
        {
            response.Error = $"Could not find item with id {packet.ItemId}";
            return;
        }

        if (item.CurrentAddress != null)
        {
            var result = item.CheckAction(null);
            if (result.Failed)
            {
                response.Error = $"Player cannot equip item with id {packet.ItemId}: {result.Error}";
            }
        }
    }

    /// <summary>
    /// Attempts to find the item with the given id
    /// </summary>
    /// <param name="itemId">The id to search for</param>
    /// <param name="item">The item if found</param>
    /// <returns><see langword="true"/> if found; otherwise <see langword="false"/></returns>
    private bool TryFindItemForProceedPacket(MongoID itemId, out Item item)
    {
        var gameWorld = Singleton<GameWorld>.Instance;

        var search = gameWorld.FindItemWithWorldData(itemId);
        if (search.Succeeded)
        {
            item = search.Value.Item1;
            return true;
        }

        var stationary = gameWorld.FindStationaryWeaponByItemId(itemId);
        if (stationary != null)
        {
            item = stationary.Item;
            return true;
        }

        item = null;
        return false;
    }

    private void OnClearSnapshotterPacketReceived(ClearSnapshotterPacket packet, NetPeer _)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player) && player is ObservedPlayer observedPlayer)
        {
            // A headless host has no health bars
            if (observedPlayer.HealthBar != null)
            {
                observedPlayer.HealthBar.RemoveAllActiveEffects();
            }

            observedPlayer.Snapshotter.Clear();
            return;
        }

        _logger.LogError($"Could not find player {packet.NetId} to reset snapshotter");
    }

    private void OnLoadingScreenPlayersPacketReceived(LoadingScreenPlayersPacket packet, NetPeer _)
    {
        if (LoadingScreenUI.Instance != null)
        {
            for (var i = 0; i < packet.NetIds.Length; i++)
            {
                LoadingScreenUI.Instance.AddPlayer(packet.NetIds[i], packet.Nicknames[i]);
            }
        }

        var newPacket = LoadingScreenUI.Instance.GetPlayersPacket();
        SendData(ref newPacket, DeliveryMethod.ReliableUnordered);
    }

    private void OnLoadingScreenPacketReceived(LoadingScreenPacket packet, NetPeer peer)
    {
        if (LoadingScreenUI.Instance != null)
        {
            LoadingScreenUI.Instance.SetProgress(packet.NetId, packet.Progress);
        }

        SendData(ref packet, DeliveryMethod.Unreliable, peer);
    }

#if DEBUG
    private void OnCommandPacketReceived(CommandPacket packet, NetPeer peer)
    {
        switch (packet.CommandType)
        {
            case ECommandType.SpawnAI:
                FikaCommands.SpawnNPC(packet.SpawnType, packet.SpawnAmount);
                break;
            case ECommandType.DespawnAI:
                FikaCommands.DespawnAllAI();
                break;
            case ECommandType.Bring:
                FikaCommands.BringReplicated(packet.NetId);
                break;
            case ECommandType.SpawnAirdrop:
                FikaCommands.SpawnAirdrop();
                break;
            default:
                break;
        }
    }

    private void OnSpawnItemPacketReceived(SpawnItemPacket packet, NetPeer peer)
    {
        SendData(ref packet, DeliveryMethod.ReliableOrdered, peer);

        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            FikaGlobals.SpawnItemInWorld(packet.Item, playerToApply);
        }
    }
#endif

    private void OnEventControllerInteractPacketReceived(EventControllerInteractPacket packet, NetPeer peer)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player))
        {
            if (gameWorld.RunddansController is HostRunddansController controller)
            {
                controller.ObservedInteractWithEventObject(player, packet.Data, peer);
                return;
            }

            _logger.LogError("Could not find the RunddansController when player interacted");
        }
    }

    private void OnCutsceneSkipIntentionPacketReceived(CutsceneSkipIntentionPacket packet, NetPeer peer)
    {
        FikaCutsceneManager.Instance?.ReceiveSkipIntention(packet);
    }

    private void OnCutsceneViewCompletePacketReceived(CutsceneViewCompletePacket packet, NetPeer peer)
    {
        FikaCutsceneManager.Instance?.ReceiveViewComplete(packet);
    }

    private void OnRallyZonePresencePacketReceived(RallyZonePresencePacket packet, NetPeer peer)
    {
        FikaStoryTriggers.ReceivePresence(packet);
    }

    private void OnTriggerRequestPacketReceived(TriggerRequestPacket packet, NetPeer peer)
    {
        FikaTriggerSync.Instance?.ReceiveRequest(packet);
    }

    private void OnTriggerZonePresencePacketReceived(TriggerZonePresencePacket packet, NetPeer peer)
    {
        FikaTriggerSync.Instance?.ReceiveZonePresence(packet);
    }

    private void OnInraidQuestPacketReceived(InRaidQuestPacket packet, NetPeer peer)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var player))
        {
            if (player.QuestController is ObservedQuestController controller)
            {
                controller.HandleInraidQuestPacket(packet);
            }
        }
    }

    private void OnNetworkSettingsPacketReceived(NetworkSettingsPacket packet, NetPeer peer)
    {
#if DEBUG
        _logger.LogInfo($"Received connection from {packet.ProfileId}");
#endif
        if (!_cachedConnections.TryGetValue(packet.ProfileId, out var netId))
        {
            netId = PopNetId();
            _cachedConnections.Add(packet.ProfileId, netId);
        }

        NetworkSettingsPacket response = new()
        {
            SendRate = _sendRate,
            NetId = netId,
            AllowVOIP = AllowVOIP,
            StrictSync = StrictInventorySync
        };
        SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
    }

    private void OnWorldPacketReceived(WorldPacket packet, NetPeer peer)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld == null)
        {
            _logger.LogError("OnNewWorldPacketReceived: GameWorld was null!");
            return;
        }

        FikaHostWorld.LootSyncPackets.AddRange(packet.LootSyncStructs);

        packet.Flush();
    }

    private void OnRequestPacketReceived(RequestPacket packet, NetPeer peer)
    {
        if (packet.RequestSubPacket == null)
        {
            _logger.LogError("OnRequestPacketReceived: RequestSubPacket was null!");
            return;
        }

        packet.RequestSubPacket.HandleRequest(peer, this);
    }

    private void OnSideEffectPacketReceived(SideEffectPacket packet, NetPeer peer)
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
#if DEBUG
            _logger.LogInfo("Setting value to: " + packet.Value + ", original: " + sideEffectComponent.Value);
#endif
            sideEffectComponent.Value = packet.Value;
            item.RaiseRefreshEvent(false, false);
            return;
        }
        _logger.LogError("OnSideEffectPacketReceived: SideEffectComponent was not found!");
    }

    private void OnLoadingProfilePacketReceived(LoadingProfilePacket packet, NetPeer peer)
    {
        if (packet.Profiles == null)
        {
            _logger.LogError("OnLoadingProfilePacketReceived: Profiles was null!");
            return;
        }

        (var profile, var isLeader) = packet.Profiles.First();
        if (!_visualProfiles.Any(x => x.Key.ProfileId == profile.ProfileId))
        {
            _visualProfiles.Add(profile, _visualProfiles.Count == 0 || isLeader);
        }
        FikaBackendUtils.AddPartyMembers(_visualProfiles);
        packet.Profiles = _visualProfiles;
        SendData(ref packet, DeliveryMethod.ReliableOrdered);

        var clientConnected = new ClientConnectedPacket(profile.Info.MainProfileNickname);
        if (!FikaBackendUtils.IsHeadless)
        {
            clientConnected.Execute();
        }

        SendGenericPacket(in clientConnected, DeliveryMethod.ReliableOrdered, true);

        peer.Tag = profile.Info.MainProfileNickname;
        peer.ProfileId = profile.ProfileId;
    }

    private void RemoveVisualProfile(string profileId)
    {
        foreach ((var profile, _) in _visualProfiles)
        {
            if (profile.ProfileId == profileId)
            {
                _visualProfiles.Remove(profile);
                break;
            }
        }

        FikaBackendUtils.AddPartyMembers(_visualProfiles);
        LoadingProfilePacket packet = new()
        {
            Profiles = _visualProfiles
        };
        SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private void OnBotStatePacketReceived(BotStatePacket packet, NetPeer peer)
    {
        switch (packet.Type)
        {
            case BotStatePacket.EStateType.LoadBot:
                {
                    var fikaGame = FikaGlobals.FikaGame;
                    if (fikaGame != null)
                    {
                        (fikaGame.GameController as HostGameController).IncreaseLoadedPlayers(packet.NetId);
                    }
                }
                break;
            case BotStatePacket.EStateType.DisposeBot:
            case BotStatePacket.EStateType.EnableBot:
            case BotStatePacket.EStateType.DisableBot:
            default:
                break;
        }
    }

    private void OnTransitInteractPacketReceived(TransitInteractPacket packet, NetPeer peer)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            var transitController = Singleton<GameWorld>.Instance.TransitController;
            if (transitController != null)
            {
                transitController.InteractWithTransit(playerToApply, packet.Data);
            }
        }
    }

    private void OnSyncTransitControllersPacketReceived(SyncTransitControllersPacket packet, NetPeer peer)
    {
        var transitController = Singleton<GameWorld>.Instance.TransitController;
        if (transitController != null)
        {
            transitController.summonedTransits[packet.ProfileId] = new(packet.RaidId, packet.Count, packet.Maps, packet.Events);
            return;
        }

        _logger.LogError("OnSyncTransitControllersPacketReceived: TransitController was null!");
    }

    private void OnBTRInteractionPacketReceived(BTRInteractionPacket packet, NetPeer peer)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld.BtrController != null && gameWorld.BtrController.BtrVehicle != null)
            {
                var status = gameWorld.BtrController.BtrVehicle.InteractInternal(playerToApply, packet.Data);
                BTRInteractionPacket response = new(packet.NetId)
                {
                    IsResponse = true,
                    Status = status,
                    Data = packet.Data
                };

                SendData(ref response, DeliveryMethod.ReliableOrdered);
            }
        }
    }

    private void OnResyncInventoryIdPacketReceived(ResyncInventoryIdPacket packet, NetPeer peer)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            if (playerToApply is ObservedPlayer observedPlayer)
            {
                if (observedPlayer.InventoryController is ObservedInventoryController observedController)
                {
                    observedController.SetNewID(packet.MongoId);
                }
            }
        }
    }

    private void OnReconnectPacketReceived(ReconnectPacket packet, NetPeer peer)
    {
        if (packet.IsRequest)
        {
            if (packet.InitialRequest)
            {
                FikaGlobals.DisplayMessage(LocaleUtils.RECONNECT_REQUESTED.Localized(),
                    iconType: EFT.Communications.ENotificationIconType.Alert);
                foreach (var player in _coopHandler.HumanPlayers)
                {
                    if (player.ProfileId == packet.ProfileId && player is ObservedPlayer observedPlayer)
                    {
#if DEBUG
                        _logger.LogInfo($"Found player to send back: {observedPlayer.Profile.GetCorrectedNickname()}");
#endif
                        ObservedInventoryController.ClearActiveEvents(observedPlayer.InventoryController);
                        // The rejoined player spawns with empty hands. Otherwise its drop packet starts a holster here that never finishes and blocks the weapon
                        observedPlayer.SpawnHandsController(EHandsControllerType.Empty, default, false);
                        // The other clients would keep showing the weapon it held before the drop
                        ProceedPacket emptyHands = new(default, default, 0f, 0, EProceedType.EmptyHands, false);
                        SendPlayerPacket(in emptyHands, observedPlayer.NetId, DeliveryMethod.ReliableOrdered, peerToIgnore: peer);

                        ReconnectPacket ownCharacterPacket = new()
                        {
                            Type = EReconnectDataType.OwnCharacter,
                            Profile = observedPlayer.Profile,
                            ProfileHealthClass = observedPlayer.NetworkHealthController.Store(),
                            PlayerPosition = observedPlayer.Position,
                            PlayerRotation = observedPlayer.Rotation
                        };

                        SendDataToPeer(ref ownCharacterPacket, DeliveryMethod.ReliableOrdered, peer);

                        // Sent with the character because the client applies them when its player starts its session
                        if (_sessionStats.TryGetValue(packet.ProfileId, out var sessionStats))
                        {
                            ReconnectPacket sessionStatsPacket = new()
                            {
                                Type = EReconnectDataType.SessionStats,
                                SessionStats = sessionStats
                            };

                            SendDataToPeer(ref sessionStatsPacket, DeliveryMethod.ReliableOrdered, peer);
                        }

                        // Sent with the character because the client gives them back before its quest loot spawns
                        if (observedPlayer.QuestController is ObservedQuestController questController && questController.HeldQuestItems != null)
                        {
                            ReconnectPacket questItemsPacket = new()
                            {
                                Type = EReconnectDataType.QuestItems,
                                QuestItems = questController.HeldQuestItems
                            };

                            SendDataToPeer(ref questItemsPacket, DeliveryMethod.ReliableOrdered, peer);
                        }

                        break;
                    }
                }

                return;
            }

            var gameWorld = Singleton<GameWorld>.Instance;
            var grenades = gameWorld.Grenades.GetValuesEnumerator();
            List<SmokeGrenadeNetworkData> smokeData = [];
            foreach (var item in grenades)
            {
                if (item is SmokeGrenade smokeGrenade)
                {
                    smokeData.Add(smokeGrenade.NetworkData);
                }
            }

            if (smokeData.Count > 0)
            {
                ReconnectPacket throwablePacket = new()
                {
                    Type = EReconnectDataType.Throwable,
                    ThrowableData = smokeData
                };

                SendDataToPeer(ref throwablePacket, DeliveryMethod.ReliableOrdered, peer);
            }

            // Tripwires and airdrops are only sent when they appear, and an airdrop crate has to exist before its door state below
            SendSyncObjectsToPeer(peer);

            List<WorldInteractiveObject.InteractiveObjectStatusInfo> interactivesData = [];
            foreach (var interactiveObject in gameWorld.World._interactableObjectsForNetSync)
            {
                if ((interactiveObject.DoorState != interactiveObject.InitialDoorState
                    && interactiveObject.DoorState != EDoorState.Interacting)
                    || (interactiveObject is Door door && door.IsBroken))
                {
                    interactivesData.Add(interactiveObject.GetStatusInfo(true));
                }
            }

            if (interactivesData.Count > 0)
            {
                ReconnectPacket interactivePacket = new()
                {
                    Type = EReconnectDataType.Interactives,
                    InteractivesData = interactivesData
                };

                SendDataToPeer(ref interactivePacket, DeliveryMethod.ReliableOrdered, peer);
            }

            var lampControllers = LocationScene.GetAllObjects<LampController>(false);
            Dictionary<int, byte> lampStates = [];
            foreach (var controller in lampControllers)
            {
                if (controller.NetId != 0)
                {
                    lampStates[controller.NetId] = (byte)controller.LampState;
                }
            }

            if (lampStates.Count > 0)
            {
                ReconnectPacket lampPacket = new()
                {
                    Type = EReconnectDataType.LampControllers,
                    LampStates = lampStates
                };

                SendDataToPeer(ref lampPacket, DeliveryMethod.ReliableOrdered, peer);
            }

            var windows = gameWorld.Windows.GetValuesEnumerator();
            Dictionary<int, Vector3> windowData = [];
            foreach (var window in windows)
            {
                if (window.AvailableToSync && window.IsDamaged)
                {
                    windowData.Add(window.NetId, window.FirstHitPosition.Value);
                }
            }

            if (windowData.Count > 0)
            {
                ReconnectPacket windowPacket = new()
                {
                    Type = EReconnectDataType.Windows,
                    WindowBreakerStates = windowData
                };

                SendDataToPeer(ref windowPacket, DeliveryMethod.ReliableOrdered, peer);
            }

            foreach (var player in _coopHandler.Players.Values)
            {
                if (player.ProfileId == packet.ProfileId)
                {
                    continue;
                }

                var playerInfoPacket = new PlayerInfoPacket()
                {
                    Profile = player.Profile,
                    ControllerId = player.InventoryController.CurrentId,
                    FirstOperationId = player.InventoryController.NextOperationId
                };

                if (player.ActiveHealthController != null)
                {
                    playerInfoPacket.HealthByteArray = player.ActiveHealthController.SerializeState();
                }
                else if (player is ObservedPlayer observedPlayer)
                {
                    playerInfoPacket.HealthByteArray = observedPlayer.NetworkHealthController.Store().SerializeHealthInfo();
                }

                if (player.HandsController != null)
                {
                    playerInfoPacket.ControllerType = HandsControllerTypeConvert.FromController(player.HandsController);
                    playerInfoPacket.ItemId = player.HandsController.Item.Id;
                    playerInfoPacket.IsStationary = player.MovementContext.IsStationaryWeaponInHands;
                }

                var corpseTransforms = SendCharacterPacket.CaptureCorpse(player, out var corpseSettled);
                var characterPacket = new SendCharacterPacket(playerInfoPacket, player.HealthController.IsAlive,
                    player.IsAI, player.Position, player.NetId, corpseTransforms, corpseSettled);

                SendGenericPacketToPeer(in characterPacket, DeliveryMethod.ReliableOrdered, peer);
            }

            StashesPacket stashesPacket = new();
            if (gameWorld.BtrController != null)
            {
                stashesPacket.HasBTR = true;
                var length = gameWorld.BtrController.TransferItemsController._transferContainers.Count;
                stashesPacket.BTRStashes = new Stash[length];
                for (var i = 0; i < length; i++)
                {
                    stashesPacket.BTRStashes[i] = gameWorld.BtrController.TransferItemsController._transferContainers[i];
                }
            }

            if (gameWorld.TransitController != null)
            {
                stashesPacket.HasTransit = true;
                var length = gameWorld.TransitController.TransferItemsController._transferContainers.Count;
                stashesPacket.TransitStashes = new Stash[length];
                for (var i = 0; i < length; i++)
                {
                    stashesPacket.TransitStashes[i] = gameWorld.TransitController.TransferItemsController._transferContainers[i];
                }
            }

            SendDataToPeer(ref stashesPacket, DeliveryMethod.ReliableOrdered, peer);

            foreach (var player in _coopHandler.HumanPlayers)
            {
                if (player.ProfileId == packet.ProfileId && player is ObservedPlayer observedPlayer && observedPlayer.QuestController is ObservedQuestController questController)
                {
                    if (questController.TryGetReconnectQuestSyncPackets(out var packets))
                    {
                        ReconnectPacket questSyncPacket = new()
                        {
                            Type = EReconnectDataType.Quests,
                            QuestSyncPackets = packets
                        };

#if DEBUG
                        _logger.LogInfo($"Sending {packets.Count} quest sync packets back to reconnecting client {observedPlayer.Profile.GetCorrectedNickname()}");
#endif

                        SendDataToPeer(ref questSyncPacket, DeliveryMethod.ReliableOrdered, peer);
                    }

                    break;
                }
            }

            if (FikaGlobals.FikaGame?.GameController is HostGameController hostGameController)
            {
                hostGameController.SendBtrSpawn(peer);
            }

            ReconnectPacket finishPacket = new()
            {
                Type = EReconnectDataType.Finished
            };

            SendDataToPeer(ref finishPacket, DeliveryMethod.ReliableOrdered, peer);
        }
    }

    private void OnWorldLootPacketReceived(WorldLootPacket packet, NetPeer peer)
    {
        var fikaGame = FikaGlobals.FikaGame;
        var location = fikaGame?.GameController.Location;
        if (location == null || !string.Equals(location.Id, packet.LocationId, StringComparison.OrdinalIgnoreCase)
            || !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance.LootList.Count == 0)
        {
            return;
        }

        WorldLootPacket response = new()
        {
            LocationId = location.Id,
            Data = (fikaGame.GameController as HostGameController).GetHostLootItems()
        };

        SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
    }

    private void OnInteractableInitPacketReceived(InteractableInitPacket packet, NetPeer peer)
    {
        if (packet.IsRequest)
        {
            if (Singleton<GameWorld>.Instantiated)
            {
                var world = Singleton<GameWorld>.Instance.World;
                if (world.Interactables != null)
                {
                    Dictionary<string, int> interactables = [];
                    foreach (var interactable in world.Interactables)
                    {
                        interactables[interactable.Key] = interactable.Value;
                    }

                    InteractableInitPacket response = new(false)
                    {
                        Interactables = interactables
                    };

                    SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
                }
            }
        }
    }

    private void OnQuestTemplatesPacketReceived(QuestTemplatesPacket packet, NetPeer peer)
    {
        QuestTemplateSync.Receive(packet);
        SendData(ref packet, DeliveryMethod.ReliableOrdered, peer);

        foreach ((var netId, var data) in QuestTemplateSync.Templates)
        {
            if (netId == packet.NetId)
            {
                continue;
            }

            QuestTemplatesPacket existing = new()
            {
                NetId = netId,
                Data = data
            };
            SendDataToPeer(ref existing, DeliveryMethod.ReliableOrdered, peer);
        }
    }

    private void OnFinalMissionPacketReceived(FinalMissionPacket packet, NetPeer peer)
    {
        FikaFinalMissionDirector.Instance?.OnPacketReceived(packet);
    }

    private void OnPasscodeInitPacketReceived(PasscodeInitPacket packet, NetPeer peer)
    {
        if (!packet.IsRequest)
        {
            return;
        }

        if (Singleton<GameWorld>.Instance.PasscodeController is not FikaHostPasscodeController controller)
        {
            _logger.LogError("Received a passcode init request but there was no PasscodeController");
            return;
        }

        PasscodeInitPacket response = new(false)
        {
            Hints = controller.GetHints()
        };

        SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
    }

    private void OnPasscodeAttemptPacketReceived(PasscodeAttemptPacket packet, NetPeer peer)
    {
        if (Singleton<GameWorld>.Instance.PasscodeController is FikaHostPasscodeController controller)
        {
            controller.HandleAttempt(packet);
            return;
        }

        _logger.LogError("Received a passcode attempt but there was no PasscodeController");
    }

    private void OnQuestDropItemPacketReceived(QuestDropItemPacket packet, NetPeer peer)
    {
        if (_hostPlayer == null)
        {
            return;
        }

        if (_hostPlayer.HealthController.IsAlive)
        {
            if (_hostPlayer.QuestController is ClientSharedQuestController sharedQuestController)
            {
                sharedQuestController.ReceiveQuestDropItemPacket(packet);
            }
        }
    }

    private void OnQuestItemPacketReceived(QuestItemPacket packet, NetPeer peer)
    {
        if (_hostPlayer == null)
        {
            return;
        }

        if (_hostPlayer.HealthController.IsAlive)
        {
            if (_hostPlayer.QuestController is ClientSharedQuestController sharedQuestController)
            {
                sharedQuestController.ReceiveQuestItemPacket(packet);
            }
        }
    }

    private void OnQuestConditionPacketReceived(QuestConditionPacket packet, NetPeer peer)
    {
        if (_hostPlayer == null)
        {
            return;
        }

        if (_hostPlayer.HealthController.IsAlive)
        {
            if (_hostPlayer.QuestController is ClientSharedQuestController sharedQuestController)
            {
                sharedQuestController.ReceiveQuestPacket(packet);
            }
        }
    }

    private void OnQuestRelayPacketReceived(QuestRelayPacket packet, NetPeer peer)
    {
        if (_hostPlayer == null)
        {
            return;
        }

        if (_hostPlayer.HealthController.IsAlive && _hostPlayer.QuestController is ClientSharedQuestController sharedQuestController)
        {
            sharedQuestController.ReceiveQuestRelayPacket(packet);
        }
    }

    private void OnTextMessagePacketReceived(TextMessagePacket packet, NetPeer peer)
    {
        _logger.LogInfo($"Received message from: {packet.Nickname}, Message: {packet.Message}");

        if (_fikaChat != null)
        {
            _fikaChat.AddMessage(new(packet.Nickname, packet.Message), true);
            _fikaChat.OpenChat(true);
        }
    }

    private void OnInformationPacketReceived(InformationPacket packet, NetPeer peer)
    {
        ReadyClients += packet.ReadyPlayers;
        if (packet.RequestStart)
        {
            StartRequested = true;
        }

        var gameExists = _coopHandler != null && _coopHandler.LocalGameInstance != null;

        InformationPacket respondPackage = new()
        {
            RaidStarted = gameExists && FikaGlobals.FikaGame.GameController.RaidStarted,
            StartRequested = StartRequested,
            ReadyPlayers = ReadyClients,
            HostReady = HostReady,
            HostLoaded = RaidInitialized,
            HostReceivedLocation = LocationReceived,
            AmountOfPeers = _netServer.ConnectedPeersCount + 1
        };

        if (gameExists && HostReady)
        {
            respondPackage.GameTime = _gameStartTime.Value;
            var gameTimer = _coopHandler.LocalGameInstance.GameController.GameInstance.GameTimer;
            respondPackage.SessionTime = (gameTimer.SessionTime.Value).ToManaged();
            respondPackage.GameDateTime = (FikaGlobals.FikaGame.GameController as HostGameController).GameDateTime;
        }

        if (packet.RemoteNetId != 0 && _coopHandler.Players.TryGetValue(packet.RemoteNetId, out var player))
        {
            peer.Player = player;
        }

        SendData(ref respondPackage, DeliveryMethod.ReliableOrdered);
    }

    private void OnInventoryPacketReceived(in InventoryPacket packet, NetPeer peer)
    {
        if (_coopHandler.Players.TryGetValue(packet.NetId, out var playerToApply))
        {
            try
            {
                if (playerToApply.InventoryController is IOperationHandler inventoryController)
                {
                    var result = inventoryController.CreateOperationFromDescriptor(packet.Descriptor);
#if DEBUG
                    if (result.Succeeded)
                    {
                        ConsoleScreen.Log($"Received InvOperation: {result.Value.GetType().Name}, Id: {result.Value.Id}");
                    }

                    if (_rejectInventoryOperations)
                    {
                        _logger.LogError("OnInventoryPacketReceived::Rejected automatically");
                        var rejectPacket = new OperationCallbackPacket(packet.NetId, packet.CallbackId, EOperationStatus.Failed, "Automatic rejection");
                        SendGenericPacketToPeer(in rejectPacket, DeliveryMethod.ReliableOrdered, peer);
                        return;
                    }
#endif

                    if (result.Failed)
                    {
                        _logger.LogError($"ItemControllerExecutePacket::Unable to process {packet.Descriptor.GetIl2CppType().Name} from netId {packet.NetId} ({playerToApply.Profile?.Nickname}), error: {result.Error}");
                        var errorPacket = new OperationCallbackPacket(packet.NetId, packet.CallbackId, EOperationStatus.Failed, result.Error.ToString());
                        SendGenericPacketToPeer(in errorPacket, DeliveryMethod.ReliableOrdered, peer);

                        ResyncInventoryIdPacket resyncPacket = new(playerToApply.NetId);
                        SendDataToPeer(ref resyncPacket, DeliveryMethod.ReliableOrdered, peer);
                        return;
                    }

                    var handler = _inventoryOperationHandlerPool.Get();
                    handler.Set(result, packet.CallbackId, packet.NetId, peer, this);
                    var startCallbackPacket = new OperationCallbackPacket(packet.NetId, packet.CallbackId, EOperationStatus.Started);
                    SendGenericPacketToPeer(in startCallbackPacket, DeliveryMethod.ReliableOrdered, peer);

                    SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true, peer);
                    handler.OperationResult.Value.Execute(handler.HandleResultDelegate);
                }
                else
                {
                    throw new InvalidTypeException($"Inventory controller was not of type {nameof(IOperationHandler)}!");
                }
            }
            catch (Exception exception)
            {
                _logger.LogError($"ItemControllerExecutePacket::Exception thrown: {exception}");
                var errorPacket = new OperationCallbackPacket(packet.NetId, packet.CallbackId, EOperationStatus.Failed, exception.Message);
                SendGenericPacketToPeer(in errorPacket, DeliveryMethod.ReliableOrdered, peer);

                ResyncInventoryIdPacket resyncPacket = new(playerToApply.NetId);
                SendDataToPeer(ref resyncPacket, DeliveryMethod.ReliableOrdered, peer);
            }
        }
        else
        {
            // The client keeps the item busy until it hears back
            _logger.LogError($"OnInventoryPacketReceived: no player with netId {packet.NetId}, rejecting operation {packet.CallbackId}");
            var missingPacket = new OperationCallbackPacket(packet.NetId, packet.CallbackId, EOperationStatus.Failed, $"Host has no player with netId {packet.NetId}");
            SendGenericPacketToPeer(in missingPacket, DeliveryMethod.ReliableOrdered, peer);
        }
    }
}