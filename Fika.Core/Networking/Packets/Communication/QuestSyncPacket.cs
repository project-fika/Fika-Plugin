using System.Collections.Generic;
using EFT;
using EFT.Quests;

namespace Fika.Core.Networking.Packets.Communication;

public struct QuestSyncPacket : INetSerializable
{
    public int NetId;
    public EQuestSyncType Type;
    public int QuestId;
    public MongoID ConditionId;
    public int Value;
    public MongoID? ItemId;
    public string ZoneId;
    public List<HeldQuestItem> HeldItems;
    public bool Completed;
    public QuestStatusData QuestData;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(NetId);
        writer.PutEnum(Type);
        switch (Type)
        {
            case EQuestSyncType.Conditional:
                writer.Put(QuestId);
                writer.PutMongoID(ConditionId);
                writer.Put(Value);
                break;
            case EQuestSyncType.ItemDrop:
                writer.PutNullableMongoID(ItemId);
                writer.Put(ZoneId);
                break;
            case EQuestSyncType.PlaceVisited:
                writer.Put(ZoneId);
                break;
            case EQuestSyncType.HeldQuestItems:
                writer.PutHeldQuestItems(HeldItems);
                break;
            case EQuestSyncType.CompletableItem:
                writer.PutNullableMongoID(ItemId);
                writer.Put(Completed);
                break;
            case EQuestSyncType.QuestStatus:
                writer.PutEFTQuestsQuestStatusData(QuestData);
                break;
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        NetId = reader.GetInt();
        Type = reader.GetEnum<EQuestSyncType>();
        switch (Type)
        {
            case EQuestSyncType.Conditional:
                QuestId = reader.GetInt();
                ConditionId = reader.GetMongoID();
                Value = reader.GetInt();
                break;
            case EQuestSyncType.ItemDrop:
                ItemId = reader.GetNullableMongoID();
                ZoneId = reader.GetString();
                break;
            case EQuestSyncType.PlaceVisited:
                ZoneId = reader.GetString();
                break;
            case EQuestSyncType.HeldQuestItems:
                HeldItems = reader.GetHeldQuestItems();
                break;
            case EQuestSyncType.CompletableItem:
                ItemId = reader.GetNullableMongoID();
                Completed = reader.GetBool();
                break;
            case EQuestSyncType.QuestStatus:
                QuestData = reader.GetEFTQuestsQuestStatusData();
                break;
        }
    }

    public enum EQuestSyncType
    {
        Conditional,
        ItemDrop,
        PlaceVisited,
        HeldQuestItems,
        CompletableItem,
        QuestStatus
    }
}

/// <summary>
///     Quest item a player carries
/// </summary>
/// <param name="Id">Id of the item</param>
/// <param name="TemplateId">Template of the item</param>
public readonly record struct HeldQuestItem(MongoID Id, MongoID TemplateId);
