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
using BazaarPlusPlus.Localization;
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
    private CanvasGroup? _visualGroup;
    private RectTransform? _hitRect;
    private Image? _signalHalo;
    private Image? _signalTrack;
    private Image? _signalLit;

    private RectTransform? _popoverRoot;
    private RectTransform? _headerIconRect;
    private Image? _headerTrack;
    private Image? _headerLit;
    private RectTransform? _titleRect;
    private TextMeshProUGUI? _headerTitle;
    private RectTransform? _tipRect;
    private TextMeshProUGUI? _tipLabel;
    private RectTransform? _dividerRect;
    private RectTransform? _pingRowRoot;
    private TextMeshProUGUI? _pingLabel;
    private TextMeshProUGUI? _pingNum;
    private TextMeshProUGUI? _pingUnit;
    private RectTransform? _nodeRowRoot;
    private TextMeshProUGUI? _nodeLabel;
    private TextMeshProUGUI? _nodeCity;
    private TextMeshProUGUI? _nodeCode;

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
    private int _headerFallbackCount = -1;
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

        if (_headerTitle?.font is { } headerFont)
        {
            var fallbackCount = headerFont.fallbackFontAssetTable?.Count ?? 0;
            if (_headerFallbackCount >= 0 && fallbackCount != _headerFallbackCount)
                _scheduler.InvalidateDisplay();
            _headerFallbackCount = fallbackCount;
        }

        var lang = L.CurrentLanguageCode;
        var mode = L.CurrentMode;
        if (_scheduler.ShouldRender(lang, mode, out var nowUtc))
            RenderContent(_scheduler.Snapshot, nowUtc, lang, mode);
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
        _visualGroup = _visualRect.gameObject.AddComponent<CanvasGroup>();
        _visualGroup.blocksRaycasts = false;
        _visualGroup.interactable = false;

        (_signalHalo, _signalTrack, _signalLit) = BuildSignalIcon(_visualRect, includeHalo: true);

        _hitRect = CreateTopLeftRect("HoverBounds", _canvasObject.transform);

        BuildPopover();
        return true;
    }

    private void BuildPopover()
    {
        _popoverRoot = CreateTopLeftRect("Popover", _canvasObject!.transform);
        var group = _popoverRoot.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        AddKitLayer(_popoverRoot, "Ground", DesktopKitArt.Ground, InGameTheme.Dialog, Color.white);
        AddKitLayer(_popoverRoot, "Edge", DesktopKitArt.Edge, InGameTheme.RuleStrong, Color.white);

        _popoverRoot.sizeDelta = new Vector2(NetworkLatencyCardLayout.MinCardWidth, 112f);

        _headerIconRect = CreateTopLeftRect("HeaderSignal", _popoverRoot);
        _headerIconRect.sizeDelta = new Vector2(
            NetworkLatencyCardLayout.HeaderIconUnits,
            NetworkLatencyCardLayout.HeaderIconUnits
        );
        (_, _headerTrack, _headerLit) = BuildSignalIcon(_headerIconRect, includeHalo: false);

        _titleRect = CreateTopLeftRect("Title", _popoverRoot);
        _headerTitle = CreatePopoverText(
            _titleRect,
            _uiTypography!,
            InGameSizes.TextBody,
            InGameTheme.Ink,
            wrap: true
        );

        _tipRect = CreateTopLeftRect("Tip", _popoverRoot);
        _tipLabel = CreatePopoverText(
            _tipRect,
            _uiTypography!,
            InGameSizes.TextCaption,
            InGameTheme.InkSoft,
            wrap: true
        );

        _dividerRect = CreateTopLeftRect("Divider", _popoverRoot);
        var divImage = _dividerRect.gameObject.AddComponent<Image>();
        divImage.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.36f);
        divImage.raycastTarget = false;

        _pingRowRoot = CreateTopLeftRect("PingRow", _popoverRoot);

        var pingLabelRect = CreateTopLeftRect("Label", _pingRowRoot);
        _pingLabel = CreatePopoverText(
            pingLabelRect,
            _uiTypography!,
            InGameSizes.TextMeta,
            InGameTheme.InkMuted
        );

        var pingUnitRect = CreateTopRightAnchorRect("Unit", _pingRowRoot);
        _pingUnit = CreatePopoverText(
            pingUnitRect,
            _uiTypography!,
            InGameSizes.TextCaption,
            InGameTheme.InkMuted
        );
        _pingUnit.alignment = TextAlignmentOptions.MidlineRight;
        _pingUnit.overflowMode = TextOverflowModes.Overflow;

        var pingNumRect = CreateTopRightAnchorRect("Value", _pingRowRoot);
        _pingNum = CreatePopoverText(
            pingNumRect,
            _uiTypography!,
            InGameSizes.TextMeta,
            InGameTheme.Ink,
            wrap: true
        );
        _pingNum.alignment = TextAlignmentOptions.MidlineRight;

        _nodeRowRoot = CreateTopLeftRect("NodeRow", _popoverRoot);

        var nodeLabelRect = CreateTopLeftRect("Label", _nodeRowRoot);
        _nodeLabel = CreatePopoverText(
            nodeLabelRect,
            _uiTypography!,
            InGameSizes.TextMeta,
            InGameTheme.InkMuted
        );

        var nodeCodeRect = CreateTopRightAnchorRect("Code", _nodeRowRoot);
        _nodeCode = CreatePopoverText(
            nodeCodeRect,
            _uiTypography!,
            InGameSizes.TextCaption,
            InGameTheme.InkMuted
        );
        _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
        _nodeCode.overflowMode = TextOverflowModes.Overflow;

        var nodeCityRect = CreateTopRightAnchorRect("City", _nodeRowRoot);
        _nodeCity = CreatePopoverText(
            nodeCityRect,
            _uiTypography!,
            InGameSizes.TextMeta,
            InGameTheme.Ink,
            wrap: true
        );
        _nodeCity.alignment = TextAlignmentOptions.MidlineRight;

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

    private void RenderContent(
        NetworkLatencySnapshot snapshot,
        DateTimeOffset nowUtc,
        string lang,
        BppChineseLocaleMode mode
    )
    {
        if (_signalTrack == null || _signalLit == null)
            return;

        var inline = NetworkLatencyFormatting.FormatInline(snapshot, nowUtc);
        if (_visualGroup != null)
            _visualGroup.alpha =
                !inline.HasSample ? 0.72f
                : inline.IsStale ? 0.60f
                : 1f;

        ApplySignalColors(
            _signalHalo,
            _signalTrack,
            _signalLit,
            inline.LitBars,
            inline.Tier,
            isPopover: false
        );

        if (
            _popoverRoot == null
            || _headerIconRect == null
            || _titleRect == null
            || _headerTitle == null
            || _tipRect == null
            || _tipLabel == null
            || _dividerRect == null
            || _pingRowRoot == null
            || _pingLabel == null
            || _pingNum == null
            || _pingUnit == null
            || _nodeRowRoot == null
            || _nodeLabel == null
            || _nodeCity == null
            || _nodeCode == null
        )
            return;

        var pop = NetworkLatencyFormatting.FormatPopover(snapshot, lang, mode);
        ApplySignalColors(
            halo: null,
            _headerTrack!,
            _headerLit!,
            pop.HeaderLitBars,
            pop.HeaderTier,
            isPopover: true
        );
        _headerTitle.text = pop.Title;
        _headerTitle.color = PopoverTierColorFor(pop.HeaderTier);

        var hasTip = !string.IsNullOrEmpty(pop.Tip);
        _tipLabel.gameObject.SetActive(hasTip);
        _tipLabel.text = hasTip ? pop.Tip! : string.Empty;

        _pingLabel.text = pop.PingLabel;
        _nodeLabel.text = pop.NodeLabel;

        var titlePrefW = _headerTitle.GetPreferredValues(pop.Title).x;
        var tipPrefW = hasTip ? _tipLabel.GetPreferredValues(pop.Tip!).x : 0f;
        var pingLabelW = _pingLabel.GetPreferredValues(pop.PingLabel).x;

        float unitW = 0f;
        float pingValueW;
        var hasPingFailure = !string.IsNullOrEmpty(pop.PingFailureText);
        var hasPingUnit = !hasPingFailure && !string.IsNullOrEmpty(pop.PingUnitText);
        var pingPrimaryText = hasPingFailure ? pop.PingFailureText! : pop.PingNumberText;
        if (hasPingFailure)
        {
            pingValueW = _pingNum.GetPreferredValues(pingPrimaryText).x;
        }
        else if (hasPingUnit)
        {
            unitW = _pingUnit.GetPreferredValues(pop.PingUnitText!).x;
            var numW = _pingNum.GetPreferredValues(pingPrimaryText).x;
            pingValueW = numW + NetworkLatencyCardLayout.PingUnitGapUnits + unitW;
        }
        else
        {
            pingValueW = _pingNum.GetPreferredValues(pingPrimaryText).x;
        }

        var nodeLabelW = _nodeLabel.GetPreferredValues(pop.NodeLabel).x;
        var hasCity = !string.IsNullOrEmpty(pop.NodeCity);
        var hasCode = !string.IsNullOrEmpty(pop.NodeCode);
        var codeText = hasCity && hasCode ? $"({pop.NodeCode})" : string.Empty;
        var nodePrimaryText =
            hasCity ? pop.NodeCity!
            : hasCode ? pop.NodeCode!
            : "--";
        var nodeCityW = _nodeCity.GetPreferredValues(nodePrimaryText).x;
        var codeW = codeText.Length > 0 ? _nodeCode.GetPreferredValues(codeText).x : 0f;

        var availWidth = Math.Max(160f, _canvasWidth - 20f);
        var plan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: availWidth,
            hasTip: hasTip,
            titleSingleLineWidth: titlePrefW,
            tipSingleLineWidth: tipPrefW,
            pingLabelWidth: pingLabelW,
            pingValueWidth: pingValueW,
            nodeLabelWidth: nodeLabelW,
            nodeCitySingleLineWidth: nodeCityW,
            nodeCodeWidth: codeW,
            hasPingUnit: hasPingUnit,
            hasExplicitTitleBreak: NetworkLatencyCardLayout.ContainsExplicitLineBreak(pop.Title),
            hasExplicitTipBreak: hasTip
                && NetworkLatencyCardLayout.ContainsExplicitLineBreak(pop.Tip)
        );

        _headerTitle.textWrappingMode = TextWrappingModes.Normal;
        if (hasTip)
            _tipLabel.textWrappingMode = TextWrappingModes.Normal;
        _pingNum.textWrappingMode = plan.NeedsPingValueWrap
            ? TextWrappingModes.Normal
            : TextWrappingModes.NoWrap;
        _nodeCity.textWrappingMode = TextWrappingModes.Normal;

        var measuredTitleH = _headerTitle
            .GetPreferredValues(pop.Title, plan.TitleAvailableWidth, 0f)
            .y;
        var measuredTipH = hasTip
            ? _tipLabel.GetPreferredValues(pop.Tip!, plan.TipAvailableWidth, 0f).y
            : 0f;
        var measuredPingH = plan.NeedsPingValueWrap
            ? _pingNum.GetPreferredValues(pingPrimaryText, plan.PingValueMaxWidth, 0f).y
            : _pingNum.GetPreferredValues(pingPrimaryText).y;
        var measuredCityH = _nodeCity
            .GetPreferredValues(nodePrimaryText, plan.NodeCityAvailableWidth, 0f)
            .y;
        var measuredCodeH = codeText.Length > 0 ? _nodeCode.GetPreferredValues(codeText).y : 0f;

        var geo = NetworkLatencyCardLayout.ComputeGeometry(
            plan,
            scale: 1f,
            hasTip: hasTip,
            measuredTitleHeight: measuredTitleH,
            measuredTipHeight: measuredTipH,
            measuredPingValueHeight: measuredPingH,
            measuredNodeCityHeight: measuredCityH,
            measuredNodeCodeHeight: measuredCodeH
        );

        _headerIconRect.anchoredPosition = new Vector2(geo.HeaderIconLeft, -geo.HeaderIconTop);
        _headerIconRect.sizeDelta = new Vector2(geo.HeaderIconSize, geo.HeaderIconSize);

        _headerTitle.alignment = plan.NeedsTitleWrap
            ? TextAlignmentOptions.TopLeft
            : TextAlignmentOptions.MidlineLeft;
        _titleRect.anchoredPosition = new Vector2(geo.TitleLeft, -geo.TitleTop);
        _titleRect.sizeDelta = new Vector2(geo.TitleWidth, geo.TitleHeight);

        if (hasTip)
        {
            _tipLabel.alignment = plan.NeedsTipWrap
                ? TextAlignmentOptions.TopLeft
                : TextAlignmentOptions.MidlineLeft;
            _tipRect.anchoredPosition = new Vector2(geo.TipLeft, -geo.TipTop);
            _tipRect.sizeDelta = new Vector2(geo.TipWidth, geo.TipHeight);
        }

        _dividerRect.anchoredPosition = new Vector2(geo.PadX, -geo.DividerTop);
        _dividerRect.sizeDelta = new Vector2(geo.RowWidth, geo.DividerHeight);

        _pingRowRoot.anchoredPosition = new Vector2(geo.PadX, -geo.PingRowTop);
        _pingRowRoot.sizeDelta = new Vector2(geo.RowWidth, geo.PingRowHeight);
        _pingLabel.alignment = plan.NeedsPingValueWrap
            ? TextAlignmentOptions.TopLeft
            : TextAlignmentOptions.MidlineLeft;
        _pingLabel.rectTransform.sizeDelta = new Vector2(geo.PingLabelWidth, geo.PingRowHeight);

        _nodeRowRoot.anchoredPosition = new Vector2(geo.PadX, -geo.NodeRowTop);
        _nodeRowRoot.sizeDelta = new Vector2(geo.RowWidth, geo.NodeRowHeight);
        _nodeLabel.alignment =
            plan.StackNodeCode || plan.NeedsNodeCityWrap
                ? TextAlignmentOptions.TopLeft
                : TextAlignmentOptions.MidlineLeft;
        _nodeLabel.rectTransform.sizeDelta = new Vector2(geo.NodeLabelWidth, geo.NodeRowHeight);

        _popoverRoot.sizeDelta = new Vector2(geo.CardWidth, geo.CardHeight);
        PositionPopover();

        if (hasPingFailure)
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.Failure;
            _pingNum.textWrappingMode = plan.NeedsPingValueWrap
                ? TextWrappingModes.Normal
                : TextWrappingModes.NoWrap;
            _pingNum.overflowMode = TextOverflowModes.Overflow;
            _pingNum.alignment = plan.NeedsPingValueWrap
                ? TextAlignmentOptions.TopRight
                : TextAlignmentOptions.MidlineRight;
            _pingNum.rectTransform.sizeDelta = new Vector2(
                geo.PingValueMaxWidth,
                geo.PingRowHeight
            );
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }
        else if (hasPingUnit)
        {
            _pingUnit.gameObject.SetActive(true);
            _pingUnit.text = pop.PingUnitText!;
            _pingUnit.alignment = TextAlignmentOptions.MidlineRight;
            _pingUnit.rectTransform.sizeDelta = new Vector2(unitW + 4f, geo.PingRowHeight);
            _pingUnit.rectTransform.anchoredPosition = Vector2.zero;

            _pingNum.text = pingPrimaryText;
            _pingNum.color = PopoverTierColorFor(pop.HeaderTier);
            _pingNum.textWrappingMode = TextWrappingModes.NoWrap;
            _pingNum.overflowMode = TextOverflowModes.Ellipsis;
            _pingNum.alignment = TextAlignmentOptions.MidlineRight;
            var numAvail = Math.Max(16f, geo.PingValueMaxWidth - unitW - geo.PingUnitGap);
            _pingNum.rectTransform.sizeDelta = new Vector2(numAvail, geo.PingRowHeight);
            _pingNum.rectTransform.anchoredPosition = new Vector2(-(unitW + geo.PingUnitGap), 0f);
        }
        else
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.InkMuted;
            _pingNum.textWrappingMode = TextWrappingModes.NoWrap;
            _pingNum.overflowMode = TextOverflowModes.Ellipsis;
            _pingNum.alignment = TextAlignmentOptions.MidlineRight;
            _pingNum.rectTransform.sizeDelta = new Vector2(
                geo.PingValueMaxWidth,
                geo.PingRowHeight
            );
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }

        _nodeCity.gameObject.SetActive(true);
        _nodeCity.text = nodePrimaryText;
        _nodeCity.color = hasCity || hasCode ? InGameTheme.Ink : InGameTheme.InkMuted;
        _nodeCity.textWrappingMode = TextWrappingModes.Normal;
        _nodeCity.overflowMode = TextOverflowModes.Overflow;

        if (codeText.Length > 0)
        {
            _nodeCode.gameObject.SetActive(true);
            _nodeCode.text = codeText;
            if (geo.StackNodeCode)
            {
                _nodeCity.alignment = TextAlignmentOptions.TopRight;
                _nodeCity.rectTransform.sizeDelta = new Vector2(
                    geo.NodeCityWidth,
                    geo.NodeCityHeight
                );
                _nodeCity.rectTransform.anchoredPosition = Vector2.zero;

                _nodeCode.alignment = TextAlignmentOptions.TopRight;
                _nodeCode.rectTransform.sizeDelta = new Vector2(
                    Math.Min(geo.NodeValueMaxWidth, codeW + 4f),
                    geo.NodeCodeHeight
                );
                _nodeCode.rectTransform.anchoredPosition = new Vector2(0f, -geo.NodeCodeTopOffset);
            }
            else
            {
                _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
                _nodeCode.rectTransform.sizeDelta = new Vector2(codeW + 4f, geo.NodeRowHeight);
                _nodeCode.rectTransform.anchoredPosition = Vector2.zero;

                _nodeCity.alignment = plan.NeedsNodeCityWrap
                    ? TextAlignmentOptions.TopRight
                    : TextAlignmentOptions.MidlineRight;
                _nodeCity.rectTransform.sizeDelta = new Vector2(
                    geo.NodeCityWidth,
                    geo.NodeRowHeight
                );
                _nodeCity.rectTransform.anchoredPosition = new Vector2(
                    -(codeW + geo.NodeCodeGap),
                    0f
                );
            }
        }
        else
        {
            _nodeCode.gameObject.SetActive(false);
            _nodeCity.alignment = plan.NeedsNodeCityWrap
                ? TextAlignmentOptions.TopRight
                : TextAlignmentOptions.MidlineRight;
            _nodeCity.rectTransform.sizeDelta = new Vector2(geo.NodeCityWidth, geo.NodeRowHeight);
            _nodeCity.rectTransform.anchoredPosition = Vector2.zero;
        }
    }

    private void ApplySignalColors(
        Image? halo,
        Image track,
        Image lit,
        int bars,
        NetworkLatencyTier tier,
        bool isPopover
    )
    {
        var isError = tier == NetworkLatencyTier.Error;
        if (halo != null)
        {
            halo.sprite = isError ? _signals.ErrorHalo : _signals.Halo;
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.90f);
        }

        track.sprite = isError ? _signals.ErrorTrack : _signals.Track;
        track.enabled = isError || bars < 3;
        track.color = isPopover
            ? InGameTheme.WithAlpha(InGameTheme.Ink, isError ? 0.28f : 0.24f)
            : InGameTheme.WithAlpha(InGameTheme.NeutralInk, isError ? 0.38f : 0.34f);

        if (isError)
        {
            lit.enabled = true;
            lit.sprite = _signals.ErrorMark;
            lit.color = InGameTheme.Failure;
            return;
        }

        var litSprite = _signals.LitFor(bars);
        if (litSprite != null)
        {
            lit.enabled = true;
            lit.sprite = litSprite;
            lit.color = tier switch
            {
                NetworkLatencyTier.Good => InGameTheme.Success,
                NetworkLatencyTier.Slow => InGameTheme.Warning,
                NetworkLatencyTier.Bad => InGameTheme.Failure,
                _ => InGameTheme.Failure,
            };
        }
        else
        {
            lit.enabled = false;
        }
    }

    private (Image? Halo, Image Track, Image Lit) BuildSignalIcon(
        RectTransform parent,
        bool includeHalo
    )
    {
        Image? halo = null;
        if (includeHalo)
        {
            halo = CreateFillImage("Halo", parent, _signals.Halo);
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.90f);
        }

        var track = CreateFillImage("Track", parent, _signals.Track);
        track.color = InGameTheme.WithAlpha(InGameTheme.NeutralInk, 0.34f);

        var lit = CreateFillImage("Lit", parent, _signals.Lit3);
        lit.color = InGameTheme.Success;
        lit.enabled = false;

        return (halo, track, lit);
    }

    private static Image CreateFillImage(string name, RectTransform parent, Sprite sprite)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        var img = rect.gameObject.AddComponent<Image>();
        img.sprite = sprite;
        img.preserveAspect = true;
        img.raycastTarget = false;
        return img;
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

    private static Color PopoverTierColorFor(NetworkLatencyTier tier) =>
        tier switch
        {
            NetworkLatencyTier.Good => InGameTheme.Ink,
            NetworkLatencyTier.Slow => InGameTheme.Warning,
            NetworkLatencyTier.Bad or NetworkLatencyTier.Error => InGameTheme.Failure,
            _ => InGameTheme.InkMuted,
        };

    private static RectTransform CreateTopLeftRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        return rect;
    }

    private static RectTransform CreateTopRightAnchorRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(1f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 1f);
        rect.anchoredPosition = Vector2.zero;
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
        _visualGroup = null;
        _hitRect = null;
        _signalHalo = null;
        _signalTrack = null;
        _signalLit = null;
        _popoverRoot = null;
        _headerIconRect = null;
        _headerTrack = null;
        _headerLit = null;
        _titleRect = null;
        _headerTitle = null;
        _tipRect = null;
        _tipLabel = null;
        _dividerRect = null;
        _pingRowRoot = null;
        _pingLabel = null;
        _pingNum = null;
        _pingUnit = null;
        _nodeRowRoot = null;
        _nodeLabel = null;
        _nodeCity = null;
        _nodeCode = null;
        _uiTypography = null;
        _shown = false;
        _popoverOpen = false;
        _popoverFits = true;
        _headerFallbackCount = -1;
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
