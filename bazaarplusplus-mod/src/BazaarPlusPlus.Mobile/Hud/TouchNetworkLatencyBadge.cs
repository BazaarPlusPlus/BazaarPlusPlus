using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchNetworkLatencyBadge : IDisposable
{
    private readonly Func<bool> _enabled;
    private readonly NetworkLatencyPingScheduler _scheduler;
    private readonly Func<string, TouchShortcutAnchor?> _readAnchor;
    private readonly Func<TouchHudIcons> _readIcons;

    private GameObject? _root;
    private RectTransform? _hitRect;
    private RectTransform? _visualRect;
    private CanvasGroup? _visualGroup;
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
    private RectTransform? _pingLabelRect;
    private TextMeshProUGUI? _pingLabel;
    private TextMeshProUGUI? _pingNum;
    private TextMeshProUGUI? _pingUnit;
    private RectTransform? _nodeRowRoot;
    private RectTransform? _nodeLabelRect;
    private TextMeshProUGUI? _nodeLabel;
    private TextMeshProUGUI? _nodeCity;
    private TextMeshProUGUI? _nodeCode;

    private TouchLatencyBadgeLayoutKey? _layoutKey;
    private TouchLatencyLayout _layout;
    private TouchRect _gear;
    private TouchShortcutBounds _placedShortcuts;
    private TouchRect? _avoid;
    private TouchMetrics _metrics;
    private bool _shown;
    private bool _popoverOpen;
    private bool _popoverFits = true;
    private int _headerFallbackCount = -1;
    private float _popoverAutoHideAt;

    private float? _cachedCurrencyLeft;
    private string? _cachedCurrencyScreen;
    private float _currencyRetryAt;

    public TouchNetworkLatencyBadge(
        Func<bool> enabled,
        Func<string, TouchShortcutAnchor?> readAnchor,
        Func<TouchHudIcons> readIcons
    )
    {
        _enabled = enabled ?? throw new ArgumentNullException(nameof(enabled));
        _readAnchor = readAnchor ?? throw new ArgumentNullException(nameof(readAnchor));
        _readIcons = readIcons ?? throw new ArgumentNullException(nameof(readIcons));
        _scheduler = new NetworkLatencyPingScheduler(
            NetworkLatencyPolicy.MobilePingInterval,
            UnityWebRequestPingHandle.Start
        );
    }

    public bool IsPopoverOpen => _shown && _popoverOpen;

    public void Tick(
        bool panelOpen,
        TouchRect? avoid = null,
        TouchWallClockAnchor? sharedWallClock = null,
        TouchScreenSnapshot? sharedScreen = null
    )
    {
        var enabled = _enabled();
        if (!enabled)
        {
            Hide();
            return;
        }

        var fullRunReplay = FullRunReplayGuard.IsActive;
        var screen = sharedScreen?.Key ?? TouchScreen.Key();
        var anchor = !fullRunReplay ? _readAnchor(screen) : null;
        var anchorAvailable = anchor != null;

        var visible = HudVisibility.TouchNetworkLatency(
            default,
            panelOpen,
            enabled,
            anchorAvailable,
            fullRunReplay
        );
        if (visible)
        {
            visible = HudVisibility.TouchNetworkLatency(
                MobilePlatform.Port.ReadNativeHud(),
                panelOpen,
                enabled,
                anchorAvailable,
                fullRunReplay
            );
        }

        if (!visible || anchor is not { } active)
        {
            Hide();
            return;
        }

        float? currencyLeft = null;
        TouchWallClockAnchor? wallClock = null;
        if (!active.InRun)
        {
            currencyLeft = ReadCurrencyLeft(screen);
        }
        else
        {
            _cachedCurrencyLeft = null;
            wallClock = sharedWallClock;
        }

        var key = TouchLatencyBadgeLayoutKey.Create(
            screen,
            active.Gear,
            active.InRun,
            active.ShortcutCount,
            active.LayoutRevision,
            currencyLeft,
            wallClock,
            avoid
        );
        var needsBuild = TouchHudLayout.NeedsLatencyBadgeRebuild(
            _layoutKey,
            key,
            _layout.Obstructed,
            MobilePlatform.Port.IsAlive(_root)
        );
        if (needsBuild)
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            Build(font, key, active, currencyLeft, wallClock, avoid, sharedScreen);
        }

        if (_layout.Obstructed)
        {
            Hide();
            return;
        }

        if (!_shown)
        {
            _root!.SetActive(true);
            _shown = true;
        }

        var nowUnscaled = Time.unscaledTime;
        if (_popoverOpen)
        {
            if (PressedOutside())
                SetPopoverOpen(false);
            else if (_popoverAutoHideAt > 0f && nowUnscaled >= _popoverAutoHideAt)
                SetPopoverOpen(false);
        }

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

    public void NotifySuspended() => _scheduler.NotifySuspended();

    public void Hide()
    {
        _scheduler.NotifySuspended();
        if (_popoverOpen)
            SetPopoverOpen(false);
        if (_shown && MobilePlatform.Port.IsAlive(_root))
            _root.SetActive(false);
        _shown = false;
    }

    public void SceneChanged()
    {
        _scheduler.NotifySuspended();
        _cachedCurrencyLeft = null;
        _cachedCurrencyScreen = null;
        _currencyRetryAt = 0f;
        SetPopoverOpen(false);
    }

    private float? ReadCurrencyLeft(string screen)
    {
        if (
            string.Equals(_cachedCurrencyScreen, screen, StringComparison.Ordinal)
            && Time.unscaledTime < _currencyRetryAt
        )
            return _cachedCurrencyLeft;

        _cachedCurrencyScreen = screen;
        _currencyRetryAt = Time.unscaledTime + 0.5f;
        _cachedCurrencyLeft = MobilePlatform.Port.TryReadMainMenuCurrencyLeft(
            UiKit.ReferenceResolution.y,
            out var left
        )
            ? left
            : null;
        return _cachedCurrencyLeft;
    }

    private void Build(
        TMP_FontAsset font,
        TouchLatencyBadgeLayoutKey key,
        TouchShortcutAnchor anchor,
        float? currencyLeft,
        TouchWallClockAnchor? wallClock,
        TouchRect? avoid,
        TouchScreenSnapshot? sharedScreen
    )
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);

        _layoutKey = key;
        _gear = anchor.Gear;
        _placedShortcuts = anchor.PlacedShortcuts;
        _avoid = avoid;
        _headerFallbackCount = -1;
        _popoverFits = true;
        _metrics = sharedScreen?.Metrics ?? TouchScreen.Read();
        _layout = TouchHudLayout.NetworkLatency(
            _metrics,
            anchor.Gear,
            anchor.InRun,
            anchor.PlacedShortcuts,
            currencyLeft,
            avoid,
            wallClock
        );
        if (_layout.Obstructed)
            return;

        var icons = _readIcons();

        _root = UiKit.CreateOverlayCanvas("BPP.NetworkLatency", 149);

        var iconRect = new TouchRect(
            _layout.Visual.Right - _layout.IconSize,
            _layout.Visual.CenterY - _layout.IconSize * 0.5f,
            _layout.IconSize,
            _layout.IconSize
        );
        _visualRect = TouchScreen.Child("SignalBadge", _root.transform, iconRect);
        _visualGroup = _visualRect.gameObject.AddComponent<CanvasGroup>();
        _visualGroup.blocksRaycasts = false;
        _visualGroup.interactable = false;

        (_signalHalo, _signalTrack, _signalLit) = BuildSignalIcon(
            _visualRect,
            icons,
            includeHalo: true
        );

        _hitRect = TouchScreen.Child("LatencyHitArea", _root.transform, _layout.Hit);
        var hitArea = UiKit.HitArea(_hitRect);
        var button = _hitRect.gameObject.AddComponent<Button>();
        button.targetGraphic = hitArea;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(button, "network_latency_inspect", OnBadgeTapped);

        BuildPopover(font, icons);
        _root.SetActive(false);
        _shown = false;
        _scheduler.InvalidateDisplay();
    }

    private void BuildPopover(TMP_FontAsset font, TouchHudIcons icons)
    {
        _popoverRoot = TouchScreen.Child("LatencyPopover", _root!.transform, _layout.Popover);
        var group = _popoverRoot.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        var kitPpu =
            TouchHudIcons.KitBorderPixels / Math.Max(1f, _metrics.Dp(TouchHudIcons.KitCornerDp));
        AddSlicedLayer(_popoverRoot, "Ground", icons.PopoverGround, Color.white, kitPpu);
        AddSlicedLayer(_popoverRoot, "Edge", icons.PopoverEdge, Color.white, kitPpu);

        var iconSize = _metrics.Dp(NetworkLatencyCardLayout.HeaderIconUnits);
        _headerIconRect = TouchScreen.Child(
            "HeaderSignal",
            _popoverRoot,
            new TouchRect(0f, 0f, iconSize, iconSize)
        );
        (_, _headerTrack, _headerLit) = BuildSignalIcon(_headerIconRect, icons, includeHalo: false);

        _titleRect = TouchScreen.Child(
            "Title",
            _popoverRoot,
            new TouchRect(
                0f,
                0f,
                _layout.Popover.Width,
                _metrics.Dp(NetworkLatencyCardLayout.HeaderLineHeightUnits)
            )
        );
        _headerTitle = CreatePopoverText(
            _titleRect,
            font,
            _metrics.Sp(TouchChrome.ButtonSp),
            InGameTheme.Ink,
            wrap: true
        );

        _tipRect = TouchScreen.Child(
            "Tip",
            _popoverRoot,
            new TouchRect(
                0f,
                0f,
                _layout.Popover.Width,
                _metrics.Dp(NetworkLatencyCardLayout.TipLineHeightUnits)
            )
        );
        _tipLabel = CreatePopoverText(
            _tipRect,
            font,
            _metrics.Sp(TouchChrome.BodySp),
            InGameTheme.InkSoft,
            wrap: true
        );

        _dividerRect = TouchScreen.Child(
            "Divider",
            _popoverRoot,
            new TouchRect(0f, 0f, _layout.Popover.Width, _metrics.Dp(1f))
        );
        UiKit.Fill(
            _dividerRect,
            InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.36f),
            blocksTouches: false
        );

        var rowH = _metrics.Dp(NetworkLatencyCardLayout.RowHeightUnits);
        var labelW = _metrics.Dp(54f);

        _pingRowRoot = TouchScreen.Child(
            "PingRow",
            _popoverRoot,
            new TouchRect(0f, 0f, _layout.Popover.Width, rowH)
        );
        _pingLabelRect = TouchScreen.Child(
            "Label",
            _pingRowRoot,
            new TouchRect(0f, 0f, labelW, rowH)
        );
        _pingLabel = CreatePopoverText(
            _pingLabelRect,
            font,
            _metrics.Sp(TouchChrome.BodySp),
            InGameTheme.InkMuted
        );

        var pingUnitRect = CreateTopRightAnchorRect("Unit", _pingRowRoot, _metrics.Dp(32f), rowH);
        _pingUnit = CreatePopoverText(
            pingUnitRect,
            font,
            _metrics.Sp(TouchChrome.BodySp),
            InGameTheme.InkMuted
        );
        _pingUnit.alignment = TextAlignmentOptions.MidlineRight;
        _pingUnit.overflowMode = TextOverflowModes.Overflow;

        var pingNumRect = CreateTopRightAnchorRect("Value", _pingRowRoot, _metrics.Dp(96f), rowH);
        _pingNum = CreatePopoverText(
            pingNumRect,
            font,
            _metrics.Sp(TouchChrome.ButtonSp),
            InGameTheme.Ink,
            wrap: true
        );
        _pingNum.alignment = TextAlignmentOptions.MidlineRight;

        _nodeRowRoot = TouchScreen.Child(
            "NodeRow",
            _popoverRoot,
            new TouchRect(0f, 0f, _layout.Popover.Width, rowH)
        );
        _nodeLabelRect = TouchScreen.Child(
            "Label",
            _nodeRowRoot,
            new TouchRect(0f, 0f, labelW, rowH)
        );
        _nodeLabel = CreatePopoverText(
            _nodeLabelRect,
            font,
            _metrics.Sp(TouchChrome.BodySp),
            InGameTheme.InkMuted
        );

        var nodeCodeRect = CreateTopRightAnchorRect("Code", _nodeRowRoot, _metrics.Dp(50f), rowH);
        _nodeCode = CreatePopoverText(
            nodeCodeRect,
            font,
            _metrics.Sp(TouchChrome.BodySp),
            InGameTheme.InkMuted
        );
        _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
        _nodeCode.overflowMode = TextOverflowModes.Overflow;

        var nodeCityRect = CreateTopRightAnchorRect("City", _nodeRowRoot, _metrics.Dp(96f), rowH);
        _nodeCity = CreatePopoverText(
            nodeCityRect,
            font,
            _metrics.Sp(TouchChrome.ButtonSp),
            InGameTheme.Ink,
            wrap: true
        );
        _nodeCity.alignment = TextAlignmentOptions.MidlineRight;

        _popoverRoot.gameObject.SetActive(_popoverOpen && _popoverFits);
    }

    private static void AddSlicedLayer(
        RectTransform parent,
        string name,
        Sprite sprite,
        Color tint,
        float pixelsPerUnitMultiplier
    )
    {
        var rect = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var image = UiKit.Fill(rect, tint, blocksTouches: false);
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = pixelsPerUnitMultiplier;
    }

    private static RectTransform CreateTopRightAnchorRect(
        string name,
        RectTransform parent,
        float width,
        float height
    )
    {
        var rect = UiKit.Rect(
            name,
            parent,
            new Vector2(1f, 1f),
            new Vector2(1f, 1f),
            Vector2.zero,
            Vector2.zero
        );
        rect.pivot = new Vector2(1f, 1f);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    private static TextMeshProUGUI CreatePopoverText(
        RectTransform rect,
        TMP_FontAsset font,
        float fontSize,
        Color color,
        bool wrap = false
    )
    {
        var label = UiKit.Text(rect, font, "", fontSize, TextAlignmentOptions.MidlineLeft, color);
        label.fontStyle = FontStyles.Normal;
        label.richText = false;
        MobilePlatform.Port.SetWordWrapping(label, wrap);
        label.overflowMode = wrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
        return label;
    }

    private static (Image? Halo, Image Track, Image Lit) BuildSignalIcon(
        RectTransform parent,
        TouchHudIcons icons,
        bool includeHalo
    )
    {
        Image? halo = null;
        if (includeHalo)
        {
            halo = CreateFillImage("Halo", parent, icons.SignalHalo);
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.90f);
        }

        var track = CreateFillImage("Track", parent, icons.SignalTrack);
        track.color = InGameTheme.WithAlpha(InGameTheme.NeutralInk, 0.34f);

        var lit = CreateFillImage("Lit", parent, icons.SignalLit3);
        lit.color = InGameTheme.Success;
        lit.enabled = false;
        return (halo, track, lit);
    }

    private static Image CreateFillImage(string name, RectTransform parent, Sprite sprite)
    {
        var rect = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var image = UiKit.Fill(rect, Color.white, blocksTouches: false);
        image.sprite = sprite;
        image.preserveAspect = true;
        return image;
    }

    private void OnBadgeTapped()
    {
        var next = !_popoverOpen;
        SetPopoverOpen(next);
        if (next)
        {
            _popoverAutoHideAt =
                Time.unscaledTime
                + (float)NetworkLatencyPolicy.MobilePopoverAutoHideDelay.TotalSeconds;
            _scheduler.InvalidateDisplay();
        }
    }

    private void SetPopoverOpen(bool open)
    {
        _popoverOpen = open;
        var shouldShow = open && _popoverFits;
        if (
            MobilePlatform.Port.IsAlive(_popoverRoot)
            && _popoverRoot.gameObject.activeSelf != shouldShow
        )
            _popoverRoot.gameObject.SetActive(shouldShow);
    }

    private bool PressedOutside()
    {
        var pointer = UnityEngine.InputSystem.Pointer.current;
        if (pointer == null || !pointer.press.wasPressedThisFrame)
            return false;
        if (!MobilePlatform.Port.IsAlive(_hitRect))
            return true;
        var point = pointer.position.ReadValue();
        if (RectTransformUtility.RectangleContainsScreenPoint(_hitRect, point, null))
            return false;
        if (
            _popoverOpen
            && MobilePlatform.Port.IsAlive(_popoverRoot)
            && RectTransformUtility.RectangleContainsScreenPoint(_popoverRoot, point, null)
        )
            return false;
        return true;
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

        var icons = _readIcons();
        var inline = NetworkLatencyFormatting.FormatInline(snapshot, nowUtc);
        if (_visualGroup != null)
            _visualGroup.alpha =
                !inline.HasSample ? 0.72f
                : inline.IsStale ? 0.60f
                : 1f;

        ApplySignalColors(
            icons,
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
            || _pingLabelRect == null
            || _pingLabel == null
            || _pingNum == null
            || _pingUnit == null
            || _nodeRowRoot == null
            || _nodeLabelRect == null
            || _nodeLabel == null
            || _nodeCity == null
            || _nodeCode == null
        )
            return;

        var pop = NetworkLatencyFormatting.FormatPopover(snapshot, lang, mode);
        ApplySignalColors(
            icons,
            halo: null,
            _headerTrack!,
            _headerLit!,
            pop.HeaderLitBars,
            pop.HeaderTier,
            isPopover: true
        );
        _headerTitle.text = pop.Title;
        _headerTitle.color = PopoverTierColorFor(pop.HeaderTier);
        MobilePlatform.Port.CoverText(_headerTitle);

        var hasTip = !string.IsNullOrEmpty(pop.Tip);
        _tipLabel.gameObject.SetActive(hasTip);
        if (hasTip)
        {
            _tipLabel.text = pop.Tip!;
            MobilePlatform.Port.CoverText(_tipLabel);
        }
        else
        {
            _tipLabel.text = string.Empty;
        }

        _pingLabel.text = pop.PingLabel;
        MobilePlatform.Port.CoverText(_pingLabel);
        _nodeLabel.text = pop.NodeLabel;
        MobilePlatform.Port.CoverText(_nodeLabel);

        var hasPingFailure = !string.IsNullOrEmpty(pop.PingFailureText);
        var hasPingUnit = !hasPingFailure && !string.IsNullOrEmpty(pop.PingUnitText);
        var pingPrimaryText = hasPingFailure ? pop.PingFailureText! : pop.PingNumberText;
        if (hasPingFailure)
        {
            _pingNum.text = pingPrimaryText;
            MobilePlatform.Port.CoverText(_pingNum);
        }

        var hasCity = !string.IsNullOrEmpty(pop.NodeCity);
        var hasCode = !string.IsNullOrEmpty(pop.NodeCode);
        var codeText = hasCity && hasCode ? $"({pop.NodeCode})" : string.Empty;
        var nodePrimaryText =
            hasCity ? pop.NodeCity!
            : hasCode ? pop.NodeCode!
            : "--";
        if (hasCity)
        {
            _nodeCity.text = nodePrimaryText;
            MobilePlatform.Port.CoverText(_nodeCity);
        }

        var scale = _metrics.UnitsPerDp;
        var titlePrefW = _headerTitle.GetPreferredValues(pop.Title).x;
        var tipPrefW = hasTip ? _tipLabel.GetPreferredValues(pop.Tip!).x : 0f;
        var pingLabelW = _pingLabel.GetPreferredValues(pop.PingLabel).x;

        float unitW = 0f;
        float pingValueW;
        if (hasPingFailure)
        {
            pingValueW = _pingNum.GetPreferredValues(pingPrimaryText).x;
        }
        else if (hasPingUnit)
        {
            unitW = _pingUnit.GetPreferredValues(pop.PingUnitText!).x;
            var numW = _pingNum.GetPreferredValues(pingPrimaryText).x;
            pingValueW = numW + _metrics.Dp(NetworkLatencyCardLayout.PingUnitGapUnits) + unitW;
        }
        else
        {
            pingValueW = _pingNum.GetPreferredValues(pingPrimaryText).x;
        }

        var nodeLabelW = _nodeLabel.GetPreferredValues(pop.NodeLabel).x;
        var nodeCityW = _nodeCity.GetPreferredValues(nodePrimaryText).x;
        var codeW = codeText.Length > 0 ? _nodeCode.GetPreferredValues(codeText).x : 0f;

        var hasExplicitTitleBreak = NetworkLatencyCardLayout.ContainsExplicitLineBreak(pop.Title);
        var hasExplicitTipBreak =
            hasTip && NetworkLatencyCardLayout.ContainsExplicitLineBreak(pop.Tip);

        var measureState = (
            Self: this,
            Scale: scale,
            HasTip: hasTip,
            Title: pop.Title,
            Tip: pop.Tip,
            TitlePrefW: titlePrefW,
            TipPrefW: tipPrefW,
            PingLabelW: pingLabelW,
            PingValueW: pingValueW,
            NodeLabelW: nodeLabelW,
            NodeCityW: nodeCityW,
            CodeW: codeW,
            HasPingUnit: hasPingUnit,
            HasExplicitTitleBreak: hasExplicitTitleBreak,
            HasExplicitTipBreak: hasExplicitTipBreak,
            PingPrimaryText: pingPrimaryText,
            NodePrimaryText: nodePrimaryText,
            CodeText: codeText
        );

        _popoverFits = TouchHudLayout.TryResolveLatencyPopover(
            _metrics,
            _gear,
            _placedShortcuts,
            _layout.Visual,
            _layout.Hit,
            _layout.Visual.Right,
            _avoid,
            measureState,
            static (s, availableWidth) =>
            {
                var candidatePlan = NetworkLatencyCardLayout.ComputeWidth(
                    scale: s.Scale,
                    availableWidth: availableWidth,
                    hasTip: s.HasTip,
                    titleSingleLineWidth: s.TitlePrefW,
                    tipSingleLineWidth: s.TipPrefW,
                    pingLabelWidth: s.PingLabelW,
                    pingValueWidth: s.PingValueW,
                    nodeLabelWidth: s.NodeLabelW,
                    nodeCitySingleLineWidth: s.NodeCityW,
                    nodeCodeWidth: s.CodeW,
                    hasPingUnit: s.HasPingUnit,
                    hasExplicitTitleBreak: s.HasExplicitTitleBreak,
                    hasExplicitTipBreak: s.HasExplicitTipBreak
                );

                MobilePlatform.Port.SetWordWrapping(s.Self._headerTitle!, true);
                if (s.HasTip)
                    MobilePlatform.Port.SetWordWrapping(s.Self._tipLabel!, true);
                MobilePlatform.Port.SetWordWrapping(
                    s.Self._pingNum!,
                    candidatePlan.NeedsPingValueWrap
                );
                MobilePlatform.Port.SetWordWrapping(s.Self._nodeCity!, true);

                var measuredTitleH = s
                    .Self._headerTitle!.GetPreferredValues(
                        s.Title,
                        candidatePlan.TitleAvailableWidth,
                        0f
                    )
                    .y;
                var measuredTipH = s.HasTip
                    ? s
                        .Self._tipLabel!.GetPreferredValues(
                            s.Tip!,
                            candidatePlan.TipAvailableWidth,
                            0f
                        )
                        .y
                    : 0f;
                var measuredPingH = candidatePlan.NeedsPingValueWrap
                    ? s
                        .Self._pingNum!.GetPreferredValues(
                            s.PingPrimaryText,
                            candidatePlan.PingValueMaxWidth,
                            0f
                        )
                        .y
                    : s.Self._pingNum!.GetPreferredValues(s.PingPrimaryText).y;
                var measuredCityH = s
                    .Self._nodeCity!.GetPreferredValues(
                        s.NodePrimaryText,
                        candidatePlan.NodeCityAvailableWidth,
                        0f
                    )
                    .y;
                var measuredCodeH =
                    s.CodeText.Length > 0 ? s.Self._nodeCode!.GetPreferredValues(s.CodeText).y : 0f;

                var candidateGeo = NetworkLatencyCardLayout.ComputeGeometry(
                    candidatePlan,
                    scale: s.Scale,
                    hasTip: s.HasTip,
                    measuredTitleHeight: measuredTitleH,
                    measuredTipHeight: measuredTipH,
                    measuredPingValueHeight: measuredPingH,
                    measuredNodeCityHeight: measuredCityH,
                    measuredNodeCodeHeight: measuredCodeH
                );
                return (candidatePlan, candidateGeo);
            },
            out var plan,
            out var geo,
            out var placedPopover
        );

        TouchScreen.Place(
            _headerIconRect,
            new TouchRect(
                geo.HeaderIconLeft,
                geo.HeaderIconTop,
                geo.HeaderIconSize,
                geo.HeaderIconSize
            )
        );
        _headerTitle.alignment = plan.NeedsTitleWrap
            ? TextAlignmentOptions.TopLeft
            : TextAlignmentOptions.MidlineLeft;
        TouchScreen.Place(
            _titleRect,
            new TouchRect(geo.TitleLeft, geo.TitleTop, geo.TitleWidth, geo.TitleHeight)
        );
        if (hasTip)
        {
            _tipLabel.alignment = plan.NeedsTipWrap
                ? TextAlignmentOptions.TopLeft
                : TextAlignmentOptions.MidlineLeft;
            TouchScreen.Place(
                _tipRect,
                new TouchRect(geo.TipLeft, geo.TipTop, geo.TipWidth, geo.TipHeight)
            );
        }

        TouchScreen.Place(
            _dividerRect,
            new TouchRect(geo.PadX, geo.DividerTop, geo.RowWidth, geo.DividerHeight)
        );
        TouchScreen.Place(
            _pingRowRoot,
            new TouchRect(geo.PadX, geo.PingRowTop, geo.RowWidth, geo.PingRowHeight)
        );
        _pingLabel.alignment = plan.NeedsPingValueWrap
            ? TextAlignmentOptions.TopLeft
            : TextAlignmentOptions.MidlineLeft;
        TouchScreen.Place(
            _pingLabelRect,
            new TouchRect(0f, 0f, geo.PingLabelWidth, geo.PingRowHeight)
        );

        TouchScreen.Place(
            _nodeRowRoot,
            new TouchRect(geo.PadX, geo.NodeRowTop, geo.RowWidth, geo.NodeRowHeight)
        );
        _nodeLabel.alignment =
            plan.StackNodeCode || plan.NeedsNodeCityWrap
                ? TextAlignmentOptions.TopLeft
                : TextAlignmentOptions.MidlineLeft;
        TouchScreen.Place(
            _nodeLabelRect,
            new TouchRect(0f, 0f, geo.NodeLabelWidth, geo.NodeRowHeight)
        );

        if (_popoverFits)
            TouchScreen.Place(_popoverRoot, placedPopover);

        var shouldShowPopover = _popoverOpen && _popoverFits;
        if (_popoverRoot.gameObject.activeSelf != shouldShowPopover)
            _popoverRoot.gameObject.SetActive(shouldShowPopover);

        var pad4 = _metrics.Dp(4f);
        if (hasPingFailure)
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.Failure;
            MobilePlatform.Port.SetWordWrapping(_pingNum, plan.NeedsPingValueWrap);
            _pingNum.overflowMode = TextOverflowModes.Overflow;
            _pingNum.alignment = plan.NeedsPingValueWrap
                ? TextAlignmentOptions.TopRight
                : TextAlignmentOptions.MidlineRight;
            MobilePlatform.Port.CoverText(_pingNum);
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
            _pingUnit.rectTransform.sizeDelta = new Vector2(unitW + pad4, geo.PingRowHeight);
            _pingUnit.rectTransform.anchoredPosition = Vector2.zero;

            _pingNum.text = pingPrimaryText;
            _pingNum.color = PopoverTierColorFor(pop.HeaderTier);
            MobilePlatform.Port.SetWordWrapping(_pingNum, false);
            _pingNum.overflowMode = TextOverflowModes.Ellipsis;
            _pingNum.alignment = TextAlignmentOptions.MidlineRight;
            var numAvail = Math.Max(
                _metrics.Dp(16f),
                geo.PingValueMaxWidth - unitW - geo.PingUnitGap
            );
            _pingNum.rectTransform.sizeDelta = new Vector2(numAvail, geo.PingRowHeight);
            _pingNum.rectTransform.anchoredPosition = new Vector2(-(unitW + geo.PingUnitGap), 0f);
        }
        else
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.InkMuted;
            MobilePlatform.Port.SetWordWrapping(_pingNum, false);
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
        MobilePlatform.Port.SetWordWrapping(_nodeCity, true);
        _nodeCity.overflowMode = TextOverflowModes.Overflow;
        if (hasCity)
            MobilePlatform.Port.CoverText(_nodeCity);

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
                    Math.Min(geo.NodeValueMaxWidth, codeW + pad4),
                    geo.NodeCodeHeight
                );
                _nodeCode.rectTransform.anchoredPosition = new Vector2(0f, -geo.NodeCodeTopOffset);
            }
            else
            {
                _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
                _nodeCode.rectTransform.sizeDelta = new Vector2(codeW + pad4, geo.NodeRowHeight);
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

    private static void ApplySignalColors(
        TouchHudIcons icons,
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
            halo.sprite = isError ? icons.SignalErrorHalo : icons.SignalHalo;
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.90f);
        }

        track.sprite = isError ? icons.SignalErrorTrack : icons.SignalTrack;
        track.enabled = isError || bars < 3;
        track.color = isPopover
            ? InGameTheme.WithAlpha(InGameTheme.Ink, isError ? 0.28f : 0.24f)
            : InGameTheme.WithAlpha(InGameTheme.NeutralInk, isError ? 0.38f : 0.34f);

        if (isError)
        {
            lit.enabled = true;
            lit.sprite = icons.SignalErrorMark;
            lit.color = InGameTheme.Failure;
            return;
        }

        var litSprite = icons.SignalLitFor(bars);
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

    private static Color PopoverTierColorFor(NetworkLatencyTier tier) =>
        tier switch
        {
            NetworkLatencyTier.Good => InGameTheme.Ink,
            NetworkLatencyTier.Slow => InGameTheme.Warning,
            NetworkLatencyTier.Bad or NetworkLatencyTier.Error => InGameTheme.Failure,
            _ => InGameTheme.InkMuted,
        };

    public void Dispose()
    {
        _scheduler.Dispose();
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _hitRect = null;
        _visualRect = null;
        _visualGroup = null;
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
        _pingLabelRect = null;
        _pingLabel = null;
        _pingNum = null;
        _pingUnit = null;
        _nodeRowRoot = null;
        _nodeLabelRect = null;
        _nodeLabel = null;
        _nodeCity = null;
        _nodeCode = null;
        _layoutKey = null;
        _layout = default;
        _placedShortcuts = TouchShortcutBounds.Empty;
        _avoid = null;
        _shown = false;
        _popoverOpen = false;
    }
}
