#nullable enable
using System.Net;
using System.Text;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.ModApi.Clients;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BazaarPlusPlus.AndroidHost.Tests;

public sealed class AndroidGhostPushBridgeTests
{
    [Theory]
    [InlineData(0, GhostPushUiState.Unavailable)]
    [InlineData(1, GhostPushUiState.SignInRequired)]
    [InlineData(2, GhostPushUiState.Enabling)]
    [InlineData(3, GhostPushUiState.Disabling)]
    [InlineData(4, GhostPushUiState.ConflictOtherDevice)]
    [InlineData(5, GhostPushUiState.PermissionDenied)]
    [InlineData(6, GhostPushUiState.Enabled)]
    [InlineData(7, GhostPushUiState.Disabled)]
    [InlineData(99, GhostPushUiState.Unavailable)]
    public void MapUiStateCode_CoversAllExpectedCodes(int code, GhostPushUiState expected)
    {
        Assert.Equal(expected, ExternalGhostPushDriver.MapUiStateCode(code));
    }

    [Fact]
    public void SerializeSessionJson_ProducesExpectedWirePayloads()
    {
        var signedIn = JObject.Parse(
            AndroidGhostPushBridge.SerializeSessionJson(
                new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    " 100042 ",
                    " sdk-token ",
                    "sdk"
                )
            )
        );
        Assert.Equal("signed_in", signedIn.Value<string>("state"));
        Assert.Equal("100042", signedIn.Value<string>("account_id"));
        Assert.Equal("sdk-token", signedIn.Value<string>("game_token"));
        Assert.Equal("sdk", signedIn.Value<string>("auth_provider"));

