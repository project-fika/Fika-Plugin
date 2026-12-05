using System;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Player.Common;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using static EFT.Player;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes;

namespace Fika.Core.Main.Components;

internal sealed class ReviveInteractable : InteractableObject
{
    public ReviveInteractable(IntPtr pointer) : base(pointer)
    {
    }

    private static readonly int _playerLayer = LayerMask.NameToLayer("Player");
    private static readonly int _ragdollLayer = LayerMask.NameToLayer("Deadbody");
    private static readonly int _bodyPartHitLayer = LayerMask.NameToLayer("HitCollider");

    /// <summary>
    /// If the player is currently being revived
    /// </summary>
    public bool BeingRevived { get; internal set; }

    private float ReviveTime => FikaPlugin.Instance.Settings.ReviveConfig.ReviveTime;
    private bool AllowLooting => FikaPlugin.Instance.Settings.ReviveConfig.AllowLooting;

    private ObservedPlayer _observedPlayer;
    private Action _startReviveDelegate;
    private Action<bool> _revivePlayerDelegate;
    private Action _startSearchingDelegate;
    private Callback _finishLootingDelegate;
    private GamePlayerOwner _owner;
    private FikaPlayer _localPlayer;
    private CorpseRagdoll _ragdoll;
    private Il2CppSystem.Delegate _stateChangedHandlers;
    private Il2CppSystem.Delegate _physicalConditionHandlers;
    private Il2CppSystem.Delegate _preCollisionHandlers;

    public static ReviveInteractable Create(ObservedPlayer observedPlayer)
    {
        var component = observedPlayer.gameObject.AddComponent<ReviveInteractable>();
        component._observedPlayer = observedPlayer;
        component._startReviveDelegate = component.StartRevive;
        component._revivePlayerDelegate = component.RevivePlayer;
        component._startSearchingDelegate = component.StartSearching;
        component._finishLootingDelegate = new System.Action<Comfort.Common.IResult>(component.FinishLooting);
        component.Init();
        return component;
    }

    private void OnDestroy()
    {
        CancelInvoke(nameof(AgonySFX));
    }

    private void Init()
    {
        if (FikaBackendUtils.IsHeadless)
        {
            _observedPlayer.HandsController.FastForwardCurrentState();
            _observedPlayer.HandsController.OnPlayerDead();
            return;
        }

#if DEBUG
        FikaGlobals.LogInfo($"Adding ragdoll to {_observedPlayer.Profile.GetCorrectedNickname()}");
#endif

        var movementContext = _observedPlayer.MovementContext;
        var weaponAnimation = _observedPlayer.ProceduralWeaponAnimation;
        movementContext.ReleaseDoorIfInteractingWithOne();
        // EFT subscribed these handlers in native code, and a -= here would build a new delegate that removes nothing
        movementContext.OnStateChangedField = DetachHandlers(movementContext.OnStateChangedField, _observedPlayer, out _stateChangedHandlers);
        movementContext.PhysicalConditionChangedField = DetachHandlers(movementContext.PhysicalConditionChangedField, weaponAnimation, out _physicalConditionHandlers);
        weaponAnimation.OnPreCollisionField = DetachHandlers(weaponAnimation.OnPreCollisionField, _observedPlayer, out _preCollisionHandlers);
        _observedPlayer.EnabledAnimators = 0;
        _observedPlayer.BodyAnimatorCommon.enabled = false;
        _observedPlayer.ArmsAnimatorCommon.enabled = false;
        _observedPlayer._characterController.isEnabled = false;
        _observedPlayer.POM.Off();
        _observedPlayer.HandsController.FastForwardCurrentState();
        _observedPlayer.HandsController.OnPlayerDead();

        TransformTools.SetLayersRecursively(_observedPlayer.gameObject, _ragdollLayer);

        var poolObject = _observedPlayer.gameObject.GetComponent<PlayerPoolObject>();
        _ragdoll = new CorpseRagdoll
        (
            poolObject.RigidbodySpawners,
            poolObject.JointSpawners,
            poolObject.PlayerRigidbodySleepHierarchy,
            _observedPlayer.Velocity,
            EFTHardSettings.Instance.CorpseMaxDepenetrationVelocity,
            CollisionDetectionMode.Discrete,
            _observedPlayer,
            new System.Func<bool, float, bool>(CheckCorpseIsStill),
            _observedPlayer.PlayerBody,
            new System.Func<bool>(_observedPlayer.PlayerBody.IsVisible),
            FikaGlobals.EmptyActionDelegate,
            false,
            false
        );

        _observedPlayer.enabled = false;
        InvokeRepeating(nameof(AgonySFX), 10f, 10f);
    }

