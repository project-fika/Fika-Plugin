using CommonAssets.Scripts.Game;
using EFT.Ballistics;
using EFT.BufferZone;
using JsonType;
using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.MovingPlatforms;
using EFT.SynchronizableObjects;
using Fika.Core.Main.Components;
using Fika.Core.Main.FreeCamera;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using HarmonyLib;
using Il2CppSystems.Effects;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.ClientClasses;

/// <summary>
/// <see cref="ClientLocalGameWorld"/> used in Fika for clients to override methods and logic
/// </summary>
public class FikaClientGameWorld : ClientLocalGameWorld
{
    public FikaClientGameWorld(IntPtr pointer) : base(pointer)
    {
    }

    public FikaClientWorld FikaClientWorld { get; private set; }
    public Dictionary<int, Turnable> TurnableDict => (Turnables).ToManagedDictionary();

    public static FikaClientGameWorld Create(GameObject gameObject, ObjectsFactory objectsFactory, EUpdateQueue updateQueue, Il2CppSystem.Nullable<MongoID> currentProfileId)
    {
        var gameWorld = gameObject.AddComponent<FikaClientGameWorld>();
        gameWorld.ObjectsFactory = objectsFactory;
        gameWorld._updateQueue = updateQueue;
        gameWorld.SpeakerManager = gameObject.AddComponent<SpeakerManager>();
        gameWorld.ExfiltrationController = new ExfiltrationController();
        gameWorld.RaidDialogEntryController = new RaidDialogEntryController();
        gameWorld.BufferZoneController = new BufferZoneController();
        gameWorld.CurrentProfileId = currentProfileId;
        gameWorld.UnityTickListener = GameWorldUnityTickListener.Create(gameObject, gameWorld);
        gameWorld.AudioSourceCulling = gameObject.GetOrAddComponent<AudioSourceCulling>();
        gameWorld.FikaClientWorld = FikaClientWorld.Create(gameWorld);
        Singleton<FikaClientGameWorld>.Create(gameWorld);
        FikaTriggerSync.Create();
        return gameWorld;
    }

    /// <summary>
    ///     Unregister every player so a rebuilt game can register the same profiles again
    /// </summary>
    public void UnregisterAllPlayers()
    {
        var players = RegisteredPlayers;
        for (var i = players.Count - 1; i >= 0; i--)
        {
            UnregisterPlayer(players[i]);
        }

        // The spawn queue skips every profile in here, so the players the host sends again would never spawn
        _allPlayersEverExistedByRaidId.Clear();
        _allPlayersEverExistedByProfileId.Clear();
        // Keyed by net id, so a player the host sends again as dead would fail to create its corpse
        ObservedPlayersCorpses.Clear();
    }

    /// <summary>
    ///     Clear what a rebuilt game creates again. The map, its pools and its bundles stay loaded
    /// </summary>
    public void PrepareForFastRejoin()
    {
        // It sends through the client that is destroyed next
        FikaClientWorld.enabled = false;

        MainPlayer = null;
        DestroyAllLoot();
        // It leaves the containers. They get new contents from the host, and an item that is in the old ones as well is then found
        // there: the operations of the others move that copy, and the real one stays where it was
        UnregisterLoot();
        // The host's loot fills these again, and document rolls refer to positions in the second one
        _questLootItems.Clear();
        _battlePassDocumentLootItems.Clear();
        SynchronizableObjectLogicProcessor?.ClearActiveData();
        // Disposing the controller leaves its BTR in the scene, and the host sends the BTR again
        var btrView = BtrController?.BtrView;
        BtrController?.Dispose();
        BtrController = null;
        if (btrView != null)
        {
            Destroy(btrView.gameObject);
        }
        CutscenesClientController?.Dispose();
        // The rebuilt game creates a new one, and this one's audio culling would keep reading the radios after the raid
        ClientBroadcastSyncController?.Dispose();
        ClientBroadcastSyncController = null;
        // It stays subscribed to the transit events and would handle the points sent for the rebuilt game
        TransitController?.Dispose();
        TransitController = null;
        // An interaction the replaced player left unfinished keeps a door or container interacting, and those offer no actions.
        // The host sends every state that differs from the start of the raid
        foreach (var interactive in World._interactableObjectsForNetSync)
        {
            interactive.StopAllCoroutines();
            interactive._waitingServerMotionStart = false;
            interactive._interaction = new();
            interactive._previousInteraction = new();
            interactive._InteractingPlayer_k__BackingField = null;
            interactive.ResetToInitialState();
        }
        
        var freeCameraController = GetComponent<FreeCameraController>();
        if (freeCameraController != null)
        {
            DestroyImmediate(freeCameraController);
        }
    }

    public override void ShotDelegate(Shot shotResult)
    {
        if (!shotResult.IsFlyingOutOfTime)
        {
            DamageInfo damageInfoStruct = new(EDamageType.Bullet, shotResult);
            ShotId shotIdStruct = new(shotResult.Ammo.Id, shotResult.FragmentIndex);
            var shotInfoClass = (shotResult.HittedBallisticCollider != null) ? shotResult.HittedBallisticCollider.ApplyHit(damageInfoStruct, shotIdStruct) : null;
            shotResult.AddClientHitPosition(shotInfoClass);
            var itemComponent = shotResult.Ammo.GetItemComponent<ExplosiveAmmoComponent>();
            if (itemComponent != null && shotResult.TimeSinceShot >= itemComponent.Template.FuzeArmTimeSec)
            {
                if (Singleton<Effects>.Instantiated)
                {
                    var explosionType = itemComponent.Template.ExplosionType;
                    if (!string.IsNullOrEmpty(explosionType) && shotResult.IsFirstHit)
                    {
                        Singleton<Effects>.Instance.EmitGrenade(explosionType, shotResult.HitPoint, shotResult.HitNormal, (float)(shotResult.IsForwardHit ? 1 : 0));
                    }
                    if (itemComponent.Template.ShowHitEffectOnExplode)
                    {
                        Singleton<Effects>.Instance.EffectsCommutator.PlayHitEffect(shotResult, shotInfoClass);
                    }
                }
                Grenade.Explosion(null, itemComponent, shotResult.HitPoint,
                    shotResult.Player.iPlayer.RaidId, SharedBallisticsCalculator,
                    shotResult.Weapon, shotResult.HitNormal * 0.08f, false);
                return;
            }
            if (Singleton<Effects>.Instantiated)
            {
                Singleton<Effects>.Instance.EffectsCommutator.PlayHitEffect(shotResult, shotInfoClass);
            }
        }
    }

