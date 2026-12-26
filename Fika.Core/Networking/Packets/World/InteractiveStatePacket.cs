namespace Fika.Core.Networking.Packets.World;

/// <summary>
/// What a door, container or switch rests in on the host after somebody worked it
/// </summary>
public class InteractiveStatePacket : INetSerializable
{
    public string Id;
    public byte State;
    public bool IsBroken;

    public void Deserialize(NetDataReader reader)
    {
        Id = reader.GetString();
        State = reader.GetByte();
        IsBroken = reader.GetBool();
    }

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Id);
        writer.Put(State);
        writer.Put(IsBroken);
    }
}
