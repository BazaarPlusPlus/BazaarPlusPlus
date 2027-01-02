using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal readonly record struct NetworkLatencySignalSet(
    Sprite Halo,
    Sprite Track,
    Sprite Lit1,
    Sprite Lit2,
    Sprite Lit3,
    Sprite ErrorHalo,
    Sprite ErrorTrack,
    Sprite ErrorMark
)
{
    public Sprite? LitFor(int bars) =>
        bars switch
        {
            1 => Lit1,
            2 => Lit2,
            >= 3 => Lit3,
            _ => null,
        };
}

internal sealed class NetworkLatencyPopoverWidget
{
    internal delegate (NetworkLatencyWidthPlan Plan, NetworkLatencyCardGeometry Geometry) Measure(
        float availableWidth
    );
    internal delegate (NetworkLatencyWidthPlan Plan, NetworkLatencyCardGeometry Geometry) Resolve(
        Measure measure
    );
    private readonly Resolve _resolve;
    private readonly Action<TextMeshProUGUI, bool> _wrap;
    private readonly Action<TextMeshProUGUI>? _cover;
    private readonly float _scale;
    private readonly NetworkLatencySignalSet _signals;
    private int _headerFallbackCount = -1;
    private readonly CanvasGroup? _visualGroup;
    private readonly Image? _signalHalo;
    private readonly Image? _signalTrack;
    private readonly Image? _signalLit;

    private readonly RectTransform? _popoverRoot;
    private readonly RectTransform? _headerIconRect;
    private readonly Image? _headerTrack;
    private readonly Image? _headerLit;
    private readonly RectTransform? _titleRect;
    private readonly TextMeshProUGUI? _headerTitle;
    private readonly RectTransform? _tipRect;
    private readonly TextMeshProUGUI? _tipLabel;
    private readonly RectTransform? _dividerRect;
    private readonly RectTransform? _pingRowRoot;
    private readonly RectTransform? _pingLabelRect;
    private readonly TextMeshProUGUI? _pingLabel;
    private readonly TextMeshProUGUI? _pingNum;
    private readonly TextMeshProUGUI? _pingUnit;
    private readonly RectTransform? _nodeRowRoot;
    private readonly RectTransform? _nodeLabelRect;
    private readonly TextMeshProUGUI? _nodeLabel;
    private readonly TextMeshProUGUI? _nodeCity;
    private readonly TextMeshProUGUI? _nodeCode;

    private float Dp(float value) => value * _scale;

    public NetworkLatencyPopoverWidget(
        RectTransform visual,
        RectTransform root,
        NetworkLatencySignalSet signals,
        float scale,
        float titleSize,
        float captionSize,
        float labelSize,
        float valueSize,
        Func<RectTransform, float, Color, bool, TextMeshProUGUI> createText,
        Action<TextMeshProUGUI, bool> wrap,
        Resolve resolve,
        Action<TextMeshProUGUI>? cover = null
    )
    {
        _scale = scale;
        _signals = signals;
        _resolve = resolve;
        _wrap = wrap;
        _cover = cover;
        _visualGroup = visual.gameObject.AddComponent<CanvasGroup>();
        _visualGroup.blocksRaycasts = false;
        _visualGroup.interactable = false;
        (_signalHalo, _signalTrack, _signalLit) = BuildSignalIcon(visual, includeHalo: true);
        _popoverRoot = root;
        var group = root.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;
        TextMeshProUGUI Text(RectTransform rect, float size, Color color, bool wrap = false) =>
            createText(rect, size, color, wrap);
        var iconSize = Dp(NetworkLatencyCardLayout.HeaderIconUnits);
        _headerIconRect = TouchScreen.Child(
            "HeaderSignal",
            _popoverRoot,
            new TouchRect(0f, 0f, iconSize, iconSize)
        );
        (_, _headerTrack, _headerLit) = BuildSignalIcon(_headerIconRect, includeHalo: false);

        _titleRect = TouchScreen.Child(
            "Title",
            _popoverRoot,
            new TouchRect(
                0f,
                0f,
                root.sizeDelta.x,
                Dp(NetworkLatencyCardLayout.HeaderLineHeightUnits)
            )
        );
        _headerTitle = Text(_titleRect, titleSize, InGameTheme.Ink, wrap: true);

        _tipRect = TouchScreen.Child(
            "Tip",
            _popoverRoot,
            new TouchRect(0f, 0f, root.sizeDelta.x, Dp(NetworkLatencyCardLayout.TipLineHeightUnits))
        );
        _tipLabel = Text(_tipRect, captionSize, InGameTheme.InkSoft, wrap: true);

        _dividerRect = TouchScreen.Child(
            "Divider",
            _popoverRoot,
            new TouchRect(0f, 0f, root.sizeDelta.x, Dp(1f))
        );
        UiKit.Fill(
            _dividerRect,
            InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.36f),
            blocksTouches: false
        );

