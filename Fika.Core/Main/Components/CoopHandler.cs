using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.Components;

/// <summary>
/// CoopHandler handles most of the spawning logic in the raid, e.g. other players or AI. It also handles the extraction of the local player.
/// </summary>
public class CoopHandler : MonoBehaviour
{
    public CoopHandler(IntPtr pointer) : base(pointer)
    {
    }

    #region Fields/Properties
    /// <summary>
    /// Reference to the local <see cref="CoopGame"/> instance
    /// </summary>
    public IFikaGame LocalGameInstance { get; internal set; }
    /// <summary>
    /// The ID of the raid session
    /// </summary>
    public string ServerId { get; internal set; }
    /// <summary>
    /// Reference to the local <see cref="FikaPlayer"/> player
    /// </summary>
    public FikaPlayer MyPlayer { get; internal set; }
    /// <summary>
    /// If the <see cref="CoopHandler"/> should sync and spawn profiles during <see cref="Update"/>
    /// </summary>
    public bool ShouldSync { get; set; }
    /// <summary>
    /// Dictionary of key = <see cref="FikaPlayer.NetId"/>, value = <see cref="FikaPlayer"/>
    /// </summary>
    public Dictionary<int, FikaPlayer> Players { get; internal set; }
    /// <summary>
    /// All human players in the form of <see cref="FikaPlayer"/>
    /// </summary>
    public List<FikaPlayer> HumanPlayers { get; internal set; }
    /// <summary>
    /// The amount of human players
    /// </summary>
    public int AmountOfHumans
    {
        get
        {
            return HumanPlayers.Count;
        }
    }
    /// <summary>
    /// List of <see cref="FikaPlayer.NetId"/>s that have extracted
    /// </summary>
    public List<int> ExtractedPlayers { get; internal set; }
    /// <summary>
    /// Returns the current <see cref="EQuitState"/>
    /// </summary>
    public EQuitState QuitState
    {
        get
        {
            // error?
            if (LocalGameInstance == null || MyPlayer == null)
            {
                return EQuitState.None;
            }

            // are we alive
            if (!MyPlayer.HealthController.IsAlive)
            {
                return EQuitState.Dead;
            }

            // have we extracted
            if (LocalGameInstance.ExtractedPlayers.Contains(MyPlayer.NetId))
            {
                return EQuitState.Extracted;
            }

            return EQuitState.None;
        }
    }

    private ManualLogSource _logger;
    /// <summary>
    /// List of all queued players by <see cref="FikaPlayer.NetId"/>
    /// </summary>
    private List<int> _queuedPlayers;
    /// <summary>
    /// Queue of <see cref="SpawnObject"/> containing all players to spawn
    /// </summary>
    private Queue<SpawnObject> _spawnQueue;
    private bool _isClient;
    private float _charSyncCounter;
    private bool _requestQuitGame;
    private int _spawning;
    // Loading a player's assets can hang, the others must not wait for it forever
    private float _rejoinWait;
    #endregion

    public static bool TryGetCoopHandler(out CoopHandler coopHandler)
    {
        coopHandler = null;
        var networkManager = FikaGlobals.NetworkManager;
        if (networkManager != null)
        {
            coopHandler = networkManager.CoopHandler;
            return true;
        }

        return false;
    }

    public static string GetServerId()
    {
        var networkManager = FikaGlobals.NetworkManager;
        if (networkManager != null && networkManager.CoopHandler != null)
        {
            return networkManager.CoopHandler.ServerId;
        }

        return FikaBackendUtils.GroupId;
    }

    /// <summary>
    ///     Check whether packets for a player that does not exist here are expected
    /// </summary>
    /// <param name="netId">Net id of the player</param>
    /// <returns>True while the raid is still loading or the player waits in the spawn queue</returns>
    public bool IsPlayerPending(int netId)
    {
        return !ShouldSync || _queuedPlayers.Contains(netId);
    }

    /// <summary>
    ///     Check whether a player waits in the spawn queue
    /// </summary>
    /// <param name="netId">Net id of the player</param>
    /// <returns>True when the player is queued</returns>
    public bool IsQueued(int netId)
    {
        return _queuedPlayers.Contains(netId);
    }

    /// <summary>
    ///     True from the snapshot of the running raid until all of its players have spawned
    /// </summary>
    public bool IsRejoining { get; private set; }

    /// <summary>
    ///     The snapshot of the running raid begins
    /// </summary>
    public void BeginRejoin()
    {
        IsRejoining = true;
        _rejoinWait = 0f;
        // Bots that spawned while this client was connecting are in the snapshot too, as they are now
        foreach (var netId in _queuedPlayers)
        {
            DropPendingPackets(netId);
        }
        _queuedPlayers.Clear();
        _spawnQueue.Clear();
    }

