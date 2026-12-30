using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.HistoryPanel.Ui;
using BazaarPlusPlus.Game.LiveBuildPanel;
using BazaarPlusPlus.Game.LiveBuildPanel.Data;
using BazaarPlusPlus.Game.LiveBuildPanel.Ui;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.LiveBuild;

// Rented card canvases bypass RectMask2D, so opaque bands hide cards past the scroll edges.
internal sealed class TouchLiveBuildView
{
    private static readonly BppItemBoardId[] SelectableBoards =
    [
        BppItemBoardId.LiveBoard,
        BppItemBoardId.LiveStash,
        BppItemBoardId.LiveShop,
    ];

    private readonly NativeSkin _skin = new();
    private readonly TouchPlates? _artwork;
    private readonly GameObject _root;
    private readonly LiveBuildTouchLayout _layout;
    private readonly Dictionary<BppItemBoardId, Row> _rows = new();
    private readonly ScrollRect _scroll;
    private readonly RectTransform _content;
    private readonly TextMeshProUGUI _pager;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Image _includeTinyBackground;
    private readonly TextMeshProUGUI _includeTinyLabel;
    private readonly TextMeshProUGUI _refreshLabel;
    private readonly Button _refresh;
    private readonly TextMeshProUGUI _corpus;
    private readonly TextMeshProUGUI? _hero;
    private readonly (BppItemBoardId Id, Image Background, TextMeshProUGUI Label)[] _boardTabs =
        new (BppItemBoardId, Image, TextMeshProUGUI)[SelectableBoards.Length];
    private readonly TextMeshProUGUI _sponsorLabel;
    private readonly GameObject _metrics;
    private readonly (TextMeshProUGUI Label, TextMeshProUGUI Value)[] _metricCells;
    private readonly GameObject _corpusDetailRoot;
    private readonly InspectionText _corpusDetail;
    private bool _showCorpusDetail;
    private bool _hasRecommendation;

