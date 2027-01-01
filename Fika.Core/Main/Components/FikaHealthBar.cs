// © 2026 Lacyway All Rights Reserved

using EFT.Ballistics;
using EFT.CameraControl;
using System;
using System.Collections.Generic;
using Comfort.Common;
using DG.Tweening;
using EFT;
using EFT.HealthSystem;
using EFT.UI;
using Fika.Core.Bundles;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.UI.Custom;
using TMPro;
using UnityEngine.UI;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime;

namespace Fika.Core.Main.Components;

/// <summary>
/// Displays a health bar over another player <br/>
/// Created by: ssh_
/// </summary>
public sealed class FikaHealthBar : MonoBehaviour
{
    public FikaHealthBar(IntPtr pointer) : base(pointer)
    {
    }

    /// <summary>
    /// Check for GClass increments, can be checked in <see cref="StaticIcons.EffectSprites"/> method <see cref="ISerializationCallbackReceiver.OnAfterDeserialize"/> <br/><br/>
    /// <see cref="ActiveHealthController.Wound"/>, <see cref="ActiveHealthController.Encumbered"/>, <see cref="ActiveHealthController.OverEncumbered"/>, <br/>
    /// <see cref="ActiveHealthController.MildMusclePain"/>, <see cref="ActiveHealthController.SevereMusclePain"/>
    /// </summary>
    private static readonly Il2CppSystem.Type[] _ignoredTypes = [Il2CppType.Of<IWound>(), Il2CppType.Of<IEncumbered>(), Il2CppType.Of<IOverEncumbered>(), Il2CppType.Of<IMildMusclePain>(), Il2CppType.Of<ISevereMusclePain>()];

    private const float _tweenLength = 0.25f;
    private const float _headVerticalOffset = 0.65f;
    private const float _occlusionCheckInterval = 0.12f;
    private const float _maxScale = 0.48f;
    private const float _minScale = 0.075f;
    private const float _halfScaleDistance = 22f;
    private const float _scaleSmoothSpeed = 14f;
    private const float _alphaSmoothSpeed = 16f;
    private const float _neckHorizontalSmoothSpeed = 8f;
    private const float _neckVerticalSmoothSpeed = 12f;

    private ObservedPlayer _currentPlayer;
    private Camera _camera;
    private FikaPlayer _mainPlayer;
    private PlayerPlateUI _playerPlate;
    private Il2CppSystem.Collections.Generic.Dictionary<Il2CppSystem.Type, Sprite> _effectIcons;
    private List<HealthBarEffect> _effects;
    private float _counter;
    private bool _occluded;
    private RectTransform _canvasRect;
    private float _currentAlpha;
    private float _currentScale;
    private bool _hasVisualState;
    private Vector3 _smoothedNeckOffset;
    private bool _hasNeckOffset;
    private Action _preCanvasCallback;
    private RectTransform _plateRectTransform;
    private CanvasGroup _alphaGroup;
    private Transform _neckBone;
    private Dictionary<EBodyPart, GameObject> _bodyParts;
    private int _destroyedLimbs;
    private bool _showLimbs;

    private bool _downed;
    private bool _updateDowned;
    private float _downedTimer;

    private static readonly int _occlusionLayers = LayerMask.GetMask(["HighPolyCollider", "Terrain"]);

    public static FikaHealthBar Create(ObservedPlayer player)
    {
        if (player == null)
        {
            FikaGlobals.LogError("FikaHealthBar::Create: Player was null!");
            return null;
        }

        var healthBar = player.gameObject.AddComponent<FikaHealthBar>();
        healthBar._currentPlayer = player;
        healthBar._mainPlayer = (FikaPlayer)Singleton<GameWorld>.Instance.MainPlayer;
        healthBar._effectIcons = EFTHardSettings.Instance.StaticIcons.EffectIcons.EffectIcons;
        healthBar._effects = [];
        healthBar._neckBone = player.PlayerBones.Neck;

        if (!healthBar.CreateHealthBar())
        {
            Destroy(healthBar);
            return null;
        }

        return healthBar;
    }

