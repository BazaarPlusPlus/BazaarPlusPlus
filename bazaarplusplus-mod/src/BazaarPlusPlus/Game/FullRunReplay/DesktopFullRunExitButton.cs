#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure.DesktopKit;
using BazaarPlusPlus.Infrastructure.UiTokens;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunExitButton(GameObject _root, Canvas _canvas, Action exit)
{
    private const float FallbackExitSize = 44f;
    private const float FallbackExitOffset = 16f;
    private const float AnchorRetryInterval = 0.25f;

    private readonly Vector3[] _cornerScratch = new Vector3[4];

    private RectTransform? _exitRect;
    private Button? _exitButton;
    private KitPlate? _exitFallbackPlate;
    private RectTransform? _exitRingContainer;
    private RectTransform? _exitIconRect;
    private Button? _exitAnchor;
    private RectTransform? _exitAnchorRect;
    private Canvas? _exitAnchorCanvas;
    private float _nextAnchorCheck;
    private bool _exitUsingNativeRing;
    private DesktopExitPlacementKey? _lastExitPlacementKey;

    internal bool Contains(Vector2 point, Camera? uiCamera) =>
        _exitRect != null
        && RectTransformUtility.RectangleContainsScreenPoint(_exitRect, point, uiCamera);

    internal void Build(DesktopKit kit)
    {
        _exitRect = DesktopKit.Rect(_root!.transform, "ExitButton");
        PlaceExitFallback();

        var hit = _exitRect.gameObject.AddComponent<Image>();
        hit.color = Color.clear;
        hit.raycastTarget = true;

        _exitFallbackPlate = kit.Plate(
            _exitRect,
            new KitLook(
                DesktopKitArt.Plate,
                Color.white,
                InGameTheme.Button,
                DesktopKitArt.Edge,
                Color.white
            ),
            "FallbackPlate"
        );
        _exitFallbackPlate.Image.raycastTarget = false;

        _exitRingContainer = DesktopKit.Fill(DesktopKit.Rect(_exitRect, "NativeRing"));
        _exitRingContainer.gameObject.SetActive(false);

        _exitIconRect = kit.Icon(_exitRect, KitIcon.Close, 18f, InGameTheme.InkBright);
        _exitIconRect.anchorMin =
            _exitIconRect.anchorMax =
            _exitIconRect.pivot =
                new Vector2(0.5f, 0.5f);
        _exitIconRect.anchoredPosition = Vector2.zero;
        _exitIconRect.sizeDelta = new Vector2(18f, 18f);
        DesktopFullRunReplayHud.AddDropShadow(_exitIconRect.gameObject);

        _exitButton = _exitRect.gameObject.AddComponent<Button>();
        _exitButton.targetGraphic = _exitFallbackPlate.Image;
        _exitButton.navigation = new Navigation { mode = Navigation.Mode.None };
        ApplyExitButtonTint(_exitButton);
        _exitButton.onClick.AddListener(() => exit());
    }

    internal void Tick()
    {
        if (_exitRect == null || _canvas == null || _root == null)
            return;

        if (
            (_exitAnchor == null || !_exitAnchor.gameObject.activeInHierarchy)
            && Time.unscaledTime >= _nextAnchorCheck
        )
        {
            _nextAnchorCheck = Time.unscaledTime + AnchorRetryInterval;
            _exitAnchor = TouchNativeHud.FindSettingsButton(out _);
            _exitAnchorRect = _exitAnchor?.GetComponent<RectTransform>();
            _exitAnchorCanvas = _exitAnchorRect?.GetComponentInParent<Canvas>()?.rootCanvas;
            _lastExitPlacementKey = null;
        }

        if (
            _exitAnchor == null
            || _exitAnchorRect == null
            || _exitAnchorCanvas == null
            || !_exitAnchor.gameObject.activeInHierarchy
        )
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var gearScreen = ReadScreenRect(_exitAnchorRect, _exitAnchorCanvas);
        if (gearScreen.width <= 1f || gearScreen.height <= 1f)
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var rootRect = (RectTransform)_root.transform;
        var scale = _canvas.scaleFactor;
        var rootSize = rootRect.rect.size;
        if (!float.IsFinite(scale) || scale <= 0.001f || rootSize.x <= 1f || rootSize.y <= 1f)
            return;

        var uiCamera =
            _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
        var leftEdge = FindLeftmostTopBarEdge(_exitAnchor, _exitAnchorCanvas, gearScreen);
        var key = DesktopExitPlacementKey.Create(
            Screen.width,
            Screen.height,
            (int)_canvas.renderMode,
            uiCamera != null ? uiCamera.GetInstanceID() : 0,
            scale,
            rootSize.x,
            rootSize.y,
            leftEdge,
            gearScreen.center.y,
            gearScreen.width,
            gearScreen.height
        );
        if (_exitUsingNativeRing && _lastExitPlacementKey == key)
            return;

        var gapPixels = Mathf.Max(6f, gearScreen.width * 0.14f);
        var targetCenter = new Vector2(
            leftEdge - gapPixels - gearScreen.width * 0.5f,
            gearScreen.center.y
        );
        if (
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                rootRect,
                targetCenter,
                uiCamera,
                out var localCenter
            )
        )
        {
            if (_exitUsingNativeRing)
                SwitchExitToFallback();
            return;
        }

        var canvasSize = new Vector2(gearScreen.width / scale, gearScreen.height / scale);
        if (!_exitUsingNativeRing)
        {
            ApplyNativeRingArt(_exitAnchor, _exitAnchorRect, _exitAnchorCanvas);
            if (!_exitUsingNativeRing)
                return;
        }

        _exitRect.anchorMin = _exitRect.anchorMax = _exitRect.pivot = new Vector2(0.5f, 0.5f);
        _exitRect.sizeDelta = canvasSize;
        _exitRect.anchoredPosition = new Vector2(
            Mathf.Clamp(
                localCenter.x,
                rootRect.rect.xMin + canvasSize.x * 0.5f,
                rootRect.rect.xMax - canvasSize.x * 0.5f
            ),
            Mathf.Clamp(
                localCenter.y,
                rootRect.rect.yMin + canvasSize.y * 0.5f,
                rootRect.rect.yMax - canvasSize.y * 0.5f
            )
        );
        if (_exitIconRect != null)
        {
            var iconSide = Mathf.Clamp(Mathf.Min(canvasSize.x, canvasSize.y) * 0.44f, 14f, 24f);
            _exitIconRect.sizeDelta = new Vector2(iconSide, iconSide);
        }
        _lastExitPlacementKey = key;
    }

    private void ApplyNativeRingArt(Button gear, RectTransform gearRect, Canvas gearCanvas)
    {
        if (_exitRingContainer == null || _exitButton == null)
            return;

        for (var i = _exitRingContainer.childCount - 1; i >= 0; i--)
            UnityEngine.Object.Destroy(_exitRingContainer.GetChild(i).gameObject);

        var art = TouchNativeArt.RoundArtFor(gear, gearRect, gearCanvas);
        if (art.Layers.Count == 0)
        {
            SwitchExitToFallback();
            return;
        }

        Image? primaryGraphic = null;
        foreach (var layer in art.Layers)
        {
            var part = DesktopKit.Rect(_exitRingContainer, "RingLayer");
            // Normalized anchors ensure native ring layers stretch cleanly whenever the
            // Exit button resizes across CanvasScaler passes or window resizes.
            part.anchorMin = new Vector2(layer.Bounds.Left, 1f - layer.Bounds.Bottom);
            part.anchorMax = new Vector2(layer.Bounds.Right, 1f - layer.Bounds.Top);
            part.offsetMin = Vector2.zero;
            part.offsetMax = Vector2.zero;
            var image = part.gameObject.AddComponent<Image>();
            image.sprite = layer.Sprite;
            image.color = layer.Color;
            image.raycastTarget = false;
            primaryGraphic ??= image;
        }

        if (_root != null && _canvas?.renderMode == RenderMode.ScreenSpaceCamera)
            Helpers.UpdateLayerRecursive(_exitRingContainer.gameObject, _root.layer);

        _exitRingContainer.gameObject.SetActive(true);
        if (_exitFallbackPlate != null)
            _exitFallbackPlate.Image.gameObject.SetActive(false);
        _exitIconRect?.SetAsLastSibling();
        _exitButton.targetGraphic = primaryGraphic ?? _exitButton.targetGraphic;
        _exitUsingNativeRing = true;
    }

    private void SwitchExitToFallback()
    {
        _exitUsingNativeRing = false;
        _lastExitPlacementKey = null;
        if (_exitRingContainer != null)
            _exitRingContainer.gameObject.SetActive(false);
        if (_exitFallbackPlate != null)
        {
            _exitFallbackPlate.Image.gameObject.SetActive(true);
            if (_exitButton != null)
                _exitButton.targetGraphic = _exitFallbackPlate.Image;
        }
        PlaceExitFallback();
        if (_exitIconRect != null)
            _exitIconRect.sizeDelta = new Vector2(18f, 18f);
    }

    private void PlaceExitFallback()
    {
        if (_exitRect == null)
            return;
        _exitRect.anchorMin = _exitRect.anchorMax = _exitRect.pivot = new Vector2(1f, 1f);
        _exitRect.sizeDelta = new Vector2(FallbackExitSize, FallbackExitSize);
        _exitRect.anchoredPosition = new Vector2(-FallbackExitOffset, -FallbackExitOffset);
    }

    // Check active sibling buttons in the settings bar (such as BppPanelDockButtonsController's
    // Ten-Win Builds or Collection buttons) so Exit sits cleanly to their left without overlap.
    private float FindLeftmostTopBarEdge(Button gear, Canvas gearCanvas, Rect gearScreen)
    {
        var minX = gearScreen.xMin;
        var parent = gear.transform.parent;
        if (parent == null)
            return minX;
        var maxReach = gearScreen.width * 4f;
        for (var i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child == gear.transform || !child.gameObject.activeInHierarchy)
                continue;
            if (child.GetComponent<Button>() == null || child is not RectTransform rect)
                continue;
            var sibling = ReadScreenRect(rect, gearCanvas);
            if (sibling.width <= 1f || sibling.height <= 1f)
                continue;
            var sameRow = sibling.yMin < gearScreen.yMax && gearScreen.yMin < sibling.yMax;
            if (sameRow && sibling.xMin < minX && gearScreen.xMin - sibling.xMin <= maxReach)
                minX = sibling.xMin;
        }
        return minX;
    }

    private Rect ReadScreenRect(RectTransform rect, Canvas rootCanvas)
    {
        var camera =
            rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        rect.GetWorldCorners(_cornerScratch);
        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;
        for (var i = 0; i < _cornerScratch.Length; i++)
        {
            var screen = RectTransformUtility.WorldToScreenPoint(camera, _cornerScratch[i]);
            if (screen.x < minX)
                minX = screen.x;
            if (screen.x > maxX)
                maxX = screen.x;
            if (screen.y < minY)
                minY = screen.y;
            if (screen.y > maxY)
                maxY = screen.y;
        }
        return float.IsFinite(minX) && float.IsFinite(maxX)
            ? Rect.MinMaxRect(minX, minY, maxX, maxY)
            : Rect.zero;
    }

    private static void ApplyExitButtonTint(Button button)
    {
        var spec = BppDockButtonVisuals.ResolveColors();
        button.transition = Selectable.Transition.ColorTint;
        button.colors = new ColorBlock
        {
            normalColor = spec.Normal,
            highlightedColor = spec.Highlighted,
            pressedColor = spec.Pressed,
            selectedColor = spec.Selected,
            disabledColor = spec.Disabled,
            colorMultiplier = 1f,
            fadeDuration = spec.FadeDuration,
        };
    }
}
