#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.ModApi.Clients;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class GhostBattleSyncTests
{
    // Use the server-owned discovery fixture to keep its recorder perspective under contract.
    [Fact]
    public async Task DiscoveryImportsServerGhostSummaryContract()
    {
        string contract;
        using (
            var stream =
                Assembly
                    .GetExecutingAssembly()
                    .GetManifestResourceStream("GhostBattleSync.Tests.ghost-summary.response.json")
                ?? throw new InvalidOperationException(
                    "The server Ghost summary contract is missing."
                )
        )
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            contract = reader.ReadToEnd();

        Uri? observed = null;
        using (
            var fixture = new GhostFixture(request =>
            {
                observed = request.RequestUri;
                return JsonResponse(contract);
            })
        )
        {
            var synced = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
            Assert(synced.Succeeded, "The server Ghost summary contract must import.");
            Assert(
                observed?.AbsolutePath == "/ghost-battles",
                "Discovery route must be /ghost-battles."
            );

            using var document = JsonDocument.Parse(contract);
            var battle = document.RootElement.GetProperty("battles")[0];
            var player = battle.GetProperty("player");
            var opponent = battle.GetProperty("opponent");
            using var connection = new SqliteConnection(
                $"Data Source={Path.Combine(fixture.Root, "runs.sqlite3")}"
            );
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT remote_battle_id, bundle_id, recorded_at_ms, uploader_account_id, local_player_account_id, player_account_id, player_hero, player_rank, player_rating, opponent_account_id, opponent_hero FROM battles WHERE source = 'GHOST';";
            using var row = command.ExecuteReader();
            Assert(row.Read(), "Discovery must import the contract battle.");
            Assert(row.GetString(0) == battle.GetProperty("battle_id").GetString(), "battle_id");
            Assert(row.GetString(1) == battle.GetProperty("bundle_id").GetString(), "bundle_id");
            Assert(
                row.GetInt64(2) == battle.GetProperty("recorded_at_ms").GetInt64(),
                "recorded_at_ms"
            );
            Assert(
                row.GetString(5) == player.GetProperty("account_id").GetString()
                    && row.GetString(6) == player.GetProperty("hero_name").GetString()
                    && row.GetString(7) == player.GetProperty("rank").GetString()
                    && row.GetInt32(8) == player.GetProperty("rating").GetInt32(),
                "The contract player must import account, hero, rank, and rating."
            );
            Assert(
                row.GetString(9) == opponent.GetProperty("account_id").GetString()
                    && row.GetString(10) == opponent.GetProperty("hero_name").GetString(),
                "The contract opponent must import account and hero."
            );
            Assert(
                row.GetString(3) == row.GetString(5) && row.GetString(4) == row.GetString(9),
                "The uploader stays the row player and the local account stays its opponent."
            );
            Assert(!row.Read(), "The contract carries exactly one battle.");
        }

        var clamp = new RecordingHandler(request =>
        {
            observed = request.RequestUri;
            return JsonResponse("{\"battles\":[]}");
        });
        using (var session = TestModApiSessionFactory.Create(clamp))
            await session.QueryGhostBattlesAgainstMeAsync(
                "account-local",
                999,
                CancellationToken.None
            );
        Assert(
            observed?.Query.Contains("limit=200", StringComparison.Ordinal) == true,
            "Discovery limit must clamp to 200."
        );

        var overLimit = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1]),
            };
            response.Content.Headers.ContentLength = 8_388_608;
            return response;
        });
        using var downloadSession = TestModApiSessionFactory.Create(overLimit);
        var tooLarge = await downloadSession.DownloadGhostBundleAsync(
            "https://r2.example/large",
            CancellationToken.None
        );
        Assert(
            !tooLarge.Succeeded && tooLarge.Error == "bundle_too_large",
            "Content-Length must be bounded before reading."
        );
    }

    [Fact]
    public async Task RetryAfterStartsCooldown()
    {
        using var fixture = new GhostFixture(request =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    "{\"error\":{\"code\":\"rate_limited\",\"message\":\"private\",\"retryable\":true}}"
                ),
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return response;
        });
        var first = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        var second = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(
            !first.Succeeded && !second.Succeeded,
            "Rate-limited discovery must fail without throwing."
        );
        Assert(
            fixture.Handler.Count == 1,
            "Retry-After cooldown must suppress the second HTTP query."
        );
    }

    [Fact]
    public async Task SuccessfulDiscoveryStaysFreshPerAccount()
    {
        var account = "account-local";
        using var fixture = new GhostFixture(_ => JsonResponse("{\"battles\":[]}"), () => account);
        var first = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        var second = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(
            first.Succeeded && first.ReasonCode == HistoryPanelGhostSyncReasonCode.Completed,
            "The first discovery must query and complete."
        );
        Assert(
            second.Succeeded
                && second.ReasonCode == HistoryPanelGhostSyncReasonCode.UpToDate
                && fixture.Handler.Count == 1,
            "A second discovery within the TTL must succeed as up to date without a request."
        );

        account = "account-other";
        var other = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(
            other.ReasonCode == HistoryPanelGhostSyncReasonCode.Completed
                && fixture.Handler.Count == 2,
            "Another account's discovery must still query."
        );
    }

    [Fact]
    public async Task FreshDiscoverySurvivesDownloadCooldown()
    {
        var account = "account-local";
        var requests = 0;
        using var fixture = new GhostFixture(
            _ =>
            {
                if (++requests == 1)
                    return JsonResponse(
                        BattlePage(
                            "expired-url",
                            "bundle",
                            "https://r2.example/expired",
                            DateTimeOffset.UtcNow.AddMinutes(-1),
                            "account-uploader",
                            account
                        )
                    );
                var response = new HttpResponseMessage((HttpStatusCode)429)
                {
                    Content = new StringContent(
                        "{\"error\":{\"code\":\"rate_limited\",\"retryable\":true}}"
                    ),
                };
                response.Headers.RetryAfter = new RetryConditionHeaderValue(
                    TimeSpan.FromSeconds(60)
                );
                return response;
            },
            () => account
        );
        var first = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(first.Succeeded && first.ImportedCount == 1, "Initial discovery imports a battle.");
        var localId = fixture
            .Repository.ListGhostBattles(
                account,
                HistoryPanelDataService.RecorderOutcome(GhostBattleFilter.All),
                false,
                new()
            )
            .Rows.Single()
            .BattleId;
        var download = await fixture.Service.DownloadReplayAsync(
            localId,
            Path.Combine(fixture.Root, "CombatReplays"),
            CancellationToken.None
        );
        Assert(
            !download.Succeeded && fixture.Handler.Count == 2,
            "The expired URL refresh must receive the second request's 429."
        );
        var fresh = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(
            fresh.Succeeded && fresh.ReasonCode == HistoryPanelGhostSyncReasonCode.UpToDate,
            "Download cooldown must not reject a fresh discovery that needs no network."
        );
        Assert(
            fixture.Handler.Count == 2,
            "Fresh discovery must not send a request during cooldown."
        );
        account = "account-other";
        var cold = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(
            !cold.Succeeded
                && cold.Error == "ghost_sync_rate_limited"
                && fixture.Handler.Count == 2,
            "An account without fresh discovery must still respect the cooldown."
        );
    }

    [Fact]
    public async Task GhostSessionExchangesOnceCachesAndRetriesOnUnauthorized()
    {
        var sessionRequests = 0;
        var discoveryAuths = new List<string?>();
        var account = "account-local";
        var rejectFirstDiscovery = true;

        using var fixture = new GhostFixture(
            request =>
            {
                if (request.RequestUri?.AbsolutePath == "/ghost-battles/session")
                {
                    sessionRequests++;
                    var token = $"bppg1.token-{sessionRequests}.sig";
                    var expiresMs = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeMilliseconds();
                    return JsonResponse(
                        $$"""{"session_token":"{{token}}","account_id":"{{account}}","expires_at_ms":{{expiresMs}}}"""
                    );
                }

                if (request.RequestUri?.AbsolutePath != "/ghost-battles")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                discoveryAuths.Add(request.Headers.Authorization?.ToString());
                if (rejectFirstDiscovery && discoveryAuths.Count == 2)
                {
                    rejectFirstDiscovery = false;
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent(
                            """{"error":{"code":"unauthorized","message":"expired","retryable":false}}"""
                        ),
                    };
                }

                return JsonResponse("""{"battles":[]}""");
            },
            () => account,
            () => new BppGameAuthSnapshot("game-tok", "Steam", "Paid")
        );

        var first = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(first.Succeeded, "First authenticated sync must succeed.");
        Assert(sessionRequests == 1, "Initial sync must exchange one Ghost session.");
        Assert(
            discoveryAuths.Count == 1 && discoveryAuths[0] == "Bearer bppg1.token-1.sig",
            "Discovery must attach the exchanged Bearer token."
        );

        // Trigger a second discovery through an expired replay URL refresh so the cached session is reused,
        // rejected with 401, refreshed once, and retried with the new token.
        fixture.Repository.UpsertGhostBattles(
            account,
            [
                CreateImport(
                    "battle-retry",
                    "bundle-retry",
                    "https://r2.example/expired",
                    DateTimeOffset.UtcNow.AddMinutes(-1)
                ),
            ]
        );
        var localId = fixture
            .Repository.ListGhostBattles(
                account,
                HistoryPanelDataService.RecorderOutcome(GhostBattleFilter.All),
                false,
                new()
            )
            .Rows.Single()
            .BattleId;
        await fixture.Service.DownloadReplayAsync(
            localId,
            Path.Combine(fixture.Root, "CombatReplays"),
            CancellationToken.None
        );

        Assert(
            sessionRequests == 2,
            "401 on cached session must exchange exactly one replacement session."
        );
        Assert(
            discoveryAuths.Count == 3
                && discoveryAuths[1] == "Bearer bppg1.token-1.sig"
                && discoveryAuths[2] == "Bearer bppg1.token-2.sig",
            "Refresh must try cached session, then retry once with the refreshed session."
        );

        // Switching accounts exchanges a fresh session for the new account.
        account = "account-other";
        var switched = await fixture.Service.SyncRecentBattlesAsync(CancellationToken.None);
        Assert(switched.Succeeded, "Switched account sync must succeed.");
        Assert(
            sessionRequests == 3 && discoveryAuths[3] == "Bearer bppg1.token-3.sig",
            "Account switch must not reuse another account's Ghost session."
        );
    }

    [Fact]
    public async Task GhostSessionHandlesMissingAuthRateLimitAndNotFoundFallback()
    {
        BppGameAuthSnapshot? snapshot = null;
        using (
            var missingAuth = new GhostFixture(
                _ => JsonResponse("""{"battles":[]}"""),
                () => "account-local",
                () => snapshot
            )
        )
        {
            var failed = await missingAuth.Service.SyncRecentBattlesAsync(CancellationToken.None);
            Assert(
                !failed.Succeeded
                    && failed.Error == "game_auth_unavailable"
                    && failed.ReasonCode == HistoryPanelGhostSyncReasonCode.IdentityUnavailable
                    && missingAuth.Handler.Count == 0,
                "Missing game auth snapshot must fail closed without sending network requests."
            );
        }

        using (
            var limited = new GhostFixture(
                request =>
                {
                    var response = new HttpResponseMessage((HttpStatusCode)429)
                    {
                        Content = new StringContent(
                            """{"error":{"code":"rate_limited","retryable":true}}"""
                        ),
                    };
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(
                        TimeSpan.FromSeconds(60)
                    );
                    return response;
                },
                () => "account-local",
                () => BppGameAuthSnapshot.ForSdk("sdk-tok")
            )
        )
        {
            var first = await limited.Service.SyncRecentBattlesAsync(CancellationToken.None);
            var second = await limited.Service.SyncRecentBattlesAsync(CancellationToken.None);
            Assert(
                !first.Succeeded && !second.Succeeded && limited.Handler.Count == 1,
                "429 on session exchange must start cooldown and suppress retries."
            );
        }

        var fallbackPaths = new List<string>();
        using (
            var fallback = new GhostFixture(
                request =>
                {
                    fallbackPaths.Add(request.RequestUri!.AbsolutePath);
                    if (request.RequestUri.AbsolutePath == "/ghost-battles/session")
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    return JsonResponse("""{"battles":[]}""");
                },
                () => "account-local",
                () => BppGameAuthSnapshot.ForSdk("sdk-tok")
            )
        )
        {
            var ok = await fallback.Service.SyncRecentBattlesAsync(CancellationToken.None);
            Assert(
                ok.Succeeded
                    && fallbackPaths.SequenceEqual(["/ghost-battles/session", "/ghost-battles"]),
                "404 on /ghost-battles/session must fall back to unauthenticated discovery."
            );
        }
    }

    [Fact]
    public async Task DownloadLimitsAndTransportErrorsStayClosed()
    {
        var streamed = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ChunkedContent(new byte[8 * 1024 * 1024 + 1]),
        });
        using (var session = TestModApiSessionFactory.Create(streamed))
        {
            var result = await session.DownloadGhostBundleAsync(
                "https://r2.example/streamed-large",
                CancellationToken.None
            );
            Assert(!result.Succeeded && result.Error == "bundle_too_large", "stream cap");
        }

        var oversizedError = new RecordingHandler(_ => new HttpResponseMessage(
            HttpStatusCode.Forbidden
        )
        {
            Content = new StringContent(new string('x', 16 * 1024 + 1)),
        });
        using (var session = TestModApiSessionFactory.Create(oversizedError))
        {
            var result = await session.DownloadGhostBundleAsync(
                "https://r2.example/error-large",
                CancellationToken.None
            );
            Assert(!result.Succeeded && result.Error == "bundle_too_large", "error body cap");
        }

        const string sentinel = "private-transport-sentinel";
        var transport = new RecordingHandler(_ => throw new HttpRequestException(sentinel));
        using (var session = TestModApiSessionFactory.Create(transport))
        {
            var result = await session.QueryGhostBattlesAgainstMeAsync(
                "account",
                10,
                CancellationToken.None
            );
            Assert(!result.Succeeded && result.Error == "transport_error", "closed transport code");
            Assert(
                result.DiagnosticException?.Message == sentinel,
                "transport exception remains diagnostic"
            );
            Assert(!result.Error!.Contains(sentinel, StringComparison.Ordinal), "no raw UI error");
        }
    }

    [Fact]
    public async Task ExpiredUrlRefreshesOnceAndBecomesTerminal()
    {
        var bundleId = "01K1ABCDEF0123456789ABCDEG";
        var record = CreateImport(
            "battle-expired",
            bundleId,
            "https://r2.example/expired",
            DateTimeOffset.UtcNow.AddMinutes(-1)
        );
        using var fixture = new GhostFixture(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/ghost-battles")
                return JsonResponse(
                    BattlePage(
                        record.BattleId,
                        bundleId,
                        "https://r2.example/refreshed",
                        DateTimeOffset.UtcNow.AddMinutes(5),
                        "account-uploader",
                        "account-local"
                    )
                );
            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("missing"),
            };
        });
        fixture.Repository.UpsertGhostBattles("account-local", [record]);
        var localId = fixture
            .Repository.ListGhostBattles(
                "account-local",
                HistoryPanelDataService.RecorderOutcome(
                    BazaarPlusPlus.Game.HistoryPanel.GhostBattleFilter.All
                ),
                false,
                new()
            )
            .Rows.Single()
            .BattleId;
        var replayRoot = Path.Combine(fixture.Root, "CombatReplays");

        var first = await fixture.Service.DownloadReplayAsync(
            localId,
            replayRoot,
            CancellationToken.None
        );
        var callsAfterFirst = fixture.Handler.Count;
        var second = await fixture.Service.DownloadReplayAsync(
            localId,
            replayRoot,
            CancellationToken.None
        );
        Assert(!first.Succeeded && !second.Succeeded, "A refreshed 404 must become expired.");
        Assert(
            first.Error == "ghost_replay_expired" && second.Error == "ghost_replay_expired",
            "Both the initial and persisted expiry must give the panel the same specific reason."
        );
        Assert(
            callsAfterFirst == 2,
            "An expired URL must refresh discovery exactly once before download."
        );
        Assert(
            fixture.Handler.Count == callsAfterFirst,
            "An expired terminal row must not download again."
        );
        Assert(
            fixture.Repository.TryGetGhostBundleReference(localId)?.ReplayState
                == ReplayAvailability.Expired,
            "Expired must persist."
        );
    }

    [Fact]
    public async Task CorruptBundleBecomesPermanentWithoutRepeatedDownload()
    {
        using var fixture = new GhostFixture(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0, 1, 2, 3]),
        });
        fixture.Repository.UpsertGhostBattles(
            "account-local",
            [
                CreateImport(
                    "battle-corrupt",
                    "01K1ABCDEF0123456789ABCDEH",
                    "https://r2.example/corrupt",
                    DateTimeOffset.UtcNow.AddMinutes(5)
                ),
            ]
        );
        var localId = fixture
            .Repository.ListGhostBattles(
                "account-local",
                HistoryPanelDataService.RecorderOutcome(
                    BazaarPlusPlus.Game.HistoryPanel.GhostBattleFilter.All
                ),
                false,
                new()
            )
            .Rows.Single()
            .BattleId;
        var replayRoot = Path.Combine(fixture.Root, "CombatReplays");

        var first = await fixture.Service.DownloadReplayAsync(
            localId,
            replayRoot,
            CancellationToken.None
        );
        var callsAfterFirst = fixture.Handler.Count;
        var second = await fixture.Service.DownloadReplayAsync(
            localId,
            replayRoot,
            CancellationToken.None
        );
        Assert(!first.Succeeded && !second.Succeeded, "Corrupt bundles must fail permanently.");
        Assert(
            fixture.Handler.Count == callsAfterFirst,
            "unavailable_payload must not download twice."
        );
        Assert(
            fixture.Repository.TryGetGhostBundleReference(localId)?.ReplayState
                == ReplayAvailability.Unavailable,
            "Corruption state must persist."
        );
    }

    [Fact]
    public void RecorderPerspectiveManifestKeepsSides()
    {
        var battle = new RunBattleV6
        {
            Facts = new BattleFactsV6
            {
                RecordedAtMs = 1_785_974_400_000,
                CombatKind = "PVPCombat",
                Result = "Win",
                WinnerCombatantId = "Player",
                LoserCombatantId = "Opponent",
            },
            Participants = new BattleParticipantsV6
            {
                Player = new BattleParticipantV6
                {
                    AccountId = "U",
                    DisplayName = "Uploader",
                    Income = 7,
                    Gold = 11,
                },
                Opponent = new BattleParticipantV6 { AccountId = "L", DisplayName = "Local" },
            },
            Snapshots = new BattleCardSnapshotsV6
            {
                CardSets =
                [
                    SnapshotSet("player_hand", "A"),
                    SnapshotSet("player_skills", "player-skill"),
                    SnapshotSet("opponent_hand", "B"),
                    SnapshotSet("opponent_skills", "opponent-skill"),
                ],
            },
        };
        var reference = new GhostBundleReference(
            "local-battle",
            "remote-battle",
            "U",
            "bundle",
            "https://r2.example/bundle",
            DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds(),
            ReplayAvailability.Remote,
            "L"
        );

        var manifest = GhostManifestProjection.BuildRecorderPerspectiveManifest(
            reference,
            "run-1",
            battle,
            FakePvpBattleEvidence.Instance
        );

        Assert(
            manifest.Snapshots.PlayerHand.Items.Single().TemplateId == "A",
            "Recorder player_hand must remain on the manifest player side."
        );
        Assert(
            manifest
                .Snapshots.PlayerHand.Items.Single()
                .HiddenTags!.SequenceEqual(["Burn", "Damage"]),
            "Ghost projection must preserve card HiddenTags."
        );
        var placed = manifest.Snapshots.PlayerSkills.Items.Single();
        Assert(
            placed.Type == BazaarPlusPlus.Core.Cards.CardType.Item
                && placed.Size == null
                && placed.Section == null
                && placed.Socket == null
                && placed.HiddenTags == null,
            "A Bundle card of size 0 reads as a card without a size; a type no facet names drops."
        );
        Assert(
            manifest.Snapshots.OpponentHand.Items.Single().TemplateId == "B",
            "Recorder opponent_hand must remain on the manifest opponent side."
        );
        Assert(
            manifest.Participants.PlayerAccountId == "U",
            "The uploader must remain the manifest player."
        );
        Assert(
            manifest.Outcome.WinnerCombatantId == battle.Facts.WinnerCombatantId,
            "The manifest winner must keep the recorder combatant id."
        );
        Assert(
            manifest.Participants.PlayerIncome == 7 && manifest.Participants.PlayerGold == 11,
            "Recorder income and gold must be projected onto the manifest player."
        );
    }

    private static BattleCardSetV6 SnapshotSet(string label, string templateId) =>
        new()
        {
            Label = label,
            Status = "Captured",
            Source = "Runtime",
            Items =
            [
                new BattleCardV6
                {
                    InstanceId = templateId,
                    TemplateId = templateId,
                    HiddenTags = label == "player_hand" ? ["Burn", "Damage"] : null,
                },
                new BattleCardV6
                {
                    InstanceId = templateId + "-unnamed",
                    TemplateId = templateId,
                    Type = 99,
                },
            ],
        };

    [Fact]
    public void UnknownProjectionAndCountsStayUnknown()
    {
        Assert(
            GhostBattleLocalProjector.ProjectResultToLocal("unknown") == null,
            "Unknown server result must map to the local unknown result."
        );
        Assert(
            GhostBattleLocalProjector.ProjectResultToLocal("win") == "loss"
                && GhostBattleLocalProjector.ProjectResultToLocal("loss") == "win",
            "The challenger's result must flip to the local player's side."
        );
        var record = CreateImport(
            "battle-unknown",
            "01K1ABCDEF0123456789ABCDEJ",
            "https://r2.example/unknown",
            DateTimeOffset.UtcNow.AddMinutes(5)
        );
        using var fixture = new GhostFixture(_ => JsonResponse("{\"battles\":[]}"));
        fixture.Repository.UpsertGhostBattles("account-local", [record]);
        var local = fixture
            .Repository.ListGhostBattles(
                "account-local",
                HistoryPanelDataService.RecorderOutcome(
                    BazaarPlusPlus.Game.HistoryPanel.GhostBattleFilter.All
                ),
                false,
                new()
            )
            .Rows.Single();
        Assert(
            !local.SnapshotCounts.Known,
            "Hand and skill counts must be unknown before replay download."
        );
    }

    private static GhostBattleImportRow CreateImport(
        string battleId,
        string bundleId,
        string url,
        DateTimeOffset expiry
    ) =>
        new()
        {
            BattleId = battleId,
            BundleId = bundleId,
            DownloadUrl = url,
            DownloadExpiresAtUtc = expiry,
            RecordedAtUtc = DateTimeOffset.UtcNow,
            Day = 1,
            Hour = 2,
            PlayerAccountId = "account-uploader",
            PlayerName = "Uploader",
            OpponentAccountId = "account-local",
            OpponentName = "Local",
            CombatKind = "PVPCombat",
            Result = "unknown",
        };

    private static string BattlePage(
        string battleId,
        string bundleId,
        string url,
        DateTimeOffset expiry,
        string uploader,
        string opponent
    ) =>
        System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, object?>
            {
                ["battles"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["battle_id"] = battleId,
                        ["bundle_id"] = bundleId,
                        ["recorded_at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        ["download_url"] = url,
                        ["download_expires_at_ms"] = expiry.ToUnixTimeMilliseconds(),
                        ["day"] = 1,
                        ["hour"] = 2,
                        ["result"] = "unknown",
                        ["is_final_battle"] = false,
                        ["player"] = new Dictionary<string, object?>
                        {
                            ["account_id"] = uploader,
                            ["display_name"] = "Uploader",
                        },
                        ["opponent"] = new Dictionary<string, object?>
                        {
                            ["account_id"] = opponent,
                        },
                    },
                },
            }
        );

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            Xunit.Assert.Fail(message);
    }
}

internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        _respond = respond;

    public int Count { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        Count++;
        return Task.FromResult(_respond(request));
    }
}

internal sealed class ChunkedContent(byte[] bytes) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(bytes, 0, bytes.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

internal static class TestModApiSessionFactory
{
    public static ModApiSession Create(HttpMessageHandler handler) =>
        ModApiSession.TryCreate(
            "https://api.example",
            "test",
            platformKey: null,
            "OnlineClient",
            TimeSpan.FromSeconds(120),
            handler
        ) ?? throw new InvalidOperationException("test Mod API session");
}

internal sealed class GhostFixture : IDisposable
{
    private readonly ModApiSession _session;

    public GhostFixture(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        Func<string?>? profileAccountId = null,
        BppGameAuthReader? gameAuthReader = null
    )
    {
        Root = Path.Combine(Path.GetTempPath(), $"bpp-ghost-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Repository = new HistoryPanelRepository(Path.Combine(Root, "runs.sqlite3"));
        Handler = new RecordingHandler(respond);
        _session = TestModApiSessionFactory.Create(Handler);
        Service = new GhostBattleSyncService(
            Repository,
            _session,
            profileAccountId ?? (() => "account-local"),
            FakePvpBattleEvidence.Instance,
            templateId => templateId != Guid.Empty,
            gameAuthReader
        );
    }

    public string Root { get; }
    public HistoryPanelRepository Repository { get; }
    public RecordingHandler Handler { get; }
    public GhostBattleSyncService Service { get; }

    public void Dispose()
    {
        _session.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
