using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Weather;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Generic.SubPackets;

namespace Fika.Core.Networking.Packets.World;

public static class RequestSubPackets
{
    public class SpawnPointRequest : IRequestPacket
    {
        public string Infiltration;
        public Vector3 Position;
        public Quaternion Rotation;

        public SpawnPointRequest(string name, Vector3 position, Quaternion rotation)
        {
            Infiltration = name;
            Position = position;
            Rotation = rotation;
        }

        public SpawnPointRequest()
        {

        }

        public SpawnPointRequest(NetDataReader reader)
        {
            Infiltration = reader.GetString();
            Position = reader.GetUnmanaged<Vector3>();
            Rotation = reader.GetUnmanaged<Quaternion>();
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null)
            {
                if (FikaBackendUtils.IsServer && !string.IsNullOrEmpty(fikaGame.GameController.InfiltrationPoint) && fikaGame.GameController.SpawnPoint != null)
                {
                    RequestPacket response = new()
                    {
                        Type = ERequestSubPacketType.SpawnPoint,
                        RequestSubPacket = new SpawnPointRequest(fikaGame.GameController.InfiltrationPoint,
                        fikaGame.GameController.SpawnPoint.Position, fikaGame.GameController.SpawnPoint.Rotation)
                    };

                    server.SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
                    return;
                }
            }

            FikaGlobals.LogError("SpawnPointRequest::HandleRequest: CoopGame was null upon receiving packet!");
        }

