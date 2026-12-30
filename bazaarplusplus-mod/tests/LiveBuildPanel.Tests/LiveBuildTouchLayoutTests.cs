using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.LiveBuildPanel;
using BazaarPlusPlus.Game.LiveBuildPanel.Ui;
using BazaarPlusPlus.Localization;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class LiveBuildTouchLayoutTests
{
    public LiveBuildTouchLayoutTests() =>
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    private const float Reference = 1080f;

    private static IEnumerable<(string Name, TouchMetrics Metrics)> Screens()
    {
        yield return ("2400x1080@420", Screen(2400f, 1080f, 420f));
        yield return ("2560x1600@420", Screen(2560f, 1600f, 420f));
        yield return ("1920x1080@420", Screen(1920f, 1080f, 420f));
        yield return ("2400x1080@420 cutout", Screen(2400f, 1080f, 420f, cutoutLeft: 110f));
        yield return ("2340x1080@440", Screen(2340f, 1080f, 440f));
        yield return ("2400x1080@480", Screen(2400f, 1080f, 480f));
        yield return ("2400x1080@560", Screen(2400f, 1080f, 560f));
        yield return ("2400x1080@640", Screen(2400f, 1080f, 640f));
        yield return ("2480x2248@420", Screen(2480f, 2248f, 420f));
    }

    private static TouchMetrics Screen(
        float width,
        float height,
        float dpi,
        float cutoutLeft = 0f
    ) =>
        TouchMetrics.From(
            width,
            height,
            dpi,
            Reference,
            cutoutLeft,
            0f,
            width - cutoutLeft,
            height
        );

    [Fact]
    public void MetricsScaleDpByDensityAndCanvasHeight()
    {
        var phone = Screen(2400f, 1080f, 420f);
        Near(2400f, phone.CanvasWidth, "A height-matched canvas keeps the aspect.");
        Near(2.625f, phone.UnitsPerDp, "420 dpi at the reference height is 2.625 units per dp.");
        Near(126f, phone.MinTarget, "48dp is 126 units on the 2400x1080 phone.");

        var tablet = Screen(2560f, 1600f, 420f);
        Near(1728f, tablet.CanvasWidth, "1600 pixels scale down to the reference height.");
        Near(2.625f * 1080f / 1600f, tablet.UnitsPerDp, "More pixels per unit shrink dp in units.");
    }

    [Fact]
    public void MetricsFallBackOnAnUnknownDensity()
    {
        var unknown = Screen(2400f, 1080f, 0f);
        Near(TouchMetrics.FallbackDpi / 160f, unknown.UnitsPerDp, "No dpi reads as the fallback.");
        var nan = Screen(2400f, 1080f, float.NaN);
        Near(TouchMetrics.FallbackDpi / 160f, nan.UnitsPerDp, "A NaN dpi reads as the fallback.");
    }

    [Fact]
    public void SafeAreaFlipsToTopDownCanvasUnits()
    {
        // Unity's safe area is bottom-up in pixels: a 100px bottom bar and a 64px top cutout.
        var metrics = TouchMetrics.From(2560f, 1600f, 420f, Reference, 80f, 100f, 2400f, 1436f);
        var scale = Reference / 1600f;
        Near(80f * scale, metrics.SafeArea.Left, "The left inset scales.");
        Near(64f * scale, metrics.SafeArea.Top, "The top inset is what the cutout covers.");
        Near(2400f * scale, metrics.SafeArea.Width, "The width scales.");
        Near(1436f * scale, metrics.SafeArea.Height, "The height scales.");

        var empty = TouchMetrics.From(2400f, 1080f, 420f, Reference, 0f, 0f, 0f, 0f);
        Check.Equal(
            new TouchRect(0f, 0f, 2400f, 1080f),
            empty.SafeArea,
            "No safe area is the whole screen."
        );
        var outside = TouchMetrics.From(2400f, 1080f, 420f, Reference, -50f, -50f, 3000f, 2000f);
        Check.Equal(
            new TouchRect(0f, 0f, 2400f, 1080f),
            outside.SafeArea,
            "A safe area past the screen is clamped to it."
        );
    }

    [Fact]
    public void ColumnCountStaysWithinBounds()
    {
        Check.Equal(2, TouchMetrics.ColumnCount(300f, 110f, 10f, 2), "Two fit and two is the cap.");
        Check.Equal(
            3,
            TouchMetrics.ColumnCount(350f, 110f, 10f, 4),
            "Three cells and two gaps fit."
        );
        Check.Equal(1, TouchMetrics.ColumnCount(50f, 110f, 10f, 4), "At least one column.");
        Check.Equal(4, TouchMetrics.ColumnCount(50f, 0f, 10f, 4), "No minimum takes the cap.");
    }

    [Fact]
    public void TextNeverFallsUnderTheBodyMinimum()
    {
        var metrics = Screen(2400f, 1080f, 420f);
        Near(metrics.Dp(12f), metrics.Sp(8f), "Sp clamps to the body minimum.");
        Near(metrics.Dp(48f), metrics.Target(20f), "A target clamps to 48dp.");
    }

    public static TheoryData<string> ScreenNames => new(Screens().Select(screen => screen.Name));

    [Theory]
    [MemberData(nameof(ScreenNames))]
    public void ChineseTinyFilterFitsOnOneLine(string name)
    {
        L.Install(() => "zh-Hans", () => BppChineseLocaleMode.Mainland);
        var layout = LiveBuildTouchLayout.For(
            Screens().Single(screen => screen.Name == name).Metrics
        );
        var textWidth = LiveBuildPanelText.IncludeTiny().Length * layout.ButtonFont;
        Assert.True(textWidth <= layout.IncludeTiny.Width - 2f * layout.LabelInset);
        Assert.True(layout.PinnedTitleText.Right + layout.Gap <= layout.IncludeTiny.Left + 0.01f);
    }

    [Fact]
    public void NarrowSidebarStacksTheBoardTabs()
    {
        var metrics = Screen(340f, 640f, 160f);
        var chrome = TouchChrome.For(metrics);
        Assert.True(chrome.Body.Width * 0.45f < 3 * metrics.MinTarget + 2 * chrome.Gap);
        var layout = LiveBuildTouchLayout.For(metrics);
        Assert.True(layout.Stacked);
        Near(
            layout.Scroll.Width,
            layout.BoardSelector.Width,
            "The tab row fills the narrow content."
        );
        Assert.True(layout.ScrollRowTitle(0).Contains(layout.BoardSelector));
    }

    [Theory]
    [InlineData("en", BppChineseLocaleMode.Mainland)]
    [InlineData("zh-Hans", BppChineseLocaleMode.Mainland)]
    [InlineData("zh-Hant", BppChineseLocaleMode.Taiwan)]
    public void DoubleDigitBoardLabelsFitAtBodyFont(string language, BppChineseLocaleMode mode)
    {
        L.Install(() => language, () => mode);
        BppItemBoardId[] ids =
        [
            BppItemBoardId.LiveBoard,
            BppItemBoardId.LiveStash,
            BppItemBoardId.LiveShop,
        ];
        foreach (var (name, metrics) in Screens())
        {
            var layout = LiveBuildTouchLayout.For(metrics);
            for (var index = 0; index < ids.Length; index++)
            {
                var label = LiveBuildPanelText.TouchBoardTab(ids[index], 10);
                // Estimate advances in em without Unity: full-width Han, proportional Latin and punctuation.
                var em = label.Sum(c =>
                    c switch
                    {
                        > '\u007f' => 1f,
                        ' ' or '(' or ')' => 0.33f,
                        _ => 0.6f,
                    }
                );
                var available = layout.BoardTab(index).Width - 2f * layout.LabelInset;
                Assert.True(em * layout.BodyFont <= available, $"{name}: {label} exceeds the tab.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(ScreenNames))]
    public void LayoutFits(string name)
    {
        var metrics = Screens().Single(screen => screen.Name == name).Metrics;
        var layout = LiveBuildTouchLayout.For(metrics);
        var sheet = layout.Sheet;
        Check.That(metrics.SafeArea.Contains(sheet), $"{name}: the sheet leaves the safe area.");
        Check.That(
            layout.SocketWidth >= metrics.MinTarget - 0.01f,
            $"{name}: a socket is {layout.SocketWidth / metrics.UnitsPerDp}dp wide, under 48dp."
        );
        Check.That(
            layout.CarpetWidth <= layout.BoardColumn.Width - layout.Gap * 2f + 0.01f,
            $"{name}: ten sockets overflow the board column."
        );

        var content = new TouchRect(0f, 0f, layout.Scroll.Width, layout.ScrollContentHeight);
        Assert.Equal(3, LiveBuildTouchLayout.BoardTabCount);
        var selector = layout.BoardSelector;
        var spaceForTabs = layout.Stacked ? content : sheet;
        Near(selector.Left, layout.BoardTab(0).Left, $"{name}: first tab starts the row.");
        Near(selector.Right, layout.BoardTab(2).Right, $"{name}: last tab ends the row.");
        Assert.Equal(layout.BoardTab(0), layout.BoardTab(-1));
        Assert.Equal(layout.BoardTab(2), layout.BoardTab(3));
        for (var index = 0; index < LiveBuildTouchLayout.BoardTabCount; index++)
        {
            var tab = layout.BoardTab(index);
            Assert.True(tab.Width >= metrics.MinTarget - 0.01f);
            Assert.True(tab.Height >= metrics.MinTarget - 0.01f);
            Assert.True(selector.Contains(tab) && spaceForTabs.Contains(tab));
            if (index == 0)
                continue;
            var previous = layout.BoardTab(index - 1);
            Assert.False(previous.Overlaps(tab));
            Near(previous.Right + layout.Gap, tab.Left, $"{name}: gap before tab {index}.");
        }

        (string Name, TouchRect Rect)[] overview =
        [
            ("refresh", layout.Refresh),
            ("corpus", layout.Corpus),
            .. (
                layout.Stacked
                    ? new[] { ("hero", layout.Hero) }
                    : Array.Empty<(string, TouchRect)>()
            ),
            ("info", layout.Info),
            ("sponsor", layout.Sponsor),
            .. (
                layout.Stacked
                    ? Array.Empty<(string, TouchRect)>()
                    : new[] { ("board selector", layout.BoardSelector) }
            ),
        ];
        var header = new (string Name, TouchRect Rect)[]
        {
            ("pinned title", layout.PinnedTitleText),
            ("include Tiny", layout.IncludeTiny),
            ("previous", layout.Previous),
            ("pager", layout.Pager),
            ("next", layout.Next),
            ("close", layout.Close),
            ("scroll", layout.Scroll),
        };
        var rows = Enumerable
            .Range(0, LiveBuildTouchLayout.ScrollRowCount)
            .SelectMany(row =>
                new (string Name, TouchRect Rect)[]
                {
                    ($"row {row} title", layout.ScrollRowTitle(row)),
                    ($"row {row} board", layout.ScrollRowBoard(row)),
                }
            )
            .Where(region => region.Rect.Height > 0f)
            .ToArray();
        if (layout.Stacked)
        {
            Fits(name, "sheet", sheet, header);
            Fits(
                name,
                "list content",
                content,
                [("pinned board", layout.PinnedBoard), .. rows, .. overview]
            );
            Check.That(
                layout.Sidebar.Width >= layout.Scroll.Width - 0.01f,
                $"{name}: the stacked overview should take the full width."
            );
        }
        else
        {
            Fits(
                name,
                "sheet",
                sheet,
                [.. header, ("pinned board", layout.PinnedBoard), .. overview]
            );
            Fits(name, "list content", content, rows);
            Check.That(
                layout.Sidebar.Width >= metrics.Dp(240f) - 0.01f,
                $"{name}: the sidebar is narrower than 240dp."
            );
        }

        var targets = new (string Name, TouchRect Rect, TouchRect Space)[]
        {
            ("close", layout.Close, sheet),
            ("include Tiny", layout.IncludeTiny, sheet),
            ("board selector", layout.BoardSelector, layout.Stacked ? content : sheet),
            ("previous", layout.Previous, sheet),
            ("next", layout.Next, sheet),
            ("inspect close", layout.InspectClose, sheet),
            ("refresh", layout.Refresh, layout.Stacked ? content : sheet),
            ("corpus", layout.Corpus, layout.Stacked ? content : sheet),
            ("sponsor", layout.Sponsor, layout.Stacked ? content : sheet),
        };
        foreach (var (target, rect, space) in targets)
        {
            Check.That(
                rect.Width >= metrics.MinTarget - 0.01f && rect.Height >= metrics.MinTarget - 0.01f,
                $"{name}: {target} {rect} is under 48dp."
            );
            Check.That(space.Contains(rect), $"{name}: {target} leaves its space.");
        }
        Check.That(
            Math.Abs(layout.Refresh.Top - layout.Corpus.Top) < 0.01f
                && !layout.Refresh.Overlaps(layout.Corpus)
                && Math.Abs(layout.Refresh.Height - metrics.MinTarget) < 0.01f,
            $"{name}: library status and update share one compact touch row."
        );
        Check.That(
            layout.Sponsor.Bottom <= layout.Refresh.Top,
            $"{name}: supporter action belongs above refresh."
        );
        Check.That(
            layout.BoardSelector.Height >= metrics.MinTarget,
            $"{name}: board selector is below the touch target floor."
        );
        if (!layout.Stacked)
        {
            Near(
                layout.Scroll.Top + layout.ScrollRowBoard(0).Bottom,
                layout.BoardSelector.Bottom,
                $"{name}: the last sidebar row aligns with the lower board frame."
            );
            Near(
                layout.Close.Bottom + layout.Gap,
                layout.Refresh.Top,
                $"{name}: library maintenance sits first, above the frequent actions."
            );
            Check.That(
                layout.Refresh.Bottom + layout.Gap <= layout.Info.Top + 0.01f,
                $"{name}: the shown build's figures follow the library."
            );
            Check.That(
                layout.PinnedTitle.Bottom + layout.Gap <= layout.PinnedBoard.Top + 0.01f,
                $"{name}: the title band's controls stand clear of the pinned board's frame."
            );
            Near(
                layout.Sidebar.Left,
                layout.Previous.Left,
                $"{name}: paging uses the full operation column width."
            );
            Check.That(
                layout.Sidebar.Contains(layout.Previous) && layout.Sidebar.Contains(layout.Next),
                $"{name}: recommendation paging belongs in the right operation column."
            );
            Check.That(
                layout.Next.Bottom + layout.Gap <= layout.BoardSelector.Top + 0.01f,
                $"{name}: recommendation paging precedes the board switch."
            );
            Near(
                layout.Scroll.Height,
                layout.ScrollRowBoard(0).Bottom,
                $"{name}: the lower board stands at the bottom of the body."
            );
            Check.That(
                layout.Info.Bottom + layout.Gap <= layout.Previous.Top + 0.01f,
                $"{name}: paging and the board switch sit at the foot, under the figures."
            );
        }
        Check.That(
            layout.Scroll.Height >= layout.ScrollRowHeight - 0.01f,
            $"{name}: one list row does not fit the viewport."
        );
        Check.That(
            layout.Stacked && !layout.Roomy
                ? layout.ScrollContentHeight > layout.Scroll.Height
                : layout.ScrollContentHeight <= layout.Scroll.Height + 0.01f,
            $"{name}: only the dense fallback scrolls; the ordinary lower board stays fixed."
        );
        for (var row = 0; row < LiveBuildTouchLayout.ScrollRowCount; row++)
            Check.That(
                layout.ScrollRowTitle(row).Bottom <= layout.ScrollRowBoard(row).Top + 0.01f,
                $"{name}: row {row} title overlaps its board."
            );

        Check.That(
            layout.MetricCellHeight >= metrics.Dp(40f) - 0.01f,
            $"{name}: a metric cell is {layout.MetricCellHeight / metrics.UnitsPerDp}dp high."
        );
        for (var index = 0; index < LiveBuildTouchLayout.MetricCount; index++)
        {
            var cell = layout.MetricCell(index);
            Check.That(layout.Info.Contains(cell), $"{name}: metric {index} leaves the info area.");
            for (var other = index + 1; other < LiveBuildTouchLayout.MetricCount; other++)
                Check.That(
                    !cell.Overlaps(layout.MetricCell(other)),
                    $"{name}: metrics {index} and {other} overlap."
                );
        }

        Check.That(
            sheet.Contains(layout.InspectCardArea) && sheet.Contains(layout.InspectInfo),
            $"{name}: the inspect sheet leaves the sheet."
        );
        Check.That(
            !layout.InspectCardArea.Overlaps(layout.InspectInfo)
                && !layout.InspectName.Overlaps(layout.InspectClose),
            $"{name}: the inspect sheet overlaps itself."
        );
    }

    private static void Fits(
        string name,
        string spaceName,
        TouchRect space,
        (string Name, TouchRect Rect)[] regions
    )
    {
        foreach (var (region, rect) in regions)
        {
            Check.That(space.Contains(rect), $"{name}: {region} {rect} leaves the {spaceName}.");
            Check.That(rect.Width > 0f && rect.Height > 0f, $"{name}: {region} has no room.");
        }
        for (var left = 0; left < regions.Length; left++)
        for (var right = left + 1; right < regions.Length; right++)
            Check.That(
                !regions[left].Rect.Overlaps(regions[right].Rect),
                $"{name}: {regions[left].Name} overlaps {regions[right].Name}."
            );
    }

    [Fact]
    public void TheArrangementFollowsTheDensity()
    {
        Check.That(
            !LiveBuildTouchLayout.For(Screen(2400f, 1080f, 420f)).Stacked,
            "The 2400x1080@420 phone keeps the boards beside the overview."
        );
        Check.That(
            LiveBuildTouchLayout.For(Screen(2400f, 1080f, 640f)).Stacked,
            "At 640 dpi side by side would leave sockets under 48dp, so the panel stacks."
        );
        var square = LiveBuildTouchLayout.For(Screen(2480f, 2248f, 420f));
        Check.That(
            square.Stacked && square.Roomy,
            "A nearly square screen stacks the boards over the overview."
        );
        Check.That(
            square.ScrollContentHeight <= square.Scroll.Height + 0.01f,
            "Stacked for room, everything fits without scrolling."
        );
    }

    [Fact]
    public void CardsFollowTheirSocketsAndSpans()
    {
        var layout = LiveBuildTouchLayout.For(Screen(2400f, 1080f, 420f));
        var small = layout.CardRect(0, 1);
        var large = layout.CardRect(7, 3);
        Near(layout.SocketWidth, small.Width, "A small card spans one socket.");
        Near(layout.SocketWidth * 7f, large.Left, "A card starts at its socket.");
        Near(layout.CarpetWidth, large.Right, "A large card at socket 7 ends at the tenth socket.");
        Near(
            layout.CarpetWidth,
            layout.CardRect(9, 3).Right,
            "A span past the end is pulled back."
        );
        Near(layout.CardHeight, small.Height, "Every card has the board's card height.");
        var tag = layout.TagRect(0, 1);
        Check.That(
            tag.Top >= small.Bottom - 0.01f && tag.Width <= small.Width + 0.01f,
            "The tag sits in the band under its card, no wider than it."
        );
        Check.That(
            tag.Bottom <= layout.CardHeight + layout.TagHeight + 0.01f,
            "The tag stays inside the board."
        );
        Check.That(
            layout.CardScale > 0.5f,
            $"Cards on the 2400x1080 phone should be readable, scale {layout.CardScale}."
        );
    }

    [Fact]
    public void InspectScaleKeepsTheCardInsideItsArea()
    {
        foreach (var (name, metrics) in Screens())
        {
            var layout = LiveBuildTouchLayout.For(metrics);
            for (var span = 1; span <= 3; span++)
            {
                var scale = layout.InspectScale(span);
                Check.That(
                    NativeCardPrefab.SocketWidth * span * scale
                        <= layout.InspectCardArea.Width + 0.01f,
                    $"{name}: a {span}-socket card is wider than the inspect area."
                );
                Check.That(
                    NativeCardPrefab.Height * NativeCardPrefab.FrameHeightOverSocket * scale
                        <= layout.InspectCardArea.Height + 0.01f,
                    $"{name}: a {span}-socket card is taller than the inspect area."
                );
                Check.That(
                    scale >= layout.CardScale,
                    $"{name}: inspecting should enlarge a {span}-socket card."
                );
            }
        }
    }

    private static void Near(float expected, float actual, string message)
    {
        if (Math.Abs(expected - actual) > 0.01f)
            throw new InvalidOperationException($"{message} Expected {expected}, got {actual}.");
    }
}