    private void OnEnable()
    {
        _preCanvasCallback ??= OnPreCanvasRender;
        WorldToScreen.RegisterPreCanvasUpdate(_preCanvasCallback);
    }

    private void OnDisable()
    {
        WorldToScreen.UnregisterPreCanvasUpdate(_preCanvasCallback);
        _hasVisualState = false;
        _hasNeckOffset = false;
    }

    private void OnPreCanvasRender()
    {
        if (_currentPlayer == null || _playerPlate == null)
        {
            return;
        }

        var deltaTime = Time.deltaTime;
        if (_updateDowned && _downed)
        {
            UpdateDowned(deltaTime);
        }

        UpdateScreenSpacePosition(deltaTime);
    }

    private void UpdateDowned(float deltaTime)
    {
        _downedTimer -= deltaTime;
        _playerPlate.downedStateTimerScreen.SetText("{0:1}", _downedTimer);

        if (_downedTimer <= 0f)
        {
            _updateDowned = false;
            _playerPlate.downedStateBackgroundScreen.gameObject.SetActive(false);
            _playerPlate.downedStateScreen.gameObject.SetActive(false);
            _playerPlate.downedStateTimerScreen.gameObject.SetActive(false);
        }
    }

    public void ToggleRevive(bool reviving, string nickname)
    {
        if (reviving)
        {
            _playerPlate.downedStateTimerScreen.gameObject.SetActive(false);
            _playerPlate.downedStateScreen.SetText(string.Format(LocaleUtils.UI_REVIVING_BEING_REVIVED_BY.Localized(), nickname));
            _updateDowned = false;
            return;
        }

        _playerPlate.downedStateTimerScreen.gameObject.SetActive(true);
        _playerPlate.downedStateScreen.SetText(LocaleUtils.UI_REVIVING_DOWNED.Localized());
        _updateDowned = true;
    }

    private void CheckForOcclusion(Vector3 camPos, Vector3 targetPos)
    {
        var toTarget = targetPos - camPos;
        var dist = toTarget.magnitude;
        if (dist <= 0.35f)
        {
            _occluded = false;
            return;
        }

        _occluded = Physics.Raycast(camPos, toTarget / dist, dist - 0.25f, _occlusionLayers, QueryTriggerInteraction.Ignore);
    }

    private Vector3 GetStabilizedTargetPosition(float deltaTime)
    {
        var rootPos = _currentPlayer.Position;
        var rawNeckOffset = _neckBone.position - rootPos;

        if (!_hasNeckOffset || deltaTime <= 0f)
        {
            _smoothedNeckOffset = rawNeckOffset;
            _hasNeckOffset = true;
        }
        else
        {
            var xzT = 1f - Mathf.Exp(-_neckHorizontalSmoothSpeed * deltaTime);
            var yT = 1f - Mathf.Exp(-_neckVerticalSmoothSpeed * deltaTime);
            _smoothedNeckOffset.x = Mathf.Lerp(_smoothedNeckOffset.x, rawNeckOffset.x, xzT);
            _smoothedNeckOffset.y = Mathf.Lerp(_smoothedNeckOffset.y, rawNeckOffset.y, yT);
            _smoothedNeckOffset.z = Mathf.Lerp(_smoothedNeckOffset.z, rawNeckOffset.z, xzT);
        }

        return new Vector3(
            rootPos.x + _smoothedNeckOffset.x,
            rootPos.y + _smoothedNeckOffset.y + _headVerticalOffset,
            rootPos.z + _smoothedNeckOffset.z);
    }

    private void HidePlateImmediate()
    {
        if (_playerPlate.ScalarObjectScreen.activeSelf)
        {
            _playerPlate.ScalarObjectScreen.SetActive(false);
        }

        _hasVisualState = false;
    }

