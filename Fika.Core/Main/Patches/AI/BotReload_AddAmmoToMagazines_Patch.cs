using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.BotClasses;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.AI;

/// <summary>
/// This patch aims to alleviate problems with bots refilling mags too quickly causing a desync on <see cref="Item.Id"/>s by blocking firing for 0.7s. <br/>
/// The game fills one spare magazine after the other, each from the largest stack of rounds it finds. With <see cref="BotInventoryController"/>
/// running operations a frame later, every magazine was promised rounds from the same stack, and
/// the second operation failed on the host and on every client. They run at once here
/// </summary>
public class BotReload_AddAmmoToMagazines_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(BotReload)
            .GetMethod(nameof(BotReload.AddAmmoToMagazines));
    }

    [PatchPrefix]
    public static void Prefix()
    {
        BotInventoryController.RunAtOnce = true;
    }

    [PatchPostfix]
    public static void Postfix(BotReload __instance)
    {
        __instance._owner.ShootData.BlockFor(0.7f);
    }

    [PatchFinalizer]
    public static void Finalizer()
    {
        BotInventoryController.RunAtOnce = false;
    }
}
