using JsonType;
using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.GlobalEvents;
using EFT.Interactive;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace Fika.Core.Main.ClientClasses;

public class ClientTransitController : NetworkTransitController
{
    public ClientTransitController(IntPtr pointer) : base(pointer)
    {
    }

    public ClientTransitController(TransitGlobalSettings settings, Il2CppReferenceArray<LocationSettings.Location.TransitParameters> parameters, Profile profile, LocalRaidSettings localRaidSettings) : base(ClassInjector.DerivedConstructorPointer<ClientTransitController>())
    {
        ClassInjector.DerivedConstructorBody(this);
        _onClientPlayerEnter = new Action<TransitPoint, Player>(OnClientPlayerEnter);
        _onClientPlayerExit = new Action<TransitPoint, Player>(OnClientPlayerExit);
        ClassInjector.InvokeBaseConstructor<NetworkTransitController>(this, settings, parameters);
        OnPlayerEnter += _onClientPlayerEnter;
        OnPlayerExit += _onClientPlayerExit;
        var array = (localRaidSettings.transition.visitedLocations ?? (IEnumerable<string>)[])
            .Append(localRaidSettings.location)
            .ToArray();
        summonedTransits[profile.Id] = new Transit(localRaidSettings.transition.transitionRaidId, localRaidSettings.transition.transitionCount, array,
            localRaidSettings.transitionType.HasFlagNoBox(ELocationTransition.Event));
        TransferItemsController.InitItemControllerServer(FikaGlobals.TransitTraderId, FikaGlobals.TransitTraderName);
        _localRaidSettings = localRaidSettings;

        _eventInitUnsubscribe.Invoke();
        _eventInitUnsubscribe = GlobalEventsController.Instance.SubscribeOnEvent<TransitInitEvent>(new Action<TransitInitEvent>(OnInitEvent));
        _eventUpdateUnsubscribe.Invoke();
        _eventUpdateUnsubscribe = GlobalEventsController.Instance.SubscribeOnEvent<TransitUpdateEvent>(new Action<TransitUpdateEvent>(OnUpdateEvent));

        ReEnablePoints();
    }

    private TransitInitEvent _pendingInitEvent;
    private TransitUpdateEvent _pendingUpdateEvent;
    private bool _exfilsShown;

    private void ReEnablePoints()
    {
        foreach (var transitPoint in pointsById.Values)
        {
            transitPoint.gameObject.SetActive(true);
        }
    }

    private void OnInitEvent(TransitInitEvent initEvent)
    {
        FikaGlobals.LogInfo($"Received TransitInitEvent from server with {initEvent.Points.Count} points");
        // The exfil list is built when the raid starts, and transit points shown before it would sit above the exfils
        if (!_exfilsShown)
        {
            _pendingInitEvent = initEvent;
            return;
        }

        ApplyInitEvent(initEvent);
    }

    private void OnUpdateEvent(TransitUpdateEvent updateEvent)
    {
        if (!_exfilsShown)
        {
            _pendingUpdateEvent = updateEvent;
            return;
        }

        ApplyUpdateEvent(updateEvent);
    }

    private void ApplyUpdateEvent(TransitUpdateEvent updateEvent)
    {
        ToTimeLeft(updateEvent.Points);
        Update(updateEvent);
    }

    private static void ToTimeLeft(Il2CppSystem.Collections.Generic.Dictionary<int, LocationSettings.Location.TransitParameters> points)
    {
        if (points == null || FikaGlobals.FikaGame is not CoopGame coopGame)
        {
            return;
        }

        var pastSeconds = (int)coopGame.GameTimer.PastTimeSeconds();
        foreach (var point in points)
        {
            point.Value.activateAfterSec = Math.Max(0, point.Value.activateAfterSec - pastSeconds);
        }
    }

    private void ApplyInitEvent(TransitInitEvent initEvent)
    {
        if (!IsTargetPlayer(initEvent.PlayerRaidId, out var player))
        {
#if DEBUG
            FikaGlobals.LogWarning($"[{initEvent.PlayerRaidId}] was not my player");
#endif
            return;
        }

        _completedQuestRequirementMetByPointId.Clear();
        if (initEvent.CompletedQuestRequirementMetByPointId != null)
        {
            foreach (var entry in initEvent.CompletedQuestRequirementMetByPointId)
            {
                _completedQuestRequirementMetByPointId[entry.Key] = entry.Value;
            }
        }

        /*var transit = summonedTransits[player.ProfileId];
        summonedTransits[player.ProfileId].events = initEvent.EventPlayer;*/
        ToTimeLeft(initEvent.Points);
        var list = GetTransitPoints(initEvent.Points, player.Side);
        SetTimers(list, player, false);
        HandleExits(list, player);
    }