    private void UpdateScreenSpacePosition(float deltaTime)
    {
        if (FikaCutsceneManager.Instance?.IsActive == true)
        {
            HidePlateImmediate();
            return;
        }

        if (_camera == null)
        {
            _camera = CameraManager.Instance?.Camera;
            if (_camera == null)
            {
                return;
            }
        }

        var settings = FikaPlugin.Instance.Settings;
        var proceduralAnimation = _mainPlayer.ProceduralWeaponAnimation;

        var opacityMultiplier = 1f;
        if (_mainPlayer.HealthController.IsAlive && proceduralAnimation != null && proceduralAnimation.IsAiming)
        {
            if (proceduralAnimation.CurrentScope != null && proceduralAnimation.CurrentScope.IsOptic && settings.HideNamePlateInOptic.Value)
            {
                HidePlateImmediate();
                return;
            }

            opacityMultiplier = settings.OpacityInADS.Value;
        }

        var cameraPos = _camera.transform.position;
        var offset = _currentPlayer.Position - cameraPos;
        var sqrDist = offset.sqrMagnitude;
        var maxDist = settings.MaxDistanceToShow.Value;

        if (sqrDist > maxDist * maxDist)
        {
            HidePlateImmediate();
            return;
        }

        var targetPosition = GetStabilizedTargetPosition(deltaTime);

        if (settings.UseOcclusion.Value)
        {
            _counter += deltaTime;
            if (_counter >= _occlusionCheckInterval)
            {
                _counter = 0f;
                CheckForOcclusion(cameraPos, targetPosition);
            }
        }
        else
        {
            _occluded = false;
        }

        if (!WorldToScreen.ProjectToCanvas(targetPosition, _mainPlayer,
            _canvasRect, out var canvasPos, out var effectiveMagnification, settings.NamePlateUseOpticZoom.Value, false))
        {
            _alphaGroup.alpha = 0f;
            _hasVisualState = false;
            return;
        }

        if (!_playerPlate.ScalarObjectScreen.activeSelf)
        {
            _playerPlate.ScalarObjectScreen.SetActive(true);
        }

        _plateRectTransform.anchoredPosition = canvasPos;

        var distance = Mathf.Sqrt(sqrDist);
        var t = Mathf.InverseLerp(2f, maxDist, distance);

        var distFromCenterMult = 1f;
        if (settings.DecreaseOpacityNotLookingAt.Value)
        {
            var rect = _canvasRect.rect;
            var minDim = rect.width > 0f ? Mathf.Min(rect.width, rect.height) : Mathf.Min(_canvasRect.sizeDelta.x, _canvasRect.sizeDelta.y);
            var halfMinDim = minDim * 0.5f;
            var maxSqrDist = halfMinDim * halfMinDim;
            if (maxSqrDist > 0f)
            {
                distFromCenterMult = Mathf.Clamp01(1f - (canvasPos.sqrMagnitude / maxSqrDist));
            }
        }

        var distanceAlpha = Mathf.Lerp(1f, 0.3f, t);
        var targetAlpha = _occluded
            ? 0f
            : Mathf.Max(settings.MinimumOpacity.Value, distanceAlpha * opacityMultiplier * distFromCenterMult);

        // Smooth perspective scale with mild sqrt(magnification) compensation inside scopes
        var effectiveDistance = effectiveMagnification > 1f
            ? distance / Mathf.Sqrt(effectiveMagnification)
            : distance;
        var distPastNear = Mathf.Max(0f, effectiveDistance - 2f);
        var perspectiveFactor = _halfScaleDistance / (_halfScaleDistance + distPastNear);
        var targetScale = Mathf.Lerp(_minScale, _maxScale, perspectiveFactor) * settings.NamePlateScale.Value;

        if (!_hasVisualState || deltaTime <= 0f)
        {
            _currentAlpha = targetAlpha;
            _currentScale = targetScale;
            _hasVisualState = true;
        }
        else
        {
            _currentAlpha = Mathf.Lerp(_currentAlpha, targetAlpha, 1f - Mathf.Exp(-_alphaSmoothSpeed * deltaTime));
            _currentScale = Mathf.Lerp(_currentScale, targetScale, 1f - Mathf.Exp(-_scaleSmoothSpeed * deltaTime));
        }

        _alphaGroup.alpha = _currentAlpha;
        _plateRectTransform.localScale = new Vector3(_currentScale, _currentScale, 1f);

        for (var i = 0; i < _effects.Count; i++)
        {
            var effect = _effects[i];
            var showAmount = effect.Amount > 1;
            if (effect.TMPText.gameObject.activeSelf != showAmount)
            {
                effect.TMPText.gameObject.SetActive(showAmount);
            }
        }
    }

