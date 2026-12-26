// © 2026 Lacyway All Rights Reserved

using BepInEx.Logging;
using Comfort.Common;
using Dissonance;
using Dissonance.Integrations.MirrorIgnorance;
using Diz.Utils;
using EFT;
using EFT.Airdrop;
using EFT.Communications;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Settings;
using EFT.SynchronizableObjects;
using EFT.Vehicle;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.HostClasses;
using Fika.Core.Main.Patches.VOIP;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking.Http;
using Fika.Core.Networking.Packets;
using Fika.Core.Networking.Packets.Backend;
using static Fika.Core.Networking.Packets.World.RequestSubPackets;
using Fika.Core.Networking.VOIP;
using Fika.Core.UI.Custom;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
#if DEBUG
using Fika.Core.Networking.Packets.Debug;
# endif
using static Fika.Core.Networking.NetworkUtils;
using Fika.Core.Networking.Packets.Player;
using Fika.Core.Networking.Packets.World;
using Fika.Core.Networking.Packets.FirearmController;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.Networking.Pooling;
using Fika.Core.Networking.Open.Nat;
using Fika.Core.Networking.Open.Nat.Enums;
using Fika.Core.Networking.Models;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Fika.Core.Networking.Snapshotting;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using InteractionPacket = Fika.Core.Networking.Packets.Player.Common.SubPackets.InteractionPacket;
using MountingPacket = Fika.Core.Networking.Packets.Player.Common.SubPackets.MountingPacket;
using Fika.Core.Networking.Packets.FirearmController.SubPackets;
using RollCylinderPacket = Fika.Core.Networking.Packets.FirearmController.SubPackets.RollCylinderPacket;
using ReloadMagPacket = Fika.Core.Networking.Packets.FirearmController.SubPackets.ReloadMagPacket;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Networking;

/// <summary>
/// Server used to synchronize all <see cref="FikaClient"/>s
/// </summary>
public sealed partial class FikaServer : MonoBehaviour, INetEventListener, INatPunchListener, IAirdropDataSender, IFikaNetworkManager
{
    public FikaServer(IntPtr pointer) : base(pointer)
    {
    }

    public int ReadyClients;
    /// <summary>
    /// The clients that are counted in <see cref="ReadyClients"/>
    /// </summary>
    public readonly HashSet<NetPeer> ReadyPeers = [];
    public DateTime TimeSinceLastPeerDisconnected;
    public bool HasHadPeer;
    public bool StartRequested;
    public bool RaidInitialized;
    public bool HostReady;
    public bool LocationReceived;
    public FikaHostWorld FikaHostWorld { get; set; }
    public bool Started
    {
        get
        {
            return _netServer?.IsRunning == true;
        }
    }
    public DateTime? GameStartTime
    {
        get
        {
            if (_gameStartTime == null)
            {
                _gameStartTime = (DateTimeExtensions.UtcNow).ToManaged();
            }
            return _gameStartTime;
        }
        set
        {
            _gameStartTime = value;
        }
    }
    public NetManager NetServer
    {
        get
        {
            return _netServer;
        }
    }

    public int SendRate
    {
        get
        {
            return _sendRate;
        }
    }
    public CoopHandler CoopHandler
    {
        get
        {
            return _coopHandler;
        }
        set
        {
            _coopHandler = value;
        }
    }
    public Stash TemporaryStash { get; set; }
    public bool StrictInventorySync { get; set; }
    /// <summary>
    /// Max MTU used for <see cref="DeliveryMethod.Unreliable"/> batching
    /// </summary>
    public int MaxMTU { get; private set; }

    public int NetId { get; set; }
    public ESideType RaidSide { get; set; }
    public bool AllowVOIP { get; set; }
    public List<ObservedPlayer> ObservedPlayers { get; set; }
    public int PlayerAmount { get; set; }

    /// <summary>
    /// The battle pass documents spawned for each player, keyed by netId. A player only gets one allowance per
    /// raid, so a reconnecting client is sent what it already had instead of a fresh roll
    /// </summary>
    public Dictionary<int, BattlePassDocumentsRequest> BattlePassDocuments { get; } = [];

    /// <summary>
    ///     Document spots in the order every player gets them when the server syncs battle pass documents
    /// </summary>
    public List<int> BattlePassDocumentOrder { get; } = [];

    private int _sendRate;
    private NetPacketProcessor _packetProcessor;
    private FikaPlayer _hostPlayer;
    private string _externalIp;
    private NetManager _netServer;
    private DateTime? _gameStartTime;
    private NetDataWriter _dataWriter;
    private ushort _port;
    private CoopHandler _coopHandler;
    private readonly WorkedObjects<(byte State, bool IsBroken)> _workedObjects = new();
    private ManualLogSource _logger;
    private int _currentNetId;
    private FikaChatUIScript _fikaChat;
    private RaidAdminUIScript _raidAdminUIScript;
    private CancellationTokenSource _cts;
    private float _statisticsCounter;
    private float _sendThreshold;
    private Dictionary<Profile, bool> _visualProfiles;
    private Dictionary<string, int> _cachedConnections;
    private DateTime _startTime;
    private InventoryOperationHandlerPool _inventoryOperationHandlerPool;

    internal FikaVOIPServer VOIPServer { get; set; }
    internal FikaVOIPClient VOIPClient { get; set; }

#if DEBUG
    private bool _rejectInventoryOperations;
    private bool _rejectProceedOperations;
#endif