    private void DropPendingPackets(int netId)
    {
        if (_isClient)
        {
            Singleton<FikaClient>.Instance.DropPendingPackets(netId);
        }
    }

    private static void PoseCorpse(EFT.Interactive.ObservedCorpse corpse, CorpseTransformSyncs transforms, bool settled)
    {
        corpse.ApplyTransformSyncs(ref transforms);
        if (settled)
        {
            corpse.CompleteNetworkSync();
        }
    }

    public void CleanUpForTransit()
    {
        ShouldSync = false;
        Players.Clear();
        HumanPlayers.Clear();
        ExtractedPlayers.Clear();
        _queuedPlayers.Clear();
        _spawnQueue.Clear();
        LocalGameInstance = null;
        _requestQuitGame = false;
        if (_isClient)
        {
            Singleton<FikaClient>.Instance.FikaClientWorld = null;
        }
    }

    /// <summary>
    /// Checks if all human players are alive/downed
    /// </summary>
    /// <returns><see langword="true"/> if everyone is dead; otherwise <see langword="false"/></returns>
    public bool AreAllHumanPlayersDead()
    {
        var deadPlayers = 0;
        for (var i = 0; i < HumanPlayers.Count; i++)
        {
            var player = HumanPlayers[i];
            if (player.IsYourPlayer)
            {
                continue;
            }

            if (!player.HealthController.IsAlive || player.Downed)
            {
                deadPlayers++;
            }
        }

        return deadPlayers >= (AmountOfHumans - 1);
    }

    protected void Awake()
    {
        _logger = Logger.CreateLogSource("CoopHandler");
        _spawnQueue = new(50);
        _queuedPlayers = [];
        Players = [];
        HumanPlayers = [];
        ExtractedPlayers = [];
        ShouldSync = false;
        _charSyncCounter = 0f;
        _isClient = FikaBackendUtils.IsClient;
    }

    protected void Update()
    {
        if (LocalGameInstance == null)
        {
            return;
        }

        if (ShouldSync)
        {
            if (_spawnQueue.Count > 0)
            {
                _ = SpawnPlayer(_spawnQueue.Dequeue());
            }
            else if (IsRejoining && Singleton<FikaClient>.Instance.ReconnectDone
                && (_spawning == 0 || (_rejoinWait += Time.unscaledDeltaTime) > 30f))
            {
                IsRejoining = false;
                Singleton<FikaClient>.Instance.ApplyPendingInventoryPackets();
            }

            if (!_isClient)
            {
                _charSyncCounter += Time.unscaledDeltaTime;
                var waitTime = LocalGameInstance.GameController.GameInstance.Status == GameStatus.Started ? 15 : 5;
                if (_charSyncCounter > waitTime)
                {
                    _charSyncCounter = 0f;
                    if (Players == null)
                    {
                        return;
                    }

                    SyncPlayersWithClients();
                }
            }
        }

        FikaCutsceneManager.Instance?.Tick();
        FikaFinalMissionDirector.Instance?.Tick();
        ProcessQuitting();
    }

    private void SyncPlayersWithClients()
    {
        var packet = new CharacterSyncPacket(Players);
        FikaGlobals.NetworkManager.SendGenericPacket(in packet, DeliveryMethod.ReliableOrdered);
    }

    protected void OnDestroy()
    {
        Players.Clear();
        HumanPlayers.Clear();
    }

    public void ReInitInteractables()
    {
        Singleton<GameWorld>.Instance.World.RegisterNetworkInteractionObjects(null);
    }

