using System.Reflection;
using EFT.Hideout;
using Fika.Core.UI.Custom;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.UI.Patches.MainMenuUI;

public class HideoutScreenRear_EnterHideoutMode_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(HideoutScreenRear)
            .GetMethod(nameof(HideoutScreenRear.EnterHideoutMode));
    }

    [PatchPostfix]
    public static void Postfix()
    {
        if (MainMenuUIScript.Exist)
        {
            MainMenuUIScript.Instance.UpdatePresence(FikaUIGlobals.EFikaPlayerPresence.IN_HIDEOUT);
        }
    }
}
