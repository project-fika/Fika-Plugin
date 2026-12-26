using System.Buffers;
using Fika.Core.Main.ObservedClasses.HandsControllers;
using Fika.Core.Main.Players;

namespace Fika.Core.Networking.Packets.FirearmController.SubPackets;

/// <summary>
/// A reload of a cylinder starts. It ends with <see cref="ReloadWithAmmoPacket"/>
/// </summary>
public readonly struct CylinderMagPacket : IFirearmPacket
{
    public readonly int CamoraIndex;
    public readonly bool HammerClosed;
    /// <summary>
    /// The rounds that are left are dropped first
    /// </summary>
    public readonly bool QuickReload;
    /// <summary>
    /// The camoras the owner fills, in that order
    /// </summary>
    public readonly byte[] Camoras;
    public readonly ushort AmmoCount;
    public readonly string[] AmmoIds;

    public EFirearmPacketType Type => EFirearmPacketType.CylinderMag;

    public CylinderMagPacket(int camoraIndex, bool hammerClosed, bool quickReload, byte[] camoras, string[] ammoIds)
    {
        CamoraIndex = camoraIndex;
        HammerClosed = hammerClosed;
        QuickReload = quickReload;
        Camoras = camoras;
        AmmoCount = (ushort)ammoIds.Length;
        AmmoIds = ammoIds;
    }

    public CylinderMagPacket(NetDataReader reader)
    {
        CamoraIndex = reader.GetByte();
        HammerClosed = reader.GetBool();
        QuickReload = reader.GetBool();

        Camoras = new byte[reader.GetByte()];
        for (var i = 0; i < Camoras.Length; i++)
        {
            Camoras[i] = reader.GetByte();
        }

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

    public static byte[] GetCamoras(EFT.Player.FirearmController.ReloadCylinderMagOperation reload)
    {
        var indexes = reload?._freeCamorasIndexes;
        if (indexes == null)
        {
            return [];
        }

        var camoras = new byte[indexes.Count];
        for (var i = 0; i < camoras.Length; i++)
        {
            camoras[i] = (byte)indexes[i];
        }
        return camoras;
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put((byte)CamoraIndex);
        writer.Put(HammerClosed);
        writer.Put(QuickReload);

        writer.Put((byte)Camoras.Length);
        foreach (var index in Camoras)
        {
            writer.Put(index);
        }

        writer.Put(AmmoCount);
        for (var i = 0; i < AmmoCount; i++)
        {
            writer.Put(AmmoIds[i]);
        }
    }

    public readonly void Execute(FikaPlayer player)
    {
        try
        {
            if (AmmoCount > 0 && player.HandsController is ObservedFirearmController controller)
            {
                controller.StartCylinderReload(in this);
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