    /// <summary>
    /// This handles the ways of exiting the active game session
    /// </summary>
    private void ProcessQuitting()
    {
        if (!FikaPlugin.Instance.Settings.ExtractKey.Value.IsDown())
        {
            return;
        }

        var quitState = QuitState;
        if (quitState == EQuitState.None || _requestQuitGame)
        {
            return;
        }

        var keyName = FikaPlugin.Instance.Settings.ExtractKey.Value.ToString();
        ConsoleScreen.Log($"{keyName} pressed, attempting to extract!");
        _logger.LogInfo($"{keyName} pressed, attempting to extract!");

        _requestQuitGame = true;
        var fikaGame = LocalGameInstance;

        var isPlayerAlive = MyPlayer.ActiveHealthController.IsAlive;
        var exitLocation = isPlayerAlive ? fikaGame.ExitLocation : null;

        // client logic
        if (_isClient)
        {
            fikaGame.Stop(MyPlayer.ProfileId, fikaGame.ExitStatus, exitLocation, 0);
            return;
        }

        // host logic
        var server = Singleton<FikaServer>.Instance;
        var peers = server.NetServer.ConnectedPeersCount;

        if (fikaGame.ExitStatus == ExitStatus.Transit && HumanPlayers.Count <= 1)
        {
            fikaGame.Stop(MyPlayer.ProfileId, fikaGame.ExitStatus, exitLocation, 0);
            return;
        }

        if (peers > 0)
        {
            NotificationManager.DisplayWarningNotification(LocaleUtils.HOST_CANNOT_EXTRACT.Localized());
            _requestQuitGame = false;
            return;
        }

        var recentDisconnect = server.TimeSinceLastPeerDisconnected > DateTime.Now.AddSeconds(-5);
        if (server.HasHadPeer && recentDisconnect)
        {
            NotificationManager.DisplayWarningNotification(LocaleUtils.HOST_WAIT_5_SECONDS.Localized());
            _requestQuitGame = false;
            return;
        }

        fikaGame.Stop(MyPlayer.ProfileId, fikaGame.ExitStatus, exitLocation, 0);
    }

    private async ValueTask SpawnPlayer(SpawnObject spawnObject)
    {
        _spawning++;
        try
        {
            await SpawnQueuedPlayer(spawnObject);
        }
        finally
        {
            _spawning--;
        }
    }

    private async ValueTask SpawnQueuedPlayer(SpawnObject spawnObject)
    {
        if (spawnObject.Profile == null)
        {
            _logger.LogError("SpawnPlayer: Profile was null!");
            _queuedPlayers.Remove(spawnObject.NetId);
            DropPendingPackets(spawnObject.NetId);
            return;
        }

        foreach (IPlayer player in Singleton<GameWorld>.Instance.AllPlayersEverExisted)
        {
            if (player.ProfileId == spawnObject.Profile.ProfileId)
            {
                DropPendingPackets(spawnObject.NetId);
                return;
            }
        }

        ResourceKey[] allPrefabPaths = [.. spawnObject.Profile.GetAllPrefabPaths(!spawnObject.IsAI)];
        if (allPrefabPaths.Length == 0)
        {
            _logger.LogError($"SpawnPlayer::{spawnObject.Profile.Info.Nickname}::PrefabPaths are empty!");
            DropPendingPackets(spawnObject.NetId);
            return;
        }

        await JobScheduler.Yield().AsManaged();
        try
        {
            await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                ObjectsFactory.AssemblyType.Local, allPrefabPaths.ToIl2CppList(), FikaPlugin.Instance.Settings.LoadPriority.Value.ToLoadPriorty(), null, new Il2CppSystem.Threading.CancellationToken());
        }
        catch (OperationCanceledException)
        {
            _logger.LogError($"SpawnPlayer::{spawnObject.Profile.Info.Nickname}::Load Cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError($"SpawnPlayer::{spawnObject.Profile.Info.Nickname}::Load Failed: {ex.Message}");
        }
        await JobScheduler.Yield().AsManaged();

        var otherPlayer = await SpawnObservedPlayer(spawnObject);

        if (!spawnObject.IsAlive)
        {
            otherPlayer.OnDead(EDamageType.Undefined);
            otherPlayer.NetworkHealthController.IsAlive = false;

            if (Singleton<GameWorld>.Instance.ObservedPlayersCorpses.TryGetValue(otherPlayer.NetId, out var corpse))
            {
                // A pose that arrived while the player waited to spawn is newer than the one sent with it
                if (_isClient && Singleton<FikaClient>.Instance.TryTakePendingCorpse(spawnObject.NetId, out var latest))
                {
                    PoseCorpse(corpse, latest.TransformSyncs, latest.Done);
                }
                else if (spawnObject.CorpseTransforms.HasValue)
                {
                    PoseCorpse(corpse, spawnObject.CorpseTransforms.Value, spawnObject.CorpseSettled);
                }
            }

            DropPendingPackets(spawnObject.NetId);
        }
        else if (_isClient && !IsRejoining)
        {
            Singleton<FikaClient>.Instance.ApplyPendingInventoryPackets(otherPlayer);
        }

        if (FikaBackendUtils.IsServer)
        {
            if (LocalGameInstance != null)
            {
                var botController = (FikaGlobals.FikaGame.GameController as HostGameController).BotsController;
                if (botController != null)
                {
                    AddClientToBotEnemiesAsync(botController, otherPlayer, destroyCancellationToken.ToManaged())
                        .Forget();
                }
                else
                {
                    _logger.LogError("botController was null when trying to add player to enemies!");
                }
            }
            else
            {
                _logger.LogError("LocalGameInstance was null when trying to add player to enemies!");
            }
        }

        _queuedPlayers.Remove(spawnObject.NetId);
    }

