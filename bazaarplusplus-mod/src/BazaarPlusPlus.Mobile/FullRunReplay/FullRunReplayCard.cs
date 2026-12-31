using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

// Rows stretch horizontally. The hosts position the two surfaces in their own canvas coordinates.
internal sealed class FullRunReplayCard
{
    internal sealed record Control(
        RectTransform Box,
        Button Button,
        TextMeshProUGUI Label,
        Action<bool> Select
    );

    private readonly FullRunReplayTransport transport;
    private readonly bool chinese,
        touch;
    private readonly float unit,
        pad,
        target,
        pitch;
    private readonly Action<TextMeshProUGUI> cover;
    private readonly Func<string, string?> resolve;
    private readonly RectTransform card,
        tab,
        body,
        drawer,
        inset,
        pill,
        track,
        footer,
        choices;
    private readonly Control dayToggle,
        study,
        edge,
        previous,
        auto,
        next,
        reveal,
        leave,
        reroll,
        pick;
    private readonly TextMeshProUGUI count,
        headline,
        score,
        preview,
        ink;
    private readonly Image rim,
        well;
    private readonly FullRunProgressBar progress;
    private readonly List<(int Day, Control Cell)> cells = new();
    private readonly ReplayDayGrid grid;
    private readonly ScrollRect? scroll;
    private FullRunReplayHudSnapshot? shown;
    private FullRunReplayActionBadge? badge;
    private int? scrub;
    private int studyRevision = -1;
    private bool expanded,
        collapsed,
        playing;

    public float Height { get; private set; }
    public RectTransform ActiveSurface => collapsed ? tab : card;

