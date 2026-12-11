using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using CommonAssets.Scripts.Cutscenes;
using Diz.LanguageExtensions;
using EFT;
using EFT.Quests;
using EFT.Interactive;
using EFT.InventoryLogic;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;

namespace Fika.Core.Main.Components;

public class FikaFinalMissionDirector
{
    public static FikaFinalMissionDirector Instance { get; private set; }

    // The live server ends a fixed time cutscene this long after its duration. Offline it reads as zero
    private const float LagCompensation = 2f;
    private const float CheckInterval = 1f;
    // The key to the pier gate is the last thing the map hands out before the boat
    private const string PierDoorKey = "6866adbe09b973bf45094339";

    // Used only when the scene's own list cannot be read
    private static readonly string[] FallbackKeptSlots =
    [
        "Dogtag",
        "SecuredContainer",
        "FaceCover",
        "Eyewear",
        "TacticalVest",
        "ArmBand",
        "ArmorVest",
    ];

    private readonly GameWorld _world;
    private readonly bool _isServer;
    // Host only, gear still waiting for a cabinet and every placement made so far
    private readonly Dictionary<int, byte[]> _unplaced = [];
    private readonly List<FinalMissionPacket> _placements = [];
    // Placements waiting for this machine's cabinets to load, and the players already placed here
    private readonly List<FinalMissionPacket> _toPlace = [];
    private readonly HashSet<int> _placed = [];

    private bool _initialised;
    private MapTimelinesBank _bank;
    private FinallExitZone _zone;
    private TakeInventoryFromConnectedPlayer _taker;
    private string _timerCutsceneId;
    private List<WorldInteractiveObject> _gates;
    private float _nextCheck;
    private bool _introStarted;
    private bool _timerCutsceneSeen;
    private bool _zoneArmed;
    private bool _stateSent;
    private bool _evacuated;
    private bool _resendPlacements;

    private FikaFinalMissionDirector(GameWorld world)
    {
        _world = world;
        _isServer = FikaBackendUtils.IsServer;
    }

    public static void Create(GameWorld world)
    {
        Instance = new FikaFinalMissionDirector(world);
    }

    public void Tick()
    {
        if (!Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance.Pointer != _world.Pointer)
        {
            return;
        }

        if (!_initialised)
        {
            Initialise();
            return;
        }

        if (_bank == null || !CoopHandler.TryGetCoopHandler(out var coopHandler))
        {
            return;
        }

        // A headless host has no player of its own. It still makes the host decisions and skips the own player steps.
        var myPlayer = coopHandler.MyPlayer;
        if (myPlayer == null && !_isServer)
        {
            return;
        }

        var server = _world.CutscenesServerController;
        var client = _world.CutscenesClientController;
        if (server == null || client == null)
        {
            return;
        }

        PlaceGear(coopHandler);

        if (!_introStarted)
        {
            PrepareIntro(coopHandler, server, client);
            return;
        }

        if (Time.time < _nextCheck)
        {
            return;
        }

        _nextCheck = Time.time + CheckInterval;
        if (_zoneArmed && myPlayer != null)
        {
            UpdateExitState(myPlayer);
        }

        if (!_isServer)
        {
            return;
        }

        if (_zoneArmed)
        {
            Evacuation(coopHandler);
            return;
        }

        if (_zone == null)
        {
            return;
        }

        // The exit only matters once the attack cutscene has run
        if (!_timerCutsceneSeen)
        {
            _timerCutsceneSeen = AnyProcessRuns(server, _timerCutsceneId);
            return;
        }

        if (server._cutsceneProcesses.Count == 0)
        {
            ArmWhenGateOpens(coopHandler);
        }
    }

