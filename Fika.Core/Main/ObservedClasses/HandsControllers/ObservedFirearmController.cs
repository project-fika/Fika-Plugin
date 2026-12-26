// © 2026 Lacyway All Rights Reserved

using System;
using System.Collections;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.FirearmController.SubPackets;
using static EFT.Player;
using Il2CppInterop.Runtime.Injection;

namespace Fika.Core.Main.ObservedClasses.HandsControllers;

public sealed class ObservedFirearmController : FirearmController
{
    public ObservedFirearmController(IntPtr pointer) : base(pointer)
    {
    }

    public override void Destroy()
    {
        if (FikaGlobals.IsQuitting)
        {
            return;
        }

        base.Destroy();
    }

    /// <summary>
    /// Looked up on first use: packets can come in the frame the weapon was taken out, before <see cref="Start"/>
    /// </summary>
    public Firearms WeaponManager
    {
        get
        {
            if (_weaponManager == null)
            {
                _weaponManager = _weaponPrefab.ObjectInHands as Firearms;
            }
            return _weaponManager;
        }
    }
    public override bool IsTriggerPressed
    {
        get
        {
            return _triggerPressed;
        }
    }

    public bool IsRevolver { get; internal set; }

    private ObservedPlayer _observedPlayer;
    private bool _triggerPressed;
    private float _lastFireTime;
    private bool _hasFired;
    private Firearms _weaponManager;
    private bool _boltActionReload;
    private bool _isThrowingPatron;
    private bool _stationaryWeapon;

    public override bool IsAiming
    {
        get
        {
            return _isAiming;
        }
        set
        {
            if (_isAiming == value)
            {
                if (FirearmsAnimator != null)
                {
                    ResetAimingAnimationsFlags(); // Reset animator flags 
                }
                return;
            }
            _isAiming = value;
            // The game also lowers a gun that is being put away, its animators can be gone by then
            if (FirearmsAnimator != null && _observedPlayer.MovementContext?.PlayerAnimator != null)
            {
                SetAimingInAnimator(_isAiming); // Set animator flags
            }
            _observedPlayer.ProceduralWeaponAnimation.IsAiming = _isAiming;
        }
    }

    public override Vector3 WeaponDirection
    {
        get
        {
            return -CurrentFireport.up;
        }
    }

