using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Comfort.Common;
using EFT;
using EFT.GameTriggers;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Fika.Core.Main.Components;

public sealed class FikaTriggerSync
{
    private static readonly HashSet<string> _ownerRunTypes =
    [
        nameof(HandlerRemoveItem),
        nameof(TriggerTakeWeaponInHandsZone),
        nameof(TriggerFlareSuccess)
    ];

    private static readonly HashSet<string> _playerRequirementTypes =
    [
        nameof(ItemTriggerRequirement),
        nameof(MultipleQuestTriggerRequirement),
        nameof(SkillTriggerRequirement)
    ];

    private static int _forceAuthority;
    private static int _explosionDepth;

    private readonly List<TriggerEventPacket> _pending = [];
    private readonly Action<FikaRaidStartedEvent> _onRaidStarted;
    private HashSet<string> _playerOutputs;
    private Dictionary<int, TriggerZone> _zones;
    private bool _raidStarted;

    private FikaTriggerSync()
    {
        _onRaidStarted = OnRaidStarted;
        FikaEventDispatcher.SubscribeEvent(_onRaidStarted);
    }

    public static FikaTriggerSync Instance { get; private set; }

    /// <summary>
    ///     True on a client of a Fika raid
    /// </summary>
    public static bool ActiveOnClient
    {
        get
        {
            return Instance != null && FikaBackendUtils.IsClient;
        }
    }

    /// <summary>
    ///     True while a handler that every machine runs for its own player is subscribing
    /// </summary>
    public static bool ForceAuthority
    {
        get
        {
            return _forceAuthority > 0;
        }
    }

    /// <summary>
    ///     True while a scripted explosion deals its damage
    /// </summary>
    public static bool InTriggerExplosion
    {
        get
        {
            return _explosionDepth > 0;
        }
    }

    /// <summary>
    ///     Create the instance for a new Fika world. The map's scripts start emitting while the world loads, so it has to exist
    ///     from world creation
    /// </summary>
    public static void Create()
    {
        Instance?.Dispose();
        Instance = new FikaTriggerSync();
    }

