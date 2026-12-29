using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed record TouchNetworkLatencyData(NetworkLatencyService Service, Func<bool> Enabled);

internal sealed class TouchNetworkLatencyBadge : IDisposable
{
    private readonly TouchNetworkLatencyData _data;
    private readonly NetworkLatencyPingScheduler _scheduler;
    private readonly Func<string, (TouchRect Gear, bool InRun, int ShortcutCount)?> _readAnchor;
    private readonly Func<TouchHudIcons> _readIcons;

    private GameObject? _root;
    private RectTransform? _hitRect;
    private RectTransform? _visualRect;
    private CanvasGroup? _visualGroup;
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

    private readonly record struct LayoutKey(
        string Screen,
        bool InRun,
        int ShortcutCount,
        int GearLeft,
        int GearTop,
        int GearWidth,
        int GearHeight,
        int CurrencyLeft,
        int AvoidLeft,
        int AvoidTop,
        int AvoidWidth,
        int AvoidHeight
    );

    private LayoutKey? _layoutKey;
    private TouchLatencyLayout _layout;
    private TouchMetrics _metrics;
    private bool _shown;
    private bool _popoverOpen;
    private float _popoverAutoHideAt;

    private int _renderedRevision = -1;
    private string? _renderedLanguage;
    private BppChineseLocaleMode _renderedChineseMode;
    private bool _renderedStale;

    private float? _cachedCurrencyLeft;
    private string? _cachedCurrencyScreen;
    private float _currencyRetryAt;