        var signedOut = JObject.Parse(
            AndroidGhostPushBridge.SerializeSessionJson(
                new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.SignedOut)
            )
        );
        Assert.Equal("signed_out", signedOut.Value<string>("state"));
        Assert.Null(signedOut["account_id"]);
    }

    [Fact]
    public void ParseTapJson_Validates22CharLocatorAndIntegerTimestamps()
    {
        Assert.Null(AndroidGhostPushBridge.ParseTapJson(null));
        Assert.Null(AndroidGhostPushBridge.ParseTapJson("{}"));
        Assert.Null(
            AndroidGhostPushBridge.ParseTapJson("{\"tap_id\":\"t1\",\"id\":\"too-short\"}")
        );

        var tap = AndroidGhostPushBridge.ParseTapJson(
            "{\"tap_id\":\"tap_123\",\"id\":\"ABCDEFGHIJKLMNOPQRSTUV\",\"account_id\":\"9001\",\"expires_at_ms\":1800000000000,\"tapped_at_ms\":1790000000000}"
        );
        Assert.NotNull(tap);
        Assert.Equal("tap_123", tap!.TapId);
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUV", tap.Locator);
        Assert.Equal("9001", tap.AccountId);
        Assert.Equal(1800000000000L, tap.ExpiresAtMs);
        Assert.Equal(1790000000000L, tap.TappedAtMs);
    }

    [Fact]
    public void Observer_RequiresThreePollsBeforeConfirmingSignOut_AndForwardsConflictReplace()
    {
        var bridge = new FakeAndroidBridge
        {
            UiStateToReturn = GhostPushUiState.ConflictOtherDevice,
        };
        var session = new ExternalGhostSessionSnapshot(
            ExternalGhostSessionKind.SignedIn,
            "1001",
            "tok-1",
            "sdk"
        );
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-android-obs-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            using var modSession = ModApiSession.TryCreate(
                "http://127.0.0.1:9",
                "6.9.2",
                "android",
                "OnlineClient",
                TimeSpan.FromSeconds(2),
                new StubHttpHandler()
            )!;
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () => session.AccountId,
                StubEvidence.Instance,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("tok-1")
            );
            using var observer = new AndroidGhostPushObserver(
                bridge,
                sync,
                new FakeRunContext(),
                () => null,
                () => false,
                () => true,
                Path.Combine(tempDir, "replays"),
                () => { },
                _ => { },
                sessionProbe: () => session,
                liveInGameOrSpectatingOverride: () => false
            );

            observer.Tick(1.0f);
            Assert.Single(bridge.SyncedSessions);
            Assert.Equal(ExternalGhostSessionKind.SignedIn, bridge.SyncedSessions[0].Kind);
            Assert.Equal("1001", bridge.SyncedSessions[0].AccountId);

            // Toggling ON while in ConflictOtherDevice passes replace: true.
            Assert.True(observer.Toggle(true));
            Assert.Equal((true, true), bridge.LastSetEnabled);

            // If Toggle(false) transiently fails on the host bridge (including transient IsAvailable == false),
            // observer latches Disabling UI (never hiding the row as Unavailable) and automatically retries
            // SetEnabled(false, false) on subsequent ticks until accepted.
            bridge.UiStateToReturn = GhostPushUiState.Enabled;
            bridge.Available = false;
            Assert.False(observer.Toggle(false));
            Assert.Equal(GhostPushUiState.Disabling, observer.ReadUiState());
            Assert.Single(bridge.SetEnabledCalls);

            bridge.Available = true;
            bridge.SetEnabledSucceeds = false;
            observer.Tick(1.6f);
            Assert.Equal(2, bridge.SetEnabledCalls.Count);
            Assert.Equal(GhostPushUiState.Disabling, observer.ReadUiState());

            bridge.SetEnabledSucceeds = true;
            bridge.UiStateToReturn = GhostPushUiState.Disabled;
            observer.Tick(2.2f);
            Assert.Equal(3, bridge.SetEnabledCalls.Count);
            Assert.Equal((false, false), bridge.LastSetEnabled);
            Assert.Equal(GhostPushUiState.Disabled, observer.ReadUiState());

            bridge.Tap = new ExternalGhostTap("rejected", "bad", "1001", 0, 0);
            observer.Tick(2.8f);
            Assert.Equal(["rejected"], bridge.AckedTapIds);

            // Two transient SignedOut polls must NOT emit SignedOut to Java yet; 3rd confirms sign-out.
            // If JNI SyncSession fails transiently on the 3rd poll, observer must NOT clear _lastConfirmedAccount
            // and must retry SignedOut on the next tick until Java confirms true!
            session = new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.SignedOut);
            observer.Tick(3.4f);
            observer.Tick(4.0f);
            Assert.Single(bridge.SyncedSessions);

            bridge.SyncSessionSucceeds = false;
            observer.Tick(5.0f);
            Assert.Single(bridge.SyncedSessions);

            bridge.SyncSessionSucceeds = true;
            observer.Tick(6.0f);
            Assert.Equal(2, bridge.SyncedSessions.Count);
            Assert.Equal(ExternalGhostSessionKind.SignedOut, bridge.SyncedSessions[1].Kind);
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

    [Fact]
    public async Task Observer_TransientNullAccountDuringDownloadAndTransientPeekUnavailableNeverPrematurelyAckTap()
    {
        const string localAccount = "1001";
        const string challengerAccount = "2002";
        const string bundleId = "01J00000000000000000007701";
        const string remoteBattleId = "battle-transient-ack-01";
        const string locator = "locTransientAck0123456";

        var runPayload = new BazaarPlusPlus.ModApi.Bundle.RunPayloadV6
        {
            RunId = "run-transient-ack-01",
            PlayerAccountId = challengerAccount,
            ReplayableBattleIds = [remoteBattleId],
            Battles =
            [
                new BazaarPlusPlus.ModApi.Bundle.RunBattleV6
                {
                    BattleId = remoteBattleId,
                    Facts = new BazaarPlusPlus.ModApi.Bundle.BattleFactsV6
                    {
                        RecordedAtMs = 1_790_380_800_000,
                        CombatKind = "PVPCombat",
                        Day = 5,
                        Hour = 12,
                    },
                    Participants = new BazaarPlusPlus.ModApi.Bundle.BattleParticipantsV6
                    {
                        Player = new BazaarPlusPlus.ModApi.Bundle.BattleParticipantV6
                        {
                            AccountId = challengerAccount,
                        },
                        Opponent = new BazaarPlusPlus.ModApi.Bundle.BattleParticipantV6
                        {
                            AccountId = localAccount,
                        },
                    },
                    Snapshots = new BazaarPlusPlus.ModApi.Bundle.BattleCardSnapshotsV6
                    {
                        CardSets =
                        [
                            .. new[]
                            {
                                "player_hand",
                                "player_skills",
                                "opponent_hand",
                                "opponent_skills",
                            }.Select(label => new BazaarPlusPlus.ModApi.Bundle.BattleCardSetV6
                            {
                                Label = label,
                                Status = "Captured",
                            }),
                        ],
                    },
                    Replay = new BazaarPlusPlus.ModApi.Bundle.BattleReplayV6
                    {
                        Version = 1,
                        SpawnMessageBytes = [1, 2, 3],
                        CombatMessageBytes = [4, 5, 6],
                        DespawnMessageBytes = [7, 8, 9],
                    },
                },
            ],
        };
        var bundleBytes = BazaarPlusPlus
            .ModApi.Bundle.BundleV6Codec.Build(
                new BazaarPlusPlus.ModApi.Bundle.BundleBuildInputV6
                {
                    BundleId = bundleId,
                    RunId = runPayload.RunId,
                    PlayerAccountId = challengerAccount,
                    CreatedAtMs = 1_790_380_800_000,
                    RunPayload = BazaarPlusPlus.ModApi.Bundle.RunPayloadV6Codec.Encode(runPayload),
                    Battles =
                    [
                        new BazaarPlusPlus.ModApi.Bundle.BundleBattleProjectionV6
                        {
                            BattleId = remoteBattleId,
                            RecordedAtMs = 1_790_380_800_000,
                            Day = 5,
                            Hour = 12,
                            CombatKind = "PVPCombat",
                            Result = "win",
                            WinnerCombatantId = "Player",
                            LoserCombatantId = "Opponent",
                            Player = new BazaarPlusPlus.ModApi.Bundle.BundleCombatantProjectionV6
                            {
                                AccountId = challengerAccount,
                                DisplayName = "Challenger",
                            },
                            Opponent = new BazaarPlusPlus.ModApi.Bundle.BundleCombatantProjectionV6
                            {
                                AccountId = localAccount,
                            },
                        },
                    ],
                }
            )
            .Bytes;

        var bridge = new FakeAndroidBridge
        {
            Tap = new ExternalGhostTap(
                "tap_keep_1",
                locator,
                localAccount,
                DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            ),
        };
        var dropAccountAfterFirstResolve = true;
        var transientAccountNull = false;
        var failPeekAtFirstDownload = true;

        var handler = new DynamicHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/ghost-battles/session")
            {
                var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""{"session_token":"bppg1.obs.sig","account_id":"{{localAccount}}","expires_at_ms":{{exp}}}""",
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
            }
            if (path == "/ghost-battles/resolve")
            {
                if (dropAccountAfterFirstResolve)
                {
                    dropAccountAfterFirstResolve = false;
                    transientAccountNull = true;
                }
                var exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""
                        {
                          "battle": {
                            "battle_id": "{{remoteBattleId}}",
                            "bundle_id": "{{bundleId}}",
                            "recorded_at_ms": 1790380800000,
                            "day": 5,
                            "hour": 12,
                            "result": "win",
                            "winner_combatant_id": "Player",
                            "is_final_battle": false,
                            "player": {"account_id":"{{challengerAccount}}","display_name":"Challenger"},
                            "opponent": {"account_id":"{{localAccount}}"},
                            "download_url": "http://127.0.0.1:9/r2/transient.bundle",
                            "download_expires_at_ms": {{exp}}
                          }
                        }
                        """,
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
            }
            if (path == "/r2/transient.bundle")
            {
                if (failPeekAtFirstDownload)
                {
                    failPeekAtFirstDownload = false;
                    bridge.PeekUnavailable = true;
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bundleBytes),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-android-obs-ack-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            using var modSession = ModApiSession.TryCreate(
                "http://127.0.0.1:9",
                "6.9.2",
                "android",
                "OnlineClient",
                TimeSpan.FromSeconds(5),
                handler
            )!;
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () => transientAccountNull ? null : localAccount,
                StubEvidence.Instance,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("tok-1")
            );
            var replayRuntime = new StubReplayRuntime();
            var panelClosedCount = 0;
            using var observer = new AndroidGhostPushObserver(
                bridge,
                sync,
                new FakeRunContext(),
                () => replayRuntime,
                () => false,
                () => true,
                Path.Combine(tempDir, "replays"),
                () => panelClosedCount++,
                _ => { },
                sessionProbe: () =>
                    transientAccountNull
                        ? new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.Unavailable)
                        : new ExternalGhostSessionSnapshot(
                            ExternalGhostSessionKind.SignedIn,
                            localAccount,
                            "tok-1",
                            "sdk"
                        ),
                liveInGameOrSpectatingOverride: () => false
            );

            AndroidMainThread.Host.Capture();
            async Task PumpMainThreadAsync(int slices = 10)
            {
                for (var i = 0; i < slices; i++)
                {
                    await Task.Delay(20);
                    AndroidMainThread.Host.Tick();
                }
            }

            // 1. First 4 attempts (> MaxTransientAttempts=3!): resolve succeeds on attempt 1, then
            //    profileAccountId transiently returns null across multiple ticks. Because local identity
            //    warmup defers without burning network attempts, tap_keep_1 is NEVER prematurely ACKed!
            observer.Tick(1.0f);
            await PumpMainThreadAsync();
            for (var retry = 0; retry < 3; retry++)
            {
                await Task.Delay(2100);
                observer.Tick(2.5f + retry * 2.5f);
                await PumpMainThreadAsync();
            }
            Assert.Empty(bridge.AckedTapIds);
            Assert.Equal(0, replayRuntime.LaunchCount);
            Assert.NotNull(bridge.Tap);

            // 2. Account recovers; wait past 2s deferral and tick again -> download succeeds,
            //    but right at commit PeekTap() transiently returns Unavailable -> must NOT close panel or ACK!
            transientAccountNull = false;
            await Task.Delay(2100);
            observer.Tick(12.0f);
            await PumpMainThreadAsync();
            Assert.Empty(bridge.AckedTapIds);
            Assert.Equal(0, panelClosedCount);
            Assert.Equal(0, replayRuntime.LaunchCount);
            Assert.NotNull(bridge.Tap);

            // 3. Even a tick while PeekUnavailable == true must NOT clear _activeTapId or busy-spin resolve;
            //    once PeekUnavailable recovers after the 2s deferral, the next tick launches and ACKs once!
            observer.Tick(13.0f);
            await PumpMainThreadAsync();
            Assert.Empty(bridge.AckedTapIds);
            Assert.Equal(0, replayRuntime.LaunchCount);

            bridge.PeekUnavailable = false;
            await Task.Delay(2100);
            observer.Tick(16.0f);
            await PumpMainThreadAsync();
            Assert.Equal(1, replayRuntime.LaunchCount);
            Assert.Equal(1, panelClosedCount);
            Assert.Equal(["tap_keep_1"], bridge.AckedTapIds);
            Assert.Null(bridge.Tap);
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

    private sealed class DynamicHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }

    private sealed class StubReplayRuntime : BazaarPlusPlus.Game.CombatReplay.ISavedReplayRuntime
    {
        public int LaunchCount { get; private set; }
        public bool HasSavedReplaySession => false;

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
            BazaarPlusPlus.Game.CombatReplay.CombatReplayPlaybackSource source
        )
        {
            LaunchCount++;
            return true;
        }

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

        public IDisposable AcquirePayloadMaintenance() => NoopLease.Instance;

        private sealed class NoopLease : IDisposable
        {
            public static NoopLease Instance { get; } = new();

            public void Dispose() { }
        }
    }

    private sealed class FakeAndroidBridge : DirectGhostPushBridge
    {
        public bool Available { get; set; } = true;
        public override bool IsAvailable => Available;
        public GhostPushUiState UiStateToReturn { get; set; } = GhostPushUiState.Disabled;
        public bool SetEnabledSucceeds { get; set; } = true;
        public (bool Enable, bool Replace)? LastSetEnabled { get; private set; }
        public List<(bool Enable, bool Replace)> SetEnabledCalls { get; } = new();
        public bool SyncSessionSucceeds { get; set; } = true;
        public List<ExternalGhostSessionSnapshot> SyncedSessions { get; } = new();
        public ExternalGhostTap? Tap { get; set; }
        public bool PeekUnavailable { get; set; }
        public List<string> AckedTapIds { get; } = new();

        public override GhostPushUiState ReadUiState(string? currentAccountId) => UiStateToReturn;

        public override bool SetEnabled(bool enable, bool replace)
        {
            SetEnabledCalls.Add((enable, replace));
            LastSetEnabled = (enable, replace);
            return SetEnabledSucceeds;
        }

        public override bool SyncSession(ExternalGhostSessionSnapshot session)
        {
            if (!SyncSessionSucceeds)
                return false;
            SyncedSessions.Add(session);
            return true;
        }

        public override ExternalGhostTapPeek PeekTap() =>
            PeekUnavailable ? new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.Unavailable)
            : Tap == null ? new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.None)
            : new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.Present, Tap);

        public override bool TryAckTap(string tapId)
        {
            AckedTapIds.Add(tapId);
            if (Tap?.TapId == tapId)
                Tap = null;
            return true;
        }
    }

    private sealed class FakeRunContext : IRunContext
    {
        public bool IsInGameRun { get; set; }
        public string? CurrentServerRunId { get; set; }
        public RunExitKind LastRunExitKind { get; set; }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent(
                        "{\"error\":{\"code\":\"not_found\"}}",
                        Encoding.UTF8,
                        "application/json"
                    ),
                }
            );
    }

    private sealed class StubEvidence : IPvpBattleEvidenceBinding
    {
        public static StubEvidence Instance { get; } = new();

        public int CardEnumValue(PvpCardEnum kind, string name) => 0;

        public bool TryCardEnumName(PvpCardEnum kind, int value, out string name)
        {
            name = "Item";
            return true;
        }

        public void VerifyReplay(PvpReplayPayload payload) { }
    }
}