    public async Task Init()
    {
        _netServer = new(this)
        {
            BroadcastReceiveEnabled = true,
            UnconnectedMessagesEnabled = true,
            UpdateTime = 50,
            AutoRecycle = true,
            IPv6Enabled = true,
            DisconnectTimeout = FikaPlugin.Instance.Settings.ConnectionTimeout.Value * 1000,
            EnableStatistics = true,
            NatPunchEnabled = true,
            ChannelsCount = 2,
            UseNativeSockets = NativeSocket.IsSupported
        };

        AllowVOIP = FikaPlugin.Instance.Settings.AllowVOIP.Value;

        _packetProcessor = new();
        _dataWriter = new();
        _externalIp = NetUtils.GetLocalIp(LocalAddrType.IPv4);
        _statisticsCounter = 0f;
        _sendThreshold = 2f;
        _cachedConnections = [];
        _logger = Logger.CreateLogSource("Fika.Server");
        _startTime = DateTime.Now;
        _inventoryOperationHandlerPool = new InventoryOperationHandlerPool(8, InventoryOperationHandler.CreateInstance);
        BotInventoryOperationHandlerPool.Create();
        ObservedPlayers = [];
        PlayerAmount = 1;
        StrictInventorySync = FikaPlugin.Instance.Settings.StrictInventorySync.Value;

        ReadyClients = 0;

        TemporaryStash = Singleton<ItemFactory>.Instance.CreateFakeStash(new Il2CppSystem.Nullable<MongoID>());

        MaxMTU = NetConstants.PossibleMtu[0] - NetConstants.HeaderSize; // we assume minimum MTU + unreliable header size

        TimeSinceLastPeerDisconnected = DateTime.Now.AddDays(1);

        _visualProfiles = [];
        if (!FikaBackendUtils.IsHeadless)
        {
            var ownProfile = FikaGlobals.GetLiteProfile(FikaBackendUtils.IsScav);
            if (ownProfile != null)
            {
                _visualProfiles.Add(ownProfile, true);
            }
            else
            {
                _logger.LogError("Init: Own profile was null!");
            }
        }

        _sendRate = FikaPlugin.Instance.Settings.SendRate.Value.ToNumber();
        _logger.LogInfo($"Starting server with SendRate: {_sendRate}");
        _port = FikaPlugin.Instance.Settings.UDPPort.Value;

        NetworkGameSession.Rtt = 0;
        NetworkGameSession.LossPercent = 0;

        _currentNetId = 2;
        NetId = 1;

        await RegisterPacketsAndTypes();
        var pmcName = FikaBackendUtils.IsHeadless ? "Headless" : FikaBackendUtils.PMCName;
        LoadingScreenUI.Instance.AddPlayer(NetId, pmcName);

#if DEBUG
        AddDebugPackets();
#endif            
        await NetManagerUtils.CreateCoopHandler();

        var portMapped = false;

        if (FikaPlugin.Instance.Settings.UseUPnP.Value)
        {
            try
            {
                NatDiscoverer discoverer = new();
                CancellationTokenSource cts = new(10000);
                var device = await discoverer.DiscoverDeviceAsync(PortMapper.Upnp | PortMapper.Pmp, cts);
                var extIp = await device.GetExternalIPAsync();
                _externalIp = extIp.MapToIPv4().ToString();

                await device.CreatePortMapAsync(new Mapping(Protocol.Udp, _port, _port, 300, "Fika UDP"));

                _logger.LogInfo("Port Mapping Succeeded");
                portMapped = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Port Mapping Failed: {ex.Message}");
            }
        }
        else if (FikaPlugin.Instance.Settings.ForceIP.Value != "")
        {
            _externalIp = FikaPlugin.Instance.Settings.ForceIP.Value;
        }
        else
        {
            if (FikaPlugin.Instance.WanIP == null)
            {
                FikaGlobals.DisplayMessage("No WAN IP could be found, external players will not be able to join",
                    iconType: ENotificationIconType.Alert, textColor: Color.red);
            }

            _externalIp = FikaPlugin.Instance.WanIP.ToString();
        }

        var useNATPunching = !portMapped && FikaPlugin.Instance.Settings.UseNATPunching.Value &&
            (FikaPlugin.Instance.NatPunchServerEnable || FikaPlugin.Instance.Settings.UseFikaNATPunchServer.Value);

        if (useNATPunching)
        {
            _logger.LogInfo("NAT Punching Enabled");

            _netServer.NatPunchModule.UnsyncedEvents = true;
            _netServer.NatPunchModule.Init(this);
            _netServer.Start();

            _cts = new CancellationTokenSource();

            var natPunchServerIP = FikaPlugin.Instance.NatPunchServerIP;
            var natPunchServerPort = FikaPlugin.Instance.NatPunchServerPort;

            if (FikaPlugin.Instance.Settings.UseFikaNATPunchServer.Value)
            {
                natPunchServerIP = FikaPlugin.FikaNATPunchMasterServer;
                natPunchServerPort = FikaPlugin.FikaNATPunchMasterPort;
            }

            var token = $"Server:{FikaBackendUtils.ServerGuid}";
            var natIntroduceTask = Task.Run(() => NatIntroduceTask(natPunchServerIP, natPunchServerPort, token, _cts.Token));
        }
        else
        {
            if (FikaPlugin.Instance.Settings.ForceBindIP.Value != "Disabled")
            {
                if (!IPAddress.TryParse(FikaPlugin.Instance.Settings.ForceBindIP.Value, out var bindAddress))
                {
                    var error = $"{FikaPlugin.Instance.Settings.ForceBindIP.Value} could not be parsed into a valid IP, raid will not start";
                    NotificationManager.DisplayWarningNotification(
                        error,
                        ENotificationDurationType.Long);

                    throw new ParseException(error);
                }

                switch (bindAddress.AddressFamily)
                {
                    case AddressFamily.InterNetwork: // IPv4
                        _logger.LogInfo("Hosting on IPv4");
                        _netServer.Start(bindAddress, IPAddress.IPv6Any, _port);
                        break;
                    case AddressFamily.InterNetworkV6: // IPv6
                        _logger.LogInfo("Hosting on IPv4");
                        _netServer.Start(IPAddress.Any, bindAddress, _port);
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported address family: {bindAddress.AddressFamily}");
                }
            }
            else
            {
                _netServer.Start(_port);
            }
        }

        _logger.LogInfo("Started Fika Server");

        FikaGlobals.DisplayMessage(string.Format(LocaleUtils.SERVER_STARTED.Localized(), _port),
            ENotificationDurationType.Default, ENotificationIconType.EntryPoint);

        List<string> ipAddresses = [_externalIp];
        for (var i = 0; i < FikaPlugin.Instance.LocalIPs.Length; i++)
        {
            var ip = FikaPlugin.Instance.LocalIPs[i];
            if (ValidateIP(ip) && !ipAddresses.Contains(ip))
            {
                ipAddresses.Add(ip);
            }
        }

        if (ipAddresses.Count < 1)
        {
            ipAddresses = [_externalIp, ""];
            FikaGlobals.DisplayMessage(LocaleUtils.NO_VALID_IP.Localized(),
                iconType: ENotificationIconType.Alert);
        }

        SetHostRequest body = new([.. ipAddresses], _port, useNATPunching,
            FikaPlugin.Instance.Settings.UseFikaNATPunchServer.Value, FikaBackendUtils.IsHeadless);
        FikaRequestHandler.UpdateSetHost(body);

        if (!FikaBackendUtils.IsHeadless)
        {
            _raidAdminUIScript = RaidAdminUIScript.Create(this, _netServer);
        }
    }

