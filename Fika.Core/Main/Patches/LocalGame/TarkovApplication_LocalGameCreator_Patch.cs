using Diz.Resources;
using EFT.Ballistics;
using EFT.Communications;
using EFT.UI.Matchmaker;
using EFT.Utilities;
using JsonType;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.UI;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.Http;
using Fika.Core.Networking.Models;
using Fika.Core.Networking.Packets.Backend;
using Fika.Core.UI.Custom;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.LocalGame;

/// <summary>
/// Created by: Paulov
/// Paulov: Overwrite and use our own CoopGame instance instead
/// </summary>
public sealed class TarkovApplication_LocalGameCreator_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication)
            .GetMethod(nameof(TarkovApplication.LocalGameCreate));
    }

    [PatchPrefix]
    public static bool Prefix(ref Il2CppSystem.Threading.Tasks.Task __result, TarkovApplication __instance, TimeAndWeatherSettings timeAndWeather, ClientMetricsEvents metricsEvents,
        ClientMetricsConfig metricsConfig, GameWorld gameWorld)
    {
        if (FikaBackendUtils.IsTutorial)
        {
            return true;
        }

#if DEBUG
        Logger.LogInfo("TarkovApplication_LocalGameCreator_Patch:Prefix");

#endif
        __result = CreateFikaGame(__instance, timeAndWeather, __instance._raidSettings,
            __instance._inputTree, __instance._localGameDateTime, __instance._fixedDeltaTime,
            metricsEvents, metricsConfig, gameWorld, __instance._menuOperation,
            __instance._unsubscriber, __instance.BundleLock).ToIl2Cpp();
        return false;
    }

    public static async Task CreateFikaGame(TarkovApplication instance, TimeAndWeatherSettings timeAndWeather,
        RaidSettings raidSettings, InputTree inputTree, GameDateTime localGameDateTime, float fixedDeltaTime,
        ClientMetricsEvents metricsEvents, ClientMetricsConfig metricsConfig,
        GameWorld gameWorld, MainMenuShowOperation menuOperation,
        CompositeDisposable unsubscriber, BundleLock bundleLock, bool fastRejoin = false)
    {
        var isServer = FikaBackendUtils.IsServer;
        var isTransit = FikaBackendUtils.IsTransit;
        FikaReconnect.OnGameCreated(metricsEvents, metricsConfig);

        if (FikaPlugin.Instance.Settings.NoAI.Value)
        {
            FikaGlobals.LogWarning("No AI enabled - stopping bot spawns");
            var botSettings = raidSettings.BotSettings;
            botSettings.BotAmount = EFT.Bots.EBotAmount.NoBots;
            raidSettings.BotSettings = botSettings;
            var wavesSettings = raidSettings.WavesSettings;
            wavesSettings.BotAmount = EFT.Bots.EBotAmount.NoBots;
            wavesSettings.IsBosses = false;
            raidSettings.WavesSettings = wavesSettings;
        }

        if (isServer && !isTransit)
        {
            FikaBackendUtils.CachedRaidSettings = raidSettings;
        }
        else if (isServer && isTransit && FikaBackendUtils.CachedRaidSettings != null)
        {
            Logger.LogInfo("Applying cached raid settings from previous raid");
            var cachedSettings = FikaBackendUtils.CachedRaidSettings;
            raidSettings.WavesSettings = cachedSettings.WavesSettings;
            raidSettings.BotSettings = cachedSettings.BotSettings;
            raidSettings.MetabolismDisabled = cachedSettings.MetabolismDisabled;
            raidSettings.PlayersSpawnPlace = cachedSettings.PlayersSpawnPlace;
        }

        metricsEvents.SetGamePrepared();

        if (Singleton<NotificationManager>.Instantiated)
        {
            Singleton<NotificationManager>.Instance.Deactivate();
        }

        var session = instance.Session;

        if (session == null)
        {
            throw new NullReferenceException("Backend session was null when initializing game!");
        }

        var profile = instance.GetProfileForLocalGame();

        profile.Inventory.Stash = null;
        profile.Inventory.QuestStashItems = null;
        profile.Inventory.DiscardLimits = Singleton<ItemFactory>.Instance.GetDiscardLimits();

#if DEBUG
        Logger.LogInfo("TarkovApplication_LocalGameCreator_Patch:Postfix: Attempt to set Raid Settings");
        Logger.LogInfo($"RaidSettings Location: {raidSettings.LocationId}, TransitType: {raidSettings.transitionType}");
#endif

        if (!isServer)
        {
#if DEBUG
            Logger.LogInfo("Waiting for host to receive location");
#endif
            await WaitForServerToReceiveLocation();
#if DEBUG
            Logger.LogInfo("Host has received location, continuing");
#endif
        }

        if (!raidSettings.isInTransition)
        {
            await session.SendRaidSettings(raidSettings);
        }
        LocalRaidSettings localRaidSettings = new()
        {
            location = raidSettings.LocationId,
            timeVariant = raidSettings.SelectedDateTime,
            mode = ELocalMode.PVE_OFFLINE,
            playerSide = raidSettings.Side,
            transitionType = raidSettings.transitionType
        };
        instance._localRaidSettings = localRaidSettings;

        var localSettings = await instance.Session.LocalRaidStarted(localRaidSettings);
        var botControllerSettings = raidSettings.BotSettings;
        botControllerSettings.ExcludedBosses = localSettings.excludedBosses;
        raidSettings.BotSettings = botControllerSettings;
        var raidSettingsToUpdate = instance._localRaidSettings;
        var escapeTimeLimit = raidSettings.SelectedLocation.EscapeTimeLimit;
        raidSettings.SelectedLocation = localSettings.locationLoot;
        raidSettings.SelectedLocation.EscapeTimeLimit = escapeTimeLimit;
        raidSettingsToUpdate.serverId = localSettings.serverId;
        raidSettingsToUpdate.selectedLocation = localSettings.locationLoot;
        raidSettingsToUpdate.selectedLocation.EscapeTimeLimit = escapeTimeLimit;

        var transitData = FikaBackendUtils.TransitData;
        transitData.transitionType = raidSettings.transitionType;
        raidSettingsToUpdate.transition = FikaBackendUtils.TransitData;

        var profileInsurance = localSettings.profileInsurance;
        if ((profileInsurance?.insuredItems) != null)
        {
            profile.InsuredItems = localSettings.profileInsurance.insuredItems;
        }

        if (!isServer)
        {
            ScreenUpdater.Show(instance.Matchmaker, "Joining coop game...");

            RaidSettingsRequest data = new();
            var raidSettingsResponse = await FikaRequestHandler.GetRaidSettings(data);

            if (!raidSettingsResponse.Received)
            {
                throw new InvalidDataException("Failed to retrieve raid settings");
            }

            raidSettings.MetabolismDisabled = raidSettingsResponse.MetabolismDisabled;
            raidSettings.PlayersSpawnPlace = raidSettingsResponse.PlayersSpawnPlace;
            timeAndWeather.HourOfDay = raidSettingsResponse.HourOfDay;
            timeAndWeather.TimeFlowType = raidSettingsResponse.TimeFlowType;

            FikaBackendUtils.CustomRaidSettings = raidSettingsResponse.CustomRaidSettings;
            Logger.LogInfo($"Received CustomRaidSettings: {raidSettingsResponse.CustomRaidSettings}");
        }
        else
        {
            ScreenUpdater.Show(instance.Matchmaker, "Hosting coop game...");
            Singleton<FikaServer>.Instance.LocationReceived = true;
        }

        // This gets incorrectly reset by the server, update it manually here during transit
        if (!FikaBackendUtils.IsHeadless && isTransit && MainMenuUIScript.Exist)
        {
            MainMenuUIScript.Instance.UpdatePresence(UI.FikaUIGlobals.EFikaPlayerPresence.IN_RAID);
        }

        StartHandler startHandler = new(instance, session.Profile, session.ProfileOfPet, raidSettings.SelectedLocation);

        var raidLimits = GetRaidMinutes(raidSettings.SelectedLocation.EscapeTimeLimit);

        var coopGame = CoopGame.Create(inputTree, profile, gameWorld, localGameDateTime, instance.Session.InsuranceCompany,
            MonoBehaviourSingleton<GameUI>.Instance, raidSettings.SelectedLocation,
            timeAndWeather, raidSettings.WavesSettings, raidSettings.SelectedDateTime, new Action<Result<ExitStatus, Il2CppSystem.TimeSpan, ClientMetrics>>(startHandler.HandleStop),
            fixedDeltaTime, instance.PlayerUpdateQueue, instance.Session, raidLimits, metricsEvents,
            new ClientMetricsCollector(metricsConfig, instance), localRaidSettings, raidSettings);

        startHandler.CoopGame = coopGame;
        coopGame.GameController.IsFastRejoin = fastRejoin;

        Singleton<AbstractGame>.Create(coopGame);
        unsubscriber.AddDisposable(coopGame.Cast<AbstractGame>());
        Il2CppSystem.Action releaseSingleton = new Action(startHandler.ReleaseSingleton);
        unsubscriber.AddDisposable(releaseSingleton);
        metricsEvents.SetGameCreated();
        FikaEventDispatcher.DispatchEvent(new AbstractGameCreatedEvent(coopGame));

        ScreenUpdater updater = new(instance.Matchmaker, coopGame);
        if (!isServer)
        {
            coopGame.SetMatchmakerStatus("Coop game joined");
        }
        else
        {
            coopGame.SetMatchmakerStatus("Coop game created");
        }

        await coopGame.InitPlayer(raidSettings.BotSettings);
        // A fast reconnect builds the game inside the raid and the menu doesn't exist there anymore
        if (MonoBehaviourSingleton<MenuUI>.Instantiated)
        {
            UnityEngine.Object.DestroyImmediate(MonoBehaviourSingleton<MenuUI>.Instance.gameObject);
        }
        menuOperation?.Unsubscribe();
        bundleLock.MaxConcurrentOperations = FikaPlugin.Instance.Settings.MaxBundleLock.Value;
        if (!fastRejoin)
        {
            gameWorld.OnGameStarted();
        }
        updater.Dispose();

        if (FikaBackendUtils.IsSpectator)
        {
            Logger.LogInfo("Starting game as spectator");
            await HandleJoinAsSpectator();
        }
    }

    private static async Task WaitForServerToReceiveLocation()
    {
        var packet = new InformationPacket();
        var client = Singleton<FikaClient>.Instance;
        var span = TimeSpan.FromSeconds(1);

        do
        {
            client.SendData(ref packet, DeliveryMethod.ReliableUnordered);
            await Task.Delay(span);
        } while (!client.HostReceivedLocation);
    }

    private static TimeSpan GetRaidMinutes(int defaultMinutes)
    {
        return TimeSpan.FromSeconds(60 * defaultMinutes);
    }

    private class StartHandler(TarkovApplication tarkovApplication, Profile pmcProfile, Profile scavProfile,
        LocationSettings.Location location)
    {
        private readonly TarkovApplication _tarkovApplication = tarkovApplication;
        private readonly Profile _pmcProfile = pmcProfile;
        private readonly Profile _scavProfile = scavProfile;
        private readonly LocationSettings.Location _location = location;
        public CoopGame CoopGame;

        public void HandleStop(Result<ExitStatus, Il2CppSystem.TimeSpan, ClientMetrics> result)
        {
            var raidProfile = CoopGame?.Profile;
            var sessionProfile = raidProfile == null ? null : raidProfile.Id == _pmcProfile.Id ? _pmcProfile : _scavProfile;
            if (sessionProfile != null && sessionProfile.Id == raidProfile.Id)
            {
                sessionProfile.EftStats = raidProfile.EftStats;
            }

            _tarkovApplication.OnGameEnd(_pmcProfile.Id, _scavProfile, _location, result);
        }

        public void ReleaseSingleton()
        {
            Singleton<AbstractGame>.Release(CoopGame);
            FikaGlobals.FikaGame = null;
        }
    }

    private static async Task HandleJoinAsSpectator()
    {
        var MainPlayer = Singleton<GameWorld>.Instance.MainPlayer;

        // Teleport the player underground to avoid it from being looted
        var currentPosition = MainPlayer.Position;
        MainPlayer.Teleport(new(currentPosition.x, currentPosition.y - 75, currentPosition.z));

        // Small delay to ensure the teleport command is processed first
        await Task.Delay(250);

        DamageInfo damageInfo = new()
        {
            Damage = 1000,
            DamageType = EDamageType.Impact
        };

        // Kill the player to put it in spectator mode
        MainPlayer.ApplyDamageInfo(damageInfo, EBodyPart.Head, EBodyPartColliderType.Eyes, 0);
    }
}

