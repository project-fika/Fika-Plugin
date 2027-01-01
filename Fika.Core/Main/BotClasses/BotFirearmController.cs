using EFT.InventoryLogic;
using Fika.Core.Main.ClientClasses.HandsControllers;
using Fika.Core.Main.Players;
using System;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.BotClasses;

public sealed class BotFirearmController : FikaClientFirearmController
{
    public BotFirearmController(IntPtr pointer) : base(pointer)
    {
    }

    public override Vector3 WeaponDirection
    {
        get
        {
            return _fikaPlayer.LookDirection;
        }
    }

    public override void WeaponOverlapping()
    {
        if (WeaponLn <= 0f)
        {
            return;
        }

        var player = _player;
        if (player == null || CurrentOperation is Remove)
        {
            return;
        }

        var pwa = player.ProceduralWeaponAnimation;
        var handsContainer = pwa?.HandsContainer;
        var weaponRootAnim = handsContainer?.WeaponRootAnim;
        var turnAway = pwa?.TurnAway;
        if (weaponRootAnim == null || weaponRootAnim.parent == null || turnAway == null)
        {
            return;
        }

        Vector3 origin;
        if (GunBaseTransform != null)
        {
            origin = GunBaseTransform.position;
        }
        else
        {
            var localPos = handsContainer.HandsPosition.Get();
            origin = player.MovementContext != null && player.MovementContext.LeftStanceEnabled
                ? weaponRootAnim.TransformPoint(localPos)
                : weaponRootAnim.parent.TransformPoint(localPos);
        }

        var overlapsWithPlayer = turnAway.OverlapsWithPlayer;
        var weaponUp = new Il2CppSystem.Nullable<Vector3>(-_fikaPlayer.LookDirection);
        var overlap = OverlapLn(origin, WeaponLn, ref overlapsWithPlayer, weaponUp);
        turnAway.OverlapsWithPlayer = overlapsWithPlayer;

        SetWeaponOverlapValue(overlap);
        WeaponOverlapView();
    }

    public static BotFirearmController Create(FikaBot player, Weapon weapon)
    {
        var controller = CreateController<BotFirearmController>(player, weapon);
        controller._fikaPlayer = player;
        controller._isGrenadeLauncher = weapon.IsGrenadeLauncher;
        return controller;
    }
}