    public void OnPacketReceived(FinalMissionPacket packet)
    {
        switch (packet.Type)
        {
            case FinalMissionPacket.EType.Stow:
                if (_isServer)
                {
                    _unplaced[packet.NetId] = packet.Items;
                    // A player who joined after the earlier placements were sent needs them too
                    _resendPlacements = true;
                }
                break;
            case FinalMissionPacket.EType.Stowed:
                _toPlace.Add(packet);
                break;
            case FinalMissionPacket.EType.ZoneArmed:
                if (_zone != null && !_zoneArmed)
                {
                    _zoneArmed = true;
                    _introStarted = true;
                    _zone.InitZoneClient(packet.Seats);
                    FikaGlobals.LogInfo($"Final mission: exit zone armed by the host, seats={packet.Seats}");
                }
                break;
            // A player who died while the host's decision was on its way keeps the death
            case FinalMissionPacket.EType.BadEnd:
                if (TryGetMyPlayer(packet.NetId, out var badEndPlayer) && badEndPlayer.HealthController.IsAlive)
                {
                    FikaGlobals.LogInfo("Final mission: the host gave this player the bad end");
                    _zone.ImmediateBadEndForPlayer(badEndPlayer);
                }
                break;
            case FinalMissionPacket.EType.Evacuate:
                if (TryGetMyPlayer(packet.NetId, out var evacuee) && evacuee.HealthController.IsAlive)
                {
                    FikaGlobals.LogInfo($"Final mission: the host evacuates this player with '{packet.CutsceneId}'");
                    // The escape counts once the ending starts, so nothing during the boat scene may kill the player
                    evacuee.ActiveHealthController?.SetDamageCoeff(0f);
                    _zone.ActivateCutsceneForPlayer(evacuee, packet.CutsceneId);
                }
                break;
        }
    }

    private void Initialise()
    {
        if (FikaGlobals.FikaGame is not AbstractGame game)
        {
            return;
        }

        // The host's own setup finishes seconds after the clients drop in, so it goes by the start time it gave them
        if (_isServer ? !ClientsStarted() : game.Status != GameStatus.Started)
        {
            return;
        }

        _initialised = true;
        _bank = UnityEngine.Object.FindFirstObjectByType<MapTimelinesBank>();
        if (_bank == null)
        {
            return;
        }

        _zone = UnityEngine.Object.FindFirstObjectByType<FinallExitZone>();
        _taker = UnityEngine.Object.FindFirstObjectByType<TakeInventoryFromConnectedPlayer>();
        var timer = UnityEngine.Object.FindFirstObjectByType<StartCutsceneByTimer>();
        _timerCutsceneId = timer == null ? null : timer.cutsceneId;
        if (_world.CutscenesServerController != null)
        {
            _world.CutscenesServerController._lagTimeCompensation = LagCompensation;
        }

        FikaGlobals.LogInfo($"Final mission: {_bank.timelines.Count} timelines, exit zone {(_zone == null ? "missing" : "found")}");

        // Live holds the bots from the waiting room on, so the host raises the intro's own bot lock as soon as Terminal is up
        if (_isServer && UnityEngine.Object.FindFirstObjectByType<StartCutsceneByStartRaid>() != null)
        {
            new CutSceneChangeBotState { IsActive = false }.Invoke();
            FikaGlobals.LogInfo("Final mission: bots held until the intro");
        }
    }

    private void PrepareIntro(CoopHandler coopHandler, CutscenesServerController server, CutscenesClientController client)
    {
        // The controllers' own Init runs async after the game starts, so both must have found the bank first
        if (!_isServer || server._timelinesMapBank == null || client._timelinesMapBank == null)
        {
            return;
        }

        // Live starts the intro with the raid, the gear already came off before anyone spawned
        _introStarted = true;
        if (UnityEngine.Object.FindFirstObjectByType<StartCutsceneByStartRaid>() == null)
        {
            FikaGlobals.LogInfo("Final mission: no start raid marker, intro skipped");
            return;
        }

        // Live plays one intro for the whole group
        var ids = new Il2CppSystem.Collections.Generic.List<int>();
        foreach (var player in HumanPlayers(coopHandler))
        {
            ids.Add(player.PlayerId);
        }

        var intro = _bank.timelines[0].cutsceneId;
        var process = server.StartCutscene(intro, ids, false, false, 0f);
        FikaGlobals.LogInfo($"Final mission: intro '{intro}' for {ids.Count} player(s) {(process == null ? "refused" : "started")}");
    }

