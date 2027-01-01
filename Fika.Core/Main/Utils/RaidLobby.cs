using System;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.UI;
using EFT.UI.Matchmaker;
using Fika.Core.Main.Patches.LocalGame;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Backend;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine.Events;
using CancellationToken = Il2CppSystem.Threading.CancellationToken;

namespace Fika.Core.Main.Utils;

internal static class RaidLobby
{
    private const float ButtonGap = 20f;

    public static bool StartRequested
    {
        get
        {
            if (FikaBackendUtils.IsServer)
            {
                return Singleton<FikaServer>.Instantiated && Singleton<FikaServer>.Instance.StartRequested;
            }

            return Singleton<FikaClient>.Instantiated && Singleton<FikaClient>.Instance.StartRequested;
        }
    }

    public static async Task WaitForStart(TarkovApplication application, CancellationToken cancellationToken)
    {
        FikaGlobals.LogInfo("Map loaded, waiting for the raid to be started");

        var matchmaker = application.Matchmaker;
        var backButton = MenuUI.Instance.MatchmakerTimeHasCome._cancelButton.GetComponent<RectTransform>();
        var backPivot = backButton.pivot;
        var backPosition = backButton.anchoredPosition;
        var startButton = OfferStart();
        if (startButton != null)
        {
            PlaceSideBySide(backButton, startButton.GetComponent<RectTransform>());
        }

        try
        {
            ScreenUpdater.Show(matchmaker, LocaleUtils.UI_WAIT_FOR_HOST_START_RAID.Localized(), stage: EMatchingStage.ServerStartAwaiting);
            while (!StartRequested && !cancellationToken.IsCancellationRequested)
            {
                if (!AskHost())
                {
                    NotificationManager.DisplayWarningNotification(LocaleUtils.LOST_CONNECTION.Localized());
                    matchmaker.MatchingAbort();
                    return;
                }

                await Task.Delay(250);
            }
        }
        finally
        {
            backButton.pivot = backPivot;
            backButton.anchoredPosition = backPosition;
            if (startButton != null)
            {
                GameObject.Destroy(startButton);
            }

            ScreenUpdater.Show(matchmaker, null);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // This also closes the stash. Items moved after the raid profile is taken would be lost or duplicated
        matchmaker.SetMatchingAbortAvailability(false, new Il2CppSystem.Nullable<int>(), new Il2CppSystem.Nullable<bool>());
        await application.Session.FlushOperationQueue().AsManaged();
    }

    /// <returns>The start button, or null when this player can't start the raid or it is already starting</returns>
    public static GameObject OfferStart()
    {
        var canStart = FikaBackendUtils.IsServer || FikaBackendUtils.IsHeadlessRequester
            || FikaPlugin.Instance.Settings.AnyoneCanStartRaid;
        if (!canStart || StartRequested)
        {
            return null;
        }

        if (FikaPlugin.Instance.Settings.DevMode.Value)
        {
            FikaGlobals.LogWarning("DevMode is enabled, skipping wait...");
            FikaGlobals.DisplayMessage("DevMode enabled, starting automatically...", iconType: ENotificationIconType.Note);
            RequestStart();
            return null;
        }

        return FikaBackendUtils.IsHeadless ? null : CreateStartButton();
    }

    private static void RequestStart()
    {
        if (FikaBackendUtils.IsServer)
        {
            Singleton<FikaServer>.Instance.StartRequested = true;
            return;
        }

        InformationPacket packet = new()
        {
            RequestStart = true
        };
        Singleton<FikaClient>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private static bool AskHost()
    {
        if (FikaBackendUtils.IsServer || !Singleton<FikaClient>.Instantiated)
        {
            return true;
        }

        var client = Singleton<FikaClient>.Instance;
        if (client.ServerConnection != null && client.ServerConnection.ConnectionState == ConnectionState.Disconnected)
        {
            return false;
        }

        InformationPacket packet = new();
        client.SendData(ref packet, DeliveryMethod.ReliableOrdered);
        return true;
    }

    private static GameObject CreateStartButton()
    {
        if (!MenuUI.Instantiated)
        {
            throw new InvalidOperationException("Start button could not be created, the menu UI is missing");
        }

        var backButton = MenuUI.Instance.MatchmakerTimeHasCome._cancelButton;
        var startButton = GameObject.Instantiate(backButton.gameObject, backButton.gameObject.transform.parent);
        startButton.name = "FikaStartButton";
        startButton.SetActive(true);

        var button = startButton.GetComponent<DefaultUIButton>();
        button.SetHeaderText(LocaleUtils.UI_START_RAID.Localized(), 32);
        button.SetEnabledTooltip(LocaleUtils.UI_START_RAID_DESCRIPTION.Localized());
        UnityEvent onClick = new();
        onClick.AddListener(new Action(RequestStart));
        button.OnClick = onClick;

        Singleton<GUISounds>.Instance.PlayUISound(EUISoundType.QuestStarted);
        return startButton;
    }

    private static void PlaceSideBySide(RectTransform left, RectTransform right)
    {
        var position = left.anchoredPosition;
        left.pivot = new(1f, left.pivot.y);
        left.anchoredPosition = new(position.x - (ButtonGap / 2f), position.y);
        right.pivot = new(0f, right.pivot.y);
        right.anchoredPosition = new(position.x + (ButtonGap / 2f), position.y);
    }
}
