namespace Fika.Core.Networking.Packets.World;

public struct TriggerZonePresencePacket : INetSerializable
{
    public int ZoneKey;
    public int NetId;
    public bool Entered;

    public void Deserialize(NetDataReader reader)
    {
        ZoneKey = reader.GetInt();
        NetId = reader.GetInt();
        Entered = reader.GetBool();
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(ZoneKey);
        writer.Put(NetId);
        writer.Put(Entered);
    }
}
