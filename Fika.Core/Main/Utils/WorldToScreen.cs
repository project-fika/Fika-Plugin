using System;
using System.Collections.Generic;
using EFT.Animations;
using EFT.CameraControl;
using Fika.Core.Main.Players;
using UnityEngine;

namespace Fika.Core.Main.Utils;

/// <summary>
/// Class to convert world positions to canvas positions, safe for DLSS / SSAA / viewport scaling and PiP optics
/// </summary>
public static class WorldToScreen
{
    private static readonly List<Action> _preCanvasCallbacks = [];
    private static Canvas.WillRenderCanvases _preWillRenderDelegate;
    private static bool _isHooked;
    private static int _lastDispatchedFrame = -1;

    private static int _cachedFrame = -1;
    private static IntPtr _cachedPlayerPtr;
    private static IntPtr _cachedMainCamPtr;
    private static Matrix4x4 _mainViewProj;
    private static bool _hasActiveOptic;
    private static Matrix4x4 _opticViewProj;
    private static Vector3 _lensCenterWorld;
    private static float _lensDiameterWorld;
    private static Vector3 _opticRight;
    private static Vector3 _opticUp;
    private static Vector3 _lensCenterVP;
    private static float _bezelRadiusVPX;
    private static float _opticMagnification = 1f;

    /// <summary>
    /// Registers a callback that runs once per frame in <see cref="Canvas.preWillRenderCanvases"/>,
    /// guaranteed after all <c>LateUpdate</c> camera and optic updates and right before UI canvas rendering.
    /// </summary>
    public static void RegisterPreCanvasUpdate(Action callback)
    {
        if (callback == null || _preCanvasCallbacks.Contains(callback))
        {
            return;
        }

        _preCanvasCallbacks.Add(callback);
        if (!_isHooked)
        {
            _preWillRenderDelegate ??= new Action(OnPreWillRenderCanvases);
            Canvas.add_preWillRenderCanvases(_preWillRenderDelegate);
            _isHooked = true;
        }
    }

    /// <summary>
    /// Unregisters a previously registered pre-canvas callback.
    /// </summary>
    public static void UnregisterPreCanvasUpdate(Action callback)
    {
        if (callback == null)
        {
            return;
        }

        _preCanvasCallbacks.Remove(callback);
        if (_isHooked && _preCanvasCallbacks.Count == 0)
        {
            Canvas.remove_preWillRenderCanvases(_preWillRenderDelegate);
            _isHooked = false;
        }
    }

    private static void OnPreWillRenderCanvases()
    {
        var frame = Time.frameCount;
        if (_lastDispatchedFrame == frame)
        {
            return;
        }

        _lastDispatchedFrame = frame;

        for (var i = _preCanvasCallbacks.Count - 1; i >= 0; i--)
        {
            if (i >= _preCanvasCallbacks.Count)
            {
                continue;
            }

            try
            {
                _preCanvasCallbacks[i]?.Invoke();
            }
            catch (Exception ex)
            {
                FikaGlobals.LogError($"WorldToScreen::OnPreWillRenderCanvases: {ex}");
            }
        }
    }

    /// <summary>
    /// Projects a world position to a canvas position.
    /// </summary>
    public static bool ProjectToCanvas(Vector3 worldPosition, FikaPlayer mainPlayer, RectTransform canvasRect,
        out Vector2 canvasPosition, bool useOpticCamera = true, bool skipBehindCheck = false)
    {
        return ProjectToCanvas(worldPosition, mainPlayer, canvasRect, out canvasPosition, out _, useOpticCamera, skipBehindCheck);
    }

