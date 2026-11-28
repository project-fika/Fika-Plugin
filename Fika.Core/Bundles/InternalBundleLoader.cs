// © 2026 Lacyway All Rights Reserved

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading.Tasks;
using Diz.Utils;
using Fika.Core.Main.Utils;

namespace Fika.Core.Bundles;

/// <summary>
/// Created by Nexus / pandahhcorp <br/>
/// Refactored by Lacyway to load bundles directly from memory
/// </summary>
internal class InternalBundleLoader
{
    public static InternalBundleLoader Instance { get; private set; }

    private AssetBundle _masterBundle;

    public InternalBundleLoader()
    {
        _ = LoadBundles();
        Instance = this;
    }

    public async Task LoadBundles()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var bundleName = name.Replace("Fika.Core.Bundles.Files.", "")
                .Replace(".bundle", "");

            if (bundleName == "masterbundle")
            {
                var assetBundle = AssetBundle.LoadFromFileAsync_Internal(assembly.Location, 0, ResourceOffset(assembly.Location, name));
                while (!assetBundle.isDone)
                {
                    await Task.Yield();
                }

                _masterBundle = assetBundle.assetBundle;
            }
            else
            {
                FikaGlobals.LogFatal("Unknown bundle loaded! Terminating...");
                MainThread.Post(Application.Quit);
            }
        }
    }

    private static ulong ResourceOffset(string path, string name)
    {
        using PEReader pe = new(File.OpenRead(path));
        var metadata = pe.GetMetadataReader();
        if (pe.PEHeaders.TryGetDirectoryOffset(pe.PEHeaders.CorHeader.ResourcesDirectory, out var resources))
        {
            foreach (var handle in metadata.ManifestResources)
            {
                var resource = metadata.GetManifestResource(handle);
                if (metadata.StringComparer.Equals(resource.Name, name))
                {
                    return (ulong)(resources + resource.Offset + 4);
                }
            }
        }

        throw new FileNotFoundException($"{name} is not stored in {path}");
    }

    /// <summary>
    /// Loads a Fika asset from the Master Bundle
    /// </summary>
    /// <param name="asset">The <see cref="EFikaAsset"/> type to load</param>
    /// <returns></returns>
    /// <exception cref="NullReferenceException">Master Bundle could not be found</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="EFikaAsset"/> was out of range</exception>
    internal GameObject GetFikaAsset(EFikaAsset asset)
    {
        if (_masterBundle == null)
        {
            throw new NullReferenceException("GetFikaAsset::MasterBundle did not exist!");
        }

        return (asset switch
        {
            EFikaAsset.Ping => _masterBundle.LoadAsset<GameObject>("BasePingPrefab.prefab"),
            EFikaAsset.SendItemMenu => _masterBundle.LoadAsset<GameObject>("SendItemMenu.prefab"),
            EFikaAsset.MainMenuUI => _masterBundle.LoadAsset<GameObject>("MainMenuUI.prefab"),
            EFikaAsset.MatchmakerUI => _masterBundle.LoadAsset<GameObject>("NewMatchMakerUI.prefab"),
            EFikaAsset.PlayerUI => _masterBundle.LoadAsset<GameObject>("PlayerFriendlyUI.prefab"),
            EFikaAsset.FreecamUI => _masterBundle.LoadAsset<GameObject>("FreecamUI.prefab"),
            EFikaAsset.ListPlayer => _masterBundle.LoadAsset<GameObject>("ListPlayer.prefab"),
            EFikaAsset.AdminUI => _masterBundle.LoadAsset<GameObject>("AdminSettingsUI.prefab"),
            EFikaAsset.FikaChatUI => _masterBundle.LoadAsset<GameObject>("FikaChatUI.prefab"),
            EFikaAsset.RaidAdminUI => _masterBundle.LoadAsset<GameObject>("RaidAdminUI.prefab"),
            EFikaAsset.LoadingScreenUI => _masterBundle.LoadAsset<GameObject>("LoadingScreenUI.prefab"),
            EFikaAsset.DebugUI => _masterBundle.LoadAsset<GameObject>("DebugUI.prefab"),
            _ => throw new ArgumentOutOfRangeException(nameof(asset), "Invalid type was given")
        }).KeepLoaded();
    }

    /// <summary>
    /// Loads all <see cref="EFikaSprite"/> into memory and caches them
    /// </summary>
    /// <returns>All sprites in a <see cref="Dictionary{TKey, TValue}"/></returns>
    internal Dictionary<EFikaSprite, Sprite> GetFikaSprites()
    {
        Dictionary<EFikaSprite, Sprite> sprites = [];

        sprites.Add(EFikaSprite.PingPoint, _masterBundle.LoadAsset<Sprite>("PingPoint.png").KeepLoaded());
        sprites.Add(EFikaSprite.PingPlayer, _masterBundle.LoadAsset<Sprite>("PingPlayer.png").KeepLoaded());
        sprites.Add(EFikaSprite.PingLootableContainer, _masterBundle.LoadAsset<Sprite>("PingLootableContainer.png").KeepLoaded());
        sprites.Add(EFikaSprite.PingDoor, _masterBundle.LoadAsset<Sprite>("PingDoor.png").KeepLoaded());
        sprites.Add(EFikaSprite.PingDeadBody, _masterBundle.LoadAsset<Sprite>("PingDeadBody.png").KeepLoaded());
        sprites.Add(EFikaSprite.PingLootItem, _masterBundle.LoadAsset<Sprite>("PingLootItem.png").KeepLoaded());

        return sprites;
    }

    public enum EFikaSprite
    {
        PingPoint,
        PingPlayer,
        PingLootableContainer,
        PingDoor,
        PingDeadBody,
        PingLootItem
    }

    public enum EFikaAsset
    {
        Ping,
        SendItemMenu,
        MainMenuUI,
        MatchmakerUI,
        PlayerUI,
        FreecamUI,
        ListPlayer,
        AdminUI,
        FikaChatUI,
        RaidAdminUI,
        LoadingScreenUI,
        DebugUI
    }
}