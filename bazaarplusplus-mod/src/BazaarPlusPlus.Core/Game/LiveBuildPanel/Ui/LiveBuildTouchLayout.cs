#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Ui;

namespace BazaarPlusPlus.Game.LiveBuildPanel.Ui;

// Dense screens scroll both boards so that sockets still meet the 48dp touch target floor.
public sealed class LiveBuildTouchLayout
{
    public const int BoardTabCount = 3;

    public const int SocketCount = 10;

    public const int ScrollRowCount = 1;

    public const int MetricCount = 4;

    private const float InfoDp = 96f;

    private const float FramedHeight =
        NativeCardPrefab.Height * NativeCardPrefab.FrameHeightOverSocket;

    private readonly float _listTop;

    private LiveBuildTouchLayout(TouchMetrics metrics)
    {
        Metrics = metrics;
        var chrome = TouchChrome.For(metrics);
        var padding = chrome.Padding;
        Gap = chrome.Gap;
        var target = chrome.Target;

        TitleFont = chrome.TitleFont;
        RowTitleFont = chrome.ButtonFont;
        ButtonFont = chrome.ButtonFont;
        BodyFont = chrome.BodyFont;
        ValueFont = metrics.Sp(16f);
        TagFont = chrome.BodyFont;
        NameFont = chrome.NameFont;
        LabelInset = chrome.LabelInset;

        Sheet = chrome.Sheet;
        var body = chrome.Body;

        RowTitleHeight = 0f;
        PinnedTitleHeight = target;
        TagHeight = metrics.Dp(22f);

        var sidebarWidth = Math.Min(metrics.Dp(240f), body.Width * 0.45f);
        var columnWidth = Math.Max(1f, body.Width - sidebarWidth - padding);
        var fixedHeight = PinnedTitleHeight + TagHeight * 2f + Gap * 7f;
        var heightScale = (body.Height - fixedHeight) / 2f / FramedHeight;
        var widthScale = (columnWidth - Gap * 2f) / (NativeCardPrefab.SocketWidth * SocketCount);
        var sideBySideScale = Math.Max(0.01f, Math.Min(widthScale, heightScale));
        var boardColumnHeight =
            PinnedTitleHeight
            + 2f * (FramedHeight * sideBySideScale + TagHeight + Gap * 2f)
            + Gap * 2f;
        // On squarer screens, side-by-side boards run out of width and leave unused height.
        var roomyScale = StackedScaleWithoutScrolling(metrics, body, target);
        Roomy = roomyScale > sideBySideScale * RoomyGain;
        Stacked =
            Roomy
            || NativeCardPrefab.SocketWidth * sideBySideScale < metrics.MinTarget - 0.01f
            || !SidebarHoldsTheMetrics(metrics, boardColumnHeight, sidebarWidth, target);

        if (!Stacked)
        {
            SetCardScale(sideBySideScale);
            BoardColumn = new TouchRect(body.Left, body.Top, columnWidth, body.Height);
            Sidebar = new TouchRect(
                BoardColumn.Right + padding,
                body.Top,
                body.Right - BoardColumn.Right - padding,
                body.Height
            );
            PinnedTitle = new TouchRect(BoardColumn.Left, body.Top, columnWidth, PinnedTitleHeight);
            var spare = Math.Max(0f, body.Height - boardColumnHeight);
            PinnedBoard = new TouchRect(
                BoardColumn.Left,
                PinnedTitle.Bottom + Gap + spare / 3f,
                columnWidth,
                CardHeight + TagHeight + Gap * 2f
            );
            Close = chrome.CloseAt(Sidebar);
            var libraryTop = Close.Bottom + Gap;
            var actionHeight =
                (body.Bottom - libraryTop - metrics.Dp(InfoDp) - target - Gap * 3f) / 2f;
            LayOverview(chrome, Sidebar, libraryTop);
            Next = PagerFrom(
                Sidebar.Right,
                Info.Bottom + Gap,
                metrics,
                actionHeight,
                out var pager,
                out var previous,
                Sidebar.Width
            );
            Pager = pager;
            Previous = previous;
            var scrollTop = PinnedBoard.Bottom + Gap;
            Scroll = new TouchRect(
                BoardColumn.Left,
                scrollTop,
                columnWidth,
                Math.Max(0f, body.Bottom - scrollTop)
            );
            ScrollRowHeight = RowTitleHeight + CardHeight + TagHeight + Gap * 2f;
            _listTop = Math.Max(0f, Scroll.Height - ScrollRowHeight);
            ScrollContentHeight = Scroll.Height;
        }
        else
        {
            RowTitleHeight = target;
            BoardColumn = body;
            PinnedTitle = new TouchRect(body.Left, body.Top, body.Width, PinnedTitleHeight);
            Close = chrome.CloseAt(body);
            Next = PagerFrom(
                Close.Left - Gap,
                PinnedTitle.Top,
                metrics,
                target,
                out var pager,
                out var previous
            );
            Pager = pager;
            Previous = previous;
            var scrollTop = PinnedTitle.Bottom + Gap;
            Scroll = new TouchRect(
                body.Left,
                scrollTop,
                body.Width,
                Math.Max(0f, body.Bottom - scrollTop)
            );
            var stackedWidthScale =
                (body.Width - Gap * 2f) / (NativeCardPrefab.SocketWidth * SocketCount);
            var rowScale =
                Math.Max(0f, Scroll.Height - RowTitleHeight - TagHeight - Gap * 2f) / FramedHeight;
            SetCardScale(
                Math.Max(0.01f, Roomy ? roomyScale : Math.Min(stackedWidthScale, rowScale))
            );
            PinnedBoard = new TouchRect(0f, 0f, body.Width, CardHeight + TagHeight + Gap * 2f);
            _listTop = PinnedBoard.Bottom + Gap;
            ScrollRowHeight = RowTitleHeight + CardHeight + TagHeight + Gap * 2f;
            var overviewTop = _listTop + ScrollRowCount * (ScrollRowHeight + Gap);
            var overview = new TouchRect(0f, overviewTop, body.Width, 0f);
            var bottom = LayOverview(chrome, overview, overviewTop);
            Sidebar = new TouchRect(0f, overviewTop, body.Width, bottom - overviewTop);
            ScrollContentHeight = bottom;
        }

        BoardSelector = Stacked
            ? new TouchRect(
                0f,
                _listTop,
                Math.Min(
                    body.Width,
                    metrics.Target(112f) * BoardTabCount + Gap * (BoardTabCount - 1)
                ),
                target
            )
            : new TouchRect(Sidebar.Left, Next.Bottom + Gap, Sidebar.Width, Next.Height);

        var titleRight = Stacked ? Previous.Left - Gap : PinnedTitle.Right;
        IncludeTiny = new TouchRect(
            titleRight - metrics.Target(144f),
            PinnedTitle.Top,
            metrics.Target(144f),
            target
        );
        PinnedTitleText = new TouchRect(
            PinnedTitle.Left,
            PinnedTitle.Top,
            Math.Max(0f, IncludeTiny.Left - Gap - PinnedTitle.Left),
            target
        );

        _inspect = chrome.Inspect();
        InspectCardArea = _inspect.CardArea;
        InspectInfo = _inspect.Info;
        InspectClose = _inspect.Close;
        InspectName = _inspect.Name;
        InspectDetail = _inspect.Detail;
    }