    /// <summary>
    /// Projects a world position to a canvas position, also outputting the effective optic magnification
    /// (&gt; 1 when projected inside an active magnified PiP scope lens, 1 otherwise).
    /// </summary>
    public static bool ProjectToCanvas(Vector3 worldPosition, FikaPlayer mainPlayer, RectTransform canvasRect,
        out Vector2 canvasPosition, out float effectiveMagnification, bool useOpticCamera = true, bool skipBehindCheck = false)
    {
        canvasPosition = Vector2.zero;
        effectiveMagnification = 1f;

        var camClass = CameraManager.Instance;
        var mainCam = camClass?.Camera;
        if (mainPlayer == null || mainCam == null || canvasRect == null)
        {
            return false;
        }

        var rect = canvasRect.rect;
        var canvasWidth = rect.width;
        var canvasHeight = rect.height;
        if (canvasWidth <= 0f || canvasHeight <= 0f)
        {
            var sizeDelta = canvasRect.sizeDelta;
            canvasWidth = sizeDelta.x;
            canvasHeight = sizeDelta.y;
        }

        RefreshCameraCache(mainPlayer, camClass, mainCam);

        if (useOpticCamera && _hasActiveOptic && _lensCenterVP.z > 0f)
        {
            var opticVP = ProjectWorldToViewport(in _opticViewProj, worldPosition);
            var uOffset = opticVP.x - 0.5f;
            var vOffset = opticVP.y - 0.5f;
            var radialSq = (uOffset * uOffset) + (vOffset * vOffset);

            // Target is inside the circular PiP scope lens: map optic UV onto the physical 3D lens disc
            // and project through MainCamera's non-jittered VP matrix so DLSS/FSR/TAA jitter, off-center scopes,
            // sway, recoil, lean, and canted sights all stay locked cleanly.
            if (opticVP.z > 0f && radialSq <= 0.25f)
            {
                var lensWorldPoint = _lensCenterWorld
                    + (_opticRight * (uOffset * _lensDiameterWorld))
                    + (_opticUp * (vOffset * _lensDiameterWorld));
                var screenVP = ProjectWorldToViewport(in _mainViewProj, lensWorldPoint);
                if (screenVP.z <= 0f && !skipBehindCheck)
                {
                    return false;
                }

                canvasPosition = new Vector2((screenVP.x - 0.5f) * canvasWidth,
                    (screenVP.y - 0.5f) * canvasHeight);
                effectiveMagnification = _opticMagnification;
                return true;
            }

            // Target is outside the magnified scope FOV: EFT renders peripheral vision with MainCamera.
            var peripheralVP = ProjectWorldToViewport(in _mainViewProj, worldPosition);
            if (peripheralVP.z <= 0f && !skipBehindCheck)
            {
                return false;
            }

            canvasPosition = new Vector2((peripheralVP.x - 0.5f) * canvasWidth,
                (peripheralVP.y - 0.5f) * canvasHeight);

            // Hide unmagnified peripheral plates that sit behind the opaque scope housing / magnified lens disc.
            if (!skipBehindCheck && peripheralVP.z > 0f)
            {
                var lensCenterCanvas = new Vector2((_lensCenterVP.x - 0.5f) * canvasWidth,
                    (_lensCenterVP.y - 0.5f) * canvasHeight);
                var bezelRadiusCanvas = _bezelRadiusVPX * canvasWidth;
                if ((canvasPosition - lensCenterCanvas).sqrMagnitude <= bezelRadiusCanvas * bezelRadiusCanvas)
                {
                    return false;
                }
            }

            return true;
        }

        var viewportPoint = ProjectWorldToViewport(in _mainViewProj, worldPosition);
        if (viewportPoint.z <= 0f && !skipBehindCheck)
        {
            return false;
        }

        canvasPosition = new Vector2((viewportPoint.x - 0.5f) * canvasWidth,
            (viewportPoint.y - 0.5f) * canvasHeight);
        return true;
    }

    /// <summary>
    /// Projects a world position into normalized [0..1] viewport coordinates using a cached
    /// <c>nonJitteredProjectionMatrix * worldToCameraMatrix</c>, avoiding both DLSS/FSR/TAA Halton
    /// sub-pixel jitter and per-point native icalls.
    /// </summary>
    private static Vector3 ProjectWorldToViewport(in Matrix4x4 viewProj, Vector3 worldPos)
    {
        var clipW = (viewProj.m30 * worldPos.x) + (viewProj.m31 * worldPos.y) + (viewProj.m32 * worldPos.z) + viewProj.m33;
        if (Mathf.Abs(clipW) < 1e-6f)
        {
            return new Vector3(0.5f, 0.5f, clipW);
        }

        var invW = 1f / clipW;
        var clipX = (viewProj.m00 * worldPos.x) + (viewProj.m01 * worldPos.y) + (viewProj.m02 * worldPos.z) + viewProj.m03;
        var clipY = (viewProj.m10 * worldPos.x) + (viewProj.m11 * worldPos.y) + (viewProj.m12 * worldPos.z) + viewProj.m13;
        return new Vector3((clipX * invW * 0.5f) + 0.5f, (clipY * invW * 0.5f) + 0.5f, clipW);
    }

