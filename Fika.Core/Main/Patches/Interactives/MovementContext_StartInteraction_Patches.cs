using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Interactives;

/// <summary>
/// The door and container openers of the game's bots lock the object here without <see cref="Player.StartInteraction"/>, so nothing is
/// sent. The host has to know about it, or an interruption leaves the object locked for good
/// </summary>
public static class MovementContext_StartInteraction_Patches
{
    private static void Note(WorldInteractiveObject interactive)
    {
        if (FikaBackendUtils.IsServer && interactive != null && Singleton<FikaServer>.Instantiated)
        {
            Singleton<FikaServer>.Instance.NoteWorkedObject(interactive.Id);
        }
    }

    public class StartInteraction_Patch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(MovementContext).GetMethod(nameof(MovementContext.StartInteraction));
        }

        [PatchPostfix]
        public static void Postfix(WorldInteractiveObject __0)
        {
            Note(__0);
        }
    }

    public class StartDoorBreak_Patch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(MovementContext).GetMethod(nameof(MovementContext.StartDoorBreak));
        }

        [PatchPostfix]
        public static void Postfix(WorldInteractiveObject __0)
        {
            Note(__0);
        }
    }
}
