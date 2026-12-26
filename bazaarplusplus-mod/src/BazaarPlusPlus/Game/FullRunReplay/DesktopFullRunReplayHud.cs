#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.Infrastructure.DesktopKit;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayHud(FullRunReplaySession session, Func<Task> exit)
    : IDisposable
{
    private const float Width = 920;
    private readonly List<(int Day, Button Button, Image Plate)> _days = new();
    private GameObject? _root;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;
    private Button _prev = null!,
        _next = null!;
    private TextMeshProUGUI _context = null!,
        _preview = null!,
        _count = null!;
    private RectTransform _badge = null!;

    internal void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.CurrentStep == null || snapshot.Phase is Idle or Exiting)
            return;
        if (_root == null)
        {
            if (
                NativeGameTypography.PrepareOwnedText(out var font)
                != NativeGameTypography.Outcome.Ready
            )
                return;
            Build(snapshot, new DesktopKit(font!));
        }
        if (!ReferenceEquals(_shown, snapshot))
        {
            Bind(snapshot);
            _shown = snapshot;
        }
        Highlight(snapshot.Phase == Ready ? snapshot.HighlightInstanceId : null);
        HandleKeys();
    }

    private void HandleKeys()
    {
        if (Keyboard.current is not { } keys)
            return;
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (
            selected != null
            && (
                selected.GetComponentInParent<TMP_InputField>()?.isFocused == true
                || selected.GetComponentInParent<InputField>()?.isFocused == true
            )
        )
            return;
        if (keys.escapeKey.wasPressedThisFrame)
        {
            if (
                CombatReplayRuntime
                    .Instance?.GetComponent<DesktopOverlayPanels>()
                    ?.OwnsEscapeThisFrame != true
            )
                _ = exit();
        }
        else if (_prev.interactable && keys.leftArrowKey.wasPressedThisFrame)
            _ = ObserveAsync(session.StepPreviousAsync());
        else if (
            _next.interactable
            && (keys.spaceKey.wasPressedThisFrame || keys.rightArrowKey.wasPressedThisFrame)
        )
            _ = ObserveAsync(session.StepNextAsync());
    }

    private void Build(FullRunReplayHudSnapshot snapshot, DesktopKit kit)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _root = new GameObject(
            "BPP.FullRunReplay",
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster)
        );
        UnityEngine.Object.DontDestroyOnLoad(_root);
        var canvas = _root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 29500;
        var scaler = _root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        var row = Box(
            _root.transform,
            "Controls",
            -Width / 2,
            0,
            Width,
            48,
            InGameTheme.WithAlpha(InGameTheme.Backdrop, .91f)
        );
        row.rectTransform.anchorMin = row.rectTransform.anchorMax = new(.5f, 1);
        _context = Label(
            Box(row.transform, "Context", 6, 6, 177, 36, InGameTheme.Chip),
            "",
            InGameTheme.AccentBright
        );
        _preview = Label(
            Box(row.transform, "Action", 190, 0, 399, 48, Color.clear),
            "",
            InGameTheme.Ink
        );
        _count = Label(
            Box(row.transform, "Count", 589, 0, 77, 48, Color.clear),
            "",
            InGameTheme.InkMuted
        );
        _prev = Control(
            "Previous",
            670,
            98,
            _chinese ? L.ResolveChinese("◀ 上一步") : "◀ Prev",
            () => session.StepPreviousAsync()
        );
        _next = Control(
            "Next",
            772,
            98,
            _chinese ? L.ResolveChinese("▶ 下一步") : "▶ Next",
            () => session.StepNextAsync(),
            true
        );
        Control("Exit", 874, 42, "X", exit);
        if (snapshot.DaySegments.Count > 0)
        {
            var width = Width / snapshot.DaySegments.Count;
            foreach (var segment in snapshot.DaySegments)
            {
                var day = segment.Day;
                var plate = Box(
                    row.transform,
                    "Day" + day,
                    _days.Count * width,
                    48,
                    width - 1,
                    26,
                    InGameTheme.Panel
                );
                var button = Click(plate, () => session.JumpToDayAsync(day));
                _days.Add((day, button, plate));
                Label(plate, "D" + day, InGameTheme.Ink);
                if (segment.PvpResult?.ToLowerInvariant() is "win" or "loss")
                {
                    var dot = Label(
                        plate,
                        "●",
                        string.Equals(segment.PvpResult, "win", StringComparison.OrdinalIgnoreCase)
                            ? InGameTheme.Success
                            : InGameTheme.Failure
                    );
                    dot.alignment = TextAlignmentOptions.MidlineRight;
                    dot.margin = new(0, 0, 4, 0);
                    dot.fontSize = 12;
                }
            }
        }
        var badge = Box(_root.transform, "Target", 0, 0, 114, 30, InGameTheme.Panel);
        badge.raycastTarget = false;
        _badge = badge.rectTransform;
        _badge.anchorMin = _badge.anchorMax = _badge.pivot = new(.5f, .5f);
        Label(
            badge,
            _chinese ? L.ResolveChinese("▼ 玩家选择") : "▼ Chosen",
            InGameTheme.AccentBright
        );

        TextMeshProUGUI Label(Image plate, string text, Color color)
        {
            var label = kit.Text(
                plate.transform,
                text,
                KitTextRole.Meta,
                color,
                TextAlignmentOptions.Center
            );
            DesktopKit.Fill(label.rectTransform);
            label.richText = false;
            label.fontSize = 17;
            NativeGameTypography.EnsureNativeTextCoverage(label, text);
            return label;
        }

        Button Control(
            string name,
            float x,
            float width,
            string text,
            Func<Task> action,
            bool primary = false
        )
        {
            var plate = Box(
                row.transform,
                name,
                x,
                4,
                width,
                40,
                primary ? InGameTheme.AccentBright : InGameTheme.Chip
            );
            Label(plate, text, primary ? InGameTheme.Backdrop : InGameTheme.Ink);
            return Click(plate, action);
        }
    }

    private static Image Box(
        Transform parent,
        string name,
        float x,
        float y,
        float width,
        float height,
        Color color
    )
    {
        var rect = DesktopKit.Rect(parent, name);
        rect.anchorMin = rect.anchorMax = rect.pivot = new(0, 1);
        rect.anchoredPosition = new(x, -y);
        rect.sizeDelta = new(width, height);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        return image;
    }

    private static Button Click(Image plate, Func<Task> action)
    {
        var button = plate.gameObject.AddComponent<Button>();
        button.targetGraphic = plate;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() => _ = ObserveAsync(action()));
        return button;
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
        NativeGameTypography.EnsureNativeTextCoverage(_context, _context.text);
        NativeGameTypography.EnsureNativeTextCoverage(_preview, _preview.text);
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
                    + upcoming.FormatUpcomingAction(
                        _chinese,
                        DesktopFullRunReplayHost.TryResolveCardName
                    )
            : _chinese ? "对局结束"
            : "Run complete";
    }

    private void Highlight(string? id)
    {
        if (
            id != null
            && DesktopFullRunReplayHost.TryGetCardWorldPosition(id) is { } world
            && Camera.main is { } camera
            && camera != null
        )
        {
            var point = camera.WorldToScreenPoint(world);
            var root = (RectTransform)_root!.transform;
            if (
                point.z > 0
                && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    root,
                    point,
                    null,
                    out var local
                )
                && root.rect.Contains(local)
            )
            {
                _badge.anchoredPosition = new(
                    Mathf.Clamp(local.x, root.rect.xMin + 57, root.rect.xMax - 57),
                    Mathf.Min(root.rect.yMax - 15, local.y + 62)
                );
                _badge.gameObject.SetActive(true);
                return;
            }
        }
        _badge.gameObject.SetActive(false);
    }

    public void Dispose()
    {
        if (_root != null)
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _shown = null;
        _days.Clear();
    }
}