    private static void RefreshCameraCache(FikaPlayer mainPlayer, ICameraManager camClass, Camera mainCam)
    {
        var frame = Time.frameCount;
        var playerPtr = mainPlayer.Pointer;
        var mainCamPtr = mainCam.Pointer;
        if (_cachedFrame == frame && _cachedPlayerPtr == playerPtr && _cachedMainCamPtr == mainCamPtr)
        {
            return;
        }

        _cachedFrame = frame;
        _cachedPlayerPtr = playerPtr;
        _cachedMainCamPtr = mainCamPtr;
        _mainViewProj = mainCam.nonJitteredProjectionMatrix * mainCam.worldToCameraMatrix;
        _hasActiveOptic = false;
        _opticMagnification = 1f;

        var weaponAnim = mainPlayer.ProceduralWeaponAnimation;
        if (weaponAnim == null || !weaponAnim.IsAiming || weaponAnim.CurrentScope == null || !weaponAnim.CurrentScope.IsOptic)
        {
            return;
        }

        var opticManager = camClass.OpticCameraManager;
        var opticCam = opticManager?.Camera;
        var opticSight = opticManager?.CurrentOpticSight;
        if (opticCam == null || opticSight == null || !opticCam.isActiveAndEnabled)
        {
            return;
        }

        var lensRenderer = opticSight.LensRenderer != null ? opticSight.LensRenderer : opticSight.Renderer;
        if (lensRenderer == null || !lensRenderer.enabled)
        {
            return;
        }

        var lensTransform = lensRenderer.transform;
        var localBounds = lensRenderer.localBounds;
        var ext = localBounds.extents;

        var wx = lensTransform.TransformVector(new Vector3(ext.x, 0f, 0f)).magnitude;
        var wy = lensTransform.TransformVector(new Vector3(0f, ext.y, 0f)).magnitude;
        var wz = lensTransform.TransformVector(new Vector3(0f, 0f, ext.z)).magnitude;

        // Median of the 3 transformed half-extents extracts the circular lens radius R
        // whether the mesh is a flat disc (R, R, ~0) or a deep tube (R, R, D > R).
        var lensRadiusWorld = Mathf.Max(Mathf.Min(wx, wy), Mathf.Min(Mathf.Max(wx, wy), wz));
        if (lensRadiusWorld <= 0.0001f)
        {
            return;
        }

        _opticViewProj = opticCam.nonJitteredProjectionMatrix * opticCam.worldToCameraMatrix;
        _lensCenterWorld = lensTransform.TransformPoint(localBounds.center);
        _lensDiameterWorld = lensRadiusWorld * 2f;

        var opticTransform = opticCam.transform;
        _opticRight = opticTransform.right;
        _opticUp = opticTransform.up;

        _lensCenterVP = ProjectWorldToViewport(in _mainViewProj, _lensCenterWorld);
        var bezelRimVP = ProjectWorldToViewport(in _mainViewProj, _lensCenterWorld + (mainCam.transform.right * (lensRadiusWorld * 1.12f)));
        _bezelRadiusVPX = Mathf.Abs(bezelRimVP.x - _lensCenterVP.x);

        var mainHalfTan = Mathf.Tan(mainCam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        var opticHalfTan = Mathf.Tan(opticCam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        _opticMagnification = opticHalfTan > 0.0001f
            ? Mathf.Clamp(mainHalfTan / opticHalfTan, 1f, 16f)
            : 1f;
        _hasActiveOptic = true;
    }

    /// <summary>
    /// Rotate an indicator if the target is off-screen
    /// </summary>
    public static void TargetOutOfSight(bool outOfSight, Vector3 indicatorPosition, RectTransform rectTransform, RectTransform canvasRect)
    {
        if (outOfSight)
        {
            rectTransform.rotation = Quaternion.Euler(RotationOutOfSightTargetIndicator(indicatorPosition, canvasRect));
        }
        else
        {
            rectTransform.rotation = Quaternion.identity;
        }
    }

    /// <summary>
    /// Calculates off-screen indicator position (keeps it clamped at canvas edges)
    /// </summary>
    public static Vector3 OutOfRangeIndicatorPosition(Vector3 indicatorPosition, RectTransform canvasRect, float outOfSightOffset)
    {
        indicatorPosition.z = 0f;
        var canvasCenter = new Vector3(canvasRect.rect.width / 2f, canvasRect.rect.height / 2f, 0f) * canvasRect.localScale.x;
        indicatorPosition -= canvasCenter;

        var divX = ((canvasRect.rect.width / 2f) - outOfSightOffset) / Mathf.Abs(indicatorPosition.x);
        var divY = ((canvasRect.rect.height / 2f) - outOfSightOffset) / Mathf.Abs(indicatorPosition.y);

        if (divX < divY)
        {
            var angle = Vector3.SignedAngle(Vector3.right, indicatorPosition, Vector3.forward);
            indicatorPosition.x = Mathf.Sign(indicatorPosition.x) * (canvasRect.rect.width * 0.5f - outOfSightOffset) * canvasRect.localScale.x;
            indicatorPosition.y = Mathf.Tan(Mathf.Deg2Rad * angle) * indicatorPosition.x;
        }
        else
        {
            var angle = Vector3.SignedAngle(Vector3.up, indicatorPosition, Vector3.forward);
            indicatorPosition.y = Mathf.Sign(indicatorPosition.y) * (canvasRect.rect.height / 2f - outOfSightOffset) * canvasRect.localScale.y;
            indicatorPosition.x = -Mathf.Tan(Mathf.Deg2Rad * angle) * indicatorPosition.y;
        }

        indicatorPosition += canvasCenter;
        return indicatorPosition;
    }

    /// <summary>
    /// Calculates rotation for off-screen target indicator
    /// </summary>
    public static Vector3 RotationOutOfSightTargetIndicator(Vector3 indicatorPosition, RectTransform canvasRect)
    {
        var angle = Vector3.SignedAngle(Vector3.up,
            indicatorPosition - (new Vector3(canvasRect.rect.width / 2f, canvasRect.rect.height / 2f, 0f) * canvasRect.localScale.x),
            Vector3.forward);
        return new Vector3(0f, 0f, angle);
    }
}