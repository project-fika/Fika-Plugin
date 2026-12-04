using System.Collections.Generic;
using System.Runtime.Serialization;
using EFT;
using JsonType;
using System.Text.Json.Serialization;

namespace Fika.Core.UI.Models;

[DataContract]
public struct LobbyEntry(string serverId, string hostUsername, int playerCount,
    LobbyEntry.ELobbyStatus status, string location, ESideType side, EDateTime time,
    Dictionary<string, bool> players, bool isHeadless, string headlessRequesterNickname)
{
    [JsonInclude]
    [JsonPropertyName("serverId")]
    public string ServerId = serverId;

    [JsonInclude]
    [JsonPropertyName("hostUsername")]
    public string HostUsername = hostUsername;

    [JsonInclude]
    [JsonPropertyName("playerCount")]
    public int PlayerCount = playerCount;

    [JsonInclude]
    [JsonPropertyName("status")]
    public ELobbyStatus Status = status;

    [JsonInclude]
    [JsonPropertyName("location")]
    public string Location = location;

    [JsonInclude]
    [JsonPropertyName("side")]
    public ESideType Side = side;

    [JsonInclude]
    [JsonPropertyName("time")]
    public EDateTime Time = time;

    [JsonInclude]
    [JsonPropertyName("players")]
    public Dictionary<string, bool> Players = players;

    [JsonInclude]
    [JsonPropertyName("isHeadless")]
    public bool IsHeadless = isHeadless;

    [JsonInclude]
    [JsonPropertyName("headlessRequesterNickname")]
    public string HeadlessRequesterNickname = headlessRequesterNickname;

    public enum ELobbyStatus
    {
        LOADING = 0,
        IN_GAME = 1,
        COMPLETE = 2
    }
}