    private void AgonySFX()
    {
        if (_observedPlayer == null || _observedPlayer.Speaker == null)
        {
            return;
        }

        _observedPlayer.Speaker.Play(EPhraseTrigger.OnAgony, _observedPlayer.HealthStatus, true, new Il2CppSystem.Nullable<int>());
    }

    public void RemoveRagdoll()
    {
        if (FikaBackendUtils.IsHeadless)
        {
            return;
        }

#if DEBUG
        FikaGlobals.LogInfo($"Removing ragdoll from {_observedPlayer.Profile.GetCorrectedNickname()}");
#endif
        var movementContext = _observedPlayer.MovementContext;
        var weaponAnimation = _observedPlayer.ProceduralWeaponAnimation;
        movementContext.OnStateChangedField = AttachHandlers(movementContext.OnStateChangedField, _stateChangedHandlers);
        movementContext.PhysicalConditionChangedField = AttachHandlers(movementContext.PhysicalConditionChangedField, _physicalConditionHandlers);
        _observedPlayer.EnabledAnimators = EAnimatorMask.Thirdperson | EAnimatorMask.Arms | EAnimatorMask.Procedural | EAnimatorMask.FBBIK | EAnimatorMask.IK;
        _observedPlayer.BodyAnimatorCommon.enabled = true;
        _observedPlayer.ArmsAnimatorCommon.enabled = true;
        _observedPlayer._characterController.isEnabled = true;
        _observedPlayer.POM.On();

        TransformTools.SetLayersRecursively(_observedPlayer.gameObject, _playerLayer);

        for (var i = 0; i < _observedPlayer.PlayerBones.ArmorPlateColliders.Length; i++)
        {
            _observedPlayer.PlayerBones.ArmorPlateColliders[i].gameObject.layer = _bodyPartHitLayer;
        }

        for (var i = 0; i < _observedPlayer.PlayerBones.BodyPartColliders.Length; i++)
        {
            _observedPlayer.PlayerBones.BodyPartColliders[i].gameObject.layer = _bodyPartHitLayer;
        }

        foreach (var joint in _observedPlayer.gameObject.GetComponentsInChildren<CharacterJoint>())
        {
            joint.enableProjection = false;
            joint.enablePreprocessing = true;
            joint.massScale = 1f;
        }

        foreach (var rb in _observedPlayer.gameObject.GetComponentsInChildren<Rigidbody>())
        {
            PhysicsExtensions.UpdateController.UnsupportRigidbody(rb);
        }

        weaponAnimation.OnPreCollisionField = AttachHandlers(weaponAnimation.OnPreCollisionField, _preCollisionHandlers);
        _stateChangedHandlers = null;
        _physicalConditionHandlers = null;
        _preCollisionHandlers = null;
        _observedPlayer.enabled = true;
        _observedPlayer.RecalculateEquipmentParams();
    }