    public async Task InitializeVOIP()
    {
        var voipHandler = FikaGlobals.VOIPHandler;
        var controller = Singleton<SettingsManager>.Instance.Sound.Controller;
        if (voipHandler.MicrophoneChecked && !FikaBackendUtils.IsHeadless)
        {
            controller.ResetVoipDisabledReason();
            DissonanceComms.ClientPlayerId = FikaGlobals.GetProfile(RaidSide == ESideType.Savage).ProfileId;
            await AssetsManagerExtension.LoadScene(EFT.Assets.Manager,
                Scenes.DissonanceSetupScene, UnityEngine.SceneManagement.LoadSceneMode.Additive);

            MirrorIgnoranceCommsNetwork mirrorCommsNetwork;
            do
            {
                mirrorCommsNetwork = FindObjectOfType<MirrorIgnoranceCommsNetwork>();
                await Task.Yield();
            } while (mirrorCommsNetwork == null);

            var gameObj = mirrorCommsNetwork.gameObject;
            gameObj.AddComponent<FikaCommsNetwork>();
            Destroy(mirrorCommsNetwork);

            DissonanceComms_Start_Patch.IsReady = true;
            var dissonance = gameObj.GetComponent<DissonanceComms>();
            dissonance.Initialize();
        }
        else if (FikaBackendUtils.IsHeadless)
        {
            await AssetsManagerExtension.LoadScene(EFT.Assets.Manager,
                Scenes.DissonanceSetupScene, UnityEngine.SceneManagement.LoadSceneMode.Additive);

            MirrorIgnoranceCommsNetwork mirrorCommsNetwork;
            do
            {
                mirrorCommsNetwork = FindObjectOfType<MirrorIgnoranceCommsNetwork>();
                await Task.Yield();
            } while (mirrorCommsNetwork == null);

            var gameObj = mirrorCommsNetwork.gameObject;
            gameObj.AddComponent<FikaCommsNetwork>();
            Destroy(mirrorCommsNetwork);

            DissonanceComms_Start_Patch.IsReady = true;
            var dissonance = gameObj.GetComponent<DissonanceComms>();
            dissonance.Initialize();
        }
        else
        {
            controller.VoipDisabledByInitializationFail();
        }

        if (!FikaBackendUtils.IsHeadless)
        {
            do
            {
                await Task.Yield();
            } while (VOIPServer == null && VOIPClient == null);
        }
        else
        {
            do
            {
                await Task.Yield();
            } while (VOIPServer == null);
        }

        return;
    }

    private Task RegisterPacketsAndTypes()
    {
        RegisterCustomType(FikaSerializationExtensions.PutRagdollStruct, FikaSerializationExtensions.GetRagdollStruct);
        RegisterCustomType(FikaSerializationExtensions.PutArtilleryStruct, FikaSerializationExtensions.GetArtilleryStruct);
        RegisterCustomType(FikaSerializationExtensions.PutGrenadeStruct, FikaSerializationExtensions.GetGrenadeStruct);
        RegisterCustomType(FikaSerializationExtensions.PutAirplaneDataPacketStruct, FikaSerializationExtensions.GetAirplaneDataPacketStruct);
        RegisterCustomType(FikaSerializationExtensions.PutLootSyncStruct, FikaSerializationExtensions.GetLootSyncStruct);

        RegisterPacket<InformationPacket, NetPeer>(OnInformationPacketReceived);
        RegisterPacket<TextMessagePacket, NetPeer>(OnTextMessagePacketReceived);
        RegisterPacket<QuestConditionPacket, NetPeer>(OnQuestConditionPacketReceived);
        RegisterPacket<QuestRelayPacket, NetPeer>(OnQuestRelayPacketReceived);
        RegisterPacket<QuestItemPacket, NetPeer>(OnQuestItemPacketReceived);
        RegisterPacket<QuestDropItemPacket, NetPeer>(OnQuestDropItemPacketReceived);
        RegisterPacket<InteractableInitPacket, NetPeer>(OnInteractableInitPacketReceived);
        RegisterPacket<QuestTemplatesPacket, NetPeer>(OnQuestTemplatesPacketReceived);
        RegisterPacket<PasscodeInitPacket, NetPeer>(OnPasscodeInitPacketReceived);
        RegisterPacket<FinalMissionPacket, NetPeer>(OnFinalMissionPacketReceived);
        RegisterPacket<PasscodeAttemptPacket, NetPeer>(OnPasscodeAttemptPacketReceived);
        RegisterPacket<WorldLootPacket, NetPeer>(OnWorldLootPacketReceived);
        RegisterPacket<ReconnectPacket, NetPeer>(OnReconnectPacketReceived);
        RegisterPacket<BTRInteractionPacket, NetPeer>(OnBTRInteractionPacketReceived);
        RegisterPacket<ResyncInventoryIdPacket, NetPeer>(OnResyncInventoryIdPacketReceived);
        RegisterPacket<SyncTransitControllersPacket, NetPeer>(OnSyncTransitControllersPacketReceived);
        RegisterPacket<TransitInteractPacket, NetPeer>(OnTransitInteractPacketReceived);
        RegisterPacket<BotStatePacket, NetPeer>(OnBotStatePacketReceived);
        RegisterPacket<LoadingProfilePacket, NetPeer>(OnLoadingProfilePacketReceived);
        RegisterPacket<SideEffectPacket, NetPeer>(OnSideEffectPacketReceived);
        RegisterPacket<RequestPacket, NetPeer>(OnRequestPacketReceived);
        RegisterPacket<NetworkSettingsPacket, NetPeer>(OnNetworkSettingsPacketReceived);
        RegisterPacket<InRaidQuestPacket, NetPeer>(OnInraidQuestPacketReceived);
        RegisterPacket<EventControllerInteractPacket, NetPeer>(OnEventControllerInteractPacketReceived);
        RegisterPacket<LoadingScreenPacket, NetPeer>(OnLoadingScreenPacketReceived);
        RegisterPacket<LoadingScreenPlayersPacket, NetPeer>(OnLoadingScreenPlayersPacketReceived);
        RegisterPacket<ClearSnapshotterPacket, NetPeer>(OnClearSnapshotterPacketReceived);
        RegisterPacket<ProceedRequestPacket, NetPeer>(OnProceedRequestPacketReceived);
        RegisterPacket<KnifeHitPacket, NetPeer>(OnKnifeHitPacketReceived);
        RegisterPacket<QuestSyncPacket, NetPeer>(OnQuestSyncPacketReceived);
        RegisterPacket<SessionStatsPacket, NetPeer>(OnSessionStatsPacketReceived);
        RegisterPacket<SpawnItemInInventoryPacket, NetPeer>(SpawnItemInInventoryPacketReceived);
        RegisterPacket<CutsceneSkipIntentionPacket, NetPeer>(OnCutsceneSkipIntentionPacketReceived);
        RegisterPacket<CutsceneViewCompletePacket, NetPeer>(OnCutsceneViewCompletePacketReceived);
        RegisterPacket<RallyZonePresencePacket, NetPeer>(OnRallyZonePresencePacketReceived);
        RegisterPacket<TriggerRequestPacket, NetPeer>(OnTriggerRequestPacketReceived);
        RegisterPacket<TriggerZonePresencePacket, NetPeer>(OnTriggerZonePresencePacketReceived);

        RegisterReusable<WorldPacket, NetPeer>(OnWorldPacketReceived);

        return Task.CompletedTask;
    }

#if DEBUG
    private void AddDebugPackets()
    {
        RegisterPacket<SpawnItemPacket, NetPeer>(OnSpawnItemPacketReceived);
        RegisterPacket<CommandPacket, NetPeer>(OnCommandPacketReceived);
    }
#endif

