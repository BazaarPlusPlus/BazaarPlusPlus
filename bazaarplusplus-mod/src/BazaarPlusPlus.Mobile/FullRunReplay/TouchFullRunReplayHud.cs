using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ui;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.History;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal sealed class TouchFullRunReplayHud(
    FullRunReplaySession session,
    Func<Task> exit,
    Func<string, string?> resolveCardName,
    Func<FullRunReplayTargetHint, Vector3?> tryGetTargetWorldPosition,
    Func<FullRunReplayTargetHint?, bool> updateNativeHighlight,
    Func<TouchRect?> clockPanel
) : IDisposable
{
    // Strictly below native card inspection drawer (Tooltip_Mobile_P, order 150) so inspecting
    // cards slides cleanly over the replay HUD.
    internal const int SortingOrder = 149;
    private const float AnchorRetryInterval = 0.5f;
    private const float SkinRetryInterval = 0.5f;

    private readonly List<(int Day, Button Button, Image Plate)> _days = new();
    private readonly FullRunReplayDrawerState _drawerState = new();

    private GameObject? _root;
    private string? _layoutKey;
    private TouchRect? _clock;
    private TouchMetrics _metrics;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;

    private TouchPlates? _plates;
    private TouchHistoryBadges? _badges;
    private TouchCloseIcon? _closeIcon;
    private NativeSkin? _skin;
    private NativeSkinArt? _builtArt;
    private float _nextSkinCheck;

    private Button? _gearAnchor;
    private RectTransform? _gearRect;
    private Canvas? _gearCanvas;
    private float _nextAnchorCheck;
    private TouchRect? _vault;
    private float _nextVaultCheck;

    private Button _dayToggle = null!;
    private TextMeshProUGUI _dayToggleLabel = null!;
    private FullRunProgressBar _progress = null!;
    private GameObject _actionRoot = null!;
    private TextMeshProUGUI _preview = null!;
    private TextMeshProUGUI _count = null!;
    private Button _prev = null!;
    private Button _next = null!;
    private TextMeshProUGUI _nextLabel = null!;
    private GameObject _drawerRoot = null!;
    private ScrollRect _strip = null!;
    private RectTransform _badge = null!;
    private TextMeshProUGUI _actionLabel = null!;
    private Image _actionBackground = null!;
    private FullRunReplayStepKind? _actionKind;

    public void Tick()
    {
        var snapshot = session.Snapshot;
        if (snapshot.CurrentStep == null || snapshot.Phase is Idle or Exiting)
        {
            Dispose();
            return;
        }

        var port = MobilePlatform.Port;
        var rootAlive = port.IsAlive(_root);
        var gearBounds = ReadGearBounds(port);
        var vaultBounds = ReadVaultBounds(port, !rootAlive);
        var key = BuildLayoutKey(gearBounds, vaultBounds);
        var clock = clockPanel();
        var needsBuild = !rootAlive || key != _layoutKey || clock != _clock;
        NativeSkinArt? nextArt = null;
        if (needsBuild)
            nextArt = port.ReadNativeSkinArt();
        else if (TryReadChangedSkinArt(port, out var updatedArt))
        {
            needsBuild = true;
            nextArt = updatedArt;
        }
        if (needsBuild)
        {
            DestroyCanvas();
            if (port.GameFont() is not { } font)
                return;
            try
            {
                _clock = clock;
                Build(snapshot, font, gearBounds, vaultBounds, nextArt!);
                _layoutKey = key;
                _shown = null;
            }
            catch
            {
                DestroyCanvas();
                throw;
            }
        }
        if (!ReferenceEquals(_shown, snapshot))
        {
            Bind(snapshot);
            _shown = snapshot;
        }
        _progress.Tick();
        Highlight(snapshot.TargetHint(_chinese, hint => tryGetTargetWorldPosition(hint).HasValue));
    }

    private TouchRect? ReadGearBounds(IMobilePlatformPort port)
    {
        if (
            (!port.IsAlive(_gearAnchor) || !_gearAnchor.gameObject.activeInHierarchy)
            && Time.unscaledTime >= _nextAnchorCheck
        )
        {
            _nextAnchorCheck = Time.unscaledTime + AnchorRetryInterval;
            _gearAnchor = port.FindSettingsButton(out _);
            _gearRect = _gearAnchor?.GetComponent<RectTransform>();
            _gearCanvas = _gearRect?.GetComponentInParent<Canvas>()?.rootCanvas;
        }
        if (
            port.IsAlive(_gearAnchor)
            && port.IsAlive(_gearRect)
            && port.IsAlive(_gearCanvas)
            && _gearAnchor.gameObject.activeInHierarchy
        )
            return port.ScreenBounds(_gearRect, _gearCanvas, UiKit.ReferenceResolution.y);
        return null;
    }

    private TouchRect? ReadVaultBounds(IMobilePlatformPort port, bool force)
    {
        if (force || Time.unscaledTime >= _nextVaultCheck)
        {
            _nextVaultCheck = Time.unscaledTime + AnchorRetryInterval;
            _vault = port.TryReadVault(UiKit.ReferenceResolution.y, out var vault) ? vault : null;
        }
        return _vault;
    }

    private static string BuildLayoutKey(TouchRect? gear, TouchRect? vault)
    {
        var screen = TouchScreen.Key();
        var gearKey = gear is { } g
            ? $"gear {(int)MathF.Round(g.Left)},{(int)MathF.Round(g.Top)},{(int)MathF.Round(g.Width)},{(int)MathF.Round(g.Height)}"
            : "no-gear";
        var vaultKey = vault is { } v
            ? $"vault {(int)MathF.Round(v.Left)},{(int)MathF.Round(v.Top)},{(int)MathF.Round(v.Width)},{(int)MathF.Round(v.Height)}"
            : "no-vault";
        return $"{screen}|{gearKey}|{vaultKey}";
    }

    private bool TryReadChangedSkinArt(IMobilePlatformPort port, out NativeSkinArt changedArt)
    {
        changedArt = null!;
        if (_builtArt == null)
        {
            changedArt = port.ReadNativeSkinArt();
            return true;
        }
        var lostBuilt = NativeSkinArtChange.HasLostBuiltSprite(_builtArt, port);
        var allPresent =
            port.IsAlive(_builtArt.Button)
            && port.IsAlive(_builtArt.Selected)
            && port.IsAlive(_builtArt.Frame)
            && port.IsAlive(_builtArt.TagFrame);
        if (!lostBuilt && (allPresent || Time.unscaledTime < _nextSkinCheck))
            return false;

        _nextSkinCheck = Time.unscaledTime + SkinRetryInterval;
        var latest = port.ReadNativeSkinArt();
        if (!NativeSkinArtChange.NeedsRebuild(_builtArt, latest, port))
            return false;

        changedArt = latest;
        return true;
    }

    private void Build(
        FullRunReplayHudSnapshot snapshot,
        TMP_FontAsset font,
        TouchRect? gear,
        TouchRect? vault,
        NativeSkinArt rawArt
    )
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _root = UiKit.CreateOverlayCanvas("BPP.FullRunReplay", SortingOrder);
        var m = _metrics = TouchScreen.Read();
        var port = MobilePlatform.Port;
        _plates ??= TouchPlates.TryLoad();
        _badges ??= TouchHistoryBadges.TryLoad();
        _closeIcon ??= new TouchCloseIcon();
        _builtArt = new NativeSkinArt(
            port.IsAlive(rawArt.Button) ? rawArt.Button : null,
            port.IsAlive(rawArt.Selected) ? rawArt.Selected : null,
            port.IsAlive(rawArt.Frame) ? rawArt.Frame : null,
            port.IsAlive(rawArt.TagFrame) ? rawArt.TagFrame : null
        );
        _nextSkinCheck = Time.unscaledTime + SkinRetryInterval;
        _skin = new NativeSkin(_builtArt, _plates, HistoryHeaderArtwork.TouchMultiplier(m));

        var layout = TouchHudLayout.FullRunReplay(m, gear, _clock, vault);
        BuildBottomPlaque(font, m, layout.Plaque);
        BuildActionBar(font, m, layout.Action);
        BuildDayDrawer(snapshot, font, m, layout.Drawer);
        BuildTopRightExitButton(m, layout, gear);
        BuildTargetBadge(font, m);
    }

    private void BuildBottomPlaque(TMP_FontAsset font, TouchMetrics m, TouchRect area)
    {
        var plaque = TouchScreen.Child("Plaque", _root!.transform, area);
        DrawBronzeSurface(plaque, m);

        var row = TouchHudLayout.FullRunRow(m, area);
        var toggleRect = TouchScreen.Child("DayToggle", plaque, row.Toggle);
        var toggleVisual = UiKit.Rect(
            "Chip",
            toggleRect,
            Vector2.zero,
            Vector2.one,
            new(0, m.Dp(5)),
            new(0, -m.Dp(5))
        );
        var togglePlate = _skin!.Tag(toggleVisual);
        UiKit.HitArea(toggleRect);
        _dayToggle = toggleRect.gameObject.AddComponent<Button>();
        _dayToggle.targetGraphic = togglePlate;
        _dayToggle.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(_dayToggle, "full_run.days_toggle", ToggleDayDrawer);
        _dayToggleLabel = Label(toggleVisual, font, m.Sp(13), InGameTheme.AccentBright);
        _dayToggleLabel.text = "D1 · 0h ▲";

        Divider(plaque, row.LeftDivider);
        Divider(plaque, row.RightDivider);
        var track = TouchScreen.Child("Progress", plaque, row.Progress);
        _progress = new FullRunProgressBar(track, m.Dp(1));
        var countRect = TouchScreen.Child("Count", plaque, row.Count);
        _count = Label(countRect, font, m.Sp(12), InGameTheme.InkMuted, TextAlignmentOptions.Right);

        var prevRect = TouchScreen.Child("Previous", plaque, row.Previous);
        var prevControl = _skin.Button(
            prevRect,
            font,
            "◀",
            m.Sp(14),
            m.Dp(4),
            () =>
                UiActions.Run(
                    "full_run.previous",
                    () => _ = ObserveAsync(session.StepPreviousAsync())
                )
        );
        prevControl.Button.navigation = new Navigation { mode = Navigation.Mode.None };
        StyleHudText(prevControl.Label, m);
        MobilePlatform.Port.CoverText(prevControl.Label);
        _prev = prevControl.Button;

        var nextRect = TouchScreen.Child("Next", plaque, row.Next);
        var nextControl = _skin.Button(
            nextRect,
            font,
            _chinese ? L.ResolveChinese("▶ 下一步") : "▶ Next",
            m.Sp(14),
            m.Dp(4),
            () => UiActions.Run("full_run.next", () => _ = ObserveAsync(session.StepNextAsync()))
        );
        nextControl.Button.navigation = new Navigation { mode = Navigation.Mode.None };
        _skin.Select(nextControl.Background, selected: true);
        nextControl.Label.color = InGameTheme.InkBright;
        StyleHudText(nextControl.Label, m);
        MobilePlatform.Port.CoverText(nextControl.Label);
        _next = nextControl.Button;
        _nextLabel = nextControl.Label;
    }

    private void BuildActionBar(TMP_FontAsset font, TouchMetrics m, TouchRect area)
    {
        var action = TouchScreen.Child("Action", _root!.transform, area);
        _actionRoot = action.gameObject;
        DrawBronzeSurface(action, m);
        // The read-only strip must not intercept taps on the board.
        action.GetComponent<Image>().raycastTarget = false;
        _preview = Label(action, font, m.Sp(13), InGameTheme.Ink);
        UiKit.InsetLabel(_preview.rectTransform, m.Dp(12));
        MobilePlatform.Port.SetWordWrapping(_preview, false);
        _preview.maxVisibleLines = 1;
    }

    private void BuildDayDrawer(
        FullRunReplayHudSnapshot snapshot,
        TMP_FontAsset font,
        TouchMetrics m,
        TouchRect area
    )
    {
        var drawer = TouchScreen.Child("DayDrawer", _root!.transform, area);
        _drawerRoot = drawer.gameObject;
        DrawBronzeSurface(drawer, m);

        var pad = m.Dp(4);
        var innerW = Math.Max(m.MinTarget, area.Width - 2 * pad);
        var innerH = area.Height;
        var (scroll, content) = TouchHistoryUi.Scroll(
            drawer,
            "Days",
            new(pad, 0, innerW, innerH),
            horizontal: true
        );
        _strip = scroll;

        var count = snapshot.DaySegments.Count;
        var dayWidth = Math.Max(m.MinTarget, innerW / Math.Max(1, count));
        var gap = m.Dp(2);
        content.sizeDelta = new(dayWidth * count, innerH);
        foreach (var segment in snapshot.DaySegments)
        {
            var day = segment.Day;
            var cell = TouchScreen.Child(
                "Day" + day,
                content,
                new(_days.Count * dayWidth, 0, dayWidth, innerH)
            );
            var hit = UiKit.HitArea(cell);
            var button = cell.gameObject.AddComponent<Button>();
            button.targetGraphic = hit;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            UiActions.OnTap(
                button,
                "full_run.day",
                () =>
                {
                    _drawerState.OnDaySelected();
                    ApplyDrawerVisibility();
                    _ = ObserveAsync(session.JumpToDayAsync(day));
                }
            );
            var plateRect = TouchScreen.Child(
                "Segment",
                cell,
                new(0, m.Dp(6), Math.Max(m.Dp(24), dayWidth - gap), innerH - m.Dp(12))
            );
            var plate = UiKit.Fill(plateRect, UiKit.ButtonColor, false);
            _skin!.Select(plate, selected: false);
            _days.Add((day, button, plate));

            var hasOutcome = segment.PvpResult?.ToLowerInvariant() is "win" or "loss";
            var textRect = hasOutcome
                ? UiKit.Rect(
                    "LabelBox",
                    plateRect,
                    Vector2.zero,
                    Vector2.one,
                    new(m.Dp(4), 0),
                    new(-m.Dp(16), 0)
                )
                : UiKit.Rect(
                    "LabelBox",
                    plateRect,
                    Vector2.zero,
                    Vector2.one,
                    Vector2.zero,
                    Vector2.zero
                );
            var text = Label(textRect, font, m.Sp(12), InGameTheme.Ink);
            text.text = "D" + day;

            if (hasOutcome)
            {
                var won = string.Equals(
                    segment.PvpResult,
                    "win",
                    StringComparison.OrdinalIgnoreCase
                );
                var badgeSprite = won ? _badges?.Win : _badges?.Loss;
                if (badgeSprite != null)
                {
                    var iconRect = UiKit.Fixed(
                        "Result",
                        plateRect,
                        new(1f, 0.5f),
                        new(-m.Dp(4), 0f),
                        new(m.Dp(14), m.Dp(14))
                    );
                    var icon = UiKit.Fill(iconRect, Color.white, false);
                    icon.sprite = badgeSprite;
                    icon.preserveAspect = true;
                }
                else
                {
                    var dotRect = UiKit.Fixed(
                        "Result",
                        plateRect,
                        new(1f, 0.5f),
                        new(-m.Dp(4), 0f),
                        new(m.Dp(12), m.Dp(16))
                    );
                    Label(
                        dotRect,
                        font,
                        m.Sp(12),
                        won ? InGameTheme.Success : InGameTheme.Failure
                    ).text = "●";
                }
            }
        }

        ApplyDrawerVisibility();
    }

    private void BuildTopRightExitButton(
        TouchMetrics m,
        FullRunReplayHudLayout layout,
        TouchRect? gear
    )
    {
        var port = MobilePlatform.Port;
        var exitRect = TouchScreen.Child("ExitButton", _root!.transform, layout.ExitButton);
        if (
            layout.ExitAnchoredToGear
            && gear is { } g
            && port.IsAlive(_gearAnchor)
            && port.IsAlive(_gearRect)
            && port.IsAlive(_gearCanvas)
        )
        {
            var art = port.ReadRoundArt(_gearAnchor, _gearRect, _gearCanvas);
            if (art.Layers.Count > 0)
            {
                TouchRoundControl.Create(
                    exitRect,
                    art,
                    _closeIcon!.Sprite,
                    new(g.Width, g.Height),
                    "full_run.exit",
                    () => _ = ObserveAsync(exit())
                );
                return;
            }
        }

        // Resilient fallback: always keep a clickable native bronze Exit button at top-right.
        UiKit.HitArea(exitRect);
        var bgRect = UiKit.Rect(
            "FallbackPlate",
            exitRect,
            Vector2.zero,
            Vector2.one,
            Vector2.one * m.Dp(2),
            -Vector2.one * m.Dp(2)
        );
        var bg = UiKit.Fill(bgRect, UiKit.ButtonColor, false);
        _skin!.Select(bg, selected: false);
        var iconSide = Math.Min(layout.ExitButton.Width, layout.ExitButton.Height) * 0.46f;
        var iconRect = UiKit.Fixed(
            "Icon",
            exitRect,
            new(0.5f, 0.5f),
            Vector2.zero,
            new(iconSide, iconSide)
        );
        var icon = UiKit.Fill(iconRect, Color.white, false);
        icon.sprite = _closeIcon!.Sprite;
        icon.preserveAspect = true;
        AddShadow(iconRect.gameObject, m);
        var button = exitRect.gameObject.AddComponent<Button>();
        button.targetGraphic = bg;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        UiActions.OnTap(button, "full_run.exit", () => _ = ObserveAsync(exit()));
    }

    private void BuildTargetBadge(TMP_FontAsset font, TouchMetrics m)
    {
        _badge = TouchScreen.Child("Target", _root!.transform, new(0, 0, m.Dp(72), m.Dp(25)));
        _actionBackground = _skin!.Tag(_badge);
        _actionLabel = Label(_badge, font, m.Sp(13), InGameTheme.Outline);
        _actionLabel.richText = false;
        _actionLabel.raycastTarget = false;
        _actionKind = null;
        _badge.gameObject.SetActive(false);
    }

    private void Divider(Transform parent, TouchRect area) =>
        UiKit.Fill(
            TouchScreen.Child("Divider", parent, area),
            InGameTheme.WithAlpha(InGameTheme.RuleStrong, 0.65f),
            false
        );

    private TextMeshProUGUI Label(
        Transform parent,
        TMP_FontAsset font,
        float fontSize,
        Color color,
        TextAlignmentOptions alignment = TextAlignmentOptions.Center
    )
    {
        var label = UiKit.Text(
            UiKit.Rect("Label", parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
            font,
            "",
            fontSize,
            alignment,
            color
        );
        label.richText = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        StyleHudText(label, _metrics);
        return label;
    }

    private static void StyleHudText(TextMeshProUGUI label, TouchMetrics m)
    {
        label.outlineColor = InGameTheme.Outline;
        label.outlineWidth = 0.18f;
        AddShadow(label.gameObject, m);
    }

    private static void AddShadow(GameObject target, TouchMetrics m)
    {
        var shadow = target.AddComponent<Shadow>();
        shadow.effectColor = InGameTheme.WithAlpha(InGameTheme.Outline, 0.85f);
        shadow.effectDistance = new Vector2(m.Dp(1), -m.Dp(1));
    }

    private void ToggleDayDrawer()
    {
        _drawerState.Toggle(_days.Count);
        ApplyDrawerVisibility();
        if (_shown?.CurrentStep is { } step)
            UpdateDayToggleLabel(step);
    }

    private void ApplyDrawerVisibility()
    {
        var port = MobilePlatform.Port;
        if (port.IsAlive(_actionRoot))
            _actionRoot.SetActive(_drawerState.ShowAction);
        if (port.IsAlive(_drawerRoot))
            _drawerRoot.SetActive(_drawerState.IsExpanded);
    }

    private void UpdateDayToggleLabel(FullRunReplayStep step)
    {
        _dayToggleLabel.text = FullRunReplayHudText.FormatDayToggle(
            step,
            _days.Count > 0,
            _drawerState.IsExpanded
        );
        MobilePlatform.Port.CoverText(_dayToggleLabel);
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
        _drawerState.OnPhaseChanged(s.Phase);
        ApplyDrawerVisibility();

        var step = s.CurrentStep!;
        UpdateDayToggleLabel(step);

        _preview.text = Localize(FullRunReplayHudText.FormatPreview(s, _chinese, resolveCardName));
        MobilePlatform.Port.CoverText(_preview);
        _progress.Set(s.StepProgress);
        _count.text = $"{s.StepNumber}/{Math.Max(0, s.TotalSteps)}";

        _nextLabel.text = Localize(FullRunReplayHudText.FormatNextButton(s, _chinese));
        MobilePlatform.Port.CoverText(_nextLabel);

        _prev.interactable = s.CanStepPrev;
        _next.interactable = s.CanStepNext || s.Phase.IsPlayingCombat();
        _dayToggle.interactable = _days.Count > 0 && s.Phase is Ready or Faulted;

        for (var i = 0; i < _days.Count; i++)
        {
            var (day, button, plate) = _days[i];
            var current = day == step.Day;
            button.interactable = s.Phase is Ready or Faulted;
            _skin!.Select(plate, current);
            if (current && _shown?.CurrentStep?.Day != day && _days.Count > 1)
                _strip.horizontalNormalizedPosition = (float)i / (_days.Count - 1);
        }
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

    private void Highlight(FullRunReplayTargetHint? hint)
    {
        updateNativeHighlight(hint);
        if (hint is not { } action)
        {
            _badge.gameObject.SetActive(false);
            return;
        }
        if (_actionKind != action.Kind)
        {
            _actionKind = action.Kind;
            _actionLabel.text = Localize(action.Label);
            var tint = action.Kind switch
            {
                FullRunReplayStepKind.SelectItem => InGameTheme.Success,
                FullRunReplayStepKind.SellCard => InGameTheme.Failure,
                FullRunReplayStepKind.MoveItem => InGameTheme.Pending,
                FullRunReplayStepKind.CommitToPedestal => InGameTheme.HeroJules,
                FullRunReplayStepKind.Reroll => InGameTheme.AccentBright,
                _ => InGameTheme.TierGold,
            };
            _actionBackground.color = tint;
            MobilePlatform.Port.CoverText(_actionLabel);
            _badge.sizeDelta = new Vector2(_metrics.Dp(_chinese ? 45 : 78), _badge.sizeDelta.y);
        }
        if (
            tryGetTargetWorldPosition(action) is { } world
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
                    -Math.Max(
                        safe.Top,
                        y - _metrics.Dp(action.Kind == FullRunReplayStepKind.Reroll ? 38 : 62)
                    )
                );
                _badge.gameObject.SetActive(true);
                return;
            }
        }
        _badge.gameObject.SetActive(false);
    }

    private void DrawBronzeSurface(RectTransform rect, TouchMetrics m)
    {
        if (_builtArt?.Frame is { } frame && MobilePlatform.Port.IsAlive(frame))
        {
            UiKit.HitArea(rect);
            var inset = m.Dp(4);
            var backing = UiKit.Rect(
                "Backing",
                rect,
                Vector2.zero,
                Vector2.one,
                new Vector2(inset, inset),
                new Vector2(-inset, -inset)
            );
            var fill = InGameTheme.Panel;
            fill.a = 0.96f;
            UiKit.Fill(backing, fill, false);

            var frameRect = UiKit.Rect(
                "FrameArt",
                rect,
                Vector2.zero,
                Vector2.one,
                Vector2.zero,
                Vector2.zero
            );
            var image = UiKit.Fill(frameRect, Color.white, false);
            image.sprite = frame;
            image.type = Image.Type.Sliced;
            image.fillCenter = true;
            return;
        }
        _skin!.Frame(rect, InGameTheme.Panel);
    }

    private void DestroyCanvas()
    {
        if (MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _layoutKey = null;
        _builtArt = null;
        _shown = null;
        _days.Clear();
    }

    public void Dispose()
    {
        updateNativeHighlight(null);
        _drawerState.Collapse();
        DestroyCanvas();
        _plates?.Dispose();
        _plates = null;
        _badges?.Dispose();
        _badges = null;
        _closeIcon?.Dispose();
        _closeIcon = null;
        _skin = null;
        _gearAnchor = null;
        _gearRect = null;
        _gearCanvas = null;
        _vault = null;
        _nextVaultCheck = 0f;
    }
}
