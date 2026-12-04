namespace Fika.Core.Networking.Packets.World;

public struct TriggerEventPacket : INetSerializable
{
    public int TriggerId;
    public int OriginRaidId;

    public void Deserialize(NetDataReader reader)
    {
        TriggerId = reader.GetInt();
        OriginRaidId = reader.GetInt();
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(TriggerId);
        writer.Put(OriginRaidId);
    }
}