    private void SetCardScale(float scale)
    {
        CardScale = scale;
        SocketWidth = NativeCardPrefab.SocketWidth * scale;
        CardHeight = FramedHeight * scale;
        CarpetWidth = SocketWidth * SocketCount;
    }

    private static TouchRect PagerFrom(
        float right,
        float top,
        TouchMetrics metrics,
        float target,
        out TouchRect pager,
        out TouchRect previous,
        float width = 0f
    )
    {
        var pagerButton = width > 0f ? (width - metrics.Dp(88f)) / 2f : metrics.Target(64f);
        var next = new TouchRect(right - pagerButton, top, pagerButton, target);
        pager = new TouchRect(next.Left - metrics.Dp(88f), top, metrics.Dp(88f), target);
        previous = new TouchRect(pager.Left - pagerButton, top, pagerButton, target);
        return next;
    }

    private float LayOverview(TouchChrome chrome, TouchRect area, float top)
    {
        var metrics = chrome.Metrics;
        var target = chrome.Target;
        Sponsor = !Stacked
            ? chrome.TitleBeside(area, Close)
            : new TouchRect(area.Left, top, area.Width, target);
        MetricColumns = TouchMetrics.ColumnCount(
            area.Width,
            metrics.Dp(110f),
            Gap,
            Stacked ? 4 : 2
        );
        var metricRows = (MetricCount + MetricColumns - 1) / MetricColumns;
        if (Stacked)
        {
            LayLibraryAction(area, Sponsor.Bottom + Gap, target);
            Hero = new TouchRect(area.Left, Corpus.Bottom + Gap, area.Width, metrics.Dp(28f));
            Info = new TouchRect(
                area.Left,
                Hero.Bottom + Gap,
                area.Width,
                Math.Max(metricRows * metrics.Dp(64f) + Gap * (metricRows - 1), metrics.Dp(120f))
            );
        }
        else
        {
            Hero = new TouchRect(area.Left, top, area.Width, 0f);
            LayLibraryAction(area, top, target);
            Info = new TouchRect(area.Left, Corpus.Bottom + Gap, area.Width, metrics.Dp(InfoDp));
        }
        MetricCellWidth = (Info.Width - Gap * (MetricColumns - 1)) / MetricColumns;
        MetricCellHeight = Math.Min(
            metrics.Dp(64f),
            (Info.Height - Gap * (metricRows - 1)) / metricRows
        );
        return Info.Bottom;
    }