    public override Il2CppSystem.Collections.Generic.Dictionary<Il2CppSystem.Type, OperationFactoryDelegate> GetOperationFactoryDelegates()
    {
        var operationFactoryDelegates = base.GetOperationFactoryDelegates();
        operationFactoryDelegates[typeof(Idling).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(Idle1);
        // Look for operations that implement OnShellEjectEvent and ThrowPatronAsLoot
        operationFactoryDelegates[typeof(ReloadMultiBarrelOperation).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ThrowPatron1);
        operationFactoryDelegates[typeof(ReloadSingleBarrelOperation).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ThrowPatron2);
        operationFactoryDelegates[typeof(RepairMalfunction).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ThrowPatron3);
        operationFactoryDelegates[typeof(RechamberOperation).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ThrowPatron4);
        operationFactoryDelegates[typeof(ReloadInternalMagBase).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ReloadInternalMag);
        operationFactoryDelegates[typeof(ReloadCylinderMagOperation).ToIl2Cpp()] = new System.Func<Player.ObjectInHandsOperation>(ReloadCylinderMag);
        return operationFactoryDelegates;
    }

    private ObjectInHandsOperation ThrowPatron1()
    {
        return new ObservedThrowPatronOperation1(this);
    }

    private ObjectInHandsOperation ThrowPatron2()
    {
        return new ObservedThrowPatronOperation2(this);
    }

    private ObjectInHandsOperation ThrowPatron3()
    {
        return new ObservedThrowPatronOperation3(this);
    }

    private ObjectInHandsOperation ThrowPatron4()
    {
        return new ObservedThrowPatronOperation4(this);
    }

    private ObjectInHandsOperation ReloadInternalMag()
    {
        return Item.MustBoltBeOpennedForInternalReload
            ? new ObservedReloadOpenBoltOperation(this)
            : new ObservedReloadInternalMagOperation(this);
    }

    private ObjectInHandsOperation ReloadCylinderMag()
    {
        return new ObservedReloadCylinderMagOperation(this);
    }

    private ObjectInHandsOperation Idle1()
    {
        return new ObservedIdleOperation(this);
    }

    private void Start()
    {
        _objectInHandsAnimator.SetAiming(false);
        // ScopeZoomHandler.Update drives the zoom from the local mouse wheel, an observed scope only follows packets.
        WeaponManager.ValidateScopeSmoothZoomUpdate(false);
    }

    public static ObservedFirearmController Create(ObservedPlayer player, Weapon weapon)
    {
        var controller = CreateController<ObservedFirearmController>(player, weapon);
        controller._observedPlayer = player;
        controller.IsRevolver = weapon is Revolver;
        controller._stationaryWeapon = weapon.IsStationaryWeapon;
        return controller;
    }

    public override bool CanStartReload(bool checkWeaponMalfunctions = true)
    {
        return true;
    }

    public override bool IsInInteractionStrictCheck()
    {
        return false;
    }

    public override void SetAim(int scopeIndex)
    {
        Item.AimIndex.Value = Mathf.Max(0, scopeIndex);
        SetObservedAim(scopeIndex >= 0);
    }

    private void SetObservedAim(bool isAiming)
    {
        IsAiming = isAiming;
        _player.PlayGearSound(0.2f, false);
        if (isAiming)
        {
            PlayAimingSound();
        }
    }

    public override void ManualUpdate(float deltaTime)
    {
        base.ManualUpdate(deltaTime);
        if (_hasFired)
        {
            _lastFireTime += deltaTime;
            if (_lastFireTime > 0.1f)
            {
                FirearmsAnimator.SetFire(false);
                _hasFired = false;
            }
        }
    }

    /// <summary>
    /// The host's shots, reloads and inventory operations come in when they happened there. A running operation here ends with an
    /// animation event, which is later, or never while the player is culled. Finish it first, otherwise the round is taken
    /// from a weapon that still has the old magazine, and the ammo stays off by one from then on.
    /// </summary>
    public void FinishOperation()
    {
        // Round by round reloads only count what the animation loaded, finishing one here would lose the rest. They end with
        // the packet that has the amount, which comes before anything else the weapon does
        if (CurrentOperation is not (Idling or ReloadInternalMagBase))
        {
            FastForwardCurrentState();
        }
    }

    /// <summary>
    /// The owner finished or aborted a round by round reload
    /// </summary>
    /// <param name="amount">Rounds that went into the magazine there, the one for the chamber is not part of it</param>
    public void EndReloadWithAmmo(int amount)
    {
        if (CurrentOperation is not ReloadInternalMagBase reload)
        {
            return;
        }

        amount = Math.Min(amount, reload._ammoPack.AmmoCount);
        if (reload is ReloadCylinderMagOperation cylinderReload)
        {
            amount = Math.Min(amount, cylinderReload._freeCamorasIndexes.Count);
        }
        reload.AmmoToLoadIntoMag = amount;
        base.FastForwardCurrentState();
    }

    /// <summary>
    /// The hands change during a round by round reload. The magazine gets nothing until the packet with the amount comes
    /// </summary>
    private void InterruptReload(ReloadInternalMagBase reload)
    {
        var pack = reload._ammoPack;
        var magazine = reload._magazine;
        if (pack == null || magazine == null)
        {
            return;
        }

        var player = _observedPlayer;
        var weapon = Item;
        reload.AmmoToLoadIntoMag = 0;
        if (reload is ReloadCylinderMagOperation cylinderReload)
        {
            Il2CppSystem.Collections.Generic.List<int> camoras = new();
            foreach (var index in cylinderReload._freeCamorasIndexes)
            {
                camoras.Add(index);
            }

            var cylinder = magazine.Cast<CylinderMagazine>();
            player.InterruptedReload = amount => ReloadCylinderMagOperation.CommitReloadWithAmmo(
                Math.Min(Math.Min(amount, pack.AmmoCount), camoras.Count), pack, player, cylinder, weapon, camoras);
            return;
        }

        if (reload is ReloadInternalMagWithOpenBoltOperation)
        {
            player.InterruptedReload = amount => ReloadInternalMagWithOpenBoltOperation.CommitReloadWithAmmo(
                Math.Min(amount, pack.AmmoCount), pack, player, magazine, weapon);
            return;
        }

        player.InterruptedReload = amount => ReloadInternalMagOperation.CommitReloadWithAmmo(
            Math.Min(amount, pack.AmmoCount), pack, player, magazine, weapon);
    }

    public override void FastForwardCurrentState()
    {
        if (CurrentOperation is ReloadInternalMagBase reload)
        {
            InterruptReload(reload);
        }

        base.FastForwardCurrentState();
        // The shell eject event it waited for does not come any more
        _isThrowingPatron = false;
    }

    public override void ReloadMag(Magazine magazine, ItemAddress itemAddress, Callback callback)
    {
        _player.ResetGestureInHands();
        CurrentOperation.ReloadMag(magazine, itemAddress, callback, null);
    }

    public override void QuickReloadMag(Magazine magazine, Callback callback)
    {
        _player.ResetGestureInHands();
        CurrentOperation.QuickReloadMag(magazine, callback, null);
    }

    public override void ReloadGrenadeLauncher(AmmoPack foundItem, Callback callback)
    {
        _player.ResetGestureInHands();
        CurrentOperation.ReloadGrenadeLauncher(foundItem, callback);
    }

    public override void ReloadCylinderMagazine(AmmoPack ammoPack, Callback callback, bool quickReload = false)
    {
        if (Item.GetCurrentMagazine() == null)
        {
            return;
        }

        _player.ResetGestureInHands();
        CurrentOperation.ReloadCylinderMagazine(ammoPack, callback, null, quickReload);
    }

    public override void ReloadWithAmmo(AmmoPack ammoPack, Callback callback)
    {
        _player.ResetGestureInHands();
        if (IsRevolver)
        {
            CurrentOperation.ReloadCylinderMagazine(ammoPack, callback, null, false);
            return;
        }

        CurrentOperation.ReloadWithAmmo(ammoPack, callback, null);
    }

    public override void ReloadBarrels(AmmoPack ammoPack, ItemAddress placeToPutContainedAmmoMagazine, Callback callback)
    {
        if (ammoPack.AmmoCount > 0)
        {
            _player.ResetGestureInHands();
            CurrentOperation.ReloadBarrels(ammoPack, placeToPutContainedAmmoMagazine, callback, null);
        }
    }

    public override void WeaponOverlapping()
    {
        if (_disableLeftStanceByOverlap != _observedPlayer.LeftStanceDisabled)
        {
            SetLeftStanceDisabled(_observedPlayer.LeftStanceDisabled);
        }

        if (!_observedPlayer.ShouldOverlap)
        {
            return;
        }

        SetWeaponOverlapValue(_observedPlayer.ObservedOverlap);
        ObservedOverlapView();
        _observedPlayer.ShouldOverlap = false;
    }

    private void SetLeftStanceDisabled(bool disabled)
    {
        _disableLeftStanceByOverlap = disabled;
        if (disabled)
        {
            _observedPlayer.MovementContext.LeftStanceController.DisableLeftStanceAnimFromHandsAction();
            return;
        }

        // Restoring the stance directly would turn it back on in the middle of a reload
        CurrentOperation?.SetLeftStanceAnimOnStartOperation();
    }

    private void ObservedOverlapView()
    {
        if (_observedPlayer.ObservedOverlap < 0.02f)
        {
            _player.ProceduralWeaponAnimation.TurnAway.OverlapDepth = _observedPlayer.ObservedOverlap;
            _player.ProceduralWeaponAnimation.OverlappingAllowsBlindfire = true;
            _observedPlayer.ShouldOverlap = false;
            return;
        }

        var vector = _player.ProceduralWeaponAnimation.HandsContainer.HandsPosition.Get();
        _player.ProceduralWeaponAnimation.OverlappingAllowsBlindfire = false;
        _player.ProceduralWeaponAnimation.TurnAway.OriginZShift = vector.y;
        _player.ProceduralWeaponAnimation.TurnAway.OverlapDepth = _observedPlayer.ObservedOverlap;
    }

    public override void OnPlayerDead()
    {
        try
        {
            base.OnPlayerDead();
            _triggerPressed = false;
            SetTriggerPressed(false);

            WeaponSoundPlayer.OnBreakLoop();

            var fdt = Time.fixedDeltaTime;
            _observedPlayer.HandsAnimator.Animator.Update(fdt);
            ManualUpdate(fdt);
            if (CurrentOperation.State != EOperationState.Finished)
            {
                CurrentOperation.FastForward();
            }

            StartCoroutine((BreakFiringLoop()).ToIl2Cpp());
        }
        catch (Exception ex)
        {
            FikaGlobals.LogError("CoopObservedFirearmController::OnPlayerDead: Exception was caught: " + ex.Message);
        }
    }

    public override void IEventsConsumerOnShellEject()
    {
        if (_isThrowingPatron)
        {
            _isThrowingPatron = false;
            CurrentOperation.OnShellEjectEvent();
            return;
        }

        WeaponManager.StartSpawnShell(_observedPlayer.Velocity * 0.66f, 0);
        if (_boltActionReload)
        {
            FirearmsAnimator.SetBoltActionReload(false);
            FirearmsAnimator.SetFire(false);

            _boltActionReload = false;
        }
    }

    public override void CompassStateHandler(bool isActive)
    {
        /*_observedPlayer.CreateObservedCompass();
        _objectInHandsAnimator.ShowCompass(isActive);
        _observedPlayer.SetPropVisibility(isActive);*/
    }

    private IEnumerator BreakFiringLoop()
    {
        WeaponSoundPlayer.OnBreakLoop();
        var attempts = 0;
        WaitForEndOfFrame waitForEndOfFrame = new();
        while (WeaponSoundPlayer.IsFiring && attempts < 10)
        {
            yield return waitForEndOfFrame;
            WeaponSoundPlayer.StopFiringLoop();
            attempts++;
        }
    }

    public override void SetScopeMode(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ScopeState> scopeStates)
    {
        _player.ProceduralWeaponAnimation.ObservedCalibration();
        base.SetScopeMode(scopeStates);
    }

    /// <summary>
    /// Applies a replicated smooth scope zoom
    /// </summary>
    /// <param name="sightId">Id of the sight item</param>
    /// <param name="scopeIndex">Selected scope inside the sight</param>
    /// <param name="zoomValue">The zoom value to apply</param>
    public void SetScopeZoom(string sightId, int scopeIndex, float zoomValue)
    {
        var visualControllers = WeaponManager._sightModVisualControllers;
        if (visualControllers == null)
        {
            return;
        }

        for (var i = 0; i < visualControllers.Length; i++)
        {
            var visualController = visualControllers[i];
            var sight = visualController?.SightMod;
            if (sight == null || sight.Item == null || sight.Item.Id != sightId)
            {
                continue;
            }

            if (scopeIndex >= 0 && scopeIndex < sight.ScopesCount)
            {
                sight.SelectedScopeIndex = scopeIndex;
            }

            sight.ScopeZoomValue = zoomValue;
            var zoomHandler = visualController._scopeZoomHandler;
            if (zoomHandler != null)
            {
                zoomHandler.SetSpectatorZoomValue(zoomValue);
            }
            return;
        }
    }

    public override void AdjustShotVectors(ref Vector3 position, ref Vector3 direction)
    {
        // Do nothing
    }

    public override bool CanChangeCompassState(bool newState)
    {
        return false;
    }

    public override bool CanRemove()
    {
        return true;
    }

    public override void OnCanUsePropChanged(bool canUse)
    {
        // Do nothing
    }

    public override void SetCompassState(bool active)
    {
        // Do nothing
    }

    public override bool ToggleBipod()
    {
        return HasBipod && CurrentOperation.ToggleBipod();
    }

    /// <summary>
    /// Fires a replicated rocket
    /// </summary>
    /// <param name="rocketClass">The ammo to shoot</param>
    /// <param name="shotPosition">Start position</param>
    /// <param name="shotForward">The forward velocity</param>
    public void HandleRocketShot(Rocket rocketClass, Vector3 shotPosition, Vector3 shotForward)
    {
        FirearmsAnimator.SetFire(true);

        // Handle the rocket shot
        rocketClass.IsUsed = true;
        var smokePort = TransformTools.FindTransformRecursiveContains(WeaponRoot.transform, "smokeport", false);
        InitiateRocket(rocketClass, shotPosition, shotForward, smokePort);
        Weapon.FirstLoadedChamberSlot.RemoveItem();
        WeaponManager.MoveAmmoFromChamberToShellPort(true, 0);

        FirearmsAnimator.SetFire(false);
    }

    public void HandleShotInfoPacket(in ShotInfoPacket packet, InventoryController inventoryController)
    {
        FinishOperation();
        SyncFireMode(packet.FireMode);
        if (IsRevolver)
        {
            HandleRevolverShot(in packet, inventoryController);
            return;
        }
        HandleObservedShot(in packet, inventoryController);
    }

    public void HandleObservedMisfire(in MisfirePacket packet)
    {
        FinishOperation();

        switch (packet.ShotType)
        {
            case EShotType.Misfire:
                Weapon.MalfState.State = Weapon.EMalfunctionState.Misfire;
                break;
            case EShotType.Feed:
                Weapon.MalfState.State = Weapon.EMalfunctionState.Feed;
                break;
            case EShotType.JamedShot:
                Weapon.MalfState.State = Weapon.EMalfunctionState.Jam;
                break;
            case EShotType.SoftSlidedShot:
                Weapon.MalfState.State = Weapon.EMalfunctionState.SoftSlide;
                break;
            case EShotType.HardSlidedShot:
                Weapon.MalfState.State = Weapon.EMalfunctionState.HardSlide;
                break;
        }

        var ammo = (Ammo)Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), packet.AmmoTemplate, null);
        Weapon.MalfState.MalfunctionedAmmo = ammo;
        Weapon.MalfState.AmmoToFire = ammo;