    private bool CreateHealthBar()
    {
        var uiPrefab = InternalBundleLoader.Instance.GetFikaAsset(InternalBundleLoader.EFikaAsset.PlayerUI);
        var uiGameObj = Instantiate(uiPrefab);
        _playerPlate = PrefabWiring.Attach<PlayerPlateUI>(uiGameObj);
        if (_playerPlate == null)
        {
            Destroy(uiGameObj);
            return false;
        }

        _alphaGroup = _playerPlate.AlphaGroup;
        _plateRectTransform = _playerPlate.ScalarObjectScreen.GetComponent<RectTransform>();
        _playerPlate.SetNameText(_currentPlayer.Profile.Info.MainProfileNickname);
        _camera = CameraManager.Instance.Camera;
        if (FikaPlugin.DevelopersList.ContainsKey(_currentPlayer.Profile.Nickname.ToLower()))
        {
            _playerPlate.playerNameScreen.color = new Color(0, 6f, 1, 1);
            var specialIcons = Resources.Load<ChatSpecialIconSettings>("ChatSpecialIconSettings");
            _playerPlate.bearPlateScreen.GetComponent<Image>().sprite = specialIcons.IconsSettings[1].IconSprite;
            _playerPlate.bearPlateScreen.transform.localPosition = new Vector3(0f, 24.9f, 0);
            _playerPlate.usecPlateScreen.GetComponent<Image>().sprite = specialIcons.IconsSettings[1].IconSprite;
            _playerPlate.usecPlateScreen.transform.localPosition = new Vector3(0f, 24.9f, 0);
        }
        else if (FikaPlugin.RespectedPlayersList.ContainsKey(_currentPlayer.Profile.Nickname.ToLower()))
        {
            _playerPlate.playerNameScreen.color = new Color(1, 0.6f, 0, 1);
            var specialIcons = Resources.Load<ChatSpecialIconSettings>("ChatSpecialIconSettings");
            _playerPlate.bearPlateScreen.GetComponent<Image>().sprite = specialIcons.IconsSettings[2].IconSprite;
            _playerPlate.bearPlateScreen.transform.localPosition = new Vector3(0f, 24.9f, 0);
            _playerPlate.usecPlateScreen.GetComponent<Image>().sprite = specialIcons.IconsSettings[2].IconSprite;
            _playerPlate.usecPlateScreen.transform.localPosition = new Vector3(0f, 24.9f, 0);
        }
        else
        {
            _playerPlate.playerNameScreen.color = FikaPlugin.Instance.Settings.NamePlateTextColor.Value;
        }
        // Start the plates both disabled, the visibility will be set in the update loop
        _playerPlate.usecPlateScreen.gameObject.SetActive(false);
        _playerPlate.bearPlateScreen.gameObject.SetActive(false);

        SetPlayerPlateFactionVisibility(FikaPlugin.Instance.Settings.UsePlateFactionSide.Value);
        SetPlayerPlateHealthVisibility(FikaPlugin.Instance.Settings.HideHealthBar.Value);

        FikaPlugin.Instance.Settings.UsePlateFactionSide.SettingChanged += UsePlateFactionSide_SettingChanged;
        FikaPlugin.Instance.Settings.HideHealthBar.SettingChanged += HideHealthBar_SettingChanged;
        FikaPlugin.Instance.Settings.UseNamePlates.SettingChanged += UseNamePlates_SettingChanged;
        FikaPlugin.Instance.Settings.UseHealthNumber.SettingChanged += UseHealthNumber_SettingChanged;
        FikaPlugin.Instance.Settings.ShowEffects.SettingChanged += ShowEffects_SettingChanged;
        FikaPlugin.Instance.Settings.ShowBrokenLimbs.SettingChanged += ShowBrokenLimbs_SettingChanged;

        ToggleHealthControllerEvents(!FikaPlugin.Instance.Settings.HideHealthBar.Value);

        _playerPlate.SetHealthNumberText(100);

        _canvasRect = _playerPlate.ScalarObjectScreen.transform.parent.RectTransform();

        _showLimbs = FikaPlugin.Instance.Settings.ShowBrokenLimbs.Value;
        _bodyParts = new Dictionary<EBodyPart, GameObject>()
        {
            [EBodyPart.Common] = _playerPlate.Skeleton,
            [EBodyPart.Head] = _playerPlate.Head,
            [EBodyPart.LeftArm] = _playerPlate.LeftArm,
            [EBodyPart.RightArm] = _playerPlate.RightArm,
            [EBodyPart.LeftLeg] = _playerPlate.LeftLeg,
            [EBodyPart.RightLeg] = _playerPlate.RightLeg,
            [EBodyPart.Chest] = _playerPlate.Chest,
            [EBodyPart.Stomach] = _playerPlate.Stomach
        };
        _bodyParts[EBodyPart.Common].SetActive(false);

        if (!FikaPlugin.Instance.Settings.HideHealthBar.Value)
        {
            UpdateHealth();
        }
        ToggleNamePlate();

        return true;
    }