    private void LayLibraryAction(TouchRect area, float top, float target)
    {
        var actionWidth = Metrics.Target(88f);
        Refresh = new TouchRect(area.Right - actionWidth, top, actionWidth, target);
        Corpus = new TouchRect(area.Left, top, area.Width - actionWidth - Gap, target);
    }

    private const float RoomyGain = 1.15f;

    private float StackedScaleWithoutScrolling(TouchMetrics metrics, TouchRect body, float target)
    {
        var columns = TouchMetrics.ColumnCount(body.Width, metrics.Dp(110f), Gap, 4);
        var rows = (MetricCount + columns - 1) / columns;
        var info = Math.Max(rows * metrics.Dp(64f) + Gap * (rows - 1), metrics.Dp(120f));
        var overview = target + Gap + target + Gap + metrics.Dp(28f) + Gap + info;
        var fixedHeight =
            PinnedTitleHeight
            + Gap
            + (TagHeight + Gap * 2f + Gap)
            + (target + TagHeight + Gap * 2f + Gap)
            + overview;
        var widthScale = (body.Width - Gap * 2f) / (NativeCardPrefab.SocketWidth * SocketCount);
        var heightScale = (body.Height - fixedHeight) / 2f / FramedHeight;
        return Math.Min(widthScale, heightScale);
    }

    private bool SidebarHoldsTheMetrics(
        TouchMetrics metrics,
        float height,
        float width,
        float target
    )
    {
        var columns = TouchMetrics.ColumnCount(width, metrics.Dp(110f), Gap, 2);
        var rows = (MetricCount + columns - 1) / columns;
        var info = rows * metrics.Dp(44f) + Gap * (rows - 1);
        return width >= metrics.MinTarget * BoardTabCount + Gap * (BoardTabCount - 1) - 0.01f
            && height >= target * 4f + Gap * 4f + info - 0.01f;
    }

    private readonly TouchInspectLayout _inspect;

    public static LiveBuildTouchLayout For(TouchMetrics metrics) => new(metrics);

    // When stacked, both boards and the overview use list-content coordinates.
    public bool Stacked { get; }

    public bool Roomy { get; }

    public TouchMetrics Metrics { get; }

    public float Gap { get; }

