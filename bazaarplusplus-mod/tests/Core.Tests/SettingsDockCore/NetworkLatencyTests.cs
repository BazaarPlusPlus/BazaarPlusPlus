#nullable enable
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Localization;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class NetworkLatencyTests
{
    [Theory]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultSuccess,
        200,
        null,
        true,
        PlayTheBazaarRequestOutcome.Succeeded
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultDataProcessingError,
        200,
        "JSON error",
        true,
        PlayTheBazaarRequestOutcome.Ignore
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultProtocolError,
        503,
        "HTTP/1.1 503 Service Unavailable",
        true,
        PlayTheBazaarRequestOutcome.HttpServerError
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultProtocolError,
        403,
        "HTTP/1.1 403 Forbidden",
        true,
        PlayTheBazaarRequestOutcome.Transport
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultConnectionError,
        0,
        "Request aborted",
        true,
        PlayTheBazaarRequestOutcome.Ignore
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultConnectionError,
        0,
        "Request timeout",
        true,
        PlayTheBazaarRequestOutcome.Timeout
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultConnectionError,
        0,
        "Cannot connect to destination host",
        false,
        PlayTheBazaarRequestOutcome.Offline
    )]
    [InlineData(
        PlayTheBazaarEndpoint.UnityResultConnectionError,
        0,
        "Cannot connect to destination host",
        true,
        PlayTheBazaarRequestOutcome.Transport
    )]
    public void ClassifyOutcome_distinguishes_success_5xx_timeout_offline_abort_and_transport(
        int unityResult,
        long statusCode,
        string? error,
        bool networkReachable,
        PlayTheBazaarRequestOutcome expected
    )
    {
        Assert.Equal(
            expected,
            PlayTheBazaarEndpoint.ClassifyOutcome(unityResult, statusCode, error, networkReachable)
        );
    }

    [Theory]
    [InlineData("8f9c2a1b3d4e5f6a-HKG", "HKG")]
    [InlineData("91a2b3c4d5e6f7a8-nrt", "NRT")]
    [InlineData(" 91a2b3c4d5e6f7a8-SIN , 1111-LAX ", "SIN")]
    [InlineData("abc-1234", null)]
    [InlineData("no-dash-pop-too-long-abcdef", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseCfRayPop_extracts_valid_iata_suffix(string? raw, string? expected)
    {
        Assert.Equal(expected, PlayTheBazaarEndpoint.ParseCfRayPop(raw));
    }

    [Fact]
    public void EdgeLocations_resolves_cities_in_all_three_locales_and_falls_back_on_unknown()
    {
        Assert.Equal(
            ("Tokyo", "NRT"),
            EdgeLocations.Resolve("nrt", "en", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            ("东京", "NRT"),
            EdgeLocations.Resolve("NRT", "zh-CN", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            ("東京", "NRT"),
            EdgeLocations.Resolve("NRT", "zh-TW", BppChineseLocaleMode.Taiwan)
        );
        Assert.Equal(
            ("雪梨", "SYD"),
            EdgeLocations.Resolve("SYD", "zh-Hant", BppChineseLocaleMode.Taiwan)
        );
        Assert.Equal(
            (null, "ZZZ"),
            EdgeLocations.Resolve("zzz", "zh-CN", BppChineseLocaleMode.Mainland)
        );
        Assert.Equal(
            (null, null),
            EdgeLocations.Resolve(null, "en", BppChineseLocaleMode.Mainland)
        );
    }

    [Fact]
    public void Display_changes_on_sample_staleness_locale_and_layout()
    {
        var now = DateTimeOffset.UtcNow;
        using var scheduler = new NetworkLatencyPingScheduler(
            TimeSpan.FromSeconds(5),
            () => null,
            utcNow: () => now
        );
        Assert.True(scheduler.ShouldRender("en", default, out _));
        Assert.False(scheduler.ShouldRender("en", default, out _));
        scheduler.ObservePing(42, true, NetworkLatencyFailureKind.None, null);
        Assert.True(scheduler.ShouldRender("en", default, out _));
        now += NetworkLatencyPolicy.StaleSampleAge;
        Assert.True(scheduler.ShouldRender("en", default, out _));
        Assert.False(scheduler.ShouldRender("en", default, out _));
        Assert.True(scheduler.ShouldRender("zh", default, out _));
        scheduler.InvalidateDisplay();
        Assert.True(scheduler.ShouldRender("zh", default, out _));
    }

    [Fact]
    public void Scheduler_tracks_single_ping_with_consistent_tier()
    {
        var now = new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
        using var scheduler = new NetworkLatencyPingScheduler(
            TimeSpan.FromSeconds(5),
            () => null,
            utcNow: () => now
        );

        // Warm 1-RTT ping sets Good immediately.
        scheduler.ObservePing(112, true, NetworkLatencyFailureKind.None, "bbb-NRT");
        Assert.True(scheduler.Snapshot.HasSample);
        Assert.Equal(112, scheduler.Snapshot.PingMs);
        Assert.Equal(NetworkLatencyTier.Good, scheduler.Snapshot.Tier);

        // Slow ping (200-449ms) -> Slow (2 bars).
        now = now.AddSeconds(5);
        scheduler.ObservePing(310, true, NetworkLatencyFailureKind.None, "ccc-HKG");
        Assert.Equal(310, scheduler.Snapshot.PingMs);
        Assert.Equal(NetworkLatencyTier.Slow, scheduler.Snapshot.Tier);
        Assert.Equal("HKG", scheduler.Snapshot.EdgePop);

        // Bad ping (>=450ms) -> Bad (1 bar), immediately snaps back on recovery.
        now = now.AddSeconds(5);
        scheduler.ObservePing(620, true, NetworkLatencyFailureKind.None, "ddd-SJC");
        Assert.Equal(NetworkLatencyTier.Bad, scheduler.Snapshot.Tier);

        now = now.AddSeconds(5);
        scheduler.ObservePing(108, true, NetworkLatencyFailureKind.None, "eee-NRT");
        Assert.Equal(NetworkLatencyTier.Good, scheduler.Snapshot.Tier);
        Assert.Equal("NRT", scheduler.Snapshot.EdgePop);

        // Failure switches immediately to Error and clears POP on transport error.
        now = now.AddSeconds(5);
        scheduler.ObservePing(5000, false, NetworkLatencyFailureKind.Timeout, null);
        Assert.Equal(NetworkLatencyTier.Error, scheduler.Snapshot.Tier);
        Assert.Equal(NetworkLatencyFailureKind.Timeout, scheduler.Snapshot.LastFailureKind);
        Assert.Null(scheduler.Snapshot.EdgePop);
    }

    [Fact]
    public void Scheduler_aborts_on_hide_blur_suspend_backs_off_on_null_start_and_disposes_when_abort_throws()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
        long ticks = 0;
        const long freq = 1000;
        var created = new List<FakePingHandle>();
        var returnNull = false;

        using var scheduler = new NetworkLatencyPingScheduler(
            TimeSpan.FromSeconds(5),
            () =>
            {
                if (returnNull)
                    return null;
                var h = new FakePingHandle();
                created.Add(h);
                return h;
            },
            getTicks: () => ticks,
            tickFrequency: freq,
            utcNow: () => nowUtc
        );

        // 1. Initial cold-TLS ping (>= 200 ms) triggers warm follow-up without publishing stale POP/latency.
        scheduler.Tick(1f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Single(created);
        ticks += 380;
        created[0].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "aaa-NRT");
        scheduler.Tick(1.38f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.True(created[0].Disposed);
        Assert.False(scheduler.Snapshot.HasSample);
        Assert.Null(scheduler.Snapshot.EdgePop);

        // 150 ms later warm follow-up fires and records true 1-RTT.
        scheduler.Tick(1.55f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(2, created.Count);
        ticks += 112;
        created[1].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "bbb-NRT");
        scheduler.Tick(1.66f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(112, scheduler.Snapshot.PingMs);
        Assert.Equal("NRT", scheduler.Snapshot.EdgePop);

        // 2. Opening a panel (active=false) while ping is in flight MUST abort+dispose even if Abort throws,
        // and closing 10s later MUST NOT record a fake 10s red ping.
        scheduler.Tick(7f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(3, created.Count);
        created[2].ThrowOnAbort = true;
        ticks += 20;
        scheduler.Tick(7.02f, active: false, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.True(created[2].Aborted);
        Assert.True(created[2].Disposed);
        Assert.False(scheduler.HasInFlight);

        nowUtc = nowUtc.AddSeconds(10);
        ticks += 10_000;
        scheduler.Tick(17.02f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(4, created.Count);
        Assert.Equal(112, scheduler.Snapshot.PingMs);

        // 3. OS mobile suspend gap (>2.5s wall jump without blur frame) aborts in-flight ping immediately.
        nowUtc = nowUtc.AddSeconds(12);
        ticks += 12_000;
        scheduler.Tick(17.10f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.True(created[3].Aborted);
        Assert.True(created[3].Disposed);
        Assert.Equal(5, created.Count);

        // 4. Short (<2.5s) mobile pause/blur callback aborts in-flight ping so a 1s pause never records as red.
        ticks += 100;
        created[4].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "ccc-NRT");
        scheduler.Tick(17.20f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(100, scheduler.Snapshot.PingMs);

        scheduler.Tick(22.30f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(6, created.Count);
        scheduler.NotifySuspended();
        Assert.True(created[5].Aborted);
        Assert.True(created[5].Disposed);
        nowUtc = nowUtc.AddSeconds(1);
        ticks += 1_000;
        created[5].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "stale-SJC");
        scheduler.Tick(23.30f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(7, created.Count);
        Assert.Equal(100, scheduler.Snapshot.PingMs);
        Assert.Equal("NRT", scheduler.Snapshot.EdgePop);

        // 5. Direct online switch (Wi-Fi -> Cellular) while in flight discards finished old handle and starts fresh same tick.
        created[6].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "old-FRA");
        ticks += 90;
        scheduler.Tick(23.39f, active: true, focused: true, NetworkReachabilityKind.Carrier);
        Assert.True(created[6].Aborted);
        Assert.True(created[6].Disposed);
        Assert.Equal(8, created.Count);
        Assert.Equal(100, scheduler.Snapshot.PingMs);
        Assert.Equal("NRT", scheduler.Snapshot.EdgePop);

        // Finish carrier ping so scheduler becomes idle for 5s, then direct switch Cellular -> Wi-Fi starts immediately.
        ticks += 85;
        created[7].Finish(PlayTheBazaarEndpoint.UnityResultSuccess, 200, null, "cell-HKG");
        scheduler.Tick(23.48f, active: true, focused: true, NetworkReachabilityKind.Carrier);
        Assert.Equal(85, scheduler.Snapshot.PingMs);
        Assert.Equal("HKG", scheduler.Snapshot.EdgePop);

        // Still well before next scheduled ping (28.48f), switching back to LocalArea triggers immediate re-ping.
        scheduler.Tick(24.0f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(9, created.Count);

        // 6. Null handle from SendWebRequest backs off for the full interval (no per-frame retry storm).
        scheduler.NotifySuspended();
        returnNull = true;
        var startsBeforeNull = created.Count;
        scheduler.Tick(30f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        returnNull = false;
        scheduler.Tick(30.02f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(startsBeforeNull, created.Count);
        scheduler.Tick(35.1f, active: true, focused: true, NetworkReachabilityKind.LocalArea);
        Assert.Equal(startsBeforeNull + 1, created.Count);
    }

    [Fact]
    public void Inline_signal_and_popover_always_share_the_same_tier_and_bars()
    {
        var now = new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
        using var scheduler = new NetworkLatencyPingScheduler(
            TimeSpan.FromSeconds(5),
            () => null,
            utcNow: () => now
        );

        // Waiting state.
        var waitInline = NetworkLatencyFormatting.FormatInline(scheduler.Snapshot, now);
        var waitPop = NetworkLatencyFormatting.FormatPopover(
            scheduler.Snapshot,
            "zh-CN",
            BppChineseLocaleMode.Mainland
        );
        Assert.False(waitInline.HasSample);
        Assert.Equal(waitInline.Tier, waitPop.HeaderTier);
        Assert.Equal(waitInline.LitBars, waitPop.HeaderLitBars);
        Assert.Equal("--", waitPop.PingNumberText);

        // Good state -> 3 green bars, no tip.
        scheduler.ObservePing(118, true, NetworkLatencyFailureKind.None, "aaa-NRT");
        var goodInline = NetworkLatencyFormatting.FormatInline(scheduler.Snapshot, now);
        var goodPop = NetworkLatencyFormatting.FormatPopover(
            scheduler.Snapshot,
            "zh-CN",
            BppChineseLocaleMode.Mainland
        );
        Assert.Equal(NetworkLatencyTier.Good, goodInline.Tier);
        Assert.Equal(3, goodInline.LitBars);
        Assert.Equal(goodInline.Tier, goodPop.HeaderTier);
        Assert.Equal(goodInline.LitBars, goodPop.HeaderLitBars);
        Assert.Equal("网络通畅", goodPop.Title);
        Assert.Null(goodPop.Tip);
        Assert.Equal("延迟", goodPop.PingLabel);
        Assert.Equal("118", goodPop.PingNumberText);
        Assert.Equal("ms", goodPop.PingUnitText);
        Assert.Equal("节点", goodPop.NodeLabel);
        Assert.Equal("东京", goodPop.NodeCity);
        Assert.Equal("NRT", goodPop.NodeCode);

        // Bad state (650ms) -> BOTH inline and popover are Bad (Red, 1 bar) — never mismatched.
        scheduler.ObservePing(650, true, NetworkLatencyFailureKind.None, "bbb-SJC");
        var badInline = NetworkLatencyFormatting.FormatInline(scheduler.Snapshot, now);
        var badPop = NetworkLatencyFormatting.FormatPopover(
            scheduler.Snapshot,
            "en",
            BppChineseLocaleMode.Mainland
        );
        Assert.Equal(NetworkLatencyTier.Bad, badInline.Tier);
        Assert.Equal(1, badInline.LitBars);
        Assert.Equal(badInline.Tier, badPop.HeaderTier);
        Assert.Equal(badInline.LitBars, badPop.HeaderLitBars);
        Assert.Equal("Connection is poor", badPop.Title);
        Assert.NotNull(badPop.Tip);
        Assert.Equal("San Jose", badPop.NodeCity);
        Assert.Equal("SJC", badPop.NodeCode);

        // Stale after 45s.
        Assert.False(
            NetworkLatencyFormatting.FormatInline(scheduler.Snapshot, now.AddSeconds(10)).IsStale
        );
        Assert.True(
            NetworkLatencyFormatting.FormatInline(scheduler.Snapshot, now.AddSeconds(50)).IsStale
        );

        // Server 5xx error vs offline error.
        scheduler.ObservePing(180, false, NetworkLatencyFailureKind.HttpError, "ccc-SIN");
        var errPop = NetworkLatencyFormatting.FormatPopover(
            scheduler.Snapshot,
            "zh-TW",
            BppChineseLocaleMode.Taiwan
        );
        Assert.Equal(NetworkLatencyTier.Error, errPop.HeaderTier);
        Assert.Equal(0, errPop.HeaderLitBars);
        Assert.Equal("異常", errPop.PingFailureText);
        Assert.Equal("新加坡", errPop.NodeCity);
    }

    [Theory]
    [MemberData(nameof(TouchHudLayoutTests.Screens), MemberType = typeof(TouchHudLayoutTests))]
    public void Touch_network_latency_layout_clears_gear_clock_and_fits_safe_area(string screenName)
    {
        var metrics = TouchHudLayoutTests.Metrics(screenName);
        var safe = metrics.SafeArea;
        var gearSize = metrics.MinTarget;
        var gear = new TouchRect(
            safe.Right - gearSize - metrics.Dp(8),
            safe.Top + metrics.Dp(8),
            gearSize,
            gearSize
        );

        var runLayout = TouchHudLayout.NetworkLatency(metrics, gear, inRun: true, shortcutCount: 2);
        Assert.False(runLayout.Obstructed);
        Assert.True(safe.Contains(runLayout.Visual));
        Assert.True(safe.Contains(runLayout.Hit));
        Assert.True(safe.Contains(runLayout.Popover));
        Assert.False(runLayout.Hit.Overlaps(gear));
        Assert.False(runLayout.Popover.Overlaps(runLayout.Hit));
        Assert.True(runLayout.Hit.Height >= metrics.MinTarget - 0.01f);
        Assert.True(runLayout.Hit.Right <= TouchHudLayout.WallClockLeft(metrics, gear) + 0.01f);
        if (ScreenFill.GathersHudAbove(metrics.CanvasWidth / metrics.CanvasHeight))
        {
            var rowRight = Math.Min(runLayout.Visual.Left, runLayout.Hit.Left);
            Assert.False(
                runLayout.Hit.Overlaps(TouchHudLayout.ShortcutInRow(metrics, gear, 0, rowRight))
            );
            Assert.False(
                runLayout.Hit.Overlaps(TouchHudLayout.ShortcutInRow(metrics, gear, 1, rowRight))
            );
        }

        // Measured visible in-run wall clock anchors the signal tightly beside the clock digits.
        var measuredClock = new TouchWallClockAnchor(
            Visible: true,
            Left: gear.Left - metrics.Dp(34f),
            CenterY: gear.CenterY + metrics.Dp(2f)
        );
        var besideClock = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: true,
            shortcutCount: 2,
            wallClock: measuredClock
        );
        Assert.False(besideClock.Obstructed);
        Assert.Equal(measuredClock.Left - metrics.Dp(8f), besideClock.Visual.Right, 0.01f);
        Assert.Equal(measuredClock.CenterY, besideClock.Visual.CenterY, 0.01f);

        // When the player disables the in-game clock, the signal snuggles directly beside the gear.
        var hiddenClock = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: true,
            shortcutCount: 2,
            wallClock: new TouchWallClockAnchor(Visible: false, Left: 0f, CenterY: 0f)
        );
        Assert.False(hiddenClock.Obstructed);
        Assert.Equal(gear.Left - metrics.Dp(8f), hiddenClock.Visual.Right, 0.01f);

        var menuFallback = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: false,
            shortcutCount: 1
        );
        Assert.True(safe.Contains(menuFallback.Visual));
        Assert.True(safe.Contains(menuFallback.Hit));
        Assert.True(safe.Contains(menuFallback.Popover));
        Assert.False(menuFallback.Hit.Overlaps(gear));

        var measuredLeft = gear.Left - gear.Width * 3.5f;
        var menuMeasured = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: false,
            shortcutCount: 1,
            mainMenuCurrencyLeft: measuredLeft
        );
        Assert.True(menuMeasured.Hit.Right <= measuredLeft + 0.01f);
    }

    [Fact]
    public void Square_screen_combat_clock_footprint_and_ultra_narrow_viewports_are_safe()
    {
        var metrics = TouchMetrics.From(2480f, 2248f, 420f, 1080f, 0f, 0f, 2480f, 2248f);
        var gearSize = metrics.Dp(74f);
        var gear = new TouchRect(
            metrics.SafeArea.Right - gearSize - metrics.Dp(8f),
            metrics.SafeArea.Top + metrics.Dp(18f),
            gearSize,
            gearSize
        );
        var vault = new TouchRect(
            metrics.CanvasWidth * 0.65f,
            metrics.CanvasHeight * 0.72f,
            metrics.Dp(160f),
            metrics.Dp(96f)
        );
        var playback = TouchHudLayout.Playback(metrics, vault, boardTop: 190f);
        var clockFootprint = Union(Union(playback.Panel, playback.Speed), playback.Pause);

        var layout = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: true,
            shortcutCount: 2,
            avoid: clockFootprint
        );

        if (!layout.Obstructed)
        {
            Assert.False(layout.Hit.Overlaps(playback.Panel));
            Assert.False(layout.Hit.Overlaps(playback.Speed));
            Assert.False(layout.Hit.Overlaps(playback.Pause));
            Assert.False(layout.Visual.Overlaps(clockFootprint));
            Assert.False(layout.Popover.Overlaps(clockFootprint));
            Assert.True(metrics.SafeArea.Contains(layout.Hit));
            Assert.True(metrics.SafeArea.Contains(layout.Popover));
        }

        var smallGear = new TouchRect(
            metrics.SafeArea.Right - 60f - metrics.Dp(8f),
            metrics.SafeArea.Top + metrics.Dp(8f),
            60f,
            60f
        );
        var smallLayout = TouchHudLayout.NetworkLatency(
            metrics,
            smallGear,
            inRun: true,
            shortcutCount: 2,
            avoid: clockFootprint
        );
        Assert.False(smallLayout.Popover.Overlaps(clockFootprint));
        Assert.True(metrics.SafeArea.Contains(smallLayout.Popover));

        var narrow = TouchMetrics.From(160f, 100f, 160f, 100f, 0f, 0f, 160f, 100f);
        var narrowGear = new TouchRect(120f, 8f, 32f, 32f);
        Assert.True(
            TouchHudLayout
                .NetworkLatency(narrow, narrowGear, inRun: true, shortcutCount: 0)
                .Obstructed
        );

        var flat = TouchMetrics.From(320f, 20f, 160f, 20f, 0f, 0f, 320f, 20f);
        var flatGear = new TouchRect(280f, 0f, 32f, 32f);
        Assert.True(
            TouchHudLayout.NetworkLatency(flat, flatGear, inRun: true, shortcutCount: 0).Obstructed
        );

        var tight = TouchMetrics.From(452f, 1206f, 420f, 1080f, 0f, 0f, 452f, 1206f);
        var tightGear = new TouchRect(tight.SafeArea.Right - 56f, 8f, 48f, 48f);
        var tightLayout = TouchHudLayout.NetworkLatency(
            tight,
            tightGear,
            inRun: true,
            shortcutCount: 0
        );
        Assert.True(tightLayout.Obstructed || tight.SafeArea.Contains(tightLayout.Popover));

        // On square-ish screens, in-run signal stays beside the wall clock while shortcuts sit to its left.
        var squareMeasuredClock = new TouchWallClockAnchor(
            Visible: true,
            Left: gear.Left - metrics.Dp(32f),
            CenterY: gear.CenterY
        );
        var squareBesideClock = TouchHudLayout.NetworkLatency(
            metrics,
            gear,
            inRun: true,
            shortcutCount: 2,
            wallClock: squareMeasuredClock
        );
        Assert.False(squareBesideClock.Obstructed);
        Assert.Equal(
            squareMeasuredClock.Left - metrics.Dp(8f),
            squareBesideClock.Visual.Right,
            0.01f
        );
        var squareRowRight = Math.Min(squareBesideClock.Visual.Left, squareBesideClock.Hit.Left);
        var firstShortcut = TouchHudLayout.Shortcut(
            metrics,
            gear,
            0,
            inRun: true,
            rowRightEdge: squareRowRight
        );
        var secondShortcut = TouchHudLayout.Shortcut(
            metrics,
            gear,
            1,
            inRun: true,
            rowRightEdge: squareRowRight
        );
        Assert.False(firstShortcut.Overlaps(squareBesideClock.Hit));
        Assert.False(secondShortcut.Overlaps(squareBesideClock.Hit));
        Assert.True(firstShortcut.Right <= squareBesideClock.Hit.Left + 0.01f);

        // Astra P1 counterexample: 660x660 square screen with top-band combat clock (boardTop=64).
        // When latency sits beside the clock and pushing shortcuts left would overlap Pause, shortcuts drop below gear.
        var sq660 = TouchMetrics.From(660f, 660f, 160f, 660f, 0f, 0f, 660f, 660f);
        var sq660Gear = new TouchRect(604f, 8f, 48f, 48f);
        var sq660ClockAnchor = new TouchWallClockAnchor(Visible: true, Left: 546f, CenterY: 32f);
        var sq660Vault = new TouchRect(476f, 560f, 112f, 90f);
        var sq660Playback = TouchHudLayout.Playback(sq660, sq660Vault, boardTop: 64f);
        var sq660Avoid = Union(
            Union(sq660Playback.Panel, sq660Playback.Speed),
            sq660Playback.Pause
        );
        var sq660Latency = TouchHudLayout.NetworkLatency(
            sq660,
            sq660Gear,
            inRun: true,
            shortcutCount: 2,
            avoid: sq660Avoid,
            wallClock: sq660ClockAnchor
        );
        Assert.False(sq660Latency.Obstructed);
        var sq660RowRight = Math.Min(sq660Latency.Visual.Left, sq660Latency.Hit.Left);
        var sq660First = TouchHudLayout.Shortcut(
            sq660,
            sq660Gear,
            0,
            inRun: true,
            rowRightEdge: sq660RowRight,
            shortcutCount: 2,
            avoid: sq660Avoid
        );
        var sq660Second = TouchHudLayout.Shortcut(
            sq660,
            sq660Gear,
            1,
            inRun: true,
            rowRightEdge: sq660RowRight,
            shortcutCount: 2,
            avoid: sq660Avoid
        );
        Assert.False(sq660First.Overlaps(sq660Avoid));
        Assert.False(sq660Second.Overlaps(sq660Avoid));
        Assert.False(sq660First.Overlaps(sq660Latency.Hit));
        Assert.False(sq660Second.Overlaps(sq660Latency.Hit));
        Assert.False(sq660First.Overlaps(sq660Second));

        // Astra P1 counterexample: 230x230 narrow square screen where in-row shortcuts would clamp and self-overlap.
        var sq230 = TouchMetrics.From(230f, 230f, 160f, 230f, 0f, 0f, 230f, 230f);
        var sq230Gear = new TouchRect(174f, 8f, 48f, 48f);
        var sq230ClockAnchor = new TouchWallClockAnchor(Visible: true, Left: 140f, CenterY: 32f);
        var sq230Latency = TouchHudLayout.NetworkLatency(
            sq230,
            sq230Gear,
            inRun: true,
            shortcutCount: 2,
            wallClock: sq230ClockAnchor
        );
        var sq230RowRight = Math.Min(sq230Latency.Visual.Left, sq230Latency.Hit.Left);
        var sq230First = TouchHudLayout.Shortcut(
            sq230,
            sq230Gear,
            0,
            inRun: true,
            rowRightEdge: sq230RowRight,
            shortcutCount: 2
        );
        var sq230Second = TouchHudLayout.Shortcut(
            sq230,
            sq230Gear,
            1,
            inRun: true,
            rowRightEdge: sq230RowRight,
            shortcutCount: 2
        );
        Assert.False(sq230First.Overlaps(sq230Second));
        Assert.False(sq230First.Overlaps(sq230Gear));
        Assert.False(sq230Second.Overlaps(sq230Gear));

        // 150x300 dp with 48dp gear leaves room for no popover (<160dp) -> Obstructed.
        var crowded = TouchMetrics.From(150f, 300f, 160f, 300f, 0f, 0f, 150f, 300f);
        var crowdedGear = new TouchRect(
            crowded.SafeArea.Right - 48f - 8f,
            crowded.SafeArea.Top + 8f,
            48f,
            48f
        );
        var crowdedLayout = TouchHudLayout.NetworkLatency(
            crowded,
            crowdedGear,
            inRun: true,
            shortcutCount: 2
        );
        Assert.True(crowdedLayout.Obstructed);
    }

    [Fact]
    public void Network_latency_visibility_obeys_obstructions_and_does_not_flicker_on_desktop_card_hover()
    {
        Assert.True(HudVisibility.TouchNetworkLatency(default, false, true, true));
        Assert.False(HudVisibility.TouchNetworkLatency(default, true, true, true));
        Assert.False(HudVisibility.TouchNetworkLatency(default, false, false, true));
        Assert.False(HudVisibility.TouchNetworkLatency(default, false, true, false));
        Assert.False(
            HudVisibility.TouchNetworkLatency(default, false, true, true, fullRunReplayActive: true)
        );
        Assert.False(
            HudVisibility.TouchNetworkLatency(
                new NativeHudState(false, true, false, false),
                false,
                true,
                true
            )
        );
        Assert.True(
            HudVisibility.DesktopNetworkLatency(
                new NativeHudState(
                    HasPopup: false,
                    IsInspectingCard: true,
                    IsEndOfRun: false,
                    IsChangingScene: false
                ),
                panelOpen: false,
                enabled: true,
                anchorAvailable: true,
                screenshotSuppressed: false
            )
        );
        Assert.False(
            HudVisibility.DesktopNetworkLatency(
                default,
                false,
                true,
                true,
                screenshotSuppressed: true
            )
        );
        Assert.True(
            HudVisibility.DesktopNetworkLatency(
                default,
                false,
                true,
                true,
                screenshotSuppressed: false
            )
        );
    }

    [Fact]
    public void Card_layout_expands_for_long_copy_and_wraps_cleanly_when_viewport_clamps_width()
    {
        // 1. Long English unreachable copy + long node city ("Ho Chi Minh City (SGN)") on a roomy viewport:
        //    Card widens beyond the old 216/228 fixed cap so Title, Tip, and Node fit on single lines without truncation.
        const float scale = 1.5f;
        const float titleW = 305f;
        const float tipW = 335f;
        const float pingLabelW = 52f;
        const float pingValueW = 94f;
        const float nodeLabelW = 58f;
        const float nodeCityW = 192f;
        const float nodeCodeW = 48f;

        var roomyPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: scale,
            availableWidth: 900f,
            hasTip: true,
            titleSingleLineWidth: titleW,
            tipSingleLineWidth: tipW,
            pingLabelWidth: pingLabelW,
            pingValueWidth: pingValueW,
            nodeLabelWidth: nodeLabelW,
            nodeCitySingleLineWidth: nodeCityW,
            nodeCodeWidth: nodeCodeW,
            hasPingUnit: true
        );
        Assert.False(roomyPlan.NeedsTitleWrap);
        Assert.False(roomyPlan.NeedsTipWrap);
        Assert.False(roomyPlan.StackNodeCode);
        Assert.False(roomyPlan.NeedsNodeCityWrap);
        Assert.True(roomyPlan.CardWidth > 228f * scale);
        Assert.True(roomyPlan.CardWidth <= 348f * scale);
        Assert.True(roomyPlan.TitleAvailableWidth >= titleW + 2f * scale);
        Assert.True(roomyPlan.TipAvailableWidth >= tipW + 2f * scale);

        var roomyGeo = NetworkLatencyCardLayout.ComputeGeometry(
            roomyPlan,
            scale: scale,
            hasTip: true,
            measuredTitleHeight: 20f * scale,
            measuredTipHeight: 16f * scale,
            measuredPingValueHeight: 18f * scale,
            measuredNodeCityHeight: 18f * scale,
            measuredNodeCodeHeight: 14f * scale
        );
        Assert.Equal(roomyGeo.PadX, roomyGeo.TipLeft, 0.01f);
        Assert.True(roomyGeo.HeaderIconLeft < roomyGeo.PadX);
        Assert.True(roomyGeo.TitleLeft > roomyGeo.PadX + roomyGeo.HeaderIconSize * 0.75f);
        Assert.True(roomyGeo.PingValueMaxWidth >= pingValueW);
        Assert.True(roomyGeo.NodeValueMaxWidth >= nodeCityW + roomyGeo.NodeCodeGap + nodeCodeW);

        var gapAboveDivider = roomyGeo.DividerTop - (roomyGeo.TipTop + roomyGeo.TipHeight);
        var gapBelowDivider = roomyGeo.PingRowTop - (roomyGeo.DividerTop + roomyGeo.DividerHeight);
        Assert.Equal(gapAboveDivider, gapBelowDivider, 0.01f);

        // 2. Short Chinese Good state (no Tip) stays compact at 216u * scale with symmetric divider rhythm.
        var compactPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 2f,
            availableWidth: 1200f,
            hasTip: false,
            titleSingleLineWidth: 128f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 54f,
            pingValueWidth: 82f,
            nodeLabelWidth: 54f,
            nodeCitySingleLineWidth: 74f,
            nodeCodeWidth: 56f,
            hasPingUnit: true
        );
        Assert.Equal(432f, compactPlan.CardWidth, 0.01f);
        Assert.False(compactPlan.NeedsTitleWrap);
        Assert.False(compactPlan.NeedsTipWrap);
        Assert.False(compactPlan.StackNodeCode);

        var compactGeo = NetworkLatencyCardLayout.ComputeGeometry(
            compactPlan,
            scale: 2f,
            hasTip: false,
            measuredTitleHeight: 38f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 36f,
            measuredNodeCityHeight: 36f,
            measuredNodeCodeHeight: 28f
        );
        Assert.Equal(0f, compactGeo.TipHeight, 0.01f);
        Assert.Equal(
            compactGeo.DividerTop - (compactGeo.TitleTop + compactGeo.TitleHeight),
            compactGeo.PingRowTop - (compactGeo.DividerTop + compactGeo.DividerHeight),
            0.01f
        );

        // 3. Narrow split-screen (190u): Title/Tip wrap AND long Node ("Ho Chi Minh City" + "(SGN)") stacks code
        //    underneath instead of ellipsizing city.
        var clampedPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: 190f,
            hasTip: true,
            titleSingleLineWidth: 195f,
            tipSingleLineWidth: 215f,
            pingLabelWidth: 38f,
            pingValueWidth: 54f,
            nodeLabelWidth: 32f,
            nodeCitySingleLineWidth: 100f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        Assert.Equal(190f, clampedPlan.CardWidth, 0.01f);
        Assert.True(clampedPlan.NeedsTitleWrap);
        Assert.True(clampedPlan.NeedsTipWrap);
        Assert.True(clampedPlan.StackNodeCode);
        Assert.True(clampedPlan.NodeCityAvailableWidth >= 100f);
        Assert.False(clampedPlan.NeedsNodeCityWrap);

        var wrappedGeo = NetworkLatencyCardLayout.ComputeGeometry(
            clampedPlan,
            scale: 1f,
            hasTip: true,
            measuredTitleHeight: 42f,
            measuredTipHeight: 36f,
            measuredPingValueHeight: 19f,
            measuredNodeCityHeight: 19f,
            measuredNodeCodeHeight: 15f
        );
        Assert.True(wrappedGeo.TitleHeight >= 44f);
        Assert.True(wrappedGeo.TipHeight >= 38f);
        Assert.True(wrappedGeo.StackNodeCode);
        Assert.True(
            wrappedGeo.NodeRowHeight >= wrappedGeo.NodeCityHeight + wrappedGeo.NodeCodeHeight
        );
        Assert.True(wrappedGeo.TipTop >= wrappedGeo.TitleTop + wrappedGeo.TitleHeight);
        Assert.True(wrappedGeo.DividerTop >= wrappedGeo.TipTop + wrappedGeo.TipHeight + 7.5f);
        Assert.True(
            wrappedGeo.CardHeight >= wrappedGeo.NodeRowTop + wrappedGeo.NodeRowHeight + 11.5f
        );

        // Ultra-narrow (160u): city itself exceeds NodeCityAvailableWidth -> wraps city AND stacks (SGN) below.
        var ultraNarrowPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: 160f,
            hasTip: false,
            titleSingleLineWidth: 110f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 32f,
            pingValueWidth: 48f,
            nodeLabelWidth: 32f,
            nodeCitySingleLineWidth: 100f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        Assert.True(ultraNarrowPlan.StackNodeCode);
        Assert.True(ultraNarrowPlan.NeedsNodeCityWrap);
        var ultraNarrowGeo = NetworkLatencyCardLayout.ComputeGeometry(
            ultraNarrowPlan,
            scale: 1f,
            hasTip: false,
            measuredTitleHeight: 20f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 19f,
            measuredNodeCityHeight: 36f,
            measuredNodeCodeHeight: 15f
        );
        Assert.True(ultraNarrowGeo.NodeCityHeight >= 38f);
        Assert.True(ultraNarrowGeo.NodeRowHeight >= 55f);

        // 4. Explicit newline in short Title or Tip triggers multi-line measurement.
        Assert.True(NetworkLatencyCardLayout.ContainsExplicitLineBreak("Line 1\nLine 2"));
        var explicitBreakPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: 400f,
            hasTip: true,
            titleSingleLineWidth: 80f,
            tipSingleLineWidth: 90f,
            pingLabelWidth: 34f,
            pingValueWidth: 42f,
            nodeLabelWidth: 34f,
            nodeCitySingleLineWidth: 48f,
            hasExplicitTitleBreak: true,
            hasExplicitTipBreak: true
        );
        Assert.True(explicitBreakPlan.NeedsTitleWrap);
        Assert.True(explicitBreakPlan.NeedsTipWrap);
        var explicitBreakGeo = NetworkLatencyCardLayout.ComputeGeometry(
            explicitBreakPlan,
            scale: 1f,
            hasTip: true,
            measuredTitleHeight: 40f,
            measuredTipHeight: 34f
        );
        Assert.True(explicitBreakGeo.TitleHeight >= 42f);
        Assert.True(explicitBreakGeo.TipHeight >= 36f);

        // 5. Long Ping failure copy wraps cleanly and shifts NodeRowTop downward without overlap.
        var wrapPingPlan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: 185f,
            hasTip: false,
            titleSingleLineWidth: 110f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 34f,
            pingValueWidth: 148f,
            nodeLabelWidth: 34f,
            nodeCitySingleLineWidth: 52f,
            hasPingUnit: false
        );
        Assert.True(wrapPingPlan.NeedsPingValueWrap);
        var wrapPingGeo = NetworkLatencyCardLayout.ComputeGeometry(
            wrapPingPlan,
            scale: 1f,
            hasTip: false,
            measuredTitleHeight: 20f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 38f,
            measuredNodeCityHeight: 19f
        );
        Assert.True(wrapPingGeo.PingRowHeight >= 40f);
        Assert.True(
            wrapPingGeo.NodeRowTop >= wrapPingGeo.PingRowTop + wrapPingGeo.PingRowHeight + 1.99f
        );
        Assert.True(
            wrapPingGeo.CardHeight >= wrapPingGeo.NodeRowTop + wrapPingGeo.NodeRowHeight + 11.99f
        );
    }

    [Fact]
    public void Dynamic_mobile_popover_avoids_combat_clock_shortcuts_and_hides_when_viewport_cannot_fit()
    {
        // 1. 600x270 landscape with Combat Clock at (439, 190, 104, 80):
        //    Full pipeline no-tip -> with-tip -> no-tip shifts cleanly to (254,64) -> (215,64) -> (254,64).
        var m600 = TouchMetrics.From(600f, 270f, 160f, 270f, 0f, 0f, 600f, 270f);
        var gear600 = new TouchRect(544f, 8f, 48f, 48f);
        var clock600 = new TouchWallClockAnchor(Visible: true, Left: 478f, CenterY: 32f);
        var vault600 = new TouchRect(335f, 194f, 100f, 76f);
        var playback600 = TouchHudLayout.Playback(m600, vault600);
        var avoid600 = Union(Union(playback600.Panel, playback600.Speed), playback600.Pause);
        var layout600 = TouchHudLayout.NetworkLatency(
            m600,
            gear600,
            inRun: true,
            shortcutCount: 2,
            avoid: avoid600,
            wallClock: clock600
        );
        Assert.False(layout600.Obstructed);
        var shortcuts600 = TouchHudLayout.ResolveShortcuts(
            m600,
            gear600,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(layout600.Visual.Left, layout600.Hit.Left),
            avoid: avoid600
        );
        Assert.Equal(2, shortcuts600.Count);
        Assert.False(shortcuts600.First.Overlaps(shortcuts600.Second));
        var budget600 = TouchHudLayout.MaxLatencyPopoverWidth(
            m600,
            shortcuts600,
            layout600.Visual,
            layout600.Hit
        );

        var goodPlan600 = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: budget600,
            hasTip: false,
            titleSingleLineWidth: 118f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 28f,
            pingValueWidth: 46f,
            nodeLabelWidth: 32f,
            nodeCitySingleLineWidth: 52f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        var goodGeo600 = NetworkLatencyCardLayout.ComputeGeometry(
            goodPlan600,
            scale: 1f,
            hasTip: false,
            measuredTitleHeight: 19f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 18f,
            measuredNodeCityHeight: 18f,
            measuredNodeCodeHeight: 14f
        );
        var tipPlan600 = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: budget600,
            hasTip: true,
            titleSingleLineWidth: 146f,
            tipSingleLineWidth: 162f,
            pingLabelWidth: 28f,
            pingValueWidth: 46f,
            nodeLabelWidth: 32f,
            nodeCitySingleLineWidth: 52f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        var tipGeo600 = NetworkLatencyCardLayout.ComputeGeometry(
            tipPlan600,
            scale: 1f,
            hasTip: true,
            measuredTitleHeight: 28f,
            measuredTipHeight: 22f,
            measuredPingValueHeight: 18f,
            measuredNodeCityHeight: 18f,
            measuredNodeCodeHeight: 14f
        );
        Assert.True(tipGeo600.CardHeight >= 136f);

        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m600,
                gear600,
                shortcuts600,
                layout600.Visual,
                layout600.Hit,
                layout600.Visual.Right,
                goodGeo600.CardWidth,
                goodGeo600.CardHeight,
                avoid600,
                out var noTip1
            )
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m600,
                gear600,
                shortcuts600,
                layout600.Visual,
                layout600.Hit,
                layout600.Visual.Right,
                tipGeo600.CardWidth,
                tipGeo600.CardHeight,
                avoid600,
                out var withTip
            )
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m600,
                gear600,
                shortcuts600,
                layout600.Visual,
                layout600.Hit,
                layout600.Visual.Right,
                goodGeo600.CardWidth,
                goodGeo600.CardHeight,
                avoid600,
                out var noTip2
            )
        );
        Assert.Equal(254f, noTip1.Left, 0.01f);
        Assert.Equal(64f, noTip1.Top, 0.01f);
        Assert.Equal(215f, withTip.Left, 0.01f);
        Assert.Equal(64f, withTip.Top, 0.01f);
        Assert.Equal(noTip1, noTip2);
        AssertPopoverClear(m600, withTip, layout600.Hit, gear600, shortcuts600, avoid600);

        // 2. 230x230 narrow square: full pipeline wraps inside 160dp budget and clears vertical shortcuts.
        var sq230 = TouchMetrics.From(230f, 230f, 160f, 230f, 0f, 0f, 230f, 230f);
        var sq230Gear = new TouchRect(174f, 8f, 48f, 48f);
        var sq230Clock = new TouchWallClockAnchor(Visible: true, Left: 140f, CenterY: 32f);
        var sq230Layout = TouchHudLayout.NetworkLatency(
            sq230,
            sq230Gear,
            inRun: true,
            shortcutCount: 2,
            wallClock: sq230Clock
        );
        Assert.False(sq230Layout.Obstructed);
        var sq230Shortcuts = TouchHudLayout.ResolveShortcuts(
            sq230,
            sq230Gear,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(sq230Layout.Visual.Left, sq230Layout.Hit.Left)
        );
        var sq230Budget = TouchHudLayout.MaxLatencyPopoverWidth(
            sq230,
            sq230Shortcuts,
            sq230Layout.Visual,
            sq230Layout.Hit
        );
        Assert.Equal(160f, sq230Budget, 0.01f);
        var sq230Plan = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: sq230Budget,
            hasTip: false,
            titleSingleLineWidth: 110f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 28f,
            pingValueWidth: 46f,
            nodeLabelWidth: 30f,
            nodeCitySingleLineWidth: 100f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        Assert.True(sq230Plan.StackNodeCode);
        var sq230Geo = NetworkLatencyCardLayout.ComputeGeometry(
            sq230Plan,
            scale: 1f,
            hasTip: false,
            measuredTitleHeight: 20f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 19f,
            measuredNodeCityHeight: 36f,
            measuredNodeCodeHeight: 15f
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                sq230,
                sq230Gear,
                sq230Shortcuts,
                sq230Layout.Visual,
                sq230Layout.Hit,
                sq230Layout.Visual.Right,
                sq230Geo.CardWidth,
                sq230Geo.CardHeight,
                null,
                out var sq230Pop
            )
        );
        AssertPopoverClear(sq230, sq230Pop, sq230Layout.Hit, sq230Gear, sq230Shortcuts, null);

        // 3. 280x205: separate visible short copy, must-hide wrapped tall copy (188dp), and restore visibility.
        var m280 = TouchMetrics.From(280f, 205f, 160f, 205f, 0f, 0f, 280f, 205f);
        var gear280 = new TouchRect(224f, 8f, 48f, 48f);
        var clock280 = new TouchWallClockAnchor(Visible: true, Left: 160f, CenterY: 32f);
        var layout280 = TouchHudLayout.NetworkLatency(
            m280,
            gear280,
            inRun: true,
            shortcutCount: 2,
            wallClock: clock280
        );
        Assert.False(layout280.Obstructed);
        var shortcuts280 = TouchHudLayout.ResolveShortcuts(
            m280,
            gear280,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(layout280.Visual.Left, layout280.Hit.Left)
        );
        var budget280 = TouchHudLayout.MaxLatencyPopoverWidth(
            m280,
            shortcuts280,
            layout280.Visual,
            layout280.Hit
        );
        Assert.Equal(210f, budget280, 0.01f);

        var shortPlan280 = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: budget280,
            hasTip: false,
            titleSingleLineWidth: 112f,
            tipSingleLineWidth: 0f,
            pingLabelWidth: 28f,
            pingValueWidth: 44f,
            nodeLabelWidth: 30f,
            nodeCitySingleLineWidth: 50f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        var shortGeo280 = NetworkLatencyCardLayout.ComputeGeometry(
            shortPlan280,
            scale: 1f,
            hasTip: false,
            measuredTitleHeight: 19f,
            measuredTipHeight: 0f,
            measuredPingValueHeight: 18f,
            measuredNodeCityHeight: 18f,
            measuredNodeCodeHeight: 14f
        );
        Assert.Equal(107f, shortGeo280.CardHeight, 0.01f);
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m280,
                gear280,
                shortcuts280,
                layout280.Visual,
                layout280.Hit,
                layout280.Visual.Right,
                shortGeo280.CardWidth,
                shortGeo280.CardHeight,
                null,
                out var pop280Short
            )
        );
        AssertPopoverClear(m280, pop280Short, layout280.Hit, gear280, shortcuts280, null);

        var tallPlan280 = NetworkLatencyCardLayout.ComputeWidth(
            scale: 1f,
            availableWidth: budget280,
            hasTip: true,
            titleSingleLineWidth: 185f,
            tipSingleLineWidth: 205f,
            pingLabelWidth: 32f,
            pingValueWidth: 50f,
            nodeLabelWidth: 32f,
            nodeCitySingleLineWidth: 100f,
            nodeCodeWidth: 32f,
            hasPingUnit: true
        );
        Assert.True(tallPlan280.NeedsTitleWrap);
        Assert.True(tallPlan280.NeedsTipWrap);
        Assert.True(tallPlan280.StackNodeCode);
        var tallGeo280 = NetworkLatencyCardLayout.ComputeGeometry(
            tallPlan280,
            scale: 1f,
            hasTip: true,
            measuredTitleHeight: 42f,
            measuredTipHeight: 36f,
            measuredPingValueHeight: 19f,
            measuredNodeCityHeight: 19f,
            measuredNodeCodeHeight: 15f
        );
        Assert.Equal(188f, tallGeo280.CardHeight, 0.01f);
        Assert.False(
            TouchHudLayout.TryPlaceLatencyPopover(
                m280,
                gear280,
                shortcuts280,
                layout280.Visual,
                layout280.Hit,
                layout280.Visual.Right,
                tallGeo280.CardWidth,
                tallGeo280.CardHeight,
                null,
                out _
            )
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m280,
                gear280,
                shortcuts280,
                layout280.Visual,
                layout280.Hit,
                layout280.Visual.Right,
                shortGeo280.CardWidth,
                shortGeo280.CardHeight,
                null,
                out var pop280Restored
            )
        );
        Assert.Equal(pop280Short, pop280Restored);

        // 4. Short 320x190: badge stays visible (Obstructed=false) because short 216x107 card fits at (6,64);
        //    oversized tall card hides popover only, then short card restores popover visibility.
        var m320 = TouchMetrics.From(320f, 190f, 160f, 190f, 0f, 0f, 320f, 190f);
        var gear320 = new TouchRect(264f, 8f, 48f, 48f);
        var clock320 = new TouchWallClockAnchor(Visible: true, Left: 208f, CenterY: 32f);
        var layout320 = TouchHudLayout.NetworkLatency(
            m320,
            gear320,
            inRun: true,
            shortcutCount: 2,
            wallClock: clock320
        );
        Assert.False(layout320.Obstructed);
        Assert.Equal(6f, layout320.Popover.Left, 0.01f);
        Assert.Equal(64f, layout320.Popover.Top, 0.01f);
        Assert.Equal(216f, layout320.Popover.Width, 0.01f);
        Assert.Equal(107f, layout320.Popover.Height, 0.01f);
        var shortcuts320 = TouchHudLayout.ResolveShortcuts(
            m320,
            gear320,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(layout320.Visual.Left, layout320.Hit.Left)
        );
        AssertPopoverClear(m320, layout320.Popover, layout320.Hit, gear320, shortcuts320, null);
        Assert.False(
            TouchHudLayout.TryPlaceLatencyPopover(
                m320,
                gear320,
                shortcuts320,
                layout320.Visual,
                layout320.Hit,
                layout320.Visual.Right,
                216f,
                140f,
                null,
                out _
            )
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m320,
                gear320,
                shortcuts320,
                layout320.Visual,
                layout320.Hit,
                layout320.Visual.Right,
                216f,
                107f,
                null,
                out var pop320Restored
            )
        );
        Assert.Equal(layout320.Popover, pop320Restored);

        // 5. 400x250 tight 4dp clearance:
        //    128dp & 127dp fit at 4dp clearance while 107dp keeps preferred 8dp gap.
        var m400 = TouchMetrics.From(400f, 250f, 160f, 250f, 0f, 0f, 400f, 250f);
        var gear400 = new TouchRect(344f, 8f, 48f, 48f);
        var clock400 = new TouchWallClockAnchor(Visible: true, Left: 278f, CenterY: 32f);
        var vault400 = new TouchRect(190f, 120f, 80f, 68f);
        var pb400 = TouchHudLayout.Playback(m400, vault400);
        var avoid400 = Union(Union(pb400.Panel, pb400.Speed), pb400.Pause);
        var layout400 = TouchHudLayout.NetworkLatency(
            m400,
            gear400,
            inRun: true,
            shortcutCount: 2,
            avoid: avoid400,
            wallClock: clock400
        );
        Assert.False(layout400.Obstructed);
        var shortcuts400 = TouchHudLayout.ResolveShortcuts(
            m400,
            gear400,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(layout400.Visual.Left, layout400.Hit.Left),
            avoid: avoid400
        );
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m400,
                gear400,
                shortcuts400,
                layout400.Visual,
                layout400.Hit,
                layout400.Visual.Right,
                216f,
                128f,
                avoid400,
                out var pop400Tight128
            )
        );
        Assert.Equal(54f, pop400Tight128.Left, 0.01f);
        Assert.Equal(60f, pop400Tight128.Top, 0.01f);
        AssertPopoverClear(m400, pop400Tight128, layout400.Hit, gear400, shortcuts400, avoid400);
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m400,
                gear400,
                shortcuts400,
                layout400.Visual,
                layout400.Hit,
                layout400.Visual.Right,
                216f,
                127f,
                avoid400,
                out var pop400Tight127
            )
        );
        AssertPopoverClear(m400, pop400Tight127, layout400.Hit, gear400, shortcuts400, avoid400);
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                m400,
                gear400,
                shortcuts400,
                layout400.Visual,
                layout400.Hit,
                layout400.Visual.Right,
                216f,
                107f,
                avoid400,
                out var pop400Pref107
            )
        );
        Assert.Equal(64f, pop400Pref107.Top, 0.01f);

        // 6. Tall-gear foldable square screen (2480x2248@420, 74dp gear):
        //    In-row shortcuts to the left of the badge never clamp popover width, and wide card clears them.
        var fold = TouchMetrics.From(2480f, 2248f, 420f, 1080f, 0f, 0f, 2480f, 2248f);
        var foldGearSize = fold.Dp(74f);
        var foldGear = new TouchRect(
            fold.SafeArea.Right - foldGearSize - fold.Dp(8f),
            fold.SafeArea.Top + fold.Dp(18f),
            foldGearSize,
            foldGearSize
        );
        var foldClock = new TouchWallClockAnchor(
            Visible: true,
            Left: foldGear.Left - fold.Dp(36f),
            CenterY: foldGear.CenterY
        );
        var foldLayout = TouchHudLayout.NetworkLatency(
            fold,
            foldGear,
            inRun: true,
            shortcutCount: 2,
            wallClock: foldClock
        );
        Assert.False(foldLayout.Obstructed);
        var foldShortcuts = TouchHudLayout.ResolveShortcuts(
            fold,
            foldGear,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(foldLayout.Visual.Left, foldLayout.Hit.Left)
        );
        Assert.True(foldShortcuts.First.Right <= foldLayout.Hit.Left + 0.01f);
        var foldBudget = TouchHudLayout.MaxLatencyPopoverWidth(
            fold,
            foldShortcuts,
            foldLayout.Visual,
            foldLayout.Hit
        );
        Assert.True(foldBudget >= fold.Dp(NetworkLatencyCardLayout.MaxCardWidth));
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                fold,
                foldGear,
                foldShortcuts,
                foldLayout.Visual,
                foldLayout.Hit,
                foldLayout.Visual.Right,
                fold.Dp(NetworkLatencyCardLayout.MaxCardWidth),
                fold.Dp(140f),
                null,
                out var foldWideCard
            )
        );
        AssertPopoverClear(fold, foldWideCard, foldLayout.Hit, foldGear, foldShortcuts, null);

        // 7. Roomy 20:9 phone keeps wide auto-sized cards inside SafeArea and right-aligned to the badge.
        var phone = TouchHudLayoutTests.Metrics("2400x1080@420 cutouts");
        var gear = new TouchRect(
            phone.SafeArea.Right - phone.MinTarget - phone.Dp(8f),
            phone.SafeArea.Top + phone.Dp(8f),
            phone.MinTarget,
            phone.MinTarget
        );
        var baseLayout = TouchHudLayout.NetworkLatency(phone, gear, inRun: true, shortcutCount: 2);
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                phone,
                gear,
                true,
                2,
                baseLayout.Visual,
                baseLayout.Hit,
                baseLayout.Visual.Right,
                phone.Dp(312f),
                phone.Dp(136f),
                null,
                out var wideCard
            )
        );
        Assert.True(phone.SafeArea.Contains(wideCard));
        Assert.False(wideCard.Overlaps(baseLayout.Hit));
        Assert.Equal(baseLayout.Visual.Right, wideCard.Right, 0.01f);
    }

    [Fact]
    public void Popover_placement_matches_independent_4dp_feasibility_oracle_across_grid()
    {
        var widths = new[] { 320f, 360f, 400f, 480f, 600f };
        var heights = new[] { 210f, 230f, 250f, 280f };
        var reserves = new[] { 56f, 64f, 72f, 80f };
        var cards = new[] { (216f, 107f), (216f, 128f), (240f, 140f), (260f, 150f) };

        var placedCount = 0;
        foreach (var w in widths)
        foreach (var h in heights)
        {
            var m = TouchMetrics.From(w, h, 160f, h, 0f, 0f, w, h);
            var gear = new TouchRect(w - 56f, 8f, 48f, 48f);
            var clock = new TouchWallClockAnchor(Visible: true, Left: w - 122f, CenterY: 32f);
            foreach (var reserve in reserves)
            {
                var vault = new TouchRect(w * 0.48f, h - reserve - 68f, 80f, 68f);
                var pb = TouchHudLayout.Playback(m, vault);
                var avoid = Union(Union(pb.Panel, pb.Speed), pb.Pause);
                var layout = TouchHudLayout.NetworkLatency(
                    m,
                    gear,
                    inRun: true,
                    shortcutCount: 2,
                    avoid: avoid,
                    wallClock: clock
                );
                if (layout.Visual.Width <= 0f)
                    continue;
                var shortcuts = TouchHudLayout.ResolveShortcuts(
                    m,
                    gear,
                    inRun: true,
                    shortcutCount: 2,
                    rowRightEdge: Math.Min(layout.Visual.Left, layout.Hit.Left),
                    avoid: avoid
                );
                var obstacles = new[]
                {
                    layout.Hit,
                    gear,
                    shortcuts.First,
                    shortcuts.Second,
                    avoid,
                };

                foreach (var (cw, ch) in cards)
                {
                    var expectedFeasible = IndependentHasFeasible4dpPlacement(m, obstacles, cw, ch);
                    var actual = TouchHudLayout.TryPlaceLatencyPopover(
                        m,
                        gear,
                        shortcuts,
                        layout.Visual,
                        layout.Hit,
                        layout.Visual.Right,
                        cw,
                        ch,
                        avoid,
                        out var placed
                    );
                    Assert.Equal(expectedFeasible, actual);
                    if (actual)
                    {
                        placedCount++;
                        AssertPopoverClear(m, placed, layout.Hit, gear, shortcuts, avoid);
                    }
                }
            }
        }

        Assert.True(placedCount > 100);
    }

    [Fact]
    public void Cross_frame_shortcut_layout_sync_prevents_popover_overlap_across_row_and_column_flips()
    {
        // Path A: 1040x1000@640 (4.32 units/dp), wallClock.Left 690.4 -> 693.6 -> 690.4
        // crosses ShortcutInRowFits threshold while previously sharing a 4-unit floor bucket (448).
        var mA = TouchMetrics.From(1040f, 1000f, 640f, 1080f, 0f, 0f, 1040f, 1000f);
        var dpA = mA.UnitsPerDp;
        var gearA = new TouchRect(204f * dpA, 8f * dpA, 48f * dpA, 48f * dpA);
        var clockA1 = new TouchWallClockAnchor(Visible: true, Left: 690.4f, CenterY: 32f * dpA);
        var clockA2 = new TouchWallClockAnchor(Visible: true, Left: 693.6f, CenterY: 32f * dpA);

        TouchShortcutsLayoutKey? shortcutsKeyA = null;
        TouchShortcutBounds placedShortcutsA = default;
        long relayoutsA = 0;
        TouchLatencyBadgeLayoutKey? badgeKeyA = null;
        TouchLatencyLayout badgeLayoutA = default;

        void StepFrame(
            TouchMetrics m,
            string screen,
            TouchRect gear,
            TouchWallClockAnchor clock,
            ref TouchShortcutsLayoutKey? sKey,
            ref TouchShortcutBounds sBounds,
            ref long relayouts,
            ref TouchLatencyBadgeLayoutKey? bKey,
            ref TouchLatencyLayout bLayout,
            out TouchRect placedPopover
        )
        {
            var probeLatency = TouchHudLayout.NetworkLatency(
                m,
                gear,
                inRun: true,
                shortcutCount: 2,
                wallClock: clock
            );
            float? rowRight = !probeLatency.Obstructed
                ? Math.Min(probeLatency.Visual.Left, probeLatency.Hit.Left)
                : null;
            var inRow = TouchHudLayout.ShortcutsFitInRow(m, gear, true, 2, rowRight);
            var nextSKey = TouchShortcutsLayoutKey.Create(
                screen,
                gear,
                true,
                2,
                rowRight,
                inRow,
                null
            );
            if (nextSKey != sKey)
            {
                sKey = nextSKey;
                sBounds = TouchHudLayout.ResolveShortcuts(m, gear, true, 2, rowRight);
                relayouts++;
            }

            var nextBKey = TouchLatencyBadgeLayoutKey.Create(
                screen,
                gear,
                inRun: true,
                shortcutCount: 2,
                shortcutLayoutRevision: relayouts,
                currencyLeft: null,
                wallClock: clock,
                avoid: null
            );
            if (nextBKey != bKey)
            {
                bKey = nextBKey;
                bLayout = TouchHudLayout.NetworkLatency(
                    m,
                    gear,
                    inRun: true,
                    placedShortcuts: sBounds,
                    wallClock: clock
                );
            }

            Assert.False(bLayout.Obstructed);
            var availW = TouchHudLayout.MaxLatencyPopoverWidth(
                m,
                sBounds,
                bLayout.Visual,
                bLayout.Hit
            );
            var dp = m.UnitsPerDp;
            var plan = NetworkLatencyCardLayout.ComputeWidth(
                scale: dp,
                availableWidth: availW,
                hasTip: true,
                titleSingleLineWidth: 125f * dp,
                tipSingleLineWidth: 156f * dp,
                pingLabelWidth: 24f * dp,
                pingValueWidth: 54f * dp,
                nodeLabelWidth: 30f * dp,
                nodeCitySingleLineWidth: 105f * dp,
                nodeCodeWidth: 32f * dp,
                hasPingUnit: true
            );
            var geo = NetworkLatencyCardLayout.ComputeGeometry(
                plan,
                scale: dp,
                hasTip: true,
                measuredTitleHeight: 20f * dp,
                measuredTipHeight: 16f * dp,
                measuredPingValueHeight: 18f * dp,
                measuredNodeCityHeight: 18f * dp,
                measuredNodeCodeHeight: 14f * dp
            );
            Assert.True(
                TouchHudLayout.TryPlaceLatencyPopover(
                    m,
                    gear,
                    sBounds,
                    bLayout.Visual,
                    bLayout.Hit,
                    bLayout.Visual.Right,
                    geo.CardWidth,
                    geo.CardHeight,
                    null,
                    out placedPopover
                )
            );
            AssertPopoverClear(m, placedPopover, bLayout.Hit, gear, sBounds, null);
        }

        StepFrame(
            mA,
            "1040x1000@640",
            gearA,
            clockA1,
            ref shortcutsKeyA,
            ref placedShortcutsA,
            ref relayoutsA,
            ref badgeKeyA,
            ref badgeLayoutA,
            out var popA1
        );
        Assert.False(shortcutsKeyA!.Value.InRow);
        Assert.Equal(1, relayoutsA);
        var verticalShortcutsA = placedShortcutsA;

        StepFrame(
            mA,
            "1040x1000@640",
            gearA,
            clockA2,
            ref shortcutsKeyA,
            ref placedShortcutsA,
            ref relayoutsA,
            ref badgeKeyA,
            ref badgeLayoutA,
            out var popA2
        );
        Assert.True(shortcutsKeyA!.Value.InRow);
        Assert.Equal(2, relayoutsA);

        StepFrame(
            mA,
            "1040x1000@640",
            gearA,
            clockA1,
            ref shortcutsKeyA,
            ref placedShortcutsA,
            ref relayoutsA,
            ref badgeKeyA,
            ref badgeLayoutA,
            out var popA3
        );
        Assert.False(shortcutsKeyA!.Value.InRow);
        Assert.Equal(3, relayoutsA);
        Assert.Equal(popA1, popA3);

        // Defense-in-depth: even if stale vertical shortcuts are supplied at clockA2, popover still clears them.
        var staleLayoutA2 = TouchHudLayout.NetworkLatency(
            mA,
            gearA,
            inRun: true,
            placedShortcuts: verticalShortcutsA,
            wallClock: clockA2
        );
        var staleAvail = TouchHudLayout.MaxLatencyPopoverWidth(
            mA,
            verticalShortcutsA,
            staleLayoutA2.Visual,
            staleLayoutA2.Hit
        );
        Assert.True(staleAvail <= 190.01f * dpA);
        Assert.True(
            TouchHudLayout.TryPlaceLatencyPopover(
                mA,
                gearA,
                verticalShortcutsA,
                staleLayoutA2.Visual,
                staleLayoutA2.Hit,
                staleLayoutA2.Visual.Right,
                staleAvail,
                128f * dpA,
                null,
                out var stalePop
            )
        );
        AssertPopoverClear(mA, stalePop, staleLayoutA2.Hit, gearA, verticalShortcutsA, null);

        // Path B: 1040x960@640, wallClock.Left = 160.06dp, gear.Height 48 -> 48.08dp.
        // Integer-rounded GearHeight stays equal, yet ShortcutLayoutRevision forces badge rebuild and clears vertical shortcuts.
        var mB = TouchMetrics.From(1040f, 960f, 640f, 1080f, 0f, 0f, 1040f, 960f);
        var dpB = mB.UnitsPerDp;
        var gearB1 = new TouchRect(204f * dpB, 8f * dpB, 48f * dpB, 48f * dpB);
        var gearB2 = new TouchRect(204f * dpB, 8f * dpB, 48f * dpB, 48.08f * dpB);
        Assert.Equal((int)MathF.Round(gearB1.Height), (int)MathF.Round(gearB2.Height));
        var clockB = new TouchWallClockAnchor(
            Visible: true,
            Left: 160.06f * dpB,
            CenterY: 32f * dpB
        );

        TouchShortcutsLayoutKey? shortcutsKeyB = null;
        TouchShortcutBounds placedShortcutsB = default;
        long relayoutsB = 0;
        TouchLatencyBadgeLayoutKey? badgeKeyB = null;
        TouchLatencyLayout badgeLayoutB = default;

        StepFrame(
            mB,
            "1040x960@640",
            gearB1,
            clockB,
            ref shortcutsKeyB,
            ref placedShortcutsB,
            ref relayoutsB,
            ref badgeKeyB,
            ref badgeLayoutB,
            out _
        );
        Assert.True(shortcutsKeyB!.Value.InRow);
        var badgeKeyBefore = badgeKeyB;

        StepFrame(
            mB,
            "1040x960@640",
            gearB2,
            clockB,
            ref shortcutsKeyB,
            ref placedShortcutsB,
            ref relayoutsB,
            ref badgeKeyB,
            ref badgeLayoutB,
            out _
        );
        Assert.False(shortcutsKeyB!.Value.InRow);
        Assert.Equal(2, relayoutsB);
        Assert.NotEqual(badgeKeyBefore, badgeKeyB);
    }

    [Fact]
    public void Badge_never_resurrects_under_in_row_shortcuts_and_retries_tight_4dp_and_combat_budgets()
    {
        // 1. 216x210 dp (gear=(176,8,32,32), wallClock=(124,24)) and 864x840@640 no-clock.
        //    Preflight is obstructed -> shortcuts take top row at (72,0,48,48) -> recomputing badge with
        //    actual placed shortcuts must stay Obstructed=true instead of overlapping shortcut 0.
        var m216 = TouchMetrics.From(216f, 210f, 160f, 210f, 0f, 0f, 216f, 210f);
        var gear216 = new TouchRect(176f, 8f, 32f, 32f);
        var clock216 = new TouchWallClockAnchor(Visible: true, Left: 124f, CenterY: 24f);
        var preflight216 = TouchHudLayout.NetworkLatency(
            m216,
            gear216,
            inRun: true,
            shortcutCount: 2,
            wallClock: clock216
        );
        Assert.True(preflight216.Obstructed);
        float? rowRight216 = !preflight216.Obstructed
            ? Math.Min(preflight216.Visual.Left, preflight216.Hit.Left)
            : null;
        var shortcuts216 = TouchHudLayout.ResolveShortcuts(
            m216,
            gear216,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: rowRight216
        );
        var final216 = TouchHudLayout.NetworkLatency(
            m216,
            gear216,
            inRun: true,
            placedShortcuts: shortcuts216,
            wallClock: clock216
        );
        Assert.True(final216.Obstructed);

        // 864x840@640 without measured wall clock also stays obstructed instead of overlapping shortcuts.
        var m864 = TouchMetrics.From(864f, 840f, 640f, 1080f, 0f, 0f, 864f, 840f);
        var dp864 = m864.UnitsPerDp;
        var gear864 = new TouchRect(176f * dp864, 8f * dp864, 32f * dp864, 32f * dp864);
        var pre864 = TouchHudLayout.NetworkLatency(m864, gear864, inRun: true, shortcutCount: 2);
        var sc864 = TouchHudLayout.ResolveShortcuts(
            m864,
            gear864,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: !pre864.Obstructed ? Math.Min(pre864.Visual.Left, pre864.Hit.Left) : null
        );
        var final864 = TouchHudLayout.NetworkLatency(
            m864,
            gear864,
            inRun: true,
            placedShortcuts: sc864
        );
        if (!final864.Obstructed)
        {
            for (var i = 0; i < sc864.Count; i++)
            {
                Assert.False(final864.Hit.Overlaps(sc864[i]));
                Assert.False(final864.Visual.Overlaps(sc864[i]));
            }
        }

        // Sweep narrow square viewports across preflight -> place shortcuts -> final badge recompute: 0 overlaps.
        var sweepWidths = new[] { 208f, 216f, 224f, 240f, 260f, 280f, 320f };
        var sweepHeights = new[] { 208f, 210f, 220f, 240f, 280f };
        var gearSizes = new[] { 24f, 32f, 40f, 48f };
        foreach (var sw in sweepWidths)
        foreach (var sh in sweepHeights)
        {
            if (sw < sh)
                continue;
            var sm = TouchMetrics.From(sw, sh, 160f, sh, 0f, 0f, sw, sh);
            foreach (var gs in gearSizes)
            {
                var g = new TouchRect(sw - gs - 8f, 8f, gs, gs);
                var pre = TouchHudLayout.NetworkLatency(sm, g, inRun: true, shortcutCount: 2);
                var sc = TouchHudLayout.ResolveShortcuts(
                    sm,
                    g,
                    inRun: true,
                    shortcutCount: 2,
                    rowRightEdge: !pre.Obstructed ? Math.Min(pre.Visual.Left, pre.Hit.Left) : null
                );
                var fin = TouchHudLayout.NetworkLatency(sm, g, inRun: true, placedShortcuts: sc);
                if (!fin.Obstructed)
                {
                    for (var i = 0; i < sc.Count; i++)
                    {
                        Assert.False(fin.Hit.Overlaps(sc[i]));
                        Assert.False(fin.Visual.Overlaps(sc[i]));
                    }
                    AssertPopoverClear(sm, fin.Popover, fin.Hit, g, sc, null);
                }
            }
        }

        // 2. 285..288 x 205 dp via shared production TryResolveLatencyPopover.
        //    8dp budget stacks node code to 144dp and fails, while shared 4dp retry budget fits inline at 127dp.
        foreach (var width in new[] { 285f, 286f, 287f, 288f })
        {
            var m = TouchMetrics.From(width, 205f, 160f, 205f, 0f, 0f, width, 205f);
            var g = new TouchRect(width - 56f, 8f, 48f, 48f);
            var wc = new TouchWallClockAnchor(Visible: true, Left: width - 120f, CenterY: 32f);
            var lay = TouchHudLayout.NetworkLatency(
                m,
                g,
                inRun: true,
                shortcutCount: 2,
                wallClock: wc
            );
            Assert.False(lay.Obstructed);
            var sc = TouchHudLayout.ResolveShortcuts(
                m,
                g,
                inRun: true,
                shortcutCount: 2,
                rowRightEdge: Math.Min(lay.Visual.Left, lay.Hit.Left)
            );
            var attempts = 0;
            var placedOk = TouchHudLayout.TryResolveLatencyPopover(
                m,
                g,
                sc,
                lay.Visual,
                lay.Hit,
                lay.Visual.Right,
                avoid: null,
                state: 0,
                measure: (_, availW) =>
                {
                    attempts++;
                    var p = NetworkLatencyCardLayout.ComputeWidth(
                        scale: 1f,
                        availableWidth: availW,
                        hasTip: true,
                        titleSingleLineWidth: 125f,
                        tipSingleLineWidth: 156f,
                        pingLabelWidth: 24f,
                        pingValueWidth: 54f,
                        nodeLabelWidth: 30f,
                        nodeCitySingleLineWidth: 105f,
                        nodeCodeWidth: 32f,
                        hasPingUnit: true
                    );
                    var geo = NetworkLatencyCardLayout.ComputeGeometry(
                        p,
                        scale: 1f,
                        hasTip: true,
                        measuredTitleHeight: 20f,
                        measuredTipHeight: 16f,
                        measuredPingValueHeight: 18f,
                        measuredNodeCityHeight: 18f,
                        measuredNodeCodeHeight: 14f
                    );
                    return (p, geo);
                },
                out var resolvedPlan,
                out var resolvedGeo,
                out var placed
            );
            Assert.True(placedOk);
            Assert.Equal(2, attempts);
            Assert.False(resolvedPlan.StackNodeCode);
            Assert.Equal(127f, resolvedGeo.CardHeight, 0.01f);
            Assert.Equal(6f, placed.Left, 0.01f);
            Assert.Equal(64f, placed.Top, 0.01f);
            AssertPopoverClear(m, placed, lay.Hit, g, sc, null);
        }

        // 3. 280x205 dp combat transition driven through shared EffectiveShortcuts + TryResolveLatencyPopover.
        var mc = TouchMetrics.From(280f, 205f, 160f, 205f, 0f, 0f, 280f, 205f);
        var gc = new TouchRect(224f, 8f, 48f, 48f);
        var wcc = new TouchWallClockAnchor(Visible: true, Left: 160f, CenterY: 32f);
        var preC = TouchHudLayout.NetworkLatency(
            mc,
            gc,
            inRun: true,
            shortcutCount: 2,
            wallClock: wcc
        );
        var laidOutShortcutsC = TouchHudLayout.ResolveShortcuts(
            mc,
            gc,
            inRun: true,
            shortcutCount: 2,
            rowRightEdge: Math.Min(preC.Visual.Left, preC.Hit.Left)
        );
        var (beforeCount, beforeBounds) = TouchHudLayout.EffectiveShortcuts(
            shortcutsVisible: true,
            activeShortcutCount: 2,
            laidOutShortcuts: laidOutShortcutsC
        );
        var (combatCount, combatBounds) = TouchHudLayout.EffectiveShortcuts(
            shortcutsVisible: false,
            activeShortcutCount: 2,
            laidOutShortcuts: laidOutShortcutsC
        );
        var (afterCount, afterBounds) = TouchHudLayout.EffectiveShortcuts(
            shortcutsVisible: true,
            activeShortcutCount: 2,
            laidOutShortcuts: laidOutShortcutsC
        );
        Assert.Equal(2, beforeCount);
        Assert.Equal(0, combatCount);
        Assert.Equal(0, combatBounds.Count);
        Assert.Equal(beforeBounds, afterBounds);

        var keyBeforeCombat = TouchLatencyBadgeLayoutKey.Create(
            "280x205",
            gc,
            inRun: true,
            shortcutCount: beforeCount,
            shortcutLayoutRevision: 1,
            currencyLeft: null,
            wallClock: wcc,
            avoid: null
        );
        var keyInCombat = TouchLatencyBadgeLayoutKey.Create(
            "280x205",
            gc,
            inRun: true,
            shortcutCount: combatCount,
            shortcutLayoutRevision: 1,
            currencyLeft: null,
            wallClock: wcc,
            avoid: null
        );
        var keyAfterCombat = TouchLatencyBadgeLayoutKey.Create(
            "280x205",
            gc,
            inRun: true,
            shortcutCount: afterCount,
            shortcutLayoutRevision: 1,
            currencyLeft: null,
            wallClock: wcc,
            avoid: null
        );
        Assert.NotEqual(keyBeforeCombat, keyInCombat);
        Assert.Equal(keyBeforeCombat, keyAfterCombat);

        static (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) MeasureSampleCard(
            int _,
            float availW
        )
        {
            var p = NetworkLatencyCardLayout.ComputeWidth(
                scale: 1f,
                availableWidth: availW,
                hasTip: true,
                titleSingleLineWidth: 125f,
                tipSingleLineWidth: 156f,
                pingLabelWidth: 24f,
                pingValueWidth: 54f,
                nodeLabelWidth: 30f,
                nodeCitySingleLineWidth: 105f,
                nodeCodeWidth: 32f,
                hasPingUnit: true
            );
            var g = NetworkLatencyCardLayout.ComputeGeometry(
                p,
                scale: 1f,
                hasTip: true,
                measuredTitleHeight: 20f,
                measuredTipHeight: 16f,
                measuredPingValueHeight: 18f,
                measuredNodeCityHeight: 18f,
                measuredNodeCodeHeight: 14f
            );
            return (p, g);
        }

        var layBeforeCombat = TouchHudLayout.NetworkLatency(
            mc,
            gc,
            inRun: true,
            placedShortcuts: beforeBounds,
            wallClock: wcc
        );
        Assert.False(
            TouchHudLayout.TryResolveLatencyPopover(
                mc,
                gc,
                beforeBounds,
                layBeforeCombat.Visual,
                layBeforeCombat.Hit,
                layBeforeCombat.Visual.Right,
                avoid: null,
                state: 0,
                MeasureSampleCard,
                out _,
                out _,
                out _
            )
        );

        var layInCombat = TouchHudLayout.NetworkLatency(
            mc,
            gc,
            inRun: true,
            placedShortcuts: combatBounds,
            wallClock: wcc
        );
        Assert.False(layInCombat.Obstructed);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                mc,
                gc,
                combatBounds,
                layInCombat.Visual,
                layInCombat.Hit,
                layInCombat.Visual.Right,
                avoid: null,
                state: 0,
                MeasureSampleCard,
                out var combatPlan,
                out var combatGeo,
                out var combatPop
            )
        );
        Assert.False(combatPlan.StackNodeCode);
        Assert.Equal(237f, combatGeo.CardWidth, 0.01f);
        Assert.Equal(127f, combatGeo.CardHeight, 0.01f);
        Assert.Equal(6f, combatPop.Left, 0.01f);
        Assert.Equal(64f, combatPop.Top, 0.01f);
        AssertPopoverClear(mc, combatPop, layInCombat.Hit, gc, combatBounds, null);

        var layAfterCombat = TouchHudLayout.NetworkLatency(
            mc,
            gc,
            inRun: true,
            placedShortcuts: afterBounds,
            wallClock: wcc
        );
        Assert.False(
            TouchHudLayout.TryResolveLatencyPopover(
                mc,
                gc,
                afterBounds,
                layAfterCombat.Visual,
                layAfterCombat.Hit,
                layAfterCombat.Visual.Right,
                avoid: null,
                state: 0,
                MeasureSampleCard,
                out _,
                out _,
                out _
            )
        );

        // 4. Combat clock open with hidden shortcuts in 320..350 x 205 dp.
        //    340x205 narrows around avoid=(236,117,104,88) to 222x127 at (6,64) with 8dp gap;
        //    all 18 widths 333..350 succeed; 320x205 preflight stays unobstructed at (6,64,202,107).
        var m340 = TouchMetrics.From(340f, 205f, 160f, 205f, 0f, 0f, 340f, 205f);
        var g340 = new TouchRect(284f, 8f, 48f, 48f);
        var wc340 = new TouchWallClockAnchor(Visible: true, Left: 220f, CenterY: 32f);
        var vault340 = new TouchRect(222f, 129f, 80f, 68f);
        Assert.True(TouchHudLayout.FitsBesideVault(m340, vault340));
        var pb340 = TouchHudLayout.Playback(m340, vault340);
        var avoid340 = Union(Union(pb340.Panel, pb340.Speed), pb340.Pause);
        var lay340 = TouchHudLayout.NetworkLatency(
            m340,
            g340,
            inRun: true,
            placedShortcuts: TouchShortcutBounds.Empty,
            avoid: avoid340,
            wallClock: wc340
        );
        Assert.False(lay340.Obstructed);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                m340,
                g340,
                TouchShortcutBounds.Empty,
                lay340.Visual,
                lay340.Hit,
                lay340.Visual.Right,
                avoid340,
                state: 0,
                MeasureSampleCard,
                out var plan340,
                out var geo340,
                out var pop340
            )
        );
        Assert.False(plan340.NeedsTitleWrap);
        Assert.False(plan340.NeedsTipWrap);
        Assert.False(plan340.StackNodeCode);
        Assert.Equal(222f, geo340.CardWidth, 0.01f);
        Assert.Equal(127f, geo340.CardHeight, 0.01f);
        Assert.Equal(6f, pop340.Left, 0.01f);
        Assert.Equal(64f, pop340.Top, 0.01f);
        Assert.True(avoid340.Left - pop340.Right >= 7.99f);
        AssertPopoverClear(m340, pop340, lay340.Hit, g340, TouchShortcutBounds.Empty, avoid340);

        for (var w = 333f; w <= 350f; w += 1f)
        {
            var mw = TouchMetrics.From(w, 205f, 160f, 205f, 0f, 0f, w, 205f);
            var gw = new TouchRect(w - 56f, 8f, 48f, 48f);
            var wcw = new TouchWallClockAnchor(Visible: true, Left: w - 120f, CenterY: 32f);
            var vw = new TouchRect(w - 118f, 129f, 80f, 68f);
            var pbw = TouchHudLayout.Playback(mw, vw);
            var avoidW = Union(Union(pbw.Panel, pbw.Speed), pbw.Pause);
            var layW = TouchHudLayout.NetworkLatency(
                mw,
                gw,
                inRun: true,
                placedShortcuts: TouchShortcutBounds.Empty,
                avoid: avoidW,
                wallClock: wcw
            );
            Assert.False(layW.Obstructed);
            Assert.True(
                TouchHudLayout.TryResolveLatencyPopover(
                    mw,
                    gw,
                    TouchShortcutBounds.Empty,
                    layW.Visual,
                    layW.Hit,
                    layW.Visual.Right,
                    avoidW,
                    state: 0,
                    MeasureSampleCard,
                    out _,
                    out _,
                    out var popW
                )
            );
            AssertPopoverClear(mw, popW, layW.Hit, gw, TouchShortcutBounds.Empty, avoidW);
        }

        var m320c = TouchMetrics.From(320f, 205f, 160f, 205f, 0f, 0f, 320f, 205f);
        var g320c = new TouchRect(264f, 8f, 48f, 48f);
        var wc320c = new TouchWallClockAnchor(Visible: true, Left: 200f, CenterY: 32f);
        var v320c = new TouchRect(202f, 129f, 80f, 68f);
        var pb320c = TouchHudLayout.Playback(m320c, v320c);
        var avoid320c = Union(Union(pb320c.Panel, pb320c.Speed), pb320c.Pause);
        var lay320c = TouchHudLayout.NetworkLatency(
            m320c,
            g320c,
            inRun: true,
            placedShortcuts: TouchShortcutBounds.Empty,
            avoid: avoid320c,
            wallClock: wc320c
        );
        Assert.False(lay320c.Obstructed);
        Assert.Equal(6f, lay320c.Popover.Left, 0.01f);
        Assert.Equal(64f, lay320c.Popover.Top, 0.01f);
        Assert.Equal(202f, lay320c.Popover.Width, 0.01f);
        Assert.Equal(107f, lay320c.Popover.Height, 0.01f);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                m320c,
                g320c,
                TouchShortcutBounds.Empty,
                lay320c.Visual,
                lay320c.Hit,
                lay320c.Visual.Right,
                avoid320c,
                state: 0,
                static (_, availW) =>
                {
                    var p = NetworkLatencyCardLayout.ComputeWidth(
                        scale: 1f,
                        availableWidth: availW,
                        hasTip: false,
                        titleSingleLineWidth: 112f,
                        tipSingleLineWidth: 0f,
                        pingLabelWidth: 24f,
                        pingValueWidth: 44f,
                        nodeLabelWidth: 30f,
                        nodeCitySingleLineWidth: 50f,
                        nodeCodeWidth: 32f,
                        hasPingUnit: true
                    );
                    var g = NetworkLatencyCardLayout.ComputeGeometry(
                        p,
                        scale: 1f,
                        hasTip: false,
                        measuredTitleHeight: 19f,
                        measuredTipHeight: 0f,
                        measuredPingValueHeight: 18f,
                        measuredNodeCityHeight: 18f,
                        measuredNodeCodeHeight: 14f
                    );
                    return (p, g);
                },
                out _,
                out _,
                out var pop320c
            )
        );
        Assert.Equal(6f, pop320c.Left, 0.01f);
        Assert.Equal(64f, pop320c.Top, 0.01f);
        Assert.Equal(202f, pop320c.Width, 0.01f);
        Assert.Equal(107f, pop320c.Height, 0.01f);
        Assert.True(avoid320c.Left - pop320c.Right >= 7.99f);
        AssertPopoverClear(
            m320c,
            pop320c,
            lay320c.Hit,
            g320c,
            TouchShortcutBounds.Empty,
            avoid320c
        );

        // 5. P2 obstructed-state cache: same key while obstructed does not rebuild every frame,
        //    whereas key change or dead root when unobstructed triggers rebuild.
        Assert.False(
            TouchHudLayout.NeedsLatencyBadgeRebuild(
                keyBeforeCombat,
                keyBeforeCombat,
                currentObstructed: true,
                rootAlive: false
            )
        );
        Assert.True(
            TouchHudLayout.NeedsLatencyBadgeRebuild(
                keyBeforeCombat,
                keyInCombat,
                currentObstructed: true,
                rootAlive: false
            )
        );
        Assert.True(
            TouchHudLayout.NeedsLatencyBadgeRebuild(
                keyBeforeCombat,
                keyBeforeCombat,
                currentObstructed: false,
                rootAlive: false
            )
        );
        Assert.False(
            TouchHudLayout.NeedsLatencyBadgeRebuild(
                keyBeforeCombat,
                keyBeforeCombat,
                currentObstructed: false,
                rootAlive: true
            )
        );
    }

    [Fact]
    public void Latency_popover_uses_unified_obstacle_intervals_for_preflight_detail_and_zero_false_negatives()
    {
        static (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) MeasureSampleCard(
            float scale,
            float availW
        )
        {
            var p = NetworkLatencyCardLayout.ComputeWidth(
                scale: scale,
                availableWidth: availW,
                hasTip: true,
                titleSingleLineWidth: 125f * scale,
                tipSingleLineWidth: 156f * scale,
                pingLabelWidth: 24f * scale,
                pingValueWidth: 54f * scale,
                nodeLabelWidth: 30f * scale,
                nodeCitySingleLineWidth: 105f * scale,
                nodeCodeWidth: 32f * scale,
                hasPingUnit: true
            );
            var g = NetworkLatencyCardLayout.ComputeGeometry(
                p,
                scale: scale,
                hasTip: true,
                measuredTitleHeight: 20f * scale,
                measuredTipHeight: 16f * scale,
                measuredPingValueHeight: 18f * scale,
                measuredNodeCityHeight: 18f * scale,
                measuredNodeCodeHeight: 14f * scale
            );
            return (p, g);
        }

        static (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) MeasureShortCard(
            float scale,
            float availW
        )
        {
            var p = NetworkLatencyCardLayout.ComputeWidth(
                scale: scale,
                availableWidth: availW,
                hasTip: false,
                titleSingleLineWidth: 112f * scale,
                tipSingleLineWidth: 0f,
                pingLabelWidth: 24f * scale,
                pingValueWidth: 44f * scale,
                nodeLabelWidth: 30f * scale,
                nodeCitySingleLineWidth: 50f * scale,
                nodeCodeWidth: 32f * scale,
                hasPingUnit: true
            );
            var g = NetworkLatencyCardLayout.ComputeGeometry(
                p,
                scale: scale,
                hasTip: false,
                measuredTitleHeight: 19f * scale,
                measuredTipHeight: 0f,
                measuredPingValueHeight: 18f * scale,
                measuredNodeCityHeight: 18f * scale,
                measuredNodeCodeHeight: 14f * scale
            );
            return (p, g);
        }

        // 1. 414x190 narrow-height detail case (with and without combat clock) + 1656x760@640dpi.
        foreach (var withCombatClock in new[] { true, false })
        {
            var m414 = TouchMetrics.From(414f, 190f, 160f, 190f, 0f, 0f, 414f, 190f);
            var g414 = new TouchRect(358f, 8f, 48f, 48f);
            var wc414 = new TouchWallClockAnchor(Visible: true, Left: 294f, CenterY: 32f);
            TouchRect? avoid414 = null;
            if (withCombatClock)
            {
                var v414 = new TouchRect(296f, 114f, 80f, 68f);
                var pb414 = TouchHudLayout.Playback(m414, v414);
                avoid414 = Union(Union(pb414.Panel, pb414.Speed), pb414.Pause);
            }

            var lay414 = TouchHudLayout.NetworkLatency(
                m414,
                g414,
                inRun: true,
                placedShortcuts: TouchShortcutBounds.Empty,
                avoid: avoid414,
                wallClock: wc414
            );
            Assert.False(lay414.Obstructed);
            Assert.Equal(238f, lay414.Hit.Left, 0.01f);
            Assert.True(
                TouchHudLayout.TryResolveLatencyPopover(
                    m414,
                    g414,
                    TouchShortcutBounds.Empty,
                    lay414.Visual,
                    lay414.Hit,
                    lay414.Visual.Right,
                    avoid414,
                    state: 1f,
                    MeasureSampleCard,
                    out var plan414,
                    out var geo414,
                    out var pop414
                )
            );
            Assert.False(plan414.NeedsTitleWrap);
            Assert.False(plan414.NeedsTipWrap);
            Assert.False(plan414.StackNodeCode);
            Assert.Equal(224f, geo414.CardWidth, 0.01f);
            Assert.Equal(127f, geo414.CardHeight, 0.01f);
            Assert.Equal(6f, pop414.Left, 0.01f);
            Assert.Equal(57f, pop414.Top, 0.01f);
            Assert.True(lay414.Hit.Left - pop414.Right >= 7.99f);
            AssertPopoverClear(m414, pop414, lay414.Hit, g414, TouchShortcutBounds.Empty, avoid414);
        }

        var mScaled = TouchMetrics.From(1656f, 760f, 640f, 1080f, 0f, 0f, 1656f, 760f);
        var dpS = mScaled.UnitsPerDp;
        var gScaled = new TouchRect(358f * dpS, 8f * dpS, 48f * dpS, 48f * dpS);
        var wcScaled = new TouchWallClockAnchor(
            Visible: true,
            Left: 294f * dpS,
            CenterY: 32f * dpS
        );
        var vScaled = new TouchRect(296f * dpS, 114f * dpS, 80f * dpS, 68f * dpS);
        var pbScaled = TouchHudLayout.Playback(mScaled, vScaled);
        var avoidScaled = Union(Union(pbScaled.Panel, pbScaled.Speed), pbScaled.Pause);
        var layScaled = TouchHudLayout.NetworkLatency(
            mScaled,
            gScaled,
            inRun: true,
            placedShortcuts: TouchShortcutBounds.Empty,
            avoid: avoidScaled,
            wallClock: wcScaled
        );
        Assert.False(layScaled.Obstructed);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                mScaled,
                gScaled,
                TouchShortcutBounds.Empty,
                layScaled.Visual,
                layScaled.Hit,
                layScaled.Visual.Right,
                avoidScaled,
                state: dpS,
                MeasureSampleCard,
                out var planScaled,
                out _,
                out var popScaled
            )
        );
        Assert.False(planScaled.StackNodeCode);
        Assert.True(layScaled.Hit.Left - popScaled.Right >= mScaled.Dp(8f) - 0.05f);
        AssertPopoverClear(
            mScaled,
            popScaled,
            layScaled.Hit,
            gScaled,
            TouchShortcutBounds.Empty,
            avoidScaled
        );

        // 2. 390x170 preflight + short-card case (no combat clock, empty shortcuts).
        var m390 = TouchMetrics.From(390f, 170f, 160f, 170f, 0f, 0f, 390f, 170f);
        var g390 = new TouchRect(334f, 8f, 48f, 48f);
        var wc390 = new TouchWallClockAnchor(Visible: true, Left: 270f, CenterY: 32f);
        var lay390 = TouchHudLayout.NetworkLatency(
            m390,
            g390,
            inRun: true,
            placedShortcuts: TouchShortcutBounds.Empty,
            avoid: null,
            wallClock: wc390
        );
        Assert.False(lay390.Obstructed);
        Assert.Equal(214f, lay390.Hit.Left, 0.01f);
        Assert.Equal(6f, lay390.Popover.Left, 0.01f);
        Assert.Equal(57f, lay390.Popover.Top, 0.01f);
        Assert.Equal(200f, lay390.Popover.Width, 0.01f);
        Assert.Equal(107f, lay390.Popover.Height, 0.01f);
        Assert.True(lay390.Hit.Left - lay390.Popover.Right >= 7.99f);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                m390,
                g390,
                TouchShortcutBounds.Empty,
                lay390.Visual,
                lay390.Hit,
                lay390.Visual.Right,
                avoid: null,
                state: 1f,
                MeasureShortCard,
                out _,
                out _,
                out var pop390
            )
        );
        Assert.Equal(6f, pop390.Left, 0.01f);
        Assert.Equal(57f, pop390.Top, 0.01f);
        Assert.Equal(200f, pop390.Width, 0.01f);
        Assert.Equal(107f, pop390.Height, 0.01f);
        AssertPopoverClear(m390, pop390, lay390.Hit, g390, TouchShortcutBounds.Empty, null);

        // 3. 1,065-grid (W 280..420 step 2, H 190..260 step 5) with and without combat clock:
        //    all 8 newly rescued 406..420x190 cases pass, 0 illegal placements, and 0 false negatives
        //    against an independent width-sweep 4dp oracle across [160..348] dp.
        var rescued406To420 = 0;
        foreach (var includeClock in new[] { true, false })
        {
            for (var w = 280f; w <= 420f; w += 2f)
            for (var h = 190f; h <= 260f; h += 5f)
            {
                var m = TouchMetrics.From(w, h, 160f, h, 0f, 0f, w, h);
                var g = new TouchRect(w - 56f, 8f, 48f, 48f);
                var wc = new TouchWallClockAnchor(Visible: true, Left: w - 120f, CenterY: 32f);
                TouchRect? av = null;
                if (includeClock)
                {
                    var v = new TouchRect(w - 118f, h - 76f, 80f, 68f);
                    var pb = TouchHudLayout.Playback(m, v);
                    av = Union(Union(pb.Panel, pb.Speed), pb.Pause);
                }

                var lay = TouchHudLayout.NetworkLatency(
                    m,
                    g,
                    inRun: true,
                    placedShortcuts: TouchShortcutBounds.Empty,
                    avoid: av,
                    wallClock: wc
                );
                var obs = av is { } a ? new[] { lay.Hit, g, a } : new[] { lay.Hit, g };
                if (lay.Obstructed)
                {
                    if (
                        lay.Visual.Width > 0f
                        && (
                            av is not { } avRect
                            || (!lay.Hit.Overlaps(avRect) && !lay.Visual.Overlaps(avRect))
                        )
                    )
                    {
                        for (var pw = 160f; pw <= NetworkLatencyCardLayout.MinCardWidth; pw += 1f)
                        {
                            Assert.False(
                                IndependentHasFeasible4dpPlacement(
                                    m,
                                    obs,
                                    pw,
                                    NetworkLatencyCardLayout.MinCardHeightUnits
                                )
                            );
                        }
                    }
                    continue;
                }

                var resolved = TouchHudLayout.TryResolveLatencyPopover(
                    m,
                    g,
                    TouchShortcutBounds.Empty,
                    lay.Visual,
                    lay.Hit,
                    lay.Visual.Right,
                    av,
                    state: 1f,
                    MeasureSampleCard,
                    out _,
                    out _,
                    out var pop
                );

                if (resolved)
                {
                    AssertPopoverClear(m, pop, lay.Hit, g, TouchShortcutBounds.Empty, av);
                    if (includeClock && MathF.Abs(h - 190f) < 0.01f && w >= 406f && w <= 420f)
                        rescued406To420++;
                }
                else
                {
                    for (var cw = 160f; cw <= 348f; cw += 1f)
                    {
                        var (_, candGeo) = MeasureSampleCard(1f, cw);
                        Assert.False(
                            IndependentHasFeasible4dpPlacement(
                                m,
                                obs,
                                candGeo.CardWidth,
                                candGeo.CardHeight
                            )
                        );
                    }
                }
            }
        }
        Assert.Equal(8, rescued406To420);

        // 3b. Narrow-screen sweep WITH visible shortcuts + combat clock + realistic multi-line wrap height:
        //     verify 0 collisions and 0 false negatives against the independent 4dp oracle.
        static (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry) MeasureRealisticWrapCard(
            float scale,
            float availW
        )
        {
            const float titleW = 148f;
            const float tipW = 178f;
            const float cityW = 105f;
            const float codeW = 32f;
            var p = NetworkLatencyCardLayout.ComputeWidth(
                scale: scale,
                availableWidth: availW,
                hasTip: true,
                titleSingleLineWidth: titleW * scale,
                tipSingleLineWidth: tipW * scale,
                pingLabelWidth: 24f * scale,
                pingValueWidth: 54f * scale,
                nodeLabelWidth: 30f * scale,
                nodeCitySingleLineWidth: cityW * scale,
                nodeCodeWidth: codeW * scale,
                hasPingUnit: true
            );
            var titleLines = Math.Max(
                1,
                (int)MathF.Ceiling(titleW * scale / p.TitleAvailableWidth)
            );
            var tipLines = Math.Max(1, (int)MathF.Ceiling(tipW * scale / p.TipAvailableWidth));
            var cityLines = Math.Max(
                1,
                (int)MathF.Ceiling(cityW * scale / p.NodeCityAvailableWidth)
            );
            var g = NetworkLatencyCardLayout.ComputeGeometry(
                p,
                scale: scale,
                hasTip: true,
                measuredTitleHeight: titleLines * 20f * scale,
                measuredTipHeight: tipLines * 16f * scale,
                measuredPingValueHeight: 18f * scale,
                measuredNodeCityHeight: cityLines * 18f * scale,
                measuredNodeCodeHeight: 14f * scale
            );
            return (p, g);
        }

        for (var w = 240f; w <= 420f; w += 10f)
        for (var h = 170f; h <= 260f; h += 10f)
        {
            var m = TouchMetrics.From(w, h, 160f, h, 0f, 0f, w, h);
            var g = new TouchRect(w - 56f, 8f, 48f, 48f);
            var wc = new TouchWallClockAnchor(Visible: true, Left: w - 120f, CenterY: 32f);
            var v = new TouchRect(w - 118f, h - 76f, 80f, 68f);
            var pb = TouchHudLayout.Playback(m, v);
            var av = Union(Union(pb.Panel, pb.Speed), pb.Pause);
            var pre = TouchHudLayout.NetworkLatency(
                m,
                g,
                inRun: true,
                shortcutCount: 2,
                avoid: av,
                wallClock: wc
            );
            float? rowRight = !pre.Obstructed ? Math.Min(pre.Visual.Left, pre.Hit.Left) : null;
            var sc = TouchHudLayout.ResolveShortcuts(
                m,
                g,
                inRun: true,
                shortcutCount: 2,
                rowRightEdge: rowRight,
                avoid: av
            );
            var lay = TouchHudLayout.NetworkLatency(
                m,
                g,
                inRun: true,
                placedShortcuts: sc,
                avoid: av,
                wallClock: wc
            );
            if (lay.Obstructed)
                continue;

            var ok = TouchHudLayout.TryResolveLatencyPopover(
                m,
                g,
                sc,
                lay.Visual,
                lay.Hit,
                lay.Visual.Right,
                av,
                state: 1f,
                MeasureRealisticWrapCard,
                out _,
                out _,
                out var pop
            );
            if (ok)
            {
                AssertPopoverClear(m, pop, lay.Hit, g, sc, av);
            }
            else
            {
                var obsList = new List<TouchRect> { lay.Hit, g, av };
                for (var si = 0; si < sc.Count; si++)
                    obsList.Add(sc[si]);
                var obsArr = obsList.ToArray();
                for (var cw = 160f; cw <= 348f; cw += 1f)
                {
                    var (_, candGeo) = MeasureRealisticWrapCard(1f, cw);
                    Assert.False(
                        IndependentHasFeasible4dpPlacement(
                            m,
                            obsArr,
                            candGeo.CardWidth,
                            candGeo.CardHeight
                        )
                    );
                }
            }
        }

        // 4. General obstacle-pair intervals (between left obstacle and gear):
        //    500x175 prefers 8dp gap (214x144); 500x145 falls back to 4dp clearance (222x127 single-line).
        var gPair = new TouchRect(390f, 8f, 48f, 130f);
        var leftAvoid = new TouchRect(10f, 10f, 150f, 130f);
        var hitPair = new TouchRect(446f, 8f, 48f, 48f);
        var visPair = new TouchRect(470f, 20f, 24f, 24f);

        var mPair8 = TouchMetrics.From(500f, 175f, 160f, 175f, 0f, 0f, 500f, 175f);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                mPair8,
                gPair,
                TouchShortcutBounds.Empty,
                visPair,
                hitPair,
                visPair.Right,
                leftAvoid,
                state: 1f,
                MeasureSampleCard,
                out _,
                out var pairGeo8,
                out var pairPop8
            )
        );
        Assert.Equal(214f, pairGeo8.CardWidth, 0.01f);
        Assert.True(pairPop8.Left >= leftAvoid.Right + 7.99f);
        Assert.True(gPair.Left - pairPop8.Right >= 7.99f);
        AssertPopoverClear(mPair8, pairPop8, hitPair, gPair, TouchShortcutBounds.Empty, leftAvoid);

        var mPair4 = TouchMetrics.From(500f, 145f, 160f, 145f, 0f, 0f, 500f, 145f);
        Assert.True(
            TouchHudLayout.TryResolveLatencyPopover(
                mPair4,
                gPair,
                TouchShortcutBounds.Empty,
                visPair,
                hitPair,
                visPair.Right,
                leftAvoid,
                state: 1f,
                MeasureSampleCard,
                out var pairPlan4,
                out var pairGeo4,
                out var pairPop4
            )
        );
        Assert.False(pairPlan4.StackNodeCode);
        Assert.Equal(222f, pairGeo4.CardWidth, 0.01f);
        Assert.Equal(127f, pairGeo4.CardHeight, 0.01f);
        Assert.True(pairPop4.Left >= leftAvoid.Right + 3.99f);
        Assert.True(gPair.Left - pairPop4.Right >= 3.99f);
        AssertPopoverClear(mPair4, pairPop4, hitPair, gPair, TouchShortcutBounds.Empty, leftAvoid);

        // 5. Zero heap allocation (0 B) for both normal and Phase-2 fallback paths.
        var mAlloc = TouchMetrics.From(414f, 190f, 160f, 190f, 0f, 0f, 414f, 190f);
        var gAlloc = new TouchRect(358f, 8f, 48f, 48f);
        var wcAlloc = new TouchWallClockAnchor(Visible: true, Left: 294f, CenterY: 32f);
        var vAlloc = new TouchRect(296f, 114f, 80f, 68f);
        var pbAlloc = TouchHudLayout.Playback(mAlloc, vAlloc);
        var avAlloc = Union(Union(pbAlloc.Panel, pbAlloc.Speed), pbAlloc.Pause);
        Func<float, float, (NetworkLatencyWidthPlan, NetworkLatencyCardGeometry)> cachedMeasure =
            MeasureSampleCard;

        // Warm up JIT before measuring allocations.
        var warmLay = TouchHudLayout.NetworkLatency(
            mAlloc,
            gAlloc,
            inRun: true,
            placedShortcuts: TouchShortcutBounds.Empty,
            avoid: avAlloc,
            wallClock: wcAlloc
        );
        TouchHudLayout.TryResolveLatencyPopover(
            mAlloc,
            gAlloc,
            TouchShortcutBounds.Empty,
            warmLay.Visual,
            warmLay.Hit,
            warmLay.Visual.Right,
            avAlloc,
            state: 1f,
            cachedMeasure,
            out _,
            out _,
            out _
        );

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            var lay = TouchHudLayout.NetworkLatency(
                mAlloc,
                gAlloc,
                inRun: true,
                placedShortcuts: TouchShortcutBounds.Empty,
                avoid: avAlloc,
                wallClock: wcAlloc
            );
            TouchHudLayout.TryResolveLatencyPopover(
                mAlloc,
                gAlloc,
                TouchShortcutBounds.Empty,
                lay.Visual,
                lay.Hit,
                lay.Visual.Right,
                avAlloc,
                state: 1f,
                cachedMeasure,
                out _,
                out _,
                out _
            );
        }
        var allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.Equal(0L, allocDelta);
    }

    private static void AssertPopoverClear(
        TouchMetrics metrics,
        TouchRect popover,
        TouchRect hit,
        TouchRect gear,
        TouchShortcutBounds shortcuts,
        TouchRect? avoid
    )
    {
        var margin = metrics.Dp(6f);
        var clearance = metrics.Dp(4f);
        Assert.True(popover.Left >= metrics.SafeArea.Left + margin - 0.5f);
        Assert.True(popover.Right <= metrics.SafeArea.Right - margin + 0.5f);
        Assert.True(popover.Top >= metrics.SafeArea.Top + margin - 0.5f);
        Assert.True(popover.Bottom <= metrics.SafeArea.Bottom - margin + 0.5f);

        void AssertClearOf(TouchRect obs)
        {
            var collides =
                popover.Left < obs.Right + clearance - 0.01f
                && popover.Right > obs.Left - clearance + 0.01f
                && popover.Top < obs.Bottom + clearance - 0.01f
                && popover.Bottom > obs.Top - clearance + 0.01f;
            Assert.False(collides);
        }

        AssertClearOf(hit);
        AssertClearOf(gear);
        for (var i = 0; i < shortcuts.Count; i++)
            AssertClearOf(shortcuts[i]);
        if (avoid is { } a)
            AssertClearOf(a);
    }

    private static bool IndependentHasFeasible4dpPlacement(
        TouchMetrics metrics,
        TouchRect[] obstacles,
        float w,
        float h
    )
    {
        var margin = metrics.Dp(6f);
        var clearance = metrics.Dp(4f);
        var minLeft = metrics.SafeArea.Left + margin;
        var maxRight = metrics.SafeArea.Right - margin;
        var minTop = metrics.SafeArea.Top + margin;
        var maxBottom = metrics.SafeArea.Bottom - margin;
        if (w > maxRight - minLeft + 0.5f || h > maxBottom - minTop + 0.5f)
            return false;

        var cw = Math.Min(w, maxRight - minLeft);
        var ch = Math.Min(h, maxBottom - minTop);
        var maxLeft = Math.Max(minLeft, maxRight - cw);
        var maxTop = Math.Max(minTop, maxBottom - ch);

        var xs = new List<float> { minLeft, maxLeft };
        var ys = new List<float> { minTop, maxTop };
        foreach (var obs in obstacles)
        {
            xs.Add(Math.Clamp(obs.Right + clearance, minLeft, maxLeft));
            xs.Add(Math.Clamp(obs.Left - clearance - cw, minLeft, maxLeft));
            ys.Add(Math.Clamp(obs.Bottom + clearance, minTop, maxTop));
            ys.Add(Math.Clamp(obs.Top - clearance - ch, minTop, maxTop));
        }

        foreach (var x in xs)
        foreach (var y in ys)
        {
            var cand = new TouchRect(x, y, cw, ch);
            var ok = true;
            foreach (var obs in obstacles)
            {
                if (
                    cand.Left < obs.Right + clearance - 0.01f
                    && cand.Right > obs.Left - clearance + 0.01f
                    && cand.Top < obs.Bottom + clearance - 0.01f
                    && cand.Bottom > obs.Top - clearance + 0.01f
                )
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
                return true;
        }
        return false;
    }

    private static TouchRect Union(TouchRect a, TouchRect b)
    {
        var left = MathF.Min(a.Left, b.Left);
        var top = MathF.Min(a.Top, b.Top);
        var right = MathF.Max(a.Right, b.Right);
        var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new TouchRect(left, top, MathF.Max(0f, right - left), MathF.Max(0f, bottom - top));
    }

    private sealed class FakePingHandle : INetworkLatencyPingHandle
    {
        public bool IsDone { get; private set; }
        public int UnityResult { get; private set; }
        public long ResponseCode { get; private set; }
        public string? Error { get; private set; }
        public string? CfRay { get; private set; }
        public bool Aborted { get; private set; }
        public bool Disposed { get; private set; }
        public bool ThrowOnAbort { get; set; }

        public void Finish(int unityResult, long code, string? error, string? cfRay)
        {
            UnityResult = unityResult;
            ResponseCode = code;
            Error = error;
            CfRay = cfRay;
            IsDone = true;
        }

        public void Abort()
        {
            Aborted = true;
            if (ThrowOnAbort)
                throw new InvalidOperationException("simulated abort failure");
        }

        public void Dispose() => Disposed = true;
    }
}