    private void ToggleHealthControllerEvents(bool enabled)
    {
        var healthController = _currentPlayer?.HealthController;
        if (healthController == null)
        {
            return;
        }

        if (enabled)
        {
            healthController.HealthChangedEvent += HealthController_HealthChangedEvent;
            healthController.BodyPartDestroyedEvent += HealthController_BodyPartDestroyedEvent;
            healthController.BodyPartRestoredEvent += HealthController_BodyPartRestoredEvent;
            healthController.DiedEvent += HealthController_DiedEvent;

            if (FikaPlugin.Instance.Settings.ShowEffects.Value)
            {
                _currentPlayer.HealthController.EffectAddedEvent += HealthController_EffectAddedEvent;
                _currentPlayer.HealthController.EffectRemovedEvent += HealthController_EffectRemovedEvent;
                AddAllActiveEffects();
            }
        }
        else
        {
            healthController.HealthChangedEvent -= HealthController_HealthChangedEvent;
            healthController.BodyPartDestroyedEvent -= HealthController_BodyPartDestroyedEvent;
            healthController.BodyPartRestoredEvent -= HealthController_BodyPartRestoredEvent;
            healthController.DiedEvent -= HealthController_DiedEvent;

            if (FikaPlugin.Instance.Settings.ShowEffects.Value)
            {
                _currentPlayer.HealthController.EffectAddedEvent -= HealthController_EffectAddedEvent;
                _currentPlayer.HealthController.EffectRemovedEvent -= HealthController_EffectRemovedEvent;
                RemoveAllActiveEffects();
            }
        }
    }

    private void ToggleNamePlate()
    {
        var useNamePlates = FikaPlugin.Instance.Settings.UseNamePlates.Value;
        _playerPlate.gameObject.SetActive(useNamePlates);
        enabled = useNamePlates;
    }

    #region events
    private void ShowBrokenLimbs_SettingChanged(object sender, EventArgs e)
    {
        _showLimbs = FikaPlugin.Instance.Settings.ShowBrokenLimbs.Value;
        RefreshLimbs(_showLimbs);
    }

    private void UseHealthNumber_SettingChanged(object sender, EventArgs e)
    {
        UpdateHealth();
    }

