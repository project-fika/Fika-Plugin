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

    public Firearms WeaponManager
    {
        get
        {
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
            SetAimingInAnimator(_isAiming); // Set animator flags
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

    private ObjectInHandsOperation Idle1()
    {
        return new ObservedIdleOperation(this);
    }

    private void Start()
    {
        _objectInHandsAnimator.SetAiming(false);
        _weaponManager = _weaponPrefab.ObjectInHands as Firearms;
        // ScopeZoomHandler.Update drives the zoom from the local mouse wheel, an observed scope only follows packets.
        _weaponManager.ValidateScopeSmoothZoomUpdate(false);
        IsRevolver = Weapon is Revolver;
        _stationaryWeapon = Weapon.IsStationaryWeapon;
    }

    public static ObservedFirearmController Create(ObservedPlayer player, Weapon weapon)
    {
        var controller = CreateController<ObservedFirearmController>(player, weapon);
        controller._observedPlayer = player;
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

        _weaponManager.StartSpawnShell(_observedPlayer.Velocity * 0.66f, 0);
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
        var visualControllers = _weaponManager._sightModVisualControllers;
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
        Weapon.FirstLoadedChamberSlot?.RemoveItem();
        WeaponManager.MoveAmmoFromChamberToShellPort(true, 0);
        FirearmsAnimator.SetAmmoInChamber(Weapon.ChamberAmmoCount);

        FirearmsAnimator.SetFire(false);
    }

    private static Ammo GetOrCreateAmmo(Ammo existingAmmo, MongoID templateId)
    {
        if (existingAmmo != null && existingAmmo.TemplateId == templateId)
        {
            return existingAmmo;
        }

        return (Ammo)Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), templateId, null);
    }

    public void HandleShotInfoPacket(in ShotInfoPacket packet, InventoryController inventoryController)
    {
        if (IsRevolver)
        {
            HandleRevolverShot(in packet, inventoryController);
            return;
        }
        HandleObservedShot(in packet, inventoryController);
    }

    public void HandleObservedMisfire(in MisfirePacket packet)
    {
        var weapon = Weapon;
        switch (packet.ShotType)
        {
            case EShotType.Misfire:
                weapon.MalfState.State = Weapon.EMalfunctionState.Misfire;
                break;
            case EShotType.Feed:
                weapon.MalfState.State = Weapon.EMalfunctionState.Feed;
                break;
            case EShotType.JamedShot:
                weapon.MalfState.State = Weapon.EMalfunctionState.Jam;
                break;
            case EShotType.SoftSlidedShot:
                weapon.MalfState.State = Weapon.EMalfunctionState.SoftSlide;
                break;
            case EShotType.HardSlidedShot:
                weapon.MalfState.State = Weapon.EMalfunctionState.HardSlide;
                break;
        }

        var existingAmmo = weapon.HasChambers ? weapon.Chambers[0].ContainedItem as Ammo : null;
        var ammo = GetOrCreateAmmo(existingAmmo, packet.AmmoTemplate);
        weapon.MalfState.MalfunctionedAmmo = ammo;
        weapon.MalfState.AmmoToFire = ammo;

        FirearmsAnimator.MisfireSlideUnknown(false);
        _weaponPrefab.InitMalfunctionState(weapon, false, false, out _);
        FirearmsAnimator.Malfunction((int)weapon.MalfState.State);

        switch (weapon.MalfState.State)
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

        // Only Misfire fails to fire a bullet; Jam/Feed/SoftSlide/HardSlide are followed immediately by ShotInfoPacket
        if (weapon.MalfState.State == Weapon.EMalfunctionState.Misfire)
        {
            if (weapon.HasChambers)
            {
                var firstChamber = weapon.Chambers[0];
                if (firstChamber.ContainedItem != null)
                {
                    firstChamber.RemoveItemWithoutRestrictions();
                }
                FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
            }

            FirearmsAnimator.SetFire(true);
            _hasFired = true;
            _lastFireTime = 0f;
        }
    }

    public void HandleObservedDryShot()
    {
        if (IsRevolver)
        {
            var revolver = Weapon;
            var cylinderMagazine = revolver.GetCurrentMagazine() as CylinderMagazine;
            if (cylinderMagazine != null)
            {
                revolver.CylinderHammerClosed = revolver.FireMode.FireMode == Weapon.EFireMode.doubleaction;
                FirearmsAnimator.SetCamoraFireIndex(cylinderMagazine.CurrentCamoraIndex);
                if ((revolver.CylinderHammerClosed && revolver.FireMode.FireMode == Weapon.EFireMode.doubleaction)
                    || (!revolver.CylinderHammerClosed && revolver.FireMode.FireMode == Weapon.EFireMode.single))
                {
                    cylinderMagazine.DryFireIncrementCamoraIndex();
                }
                FirearmsAnimator.SetDoubleAction(Convert.ToSingle(revolver.CylinderHammerClosed));
                FirearmsAnimator.SetCamoraIndex(cylinderMagazine.CurrentCamoraIndex);
            }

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
        var cylinderMagazine = revolver.GetCurrentMagazine() as CylinderMagazine;

        revolver.CylinderHammerClosed = revolver.FireMode.FireMode == Weapon.EFireMode.doubleaction;
        var cylinderAmmo = cylinderMagazine?.GetFirstAmmo(!revolver.CylinderHammerClosed);
        var ammo = GetOrCreateAmmo(cylinderAmmo, packet.AmmoTemplate);

        _observedPlayer._turnOffFbbikAt = Time.time + 0.6f;
        InitiateShot(Item, ammo, packet.ShotPosition, packet.ShotDirection,
            CurrentFireport.position, packet.ChamberIndex, packet.Overheat);

        PlayFireBulletSound(WeaponSoundPlayer, ammo, packet.ShotPosition, packet.ShotDirection, false);

        SetMalfAndDurability(packet, revolver);

        if (cylinderMagazine != null)
        {
            FirearmsAnimator.SetCamoraFireIndex(cylinderMagazine.CurrentCamoraIndex);
            var firstIndex = cylinderMagazine.GetCamoraFireOrLoadStartIndex(!revolver.CylinderHammerClosed);
            if (cylinderAmmo != null)
            {
                var removeOperation = cylinderMagazine.RemoveAmmoInCamora(cylinderAmmo, inventoryController);
                if (removeOperation.Failed)
                {
                    FikaGlobals.LogError($"Error removing ammo from cylinderMagazine on netId [{_observedPlayer.NetId}], error: {removeOperation.Error}");
                }
                inventoryController.CheckChamber(revolver, false);
                cylinderAmmo.IsUsed = true;
                if (revolver.ShellsInChambers != null && firstIndex >= 0 && firstIndex < revolver.ShellsInChambers.Length)
                {
                    revolver.ShellsInChambers[firstIndex] = cylinderAmmo.AmmoTemplate;
                }
            }
            if (revolver.CylinderHammerClosed || revolver.FireMode.FireMode != Weapon.EFireMode.doubleaction)
            {
                cylinderMagazine.IncrementCamoraIndex(false);
            }
            FirearmsAnimator.SetCamoraIndex(cylinderMagazine.CurrentCamoraIndex);
            if (cylinderMagazine.Count > 0)
            {
                revolver.CylinderHammerClosed = revolver.FireMode.FireMode == Weapon.EFireMode.doubleaction;
            }
            FirearmsAnimator.SetDoubleAction(Convert.ToSingle(revolver.CylinderHammerClosed));
            FirearmsAnimator.SetHammerArmed(!revolver.CylinderHammerClosed);
            _weaponManager.MoveAmmoFromChamberToShellPort(true, firstIndex);

            FirearmsAnimator.SetAmmoOnMag(cylinderMagazine.Count);
            FirearmsAnimator.SetShellsInWeapon(revolver.ShellsInWeaponCount);
        }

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
        var weapon = Weapon;
        var hasChambers = weapon.HasChambers;
        var magazine = weapon.GetCurrentMagazine();

        Ammo existingAmmo = null;
        if (packet.UnderbarrelShot)
        {
            if (UnderbarrelWeapon != null)
            {
                existingAmmo = UnderbarrelWeapon.Chamber?.ContainedItem as Ammo;
            }
            else if (weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel)
            {
                existingAmmo = weapon.FirstLoadedChamberSlot?.ContainedItem as Ammo;
            }
        }
        else if (hasChambers)
        {
            var chamberIdx = packet.ChamberIndex >= 0 && packet.ChamberIndex < weapon.Chambers.Length ? packet.ChamberIndex : 0;
            existingAmmo = weapon.Chambers[chamberIdx].ContainedItem as Ammo;
        }
        else if (magazine?.Count > 0)
        {
            existingAmmo = magazine.Cartridges.Last as Ammo;
        }

        var ammo = GetOrCreateAmmo(existingAmmo, packet.AmmoTemplate);
        _observedPlayer._turnOffFbbikAt = Time.time + 0.6f;
        InitiateShot(Item, ammo, packet.ShotPosition, packet.ShotDirection,
            CurrentFireport.position, packet.ChamberIndex, packet.Overheat);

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

        var malfState = weapon.MalfState.State;
        if (malfState == Weapon.EMalfunctionState.None)
        {
            FirearmsAnimator.SetFire(true);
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
                if (UnderbarrelWeapon.Chamber.ContainedItem is Ammo { IsUsed: false } grenadeBullet)
                {
                    grenadeBullet.IsUsed = true;
                    UnderbarrelWeapon.Chamber.RemoveItem();
                    if (grenadeBullet.AmmoTemplate.RemoveShellAfterFire)
                    {
                        _underbarrelContainer?.DestroyPatronInWeapon();
                    }
                    else
                    {
                        _underbarrelContainer?.MoveAmmoFromChamberToShellPort(true, 0);
                        if (UnderbarrelWeapon.ShellsInChambers != null && UnderbarrelWeapon.ShellsInChambers.Length > 0)
                        {
                            UnderbarrelWeapon.ShellsInChambers[0] = grenadeBullet.AmmoTemplate;
                        }
                    }
                    FirearmsAnimator.SetShellsInWeapon(grenadeBullet.AmmoTemplate.RemoveShellAfterFire ? 0 : 1);
                    FirearmsAnimator.SetAmmoInChamber(0f);
                }
                FirearmsAnimator.SetFire(false);
                return;
            }

            if (weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel)
            {
                var slot = weapon.FirstLoadedChamberSlot;
                if (slot != null)
                {
                    var index = Array.IndexOf(weapon.Chambers, slot);
                    if (index >= 0 && slot.ContainedItem is Ammo { IsUsed: false } grenadeBullet)
                    {
                        grenadeBullet.IsUsed = true;
                        slot.RemoveItem();
                        if (!grenadeBullet.AmmoTemplate.RemoveShellAfterFire)
                        {
                            _weaponManager.MoveAmmoFromChamberToShellPort(true, index);
                            if (weapon.ShellsInChambers != null && index < weapon.ShellsInChambers.Length)
                            {
                                weapon.ShellsInChambers[index] = grenadeBullet.AmmoTemplate;
                            }
                        }
                        else
                        {
                            _weaponManager.DestroyPatronInWeapon(index);
                        }
                        FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
                        FirearmsAnimator.SetShellsInWeapon(weapon.ShellsInWeaponCount);
                    }
                }

                FirearmsAnimator.SetFire(false);
                return;
            }
        }

        if (hasChambers && weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel)
        {
            var index = packet.ChamberIndex >= 0 && packet.ChamberIndex < weapon.Chambers.Length
                ? packet.ChamberIndex
                : Array.IndexOf(weapon.Chambers, weapon.FirstLoadedChamberSlot);
            if (index >= 0)
            {
                HandleBarrelOnlyShot(weapon, index);
            }
            FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
            FirearmsAnimator.SetShellsInWeapon(weapon.ShellsInWeaponCount);

            if (ammo.AmmoTemplate.IsLightAndSoundShot)
            {
                LightAndSoundShotVisualEffect(packet.ShotPosition, packet.ShotDirection);
                LightAndSoundShot(packet.ShotPosition, packet.ShotDirection, ammo.AmmoTemplate);
            }
            return;
        }

        if (hasChambers)
        {
            var removeResult = malfState != Weapon.EMalfunctionState.None
                ? weapon.Chambers[0].RemoveItemWithoutRestrictions()
                : weapon.Chambers[0].RemoveItem();
            if (removeResult.Failed)
            {
                FikaGlobals.LogError($"HandleObservedShot: Failed to remove chambered ammo on netId [{_observedPlayer.NetId}], error: {removeResult.Error}");
            }
            FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
        }

        ammo.IsUsed = true;

        Ammo nextAmmo = null;
        if (magazine?.Count > 0 && magazine.IsAmmoCompatible(weapon.Chambers))
        {
            if (malfState == Weapon.EMalfunctionState.None)
            {
                if (hasChambers)
                {
                    if (weapon.Chambers[0].ContainedItem == null)
                    {
                        var popResult = magazine.Cartridges.PopTo(inventoryController, weapon.Chambers[0].CreateItemAddress());
                        if (popResult.Succeeded)
                        {
                            nextAmmo = popResult.Value.ResultItem as Ammo;
                        }
                        else
                        {
                            FikaGlobals.LogError($"HandleObservedShot: Failed to pop ammo to chamber on netId [{_observedPlayer.NetId}], error: {popResult.Error}");
                        }
                    }
                }
                else
                {
                    magazine.Cartridges.PopToNowhere(inventoryController);
                }
            }
            else if (malfState == Weapon.EMalfunctionState.Feed)
            {
                var popResult = magazine.Cartridges.PopToNowhere(inventoryController);
                if (popResult.Succeeded && popResult.Value.ResultItem is Ammo fedAmmo)
                {
                    weapon.MalfState.MalfunctionedAmmo = fedAmmo;
                }
                else
                {
                    FikaGlobals.LogError("HandleObservedShot: Could not pop ammo when setting up feed malfunction!");
                }
            }
        }

        if (hasChambers)
        {
            if (malfState == Weapon.EMalfunctionState.Feed)
            {
                if (weapon.MalfState.MalfunctionedAmmo != null)
                {
                    _weaponManager.SetRoundIntoWeapon(weapon.MalfState.MalfunctionedAmmo, 0);
                    _weaponManager.MoveAmmoFromChamberToShellPort(false, 0);
                }
            }
            else if (malfState != Weapon.EMalfunctionState.None)
            {
                _weaponManager.MoveAmmoFromChamberToShellPort(true, 0);
            }
            else
            {
                HandleShellEvent(_weaponManager, packet.ChamberIndex, ammo, nextAmmo);
            }

            if (!weapon.BoltAction)
            {
                FirearmsAnimator.SetAmmoInChamber(weapon.ChamberAmmoCount);
            }
        }

        FirearmsAnimator.SetAmmoOnMag(weapon.GetCurrentMagazineCount());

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
        if (ammoSlot.ContainedItem is Ammo { IsUsed: false } bullet)
        {
            bullet.IsUsed = true;
            ammoSlot.RemoveItem();
            if (!bullet.AmmoTemplate.RemoveShellAfterFire)
            {
                _weaponManager.MoveAmmoFromChamberToShellPort(true, index);
                if (weapon.ShellsInChambers != null && index < weapon.ShellsInChambers.Length)
                {
                    weapon.ShellsInChambers[index] = bullet.AmmoTemplate;
                }
            }
            else
            {
                _weaponManager.DestroyPatronInWeapon(index);
            }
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


    private void HandleShellEvent(Firearms weaponEffectsManager, int chamberIndex, Ammo firedAmmo, Ammo nextChamberedAmmo)
    {
        weaponEffectsManager.DestroyPatronInWeapon(chamberIndex);
        if (!firedAmmo.AmmoTemplate.RemoveShellAfterFire)
        {
            weaponEffectsManager.CreatePatronInShellPort(firedAmmo, chamberIndex);
            FirearmsAnimator.SetShellsInWeapon(1);
        }
        else
        {
            FirearmsAnimator.SetShellsInWeapon(0);
        }

        var boltAction = Weapon.BoltAction;

        if (nextChamberedAmmo != null && !boltAction)
        {
            weaponEffectsManager.SetRoundIntoWeapon(nextChamberedAmmo, 0);
        }

        if (Weapon.IsBoltCatch && Weapon.ChamberAmmoCount == 0 && Weapon.GetCurrentMagazine() != null && Weapon.GetCurrentMagazineCount() == 0 && !Weapon.ManualBoltCatch && !boltAction)
        {
            FirearmsAnimator.SetBoltCatch(true);
            FirearmsAnimator.SetAmmoInChamber(0);
        }
    }

    private class ObservedIdleOperation : Idling
    {
        public ObservedIdleOperation(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedIdleOperation(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedIdleOperation>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<Idling>(this, controller);
        }

        public override void ProcessRemoveOneOffWeapon()
        {
            // Do nothing
        }
    }

    private class ObservedThrowPatronOperation1 : ReloadMultiBarrelOperation
    {
        public ObservedThrowPatronOperation1(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation1(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation1>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<ReloadMultiBarrelOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(ReloadMultiBarrelResult reloadMultiBarrelResult, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(reloadMultiBarrelResult, callback);
        }
    }

    private class ObservedThrowPatronOperation2 : ReloadSingleBarrelOperation
    {
        public ObservedThrowPatronOperation2(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation2(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation2>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<ReloadSingleBarrelOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(ReloadSingleBarrelResult reloadSingleBarrelResult, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(reloadSingleBarrelResult, callback);
        }
    }

    private class ObservedThrowPatronOperation3 : RepairMalfunction
    {
        public ObservedThrowPatronOperation3(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation3(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation3>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<RepairMalfunction>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start()
        {
            _observedController._isThrowingPatron = true;
            base.Start();
        }
    }

    private class ObservedThrowPatronOperation4 : RechamberOperation
    {
        public ObservedThrowPatronOperation4(IntPtr pointer) : base(pointer)
        {
        }

        public ObservedThrowPatronOperation4(FirearmController controller) : base(ClassInjector.DerivedConstructorPointer<ObservedThrowPatronOperation4>())
        {
            ClassInjector.DerivedConstructorBody(this);
            _observedController = (ObservedFirearmController)controller;
            ClassInjector.InvokeBaseConstructor<RechamberOperation>(this, controller);
        }

        private readonly ObservedFirearmController _observedController;

        public override void Start(Ammo ammo, Callback callback)
        {
            _observedController._isThrowingPatron = true;
            base.Start(ammo, callback);
        }
    }
}
