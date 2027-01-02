#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Mobile.Hud;
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.NetworkLatency;

internal sealed class DesktopNetworkLatencyHud : MonoBehaviour
{
    private const float ReferenceHeight = 1080f;
    private const float AnchorPollInterval = 0.5f;
    private const float MinCanvasWidth = 250f;
    private const int CanvasSortingOrder = 149;

    private static DesktopNetworkLatencyHud? _current;

    private IBppServices? _services;
    private NetworkLatencyPingScheduler? _scheduler;
    private Func<DesktopOverlayPanels?>? _overlayPanels;

    private NativeGameTypography.OwnedTextPreparation? _uiTypography;
    private NetworkLatencySignalSet _signals;

    private GameObject? _canvasObject;
    private Canvas? _canvas;
    private RectTransform? _visualRect;
    private RectTransform? _hitRect;
    private RectTransform? _popoverRoot;
    private NetworkLatencyPopoverWidget? _view;

    private Button? _anchor;
    private RectTransform? _anchorRect;
    private Canvas? _anchorCanvas;
    private bool _inRun;
    private float _nextAnchorCheck;
    private float _nextGeometryCheck;
    private int _lastScene = -1;
    private string? _layoutKey;
    private float _rightEdge;
    private float _visualBottom;
    private float _canvasWidth = 1920f;
    private bool _viewportTooNarrow;

    private int _screenshotSuppressionCount;
    private bool _shown;
    private bool _popoverOpen;
    private bool _popoverFits = true;
    private bool _hoveringBadge;
    private float _hoverOpenAt;
    private float _hoverCloseAt;

