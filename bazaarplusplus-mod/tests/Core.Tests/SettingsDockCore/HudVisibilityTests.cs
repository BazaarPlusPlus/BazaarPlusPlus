using BazaarPlusPlus.Core.Ui;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class HudVisibilityTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void Scene_loads_and_in_scene_transitions_independently_hide_the_hud(
        bool changingScene,
        bool covered,
        bool visible
    )
    {
        var native = new NativeHudState(
            HasPopup: false,
            IsInspectingCard: false,
            IsEndOfRun: false,
            IsChangingScene: changingScene,
            IsCoveredByTransition: covered
        );

        Assert.Equal(visible, HudVisibility.TouchCombatClock(native, false, true));
        Assert.Equal(visible, HudVisibility.TouchShortcuts(native, false, false, true));
        Assert.Equal(visible, HudVisibility.TouchNetworkLatency(native, false, true, true));
        Assert.Equal(
            visible,
            HudVisibility.DesktopNetworkLatency(native, false, true, true, false)
        );
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Native_obstructions_hide_touch_controls_and_clearing_them_restores_controls(
        bool popup,
        bool inspection,
        bool endOfRun,
        bool changingScene
    )
    {
        var native = new NativeHudState(popup, inspection, endOfRun, changingScene);

        Assert.False(HudVisibility.TouchShortcuts(native, false, false, true));
        Assert.False(HudVisibility.TouchCombatClock(native, false, true));
        Assert.True(HudVisibility.TouchShortcuts(default, false, false, true));
        Assert.True(HudVisibility.TouchCombatClock(default, false, true));
    }

    [Fact]
    public void An_open_panel_hides_both_touch_controls()
    {
        Assert.False(HudVisibility.TouchShortcuts(default, true, false, true));
        Assert.False(HudVisibility.TouchCombatClock(default, true, true));
    }

    [Fact]
    public void Playing_hides_shortcuts_but_leaves_an_eligible_clock_visible()
    {
        Assert.False(HudVisibility.TouchShortcuts(default, false, true, true));
        Assert.True(HudVisibility.TouchCombatClock(default, false, true));
    }

    [Fact]
    public void Missing_anchor_and_clock_ineligibility_are_independent()
    {
        Assert.False(HudVisibility.TouchShortcuts(default, false, false, false));
        Assert.True(HudVisibility.TouchCombatClock(default, false, true));
        Assert.True(HudVisibility.TouchShortcuts(default, false, false, true));
        Assert.False(HudVisibility.TouchCombatClock(default, false, false));
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    public void Desktop_dock_requires_enabled_available_layout_without_suppression(
        bool endOfRun,
        bool screenshot,
        bool enabled,
        bool layout
    ) => Assert.False(HudVisibility.DesktopDockButton(endOfRun, screenshot, enabled, layout));

    [Fact]
    public void Full_run_replay_hides_touch_shortcuts_without_affecting_other_modes()
    {
        Assert.False(
            HudVisibility.TouchShortcuts(default, false, false, true, fullRunReplayActive: true)
        );
        Assert.True(
            HudVisibility.TouchShortcuts(default, false, false, true, fullRunReplayActive: false)
        );
    }

    [Fact]
    public void Desktop_buttons_keep_their_own_setting_and_layout()
    {
        Assert.True(HudVisibility.DesktopDockButton(false, false, true, true));
    }

    [Theory]
    [InlineData(false, false, true, true, false, false, false)]
    [InlineData(true, true, true, true, false, false, false)]
    [InlineData(true, false, false, true, false, false, false)]
    [InlineData(true, false, true, false, false, false, false)]
    [InlineData(true, false, true, true, true, false, false)]
    [InlineData(true, false, true, true, false, true, false)]
    [InlineData(true, false, true, true, false, false, true)]
    public void Ghost_lobby_notice_fails_closed_outside_clean_lobby(
        bool inLobby,
        bool panelOpen,
        bool anchorAvailable,
        bool hasVisibleNotice,
        bool screenshotSuppressed,
        bool fullRunReplayActive,
        bool replaySessionActive
    )
    {
        Assert.False(
            HudVisibility.GhostLobbyNotice(
                default,
                inLobby,
                panelOpen,
                anchorAvailable,
                hasVisibleNotice,
                screenshotSuppressed,
                fullRunReplayActive,
                replaySessionActive
            )
        );
    }

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public void Ghost_lobby_notice_hides_on_any_native_obstruction(
        bool hasPopup,
        bool isInspectingCard,
        bool isEndOfRun,
        bool isChangingScene,
        bool isCoveredByTransition
    )
    {
        var native = new NativeHudState(
            hasPopup,
            isInspectingCard,
            isEndOfRun,
            isChangingScene,
            isCoveredByTransition
        );
        Assert.False(HudVisibility.GhostLobbyNotice(native, true, false, true, true));
        Assert.True(HudVisibility.GhostLobbyNotice(default, true, false, true, true));
    }
}