    /// <summary>
    /// Takes the gear off the local player's profile before it spawns, as the server's take away does when a player
    /// connects, and hands it to the host for a private cabinet.
    /// </summary>
    public static void StripProfile(Profile profile, int netId)
    {
        var taker = UnityEngine.Object.FindFirstObjectByType<TakeInventoryFromConnectedPlayer>();
        if (taker == null)
        {
            return;
        }

        var kept = KeptSlots(taker);
        var candidates = new List<Item>();
        var equipment = profile.Inventory.Equipment;
        foreach (var name in InventoryEquipment.AllSlotNames)
        {
            var slot = equipment.GetSlot(name);
            var item = slot == null ? null : slot.ContainedItem;
            if (item == null)
            {
                continue;
            }

            // A kept rig or secure container stays on the player but is emptied. Plates and inserts sit in its slots and stay
            if (kept.Contains(name.ToString()))
            {
                candidates.AddRange(GridContents(item));
                continue;
            }

            // The game reads the special slots off the pockets item every frame, so pockets are emptied instead
            if (name == EquipmentSlot.Pockets)
            {
                candidates.AddRange(Contents(item));
                continue;
            }

            candidates.Add(item);
        }

        var taken = new List<Item>();
        foreach (var item in candidates)
        {
            var address = item.CurrentAddress;
            if (address == null || address.RemoveWithoutRestrictions(item).Failed)
            {
                FikaGlobals.LogWarning($"Final mission: could not take '{item.TemplateId}' off the profile");
                continue;
            }

            taken.Add(item);
        }

        var writer = new NetDataWriter();
        writer.Put(taken.Count);
        foreach (var item in taken)
        {
            writer.PutItem(item);
        }

        FinalMissionPacket packet = new()
        {
            Type = FinalMissionPacket.EType.Stow,
            NetId = netId,
            Items = writer.CopyData()
        };

        FikaGlobals.LogInfo($"Final mission: took {taken.Count} item(s) off the profile before spawn, kept {string.Join(", ", kept)}");
        if (FikaBackendUtils.IsServer)
        {
            Instance?.OnPacketReceived(packet);
            return;
        }

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    // The cabinets only get an item owner once the loot is in. The host picks one per player, then every machine
    // fills its own copy, since the owner's later inventory operations replay on every machine
    private void PlaceGear(CoopHandler coopHandler)
    {
        if (_taker == null || !_taker.containers.Any(c => c != null && c.ItemOwner != null))
        {
            return;
        }

        if (_isServer)
        {
            foreach (var (netId, items) in _unplaced)
            {
                var container = FreeContainer();
                container?.Init(netId);
                FinalMissionPacket placement = new()
                {
                    Type = FinalMissionPacket.EType.Stowed,
                    NetId = netId,
                    ContainerId = container == null ? string.Empty : container.Id,
                    Items = items
                };

                _placements.Add(placement);
                _toPlace.Add(placement);
                _resendPlacements = true;
            }

            _unplaced.Clear();
            if (_resendPlacements)
            {
                _resendPlacements = false;
                foreach (var placement in _placements)
                {
                    var packet = placement;
                    FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
                }
            }
        }

        foreach (var placement in _toPlace)
        {
            Place(placement, coopHandler);
        }

        _toPlace.Clear();
    }

    private void Place(FinalMissionPacket placement, CoopHandler coopHandler)
    {
        if (!_placed.Add(placement.NetId))
        {
            return;
        }

        var container = FindContainer(placement.ContainerId);
        var root = container == null ? null : container.ItemOwner?.RootItem.TryCast<CompoundItem>();
        if (root == null || root.Grids == null)
        {
            FikaGlobals.LogError($"Final mission: no cabinet for net id {placement.NetId}, their gear is lost for this raid");
            return;
        }

        // The host's loot snapshot can already carry the cabinet's contents
        var present = new HashSet<string>();
        foreach (var item in root.GetAllItems())
        {
            present.Add(item.Id.ToString());
        }

        var reader = new NetDataReader(placement.Items);
        var count = reader.GetInt();
        var added = 0;
        for (var i = 0; i < count; i++)
        {
            var item = reader.GetItem();
            if (present.Contains(item.Id.ToString()))
            {
                continue;
            }

            if (root.Grids.Any(grid => !grid.AddAnywhere(item, EErrorHandlingType.Ignore).Failed))
            {
                added++;
                continue;
            }

            FikaGlobals.LogError($"Final mission: no room for '{item.TemplateId}' in {container.Id}");
        }

        // The gear left the profile before the player's search controller existed, so it stays hidden until the player searches the cabinet
        container.Init(placement.NetId);

        FikaGlobals.LogInfo($"Final mission: placed {added} of {count} item(s) for net id {placement.NetId} in {container.Id}");
    }

    // Live starts the evacuation clock once the pier gate is opened. The gate is found by the key it takes, without
    // one the zone arms when someone steps in
    private void ArmWhenGateOpens(CoopHandler coopHandler)
    {
        if (_gates == null)
        {
            _gates = [];
            foreach (var door in UnityEngine.Object.FindObjectsOfType<WorldInteractiveObject>(true))
            {
                if (door.KeyId == PierDoorKey)
                {
                    _gates.Add(door);
                }
            }

            if (_gates.Count == 0)
            {
                FikaGlobals.LogError("Final mission: no door takes the pier key, arming on zone entry instead");
            }
        }

        var open = _gates.Any(gate => gate.DoorState == EDoorState.Open);
        if (!open && !(_gates.Count == 0 && HumanPlayers(coopHandler).Any(p => InZone(p.Position))))
        {
            return;
        }

        _zoneArmed = true;
        _zone.InitZoneServer();
        // Everyone in the group gets a seat, so the seat counter never shows the boat as too full
        _zone._playersToEvacuate = Math.Max(_zone._playersToEvacuate, coopHandler.HumanPlayers.Count);
        FinalMissionPacket packet = new()
        {
            Type = FinalMissionPacket.EType.ZoneArmed,
            Seats = _zone._playersToEvacuate
        };
        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        FikaGlobals.LogInfo($"Final mission: exit zone armed, seats={_zone._playersToEvacuate} timer={_zone.evacuateTimer}");
    }

    // The zone's enter and exit callbacks are server only, so each machine sends its own player's exit panel state.
    // The exit timer panel stays up until it gets notInZone
    private void UpdateExitState(FikaPlayer player)
    {
        if (_zone == null)
        {
            return;
        }

        var inZone = InZone(player.Position);
        if (inZone == _stateSent)
        {
            return;
        }

        _stateSent = inZone;
        var status = !inZone ? EFinalExitStatus.notInZone : HasRequiredItems(player) ? EFinalExitStatus.available : EFinalExitStatus.noItem;
        new ChangeFinalExitStateEvent { playerId = player.PlayerId, exitStatus = status }.Invoke();
    }

    // The zone counts its clock but only the server acts when it runs out. Everyone in the zone with the quest items
    // gets the ending their own story earned, everyone else a bad end. The cutscene's exit action ends the raid
    private void Evacuation(CoopHandler coopHandler)
    {
        if (_evacuated || !_zone._evacuateInitialized)
        {
            return;
        }

        _evacuated = true;
        // Every player is judged before any ending starts, so one player's cutscene cannot change another's result
        List<FinalMissionPacket> decisions = [];
        foreach (var player in HumanPlayers(coopHandler))
        {
            var inZone = InZone(player.Position);
            var hasItems = inZone && HasRequiredItems(player);
            // No ending task in progress means no ending cutscene, and an empty one would leave the player standing in the raid
            var cutscene = hasItems ? _zone.GetVariantCutsceneId(player) : null;
            FinalMissionPacket packet;
            if (!string.IsNullOrEmpty(cutscene))
            {
                FikaGlobals.LogInfo($"Final mission: evacuating {player.Profile.Nickname} with '{cutscene}'");
                packet = new()
                {
                    Type = FinalMissionPacket.EType.Evacuate,
                    NetId = player.NetId,
                    CutsceneId = cutscene
                };
            }
            else
            {
                var reason = !inZone ? "is outside the zone" : hasItems ? "is on no ending task" : "has no quest item";
                FikaGlobals.LogInfo($"Final mission: {player.Profile.Nickname} at {player.Position} {reason}, bad end");
                packet = new()
                {
                    Type = FinalMissionPacket.EType.BadEnd,
                    NetId = player.NetId
                };
            }

            decisions.Add(packet);
        }

        // Both are the server telling one player's client what happens to it, so each machine acts for its own player
        var myNetId = coopHandler.MyPlayer.NetId;
        foreach (var decision in decisions.OrderBy(decision => decision.NetId == myNetId))
        {
            var packet = decision;
            if (packet.NetId == myNetId)
            {
                OnPacketReceived(packet);
                continue;
            }

            FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        }
    }

    private static bool ClientsStarted()
    {
        var server = Singleton<FikaServer>.Instance;
        return server != null && server.HostReady && server.GameStartTime.HasValue
            && DateTimeExtensions.UtcNow.ToManaged() >= server.GameStartTime.Value;
    }

    private bool TryGetMyPlayer(int netId, out FikaPlayer player)
    {
        player = null;
        if (_zone == null || !CoopHandler.TryGetCoopHandler(out var coopHandler) || coopHandler.MyPlayer == null
            || coopHandler.MyPlayer.NetId != netId)
        {
            return false;
        }

        player = coopHandler.MyPlayer;
        return true;
    }

    private static List<FikaPlayer> HumanPlayers(CoopHandler coopHandler)
    {
        var extracted = FikaGlobals.FikaGame?.ExtractedPlayers;
        return coopHandler.HumanPlayers
            .Where(p => p != null && p.HealthController.IsAlive && extracted?.Contains(p.NetId) != true)
            .OrderBy(p => p.NetId)
            .ToList();
    }

    private static bool AnyProcessRuns(CutscenesServerController server, string cutsceneId)
    {
        if (string.IsNullOrEmpty(cutsceneId))
        {
            return false;
        }

        foreach (var process in server._cutsceneProcesses.Values)
        {
            if (process != null && process.currentCutsceneId == cutsceneId)
            {
                return true;
            }
        }

        return false;
    }

    private PrivateLootableContainer FreeContainer()
    {
        var chosen = _taker.GetRandomFreeContainer();
        if (chosen != null && chosen.ItemOwner != null)
        {
            return chosen;
        }

        foreach (var container in _taker.containers)
        {
            if (container != null && container.playerId == 0 && container.ItemOwner != null)
            {
                return container;
            }
        }

        FikaGlobals.LogWarning("Final mission: no free private container left");
        return null;
    }

    private PrivateLootableContainer FindContainer(string containerId)
    {
        if (_taker == null || string.IsNullOrEmpty(containerId))
        {
            return null;
        }

        foreach (var container in _taker.containers)
        {
            if (container != null && container.Id == containerId)
            {
                return container;
            }
        }

        return null;
    }

    private static List<Item> GridContents(Item container)
    {
        var contents = new List<Item>();
        var compound = container.TryCast<CompoundItem>();
        if (compound == null || compound.Grids == null)
        {
            return contents;
        }

        foreach (var grid in compound.Grids)
        {
            foreach (var item in grid.Items)
            {
                contents.Add(item);
            }
        }

        return contents;
    }

    private static List<Item> Contents(Item container)
    {
        var contents = GridContents(container);
        var compound = container.TryCast<CompoundItem>();
        if (compound == null)
        {
            return contents;
        }

        if (compound.Slots != null)
        {
            foreach (var slot in compound.Slots)
            {
                if (slot.ContainedItem != null)
                {
                    contents.Add(slot.ContainedItem);
                }
            }
        }

        return contents;
    }

    private static HashSet<string> KeptSlots(TakeInventoryFromConnectedPlayer taker)
    {
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var listed = taker._slotsToIgnoreFirstPart;
            if (listed != null)
            {
                foreach (var slot in listed)
                {
                    kept.Add(slot);
                }
            }
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError($"Final mission: could not read the scene's kept slots: {ex.Message}");
        }

        if (kept.Count > 0)
        {
            return kept;
        }

        FikaGlobals.LogWarning("Final mission: the scene listed no slots to keep, using the known set");
        foreach (var slot in FallbackKeptSlots)
        {
            kept.Add(slot);
        }

        return kept;
    }

