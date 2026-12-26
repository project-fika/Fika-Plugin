using System.Collections.Generic;

namespace Fika.Core.Networking.Packets.World;

/// <summary>
/// Where the loose loot came to rest on the host
/// </summary>
public class SettledLootPacket : INetSerializable
{
    private const float RotationScale = short.MaxValue;

    public List<(int NetId, Vector3 Position, Quaternion Rotation)> Items = [];

    public void Deserialize(NetDataReader reader)
    {
        var count = reader.GetUShort();
        Items = new(count);
        for (var i = 0; i < count; i++)
        {
            var netId = reader.GetInt();
            var position = reader.GetUnmanaged<Vector3>();
            var rotation = new Quaternion(reader.GetShort() / RotationScale, reader.GetShort() / RotationScale,
                reader.GetShort() / RotationScale, reader.GetShort() / RotationScale);
            Items.Add((netId, position, rotation));
        }
    }

    public void Serialize(NetDataWriter writer)
    {
        writer.Put((ushort)Items.Count);
        foreach (var (netId, position, rotation) in Items)
        {
            writer.Put(netId);
            writer.PutUnmanaged(position);
            writer.Put((short)(rotation.x * RotationScale));
            writer.Put((short)(rotation.y * RotationScale));
            writer.Put((short)(rotation.z * RotationScale));
            writer.Put((short)(rotation.w * RotationScale));
        }
    }
}
