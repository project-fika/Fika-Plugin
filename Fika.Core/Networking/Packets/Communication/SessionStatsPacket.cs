using System.Collections.Generic;
using EFT;
using EFT.Counters;

namespace Fika.Core.Networking.Packets.Communication;

public struct SessionStatsPacket : INetSerializable
{
    public string ProfileId;
    public byte[] StatsData;
    public float TotalHealValue;
    public float TotalEnergyValue;
    public float TotalHydrationValue;
    public float HealingExp;
    public long StartTimeTicks;
    public List<SkillProgress> Skills;
    public List<StackableCount> StackableStartCounts;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(ProfileId);
        writer.PutByteArray(StatsData);
        writer.Put(TotalHealValue);
        writer.Put(TotalEnergyValue);
        writer.Put(TotalHydrationValue);
        writer.Put(HealingExp);
        writer.Put(StartTimeTicks);
        writer.Put(Skills.Count);
        for (var i = 0; i < Skills.Count; i++)
        {
            var skill = Skills[i];
            writer.PutEnum(skill.Id);
            writer.Put(skill.Current);
            writer.Put(skill.PointsEarned);
        }
        writer.Put(StackableStartCounts.Count);
        for (var i = 0; i < StackableStartCounts.Count; i++)
        {
            var stackable = StackableStartCounts[i];
            writer.PutEnum(stackable.ValueType);
            writer.Put(stackable.Values.Count);
            for (var j = 0; j < stackable.Values.Count; j++)
            {
                writer.Put(stackable.Values[j]);
            }
            writer.Put(stackable.Count);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        ProfileId = reader.GetString();
        StatsData = reader.GetByteArray();
        TotalHealValue = reader.GetFloat();
        TotalEnergyValue = reader.GetFloat();
        TotalHydrationValue = reader.GetFloat();
        HealingExp = reader.GetFloat();
        StartTimeTicks = reader.GetLong();
        var count = reader.GetInt();
        Skills = new(count);
        for (var i = 0; i < count; i++)
        {
            Skills.Add(new SkillProgress
            {
                Id = reader.GetEnum<ESkillId>(),
                Current = reader.GetFloat(),
                PointsEarned = reader.GetFloat()
            });
        }
        var stackableCount = reader.GetInt();
        StackableStartCounts = new(stackableCount);
        for (var i = 0; i < stackableCount; i++)
        {
            var valueType = reader.GetEnum<CounterValueType>();
            var valueCount = reader.GetInt();
            List<string> values = new(valueCount);
            for (var j = 0; j < valueCount; j++)
            {
                values.Add(reader.GetString());
            }
            StackableStartCounts.Add(new StackableCount
            {
                ValueType = valueType,
                Values = values,
                Count = reader.GetLong()
            });
        }
    }

    public struct SkillProgress
    {
        public ESkillId Id;
        public float Current;
        public float PointsEarned;
    }
    
    public struct StackableCount
    {
        public CounterValueType ValueType;
        public List<string> Values;
        public long Count;
    }
}
