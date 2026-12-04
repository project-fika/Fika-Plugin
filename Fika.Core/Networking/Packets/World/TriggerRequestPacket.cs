namespace Fika.Core.Networking.Packets.World;

public struct TriggerRequestPacket : INetSerializable
{
    public string TriggerId;
    public int NetId;

    public void Deserialize(NetDataReader reader)
    {
        TriggerId = reader.GetString();
        NetId = reader.GetInt();
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(TriggerId);
        writer.Put(NetId);
    }
}