    public TouchLiveBuildView(
        Transform parent,
        TMP_FontAsset font,
        LiveBuildTouchLayout layout,
        TouchLiveBuildPanel.Commands commands
    )
    {
        _layout = layout;
        _artwork = TouchPlates.TryLoad();
        var root = UiKit.Rect(
            "LiveBuild",
            parent,
            Vector2.zero,
            Vector2.one,
            Vector2.zero,
            Vector2.zero
        );
        try
        {
            var background = UiKit.PanelColor;
            background.a = 1f;
            UiKit.Fill(root, background);
            _root = root.gameObject;
            _skin.Frame(
                TouchScreen.Child("Sheet", root, layout.Sheet),
                InGameTheme.Backdrop,
                borderOnly: true
            );
            var metrics = layout.Metrics;

            var scrollArea = TouchScreen.Child("List", root, layout.Scroll);
            (_scroll, _content) = UiKit.VerticalScroll(scrollArea);
            _content.sizeDelta = new Vector2(0f, layout.ScrollContentHeight);
            _scroll.enabled = layout.Stacked;
            foreach (
                var id in new[]
                {
                    BppItemBoardId.LiveBoard,
                    BppItemBoardId.LiveStash,
                    BppItemBoardId.LiveShop,
                }
            )
            {
                var group = UiKit.Rect(
                    id.ToString(),
                    _content,
                    Vector2.zero,
                    Vector2.one,
                    Vector2.zero,
                    Vector2.zero
                );
                var row = CreateRow(
                    group,
                    group,
                    font,
                    id,
                    layout.ScrollRowTitle(0),
                    layout.ScrollRowBoard(0),
                    commands
                );
                row.Title.gameObject.SetActive(false);
                row.Group = group.gameObject;
                _rows[id] = row;
            }
            Band(root, background, new TouchRect(0f, 0f, metrics.CanvasWidth, layout.Scroll.Top));
            Band(
                root,
                background,
                new TouchRect(
                    0f,
                    layout.Scroll.Bottom,
                    metrics.CanvasWidth,
                    Math.Max(0f, metrics.CanvasHeight - layout.Scroll.Bottom)
                )
            );

            var scrolled = layout.Stacked ? _content : root;
            for (var index = 0; index < SelectableBoards.Length; index++)
            {
                var id = SelectableBoards[index];
                var tab = _skin.Button(
                    TouchScreen.Child($"BoardTab_{id}", scrolled, layout.BoardTab(index)),
                    font,
                    "",
                    layout.ButtonFont,
                    layout.LabelInset,
                    () =>
                        UiActions.Run(
                            $"live_build.select_board.{id}",
                            () => commands.SelectBoard(id)
                        )
                );
                var label = tab.Label;
                MobilePlatform.Port.SetWordWrapping(label, false);
                label.enableAutoSizing = true;
                label.fontSizeMin = layout.BodyFont;
                label.fontSizeMax = layout.ButtonFont;
                label.overflowMode = TextOverflowModes.Ellipsis;
                ApplyHeaderArt(tab.Background, selected: false);
                _boardTabs[index] = (id, tab.Background, label);
            }
            _rows[BppItemBoardId.FinalBuild] = CreateRow(
                root,
                scrolled,
                font,
                BppItemBoardId.FinalBuild,
                layout.PinnedTitleText,
                layout.PinnedBoard,
                commands
            );
            _previous = PagerButton(
                root,
                font,
                layout.Previous,
                layout.LabelInset,
                "<",
                "previous",
                commands.Previous
            );
            _next = PagerButton(
                root,
                font,
                layout.Next,
                layout.LabelInset,
                ">",
                "next",
                commands.Next
            );
            var includeTiny = _skin.Button(
                TouchScreen.Child("IncludeTiny", root, layout.IncludeTiny),
                font,
                "",
                layout.ButtonFont,
                layout.LabelInset,
                () => UiActions.Run("live_build.include_tiny", commands.ToggleIncludeTiny)
            );
            _includeTinyBackground = includeTiny.Background;
            _includeTinyLabel = includeTiny.Label;
            ApplyHeaderArt(_includeTinyBackground);
            _pager = Label(
                root,
                font,
                "Pager",
                layout.Pager,
                layout.TitleFont,
                TextAlignmentOptions.Center
            );

            var closeRect = TouchScreen.Child("Close", root, layout.Close);
            var closeButton = _skin.Button(
                closeRect,
                font,
                UiKit.CloseGlyph,
                layout.TitleFont,
                layout.LabelInset,
                () => UiActions.Run("live_build.close", () => commands.Close("close_button"))
            );
            ApplyHeaderArt(closeButton.Background);

            var refresh = TouchScreen.Child("Refresh", scrolled, layout.Refresh);
            var refreshButton = _skin.Button(
                refresh,
                font,
                "",
                layout.ButtonFont,
                layout.LabelInset,
                () => UiActions.Run("live_build.refresh", commands.Refresh)
            );
            _refresh = refreshButton.Button;
            _refreshLabel = refreshButton.Label;
            ApplyHeaderArt(refreshButton.Background);

            var corpus = TouchScreen.Child("CorpusStatus", scrolled, layout.Corpus);
            var statusHit = UiKit.HitArea(corpus);
            var statusButton = corpus.gameObject.AddComponent<Button>();
            statusButton.targetGraphic = statusHit;
            statusButton.transition = Selectable.Transition.None;
            UiActions.OnTap(statusButton, "live_build.corpus", ToggleCorpusDetail);
            _corpus = UiKit.Text(
                UiKit.Rect(
                    "Status",
                    corpus,
                    Vector2.zero,
                    Vector2.one,
                    new(layout.LabelInset, 0f),
                    new(-layout.LabelInset, 0f)
                ),
                font,
                "",
                layout.BodyFont,
                TextAlignmentOptions.Center,
                UiKit.MutedTextColor
            );
            MobilePlatform.Port.SetWordWrapping(_corpus, false);
            _corpus.overflowMode = TextOverflowModes.Ellipsis;
            if (layout.Stacked)
            {
                _hero = Label(
                    scrolled,
                    font,
                    "Hero",
                    layout.Hero,
                    layout.RowTitleFont,
                    TextAlignmentOptions.MidlineLeft
                );
                _hero.overflowMode = TextOverflowModes.Ellipsis;
            }

            var metricsRoot = TouchScreen.Child("Metrics", scrolled, layout.Info);
            _metrics = metricsRoot.gameObject;
            _metricCells = new (TextMeshProUGUI, TextMeshProUGUI)[LiveBuildTouchLayout.MetricCount];
            for (var index = 0; index < _metricCells.Length; index++)
            {
                var cellArea = layout.MetricCell(index);
                var cell = TouchScreen.Child(
                    $"Metric{index}",
                    metricsRoot,
                    new TouchRect(
                        cellArea.Left - layout.Info.Left,
                        cellArea.Top - layout.Info.Top,
                        cellArea.Width,
                        cellArea.Height
                    )
                );
                var inset = layout.Gap;
                var label = UiKit.Text(
                    UiKit.Rect(
                        "Label",
                        cell,
                        new(0f, 0.5f),
                        new(1f, 1f),
                        new(inset, 0f),
                        new(-inset, 0f)
                    ),
                    font,
                    "",
                    layout.BodyFont,
                    TextAlignmentOptions.BottomLeft,
                    UiKit.MutedTextColor
                );
                MobilePlatform.Port.SetWordWrapping(label, false);
                label.overflowMode = TextOverflowModes.Ellipsis;
                var value = UiKit.Text(
                    UiKit.Rect(
                        "Value",
                        cell,
                        new(0f, 0f),
                        new(1f, 0.5f),
                        new(inset, 0f),
                        new(-inset, 0f)
                    ),
                    font,
                    "",
                    layout.ValueFont,
                    TextAlignmentOptions.TopLeft,
                    UiKit.TextColor
                );
                MobilePlatform.Port.SetWordWrapping(value, false);
                value.enableAutoSizing = true;
                value.fontSizeMin = layout.BodyFont;
                value.fontSizeMax = layout.ValueFont;
                value.overflowMode = TextOverflowModes.Ellipsis;
                _metricCells[index] = (label, value);
            }
            var detail = TouchScreen.Child("CorpusDetail", scrolled, layout.Info);
            _skin.Frame(detail);
            _corpusDetail = new InspectionText(
                UiKit.Rect(
                    "Text",
                    detail,
                    Vector2.zero,
                    Vector2.one,
                    new(layout.Gap, layout.Gap),
                    new(-layout.Gap, -layout.Gap)
                ),
                font,
                layout.BodyFont,
                UiKit.TextColor
            );
            _corpusDetailRoot = detail.gameObject;

            var sponsor = TouchScreen.Child("Sponsor", scrolled, layout.Sponsor);
            var sponsorButton = _skin.Button(
                sponsor,
                font,
                "",
                layout.ButtonFont,
                layout.LabelInset,
                () =>
                    UiActions.Run(
                        "live_build.sponsor",
                        () =>
                            Application.OpenURL(
                                BPPSupporterLinks.ResolveSponsorUrl(L.CurrentLanguageCode)
                            )
                    )
            );
            _sponsorLabel = sponsorButton.Label;
            ApplyHeaderArt(sponsorButton.Background);

            MobilePlatform.Port.SetWordWrapping(_sponsorLabel, false);
            _sponsorLabel.enableAutoSizing = true;
            _sponsorLabel.fontSizeMin = layout.BodyFont;
            _sponsorLabel.fontSizeMax = layout.ButtonFont;
            _sponsorLabel.overflowMode = TextOverflowModes.Ellipsis;

            Inspection = new TouchLiveBuildInspection(root, font, layout, _skin);
            _root.SetActive(false);
        }
        catch
        {
            _artwork?.Dispose();
            UnityEngine.Object.Destroy(root.gameObject);
            throw;
        }
    }

