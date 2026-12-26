using System.Reflection;
using Comfort.Common;
using EFT.SynchronizableObjects;
using Fika.Core.Main.HostClasses;
using Fika.Core.Main.Utils;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Tripwire;

internal class TripwireSynchronizableObject_GrenadeInWorldDestroyed_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TripwireSynchronizableObject).GetMethod(nameof(TripwireSynchronizableObject.GrenadeInWorldDestroyed));
    }

    [PatchPrefix]
    public static void Prefix(TripwireSynchronizableObject __instance)
    {
        // The world is released while the raid is torn down, and its grenades are destroyed after that
        var gameWorld = Singleton<FikaHostGameWorld>.Instance;
        if (FikaBackendUtils.IsServer && gameWorld != null && gameWorld.FikaHostWorld != null)
        {
            SynchronizableObjectPacket packet = new()
            {
                ObjectType = SynchronizableObjectType.Tripwire,
                ObjectId = __instance.ObjectId,
                PacketData = new()
                {
                    TripwireDataPacket = new()
                    {
                        State = ETripwireState.Exploded
                    }
                },
                Position = __instance.transform.position,
                Rotation = __instance.transform.rotation.eulerAngles,
                IsActive = true
            };

            var hostWorld = gameWorld.FikaHostWorld;
            hostWorld.WorldPacket.SyncObjectPackets.Add(packet);
            hostWorld.SetCritical();
        }
    }
}
