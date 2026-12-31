#nullable enable
using BazaarPlusPlus.Infrastructure.DesktopKit;
using TheBazaar;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.GameInterop.NativeSkin;

internal sealed class DesktopHudCanvas
{
    private SearchOpponentTransition? _nativeCanvasOwner;
    private Canvas? _nativeCanvas;

    internal bool Sync(GameObject _root, Canvas _canvas, int? fallbackOrder = null)
    {
        var transition = Singleton<SearchOpponentTransition>.Instance;
        if (transition != _nativeCanvasOwner || _nativeCanvas == null)
        {
            _nativeCanvasOwner = transition;
            _nativeCanvas = transition != null ? transition.GetComponent<Canvas>() : null;
        }
        var nativeCanvas = _nativeCanvas;
        if (
            nativeCanvas != null
            && nativeCanvas.renderMode == RenderMode.ScreenSpaceCamera
            && nativeCanvas.worldCamera is { } camera
            && camera != null
            && camera.isActiveAndEnabled
            && float.IsFinite(nativeCanvas.planeDistance)
            && nativeCanvas.planeDistance > camera.nearClipPlane
            && nativeCanvas.planeDistance < camera.farClipPlane
        )
        {
            var changed = false;
            if (_canvas.renderMode != RenderMode.ScreenSpaceCamera)
            {
                _canvas.renderMode = RenderMode.ScreenSpaceCamera;
                changed = true;
            }
            if (_canvas.worldCamera != camera)
            {
                _canvas.worldCamera = camera;
                changed = true;
            }
            if (!Mathf.Approximately(_canvas.planeDistance, nativeCanvas.planeDistance))
            {
                _canvas.planeDistance = nativeCanvas.planeDistance;
                changed = true;
            }
            if (_canvas.sortingLayerID != nativeCanvas.sortingLayerID)
            {
                _canvas.sortingLayerID = nativeCanvas.sortingLayerID;
                changed = true;
            }
            // AboveBoard transition covers start at order 0 (new day) and 14 (PvP).
            if (_canvas.sortingOrder != -1)
                _canvas.sortingOrder = -1;
            var layer = ObjectLayers.aboveBoardLayer;
            if (_root.layer != layer)
            {
                _root.layer = layer;
                Helpers.UpdateLayerRecursive(_root, layer);
            }
            if (changed)
            {
                ((RectTransform)_root.transform).ForceUpdateRectTransforms();
            }
            return true;
        }
        if (fallbackOrder is not int FallbackSortingOrder)
            return false;
        var overlayChanged = false;
        if (_canvas.renderMode != RenderMode.ScreenSpaceOverlay)
        {
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayChanged = true;
        }
        if (_canvas.worldCamera != null)
        {
            _canvas.worldCamera = null;
            overlayChanged = true;
        }
        if (_canvas.sortingOrder != FallbackSortingOrder)
            _canvas.sortingOrder = FallbackSortingOrder;
        if (overlayChanged)
        {
            ((RectTransform)_root.transform).ForceUpdateRectTransforms();
        }
        return true;
    }
}

internal sealed class DesktopBronzePlaques
{
    private readonly List<BronzePlaque> _plaques = new();
    private int _skinGeneration = -1;

    private readonly record struct BronzePlaque(Image? Fallback, Image Backing, Image Frame);

    internal void Add(RectTransform target, DesktopKit? kit = null)
    {
        var fallback = kit?.Surface(target, KitSurface.Floating);
        var backing = CreatePlaqueImage(target, "NativeBacking", new Vector2(2f, 2f));
        var frame = CreatePlaqueImage(target, "NativeFrame", Vector2.zero);
        _skinGeneration = -1;
        _plaques.Add(new BronzePlaque(fallback?.Image, backing, frame));
    }

    private static Image CreatePlaqueImage(RectTransform parent, string name, Vector2 inset)
    {
        var rect = DesktopKit.Fill(DesktopKit.Rect(parent, name));
        rect.offsetMin = inset;
        rect.offsetMax = -inset;
        rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var image = rect.gameObject.AddComponent<Image>();
        image.type = Image.Type.Sliced;
        image.raycastTarget = false;
        image.enabled = false;
        return image;
    }

    internal void Refresh()
    {
        var hasNative =
            DesktopNativeSkin.Has(DesktopSkinPart.BrownCenter)
            && DesktopNativeSkin.Has(DesktopSkinPart.Frame);
        if (_skinGeneration == DesktopNativeSkin.Generation)
            return;
        _skinGeneration = DesktopNativeSkin.Generation;

        if (hasNative)
        {
            var brown = DesktopNativeSkin.Get(DesktopSkinPart.BrownCenter)!;
            var frame = DesktopNativeSkin.Get(DesktopSkinPart.Frame)!;
            var brownBevel = brown.rect.height / 38f * 100f / brown.pixelsPerUnit;
            var frameBevel = frame.rect.height / 38f * 100f / frame.pixelsPerUnit;
            foreach (var plaque in _plaques)
            {
                if (plaque.Backing == null || plaque.Frame == null)
                    continue;
                plaque.Backing.sprite = brown;
                plaque.Backing.color = Color.white;
                plaque.Backing.pixelsPerUnitMultiplier = brownBevel;
                plaque.Backing.enabled = true;
                plaque.Frame.sprite = frame;
                plaque.Frame.color = Color.white;
                plaque.Frame.pixelsPerUnitMultiplier = frameBevel;
                plaque.Frame.enabled = true;
                if (plaque.Fallback != null)
                    plaque.Fallback.enabled = false;
            }
        }
        else
        {
            foreach (var plaque in _plaques)
            {
                if (plaque.Backing != null)
                    plaque.Backing.enabled = false;
                if (plaque.Frame != null)
                    plaque.Frame.enabled = false;
                if (plaque.Fallback != null)
                    plaque.Fallback.enabled = true;
            }
        }
    }
}