    public bool NeedsSkinRefresh => _skin.NeedsRefresh;

    public LiveBuildTouchLayout Layout => _layout;

    public TouchLiveBuildInspection Inspection { get; }

    public bool IsVisible => _root.activeSelf;

    public int Leases => _rows.Values.Sum(row => row.Board.Leases) + Inspection.Leases;

    public bool SettingUp
    {
        get
        {
            foreach (var row in _rows.Values)
                if (row.Board.Status().Pending > 0)
                    return true;
            return Inspection.SettingUp;
        }
    }

    public void SetVisible(bool visible)
    {
        if (visible)
        {
            _showCorpusDetail = false;
            _scroll.StopMovement();
            _content.anchoredPosition = Vector2.zero;
            _root.transform.SetAsLastSibling();
        }
        _root.SetActive(visible);
    }

    public float ScrollOffset => _content.anchoredPosition.y;

    public float ScrollMax => Math.Max(0f, _layout.ScrollContentHeight - _layout.Scroll.Height);

    public bool ScrollSettled => _scroll.velocity.sqrMagnitude < 1f;

    public void Refresh(LiveBuildPanelSnapshot snapshot, bool boards, BppItemBoardId selectedBoard)
    {
        _includeTinyLabel.text = LiveBuildPanelText.IncludeTiny();
        ApplyHeaderArt(_includeTinyBackground, snapshot.IncludeTiny);
        _refreshLabel.text = snapshot.FinalBuildRefreshButtonEnabled
            ? T("Update", "更新")
            : T("Updating…", "更新中…");
        _refresh.interactable = snapshot.FinalBuildRefreshButtonEnabled;
        var summary = snapshot.CorpusState == LiveBuildCorpusState.Summary;
        _corpus.text =
            summary ? T("Library ready", "阵容库已就绪")
            : snapshot.CorpusStatusSeverity == LiveBuildRefreshSeverity.Failure
                ? T("Update failed", "更新失败")
            : snapshot.CorpusStatusSeverity == LiveBuildRefreshSeverity.Pending
                ? T("Loading…", "加载中…")
            : snapshot.CorpusStatusText;
        _corpus.color = summary ? UiKit.MutedTextColor : StatusColor(snapshot.CorpusStatusSeverity);
        _corpusDetail.Set(
            string.Join(
                "\n",
                snapshot.CorpusDetailLines.Prepend(LiveBuildPanelText.CorpusLibrary())
            )
        );
        _pager.text = snapshot.PagerText;
        _previous.interactable = _next.interactable = snapshot.CanBrowse;
        var heroName = snapshot.Hero is { } hero
            ? MobilePlatform.Port.HeroName(hero)
            : string.Empty;
        if (_hero != null)
            _hero.text = heroName;
        _hasRecommendation = snapshot.MatchesState == LiveBuildMatchesState.HasRecommendation;
        var language = L.CurrentLanguageCode;
        var credit = BPPSupporterAttribution.FormatRichLine(
            snapshot.Supporters.Take(1).ToArray(),
            language
        );
        _sponsorLabel.text = string.IsNullOrEmpty(credit)
            ? BPPSupporterAttributionText.FormatSponsorAction(language)
            : credit;
        MobilePlatform.Port.CoverText(_sponsorLabel);
        for (var cell = 0; cell < snapshot.Metrics.Count; cell++)
            SetMetric(cell, snapshot.Metrics[cell].Label, snapshot.Metrics[cell].Value);
        ShowInfo();
        foreach (var tab in _boardTabs)
        {
            var count = tab.Id switch
            {
                BppItemBoardId.LiveStash => snapshot.Stash.Cards.Count,
                BppItemBoardId.LiveShop => snapshot.Shop.Cards.Count,
                _ => snapshot.Board.Cards.Count,
            };
            tab.Label.text = LiveBuildPanelText.TouchBoardTab(tab.Id, count);
            var selected = tab.Id == selectedBoard;
            ApplyHeaderArt(tab.Background, selected: selected);
            tab.Label.color = selected || count > 0 ? UiKit.TextColor : UiKit.MutedTextColor;
        }
        foreach (var model in snapshot.Rows)
        {
            if (!_rows.TryGetValue(model.Board.Id, out var row))
                continue;
            var visible =
                model.Board.Id == BppItemBoardId.FinalBuild || model.Board.Id == selectedBoard;
            row.Group?.SetActive(visible);
            if (!visible)
            {
                row.Board.ReturnAll();
                continue;
            }
            row.Title.text =
                model.Board.Id == BppItemBoardId.FinalBuild
                && !_layout.Stacked
                && heroName.Length > 0
                    ? $"{heroName} · {model.Title}"
                    : model.Title;
            row.EmptyText =
                model.Board.Id == BppItemBoardId.FinalBuild
                    ? snapshot.MatchesGuidance
                    : model.EmptyText;
            row.CardCount = model.Board.Cards.Count;
            if (boards)
                row.Board.Render(
                    model.Board,
                    model.CanToggleCandidates,
                    snapshot.CandidateTemplateIds,
                    model.CanToggleCandidates
                        ? LiveBuildPanelText.CandidateTouchTag()
                        : LiveBuildPanelText.MatchTag(),
                    _layout
                );
        }
        UpdateBoardStatus();
    }