    public float TitleFont { get; }

    public float LabelInset { get; }

    public float RowTitleFont { get; }

    public float ButtonFont { get; }

    public float BodyFont { get; }

    public float ValueFont { get; }

    public float TagFont { get; }

    public float NameFont { get; }

    public TouchRect Sheet { get; }

    public TouchRect BoardColumn { get; }

    public TouchRect Sidebar { get; }

    public float RowTitleHeight { get; }

    public float PinnedTitleHeight { get; }

    public float TagHeight { get; }

    public float CardScale { get; private set; }

    public float SocketWidth { get; private set; }

    public float CardHeight { get; private set; }

    public float CarpetWidth { get; private set; }

    public TouchRect PinnedTitle { get; }

    public TouchRect PinnedTitleText { get; }

    public TouchRect IncludeTiny { get; }

    public TouchRect Previous { get; }

    public TouchRect Pager { get; }

    public TouchRect Next { get; }

    public TouchRect PinnedBoard { get; }

    public TouchRect Scroll { get; }

    public float ScrollRowHeight { get; }

    public float ScrollContentHeight { get; }

    public TouchRect Close { get; }

    // Coordinates are relative to the sheet, or to list content when stacked.
    public TouchRect BoardSelector { get; }

    public TouchRect BoardTab(int index)
    {
        var clamped = Math.Clamp(index, 0, BoardTabCount - 1);
        var width = (BoardSelector.Width - Gap * (BoardTabCount - 1)) / BoardTabCount;
        return new TouchRect(
            BoardSelector.Left + clamped * (width + Gap),
            BoardSelector.Top,
            width,
            BoardSelector.Height
        );
    }

    public TouchRect Refresh { get; private set; }

    public TouchRect Corpus { get; private set; }

    public TouchRect Hero { get; private set; }

    public TouchRect Info { get; private set; }

    public TouchRect Sponsor { get; private set; }

    public int MetricColumns { get; private set; }

    public float MetricCellWidth { get; private set; }

    public float MetricCellHeight { get; private set; }

    public TouchRect InspectCardArea { get; }

    public TouchRect InspectInfo { get; }

    public TouchRect InspectName { get; }

    public TouchRect InspectClose { get; }

    public TouchRect InspectDetail { get; }

    public TouchRect ScrollRowTitle(int row) =>
        new(0f, RowTop(row), BoardColumn.Width, RowTitleHeight);

    public TouchRect ScrollRowBoard(int row) =>
        new(0f, RowTop(row) + RowTitleHeight, BoardColumn.Width, CardHeight + TagHeight + Gap * 2f);

    public TouchRect MetricCell(int index)
    {
        var column = index % MetricColumns;
        var row = index / MetricColumns;
        return new TouchRect(
            Info.Left + column * (MetricCellWidth + Gap),
            Info.Top + row * (MetricCellHeight + Gap),
            MetricCellWidth,
            MetricCellHeight
        );
    }

    // Coordinates are relative to the board's top-left corner.
    public TouchRect CardRect(int socket, int span)
    {
        var clampedSpan = Math.Clamp(span, 1, SocketCount);
        var clampedSocket = Math.Clamp(socket, 0, SocketCount - clampedSpan);
        return new TouchRect(
            SocketWidth * clampedSocket,
            0f,
            SocketWidth * clampedSpan,
            CardHeight
        );
    }

    public TouchRect TagRect(int socket, int span)
    {
        var card = CardRect(socket, span);
        var width = Math.Min(card.Width, Math.Max(card.Width * 0.8f, Metrics.Dp(56f)));
        return new TouchRect(card.CenterX - width / 2f, card.Bottom, width, TagHeight);
    }

    public float InspectScale(int span)
    {
        var clampedSpan = Math.Clamp(span, 1, 3);
        return _inspect.Scale(NativeCardPrefab.SocketWidth * clampedSpan, FramedHeight);
    }

    private float RowTop(int row) =>
        _listTop + Math.Clamp(row, 0, ScrollRowCount - 1) * (ScrollRowHeight + Gap);
}
