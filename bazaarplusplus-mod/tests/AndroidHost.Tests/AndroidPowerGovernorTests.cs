using BazaarPlusPlus.Android.Collection;
using BazaarPlusPlus.Android.Game;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidPowerGovernorTests
{
    [Theory]
    [InlineData(30, 3)]
    [InlineData(60, 4)]
    [InlineData(90, 6)]
    [InlineData(120, 8)]
    public void Idle_steps_scale_with_frame_target(int fps, int deep)
    {
        var p = new AndroidPowerPolicy();
        Assert.Equal(1, p.Interval(2.49f, fps, false, false));
        Assert.Equal(2, p.Interval(2.5f, fps, false, false));
        Assert.Equal(2, p.Interval(19.99f, fps, false, false));
        Assert.Equal(deep, p.Interval(20, fps, false, false));
        Assert.Equal(3, p.Interval(3, fps, true, false));
        Assert.Equal(1, p.Interval(25, fps, true, true));
        p.Wake(26);
        Assert.Equal(1, p.Interval(26, fps, false, false));
        Assert.False(p.Boost(26));
        p.Input(40);
        Assert.Equal(1, p.Interval(40, fps, true, false));
        Assert.True(p.Boost(40.29f));
        Assert.False(p.Boost(40.31f));
    }

    [Theory]
    [InlineData(60, 2)]
    [InlineData(90, 3)]
    [InlineData(120, 4)]
    [InlineData(30, 1)]
    [InlineData(20, 1)]
    public void Smooth_modes_match_ios_15s_run_and_5s_static_30fps_floor(int fps, int expectedIdle)
    {
        var p = new AndroidPowerPolicy();

        Assert.True(AndroidFramePolicy.PreservesSmoothness("Game"));
        Assert.True(AndroidFramePolicy.PreservesSmoothness("60"));
        Assert.False(AndroidFramePolicy.PreservesSmoothness("Auto"));
        Assert.False(AndroidFramePolicy.PreservesSmoothness("30"));

        // Active run: stays full rate through 14.99s, then caps to 30 FPS floor even past 20s.
        Assert.Equal(1, p.Interval(14.99f, fps, false, false, preserveSmoothness: true));
        Assert.Equal(expectedIdle, p.Interval(15f, fps, false, false, preserveSmoothness: true));
        Assert.Equal(expectedIdle, p.Interval(60f, fps, false, false, preserveSmoothness: true));

        // Board updating probe waits until 14s in smooth gameplay, 4s on static/panel.
        Assert.False(p.ShouldCheckBoardUpdating(13.99f, preserveSmoothness: true));
        Assert.True(p.ShouldCheckBoardUpdating(14f, preserveSmoothness: true));
        Assert.False(
            p.ShouldCheckBoardUpdating(3.99f, preserveSmoothness: true, staticScreen: true)
        );
        Assert.True(p.ShouldCheckBoardUpdating(4f, preserveSmoothness: true, staticScreen: true));

        // Static screens (Lobby) and open panels wait 5s then keep the 30 FPS floor.
        p.Wake(100);
        Assert.Equal(
            1,
            p.Interval(104.99f, fps, false, false, preserveSmoothness: true, staticScreen: true)
        );
        Assert.Equal(
            expectedIdle,
            p.Interval(105f, fps, false, false, preserveSmoothness: true, staticScreen: true)
        );

        // Panel open resets idle clock and uses 5s -> 30 FPS floor; closing does not reset.
        Assert.Equal(1, p.Interval(110f, fps, false, false, panel: true, preserveSmoothness: true));
        Assert.Equal(
            1,
            p.Interval(114.99f, fps, false, false, panel: true, preserveSmoothness: true)
        );
        Assert.Equal(
            expectedIdle,
            p.Interval(115f, fps, false, false, panel: true, preserveSmoothness: true)
        );

        // End-of-Run keeps 20s capture grace before dropping to the 30 FPS floor.
        p.Wake(200);
        Assert.Equal(
            1,
            p.Interval(200f, fps, false, false, staticResult: true, preserveSmoothness: true)
        );
        Assert.Equal(
            1,
            p.Interval(219.99f, fps, false, false, staticResult: true, preserveSmoothness: true)
        );
        Assert.Equal(
            expectedIdle,
            p.Interval(220f, fps, false, false, staticResult: true, preserveSmoothness: true)
        );

        // Battery Saver overrides smooth mode back to aggressive power-saving pacing.
        p.Wake(300);
        Assert.Equal(
            3,
            p.Interval(303f, fps, saver: true, active: false, preserveSmoothness: true)
        );
    }

    [Fact]
    public void Cooperative_idle_pacer_drops_ownership_on_external_takeover_and_restores_baseline()
    {
        var p = new AndroidPowerPolicy();

        // Tempo sets interval 2 on MainMenu at 1.5s while BPP still desires 1: observe once, do not clobber.
        Assert.True(p.ObserveExternalInterval(2));
        Assert.False(p.ObserveExternalInterval(2));
        Assert.True(p.ForeignPacerObserved);
        Assert.Null(p.ResolveWakeInterval(current: 2, desired: 1));
        Assert.Null(p.ResolveLateInterval(current: 2, desired: 1));

        // At 2.5s both want 2: no redundant write and ownership stays unassigned.
        Assert.Null(p.ResolveLateInterval(current: 2, desired: 2));
        Assert.Equal(1, p.OwnedInterval);

        // At 20s BPP deepens 2 -> 4 in LateUpdate, remembering baseline 2.
        Assert.Equal(4, p.ResolveLateInterval(current: 2, desired: 4));
        Assert.Equal(4, p.OwnedInterval);

        // External pacer raises interval to 6: BPP drops ownership immediately and never clobbers 6 on wake/dispose.
        Assert.Null(p.ResolveLateInterval(current: 6, desired: 4));
        Assert.Equal(1, p.OwnedInterval);
        Assert.Null(p.ResolveWakeInterval(current: 6, desired: 1));
        Assert.Null(p.ResolveLateInterval(current: 6, desired: 1));

        // MainMenu 2 -> 4 followed by Dispose / Wake restores Tempo's baseline 2 rather than forcing 1.
        Assert.Equal(4, p.ResolveLateInterval(current: 2, desired: 4));
        Assert.Equal(2, p.ResolveWakeInterval(current: 4, desired: 1));
        Assert.Equal(1, p.OwnedInterval);

        // Observing an external reset in Tick clears ownership even if an external pacer later writes the same value.
        Assert.Equal(2, p.ResolveLateInterval(current: 1, desired: 2));
        Assert.Equal(2, p.OwnedInterval);
        Assert.False(p.ObserveExternalInterval(1));
        Assert.Equal(1, p.OwnedInterval);
        Assert.Null(p.ResolveLateInterval(current: 2, desired: 2));
        Assert.Null(p.ResolveWakeInterval(current: 2, desired: 1));
    }

    [Fact]
    public void Owned_interval_steps_down_cleanly_without_external_reset()
    {
        var p = new AndroidPowerPolicy();

        // On a client without per-frame native resets, BPP holds 4 on the board.
        Assert.Equal(4, p.ResolveLateInterval(current: 1, desired: 4));
        Assert.Equal(4, p.OwnedInterval);

        // Target drops from 60 -> 30 FPS (deep idle 4 -> 3) or panel opens (4 -> 2): steps down cleanly.
        Assert.Equal(3, p.ResolveLateInterval(current: 4, desired: 3));
        Assert.Equal(3, p.OwnedInterval);
        Assert.Equal(2, p.ResolveLateInterval(current: 3, desired: 2));
        Assert.Equal(2, p.OwnedInterval);

        // If baseline was Tempo's 2 and BPP raised 2 -> 4, desired returning to 2 restores 2 and releases ownership.
        Assert.Equal(1, p.ResolveWakeInterval(current: 2, desired: 1));
        Assert.Equal(4, p.ResolveLateInterval(current: 2, desired: 4));
        Assert.Equal(2, p.ResolveLateInterval(current: 4, desired: 2));
        Assert.Equal(1, p.OwnedInterval);
    }

    [Fact]
    public void Gameplay_board_idle_pacing_survives_per_frame_native_resets_to_one()
    {
        var p = new AndroidPowerPolicy();

        // Even after seeing Tempo's MainMenu pacer earlier, Gameplay board resets current to 1 each Update.
        Assert.True(p.ObserveExternalInterval(2));
        Assert.Equal(2, p.ResolveLateInterval(current: 1, desired: 2));
        Assert.Equal(2, p.OwnedInterval);

        // Next frame Tempo resets to 1 in Update; LateUpdate restores 2 (and later 4).
        Assert.Equal(2, p.ResolveLateInterval(current: 1, desired: 2));
        Assert.Equal(4, p.ResolveLateInterval(current: 1, desired: 4));

        // Touch / combat / board update wakes immediately back to 1 and clears ownership.
        Assert.Equal(1, p.ResolveWakeInterval(current: 4, desired: 1));
        Assert.Equal(1, p.OwnedInterval);

        // Board updating check stays quiet during active play and arms before the 2.5s idle step.
        p.Input(10);
        Assert.False(p.ShouldCheckBoardUpdating(11.49f));
        Assert.True(p.ShouldCheckBoardUpdating(11.5f));
    }

    [Fact]
    public void Playback_renews_sleep_grace_without_reading_the_download_semaphore()
    {
        var policy = new AndroidPowerPolicy();
        var probes = 0;
        bool Downloading()
        {
            probes++;
            return false;
        }

        Assert.True(policy.StayAwake(150, false, true, Downloading, false));
        Assert.True(policy.StayAwake(299, false, false, Downloading, false));
        Assert.True(policy.StayAwake(300, false, false, Downloading, true));
        Assert.Equal(0, probes);
        Assert.False(policy.StayAwake(300, false, false, Downloading, false));
        Assert.Equal(1, probes);
    }

    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 150)]
    public void Sleep_respects_grace_and_exemptions(bool saver, int seconds)
    {
        var p = new AndroidPowerPolicy();
        p.Input(5);
        Assert.True(p.StayAwake(4 + seconds, saver, false, () => false, false));
        p.StateChanged(5 + seconds);
        Assert.Equal(1, p.Interval(5 + seconds, 60, saver, false));
        Assert.False(p.StayAwake(5 + seconds, saver, false, () => false, false));
        foreach (var downloading in new[] { true, false })
        {
            var policy = new AndroidPowerPolicy();
            Assert.False(policy.StayAwake(seconds, saver, false, () => false, false));
            Assert.True(
                policy.StayAwake(seconds, saver, false, () => downloading, always: !downloading)
            );
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Memory_pressure_releases_again_and_unloads_once_when_safe(
        bool playback,
        bool end,
        bool panel
    )
    {
        var p = new AndroidPowerPolicy();
        var releases = 0;
        void Release() => releases++;
        Assert.False(p.PrepareUnload(0, true, playback, end, panel, Release));
        Assert.False(p.PrepareUnload(40, false, playback, end, panel, Release));
        Assert.Equal(1, releases);
        Assert.True(p.PrepareUnload(41, false, false, false, false, Release));
        Assert.Equal(2, releases);
        p.Unloaded(41);
        Assert.False(p.PrepareUnload(72, false, false, false, false, Release));
        Assert.Equal(2, releases);
    }

    [Fact]
    public void Cooldown_coalesces_signals_without_losing_the_pending_unload()
    {
        var p = new AndroidPowerPolicy();
        var unloads = 0;
        void Tick(float now, bool signal)
        {
            if (p.PrepareUnload(now, signal, false, false, false, () => { }))
            {
                unloads++;
                p.Unloaded(now);
            }
        }
        Tick(1, true);
        Assert.Equal(1, unloads);
        Tick(2, true);
        Tick(30, true);
        Assert.Equal(1, unloads);
        Tick(31, false);
        Tick(61, false);
        Assert.Equal(2, unloads);
    }

    [Theory]
    [InlineData(60, 2)]
    [InlineData(30, 1)]
    public void Panel_idle_starts_on_open_and_resets_on_input(int fps, int idle)
    {
        var p = new AndroidPowerPolicy();
        int Panel(float now) => p.Interval(now, fps, false, false, panel: true);
        Assert.Equal(1, Panel(100));
        Assert.Equal(1, Panel(104.99f));
        Assert.Equal(idle, Panel(105));
        Assert.Equal(idle, Panel(150));
        p.Input(151);
        Assert.Equal(1, Panel(151));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    public void Background_work_defers_for_saver_heat_or_playback(
        bool saver,
        bool hot,
        bool playback,
        bool expected
    ) => Assert.Equal(expected, AndroidPowerPolicy.DeferBackground(saver, hot, playback));

    [Theory]
    [InlineData(144, 0, false, 120)]
    [InlineData(165, 45, false, 45)]
    [InlineData(60, 45, true, 30)]
    [InlineData(60, 20, true, 20)]
    [InlineData(30, 60, false, 30)]
    [InlineData(-1, 0, true, 30)]
    public void Caps_only_tighten(int fps, int thermal, bool saver, int expected) =>
        Assert.Equal(expected, AndroidFramePolicy.Target(fps, thermal, saver));

    [Fact]
    public void Only_auto_boosts_during_cool_input()
    {
        Assert.Equal(0, AndroidFramePolicy.Request("Game", true, false));
        Assert.Equal(30, AndroidFramePolicy.Request("30", true, false));
        Assert.Equal(60, AndroidFramePolicy.Request("60", false, false));
        Assert.Equal(60, AndroidFramePolicy.Request("Auto", true, false));
        Assert.Equal(30, AndroidFramePolicy.Request("Auto", true, true));
        Assert.Equal(30, AndroidFramePolicy.Request("Auto", false, false));
    }

    [Fact]
    public void Slow_frame_budget_scales_with_target_frame_rate()
    {
        Assert.Equal(0.02f, AndroidCollectionCatalog.SlowFrameSeconds(120));
        Assert.Equal(1.25f / 30, AndroidCollectionCatalog.SlowFrameSeconds(30));
        Assert.True(1f / 30 < AndroidCollectionCatalog.SlowFrameSeconds(-1));
    }

    [Theory]
    [InlineData(60, 30, 0, 30)]
    [InlineData(60, 15, 0, 15)]
    [InlineData(30, 15, 0, 15)]
    [InlineData(60, 30, 15, 15)]
    [InlineData(60, 15, 30, 15)]
    public void Thermal_probe_limits_explicit_modes_even_without_a_running_controller(
        int request,
        int probeCap,
        int controllerCap,
        int expected
    )
    {
        Assert.Equal(
            AndroidFrameControl.TargetOnly,
            AndroidFramePolicy.Control(request, false, false, false)
        );
        var cap = AndroidFramePolicy.TightestCap(probeCap, controllerCap);
        Assert.Equal(expected, AndroidFramePolicy.Target(request, cap, false));
    }

    [Fact]
    public void Saver_holds_then_releases_native_scaling_in_game_mode_without_priority()
    {
        var request = AndroidFramePolicy.Request("Game", false, false);
        Assert.Equal(
            AndroidFrameControl.Game,
            AndroidFramePolicy.Control(request, false, false, true)
        );
        Assert.Equal(
            AndroidFrameControl.Hold,
            AndroidFramePolicy.Control(request, false, true, true)
        );
        Assert.Equal(
            AndroidFrameControl.Game,
            AndroidFramePolicy.Control(request, false, false, true)
        );
        Assert.Equal(
            AndroidFrameControl.TargetOnly,
            AndroidFramePolicy.Control(request, false, true, false)
        );
    }

    [Theory]
    [InlineData(false, 150)]
    [InlineData(true, 60)]
    public void Static_results_protect_capture_but_only_playback_renews_sleep_grace(
        bool saver,
        int grace
    )
    {
        var policy = new AndroidPowerPolicy();
        policy.Input(0);
        Assert.True(policy.StayAwake(300, saver, true, () => false, false));
        policy.StateChanged(301);
        Assert.Equal(1, policy.Interval(301, 60, saver, false, staticResult: true));
        Assert.Equal(1, policy.Interval(320.99f, 60, saver, false, staticResult: true));
        Assert.Equal(saver ? 3 : 4, policy.Interval(321, 60, saver, false, staticResult: true));
        Assert.True(policy.StayAwake(299 + grace, saver, false, () => false, false));
        Assert.False(policy.StayAwake(300 + grace, saver, false, () => false, false));
    }

    [Fact]
    public void Hand_edited_scale_below_urp_minimum_preserves_original()
    {
        var original = new AndroidPipelineQuality(.85f, 2, 1, 20, 1024, true, true, true, false);
        var applied = original.Limit(5, false);
        Assert.Equal(.1f, applied.Scale);
        var readBack = applied with { Scale = .1f };
        Assert.Equal(original, readBack.Rebase(applied, original));
    }

    [Fact]
    public void Pipeline_disables_shadows_uses_linear_upscaling_and_restores_owned_fields()
    {
        var original = new AndroidPipelineQuality(1, 4, 4, 50, 2048, true, true, true, false);
        var normal = original.Limit(80, false);
        Assert.Equal(
            new AndroidPipelineQuality(.8f, 1, 1, 0f, 256, false, false, false, true),
            normal
        );
        var saver = original.Limit(80, batterySaver: true);
        Assert.Equal(normal with { Scale = 0.5f }, saver);
        var hot = original.Limit(80, batterySaver: false, thermalScaleCap: 0.6f);
        Assert.Equal(normal with { Scale = 0.6f }, hot);
        Assert.Equal(original, normal.Rebase(normal, original));
        var native = normal with { Scale = .5f };
        Assert.Equal(original with { Scale = .5f }, native.Rebase(normal, original));
        Assert.Equal(native, native.Limit(80, false));
    }

    [Fact]
    public void Foldable_pixel_budget_is_monotonic_and_leaves_standard_phones_unchanged()
    {
        var original = new AndroidPipelineQuality(0.75f, 1, 1, 100, 2048, true, true, true, false);

        // Standard 2400x1080 phone at 0.75 (1.46M px) stays untouched at 0.75.
        var phone = original.Limit(100, false, 1f, screenWidth: 2400, screenHeight: 1080);
        Assert.Equal(0.75f, phone.Scale);
        Assert.True(phone.LinearUpscaling);

        // Unfolded foldable 2480x2248 (5.57M native -> 3.14M at 0.75) caps monotonically across the ladder.
        var foldable100 = original.Limit(100, false, 1f, screenWidth: 2480, screenHeight: 2248);
        var foldable80 = original.Limit(80, false, 1f, screenWidth: 2480, screenHeight: 2248);
        var foldable67 = original.Limit(67, false, 1f, screenWidth: 2480, screenHeight: 2248);
        var foldable50 = original.Limit(50, false, 1f, screenWidth: 2480, screenHeight: 2248);
        Assert.Equal(0.61f, foldable100.Scale);
        Assert.Equal(0.61f, foldable80.Scale);
        Assert.Equal(0.61f, foldable67.Scale);
        Assert.Equal(0.50f, foldable50.Scale);
        Assert.True(foldable100.LinearUpscaling);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Low_memory_releases_catalog_immediately_but_waits_for_safe_window_to_trim_pool_and_compact(
        bool playback,
        bool end,
        bool panel,
        bool nativePopup
    )
    {
        var policy = new AndroidPowerPolicy();
        var steps = new List<string>();
        var popupChecks = 0;

        bool Step(float now, bool signal, bool p, bool e, bool pan, bool popup) =>
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                now,
                signal,
                p,
                e,
                pan,
                () =>
                {
                    popupChecks++;
                    return popup;
                },
                () => steps.Add("catalog"),
                () => steps.Add("pool"),
                () => steps.Add("unload"),
                () => steps.Add("compact")
            );

        // No signal and nothing pending: native popup callback is not even polled.
        Assert.False(Step(5f, signal: false, false, false, false, popup: true));
        Assert.Equal(0, popupChecks);
        Assert.Empty(steps);

        // Unsafe frame (combat/replay, end-of-run, BPP panel, or native popup/settings): catalog releases immediately, pool & GC wait.
        Assert.False(Step(10f, signal: true, playback, end, panel, nativePopup));
        Assert.Equal(["catalog"], steps);
        Assert.Equal(nativePopup ? 1 : 0, popupChecks);

        // Still unsafe on later frame: still no pool trim or GC.
        Assert.False(Step(20f, signal: false, playback, end, panel, nativePopup));
        Assert.Equal(["catalog"], steps);

        // First safe frame (no new signal): runs catalog re-check, pool trim, unload, and compact in order once.
        Assert.True(Step(25f, signal: false, false, false, false, popup: false));
        Assert.Equal(["catalog", "catalog", "pool", "unload", "compact"], steps);

        // Next safe frame with no new signal does not repeat or poll popup state.
        var checksBeforeIdle = popupChecks;
        Assert.False(Step(26f, signal: false, false, false, false, popup: false));
        Assert.Equal(checksBeforeIdle, popupChecks);
        Assert.Equal(5, steps.Count);

        // Repeated signal inside 30s cooldown: catalog releases immediately, pool trim & GC wait out cooldown without polling popup.
        var checksBeforeCooldown = popupChecks;
        Assert.False(Step(35f, signal: true, false, false, false, popup: true));
        Assert.Equal(checksBeforeCooldown, popupChecks);
        Assert.Equal(6, steps.Count);

        // After 30s cooldown expires: runs once more.
        Assert.True(Step(55f, signal: false, false, false, false, popup: false));
        Assert.Equal(
            [
                "catalog",
                "catalog",
                "pool",
                "unload",
                "compact",
                "catalog",
                "catalog",
                "pool",
                "unload",
                "compact",
            ],
            steps
        );
    }

    [Fact]
    public void Safe_low_memory_unload_completes_remaining_steps_and_advances_cooldown_when_steps_throw()
    {
        var policy = new AndroidPowerPolicy();
        var steps = new List<string>();

        var ran = AndroidPowerGovernor.TryHandleLowMemory(
            policy,
            10f,
            signal: true,
            playback: false,
            end: false,
            panel: false,
            isNativePopupOpen: () => throw new InvalidOperationException("popup boom"),
            releaseCatalog: () =>
            {
                steps.Add("catalog");
                throw new InvalidOperationException("catalog boom");
            },
            releaseIdleCards: () =>
            {
                steps.Add("pool");
                throw new InvalidOperationException("pool boom");
            },
            unloadUnusedAssets: () =>
            {
                steps.Add("unload");
                throw new InvalidOperationException("unload boom");
            },
            compactManagedHeap: () =>
            {
                steps.Add("compact");
                throw new InvalidOperationException("compact boom");
            }
        );

        Assert.True(ran);
        Assert.Equal(["catalog", "pool", "unload", "compact"], steps);

        // Cooldown advanced and pending flag cleared despite step exceptions.
        Assert.False(
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                11f,
                signal: false,
                playback: false,
                end: false,
                panel: false,
                isNativePopupOpen: () => false,
                releaseCatalog: () => steps.Add("unexpected"),
                releaseIdleCards: () => steps.Add("unexpected"),
                unloadUnusedAssets: () => steps.Add("unexpected"),
                compactManagedHeap: () => steps.Add("unexpected")
            )
        );
        Assert.False(
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                39f,
                signal: true,
                playback: false,
                end: false,
                panel: false,
                isNativePopupOpen: () => false,
                releaseCatalog: () => steps.Add("cooldown_catalog"),
                releaseIdleCards: () => steps.Add("unexpected"),
                unloadUnusedAssets: () => steps.Add("unexpected"),
                compactManagedHeap: () => steps.Add("unexpected")
            )
        );
        Assert.True(
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                40f,
                signal: false,
                playback: false,
                end: false,
                panel: false,
                isNativePopupOpen: () => false,
                releaseCatalog: () => steps.Add("after_cooldown_catalog"),
                releaseIdleCards: () => steps.Add("after_cooldown_pool"),
                unloadUnusedAssets: () => steps.Add("after_cooldown_unload"),
                compactManagedHeap: () => steps.Add("after_cooldown_compact")
            )
        );
        Assert.Equal(
            [
                "catalog",
                "pool",
                "unload",
                "compact",
                "cooldown_catalog",
                "after_cooldown_catalog",
                "after_cooldown_pool",
                "after_cooldown_unload",
                "after_cooldown_compact",
            ],
            steps
        );
    }

    [Fact]
    public void TryHandleLowMemory_allocates_zero_bytes_on_idle_and_blocked_pending_frames()
    {
        var policy = new AndroidPowerPolicy();
        Func<bool> popupOpen = static () => true;
        Action noop = static () => { };

        // Warm up JIT and static paths.
        Assert.False(
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                1f,
                signal: false,
                playback: false,
                end: false,
                panel: false,
                popupOpen,
                noop,
                noop,
                noop,
                noop
            )
        );
        var beforeIdle = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 64; i++)
            Assert.False(
                AndroidPowerGovernor.TryHandleLowMemory(
                    policy,
                    2f + i,
                    signal: false,
                    playback: false,
                    end: false,
                    panel: false,
                    popupOpen,
                    noop,
                    noop,
                    noop,
                    noop
                )
            );
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - beforeIdle);

        Assert.False(
            AndroidPowerGovernor.TryHandleLowMemory(
                policy,
                100f,
                signal: true,
                playback: false,
                end: false,
                panel: false,
                popupOpen,
                noop,
                noop,
                noop,
                noop
            )
        );
        var beforePending = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 64; i++)
            Assert.False(
                AndroidPowerGovernor.TryHandleLowMemory(
                    policy,
                    101f + i,
                    signal: false,
                    playback: false,
                    end: false,
                    panel: false,
                    popupOpen,
                    noop,
                    noop,
                    noop,
                    noop
                )
            );
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - beforePending);
    }
}