internal sealed class ScreenUpdater : IDisposable
{
    public static string StatusText { get; private set; }

    public static void SetStatusText(string text)
    {
        StatusText = text;
    }

    private readonly MatchmakerPlayersController _matchmakerPlayerControllerClass;
    private readonly CoopGame _coopGame;

    public ScreenUpdater(MatchmakerPlayersController controller, CoopGame game)
    {
        _matchmakerPlayerControllerClass = controller;
        _coopGame = game;
        game.ScreenUpdater = this;
    }

    public static void Show(MatchmakerPlayersController controller, string text, float? progress = null, EMatchingStage? stage = null)
    {
        StatusText = text;
        if (stage.HasValue)
        {
            ForceStage(controller.MatchingProgress, stage.Value);
        }

        controller.UpdateMatchingStatus(controller.MatchingProgress.CurrentStage,
            progress.HasValue ? new Il2CppSystem.Nullable<float>(progress.Value) : new Il2CppSystem.Nullable<float>());
    }

    public void UpdateStatus(EMatchingStage stage, Il2CppSystem.Nullable<float> progress)
    {
        if (stage == EMatchingStage.None)
        {
            stage = _matchmakerPlayerControllerClass.MatchingProgress.CurrentStage;
        }
        else
        {
            StatusText = null;
        }

        _matchmakerPlayerControllerClass.UpdateMatchingStatus(stage, progress);
    }

    public void UpdateStatus(string text, float? progress = null, EMatchingStage? stage = null)
    {
        Show(_matchmakerPlayerControllerClass, text, progress, stage);
    }

    private static void ForceStage(MatchingProgress matchingProgress, EMatchingStage stage)
    {
        var group = MatchingStage.GetGroup(stage);
        if (group.HasValue && group.Value >= matchingProgress.CurrentStageGroup)
        {
            matchingProgress.CurrentStage = stage;
            matchingProgress.CurrentStageGroup = group.Value;
        }
    }

    public void Dispose()
    {
        _coopGame.ScreenUpdater = null;
        StatusText = null;
    }
}

