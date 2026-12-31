using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

// Both hosts supply native buttons and font coverage. All coordinates are local to the plaque.
internal sealed class FullRunUpperRow
{
    internal sealed record Control(Button Button, TextMeshProUGUI Label, Action<bool> Select);

    private readonly FullRunReplayTransport transport;
    private readonly bool chinese;
    private readonly float unit;
    private readonly RectTransform action,
        drawer,
        pill;
    private readonly Image rim,
        well;
    private readonly TextMeshProUGUI preview,
        ink;
    private readonly TextMeshProUGUI score;
    private readonly Control study,
        reveal,
        leave,
        reroll,
        pick;
    private readonly RectTransform pickBox;
    private readonly float studyWidth;
    private int studyRevision = -1;
    private readonly Control previous,
        next,
        auto,
        speed,
        left,
        right;
    private readonly ScrollRect scroll;
    private readonly List<(int Day, RectTransform Box, Control Cell)> cells = new();
    private readonly Action<TextMeshProUGUI> cover;
    private readonly Func<string, string?> resolve;
    private ReplayDayLayout layout;
    private float? destination;
    private int? revealed;
    private FullRunReplayHudSnapshot? shown;
    private FullRunReplayActionBadge? badge;
    private int? scrub;
    private bool expanded;
    private readonly float cue,
        side;
    private readonly bool touch;

