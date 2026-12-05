using System;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.UI;
using EFT.UI.Screens;
using EFT.Utilities;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Patches.LocalGame;
using Fika.Core.Networking;
using Fika.Core.Networking.Http;
using Fika.Core.Networking.Models;
using Fika.Core.Networking.Packets.Communication;
using Fika.Core.UI.Custom;
using Fika.Core.UI.Models;

namespace Fika.Core.Main.Utils;

public static class FikaReconnect
{
    private static string _serverId;
    private static bool _isScav;
    private static ClientMetricsEvents _metricsEvents;
    private static ClientMetricsConfig _metricsConfig;
    private static SessionStatsPacket? _sessionStats;

    /// <summary>
    ///     True while a failed in raid reconnect ends the raid to reload it, so the results screen is skipped
    /// </summary>
    public static bool IsRejoining { get; private set; }

    /// <summary>
    ///     Join a running raid again with the local profile
    /// </summary>
    /// <param name="app">Running application</param>
    /// <param name="serverId">Id of the match to rejoin</param>
    /// <param name="isScav">True when the raid was a scav raid</param>
    /// <returns>True when the raid started loading, false when the player was taken out of the raid instead</returns>
    public static async Task<bool> Rejoin(TarkovApplication app, string serverId, bool isScav)
    {
        var entry = FindRunningRaid(app, serverId);
        if (entry.ServerId == null)
        {
            Singleton<PreloaderUI>.Instance.ShowCriticalErrorScreen(LocaleUtils.UI_ERROR_CONNECTING.Localized(),
                LocaleUtils.UI_UNABLE_TO_CONNECT.Localized(), ErrorScreen.EButtonType.OkButton, 10f);
            LeaveMatch(serverId);
            return false;
        }

        var raidSettings = app._raidSettings;
        raidSettings.RaidMode = ERaidMode.Local;
        raidSettings.IsPveOffline = true;
        raidSettings.isInTransition = false;
        raidSettings.Side = isScav ? ESideType.Savage : ESideType.Pmc;
        raidSettings.SelectedDateTime = entry.Time;
        raidSettings.SelectedLocation = app.Session.LocationSettings.locations.Values
            .FirstOrDefault(location => string.Equals(location.Id, entry.Location, StringComparison.OrdinalIgnoreCase));

        FikaBackendUtils.IsScav = isScav;
        FikaBackendUtils.HostLocationId = entry.Location;
        if (!await MatchMakerUIScript.JoinMatch(FikaBackendUtils.Profile.ProfileId, serverId, null, true))
        {
            LeaveMatch(serverId);
            return false;
        }

        await app.LocalGameMatching(raidSettings.TimeAndWeatherSettings, false, null).AsManaged();
        return true;
    }

    private static void LeaveMatch(string serverId)
    {
        PlayerLeftRequest request = new()
        {
            ServerId = serverId,
            ProfileId = FikaBackendUtils.Profile.ProfileId
        };
        FikaRequestHandler.RaidLeave(request);
    }

    /// <summary>
    ///     Offer the game's reconnect prompt after the connection to the host timed out
    /// </summary>
    public static void OnHostLost()
    {
        var game = FikaGlobals.FikaGame as CoopGame;
        var player = Singleton<GameWorld>.Instance == null ? null : Singleton<GameWorld>.Instance.MainPlayer;
        if (game == null || game.Status != GameStatus.Started || player == null || !player.HealthController.IsAlive)
        {
            FikaGlobals.LogWarning($"Not offering a reconnect. Game found: {game != null}, status: {(game == null ? "none" : game.Status)}, "
                + $"player found: {player != null}, alive: {player != null && player.HealthController.IsAlive}");
            NotificationManager.DisplayWarningNotification(LocaleUtils.LOST_CONNECTION.Localized());
            return;
        }

        _serverId = FikaBackendUtils.GroupId;
        _isScav = FikaBackendUtils.IsScav;
        _ = OfferReconnect(game);
    }

    private static async Task OfferReconnect(CoopGame game)
    {
        var available = await IsRaidAvailable(_serverId);
        if (game.Status != GameStatus.Started)
        {
            return;
        }

        if (!available)
        {
            NotificationManager.DisplayWarningNotification(LocaleUtils.LOST_CONNECTION.Localized());
            return;
        }

        MessageButton reconnect = new("RECONNECT", new Action(() => _ = RejoinInRaid(game)));
        MessageButton leave = new("ReconnectWindow/LEAVE", new Action(() => game.Stop(game.ProfileId, ExitStatus.Left, null)));
        Singleton<PreloaderUI>.Instance.ShowMessageScreen("Attention!".Localized(null), "ReconnectWindow/Message".Localized(null),
            reconnect, new Il2CppSystem.Nullable<MessageButton>(leave), false);
    }

