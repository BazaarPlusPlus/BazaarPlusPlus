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
using TheBazaar;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Networking;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.NetworkLatency;

internal sealed class DesktopNetworkLatencyHud : MonoBehaviour
{
    private const float ReferenceHeight = 1080f;
    private const float AnchorPollInterval = 0.5f;
    private const float MinCanvasWidth = 250f;
    private const float PopoverWidth = 228f;
    private const int CanvasSortingOrder = 149;

    private static DesktopNetworkLatencyHud? _current;

    private IBppServices? _services;
    private NetworkLatencyService? _service;
    private NetworkLatencyPingScheduler? _scheduler;
    private Func<DesktopOverlayPanels?>? _overlayPanels;

    private NativeGameTypography.OwnedTextPreparation? _uiTypography;
    private NativeGameTypography.OwnedTextPreparation? _headingTypography;
    private NetworkLatencySignalSet _signals;

    private GameObject? _canvasObject;
    private Canvas? _canvas;
    private RectTransform? _visualRect;
    private CanvasGroup? _visualGroup;
    private RectTransform? _hitRect;
    private Image? _signalTrack;
    private Image? _signalLit;

    private RectTransform? _popoverRoot;
    private Image? _headerTrack;
    private Image? _headerLit;
    private TextMeshProUGUI? _headerTitle;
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
    private bool _hoveringBadge;
    private float _hoverOpenAt;
    private float _hoverCloseAt;

    private int _renderedRevision = -1;
    private string? _renderedLanguage;
    private BppChineseLocaleMode _renderedChineseMode;
    private bool _renderedStale;