    public FullRunUpperRow(
        RectTransform action,
        RectTransform drawer,
        FullRunReplayTransport transport,
        FullRunReplayHudSnapshot snapshot,
        bool chinese,
        float unit,
        bool touch,
        Func<RectTransform, string, Action, Control> button,
        Func<RectTransform, TextMeshProUGUI> label,
        Action<TextMeshProUGUI> cover,
        Func<string, string?> resolve
    )
    {
        this.action = action;
        this.drawer = drawer;
        this.transport = transport;
        this.chinese = chinese;
        this.unit = unit;
        this.touch = touch;
        this.cover = cover;
        this.resolve = resolve;
        cue = (touch ? 48 : 28) * unit;
        var fight = (touch ? 58 : 66) * unit;
        side = 2 * fight + 4 * unit;
        RectTransform Box(string name, RectTransform parent, bool end, float x, float width)
        {
            var edge = end ? 1f : 0f;
            var pad = touch ? 0 : 2;
            return UiKit.Rect(
                name,
                parent,
                new(edge, 0),
                new(edge, 1),
                new(end ? -x - width : x, pad),
                new(end ? -x : x + width, -pad)
            );
        }
        previous = button(
            Box("PreviousCombat", action, false, 2 * unit, fight),
            chinese ? "◀ 战" : "◀ Fight",
            transport.PreviousCombat
        );
        next = button(
            Box("NextCombat", action, false, 2 * unit + fight, fight),
            chinese ? "战 ▶" : "Fight ▶",
            transport.NextCombat
        );
        studyWidth = fight;
        var edge = 2 * unit + fight;
        study = button(
            Box("Study", action, true, 2 * unit, fight),
            chinese ? "跟打" : "Quiz",
            transport.Study.Toggle
        );
        reveal = button(
            Box("Reveal", action, true, edge, fight),
            chinese ? "揭晓" : "Reveal",
            transport.Study.RevealAnswer
        );
        leave = button(
            Box("Leave", action, true, edge + fight, fight),
            chinese ? "离开" : "Leave",
            () => transport.Study.SubmitGuess(new(FullRunReplayStepKind.ExitState, null))
        );
        reroll = button(
            Box("Reroll", action, true, edge + 2 * fight, fight),
            chinese ? "刷新" : "Reroll",
            () => transport.Study.SubmitGuess(new(FullRunReplayStepKind.Reroll, null))
        );
        score = label(Box("Score", action, false, 2 * unit, 78 * unit));
        score.enableAutoSizing = true;
        score.fontSizeMin = 9 * unit;
        score.fontSizeMax = (touch ? 12 : 14) * unit;
        score.color = InGameTheme.AccentBright;
        pickBox = UiKit.Rect(
            "Confirm",
            action,
            Vector2.zero,
            Vector2.one,
            Vector2.zero,
            Vector2.zero
        );
        pick = button(pickBox, "", () => transport.Study.Confirm(resolve));
        pick.Label.enableAutoSizing = true;
        pick.Label.fontSizeMin = 9 * unit;
        pick.Label.fontSizeMax = (touch ? 12 : 14) * unit;
        pick.Label.overflowMode = TextOverflowModes.Ellipsis;
        var rate = 48 * unit;
        speed = button(Box("Speed", action, true, edge, rate), "1×", transport.Auto.ToggleSpeed);
        auto = button(
            Box("Auto", action, true, edge + rate, 2 * fight - rate),
            chinese ? "▶ 自动" : "▶ Auto",
            transport.Auto.Toggle
        );

        foreach (var control in new[] { previous, next, auto, speed, study, reveal, leave, reroll })
        {
            control.Label.enableAutoSizing = true;
            control.Label.fontSizeMin = 9 * unit;
            control.Label.fontSizeMax = (touch ? 11 : 12.5f) * unit;
        }

        preview = label(action);
        preview.overflowMode = TextOverflowModes.Ellipsis;
        preview.rectTransform.offsetMax = new(-side, 0);
        pill = Box("ActionBadge", action, false, side, 60 * unit);
        pill.offsetMin = new(side, (touch ? 12 : 3) * unit);
        pill.offsetMax = new(side + 60 * unit, -(touch ? 12 : 3) * unit);
        (rim, well) = Bronze(pill, unit);
        ink = label(pill);
        pill.gameObject.SetActive(false);

        left = button(Box("EarlierDays", drawer, false, 0, cue), "◀", () => Page(-1));
        right = button(Box("LaterDays", drawer, true, 0, cue), "▶", () => Page(1));
        var viewport = UiKit.Rect(
            "Viewport",
            drawer,
            Vector2.zero,
            Vector2.one,
            Vector2.zero,
            Vector2.zero
        );
        UiKit.HitArea(viewport);
        viewport.gameObject.AddComponent<RectMask2D>();
        var content = UiKit.Rect(
            "Days",
            viewport,
            Vector2.zero,
            new(0, 1),
            Vector2.zero,
            Vector2.zero
        );
        content.pivot = new(0, .5f);
        scroll = drawer.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = true;
        scroll.vertical = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 0;
        foreach (var segment in snapshot.DaySegments)
        {
            var day = segment.Day;
            var box = Box("Day" + day, content, false, 0, 50 * unit);
            var cell = button(box, "D" + day, () => transport.Day(day));
            if (segment.PvpResult?.ToLowerInvariant() is "win" or "loss")
            {
                var won = segment.PvpResult.Equals("win", StringComparison.OrdinalIgnoreCase);
                cell.Label.margin = new Vector4(0, 0, 12 * unit, 0);
                var pip = UiKit.Rect(
                    "Outcome",
                    box,
                    new(1, .5f),
                    new(1, .5f),
                    new(-13 * unit, -4.5f * unit),
                    new(-4 * unit, 4.5f * unit)
                );
                UiKit.Fill(pip, Color.black, false);
                var inset = Vector2.one * unit;
                UiKit.Fill(
                    UiKit.Rect("Result", pip, Vector2.zero, Vector2.one, inset, -inset),
                    (won ? InGameTheme.Success : InGameTheme.Failure) * 1.25f,
                    false
                );
                pip.SetAsLastSibling();
            }
            cells.Add((day, box, cell));
        }
        drawer.gameObject.SetActive(false);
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

    public void Wheel(float delta) =>
        ScrollTo(-scroll.content.anchoredPosition.x - delta * layout.Pitch);

    private void Page(int direction) =>
        ScrollTo(layout.Page(destination ?? -scroll.content.anchoredPosition.x, direction));

    private void ScrollTo(float x)
    {
        scroll.StopMovement();
        destination = Math.Clamp(x, 0, layout.Overflow);
    }

    private void DrawDays(int? day)
    {
        var width = drawer.rect.width;
        var gap = 2 * unit;
        var minimum = (touch ? 54 : 60) * unit;
        var margin = width - 2 * gap < minimum * cells.Count ? cue : gap;
        var measured = ReplayDayLayout.Measure(
            Math.Max(1, width - 2 * margin),
            minimum,
            cells.Count
        );
        var resize = layout != measured;
        if (resize)
        {
            layout = measured;
            scroll.viewport.offsetMin = new(margin, 0);
            scroll.viewport.offsetMax = new(-margin, 0);
            scroll.content.sizeDelta = new(layout.Pitch * cells.Count, 0);
            for (var i = 0; i < cells.Count; i++)
            {
                var box = cells[i].Box;
                box.offsetMin = new(i * layout.Pitch + gap, touch ? 0 : 4);
                box.offsetMax = new((i + 1) * layout.Pitch - gap, touch ? 0 : -4);
            }
        }
        var offset = -scroll.content.anchoredPosition.x;
        if (resize || revealed != day || !expanded)
        {
            Canvas.ForceUpdateCanvases();
            scroll.StopMovement();
            destination = null;
            var index = revealed != day || !expanded ? cells.FindIndex(c => c.Day == day) : -1;
            offset =
                index >= 0 ? layout.Reveal(offset, index) : Math.Clamp(offset, 0, layout.Overflow);
            revealed = day;
            scroll.content.anchoredPosition = new(-offset, 0);
        }
        if (destination is float end)
        {
            offset = Mathf.MoveTowards(offset, end, layout.Pitch * 16 * Time.unscaledDeltaTime);
            scroll.content.anchoredPosition = new(-offset, 0);
            if (offset == end)
                destination = null;
        }
        left.Button.gameObject.SetActive(layout.CanLeft(offset));
        right.Button.gameObject.SetActive(layout.CanRight(offset));
    }

    public void Tick(FullRunReplayHudSnapshot s, FullRunReplayTargetHint? hint)
    {
        var open = transport.Drawer.IsExpanded;
        if (open != expanded)
        {
            action.gameObject.SetActive(!open);
            drawer.gameObject.SetActive(open);
        }
        if (open)
            DrawDays(s.CurrentStep?.Day);
        if (open && (!expanded || shown != s))
            foreach (var cell in cells)
            {
                cell.Cell.Button.interactable = s.CanNavigate;
                cell.Cell.Select(cell.Day == s.CurrentStep?.Day);
            }
        expanded = open;
        Set(
            auto.Label,
            transport.Auto.Playing
                ? chinese
                    ? "|| 暂停"
                    : "|| Pause"
                : chinese
                    ? "▶ 自动"
                    : "▶ Auto"
        );
        Set(speed.Label, transport.Auto.Speed == 1 ? "1×" : "2×");
        var quiz = transport.Study;
        var current =
            transport.ScrubIndex == null && !quiz.Enabled
                ? FullRunReplayHudText.StripBadge(s, hint)
                : null;
        if (
            ReferenceEquals(shown, s)
            && badge == current
            && scrub == transport.ScrubIndex
            && studyRevision == quiz.Revision
        )
            return;
        studyRevision = quiz.Revision;
        shown = s;
        badge = current;
        scrub = transport.ScrubIndex;
        previous.Button.interactable = s.CanJumpToPreviousCombat;
        next.Button.interactable = s.CanJumpToNextCombat;
        auto.Button.interactable = s.CanStepNext || transport.Auto.Playing;
        var fault = s.Phase == Faulted && scrub == null;
        // Give the recovery message the entire row. Navigation stays available below.
        var active = quiz.Enabled && !fault;
        var awaiting = quiz.AwaitingGuess && scrub == null;
        var complete = quiz.State == StudyStepState.Complete;
        var canLeave = awaiting && quiz.CanLeave;
        var canReroll = awaiting && quiz.CanReroll;
        previous.Button.gameObject.SetActive(!fault && !active);
        next.Button.gameObject.SetActive(!fault && !active);
        auto.Button.gameObject.SetActive(!fault && !active);
        speed.Button.gameObject.SetActive(!fault && !active);
        study.Button.gameObject.SetActive(!fault);
        study.Select(active);
        score.gameObject.SetActive(active && !complete);
        if (active)
            Set(score, quiz.Score);
        reveal.Button.gameObject.SetActive(awaiting);
        leave.Button.gameObject.SetActive(canLeave);
        reroll.Button.gameObject.SetActive(canReroll);
        var start =
            fault || complete ? 4 * unit
            : active ? 82 * unit
            : side;
        var end =
            fault ? 4 * unit
            : active
                ? 4 * unit
                    + studyWidth
                        * (
                            canReroll ? 4
                            : canLeave ? 3
                            : awaiting ? 2
                            : 1
                        )
            : side + studyWidth;
        var candidate = awaiting ? quiz.PendingCandidate : null;
        pickBox.gameObject.SetActive(candidate != null);
        if (candidate != null)
        {
            pickBox.offsetMin = new(start, 0);
            pickBox.offsetMax = new(-end, 0);
            Set(
                pick.Label,
                (chinese ? "选：" : "Pick: ") + (candidate.TargetName ?? candidate.TargetInstanceId)
            );
        }
        preview.gameObject.SetActive(candidate == null);
        preview.rectTransform.offsetMax = new(-end, 0);
        preview.enableAutoSizing = fault || active;
        preview.fontSizeMin = (touch ? 10 : 12) * unit;
        preview.fontSizeMax = (touch ? 12 : 15) * unit;
        preview.maxVisibleLines = active
            ? touch
                ? 3
                : 2
            : 1;
        preview.color = fault
            ? InGameTheme.Failure * 1.2f
            : quiz.Verdict switch
            {
                FullRunReplayStudyVerdict.Match => Color.Lerp(
                    InGameTheme.Success,
                    InGameTheme.HeroDragons,
                    .4f
                ) * 1.25f,
                FullRunReplayStudyVerdict.OrderDifference => InGameTheme.AccentBright,
                FullRunReplayStudyVerdict.Mismatch => InGameTheme.Failure * 1.25f,
                _ => active ? InGameTheme.InkBright : InGameTheme.Ink,
            };
        var text = transport.Preview is { } target
            ? active
                ? $"D{target.Day} · {target.Index + 1}/{s.TotalSteps}"
                : FullRunReplayHudText.FormatScrub(target, s.TotalSteps, chinese, resolve)
            : quiz.Preview(chinese, touch, resolve)
                ?? FullRunReplayHudText.FormatPreview(s, chinese, resolve);
        Set(preview, text);
        pill.gameObject.SetActive(current.HasValue);
        if (current is { } value)
        {
            ink.color = Ink(value.Tag);
            Set(ink, value.Label);
            var width = ink.preferredWidth + 16 * unit;
            pill.sizeDelta = new(width, pill.sizeDelta.y);
            pill.anchoredPosition = new(side + width / 2, 0);
            start += width + 5 * unit;
        }
        preview.rectTransform.offsetMin = new(start, 0);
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
