using EFT;
using Fika.Core.Main.Components;

namespace Fika.Core.Networking.Packets.Generic.SubPackets;

public readonly struct SendCharacterPacket : IGenericPacket
{
    public EGenericPacketType Type => EGenericPacketType.SendCharacter;

    public SendCharacterPacket(PlayerInfoPacket playerInfoPacket, bool isAlive, bool isAi, Vector3 position, int netId,
        CorpseTransformSyncs? corpseTransforms = null, bool corpseSettled = true)
    {
        PlayerInfoPacket = playerInfoPacket;
        IsAlive = isAlive;
        IsAI = isAi;
        Position = position;
        NetId = netId;
        CorpseTransforms = corpseTransforms;
        CorpseSettled = corpseSettled;
    }

    public SendCharacterPacket(NetDataReader reader)
    {
        PlayerInfoPacket = reader.GetPlayerInfoPacket();
        IsAlive = reader.GetBool();
        IsAI = reader.GetBool();
        Position = reader.GetUnmanaged<Vector3>();
        NetId = reader.GetInt();
        if (reader.GetBool())
        {
            CorpseTransformSyncs transforms = new();
            for (var i = 0; i < CorpseTransformSyncs.Count; i++)
            {
                transforms.Set(i, new()
                {
                    Position = reader.GetUnmanaged<Vector3>(),
                    Rotation = reader.GetUnmanaged<Quaternion>()
                });
            }
            CorpseTransforms = transforms;
            CorpseSettled = reader.GetBool();
        }
        else
        {
            CorpseSettled = true;
        }
    }

    public readonly PlayerInfoPacket PlayerInfoPacket;
    public readonly bool IsAlive;
    public readonly bool IsAI;
    public readonly Vector3 Position;
    public readonly int NetId;
    public readonly CorpseTransformSyncs? CorpseTransforms;
    public readonly bool CorpseSettled;

    /// <summary>
    ///     Capture the bone transforms of a dead player's corpse
    /// </summary>
    /// <param name="player">Player to capture the corpse of</param>
    /// <param name="settled">False while the corpse is still falling</param>
    /// <returns>The bone transforms, or null when the player is alive or has no corpse</returns>
    public static CorpseTransformSyncs? CaptureCorpse(EFT.Player player, out bool settled)
    {
        settled = true;
        var corpse = player.Corpse;
        if (player.HealthController.IsAlive || corpse == null)
        {
            return null;
        }

        settled = !corpse.HasRagdoll || corpse.Ragdoll._isPhysicsDone;
        CorpseTransformSyncs transforms = new();
        corpse.CaptureWorldTransformSyncs(ref transforms);
        return transforms;
    }

    public readonly void Execute()
    {
        if (CoopHandler.TryGetCoopHandler(out var handler))
        {
            handler.QueueProfile(PlayerInfoPacket.Profile, PlayerInfoPacket.HealthByteArray, Position, NetId, IsAlive, IsAI,
                PlayerInfoPacket.ControllerId, PlayerInfoPacket.FirstOperationId, PlayerInfoPacket.IsZombie,
                PlayerInfoPacket.ItemId, PlayerInfoPacket.ControllerType, CorpseTransforms, CorpseSettled);
        }
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.PutPlayerInfoPacket(PlayerInfoPacket);
        writer.Put(IsAlive);
        writer.Put(IsAI);
        writer.PutUnmanaged(Position);
        writer.Put(NetId);
        writer.Put(CorpseTransforms.HasValue);
        if (CorpseTransforms.HasValue)
        {
            var transforms = CorpseTransforms.Value;
            for (var i = 0; i < CorpseTransformSyncs.Count; i++)
            {
                var transform = transforms.Get(i);
                writer.PutUnmanaged(transform.Position);
                writer.PutUnmanaged(transform.Rotation);
            }
            writer.Put(CorpseSettled);
        }
    }
}

public struct PlayerInfoPacket
{
    public Profile Profile;
    public MongoID ControllerId;
    public MongoID? ItemId;

    public byte[] HealthByteArray;

    public ushort FirstOperationId;
    public EHandsControllerType ControllerType;

    public bool IsStationary;
    public bool IsZombie;
}
