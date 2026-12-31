using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class TouchShortcuts : IDisposable
{
    private const string Source = "touch_icon";
    private const int MaxDeferredLayoutFrames = 2;

    private readonly Func<string, OverlayRequestOutcome> _openCollection;
    private readonly Func<string, OverlayRequestOutcome>? _openLiveBuild;
    private readonly Func<bool>? _networkLatencyEnabled;
    private readonly List<(GameObject Root, bool InRunOnly)> _entries = new();
    private TouchHudIcons? _icons;
    private GameObject? _canvas;
    private RectTransform? _shortcuts;
    private Button? _anchor;
    private RectTransform? _anchorRect;
    private Canvas? _anchorCanvas;
    private bool _inRun;
    private float _nextAnchorCheck;
    private int _deferredLayoutFrames;
    private string? _laidOutScreen;
    private TouchRect? _laidOutAnchor;
    private int _laidOutRowRightEdge = int.MinValue;
    private TouchRect? _laidOutAvoid;

    public TouchShortcuts(
        Func<string, OverlayRequestOutcome> openCollection,
        Func<string, OverlayRequestOutcome>? openLiveBuild,
        Func<bool>? networkLatencyEnabled = null
    )
    {
        _openCollection = openCollection ?? throw new ArgumentNullException(nameof(openCollection));
        _openLiveBuild = openLiveBuild;
        _networkLatencyEnabled = networkLatencyEnabled;
    }

    public TouchRect? GearFor(string screen) =>
        _inRun && _laidOutScreen == screen ? _laidOutAnchor : null;

    public (TouchRect Gear, bool InRun, int ShortcutCount)? ActiveAnchor(string screen)
    {
        if (
            _laidOutAnchor is not { } gear
            || !string.Equals(_laidOutScreen, screen, StringComparison.Ordinal)
            || !MobilePlatform.Port.IsAlive(_anchor)
        )
            return null;
        if (!_inRun && !_anchor.gameObject.activeInHierarchy)
            return null;
        var count = _inRun ? (_openLiveBuild != null ? 2 : 1) : 1;
        return (gear, _inRun, count);
    }

    public long Relayouts { get; private set; }

    public TouchHudIcons Icons => _icons ??= new TouchHudIcons();

    public void Hide() => SetActive(_shortcuts?.gameObject, false);

    public void SceneChanged()
    {
        Hide();
        _anchor = null;
        _anchorRect = null;
        _anchorCanvas = null;
        _inRun = false;
        _nextAnchorCheck = 0f;
        _deferredLayoutFrames = 0;
        _laidOutScreen = null;
        _laidOutAnchor = null;
        _laidOutRowRightEdge = int.MinValue;
        _laidOutAvoid = null;
    }

    public void Tick(
        bool panelOpen,
        TouchWallClockAnchor? wallClock = null,
        TouchRect? avoid = null,
        TouchScreenSnapshot? sharedScreen = null,
        bool deferFirstLayout = false
    )
    {
        var fullRunReplay = FullRunReplayGuard.IsActive;
        if (fullRunReplay)
        {
            _deferredLayoutFrames = 0;
            Hide();
            return;
        }
        var port = MobilePlatform.Port;
        var playing = port.PlayState().IsPlaying;
        // Keep the hidden gear reference across combat to avoid another scene search and relayout.
        if (
            !playing
            && (_anchor == null || !_anchor.gameObject.activeInHierarchy)
            && Time.unscaledTime >= _nextAnchorCheck
        )
        {
            _nextAnchorCheck = Time.unscaledTime + 0.5f;
            _anchor = port.FindSettingsButton(out _inRun);
            _anchorRect = _anchor?.GetComponent<RectTransform>();
            _anchorCanvas = _anchorRect?.GetComponentInParent<Canvas>()?.rootCanvas;
            _laidOutAnchor = null;
            _laidOutRowRightEdge = int.MinValue;
            _laidOutAvoid = null;
            _deferredLayoutFrames = 0;
        }
        var anchorAvailable = _anchor != null && _anchor.gameObject.activeInHierarchy;
        var visible = HudVisibility.TouchShortcuts(
            default,
            panelOpen,
            playing,
            anchorAvailable,
            fullRunReplay
        );
        if (visible)
            visible = HudVisibility.TouchShortcuts(
                port.ReadNativeHud(),
                panelOpen,
                playing,
                anchorAvailable,
                fullRunReplay
            );
        // Wait for Unity's willRenderCanvases when Screen Fill just adjusted an active game canvas,
        // so the first shortcut layout reads settled gear bounds instead of snapping next frame.
        if (
            visible
            && deferFirstLayout
            && _laidOutAnchor == null
            && _deferredLayoutFrames < MaxDeferredLayoutFrames
        )
        {
            _deferredLayoutFrames++;
            Hide();
            return;
        }
        _deferredLayoutFrames = 0;
        SetActive(_shortcuts?.gameObject, visible);
        if (!visible)
            return;
        Layout(port, wallClock, avoid, sharedScreen);
        foreach (var entry in _entries)
            SetActive(entry.Root, !entry.InRunOnly || _inRun);
    }

    private void Layout(
        IMobilePlatformPort port,
        TouchWallClockAnchor? wallClock,
        TouchRect? avoid,
        TouchScreenSnapshot? sharedScreen
    )
    {
        var gear = port.ScreenBounds(_anchorRect!, _anchorCanvas!, UiKit.ReferenceResolution.y);
        var snapshot = sharedScreen ?? TouchScreen.ReadSnapshot();
        var screen = snapshot.Key;
        var metrics = snapshot.Metrics;
        var shortcutCount = _inRun ? (_openLiveBuild != null ? 2 : 1) : 1;
        float? rowRightEdge = null;
        if (
            _inRun
            && ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight)
            && _networkLatencyEnabled?.Invoke() == true
        )
        {
            var latency = TouchHudLayout.NetworkLatency(
                metrics,
                gear,
                inRun: true,
                shortcutCount: shortcutCount,
                avoid: avoid,
                wallClock: wallClock
            );
            if (!latency.Obstructed)
                rowRightEdge = Math.Min(latency.Visual.Left, latency.Hit.Left);
        }
        var rowRightKey = rowRightEdge is { } r ? (int)MathF.Floor(r / 4f) * 4 : int.MinValue;
        var quantizedAvoid = avoid is { } a
            ? new TouchRect(
                MathF.Round(a.Left),
                MathF.Round(a.Top),
                MathF.Round(a.Width),
                MathF.Round(a.Height)
            )
            : (TouchRect?)null;
        if (
            gear == _laidOutAnchor
            && string.Equals(screen, _laidOutScreen, StringComparison.Ordinal)
            && rowRightKey == _laidOutRowRightEdge
            && quantizedAvoid == _laidOutAvoid
        )
            return;
        _laidOutScreen = screen;
        _laidOutAnchor = gear;
        _laidOutRowRightEdge = rowRightKey;
        _laidOutAvoid = quantizedAvoid;
        if (_shortcuts != null)
            UnityEngine.Object.Destroy(_shortcuts.gameObject);
        _entries.Clear();
        _canvas ??= UiKit.CreateOverlayCanvas("BPP.TouchHud", UiKit.SortingOrder);
        var art = port.ReadRoundArt(_anchor!, _anchorRect!, _anchorCanvas!);
        _shortcuts = TouchScreen.Child(
            "PanelShortcuts",
            _canvas.transform,
            new(0, 0, metrics.CanvasWidth, metrics.CanvasHeight)
        );
        Add("Collection", Icons.Collection, 0, false, _openCollection);
        if (_openLiveBuild != null)
            Add("TenWinBuilds", Icons.TenWins, 1, true, _openLiveBuild);
        Relayouts++;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.hud.shortcuts_layout"),
            ("anchor", gear),
            ("in_run", _inRun),
            ("target", metrics.MinTarget),
            ("round_layers", art.Layers.Count)
        );

        void Add(
            string name,
            Sprite icon,
            int index,
            bool inRunOnly,
            Func<string, OverlayRequestOutcome> open
        )
        {
            var rect = TouchScreen.Child(
                name,
                _shortcuts,
                TouchHudLayout.Shortcut(
                    metrics,
                    gear,
                    index,
                    _inRun,
                    rowRightEdge,
                    shortcutCount,
                    avoid
                )
            );
            TouchRoundControl.Create(
                rect,
                art,
                icon,
                new(gear.Width, gear.Height),
                "open_" + name,
                () => LogOpenOutcome(name, open(Source))
            );
            _entries.Add((rect.gameObject, inRunOnly));
        }
    }

    private static void LogOpenOutcome(string shortcut, OverlayRequestOutcome outcome)
    {
        if (outcome is OverlayRequestOutcome.Executed)
            return;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.hud.open_skipped"),
            ("shortcut", shortcut),
            ("outcome", outcome)
        );
    }

    private static void SetActive(GameObject? target, bool active)
    {
        if (target != null && target.activeSelf != active)
            target.SetActive(active);
    }

    public void Dispose()
    {
        if (_canvas != null)
            UnityEngine.Object.Destroy(_canvas);
        _canvas = null;
        _shortcuts = null;
        _entries.Clear();
        _icons?.Dispose();
        _icons = null;
        _deferredLayoutFrames = 0;
        _laidOutScreen = null;
        _laidOutAnchor = null;
        _laidOutRowRightEdge = int.MinValue;
        _laidOutAvoid = null;
    }
}
