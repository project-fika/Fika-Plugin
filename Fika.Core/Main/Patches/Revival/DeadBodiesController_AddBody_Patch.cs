using System.Reflection;
using EFT;
using Fika.Core.Main.Players;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Revival;

[IgnoreAutoPatch]
internal sealed class DeadBodiesController_AddBody_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(DeadBodiesController)
            .GetMethod(nameof(DeadBodiesController.AddBody), [typeof(IPlayer)]);
    }

    [PatchPrefix]
    public static bool Prefix(IPlayer player)
    {
        return player is not FikaPlayer fikaPlayer || !fikaPlayer.Downed;
    }
}