    private bool InZone(Vector3 position)
    {
        foreach (var collider in _zone.GetComponentsInChildren<Collider>(true))
        {
            if (collider.bounds.Contains(position))
            {
                return true;
            }
        }

        return false;
    }

    // Each requirement belongs to one ending's finisher task, only the task the player is on asks for its item
    private bool HasRequiredItems(Player player)
    {
        var requirements = _zone.questItemsRequirements;
        for (var i = 0; requirements != null && i < requirements.Count; i++)
        {
            if (!OnQuest(player, requirements[i].questId))
            {
                continue;
            }

            var items = player.Profile.Inventory.GetAllItemByTemplate(requirements[i].itemId);
            if ((items == null || !items.Any()) && !ReportedHeld(player, requirements[i].itemId.ToString()))
            {
                return false;
            }
        }

        return true;
    }

    // Quest item pick ups are not replicated, so the host's copy of a client never carries one.
    // The client reports the quest items it holds
    private static bool ReportedHeld(Player player, string templateId)
    {
        if (player is not FikaPlayer fikaPlayer || fikaPlayer.QuestController is not ObservedQuestController quests || quests.HeldQuestItems == null)
        {
            return false;
        }

        foreach (var held in quests.HeldQuestItems)
        {
            if (held.TemplateId.ToString() == templateId)
            {
                return true;
            }
        }

        return false;
    }

    private static bool OnQuest(Player player, string questId)
    {
        foreach (var quest in player.Profile.QuestsData)
        {
            if (quest.Id == questId)
            {
                return quest.Status == EQuestStatus.Started || quest.Status == EQuestStatus.AvailableForFinish;
            }
        }

        return false;
    }
}
