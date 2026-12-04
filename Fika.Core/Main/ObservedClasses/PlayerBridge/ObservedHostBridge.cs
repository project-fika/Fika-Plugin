using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.HealthSystem;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using System;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;

namespace Fika.Core.Main.ObservedClasses.PlayerBridge;

public sealed class ObservedHostBridge : Il2CppSystem.Object, BodyPartCollider.IObserverToPlayerBridge
{
    private readonly ObservedPlayer _observedPlayer;

    public ObservedHostBridge(IntPtr pointer) : base(pointer)
    {
    }

    public ObservedHostBridge(ObservedPlayer observedPlayer) : base(ClassInjector.DerivedConstructorPointer<ObservedHostBridge>())
    {
        ClassInjector.DerivedConstructorBody(this);
        _observedPlayer = observedPlayer;
    }

    public IPlayer iPlayer
    {
        get
        {
            return _observedPlayer;
        }
    }

    public float WorldTime
    {
        get
        {
            return Singleton<AbstractGame>.Instance.LastServerTimeStamp;
        }
    }

    public bool UsingSimplifiedSkeleton
    {
        get
        {
            return _observedPlayer.UsedSimplifiedSkeleton;
        }
    }

    public void ApplyDamageInfo(DamageInfo damageInfo, EBodyPart bodyPartType, EBodyPartColliderType bodyPartCollider, float absorbed)
    {
        if (damageInfo.DamageType.IsEnvironmental() || damageInfo.DamageType == EDamageType.Environment)
        {
            return;
        }

        if (damageInfo.DamageType is EDamageType.Landmine or EDamageType.Artillery)
        {
            if (!FikaTriggerSync.InTriggerExplosion)
            {
                _observedPlayer.HandleExplosive(damageInfo, bodyPartType, bodyPartCollider);
            }

            return;
        }

        if (damageInfo.Player != null && (damageInfo.Player.iPlayer.IsYourPlayer || damageInfo.Player.iPlayer.IsAI))
        {
            _observedPlayer.ApplyDamageInfo(damageInfo, bodyPartType, bodyPartCollider, absorbed);
        }
    }

    public PlayerHitInfo ApplyShot(DamageInfo damageInfo, EBodyPart bodyPart, EBodyPartColliderType bodyPartCollider, EArmorPlateCollider armorPlateCollider, ShotId shotId)
    {
        if (damageInfo.DamageType is EDamageType.Sniper)
        {
            return _observedPlayer.HandleSniperShot(damageInfo, bodyPart, bodyPartCollider, armorPlateCollider, shotId);
        }

        if (damageInfo.Player != null && (damageInfo.Player.iPlayer.IsYourPlayer || damageInfo.Player.iPlayer.IsAI))
        {
            return _observedPlayer.ApplyShot(damageInfo, bodyPart, bodyPartCollider, armorPlateCollider, shotId);
        }

        _observedPlayer.ShotReactions(damageInfo, bodyPart);
        _observedPlayer.ApplyHitDebuff(damageInfo.Damage, 0f, bodyPart, damageInfo.DamageType);
        return new()
        {
            PoV = EPointOfView.ThirdPerson,
            Penetrated = damageInfo.Penetrated,
            Material = MaterialType.Body
        };
    }

    public bool CheckArmorHitByDirection(BodyPartCollider bodypart, Vector3 hitpoint, Vector3 shotNormal, Vector3 shotDirection)
    {
        return _observedPlayer.CheckArmorHitByDirection(bodypart);
    }

    public bool IsShotDeflectedByHeavyArmor(EBodyPartColliderType colliderType, EArmorPlateCollider armorPlateCollider, int shotSeed)
    {
        return _observedPlayer.IsShotDeflectedByHeavyArmor(colliderType, armorPlateCollider, shotSeed);
    }

    public bool SetShotStatus(BodyPartCollider bodypart, Shot shot, Vector3 hitpoint, Vector3 shotNormal, Vector3 shotDirection)
    {
        return _observedPlayer.SetShotStatus(bodypart, shot, hitpoint, shotNormal, shotDirection);
    }

    public bool TryGetArmorResistData(BodyPartCollider bodyPart, float penetrationPower, out ArmorResistanceData armorResistanceData)
    {
        return _observedPlayer.TryGetArmorResistData(bodyPart, penetrationPower, out armorResistanceData);
    }

}