    public override GrenadeFactory CreateGrenadeFactory()
    {
        return new FikaClientGrenadeFactory();
    }

    public override void PlayerTick(float dt)
    {
        for (var i = AllAlivePlayersList.Count - 1; i >= 0; i--)
        {
            var player = AllAlivePlayersList[i];

            if (!player.enabled)
            {
                continue;
            }

            try
            {
                player.UpdateTick();
            }
            catch (Exception ex)
            {
                FikaGlobals.LogError($"[{player.FullIdInfo}] tick operation exception: {ex}");
            }
        }
    }

    public override void AfterPlayerTick(float dt)
    {
        // Do nothing
    }

    public override void UpdateSynchronizableObjectLogic(float dt)
    {
        // Do nothing
    }

    public override void InitAirdrop(string lootTemplateId = null, bool takeNearbyPoint = false, Vector3 position = default)
    {
        // Do nothing
    }

    public override SynchronizableObjectLogicProcessor SyncObjectProcessorFactory()
    {
        ClientSynchronizableObjectLogicProcessor = new ClientSynchronizableObjectLogicProcessor
        {
            TripwireManager = new(Singleton<GameWorld>.Instance)
        };
        return ClientSynchronizableObjectLogicProcessor;
    }

    public override void Dispose()
    {
        // The game never removes its flare handlers, so they would keep every finished raid in memory
        Singleton<GlobalEventDispatcher>.Instance?.OnFlareDelegateField = null;
        base.Dispose();
        Singleton<FikaClientGameWorld>.Release(this);
        Fika.Core.Main.Patches.Airdrops.AirdropFlare.Clear();
        FikaTriggerSync.Instance?.Dispose();
        NetManagerUtils.DestroyNetManager(false);
        List<SynchronizableObject> syncObjects = [.. SynchronizableObjectLogicProcessor.GetSynchronizableObjects()];
        for (var i = 0; i < syncObjects.Count; i++)
        {
            var syncObject = syncObjects[i];
            // Unloading the map can destroy a tripwire before the world is disposed
            if (syncObject == null)
            {
                continue;
            }

            syncObject.OnUpdateRequired -= SynchronizableObjectLogicProcessor.UpdateRequiredHandler;
            if (syncObject.Logic != null)
            {
                syncObject.Logic.ReturnToPool();
            }

            syncObject.ReturnToPool();
        }
    }

    public override void PlantTripwire(Item item, int playerRaidId, Vector3 fromPosition, Vector3 toPosition)
    {
        // Do nothing
    }

    public override void TriggerTripwire(TripwireSynchronizableObject tripwire)
    {
        // Do nothing
    }

    public override void DeActivateTripwire(TripwireSynchronizableObject tripwire)
    {
        // Do nothing
    }

    public Item CreateReconnectQuestItem(JsonLootItem lootItem, bool initial, Player questPlayer = null, MovingPlatform platform = null)
    {
        var item = (questPlayer == null) ? lootItem.Item : lootItem.Item.CloneItem(null);
        new ItemController(item, item.Id, item.ShortName, true, EOwnerType.Profile);
        var gameObject = Singleton<ObjectsFactory>.Instance.CreateLootPrefab(item, ECameraType.Default, null);
        gameObject.SetActive(true);
        if (platform != null)
        {
            gameObject.transform.position = platform.transform.TransformPoint(lootItem.Position);
        }
        else
        {
            gameObject.transform.position = lootItem.Position;
            gameObject.transform.rotation = Quaternion.Euler(lootItem.Rotation);
        }
        var lootItem2 = lootItem.useGravity
            ? CreateLootWithRigidbody(gameObject, item, item.ShortName, lootItem.randomRotation, lootItem.ValidProfiles, out var _, false, true, 0f)
            : CreateStaticLoot(gameObject, item, item.ShortName, lootItem.randomRotation, lootItem.ValidProfiles, null, lootItem.Shift);
        if (platform != null)
        {
            lootItem2.Board(platform);
            gameObject.transform.localRotation = Quaternion.Euler(lootItem.Rotation);
            return item;
        }
        var component = gameObject.GetComponent<PreviewPivot>();
        if (component != null && component.SpawnPosition != Vector3.zero)
        {
            var gameObject2 = new GameObject("Weapon spawn root");
            gameObject2.transform.position = lootItem.Position;
            gameObject2.transform.rotation = Quaternion.Euler(lootItem.Rotation);
            var transform = lootItem2.transform;
            transform.SetParent(gameObject2.transform);
            transform.localPosition = (initial ? (-component.SpawnPosition) : Vector3.zero);
            if (lootItem.randomRotation)
            {
                transform.rotation = Quaternion.Euler(new Vector3(0f, (float)UnityEngine.Random.Range(0, 360), 0f));
            }
            transform.localScale = Vector3.one;
        }

        return item;
    }
}