    /// <summary>
    /// Sends a player as it is now
    /// </summary>
    public void SendCharacterToPeer(FikaPlayer player, NetPeer peer)
    {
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
        else
        {
            playerInfoPacket.HealthByteArray = player.Profile.Health.SerializeHealthInfo();
        }

        if (player.HandsController != null)
        {
            playerInfoPacket.ControllerType = HandsControllerTypeConvert.FromController(player.HandsController);
            // Empty hands have a placeholder item. The receiver reports a missing one and leaves the hands as they are
            playerInfoPacket.ItemId = player.HandsController.Item?.Id;
            playerInfoPacket.IsStationary = player.MovementContext.IsStationaryWeaponInHands;
        }

        var corpseTransforms = SendCharacterPacket.CaptureCorpse(player, out var corpseSettled);
        var packet = new SendCharacterPacket(playerInfoPacket, player.HealthController.IsAlive, player.IsAI, player.Position,
            player.NetId, corpseTransforms, corpseSettled);

        SendGenericPacketToPeer(in packet, DeliveryMethod.ReliableOrdered, peer);
    }

    /// <param name="peer">The peer</param>
    /// <param name="onlyAirdrops">Only the crates and what is in them</param>
    public void SendSyncObjectsToPeer(NetPeer peer, bool onlyAirdrops = false)
    {
        var processor = Singleton<GameWorld>.Instance.SynchronizableObjectLogicProcessor;
        if (processor == null)
        {
            return;
        }

        foreach (var syncObject in processor.GetSynchronizableObjects())
        {
            if (syncObject == null || !syncObject.IsActive || (onlyAirdrops && syncObject is not AirdropSynchronizableObject))
            {
                continue;
            }

            if (syncObject is TripwireSynchronizableObject tripwire)
            {
                if (tripwire.TripwireState == ETripwireState.Inert)
                {
                    continue;
                }

                SpawnSyncObjectPacket packet = new()
                {
                    ObjectType = SynchronizableObjectType.Tripwire,
                    SubPacket = new SpawnSyncObjectSubPackets.SpawnTripwire()
                    {
                        ObjectId = tripwire.ObjectId,
                        IsStatic = tripwire.IsStatic,
                        GrenadeTemplate = tripwire.GrenadeTemplateId,
                        GrenadeId = tripwire.GrenadeItemId,
                        PlayerRaidId = tripwire.PlacerRaidId,
                        Position = tripwire.FromPosition,
                        ToPosition = tripwire.ToPosition,
                        Rotation = tripwire.transform.rotation
                    }
                };
                SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
                continue;
            }

            if (syncObject is AirdropSynchronizableObject airdrop)
            {
                var container = airdrop.GetComponentInChildren<LootableContainer>();
                var item = container != null && container.ItemOwner != null ? container.ItemOwner.RootItem : null;
                // A plane that has not dropped its crate yet sends the container data when it lands
                if (item == null)
                {
                    continue;
                }

                SpawnSyncObjectPacket packet = new()
                {
                    ObjectType = SynchronizableObjectType.AirDrop,
                    SubPacket = new SpawnSyncObjectSubPackets.SpawnAirdrop()
                    {
                        ObjectId = airdrop.ObjectId,
                        IsStatic = airdrop.IsStatic,
                        Position = airdrop.transform.position,
                        Rotation = airdrop.transform.rotation,
                        AirdropType = airdrop.AirdropType,
                        AirdropItem = item,
                        ContainerId = item.Id,
                        NetId = container.NetId,
                        ContainerState = HasSyncState(container) ? container.GetStatusInfo(true).State : (byte)EDoorState.Shut
                    }
                };
                SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
            }
        }
    }

    /// <summary>
    /// Remember that somebody worked a door, container or switch, everybody gets the state it ends in
    /// </summary>
    public void NoteWorkedObject(string interactiveId)
    {
        _workedObjects.Touch(interactiveId, Time.unscaledTime);
    }

    private void SendInteractiveStates()
    {
        var now = Time.unscaledTime;
        if (!_workedObjects.IsDue(now) || !Singleton<GameWorld>.Instantiated)
        {
            return;
        }

        var gameWorld = Singleton<GameWorld>.Instance;
        _workedObjects.Check(now, (id, abandoned) => InteractiveStates.Get(gameWorld.FindDoor(id), abandoned), (id, state) =>
        {
            InteractiveStatePacket packet = new()
            {
                Id = id,
                State = state.State,
                IsBroken = state.IsBroken
            };
            SendData(ref packet, DeliveryMethod.ReliableOrdered);
        });
    }

    /// <summary>
    /// Whether <see cref="WorldInteractiveObject.GetStatusInfo(bool)"/> can be asked. While something moves it gives the state it
    /// will end in, but some containers of the map are interacting from the start without an interaction, and it throws for those
    /// </summary>
    private static bool HasSyncState(WorldInteractiveObject interactiveObject)
    {
        return interactiveObject.DoorState != EDoorState.Interacting || interactiveObject._interaction != null;
    }

    /// <summary>
    /// A door that is being unlocked: it has no interaction to ask either, and is shut afterwards. A keycard door opens on its own
    /// </summary>
    private static bool IsBeingUnlocked(WorldInteractiveObject interactiveObject)
    {
        return interactiveObject.DoorState == EDoorState.Interacting && interactiveObject._interaction == null
            && interactiveObject.InitialDoorState == EDoorState.Locked && interactiveObject is not KeycardDoor;
    }