    public InteractWithTransitPacket InteractPacket { get; set; }

    private readonly Il2CppSystem.Action<TransitPoint, Player> _onClientPlayerEnter;
    private readonly Il2CppSystem.Action<TransitPoint, Player> _onClientPlayerExit;

    private readonly LocalRaidSettings _localRaidSettings;

    private void OnClientPlayerEnter(TransitPoint point, Player player)
    {
        if (!transitPlayers.ContainsKey(player.ProfileId))
        {
            //TransferItemsController.InitPlayerStash(player);
            if (player is FikaPlayer fikaPlayer)
            {
                fikaPlayer.UpdateBtrTraderServiceData()
                    .HandleExceptions();
            }
        }
    }

    private void OnClientPlayerExit(TransitPoint point, Player player)
    {

    }

    /// <summary>
    ///     Show the transit points that arrived before the exfil list was built
    /// </summary>
    public void Init()
    {
        /*EnablePoints(true);
        method_8(Dictionary_0.Values, GamePlayerOwner.MyPlayer, false);*/
        _exfilsShown = true;
        if (_pendingInitEvent != null)
        {
            ApplyInitEvent(_pendingInitEvent);
            _pendingInitEvent = null;
        }

        if (_pendingUpdateEvent != null)
        {
            ApplyUpdateEvent(_pendingUpdateEvent);
            _pendingUpdateEvent = null;
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        OnPlayerEnter -= _onClientPlayerEnter;
        OnPlayerExit -= _onClientPlayerExit;
    }

    public void HandleClientExtract(int transitId, int playerId)
    {
        if (!IsTargetPlayer(playerId, out var myPlayer))
        {
            return;
        }

        if (!pointsById.TryGetValue(transitId, out var transitPoint))
        {
            FikaGlobals.LogError("FikaClientTransitController::HandleClientExtract: Could not find transit point with id: " + transitId);
            return;
        }

        var location = transitPoint.parameters.location;
        FikaGlobals.LogInfo($"Using transit to {location}");
        var eraidMode = ERaidMode.Local;
        if (TarkovApplication.Exist(out var tarkovApplication))
        {
            eraidMode = ERaidMode.Local;
            tarkovApplication.TransitionStatus = new TransitionStatus(location, false, _localRaidSettings.playerSide, eraidMode, _localRaidSettings.timeVariant);
        }
        var profileId = myPlayer.ProfileId;
        Dictionary<string, ProfileKey> profileKeys = [];
        profileKeys.Add(profileId, new()
        {
            _id = profileId,
            keyId = InteractPacket.keyId,
            isSolo = true
        });

        LocationTransit gclass = new()
        {
            hash = Guid.NewGuid().ToString(),
            playersCount = 1,
            ip = "",
            location = location,
            profiles = (profileKeys).ToIl2CppDictionary(),
            transitionRaidId = summonedTransits[profileId].raidId,
            raidMode = eraidMode,
            side = myPlayer.Side is EPlayerSide.Savage ? ESideType.Savage : ESideType.Pmc,
            dayTime = _localRaidSettings.timeVariant
        };

        alreadyTransits.Add(profileId, gclass);
        var fikaGame = FikaGlobals.FikaGame;
        if (fikaGame == null || fikaGame is not CoopGame coopGame)
        {
            FikaGlobals.LogError("FikaGame was null or not CoopGame");
            return;
        }

        var fikaPlayer = myPlayer.TryCast<FikaPlayer>();
        if (fikaPlayer == null)
        {
            FikaGlobals.LogError("HandleClientExtract: transit player was not a FikaPlayer");
            return;
        }

        coopGame.Extract(fikaPlayer, null, transitPoint);
    }

    public void UpdateTimers()
    {
        var list = new List<TransitPoint>();
        foreach (var transitPoint in pointsById.Values)
        {
            if (!IsVisibleTransitPoint(transitPoint))
            {
                _waitForVisibleTransitPoints.Add(transitPoint);
            }
            else
            {
                list.Add(transitPoint);
            }
        }
        SetTimers((list).ToIl2CppList(), GamePlayerOwner.MyPlayer, false);
    }
}
