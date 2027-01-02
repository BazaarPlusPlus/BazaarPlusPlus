#nullable enable
using System.Net;
using System.Net.Sockets;
using System.Text;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.AccountLink;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.ModApi.Clients;
using Xunit;

namespace GhostBattleSync.Tests;

public sealed class GhostLobbyNoticeTests : IDisposable
{
    private const string Loc1 = "loc_000000000000000001";
    private const string Loc2 = "loc_000000000000000002";
    private const string Loc3 = "loc_000000000000000003";
    private const string Loc4 = "loc_000000000000000004";

    private readonly string _tempDir;

    public GhostLobbyNoticeTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-ghost-lobby-notice-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void Store_roundtrips_per_account_recovers_from_corrupt_json_and_evicts_oldest()
    {
        var path = Path.Combine(_tempDir, "ghost-lobby-notice.json");
        var store = new GhostLobbyNoticeStore(path);

        var initial = store.Load("acct-a");
        Assert.False(initial.Initialized);
        Assert.Null(initial.SeenCursor);
        Assert.Null(initial.SeedCursor);
        Assert.Null(initial.SeenNewestId);

        Assert.True(
            store.Save("acct-a", new GhostLobbyNoticeAccountState(true, "cur-a", Loc1, 100))
        );
        Assert.True(
            store.Save(
                "acct-b",
                new GhostLobbyNoticeAccountState(false, null, Loc2, 200, SeedCursor: "seed-b")
            )
        );

        var loadedA = store.Load("acct-a");
        var loadedB = store.Load("acct-b");
        Assert.True(loadedA.Initialized);
        Assert.Equal("cur-a", loadedA.SeenCursor);
        Assert.Null(loadedA.SeedCursor);
        Assert.Equal(Loc1, loadedA.SeenNewestId);
        // SeedCursor must NEVER infer Initialized=true.
        Assert.False(loadedB.Initialized);
        Assert.Null(loadedB.SeenCursor);
        Assert.Equal("seed-b", loadedB.SeedCursor);

        // Save 16 newer accounts: oldest two must be evicted to enforce the 16-account bound.
        for (var i = 0; i < 16; i++)
        {
            Assert.True(
                store.Save(
                    $"acct-{i:D2}",
                    new GhostLobbyNoticeAccountState(true, $"c-{i}", null, 1000 + i)
                )
            );
        }
        Assert.False(store.Load("acct-a").Initialized);
        Assert.Null(store.Load("acct-b").SeedCursor);
        Assert.True(store.Load("acct-15").Initialized);

        // Corrupt JSON must degrade cleanly to uninitialized without throwing.
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs, Encoding.UTF8))
            writer.Write("{not valid json");

        var afterCorrupt = store.Load("acct-15");
        Assert.False(afterCorrupt.Initialized);
        Assert.Null(afterCorrupt.SeenCursor);
    }

    [Fact]
    public async Task Store_replace_failure_preserves_prior_file_and_controller_retries_dirty_save()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "replace-fail.json");
        var failReplace = false;
        var store = new GhostLobbyNoticeStore(
            path,
            (src, dst) =>
            {
                if (failReplace)
                    throw new IOException("simulated lock");
                if (File.Exists(dst))
                    File.Replace(src, dst, destinationBackupFileName: null);
                else
                    File.Move(src, dst);
            }
        );

        Assert.True(
            store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 10))
        );

        var persistenceFailures = 0;
        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
                Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc1, now.AddMinutes(-2), now.AddDays(5))],
                        nextCursor: "cur-1",
                        hasMore: false
                    )
                ),
            store,
            () => "acct-1",
            () => now,
            onPersistenceFailure: _ => persistenceFailures++
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("1", controller.BadgeText);

        // Simulate atomic replace failure when History is opened: prior state file must survive intact!
        failReplace = true;
        controller.NotifyHistoryOpened();
        Assert.Equal(1, persistenceFailures);
        Assert.True(controller.HasPendingStateSave);
        Assert.Equal("cur-0", store.Load("acct-1").SeenCursor);

        // Once disk lock clears, subsequent Tick retries dirty save and persists cur-1.
        failReplace = false;
        now = now.AddSeconds(6);
        controller.Tick(0.016f, true, true, false, false);
        Assert.False(controller.HasPendingStateSave);
        Assert.Equal("cur-1", store.Load("acct-1").SeenCursor);
    }

    [Fact]
    public async Task First_run_drains_paginated_tail_silently_and_cannot_finish_early_on_history_open_or_501_items()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "seed-501.json");
        var store = new GhostLobbyNoticeStore(path);

        // Case A: Opening History before first-run seeding starts MUST NOT mark Initialized=true.
        var pageCalls = 0;
        Task<GhostInboxPollResult> Poll6Pages(string? after, int limit, CancellationToken ct)
        {
            pageCalls++;
            var next = $"cur-p{pageCalls}";
            var hasMore = pageCalls < 6;
            return Task.FromResult(
                GhostInboxPollResult.Success(
                    "acct-1",
                    [
                        new GhostInboxItemRecord(
                            $"loc_{pageCalls:D18}",
                            now.AddHours(-1),
                            now.AddDays(5)
                        ),
                    ],
                    nextCursor: next,
                    hasMore: hasMore
                )
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll6Pages,
            store,
            () => "acct-1",
            () => now
        );

        // Player opens History before lobby anchor is ready.
        controller.NotifyHistoryOpened();
        Assert.False(store.Load("acct-1").Initialized);

        // First batch drains 5 pages (500 items), still has_more -> checkpoints SeedCursor, Initialized remains false!
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(5, pageCalls);
        Assert.False(controller.HasUnread);
        var mid = store.Load("acct-1");
        Assert.False(mid.Initialized);
        Assert.Null(mid.SeenCursor);
        Assert.Equal("cur-p5", mid.SeedCursor);

        // Second batch resumes from cur-p5, drains page 6 (has_more=false) -> NOW marks Initialized=true, 0 unread!
        now = now.AddSeconds(6);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(6, pageCalls);
        Assert.False(controller.HasUnread);
        var done = store.Load("acct-1");
        Assert.True(done.Initialized);
        Assert.Equal("cur-p6", done.SeenCursor);
        Assert.Null(done.SeedCursor);
    }

    [Fact]
    public async Task First_run_stalled_cursor_with_has_more_backs_off_without_marking_initialized()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "seed-stalled.json");
        var store = new GhostLobbyNoticeStore(path);
        var polls = 0;

        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
            {
                polls++;
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc1, now.AddMinutes(-1), now.AddDays(5))],
                        nextCursor: null,
                        hasMore: true
                    )
                );
            },
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(1, polls);
        Assert.False(store.Load("acct-1").Initialized);
        Assert.False(controller.HasUnread);

        // Must back off (not hot-loop on next tick).
        now = now.AddSeconds(10);
        controller.Tick(0.016f, true, true, false, false);
        Assert.Equal(1, polls);
    }

    [Fact]
    public async Task First_run_empty_inbox_marks_initialized_so_first_real_battle_notifies()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "empty-seed.json");
        var store = new GhostLobbyNoticeStore(path);
        var callCount = 0;

        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            callCount++;
            if (callCount == 1)
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success("acct-new", [], nextCursor: null, hasMore: false)
                );
            }
            return Task.FromResult(
                GhostInboxPollResult.Success(
                    "acct-new",
                    [new GhostInboxItemRecord(Loc1, now.AddMinutes(-2), now.AddDays(5))],
                    nextCursor: "cur-1",
                    hasMore: false
                )
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-new",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.False(controller.HasUnread);
        Assert.True(store.Load("acct-new").Initialized);

        // Leave lobby and return after cooldown -> new battle must surface as unread.
        controller.Tick(0.016f, false, false, false, false);
        now = now.AddSeconds(100);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);

        Assert.True(controller.HasUnread);
        Assert.Equal("1", controller.BadgeText);
        Assert.Equal(Loc1, controller.CurrentSnapshot.NewestLocator);
    }

    [Fact]
    public async Task History_open_during_refresh_with_existing_badge_advances_C0_to_C1_to_C2_without_rebound()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "c0-c1-c2.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var refreshTcs = new TaskCompletionSource<GhostInboxPollResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var call = 0;

        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            call++;
            if (call == 1)
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc1, now.AddMinutes(-5), now.AddDays(5))],
                        nextCursor: "C1",
                        hasMore: false
                    )
                );
            }
            if (call == 2)
                return refreshTcs.Task;

            // Call 3 must pass after="C2" (never "C1")!
            Assert.Equal("C2", after);
            return Task.FromResult(
                GhostInboxPollResult.Success("acct-1", [], nextCursor: "C2", hasMore: false)
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        // Poll 1: leaves badge "1" with _tailCursor = C1, stored SeenCursor still C0.
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("1", controller.BadgeText);

        // Poll 2 (refresh) starts from C0.
        now = now.AddSeconds(190);
        controller.Tick(0.016f, true, true, false, false);
        Assert.True(controller.IsPollInFlight);

        // User opens History while poll 2 is in flight -> persists C1 and adopts poll 2.
        controller.NotifyHistoryOpened();
        Assert.Equal("C1", store.Load("acct-1").SeenCursor);
        Assert.False(controller.HasUnread);

        // Poll 2 returns [Loc1, Loc2] with C2 -> must advance stored SeenCursor to C2 and emit 0 unread!
        refreshTcs.SetResult(
            GhostInboxPollResult.Success(
                "acct-1",
                [
                    new GhostInboxItemRecord(Loc1, now.AddMinutes(-5), now.AddDays(5)),
                    new GhostInboxItemRecord(Loc2, now.AddMinutes(-1), now.AddDays(5)),
                ],
                nextCursor: "C2",
                hasMore: false
            )
        );
        await WaitForIdleAsync(controller);
        Assert.False(controller.HasUnread);
        Assert.Equal("C2", store.Load("acct-1").SeenCursor);

        // Poll 3 starts from C2, zero rebound.
        now = now.AddSeconds(190);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(3, call);
        Assert.False(controller.HasUnread);
    }

    [Fact]
    public async Task History_open_with_has_more_overflow_silently_catches_up_tail_without_rebound()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "overflow-151.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var call = 0;
        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            call++;
            if (call <= 3)
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                $"loc_page{call:D14}",
                                now.AddMinutes(-1),
                                now.AddDays(5)
                            ),
                        ],
                        nextCursor: $"C{call * 50}",
                        hasMore: true
                    )
                );
            }
            if (call == 4)
            {
                // Silent catch-up resumes from C150 and drains item #151 with has_more=false.
                Assert.Equal("C150", after);
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc4, now.AddMinutes(-1), now.AddDays(5))],
                        nextCursor: "C151",
                        hasMore: false
                    )
                );
            }
            Assert.Equal("C151", after);
            return Task.FromResult(
                GhostInboxPollResult.Success("acct-1", [], nextCursor: "C151", hasMore: false)
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        // Initial incremental poll reads 3 pages (C50, C100, C150) with has_more=true -> badge "9+".
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("9+", controller.BadgeText);

        // User opens History -> persists C150 + CatchUpPending=true.
        controller.NotifyHistoryOpened();
        Assert.False(controller.HasUnread);
        Assert.True(store.Load("acct-1").CatchUpPending);

        // Next lobby tick silently catches up C150 -> C151 without resurfacing item #151!
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(4, call);
        Assert.False(controller.HasUnread);
        Assert.Equal("C151", store.Load("acct-1").SeenCursor);
        Assert.False(store.Load("acct-1").CatchUpPending);
    }

    [Fact]
    public async Task Pill_rhythm_settles_fades_in_pauses_on_hover_yields_to_latency_popover_and_auto_fades()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "rhythm.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct) =>
            Task.FromResult(
                GhostInboxPollResult.Success(
                    "acct-1",
                    [
                        new GhostInboxItemRecord(Loc1, now.AddMinutes(-20), now.AddDays(5)),
                        new GhostInboxItemRecord(Loc2, now.AddMinutes(-3), now.AddDays(5)),
                    ],
                    nextCursor: "cur-2",
                    hasMore: false
                )
            );

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);

        Assert.Equal("2", controller.BadgeText);
        Assert.Equal(Loc2, controller.CurrentSnapshot.NewestLocator);

        var s = controller.Tick(0.016f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Settling, s.Phase);
        Assert.False(s.PillVisible);

        Advance(controller, 0.7f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Settling, controller.CurrentSnapshot.Phase);

        Advance(controller, 0.15f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.FadingIn, controller.CurrentSnapshot.Phase);
        Assert.True(controller.CurrentSnapshot.PillVisible);

        Advance(controller, 0.2f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);
        Assert.Equal(1f, controller.CurrentSnapshot.Alpha, 3);
        Assert.True(controller.CurrentSnapshot.Interactable);

        Advance(controller, 5.2f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);

        // Hover pauses countdown indefinitely.
        Advance(controller, 10.0f, true, true, hovered: true, latencyPopoverOpen: false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);

        // Open latency popover -> yields out over 120ms, non-interactable, countdown paused.
        controller.Tick(0.05f, true, true, false, latencyPopoverOpen: true);
        Assert.Equal(GhostLobbyNoticePillPhase.YieldingOut, controller.CurrentSnapshot.Phase);
        Assert.False(controller.CurrentSnapshot.Interactable);

        Advance(controller, 0.2f, true, true, false, latencyPopoverOpen: true);
        Assert.Equal(GhostLobbyNoticePillPhase.Yielded, controller.CurrentSnapshot.Phase);
        Assert.Equal(0f, controller.CurrentSnapshot.Alpha, 3);

        // Close latency popover -> fades back in 180ms, remaining floored to >= 2.0s.
        Advance(controller, 0.25f, true, true, false, latencyPopoverOpen: false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);
        Assert.Equal(1f, controller.CurrentSnapshot.Alpha, 3);

        Advance(controller, 1.5f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);

        Advance(controller, 1.0f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Hidden, controller.CurrentSnapshot.Phase);
        Assert.Equal("2", controller.BadgeText);
        Assert.Equal(Loc2, store.Load("acct-1").SeenNewestId);
    }

    [Fact]
    public async Task Unrenderable_pill_never_marks_seen_and_newer_id_resets_two_second_seen_timer()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "unrenderable-and-newid.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        var items = new List<GhostInboxItemRecord>
        {
            new(Loc1, now.AddMinutes(-2), now.AddDays(5)),
        };

        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
                Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", items.ToArray(), "cur-1", hasMore: false)
                ),
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false, canRenderPill: false);
        await WaitForIdleAsync(controller);

        // 10 seconds while layout is obstructed or font unready -> must NEVER mark SeenNewestId!
        Advance(controller, 10f, true, true, false, false, canRenderPill: false);
        Assert.Equal(GhostLobbyNoticePillPhase.Hidden, controller.CurrentSnapshot.Phase);
        Assert.Null(store.Load("acct-1").SeenNewestId);

        // Unfold / fonts ready -> pill now pops cleanly.
        Advance(controller, 1.1f, true, true, false, false, canRenderPill: true);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);

        // Hover Loc1 for 3s (> 2s seen threshold), then Loc2 arrives on refresh.
        Advance(controller, 3.0f, true, true, hovered: true, latencyPopoverOpen: false);
        items.Add(new GhostInboxItemRecord(Loc2, now.AddMinutes(3), now.AddDays(5)));
        now = now.AddSeconds(190);
        controller.Tick(0.016f, true, true, hovered: true, latencyPopoverOpen: false);
        await WaitForIdleAsync(controller);

        // Leave lobby 1 frame after Loc2 arrived -> Loc2 was shown < 2s so MUST NOT be marked seen!
        controller.Tick(
            0.016f,
            inLobby: false,
            surfaceClear: false,
            hovered: false,
            latencyPopoverOpen: false
        );
        Assert.Null(store.Load("acct-1").SeenNewestId);

        // Next lobby visit must still pop Loc2!
        Advance(controller, 1.1f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);
        Assert.Equal(Loc2, controller.CurrentSnapshot.NewestLocator);
    }

    [Fact]
    public async Task Dismiss_keeps_badge_suppresses_same_newest_and_repops_on_newer_battle()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "dismiss.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        var items = new List<GhostInboxItemRecord>
        {
            new(Loc1, now.AddMinutes(-5), now.AddDays(5)),
        };

        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
                Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", items.ToArray(), "cur-1", hasMore: false)
                ),
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Advance(controller, 1.1f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);

        controller.DismissPill();
        Assert.Equal(GhostLobbyNoticePillPhase.FadingOutDismiss, controller.CurrentSnapshot.Phase);
        Advance(controller, 0.2f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Hidden, controller.CurrentSnapshot.Phase);
        Assert.Equal("1", controller.BadgeText);
        Assert.Equal(Loc1, store.Load("acct-1").SeenNewestId);

        controller.Tick(0.016f, false, false, false, false);
        Advance(controller, 1.2f, true, true, false, false);
        Assert.Equal(GhostLobbyNoticePillPhase.Hidden, controller.CurrentSnapshot.Phase);

        items.Add(new GhostInboxItemRecord(Loc2, now.AddMinutes(3), now.AddDays(5)));
        now = now.AddSeconds(190);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Advance(controller, 1.1f, true, true, false, false);

        Assert.Equal("2", controller.BadgeText);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task Primary_action_preserves_unread_when_commit_rejected_and_routes_when_accepted()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "actions.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        var batch = new[] { new GhostInboxItemRecord(Loc1, now.AddMinutes(-2), now.AddDays(5)) };
        var cursorOut = "cur-1";

        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
                Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", batch, cursorOut, hasMore: false)
                ),
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("1", controller.BadgeText);

        // Rejected click (e.g., player just opened Settings or started a run) MUST preserve unread!
        var rejected = controller.PreparePrimaryAction(_ => false);
        Assert.Equal(GhostLobbyNoticeActionKind.None, rejected.Kind);
        Assert.True(controller.HasUnread);
        Assert.Equal("1", controller.BadgeText);
        Assert.Equal("cur-0", store.Load("acct-1").SeenCursor);

        // Accepted click returns ReplaySingle with account+generation and advances cursor.
        var singleAction = controller.PreparePrimaryAction(_ => true);
        Assert.True(controller.HasUnread);
        controller.CommitPrimaryAction(singleAction);
        Assert.Equal(GhostLobbyNoticeActionKind.ReplaySingle, singleAction.Kind);
        Assert.Equal("acct-1", singleAction.AccountId);
        Assert.Equal(controller.SessionGeneration, singleAction.SessionGeneration);
        Assert.Equal(Loc1, singleAction.Locator);
        Assert.False(controller.HasUnread);
        Assert.Equal("cur-1", store.Load("acct-1").SeenCursor);
    }

    [Fact]
    public async Task Launcher_enforces_account_generation_and_obstruction_on_multi_commit_and_timeout_fallback()
    {
        var dbPath = Path.Combine(_tempDir, "launcher-safety.db");
        var repo = new HistoryPanelRepository(dbPath);

        var resolveGate = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var resolveStatus = 404;

        using var listener = new HttpListener();
        var port = AllocateLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }
                var reqPath = ctx.Request.Url!.AbsolutePath;
                if (reqPath == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeMilliseconds();
                    await WriteJsonAsync(
                        ctx.Response,
                        200,
                        $$"""{"session_token":"tok.1","account_id":"acct-a","expires_at_ms":{{exp}}}"""
                    );
                }
                else if (reqPath == "/ghost-battles/resolve")
                {
                    var body = await resolveGate.Task;
                    await WriteJsonAsync(ctx.Response, resolveStatus, body);
                }
                else
                {
                    await WriteJsonAsync(ctx.Response, 404, """{"error":{"code":"not_found"}}""");
                }
            }
        });

        try
        {
            var activeAccount = "acct-a";
            var accountGen = 1;
            var inLobby = true;
            var inRun = false;
            var hasOpenPanel = false;
            var hasNativeObstruction = false;
            var ghostOpens = 0;

            using var modApi =
                ModApiSession.TryCreate(
                    baseUrl,
                    "test",
                    platformKey: "macos-arm64",
                    "OnlineClient",
                    TimeSpan.FromSeconds(5)
                ) ?? throw new InvalidOperationException("session");
            var sync = new GhostBattleSyncService(
                repo,
                modApi,
                () => activeAccount,
                new FakeEvidence(),
                _ => true,
                () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
            );

            using var launcher = new GhostLobbyNoticeLauncher(
                sync,
                () => new FakeReplayRuntime(),
                _tempDir,
                () =>
                    new GhostLobbyNoticeLaunchReadiness(
                        inRun,
                        inLobby,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: activeAccount,
                        HasOpenPanel: hasOpenPanel,
                        HasNativeObstruction: hasNativeObstruction
                    ),
                openGhostTab: () =>
                {
                    ghostOpens++;
                    return true;
                },
                sessionGenerationProvider: () => accountGen
            );

            // 1. Multi-battle OpenGhostTab MUST be rejected when inRun=true or hasOpenPanel=true!
            inRun = true;
            Assert.False(
                launcher.TryExecute(
                    new GhostLobbyNoticeAction(
                        GhostLobbyNoticeActionKind.OpenGhostTab,
                        "acct-a",
                        accountGen,
                        Loc1,
                        DateTimeOffset.UtcNow.AddMinutes(5)
                    )
                )
            );
            Assert.Equal(0, ghostOpens);
            inRun = false;

            hasOpenPanel = true;
            Assert.False(
                launcher.TryExecute(
                    new GhostLobbyNoticeAction(
                        GhostLobbyNoticeActionKind.OpenGhostTab,
                        "acct-a",
                        accountGen,
                        Loc1,
                        DateTimeOffset.UtcNow.AddMinutes(5)
                    )
                )
            );
            Assert.Equal(0, ghostOpens);
            hasOpenPanel = false;

            // 2. Single-battle resolve in flight -> account switches to acct-b before 404 returns -> ZERO fallback!
            var actionA = new GhostLobbyNoticeAction(
                GhostLobbyNoticeActionKind.ReplaySingle,
                "acct-a",
                accountGen,
                Loc1,
                DateTimeOffset.UtcNow.AddMinutes(5)
            );
            var launchTask = launcher.LaunchSingleReplayOrFallbackAsync(
                actionA,
                CancellationToken.None
            );
            activeAccount = "acct-b";
            accountGen = 2;
            resolveGate.SetResult("""{"error":{"code":"not_found","message":"gone"}}""");
            var outcome = await launchTask;
            Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, outcome);
            Assert.Equal(0, ghostOpens);

            // 3. Same account still in clean lobby -> 404 fallback DOES open Ghost tab!
            resolveGate = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            activeAccount = "acct-a";
            accountGen = 3;
            var actionA2 = new GhostLobbyNoticeAction(
                GhostLobbyNoticeActionKind.ReplaySingle,
                "acct-a",
                accountGen,
                Loc2,
                DateTimeOffset.UtcNow.AddMinutes(5)
            );
            resolveGate.SetResult("""{"error":{"code":"not_found","message":"gone"}}""");
            var outcome2 = await launcher.LaunchSingleReplayOrFallbackAsync(
                actionA2,
                CancellationToken.None
            );
            Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, outcome2);
            Assert.Equal(1, ghostOpens);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            try
            {
                await serverTask;
            }
            catch { }
        }
    }

    [Fact]
    public async Task Network_timeout_triggers_backoff_in_controller_and_safe_fallback_in_launcher()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "timeout-backoff.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        var polls = 0;
        using var controller = new GhostLobbyNoticeController(
            (_, _, _) =>
            {
                polls++;
                // HttpClient timeouts throw TaskCanceledException even though caller ct is NOT cancelled.
                return Task.FromException<GhostInboxPollResult>(
                    new TaskCanceledException("simulated HttpClient timeout")
                );
            },
            store,
            () => "acct-1",
            () => now
        );

        // 10 consecutive ticks must only issue 1 poll (ErrorRetryBackoff applied, zero hot-loop!).
        for (var i = 0; i < 10; i++)
        {
            controller.Tick(0.016f, true, true, false, false);
            await WaitForIdleAsync(controller);
        }
        Assert.Equal(1, polls);

        // Real HttpClient timeout in GhostBattleClient returns "request_timeout" instead of throwing.
        using var slowListener = new HttpListener();
        var port = AllocateLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        slowListener.Prefixes.Add(baseUrl + "/");
        slowListener.Start();
        using var slowCts = new CancellationTokenSource();
        var slowServer = Task.Run(async () =>
        {
            try
            {
                var ctx = await slowListener.GetContextAsync();
                await Task.Delay(TimeSpan.FromSeconds(5), slowCts.Token);
                ctx.Response.Abort();
            }
            catch { }
        });

        try
        {
            using var shortTimeoutSession =
                ModApiSession.TryCreate(
                    baseUrl,
                    "test",
                    platformKey: "macos-arm64",
                    "OnlineClient",
                    TimeSpan.FromMilliseconds(250)
                ) ?? throw new InvalidOperationException("session");
            var res = await shortTimeoutSession.QueryGhostInboxAsync(
                "tok.1",
                null,
                50,
                CancellationToken.None
            );
            Assert.False(res.Succeeded);
            Assert.Equal("request_timeout", res.ErrorCode);
        }
        finally
        {
            slowCts.Cancel();
            slowListener.Stop();
            try
            {
                await slowServer;
            }
            catch { }
        }
    }

    [Fact]
    public async Task App_resume_respects_429_backoff_and_refreshes_past_90s_cooldown()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "resume-backoff.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "cur-0", null, 1));

        var polls = 0;
        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            polls++;
            if (polls == 1)
                return Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", [], nextCursor: "cur-0", hasMore: false)
                );
            if (polls == 2)
                return Task.FromResult(
                    GhostInboxPollResult.Failure(
                        "rate_limited",
                        HistoryPanelGhostSyncReasonCode.QueryFailed,
                        statusCode: 429,
                        retryAfterSeconds: 60
                    )
                );
            return Task.FromResult(
                GhostInboxPollResult.Success(
                    "acct-1",
                    [new GhostInboxItemRecord(Loc1, now.AddMinutes(-1), now.AddDays(5))],
                    nextCursor: "cur-1",
                    hasMore: false
                )
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        // Poll 1 succeeds at t=0.
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(1, polls);

        // At t=100s (between 90s and 180s), NotifyAppResumed triggers Poll 2 without leaving lobby -> hits 429/60s.
        now = now.AddSeconds(100);
        controller.NotifyAppResumed();
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(2, polls);

        // Calling NotifyAppResumed immediately after 429 MUST NOT bypass the 60s backoff!
        now = now.AddSeconds(10);
        controller.NotifyAppResumed();
        controller.Tick(0.016f, true, true, false, false);
        Assert.Equal(2, polls);

        // After 60s backoff elapses, pending refresh fires Poll 3!
        now = now.AddSeconds(55);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal(3, polls);
        Assert.Equal("1", controller.BadgeText);
    }

    [Fact]
    public async Task All_expired_items_with_has_more_clears_fake_9plus_and_requests_reverify()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "fake-9plus.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var phase = 0;
        var polls = 0;
        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            polls++;
            if (phase == 0)
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                $"loc_exp{polls:D15}",
                                now.AddMinutes(-5),
                                now.AddSeconds(10)
                            ),
                        ],
                        nextCursor: $"C{polls}",
                        hasMore: true
                    )
                );
            }
            return Task.FromResult(
                GhostInboxPollResult.Success("acct-1", [], nextCursor: "C3", hasMore: false)
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("9+", controller.BadgeText);
        Assert.True(controller.CurrentSnapshot.HasMore);

        // Advance past expiry -> badge and HasMore MUST both clear (no fake "9+" when count == 0!).
        phase = 1;
        now = now.AddSeconds(15);
        controller.Tick(0.016f, true, true, false, false);
        Assert.False(controller.HasUnread);
        Assert.False(controller.CurrentSnapshot.HasMore);
        Assert.Equal(string.Empty, controller.BadgeText);
        await WaitForIdleAsync(controller);
        Assert.Equal(4, polls);
    }

    [Fact]
    public async Task All_expired_poll_batch_with_has_more_advances_cursor_to_reach_live_page()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "expired-advance.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var seenCursors = new List<string?>();
        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            seenCursors.Add(after);
            return after switch
            {
                "C0" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord("loc_e1", now.AddDays(-8), now.AddMinutes(-10))],
                        nextCursor: "C1",
                        hasMore: true
                    )
                ),
                "C1" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord("loc_e2", now.AddDays(-8), now.AddMinutes(-5))],
                        nextCursor: "C2",
                        hasMore: true
                    )
                ),
                "C2" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord("loc_e3", now.AddDays(-8), now.AddMinutes(-1))],
                        nextCursor: "C3",
                        hasMore: true
                    )
                ),
                "C3" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc1, now.AddMinutes(-1), now.AddDays(5))],
                        nextCursor: "C4",
                        hasMore: false
                    )
                ),
                _ => Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", [], nextCursor: after, hasMore: false)
                ),
            };
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        // Batch 1 fetches C0->C1->C2->C3, all expired, advances SeenCursor to C3, shows no fake 9+.
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.False(controller.HasUnread);
        Assert.Equal(string.Empty, controller.BadgeText);
        Assert.Equal("C3", store.Load("acct-1").SeenCursor);

        // After 5s drain continuation delay, Batch 2 starts at C3 and surfaces live Loc1!
        now = now.AddSeconds(6);
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("1", controller.BadgeText);
        Assert.Equal(Loc1, controller.CurrentSnapshot.NewestLocator);
        Assert.Equal(["C0", "C1", "C2", "C3"], seenCursors);
    }

    [Fact]
    public async Task Launcher_timeout_falls_back_to_ghost_tab_when_still_safe_and_aborts_if_panel_opens_mid_resolve()
    {
        var dbPath = Path.Combine(_tempDir, "launcher-timeout-panel.db");
        var repo = new HistoryPanelRepository(dbPath);
        var replayDir = Path.Combine(_tempDir, "replays-tp");
        Directory.CreateDirectory(replayDir);

        var mode = "timeout";
        var openGhostCalls = 0;
        var beforeReplayCalls = 0;
        var hasOpenPanel = false;

        using var listener = new HttpListener();
        var port = AllocateLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }
                var reqPath = ctx.Request.Url!.AbsolutePath;
                if (reqPath == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeMilliseconds();
                    await WriteJsonAsync(
                        ctx.Response,
                        200,
                        $$"""{"session_token":"tok.tp","account_id":"acct-1","expires_at_ms":{{exp}}}"""
                    );
                }
                else if (reqPath == "/ghost-battles/resolve")
                {
                    if (mode == "timeout")
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(TimeSpan.FromSeconds(5), serverCts.Token);
                                ctx.Response.Abort();
                            }
                            catch { }
                        });
                    }
                    else
                    {
                        // Simulate a panel opening mid-resolve before fallback or commit.
                        hasOpenPanel = true;
                        await WriteJsonAsync(
                            ctx.Response,
                            404,
                            """{"error":{"code":"not_found"}}"""
                        );
                    }
                }
                else
                {
                    await WriteJsonAsync(ctx.Response, 404, """{"error":{"code":"not_found"}}""");
                }
            }
        });

        try
        {
            using var modApi =
                ModApiSession.TryCreate(
                    baseUrl,
                    "test",
                    platformKey: "macos-arm64",
                    "OnlineClient",
                    TimeSpan.FromMilliseconds(250)
                ) ?? throw new InvalidOperationException("session");
            var sync = new GhostBattleSyncService(
                repo,
                modApi,
                () => "acct-1",
                new FakeEvidence(),
                _ => true,
                () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
            );
            using var launcher = new GhostLobbyNoticeLauncher(
                sync,
                () => new FakeReplayRuntime(),
                replayDir,
                () =>
                    new GhostLobbyNoticeLaunchReadiness(
                        IsInGameRun: false,
                        IsLobbyActive: true,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: "acct-1",
                        HasOpenPanel: hasOpenPanel,
                        HasNativeObstruction: false
                    ),
                openGhostTab: () =>
                {
                    openGhostCalls++;
                    return true;
                },
                beforeReplay: () => beforeReplayCalls++
            );

            // Case 1: Request times out while still in safe lobby -> MUST fall back to Ghost tab (not Deferred).
            var action = new GhostLobbyNoticeAction(
                GhostLobbyNoticeActionKind.ReplaySingle,
                "acct-1",
                1,
                Loc1,
                DateTimeOffset.UtcNow.AddDays(5)
            );
            var outcome1 = await launcher.LaunchSingleReplayOrFallbackAsync(
                action,
                CancellationToken.None
            );
            Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, outcome1);
            Assert.Equal(1, openGhostCalls);
            Assert.Equal(0, beforeReplayCalls);

            // Case 2: Panel opens mid-resolve -> MUST NOT fall back or call beforeReplay.
            mode = "panel_opened";
            var outcome2 = await launcher.LaunchSingleReplayOrFallbackAsync(
                action,
                CancellationToken.None
            );
            Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, outcome2);
            Assert.Equal(1, openGhostCalls);
            Assert.Equal(0, beforeReplayCalls);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            try
            {
                await serverTask;
            }
            catch { }
        }
    }

    [Fact]
    public async Task Coordinator_force_refreshes_past_discovery_ttl_overrides_imported_ghost_and_resets_filters()
    {
        var dbPath = Path.Combine(_tempDir, "coord-force.db");
        var repo = new HistoryPanelRepository(dbPath);
        var discoveryCalls = 0;
        var secondDiscoveryGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var oldMs = nowMs - 30 * 60_000L;
        var new1Ms = nowMs - 10 * 60_000L;
        var new2Ms = nowMs - 60_000L;
        var expMs = nowMs + 6 * 3600_000L;
        var oldBattleJson =
            $$"""{"battle_id":"remote-old","bundle_id":"bundle-old","recorded_at_ms":{{oldMs}},"day":5,"hour":10,"result":"win","winner_combatant_id":"Player","is_final_battle":false,"player":{"account_id":"opp-1","display_name":"OldOpp"},"opponent":{"account_id":"acct-1"},"download_url":"https://r2.example/old.bundle","download_expires_at_ms":{{expMs}}}""";
        var new1BattleJson =
            $$"""{"battle_id":"remote-new1","bundle_id":"bundle-new1","recorded_at_ms":{{new1Ms}},"day":8,"hour":14,"result":"loss","winner_combatant_id":"Opponent","is_final_battle":false,"player":{"account_id":"opp-2","display_name":"NewOpp1"},"opponent":{"account_id":"acct-1"},"download_url":"https://r2.example/new1.bundle","download_expires_at_ms":{{expMs}}}""";
        var new2BattleJson =
            $$"""{"battle_id":"remote-new2","bundle_id":"bundle-new2","recorded_at_ms":{{new2Ms}},"day":10,"hour":18,"result":"win","winner_combatant_id":"Player","is_final_battle":false,"player":{"account_id":"opp-3","display_name":"NewOpp2"},"opponent":{"account_id":"acct-1"},"download_url":"https://r2.example/new2.bundle","download_expires_at_ms":{{expMs}}}""";

        using var listener = new HttpListener();
        var port = AllocateLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }
                var reqPath = ctx.Request.Url!.AbsolutePath;
                if (reqPath == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeMilliseconds();
                    await WriteJsonAsync(
                        ctx.Response,
                        200,
                        $$"""{"session_token":"tok.force","account_id":"acct-1","expires_at_ms":{{exp}}}"""
                    );
                }
                else if (reqPath == "/ghost-battles")
                {
                    var call = Interlocked.Increment(ref discoveryCalls);
                    if (call == 1)
                    {
                        await WriteJsonAsync(
                            ctx.Response,
                            200,
                            $$"""{"battles":[{{oldBattleJson}}]}"""
                        );
                    }
                    else
                    {
                        await secondDiscoveryGate.Task;
                        await WriteJsonAsync(
                            ctx.Response,
                            200,
                            $$"""{"battles":[{{new2BattleJson}},{{new1BattleJson}},{{oldBattleJson}}]}"""
                        );
                    }
                }
                else
                {
                    await WriteJsonAsync(ctx.Response, 404, """{"error":{"code":"not_found"}}""");
                }
            }
        });

        var prevCtx = SynchronizationContext.Current;
        var pump = new TestPumpSynchronizationContext();
        try
        {
            using var modApi =
                ModApiSession.TryCreate(
                    baseUrl,
                    "test",
                    platformKey: "macos-arm64",
                    "OnlineClient",
                    TimeSpan.FromSeconds(5)
                ) ?? throw new InvalidOperationException("session");
            var sync = new GhostBattleSyncService(
                repo,
                modApi,
                () => "acct-1",
                new FakeEvidence(),
                _ => true,
                () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
            );

            // First discovery imports remote-old; second normal discovery hits 5-min TTL (UpToDate).
            var r1 = await sync.SyncRecentBattlesAsync(CancellationToken.None);
            Assert.True(r1.Succeeded);
            Assert.Equal(1, discoveryCalls);

            var r2 = await sync.SyncRecentBattlesAsync(CancellationToken.None);
            Assert.Equal(HistoryPanelGhostSyncReasonCode.UpToDate, r2.ReasonCode);
            Assert.Equal(1, discoveryCalls);

            // Install a Unity-like single-threaded SynchronizationContext for Coordinator work.
            SynchronizationContext.SetSynchronizationContext(pump);

            // Wire Coordinator with stale _importedGhostBattle and restrictive filters.
            var state = new HistoryPanelState
            {
                SectionMode = HistorySectionMode.Runs,
                GhostBattleFilter = GhostBattleFilter.IWon,
                GhostDayMin10 = true,
            };
            var dataService = new HistoryPanelDataService(repo, sync, () => _tempDir);
            var deps = new HistoryPanelDependencies(
                new RunContextStore(),
                dataService,
                new FakeReplayService(),
                modApi,
                accountLinkClient: null,
                accountLinkGate: null,
                new BazaarDbAccountLinkStore(_ => false, _ => { }),
                () => 0f,
                () => "acct-1"
            );
            using var coordinator = new HistoryPanelCoordinator(
                state,
                deps,
                () => { },
                () => { },
                new HistoryPanelReplayReturnPort(() => { }, () => { }, () => null, () => true)
            );

            coordinator.TrackImportedGhostBattle("stale-battle-id");
            coordinator.RequestGhostSectionOnNextOpen(forceRefresh: true);
            coordinator.OnPanelShown();

            // Wait until the initial local archive read loads [remote-old] so GhostPage.First anchors on old.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (
                (state.PageLoading || state.GhostPage.Rows.Count == 0) && DateTime.UtcNow < deadline
            )
            {
                pump.Drain();
                Thread.Sleep(10);
            }
            Assert.Equal(
                ["OldOpp"],
                state.GhostPage.Rows.Select(r => r.OpponentName ?? string.Empty).ToArray()
            );

            // Now release forced discovery returning [new2, new1, old] and verify UI jumps to top with all 3 rows!
            secondDiscoveryGate.SetResult(true);
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (
                (
                    state.GhostSync != GhostSyncPhase.Completed
                    || state.PageLoading
                    || state.GhostPage.Rows.Count < 3
                )
                && DateTime.UtcNow < deadline
            )
            {
                pump.Drain();
                Thread.Sleep(10);
            }

            Assert.Equal(HistorySectionMode.Ghost, state.SectionMode);
            Assert.Equal(GhostBattleFilter.All, state.GhostBattleFilter);
            Assert.False(state.GhostDayMin10);
            Assert.Equal(2, Volatile.Read(ref discoveryCalls));
            Assert.Equal(GhostSyncPhase.Completed, state.GhostSync);
            Assert.False(state.PageLoadFailed);
            Assert.False(state.GhostPage.HasNewer);
            Assert.Equal(3, state.GhostPage.TotalCount);
            Assert.Equal(
                ["NewOpp2", "NewOpp1", "OldOpp"],
                state.GhostPage.Rows.Select(r => r.OpponentName ?? string.Empty).ToArray()
            );
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
            secondDiscoveryGate.TrySetResult(true);
            serverCts.Cancel();
            listener.Stop();
            try
            {
                await serverTask;
            }
            catch { }
        }
    }

    [Fact]
    public async Task Single_replay_during_inflight_refresh_consumes_only_clicked_item_and_surfaces_newer_arrival()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_tempDir, "single-inflight.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var poll2Gate = new TaskCompletionSource<GhostInboxPollResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var calls = 0;
        Task<GhostInboxPollResult> Poll(string? after, int limit, CancellationToken ct)
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc1, now.AddMinutes(-2), now.AddDays(5))],
                        nextCursor: "C1",
                        hasMore: false
                    )
                );
            }
            if (calls == 2)
                return poll2Gate.Task;
            if (after == "C1")
            {
                return Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [new GhostInboxItemRecord(Loc2, now.AddSeconds(-5), now.AddDays(5))],
                        nextCursor: "C2",
                        hasMore: false
                    )
                );
            }
            return Task.FromResult(
                GhostInboxPollResult.Success("acct-1", [], nextCursor: after, hasMore: false)
            );
        }

        using var controller = new GhostLobbyNoticeController(
            Poll,
            store,
            () => "acct-1",
            () => now
        );

        // Initial poll finds Loc1 (C1). Advance pill to Visible while hovered.
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        for (var i = 0; i < 6; i++)
            controller.Tick(0.2f, true, true, hovered: true, latencyPopoverOpen: false);
        Assert.Equal(GhostLobbyNoticePillPhase.Visible, controller.CurrentSnapshot.Phase);
        Assert.True(controller.CurrentSnapshot.Interactable);

        // Advance 181s while hovered -> triggers in-flight refresh poll #2 from C0.
        now = now.AddSeconds(181);
        controller.Tick(0.016f, true, true, hovered: true, latencyPopoverOpen: false);
        Assert.True(controller.IsPollInFlight);

        // User clicks Watch Replay (ReplaySingle Loc1, NOT History open!).
        var action = controller.PreparePrimaryAction();
        Assert.Equal(GhostLobbyNoticeActionKind.ReplaySingle, action.Kind);
        Assert.Equal(Loc1, action.Locator);
        controller.CommitPrimaryAction(action);
        Assert.Equal("C1", store.Load("acct-1").SeenCursor);

        // In-flight poll #2 returns [Loc1, Loc2] (C2): MUST NOT swallow Loc2 by persisting C2!
        poll2Gate.SetResult(
            GhostInboxPollResult.Success(
                "acct-1",
                [
                    new GhostInboxItemRecord(Loc1, now.AddMinutes(-5), now.AddDays(5)),
                    new GhostInboxItemRecord(Loc2, now.AddSeconds(-5), now.AddDays(5)),
                ],
                nextCursor: "C2",
                hasMore: false
            )
        );
        await WaitForIdleAsync(controller);
        Assert.Equal("C1", store.Load("acct-1").SeenCursor);

        // Next tick immediately re-polls from C1 and surfaces Loc2!
        controller.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(controller);
        Assert.Equal("1", controller.BadgeText);
        Assert.Equal(Loc2, controller.CurrentSnapshot.NewestLocator);
    }

    [Fact]
    public async Task CatchUp_persists_read_cutoff_across_restart_so_old_does_not_rebound_and_post_restart_arrivals_alert()
    {
        var baseTime = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var now = baseTime;
        var path = Path.Combine(_tempDir, "catchup-cutoff-restart.json");
        var store = new GhostLobbyNoticeStore(path);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        // 151 old items (created at baseTime - 5m): pages 1..3 hold 1..150 (C150, hasMore=true), page 4 holds 151.
        Task<GhostInboxPollResult> PollBeforeRestart(
            string? after,
            int limit,
            CancellationToken ct
        ) =>
            after switch
            {
                "C0" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                "loc_old001",
                                baseTime.AddMinutes(-5),
                                baseTime.AddDays(5)
                            ),
                        ],
                        nextCursor: "C50",
                        hasMore: true
                    )
                ),
                "C50" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                "loc_old100",
                                baseTime.AddMinutes(-5),
                                baseTime.AddDays(5)
                            ),
                        ],
                        nextCursor: "C100",
                        hasMore: true
                    )
                ),
                "C100" => Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                "loc_old150",
                                baseTime.AddMinutes(-5),
                                baseTime.AddDays(5)
                            ),
                        ],
                        nextCursor: "C150",
                        hasMore: true
                    )
                ),
                _ => Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", [], nextCursor: after, hasMore: false)
                ),
            };

        using (
            var first = new GhostLobbyNoticeController(
                PollBeforeRestart,
                store,
                () => "acct-1",
                () => now
            )
        )
        {
            first.Tick(0.016f, true, true, false, false);
            await WaitForIdleAsync(first);
            Assert.Equal("9+", first.BadgeText);

            // Player opens History at baseTime -> persists C150 + CatchUpPending + ReadCutoffMs = baseTime.
            first.NotifyHistoryOpened();
            var saved = store.Load("acct-1");
            Assert.Equal("C150", saved.SeenCursor);
            Assert.True(saved.CatchUpPending);
            Assert.Equal(baseTime.ToUnixTimeMilliseconds(), saved.ReadCutoffMs);
        }

        // Game closes; 2 hours later items 152 and 153 arrive on a mixed page alongside old 151!
        now = baseTime.AddHours(2);
        var loc152 = "loc_new152_0123456789a";
        var loc153 = "loc_new153_0123456789b";
        Task<GhostInboxPollResult> PollAfterRestart(
            string? after,
            int limit,
            CancellationToken ct
        ) =>
            after == "C150"
                ? Task.FromResult(
                    GhostInboxPollResult.Success(
                        "acct-1",
                        [
                            new GhostInboxItemRecord(
                                "loc_old151",
                                baseTime.AddMinutes(-5),
                                now.AddDays(5)
                            ),
                            new GhostInboxItemRecord(loc152, now.AddMinutes(-2), now.AddDays(5)),
                            new GhostInboxItemRecord(loc153, now.AddMinutes(-1), now.AddDays(5)),
                        ],
                        nextCursor: "C153",
                        hasMore: false
                    )
                )
                : Task.FromResult(
                    GhostInboxPollResult.Success("acct-1", [], nextCursor: after, hasMore: false)
                );

        using var restarted = new GhostLobbyNoticeController(
            PollAfterRestart,
            store,
            () => "acct-1",
            () => now
        );

        // Tick 1 runs CatchUpTailSilentlyAsync: detects post-cutoff items on page, keeps C150 + ReadCutoffMs, clears CatchUpPending.
        restarted.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(restarted);
        var midState = store.Load("acct-1");
        Assert.Equal("C150", midState.SeenCursor);
        Assert.False(midState.CatchUpPending);
        Assert.Equal(baseTime.ToUnixTimeMilliseconds(), midState.ReadCutoffMs);

        // Tick 2 runs PollIncrementalAsync from C150: filters out old 151 (<= cutoff), surfaces ONLY [152, 153]!
        restarted.Tick(0.016f, true, true, false, false);
        await WaitForIdleAsync(restarted);
        Assert.Equal("2", restarted.BadgeText);
        Assert.Equal(2, restarted.CurrentSnapshot.UnreadCount);
        Assert.Equal(loc153, restarted.CurrentSnapshot.NewestLocator);

        // Opening History again advances cursor cleanly past 153 and clears ReadCutoffMs.
        restarted.NotifyHistoryOpened();
        var doneState = store.Load("acct-1");
        Assert.Equal("C153", doneState.SeenCursor);
        Assert.False(doneState.CatchUpPending);
        Assert.Null(doneState.ReadCutoffMs);
    }

    [Fact]
    public async Task Leaving_lobby_and_returning_invalidates_inflight_click_and_refused_open_preserves_badge()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var dbPath = Path.Combine(_tempDir, "leave-return.db");
        var repo = new HistoryPanelRepository(dbPath);
        var statePath = Path.Combine(_tempDir, "leave-return.json");
        var store = new GhostLobbyNoticeStore(statePath);
        store.Save("acct-1", new GhostLobbyNoticeAccountState(true, "C0", null, 1));

        var resolveGate = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using var listener = new HttpListener();
        var port = AllocateLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }
                var reqPath = ctx.Request.Url!.AbsolutePath;
                if (reqPath == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeMilliseconds();
                    await WriteJsonAsync(
                        ctx.Response,
                        200,
                        $$"""{"session_token":"tok.lr","account_id":"acct-1","expires_at_ms":{{exp}}}"""
                    );
                }
                else if (reqPath == "/ghost-battles/resolve")
                {
                    var body = await resolveGate.Task;
                    await WriteJsonAsync(ctx.Response, 404, body);
                }
                else
                {
                    await WriteJsonAsync(ctx.Response, 404, """{"error":{"code":"not_found"}}""");
                }
            }
        });

        try
        {
            var inLobby = true;
            var allowOpen = false;
            var ghostOpens = 0;

            using var modApi =
                ModApiSession.TryCreate(
                    baseUrl,
                    "test",
                    platformKey: "macos-arm64",
                    "OnlineClient",
                    TimeSpan.FromSeconds(5)
                ) ?? throw new InvalidOperationException("session");
            var sync = new GhostBattleSyncService(
                repo,
                modApi,
                () => "acct-1",
                new FakeEvidence(),
                _ => true,
                () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
            );

            GhostLobbyNoticeLauncher? launcher = null;
            using var controller = new GhostLobbyNoticeController(
                (_, _, _) =>
                    Task.FromResult(
                        GhostInboxPollResult.Success(
                            "acct-1",
                            [
                                new GhostInboxItemRecord(Loc1, now.AddMinutes(-2), now.AddDays(5)),
                                new GhostInboxItemRecord(Loc2, now.AddMinutes(-1), now.AddDays(5)),
                            ],
                            nextCursor: "C2",
                            hasMore: false
                        )
                    ),
                store,
                () => "acct-1",
                () => now,
                onSessionInvalidated: () => launcher?.InvalidatePending()
            );
            launcher = new GhostLobbyNoticeLauncher(
                sync,
                () => new FakeReplayRuntime(),
                _tempDir,
                () =>
                    new GhostLobbyNoticeLaunchReadiness(
                        IsInGameRun: false,
                        IsLobbyActive: inLobby,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: "acct-1",
                        HasOpenPanel: false,
                        HasNativeObstruction: false
                    ),
                openGhostTab: () =>
                {
                    if (!allowOpen)
                        return false;
                    ghostOpens++;
                    return true;
                },
                sessionGenerationProvider: () => controller.SessionGeneration
            );

            // Part A (P2-2): Multi-battle click when History refuses open (Busy/Disabled/OpenFailed) MUST preserve badge!
            controller.Tick(
                0.016f,
                inLobby: true,
                surfaceClear: true,
                hovered: false,
                latencyPopoverOpen: false
            );
            await WaitForIdleAsync(controller);
            Assert.Equal("2", controller.BadgeText);

            var multiAction = controller.PreparePrimaryAction(launcher.CanAcceptActionFor);
            Assert.Equal(GhostLobbyNoticeActionKind.OpenGhostTab, multiAction.Kind);
            Assert.False(launcher.TryExecute(multiAction));
            Assert.Equal("2", controller.BadgeText);
            Assert.Equal(0, ghostOpens);

            // Part B (P2-1): Single-battle resolve in flight -> leave lobby -> return 10s later with SAME account -> 404 MUST NOT open History!
            allowOpen = true;
            var singleAction = new GhostLobbyNoticeAction(
                GhostLobbyNoticeActionKind.ReplaySingle,
                "acct-1",
                controller.SessionGeneration,
                Loc1,
                now.AddDays(5)
            );
            var launchTask = launcher.LaunchSingleReplayOrFallbackAsync(
                singleAction,
                CancellationToken.None
            );

            inLobby = false;
            controller.Tick(
                0.016f,
                inLobby: false,
                surfaceClear: false,
                hovered: false,
                latencyPopoverOpen: false
            );
            now = now.AddSeconds(10);
            inLobby = true;
            controller.Tick(
                0.016f,
                inLobby: true,
                surfaceClear: true,
                hovered: false,
                latencyPopoverOpen: false
            );

            resolveGate.SetResult("""{"error":{"code":"not_found"}}""");
            var outcome = await launchTask;
            Assert.Equal(GhostDeepLinkOutcome.AbortedUnsafeAtCommit, outcome);
            Assert.Equal(0, ghostOpens);

            launcher.Dispose();
        }
        finally
        {
            resolveGate.TrySetResult("""{"error":{"code":"not_found"}}""");
            serverCts.Cancel();
            listener.Stop();
            try
            {
                await serverTask;
            }
            catch { }
        }
    }

    private sealed class TestPumpSynchronizationContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(
            SendOrPostCallback Callback,
            object? State
        )> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) =>
            _queue.Enqueue((d, state));

        public void Drain()
        {
            while (_queue.TryDequeue(out var item))
                item.Callback(item.State);
        }
    }

    [Fact]
    public void Text_formats_all_three_locales_counts_and_relative_times()
    {
        var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

        var en1 = GhostLobbyNoticeText.Format(
            1,
            false,
            now.AddHours(-23),
            now,
            "en",
            BppChineseLocaleMode.Mainland
        );
        Assert.Equal("New Ghost Battle", en1.PlainTitle);
        Assert.Equal("23 hours ago", en1.RelativeTime);
        Assert.Equal("Watch Replay", en1.ActionLabel);
        Assert.Equal("1", en1.BadgeLabel);

        var en3 = GhostLobbyNoticeText.Format(
            3,
            false,
            now.AddMinutes(-3),
            now,
            "en",
            BppChineseLocaleMode.Mainland
        );
        Assert.Equal("3", en3.AccentCountPrefix);
        Assert.Equal("3 New Ghost Battles", en3.PlainTitle);
        Assert.Equal("3 min ago", en3.RelativeTime);
        Assert.Equal("View", en3.ActionLabel);

        var zhHans9Plus = GhostLobbyNoticeText.Format(
            12,
            false,
            now.AddSeconds(-20),
            now,
            "zh-CN",
            BppChineseLocaleMode.Mainland
        );
        Assert.Equal("9+", zhHans9Plus.AccentCountPrefix);
        Assert.Equal("9+ 场新的幽灵对局", zhHans9Plus.PlainTitle);
        Assert.Equal("刚刚", zhHans9Plus.RelativeTime);
        Assert.Equal("查看", zhHans9Plus.ActionLabel);
        Assert.Equal("9+", zhHans9Plus.BadgeLabel);

        var zhHant1 = GhostLobbyNoticeText.Format(
            1,
            false,
            now.AddDays(-2),
            now,
            "zh-TW",
            BppChineseLocaleMode.Taiwan
        );
        Assert.Equal("新的幽靈對局", zhHant1.PlainTitle);
        Assert.Equal("2 天前", zhHant1.RelativeTime);
        Assert.Equal("觀看重播", zhHant1.ActionLabel);

        Assert.Equal(string.Empty, GhostLobbyNoticeText.FormatBadge(0, false));
        Assert.Equal(string.Empty, GhostLobbyNoticeText.FormatBadge(0, hasMore: true));
        Assert.Equal("9+", GhostLobbyNoticeText.FormatBadge(2, hasMore: true));
    }

    [Fact]
    public void Desktop_layout_enforces_min_width_floor_and_falls_back_cleanly()
    {
        var gear = new TouchRect(1820f, 20f, 68f, 68f);

        var single = GhostLobbyNoticeLayout.ComputeDesktop(1920f, 1080f, gear, 220f, 140f, 89f);
        Assert.False(single.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.SingleLine, single.Mode);
        Assert.Equal(44f, single.Capsule.Height, 2);
        Assert.Equal(gear.Right, single.Capsule.Right, 2);
        Assert.Equal(gear.Bottom + 10f, single.Capsule.Top, 2);
        Assert.InRange(single.Capsule.Width, 316f, 456f);
        Assert.True(single.Capsule.Left >= GhostLobbyNoticeLayout.DesktopLeftClearance);

        // Narrow desktop where single-line cannot fit -> double-line 56u.
        var narrowGear = new TouchRect(540f, 20f, 60f, 60f); // avail = 600 - 240 = 360
        var dbl = GhostLobbyNoticeLayout.ComputeDesktop(640f, 1080f, narrowGear, 280f, 140f, 70f);
        Assert.False(dbl.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.DoubleLine, dbl.Mode);
        Assert.Equal(56f, dbl.Capsule.Height, 2);
        Assert.InRange(dbl.Capsule.Width, 316f, 360f);

        // P2-5 regression: short copy on narrow 560px canvas (avail = 530 - 240 = 290 < 316 minW) MUST fail closed to Obstructed!
        var shortNarrowGear = new TouchRect(470f, 20f, 60f, 60f);
        var belowMinW = GhostLobbyNoticeLayout.ComputeDesktop(
            560f,
            1080f,
            shortNarrowGear,
            125f,
            90f,
            26f
        );
        Assert.True(belowMinW.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.Hidden, belowMinW.Mode);
    }

    [Theory]
    [InlineData(2400f, 1080f, 420f, 0f, 0f, 2400f, 1080f)]
    [InlineData(2480f, 2248f, 420f, 0f, 0f, 2480f, 2248f)]
    [InlineData(2200f, 2200f, 420f, 0f, 0f, 2200f, 2200f)]
    public void Mobile_layout_avoids_collection_shortcut_and_left_clearance_with_disjoint_touch_targets(
        float width,
        float height,
        float dpi,
        float safeX,
        float safeY,
        float safeW,
        float safeH
    )
    {
        var metrics = TouchMetrics.From(width, height, dpi, 1080f, safeX, safeY, safeW, safeH);
        var gearSize = metrics.MinTarget;
        var gear = new TouchRect(
            metrics.SafeArea.Right - gearSize - metrics.Dp(12f),
            metrics.SafeArea.Top + metrics.Dp(12f),
            gearSize,
            gearSize
        );
        var collection = TouchHudLayout.ShortcutBelow(metrics, gear, 0);
        var scale = GhostLobbyNoticeLayout.MobileScale(metrics);

        var layout = GhostLobbyNoticeLayout.ComputeMobile(
            metrics,
            gear,
            collection,
            singleLineTextWidth: 210f * scale,
            doubleLineTextWidth: 130f * scale,
            actionLabelWidth: 85f * scale
        );

        Assert.False(layout.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.SingleLine, layout.Mode);
        Assert.True(layout.Capsule.Height >= metrics.MinTarget - 0.01f);
        Assert.False(layout.Capsule.Overlaps(collection));
        Assert.True(layout.Capsule.Right <= collection.Left - metrics.Dp(8f) + 0.05f);
        Assert.True(layout.Capsule.Left >= GhostLobbyNoticeLayout.DesktopLeftClearance - 0.01f);
        Assert.Equal(collection.CenterY, layout.Capsule.CenterY, 1.5f);
        Assert.False(layout.ActionHit.Overlaps(layout.CloseHit));
        Assert.True(layout.CloseHit.Width >= metrics.MinTarget - 0.01f);
        Assert.Equal(layout.Capsule.Height, layout.CloseHit.Height, 0.01f);
        Assert.True(layout.TimeFontSize >= metrics.BodyText - 0.01f);
    }

    [Fact]
    public void Mobile_layout_falls_back_to_double_line_then_obstructed_when_space_is_tight()
    {
        var narrowMetrics = TouchMetrics.From(1900f, 2200f, 420f, 1080f, 0f, 0f, 1900f, 2200f);
        var gearSize = narrowMetrics.MinTarget;
        var gear = new TouchRect(
            narrowMetrics.SafeArea.Right - gearSize - narrowMetrics.Dp(12f),
            narrowMetrics.SafeArea.Top + narrowMetrics.Dp(12f),
            gearSize,
            gearSize
        );
        var collection = TouchHudLayout.ShortcutBelow(narrowMetrics, gear, 0);
        var scale = GhostLobbyNoticeLayout.MobileScale(narrowMetrics);

        var dbl = GhostLobbyNoticeLayout.ComputeMobile(
            narrowMetrics,
            gear,
            collection,
            singleLineTextWidth: 280f * scale,
            doubleLineTextWidth: 130f * scale,
            actionLabelWidth: 85f * scale
        );
        Assert.False(dbl.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.DoubleLine, dbl.Mode);
        Assert.False(dbl.Capsule.Overlaps(collection));
        Assert.True(dbl.Capsule.Left >= GhostLobbyNoticeLayout.DesktopLeftClearance - 0.01f);

        var tinyMetrics = TouchMetrics.From(1080f, 1080f, 420f, 1080f, 0f, 0f, 1080f, 1080f);
        var tinyGear = new TouchRect(
            tinyMetrics.SafeArea.Right - tinyMetrics.MinTarget - tinyMetrics.Dp(12f),
            tinyMetrics.SafeArea.Top + tinyMetrics.Dp(12f),
            tinyMetrics.MinTarget,
            tinyMetrics.MinTarget
        );
        var tinyCollection = TouchHudLayout.ShortcutBelow(tinyMetrics, tinyGear, 0);
        var tinyScale = GhostLobbyNoticeLayout.MobileScale(tinyMetrics);

        var obstructed = GhostLobbyNoticeLayout.ComputeMobile(
            tinyMetrics,
            tinyGear,
            tinyCollection,
            singleLineTextWidth: 210f * tinyScale,
            doubleLineTextWidth: 130f * tinyScale,
            actionLabelWidth: 85f * tinyScale
        );
        Assert.True(obstructed.Obstructed);
        Assert.Equal(GhostLobbyNoticeLayoutMode.Hidden, obstructed.Mode);
    }

    private static void Advance(
        GhostLobbyNoticeController controller,
        float totalSeconds,
        bool inLobby,
        bool surfaceClear,
        bool hovered,
        bool latencyPopoverOpen,
        bool canRenderPill = true
    )
    {
        const float step = 0.05f;
        var remaining = totalSeconds;
        while (remaining > 0.0001f)
        {
            var dt = Math.Min(step, remaining);
            controller.Tick(dt, inLobby, surfaceClear, hovered, latencyPopoverOpen, canRenderPill);
            remaining -= dt;
        }
    }

    private static async Task WaitForIdleAsync(GhostLobbyNoticeController controller)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (controller.IsPollInFlight && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Assert.False(controller.IsPollInFlight);
    }

    private static int AllocateLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = status;
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
        response.Close();
    }

    private sealed class FakeEvidence : IPvpBattleEvidenceBinding
    {
        public int CardEnumValue(PvpCardEnum kind, string name) => 0;

        public bool TryCardEnumName(PvpCardEnum kind, int value, out string name)
        {
            name = string.Empty;
            return false;
        }

        public void VerifyReplay(PvpReplayPayload payload) { }
    }

    private sealed class FakeReplayRuntime : BazaarPlusPlus.Game.CombatReplay.ISavedReplayRuntime
    {
        public bool HasSavedReplaySession => false;

        public IDisposable? AcquirePayloadMaintenance() => null;

        public bool CanReplaySavedCombats(out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public bool CanReplaySavedBattle(string battleId, out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public Task<bool> ReplaySavedAsync(
            string battleId,
            bool recordVideo,
            CancellationToken cancellationToken = default,
            Func<bool>? canCommit = null
        ) => Task.FromResult(canCommit?.Invoke() ?? true);

        public bool ReplayLoadedBattle(
            PvpBattleManifest manifest,
            PvpReplayPayload payload,
            bool recordVideo,
            BazaarPlusPlus.Game.CombatReplay.CombatReplayPlaybackSource source
        ) => true;

        public BazaarPlusPlus.Game.CombatReplay.SavedBattleLoadOutcome TryLoadSavedBattle(
            string battleId,
            out PvpBattleManifest? manifest,
            out PvpReplayPayload? payload
        )
        {
            manifest = null;
            payload = null;
            return BazaarPlusPlus.Game.CombatReplay.SavedBattleLoadOutcome.Missing;
        }
    }

    private sealed class FakeReplayService : IHistoryPanelReplay
    {
        public bool RecordingSupported => false;

        public bool CanReplayBattle(HistoryBattleRecord? battle, out string reason)
        {
            reason = string.Empty;
            return false;
        }

        public bool CanRecordReplay(
            HistoryBattleRecord? battle,
            out string reason,
            out HistoryPanelReplayReasonCode reasonCode
        )
        {
            reason = string.Empty;
            reasonCode = HistoryPanelReplayReasonCode.ReplayUnavailable;
            return false;
        }

        public bool CanRecordLoadedReplay(
            out string reason,
            out HistoryPanelReplayReasonCode reasonCode
        )
        {
            reason = string.Empty;
            reasonCode = HistoryPanelReplayReasonCode.ReplayUnavailable;
            return false;
        }

        public bool CanRecordLoadedReplay(out string reason)
        {
            reason = string.Empty;
            return false;
        }

        public void PrewarmRecordingAvailability() { }

        public string GetReplayActionLabel(HistoryBattleRecord? battle) => "Replay";

        public Task<HistoryPanelReplayAttemptResult> ReplayBattleAsync(
            HistoryBattleRecord? battle,
            bool recordVideo,
            CancellationToken cancellationToken,
            Func<bool>? canCommit = null
        ) => throw new NotSupportedException();

        public Func<IDisposable?> PreparePayloadMaintenance() => () => null;

        public ReplayPayloadCleanupResult CleanupReplayPayloads(IReadOnlyList<string> battleIds) =>
            default;
    }
}
