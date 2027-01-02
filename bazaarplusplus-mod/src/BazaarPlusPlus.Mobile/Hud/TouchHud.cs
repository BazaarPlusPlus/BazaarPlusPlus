using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using BazaarPlusPlus.Mobile.Previews;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed record TouchHudData(
    Func<string, OverlayRequestOutcome> OpenCollection,
    Func<string, OverlayRequestOutcome>? OpenLiveBuild,
    TouchCombatClockData? Clock,
    TouchPreviewSwitches? Previews,
    TouchScreenFill? ScreenFill,
    Func<bool>? NetworkLatencyEnabled = null,
    TouchGhostLobbyNoticeSource? GhostLobbyNotice = null
);

internal sealed class TouchHud : IDisposable
{
    public const string Id = "hud";

    private readonly TouchCombatClock? _clock;
    private readonly Func<bool>? _networkLatencyEnabled;
    private readonly TouchNetworkLatencyBadge? _networkLatency;
    private readonly TouchGhostLobbyNoticePill? _ghostLobbyNotice;
    private readonly TouchPreviewSwitches? _previews;
    private readonly TouchScreenFill? _screenFill;
    private readonly MobilePanelHandle _handle;

    private TouchWallClockAnchor? _cachedWallClock;
    private string? _cachedWallClockScreen;
    private float _wallClockRetryAt;

    public TouchHud(TouchHudData data)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        Shortcuts = new TouchShortcuts(
            data.OpenCollection,
            data.OpenLiveBuild,
            data.NetworkLatencyEnabled
        );
        _screenFill = data.ScreenFill;
        var screenFill = _screenFill;
        _clock = data.Clock is { } clock
            ? new TouchCombatClock(clock, () => screenFill?.BoardTop)
            : null;
        _networkLatencyEnabled = data.NetworkLatencyEnabled;
        _networkLatency = data.NetworkLatencyEnabled is { } latency
            ? new TouchNetworkLatencyBadge(latency, Shortcuts.ActiveAnchor, () => Shortcuts.Icons)
            : null;
        _ghostLobbyNotice = data.GhostLobbyNotice is { } notice
            ? new TouchGhostLobbyNoticePill(
                notice,
                Shortcuts.ActiveAnchor,
                () => Shortcuts.Icons,
                () => _networkLatency?.IsPopoverOpen == true
            )
            : null;
        _previews = data.Previews;
        // RequestOpen would close the current overlay before the HUD's own open fails (docs/architecture/panels.md).
        _handle = MobilePanelHandle.Register(_ => new OverlayPanelRegistration(
            Id,
            onOpen: static () => false,
            onClose: static _ => { },
            tick: (_, _) => Tick()
        )
        {
            OnSceneChanged = SceneChanged,
        });
    }

    public Action<TouchHud>? AfterTick { get; init; }

    public TouchShortcuts Shortcuts { get; }

    public TouchRect? ClockPanel => _clock?.VisiblePanel;

    public void Hide()
    {
        Shortcuts.Hide();
        _clock?.Hide();
        _networkLatency?.Hide();
        _ghostLobbyNotice?.Hide();
    }

    public void NotifyAppSuspended() => _networkLatency?.NotifySuspended();

    private void Tick()
    {
        // Screen Fill and preview switches isolate failures so one HUD adjustment cannot skip another.
        _screenFill?.Tick();
        _previews?.Tick();
        var panelOpen = MobilePlatform.Port.OpenPanelId != null;
        _clock?.Tick(panelOpen);
        var avoid = _clock?.VisibleFootprint;
        var screen = TouchScreen.ReadSnapshot();
        var wallClock = _networkLatencyEnabled?.Invoke() == true ? ReadWallClock(screen.Key) : null;
        Shortcuts.Tick(
            panelOpen,
            wallClock,
            avoid,
            screen,
            deferFirstLayout: _screenFill?.CanvasChangedThisFrame == true
        );
        _networkLatency?.Tick(panelOpen, avoid, wallClock, screen.Key);
        _ghostLobbyNotice?.Tick(panelOpen, screen);
        AfterTick?.Invoke(this);
    }

    private TouchWallClockAnchor? ReadWallClock(string screen)
    {
        if (
            string.Equals(_cachedWallClockScreen, screen, StringComparison.Ordinal)
            && Time.unscaledTime < _wallClockRetryAt
        )
            return _cachedWallClock;

        _cachedWallClockScreen = screen;
        _wallClockRetryAt = Time.unscaledTime + 0.5f;
        if (!MobilePlatform.Port.TryReadInRunWallClock(UiKit.ReferenceResolution.y, out var clock))
        {
            _cachedWallClock = null;
            return null;
        }

        if (
            _cachedWallClock is { Visible: true } prev
            && clock.Visible
            && MathF.Abs(clock.Left - prev.Left) < 3f
            && MathF.Abs(clock.CenterY - prev.CenterY) < 3f
        )
            return prev;

        _cachedWallClock = clock;
        return clock;
    }

    private void SceneChanged()
    {
        _cachedWallClock = null;
        _cachedWallClockScreen = null;
        _wallClockRetryAt = 0f;
        _screenFill?.OnSceneChanged();
        Shortcuts.SceneChanged();
        _clock?.Dispose();
        _networkLatency?.SceneChanged();
        _ghostLobbyNotice?.SceneChanged();
        _previews?.Clear("scene_changed");
    }

    public void Dispose()
    {
        _handle.Dispose();
        Shortcuts.Dispose();
        _clock?.Dispose();
        _networkLatency?.Dispose();
        _ghostLobbyNotice?.Dispose();
        _previews?.Dispose();
    }
}