        var rowH = Dp(NetworkLatencyCardLayout.RowHeightUnits);
        var labelW = Dp(54f);

        _pingRowRoot = TouchScreen.Child(
            "PingRow",
            _popoverRoot,
            new TouchRect(0f, 0f, root.sizeDelta.x, rowH)
        );
        _pingLabelRect = TouchScreen.Child(
            "Label",
            _pingRowRoot,
            new TouchRect(0f, 0f, labelW, rowH)
        );
        _pingLabel = Text(_pingLabelRect, labelSize, InGameTheme.InkMuted);

        var pingUnitRect = CreateTopRightAnchorRect("Unit", _pingRowRoot, Dp(32f), rowH);
        _pingUnit = Text(pingUnitRect, captionSize, InGameTheme.InkMuted);
        _pingUnit.alignment = TextAlignmentOptions.MidlineRight;
        _pingUnit.overflowMode = TextOverflowModes.Overflow;

        var pingNumRect = CreateTopRightAnchorRect("Value", _pingRowRoot, Dp(96f), rowH);
        _pingNum = Text(pingNumRect, valueSize, InGameTheme.Ink, wrap: true);
        _pingNum.alignment = TextAlignmentOptions.MidlineRight;

        _nodeRowRoot = TouchScreen.Child(
            "NodeRow",
            _popoverRoot,
            new TouchRect(0f, 0f, root.sizeDelta.x, rowH)
        );
        _nodeLabelRect = TouchScreen.Child(
            "Label",
            _nodeRowRoot,
            new TouchRect(0f, 0f, labelW, rowH)
        );
        _nodeLabel = Text(_nodeLabelRect, labelSize, InGameTheme.InkMuted);

        var nodeCodeRect = CreateTopRightAnchorRect("Code", _nodeRowRoot, Dp(50f), rowH);
        _nodeCode = Text(nodeCodeRect, captionSize, InGameTheme.InkMuted);
        _nodeCode.alignment = TextAlignmentOptions.MidlineRight;
        _nodeCode.overflowMode = TextOverflowModes.Overflow;

