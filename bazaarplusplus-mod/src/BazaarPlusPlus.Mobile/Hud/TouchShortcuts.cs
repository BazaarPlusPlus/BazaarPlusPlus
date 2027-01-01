using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Hud;

internal readonly record struct TouchShortcutAnchor(
    TouchRect Gear,
    bool InRun,
    int ShortcutCount,
    long LayoutRevision,
    TouchShortcutBounds PlacedShortcuts
);

internal sealed class TouchShortcuts : IDisposable
{
    private const string Source = "touch_icon";
    private const int MaxDeferredLayoutFrames = 2;

    private readonly record struct InputKey(
        string Screen,
        TouchRect Gear,
        bool InRun,
        int ShortcutCount,
        bool LatencyEnabled,
        TouchWallClockAnchor? WallClock,
        TouchRect? QuantizedAvoid
    );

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
    private InputKey? _lastInputKey;
    private TouchShortcutsLayoutKey? _laidOutKey;
    private TouchShortcutBounds _laidOutShortcuts;
    private bool _shortcutsVisible;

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
        _inRun && _laidOutKey is { } laidOut && laidOut.Screen == screen ? laidOut.Gear : null;

    public TouchShortcutAnchor? ActiveAnchor(string screen)
    {
        if (
            _laidOutKey is not { } laidOut
            || !string.Equals(laidOut.Screen, screen, StringComparison.Ordinal)
            || !MobilePlatform.Port.IsAlive(_anchor)
        )
            return null;
        if (!_inRun && !_anchor.gameObject.activeInHierarchy)
            return null;
        var activeCount = _inRun ? (_openLiveBuild != null ? 2 : 1) : 1;
        var (count, shortcuts) = TouchHudLayout.EffectiveShortcuts(
            _shortcutsVisible,
            activeCount,
            _laidOutShortcuts
        );
        return new TouchShortcutAnchor(laidOut.Gear, _inRun, count, Relayouts, shortcuts);
    }

    public long Relayouts { get; private set; }

    public TouchHudIcons Icons => _icons ??= new TouchHudIcons();

    public void Hide()
    {
        _shortcutsVisible = false;
        SetActive(_shortcuts?.gameObject, false);
    }

    public void SceneChanged()
    {
        Hide();
        _anchor = null;
        _anchorRect = null;
        _anchorCanvas = null;
        _inRun = false;
        _nextAnchorCheck = 0f;
        _deferredLayoutFrames = 0;
        _lastInputKey = null;
        _laidOutKey = null;
        _laidOutShortcuts = TouchShortcutBounds.Empty;
        _shortcutsVisible = false;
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
            _lastInputKey = null;
            _laidOutKey = null;
            _laidOutShortcuts = TouchShortcutBounds.Empty;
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
            && _laidOutKey == null
            && _deferredLayoutFrames < MaxDeferredLayoutFrames
        )
        {
            _deferredLayoutFrames++;
            Hide();
            return;
        }
        _deferredLayoutFrames = 0;
        _shortcutsVisible = visible;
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
        var latencyEnabled = _networkLatencyEnabled?.Invoke() == true;
        var quantizedAvoid = avoid is { } a
            ? new TouchRect(
                MathF.Round(a.Left),
                MathF.Round(a.Top),
                MathF.Round(a.Width),
                MathF.Round(a.Height)
            )
            : (TouchRect?)null;
        var inputKey = new InputKey(
            screen,
            gear,
            _inRun,
            shortcutCount,
            latencyEnabled,
            wallClock,
            quantizedAvoid
        );
        if (_lastInputKey == inputKey && _laidOutKey != null)
            return;

        float? rowRightEdge = null;
        if (
            _inRun
            && ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight)
            && latencyEnabled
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
        var inRow = TouchHudLayout.ShortcutsFitInRow(
            metrics,
            gear,
            _inRun,
            shortcutCount,
            rowRightEdge,
            avoid
        );
        var layoutKey = TouchShortcutsLayoutKey.Create(
            screen,
            gear,
            _inRun,
            shortcutCount,
            rowRightEdge,
            inRow,
            avoid
        );
        if (layoutKey == _laidOutKey)
        {
            _lastInputKey = inputKey;
            return;
        }
        _laidOutKey = layoutKey;
        _lastInputKey = inputKey;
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
        var placedCount = 0;
        TouchRect placed0 = default;
        TouchRect placed1 = default;
        Add("Collection", Icons.Collection, 0, false, _openCollection);
        if (_openLiveBuild != null)
            Add("TenWinBuilds", Icons.TenWins, 1, true, _openLiveBuild);
        _laidOutShortcuts = new TouchShortcutBounds(placedCount, placed0, placed1);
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
            var area = TouchHudLayout.Shortcut(
                metrics,
                gear,
                index,
                _inRun,
                rowRightEdge,
                shortcutCount,
                avoid
            );
            var rect = TouchScreen.Child(name, _shortcuts, area);
            TouchRoundControl.Create(
                rect,
                art,
                icon,
                new(gear.Width, gear.Height),
                "open_" + name,
                () => LogOpenOutcome(name, open(Source))
            );
            _entries.Add((rect.gameObject, inRunOnly));
            if (!inRunOnly || _inRun)
            {
                if (placedCount == 0)
                    placed0 = area;
                else if (placedCount == 1)
                    placed1 = area;
                placedCount++;
            }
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
        _lastInputKey = null;
        _laidOutKey = null;
        _laidOutShortcuts = TouchShortcutBounds.Empty;
        _shortcutsVisible = false;
    }
}
