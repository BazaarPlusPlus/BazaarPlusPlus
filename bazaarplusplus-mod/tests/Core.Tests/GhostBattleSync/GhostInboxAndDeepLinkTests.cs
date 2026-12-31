#nullable enable
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.AccountLink;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.ModApi.Clients;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class GhostInboxAndDeepLinkTests
{
    private const string ValidLocator = "loc_0123456789abcdefgh";
    private const string BundleId = "01J00000000000000000000977";
    private const string RemoteBattleId = "battle-e2e-77";
    private const string UploaderAccountId = "uploader-e2e";
    private const string LocalAccountId = "local-e2e";

    [Fact]
    public async Task LoopbackEndToEndInboxResolveDownloadAndSafeDeepLinkReplay()
    {
        var bundleBytes = BuildSealedGhostBundle(
            BundleId,
            "run-e2e-77",
            UploaderAccountId,
            LocalAccountId,
            RemoteBattleId
        );
        var paths = new ConcurrentQueue<string>();
        var r2Downloads = 0;

        using var server = new LoopbackModApiServer(
            (ctx, body) =>
            {
                var path = ctx.Request.Url!.AbsolutePath;
                paths.Enqueue($"{ctx.Request.HttpMethod} {path}");

                if (ctx.Request.HttpMethod == "POST" && path == "/ghost-battles/session")
                {
                    var expiresMs = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeMilliseconds();
                    return LoopbackResponse.Json(
                        200,
                        $$"""{"session_token":"bppg1.loopback.sig","account_id":"{{LocalAccountId}}","expires_at_ms":{{expiresMs}}}"""
                    );
                }

                if (ctx.Request.HttpMethod == "GET" && path == "/ghost-battles/inbox")
                {
                    if (ctx.Request.Headers["Authorization"] != "Bearer bppg1.loopback.sig")
                        return LoopbackResponse.Json(
                            401,
                            """{"error":{"code":"unauthorized","message":"auth","retryable":false}}"""
                        );
                    return LoopbackResponse.Json(
                        200,
                        $$"""{"items":[{"id":"{{ValidLocator}}","created_at_ms":1790380800000,"expires_at_ms":1790812800000}],"next_cursor":"djE6YWJjOjE","has_more":false}"""
                    );
                }

                if (ctx.Request.HttpMethod == "POST" && path == "/ghost-battles/resolve")
                {
                    if (ctx.Request.Headers["Authorization"] != "Bearer bppg1.loopback.sig")
                        return LoopbackResponse.Json(
                            401,
                            """{"error":{"code":"unauthorized","message":"auth","retryable":false}}"""
                        );
                    using var doc = JsonDocument.Parse(body);
                    var hasLocator =
                        doc.RootElement.TryGetProperty("id", out var idProp)
                        && idProp.GetString() == ValidLocator;
                    var hasComposite =
                        doc.RootElement.TryGetProperty("uploader_account_id", out var upProp)
                        && upProp.GetString() == UploaderAccountId
                        && doc.RootElement.GetProperty("battle_id").GetString() == RemoteBattleId
                        && doc.RootElement.GetProperty("bundle_id").GetString() == BundleId;
                    if (!hasLocator && !hasComposite)
                        return LoopbackResponse.Json(
                            404,
                            """{"error":{"code":"not_found","message":"missing","retryable":false}}"""
                        );

                    var expiresMs = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds();
                    return LoopbackResponse.Json(
                        200,
                        $$"""
                        {
                          "battle": {
                            "battle_id": "{{RemoteBattleId}}",
                            "bundle_id": "{{BundleId}}",
                            "recorded_at_ms": 1790380800000,
                            "day": 10,
                            "hour": 18,
                            "result": "win",
                            "winner_combatant_id": "Player",
                            "is_final_battle": true,
                            "player": {
                              "account_id": "{{UploaderAccountId}}",
                              "display_name": "Challenger",
                              "hero_name": "Vanessa",
                              "rank": "Legend",
                              "rating": 1500
                            },
                            "opponent": {
                              "account_id": "{{LocalAccountId}}",
                              "hero_name": "Pygmalien",
                              "level": 12,
                              "prestige": 8,
                              "victories": 7
                            },
                            "download_url": "{{ctx.Request.Url!.GetLeftPart(
                            UriPartial.Authority
                        )}}/r2/{{BundleId}}.bundle",
                            "download_expires_at_ms": {{expiresMs}}
                          }
                        }
                        """
                    );
                }

                if (ctx.Request.HttpMethod == "GET" && path == $"/r2/{BundleId}.bundle")
                {
                    Interlocked.Increment(ref r2Downloads);
                    return LoopbackResponse.Binary(200, bundleBytes);
                }

                return LoopbackResponse.Json(
                    404,
                    """{"error":{"code":"not_found","message":"unknown","retryable":false}}"""
                );
            }
        );

        var root = Path.Combine(Path.GetTempPath(), $"bpp-e2e-ghost-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var session =
                ModApiSession.TryCreate(
                    server.BaseUrl,
                    "test",
                    platformKey: "ios-arm64",
                    "OnlineClient",
                    TimeSpan.FromSeconds(15)
                ) ?? throw new InvalidOperationException("loopback session");
            var repository = new HistoryPanelRepository(Path.Combine(root, "runs.sqlite3"));
            var replaysDir = Path.Combine(root, "CombatReplays");
            var syncService = new GhostBattleSyncService(
                repository,
                session,
                () => LocalAccountId,
                FakePvpBattleEvidence.Instance,
                id => id != Guid.Empty,
                () => new BppGameAuthSnapshot("game-tok", "Steam", "Paid")
            );

            // 1. Cross-platform inbox poll triggers zero R2 downloads and zero /ghost-battles full syncs.
            var inbox = await syncService.PollInboxAsync(null, 50, CancellationToken.None);
            Assert.True(inbox.Succeeded);
            Assert.Single(inbox.Items);
            Assert.Equal(ValidLocator, inbox.Items[0].Id);
            Assert.Equal(0, r2Downloads);

            // 2. Deep-link controller defers while the player is inside an active gameplay run
            //    (resumable server runs shown on the Main Menu are allowed, matching SavedReplayPlayback).
            var runtime = new FakeSavedReplayRuntime();
            var readiness = new GhostDeepLinkReadiness(
                IsInGameRun: true,
                IsLobbyActive: true,
                HasSavedReplaySession: false,
                IsFullRunReplayActive: false,
                AccountId: LocalAccountId
            );
            var now = new DateTimeOffset(2026, 8, 2, 12, 0, 0, TimeSpan.Zero);
            var importedLocalIds = new List<string>();
            var panels = new OverlayPanelHost(() => false);
            using var history = panels.Register(
                new OverlayPanelRegistration(
                    "history",
                    () => true,
                    _ => runtime.Events.Add("close"),
                    (_, _) => { }
                )
                {
                    SceneChangeClose = SceneChangeClosePolicy.OnlyWhenInCombat,
                }
            );
            Assert.Equal(OverlayRequestOutcome.Executed, history.RequestOpen());
            var controller = new GhostDeepLinkReplayController(
                syncService,
                () => runtime,
                replaysDir,
                () => readiness,
                () => now,
                importedLocalIds.Add,
                panels.CloseOpenPanel
            );

            Assert.False(controller.EnqueueLocator("too-short"));
            Assert.True(controller.EnqueueLocator(ValidLocator));

            var deferred = await controller.TryProcessPendingAsync(CancellationToken.None);
            Assert.Equal(GhostDeepLinkOutcome.Deferred, deferred.Outcome);
            Assert.True(controller.HasPendingLocator);
            Assert.True(history.IsVisible);
            Assert.Equal(0, r2Downloads);
            Assert.Empty(runtime.LaunchedBattleIds);

            // 3. Once back in lobby outside an in-game run, controller resolves, downloads the single
            //    Bundle V6, extracts replay, and launches playback without ever touching /ghost-battles.
            readiness = readiness with
            {
                IsInGameRun = false,
            };
            var launched = await controller.TryProcessPendingAsync(CancellationToken.None);
            Assert.Equal(GhostDeepLinkOutcome.Launched, launched.Outcome);
            Assert.False(controller.HasPendingLocator);
            Assert.Equal(1, r2Downloads);
            Assert.False(history.IsVisible);
            Assert.Equal(["close", "launch"], runtime.Events);
            Assert.Single(runtime.LaunchedBattleIds);
            Assert.Single(importedLocalIds);
            Assert.Equal(importedLocalIds[0], launched.LocalBattleId);
            Assert.Equal(CombatReplayPlaybackSource.ImportedGhost, runtime.LastSource);
            Assert.DoesNotContain(paths, p => p == "GET /ghost-battles");

            // 4. Expired URL refresh on an existing battle uses POST /ghost-battles/resolve (composite),
            //    not GET /ghost-battles.
            repository.UpsertGhostBattles(
                LocalAccountId,
                [
                    new GhostBattleImportRow
                    {
                        BattleId = RemoteBattleId,
                        BundleId = BundleId,
                        DownloadUrl = $"{server.BaseUrl}/r2/expired.bundle",
                        DownloadExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                        RecordedAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(1_790_380_800_000),
                        Day = 10,
                        Hour = 18,
                        PlayerAccountId = UploaderAccountId,
                        PlayerName = "Challenger",
                        OpponentAccountId = LocalAccountId,
                        CombatKind = "pvp",
                        Result = "win",
                    },
                ]
            );
            var refreshedDir = Path.Combine(root, "SecondProfile", "CombatReplays");
            var refreshed = await syncService.DownloadReplayAsync(
                launched.LocalBattleId!,
                refreshedDir,
                CancellationToken.None
            );
            Assert.True(refreshed.Succeeded);
            Assert.Equal(2, r2Downloads);
            Assert.Equal(2, paths.Count(p => p == "POST /ghost-battles/resolve"));
            Assert.DoesNotContain(paths, p => p == "GET /ghost-battles");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeepLinkAbortsSafelyIfRunStartsMidDownloadAndExpiresAfterTtl()
    {
        var bundleBytes = BuildSealedGhostBundle(
            BundleId,
            "run-e2e-mid",
            UploaderAccountId,
            LocalAccountId,
            RemoteBattleId
        );
        var readiness = new GhostDeepLinkReadiness(
            IsInGameRun: false,
            IsLobbyActive: true,
            HasSavedReplaySession: false,
            IsFullRunReplayActive: false,
            AccountId: LocalAccountId
        );
        var now = new DateTimeOffset(2026, 8, 2, 12, 0, 0, TimeSpan.Zero);

        using var fixture = new GhostFixture(
            request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.mid.sig","account_id":"{{LocalAccountId}}","expires_at_ms":{{exp}}}"""
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
                    var exp = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""
                            {
                              "battle": {
                                "battle_id": "{{RemoteBattleId}}",
                                "bundle_id": "{{BundleId}}",
                                "recorded_at_ms": 1790380800000,
                                "day": 10,
                                "hour": 18,
                                "result": "win",
                                "winner_combatant_id": "Player",
                                "is_final_battle": false,
                                "player": {"account_id":"{{UploaderAccountId}}","display_name":"Challenger"},
                                "opponent": {"account_id":"{{LocalAccountId}}"},
                                "download_url": "https://r2.example/mid.bundle",
                                "download_expires_at_ms": {{exp}}
                              }
                            }
                            """
                        ),
                    };
                }
                if (request.RequestUri.Host == "r2.example")
                {
                    // Player entered a run while the bundle was downloading.
                    readiness = readiness with
                    {
                        IsInGameRun = true,
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            () => LocalAccountId,
            () => new BppGameAuthSnapshot("game-tok", "Steam", "Paid")
        );

        var runtime = new FakeSavedReplayRuntime();
        var controller = new GhostDeepLinkReplayController(
            fixture.Service,
            () => runtime,
            Path.Combine(fixture.Root, "CombatReplays"),
            () => readiness,
            () => now
        );
        controller.EnqueueLocator(ValidLocator);

        var result = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.AbortedUnsafeAtCommit, result.Outcome);
        Assert.Empty(runtime.LaunchedBattleIds);
        // Same-account mid-download run start keeps the tap deferred so returning to lobby replays it.
        Assert.True(controller.HasPendingLocator);

        // Once back in lobby within 15m TTL, the deferred tap launches cleanly.
        readiness = readiness with
        {
            IsInGameRun = false,
        };
        var resumed = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Launched, resumed.Outcome);
        Assert.Single(runtime.LaunchedBattleIds);
        Assert.False(controller.HasPendingLocator);

        // Pending locator expires after 15 minutes without touching the network.
        var requestsBeforeExpiry = fixture.Handler.Count;
        var secondLocator = "loc_expiry_0123456789_";
        controller.EnqueueLocator(secondLocator);
        now = now.AddMinutes(15);
        var expired = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Expired, expired.Outcome);
        Assert.Equal(requestsBeforeExpiry, fixture.Handler.Count);
    }

    [Fact]
    public async Task DeepLinkAbortsIfReplacedExpiredOrCancelledMidDownloadAndBacksOffTransientErrors()
    {
        var bundleBytes = BuildSealedGhostBundle(
            BundleId,
            "run-race-1",
            UploaderAccountId,
            LocalAccountId,
            RemoteBattleId
        );
        var now = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        var readiness = new GhostDeepLinkReadiness(
            IsInGameRun: false,
            IsLobbyActive: true,
            HasSavedReplaySession: false,
            IsFullRunReplayActive: false,
            AccountId: LocalAccountId
        );
        Action? onDownloadHit = null;
        var failResolveStatus = (HttpStatusCode?)null;
        var resolveCount = 0;

        using var fixture = new GhostFixture(
            req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/ghost-battles/session")
                {
                    var exp = now.AddHours(12).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.r.sig","account_id":"{{LocalAccountId}}","expires_at_ms":{{exp}}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
                    resolveCount++;
                    if (failResolveStatus.HasValue)
                    {
                        return new HttpResponseMessage(failResolveStatus.Value)
                        {
                            Content = new StringContent(
                                """{"error":{"code":"storage_unavailable","message":"busy","retryable":true}}""",
                                Encoding.UTF8,
                                "application/json"
                            ),
                        };
                    }
                    var exp = now.AddMinutes(15).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""
                            {"battle":{"battle_id":"{{RemoteBattleId}}","bundle_id":"{{BundleId}}","recorded_at_ms":1790380800000,"day":10,"hour":18,"result":"win","winner_combatant_id":"Player","is_final_battle":false,"player":{"account_id":"{{UploaderAccountId}}","display_name":"Challenger"},"opponent":{"account_id":"{{LocalAccountId}}"},"download_url":"https://r2.example/{{BundleId}}.bundle","download_expires_at_ms":{{exp}} } }
                            """,
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == $"/{BundleId}.bundle")
                {
                    onDownloadHit?.Invoke();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            () => LocalAccountId,
            () => new BppGameAuthSnapshot("game-tok", "Steam", "Paid")
        );

        var runtime = new FakeSavedReplayRuntime();
        var controller = new GhostDeepLinkReplayController(
            fixture.Service,
            () => runtime,
            Path.Combine(fixture.Root, "CombatReplays"),
            () => readiness,
            () => now
        );

        // 1. Replacing pending locator mid-download prevents the superseded battle from launching.
        var locatorA = "loc_first_01234567890A";
        var locatorB = "loc_second01234567890B";
        controller.EnqueueLocator(locatorA);
        onDownloadHit = () => controller.EnqueueLocator(locatorB);
        var replaced = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Deferred, replaced.Outcome);
        Assert.Empty(runtime.LaunchedBattleIds);
        Assert.True(controller.HasPendingLocator);

        // 2. Crossing the 15-minute TTL mid-download expires without launching.
        var cachedGhostDir = GhostBattlePayloadStore.ResolveDirectory(
            Path.Combine(fixture.Root, "CombatReplays")
        );
        if (Directory.Exists(cachedGhostDir))
            Directory.Delete(cachedGhostDir, recursive: true);
        onDownloadHit = () => now = now.AddMinutes(16);
        var ttlExpired = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Expired, ttlExpired.Outcome);
        Assert.Empty(runtime.LaunchedBattleIds);
        Assert.False(controller.HasPendingLocator);

        // 3. Cancellation mid-download aborts cleanly without launching.
        if (Directory.Exists(cachedGhostDir))
            Directory.Delete(cachedGhostDir, recursive: true);
        using var cts = new CancellationTokenSource();
        controller.EnqueueLocator("loc_cancel01234567890C");
        onDownloadHit = () => cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            controller.TryProcessPendingAsync(cts.Token)
        );
        Assert.Empty(runtime.LaunchedBattleIds);

        // 4. Transient 503 applies backoff (no 0.5s retry storm) and clears after 3 failures.
        onDownloadHit = null;
        failResolveStatus = HttpStatusCode.ServiceUnavailable;
        controller.ClearPending();
        controller.EnqueueLocator("loc_retry_01234567890D");
        var beforeResolves = resolveCount;

        var f1 = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, f1.Outcome);
        Assert.False(f1.IsTerminal);
        Assert.Equal(beforeResolves + 1, resolveCount);

        // Immediate poll inside backoff window is deferred without hitting the server.
        var backedOff = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Deferred, backedOff.Outcome);
        Assert.False(backedOff.IsTerminal);
        Assert.Equal(beforeResolves + 1, resolveCount);

        now = now.AddSeconds(6);
        var f2 = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, f2.Outcome);
        Assert.False(f2.IsTerminal);
        now = now.AddSeconds(16);
        var f3 = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.ResolveFailed, f3.Outcome);
        Assert.True(f3.IsTerminal);
        Assert.False(controller.HasPendingLocator);

        // 5. EnqueueLocator honors an earlier host tap deadline and marks expiration terminal.
        controller.EnqueueLocator("loc_expiry01234567890E", now.AddSeconds(30));
        now = now.AddSeconds(31);
        var expired = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Expired, expired.Outcome);
        Assert.True(expired.IsTerminal);
        Assert.False(controller.HasPendingLocator);
    }

    [Fact]
    public async Task RefreshReferenceDoesNotPoisonExpiredOn429AndSkipsFullSyncOnBattle404()
    {
        var paths = new List<string>();
        var mode = "429";
        var now = DateTimeOffset.UtcNow;

        using var fixture = new GhostFixture(
            req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                paths.Add($"{req.Method} {path}");
                if (path == "/ghost-battles/session")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.ref.sig","account_id":"{{LocalAccountId}}","expires_at_ms":{{now.AddHours(12).ToUnixTimeMilliseconds()}}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
                    if (mode == "429")
                    {
                        var resp = new HttpResponseMessage((HttpStatusCode)429)
                        {
                            Content = new StringContent(
                                """{"error":{"code":"rate_limited","message":"slow down","retryable":true}}""",
                                Encoding.UTF8,
                                "application/json"
                            ),
                        };
                        resp.Headers.Add("Retry-After", "1");
                        return resp;
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent(
                            """{"error":{"code":"not_found","message":"Ghost battle not found or expired","retryable":false}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            () => LocalAccountId,
            () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
        );

        fixture.Repository.UpsertGhostBattles(
            LocalAccountId,
            [
                new GhostBattleImportRow
                {
                    BattleId = RemoteBattleId,
                    BundleId = BundleId,
                    DownloadUrl = "https://r2.example/expired.bundle",
                    DownloadExpiresAtUtc = now.AddMinutes(-5),
                    RecordedAtUtc = now.AddHours(-1),
                    Day = 5,
                    Hour = 10,
                    PlayerAccountId = UploaderAccountId,
                    PlayerName = "Challenger",
                    OpponentAccountId = LocalAccountId,
                    CombatKind = "pvp",
                    Result = "win",
                },
            ]
        );
        var localId = HistoryPanelRepository.BuildGhostLocalBattleId(
            UploaderAccountId,
            RemoteBattleId
        );

        // Transient 429 must NOT mark the SQLite row as Expired.
        var rateLimited = await fixture.Service.DownloadReplayAsync(
            localId,
            Path.Combine(fixture.Root, "CombatReplays"),
            CancellationToken.None
        );
        Assert.False(rateLimited.Succeeded);
        Assert.NotEqual(ReplayAvailability.Expired, rateLimited.Availability);
        Assert.NotEqual(
            ReplayAvailability.Expired,
            fixture.Repository.TryGetGhostBundleReference(localId)!.ReplayState
        );

        // Battle 404 from /ghost-battles/resolve marks Expired WITHOUT calling 200-row GET /ghost-battles.
        mode = "404";
        var gone = await fixture.Service.DownloadReplayAsync(
            localId,
            Path.Combine(fixture.Root, "CombatReplays"),
            CancellationToken.None
        );
        Assert.False(gone.Succeeded);
        Assert.Equal(ReplayAvailability.Expired, gone.Availability);
        Assert.DoesNotContain(paths, p => p == "GET /ghost-battles");
    }

    [Fact]
    public async Task InboxAndResolveFailClosedWithoutGameAuth()
    {
        using var fixture = new GhostFixture(
            _ => throw new InvalidOperationException("Must not send unauthenticated requests."),
            () => LocalAccountId,
            gameAuthReader: null
        );
        var inbox = await fixture.Service.PollInboxAsync(null, 50, CancellationToken.None);
        Assert.False(inbox.Succeeded);
        Assert.Equal("game_auth_unavailable", inbox.Error);

        var resolved = await fixture.Service.ResolveAndImportLocatorAsync(
            ValidLocator,
            CancellationToken.None
        );
        Assert.False(resolved.Succeeded);
        Assert.Equal("game_auth_unavailable", resolved.Error);
        Assert.Equal(0, fixture.Handler.Count);
    }

    [Fact]
    public void OpenGhostBattleWithoutFullSyncSkipsDiscoveryRequest()
    {
        using var fixture = new GhostFixture(
            _ => throw new InvalidOperationException("Full discovery must not run."),
            () => LocalAccountId,
            () => new BppGameAuthSnapshot("tok", "Steam", "Paid")
        );
        fixture.Repository.UpsertGhostBattles(
            LocalAccountId,
            [
                new GhostBattleImportRow
                {
                    BattleId = RemoteBattleId,
                    BundleId = BundleId,
                    DownloadUrl = "https://r2.example/b.bundle",
                    DownloadExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10),
                    RecordedAtUtc = DateTimeOffset.UtcNow,
                    Day = 10,
                    Hour = 18,
                    PlayerAccountId = UploaderAccountId,
                    PlayerName = "Challenger",
                    OpponentAccountId = LocalAccountId,
                    CombatKind = "pvp",
                    Result = "win",
                },
            ]
        );
        var localId = HistoryPanelRepository.BuildGhostLocalBattleId(
            UploaderAccountId,
            RemoteBattleId
        );
        var state = new HistoryPanelState
        {
            CachedAccountId = LocalAccountId,
            SectionMode = HistorySectionMode.Runs,
            GhostBattleFilter = GhostBattleFilter.IWon,
            GhostDayMin10 = true,
        };
        using var coordinator = new HistoryPanelCoordinator(
            state,
            new HistoryPanelDependencies(
                null!,
                new HistoryPanelDataService(
                    fixture.Repository,
                    fixture.Service,
                    () => Path.Combine(fixture.Root, "CombatReplays")
                ),
                null!,
                null,
                null,
                null,
                new BazaarDbAccountLinkStore(_ => false, _ => { }),
                () => 0f,
                () => LocalAccountId
            ),
            () => { },
            () => { },
            new HistoryPanelReplayReturnPort(() => { }, () => { }, () => null, () => true)
        );

        coordinator.TrackImportedGhostBattle(localId);
        Assert.Equal(HistorySectionMode.Runs, state.SectionMode);
        var previous = SynchronizationContext.Current;
        var context = new HistoryReadContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var shown = coordinator.OnPanelShown();
            context.Drain(coordinator);
            Assert.False(shown);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(HistorySectionMode.Ghost, state.SectionMode);
        Assert.Equal(localId, state.GetSelectedGhostBattle(state.GhostBattles)?.BattleId);
        Assert.Equal(GhostBattleFilter.All, state.GhostBattleFilter);
        Assert.False(state.GhostDayMin10);
        Assert.Equal(GhostSyncPhase.NotStarted, state.GhostSync);
        Assert.Equal(0, fixture.Handler.Count);
    }

    private sealed class HistoryReadContext : SynchronizationContext
    {
        private readonly BlockingCollection<Action> _callbacks = new();

        public override void Post(SendOrPostCallback callback, object? state) =>
            _callbacks.Add(() => callback(state));

        public void Drain(HistoryPanelCoordinator coordinator)
        {
            // Maintenance can finish after the archive and schedule another page read.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var reads = typeof(HistoryPanelCoordinator)
                .GetFields(flags)
                .Where(field =>
                    field.FieldType.IsGenericType
                    && field.FieldType.GetGenericTypeDefinition() == typeof(LatestHistoryRead<>)
                )
                .Select(field => field.GetValue(coordinator)!)
                .ToArray();
            while (
                reads.Any(read => (bool)read.GetType().GetField("_running", flags)!.GetValue(read)!)
            )
            {
                if (!_callbacks.TryTake(out var callback, TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("History read did not finish.");
                callback();
            }
        }
    }

    [Fact]
    public async Task PushRegistrationControllerHandlesConflictReplaceDisableAndAccountSwitch()
    {
        var requests = new List<(HttpMethod Method, string Path, string Body)>();
        var conflictOnce = true;
        var version = 0;

        var handler = new RecordingAsyncHandler(async req =>
        {
            var body = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
            requests.Add((req.Method, req.RequestUri!.AbsolutePath, body));

            if (req.Method == HttpMethod.Delete && req.RequestUri.AbsolutePath == "/push/register")
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/push/register")
            {
                using var doc = JsonDocument.Parse(body);
                var replace =
                    doc.RootElement.TryGetProperty("replace", out var rep) && rep.GetBoolean();
                if (conflictOnce && !replace)
                {
                    conflictOnce = false;
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent(
                            """{"error":{"code":"push_device_conflict","message":"other device","retryable":false}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                version++;
                var exp = new DateTimeOffset(
                    2026,
                    9,
                    1,
                    0,
                    0,
                    0,
                    TimeSpan.Zero
                ).ToUnixTimeMilliseconds();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""{"generation":"gen_00000000000000000{{version}}","expires_at_ms":{{exp}},"registration_version":{{version}}}""",
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var session = TestModApiSessionFactory.Create(handler);
        var bridge = new FakeGhostPushBridge
        {
            IsAvailable = true,
            Permission = GhostPushPermissionState.Authorized,
            ApnsTokenHex = new string('a', 64),
        };
        var now = new DateTimeOffset(2026, 8, 2, 0, 0, 0, TimeSpan.Zero);
        var controller = new GhostPushRegistrationController(session, bridge, () => now);

        // 0. Generated installation IDs always start with alphanumeric (Server schema requirement).
        for (var i = 0; i < 500; i++)
        {
            var generated = GhostPushRegistrationController.GenerateInstallationId();
            Assert.True(char.IsLetterOrDigit(generated[0]));
            Assert.InRange(generated.Length, 16, 128);
        }

        // 1. 409 push_device_conflict surfaces ConflictRequiresReplace without storing credentials.
        var conflict = await controller.EnableOrRenewAsync(
            "100001",
            BppGameAuthSnapshot.ForSdk("tok-a"),
            replaceExisting: false,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.ConflictRequiresReplace, conflict.Outcome);
        Assert.Null(bridge.Stored);

        // 2. Explicit replace succeeds and persists credentials.
        var reg = await controller.EnableOrRenewAsync(
            "100001",
            BppGameAuthSnapshot.ForSdk("tok-a"),
            replaceExisting: true,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.Registered, reg.Outcome);
        Assert.NotNull(bridge.Stored);
        var firstInstallId = bridge.Stored!.InstallationId;

        // 3. Re-calling within validity skips network (AlreadyUpToDate).
        var countBefore = requests.Count;
        Assert.False(controller.NeedsRenewalOrTokenSync("100001"));
        var upToDate = await controller.EnableOrRenewAsync(
            "100001",
            BppGameAuthSnapshot.ForSdk("tok-a"),
            replaceExisting: false,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.AlreadyUpToDate, upToDate.Outcome);
        Assert.Equal(countBefore, requests.Count);

        // 3b. Token rotation triggers renewal detection and re-registration.
        bridge.ApnsTokenHex = new string('b', 64);
        Assert.True(controller.NeedsRenewalOrTokenSync("100001"));
        var rotated = await controller.EnableOrRenewAsync(
            "100001",
            BppGameAuthSnapshot.ForSdk("tok-a"),
            replaceExisting: false,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.Registered, rotated.Outcome);
        Assert.Equal(firstInstallId, bridge.Stored!.InstallationId);

        // 3c. Within 7-day renewal window triggers renewal detection.
        now = new DateTimeOffset(2026, 8, 26, 0, 0, 0, TimeSpan.Zero);
        Assert.True(controller.NeedsRenewalOrTokenSync("100001"));

        // 4. Switching to 100002 automatically revokes 100001 via device secret BEFORE registering 100002.
        var beforeSwitch = requests.Count;
        var switched = await controller.EnableOrRenewAsync(
            "100002",
            BppGameAuthSnapshot.ForSdk("tok-b"),
            replaceExisting: false,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.Registered, switched.Outcome);
        Assert.Equal("100002", bridge.Stored!.AccountId);
        Assert.Equal(HttpMethod.Delete, requests[beforeSwitch].Method);
        using (var delDoc = JsonDocument.Parse(requests[beforeSwitch].Body))
            Assert.Equal(
                firstInstallId,
                delDoc.RootElement.GetProperty("installation_id").GetString()
            );
        Assert.Equal(HttpMethod.Post, requests[beforeSwitch + 1].Method);

        // 5. Disable failing to clear local Keychain must NOT allow silent auto-resubscription.
        bridge.FailNextClear = true;
        var clearFailed = await controller.DisableAsync(CancellationToken.None);
        Assert.Equal(GhostPushRegistrationOutcome.Failed, clearFailed.Outcome);
        Assert.Equal("credential_clear_failed", clearFailed.ErrorCode);
        Assert.True(controller.HasPendingCredentialClear);
        Assert.False(controller.NeedsRenewalOrTokenSync("100002"));
        Assert.True(controller.TryFlushPendingCredentialClear());
        Assert.False(controller.HasPendingCredentialClear);
        Assert.Null(bridge.Stored);

        // 6. SaveStoredCredentials failure triggers compensating device-secret DELETE.
        bridge.FailNextSave = true;
        var beforeSaveFail = requests.Count;
        var saveFailed = await controller.EnableOrRenewAsync(
            "100002",
            BppGameAuthSnapshot.ForSdk("tok-b"),
            replaceExisting: false,
            CancellationToken.None
        );
        Assert.Equal(GhostPushRegistrationOutcome.Failed, saveFailed.Outcome);
        Assert.Equal("credential_store_failed", saveFailed.ErrorCode);
        Assert.Equal(HttpMethod.Post, requests[beforeSaveFail].Method);
        Assert.Equal(HttpMethod.Delete, requests[beforeSaveFail + 1].Method);
        Assert.Null(bridge.Stored);

        // 7. Explicit DisableAsync with verified game claim falls back when local credentials are absent.
        var beforeClaimDisable = requests.Count;
        var claimDisabled = await controller.DisableAsync(
            CancellationToken.None,
            "100002",
            BppGameAuthSnapshot.ForSdk("tok-b")
        );
        Assert.Equal(GhostPushRegistrationOutcome.Revoked, claimDisabled.Outcome);
        Assert.Equal(HttpMethod.Delete, requests[beforeClaimDisable].Method);
        using (var claimDoc = JsonDocument.Parse(requests[beforeClaimDisable].Body))
        {
            Assert.Equal("tok-b", claimDoc.RootElement.GetProperty("game_token").GetString());
            Assert.Equal("100002", claimDoc.RootElement.GetProperty("game_account_id").GetString());
        }
    }

    private static byte[] BuildSealedGhostBundle(
        string bundleId,
        string runId,
        string uploaderAccountId,
        string opponentAccountId,
        string battleId
    )
    {
        var payload = new RunPayloadV6
        {
            RunId = runId,
            PlayerAccountId = uploaderAccountId,
            ReplayableBattleIds = [battleId],
            Battles =
            [
                new RunBattleV6
                {
                    BattleId = battleId,
                    Facts = new BattleFactsV6
                    {
                        RecordedAtMs = 1_790_380_800_000,
                        CombatKind = "PVPCombat",
                        Day = 10,
                        Hour = 18,
                    },
                    Participants = new BattleParticipantsV6
                    {
                        Player = new BattleParticipantV6 { AccountId = uploaderAccountId },
                        Opponent = new BattleParticipantV6 { AccountId = opponentAccountId },
                    },
                    Snapshots = new BattleCardSnapshotsV6
                    {
                        CardSets =
                        [
                            .. new[]
                            {
                                "player_hand",
                                "player_skills",
                                "opponent_hand",
                                "opponent_skills",
                            }.Select(label => new BattleCardSetV6
                            {
                                Label = label,
                                Status = "Captured",
                            }),
                        ],
                    },
                    Replay = new BattleReplayV6
                    {
                        Version = 1,
                        SpawnMessageBytes = [1, 2, 3],
                        CombatMessageBytes = [4, 5, 6],
                        DespawnMessageBytes = [7, 8, 9],
                        PlayerUnlockedHandSockets = 0x1F8,
                        PlayerUnlockedStashSockets = 0x3FF,
                    },
                },
            ],
        };
        return BundleV6Codec
            .Build(
                new BundleBuildInputV6
                {
                    BundleId = bundleId,
                    RunId = payload.RunId,
                    PlayerAccountId = payload.PlayerAccountId,
                    CreatedAtMs = 1_790_380_800_000,
                    RunPayload = RunPayloadV6Codec.Encode(payload),
                    Battles =
                    [
                        new BundleBattleProjectionV6
                        {
                            BattleId = battleId,
                            RecordedAtMs = 1_790_380_800_000,
                            Day = 10,
                            Hour = 18,
                            CombatKind = "PVPCombat",
                            Result = "win",
                            WinnerCombatantId = "Player",
                            LoserCombatantId = "Opponent",
                            Player = new BundleCombatantProjectionV6
                            {
                                AccountId = uploaderAccountId,
                                DisplayName = "Challenger",
                            },
                            Opponent = new BundleCombatantProjectionV6
                            {
                                AccountId = opponentAccountId,
                            },
                        },
                    ],
                }
            )
            .Bytes;
    }

    [Fact]
    public async Task DeepLinkDefersWithoutClosingOrAckingWhenLiveStartRunOrRuntimeBlocksAtCommit()
    {
        var bundleBytes = BuildSealedGhostBundle(
            BundleId,
            "run-e2e-startrun-race",
            UploaderAccountId,
            LocalAccountId,
            RemoteBattleId
        );
        var cachedInGameRun = false;
        var liveStartRunOrTransitioning = false;
        var rawLobbyActive = true;
        var runtime = new FakeSavedReplayRuntime();
        var now = new DateTimeOffset(2026, 8, 2, 12, 0, 0, TimeSpan.Zero);
        var importedLocalIds = new List<string>();
        var panels = new OverlayPanelHost(() => false);
        using var history = panels.Register(
            new OverlayPanelRegistration(
                "history",
                () => true,
                _ => runtime.Events.Add("close"),
                (_, _) => { }
            )
            {
                SceneChangeClose = SceneChangeClosePolicy.OnlyWhenInCombat,
            }
        );
        Assert.Equal(OverlayRequestOutcome.Executed, history.RequestOpen());

        var resolveHit = 0;
        var downloadHit = 0;
        using var fixture = new GhostFixture(
            request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.sr.sig","account_id":"{{LocalAccountId}}","expires_at_ms":{{exp}}}"""
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
                    resolveHit++;
                    // Second attempt: player starts spectating / another replay while resolve is in flight
                    // (after pre-check passed, before commit runs).
                    if (resolveHit == 2)
                        runtime.CanReplay = false;
                    var exp = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""
                            {
                              "battle": {
                                "battle_id": "{{RemoteBattleId}}",
                                "bundle_id": "{{BundleId}}",
                                "recorded_at_ms": 1790380800000,
                                "day": 10,
                                "hour": 18,
                                "result": "win",
                                "winner_combatant_id": "Player",
                                "is_final_battle": false,
                                "player": {"account_id":"{{UploaderAccountId}}","display_name":"Challenger"},
                                "opponent": {"account_id":"{{LocalAccountId}}"},
                                "download_url": "https://r2.example/startrun.bundle",
                                "download_expires_at_ms": {{exp}}
                              }
                            }
                            """
                        ),
                    };
                }
                if (request.RequestUri.Host == "r2.example")
                {
                    downloadHit++;
                    // Player clicked Continue while the bundle was downloading: cached RunContext is
                    // still false and MainMenuScene is still active, but live AppState entered
                    // StartRunAppState / SceneLoader.IsTransitioning became true.
                    if (downloadHit == 1)
                        liveStartRunOrTransitioning = true;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            () => LocalAccountId,
            () => new BppGameAuthSnapshot("game-tok", "Steam", "Paid")
        );

        var controller = new GhostDeepLinkReplayController(
            fixture.Service,
            () => runtime,
            Path.Combine(fixture.Root, "CombatReplays"),
            () =>
                new GhostDeepLinkReadiness(
                    IsInGameRun: cachedInGameRun || liveStartRunOrTransitioning,
                    IsLobbyActive: rawLobbyActive && !liveStartRunOrTransitioning,
                    HasSavedReplaySession: false,
                    IsFullRunReplayActive: false,
                    AccountId: LocalAccountId
                ),
            () => now,
            importedLocalIds.Add,
            panels.CloseOpenPanel
        );
        controller.EnqueueLocator(ValidLocator);

        // 1. Live StartRun / SceneLoader transition mid-download aborts non-terminally without closing
        //    the open panel, mutating imported selection, or ACKing/clearing the tap.
        var abortedByLiveProbe = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.AbortedUnsafeAtCommit, abortedByLiveProbe.Outcome);
        Assert.False(abortedByLiveProbe.IsTerminal);
        Assert.True(controller.HasPendingLocator);
        Assert.True(history.IsVisible);
        Assert.Empty(runtime.Events);
        Assert.Empty(runtime.LaunchedBattleIds);
        Assert.Empty(importedLocalIds);

        // 2. Runtime CanReplaySavedCombats flipping to false mid-download also aborts at commit
        //    non-terminally without closing panels, mutating History selection, or ACKing the tap.
        liveStartRunOrTransitioning = false;
        var abortedByRuntimeAtCommit = await controller.TryProcessPendingAsync(
            CancellationToken.None
        );
        Assert.Equal(GhostDeepLinkOutcome.AbortedUnsafeAtCommit, abortedByRuntimeAtCommit.Outcome);
        Assert.False(abortedByRuntimeAtCommit.IsTerminal);
        Assert.True(controller.HasPendingLocator);
        Assert.True(history.IsVisible);
        Assert.Empty(runtime.Events);
        Assert.Empty(importedLocalIds);

        // 3. Once back in a stable lobby with replay allowed, the deferred tap launches exactly once.
        runtime.CanReplay = true;
        var launched = await controller.TryProcessPendingAsync(CancellationToken.None);
        Assert.Equal(GhostDeepLinkOutcome.Launched, launched.Outcome);
        Assert.True(launched.IsTerminal);
        Assert.False(controller.HasPendingLocator);
        Assert.False(history.IsVisible);
        Assert.Equal(["close", "launch"], runtime.Events);
        Assert.Single(runtime.LaunchedBattleIds);
        Assert.Single(importedLocalIds);
    }

    private sealed class FakeSavedReplayRuntime : ISavedReplayRuntime
    {
        public List<string> LaunchedBattleIds { get; } = [];
        public CombatReplayPlaybackSource LastSource { get; private set; }
        public bool HasSavedReplaySession => false;
        public bool CanReplay { get; set; } = true;

        public bool CanReplaySavedCombats(out string reason)
        {
            reason = CanReplay ? string.Empty : "busy";
            return CanReplay;
        }

        public bool CanReplaySavedBattle(string battleId, out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public Task<bool> ReplaySavedAsync(
            string battleId,
            bool recordVideo,
            CancellationToken cancellationToken,
            Func<bool>? canCommit = null
        ) => Task.FromResult(false);

        public List<string> Events { get; } = new();

        public bool ReplayLoadedBattle(
            PvpBattleManifest battleManifest,
            PvpReplayPayload payload,
            bool recordVideo,
            CombatReplayPlaybackSource source
        )
        {
            Events.Add("launch");
            LaunchedBattleIds.Add(payload.BattleId);
            LastSource = source;
            return true;
        }

        public SavedBattleLoadOutcome TryLoadSavedBattle(
            string battleId,
            out PvpBattleManifest? manifest,
            out PvpReplayPayload? payload
        )
        {
            manifest = null;
            payload = null;
            return SavedBattleLoadOutcome.Missing;
        }

        public IDisposable AcquirePayloadMaintenance() => NoopDisposable.Instance;

        private sealed class NoopDisposable : IDisposable
        {
            public static NoopDisposable Instance { get; } = new();

            public void Dispose() { }
        }
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("token")]
    [InlineData("account")]
    public async Task BackgroundConflictWaitsForReplacementOrIdentityChange(string change)
    {
        using var push = new PushFixture();
        push.Bridge.Stored = new(
            "install_1234567890123456",
            "gen_000000000000000001",
            "old-secret",
            "100001",
            "previous-hash",
            123456789,
            7
        );
        push.Response = Task.FromResult(PushFixture.Conflict());
        Assert.Equal(
            GhostPushRegistrationOutcome.ConflictRequiresReplace,
            (await push.Tick())?.Outcome
        );
        push.Now = 65;
        Assert.Null(await push.Tick());
        push.Now = 302;
        Assert.Null(await push.Tick());
        Assert.Single(push.Requests);
        Assert.NotNull(push.Bridge.Stored);

        if (change == "replace")
            Assert.True(push.Scheduler.RequestEnable(true));
        else if (change == "token")
            push.Bridge.ApnsTokenHex = new string('b', 64);
        else
        {
            push.Controller.ObserveAccount("100002");
            push.Controller.ObserveAccount("100001");
        }
        push.Response = Task.FromResult(PushFixture.Success());
        Assert.Equal(GhostPushRegistrationOutcome.Registered, (await push.Tick())?.Outcome);
        Assert.Equal(2, push.Requests.Count);
        Assert.Equal(change == "replace", push.Requests[1].Replace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InFlightEnablePreservesLaterReplaceOrDisable(bool replace)
    {
        using var push = new PushFixture();
        var response = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        push.Response = response.Task;
        Assert.True(push.Scheduler.RequestEnable(false));
        var first = push.Tick();
        await push.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(replace ? push.Scheduler.RequestEnable(true) : push.Scheduler.RequestDisable());
        Assert.Null(await push.Tick());
        response.SetResult(replace ? PushFixture.Conflict() : PushFixture.Success());
        await first;
        push.Response = Task.FromResult(PushFixture.Success());
        var second = await push.Tick();
        Assert.Equal(
            replace
                ? GhostPushRegistrationOutcome.Registered
                : GhostPushRegistrationOutcome.Revoked,
            second?.Outcome
        );
        Assert.Equal((HttpMethod.Post, false), push.Requests[0]);
        Assert.Equal((replace ? HttpMethod.Post : HttpMethod.Delete, replace), push.Requests[1]);
        Assert.Equal(replace, push.Bridge.Stored != null);
        Assert.Null(await push.Tick());
        Assert.Equal(2, push.Requests.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PermissionAndTokenWaitIsPassiveAndBounded(bool timeout, bool missingToken)
    {
        using var push = new PushFixture();
        push.Bridge.Permission = GhostPushPermissionState.Unknown;
        Assert.True(push.Scheduler.RequestEnable(false));
        for (var i = 0; i < 29; i++)
        {
            push.Now = i * 2;
            if (missingToken && i == 4)
            {
                push.Bridge.Permission = GhostPushPermissionState.Authorized;
                push.Bridge.ApnsTokenHex = null;
            }
            Assert.Equal(
                missingToken && i >= 4
                    ? GhostPushRegistrationOutcome.TokenUnavailable
                    : GhostPushRegistrationOutcome.AwaitingPermission,
                (await push.Tick())?.Outcome
            );
        }
        Assert.Empty(push.Requests);
        Assert.Equal(1, push.Bridge.Prompts);
        if (!missingToken)
            Assert.Equal(0, push.Bridge.TokenReads);
        push.Bridge.Permission = GhostPushPermissionState.Authorized;
        push.Bridge.ApnsTokenHex = new string('c', 64);
        push.Now = timeout ? 75 : 59;
        if (timeout)
        {
            Assert.Null(await push.Tick());
            Assert.Empty(push.Requests);
            Assert.True(push.Scheduler.RequestEnable(false));
        }

        Assert.Equal(GhostPushRegistrationOutcome.Registered, (await push.Tick())?.Outcome);
        Assert.Single(push.Requests);
        Assert.Equal(1, push.Bridge.Prompts);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4097)]
    [InlineData(0)]
    public void KeychainCachesOnlyDefinitiveReads(int written)
    {
        var cache = new BazaarPlusPlus.Host.Ios.IosPushCredentialCache();
        var bytes = new byte[4096];
        Assert.Null(cache.ApplyRead(bytes, written));
        Assert.Equal(written == 0, cache.Loaded);
        if (!cache.Loaded)
        {
            var count = Encoding.UTF8.GetBytes(
                """{"installation_id":"install-77","generation":"generation-3","revoke_secret":"secret-42","account_id":"100009","apns_token_hash":"hash-12","expires_at_ms":1788999999123,"registration_version":17}""",
                bytes
            );
            Assert.Equal("100009", cache.ApplyRead(bytes, count)?.AccountId);
            Assert.True(cache.Loaded);
            Assert.Equal("secret-42", cache.Value?.RevokeSecret);
        }
    }

    [Fact]
    public void UploadAuthCacheDiscardsOldAccountResultsAndBackoff()
    {
        var cache = new UploadGhostSessionCache();
        cache.ObserveAccount("alpha");
        cache.Store("alpha", "bppg1.alpha", 800_000);
        Assert.False(cache.ShouldExchange("alpha", 499_999, out var token));
        Assert.Equal("bppg1.alpha", token);
        Assert.True(cache.ShouldExchange("alpha", 500_000, out var expired));
        Assert.Null(expired);
        cache.Fail("alpha", 501_001);
        Assert.False(cache.ShouldExchange("alpha", 561_000, out var failed));
        Assert.Null(failed);
        Assert.True(cache.ShouldExchange("alpha", 561_001, out _));
        cache.ObserveAccount("beta");
        cache.Store("alpha", "bppg1.stale", 999_000);
        cache.Fail("alpha", 570_000);
        Assert.True(cache.ShouldExchange("beta", 570_002, out var other));
        Assert.Null(other);
        cache.ObserveAccount("alpha");
        Assert.True(cache.ShouldExchange("alpha", 570_003, out _));
    }

    [Fact]
    public async Task PushToggleReplacesOnlyAfterAnAccountConflict()
    {
        using var push = new PushFixture();
        var scheduler = push.Scheduler;
        GhostPushUiState State() => scheduler.ReadUiState("100001");
        push.Bridge.IsAvailable = false;
        Assert.Equal(GhostPushUiState.Unavailable, State());
        push.Bridge.IsAvailable = true;
        Assert.Equal(GhostPushUiState.SignInRequired, scheduler.ReadUiState(null));
        Assert.Equal(GhostPushUiState.Disabled, State());
        push.Bridge.Permission = GhostPushPermissionState.Denied;
        Assert.Equal(GhostPushUiState.PermissionDenied, State());
        push.Bridge.Permission = GhostPushPermissionState.Authorized;
        push.Response = Task.FromResult(PushFixture.Conflict());
        Assert.True(scheduler.Toggle(true, "100001"));
        Assert.Equal(GhostPushUiState.Enabling, State());
        await push.Tick();
        Assert.False(push.Requests.Single().Replace);
        Assert.Equal(GhostPushUiState.ConflictOtherDevice, State());
        Assert.Equal(GhostPushUiState.Disabled, scheduler.ReadUiState("100099"));
        push.Response = Task.FromResult(PushFixture.Success());
        Assert.True(scheduler.Toggle(true, "100001"));
        await push.Tick();
        Assert.True(push.Requests.Last().Replace);
        Assert.Equal(GhostPushUiState.Enabled, State());
        Assert.Equal(GhostPushUiState.Disabled, scheduler.ReadUiState("100099"));
        var grant = push.Bridge.Stored!;
        push.Bridge.Stored = grant with { ExpiresAtMs = 1780000000000 };
        Assert.Equal(GhostPushUiState.Disabled, State());
        push.Bridge.Stored = grant;
        var revoked = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        push.RevokeResponse = revoked.Task;
        Assert.True(scheduler.Toggle(false, "100001"));
        Assert.Equal(GhostPushUiState.Disabling, State());
        var disabling = push.Tick();
        Assert.False(disabling.IsCompleted);
        Assert.Equal(GhostPushUiState.Disabling, State());
        revoked.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        await disabling;
        Assert.Equal(GhostPushUiState.Disabled, State());
    }

    private sealed class PushFixture : IDisposable
    {
        public readonly FakeGhostPushBridge Bridge = new()
        {
            IsAvailable = true,
            Permission = GhostPushPermissionState.Authorized,
            ApnsTokenHex = new string('d', 64),
        };
        public readonly List<(HttpMethod Method, bool Replace)> Requests = new();
        public readonly TaskCompletionSource Started = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        public Task<HttpResponseMessage>? RevokeResponse;
        public Task<HttpResponseMessage> Response = Task.FromResult(Success());
        public float Now;
        private readonly ModApiSession _session;
        public readonly GhostPushRegistrationController Controller;
        public readonly GhostPushRegistrationScheduler Scheduler;

        public PushFixture()
        {
            _session = TestModApiSessionFactory.Create(
                new RecordingAsyncHandler(async req =>
                {
                    using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
                    Requests.Add(
                        (
                            req.Method,
                            doc.RootElement.TryGetProperty("replace", out var value)
                                && value.GetBoolean()
                        )
                    );
                    Started.TrySetResult();
                    return req.Method == HttpMethod.Delete
                        ? RevokeResponse == null
                            ? new HttpResponseMessage(HttpStatusCode.NoContent)
                            : await RevokeResponse
                        : await Response;
                })
            );
            Controller = new(
                _session,
                Bridge,
                () => DateTimeOffset.FromUnixTimeMilliseconds(1780000000000)
            );
            Scheduler = new(
                Controller,
                Bridge,
                () => Now,
                () => BppGameAuthSnapshot.ForSdk("tok-7")
            );
        }

        public ValueTask<GhostPushRegistrationResult?> Tick() =>
            Scheduler.TickAsync("100001", CancellationToken.None);

        public void Dispose() => _session.Dispose();

        public static HttpResponseMessage Conflict() =>
            new(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    """{"error":{"code":"push_device_conflict","message":"other device","retryable":false}}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            };

        public static HttpResponseMessage Success() =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"generation":"gen_000000000000000007","expires_at_ms":1893456000000,"registration_version":13}""",
                    Encoding.UTF8,
                    "application/json"
                ),
            };
    }

    private sealed class FakeGhostPushBridge : IGhostPushPlatformBridge
    {
        public bool IsAvailable { get; set; }
        public GhostPushPermissionState Permission { get; set; }
        public string? ApnsTokenHex { get; set; }
        public string? PendingLocator { get; set; }
        public GhostPushStoredCredentials? Stored { get; set; }
        public bool FailNextSave { get; set; }
        public bool FailNextClear { get; set; }

        public GhostPushPermissionState GetPermissionState() => Permission;

        public int Prompts,
            TokenReads;

        public void RequestPermissionAndRegister() => Prompts++;

        public string? TryGetApnsTokenHex()
        {
            TokenReads++;
            return ApnsTokenHex;
        }

        public string? TryDequeuePendingLocator()
        {
            var value = PendingLocator;
            PendingLocator = null;
            return value;
        }

        public GhostPushStoredCredentials? LoadStoredCredentials() => Stored;

        public bool SaveStoredCredentials(GhostPushStoredCredentials credentials)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                return false;
            }
            Stored = credentials;
            return true;
        }

        public bool ClearStoredCredentials()
        {
            if (FailNextClear)
            {
                FailNextClear = false;
                return false;
            }
            Stored = null;
            return true;
        }
    }

    private sealed class RecordingAsyncHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> respond
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => respond(request);
    }

    private readonly record struct LoopbackResponse(int StatusCode, string ContentType, byte[] Body)
    {
        public static LoopbackResponse Json(int statusCode, string json) =>
            new(statusCode, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));

        public static LoopbackResponse Binary(int statusCode, byte[] bytes) =>
            new(statusCode, "application/octet-stream", bytes);
    }

    private sealed class LoopbackModApiServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public LoopbackModApiServer(Func<HttpListenerContext, string, LoopbackResponse> handler)
        {
            var port = ReservePort();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add($"{BaseUrl}/");
            _listener.Start();
            _loop = Task.Run(() => ServeAsync(handler, _cts.Token));
        }

        public string BaseUrl { get; }

        private async Task ServeAsync(
            Func<HttpListenerContext, string, LoopbackResponse> handler,
            CancellationToken ct
        )
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                try
                {
                    string body;
                    using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                        body = await reader.ReadToEndAsync().ConfigureAwait(false);
                    var reply = handler(ctx, body);
                    ctx.Response.StatusCode = reply.StatusCode;
                    ctx.Response.ContentType = reply.ContentType;
                    ctx.Response.ContentLength64 = reply.Body.Length;
                    await ctx
                        .Response.OutputStream.WriteAsync(reply.Body, ct)
                        .ConfigureAwait(false);
                    ctx.Response.Close();
                }
                catch
                {
                    try
                    {
                        ctx.Response.StatusCode = 500;
                        ctx.Response.Close();
                    }
                    catch { }
                }
            }
        }

        private static int ReservePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch { }
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(2));
            }
            catch { }
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task DeepLinkLaunchesAndVerifiesRealCorpusMessagePackPayload()
    {
        var dirCursor = new DirectoryInfo(AppContext.BaseDirectory);
        string? corpusDir = null;
        while (dirCursor != null)
        {
            var candidate = Path.Combine(
                dirCursor.FullName,
                "tests",
                "CombatImpact.CorpusExport",
                "corpus"
            );
            if (Directory.Exists(candidate))
            {
                corpusDir = candidate;
                break;
            }
            dirCursor = dirCursor.Parent;
        }
        Assert.NotNull(corpusDir);

        var corpusStore = new CombatReplayPayloadStore(corpusDir!);
        var loaded = corpusStore.LoadDetailed("ghost-concert-hall-tempo-20260907");
        Assert.Equal(
            BazaarPlusPlus.Infrastructure.FileBackedPayloadLoadStatus.Loaded,
            loaded.Status
        );
        Assert.NotNull(loaded.Payload);

        var realPayload = loaded.Payload!;
        var strictEvidence = new StrictMessagePackEvidence();
        strictEvidence.VerifyReplay(realPayload);

        const string localAccount = "900077";
        const string challengerAccount = "800088";
        const string bundleId = "01J00000000000000000009977";
        const string remoteBattleId = "battle-real-mpack-01";
        const string locator = "locRealMpack0123456789";

        var runPayload = new RunPayloadV6
        {
            RunId = "run-real-mpack-01",
            PlayerAccountId = challengerAccount,
            ReplayableBattleIds = [remoteBattleId],
            Battles =
            [
                new RunBattleV6
                {
                    BattleId = remoteBattleId,
                    Facts = new BattleFactsV6
                    {
                        RecordedAtMs = 1_790_380_800_000,
                        CombatKind = "PVPCombat",
                        Day = 10,
                        Hour = 18,
                    },
                    Participants = new BattleParticipantsV6
                    {
                        Player = new BattleParticipantV6 { AccountId = challengerAccount },
                        Opponent = new BattleParticipantV6 { AccountId = localAccount },
                    },
                    Snapshots = new BattleCardSnapshotsV6
                    {
                        CardSets =
                        [
                            .. new[]
                            {
                                "player_hand",
                                "player_skills",
                                "opponent_hand",
                                "opponent_skills",
                            }.Select(label => new BattleCardSetV6
                            {
                                Label = label,
                                Status = "Captured",
                            }),
                        ],
                    },
                    Replay = new BattleReplayV6
                    {
                        Version = realPayload.Version,
                        SpawnMessageBytes = realPayload.SpawnMessageBytes,
                        CombatMessageBytes = realPayload.CombatMessageBytes,
                        DespawnMessageBytes = realPayload.DespawnMessageBytes,
                        PlayerUnlockedHandSockets = 0x1F8,
                        PlayerUnlockedStashSockets = 0x3FF,
                    },
                },
            ],
        };
        var bundleBytes = BundleV6Codec
            .Build(
                new BundleBuildInputV6
                {
                    BundleId = bundleId,
                    RunId = runPayload.RunId,
                    PlayerAccountId = runPayload.PlayerAccountId,
                    CreatedAtMs = 1_790_380_800_000,
                    RunPayload = RunPayloadV6Codec.Encode(runPayload),
                    Battles =
                    [
                        new BundleBattleProjectionV6
                        {
                            BattleId = remoteBattleId,
                            RecordedAtMs = 1_790_380_800_000,
                            Day = 10,
                            Hour = 18,
                            CombatKind = "PVPCombat",
                            Result = "win",
                            WinnerCombatantId = "Player",
                            LoserCombatantId = "Opponent",
                            Player = new BundleCombatantProjectionV6
                            {
                                AccountId = challengerAccount,
                                DisplayName = "Challenger",
                            },
                            Opponent = new BundleCombatantProjectionV6 { AccountId = localAccount },
                        },
                    ],
                }
            )
            .Bytes;

        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-real-mpack-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var replayDir = Path.Combine(tempDir, "replays");
            var now = DateTimeOffset.UtcNow;

            using var server = new LoopbackModApiServer(
                (ctx, _) =>
                {
                    var path = ctx.Request.Url!.AbsolutePath;
                    if (path == "/ghost-battles/session")
                    {
                        var exp = now.AddHours(1).ToUnixTimeMilliseconds();
                        return LoopbackResponse.Json(
                            200,
                            $$"""{"session_token":"bppg1.real.sig","account_id":"{{localAccount}}","expires_at_ms":{{exp}}}"""
                        );
                    }
                    if (path == "/ghost-battles/resolve")
                    {
                        var exp = now.AddMinutes(15).ToUnixTimeMilliseconds();
                        var dl =
                            $"{ctx.Request.Url.Scheme}://{ctx.Request.Url.Authority}/r2/real.bundle";
                        return LoopbackResponse.Json(
                            200,
                            $$"""
                            {
                              "battle": {
                                "battle_id": "{{remoteBattleId}}",
                                "bundle_id": "{{bundleId}}",
                                "recorded_at_ms": 1790380800000,
                                "day": 10,
                                "hour": 18,
                                "result": "win",
                                "winner_combatant_id": "Player",
                                "is_final_battle": false,
                                "player": {"account_id":"{{challengerAccount}}","display_name":"Challenger"},
                                "opponent": {"account_id":"{{localAccount}}"},
                                "download_url": "{{dl}}",
                                "download_expires_at_ms": {{exp}}
                              }
                            }
                            """
                        );
                    }
                    if (path == "/r2/real.bundle")
                        return LoopbackResponse.Binary(200, bundleBytes);
                    return LoopbackResponse.Json(404, """{"error":{"code":"not_found"}}""");
                }
            );

            using var modSession = ModApiSession.TryCreate(
                server.BaseUrl,
                "6.9.2",
                "android",
                "OnlineClient",
                TimeSpan.FromSeconds(5)
            )!;
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () => localAccount,
                strictEvidence,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("sdk-token")
            );
            var runtime = new CapturingReplayRuntime();
            var controller = new GhostDeepLinkReplayController(
                sync,
                () => runtime,
                replayDir,
                () =>
                    new GhostDeepLinkReadiness(
                        IsInGameRun: false,
                        IsLobbyActive: true,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: localAccount
                    )
            );

            Assert.True(controller.EnqueueLocator(locator));
            var outcome = await controller.TryProcessPendingAsync(CancellationToken.None);
            Assert.Equal(GhostDeepLinkOutcome.Launched, outcome.Outcome);
            Assert.NotNull(runtime.LastPayload);
            Assert.Equal(realPayload.SpawnMessageBytes, runtime.LastPayload!.SpawnMessageBytes);
            Assert.Equal(realPayload.CombatMessageBytes, runtime.LastPayload.CombatMessageBytes);
            Assert.Equal(realPayload.DespawnMessageBytes, runtime.LastPayload.DespawnMessageBytes);
            Assert.True(strictEvidence.VerifiedCount >= 1);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch { }
        }
    }

    private sealed class StrictMessagePackEvidence
        : BazaarPlusPlus.Game.BundlePipeline.IPvpBattleEvidenceBinding
    {
        public int VerifiedCount { get; private set; }

        public int CardEnumValue(
            BazaarPlusPlus.Game.BundlePipeline.PvpCardEnum kind,
            string name
        ) => FakePvpBattleEvidence.Instance.CardEnumValue(kind, name);

        public bool TryCardEnumName(
            BazaarPlusPlus.Game.BundlePipeline.PvpCardEnum kind,
            int value,
            out string name
        ) => FakePvpBattleEvidence.Instance.TryCardEnumName(kind, value, out name);

        public void VerifyReplay(PvpReplayPayload payload)
        {
            VerifyOne(payload.SpawnMessageBytes, "spawn");
            VerifyOne(payload.CombatMessageBytes, "combat");
            VerifyOne(payload.DespawnMessageBytes, "despawn");
            VerifiedCount++;
        }

        private static void VerifyOne(byte[] bytes, string part)
        {
            Assert.NotNull(bytes);
            Assert.True(bytes.Length > 16, $"Expected real MessagePack bytes for {part}");
            var reader = new MessagePack.MessagePackReader(
                new System.Buffers.ReadOnlySequence<byte>(bytes)
            );
            reader.Skip();
            Assert.True(reader.End, $"Trailing bytes found in {part}");
        }
    }

    private sealed class CapturingReplayRuntime : ISavedReplayRuntime
    {
        public PvpReplayPayload? LastPayload { get; private set; }
        public bool HasSavedReplaySession => false;
        public bool HoldsPayloadLease => false;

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
            CancellationToken cancellationToken,
            Func<bool>? canCommit = null
        ) => Task.FromResult(false);

        public bool ReplayLoadedBattle(
            PvpBattleManifest battleManifest,
            PvpReplayPayload payload,
            bool recordVideo,
            CombatReplayPlaybackSource source
        )
        {
            LastPayload = payload;
            return true;
        }

        public SavedBattleLoadOutcome TryLoadSavedBattle(
            string battleId,
            out PvpBattleManifest? manifest,
            out PvpReplayPayload? payload
        )
        {
            manifest = null;
            payload = null;
            return SavedBattleLoadOutcome.Missing;
        }

        public IDisposable AcquirePayloadMaintenance() => new DummyLease();

        private sealed class DummyLease : IDisposable
        {
            public void Dispose() { }
        }
    }
}
