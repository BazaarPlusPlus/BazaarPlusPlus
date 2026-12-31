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
    IStudyTouchInput studyInput,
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
    private FullRunReplayCard card = null!;
    private readonly List<Image> frames = new();
    private readonly List<Image> ring = new();
    private readonly List<(Image Plate, bool Selected)> plates = new();
    private RectTransform panel = null!,
        tab = null!,
        exitRect = null!;
    private Image exitPlate = null!,
        exitIcon = null!;

    private GameObject? _root;
    private StudyDragPill? dragPill;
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
    private TouchRect? _board;
    private float _nextBoardCheck;

    internal TouchRect? ClockPanel => clockPanel();

    public bool TryCollapseDrawer() => transport.Drawer.TryCollapse();

    private bool IsPointerOverReplayHud(Vector2 point) =>
        RectTransformUtility.RectangleContainsScreenPoint(card.ActiveSurface, point)
        || RectTransformUtility.RectangleContainsScreenPoint(exitRect, point);

    public void Tick()
    {
        var snapshot = session.Snapshot;
        var port = MobilePlatform.Port;
        if (snapshot.Phase == Starting)
        {
            studyInput.Cancel();
            dragPill?.Hide();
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
        var board = ReadBoardBounds(port, !alive);
        var key = FullRunReplayHudKey.Create(TouchScreen.Key(), gear, vault, board);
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
        if (!ReferenceEquals(_shown, snapshot))
            transport.UpdateDrawer(snapshot);
        _shown = snapshot;
        if (
            !build
            && FullRunReplayStudyController.CanReadTouchInput(
                transport.Study.AwaitingGuess,
                transport.Drawer.IsExpanded,
                port.OpenPanelId,
                port.ReadNativeHud().HasPopup
            )
        )
        {
            var top = board?.ScreenTopY(Screen.height, UiKit.ReferenceResolution.y);
            var outcome = studyInput.UpdateTouch(IsPointerOverReplayHud, top, _chinese);
            dragPill!.Sync(outcome.Drag);
            if (outcome.Guess is { } guess)
            {
                if (outcome.IsDragCommit)
                    transport.Study.SubmitGuess(guess, resolveCardName);
                else
                    transport.Study.Tap(guess, Time.unscaledTime, resolveCardName);
            }
        }
        else
        {
            studyInput.Cancel();
            dragPill?.Hide();
        }
        var hint = transport.Study.TargetHint(_chinese, isVisible);
        updateNativeHighlight(hint);
        if (card.Tick(snapshot, hint) || relayout)
        {
            var layout = TouchHudLayout.FullRunReplay(
                _metrics,
                gear,
                clock,
                vault,
                card.Height,
                board
            );
            TouchScreen.Place(panel, layout.Card);
            TouchScreen.Place(tab, layout.CollapsedTab);
            card.Fit(layout.Card.Width, layout.Card.Height);
            if (relayout)
                PlaceExit(layout, gear);
            _layoutKey = key;
            _clock = clock;
        }
        if (!studyInput.IsDragging)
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

    private TouchRect? ReadBoardBounds(IMobilePlatformPort port, bool force)
    {
        if (force || _board == null || Time.unscaledTime >= _nextBoardCheck)
        {
            _nextBoardCheck = Time.unscaledTime + AnchorRetryInterval;
            _board = port.TryReadPlayerBoard(UiKit.ReferenceResolution.y, out var board)
                ? board
                : null;
        }
        return _board;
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
        _skin = new NativeSkin(
            _builtArt,
            _plates,
            HistoryHeaderArtwork.BorderPixels / HistoryHeaderArtwork.ButtonBorder
        );
        foreach (var frame in frames)
        {
            frame.sprite = _builtArt.Frame;
            frame.enabled = port.IsAlive(_builtArt.Frame);
        }
        foreach (var entry in plates)
            _skin.Select(entry.Plate, entry.Selected);
        card?.Shape(_builtArt.TagFrame);
        card?.RefreshSelection();
    }

    private void Build(FullRunReplayHudSnapshot snapshot, TMP_FontAsset font, TouchMetrics m)
    {
        _chinese = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        _root = UiKit.CreateOverlayCanvas("BPP.FullRunReplay", SortingOrder);
        panel = Surface("ReplayCard");
        tab = Surface("EdgeTab");
        FullRunReplayCard.Control Button(RectTransform box, string text, Action tap, bool primary)
        {
            var control = _skin!.Button(
                UiKit.Rect("Button", box, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
                font,
                Localize(text),
                13,
                1,
                () => UiActions.Run("full_run.transport", tap)
            );
            control.Button.navigation = new Navigation { mode = Navigation.Mode.None };
            StyleHudText(control.Label);
            MobilePlatform.Port.CoverText(control.Label);
            if (primary)
                _skin.Select(control.Background, true);
            plates.Add((control.Background, primary));
            return new(
                box,
                control.Button,
                control.Label,
                on => _skin.Select(control.Background, on)
            );
        }
        TextMeshProUGUI Text(RectTransform box)
        {
            var text = UiKit.Text(
                UiKit.Rect("Label", box, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero),
                font,
                "",
                13,
                TextAlignmentOptions.Center,
                InGameTheme.Ink
            );
            text.richText = false;
            StyleHudText(text);
            return text;
        }
        card = new(
            panel,
            tab,
            transport,
            snapshot,
            _chinese,
            m.Dp(1),
            true,
            Button,
            Text,
            MobilePlatform.Port.BindScrub,
            MobilePlatform.Port.CoverText,
            resolveCardName
        );
        card.Shape(_builtArt!.TagFrame);
        BuildExit();
        dragPill = new(
            _root.GetComponent<Canvas>(),
            box =>
            {
                var label = Text(box);
                label.fontSize = m.Dp(14);
                MobilePlatform.Port.SetWordWrapping(label, false);
                return label;
            },
            MobilePlatform.Port.CoverText,
            m.Dp(1),
            isAlive: MobilePlatform.Port.IsAlive
        );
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
        AddShadow(exitIcon.gameObject, _metrics.Dp(1));
        var button = exitRect.gameObject.AddComponent<Button>();
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.targetGraphic = exitIcon;
        UiActions.OnTap(button, "full_run.exit", transport.Exit);
    }

    private void PlaceExit(FullRunReplayHudLayout layout, TouchRect? gear)
    {
        TouchScreen.Place(exitRect, layout.ExitButton);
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

    private static void StyleHudText(TextMeshProUGUI label)
    {
        label.outlineColor = InGameTheme.Outline;
        label.outlineWidth = 0.18f;
        AddShadow(label.gameObject, 1);
    }

    private static void AddShadow(GameObject target, float offset)
    {
        var shadow = target.AddComponent<Shadow>();
        shadow.effectColor = InGameTheme.WithAlpha(InGameTheme.Outline, 0.85f);
        shadow.effectDistance = new Vector2(offset, -offset);
    }

    private string Localize(string text) => _chinese ? L.ResolveChinese(text) : text;

    private void DestroyCanvas()
    {
        studyInput.Cancel();
        if (_root is not null && MobilePlatform.Port.IsAlive(_root))
        {
            dragPill?.Hide();
            UnityEngine.Object.Destroy(_root);
        }
        dragPill = null;
        _root = null;
        _layoutKey = null;
        _builtArt = null;
        _shown = null;
        frames.Clear();
        plates.Clear();
        ring.Clear();
        card = null!;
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
        _board = null;
        _nextBoardCheck = 0f;
    }
}
