using System;
using System.Collections.Generic;
using Comfort.Common;
using CommonAssets.Scripts.Cutscenes;
using EFT;
using EFT.GlobalEvents;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Patches.Cutscenes;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime;

namespace Fika.Core.Main.Components;

public class FikaCutsceneManager
{
    public static FikaCutsceneManager Instance { get; private set; }

    /// <summary>
    /// Set while a host start is being replayed locally, which is the only way a client may start a cutscene.
    /// </summary>
    public bool ReplayingHostStart { get; private set; }

    /// <summary>
    /// Whether the local player is taking part in a running cutscene.
    /// </summary>
    public bool IsActive
    {
        get
        {
            if (_gameWorld.CutscenesClientController?._currentCutsceneClientOnly == true)
            {
                return true;
            }

            if (!TryGetMyNetId(out var myNetId))
            {
                return false;
            }

            foreach (var session in _sessions.Values)
            {
                if (session.Participants.Contains(myNetId))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private const float PARTICIPANT_CHECK_INTERVAL = 0.5f;

    private readonly GameWorld _gameWorld;
    private readonly bool _isServer;
    // Keyed by the host's process id. Per player evacuations run side by side, so more than one can be live
    private readonly Dictionary<int, Session> _sessions = [];
    private readonly List<Session> _evaluating = [];
    private readonly List<int> _skipping = [];
    private readonly List<int> _pruned = [];
    private readonly List<CutsceneStartPacket> _pendingStarts = [];

    private Il2CppSystem.Action _unsubscribeSkipIntention;
    private HostGameController _hostController;
    // The converted delegate has to be kept, a fresh conversion of the same method does not unsubscribe
    private Il2CppSystem.Action _hostUpdate;
    private float _nextParticipantCheck;

    private sealed class Session(int hostProcessId, int localProcessId, string cutsceneId)
    {
        public readonly int HostProcessId = hostProcessId;
        public readonly int LocalProcessId = localProcessId;
        public readonly string CutsceneId = cutsceneId;
        public readonly List<int> Participants = [];
        public readonly HashSet<int> SkipIntentions = [];
        // Host only. Each participant's raid id in the host's process, and who reported a finished view
        public readonly Dictionary<int, int> RaidIds = [];
        public readonly HashSet<int> Viewed = [];
    }

    private FikaCutsceneManager(GameWorld gameWorld)
    {
        _gameWorld = gameWorld;
        _isServer = FikaBackendUtils.IsServer;

        _unsubscribeSkipIntention = GlobalEventsController.Instance
            .SubscribeOnEvent<CutsceneSkipIntentionEventFromClient>(
                new Action<CutsceneSkipIntentionEventFromClient>(OnLocalSkipIntention));
    }

    public static void Create(GameWorld gameWorld)
    {
        Instance?.Dispose();
        Instance = new FikaCutsceneManager(gameWorld);
    }

    public void Dispose()
    {
        _unsubscribeSkipIntention?.Invoke();
        _unsubscribeSkipIntention = null;

        if (_hostController != null)
        {
            _hostController.remove_UpdateByUnity(_hostUpdate);
            _hostController = null;
        }

        if (Instance == this)
        {
            Instance = null;
        }
    }

    /// <summary>
    /// Called from the <see cref="CutscenesServerController.StartCutscene"/> postfix on the host.
    /// </summary>
    public void HostStartedCutscene(string cutsceneId, CutsceneProcess process, bool fixedTime, bool forceMode, float initTime)
    {
        if (process == null || process.playersInCurrentView == null)
        {
            return;
        }

        EnsureHostUpdate();
        Session session = new(process.processId, process.processId, cutsceneId);
        for (var i = 0; i < process.playersInCurrentView.Count; i++)
        {
            var raidId = process.playersInCurrentView[i];
            if (TryGetNetId(raidId, out var netId))
            {
                session.Participants.Add(netId);
                session.RaidIds[netId] = raidId;
            }
        }

        _sessions[session.HostProcessId] = session;

        CutsceneStartPacket packet = new()
        {
            ProcessId = session.HostProcessId,
            CutsceneId = cutsceneId,
            InitTime = initTime,
            FixedTime = fixedTime,
            ForceMode = forceMode,
            NetIds = [.. session.Participants]
        };

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>
    /// Replays a host start on a client by making the same call on the local controller pair. Like the game server,
    /// the host only shows a cutscene to the players in it.
    /// </summary>
    public void ApplyStartPacket(CutsceneStartPacket packet)
    {
        if (!TryGetMyNetId(out var myNetId) || Array.IndexOf(packet.NetIds, myNetId) < 0)
        {
            return;
        }

        var serverController = _gameWorld.CutscenesServerController;
        if (serverController == null)
        {
            FikaGlobals.LogError("CutscenesServerController was null");
            return;
        }

        // The host starts the Terminal intro at the start time it gave everyone, which can beat this machine's own start
        if (!ReadyToReplay(serverController))
        {
            _pendingStarts.Add(packet);
            return;
        }

        Il2CppSystem.Collections.Generic.List<int> localIds = new(packet.NetIds.Length);
        List<int> participants = [];
        for (var i = 0; i < packet.NetIds.Length; i++)
        {
            var netId = packet.NetIds[i];
            if (!TryGetPlayer(netId, out var player))
            {
                FikaGlobals.LogWarning($"Could not find a player with net id {netId}");
                continue;
            }

            localIds.Add(player.RaidId);
            participants.Add(netId);
        }

        CutsceneProcess process;
        ReplayingHostStart = true;
        try
        {
            process = serverController.StartCutscene(packet.CutsceneId, localIds,
                packet.FixedTime, packet.ForceMode, packet.InitTime);
        }
        finally
        {
            ReplayingHostStart = false;
        }

        if (process == null)
        {
            FikaGlobals.LogError($"Could not start cutscene {packet.CutsceneId}");
            return;
        }

        Session session = new(packet.ProcessId, process.processId, packet.CutsceneId);
        session.Participants.AddRange(participants);
        _sessions[session.HostProcessId] = session;
    }

    /// <summary>
    /// Replays host starts that arrived before this machine's game was running.
    /// </summary>
    public void Tick()
    {
        if (_pendingStarts.Count == 0 || !ReadyToReplay(_gameWorld.CutscenesServerController))
        {
            return;
        }

        var pending = _pendingStarts.ToArray();
        _pendingStarts.Clear();
        foreach (var packet in pending)
        {
            ApplyStartPacket(packet);
        }
    }

    private static bool ReadyToReplay(CutscenesServerController serverController)
    {
        return serverController != null && serverController._timelinesMapBank != null
            && FikaGlobals.FikaGame is AbstractGame game && game.Status == GameStatus.Started;
    }

    /// <summary>
    /// Called on every machine when a server controller process ends, from the two methods EndCutscene is inlined into.
    /// </summary>
    public void CutsceneEnded(int processId, bool skip)
    {
        var session = FindByLocalProcess(processId);
        if (session == null)
        {
            return;
        }

        _sessions.Remove(session.HostProcessId);
        if (_isServer)
        {
            // A fixed time end comes from the host's timer with skip set, which cuts the client's timeline off there
            CutsceneEndPacket packet = new()
            {
                ProcessId = session.HostProcessId,
                Skip = skip
            };

            FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        }
    }

    /// <summary>
    /// Ends the local replica with the same call the host's process ended with.
    /// </summary>
    public void ReceiveEndPacket(CutsceneEndPacket packet)
    {
        if (!_sessions.Remove(packet.ProcessId, out var session))
        {
            return;
        }

        var serverController = _gameWorld.CutscenesServerController;
        if (serverController != null
            && serverController._cutsceneProcesses.TryGetValue(session.LocalProcessId, out var process))
        {
            ObservedPlayersAside.Begin();
            try
            {
                serverController.EndCutscene(process.currentCutsceneId, process.processId, process,
                    process.playersInCurrentView, packet.Skip);
            }
            finally
            {
                ObservedPlayersAside.End();
            }
        }
    }

    /// <summary>
    /// Called from the <see cref="CutscenesClientController.TimelineShowed"/> prefix once the local player watched it through.
    /// </summary>
    public void LocalViewComplete(int localProcessId)
    {
        var session = FindByLocalProcess(localProcessId);
        if (session == null || !TryGetMyNetId(out var myNetId))
        {
            return;
        }

        if (_isServer)
        {
            RegisterView(session, myNetId);
            return;
        }

        CutsceneViewCompletePacket packet = new()
        {
            NetId = myNetId,
            ProcessId = session.HostProcessId
        };

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public void ReceiveViewComplete(CutsceneViewCompletePacket packet)
    {
        if (_isServer && _sessions.TryGetValue(packet.ProcessId, out var session))
        {
            RegisterView(session, packet.NetId);
        }
    }

    /// <summary>
    /// The host's process ends once every participant reported, as on the game server.
    /// </summary>
    private void RegisterView(Session session, int netId)
    {
        if (!session.RaidIds.TryGetValue(netId, out var raidId) || !session.Viewed.Add(netId))
        {
            return;
        }

        _gameWorld.CutscenesServerController?.PlayerViewCutsceneComplete(session.CutsceneId, session.HostProcessId, raidId);
    }

    public void ReceiveSkipIntention(CutsceneSkipIntentionPacket packet)
    {
        if (!_isServer || !_sessions.TryGetValue(packet.ProcessId, out var session))
        {
            return;
        }

        RegisterIntention(session, packet.NetId, packet.WantsToSkip);
    }

    public void ReceiveSkipPacket(CutsceneSkipPacket packet)
    {
        if (!_sessions.TryGetValue(packet.ProcessId, out var session))
        {
            return;
        }

        if (packet.Skip)
        {
            PerformSkip(session);
            return;
        }

        ShowSkipTally(session, packet.PlayersCount, packet.SkippingNetIds);
    }

    /// <summary>
    /// Sends the running cutscenes to a peer that joined or reconnected after they started. The offset puts their
    /// timeline where everyone else's already is.
    /// </summary>
    public void SendActiveCutsceneToPeer(NetPeer peer)
    {
        var serverController = _gameWorld.CutscenesServerController;
        if (!_isServer || serverController == null)
        {
            return;
        }

        foreach (var session in _sessions.Values)
        {
            if (!serverController._cutsceneProcesses.TryGetValue(session.HostProcessId, out var process))
            {
                continue;
            }

            CutsceneStartPacket packet = new()
            {
                ProcessId = session.HostProcessId,
                CutsceneId = process.currentCutsceneId,
                InitTime = process.afterStartTimeElapsed,
                FixedTime = process.fixedTimeOn,
                ForceMode = true,
                NetIds = [.. session.Participants]
            };

            FikaGlobals.NetworkManager.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
        }
    }

    /// <summary>
    /// The game controller does not exist yet when the manager is created, so the tick is hooked up on the
    /// first cutscene instead.
    /// </summary>
    private void EnsureHostUpdate()
    {
        if (_hostController != null)
        {
            return;
        }

        if (FikaGlobals.FikaGame?.GameController is HostGameController hostController)
        {
            _hostController = hostController;
            _hostUpdate ??= DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(OnUpdate));
            _hostController.add_UpdateByUnity(_hostUpdate);
        }
    }

    private void OnUpdate()
    {
        if (_sessions.Count == 0)
        {
            return;
        }

        _nextParticipantCheck -= Time.deltaTime;
        if (_nextParticipantCheck > 0f)
        {
            return;
        }

        _nextParticipantCheck = PARTICIPANT_CHECK_INTERVAL;
        _evaluating.Clear();
        _evaluating.AddRange(_sessions.Values);
        foreach (var session in _evaluating)
        {
            // A player who left never reports a view, so they count as done or the process would never end
            PruneParticipants(session);
            foreach (var netId in session.RaidIds.Keys)
            {
                if (!session.Participants.Contains(netId))
                {
                    _pruned.Add(netId);
                }
            }

            foreach (var netId in _pruned)
            {
                RegisterView(session, netId);
            }

            _pruned.Clear();
            if (session.SkipIntentions.Count > 0 && _sessions.ContainsKey(session.HostProcessId))
            {
                Evaluate(session);
            }
        }
    }

    /// <summary>
    /// 1.1 raises this on the machine the skip was asked for. Offline it has no subscriber, so Fika carries it to the host.
    /// </summary>
    private void OnLocalSkipIntention(CutsceneSkipIntentionEventFromClient skipIntentionEvent)
    {
        var session = FindByLocalProcess(skipIntentionEvent.ProcessId);
        if (session == null || !TryGetMyNetId(out var myNetId))
        {
            return;
        }

        if (_isServer)
        {
            RegisterIntention(session, myNetId, skipIntentionEvent.WantsToSkip);
            return;
        }

        CutsceneSkipIntentionPacket packet = new()
        {
            NetId = myNetId,
            ProcessId = session.HostProcessId,
            CutsceneId = skipIntentionEvent.CutsceneId,
            WantsToSkip = skipIntentionEvent.WantsToSkip
        };

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private void RegisterIntention(Session session, int netId, bool wantsToSkip)
    {
        if (!session.Participants.Contains(netId))
        {
            return;
        }

        if (wantsToSkip)
        {
            session.SkipIntentions.Add(netId);
        }
        else
        {
            session.SkipIntentions.Remove(netId);
        }

        Evaluate(session);
    }

    private void Evaluate(Session session)
    {
        PruneParticipants(session);
        if (session.Participants.Count == 0)
        {
            return;
        }

        _skipping.Clear();
        for (var i = 0; i < session.Participants.Count; i++)
        {
            if (session.SkipIntentions.Contains(session.Participants[i]))
            {
                _skipping.Add(session.Participants[i]);
            }
        }

        var skip = _skipping.Count > 0 && _skipping.Count >= session.Participants.Count;
        CutsceneSkipPacket packet = new()
        {
            ProcessId = session.HostProcessId,
            Skip = skip,
            PlayersCount = session.Participants.Count,
            SkippingNetIds = [.. _skipping]
        };

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);

        if (skip)
        {
            PerformSkip(session);
            return;
        }

        ShowSkipTally(session, packet.PlayersCount, packet.SkippingNetIds);
    }

    /// <summary>
    /// Drops participants that died, extracted or left, so one player leaving cannot hold the vote open forever.
    /// </summary>
    private static void PruneParticipants(Session session)
    {
        var extracted = FikaGlobals.FikaGame?.ExtractedPlayers;
        for (var i = session.Participants.Count - 1; i >= 0; i--)
        {
            var netId = session.Participants[i];
            if (TryGetPlayer(netId, out var player) && player.HealthController.IsAlive
                && extracted?.Contains(netId) != true)
            {
                continue;
            }

            session.Participants.RemoveAt(i);
            session.SkipIntentions.Remove(netId);
        }
    }

    private static void ShowSkipTally(Session session, int playersCount, int[] skippingNetIds)
    {
        List<int> skipping = [];
        for (var i = 0; skippingNetIds != null && i < skippingNetIds.Length; i++)
        {
            if (TryGetPlayer(skippingNetIds[i], out var player))
            {
                skipping.Add(player.RaidId);
            }
        }

        Il2CppStructArray<int> raidIds = new(skipping.Count);
        for (var i = 0; i < skipping.Count; i++)
        {
            raidIds[i] = skipping[i];
        }

        GlobalEventsController.CreateEvent<CutsceneSkipIntentionEventFromServer>()
            .Invoke(session.LocalProcessId, playersCount, raidIds);
    }

    /// <summary>
    /// Ends the local process the way 1.1 does after a skip. It restores the damage coefficients, runs the end
    /// actions and raises the skip event the local <see cref="CutscenesClientController"/> listens for.
    /// </summary>
    private void PerformSkip(Session session)
    {
        _sessions.Remove(session.HostProcessId);
        var serverController = _gameWorld.CutscenesServerController;
        if (serverController != null && TryGetLocalParticipantRaidId(session, out var raidId))
        {
            serverController.SkipCutscene(raidId);
        }
    }

    private static bool TryGetLocalParticipantRaidId(Session session, out int raidId)
    {
        raidId = 0;
        if (!CoopHandler.TryGetCoopHandler(out var coopHandler))
        {
            return false;
        }

        if (coopHandler.MyPlayer != null && session.Participants.Contains(coopHandler.MyPlayer.NetId))
        {
            raidId = coopHandler.MyPlayer.RaidId;
            return true;
        }

        for (var i = 0; i < session.Participants.Count; i++)
        {
            if (TryGetPlayer(session.Participants[i], out var player))
            {
                raidId = player.RaidId;
                return true;
            }
        }

        return false;
    }

    private Session FindByLocalProcess(int localProcessId)
    {
        foreach (var session in _sessions.Values)
        {
            if (session.LocalProcessId == localProcessId)
            {
                return session;
            }
        }

        return null;
    }

    private static bool TryGetMyNetId(out int netId)
    {
        netId = 0;
        if (!CoopHandler.TryGetCoopHandler(out var coopHandler) || coopHandler.MyPlayer == null)
        {
            return false;
        }

        netId = coopHandler.MyPlayer.NetId;
        return true;
    }

    private static bool TryGetPlayer(int netId, out FikaPlayer player)
    {
        player = null;
        return CoopHandler.TryGetCoopHandler(out var coopHandler)
            && coopHandler.Players.TryGetValue(netId, out player)
            && player != null;
    }

    private static bool TryGetNetId(int raidId, out int netId)
    {
        netId = 0;
        if (!CoopHandler.TryGetCoopHandler(out var coopHandler))
        {
            return false;
        }

        for (var i = 0; i < coopHandler.HumanPlayers.Count; i++)
        {
            var player = coopHandler.HumanPlayers[i];
            if (player.RaidId == raidId)
            {
                netId = player.NetId;
                return true;
            }
        }

        return false;
    }
}
