using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ui;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal interface IFullRunReplayHud : IDisposable
{
    void Tick();
}

internal sealed class TouchFullRunReplayHud(
    FullRunReplaySession session,
    Func<Task> exit,
    Func<string, string?> resolveCardName,
    Func<FullRunReplayTargetHint, bool> isVisible,
    Func<FullRunReplayTargetHint?, bool> updateNativeHighlight,
    Func<Func<Vector2, bool>, FullRunReplayStudyGuess?> readTap,
    Func<TouchRect?> clockPanel
) : IFullRunReplayHud
{
    // Strictly below native card inspection drawer (Tooltip_Mobile_P, order 150) so inspecting
    // cards slides cleanly over the replay HUD.
    internal const int SortingOrder = 149;
    private const float AnchorRetryInterval = 0.5f;
    private const float SkinRetryInterval = 0.5f;

    private readonly FullRunReplayTransport transport = new(session, exit);
    private readonly FullRunLoading loading = new();
    private FullRunUpperRow upper = null!;
    private readonly List<Image> frames = new();
    private readonly List<Image> ring = new();
    private readonly List<(Image Plate, bool Selected)> plates = new();
    private RectTransform plaque = null!,
        action = null!,
        drawer = null!,
        exitRect = null!,
        track = null!,
        firstRule = null!,
        secondRule = null!;
    private Image exitPlate = null!,
        exitIcon = null!;
    private bool expanded;
    private GameObject? _root;
    private FullRunReplayHudKey? _layoutKey;
    private TouchRect? _clock;
    private TouchMetrics _metrics;
    private FullRunReplayHudSnapshot? _shown;
    private bool _chinese;

    private TouchPlates? _plates;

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

    private TextMeshProUGUI _count = null!;
    private Button _prev = null!;
    private Button _next = null!;
    private TextMeshProUGUI _nextLabel = null!;

    internal TouchRect? ClockPanel => clockPanel();

    public bool TryCollapseDrawer() => transport.Drawer.TryCollapse();

    private bool IsPointerOverReplayHud(Vector2 point) =>
        RectTransformUtility.RectangleContainsScreenPoint(plaque, point)
        || RectTransformUtility.RectangleContainsScreenPoint(action, point)
        || RectTransformUtility.RectangleContainsScreenPoint(exitRect, point);

    public void Tick()
    {
        var snapshot = session.Snapshot;
        var port = MobilePlatform.Port;
        if (snapshot.Phase == Starting)
        {
            if (port.GameFont() is { } font)
                loading.Show(snapshot, font, port.CoverText);
            return;
        }
        loading.Dispose();
        if (snapshot.CurrentStep == null || snapshot.Phase is Idle or Exiting)
        {
            Dispose();
            return;
        }
        var alive = port.IsAlive(_root);
        var gear = ReadGearBounds(port);
        var vault = ReadVaultBounds(port, !alive);
        var key = BuildLayoutKey(gear, vault);
        var clock = ClockPanel;
        var build = !alive || key.Screen != _layoutKey?.Screen;
        var relayout = build || key != _layoutKey || clock != _clock;
        if (build)
        {
            DestroyCanvas();
            if (port.GameFont() is not { } font)
                return;
            _metrics = TouchScreen.Read();
            _plates ??= TouchPlates.TryLoad();
            _closeIcon ??= new TouchCloseIcon();
            SetSkin(port, port.ReadNativeSkinArt());
            Build(snapshot, font, _metrics);
        }
        else if (TryReadChangedSkinArt(port, out var art))
        {
            SetSkin(port, art);
            relayout = true;
        }
        if (relayout)
        {
            Place(TouchHudLayout.FullRunReplay(_metrics, gear, clock, vault), gear);
            _layoutKey = key;
            _clock = clock;
        }
        if (!ReferenceEquals(_shown, snapshot))
            transport.UpdateDrawer(snapshot);
        if (!ReferenceEquals(_shown, snapshot) || expanded != transport.Drawer.IsExpanded)
        {
            Bind(snapshot);
            expanded = transport.Drawer.IsExpanded;
            _shown = snapshot;
        }
        if (
            FullRunReplayStudyController.CanReadTouchInput(
                transport.Study.AwaitingGuess,
                expanded,
                port.OpenPanelId,
                port.ReadNativeHud().HasPopup
            ) && readTap(IsPointerOverReplayHud) is { } guess
        )
            transport.Study.Tap(guess, Time.unscaledTime, resolveCardName);
        var hint = transport.Study.TargetHint(_chinese, isVisible);
        updateNativeHighlight(hint);
        upper.Tick(snapshot, hint);
        _progress.Set(
            ReplayTrack.Position(transport.ScrubIndex ?? snapshot.CurrentIndex, snapshot.TotalSteps)
        );
        _progress.Tick();
        transport.Tick(Time.unscaledDeltaTime);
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

    private static FullRunReplayHudKey BuildLayoutKey(TouchRect? gear, TouchRect? vault) =>
        FullRunReplayHudKey.Create(TouchScreen.Key(), gear, vault);

    private bool TryReadChangedSkinArt(IMobilePlatformPort port, out NativeSkinArt changedArt)
    {
        changedArt = null!;
        if (_builtArt == null)
        {
            changedArt = port.ReadNativeSkinArt();
            return true;
        }
        var lostBuilt = NativeSkinArtChange.HasLostBuiltSprite(_builtArt, port);
        if (!lostBuilt && Time.unscaledTime < _nextSkinCheck)
            return false;

        _nextSkinCheck = Time.unscaledTime + SkinRetryInterval;
        var latest = port.ReadNativeSkinArt();
        if (!lostBuilt && !port.IsAlive(latest.Frame) && port.IsAlive(_builtArt.Frame))
            return false;
        if (!NativeSkinArtChange.NeedsRebuild(_builtArt, latest, port))
            return false;

        changedArt = latest;
        return true;
    }

    private void SetSkin(IMobilePlatformPort port, NativeSkinArt rawArt)
    {
        _builtArt = new NativeSkinArt(
            port.IsAlive(rawArt.Button) ? rawArt.Button : null,
            port.IsAlive(rawArt.Selected) ? rawArt.Selected : null,
            port.IsAlive(rawArt.Frame) ? rawArt.Frame : null,
            port.IsAlive(rawArt.TagFrame) ? rawArt.TagFrame : null
        );
        _nextSkinCheck = Time.unscaledTime + SkinRetryInterval;
        _skin = new NativeSkin(_builtArt, _plates, HistoryHeaderArtwork.TouchMultiplier(_metrics));
        foreach (var frame in frames)
        {
            frame.sprite = _builtArt.Frame;
            frame.enabled = port.IsAlive(_builtArt.Frame);
        }
        foreach (var entry in plates)
            _skin.Select(entry.Plate, entry.Selected);
        if (port.IsAlive(_dayToggle) && port.IsAlive(_builtArt.TagFrame))
            _dayToggle.targetGraphic.GetComponent<Image>().sprite = _builtArt.TagFrame;
        upper?.Shape(_builtArt.TagFrame);
        upper?.RefreshSelection();
    }

    private void Build(FullRunReplayHudSnapshot snapshot, TMP_FontAsset font, TouchMetrics m)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _root = UiKit.CreateOverlayCanvas("BPP.FullRunReplay", SortingOrder);
        plaque = Surface("Plaque");
        action = Surface("Action");
        drawer = Surface("DayDrawer");
        BuildBottomPlaque(font, m, new(0, 0, m.Dp(620), m.MinTarget));
        FullRunUpperRow.Control Button(RectTransform box, string text, Action tap)
        {
            var control = _skin!.Button(
                box,
                font,
                Localize(text),
                m.Sp(11),
                m.Dp(1),
                () => UiActions.Run("full_run.transport", tap)
            );
            control.Button.navigation = new Navigation { mode = Navigation.Mode.None };
            StyleHudText(control.Label, m);
            MobilePlatform.Port.CoverText(control.Label);
            plates.Add((control.Background, false));
            return new(control.Button, control.Label, on => _skin.Select(control.Background, on));
        }
        TextMeshProUGUI Text(RectTransform box)
        {
            var text = Label(box, font, m.Sp(12), InGameTheme.Ink);
            MobilePlatform.Port.SetWordWrapping(text, true);
            text.maxVisibleLines = 1;
            return text;
        }
        upper = new(
            action,
            drawer,
            transport,
            snapshot,
            _chinese,
            m.Dp(1),
            true,
            Button,
            Text,
            MobilePlatform.Port.CoverText,
            resolveCardName
        );
        upper.Shape(_builtArt!.TagFrame);
        BuildExit();
    }

    private RectTransform Surface(string name)
    {
        var rect = TouchScreen.Child(name, _root!.transform, default);
        UiKit.Fill(rect, InGameTheme.Panel, false);
        var frame = UiKit.Fill(
            UiKit.Rect("Frame", rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
            Color.white,
            false
        );
        frame.type = Image.Type.Sliced;
        frame.sprite = _builtArt!.Frame;
        frame.enabled = MobilePlatform.Port.IsAlive(frame.sprite);
        frames.Add(frame);
        return rect;
    }

    private void BuildBottomPlaque(TMP_FontAsset font, TouchMetrics m, TouchRect area)
    {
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
        UiActions.OnTap(
            _dayToggle,
            "full_run.days_toggle",
            () => transport.Drawer.Toggle(session.Snapshot.DaySegments.Count)
        );
        _dayToggleLabel = Label(toggleVisual, font, m.Sp(13), InGameTheme.AccentBright);
        _dayToggleLabel.text = "D1 · 0h ▲";

        firstRule = Divider(plaque, row.LeftDivider);
        secondRule = Divider(plaque, row.RightDivider);
        track = TouchScreen.Child("Progress", plaque, row.Progress);
        _progress = new FullRunProgressBar(
            track,
            m.Dp(1),
            session.Snapshot,
            transport,
            MobilePlatform.Port.BindScrub
        );
        var countRect = TouchScreen.Child("Count", plaque, row.Count);
        _count = Label(countRect, font, m.Sp(12), InGameTheme.InkMuted, TextAlignmentOptions.Right);

        var prevRect = TouchScreen.Child("Previous", plaque, row.Previous);
        var prevControl = _skin.Button(
            prevRect,
            font,
            _chinese ? L.ResolveChinese("◀ 上一步") : "◀ Prev",
            m.Sp(12),
            m.Dp(4),
            () => UiActions.Run("full_run.previous", transport.Previous)
        );
        prevControl.Button.navigation = new Navigation { mode = Navigation.Mode.None };
        StyleHudText(prevControl.Label, m);
        MobilePlatform.Port.CoverText(prevControl.Label);
        plates.Add((prevControl.Background, false));
        _prev = prevControl.Button;

        var nextRect = TouchScreen.Child("Next", plaque, row.Next);
        var nextControl = _skin.Button(
            nextRect,
            font,
            _chinese ? L.ResolveChinese("下一步 ▶") : "Next ▶",
            m.Sp(12),
            m.Dp(4),
            () => UiActions.Run("full_run.next", transport.Next)
        );
        nextControl.Button.navigation = new Navigation { mode = Navigation.Mode.None };
        _skin.Select(nextControl.Background, selected: true);
        nextControl.Label.color = InGameTheme.InkBright;
        StyleHudText(nextControl.Label, m);
        MobilePlatform.Port.CoverText(nextControl.Label);
        plates.Add((nextControl.Background, true));
        _next = nextControl.Button;
        _nextLabel = nextControl.Label;
    }

    private void BuildExit()
    {
        exitRect = TouchScreen.Child("Exit", _root!.transform, default);
        UiKit.HitArea(exitRect);
        exitPlate = UiKit.Fill(
            UiKit.Rect("Fallback", exitRect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
            Color.white,
            false
        );
        _skin!.Select(exitPlate, false);
        plates.Add((exitPlate, false));
        exitIcon = UiKit.Fill(
            UiKit.Fixed("Close", exitRect, new(.5f, .5f), Vector2.zero, Vector2.zero),
            Color.white,
            false
        );
        exitIcon.sprite = _closeIcon!.Sprite;
        exitIcon.preserveAspect = true;
        AddShadow(exitIcon.gameObject, _metrics);
        var button = exitRect.gameObject.AddComponent<Button>();
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.targetGraphic = exitIcon;
        UiActions.OnTap(button, "full_run.exit", transport.Exit);
    }

    private void Place(FullRunReplayHudLayout layout, TouchRect? gear)
    {
        TouchScreen.Place(plaque, layout.Plaque);
        TouchScreen.Place(action, layout.Action);
        TouchScreen.Place(drawer, layout.Drawer);
        TouchScreen.Place(exitRect, layout.ExitButton);
        var row = TouchHudLayout.FullRunRow(_metrics, layout.Plaque);
        TouchScreen.Place(_dayToggle.GetComponent<RectTransform>(), row.Toggle);
        TouchScreen.Place(firstRule, row.LeftDivider);
        TouchScreen.Place(secondRule, row.RightDivider);
        TouchScreen.Place(track, row.Progress);
        TouchScreen.Place(_count.transform.parent.GetComponent<RectTransform>(), row.Count);
        TouchScreen.Place(_prev.GetComponent<RectTransform>(), row.Previous);
        TouchScreen.Place(_next.GetComponent<RectTransform>(), row.Next);
        var port = MobilePlatform.Port;
        var used = 0;
        var size = layout.ExitButton.Width;
        if (
            gear is { } g
            && layout.ExitAnchoredToGear
            && port.IsAlive(_gearAnchor)
            && port.IsAlive(_gearRect)
            && port.IsAlive(_gearCanvas)
        )
        {
            var art = port.ReadRoundArt(_gearAnchor, _gearRect, _gearCanvas);
            size = Math.Min(g.Width, g.Height);
            foreach (var layer in art.Layers)
            {
                if (used == ring.Count)
                    ring.Add(
                        UiKit.Fill(TouchScreen.Child("Ring", exitRect, default), Color.white, false)
                    );
                var image = ring[used++];
                var b = layer.Bounds;
                TouchScreen.Place(
                    image.rectTransform,
                    new(
                        (layout.ExitButton.Width - g.Width) / 2 + b.Left * g.Width,
                        (layout.ExitButton.Height - g.Height) / 2 + b.Top * g.Height,
                        b.Width * g.Width,
                        b.Height * g.Height
                    )
                );
                image.color = layer.Color;
                image.sprite = layer.Sprite;
                image.enabled = true;
            }
        }
        for (var i = used; i < ring.Count; i++)
            ring[i].enabled = false;
        exitPlate.enabled = used == 0;
        exitIcon.rectTransform.sizeDelta = Vector2.one * (size * .48f);
        exitIcon.transform.SetAsLastSibling();
    }

    private static RectTransform Divider(Transform parent, TouchRect area) =>
        UiKit
            .Fill(
                TouchScreen.Child("Divider", parent, area),
                InGameTheme.WithAlpha(InGameTheme.RuleStrong, .65f),
                false
            )
            .rectTransform;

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

    private void UpdateDayToggleLabel(FullRunReplayStep step)
    {
        _dayToggleLabel.text = FullRunReplayHudText.FormatDayToggle(
            step,
            session.Snapshot.DaySegments.Count > 0,
            transport.Drawer.IsExpanded
        );
        MobilePlatform.Port.CoverText(_dayToggleLabel);
    }

    private void Bind(FullRunReplayHudSnapshot s)
    {
        UpdateDayToggleLabel(s.CurrentStep!);
        _count.text = $"{s.StepNumber}/{Math.Max(0, s.TotalSteps)}";

        _nextLabel.text = Localize(FullRunReplayHudText.FormatNextButton(s, _chinese));
        MobilePlatform.Port.CoverText(_nextLabel);

        _prev.interactable = s.CanStepPrev;
        _next.interactable = s.CanStepNext || s.Phase.IsPlayingCombat();
        _dayToggle.interactable = session.Snapshot.DaySegments.Count > 0 && s.CanNavigate;
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

    private void DestroyCanvas()
    {
        if (_root is not null && MobilePlatform.Port.IsAlive(_root))
            UnityEngine.Object.Destroy(_root);
        _root = null;
        _layoutKey = null;
        _builtArt = null;
        _shown = null;
        frames.Clear();
        plates.Clear();
        ring.Clear();
        upper = null!;
        _dayToggle = null!;
    }

    public void Dispose()
    {
        updateNativeHighlight(null);
        loading.Dispose();
        transport.Reset();
        DestroyCanvas();
        _plates?.Dispose();
        _plates = null;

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