    public void Tick() => UpdateBoardStatus();

    public int ReturnAll(string reason)
    {
        Inspection.Close(reason);
        return _rows.Values.Sum(row => row.Board.ReturnAll());
    }

    public void Destroy()
    {
        ReturnAll("rebuilt");
        _artwork?.Dispose();
        UnityEngine.Object.Destroy(_root);
    }

    private static string T(string english, string chinese) =>
        L.Resolve(new LocalizedTextSet(english, chinese));

    private void ToggleCorpusDetail()
    {
        _showCorpusDetail = !_showCorpusDetail;
        ShowInfo();
    }

    private void ShowInfo()
    {
        _corpusDetailRoot.SetActive(_showCorpusDetail);
        _metrics.SetActive(!_showCorpusDetail && _hasRecommendation);
    }

    private void SetMetric(int index, string label, string value)
    {
        _metricCells[index].Label.text = label;
        _metricCells[index].Value.text = value;
    }

    private void UpdateBoardStatus()
    {
        foreach (var row in _rows.Values)
        {
            var (pending, failed) = row.Board.Status();
            var text =
                pending > 0 ? LiveBuildPanelText.LoadingBoard()
                : failed > 0 ? LiveBuildPanelText.BoardFailed()
                : row.CardCount == 0 ? row.EmptyText
                : string.Empty;
            // Compared with what was last written, not read back through the IL2CPP getter.
            if (string.Equals(row.LastStatus, text, StringComparison.Ordinal))
                continue;
            row.LastStatus = text;
            row.Status.text = text;
        }
    }