    public TouchNetworkLatencyBadge(
        TouchNetworkLatencyData data,
        Func<string, (TouchRect Gear, bool InRun, int ShortcutCount)?> readAnchor,
        Func<TouchHudIcons> readIcons
    )
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _readAnchor = readAnchor ?? throw new ArgumentNullException(nameof(readAnchor));
        _readIcons = readIcons ?? throw new ArgumentNullException(nameof(readIcons));
        _scheduler = new NetworkLatencyPingScheduler(
            _data.Service,
            NetworkLatencyPolicy.MobilePingInterval,
            UnityWebRequestPingHandle.Start
        );
    }

    public void Tick(bool panelOpen, TouchRect? avoid = null)
    {
        var enabled = _data.Enabled();
        if (!enabled)
        {
            Hide();
            return;
        }

        var fullRunReplay = FullRunReplayGuard.IsActive;
        var screen = TouchScreen.Key();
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
        if (!active.InRun)
            currencyLeft = ReadCurrencyLeft(screen);
        else
            _cachedCurrencyLeft = null;

        var key = BuildLayoutKey(screen, active, currencyLeft, avoid);
        if (!MobilePlatform.Port.IsAlive(_root) || _layoutKey != key)
        {
            var font = MobilePlatform.Port.GameFont();
            if (font == null)
                return;
            Build(font, key, active, currencyLeft, avoid);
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
            reachability: ReadNetworkReachability()
        );

        var snapshot = _data.Service.Snapshot;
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

    private static NetworkReachabilityKind ReadNetworkReachability() =>
        Application.internetReachability switch
        {
            NetworkReachability.ReachableViaCarrierDataNetwork => NetworkReachabilityKind.Carrier,
            NetworkReachability.ReachableViaLocalAreaNetwork => NetworkReachabilityKind.LocalArea,
            _ => NetworkReachabilityKind.Offline,
        };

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

    private static LayoutKey BuildLayoutKey(
        string screen,
        (TouchRect Gear, bool InRun, int ShortcutCount) anchor,
        float? currencyLeft,
        TouchRect? avoid
    )
    {
        var g = anchor.Gear;
        var cur = currencyLeft is { } c ? (int)MathF.Round(c) : -1;
        return new LayoutKey(
            screen,
            anchor.InRun,
            anchor.ShortcutCount,
            (int)MathF.Round(g.Left),
            (int)MathF.Round(g.Top),
            (int)MathF.Round(g.Width),
            (int)MathF.Round(g.Height),
            cur,
            avoid is { } a ? (int)MathF.Round(a.Left) : -1,
            avoid is { } b ? (int)MathF.Round(b.Top) : -1,
            avoid is { } d ? (int)MathF.Round(d.Width) : -1,
            avoid is { } e ? (int)MathF.Round(e.Height) : -1
        );
    }

    private void Build(
        TMP_FontAsset font,
        LayoutKey key,
        (TouchRect Gear, bool InRun, int ShortcutCount) anchor,
        float? currencyLeft,
        TouchRect? avoid
    )
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);

        _layoutKey = key;
        _metrics = TouchScreen.Read();
        _layout = TouchHudLayout.NetworkLatency(
            _metrics,
            anchor.Gear,
            anchor.InRun,
            anchor.ShortcutCount,
            currencyLeft,
            avoid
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

        (_signalTrack, _signalLit) = BuildSignalIcon(_visualRect, icons, includeHalo: true);

        _hitRect = TouchScreen.Child("LatencyHitArea", _root.transform, _layout.Hit);
        var hitArea = UiKit.HitArea(_hitRect);
        var button = _hitRect.gameObject.AddComponent<Button>();
        button.targetGraphic = hitArea;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(button, "network_latency_inspect", OnBadgeTapped);

        BuildPopover(font, MobilePlatform.Port.HeadingFont() ?? font, icons);
        _root.SetActive(false);
        _shown = false;
        _renderedRevision = -1;
    }

    private void BuildPopover(TMP_FontAsset font, TMP_FontAsset headingFont, TouchHudIcons icons)
    {
        _popoverRoot = TouchScreen.Child("LatencyPopover", _root!.transform, _layout.Popover);
        var group = _popoverRoot.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        var kitPpu =
            TouchHudIcons.KitBorderPixels / Math.Max(1f, _metrics.Dp(TouchHudIcons.KitCornerDp));
        AddSlicedLayer(_popoverRoot, "Ground", icons.PopoverGround, Color.white, kitPpu);
        AddSlicedLayer(_popoverRoot, "Edge", icons.PopoverEdge, InGameTheme.RuleStrong, kitPpu);

        var w = _layout.Popover.Width;
        var padX = _metrics.Dp(15f);
        var padTop = _metrics.Dp(12f);
        var iconSize = _metrics.Dp(17f);

        var headerIcon = TouchScreen.Child(
            "HeaderSignal",
            _popoverRoot,
            new TouchRect(padX - _metrics.Dp(1.5f), padTop + _metrics.Dp(1.5f), iconSize, iconSize)
        );
        (_headerTrack, _headerLit) = BuildSignalIcon(headerIcon, icons, includeHalo: false);

        var titleLeft = padX + iconSize + _metrics.Dp(6f);
        // Keep single-line rects >= 1.6x fontSize so TMP Ellipsis never clips NotoSerif (1.362x) or CJK (1.448x).
        var titleRect = TouchScreen.Child(
            "Title",
            _popoverRoot,
            new TouchRect(
                titleLeft,
                padTop - _metrics.Dp(2f),
                w - titleLeft - padX,
                _metrics.Dp(24f)
            )
        );
        _headerTitle = CreatePopoverText(titleRect, headingFont, _metrics.Dp(15f), InGameTheme.Ink);

        var tipRect = TouchScreen.Child(
            "Tip",
            _popoverRoot,
            new TouchRect(
                titleLeft,
                padTop + _metrics.Dp(22f),
                w - titleLeft - padX,
                _metrics.Dp(19f)
            )
        );
        _tipLabel = CreatePopoverText(tipRect, font, _metrics.Dp(11.5f), InGameTheme.InkSoft);

        _dividerRect = TouchScreen.Child(
            "Divider",
            _popoverRoot,
            new TouchRect(padX, _metrics.Dp(41f), w - 2f * padX, _metrics.Dp(1f))
        );
        UiKit.Fill(
            _dividerRect,
            InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.32f),
            blocksTouches: false
        );

        var rowW = w - 2f * padX;
        var rowH = _metrics.Dp(22f);
        var labelW = _metrics.Dp(54f);

        _pingRowRoot = TouchScreen.Child(
            "PingRow",
            _popoverRoot,
            new TouchRect(padX, _metrics.Dp(48f), rowW, rowH)
        );
        _pingLabel = CreatePopoverText(
            TouchScreen.Child("Label", _pingRowRoot, new TouchRect(0f, 0f, labelW, rowH)),
            font,
            _metrics.Dp(12.5f),
            InGameTheme.InkMuted
        );
        var pingUnitRect = CreateRightAnchorRect("Unit", _pingRowRoot, _metrics.Dp(32f), rowH);
        _pingUnit = CreatePopoverText(pingUnitRect, font, _metrics.Dp(11f), InGameTheme.InkMuted);
        _pingUnit.alignment = TextAlignmentOptions.MidlineRight;
        var pingNumRect = CreateRightAnchorRect("Value", _pingRowRoot, _metrics.Dp(96f), rowH);
        _pingNum = CreatePopoverText(pingNumRect, font, _metrics.Dp(13f), InGameTheme.Ink);
        _pingNum.alignment = TextAlignmentOptions.MidlineRight;

        _nodeRowRoot = TouchScreen.Child(
            "NodeRow",
            _popoverRoot,
            new TouchRect(padX, _metrics.Dp(48f) + rowH, rowW, rowH)
        );
        _nodeLabel = CreatePopoverText(
            TouchScreen.Child("Label", _nodeRowRoot, new TouchRect(0f, 0f, labelW, rowH)),
            font,
            _metrics.Dp(12.5f),
            InGameTheme.InkMuted
        );
        var nodeCodeRect = CreateRightAnchorRect("Code", _nodeRowRoot, _metrics.Dp(50f), rowH);
        _nodeCode = CreatePopoverText(nodeCodeRect, font, _metrics.Dp(11f), InGameTheme.InkMuted);
        _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
        var nodeCityRect = CreateRightAnchorRect("City", _nodeRowRoot, rowW - labelW, rowH);
        _nodeCity = CreatePopoverText(nodeCityRect, font, _metrics.Dp(12.5f), InGameTheme.InkSoft);
        _nodeCity.alignment = TextAlignmentOptions.MidlineRight;

        _popoverRoot.gameObject.SetActive(_popoverOpen);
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

    private static RectTransform CreateRightAnchorRect(
        string name,
        RectTransform parent,
        float width,
        float height
    )
    {
        var rect = UiKit.Rect(
            name,
            parent,
            new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f),
            Vector2.zero,
            Vector2.zero
        );
        rect.pivot = new Vector2(1f, 0.5f);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    private static TextMeshProUGUI CreatePopoverText(
        RectTransform rect,
        TMP_FontAsset font,
        float fontSize,
        Color color
    )
    {
        var label = UiKit.Text(rect, font, "", fontSize, TextAlignmentOptions.MidlineLeft, color);
        label.fontStyle = FontStyles.Normal;
        label.richText = false;
        MobilePlatform.Port.SetWordWrapping(label, false);
        label.overflowMode = TextOverflowModes.Ellipsis;
        return label;
    }

    private static (Image Track, Image Lit) BuildSignalIcon(
        RectTransform parent,
        TouchHudIcons icons,
        bool includeHalo
    )
    {
        if (includeHalo)
        {
            var halo = CreateFillImage("Halo", parent, icons.SignalHalo);
            halo.color = InGameTheme.WithAlpha(InGameTheme.Outline, 0.65f);
        }

        var track = CreateFillImage("Track", parent, icons.SignalTrack);
        track.color = InGameTheme.WithAlpha(InGameTheme.NeutralInk, 0.34f);

        var lit = CreateFillImage("Lit", parent, icons.SignalLit3);
        lit.color = InGameTheme.Success;
        lit.enabled = false;
        return (track, lit);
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
            _renderedRevision = -1;
        }
    }

    private void SetPopoverOpen(bool open)
    {
        _popoverOpen = open;
        if (MobilePlatform.Port.IsAlive(_popoverRoot) && _popoverRoot.gameObject.activeSelf != open)
            _popoverRoot.gameObject.SetActive(open);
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
            _signalTrack,
            _signalLit,
            inline.LitBars,
            inline.Tier,
            isPopover: false
        );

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
            icons,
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

        var padX = _metrics.Dp(15f);
        var rowH = _metrics.Dp(22f);
        var divTop = hasTip ? _metrics.Dp(58f) : _metrics.Dp(41f);
        var cardHeight = hasTip ? _metrics.Dp(119f) : _metrics.Dp(102f);
        _dividerRect.anchoredPosition = new Vector2(padX, -divTop);
        _pingRowRoot.anchoredPosition = new Vector2(padX, -(divTop + _metrics.Dp(7f)));
        _nodeRowRoot.anchoredPosition = new Vector2(padX, -(divTop + _metrics.Dp(7f) + rowH));
        _popoverRoot.sizeDelta = new Vector2(_layout.Popover.Width, cardHeight);

        _pingLabel.text = pop.PingLabel;
        MobilePlatform.Port.CoverText(_pingLabel);
        if (!string.IsNullOrEmpty(pop.PingFailureText))
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pop.PingFailureText!;
            _pingNum.color = InGameTheme.Failure;
            MobilePlatform.Port.CoverText(_pingNum);
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }
        else if (!string.IsNullOrEmpty(pop.PingUnitText))
        {
            _pingUnit.gameObject.SetActive(true);
            _pingUnit.text = pop.PingUnitText;
            _pingUnit.rectTransform.anchoredPosition = new Vector2(0f, -_metrics.Dp(0.5f));
            var unitW = _pingUnit.GetPreferredValues(pop.PingUnitText).x;
            _pingNum.text = pop.PingNumberText;
            _pingNum.color = PopoverTierColorFor(pop.HeaderTier);
            _pingNum.rectTransform.anchoredPosition = new Vector2(-(unitW + _metrics.Dp(2f)), 0f);
        }
        else
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pop.PingNumberText;
            _pingNum.color = InGameTheme.InkMuted;
            _pingNum.rectTransform.anchoredPosition = Vector2.zero;
        }

        _nodeLabel.text = pop.NodeLabel;
        MobilePlatform.Port.CoverText(_nodeLabel);
        var maxNodeW = _nodeRowRoot.sizeDelta.x - _metrics.Dp(58f);
        if (!string.IsNullOrEmpty(pop.NodeCity))
        {
            var codeW = 0f;
            if (!string.IsNullOrEmpty(pop.NodeCode))
            {
                var codeText = $"({pop.NodeCode})";
                _nodeCode.gameObject.SetActive(true);
                _nodeCode.text = codeText;
                codeW = _nodeCode.GetPreferredValues(codeText).x;
                _nodeCode.rectTransform.sizeDelta = new Vector2(codeW + _metrics.Dp(4f), rowH);
                _nodeCode.rectTransform.anchoredPosition = new Vector2(0f, -_metrics.Dp(0.5f));
            }
            else
            {
                _nodeCode.gameObject.SetActive(false);
            }

            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = pop.NodeCity!;
            _nodeCity.color = InGameTheme.InkSoft;
            MobilePlatform.Port.CoverText(_nodeCity);
            var cityOffset = codeW > 0f ? codeW + _metrics.Dp(3f) : 0f;
            var cityMax = Math.Max(_metrics.Dp(36f), maxNodeW - cityOffset);
            _nodeCity.rectTransform.sizeDelta = new Vector2(cityMax, rowH);
            _nodeCity.rectTransform.anchoredPosition = new Vector2(-cityOffset, 0f);
        }
        else if (!string.IsNullOrEmpty(pop.NodeCode))
        {
            _nodeCode.gameObject.SetActive(false);
            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = pop.NodeCode!;
            _nodeCity.color = InGameTheme.InkSoft;
            _nodeCity.rectTransform.sizeDelta = new Vector2(maxNodeW, rowH);
            _nodeCity.rectTransform.anchoredPosition = Vector2.zero;
        }
        else
        {
            _nodeCode.gameObject.SetActive(false);
            _nodeCity.gameObject.SetActive(true);
            _nodeCity.text = "--";
            _nodeCity.color = InGameTheme.InkMuted;
            _nodeCity.rectTransform.sizeDelta = new Vector2(maxNodeW, rowH);
            _nodeCity.rectTransform.anchoredPosition = Vector2.zero;
        }
    }

    private static void ApplySignalColors(
        TouchHudIcons icons,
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
        _layoutKey = null;
        _shown = false;
        _popoverOpen = false;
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
}
