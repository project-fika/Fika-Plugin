using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.UI.Matchmaker;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.UI.Patches;

public class LoadingScreenBackButton_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        // The click handler has its own copy of TryAbortMatching, so patching that method would not stop the button
        return Il2CppMethods.ByNativeName(typeof(MatchmakerTimeHasCome), "<Awake>b__21_0");
    }

    [PatchPrefix]
    public static bool Prefix()
    {
        if (!FikaBackendUtils.IsServer || !Singleton<FikaServer>.Instantiated)
        {
            return true;
        }

        var connected = Singleton<FikaServer>.Instance.NetServer.ConnectedPeersCount;
        if (connected == 0)
        {
            return true;
        }

        NotificationManager.DisplayWarningNotification(string.Format(LocaleUtils.HOST_CANNOT_EXTRACT_MENU.Localized(), connected));
        return false;
    }
}
