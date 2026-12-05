using Fika.Core.Main.Utils;
using System;
using EFT.Interactive;
using Fika.Core.Main.Players;

namespace Fika.Core.Main.ObservedClasses;

public sealed class ObservedCorpseCulling : IDisposable
{
    public bool IsVisible;

    private readonly ObservedPlayer _observedPlayer;
    private readonly Corpse _observedCorpse;
    private readonly Il2CppSystem.Collections.Generic.List<Renderer> _renderers = new(256);
    private ObservedCullingObject _cullingObject;
    private bool _ragdollDone;
    private bool _localVisible = true;

    public ObservedCorpseCulling(ObservedPlayer observedPlayer, Corpse observedCorpse)
    {
        _observedPlayer = observedPlayer;
        _observedCorpse = observedCorpse;
        _cullingObject = new(observedPlayer.PlayerBones.Spine3.Original,
            EFTHardSettings.Instance.CULLING_PLAYER_SPHERE_DEAD_BODY_RADIUS,
            EFTHardSettings.Instance.CULLING_PLAYER_DEAD_BODY_DISTANCE);
        _cullingObject.OnVisibilityChanged += ChangeVisibility;
        _cullingObject.Register();
    }

    public void ManualUpdate()
    {
        if (!_ragdollDone)
        {
            _cullingObject.CustomUpdate();
        }
        if (!_ragdollDone && _observedCorpse.Ragdoll._isPhysicsDone)
        {
            _ragdollDone = true;
        }
        if (_localVisible != IsVisible)
        {
            IsVisible = _localVisible;
            ChangeRendererState();
        }
    }

    private void ChangeVisibility(bool value)
    {
        _localVisible = value;
    }

    private void ChangeRendererState()
    {
        for (var i = 0; i < _renderers.Count; i++)
        {
            if (_renderers[i] != null)
            {
                _renderers[i].forceRenderingOff = false;
            }
        }
        _renderers.Clear();
        var isVisible = IsVisible;
        _observedPlayer.PlayerBody.GetRenderersNonAlloc(_renderers);
        for (var k = 0; k < _renderers.Count; k++)
        {
            if (_renderers[k] != null)
            {
                _renderers[k].forceRenderingOff = !isVisible;
            }
        }
    }

    public void Dispose()
    {
        if (_cullingObject == null)
        {
            return;
        }
        _cullingObject.OnVisibilityChanged -= ChangeVisibility;
        _cullingObject.Dispose();
        _cullingObject = null;
        IsVisible = false;
        ChangeRendererState();
    }
}
