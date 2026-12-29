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
