using Fika.Core.Main.Players;

namespace Fika.Core.Networking.Packets.Player.Common.SubPackets;

public readonly struct RevivedPlayerPacket : IPlayerPacket
{
    public EPlayerPacketType Type => EPlayerPacketType.RevivedPlayer;

    public readonly void Execute(FikaPlayer player)
    {
        if (player.IsYourPlayer)
        {
            player.ToggleDowned(false);
        }
    }

    public readonly void Serialize(NetDataWriter writer)
    {

    }
}