    public void Dispose()
    {
        FikaEventDispatcher.UnsubscribeEvent(_onRaidStarted);
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public static void BeginForceAuthority()
    {
        _forceAuthority++;
    }

    public static void EndForceAuthority()
    {
        _forceAuthority--;
    }

    public static void BeginExplosion()
    {
        _explosionDepth++;
    }

    public static void EndExplosion()
    {
        _explosionDepth--;
    }

    /// <summary>
    ///     Check whether a handler aimed at one player runs here. In a Fika raid it runs only on the machine that owns the
    ///     player, and the host owns the bots
    /// </summary>
    /// <param name="raidId">Raid id of the player the trigger came from</param>
    /// <returns>True when the handler should run on this machine</returns>
    public static bool RunsForOwner(int raidId)
    {
        if (Instance == null)
        {
            return true;
        }

        var world = Singleton<GameWorld>.Instance;
        var player = raidId == 0 || world == null ? null : world.GetAlivePlayerByRaidID(raidId);
        return player != null && (player.IsYourPlayer || (FikaBackendUtils.IsServer && player.IsAI));
    }

    public static bool RunsForOwner(IPlayer player)
    {
        return Instance == null || (player != null && (player.IsYourPlayer || (FikaBackendUtils.IsServer && player.IsAI)));
    }

    /// <summary>
    ///     Check whether a requirement handler runs here. Checks on the player's items, quests or skills run on the machine
    ///     that owns the player, checks on the world run on the host
    /// </summary>
    /// <param name="requirements">Requirements of the handler</param>
    /// <param name="raidId">Raid id of the player the trigger came from</param>
    /// <returns>True when the handler should run on this machine</returns>
    public static bool RunsRequirementCheck(IEnumerable<ITriggerRequirement> requirements, int raidId)
    {
        if (Instance == null)
        {
            return true;
        }

        return ChecksPlayer(requirements) ? RunsForOwner(raidId) : FikaBackendUtils.IsServer;
    }

    /// <summary>
    ///     Send a trigger the host raised to every client
    /// </summary>
    /// <param name="triggerEvent">Trigger the host raised</param>
    public void OnHostTrigger(TriggerEvent triggerEvent)
    {
        TriggerEventPacket packet = new()
        {
            TriggerId = triggerEvent.TriggerId,
            OriginRaidId = triggerEvent.OriginPlayerRaidId
        };

        if (!_raidStarted)
        {
            _pending.Add(packet);
            return;
        }

        FikaGlobals.NetworkManager?.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public void ReceiveTriggerEvent(TriggerEventPacket packet)
    {
        if (!_raidStarted)
        {
            _pending.Add(packet);
            return;
        }

        Raise(packet);
    }

    /// <summary>
    ///     Ask the host to raise a trigger the local player caused. The host decides which ones a player may raise
    /// </summary>
    /// <param name="triggerId">Trigger the client emitted</param>
    /// <param name="originRaidId">Raid id of the player the trigger came from</param>
    public void RequestFromClient(string triggerId, int originRaidId)
    {
        if (string.IsNullOrEmpty(triggerId) || !CoopHandler.TryGetCoopHandler(out var coopHandler) || coopHandler.MyPlayer == null
            || coopHandler.MyPlayer.RaidId != originRaidId)
        {
            return;
        }

        TriggerRequestPacket packet = new()
        {
            TriggerId = triggerId,
            NetId = originRaidId
        };

        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    public void ReceiveRequest(TriggerRequestPacket packet)
    {
        var world = Singleton<GameWorld>.Instance;
        // Clients also send what the host raises itself, like door and switch pushes, and those are dropped here
        if (world == null || world.TriggersEmitter == null || world.GetAlivePlayerByRaidID(packet.NetId) == null
            || !PlayerOutputs.Contains(packet.TriggerId))
        {
            return;
        }

        world.TriggersEmitter.Emit(packet.TriggerId, packet.NetId);
    }

    /// <summary>
    ///     Decide whether a zone runs its own enter or exit for a collider. The host owns every zone, clients report their own
    ///     player and the host ignores the stand-ins of remote players
    /// </summary>
    /// <param name="zone">Zone the collider entered or left</param>
    /// <param name="other">Collider that entered or left</param>
    /// <param name="entered">True for an enter, false for an exit</param>
    /// <returns>True when the zone should run its own handling</returns>
    public bool HandleZoneCollision(TriggerZone zone, Collider other, bool entered)
    {
        var world = Singleton<GameWorld>.Instance;
        var player = world == null ? null : world.GetPlayerByCollider(other);
        if (player == null)
        {
            return true;
        }

        if (FikaBackendUtils.IsClient)
        {
            if (player.IsYourPlayer)
            {
                TriggerZonePresencePacket packet = new()
                {
                    ZoneKey = ZoneKey(zone),
                    NetId = player.RaidId,
                    Entered = entered
                };

                FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
            }

            return false;
        }

        return player.IsYourPlayer || player.IsAI;
    }

    public void ReceiveZonePresence(TriggerZonePresencePacket packet)
    {
        var world = Singleton<GameWorld>.Instance;
        var player = world == null ? null : world.GetAlivePlayerByRaidID(packet.NetId);
        var zone = FindZone(packet.ZoneKey);
        if (player == null || zone == null)
        {
            return;
        }

        if (packet.Entered)
        {
            zone._playersInside.Add(player.PlayerId);
            zone.OnTriggerEnterAuthority(player);
        }
        else
        {
            zone._playersInside.Remove(player.PlayerId);
            zone.OnTriggerExitAuthority(player);
        }
    }

    private void OnRaidStarted(FikaRaidStartedEvent raidStarted)
    {
        _raidStarted = true;
        for (var i = 0; i < _pending.Count; i++)
        {
            var packet = _pending[i];
            if (FikaBackendUtils.IsServer)
            {
                FikaGlobals.NetworkManager?.SendData(ref packet, DeliveryMethod.ReliableOrdered);
            }
            else
            {
                Raise(packet);
            }
        }

        _pending.Clear();
    }

    private static void Raise(TriggerEventPacket packet)
    {
        if (Singleton<GameWorld>.Instance == null)
        {
            return;
        }

        new TriggerEvent
        {
            TriggerId = packet.TriggerId,
            OriginPlayerRaidId = packet.OriginRaidId
        }.Invoke();
    }

    private HashSet<string> PlayerOutputs
    {
        get
        {
            if (_playerOutputs == null)
            {
                BuildFromRegistry();
            }

            return _playerOutputs;
        }
    }

    private TriggerZone FindZone(int key)
    {
        if (_zones == null)
        {
            BuildFromRegistry();
        }

        return _zones.TryGetValue(key, out var zone) && zone != null ? zone : null;
    }

    private void BuildFromRegistry()
    {
        _playerOutputs = [];
        _zones = [];
        foreach (var entity in LocationScene.GetAllObjectsNoBehaviour<ITriggerEntity>())
        {
            if (entity == null)
            {
                continue;
            }

            var className = ClassName(entity.Pointer);
            if (className == nameof(TriggerZone))
            {
                TriggerZone zone = new(entity.Pointer);
                if (!_zones.TryAdd(ZoneKey(zone), zone))
                {
                    FikaGlobals.LogWarning($"Two trigger zones share the key of '{zone._triggerId}' at {zone.transform.position}");
                }

                continue;
            }

            var fromPlayer = className switch
            {
                nameof(HandlerRequirements) => ChecksPlayer(new HandlerRequirements(entity.Pointer)._triggerRequirement),
                nameof(HandlerRequirementsWithFailedTrigger) => ChecksPlayer(new HandlerRequirementsWithFailedTrigger(entity.Pointer)._triggerRequirement),
                _ => entity.IsClientAuthority || _ownerRunTypes.Contains(className)
            };

            if (!fromPlayer)
            {
                continue;
            }

            foreach (var triggerId in entity.OutputTriggerIds)
            {
                if (!string.IsNullOrEmpty(triggerId))
                {
                    _playerOutputs.Add(triggerId);
                }
            }
        }
    }
    
    private static bool ChecksPlayer(IEnumerable<ITriggerRequirement> requirements)
    {
        if (requirements == null)
        {
            return false;
        }

        foreach (var requirement in requirements)
        {
            if (requirement != null && _playerRequirementTypes.Contains(ClassName(requirement.Pointer)))
            {
                return true;
            }
        }

        return false;
    }

    private static string ClassName(IntPtr pointer)
    {
        return Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(pointer)));
    }

    /// <summary>
    ///     Get the id a client sends the host to name a zone. Trigger ids repeat between zones, so the position rounded to
    ///     10 cm is part of it
    /// </summary>
    /// <param name="zone">Zone to get the id for</param>
    /// <returns>Id that is the same on the host and every client</returns>
    private static int ZoneKey(TriggerZone zone)
    {
        // Yes, this is how BSG calculates it I guess.. I hate it too
        var hash = 23;
        foreach (var character in zone._triggerId ?? string.Empty)
        {
            hash = hash * 31 + character;
        }

        var position = zone.transform.position;
        hash = hash * 31 + Mathf.RoundToInt(position.x * 10f);
        hash = hash * 31 + Mathf.RoundToInt(position.y * 10f);
        hash = hash * 31 + Mathf.RoundToInt(position.z * 10f);
        return hash;
    }
}
