using JsonType;
using System.Reflection;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.DebugPatches;

/// <summary>
/// Used to speed up debugging
/// </summary>
[DebugPatch]
public class TransitController_InitTransitPoints_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(EFT.TransitController)
            .GetMethod(nameof(EFT.TransitController.InitTransitPoints));
    }

    [PatchPrefix]
    public static void Prefix(ref Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<LocationSettings.Location.TransitParameters> parameters)
    {
        // Terminal has no transits and passes null
        if (parameters == null)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            parameter.activateAfterSec = 10;
        }
    }
}
