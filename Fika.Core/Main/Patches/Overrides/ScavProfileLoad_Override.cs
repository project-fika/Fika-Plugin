using System.Linq;
using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Overrides;

internal class ScavProfileLoad_Override : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(TarkovApplication).GetMethods()
            .Single(m => m.Name == nameof(TarkovApplication.OnGameEnd) && m.GetParameters()[0].ParameterType == typeof(string));
    }

    [PatchPrefix]
    private static void PatchPrefix(EFT.TarkovApplication __instance, ref string profileId, Profile savageProfile)
    {
        if (!__instance._raidSettings.IsPmc)
        {
            profileId = savageProfile.Id;
        }
    }
}