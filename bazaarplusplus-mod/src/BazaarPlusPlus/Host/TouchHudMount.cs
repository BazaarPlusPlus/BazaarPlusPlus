#nullable enable
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.LiveBuildPanel;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using BazaarPlusPlus.Mobile.Previews;
using UnityEngine;
using CombatClock = BazaarPlusPlus.Game.CombatStatusBar.CombatStatusBar;

namespace BazaarPlusPlus.Host;

/// <summary>
/// The Mobile UI's HUD on a mobile platform (ADR-0025), in place of the desktop's dock buttons and
/// combat status bar: its shortcuts open the touch Collection and Ten-Win Builds the panel mounts
/// own, its clock reads the desktop bar's state, which <see cref="CombatClock"/> still feeds, and
/// its preview switches take the place of the desktop's Shift and Ctrl hold keys in the item
/// tooltip, and its Screen Fill lets the game fill a screen narrower than 16:10, such as an
/// iPad's, instead of letterboxing it. It mounts after the Overlay Panel Host, which ticks it,
/// and after those panels.
/// </summary>
internal sealed class TouchHudMount(
    TouchGraphicsSettings settings,
    VoiceSubtitlesModule subtitles,
    IosHeroCardBundlePreloader? heroBundlePreloader = null
) : IBppMountable
{
    private TouchHud? _hud;
    private TouchGraphics? _graphics;
    private TouchVoicePlayback? _subtitles;
    private TouchMemoryPressureHandler? _memoryPressure;
    private TouchScreenFillCameraListener? _cameraListener;

    public TouchRect? ClockPanel => _hud?.ClockPanel;

    public void Mount(GameObject host, IBppServices services)
    {
        var screenFill = new TouchScreenFill(new TouchScreenFillHost());
        _graphics = new TouchGraphics(settings);
        _memoryPressure = new TouchMemoryPressureHandler(heroBundlePreloader, services.EventBus);
        _subtitles = new TouchVoicePlayback(services);
        _hud = new TouchHud(
            new TouchHudData(
                CollectionPanelMount.OpenTouchPanel,
                LiveBuildPanelMount.OpenTouchPanel,
                new TouchCombatClockData(
                    CombatClock.State,
                    () => services.Config.EnableCombatStatusBarConfig.Value,
                    services.RunContext,
                    services.GameStateProbe,
                    static () =>
                    {
                        if (CombatClock.State.CanToggleCombatPause())
                            CombatClock.State.ToggleCombatPause();
                    },
                    static () => false
                ),
                new TouchPreviewSwitches(new TouchTooltipPreviewHost()),
                screenFill,
                () => services.Config.ShowNetworkLatencyConfig.Value,
                HistoryPanelMount.TouchLobbyNotice
            )
        )
        {
            AfterTick = hud =>
            {
                _graphics.Tick(Time.unscaledTime);
                if (HostPlatformKey.IsIos)
                    NativeGameTypography.WarmChineseFallbacksAsync();
                subtitles.WarmOnTouch(services.Config.EnableVoiceSubtitlesConfig.Value);
                _subtitles.Tick(hud);
            },
        };
        _cameraListener = new TouchScreenFillCameraListener(screenFill);
        // An end-of-run screenshot hides the HUD in the frame it begins in.
        TouchShortcutSuppression.Hide = _hud.Hide;
    }

    public void OnAppSuspended() => _hud?.NotifyAppSuspended();

    public void OnAppResumed() => HistoryPanelMount.TouchLobbyNotice?.NotifyAppResumed();

    public void Unmount(GameObject host)
    {
        TouchShortcutSuppression.Hide = null;
        _cameraListener?.Dispose();
        _cameraListener = null;
        _hud?.Dispose();
        _hud = null;
        _subtitles?.Dispose();
        _subtitles = null;
        _memoryPressure?.Dispose();
        _memoryPressure = null;
        _graphics?.Dispose();
        _graphics = null;
    }
}