    public void SendAirdropContainerData(EAirdropType containerType, Item item, int ObjectId)
    {
        _logger.LogInfo($"Sending airdrop details, type: {containerType}, id: {ObjectId}");
        var netId = 0;
        SynchronizableObject containerObject = null;
        var gameWorld = Singleton<GameWorld>.Instance;
        var syncObjects = gameWorld.SynchronizableObjectLogicProcessor.GetSynchronizableObjects();
        foreach (var syncObject in syncObjects)
        {
            if (syncObject.ObjectId == ObjectId)
            {
                var container = syncObject.GetComponentInChildren<LootableContainer>().gameObject.GetComponentInChildren<LootableContainer>();
                if (container != null)
                {
                    netId = container.NetId;
                    containerObject = syncObject;
                    gameWorld.RegisterWorldInteractionObject(container);
                    break;
                }
            }
        }

        if (netId == 0)
        {
            _logger.LogError("SendAirdropContainerData: Could not find NetId!");
        }

        SpawnSyncObjectPacket packet = new()
        {
            ObjectType = SynchronizableObjectType.AirDrop,
            SubPacket = new SpawnSyncObjectSubPackets.SpawnAirdrop()
            {
                ObjectId = ObjectId,
                IsStatic = false,
                Position = new(1000, 1000, 1000),
                Rotation = containerObject != null ? containerObject.transform.rotation : Quaternion.identity,
                AirdropType = containerType,
                AirdropItem = item,
                ContainerId = item.Id,
                NetId = netId
            }
        };

        SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public void SendFlareSuccessEvent(string profileId, bool canSendAirdrop)
    {
        FlareSuccessPacket packet = new(profileId, canSendAirdrop);
        SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public int PopNetId()
    {
        var netId = _currentNetId;
        _currentNetId++;

        return netId;
    }

    public void SetupGameVariables(FikaPlayer fikaPlayer)
    {
        _hostPlayer = fikaPlayer;
    }

    public void CreateFikaChat()
    {
        if (FikaPlugin.Instance.Settings.EnableChat.Value)
        {
            _fikaChat = FikaChatUIScript.Create();
        }
    }

    private void Update()
    {
        _netServer?.PollEvents();

        var networkTime = NetworkTimeSync.NetworkTime;
        for (var i = 0; i < ObservedPlayers.Count; i++)
        {
            ObservedPlayers[i].ManualStateUpdate(networkTime);
        }

        SendInteractiveStates();

        _statisticsCounter += Time.unscaledDeltaTime;
        if (_statisticsCounter > _sendThreshold)
        {
            _statisticsCounter -= _sendThreshold;
            SendStatisticsPacket();
        }

        if (!FikaBackendUtils.IsHeadless && Input.GetKeyDown(FikaPlugin.Instance.Settings.ChatKey.Value.MainKey))
        {
            if (_fikaChat != null)
            {
                _fikaChat.ToggleChat();
            }
        }
    }

    private void SendStatisticsPacket()
    {
        if (_netServer == null)
        {
            return;
        }

        var fps = Mathf.CeilToInt(1f / Time.unscaledDeltaTime);
        StatisticsPacket packet = new(fps);

        SendData(ref packet, DeliveryMethod.Unreliable);
    }

    private void OnDestroy()
    {
        _netServer?.Stop();

        if (_fikaChat != null)
        {
            Destroy(_fikaChat);
        }
        if (_raidAdminUIScript != null)
        {
            Destroy(_raidAdminUIScript);
        }

        BotInventoryOperationHandlerPool.Clear();

        FikaEventDispatcher.DispatchEvent(new FikaNetworkManagerDestroyedEvent(this));
    }

    public void SendData<T>(ref T packet, DeliveryMethod deliveryMethod, bool broadcast = false) where T : INetSerializable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetSerializable(_dataWriter, ref packet);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendData<T>(ref T packet, DeliveryMethod deliveryMethod, NetPeer peerToIgnore, bool broadcast = false) where T : INetSerializable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetSerializable(_dataWriter, ref packet);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToIgnore);
    }