    private void HealthController_EffectRemovedEvent(IHealthEffect effect)
    {
        for (var i = 0; i < _effects.Count; i++)
        {
            var currentEffect = _effects[i];
            if (currentEffect.EffectType.Equals(effect.Type))
            {
                currentEffect.DecreaseAmount();
                if (currentEffect.Amount == 0)
                {
                    currentEffect.Remove();
                    _effects.Remove(currentEffect);
                }
                break;
            }
        }
    }

    private void HealthController_EffectAddedEvent(IHealthEffect effect)
    {
        AddEffect(effect);
    }

    private void ShowEffects_SettingChanged(object sender, EventArgs e)
    {
        if (FikaPlugin.Instance.Settings.ShowEffects.Value)
        {
            _currentPlayer.HealthController.EffectAddedEvent += HealthController_EffectAddedEvent;
            _currentPlayer.HealthController.EffectRemovedEvent += HealthController_EffectRemovedEvent;
            AddAllActiveEffects();
        }
        else
        {
            _currentPlayer.HealthController.EffectAddedEvent -= HealthController_EffectAddedEvent;
            _currentPlayer.HealthController.EffectRemovedEvent -= HealthController_EffectRemovedEvent;
            RemoveAllActiveEffects();
        }
    }

    private void HealthController_DiedEvent(EDamageType obj)
    {
        Destroy(this);
    }

    private void HealthController_BodyPartRestoredEvent(EBodyPart bodyPart, ValueStruct arg2)
    {
        if (_showLimbs)
        {
            HandleLimb(bodyPart, false);
        }
        UpdateHealth();
    }

    private void HealthController_BodyPartDestroyedEvent(EBodyPart bodyPart, EDamageType arg2)
    {
        if (_showLimbs)
        {
            HandleLimb(bodyPart, true);
        }
        UpdateHealth();
    }

    private void HealthController_HealthChangedEvent(EBodyPart bodyPart, float arg2, DamageInfo arg3)
    {
        UpdateHealth();
    }

    private void UsePlateFactionSide_SettingChanged(object sender, EventArgs e)
    {
        SetPlayerPlateFactionVisibility(FikaPlugin.Instance.Settings.UsePlateFactionSide.Value);
    }

    private void HideHealthBar_SettingChanged(object sender, EventArgs e)
    {
        var value = FikaPlugin.Instance.Settings.HideHealthBar.Value;
        SetPlayerPlateHealthVisibility(value);
        ToggleHealthControllerEvents(!value);
    }

    private void UseNamePlates_SettingChanged(object sender, EventArgs e)
    {
        ToggleNamePlate();
    }
    #endregion

    private void AddEffect(IHealthEffect effect)
    {
        for (var i = 0; i < _ignoredTypes.Length; i++)
        {
            if (_ignoredTypes[i].Equals(effect.Type))
            {
                return;
            }
        }

        var found = false;
        foreach (var currentEffect in _effects)
        {
            if (currentEffect.EffectType.Equals(effect.Type))
            {
                currentEffect.IncreaseAmount();
                found = true;
            }
        }

        if (found)
        {
            return;
        }

        if (_effectIcons.TryGetValue(effect.Type, out var effectSprite))
        {
            var newEffect = Instantiate(_playerPlate.EffectImageTemplate, _playerPlate.EffectsBackground.transform);
            HealthBarEffect healthBarEffect = new();
            healthBarEffect.Init(newEffect, effect, effectSprite);
            _effects.Add(healthBarEffect);
        }
    }

    private void RefreshLimbs(bool active)
    {
        if (!active)
        {
            foreach (var bodyPart in _bodyParts.Values)
            {
                bodyPart.SetActive(false);
            }
        }
        else
        {
            var shouldActivate = false;
            foreach (var item in _bodyParts.Keys)
            {
                if (item is EBodyPart.Common)
                {
                    continue;
                }

                var destroyed = _currentPlayer.HealthController.IsBodyPartDestroyed(item);
                if (destroyed)
                {
                    shouldActivate = true;
                }

                _bodyParts[item].SetActive(destroyed);
            }

            _bodyParts[EBodyPart.Common].SetActive(shouldActivate);
        }
    }