        FirearmsAnimator.MisfireSlideUnknown(false);
        _weaponPrefab.InitMalfunctionState(Weapon, false, false, out _);
        FirearmsAnimator.Malfunction((int)Weapon.MalfState.State);

        switch (Weapon.MalfState.State)
        {
            case Weapon.EMalfunctionState.Misfire:
                FirearmsAnimator.Animator.Play("MISFIRE", 1, 0f);
                break;
            case Weapon.EMalfunctionState.Jam:
                FirearmsAnimator.Animator.Play("JAM", 1, 0f);
                break;
            case Weapon.EMalfunctionState.HardSlide:
                FirearmsAnimator.Animator.Play("HARD_SLIDE", 1, 0f);
                break;
            case Weapon.EMalfunctionState.SoftSlide:
                FirearmsAnimator.Animator.Play("SOFT_SLIDE", 1, 0f);
                break;
            case Weapon.EMalfunctionState.Feed:
                FirearmsAnimator.Animator.Play("FEED", 1, 0f);
                break;
        }

        if (Weapon.MalfState.State == Weapon.EMalfunctionState.Misfire)
        {
            if (Weapon.HasChambers)
            {
                var firstChamber = Weapon.Chambers[0];
                if (firstChamber.ContainedItem is Ammo)
                {
                    firstChamber.RemoveItemWithoutRestrictions();
                }
            }

            FirearmsAnimator.SetFire(true);
            _hasFired = true;
            _lastFireTime = 0f;
            return;
        }

