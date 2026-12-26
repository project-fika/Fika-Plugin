namespace Fika.Core.Networking.Packets.World;

public class WorldLootPacket : INetSerializable
{
    public string LocationId;
    /// <summary>
    /// Set when the player with this profile rejoins a running raid. The host sends all other players right behind the loot
    /// </summary>
    public string RejoiningProfileId;
    public byte[] Data;

    public void Deserialize(NetDataReader reader)
    {
        LocationId = reader.GetString();
        RejoiningProfileId = reader.GetString();
        Data = reader.DecompressAndGetByteArray();
    }

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(LocationId ?? string.Empty);
        writer.Put(RejoiningProfileId ?? string.Empty);
        writer.CompressAndPutByteArray(Data);
    }
}