    private static async Task<bool> IsRaidAvailable(string serverId)
    {
        try
        {
            if (!TarkovApplication.Exist(out var app))
            {
                FikaGlobals.LogWarning("Not offering a reconnect, the application was not found");
                return false;
            }

            var raids = FikaRequestHandler.LocationRaids(app._raidSettings);
            if (!raids.Any(match => IsRunning(match, serverId)))
            {
                FikaGlobals.LogWarning($"Not offering a reconnect, raid {serverId} is not running. Raids on the server: "
                    + string.Join(", ", raids.Select(match => $"{match.ServerId} {match.Status}")));
                return false;
            }

            using var pingingClient = await NetManagerUtils.CreatePingingClient();
            var reachable = pingingClient.Init(serverId) && await pingingClient.AttemptToPingHost(FikaBackendUtils.ServerGuid.ToString(), true);
            FikaGlobals.LogInfo($"Host of raid {serverId} reachable: {reachable}");
            return reachable;
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError($"Could not check whether the raid is still running: {ex}");
            return false;
        }
    }

    private static LobbyEntry FindRunningRaid(TarkovApplication app, string serverId)
    {
        return FikaRequestHandler.LocationRaids(app._raidSettings).FirstOrDefault(match => IsRunning(match, serverId));
    }

    private static bool IsRunning(LobbyEntry match, string serverId)
    {
        return match.ServerId == serverId && match.Status == LobbyEntry.ELobbyStatus.IN_GAME;
    }

    public static Il2CppSystem.DateTime FastRejoinSessionStartTime { get; private set; }

    internal static void ReceiveSessionStats(SessionStatsPacket stats)
    {
        _sessionStats ??= stats;
    }

    internal static bool TryTakeSessionStats(string profileId, out SessionStatsPacket stats)
    {
        stats = _sessionStats.GetValueOrDefault();
        _sessionStats = null;
        // A failed in raid reconnect can leave stats here that must not reach the next raid
        return FikaBackendUtils.IsReconnect && stats.ProfileId == profileId && stats.StatsData != null;
    }

    internal static void OnGameCreated(ClientMetricsEvents metricsEvents, ClientMetricsConfig metricsConfig)
    {
        _metricsEvents = metricsEvents;
        _metricsConfig = metricsConfig;
        IsRejoining = false;
    }

    private static async Task RejoinInRaid(CoopGame game)
    {
        if (!TarkovApplication.Exist(out var app) || Singleton<GameWorld>.Instance is not FikaClientGameWorld gameWorld)
        {
            return;
        }

        var callback = game._callback;
        SetReconnectScreen(true);
        Cutscene.InGameCutsceneController._instance?.AbortCutscene();
        // An open loot screen belongs to the player that is replaced, and closing it later runs that player's container code
        EftScreenManager.Instance.CloseAllScreensForced();
        try
        {
            _sessionStats = null;
            if (game.LocalPlayer.StatisticsManager is ClientStatisticsManager statisticsManager)
            {
                _sessionStats = statisticsManager.CreateSessionStats();
            }

            FastRejoinSessionStartTime = game.SessionStartTime;
            gameWorld.UnregisterAllPlayers();
            game.StopForFastRejoin();
            AbstractGame abstractGame = game;
            app._unsubscriber.DisposeReference(ref abstractGame);
            Singleton<AbstractGame>.Release(game);
            FikaGlobals.FikaGame = null;

            gameWorld.PrepareForFastRejoin();
            NetManagerUtils.DestroyNetManager(false);
            if (!await MatchMakerUIScript.JoinMatch(FikaBackendUtils.Profile.ProfileId, _serverId, null, true))
            {
                throw new InvalidOperationException("The host did not accept the reconnect");
            }

            NetManagerUtils.CreateNetManager(false);
            await NetManagerUtils.InitNetManager(false);
            gameWorld.FikaClientWorld.BindClient();

            var raidSettings = app._raidSettings;
            await TarkovApplication_LocalGameCreator_Patch.CreateFikaGame(app, raidSettings.TimeAndWeatherSettings, raidSettings,
                app._inputTree, app._localGameDateTime, app._fixedDeltaTime, _metricsEvents, _metricsConfig, gameWorld,
                app._menuOperation, app._unsubscriber, app.BundleLock, true);
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError($"Reconnecting inside the raid failed, reloading it: {ex}");
            SetReconnectScreen(false);

            if (Singleton<FikaClient>.Instantiated)
            {
                Singleton<FikaClient>.Instance.NetClient.Stop(false);
            }

            IsRejoining = true;
            callback.Invoke(new Result<ExitStatus, Il2CppSystem.TimeSpan, ClientMetrics>(ExitStatus.Left, default, new ClientMetrics()));
        }
    }

    /// <summary>
    ///     Show or hide the game's reconnect loader over a black screen
    /// </summary>
    /// <param name="visible">True to show it</param>
    public static void SetReconnectScreen(bool visible)
    {
        if (!MonoBehaviourSingleton<PreloaderUI>.Instantiated)
        {
            return;
        }

        var preloader = MonoBehaviourSingleton<PreloaderUI>.Instance;
        preloader.SetBlackBlackScreen(visible, visible ? 1f : 0f, visible);
        preloader.SetReconnectionLoaderStatus(visible);
    }

    /// <summary>
    ///     Go back to the menu after the raid was torn down and load into it again
    /// </summary>
    /// <param name="app">Running application</param>
    public static async Task RejoinAfterGameEnd(TarkovApplication app)
    {
        IsRejoining = false;
        await app.ComebackToMainMenu(false, false).AsManaged();
        await Rejoin(app, _serverId, _isScav);
    }
}