        var nodeCityRect = CreateTopRightAnchorRect("City", _nodeRowRoot, Dp(96f), rowH);
        _nodeCity = Text(nodeCityRect, valueSize, InGameTheme.Ink, wrap: true);
        _nodeCity.alignment = TextAlignmentOptions.MidlineRight;
    }

    public void UpdateDisplay(NetworkLatencyPingScheduler scheduler)
    {
        if (_headerTitle?.font is { } headerFont)
        {
            var fallbackCount = headerFont.fallbackFontAssetTable?.Count ?? 0;
            if (_headerFallbackCount >= 0 && fallbackCount != _headerFallbackCount)
                scheduler.InvalidateDisplay();
            _headerFallbackCount = fallbackCount;
        }

        var lang = L.CurrentLanguageCode;
        var mode = L.CurrentMode;
        if (scheduler.ShouldRender(lang, mode, out var nowUtc))
            RenderContent(scheduler.Snapshot, nowUtc, lang, mode);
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
            halo: null,
            _headerTrack!,
            _headerLit!,
            pop.HeaderLitBars,
            pop.HeaderTier,
            isPopover: true
        );
        _headerTitle.text = pop.Title;
        _headerTitle.color = PopoverTierColorFor(pop.HeaderTier);
        _cover?.Invoke(_headerTitle);

        var hasTip = !string.IsNullOrEmpty(pop.Tip);
        _tipLabel.gameObject.SetActive(hasTip);
        if (hasTip)
        {
            _tipLabel.text = pop.Tip!;
            _cover?.Invoke(_tipLabel);
        }
        else
        {
            _tipLabel.text = string.Empty;
        }

        _pingLabel.text = pop.PingLabel;
        _cover?.Invoke(_pingLabel);
        _nodeLabel.text = pop.NodeLabel;
        _cover?.Invoke(_nodeLabel);

        var hasPingFailure = !string.IsNullOrEmpty(pop.PingFailureText);
        var hasPingUnit = !hasPingFailure && !string.IsNullOrEmpty(pop.PingUnitText);
        var pingPrimaryText = hasPingFailure ? pop.PingFailureText! : pop.PingNumberText;
        if (hasPingFailure)
        {
            _pingNum.text = pingPrimaryText;
            _cover?.Invoke(_pingNum);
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
            _cover?.Invoke(_nodeCity);
        }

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
            pingValueW = numW + Dp(NetworkLatencyCardLayout.PingUnitGapUnits) + unitW;
        }
        else
        {
            pingValueW = _pingNum.GetPreferredValues(pingPrimaryText).x;
        }

        var nodeLabelW = _nodeLabel.GetPreferredValues(pop.NodeLabel).x;
        var nodeCityW = _nodeCity.GetPreferredValues(nodePrimaryText).x;
        var codeW = codeText.Length > 0 ? _nodeCode.GetPreferredValues(codeText).x : 0f;

        (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) Measure(float availableWidth)
        {
            var plan = NetworkLatencyCardLayout.ComputeWidth(
                scale: _scale,
                availableWidth: availableWidth,
                hasTip: hasTip,
                titleSingleLineWidth: titlePrefW,
                tipSingleLineWidth: tipPrefW,
                pingLabelWidth: pingLabelW,
                pingValueWidth: pingValueW,
                nodeLabelWidth: nodeLabelW,
                nodeCitySingleLineWidth: nodeCityW,
                nodeCodeWidth: codeW,
                hasPingUnit: hasPingUnit,
                hasExplicitTitleBreak: NetworkLatencyCardLayout.ContainsExplicitLineBreak(
                    pop.Title
                ),
                hasExplicitTipBreak: hasTip
                    && NetworkLatencyCardLayout.ContainsExplicitLineBreak(pop.Tip)
            );

            _wrap(_headerTitle, true);
            if (hasTip)
                _wrap(_tipLabel, true);
            _wrap(_pingNum, plan.NeedsPingValueWrap);
            _wrap(_nodeCity, true);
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
                scale: _scale,
                hasTip: hasTip,
                measuredTitleHeight: measuredTitleH,
                measuredTipHeight: measuredTipH,
                measuredPingValueHeight: measuredPingH,
                measuredNodeCityHeight: measuredCityH,
                measuredNodeCodeHeight: measuredCodeH
            );

            return (plan, geo);
        }

        var (plan, geo) = _resolve(Measure);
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

        var pad4 = Dp(4f);
        if (hasPingFailure)
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.Failure;
            _wrap(_pingNum, plan.NeedsPingValueWrap);
            _pingNum.overflowMode = TextOverflowModes.Overflow;
            _pingNum.alignment = plan.NeedsPingValueWrap
                ? TextAlignmentOptions.TopRight
                : TextAlignmentOptions.MidlineRight;
            _cover?.Invoke(_pingNum);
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
            _wrap(_pingNum, false);
            _pingNum.overflowMode = TextOverflowModes.Ellipsis;
            _pingNum.alignment = TextAlignmentOptions.MidlineRight;
            var numAvail = Math.Max(Dp(16f), geo.PingValueMaxWidth - unitW - geo.PingUnitGap);
            _pingNum.rectTransform.sizeDelta = new Vector2(numAvail, geo.PingRowHeight);
            _pingNum.rectTransform.anchoredPosition = new Vector2(-(unitW + geo.PingUnitGap), 0f);
        }
        else
        {
            _pingUnit.gameObject.SetActive(false);
            _pingNum.text = pingPrimaryText;
            _pingNum.color = InGameTheme.InkMuted;
            _wrap(_pingNum, false);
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
        _wrap(_nodeCity, true);
        _nodeCity.overflowMode = TextOverflowModes.Overflow;
        if (hasCity)
            _cover?.Invoke(_nodeCity);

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
        var rect = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var image = UiKit.Fill(rect, Color.white, blocksTouches: false);
        image.sprite = sprite;
        image.preserveAspect = true;
        return image;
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

    private static Color PopoverTierColorFor(NetworkLatencyTier tier) =>
        tier switch
        {
            NetworkLatencyTier.Good => InGameTheme.Ink,
            NetworkLatencyTier.Slow => InGameTheme.Warning,
            NetworkLatencyTier.Bad or NetworkLatencyTier.Error => InGameTheme.Failure,
            _ => InGameTheme.InkMuted,
        };
}
