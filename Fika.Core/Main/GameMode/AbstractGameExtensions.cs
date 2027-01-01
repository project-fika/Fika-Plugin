using EFT;
using EFT.UI.Matchmaker;

namespace Fika.Core.Main.GameMode;

public static class AbstractGameExtensions
{
    public static void SetMatchmakerStatus(this AbstractGame game, string status, float? progress = null)
    {
        if (game is CoopGame coopGame)
        {
            coopGame.SetMatchmakerStatus(status, progress);
        }
    }

    public static void SetMatchmakerStatus(this AbstractGame game, string status, EMatchingStage stage, float? progress = null)
    {
        if (game is CoopGame coopGame)
        {
            coopGame.SetMatchmakerStatus(status, stage, progress);
        }
    }
}
