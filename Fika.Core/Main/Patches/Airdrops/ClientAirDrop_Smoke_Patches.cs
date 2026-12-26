using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.Airdrop;
using SPTushonka.Reflection.Patching;

namespace Fika.Core.Main.Patches.Airdrops;

/// <summary>
/// The flare on an airdrop crate is three endless particle systems next to each other (Flare_Smoke, Flare_Smoke_fast, Flare_fire)
/// and a light, all of which start when it is switched on. When it is burnt out the game only stops the first one, so a landed crate
/// went on smoking and glowing until the end of the raid, for a player who joins later too. When it burns is decided by the host.
/// </summary>
internal static class AirdropFlare
{
    private static readonly Dictionary<IntPtr, bool> _burning = [];

    /// <summary>
    /// The next raid can have a crate at the same address
    /// </summary>
    internal static void Clear()
    {
        _burning.Clear();
    }

    internal static void Update(ClientAirDrop airdrop)
    {
        var signal = airdrop._signalFire;
        var known = _burning.TryGetValue(airdrop.Pointer, out var burning);
        if (known && burning == signal)
        {
            return;
        }

        var flare = airdrop._airdropFlare;
        if (flare == null || !flare.activeSelf)
        {
            return;
        }

        _burning[airdrop.Pointer] = signal;
        foreach (var particles in flare.GetComponentsInChildren<ParticleSystem>())
        {
            if (!signal)
            {
                particles.Stop();
            }
            else if (!particles.isPlaying)
            {
                particles.Play();
            }
        }
        foreach (var light in flare.GetComponentsInChildren<Light>())
        {
            light.enabled = signal;
        }
    }
}

public class ClientAirDrop_ManualUpdate_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ClientAirDrop).GetMethod(nameof(ClientAirDrop.ManualUpdate));
    }

    [PatchPostfix]
    public static void Postfix(ClientAirDrop __instance)
    {
        AirdropFlare.Update(__instance);
    }
}

public class ClientAirDrop_InitStaticObject_Patch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ClientAirDrop).GetMethod(nameof(ClientAirDrop.InitStaticObject));
    }

    [PatchPostfix]
    public static void Postfix(ClientAirDrop __instance)
    {
        AirdropFlare.Update(__instance);
    }
}