    public void QueueProfile(Profile profile, byte[] healthByteArray, Vector3 position, int netId, bool isAlive, bool isAI, MongoID firstId, ushort firstOperationId, bool isZombie, MongoID? itemId,
        EHandsControllerType controllerType = EHandsControllerType.None, CorpseTransformSyncs? corpseTransforms = null, bool corpseSettled = true)
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        if (gameWorld == null)
        {
            _logger.LogInfo("QueueProfile::GameWorld was null, not queuing");
            return;
        }

        foreach (IPlayer player in gameWorld.AllPlayersEverExisted)
        {
            if (player.ProfileId == profile.ProfileId)
            {
                return;
            }
        }

        if (_queuedPlayers.Contains(netId))
        {
            return;
        }

        _queuedPlayers.Add(netId);
#if DEBUG
        _logger.LogInfo($"Queueing profile: {profile.Nickname}, {profile.ProfileId}");
#endif
        SpawnObject spawnObject = new(profile, position, isAlive, isAI, netId, firstId, firstOperationId, isZombie);
        if (controllerType != EHandsControllerType.None)
        {
            spawnObject.ControllerType = controllerType;
            if (itemId is not null)
            {
                spawnObject.ItemId = itemId;
            }
        }
        if (healthByteArray != null)
        {
            spawnObject.HealthBytes = healthByteArray;
        }
        spawnObject.CorpseTransforms = corpseTransforms;
        spawnObject.CorpseSettled = corpseSettled;
        _spawnQueue.Enqueue(spawnObject);
    }

    private async ValueTask<ObservedPlayer> SpawnObservedPlayer(SpawnObject spawnObject)
    {
        var isAi = spawnObject.IsAI;
        var profile = spawnObject.Profile;
        var position = spawnObject.Position;
        var netId = spawnObject.NetId;
        var firstId = spawnObject.CurrentId;
        var firstOperationId = spawnObject.FirstOperationId;
        var healthBytes = spawnObject.HealthBytes;
        var isZombie = spawnObject.IsZombie;

        // Handle null bytes on players
        if (!isAi && (spawnObject.HealthBytes == null || spawnObject.HealthBytes.Length == 0))
        {
            healthBytes = profile.Health.SerializeHealthInfo();
        }

        var gameWorld = Singleton<GameWorld>.Instance;
        
        if (isAi && spawnObject.IsAlive)
        {
            position = new(0f, -5000f, 0f);
        }

        profile.SetSpawnedInSession((profile.Info.Side == EPlayerSide.Savage || FikaPlugin.Instance.Settings.PMCFoundInRaid) && isAi);
        if (profile.Info.Side != EPlayerSide.Savage)
        {
            var backpack = profile.Inventory.Equipment.GetSlot(EquipmentSlot.Backpack).ContainedItem;
            if (backpack != null)
            {
                foreach (var item in backpack.GetAllItems())
                {
                    if (item != backpack)
                    {
                        item.SpawnedInSession = true;
                    }
                }
            }

            var armband = profile.Inventory.Equipment.GetSlot(EquipmentSlot.ArmBand).ContainedItem;
            if (armband != null)
            {
                armband.SpawnedInSession = false;
            }

            var melee = profile.Inventory.Equipment.GetSlot(EquipmentSlot.Scabbard).ContainedItem;
            if (melee != null)
            {
                melee.SpawnedInSession = false;
            }
        }

        var otherPlayer = await ObservedPlayer.CreateObservedPlayer(gameWorld, netId, position, Quaternion.identity, "Player",
            isAi ? "Bot_" : $"Player_{profile.Nickname}_", EPointOfView.ThirdPerson, profile, healthBytes, isAi,
            EUpdateQueue.Update, Player.EUpdateMode.Manual, Player.EUpdateMode.Auto,
            AppEnvironment.Config.CharacterController.ObservedPlayerMode,
            FikaGlobals.GetOtherPlayerSensitivity, FikaGlobals.GetOtherPlayerSensitivity, ObservedViewFilter.Default,
            firstId, firstOperationId, isZombie);

        if (otherPlayer == null)
        {
            return null;
        }

        FikaGlobals.NetworkManager.ObservedPlayers.Add(otherPlayer);
#if DEBUG
        _logger.LogInfo($"SpawnObservedPlayer: {profile.GetCorrectedNickname()} spawning with NetId {netId} at [{position.ToString("F1")}]");
#endif

        if (!Players.ContainsKey(netId))
        {
            Players.Add(netId, otherPlayer);
        }
        else
        {
            _logger.LogError($"Trying to add {otherPlayer.Profile.Nickname} to list of players but it was already there!");
        }

        if (!isAi)
        {
            HumanPlayers.Add(otherPlayer);
        }

        foreach (var player in Players.Values)
        {
            if (player is not ObservedPlayer)
            {
                continue;
            }

            var playerCollider = otherPlayer.GetCharacterControllerCommon().GetCollider();
            var otherCollider = player.GetCharacterControllerCommon().GetCollider();

            if (playerCollider != null && otherCollider != null)
            {
                PhysicsExtensions.IgnoreCollision(playerCollider, otherCollider);
            }
        }

        otherPlayer.InitObservedPlayer();
        QuestTemplateSync.Apply(otherPlayer);
        if (FikaBackendUtils.IsServer)
        {
            Singleton<FikaServer>.Instance.FlushQuestSyncs(otherPlayer);
        }

        var controllerType = spawnObject.ControllerType;
        var itemId = spawnObject.ItemId;
        var isStationary = spawnObject.IsStationary;
        if (controllerType != EHandsControllerType.None)
        {
            if (controllerType != EHandsControllerType.Empty && itemId is null)
            {
                _logger.LogError($"CreateLocalPlayer: ControllerType was not Empty but itemId was default! ControllerType: {controllerType}");
            }
            else
            {
                otherPlayer.SpawnHandsController(controllerType, itemId, isStationary);
            }
        }
        return otherPlayer;
    }

    private async Task AddClientToBotEnemiesAsync(BotsController botController, LocalPlayer playerToAdd, CancellationToken cancellationToken = default)
    {
        try
        {
            var coopGame = LocalGameInstance;
            _logger.LogInfo($"AddClientToBotEnemies: {playerToAdd?.Profile?.GetCorrectedNickname()}");

            // Wait until game is running and bots are enabled
            while (coopGame.GameController.GameInstance.Status != GameStatus.Running && !botController.IsEnable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield(); // Returns execution to Unity Main Thread on next frame
            }

            // Wait until BotSpawner is initialized
            while (botController.BotSpawner == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }

#if DEBUG
            _logger.LogInfo($"Adding Client {playerToAdd.Profile.GetCorrectedNickname()} to enemy list");
#endif
            botController.AddActivePLayer(playerToAdd);

            var found = false;
            var spawner = botController.BotSpawner;
            var count = spawner.PlayersCount;

            for (var i = 0; i < count; i++)
            {
                if (spawner.GetPlayer(i) == playerToAdd)
                {
                    found = true;
                    break;
                }
            }

            if (found)
            {
#if DEBUG
                _logger.LogInfo($"Verified that {playerToAdd.Profile.GetCorrectedNickname()} was added to the enemy list.");
#endif
                return;
            }

            _logger.LogError($"Failed to add {playerToAdd.Profile.GetCorrectedNickname()} to the enemy list.");
        }
        catch (OperationCanceledException)
        {

        }
        catch (Exception ex)
        {
            _logger.LogError($"Exception in AddClientToBotEnemiesAsync: {ex}");
        }
    }

    public void CheckIds(int[] playerIds, List<int> missingIds)
    {
        foreach (var netId in playerIds)
        {
            if (!_queuedPlayers.Contains(netId) && !Players.ContainsKey(netId))
            {
                missingIds.Add(netId);
            }
        }
    }

    /// <summary>
    /// The state your character or game is in to Quit.
    /// </summary>
    public enum EQuitState
    {
        None = -1,
        Dead,
        Extracted
    }

    public sealed class SpawnObject(Profile profile, Vector3 position, bool isAlive, bool isAI, int netId, MongoID currentId, ushort firstOperationId, bool isZombie)
    {
        public Profile Profile = profile;
        public Vector3 Position = position;
        public bool IsAlive = isAlive;
        public bool IsAI = isAI;
        public int NetId = netId;
        public MongoID CurrentId = currentId;
        public ushort FirstOperationId = firstOperationId;
        public EHandsControllerType ControllerType;
        public MongoID ItemId;
        public bool IsStationary;
        public byte[] HealthBytes;
        public bool IsZombie = isZombie;
        public CorpseTransformSyncs? CorpseTransforms;
        public bool CorpseSettled = true;
    }
}