    private void HandleLimb(EBodyPart bodyPart, bool destroyed)
    {
        _destroyedLimbs += destroyed ? 1 : -1;

        _bodyParts[EBodyPart.Common].SetActive(_destroyedLimbs > 0);
        _bodyParts[bodyPart].SetActive(destroyed);
    }

    internal void AddAllActiveEffects()
    {
        foreach (var effect in _currentPlayer.HealthController.GetAllActiveEffects())
        {
            AddEffect(effect);
        }
    }

    internal void RemoveAllActiveEffects()
    {
        for (var i = _effects.Count - 1; i >= 0; i--)
        {
            _effects[i].Remove();
        }
        _effects.Clear();
    }

    /// <summary>
    /// Updates the health on the HealthBar, this is invoked from events on the healthcontroller
    /// </summary>
    private void UpdateHealth()
    {
        var health = _currentPlayer.HealthController.GetBodyPartHealth(EBodyPart.Common, true);
        var currentHealth = health.Current;
        var maxHealth = health.Maximum;
        if (FikaPlugin.Instance.Settings.UseHealthNumber.Value)
        {
            if (!_playerPlate.healthNumberBackgroundScreen.gameObject.activeSelf)
            {
                SetPlayerPlateHealthVisibility(false);
            }
            var healthNumberPercentage = (int)Math.Round(currentHealth / maxHealth * 100);
            _playerPlate.SetHealthNumberText(healthNumberPercentage);
        }
        else
        {
            if (!_playerPlate.healthBarBackgroundScreen.gameObject.activeSelf)
            {
                SetPlayerPlateHealthVisibility(false);
            }

            var normalizedHealth = Mathf.Clamp01(currentHealth / maxHealth);
            _playerPlate.healthBarScreen.DOFillAmount(normalizedHealth, _tweenLength);
            UpdateHealthBarColor(normalizedHealth);
        }
    }

    private void UpdateHealthBarColor(float normalizedHealth)
    {
        var color = Color.Lerp(FikaPlugin.Instance.Settings.LowHealthColor.Value,
            FikaPlugin.Instance.Settings.FullHealthColor.Value, normalizedHealth);
        color.a = _playerPlate.healthBarScreen.color.a; // keep the alpha value unchanged
        _playerPlate.healthBarScreen.color = color;
    }

    private void UpdateColorImage(Image screenObject, float alpha)
    {
        if (screenObject.gameObject.activeInHierarchy)
        {
            var color = screenObject.color;
            color.a = alpha;
            screenObject.color = color;
        }
    }

    private void UpdateColorTextMeshProUGUI(TextMeshProUGUI screenObject, float alpha)
    {
        if (screenObject.gameObject.activeInHierarchy)
        {
            var color = screenObject.color;
            color.a = alpha;
            screenObject.color = color;
        }
    }

    public void ToggleDowned(bool downed)
    {
        if (!FikaPlugin.Instance.Settings.HideHealthBar.Value)
        {
            SetPlayerPlateHealthVisibility(downed);
        }
        _playerPlate.downedStateBackgroundScreen.gameObject.SetActive(downed);
        _playerPlate.downedStateScreen.gameObject.SetActive(downed);
        _playerPlate.downedStateTimerScreen.gameObject.SetActive(downed);

        if (downed)
        {
            _playerPlate.downedStateScreen.SetText(LocaleUtils.UI_REVIVING_DOWNED.Localized()); // force downed message in case player was being revived before
        }

        _downed = downed;
        var bleedoutTime = FikaPlugin.Instance.Settings.ReviveConfig.BleedoutTime;
        _updateDowned = !Mathf.Approximately(bleedoutTime, 0f);
        if (_updateDowned)
        {
            _downedTimer = bleedoutTime;
        }
    }