        public void HandleResponse()
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null)
            {
                if (!string.IsNullOrEmpty(Infiltration))
                {
                    fikaGame.GameController.InfiltrationPoint = Infiltration;
                    fikaGame.GameController.ClientSpawnPosition = Position;
                    fikaGame.GameController.ClientSpawnRotation = Rotation;
                    FikaGlobals.LogInfo($"Received spawn position from host: {Position:F2}, rotation: {Rotation:F2}");
                    return;
                }
                FikaGlobals.LogError("SpawnPointRequest::HandleResponse: Infiltration was empty!");
                return;
            }

            FikaGlobals.LogError("SpawnPointRequest::HandleResponse: CoopGame was null upon receiving packet!");
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(Infiltration);
            writer.PutUnmanaged(Position);
            writer.PutUnmanaged(Rotation);
        }
    }

    public class WeatherRequest : IRequestPacket
    {
        public ESeason Season;
        public Vector3 SpringSnowFactor;
        public WeatherNode[] WeatherClasses;

        public WeatherRequest()
        {

        }

        public WeatherRequest(NetDataReader reader)
        {
            Season = reader.GetEnum<ESeason>();
            SpringSnowFactor = reader.GetUnmanaged<Vector3>();
            var amount = reader.GetInt();
            WeatherClasses = new WeatherNode[amount];
            for (var i = 0; i < amount; i++)
            {
                WeatherClasses[i] = reader.GetWeatherClass();
            }
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null && fikaGame.GameController.WeatherClasses != null && fikaGame.GameController.WeatherClasses.Length > 0)
            {
                RequestPacket response = new()
                {
                    Type = ERequestSubPacketType.Weather,
                    RequestSubPacket = new WeatherRequest()
                    {
                        Season = fikaGame.Season,
                        SpringSnowFactor = fikaGame.SeasonsSettings != null ? fikaGame.SeasonsSettings.SpringSnowFactor : Vector3.zero,
                        WeatherClasses = fikaGame.GameController.WeatherClasses
                    }
                };

                server.SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
            }
        }

        public void HandleResponse()
        {
            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null)
            {
                fikaGame.Season = Season;
                if (SpringSnowFactor != Vector3.zero)
                {
                    fikaGame.SeasonsSettings = new()
                    {
                        SpringSnowFactor = SpringSnowFactor
                    };
                }
                fikaGame.GameController.WeatherClasses = WeatherClasses;
                return;
            }

            FikaGlobals.LogError("WeatherRequest::HandleResponse: CoopGame was null upon receiving packet!");
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.PutEnum(Season);
            writer.PutUnmanaged(SpringSnowFactor);
            var amount = WeatherClasses.Length;
            writer.Put(amount);
            for (var i = 0; i < amount; i++)
            {
                writer.PutWeatherClass(WeatherClasses[i]);
            }
        }
    }

    public class ExfiltrationRequest : IRequestPacket
    {
        public byte[] Data;

        public ExfiltrationRequest()
        {

        }

        public ExfiltrationRequest(NetDataReader reader)
        {
            Data = reader.GetByteArray();
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            if (ExfiltrationController.Instance == null)
            {
                FikaGlobals.LogError("ExfiltrationRequest::HandleRequest: ExfiltrationController was null!");
                return;
            }

            var exfilController = ExfiltrationController.Instance;
            var allExfils = exfilController.ExfiltrationPoints;

            NetDataWriter writer = new();
            writer.Put(allExfils.Length);
            foreach (var exfilPoint in allExfils)
            {
                writer.Put(exfilPoint.Settings.Name);
                writer.PutEnum(exfilPoint.Status);
                writer.Put(exfilPoint.Settings.StartTime);
                if (exfilPoint.Status == EExfiltrationStatus.Countdown)
                {
                    writer.Put(exfilPoint.ExfiltrationStartTime);
                }
            }

            RequestPacket response = new()
            {
                Type = ERequestSubPacketType.Exfiltration,
                RequestSubPacket = new ExfiltrationRequest()
                {
                    Data = writer.Data
                }
            };
            server.SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
        }

        public void HandleResponse()
        {
            if (Data == null || Data.Length == 0)
            {
                FikaGlobals.LogError("ExfiltrationRequest::HandleRequest: Data was null or empty!");
                return;
            }

            if (ExfiltrationController.Instance == null)
            {
                FikaGlobals.LogError("ExfiltrationRequest::HandleRequest: ExfiltrationController was null!");
                return;
            }

            var exfilController = ExfiltrationController.Instance;
            var allExfils = exfilController.ExfiltrationPoints;

            NetDataReader reader = new(Data);
            var amount = reader.GetInt();
            FikaGlobals.LogInfo($"Received {amount} exfils from the server");
            for (var i = 0; i < amount; i++)
            {
                var name = reader.GetString();
                var status = reader.GetEnum<EExfiltrationStatus>();
                var startTime = reader.GetInt();
                var exfilStartTime = -1f;
                if (status == EExfiltrationStatus.Countdown)
                {
                    exfilStartTime = reader.GetFloat();
                }

                var exfilPoint = allExfils.FirstOrDefault(x => x.Settings.Name == name);
                if (exfilPoint != null)
                {
                    exfilPoint.Status = status;
                    exfilPoint.Settings.StartTime = startTime;
                    if (exfilStartTime > 0)
                    {
                        exfilPoint.ExfiltrationStartTime = exfilStartTime;
                    }
                }
            }

            var fikaGame = FikaGlobals.FikaGame;
            if (fikaGame != null)
            {
                (fikaGame.GameController as ClientGameController).ExfiltrationReceived = true;
            }
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.PutByteArray(Data);
        }
    }

    public class TraderServicesRequest : IRequestPacket
    {
        public int NetId;
        public string TraderId;
        public List<TraderServiceAvailabilityData> Services;

        public TraderServicesRequest()
        {

        }

        public TraderServicesRequest(NetDataReader reader)
        {
            NetId = reader.GetInt();
            var isRequest = reader.GetBool();
            if (isRequest)
            {
                TraderId = reader.GetString();
                return;
            }

            Services = [];
            var amount = reader.GetInt();
            if (amount > 0)
            {
                for (var i = 0; i < amount; i++)
                {
                    Services.Add(reader.GetTraderService());
                }
            }
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            if (FikaGlobals.NetworkManager.CoopHandler.Players.TryGetValue(NetId, out var playerToApply))
            {
                var services = playerToApply.GetAvailableTraderServices(TraderId).ToList();
                RequestPacket response = new()
                {
                    Type = ERequestSubPacketType.TraderServices,
                    RequestSubPacket = new TraderServicesRequest()
                    {
                        NetId = NetId,
                        Services = services
                    }
                };

                server.SendDataToPeer(ref response, DeliveryMethod.ReliableOrdered, peer);
            }
        }

        public void HandleResponse()
        {
            if (Services == null || Services.Count < 1)
            {
                FikaGlobals.LogWarning("OnTraderServicesPacketReceived: Services was 0, but might be intentional. Skipping...");
                return;
            }

            if (FikaGlobals.NetworkManager.CoopHandler.Players.TryGetValue(NetId, out var playerToApply))
            {
                playerToApply.UpdateTraderServiceData((Services).ToIl2CppList());
            }
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
            var isRequest = !string.IsNullOrEmpty(TraderId);
            writer.Put(isRequest);
            if (isRequest)
            {
                writer.Put(TraderId);
                return;
            }

            var amount = Services.Count;
            writer.Put(amount);
            if (amount > 0)
            {
                for (var i = 0; i < Services.Count; i++)
                {
                    writer.PutTraderService(Services[i]);
                }
            }
        }
    }

    public class RequestCharactersPacket : IRequestPacket
    {
        public List<int> MissingIds;

        public RequestCharactersPacket(List<int> missingIds)
        {
#if DEBUG
            FikaGlobals.LogWarning($"Requesting {missingIds.Count} missing ids");
#endif
            MissingIds = [.. missingIds];
        }

        public RequestCharactersPacket(NetDataReader reader)
        {
            int amount = reader.GetUShort();
#if DEBUG
            FikaGlobals.LogWarning($"A client has requested {amount} missing players");
#endif
            if (amount > 0)
            {
                MissingIds = new(amount);
                for (var i = 0; i < amount; i++)
                {
                    MissingIds.Add(reader.GetInt());
                }
            }
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            if (MissingIds != null && server.CoopHandler != null)
            {
                foreach (var netId in MissingIds)
                {
#if DEBUG
                    FikaGlobals.LogWarning($"Looking for missing netId {netId}");
#endif
                    if (server.CoopHandler.Players.TryGetValue(netId, out var fikaPlayer))
                    {
#if DEBUG
                        FikaGlobals.LogWarning($"Found {fikaPlayer.Profile.Nickname} that was missing from client, sending...");
#endif
                        var playerInfoPacket = new PlayerInfoPacket()
                        {
                            Profile = fikaPlayer.Profile,
                            ControllerId = fikaPlayer.InventoryController.CurrentId,
                            FirstOperationId = fikaPlayer.InventoryController.NextOperationId
                        };

                        if (fikaPlayer.ActiveHealthController != null)
                        {
                            playerInfoPacket.HealthByteArray = fikaPlayer.ActiveHealthController.SerializeState();
                        }
                        else
                        {
                            playerInfoPacket.HealthByteArray = fikaPlayer.Profile.Health.SerializeHealthInfo();
                        }

                        if (fikaPlayer.HandsController != null)
                        {
                            playerInfoPacket.ControllerType = HandsControllerTypeConvert.FromController(fikaPlayer.HandsController);
                            playerInfoPacket.ItemId = fikaPlayer.HandsController.Item.Id;
                            playerInfoPacket.IsStationary = fikaPlayer.MovementContext.IsStationaryWeaponInHands;
                        }

                        var corpseTransforms = SendCharacterPacket.CaptureCorpse(fikaPlayer, out var corpseSettled);
                        var packet = new SendCharacterPacket(playerInfoPacket, fikaPlayer.HealthController.IsAlive,
                            fikaPlayer.IsAI, fikaPlayer.Transform.position, fikaPlayer.NetId, corpseTransforms, corpseSettled);

                        server.SendGenericPacketToPeer(in packet, DeliveryMethod.ReliableOrdered, peer);
                    }
                }
            }
        }

        /// <summary>
        /// Handled in <see cref="SendCharacterPacket.Execute(FikaPlayer)"/>
        /// </summary>
        public void HandleResponse()
        {
            // Do nothing
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put((ushort)MissingIds.Count);
            if (MissingIds.Count > 0)
            {
                foreach (var netId in MissingIds)
                {
                    writer.Put(netId);
                }
            }
        }
    }

    public class TransitPointsRequest : IRequestPacket
    {
        public int NetId;

        public TransitPointsRequest()
        {

        }

        public TransitPointsRequest(NetDataReader reader)
        {
            NetId = reader.GetInt();
        }

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            if (!server.CoopHandler.Players.TryGetValue(NetId, out var player))
            {
                FikaGlobals.LogWarning($"TransitPointsRequest: no player with netId {NetId}");
                return;
            }

            if (FikaGlobals.FikaGame?.GameController is HostGameController hostGameController)
            {
                hostGameController.SendTransitPoints([player], peer);
            }
        }
        
        public void HandleResponse()
        {
            // Do nothing
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
        }
    }

    public class BattlePassDocumentsRequest : IRequestPacket
    {
        public int NetId;
        public int Remaining;
        public List<int> Indices;
        public List<Item> Items;
        public List<Placement> Placements;

        public BattlePassDocumentsRequest()
        {

        }

        public BattlePassDocumentsRequest(NetDataReader reader)
        {
            NetId = reader.GetInt();
            Remaining = reader.GetInt();
            var amount = reader.GetInt();
            if (amount < 0)
            {
                return;
            }

            Indices = new(amount);
            Items = new(amount);
            for (var i = 0; i < amount; i++)
            {
                Indices.Add(reader.GetInt());
                Items.Add(reader.GetItem());
            }

            if (reader.GetBool())
            {
                Placements = new(amount);
                for (var i = 0; i < amount; i++)
                {
                    Placements.Add(new(reader.GetUnmanaged<Vector3>(), reader.GetUnmanaged<Vector3>()));
                }
            }
        }

        /// <summary>
        ///     Where a document lies in the host's world
        /// </summary>
        /// <param name="Position">World position</param>
        /// <param name="Rotation">World rotation in euler angles</param>
        public readonly record struct Placement(Vector3 Position, Vector3 Rotation);

        public void HandleRequest(NetPeer peer, FikaServer server)
        {
            StaticManager.BeginCoroutine(SpawnDocuments(NetId, Remaining, peer, server).ToIl2Cpp());
        }

        private static IEnumerator SpawnDocuments(int netId, int remaining, NetPeer peer, FikaServer server)
        {
            // The client asks for these at the end of its own loot spawn, which can beat the observed player onto the host
            WaitForSeconds wait = new(0.25f);
            FikaPlayer player = null;
            for (var i = 0; i < 120; i++)
            {
                if (server.CoopHandler.Players.TryGetValue(netId, out player))
                {
                    break;
                }
                yield return wait;
            }

            if (player == null)
            {
                FikaGlobals.LogError($"BattlePassDocumentsRequest: no player with netId {netId} appeared, skipping documents");
                yield break;
            }

            if (server.BattlePassDocuments.TryGetValue(netId, out var response))
            {
                // A reconnecting player only gets back the documents nobody is carrying
                response = OnlyInWorld(response);
            }
            else
            {
                var gameWorld = Singleton<GameWorld>.Instance;
                response = new()
                {
                    NetId = netId,
                    Indices = [],
                    Items = []
                };

                var allowed = Math.Min(remaining, player.Profile.GetBattlePassDocumentLimitRemainingForRaid());
                foreach (var index in SelectDocuments(server, gameWorld, allowed))
                {
                    var lootItem = gameWorld._battlePassDocumentLootItems[index];
                    var item = lootItem.Item.CloneItem(null);
                    gameWorld.SpawnBattlePassDocument(lootItem, item, player.ProfileId);
                    response.Indices.Add(index);
                    response.Items.Add(item);
                }

                server.BattlePassDocuments.Add(netId, response);
            }

            RequestPacket packet = new()
            {
                Type = ERequestSubPacketType.BattlePassDocuments,
                RequestSubPacket = response
            };

            server.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
        }

        // A document can be picked up and dropped again, so it goes back where the host has it
        private static BattlePassDocumentsRequest OnlyInWorld(BattlePassDocumentsRequest rolled)
        {
            var lootList = Singleton<GameWorld>.Instance.LootList;
            Dictionary<string, Transform> looseItems = [];
            for (var i = 0; i < lootList.Count; i++)
            {
                if (lootList[i] is LootItem lootItem && lootItem.Item != null)
                {
                    looseItems[lootItem.Item.Id] = lootItem.transform;
                }
            }

            BattlePassDocumentsRequest inWorld = new()
            {
                NetId = rolled.NetId,
                Indices = [],
                Items = [],
                Placements = []
            };

            for (var i = 0; i < rolled.Items.Count; i++)
            {
                if (looseItems.TryGetValue(rolled.Items[i].Id, out var transform))
                {
                    inWorld.Indices.Add(rolled.Indices[i]);
                    inWorld.Items.Add(rolled.Items[i]);
                    inWorld.Placements.Add(new(transform.position, transform.rotation.eulerAngles));
                }
            }

            return inWorld;
        }

        /// <summary>
        ///     Spawn the host player's own documents at the spots every other player gets theirs
        /// </summary>
        /// <param name="gameWorld">World to spawn the documents in</param>
        /// <param name="player">The host's player</param>
        public static void SpawnSyncedForHost(GameWorld gameWorld, EFT.Player player)
        {
            var server = Singleton<FikaServer>.Instance;
            var allowed = player.Profile.GetBattlePassDocumentLimitRemainingForRaid();
            foreach (var index in SelectDocuments(server, gameWorld, allowed))
            {
                var lootItem = gameWorld._battlePassDocumentLootItems[index];
                gameWorld.SpawnBattlePassDocument(lootItem, lootItem.Item.CloneItem(null), player.ProfileId);
            }
        }

        private static List<int> SelectDocuments(FikaServer server, GameWorld gameWorld, int count)
        {
            var documents = gameWorld._battlePassDocumentLootItems;
            var total = documents != null ? documents.Count : 0;
            if (count <= 0 || total == 0)
            {
                return [];
            }

            if (FikaPlugin.Instance.Settings.SyncBattlePassDocumentSpawns)
            {
                var order = server.BattlePassDocumentOrder;
                if (order.Count != total)
                {
                    order.Clear();
                    for (var i = 0; i < total; i++)
                    {
                        order.Add(i);
                    }

                    for (var i = total - 1; i > 0; i--)
                    {
                        var swap = UnityEngine.Random.Range(0, i + 1);
                        (order[i], order[swap]) = (order[swap], order[i]);
                    }
                }

                return order.GetRange(0, Math.Min(count, total));
            }

            List<int> pool = new(total);
            for (var i = 0; i < total; i++)
            {
                pool.Add(i);
            }

            if (count >= total)
            {
                return pool;
            }

            List<int> selected = new(count);
            for (var i = 0; i < count; i++)
            {
                var swap = UnityEngine.Random.Range(i, pool.Count);
                (pool[i], pool[swap]) = (pool[swap], pool[i]);
                selected.Add(pool[i]);
            }

            return selected;
        }

        public void HandleResponse()
        {
            if (Items == null || Items.Count == 0)
            {
                return;
            }

            var gameWorld = Singleton<GameWorld>.Instance;
            var documents = gameWorld._battlePassDocumentLootItems;
            var profileId = gameWorld.MainPlayer.ProfileId;
            for (var i = 0; i < Items.Count; i++)
            {
                var placement = Placements?[i];
                gameWorld.SpawnBattlePassDocument(documents[Indices[i]], Items[i], profileId, placement?.Position, placement?.Rotation);
            }

            FikaGlobals.LogInfo($"Spawned {Items.Count} battle pass documents from the host");
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(NetId);
            writer.Put(Remaining);
            writer.Put(Items != null ? Items.Count : -1);
            if (Items == null)
            {
                return;
            }

            for (var i = 0; i < Items.Count; i++)
            {
                writer.Put(Indices[i]);
                writer.PutItem(Items[i]);
            }

            writer.Put(Placements != null);
            if (Placements != null)
            {
                for (var i = 0; i < Placements.Count; i++)
                {
                    writer.PutUnmanaged(Placements[i].Position);
                    writer.PutUnmanaged(Placements[i].Rotation);
                }
            }
        }
    }
}