    private Row CreateRow(
        RectTransform titleParent,
        RectTransform boardParent,
        TMP_FontAsset font,
        BppItemBoardId id,
        TouchRect titleArea,
        TouchRect boardArea,
        TouchLiveBuildPanel.Commands commands
    )
    {
        var title = Label(
            titleParent,
            font,
            $"{id}Title",
            titleArea,
            _layout.RowTitleFont,
            TextAlignmentOptions.MidlineLeft
        );
        title.overflowMode = TextOverflowModes.Ellipsis;
        var frame = TouchScreen.Child($"{id}BoardFrame", boardParent, boardArea);
        _skin.Frame(frame);
        var region = UiKit.Rect(
            $"{id}Board",
            frame,
            Vector2.zero,
            Vector2.one,
            Vector2.one * _layout.Gap,
            Vector2.one * -_layout.Gap
        );

        var status = UiKit.Text(
            UiKit.Rect("Status", region, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
            font,
            "",
            _layout.BodyFont,
            TextAlignmentOptions.Center,
            UiKit.MutedTextColor
        );
        var board = new TouchLiveBuildBoard(
            region,
            font,
            _skin,
            (card, selectable) =>
            {
                if (selectable)
                    commands.Toggle(card.TemplateId);
                else
                    Inspection.Open(card, id.ToString());
            }
        );
        return new Row(title, status, board);
    }

    private Button PagerButton(
        RectTransform root,
        TMP_FontAsset font,
        TouchRect area,
        float labelInset,
        string text,
        string control,
        Action onTap
    )
    {
        var rect = TouchScreen.Child(control, root, area);
        var result = _skin.Button(
            rect,
            font,
            text,
            Math.Min(area.Height * 0.5f, _layout.Metrics.Sp(32f)),
            labelInset,
            () => UiActions.Run($"live_build.{control}", onTap)
        );
        ApplyHeaderArt(result.Background);
        return result.Button;
    }

    private void ApplyHeaderArt(Image background, bool selected = false)
    {
        var sprite = selected
            ? _artwork?.HeaderSelected ?? _artwork?.HeaderNormal
            : _artwork?.HeaderNormal;
        background.sprite = sprite;
        background.type = Image.Type.Sliced;
        background.pixelsPerUnitMultiplier = HistoryHeaderArtwork.TouchMultiplier(_layout.Metrics);
        background.color =
            sprite != null ? Color.white
            : selected ? UiKit.ActiveColor
            : UiKit.ButtonColor;
    }

    private static TextMeshProUGUI Label(
        RectTransform parent,
        TMP_FontAsset font,
        string name,
        TouchRect area,
        float size,
        TextAlignmentOptions alignment
    ) =>
        UiKit.Text(
            TouchScreen.Child(name, parent, area),
            font,
            "",
            size,
            alignment,
            UiKit.TextColor
        );

    private static void Band(RectTransform root, Color color, TouchRect area)
    {
        if (area.Height <= 0f)
            return;
        UiKit.Fill(TouchScreen.Child("ListEdge", root, area), color);
    }

    private static Color StatusColor(LiveBuildRefreshSeverity severity) =>
        severity switch
        {
            LiveBuildRefreshSeverity.Failure => InGameTheme.Warning,
            LiveBuildRefreshSeverity.Success => InGameTheme.Success,
            LiveBuildRefreshSeverity.Pending => InGameTheme.Pending,
            _ => UiKit.MutedTextColor,
        };

    private sealed class Row(
        TextMeshProUGUI title,
        TextMeshProUGUI status,
        TouchLiveBuildBoard board
    )
    {
        public GameObject? Group { get; set; }

        public TextMeshProUGUI Title { get; } = title;

        public TextMeshProUGUI Status { get; } = status;

        public TouchLiveBuildBoard Board { get; } = board;

        public string EmptyText { get; set; } = string.Empty;

        public int CardCount { get; set; }

        public string LastStatus { get; set; } = string.Empty;
    }
}