    private static T DetachHandlers<T>(T handlers, Il2CppObjectBase target, out Il2CppSystem.Delegate detached) where T : Il2CppSystem.Delegate
    {
        detached = null;
        if (handlers == null)
        {
            return null;
        }

        Il2CppSystem.Delegate remaining = handlers;
        var invocationList = handlers.GetInvocationList();
        for (var i = 0; i < invocationList.Length; i++)
        {
            var handler = invocationList[i];
            if (handler.m_target != null && handler.m_target.Pointer == target.Pointer)
            {
                remaining = Il2CppSystem.Delegate.Remove(remaining, handler);
                detached = Il2CppSystem.Delegate.Combine(detached, handler);
            }
        }

        return remaining?.Cast<T>();
    }

    private static T AttachHandlers<T>(T handlers, Il2CppSystem.Delegate attached) where T : Il2CppSystem.Delegate
    {
        return attached == null ? handlers : Il2CppSystem.Delegate.Combine(handlers, attached).Cast<T>();
    }

    private static bool CheckCorpseIsStill(bool sleeping, float timePass)
    {
        return sleeping || timePass >= 15f;
    }

    public AvailableInteractionState GetActions(GamePlayerOwner owner)
    {
        if (BeingRevived)
        {
            return null;
        }

        _owner = owner;
        _localPlayer = owner.Player as FikaPlayer;

        var actions = new AvailableInteractionState();
        actions.Actions.Add(new InteractionAction
        {
            Action = _startReviveDelegate,
            Name = string.Format(LocaleUtils.UI_REVIVE_PLAYER.Localized(), _observedPlayer.Profile.GetCorrectedNickname())
        });
        if (AllowLooting)
        {
            actions.Actions.Add(new InteractionAction
            {
                Action = _startSearchingDelegate,
                Name = "Search"
            });
        }

        return actions;
    }

    private void StartSearching()
    {
        _localPlayer.SaveInteractionRayInfo();
        _localPlayer.Interact(_observedPlayer.InventoryController, _finishLootingDelegate);
    }

    private void FinishLooting(IResult result)
    {
        if (result.Failed)
        {
            return;
        }

        _owner.ShowInventoryScreenLoot((CompoundItem)_observedPlayer.InventoryController.RootItem, FikaGlobals.EmptyActionDelegate);
        _localPlayer.StatisticsManager.OnInteractWithLootContainer(_observedPlayer.InventoryController.RootItem);
    }

    public void StartRevive()
    {
        if (_localPlayer.CurrentState is IdlePlayerState)
        {
            var reviveTime = ReviveTime;
            _owner.ShowObjectivesPanel(LocaleUtils.UI_REVIVING_PLAYER.Localized(), reviveTime);
            _localPlayer.CurrentManagedState.Plant(true, false, reviveTime, _revivePlayerDelegate);
            var nickname = _localPlayer.Profile.GetCorrectedNickname();
            _observedPlayer.ToggleRevive(true, nickname);

            var packet = new RevivingPlayerPacket(true, nickname);
            _observedPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _observedPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
        }
    }

    public void RevivePlayer(bool success)
    {
        _owner.CloseObjectivesPanel();
        _observedPlayer.ToggleRevive(false, string.Empty);

        if (!success || !_localPlayer.HealthController.IsAlive)
        {
            var packet = new RevivingPlayerPacket(false, string.Empty);
            _observedPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet, _observedPlayer.NetId, DeliveryMethod.ReliableOrdered, true);
            return;
        }

        if (_localPlayer != null)
        {
            if (_observedPlayer != null)
            {
                var packet2 = new RevivedPlayerPacket();
                _observedPlayer.PacketSender.NetworkManager.SendPlayerPacket(in packet2, _observedPlayer.NetId, DeliveryMethod.ReliableOrdered, true);

#if DEBUG
                FikaGlobals.LogInfo($"Reviving {_observedPlayer.NetId}");
#endif
                RemoveRagdoll();
                _observedPlayer.ClearReviveInteractable();
                _localPlayer.InteractableObject = null;
                _localPlayer.ForceInteractionsChanged();
                return;
            }

            FikaGlobals.LogError("ObservedPlayer was null!");
            return;
        }

        FikaGlobals.LogError("_localPlayer was null!");
    }
}
