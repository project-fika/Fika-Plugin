using System;
using System.Linq;
using System.Reflection;
using EFT.GameTriggers;
using Fika.Core.Main.Components;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Triggers;

/// <summary>
///     Marks the damage step of a scripted explosion. Every machine runs the explosion for its own player, so the host must
///     not also forward the landmine damage it deals to remote players
/// </summary>
public class HandlerExplosion_Explosion_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var coroutine = typeof(HandlerExplosion).GetNestedTypes()
            .FirstOrDefault(type => type.Name.StartsWith("_Explosion_d__", StringComparison.Ordinal));
        return coroutine == null ? null : AccessTools.Method(coroutine, "MoveNext");
    }

    [PatchPrefix]
    public static void Prefix()
    {
        FikaTriggerSync.BeginExplosion();
    }

    [PatchFinalizer]
    public static void Finalizer()
    {
        FikaTriggerSync.EndExplosion();
    }
}