    public void SendNetReusable<T>(ref T packet, DeliveryMethod deliveryMethod, bool broadcast = false, NetPeer peerToIgnore = null) where T : INetReusable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetReusable(_dataWriter, ref packet);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToIgnore);

        packet.Clear();
    }

    public void SendNetReusableToPeer<T>(ref T packet, DeliveryMethod deliveryMethod, NetPeer peer) where T : INetReusable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetReusable(_dataWriter, ref packet);
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);

        packet.Clear();
    }

    public void SendData<T>(ref T packet, DeliveryMethod deliveryMethod, NetPeer peerToIgnore) where T : INetSerializable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetSerializable(_dataWriter, ref packet);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToIgnore);
    }

    public void SendPlayerState(ref PlayerStateData packet)
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.PlayerState);
        _dataWriter.Put(NetworkTimeSync.NetworkTime);
        _dataWriter.PutUnmanaged(packet);

        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), DeliveryMethod.Unreliable);
    }

    public void SendGenericPacket<T>(in T genericPacket, DeliveryMethod deliveryMethod,
        bool broadcast = false, NetPeer peerToIgnore = null) where T : struct, IGenericPacket
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Generic);

        _dataWriter.PutEnum(genericPacket.Type);
        genericPacket.Serialize(_dataWriter);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToIgnore);
    }

    public void SendGenericPacketToPeer<T>(in T genericPacket, DeliveryMethod deliveryMethod, NetPeer peer) where T : struct, IGenericPacket
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Generic);

        _dataWriter.PutEnum(genericPacket.Type);
        genericPacket.Serialize(_dataWriter);
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendPlayerPacket<T>(in T playerPacket, int netId, DeliveryMethod deliveryMethod, bool broadcast = false, NetPeer peerToIgnore = null) where T : struct, IPlayerPacket
    {
        if (playerPacket is WorldInteractionPacket interaction)
        {
            NoteWorkedObject(interaction.InteractiveId);
        }
        else if (playerPacket is ContainerInteractionPacket container)
        {
            NoteWorkedObject(container.InteractiveId);
        }

        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Player);

        _dataWriter.Put(netId);
        _dataWriter.PutEnum(playerPacket.Type);
        playerPacket.Serialize(_dataWriter);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToIgnore);
    }

    public void SendPlayerPacketToPeer<T>(in T playerPacket, int netId, DeliveryMethod deliveryMethod, NetPeer peer) where T : struct, IPlayerPacket
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Player);

        _dataWriter.Put(netId);
        _dataWriter.PutEnum(playerPacket.Type);
        playerPacket.Serialize(_dataWriter);
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendFirearmPacket<T>(in T firearmPacket, int netId, DeliveryMethod deliveryMethod, bool broadcast = false, NetPeer peerToIgnore = null) where T : struct, IFirearmPacket
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Firearm);

        _dataWriter.Put(netId);
        _dataWriter.PutEnum(firearmPacket.Type);
        firearmPacket.Serialize(_dataWriter);
        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendFirearmPacketToPeer<T>(in T firearmPacket, int netId, DeliveryMethod deliveryMethod, NetPeer peer) where T : struct, IFirearmPacket
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Firearm);

        _dataWriter.Put(netId);
        _dataWriter.PutEnum(firearmPacket.Type);
        firearmPacket.Serialize(_dataWriter);
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void BatchSendStates(NetDataWriter writer)
    {
        _netServer.SendToAll(writer.AsReadOnlySpan(), DeliveryMethod.Unreliable);
    }

    public void SendDataToPeer<T>(ref T packet, DeliveryMethod deliveryMethod, NetPeer peer) where T : INetSerializable
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.Serializable);

        _packetProcessor.WriteNetSerializable(_dataWriter, ref packet);
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendReusableToAll<T>(T packet, DeliveryMethod deliveryMethod, NetPeer peerToExlude = null) where T : class, IReusable, new()
    {
        _dataWriter.Reset();

        _dataWriter.PutEnum(EPacketType.Serializable);
        _packetProcessor.Write(_dataWriter, packet);
        if (peerToExlude != null)
        {
            _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod, peerToExlude);
        }
        else
        {
            _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), deliveryMethod);
        }

        packet.Flush();
    }

    public void SendVOIPData(ArraySegment<byte> data, DeliveryMethod deliveryMethod, NetPeer peer = null)
    {
        if (peer == null)
        {
            _logger.LogError("SendVOIPData: peer was null!");
            return;
        }

        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.VOIP);
        _dataWriter.Put(data.AsSpan());
        peer.Send(_dataWriter.AsReadOnlySpan(), deliveryMethod);
    }

    public void SendBTRPacket(ref ShapshotBTRMessage data)
    {
        _dataWriter.Reset();
        _dataWriter.PutEnum(EPacketType.BTR);
        _dataWriter.PutUnmanaged(data);

        _netServer.SendToAll(_dataWriter.AsReadOnlySpan(), DeliveryMethod.Unreliable);
    }

    public void SendStashes()
    {
        if (Singleton<GameWorld>.Instantiated)
        {
            StashesPacket stashesPacket = new();
            var gameWorld = Singleton<GameWorld>.Instance;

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

            SendData(ref stashesPacket, DeliveryMethod.ReliableOrdered, true);
        }
    }

    public void OnPeerConnected(NetPeer peer)
    {
        FikaGlobals.DisplayMessage(string.Format(LocaleUtils.PEER_CONNECTED.Localized(), peer.Port),
            iconType: ENotificationIconType.Friend);
        _logger.LogInfo($"Connection established with {peer.Address}:{peer.Port}, id: {peer.Id}");

        HasHadPeer = true;
        PlayerAmount++;

        FikaEventDispatcher.DispatchEvent(new PeerConnectedEvent(peer, this));

        var packet = new UpdateBackendDataPacket(PlayerAmount);
        SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered, true);

        var loadingPacket = LoadingScreenUI.Instance.GetPlayersPacket();
        SendDataToPeer(ref loadingPacket, DeliveryMethod.ReliableUnordered, peer);

        // force update
        var updatePackets = LoadingScreenUI.Instance.GetLatestStates();
        for (var i = 0; i < updatePackets.Length; i++)
        {
            var updatePacket = updatePackets[i];
            SendDataToPeer(ref updatePacket, DeliveryMethod.ReliableUnordered, peer);
        }
    }

    public void OnNetworkError(IPEndPoint endPoint, SocketError socketErrorCode)
    {
        _logger.LogError("[SERVER] error " + socketErrorCode);
    }

    public void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
        if (messageType == UnconnectedMessageType.Broadcast)
        {
            _logger.LogInfo("[SERVER] Received discovery request. Send discovery response");
            NetDataWriter resp = new();
            resp.Put(1);
            _netServer.SendUnconnectedMessage(resp.AsReadOnlySpan(), remoteEndPoint);

            return;
        }

        if (reader.TryGetString(out var data))
        {
            NetDataWriter resp = new();
            var guid = FikaBackendUtils.ServerGuid.ToString();
            if (data == guid)
            {
                var reconnect = reader.GetBool();
                resp.Put(StartRequested && !reconnect ? "fika.inprogress" : "fika.hello");
                _netServer.SendUnconnectedMessage(resp.AsReadOnlySpan(), remoteEndPoint);
            }
            else
            {
                _logger.LogError($"PingingRequest::Data was not as expected: {data}");
                resp.Put("fika.reject");
                _netServer.SendUnconnectedMessage(resp.AsReadOnlySpan(), remoteEndPoint);
            }
        }
        else
        {
            _logger.LogError("PingingRequest: Could not parse string");
        }
    }

    public void OnNetworkLatencyUpdate(NetPeer peer, int latency)
    {

    }

    public void OnConnectionRequest(ConnectionRequest request)
    {
        if (StartRequested)
        {
            if (request.Data.GetString() == "fika.reconnect")
            {
                request.Accept();
                return;
            }
            _dataWriter.Reset();
            _dataWriter.Put("Raid already started");
            request.Reject(_dataWriter);

            return;
        }

        request.AcceptIfKey("fika.core");
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        _logger.LogInfo($"Peer disconnected {peer.Port}, info: {disconnectInfo.Reason}");
        if (disconnectInfo.Reason != DisconnectReason.RemoteConnectionClose)
        {
            FikaGlobals.DisplayMessage(string.Format(LocaleUtils.PEER_DISCONNECTED.Localized(), [peer.Port, disconnectInfo.Reason]),
                    iconType: ENotificationIconType.Alert);
        }

        if (peer.Tag is string nickname)
        {
            var disconnectPacket = new ClientDisconnectedPacket(nickname, _cachedConnections.GetValueOrDefault(peer.ProfileId));
            disconnectPacket.Execute();
            SendGenericPacket(in disconnectPacket, DeliveryMethod.ReliableOrdered, true, peer);
            if (!StartRequested)
            {
                RemoveVisualProfile(peer.ProfileId);
            }
        }

        if (peer.Player != null)
        {
            DialogEntryOccupancy.ReleaseAllFor(peer.Player.NetId);
        }

        PlayerAmount--;
        if (ReadyPeers.Remove(peer))
        {
            ReadyClients--;
        }

        var updateBackendData = new UpdateBackendDataPacket(PlayerAmount);
        SendGenericPacket(in updateBackendData, DeliveryMethod.ReliableOrdered, true);

        if (_netServer.ConnectedPeersCount == 0)
        {
            TimeSinceLastPeerDisconnected = DateTime.Now;
        }

        if (FikaBackendUtils.IsHeadless)
        {
            if (_netServer.ConnectedPeersCount == 0)
            {
                if (disconnectInfo.Reason != DisconnectReason.RemoteConnectionClose)
                {
                    var disconnectedAt = TimeSinceLastPeerDisconnected;
                    _ = Task.Run(() => WaitBeforeStopping(disconnectedAt));
                }
                else
                {
                    DisconnectHeadless();
                }
            }
        }

        FikaEventDispatcher.DispatchEvent(new PeerDisconnectedEvent(peer, this));
    }

    private async Task WaitBeforeStopping(DateTime disconnectedAt)
    {
        for (var minutes = 1; minutes <= 5; minutes++)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            // A player came back, or the last one dropped again and a newer wait took over
            if (_netServer.ConnectedPeersCount > 0 || TimeSinceLastPeerDisconnected != disconnectedAt)
            {
                return;
            }

            _logger.LogInfo($"Waited {minutes} minutes for reconnect...");
        }

        _logger.LogInfo("No reconnect was made, stopping session");
        MainThread.Post(DisconnectHeadless);
    }

    private bool _raidEnded;

    private void DisconnectHeadless()
    {
        // Two players who leave in the same poll are both the last one. The game of the first is already gone for the second
        if (_raidEnded)
        {
            return;
        }
        _raidEnded = true;

        if (FikaGlobals.FikaGame == null)
        {
            _logger.LogError("Headless is trying to disconnect when there is no FikaGame started, stopping client...");
            Application.Quit();
            return;
        }

        FikaGlobals.FikaGame.Stop(null, ExitStatus.Survived, "");
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        // check for broadcast
        if (reader.GetByte() == 1)
        {
            // we're skipping the broadcast byte as clients do not care about it
            _netServer.SendToAll(reader.GetRemainingBytesSpan(), deliveryMethod, peer);
        }

        switch (reader.GetEnum<EPacketType>())
        {
            case EPacketType.Serializable:
                _packetProcessor.ReadAllPackets(reader, peer);
                break;
            case EPacketType.PlayerState:
                var remoteTime = reader.GetDouble();
                var localTime = NetworkTimeSync.NetworkTime;
                var snapshot = reader.GetUnmanaged<PlayerStateData>();
                if (_coopHandler.Players.TryGetValue(snapshot.NetId, out var player))
                {
                    var header = new PlayerStateSnapshot(in snapshot, remoteTime, localTime);
                    player.Snapshotter.AddSnapshot(in header);
                }
                break;
            case EPacketType.VOIP:
                if (VOIPServer != null)
                {
                    VOIPServer.NetworkReceivedPacket(FikaVOIPPeers.ForPeer(peer),
                        (reader.GetRemainingBytesSegment()).ToIl2Cpp());
                }
                break;
            case EPacketType.Generic:
                HandleGenericPacket(reader, peer);
                break;
            case EPacketType.Player:
                HandlePlayerPacket(reader, peer);
                break;
            case EPacketType.Firearm:
                HandleFirearmPacket(reader, peer);
                break;
        }
    }

    private void HandleFirearmPacket(NetPacketReader reader, NetPeer _)
    {
        var netId = reader.GetInt();
        if (!_coopHandler.Players.TryGetValue(netId, out var player))
        {
            var type = reader.GetEnum<EFirearmPacketType>();
            _logger.LogWarning($"FikaClient::HandleFirearmPacket: Received FirearmPacket, but there was no player with id {netId} for packet type {type}");
            return;
        }

        switch (reader.GetEnum<EFirearmPacketType>())
        {
            case EFirearmPacketType.ShotInfo:
                new ShotInfoPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.DryShot:
                new DryShotPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.Misfire:
                new MisfirePacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ChangeFireMode:
                new ChangeFireModePacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ToggleAim:
                new ToggleAimPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ExamineWeapon:
                new ExamineWeaponPacket().Execute(player);
                break;
            case EFirearmPacketType.CheckAmmo:
                new CheckAmmoPacket().Execute(player);
                break;
            case EFirearmPacketType.CheckChamber:
                new CheckChamberPacket().Execute(player);
                break;
            case EFirearmPacketType.CheckFireMode:
                new CheckFireModePacket().Execute(player);
                break;
            case EFirearmPacketType.ToggleLightStates:
                new LightStatesPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ToggleScopeStates:
                new ScopeStatesPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ToggleLauncher:
                new ToggleLauncherPacket().Execute(player);
                break;
            case EFirearmPacketType.ToggleInventory:
                new ToggleInventoryPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.Loot:
                new FirearmLootPacket().Execute(player);
                break;
            case EFirearmPacketType.ReloadMag:
                new ReloadMagPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.QuickReloadMag:
                new QuickReloadMagPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ReloadWithAmmo:
                new ReloadWithAmmoPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.CylinderMag:
                new CylinderMagPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ReloadLauncher:
                new ReloadLauncherPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ReloadBarrels:
                new ReloadBarrelsPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.Grenade:
                new GrenadePacket(reader).Execute(player);
                break;
            case EFirearmPacketType.CancelGrenade:
                new CancelGrenadePacket().Execute(player);
                break;
            case EFirearmPacketType.CompassChange:
                new CompassChangePacket(reader).Execute(player);
                break;
            case EFirearmPacketType.Knife:
                new KnifePacket(reader).Execute(player);
                break;
            case EFirearmPacketType.FlareShot:
                new FlareShotPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.RocketShot:
                new RocketShotPacket(reader).Execute(player);
                break;
            case EFirearmPacketType.ReloadBoltAction:
                new ReloadBoltActionPacket().Execute(player);
                break;
            case EFirearmPacketType.RollCylinder:
                new RollCylinderPacket().Execute(player);
                break;
            case EFirearmPacketType.UnderbarrelSightingRangeUp:
                new UnderbarrelSightingRangeUpPacket().Execute(player);
                break;
            case EFirearmPacketType.UnderbarrelSightingRangeDown:
                new UnderbarrelSightingRangeDownPacket().Execute(player);
                break;
            case EFirearmPacketType.ToggleBipod:
                new ToggleBipodPacket().Execute(player);
                break;
        }
    }

    private void HandlePlayerPacket(NetPacketReader reader, NetPeer _)
    {
        var netId = reader.GetInt();
        if (!_coopHandler.Players.TryGetValue(netId, out var player))
        {
            var type = reader.GetEnum<EPlayerPacketType>();
            _logger.LogWarning($"FikaClient::HandlePlayerPacket: Received PlayerPacket, but there was no player with id {netId} for packet type {type}");
            return;
        }

        switch (reader.GetEnum<EPlayerPacketType>())
        {
            case EPlayerPacketType.Phrase:
                new PhrasePacket(reader).Execute(player);
                break;
            case EPlayerPacketType.WorldInteraction:
                WorldInteractionPacket interaction = new(reader);
                NoteWorkedObject(interaction.InteractiveId);
                interaction.Execute(player);
                break;
            case EPlayerPacketType.ContainerInteraction:
                ContainerInteractionPacket container = new(reader);
                NoteWorkedObject(container.InteractiveId);
                container.Execute();
                break;
            case EPlayerPacketType.Proceed:
                new ProceedPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.HeadLights:
                new HeadLightsPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.InventoryChanged:
                reader.GetUnmanaged<InventoryChangedPacket>().Execute(player);
                break;
            case EPlayerPacketType.Drop:
                reader.GetUnmanaged<DropPacket>().Execute(player);
                break;
            case EPlayerPacketType.MuffledState:
                reader.GetUnmanaged<MuffledStatePacket>().Execute(player);
                break;
            case EPlayerPacketType.Stationary:
                new StationaryPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.Vault:
                reader.GetUnmanaged<VaultPacket>().Execute(player);
                break;
            case EPlayerPacketType.Interaction:
                new InteractionPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.Mounting:
                new MountingPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.Damage:
                new DamagePacket(reader).Execute(player);
                break;
            case EPlayerPacketType.ArmorDamage:
                new ArmorDamagePacket(reader).Execute(player);
                break;
            case EPlayerPacketType.HealthSync:
                new HealthSyncPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.UsableItem:
                new UsableItemPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.DownedSync:
                reader.GetUnmanaged<DownedSyncPacket>().Execute(player);
                break;
            case EPlayerPacketType.RevivedPlayer:
                new RevivedPlayerPacket().Execute(player);
                break;
            case EPlayerPacketType.RevivingPlayer:
                new RevivingPlayerPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.RecorderAction:
                new RecorderActionPacket(reader).Execute(player);
                break;
            case EPlayerPacketType.FastForwardOutdated:
                new FastForwardOutdatedPacket().Execute(player);
                break;
        }
    }

    private void HandleGenericPacket(NetPacketReader reader, NetPeer peer)
    {
        switch (reader.GetEnum<EGenericPacketType>())
        {
            case EGenericPacketType.ClientExtract:
                reader.GetUnmanaged<ClientExtractPacket>().Execute();
                break;
            case EGenericPacketType.ClientConnected:
                new ClientConnectedPacket(reader).Execute();
                break;
            case EGenericPacketType.ClientDisconnected:
                new ClientDisconnectedPacket(reader).Execute();
                break;
            case EGenericPacketType.ExfilCountdown:
                new ExfilCountdownPacket(reader).Execute();
                break;
            case EGenericPacketType.UpdateBackendData:
                reader.GetUnmanaged<UpdateBackendDataPacket>().Execute();
                break;
            case EGenericPacketType.SecretExfilFound:
                new SecretExfilFoundPacket(reader).Execute();
                break;
            case EGenericPacketType.BorderZoneEvent:
                new BorderZoneEventPacket(reader).Execute();
                break;
            case EGenericPacketType.MineEvent:
                reader.GetUnmanaged<MineEventPacket>().Execute();
                break;
            case EGenericPacketType.DisarmTripwire:
                new DisarmTripwirePacket(reader).Execute();
                break;
            case EGenericPacketType.SpawnBTR:
                new SpawnBTRPacket(reader).Execute();
                break;
            case EGenericPacketType.CharacterSync:
                new CharacterSyncPacket(reader).Execute();
                break;
            case EGenericPacketType.InventoryOperation:
                var inventory = new InventoryPacket(reader);
                OnInventoryPacketReceived(in inventory, peer);
                break;
            case EGenericPacketType.Ping:
                new PingPacket(reader).Execute();
                break;
            case EGenericPacketType.SendCharacter:
                new SendCharacterPacket(reader).Execute();
                break;
            case EGenericPacketType.SyncableItem:
                new SyncableItemPacket(reader).Execute();
                break;
            case EGenericPacketType.SpawnAI:
                reader.GetUnmanaged<SpawnAIPacket>().Execute();
                break;
            case EGenericPacketType.LighthouseAggression:
                new LighthouseAggressionPacket(reader).Execute();
                break;
            case EGenericPacketType.DialogEntry:
                new DialogEntryPacket(reader).Execute();
                break;
        }
    }

    public void RegisterPacket<T>(Action<T> handle) where T : INetSerializable, new()
    {
        _packetProcessor.SubscribeNetSerializable(handle);
    }

    public void RegisterPacket<T, TUserData>(Action<T, TUserData> handle) where T : INetSerializable, new()
    {
        _packetProcessor.SubscribeNetSerializable(handle);
    }

    public void RegisterReusable<T>(Action<T> handle) where T : class, IReusable, new()
    {
        _packetProcessor.SubscribeReusable(handle);
    }

    public void RegisterReusable<T, TUserData>(Action<T, TUserData> handle) where T : class, IReusable, new()
    {
        _packetProcessor.SubscribeReusable(handle);
    }

    public void RegisterNetReusable<T>(Action<T> handle) where T : class, INetReusable, new()
    {
        _packetProcessor.SubscribeNetReusable(handle);
    }

    public void RegisterNetReusable<T, TUserData>(Action<T, TUserData> handle) where T : class, INetReusable, new()
    {
        _packetProcessor.SubscribeNetReusable(handle);
    }

    public void RegisterCustomType<T>(Action<NetDataWriter, T> writeDelegate, Func<NetDataReader, T> readDelegate)
    {
        _packetProcessor.RegisterNestedType(writeDelegate, readDelegate);
    }

    public void UnregisterPacket<T>() where T : INetSerializable
    {
        if (!_packetProcessor.RemoveSubscription<T>())
        {
            _logger.LogError($"Failed to remove {typeof(T).Name} from the packet subscription list");
        }
    }

    public void UnregisterNetReusable<T>() where T : INetReusable
    {
        if (!_packetProcessor.RemoveSubscription<T>())
        {
            _logger.LogError($"Failed to remove {typeof(T).Name} from the packet subscription list");
        }
    }

    public void PrintStatistics()
    {
        _logger.LogInfo("..:: Fika Server Session Statistics ::..");
        _logger.LogInfo($"Sent packets: {_netServer.Statistics.PacketsSent}");
        _logger.LogInfo($"Sent data: {FikaGlobals.FormatFileSize(_netServer.Statistics.BytesSent)}");
        _logger.LogInfo($"Received packets: {_netServer.Statistics.PacketsReceived}");
        _logger.LogInfo($"Received data: {FikaGlobals.FormatFileSize(_netServer.Statistics.BytesReceived)}");
        _logger.LogInfo($"Packet loss: {_netServer.Statistics.PacketLossPercent}%");
        _logger.LogInfo($"Time in raid: {_startTime - DateTime.Now:hh\\h\\ mm\\m\\ ss\\s}");
    }

    public void ToggleAdminUI()
    {
        if (_raidAdminUIScript != null)
        {
            _raidAdminUIScript.Toggle();
        }
    }

    // NAT Punching
    public void OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        // Do nothing
    }

    public void OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token)
    {
        /*_logger.LogInfo($"Received NAT introduction from master server for [{targetEndPoint}]: {token}");
        var message = token.Split(":")[1];
        if (!Guid.TryParse(message, out var id))
        {
            Console.WriteLine($"Could not parse token: {message}");
        }

        if (id != FikaBackendUtils.ServerGuid)
        {
            Console.WriteLine($"Incorrect GUID: {id}");
        }

        _logger.LogInfo($"Received endpoint {targetEndPoint} from the NAT punching server.");*/

        // todo: proper connect
        //_netServer.Connect(targetEndPoint, id.ToString());
    }

    public NetPeer GetPeerById(int id)
    {
        return (NetPeer)_netServer.GetPeerById(id);
    }

    public void StopNatIntroduceRoutine()
    {
        _cts?.Cancel();
    }

    private async Task NatIntroduceTask(string natPunchServerIP, int natPunchServerPort, string token, CancellationToken ct = default)
    {
        _logger.LogInfo("Send NAT Introduce Request task started.");

        while (!ct.IsCancellationRequested)
        {
            _netServer.NatPunchModule.SendNatIntroduceRequest(natPunchServerIP, natPunchServerPort, token);

            await Task.Delay(TimeSpan.FromSeconds(15));
        }

        _logger.LogInfo("Send NAT Introduce Request task stopped.");
    }

    /// <summary>
    /// Gets a pooled handler
    /// </summary>
    /// <returns>A pooled handler</returns>
    public InventoryOperationHandler GetHandler()
    {
        return _inventoryOperationHandlerPool.Get();
    }

    /// <summary>
    /// Returns a pooled handler
    /// </summary>
    /// <param name="handler">The handler to return</param>
    public void ReturnHandler(InventoryOperationHandler handler)
    {
        _inventoryOperationHandlerPool.ReturnHandler(handler);
    }
}