    internal void Initialize(
        IBppServices services,
        NetworkLatencyService service,
        Func<DesktopOverlayPanels?> overlayPanels
    )
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _overlayPanels = overlayPanels ?? throw new ArgumentNullException(nameof(overlayPanels));
        _scheduler?.Dispose();
        _scheduler = new NetworkLatencyPingScheduler(
            service,
            NetworkLatencyPolicy.DesktopPingInterval,
            UnityWebRequestPingHandle.Start
        );
        _current = this;
    }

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

    private static NetworkReachabilityKind ReadNetworkReachability() =>
        Application.internetReachability switch
        {
            NetworkReachability.ReachableViaCarrierDataNetwork => NetworkReachabilityKind.Carrier,
            NetworkReachability.ReachableViaLocalAreaNetwork => NetworkReachabilityKind.LocalArea,
            _ => NetworkReachabilityKind.Offline,
        };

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
        if (_services == null || _service == null || _scheduler == null || TouchPlatform.IsMobile)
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
            TouchNativeHud.IsChangingScene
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
            reachability: ReadNetworkReachability()
        );

        var snapshot = _service.Snapshot;
        var nowUtc = DateTimeOffset.UtcNow;
        var stale =
            snapshot.LastSampleAtUtc is { } at
            && nowUtc - at >= NetworkLatencyPolicy.StaleSampleAge;
        var lang = L.CurrentLanguageCode;
        var mode = L.CurrentMode;

        if (
            snapshot.Revision != _renderedRevision
            || !string.Equals(lang, _renderedLanguage, StringComparison.Ordinal)
            || mode != _renderedChineseMode
            || stale != _renderedStale
        )
        {
            _renderedRevision = snapshot.Revision;
            _renderedLanguage = lang;
            _renderedChineseMode = mode;
            _renderedStale = stale;
            RenderContent(snapshot, nowUtc, lang, mode);
        }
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
            || NativeGameTypography.PrepareOwnedText(
                NativeGameTypography.OwnedTextRole.Heading,
                out _headingTypography
            ) != NativeGameTypography.Outcome.Ready
            || _headingTypography == null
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

        (_signalTrack, _signalLit) = BuildSignalIcon(_visualRect, includeHalo: true);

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
        AddKitLayer(
            _popoverRoot,
            "Edge",
            DesktopKitArt.Edge,
            InGameTheme.RuleStrong,
            InGameTheme.RuleStrong
        );

        const float padX = 16f;
        const float padTop = 13f;

        _popoverRoot.sizeDelta = new Vector2(PopoverWidth, 106f);

        var headerIcon = CreateTopLeftRect("HeaderSignal", _popoverRoot);
        headerIcon.anchoredPosition = new Vector2(padX - 2f, -(padTop + 2f));
        headerIcon.sizeDelta = new Vector2(18f, 18f);
        (_headerTrack, _headerLit) = BuildSignalIcon(headerIcon, includeHalo: false);

        var titleRect = CreateTopLeftRect("Title", _popoverRoot);
        titleRect.anchoredPosition = new Vector2(38f, -(padTop - 2f));
        titleRect.sizeDelta = new Vector2(PopoverWidth - 38f - padX, 26f);
        _headerTitle = CreatePopoverText(titleRect, _headingTypography!, 16f, InGameTheme.Ink);

        var tipRect = CreateTopLeftRect("Tip", _popoverRoot);
        tipRect.anchoredPosition = new Vector2(38f, -(padTop + 22f));
        tipRect.sizeDelta = new Vector2(PopoverWidth - 38f - padX, 20f);
        _tipLabel = CreatePopoverText(tipRect, _uiTypography!, 12f, InGameTheme.InkSoft);

        _dividerRect = CreateTopLeftRect("Divider", _popoverRoot);
        _dividerRect.anchoredPosition = new Vector2(padX, -44f);
        _dividerRect.sizeDelta = new Vector2(PopoverWidth - 2f * padX, 1f);
        var divImage = _dividerRect.gameObject.AddComponent<Image>();
        divImage.color = InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.32f);
        divImage.raycastTarget = false;

        var rowWidth = PopoverWidth - 2f * padX;

        _pingRowRoot = CreateTopLeftRect("PingRow", _popoverRoot);
        _pingRowRoot.anchoredPosition = new Vector2(padX, -51f);
        _pingRowRoot.sizeDelta = new Vector2(rowWidth, 23f);

        var pingLabelRect = CreateTopLeftRect("Label", _pingRowRoot);
        pingLabelRect.sizeDelta = new Vector2(64f, 23f);
        _pingLabel = CreatePopoverText(pingLabelRect, _uiTypography!, 13f, InGameTheme.InkMuted);

        var pingUnitRect = CreateRightAnchorRect("Unit", _pingRowRoot);
        pingUnitRect.sizeDelta = new Vector2(36f, 23f);
        _pingUnit = CreatePopoverText(pingUnitRect, _uiTypography!, 11.5f, InGameTheme.InkMuted);
        _pingUnit.alignment = TextAlignmentOptions.MidlineRight;

        var pingNumRect = CreateRightAnchorRect("Value", _pingRowRoot);
        pingNumRect.sizeDelta = new Vector2(110f, 23f);
        _pingNum = CreatePopoverText(pingNumRect, _uiTypography!, 13.5f, InGameTheme.Ink);
        _pingNum.alignment = TextAlignmentOptions.MidlineRight;

        _nodeRowRoot = CreateTopLeftRect("NodeRow", _popoverRoot);
        _nodeRowRoot.anchoredPosition = new Vector2(padX, -74f);
        _nodeRowRoot.sizeDelta = new Vector2(rowWidth, 23f);

        var nodeLabelRect = CreateTopLeftRect("Label", _nodeRowRoot);
        nodeLabelRect.sizeDelta = new Vector2(64f, 23f);
        _nodeLabel = CreatePopoverText(nodeLabelRect, _uiTypography!, 13f, InGameTheme.InkMuted);

        var nodeCodeRect = CreateRightAnchorRect("Code", _nodeRowRoot);
        nodeCodeRect.sizeDelta = new Vector2(56f, 23f);
        _nodeCode = CreatePopoverText(nodeCodeRect, _uiTypography!, 11.5f, InGameTheme.InkMuted);
        _nodeCode.alignment = TextAlignmentOptions.MidlineRight;

        var nodeCityRect = CreateRightAnchorRect("City", _nodeRowRoot);
        nodeCityRect.sizeDelta = new Vector2(126f, 23f);
        _nodeCity = CreatePopoverText(nodeCityRect, _uiTypography!, 13f, InGameTheme.InkSoft);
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
        _renderedRevision = -1;
    }

    private void PositionPopover()
    {
        if (_popoverRoot == null)
            return;
        var popSize = _popoverRoot.sizeDelta;
        var maxPopLeft = Math.Max(10f, _canvasWidth - popSize.x - 10f);
        var maxPopTop = Math.Max(10f, ReferenceHeight - popSize.y - 10f);
        var popLeft = Math.Clamp(_rightEdge - popSize.x, 10f, maxPopLeft);
        var popTop = Math.Clamp(_visualBottom + 10f, 10f, maxPopTop);
        _popoverRoot.anchoredPosition = new Vector2(popLeft, -popTop);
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
        if (_popoverRoot != null && _popoverRoot.gameObject.activeSelf != open)
            _popoverRoot.gameObject.SetActive(open);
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

        ApplySignalColors(_signalTrack, _signalLit, inline.LitBars, inline.Tier, isPopover: false);

        if (
            _popoverRoot == null
            || _headerTitle == null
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
        if (hasTip)
            _tipLabel.text = pop.Tip!;

        var dividerY = hasTip ? 62f : 44f;
        var cardHeight = hasTip ? 124f : 106f;
        _dividerRect.anchoredPosition = new Vector2(16f, -dividerY);
        _pingRowRoot.anchoredPosition = new Vector2(16f, -(dividerY + 7f));
        _nodeRowRoot.anchoredPosition = new Vector2(16f, -(dividerY + 30f));
        _popoverRoot.sizeDelta = new Vector2(PopoverWidth, cardHeight);
        PositionPopover();

        _pingLabel.text = pop.PingLabel;
        if (!string.IsNullOrEmpty(pop.PingFailureText))
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pop.PingFailureText!;
            _pingNum.color = InGameTheme.Failure;
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }
        else if (!string.IsNullOrEmpty(pop.PingUnitText))
        {
            _pingUnit.gameObject.SetActive(true);
            _pingUnit.text = pop.PingUnitText;
            _pingUnit.rectTransform.anchoredPosition = new Vector2(0f, -0.5f);
            var unitW = _pingUnit.GetPreferredValues(pop.PingUnitText).x;
            _pingNum.text = pop.PingNumberText;
            _pingNum.color = PopoverTierColorFor(pop.HeaderTier);
            _pingNum.rectTransform.anchoredPosition = new Vector2(-(unitW + 2.5f), 0f);
        }
        else
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pop.PingNumberText;
            _pingNum.color = InGameTheme.InkMuted;
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }

        _nodeLabel.text = pop.NodeLabel;
        var maxNodeW = _nodeRowRoot.sizeDelta.x - 66f;
        if (!string.IsNullOrEmpty(pop.NodeCity))
        {
            var codeW = 0f;
            if (!string.IsNullOrEmpty(pop.NodeCode))
            {
                var codeText = $"({pop.NodeCode})";
                _nodeCode.gameObject.SetActive(true);
                _nodeCode.text = codeText;
                codeW = _nodeCode.GetPreferredValues(codeText).x;
                _nodeCode.rectTransform.sizeDelta = new Vector2(codeW + 4f, 23f);
                _nodeCode.rectTransform.anchoredPosition = new Vector2(0f, -0.5f);
            }
            else
            {
                _nodeCode.gameObject.SetActive(false);
            }

            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = pop.NodeCity!;
            _nodeCity.color = InGameTheme.InkSoft;
            var cityOffset = codeW > 0f ? codeW + 3.5f : 0f;
            var cityMax = Math.Max(40f, maxNodeW - cityOffset);
            _nodeCity.rectTransform.sizeDelta = new Vector2(cityMax, 23f);
            _nodeCity.rectTransform.anchoredPosition = new Vector2(-cityOffset, 0f);
        }
        else if (!string.IsNullOrEmpty(pop.NodeCode))
        {
            _nodeCode.gameObject.SetActive(false);
            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = pop.NodeCode!;
            _nodeCity.color = InGameTheme.InkSoft;
            _nodeCity.rectTransform.sizeDelta = new Vector2(maxNodeW, 23f);
            _nodeCity.rectTransform.anchoredPosition = Vector2.zero;
        }
        else
        {
            _nodeCode.gameObject.SetActive(false);
            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = "--";
            _nodeCity.color = InGameTheme.InkMuted;
            _nodeCity.rectTransform.sizeDelta = new Vector2(maxNodeW, 23f);
            _nodeCity.rectTransform.anchoredPosition = Vector2.zero;
        }
    }

    private void ApplySignalColors(
        Image track,
        Image lit,
        int bars,
        NetworkLatencyTier tier,
        bool isPopover
    )
    {
        track.color =
            tier == NetworkLatencyTier.Error
                ? InGameTheme.WithAlpha(InGameTheme.Failure, isPopover ? 0.40f : 0.42f)
            : isPopover ? InGameTheme.WithAlpha(InGameTheme.Ink, 0.22f)
            : InGameTheme.WithAlpha(InGameTheme.NeutralInk, 0.34f);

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

    private (Image Track, Image Lit) BuildSignalIcon(RectTransform parent, bool includeHalo)
    {
        if (includeHalo)
        {
            var halo = CreateFillImage("Halo", parent, _signals.Halo);
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.65f);
        }

        var track = CreateFillImage("Track", parent, _signals.Track);
        track.color = InGameTheme.WithAlpha(InGameTheme.NeutralInk, 0.34f);

        var lit = CreateFillImage("Lit", parent, _signals.Lit3);
        lit.color = InGameTheme.Success;
        lit.enabled = false;

        return (track, lit);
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
        Color color
    )
    {
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        typography.Apply(text);
        text.fontStyle = FontStyles.Normal;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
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

    private static RectTransform CreateRightAnchorRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(1f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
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
        _signalTrack = null;
        _signalLit = null;
        _popoverRoot = null;
        _headerTrack = null;
        _headerLit = null;
        _headerTitle = null;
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
        _headingTypography = null;
        _shown = false;
        _popoverOpen = false;
        _hoveringBadge = false;
        _hoverOpenAt = 0f;
        _hoverCloseAt = 0f;
        _layoutKey = null;
    }

    private sealed class UnityWebRequestPingHandle : INetworkLatencyPingHandle
    {
        private readonly UnityWebRequest _request;
        private readonly UnityWebRequestAsyncOperation _operation;

        private UnityWebRequestPingHandle(
            UnityWebRequest request,
            UnityWebRequestAsyncOperation operation
        )
        {
            _request = request;
            _operation = operation;
        }

        public static INetworkLatencyPingHandle? Start()
        {
            UnityWebRequest? req = null;
            try
            {
                req = UnityWebRequest.Get(PlayTheBazaarEndpoint.PingUrl);
                if (req == null)
                    return null;
                req.timeout = NetworkLatencyPolicy.PingTimeoutSeconds;
                var op = req.SendWebRequest();
                if (op == null)
                {
                    req.Dispose();
                    return null;
                }
                return new UnityWebRequestPingHandle(req, op);
            }
            catch
            {
                try
                {
                    req?.Dispose();
                }
                catch { }
                return null;
            }
        }

        public bool IsDone => ((AsyncOperation)_operation).isDone;
        public int UnityResult => (int)_request.result;
        public long ResponseCode => _request.responseCode;
        public string? Error => _request.error;
        public string? CfRay => _request.GetResponseHeader("cf-ray");

        public void Abort() => _request.Abort();

        public void Dispose() => _request.Dispose();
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
