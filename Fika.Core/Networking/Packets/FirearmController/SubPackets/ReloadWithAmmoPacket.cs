using System.Buffers;
using EFT.InventoryLogic;
using Fika.Core.Main.ObservedClasses.HandsControllers;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;

namespace Fika.Core.Networking.Packets.FirearmController.SubPackets;

public readonly struct ReloadWithAmmoPacket : IFirearmPacket
{
    public readonly EReloadWithAmmoStatus Status;
    public readonly ushort AmmoCount;
    public readonly string[] AmmoIds;

    /// <summary>
    /// How many rounds went into the magazine, sent with <see cref="EReloadWithAmmoStatus.EndReload"/>
    /// </summary>
    public readonly ushort LoadedAmount;

    public EFirearmPacketType Type => EFirearmPacketType.ReloadWithAmmo;

    public ReloadWithAmmoPacket(EReloadWithAmmoStatus status, string[] ammoIds = null)
    {
        Status = status;
        AmmoCount = (ushort)(ammoIds?.Length ?? 0);
        AmmoIds = ammoIds ?? [];
    }

    /// <summary>
    /// The end of a reload
    /// </summary>
    public ReloadWithAmmoPacket(int loadedAmount)
    {
        Status = EReloadWithAmmoStatus.EndReload;
        LoadedAmount = (ushort)loadedAmount;
        AmmoIds = [];
    }

    public ReloadWithAmmoPacket(NetDataReader reader)
    {
        Status = reader.GetEnum<EReloadWithAmmoStatus>();

        if (Status == EReloadWithAmmoStatus.StartReload)
        {
            AmmoCount = reader.GetUShort();

            if (AmmoCount > 0)
            {
                AmmoIds = ArrayPool<string>.Shared.Rent(AmmoCount);
                for (var i = 0; i < AmmoCount; i++)
                {
                    AmmoIds[i] = reader.GetString();
                }
            }
            else
            {
                AmmoIds = [];
            }
        }
        else
        {
            AmmoCount = 0;
            AmmoIds = [];
            if (Status == EReloadWithAmmoStatus.EndReload)
            {
                LoadedAmount = reader.GetUShort();
            }
        }
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.PutEnum(Status);

        if (Status == EReloadWithAmmoStatus.StartReload)
        {
            writer.Put(AmmoCount);
            for (var i = 0; i < AmmoCount; i++)
            {
                writer.Put(AmmoIds[i]);
            }
        }
        else if (Status == EReloadWithAmmoStatus.EndReload)
        {
            writer.Put(LoadedAmount);
        }
    }

    public readonly void Execute(FikaPlayer player)
    {
        try
        {
            if (player is ObservedPlayer observedPlayer)
            {
                var interrupted = observedPlayer.InterruptedReload;
                observedPlayer.InterruptedReload = null;
                if (Status == EReloadWithAmmoStatus.EndReload && interrupted != null)
                {
                    interrupted(LoadedAmount);
                    return;
                }
            }

            if (player.HandsController is ObservedFirearmController controller)
            {
                if (Status == EReloadWithAmmoStatus.AbortReload)
                {
                    controller.CurrentOperation.SetTriggerPressed(true);
                }

                if (Status == EReloadWithAmmoStatus.EndReload)
                {
                    controller.EndReloadWithAmmo(LoadedAmount);
                }

                if (Status == EReloadWithAmmoStatus.StartReload && AmmoCount > 0)
                {
                    var bullets = controller.FindAmmoByIds(AmmoIds, AmmoCount);
                    AmmoPack ammoPack = new(bullets.ToIl2CppList());

                    controller.FastForwardCurrentState();
                    controller.CurrentOperation.ReloadWithAmmo(ammoPack, null, null);
                }
            }
        }
        finally
        {
            if (AmmoCount > 0)
            {
                ArrayPool<string>.Shared.Return(AmmoIds, true);
            }
        }
    }
}