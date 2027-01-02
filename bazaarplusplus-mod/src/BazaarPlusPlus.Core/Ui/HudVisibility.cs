#nullable enable
namespace BazaarPlusPlus.Core.Ui;

public readonly record struct NativeHudState(
    bool HasPopup,
    bool IsInspectingCard,
    bool IsEndOfRun,
    bool IsChangingScene,
    bool IsCoveredByTransition = false
);

public static class HudVisibility
{
    public static bool TouchShortcuts(
        NativeHudState native,
        bool panelOpen,
        bool playing,
        bool anchorAvailable,
        bool fullRunReplayActive = false
    ) => anchorAvailable && !playing && !fullRunReplayActive && TouchControls(native, panelOpen);

    public static bool TouchCombatClock(NativeHudState native, bool panelOpen, bool eligible) =>
        eligible && TouchControls(native, panelOpen);

    public static bool TouchNetworkLatency(
        NativeHudState native,
        bool panelOpen,
        bool enabled,
        bool anchorAvailable,
        bool fullRunReplayActive = false
    ) => enabled && anchorAvailable && !fullRunReplayActive && TouchControls(native, panelOpen);

    public static bool DesktopNetworkLatency(
        NativeHudState native,
        bool panelOpen,
        bool enabled,
        bool anchorAvailable,
        bool screenshotSuppressed,
        bool fullRunReplayActive = false
    ) =>
        enabled
        && anchorAvailable
        && !screenshotSuppressed
        && !fullRunReplayActive
        && !native.IsEndOfRun
        && !panelOpen
        && !native.HasPopup
        && !native.IsChangingScene
        && !native.IsCoveredByTransition;

    public static bool DesktopDockButton(
        bool endOfRun,
        bool screenshotSuppressed,
        bool enabled,
        bool layoutAvailable,
        bool fullRunReplayActive = false
    ) => enabled && !fullRunReplayActive && layoutAvailable && !endOfRun && !screenshotSuppressed;

    private static bool TouchControls(NativeHudState native, bool panelOpen) =>
        !native.IsEndOfRun
        && !panelOpen
        && !native.HasPopup
        && !native.IsInspectingCard
        && !native.IsChangingScene
        && !native.IsCoveredByTransition;
}