    internal void Initialize(IBppServices services, Func<DesktopOverlayPanels?> overlayPanels)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _overlayPanels = overlayPanels ?? throw new ArgumentNullException(nameof(overlayPanels));
        _scheduler?.Dispose();
        _scheduler = new NetworkLatencyPingScheduler(
            NetworkLatencyPolicy.DesktopPingInterval,
            UnityWebRequestPingHandle.Start
        );
        _current = this;
    }

    internal static bool IsPopoverOpen => _current is { _shown: true, _popoverOpen: true };

    internal static IDisposable? BeginScreenshotSuppression() =>
        _current?.BeginInstanceScreenshotSuppression();

    private IDisposable BeginInstanceScreenshotSuppression()
    {
        _screenshotSuppressionCount++;
        SetVisible(false);
        return new ScreenshotSuppressionLease(this);
    }

    private void EndInstanceScreenshotSuppression()
    {
        if (_screenshotSuppressionCount > 0)
            _screenshotSuppressionCount--;
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
            _scheduler?.NotifySuspended();
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        if (pauseStatus)
            _scheduler?.NotifySuspended();
    }

    private void OnDestroy()
    {
        if (_current == this)
            _current = null;
        _scheduler?.Dispose();
        _scheduler = null;
        DestroyUi();
    }

    private void LateUpdate()
    {
        if (_services == null || _scheduler == null || TouchPlatform.IsMobile)
            return;

        var scene = TouchNativeHud.Scene;
        if (scene != _lastScene)
        {
            _lastScene = scene;
            _anchor = null;
            _anchorRect = null;
            _anchorCanvas = null;
            _nextAnchorCheck = 0f;
            _nextGeometryCheck = 0f;
            _layoutKey = null;
            SetPopoverOpen(false);
            _scheduler.NotifySuspended();
        }

        var enabled = _services.Config.ShowNetworkLatencyConfig.Value;
        var fullRunReplay = FullRunReplayGuard.IsActive;
        var nowUnscaled = Time.unscaledTime;

        if (!enabled)
        {
            SetVisible(false);
            return;
        }

        if (!fullRunReplay)
        {
            if (
                (_anchor == null || !_anchor.gameObject.activeInHierarchy)
                && nowUnscaled >= _nextAnchorCheck
            )
            {
                _nextAnchorCheck = nowUnscaled + AnchorPollInterval;
                _anchor = TouchNativeHud.FindSettingsButton(out _inRun);
                _anchorRect = _anchor?.GetComponent<RectTransform>();
                _anchorCanvas = _anchorRect?.GetComponentInParent<Canvas>()?.rootCanvas;
            }
        }

        var anchorAvailable =
            _anchor != null
            && _anchorRect != null
            && _anchorCanvas != null
            && _anchor.gameObject.activeInHierarchy;

        var native = new NativeHudState(
            TouchNativeHud.HasPopup,
            TouchNativeHud.IsInspectingCard,
            AppState.CurrentState is { } state && state.IsEndOfRunState(),
            TouchNativeHud.IsChangingScene,
            TouchNativeHud.IsCoveredByTransition
        );
        var panelOpen = _overlayPanels?.Invoke()?.OpenPanelId != null;

        var visible = HudVisibility.DesktopNetworkLatency(
            native,
            panelOpen,
            enabled,
            anchorAvailable,
            _screenshotSuppressionCount > 0,
            fullRunReplay
        );
        if (!visible)
        {
            SetVisible(false);
            return;
        }

        if (!EnsureUi())
            return;

        if (nowUnscaled >= _nextGeometryCheck || _layoutKey == null)
        {
            _nextGeometryCheck = nowUnscaled + 0.25f;
            RefreshLayout();
        }

        if (_viewportTooNarrow)
        {
            SetVisible(false);
            return;
        }

        SetVisible(true);
        UpdateHoverState(nowUnscaled);
        _scheduler.Tick(
            nowUnscaled,
            active: true,
            focused: Application.isFocused,
            reachability: UnityWebRequestPingHandle.ReadNetworkReachability()
        );

        _view?.UpdateDisplay(_scheduler);
    }

    private void UpdateHoverState(float nowUnscaled)
    {
        var hovering = IsPointerOverHitRect();
        if (hovering != _hoveringBadge)
        {
            _hoveringBadge = hovering;
            if (hovering)
            {
                _hoverCloseAt = 0f;
                if (!_popoverOpen)
                    _hoverOpenAt =
                        nowUnscaled
                        + (float)NetworkLatencyPolicy.DesktopHoverOpenDelay.TotalSeconds;
            }
            else
            {
                _hoverOpenAt = 0f;
                if (_popoverOpen)
                    _hoverCloseAt =
                        nowUnscaled
                        + (float)NetworkLatencyPolicy.DesktopHoverCloseDelay.TotalSeconds;
            }
        }

        if (_hoveringBadge && !_popoverOpen && _hoverOpenAt > 0f && nowUnscaled >= _hoverOpenAt)
        {
            _hoverOpenAt = 0f;
            SetPopoverOpen(true);
        }
        else if (
            !_hoveringBadge
            && _popoverOpen
            && _hoverCloseAt > 0f
            && nowUnscaled >= _hoverCloseAt
        )
        {
            _hoverCloseAt = 0f;
            SetPopoverOpen(false);
        }
    }

    private bool IsPointerOverHitRect()
    {
        if (_hitRect == null)
            return false;

        Vector2 screenPos;
        if (Mouse.current is { } mouse)
            screenPos = mouse.position.ReadValue();
        else if (Pointer.current is { } pointer)
            screenPos = pointer.position.ReadValue();
        else
            return false;

        return RectTransformUtility.RectangleContainsScreenPoint(_hitRect, screenPos, null);
    }

    private bool EnsureUi()
    {
        if (_canvasObject != null)
            return true;

        if (
            NativeGameTypography.PrepareOwnedText(out _uiTypography)
                != NativeGameTypography.Outcome.Ready
            || _uiTypography == null
        )
            return false;

        if (!NetworkLatencySignalSprites.TryGet(out _signals))
            return false;

        // Pure click-through overlay canvas: no GraphicRaycaster so the indicator never blocks input.
        _canvasObject = new GameObject(
            "BPP_DesktopNetworkLatencyCanvas",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler)
        );
        _canvasObject.transform.SetParent(transform, false);
        _canvas = _canvasObject.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = CanvasSortingOrder;
        _canvas.enabled = false;

        var scaler = _canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, ReferenceHeight);
        scaler.matchWidthOrHeight = 1f;

        _visualRect = CreateTopLeftRect("SignalBadge", _canvasObject.transform);
        _hitRect = CreateTopLeftRect("HoverBounds", _canvasObject.transform);

        BuildPopover();
        return true;
    }

    private void BuildPopover()
    {
        _popoverRoot = CreateTopLeftRect("Popover", _canvasObject!.transform);
        AddKitLayer(_popoverRoot, "Ground", DesktopKitArt.Ground, InGameTheme.Dialog, Color.white);
        AddKitLayer(_popoverRoot, "Edge", DesktopKitArt.Edge, InGameTheme.RuleStrong, Color.white);

        _popoverRoot.sizeDelta = new Vector2(NetworkLatencyCardLayout.MinCardWidth, 112f);

        _view = new NetworkLatencyPopoverWidget(
            _visualRect!,
            _popoverRoot,
            _signals,
            1f,
            InGameSizes.TextBody,
            InGameSizes.TextCaption,
            InGameSizes.TextMeta,
            InGameSizes.TextMeta,
            (rect, size, color, wrap) => CreatePopoverText(rect, _uiTypography!, size, color, wrap),
            static (text, wrap) =>
                text.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap,
            ResolvePopover
        );
        _popoverRoot.gameObject.SetActive(false);
    }

    private void RefreshLayout()
    {
        if (
            _anchor == null
            || _anchorRect == null
            || _anchorCanvas == null
            || _visualRect == null
            || _hitRect == null
            || _popoverRoot == null
        )
            return;

        _canvasWidth = Screen.height > 0 ? Screen.width * (ReferenceHeight / Screen.height) : 1920f;
        if (_canvasWidth < MinCanvasWidth)
        {
            _viewportTooNarrow = true;
            _layoutKey = null;
            return;
        }
        _viewportTooNarrow = false;

        var gear = TouchNativeHud.ScreenBounds(_anchorRect, _anchorCanvas, ReferenceHeight);
        var gap = Math.Clamp(gear.Width * 0.22f, 12f, 20f);

        float rightEdge;
        float centerY = gear.CenterY;
        if (_inRun)
        {
            rightEdge = gear.Left - gap;
            var dock = _anchor.GetComponent<BppPanelDockButtonsController>();
            if (
                dock?.LiveBuildButtonRect is { } liveBuild
                && liveBuild.gameObject.activeInHierarchy
            )
            {
                var liveCanvas = liveBuild.GetComponentInParent<Canvas>()?.rootCanvas;
                if (liveCanvas != null)
                {
                    var liveBounds = TouchNativeHud.ScreenBounds(
                        liveBuild,
                        liveCanvas,
                        ReferenceHeight
                    );
                    if (liveBounds.Width > 1f && liveBounds.Left < gear.Left)
                        rightEdge = Math.Min(rightEdge, liveBounds.Left - gap);
                }
            }
        }
        else if (
            TouchNativeHud.TryReadMainMenuCurrencyAnchor(
                ReferenceHeight,
                out var currencyLeft,
                out var textCenterY
            )
        )
        {
            rightEdge = currencyLeft - 16f;
            if (textCenterY is { } cy)
                centerY = cy;
        }
        else
        {
            rightEdge = gear.Left - gap;
        }

        var key =
            $"{Screen.width}x{Screen.height}|{(int)MathF.Round(gear.Left)},{(int)MathF.Round(gear.Top)},{(int)MathF.Round(gear.Width)},{(int)MathF.Round(gear.Height)}|{(int)MathF.Round(rightEdge)}|{(int)MathF.Round(centerY)}";
        if (string.Equals(key, _layoutKey, StringComparison.Ordinal))
            return;

        _layoutKey = key;
        var iconSize = Math.Clamp(gear.Height * 0.30f, 18f, 24f);
        var maxRight = Math.Max(iconSize + 8f, _canvasWidth - 8f);
        rightEdge = Math.Clamp(rightEdge, iconSize + 8f, maxRight);
        var left = Math.Max(8f, rightEdge - iconSize);
        var top = Math.Clamp(centerY - iconSize * 0.5f, 6f, ReferenceHeight - iconSize - 6f);

        _rightEdge = rightEdge;
        _visualBottom = top + iconSize;

        _visualRect.anchoredPosition = new Vector2(left, -top);
        _visualRect.sizeDelta = new Vector2(iconSize, iconSize);

        var hitSize = Math.Max(40f, iconSize + 18f);
        var maxHitLeft = Math.Max(4f, _canvasWidth - hitSize - 4f);
        var hitLeft = Math.Clamp(left + (iconSize - hitSize) * 0.5f, 4f, maxHitLeft);
        var hitTop = Math.Clamp(
            top + (iconSize - hitSize) * 0.5f,
            4f,
            ReferenceHeight - hitSize - 4f
        );
        _hitRect.anchoredPosition = new Vector2(hitLeft, -hitTop);
        _hitRect.sizeDelta = new Vector2(hitSize, hitSize);

        PositionPopover();
        _scheduler?.InvalidateDisplay();
    }

    private void PositionPopover()
    {
        if (_popoverRoot == null)
            return;
        var popSize = _popoverRoot.sizeDelta;
        var maxPopLeft = Math.Max(10f, _canvasWidth - popSize.x - 10f);
        var maxPopTop = Math.Max(10f, ReferenceHeight - popSize.y - 10f);
        var popLeft = Math.Clamp(_rightEdge - popSize.x, 10f, maxPopLeft);
        var prefTop = _visualBottom + 10f;
        _popoverFits =
            popSize.x <= _canvasWidth - 20f + 0.5f
            && prefTop + popSize.y <= ReferenceHeight - 10f + 0.5f;
        var popTop = Math.Clamp(prefTop, 10f, maxPopTop);
        _popoverRoot.anchoredPosition = new Vector2(popLeft, -popTop);
        var shouldShow = _popoverOpen && _popoverFits;
        if (_popoverRoot.gameObject.activeSelf != shouldShow)
            _popoverRoot.gameObject.SetActive(shouldShow);
    }

    private void SetVisible(bool visible)
    {
        if (!visible)
        {
            _scheduler?.NotifySuspended();
            _hoveringBadge = false;
            _hoverOpenAt = 0f;
            _hoverCloseAt = 0f;
            if (_popoverOpen)
                SetPopoverOpen(false);
        }
        if (_shown == visible)
            return;
        _shown = visible;
        if (_canvas != null)
            _canvas.enabled = visible;
    }

    private void SetPopoverOpen(bool open)
    {
        _popoverOpen = open;
        if (_popoverRoot != null)
        {
            var shouldShow = open && _popoverFits;
            if (_popoverRoot.gameObject.activeSelf != shouldShow)
                _popoverRoot.gameObject.SetActive(shouldShow);
            if (open)
                _scheduler?.InvalidateDisplay();
        }
    }

    private (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) ResolvePopover(
        NetworkLatencyPopoverWidget.Measure measure
    )
    {
        var result = measure(Math.Max(160f, _canvasWidth - 20f));
        _popoverRoot!.sizeDelta = new Vector2(
            result.Geometry.CardWidth,
            result.Geometry.CardHeight
        );
        PositionPopover();
        return result;
    }

    private static TextMeshProUGUI CreatePopoverText(
        RectTransform rect,
        NativeGameTypography.OwnedTextPreparation typography,
        float fontSize,
        Color color,
        bool wrap = false
    )
    {
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        typography.Apply(text);
        text.fontStyle = FontStyles.Normal;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
        text.overflowMode = wrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
        text.richText = false;
        text.raycastTarget = false;
        text.color = color;
        return text;
    }

    private static RectTransform CreateTopLeftRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        return rect;
    }

    private static void AddKitLayer(
        RectTransform parent,
        string name,
        DesktopKitArt art,
        Color fallbackColor,
        Color spriteTint
    )
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        var image = rect.gameObject.AddComponent<Image>();
        image.raycastTarget = false;
        var sprite = DesktopNativeSkin.KitArt(art);
        if (sprite != null)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = DesktopNativeSkin.KitPixelsPerUnit;
            image.color = spriteTint;
        }
        else
        {
            image.color =
                art == DesktopKitArt.Edge
                    ? InGameTheme.WithAlpha(fallbackColor, 0f)
                    : fallbackColor;
        }
    }

    private void DestroyUi()
    {
        if (_canvasObject != null)
            Object.Destroy(_canvasObject);
        _canvasObject = null;
        _canvas = null;
        _visualRect = null;
        _view = null;
        _popoverRoot = null;
        _uiTypography = null;
        _shown = false;
        _popoverOpen = false;
        _popoverFits = true;
        _hoveringBadge = false;
        _hoverOpenAt = 0f;
        _hoverCloseAt = 0f;
        _layoutKey = null;
    }

    private sealed class ScreenshotSuppressionLease(DesktopNetworkLatencyHud owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            owner.EndInstanceScreenshotSuppression();
        }
    }
}