    private static RectTransform Box(string name, RectTransform parent) =>
        UiKit.Rect(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

    private static void Row(RectTransform box, float y, float height, float margin = 0)
    {
        box.anchorMin = new(0, 1);
        box.anchorMax = Vector2.one;
        box.offsetMin = new(margin, -y - height);
        box.offsetMax = new(-margin, -y);
    }

    private static void Column(RectTransform box, float start, float end)
    {
        box.anchorMin = new(start, 0);
        box.anchorMax = new(end, 1);
        box.offsetMin = new(2, 0);
        box.offsetMax = new(-2, 0);
    }

    public FullRunReplayCard(
        RectTransform card,
        RectTransform tab,
        FullRunReplayTransport transport,
        FullRunReplayHudSnapshot snapshot,
        bool chinese,
        float unit,
        bool touch,
        Func<RectTransform, string, Action, bool, Control> button,
        Func<RectTransform, TextMeshProUGUI> label,
        Action<RectTransform, Action<float, bool>> bindScrub,
        Action<TextMeshProUGUI> cover,
        Func<string, string?> resolve
    )
    {
        this.card = card;
        this.tab = tab;
        this.transport = transport;
        this.chinese = chinese;
        this.unit = unit;
        this.touch = touch;
        this.cover = cover;
        this.resolve = resolve;
        pad = touch ? 8 : 12;
        target = touch ? 48 : 42;
        pitch = target + 4;
        body = UiKit.Fixed("Body", card, new(0, 1), Vector2.zero, Vector2.zero);
        UiKit.HitArea(body);
        Control Button(
            RectTransform parent,
            string name,
            string text,
            Action tap,
            float start = 0,
            float end = 1,
            bool primary = false
        )
        {
            var box = Box(name, parent);
            Column(box, start, end);
            var control = button(box, text, tap, primary);
            FitText(control.Label, touch ? 13 : 16);
            return control;
        }
        var header = Box("Header", body);
        Row(header, pad, target, pad - 2);
        dayToggle = Button(
            header,
            "DayToggle",
            "D1",
            () => transport.Drawer.Toggle(cells.Count),
            0,
            .36f
        );
        var counter = Box("Count", header);
        Column(counter, .36f, .59f);
        count = label(counter);
        count.color = InGameTheme.InkMuted;
        FitText(count, touch ? 12 : 15);
        study = Button(
            header,
            "Study",
            chinese ? "跟打" : "Quiz",
            transport.Study.Toggle,
            .59f,
            .80f
        );
        Button(header, "Collapse", FullRunReplayHudText.Collapse, transport.ToggleCard, .80f);
        edge = Button(
            tab,
            "Expand",
            FullRunReplayHudText.Tab(snapshot.CurrentStep?.Day),
            transport.ToggleCard
        );
        edge.Box.offsetMin = edge.Box.offsetMax = Vector2.zero;
        FitText(edge.Label, (touch ? 15 : 17) * unit);
        edge.Label.fontSizeMin = 10 * unit;
        drawer = Box("DayGrid", body);
        grid = new(snapshot.DaySegments.Count);
        var content = drawer;
        if (grid.Rows > grid.VisibleRows)
        {
            (scroll, content) = UiKit.VerticalScroll(drawer);
            content.sizeDelta = new(0, grid.Rows * pitch);
        }
        RectTransform? row = null;
        foreach (var segment in snapshot.DaySegments)
        {
            var day = segment.Day;
            var index = cells.Count;
            var col = index % ReplayDayGrid.Columns;
            if (col == 0)
            {
                row = Box("Days", content);
                Row(row, index / ReplayDayGrid.Columns * pitch, target);
            }
            var cell = Button(
                row!,
                "Day" + day,
                "D" + day,
                () => transport.Day(day),
                (float)col / ReplayDayGrid.Columns,
                (float)(col + 1) / ReplayDayGrid.Columns
            );
            var box = cell.Box;
            cell.Label.margin = new Vector4(0, 0, 12, 0);
            if (segment.PvpResult?.ToLowerInvariant() is "win" or "loss")
            {
                var won = segment.PvpResult.Equals("win", StringComparison.OrdinalIgnoreCase);
                var pip = UiKit.Rect(
                    "Outcome",
                    box,
                    new(1, .5f),
                    new(1, .5f),
                    new(-13, -4.5f),
                    new(-4, 4.5f)
                );
                UiKit.Fill(pip, Color.black, false);
                var inset = Vector2.one;
                UiKit.Fill(
                    UiKit.Rect("Result", pip, Vector2.zero, Vector2.one, inset, -inset),
                    (won ? InGameTheme.Success : InGameTheme.Failure) * 1.25f,
                    false
                );
                pip.SetAsLastSibling();
            }
            cells.Add((day, cell));
        }
        inset = Box("Inset", body);
        UiKit.Fill(inset, InGameTheme.WithAlpha(InGameTheme.RuleStrong, .65f), false);
        UiKit.Fill(
            UiKit.Rect("Well", inset, Vector2.zero, Vector2.one, Vector2.one, -Vector2.one),
            InGameTheme.Dialog,
            false
        );
        var title = Box("Prompt", inset);
        Row(title, 6, touch ? 22 : 26, 6);
        headline = label(title);
        headline.alignment = TextAlignmentOptions.Left;
        headline.rectTransform.anchorMax = new(.61f, 1);
        score = label(title);
        score.rectTransform.anchorMin = new(.61f, 0);
        score.alignment = TextAlignmentOptions.Right;
        score.color = InGameTheme.AccentBright;
        FitText(headline, touch ? 13 : 16);
        FitText(score, touch ? 12 : 15);
        preview = label(inset);
        preview.alignment = TextAlignmentOptions.Left;
        preview.overflowMode = TextOverflowModes.Overflow;
        preview.fontSize = touch ? 13 : 17;
        pill = Box("ActionBadge", inset);
        (rim, well) = Bronze(pill, 1);
        ink = label(pill);
        FitText(ink, touch ? 11 : 14);
        choices = Box("Choices", inset);
        reveal = Button(
            choices,
            "Reveal",
            chinese ? "揭晓" : "Reveal",
            transport.Study.RevealAnswer
        );
        leave = Button(
            choices,
            "Leave",
            chinese ? "离开" : "Leave",
            () => transport.Study.SubmitGuess(new(FullRunReplayStepKind.ExitState, null))
        );
        reroll = Button(
            choices,
            "Reroll",
            chinese ? "刷新" : "Reroll",
            () => transport.Study.SubmitGuess(new(FullRunReplayStepKind.Reroll, null))
        );
        pick = Button(choices, "Confirm", "Pick", () => transport.Study.Confirm(resolve));
        track = Box("Progress", body);
        progress = new(track, 1, snapshot, transport, bindScrub);
        footer = Box("Transport", body);
        previous = Button(
            footer,
            "Previous",
            chinese ? "◀ 上一步" : "◀ Prev",
            transport.Previous,
            0,
            1f / 3
        );
        auto = Button(
            footer,
            "Auto",
            FullRunReplayHudText.Auto(false, chinese),
            transport.Auto.Toggle,
            1f / 3,
            2f / 3
        );
        next = Button(footer, "Next", "Next ▶", transport.Next, 2f / 3, 1, true);
    }

    private static void FitText(TextMeshProUGUI label, float size)
    {
        label.richText = false;
        label.enableAutoSizing = true;
        label.fontSizeMin = 9;
        label.fontSizeMax = size;
    }

    public void Fit(float width, float height)
    {
        // Keep the full width even when a short landscape viewport limits the grid height.
        var scale = Math.Min(unit, height / Height * unit);
        if (scale <= 0)
            return;
        body.localScale = Vector3.one * scale;
        body.sizeDelta = new(width / scale, Height / unit);
    }

    internal static (Image Rim, Image Well) Bronze(RectTransform rect, float unit)
    {
        var edge = UiKit.Fill(rect, InGameTheme.WithAlpha(InGameTheme.RuleStrong, .92f), false);
        var pad = Vector2.one * unit;
        var center = UiKit.Fill(
            UiKit.Rect("Bronze", rect, Vector2.zero, Vector2.one, pad, -pad),
            InGameTheme.WithAlpha(InGameTheme.Input, .94f),
            false
        );
        return (edge, center);
    }

    public void Shape(Sprite? sprite)
    {
        rim.sprite = well.sprite = sprite;
        rim.type = well.type = Image.Type.Sliced;
    }

    public void RefreshSelection()
    {
        study.Select(transport.Study.Enabled);
        foreach (var cell in cells)
            cell.Cell.Select(cell.Day == shown?.CurrentStep?.Day);
    }

    public bool Tick(FullRunReplayHudSnapshot s, FullRunReplayTargetHint? hint)
    {
        progress.Set(ReplayTrack.Position(transport.ScrubIndex ?? s.CurrentIndex, s.TotalSteps));
        progress.Tick();
        var quiz = transport.Study;
        var current = FullRunReplayHudText.StripBadge(s, hint);
        if (
            ReferenceEquals(shown, s)
            && expanded == transport.Drawer.IsExpanded
            && collapsed == transport.Collapsed
            && studyRevision == quiz.Revision
            && badge == current
            && scrub == transport.ScrubIndex
            && playing == transport.Auto.Playing
        )
            return false;
        var day = s.CurrentStep!.Day;
        var focus = !expanded || shown?.CurrentStep?.Day != day;
        shown = s;
        expanded = transport.Drawer.IsExpanded;
        collapsed = transport.Collapsed;
        playing = transport.Auto.Playing;
        studyRevision = quiz.Revision;
        badge = current;
        scrub = transport.ScrubIndex;
        card.gameObject.SetActive(!collapsed);
        tab.gameObject.SetActive(collapsed);
        Set(edge.Label, FullRunReplayHudText.Tab(day));
        Set(
            dayToggle.Label,
            FullRunReplayHudText.FormatDayToggle(s.CurrentStep, cells.Count > 0, expanded)
        );
        Set(count, $"{s.StepNumber}/{s.TotalSteps}");
        Set(auto.Label, FullRunReplayHudText.Auto(playing, chinese));
        Set(next.Label, FullRunReplayHudText.FormatNextButton(s, chinese));
        dayToggle.Button.interactable = cells.Count > 0 && s.CanNavigate;
        previous.Button.interactable = s.CanStepPrev;
        next.Button.interactable = s.CanStepNext;
        auto.Button.interactable = !quiz.Enabled && (playing || s.CanStepNext);
        RefreshSelection();
        drawer.gameObject.SetActive(expanded);
        var y = pad + target + pad;
        if (expanded)
        {
            Row(drawer, y, grid.VisibleRows * pitch, pad - 2);
            foreach (var cell in cells)
                cell.Cell.Button.interactable = s.CanNavigate;
            if (focus && scroll != null)
            {
                scroll.StopMovement();
                scroll.content.anchoredPosition = new(
                    0,
                    grid.FirstRow(cells.FindIndex(c => c.Day == day)) * pitch
                );
            }
            y += grid.VisibleRows * pitch + 4;
        }
        var feedback = scrub == null ? quiz.Feedback(chinese, touch, resolve) : null;
        var description = transport.Preview is { } step
            ? FullRunReplayHudText.FormatScrub(step, s.TotalSteps, chinese, resolve)
            : feedback?.Details
                ?? FullRunReplayHudText.WithoutBadge(
                    FullRunReplayHudText.FormatPreview(s, chinese, resolve),
                    current
                );
        var height = BindWell(
            feedback,
            description,
            feedback == null && scrub == null ? current : null
        );
        Row(inset, y, height, pad);
        y += height;
        Row(track, y + 20, 8, pad);
        y += 48;
        Row(footer, y, target, pad - 2);
        Height = (y + target + pad) * unit;
        return true;
    }

    private float BindWell(StudyFeedback? feedback, string text, FullRunReplayActionBadge? action)
    {
        headline.transform.parent.gameObject.SetActive(feedback != null);
        if (feedback != null)
        {
            Set(headline, feedback.Headline);
            Set(score, feedback.Score);
            headline.color = transport.Study.Verdict switch
            {
                FullRunReplayStudyVerdict.Match => InGameTheme.Success * 1.25f,
                FullRunReplayStudyVerdict.Mismatch => InGameTheme.Failure * 1.25f,
                _ => InGameTheme.InkBright,
            };
        }
        var top =
            feedback == null ? 6
            : touch ? 30
            : 36;
        var buttons = feedback is { Reveal: true } or { Confirm: not null };
        choices.gameObject.SetActive(buttons);
        if (buttons)
        {
            Row(choices, top, target, 4);
            var n = 1 + (feedback!.Leave ? 1 : 0) + (feedback.Reroll ? 1 : 0);
            var i = 0;
            void Show(Control c, bool active)
            {
                c.Button.gameObject.SetActive(active);
                if (active)
                {
                    Column(c.Box, (float)i / n, (float)(i + 1) / n);
                    i++;
                }
            }
            Show(reveal, feedback.Reveal);
            Show(leave, feedback.Leave);
            Show(reroll, feedback.Reroll);
            Show(pick, feedback.Confirm != null);
            if (feedback.Confirm is { } name)
                Set(pick.Label, name);
        }
        pill.gameObject.SetActive(action != null);
        var left = 8f;
        if (action is { } value)
        {
            ink.color = Ink(value.Tag);
            Set(ink, value.Label);
            var width = ink.GetPreferredValues(ink.text).x + 14;
            pill.anchorMin = pill.anchorMax = new(0, .5f);
            pill.sizeDelta = new(width, touch ? 24 : 30);
            pill.anchoredPosition = new(left + width / 2, 0);
            left += width + 6;
        }
        preview.gameObject.SetActive(!buttons);
        if (buttons)
            return top + target + 6;
        Set(preview, text);
        preview.color =
            shown?.Phase == FullRunReplayPhase.Faulted
                ? InGameTheme.Failure * 1.25f
                : InGameTheme.InkBright;
        var available = (touch ? 268 : FullRunDock.CardWidth) - 2 * pad - left - 8;
        var height = Math.Max(
            touch ? 56 : 72,
            top + preview.GetPreferredValues(preview.text, available, 0).y + 8
        );
        preview.rectTransform.offsetMin = new(left, 6);
        preview.rectTransform.offsetMax = new(-8, -top);
        return height;
    }

    private void Set(TextMeshProUGUI label, string text)
    {
        if (chinese)
            text = L.ResolveChinese(text);
        if (label.text == text)
            return;
        label.text = text;
        cover(label);
    }

    private static Color Ink(FullRunReplayActionTag tag) =>
        tag switch
        {
            FullRunReplayActionTag.Buy => Color.Lerp(
                InGameTheme.Success,
                InGameTheme.HeroDragons,
                .42f
            ) * 1.12f,
            FullRunReplayActionTag.Loot => InGameTheme.Accent,
            FullRunReplayActionTag.Sell => InGameTheme.Failure * 1.2f,
            FullRunReplayActionTag.Move => InGameTheme.Pending * 1.1f,
            FullRunReplayActionTag.Upgrade => Color.Lerp(
                InGameTheme.HeroJules,
                InGameTheme.Supporter3,
                .7f
            ),
            FullRunReplayActionTag.Reroll => InGameTheme.AccentBright,
            _ => InGameTheme.ArtSelectedTint,
        };
}