        if (Weapon.HasChambers)
        {
            var firstChamber = Weapon.Chambers[0];
            if (firstChamber.ContainedItem is Ammo)
            {
                firstChamber.RemoveItemWithoutRestrictions();
            }

            if (Weapon.MalfState.State == Weapon.EMalfunctionState.Feed)
            {
                var currentMagazine = Weapon.GetCurrentMagazine();
                if (currentMagazine != null)
                {
                    var fedAmmo = (Ammo)currentMagazine.Cartridges.PopToNowhere(_observedPlayer.InventoryController).Value.ResultItem;
                    if (fedAmmo != null)
                    {
                        Weapon.MalfState.MalfunctionedAmmo = fedAmmo;
                        // Leave here for now - Lacyway
                        /*weaponManager.SetRoundIntoWeapon(fedAmmo, 0);
                        weaponManager.MoveAmmoFromChamberToShellPort(false, 0);*/
                    }
                    else
                    {
                        FikaGlobals.LogError("HandleShotInfoPacket: Could not find ammo when setting up feed malfunction!");
                    }
                }
            }
            else
            {
                WeaponManager.MoveAmmoFromChamberToShellPort(true, 0);
            }
        }
    }

    /// <summary>
    /// Takes over the owner's fire mode. Bot mods set it without an operation, so it comes with every shot
    /// </summary>
    public void SyncFireMode(Weapon.EFireMode fireMode)
    {
        var component = Item.FireMode;
        if (component.FireMode == fireMode)
        {
            return;
        }

        component.SetFireMode(fireMode);
        FirearmsAnimator.SetFireMode(fireMode, true);
    }

    /// <summary>
    /// Takes the round out of the camora the owner fired and turns the cylinder to where it is there. Working that out here from
    /// the fire mode and the hammer goes wrong as soon as one of them differs, and every later reload fills other camoras
    /// </summary>
    private void TakeRevolverRound(in ShotInfoPacket packet, Weapon revolver, CylinderMagazine cylinder, InventoryController inventoryController)
    {
        if (!HasCamora(cylinder, packet.ChamberIndex) || !HasCamora(cylinder, packet.CamoraIndex))
        {
            FikaGlobals.LogWarning($"netId [{_observedPlayer.NetId}] fired camora {packet.ChamberIndex}, the cylinder here has {cylinder.Camoras.Length}");
            return;
        }

        var ammo = cylinder.GetAmmoByCamoraIndex(packet.ChamberIndex);
        if (ammo != null)
        {
            var removeOperation = cylinder.RemoveAmmoInCamora(ammo, inventoryController);
            if (removeOperation.Failed)
            {
                FikaGlobals.LogError($"Error removing ammo from cylinderMagazine on netId [{_observedPlayer.NetId}], error: {removeOperation.Error}");
            }
            ammo.IsUsed = true;
            revolver.ShellsInChambers[packet.ChamberIndex] = ammo.AmmoTemplate;
        }
        else
        {
            FikaGlobals.LogWarning($"Camora {packet.ChamberIndex} that netId [{_observedPlayer.NetId}] fired is empty here");
        }

        cylinder.SetCurrentCamoraIndex(packet.CamoraIndex);
        revolver.CylinderHammerClosed = packet.FireMode == Weapon.EFireMode.doubleaction;
    }

    /// <summary>
    /// The cylinder here can be another one than the owner's, or there was none over there
    /// </summary>
    private static bool HasCamora(CylinderMagazine cylinder, int index)
    {
        return index >= 0 && index < cylinder.Camoras.Length;
    }

    /// <summary>
    /// Starts the same reload the owner runs: same cylinder position, same camoras in the same order
    /// </summary>
    public void StartCylinderReload(in CylinderMagPacket packet)
    {
        AmmoPack ammoPack = new(FindAmmoByIds(packet.AmmoIds, packet.AmmoCount).ToIl2CppList());
        FastForwardCurrentState();

        if (Item.GetCurrentMagazine() is not CylinderMagazine cylinder)
        {
            return;
        }

        // The operation works out the camoras to fill when it starts
        if (HasCamora(cylinder, packet.CamoraIndex))
        {
            cylinder.SetCurrentCamoraIndex(packet.CamoraIndex);
        }
        Item.CylinderHammerClosed = packet.HammerClosed;
        if (packet.QuickReload)
        {
            EmptyCylinder(cylinder);
        }

        CurrentOperation.ReloadCylinderMagazine(ammoPack, null, null);
        if (packet.Camoras.Length > 0 && CurrentOperation is ReloadCylinderMagOperation reload)
        {
            // The owner's list also depends on his mastering, which goes up during the raid
            Il2CppSystem.Collections.Generic.List<int> camoras = new();
            foreach (var index in packet.Camoras)
            {
                if (HasCamora(cylinder, index))
                {
                    camoras.Add(index);
                }
            }
            reload._freeCamorasIndexes = camoras;
        }
    }

    /// <summary>
    /// A quick reload drops the rounds that are left. They come as loot from the owner
    /// </summary>
    private void EmptyCylinder(CylinderMagazine cylinder)
    {
        for (var i = 0; i < cylinder.Camoras.Length; i++)
        {
            var ammo = cylinder.GetAmmoByCamoraIndex(i);
            if (ammo == null)
            {
                continue;
            }

            var removeOperation = cylinder.RemoveAmmoInCamora(ammo, _observedPlayer.InventoryController);
            if (removeOperation.Failed)
            {
                FikaGlobals.LogError($"Error emptying the cylinder of netId [{_observedPlayer.NetId}], error: {removeOperation.Error}");
            }
        }
    }

    public void HandleObservedDryShot(in DryShotPacket packet)
    {
        FinishOperation();
        SyncFireMode(packet.FireMode);

        if (IsRevolver)
        {
            var revolver = Weapon;
            var cylinderMagazine = (CylinderMagazine)revolver.GetCurrentMagazine();

            FirearmsAnimator.SetCamoraFireIndex(cylinderMagazine.CurrentCamoraIndex);
            if (HasCamora(cylinderMagazine, packet.CamoraIndex))
            {
                cylinderMagazine.SetCurrentCamoraIndex(packet.CamoraIndex);
            }
            revolver.CylinderHammerClosed = packet.FireMode == Weapon.EFireMode.doubleaction;
            FirearmsAnimator.SetDoubleAction(Convert.ToSingle(revolver.CylinderHammerClosed));
            FirearmsAnimator.SetCamoraIndex(cylinderMagazine.CurrentCamoraIndex);

            FirearmsAnimator.SetFire(true);
            DryShot();
            _hasFired = true;
            _lastFireTime = 0f;
            return;
        }
        FirearmsAnimator.SetFire(true);
        DryShot();
        _hasFired = true;
        _lastFireTime = 0f;
    }

    private void HandleRevolverShot(in ShotInfoPacket packet, InventoryController inventoryController)
    {
        var revolver = Weapon;
        var cylinderMagazine = (CylinderMagazine)revolver.GetCurrentMagazine();

        var ammo = (Ammo)Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), packet.AmmoTemplate, null);
        _observedPlayer._turnOffFbbikAt = Time.time + 0.6f;
        InitiateShot(Item, ammo, packet.ShotPosition, packet.ShotDirection,
            CurrentFireport.position, packet.ChamberIndex, packet.Overheat);

        PlayFireBulletSound(WeaponSoundPlayer, ammo, packet.ShotPosition, packet.ShotDirection, false);

        SetMalfAndDurability(packet, revolver);

        FirearmsAnimator.SetCamoraFireIndex(cylinderMagazine.CurrentCamoraIndex);
        TakeRevolverRound(in packet, revolver, cylinderMagazine, inventoryController);
        inventoryController.CheckChamber(revolver, false);
        FirearmsAnimator.SetCamoraIndex(cylinderMagazine.CurrentCamoraIndex);
        FirearmsAnimator.SetDoubleAction(Convert.ToSingle(revolver.CylinderHammerClosed));
        FirearmsAnimator.SetHammerArmed(!revolver.CylinderHammerClosed);
        WeaponManager.MoveAmmoFromChamberToShellPort(true, packet.ChamberIndex);

        FirearmsAnimator.SetAmmoOnMag(cylinderMagazine.Count);

        FirearmsAnimator.SetFire(true);

        if (revolver.MalfState.State == Weapon.EMalfunctionState.None)
        {
            if (IsRevolver && Weapon.CylinderHammerClosed)
            {
                FirearmsAnimator.Animator.Play(FirearmsAnimator.FullDoubleActionFireStateName, 1, 0.2f);
            }
            else
            {
                FirearmsAnimator.Animator.Play(FirearmsAnimator.FullFireStateName, 1, 0.2f);
            }
        }

        FirearmsAnimator.SetFire(false);
    }

    private void HandleObservedShot(in ShotInfoPacket packet, InventoryController inventoryController)
    {
        var ammo = (Ammo)Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), packet.AmmoTemplate, null);
        _observedPlayer._turnOffFbbikAt = Time.time + 0.6f;
        InitiateShot(Item, ammo, packet.ShotPosition, packet.ShotDirection,
            CurrentFireport.position, packet.ChamberIndex, packet.Overheat);

        var weapon = Weapon;
        SetMalfAndDurability(packet, weapon);

        if (_stationaryWeapon && _player.MovementContext.StationaryWeapon != null)
        {
            _player.MovementContext.StationaryWeapon.ObservedShot();
        }

        if (weapon.SelectedFireMode == Weapon.EFireMode.fullauto)
        {
            _triggerPressed = true;
        }

        PlayFireBulletSound(WeaponSoundPlayer, ammo, packet.ShotPosition, packet.ShotDirection, false);

        _triggerPressed = false;
        _hasFired = true;
        _lastFireTime = 0f;

        var magazine = weapon.GetCurrentMagazine();

        FirearmsAnimator.SetFire(true);

        if (weapon.MalfState.State == Weapon.EMalfunctionState.None)
        {
            if (weapon.FireMode.FireMode == Weapon.EFireMode.semiauto)
            {
                FirearmsAnimator.Animator.Play(FirearmsAnimator.FullSemiFireStateName, 1, 0.2f);
            }
            else
            {
                FirearmsAnimator.Animator.Play(FirearmsAnimator.FullFireStateName, 1, 0.2f);
            }
        }

        if (packet.UnderbarrelShot)
        {
            if (UnderbarrelWeapon != null)
            {
                if (UnderbarrelWeapon.Chamber.ContainedItem is Ammo grenadeBullet && !grenadeBullet.IsUsed)
                {
                    grenadeBullet.IsUsed = true;
                    UnderbarrelWeapon.Chamber.RemoveItem();
                    _underbarrelContainer?.DestroyPatronInWeapon();
                }
                FirearmsAnimator.SetFire(false);
                return;
            }

            if (weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel)
            {
                var slot = weapon.FirstLoadedChamberSlot;
                var index = Array.IndexOf(weapon.Chambers, slot);
                if (slot.ContainedItem is Ammo grenadeBullet && !grenadeBullet.IsUsed)
                {
                    grenadeBullet.IsUsed = true;
                    slot.RemoveItem();
                    WeaponManager.MoveAmmoFromChamberToShellPort(true, index);
                    weapon.ShellsInChambers[index] = grenadeBullet.AmmoTemplate;
                    FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
                    FirearmsAnimator.SetShellsInWeapon(weapon.ShellsInWeaponCount);
                }

                FirearmsAnimator.SetFire(false);
                return;
            }
        }

        var hasChambers = weapon.HasChambers;
        if (hasChambers)
        {
            if (weapon.ReloadMode is Weapon.EReloadMode.OnlyBarrel)
            {
                if (weapon.FireMode.FireMode == Weapon.EFireMode.single)
                {
                    var firstLoadedSlot = weapon.FirstLoadedChamberSlot;
                    var index = Array.IndexOf(weapon.Chambers, firstLoadedSlot);
                    HandleBarrelOnlyShot(weapon, index);
                }
                else
                {
                    for (var i = 0; i < weapon.Chambers.Length; i++)
                    {
                        HandleBarrelOnlyShot(weapon, i);
                    }
                }
            }
            else
            {
                weapon.Chambers[0].RemoveItem();
                HandleShellEvent(WeaponManager, packet.ChamberIndex, ammo, magazine);
            }
            FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
        }

        ammo.IsUsed = true;

        // A bolt action also chambers the next round with the shot, working the bolt is only animation
        /*magazine is not CylinderMagazine &&*/
        if (magazine?.Count > 0)
        {
            if (hasChambers && magazine.IsAmmoCompatible(Item.Chambers) && Item.Chambers[0].ContainedItem == null)
            {
                magazine.Cartridges.PopTo(inventoryController, Item.Chambers[0].CreateItemAddress());
                FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
            }
            else
            {
                magazine.Cartridges.PopToNowhere(inventoryController);
            }
        }

        if (weapon.IsBoltCatch && weapon.ChamberAmmoCount == 1 && !weapon.ManualBoltCatch && !weapon.MustBoltBeOpennedForExternalReload && !weapon.MustBoltBeOpennedForInternalReload)
        {
            FirearmsAnimator.SetBoltCatch(false);
        }

        if (ammo.AmmoTemplate.IsLightAndSoundShot)
        {
            LightAndSoundShotVisualEffect(packet.ShotPosition, packet.ShotDirection);
            LightAndSoundShot(packet.ShotPosition, packet.ShotDirection, ammo.AmmoTemplate);
        }
    }

    private void SetMalfAndDurability(ShotInfoPacket packet, Weapon weapon)
    {
        weapon.Repairable.Durability = Mathf.Clamp(packet.Durability, 0f, weapon.Repairable.MaxDurability);

        weapon.MalfState.LastShotOverheat = packet.LastShotOverheat;
        weapon.MalfState.LastShotTime = packet.LastShotTime;
        weapon.MalfState.SlideOnOverheatReached = packet.SlideOnOverheatReached;
    }

    /// <summary>
    /// Handles a shot when the reload mode is <see cref="Weapon.EReloadMode.OnlyBarrel"/>
    /// </summary>
    /// <param name="weapon">The weapon to handle</param>
    /// <param name="index">Index of the chamber</param>
    private void HandleBarrelOnlyShot(Weapon weapon, int index)
    {
        var ammoSlot = weapon.Chambers[index];
        if (ammoSlot.ContainedItem is Ammo bullet && !bullet.IsUsed)
        {
            bullet.IsUsed = true;
            if (!bullet.AmmoTemplate.RemoveShellAfterFire)
            {
                WeaponManager.MoveAmmoFromChamberToShellPort(bullet.IsUsed, index);
            }
            else
            {
                WeaponManager.DestroyPatronInWeapon();
            }
            ammoSlot.RemoveItem();
        }
    }

    public void HandleObservedBoltAction()
    {
        FirearmsAnimator.SetBoltActionReload(true);
        FirearmsAnimator.SetFire(true);

        _boltActionReload = true;
    }

    public List<Ammo> FindAmmoByIds(string[] ammoIds, int count)
    {
        _preallocatedAmmoList.Clear();
        for (var i = 0; i < count; i++)
        {
            var id = ammoIds[i];
            var gstruct = _player.FindItemById(id);
            if (gstruct.Succeeded && gstruct.Value is Ammo bulletClass)
            {
                _preallocatedAmmoList.Add(bulletClass);
            }
        }
        return (_preallocatedAmmoList).ToManagedList();
    }


    private void HandleShellEvent(Firearms weaponEffectsManager, int chamberIndex, Ammo ammo, Magazine magazine)
    {
        weaponEffectsManager.DestroyPatronInWeapon(chamberIndex);
        if (!ammo.AmmoTemplate.RemoveShellAfterFire)
        {
            weaponEffectsManager.CreatePatronInShellPort(ammo, chamberIndex);
            FirearmsAnimator.SetShellsInWeapon(1);
        }
        else
        {
            FirearmsAnimator.SetShellsInWeapon(0);
        }

        var boltAction = Weapon.BoltAction;

        if (magazine != null && !boltAction)
        {
            weaponEffectsManager.SetRoundIntoWeapon(ammo, 0);
        }

        if (Weapon.IsBoltCatch && Weapon.ChamberAmmoCount == 0 && Weapon.GetCurrentMagazine() != null && Weapon.GetCurrentMagazineCount() == 0 && !Weapon.ManualBoltCatch && !boltAction)
        {
            FirearmsAnimator.SetBoltCatch(true);
            FirearmsAnimator.SetAmmoInChamber(0);
        }
    }

    private class ObservedIdleOperation : Player.FirearmController.Idling
    {
        public ObservedIdleOperation(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedIdleOperation(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedIdleOperation>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.Idling>(this, controller);
        }

        public override void ProcessRemoveOneOffWeapon()
        {
            // Do nothing
        }
    }

    // Round by round reloads. The animation here is not in step with the owner's: when he aborts, the abort can come before a round
    // that is already in over there, and this end would stop one round earlier, load what it counted and ignore the packet with the
    // amount. So the animation does not end these, only FastForward does: that packet, a change of hands or death
    private class ObservedReloadInternalMagOperation : Player.FirearmController.ReloadInternalMagOperation
    {
        public ObservedReloadInternalMagOperation(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedReloadInternalMagOperation(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedReloadInternalMagOperation>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.ReloadInternalMagOperation>(this, controller);
        }

        private bool _ending;

        public override void FastForward()
        {
            _ending = true;
            try
            {
                base.FastForward();
            }
            finally
            {
                _ending = false;
            }
        }

        public override void SwitchToIdle()
        {
            if (_ending)
            {
                base.SwitchToIdle();
            }
        }
    }

    private class ObservedReloadOpenBoltOperation : Player.FirearmController.ReloadInternalMagWithOpenBoltOperation
    {
        public ObservedReloadOpenBoltOperation(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedReloadOpenBoltOperation(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedReloadOpenBoltOperation>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.ReloadInternalMagWithOpenBoltOperation>(this, controller);
        }

        private bool _ending;

        public override void FastForward()
        {
            _ending = true;
            try
            {
                base.FastForward();
            }
            finally
            {
                _ending = false;
            }
        }

        public override void SwitchToIdle()
        {
            if (_ending)
            {
                base.SwitchToIdle();
            }
        }
    }

    private class ObservedReloadCylinderMagOperation : Player.FirearmController.ReloadCylinderMagOperation
    {
        public ObservedReloadCylinderMagOperation(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedReloadCylinderMagOperation(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedReloadCylinderMagOperation>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.ReloadCylinderMagOperation>(this, controller);
        }

        private bool _ending;

        public override void FastForward()
        {
            _ending = true;
            try
            {
                base.FastForward();
            }
            finally
            {
                _ending = false;
            }
        }

        public override void SwitchToIdle()
        {
            if (_ending)
            {
                base.SwitchToIdle();
            }
        }
    }

    private class ObservedThrowPatronOperation1 : Player.FirearmController.ReloadMultiBarrelOperation
    {
        public ObservedThrowPatronOperation1(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation1(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation1>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.ReloadMultiBarrelOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(ReloadMultiBarrelResult reloadMultiBarrelResult, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(reloadMultiBarrelResult, callback);
        }
    }

    private class ObservedThrowPatronOperation2 : Player.FirearmController.ReloadSingleBarrelOperation
    {
        public ObservedThrowPatronOperation2(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation2(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation2>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.ReloadSingleBarrelOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(ReloadSingleBarrelResult reloadSingleBarrelResult, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(reloadSingleBarrelResult, callback);
        }
    }

    private class ObservedThrowPatronOperation3 : Player.FirearmController.RepairMalfunction
    {
        public ObservedThrowPatronOperation3(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation3(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation3>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.RepairMalfunction>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start()
        {
            _observedController._isThrowingPatron = true;
            base.Start();
        }
    }

    private class ObservedThrowPatronOperation4 : Player.FirearmController.RechamberOperation
    {
        public ObservedThrowPatronOperation4(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation4(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation4>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<Player.FirearmController.RechamberOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(Ammo ammo, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(ammo, callback);
        }
    }
}
