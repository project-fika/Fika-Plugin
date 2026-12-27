using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT.HealthSystem;
using static EFT.HealthSystem.SyncHealthPacket;

namespace Fika.Core.Main.Utils;

/// <summary>
///     Holds back health sync for effects observers cannot rebuild. <see cref="NetworkHealthController"/> has no class
///     for the suppressed effects <see cref="ActiveHealthController"/> adds, so observers fail on the effect and on every
///     later packet that names its id.
/// </summary>
public sealed class ObservedEffectSync
{
    private static readonly HashSet<string> _networkEffects = typeof(NetworkHealthController)
        .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
        .Select(type => type.Name)
        .ToHashSet();

    private readonly HashSet<int> _heldBack = [];

    /// <summary>
    ///     Check whether observers can apply a health sync packet
    /// </summary>
    /// <param name="packet">Packet the local health controller or network health controller is about to send</param>
    /// <returns>False for an effect observers have no class for, and for every later packet about that effect</returns>
    public bool CanSend(SyncHealthPacket packet)
    {
        var data = packet.Data;
        switch (packet.SyncType)
        {
            case ESyncType.AddEffect:
                var effectName = HealthHelper.EffectTypeCode.Resolve(data.AddEffect.Type);
                if (_networkEffects.Contains(effectName)
                      || HealthHelper.EffectActivator<NetworkHealthController>._constructors.ContainsKey(effectName))
                {
                    return true;
                }

                _heldBack.Add(data.AddEffect.EffectId);
                return false;
            case ESyncType.RemoveEffect:
                return !_heldBack.Remove(data.RemoveEffect.EffectId);
            case ESyncType.EffectNextState:
                return !_heldBack.Contains(data.EffectNextState.EffectId);
            case ESyncType.EffectStateTime:
                return !_heldBack.Contains(data.EffectStateTime.EffectId);
            case ESyncType.EffectStrength:
                return !_heldBack.Contains(data.EffectStrength.EffectId);
            case ESyncType.EffectMedResource:
                return !_heldBack.Contains(data.EffectMedResource.EffectId);
            case ESyncType.EffectStimulatorBuff:
                return !_heldBack.Contains(data.EffectStimulatorBuff.EffectId);
            default:
                return true;
        }
    }
}