    private void SetPlayerPlateHealthVisibility(bool hidden)
    {
        _playerPlate.healthNumberScreen.gameObject.SetActive(!hidden && FikaPlugin.Instance.Settings.UseHealthNumber.Value);
        _playerPlate.healthNumberBackgroundScreen.gameObject.SetActive(!hidden && FikaPlugin.Instance.Settings.UseHealthNumber.Value);
        _playerPlate.healthBarScreen.gameObject.SetActive(!hidden && !FikaPlugin.Instance.Settings.UseHealthNumber.Value);
        _playerPlate.healthBarBackgroundScreen.gameObject.SetActive(!hidden && !FikaPlugin.Instance.Settings.UseHealthNumber.Value);
    }


    private void SetPlayerPlateFactionVisibility(bool visible)
    {
        if (_currentPlayer.Profile.Side == EPlayerSide.Usec)
        {
            _playerPlate.usecPlateScreen.gameObject.SetActive(visible);
        }
        else if (_currentPlayer.Profile.Side == EPlayerSide.Bear)
        {
            _playerPlate.bearPlateScreen.gameObject.SetActive(visible);
        }
    }

    private void OnDestroy()
    {
        FikaPlugin.Instance.Settings.UsePlateFactionSide.SettingChanged -= UsePlateFactionSide_SettingChanged;
        FikaPlugin.Instance.Settings.HideHealthBar.SettingChanged -= HideHealthBar_SettingChanged;
        FikaPlugin.Instance.Settings.UseNamePlates.SettingChanged -= UseNamePlates_SettingChanged;
        FikaPlugin.Instance.Settings.UseHealthNumber.SettingChanged -= UseHealthNumber_SettingChanged;
        FikaPlugin.Instance.Settings.ShowEffects.SettingChanged -= ShowEffects_SettingChanged;
        FikaPlugin.Instance.Settings.ShowBrokenLimbs.SettingChanged -= ShowBrokenLimbs_SettingChanged;
        WorldToScreen.UnregisterPreCanvasUpdate(_preCanvasCallback);

        _currentPlayer.HealthController.HealthChangedEvent -= HealthController_HealthChangedEvent;
        _currentPlayer.HealthController.BodyPartDestroyedEvent -= HealthController_BodyPartDestroyedEvent;
        _currentPlayer.HealthController.BodyPartRestoredEvent -= HealthController_BodyPartRestoredEvent;
        _currentPlayer.HealthController.DiedEvent -= HealthController_DiedEvent;
        _currentPlayer.HealthController.EffectAddedEvent -= HealthController_EffectAddedEvent;
        _currentPlayer.HealthController.EffectRemovedEvent -= HealthController_EffectRemovedEvent;

        if (_playerPlate != null)
        {
            _playerPlate.gameObject.SetActive(false);
        }

        _effects.Clear();
        Destroy(this);
    }

    private sealed class HealthBarEffect
    {
        public int Amount { get; private set; }

        public Il2CppSystem.Type EffectType;
        public Image EffectImage;
        public TextMeshProUGUI TMPText;

        private GameObject _effectObject;

        public void Init(GameObject initObject, IHealthEffect effect, Sprite effectSprite)
        {
            _effectObject = initObject;
            _effectObject.SetActive(true);
            EffectImage = _effectObject.transform.GetChild(0).GetComponent<Image>();
            EffectImage.sprite = effectSprite;
            TMPText = _effectObject.transform.GetChild(1).GetComponent<TextMeshProUGUI>();
            Amount = 1;
            TMPText.SetText("{0}", Amount);
            TMPText.enabled = false;
            EffectType = effect.Type;
        }

        public void Remove()
        {
            Destroy(EffectImage);
            Destroy(TMPText);
            Destroy(_effectObject);
        }

        public void IncreaseAmount()
        {
            Amount++;
            TMPText.SetText("{0}", Amount);

            if (Amount > 1)
            {
                TMPText.enabled = true;
            }
        }

        public void DecreaseAmount()
        {
            var newValue = Amount - 1;
            Amount = Math.Max(0, newValue);

            if (Amount == 0)
            {
                Remove();
                return;
            }

            if (Amount == 1)
            {
                TMPText.enabled = false;
            }

            TMPText.SetText("{0}", Amount);
        }
    }
}