using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.History;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal sealed class TouchFullRunReplayHud(
    FullRunReplaySession session,
    Func<Task> exit,
    Func<string, string?> resolveCardName,
    Func<string, Vector3?> tryGetTargetWorldPosition
) : IDisposable
{
    internal const int SortingOrder = 29500;
    private readonly List<(int Day, Button Button, Image Plate)> _days = new();
    private GameObject? _root;
    private string? _key;
    private TouchMetrics _metrics;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;
    private Button _prev = null!,
        _next = null!;
    private TextMeshProUGUI _context = null!,
        _preview = null!,
        _count = null!;
    private RectTransform _badge = null!;
    private Image _border = null!;
    private ScrollRect _strip = null!;

    public void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.CurrentStep == null || snapshot.Phase is Idle or Exiting)
        {
            Dispose();
            return;
        }
        var key = TouchScreen.Key();
        if (!MobilePlatform.Port.IsAlive(_root) || key != _key)
        {
            Dispose();
            if (MobilePlatform.Port.GameFont() is not { } font)
                return;
            try
            {
                Build(snapshot, font);
                _key = key;
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        if (!ReferenceEquals(_shown, snapshot))
        {
            Bind(snapshot);
            _shown = snapshot;
        }
        Highlight(snapshot.Phase == Ready ? snapshot.HighlightInstanceId : null);
    }

    private void Build(FullRunReplayHudSnapshot snapshot, TMP_FontAsset font)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _root = UiKit.CreateOverlayCanvas("BPP.FullRunReplay", SortingOrder);
        var m = _metrics = TouchScreen.Read();
        var safe = m.SafeArea;
        var h = m.MinTarget;
        var width = Math.Min(m.Dp(920), safe.Width);
        var left = safe.Left + (safe.Width - width) / 2;
        var row = TouchScreen.Child("Controls", _root.transform, new(left, safe.Top, width, h));
        UiKit.Fill(row, InGameTheme.WithAlpha(InGameTheme.Backdrop, .91f));
        var buttonWidth = Math.Max(h, Math.Min(m.Dp(86), width * .14f));
        var buttonsLeft = width - h - 2 * buttonWidth;
        var contextWidth = Math.Min(m.Dp(155), buttonsLeft * .36f);
        var counterWidth = m.Dp(58);
        var context = TouchScreen.Child(
            "Context",
            row,
            new(0, m.Dp(6), contextWidth, h - m.Dp(12))
        );
        UiKit.Fill(context, InGameTheme.Chip, false);
        _context = Label(context, InGameTheme.AccentBright);
        _preview = Label(
            TouchScreen.Child(
                "Action",
                row,
                new(contextWidth, 0, buttonsLeft - contextWidth - counterWidth, h)
            ),
            InGameTheme.Ink
        );
        _count = Label(
            TouchScreen.Child("Count", row, new(buttonsLeft - counterWidth, 0, counterWidth, h)),
            InGameTheme.InkMuted
        );
        _prev = Control(
            "Previous",
            row,
            new(buttonsLeft, 0, buttonWidth, h),
            _chinese ? L.ResolveChinese("◀ 上一步") : "◀ Prev",
            () => session.StepPreviousAsync()
        ).Button;
        _next = Control(
            "Next",
            row,
            new(buttonsLeft + buttonWidth, 0, buttonWidth, h),
            _chinese ? L.ResolveChinese("▶ 下一步") : "▶ Next",
            () => session.StepNextAsync(),
            true
        ).Button;
        Control("Exit", row, new(width - h, 0, h, h), UiKit.CloseGlyph, exit);

        // Keep a thin painted strip and extend the transparent hit area down to 48 dp.
        var (scroll, content) = TouchHistoryUi.Scroll(
            _root.transform,
            "Days",
            new(left, safe.Top + h, width, h),
            true
        );
        _strip = scroll;
        scroll.gameObject.SetActive(snapshot.DaySegments.Count > 0);
        var dayWidth = Math.Max(h, width / Math.Max(1, snapshot.DaySegments.Count));
        content.sizeDelta = new(dayWidth * snapshot.DaySegments.Count, h);
        foreach (var segment in snapshot.DaySegments)
        {
            var day = segment.Day;
            var cell = TouchScreen.Child(
                "Day" + day,
                content,
                new(_days.Count * dayWidth, 0, dayWidth, h)
            );
            var hit = UiKit.HitArea(cell);
            var button = cell.gameObject.AddComponent<Button>();
            button.targetGraphic = hit;
            UiActions.OnTap(
                button,
                "full_run.day",
                () => _ = ObserveAsync(session.JumpToDayAsync(day))
            );
            var plate = TouchScreen.Child("Segment", cell, new(0, 0, dayWidth - m.Dp(1), m.Dp(24)));
            _days.Add((day, button, UiKit.Fill(plate, InGameTheme.Panel, false)));
            Label(plate, InGameTheme.Ink).text = "D" + day;
            if (segment.PvpResult?.ToLowerInvariant() is "win" or "loss")
            {
                var dot = TouchScreen.Child(
                    "Result",
                    plate,
                    new(dayWidth - m.Dp(13), 0, m.Dp(12), m.Dp(24))
                );
                Label(
                    dot,
                    string.Equals(segment.PvpResult, "win", StringComparison.OrdinalIgnoreCase)
                        ? InGameTheme.Success
                        : InGameTheme.Failure
                ).text = "●";
            }
        }

        _badge = TouchScreen.Child("Target", _root.transform, new(0, 0, m.Dp(90), m.Dp(26)));
        _border = UiKit.Fill(_badge, InGameTheme.AccentBright, false);
        var face = UiKit.Rect(
            "Face",
            _badge,
            Vector2.zero,
            Vector2.one,
            Vector2.one * m.Dp(1),
            -Vector2.one * m.Dp(1)
        );
        UiKit.Fill(face, InGameTheme.Panel, false);
        var badge = Label(face, InGameTheme.AccentBright);
        badge.text = _chinese ? L.ResolveChinese("▼ 玩家选择") : "▼ Chosen";
        MobilePlatform.Port.CoverText(badge);

        TextMeshProUGUI Label(Transform parent, Color color)
        {
            var label = UiKit.Text(
                UiKit.Rect("Label", parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
                font,
                "",
                m.BodyText,
                TextAlignmentOptions.Center,
                color
            );
            label.richText = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return label;
        }

        (Button Button, Image Background, TextMeshProUGUI Label) Control(
            string name,
            Transform parent,
            TouchRect area,
            string text,
            Func<Task> action,
            bool primary = false
        )
        {
            var rect = TouchScreen.Child(name, parent, area);
            var control = UiKit.Button(
                rect,
                font,
                text,
                m.Sp(14),
                m.Dp(2),
                () => UiActions.Run(name, () => _ = ObserveAsync(action()))
            );
            if (primary)
            {
                control.Background.color = InGameTheme.AccentBright;
                control.Label.color = InGameTheme.Backdrop;
            }
            MobilePlatform.Port.CoverText(control.Label);
            return control;
        }
    }

    private static async Task ObserveAsync(Task action)
    {
        try
        {
            await action;
        }
        catch (Exception)
        {
            // The session publishes navigation failures in its Faulted snapshot.
        }
    }

    private void Bind(FullRunReplayHudSnapshot s)
    {
        var step = s.CurrentStep!;
        _context.text = $"D{step.Day} · {step.Hour}h · {Localize(step.FormatStateLabel(_chinese))}";
        _preview.text = Localize(Preview(s, step));
        MobilePlatform.Port.CoverText(_context);
        MobilePlatform.Port.CoverText(_preview);
        _count.text = $"{s.CurrentIndex + 1}/{s.TotalSteps}";
        _prev.interactable = s.CanStepPrev;
        _next.interactable = s.CanStepNext || s.Phase == PlayingPvp;
        for (var i = 0; i < _days.Count; i++)
        {
            var (day, button, plate) = _days[i];
            var current = day == step.Day;
            button.interactable = s.Phase is Ready or Faulted;
            plate.color = current
                ? InGameTheme.ChipActive
                : InGameTheme.WithAlpha(InGameTheme.Panel, .9f);
            if (current && _shown?.CurrentStep?.Day != day && _days.Count > 1)
                _strip.horizontalNormalizedPosition = (float)i / (_days.Count - 1);
        }
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

    private string Preview(FullRunReplayHudSnapshot s, FullRunReplayStep step)
    {
        if (s.StatusMessage is { Length: > 0 } message)
            return message;
        if (s.UpcomingStep == null && !s.IsCurrentStepPlayablePvp && s.Phase != PlayingPvp)
            return _chinese ? "对局结束" : "Run complete";
        if (step.Kind == FullRunReplayStepKind.PveCombat)
            return step.FormatUpcomingAction(_chinese);
        if (step.Kind == FullRunReplayStepKind.PvpCombat)
        {
            var hint =
                s.Phase == PlayingPvp ? (_chinese ? "点下一步跳过战斗" : "Next to skip")
                : s.IsCurrentStepPlayablePvp ? (_chinese ? "点下一步播放战斗" : "Next to play")
                : "";
            return step.FormatUpcomingAction(_chinese) + (hint.Length == 0 ? "" : "\n" + hint);
        }
        return s.UpcomingStep is { } upcoming
                ? (_chinese ? "即将：" : "Next: ")
                    + upcoming.FormatUpcomingAction(_chinese, resolveCardName)
            : _chinese ? "对局结束"
            : "Run complete";
    }

    private void Highlight(string? id)
    {
        if (
            id != null
            && tryGetTargetWorldPosition(id) is { } world
            && Camera.main is { } camera
            && MobilePlatform.Port.IsAlive(camera)
        )
        {
            var point = camera.WorldToScreenPoint(world);
            var scale = _metrics.CanvasHeight / Screen.height;
            var x = point.x * scale;
            var y = _metrics.CanvasHeight - point.y * scale;
            var safe = _metrics.SafeArea;
            if (
                point.z > 0
                && x >= safe.Left
                && x <= safe.Right
                && y >= safe.Top
                && y <= safe.Bottom
            )
            {
                var width = _badge.sizeDelta.x;
                _badge.anchoredPosition = new(
                    Math.Clamp(x - width / 2, safe.Left, safe.Right - width),
                    -Math.Max(safe.Top, y - _metrics.Dp(62))
                );
                _border.color = InGameTheme.WithAlpha(
                    InGameTheme.AccentBright,
                    .85f + .15f * Mathf.Sin(Time.unscaledTime * 4)
                );
                _badge.gameObject.SetActive(true);
                return;
            }
        }
        _badge.gameObject.SetActive(false);
    }

    public void Dispose()
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _shown = null;
        _days.Clear();
    }
}
