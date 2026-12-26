using EFT;
using EFT.Communications;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.UI.Custom;
using static Fika.Core.UI.FikaUIGlobals;

namespace Fika.Core.Networking.Packets.Generic.SubPackets;

public readonly struct ClientDisconnectedPacket : IGenericPacket
{
    public EGenericPacketType Type => EGenericPacketType.ClientDisconnected;

    public ClientDisconnectedPacket(string name, int netId)
    {
        Name = name;
        NetId = netId;
    }

    public ClientDisconnectedPacket(NetDataReader reader)
    {
        Name = reader.GetString();
        NetId = reader.GetInt();
    }

    public readonly string Name;
    public readonly int NetId;

    public readonly void Execute()
    {
        if (LoadingScreenUI.Instance != null)
        {
            LoadingScreenUI.Instance.DeletePlayer(NetId);
        }

        var message = string.Format(LocaleUtils.UI_PLAYER_DISCONNECTED.Localized(), ColorizeText(EColor.BLUE, Name));
        FikaGlobals.DisplayMessage(message);
    }

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(Name);
        writer.Put(NetId);
    }
}
