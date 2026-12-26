using EFT;
using EFT.Communications;
using EFT.Counters;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Comfort.Common;
using Il2CppInterop.Runtime.Injection;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Communication;

namespace Fika.Core.Main.ClientClasses;

public sealed class ClientStatisticsManager : BaseStatisticsManager
{
    private const int SyncIntervalMilliseconds = 5000;

    private static ClientStatisticsManager _syncing;

    public ClientStatisticsManager(IntPtr pointer) : base(pointer)
    {
    }

    public ClientStatisticsManager() : base(ClassInjector.DerivedConstructorPointer<ClientStatisticsManager>())
    {
        ClassInjector.DerivedConstructorBody(this);
        ClassInjector.InvokeBaseConstructor<BaseStatisticsManager>(this);
    }

    public override void ShowStatNotification(LocalizationKey localizationKey1, LocalizationKey localizationKey2, int value)
    {
        if (value > 0)
        {
            NotificationManager.DisplayNotification(new StatisticNotification(localizationKey1, localizationKey2, value));
        }
    }

    public override void BeginStatisticsSession()
    {
        base.BeginStatisticsSession();

        // Starting the session clears the counters, so the stats the host kept from before a reconnect go back in afterwards
        if (FikaReconnect.TryTakeSessionStats(Profile.ProfileId, out var stats))
        {
            try
            {
                Restore(stats);
            }
            catch (Exception ex)
            {
                FikaGlobals.LogError($"Could not restore the session stats from before the reconnect: {ex}");
            }
        }

        if (FikaBackendUtils.IsClient)
        {
            _syncing = this;
            _ = SyncWithHost();
        }
    }

    public override void EndStatisticsSession(ExitStatus exitStatus, float pastTime)
    {
        if (_syncing == this)
        {
            _syncing = null;
        }

        base.EndStatisticsSession(exitStatus, pastTime);
    }

    private async Task SyncWithHost()
    {
        NetDataWriter last = new();
        NetDataWriter current = new();
        while (_syncing == this)
        {
            await Task.Delay(SyncIntervalMilliseconds);
            if (_syncing != this || !Singleton<FikaClient>.Instantiated)
            {
                continue;
            }

            try
            {
                var packet = CreateSessionStats();
                current.Reset();
                packet.Serialize(current);
                if (current.AsReadOnlySpan().SequenceEqual(last.AsReadOnlySpan()))
                {
                    continue;
                }

                Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
                (last, current) = (current, last);
            }
            catch (Exception ex)
            {
                FikaGlobals.LogError($"Could not send session stats to the host: {ex}");
            }
        }
    }

    /// <summary>
    ///     Capture the session statistics of the local player
    /// </summary>
    /// <returns>The statistics in the form the host keeps for a reconnect</returns>
    public SessionStatsPacket CreateSessionStats()
    {
        var skills = Profile.Skills.Skills;
        List<SessionStatsPacket.SkillProgress> progress = new(skills.Length);
        for (var i = 0; i < skills.Length; i++)
        {
            var skill = skills[i];
            progress.Add(new SessionStatsPacket.SkillProgress
            {
                Id = skill.Id,
                Current = skill.Current,
                PointsEarned = skill.PointsEarned
            });
        }

        return new SessionStatsPacket
        {
            ProfileId = Profile.ProfileId,
            StatsData = SerializeStats(Profile.EftStats),
            TotalHealValue = _totalHealValue,
            TotalEnergyValue = _totalEnergyValue,
            TotalHydrationValue = _totalHydrationValue,
            HealingExp = HealingExp,
            StartTimeTicks = _startTime.Ticks,
            Skills = progress,
            StackableStartCounts = GetStackableStartCounts()
        };
    }

    private List<SessionStatsPacket.StackableCount> GetStackableStartCounts()
    {
        List<SessionStatsPacket.StackableCount> counts = [];
        var startCounts = _stackableObjectsStartCount;
        if (startCounts == null)
        {
            return counts;
        }

        foreach (var pair in startCounts)
        {
            List<string> values = [];
            foreach (var value in pair.Key.Set)
            {
                values.Add(value);
            }

            counts.Add(new SessionStatsPacket.StackableCount
            {
                ValueType = pair.Key.ValueType,
                Values = values,
                Count = pair.Value
            });
        }

        return counts;
    }

    private static byte[] SerializeStats(ProfileStats stats)
    {
        NetDataWriter writer = new();
        writer.PutEFTProfileStatsDescriptor(new ProfileStatsDescriptor(stats));
        return writer.CopyData();
    }

    private void Restore(SessionStatsPacket stats)
    {
        NetDataReader reader = new(stats.StatsData);
        var profileStats = new ProfileStats(reader.GetEFTProfileStatsDescriptor());
        Profile.EftStats = profileStats;
        DamageHistory = profileStats.DamageHistory;
        _totalHealValue = stats.TotalHealValue;
        _totalEnergyValue = stats.TotalEnergyValue;
        _totalHydrationValue = stats.TotalHydrationValue;
        HealingExp = stats.HealingExp;
        _startTime = new Il2CppSystem.DateTime(stats.StartTimeTicks, Il2CppSystem.DateTimeKind.Utc);
        RestoreStackableStartCounts(stats.StackableStartCounts);

        var counters = profileStats.SessionCounters;
        FikaGlobals.LogInfo($"Restored session stats from before the reconnect. Kills: {counters.GetInt(PredefinedCounters.Kills)}, "
            + $"experience: {counters.GetAllInt(new Il2CppSystem.Object[] { CounterTag.Exp.BoxIl2Cpp() })}");

        var skills = Profile.Skills.Skills;
        for (var i = 0; i < stats.Skills.Count; i++)
        {
            var saved = stats.Skills[i];
            for (var j = 0; j < skills.Length; j++)
            {
                if (skills[j].Id == saved.Id)
                {
                    skills[j].Current = saved.Current;
                    skills[j].SetPointsEarnedInSession(saved.PointsEarned, false);
                    break;
                }
            }
        }
    }
    
    private void RestoreStackableStartCounts(List<SessionStatsPacket.StackableCount> counts)
    {
        if (counts == null || counts.Count == 0)
        {
            return;
        }

        Il2CppSystem.Collections.Generic.Dictionary<CountersCollection.Identifier, long> startCounts = new();
        for (var i = 0; i < counts.Count; i++)
        {
            var count = counts[i];
            Il2CppSystem.Collections.Generic.List<string> values = new();
            for (var j = 0; j < count.Values.Count; j++)
            {
                values.Add(count.Values[j]);
            }

            var identifier = new CountersCollection.Identifier(count.ValueType,
                values.Cast<Il2CppSystem.Collections.Generic.IEnumerable<string>>());
            startCounts[identifier] = count.Count;
        }

        _stackableObjectsStartCount = startCounts;
    }
}
