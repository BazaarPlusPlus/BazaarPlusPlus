#nullable enable
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.Host.Desktop;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.ModApi.Clients;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BazaarPlusPlus.Tests.GhostPush;

public sealed class DesktopGhostPushTests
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
    [InlineData(42, GhostPushUiState.Unavailable)]
    public void MapUiStateCode_CoversAllExpectedCodes(int code, GhostPushUiState expected)
    {
        Assert.Equal(expected, ExternalGhostPushDriver.MapUiStateCode(code));
    }

    [Fact]
    public async Task Bridge_CommunicatesOverLoopback_ReloadsRotatedEndpoint_AndPreservesMultiAccountOfflineDisablesAcrossSignOut()
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-desktop-bridge-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            const string token1 = "bridge-token-alpha-0123456789";
            const string token2 = "bridge-token-beta-9876543210";
            const string locator = "ABCDEFGHIJKLMNOPQRSTUV";

            await using var server1 = LoopbackStubServer.Start(
                (path, auth, body) =>
                {
                    if (auth != "Bearer " + token1)
                        return (HttpStatusCode.Unauthorized, "{}");
                    if (path == "/v1/ghost-push/session")
                    {
                        var parsed = JObject.Parse(body);
                        Assert.Equal("signed_in", parsed.Value<string>("kind"));
                        Assert.True(parsed.Value<bool>("upload_eligible"));
                        Assert.Equal("9001", parsed.Value<string>("account_id"));
                        return (
                            HttpStatusCode.OK,
                            $$$"""{"accepted":true,"ui_state":6,"tap":{"tap_id":"tap_01","locator":"{{{locator}}}","account_id":"9001","tapped_at_ms":1790000000000,"expires_at_ms":1890000000000}}"""
                        );
                    }
                    return (HttpStatusCode.NotFound, "{}");
                }
            );

            WriteScratchUtf8(
                Path.Combine(tempDir, "bridge.json"),
                $$"""{"port":{{server1.Port}},"token":"{{token1}}","pid":1234}"""
            );

            using var bridge = new DesktopGhostPushBridge(tempDir);
            var sync1 = await bridge.SyncSessionAsync(
                new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    AccountId: "9001",
                    GameToken: "sdk-tok-1",
                    AuthProvider: "sdk",
                    UploadEligible: true,
                    GamePath: "/Games/TheBazaar",
                    Locale: "zh-Hans"
                ),
                CancellationToken.None
            );
            Assert.True(sync1.Accepted);
            Assert.True(bridge.IsAvailable);
            Assert.Equal(GhostPushUiState.Enabled, bridge.ReadUiState("9001"));
            Assert.Equal(GhostPushUiState.Disabled, bridge.ReadUiState("9002"));

            var peek = bridge.PeekTap();
            Assert.Equal(ExternalGhostTapPeekStatus.Present, peek.Status);
            Assert.Equal("tap_01", peek.Tap?.TapId);
            Assert.Equal(locator, peek.Tap?.Locator);

            // Rotate bridge.json to a brand-new loopback server port + token; bridge must reload seamlessly!
            await server1.DisposeAsync();
            await using var server2 = LoopbackStubServer.Start(
                (path, auth, body) =>
                {
                    if (auth != "Bearer " + token2)
                        return (HttpStatusCode.Unauthorized, "{}");
                    if (path == "/v1/ghost-push/ack-tap")
                    {
                        var parsed = JObject.Parse(body);
                        Assert.Equal("tap_01", parsed.Value<string>("tap_id"));
                        return (HttpStatusCode.OK, """{"acked":true}""");
                    }
                    if (path == "/v1/ghost-push/toggle")
                    {
                        var parsed = JObject.Parse(body);
                        Assert.True(parsed.Value<bool>("enable"));
                        Assert.True(parsed.Value<bool>("replace"));
                        Assert.Equal("9001", parsed.Value<string>("account_id"));
                        return (HttpStatusCode.OK, """{"accepted":true,"ui_state":2}""");
                    }
                    return (HttpStatusCode.NotFound, "{}");
                }
            );

            WriteScratchUtf8(
                Path.Combine(tempDir, "bridge.json"),
                $$"""{"port":{{server2.Port}},"token":"{{token2}}","pid":5678}"""
            );

            Assert.True(await bridge.TryAckTapAsync("tap_01", CancellationToken.None));
            Assert.Equal(ExternalGhostTapPeekStatus.None, bridge.PeekTap().Status);
            Assert.True(
                await bridge.SetEnabledAsync(
                    enable: true,
                    replace: true,
                    accountId: "9001",
                    CancellationToken.None
                )
            );
            Assert.Equal(GhostPushUiState.Enabling, bridge.ReadUiState("9001"));

            // Shut down server2 and delete bridge.json:
            // 1) Offline manual disable for "9001"
            // 2) Offline sign-out (`SignedOut`)
            // 3) Offline manual disable for "9002"
            // NONE of these events may overwrite or erase "9001"'s opt-out marker!
            await server2.DisposeAsync();
            File.Delete(Path.Combine(tempDir, "bridge.json"));

            Assert.True(
                await bridge.SetEnabledAsync(
                    enable: false,
                    replace: false,
                    accountId: "9001",
                    CancellationToken.None
                )
            );
            var signOutOffline = await bridge.SyncSessionAsync(
                new ExternalGhostSessionSnapshot(ExternalGhostSessionKind.SignedOut),
                CancellationToken.None
            );
            Assert.True(signOutOffline.OfflineDisablePersisted);
            Assert.True(
                await bridge.SetEnabledAsync(
                    enable: false,
                    replace: false,
                    accountId: "9002",
                    CancellationToken.None
                )
            );

            var markerFiles = Directory
                .GetFiles(tempDir, "disable-*.pending")
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(3, markerFiles.Length);

            var recordedOptOuts = new List<string?>();
            foreach (var markerPath in markerFiles)
            {
                var markerJson = JObject.Parse(ReadScratchUtf8(markerPath));
                recordedOptOuts.Add(markerJson.Value<string>("opt_out_account_id"));
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    var mode = (int)File.GetUnixFileMode(markerPath);
                    Assert.Equal(0, mode & 0x3F); // 0600 (no group/other bits)
                }
            }

            Assert.Contains("9001", recordedOptOuts);
            Assert.Contains("9002", recordedOptOuts);
            Assert.Contains(null, recordedOptOuts);
            Assert.Equal(GhostPushUiState.TrayOfflineDisabled, bridge.ReadUiState("9001"));
            Assert.Equal(GhostPushUiState.TrayOfflineDisabled, bridge.ReadUiState("9002"));
            Assert.Equal(GhostPushUiState.TrayOfflineEnabled, bridge.ReadUiState("9003"));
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
    public async Task TrayAlreadyOfflineBeforeSettingsOpened_AllowsOptOutThroughSettingsDockEntry_AndKeepsPtrHidden()
    {
        // PTR isolation check first.
        Assert.False(UploadPumpBootstrap.CanActivate(GameBuildChannel.Ptr));
        Assert.True(UploadPumpBootstrap.CanActivate(GameBuildChannel.Online));

        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-desktop-offline-settings-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            // Tray is ALREADY exited (no bridge.json, no server) before the game/settings ever start!
            using var bridge = new DesktopGhostPushBridge(tempDir);
            using var modSession = ModApiSession.TryCreate(
                "http://127.0.0.1:9",
                "6.9.3",
                "desktop",
                "OnlineClient",
                TimeSpan.FromSeconds(2),
                new DynamicHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))
            )!;
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var currentSession = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.SignedIn,
                AccountId: "7701",
                GameToken: "tok-offline-settings",
                AuthProvider: "sdk",
                UploadEligible: true,
                GamePath: "/Games/TheBazaar",
                Locale: "zh-Hans"
            );
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () => currentSession.AccountId,
                StubEvidence.Instance,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("tok-offline-settings")
            );

            using var driver = new ExternalGhostPushDriver(
                bridge,
                sync,
                new FakeRunContext(),
                () => new StubReplayRuntime(),
                fullRunReplayActive: () => false,
                lobbyActive: () => true,
                Path.Combine(tempDir, "replays"),
                closeOpenPanel: () => { },
                onBattleImported: _ => { },
                sessionProbe: () => currentSession,
                liveInGameOrSpectating: () => false
            );

            var dockEntry = new GhostPushSettingsDockEntry(
                () => driver.ReadUiState(),
                enable => driver.Toggle(enable)
            );
            var settings = new BppSettings(new MemoryStore());
            var rowDef = dockEntry.Build(settings);

            // First tick probes session against offline tray and discovers "7701" is not opted out.
            driver.Tick(1.0f);
            await WaitUntilAsync(() => driver.ReadUiState() == GhostPushUiState.TrayOfflineEnabled);

            var beforeClick = BppSettingsSectionRules.Resolve(rowDef, "zh-Hans");
            Assert.True(beforeClick.Visible);
            Assert.True(beforeClick.ToggleOn);
            Assert.True(beforeClick.Interactable);

            // User clicks the toggle in Settings Dock (`WriteToggle(!ToggleOn)` => `false`)!
            rowDef.WriteToggle!(!beforeClick.ToggleOn);
            await WaitUntilAsync(() =>
                driver.ReadUiState() == GhostPushUiState.TrayOfflineDisabled
            );

            var afterClick = BppSettingsSectionRules.Resolve(rowDef, "zh-Hans");
            Assert.True(afterClick.Visible);
            Assert.False(afterClick.ToggleOn);
            Assert.False(afterClick.Interactable);

            var markers = Directory.GetFiles(tempDir, "disable-*.pending");
            Assert.Single(markers);
            var parsed = JObject.Parse(ReadScratchUtf8(markers[0]));
            Assert.Equal("7701", parsed.Value<string>("opt_out_account_id"));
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

    [Theory]
    [InlineData(true, 2, GhostPushUiState.Enabling)]
    [InlineData(false, 3, GhostPushUiState.Disabling)]
    public async Task Bridge_LateToggleResponseOnlyAffectsRequestingAccount(
        bool enable,
        int stateCode,
        GhostPushUiState transition
    )
    {
        var root = Directory.CreateTempSubdirectory("bpp-late-toggle-");
        try
        {
            WriteScratchUtf8(
                Path.Combine(root.FullName, "bridge.json"),
                """{"port":18425,"token":"test-bridge-token","pid":1234}"""
            );
            var response = new TaskCompletionSource<HttpResponseMessage>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var started = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            using var client = new HttpClient(
                new AsyncDynamicHttpHandler(request =>
                {
                    if (request.RequestUri!.AbsolutePath == "/v1/ghost-push/session")
                        return Task.FromResult(
                            new HttpResponseMessage(HttpStatusCode.OK)
                            {
                                Content = new StringContent("""{"accepted":true,"ui_state":7}"""),
                            }
                        );
                    started.SetResult();
                    return response.Task;
                })
            );
            using var bridge = new DesktopGhostPushBridge(root.FullName, client);
            await bridge.SyncSessionAsync(
                new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    "4103",
                    "token"
                ),
                CancellationToken.None
            );
            var toggle = bridge.SetEnabledAsync(enable, false, "4103", CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(4));

            // The driver confirms a different account before the tray responds.
            const string currentAccount = "8279";
            Assert.Equal(GhostPushUiState.Disabled, bridge.ReadUiState(currentAccount));
            response.SetResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"accepted":true,"ui_state":{{stateCode}}}"""),
                }
            );

            Assert.True(await toggle);
            Assert.Equal(transition, bridge.ReadUiState("4103"));
            Assert.Equal(GhostPushUiState.Disabled, bridge.ReadUiState(currentAccount));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Bridge_MalformedUiHintStillHonorsPendingAccountOptOutOffline()
    {
        var root = Directory.CreateTempSubdirectory("bpp-offline-marker-");
        try
        {
            WriteScratchUtf8(Path.Combine(root.FullName, "ui-state.json"), "{");
            WriteScratchUtf8(
                Path.Combine(root.FullName, "disable.pending"),
                """{"opt_out_account_id":"6832"}"""
            );
            WriteScratchUtf8(
                Path.Combine(root.FullName, "disable-1790380800000-abc.pending"),
                """{"opt_out_account_id":"3751"}"""
            );
            using var bridge = new DesktopGhostPushBridge(root.FullName);
            await bridge.SyncSessionAsync(
                new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedIn,
                    "3751",
                    "token"
                ),
                CancellationToken.None
            );

            Assert.Equal(GhostPushUiState.TrayOfflineDisabled, bridge.ReadUiState("3751"));
            Assert.Equal(GhostPushUiState.TrayOfflineEnabled, bridge.ReadUiState("6832"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, (byte)22)]
    [InlineData(true, (byte)11)]
    public async Task Driver_LaunchesLatestTapOnce_AcksRetaps_AndRequiresThreePollsForSignOut(
        bool retapSameLocator,
        byte expectedMarker
    )
    {
        const string localAccount = "1001";
        const string challengerAccount = "2002";
        const string bundleId1 = "01J00000000000000000009901";
        const string bundleId2 = "01J00000000000000000009902";
        const string remoteBattleId1 = "battle-desktop-tap-01";
        const string remoteBattleId2 = "battle-desktop-tap-02";
        const string locator1 = "locDesktopTap012345671";
        const string locator2 = "locDesktopTap012345672";

        var bundleBytes1 = BuildSampleGhostBundle(
            bundleId1,
            "run-desktop-tap-01",
            remoteBattleId1,
            challengerAccount,
            localAccount,
            markerByte: 11
        );
        var bundleBytes2 = BuildSampleGhostBundle(
            bundleId2,
            "run-desktop-tap-02",
            remoteBattleId2,
            challengerAccount,
            localAccount,
            markerByte: 22
        );

        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-desktop-driver-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            var t1DownloadEntered = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var t1DownloadRelease = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            var handler = new AsyncDynamicHttpHandler(async req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.desk.sig","account_id":"{{localAccount}}","expires_at_ms":{{exp}}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
                    var body = await req.Content!.ReadAsStringAsync();
                    var isSecond = body.Contains(locator2, StringComparison.Ordinal);
                    var bId = isSecond ? remoteBattleId2 : remoteBattleId1;
                    var bunId = isSecond ? bundleId2 : bundleId1;
                    var r2Path = isSecond ? "desktop2.bundle" : "desktop1.bundle";
                    var exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""
                            {
                              "battle": {
                                "battle_id": "{{bId}}",
                                "bundle_id": "{{bunId}}",
                                "recorded_at_ms": 1790380800000,
                                "day": 6,
                                "hour": 12,
                                "result": "win",
                                "winner_combatant_id": "Player",
                                "is_final_battle": false,
                                "player": {"account_id":"{{challengerAccount}}","display_name":"Challenger"},
                                "opponent": {"account_id":"{{localAccount}}"},
                                "download_url": "http://127.0.0.1:9/r2/{{r2Path}}",
                                "download_expires_at_ms": {{exp}}
                              }
                            }
                            """,
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/r2/desktop1.bundle")
                {
                    t1DownloadEntered.TrySetResult(true);
                    await t1DownloadRelease.Task;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes1),
                    };
                }
                if (path == "/r2/desktop2.bundle")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes2),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var modSession = ModApiSession.TryCreate(
                "http://127.0.0.1:9",
                "6.9.3",
                "desktop",
                "OnlineClient",
                TimeSpan.FromSeconds(5),
                handler
            )!;
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var currentSession = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.SignedIn,
                AccountId: localAccount,
                GameToken: "tok-desktop-1",
                AuthProvider: "sdk",
                UploadEligible: true,
                GamePath: "/Games/TheBazaar",
                Locale: "zh-Hans"
            );
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () =>
                    currentSession.Kind == ExternalGhostSessionKind.SignedIn
                        ? currentSession.AccountId
                        : null,
                StubEvidence.Instance,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("tok-desktop-1")
            );
            var fakeBridge = new FakeDesktopBridge
            {
                UiState = GhostPushUiState.ConflictOtherDevice,
            };
            var replayRuntime = new StubReplayRuntime();
            var closedPanels = 0;
            var importedIds = new List<string>();

            using var driver = new ExternalGhostPushDriver(
                fakeBridge,
                sync,
                new FakeRunContext(),
                () => replayRuntime,
                fullRunReplayActive: () => false,
                lobbyActive: () => true,
                Path.Combine(tempDir, "replays"),
                closeOpenPanel: () => closedPanels++,
                onBattleImported: id => importedIds.Add(id),
                sessionProbe: () => currentSession,
                liveInGameOrSpectating: () => false
            );

            driver.Tick(1.0f);
            await WaitUntilAsync(() => fakeBridge.SyncedSessions.Count == 1);
            Assert.Equal(ExternalGhostSessionKind.SignedIn, fakeBridge.SyncedSessions[0].Kind);
            Assert.Equal(GhostPushUiState.ConflictOtherDevice, driver.ReadUiState());

            // Toggling ON from ConflictOtherDevice sends replace: true AND binds localAccount!
            Assert.True(driver.Toggle(true));
            await WaitUntilAsync(() => fakeBridge.ToggleCalls.Count == 1);
            Assert.Equal((true, true, localAccount), fakeBridge.ToggleCalls[0]);

            // Start T1 download, then replace host live tap with T2 BEFORE the next sync tick!
            fakeBridge.UiState = GhostPushUiState.Enabled;
            fakeBridge.TapHint = true;
            var tap1 = new ExternalGhostTap(
                "tap_desk_1",
                locator1,
                localAccount,
                DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            );
            fakeBridge.SetBothCachedAndHostTap(tap1);

            driver.Tick(2.0f);
            await t1DownloadEntered.Task;

            // Re-taps reach the driver during the download. A different locator arrives at verification.
            var tap2 = new ExternalGhostTap(
                "tap_desk_2",
                retapSameLocator ? locator1 : locator2,
                localAccount,
                DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            );
            fakeBridge.HostLiveTap = tap2;
            if (retapSameLocator)
            {
                driver.Tick(2.6f);
                Assert.Equal(tap2, fakeBridge.CachedTap);
                Assert.Empty(fakeBridge.AckedTapIds);
            }
            t1DownloadRelease.TrySetResult(true);
            await WaitUntilAsync(() => !driver.IsProcessingDeepLink);

            var simTime = 3.2f;
            await WaitUntilAsync(() =>
            {
                driver.Tick(simTime);
                simTime += 0.6f;
                return replayRuntime.LaunchedBattleIds.Count > 0 && !driver.IsProcessingDeepLink;
            });

            Assert.Single(replayRuntime.LaunchedBattleIds);
            Assert.Equal([expectedMarker], replayRuntime.LaunchedMarkerBytes);
            Assert.Equal(["tap_desk_2"], fakeBridge.AckedTapIds);
            Assert.Null(fakeBridge.HostLiveTap);

            // The duplicate-launch window suppresses replay, but the tray still needs an ack.
            fakeBridge.SetBothCachedAndHostTap(tap2 with { TapId = "tap_desk_3" });
            driver.Tick(simTime);
            driver.Tick(simTime + 0.6f);
            Assert.Equal(["tap_desk_2", "tap_desk_3"], fakeBridge.AckedTapIds);
            Assert.Null(fakeBridge.HostLiveTap);
            Assert.Single(replayRuntime.LaunchedBattleIds);
            simTime += 1.2f;
            Assert.Equal(replayRuntime.LaunchedBattleIds[0], importedIds[0]);
            Assert.Equal(1, closedPanels);
            Assert.Single(importedIds);

            // Require 3 consecutive SignedOut polls before revoking session on host!
            currentSession = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.SignedOut,
                UploadEligible: true
            );
            var syncCountBeforeSignOut = fakeBridge.SyncedSessions.Count;
            driver.Tick(simTime + 1.0f);
            driver.Tick(simTime + 1.6f);
            await Task.Delay(50);
            Assert.Equal(syncCountBeforeSignOut, fakeBridge.SyncedSessions.Count);

            driver.Tick(simTime + 2.2f);
            await WaitUntilAsync(() =>
                fakeBridge.SyncedSessions.Count == syncCountBeforeSignOut + 1
                && fakeBridge.SyncedSessions[^1].Kind == ExternalGhostSessionKind.SignedOut
            );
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
    public async Task BlockingVerifyTap_AbortsCommitWhenDisabledDuringPeekAwait_AndCrossAccountOfflineMarkerDoesNotInvalidateOtherAccountTap()
    {
        const string localAccount = "3001";
        const string challengerAccount = "4002";
        const string bundleId = "01J00000000000000000009911";
        const string remoteBattleId = "battle-desktop-blocking-peek-01";
        const string locator = "locDesktopBlk012345678";

        var bundleBytes = BuildSampleGhostBundle(
            bundleId,
            "run-desktop-blocking-peek-01",
            remoteBattleId,
            challengerAccount,
            localAccount,
            markerByte: 77
        );

        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-desktop-blk-peek-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            var handler = new DynamicHttpHandler(req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/ghost-battles/session")
                {
                    var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"session_token":"bppg1.blk.sig","account_id":"{{localAccount}}","expires_at_ms":{{exp}}}""",
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/ghost-battles/resolve")
                {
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
                                "day": 6,
                                "hour": 12,
                                "result": "win",
                                "winner_combatant_id": "Player",
                                "is_final_battle": false,
                                "player": {"account_id":"{{challengerAccount}}","display_name":"Challenger"},
                                "opponent": {"account_id":"{{localAccount}}"},
                                "download_url": "http://127.0.0.1:9/r2/blk.bundle",
                                "download_expires_at_ms": {{exp}}
                              }
                            }
                            """,
                            Encoding.UTF8,
                            "application/json"
                        ),
                    };
                }
                if (path == "/r2/blk.bundle")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bundleBytes),
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var modSession = ModApiSession.TryCreate(
                "http://127.0.0.1:9",
                "6.9.3",
                "desktop",
                "OnlineClient",
                TimeSpan.FromSeconds(5),
                handler
            )!;
            var repo = new HistoryPanelRepository(Path.Combine(tempDir, "history.db"));
            var currentSession = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.SignedIn,
                AccountId: localAccount,
                GameToken: "tok-blk-1",
                AuthProvider: "sdk",
                UploadEligible: true,
                GamePath: "/Games/TheBazaar",
                Locale: "zh-Hans"
            );
            var sync = new GhostBattleSyncService(
                repo,
                modSession,
                () => currentSession.AccountId,
                StubEvidence.Instance,
                _ => true,
                () => BppGameAuthSnapshot.ForSdk("tok-blk-1")
            );

            var peekEntered = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var peekRelease = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var fakeBridge = new FakeDesktopBridge
            {
                UiState = GhostPushUiState.Enabled,
                TapHint = true,
                VerifyTapGate = (peekEntered, peekRelease),
            };
            fakeBridge.SetBothCachedAndHostTap(
                new ExternalGhostTap(
                    "tap_blk_1",
                    locator,
                    localAccount,
                    DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds(),
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                )
            );
            var replayRuntime = new StubReplayRuntime();

            using var driver = new ExternalGhostPushDriver(
                fakeBridge,
                sync,
                new FakeRunContext(),
                () => replayRuntime,
                fullRunReplayActive: () => false,
                lobbyActive: () => true,
                Path.Combine(tempDir, "replays"),
                closeOpenPanel: () => { },
                onBattleImported: _ => { },
                sessionProbe: () => currentSession,
                liveInGameOrSpectating: () => false
            );

            driver.Tick(1.0f);
            await peekEntered.Task;

            // User disables Ghost Push locally while `VerifyTapStillCurrentAsync` is blocked in flight,
            // and host STILL returns `Valid` when released (matching real `DesktopGhostPushBridge._ioGate`
            // where in-flight `/peek-tap` completes before queued `/ack-tap`).
            Assert.True(driver.Toggle(false));
            peekRelease.TrySetResult(true);

            await WaitUntilAsync(() =>
                !driver.IsProcessingDeepLink && fakeBridge.VerifyTapReturnCount == 1
            );
            Assert.Equal(GhostTapCommitValidity.Valid, fakeBridge.LastReturnedTapValidity);
            driver.Tick(1.6f);
            Assert.Empty(replayRuntime.LaunchedBattleIds);

            // Deterministically verify the post-await `Valid` TTL expiry and cancellation guards directly
            // on `GhostDeepLinkReplayController` as well:
            var clockNow = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
            var directController = new GhostDeepLinkReplayController(
                sync,
                () => replayRuntime,
                Path.Combine(tempDir, "replays-direct"),
                () =>
                    new GhostDeepLinkReadiness(
                        IsInGameRun: false,
                        IsLobbyActive: true,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: localAccount
                    ),
                utcNow: () => clockNow,
                checkTapValidityAsync: _ =>
                {
                    clockNow = clockNow.AddMinutes(20);
                    return Task.FromResult(GhostTapCommitValidity.Valid);
                }
            );
            directController.EnqueueLocator(locator, clockNow.AddMinutes(5));
            var expiredAfterValid = await directController.TryProcessPendingAsync(
                CancellationToken.None
            );
            Assert.Equal(GhostDeepLinkOutcome.Expired, expiredAfterValid.Outcome);
            Assert.True(expiredAfterValid.IsTerminal);
            Assert.Empty(replayRuntime.LaunchedBattleIds);

            using var cancelDuringValidCts = new CancellationTokenSource();
            var cancelController = new GhostDeepLinkReplayController(
                sync,
                () => replayRuntime,
                Path.Combine(tempDir, "replays-cancel"),
                () =>
                    new GhostDeepLinkReadiness(
                        IsInGameRun: false,
                        IsLobbyActive: true,
                        HasSavedReplaySession: false,
                        IsFullRunReplayActive: false,
                        AccountId: localAccount
                    ),
                checkTapValidityAsync: _ =>
                {
                    cancelDuringValidCts.Cancel();
                    return Task.FromResult(GhostTapCommitValidity.Valid);
                }
            );
            cancelController.EnqueueLocator(locator, DateTimeOffset.UtcNow.AddMinutes(10));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                cancelController.TryProcessPendingAsync(cancelDuringValidCts.Token)
            );
            Assert.Empty(replayRuntime.LaunchedBattleIds);

            // Also verify `DesktopGhostPushBridge.VerifyTapStillCurrentAsync` offline file check:
            // an offline marker for Account A ("other-acct") does NOT invalidate Account B's ("3001") tap.json,
            // whereas a marker for "3001" DOES invalidate it!
            WriteScratchUtf8(
                Path.Combine(tempDir, "tap.json"),
                $$$"""{"tap_id":"tap_off_b","locator":"{{{locator}}}","account_id":"3001","tapped_at_ms":1790000000000,"expires_at_ms":1890000000000}"""
            );
            using var realBridge = new DesktopGhostPushBridge(tempDir);
            Assert.True(
                await realBridge.SetEnabledAsync(
                    enable: false,
                    replace: false,
                    accountId: "other-acct",
                    CancellationToken.None
                )
            );
            Assert.Equal(
                GhostTapCommitValidity.TransientlyUnavailable,
                await realBridge.VerifyTapStillCurrentAsync("tap_off_b", CancellationToken.None)
            );

            Assert.True(
                await realBridge.SetEnabledAsync(
                    enable: false,
                    replace: false,
                    accountId: "3001",
                    CancellationToken.None
                )
            );
            Assert.Equal(
                GhostTapCommitValidity.Invalidated,
                await realBridge.VerifyTapStillCurrentAsync("tap_off_b", CancellationToken.None)
            );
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

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException("Condition did not complete within test timeout.");
            await Task.Delay(15);
        }
    }

    private static void WriteScratchUtf8(string path, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        fs.Write(bytes, 0, bytes.Length);
    }

    private static string ReadScratchUtf8(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] BuildSampleGhostBundle(
        string bundleId,
        string runId,
        string battleId,
        string challengerAccount,
        string localAccount,
        byte markerByte = 1
    )
    {
        var runPayload = new RunPayloadV6
        {
            RunId = runId,
            PlayerAccountId = challengerAccount,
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
                        Day = 6,
                        Hour = 12,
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
                        Version = 1,
                        SpawnMessageBytes = [markerByte, 2, 3],
                        CombatMessageBytes = [4, 5, 6],
                        DespawnMessageBytes = [7, 8, 9],
                    },
                },
            ],
        };
        return BundleV6Codec
            .Build(
                new BundleBuildInputV6
                {
                    BundleId = bundleId,
                    RunId = runId,
                    PlayerAccountId = challengerAccount,
                    CreatedAtMs = 1_790_380_800_000,
                    RunPayload = RunPayloadV6Codec.Encode(runPayload),
                    Battles =
                    [
                        new BundleBattleProjectionV6
                        {
                            BattleId = battleId,
                            RecordedAtMs = 1_790_380_800_000,
                            Day = 6,
                            Hour = 12,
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
    }

    private sealed class LoopbackStubServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private bool _disposed;

        private LoopbackStubServer(
            TcpListener listener,
            Func<string, string?, string, (HttpStatusCode Status, string Json)> handler
        )
        {
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(handler, _cts.Token));
        }

        public int Port { get; }

        public static LoopbackStubServer Start(
            Func<string, string?, string, (HttpStatusCode Status, string Json)> handler
        )
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new LoopbackStubServer(listener, handler);
        }

        private async Task AcceptLoopAsync(
            Func<string, string?, string, (HttpStatusCode Status, string Json)> handler,
            CancellationToken ct
        )
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(
                    async () =>
                    {
                        using (client)
                        using (var stream = client.GetStream())
                        {
                            var requestBytes = new List<byte>(1024);
                            var buf = new byte[1024];
                            var headerEnd = -1;
                            while (headerEnd < 0)
                            {
                                var n = await stream.ReadAsync(buf, ct);
                                if (n <= 0)
                                    return;
                                for (var i = 0; i < n; i++)
                                    requestBytes.Add(buf[i]);
                                headerEnd = FindCrLfCrLf(requestBytes);
                            }
                            var headerText = Encoding.ASCII.GetString(
                                requestBytes.Take(headerEnd).ToArray()
                            );
                            var lines = headerText.Split("\r\n");
                            var requestParts = lines[0].Split(' ');
                            var path = requestParts.Length > 1 ? requestParts[1] : "/";
                            string? auth = null;
                            var contentLength = 0;
                            foreach (var line in lines.Skip(1))
                            {
                                var colon = line.IndexOf(':');
                                if (colon <= 0)
                                    continue;
                                var name = line[..colon].Trim();
                                var val = line[(colon + 1)..].Trim();
                                if (
                                    name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                                )
                                    auth = val;
                                else if (
                                    name.Equals(
                                        "Content-Length",
                                        StringComparison.OrdinalIgnoreCase
                                    ) && int.TryParse(val, out var parsedLen)
                                )
                                    contentLength = parsedLen;
                            }
                            var bodyStart = headerEnd + 4;
                            while (requestBytes.Count - bodyStart < contentLength)
                            {
                                var n = await stream.ReadAsync(buf, ct);
                                if (n <= 0)
                                    break;
                                for (var i = 0; i < n; i++)
                                    requestBytes.Add(buf[i]);
                            }
                            var body = Encoding.UTF8.GetString(
                                requestBytes.Skip(bodyStart).Take(contentLength).ToArray()
                            );
                            var (status, json) = handler(path, auth, body);
                            var respBody = Encoding.UTF8.GetBytes(json);
                            var respHeader = Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 {(int)status} {status}\r\nContent-Type: application/json\r\nContent-Length: {respBody.Length}\r\nConnection: close\r\n\r\n"
                            );
                            await stream.WriteAsync(respHeader, ct);
                            await stream.WriteAsync(respBody, ct);
                        }
                    },
                    ct
                );
            }
        }

        private static int FindCrLfCrLf(List<byte> bytes)
        {
            for (var i = 0; i <= bytes.Count - 4; i++)
            {
                if (
                    bytes[i] == '\r'
                    && bytes[i + 1] == '\n'
                    && bytes[i + 2] == '\r'
                    && bytes[i + 3] == '\n'
                )
                    return i;
            }
            return -1;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
                return;
            _disposed = true;
            _cts.Cancel();
            try
            {
                _listener.Stop();
            }
            catch { }
            try
            {
                await _acceptLoop;
            }
            catch { }
            _cts.Dispose();
        }
    }

    private sealed class FakeDesktopBridge : IExternalGhostPushBridge
    {
        private readonly SemaphoreSlim _ioGate = new(1, 1);
        public bool IsAvailable { get; set; } = true;
        public GhostPushUiState UiState { get; set; } = GhostPushUiState.Disabled;
        public ExternalGhostTap? CachedTap { get; set; }
        public ExternalGhostTap? HostLiveTap { get; set; }
        public bool TapHint { get; set; }
        public (
            TaskCompletionSource<bool> Entered,
            TaskCompletionSource<bool> Release
        )? VerifyTapGate { get; set; }
        public GhostTapCommitValidity? LastReturnedTapValidity { get; private set; }
        public int VerifyTapReturnCount { get; private set; }
        public List<ExternalGhostSessionSnapshot> SyncedSessions { get; } = new();
        public List<(bool Enable, bool Replace, string? AccountId)> ToggleCalls { get; } = new();
        public List<string> AckedTapIds { get; } = new();

        public void SetBothCachedAndHostTap(ExternalGhostTap? tap)
        {
            CachedTap = tap;
            HostLiveTap = tap;
        }

        public GhostPushUiState ReadUiState(string? currentAccountId) => UiState;

        public ExternalGhostTapPeek PeekTap() =>
            !IsAvailable ? new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.Unavailable)
            : CachedTap == null ? new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.None)
            : new ExternalGhostTapPeek(ExternalGhostTapPeekStatus.Present, CachedTap);

        public Task<bool> HasTapHintAsync(CancellationToken ct) => Task.FromResult(TapHint);

        public async Task<GhostTapCommitValidity> VerifyTapStillCurrentAsync(
            string expectedTapId,
            CancellationToken ct
        )
        {
            await _ioGate.WaitAsync(CancellationToken.None);
            try
            {
                GhostTapCommitValidity computed;
                if (!IsAvailable)
                {
                    computed = GhostTapCommitValidity.TransientlyUnavailable;
                }
                else
                {
                    CachedTap = HostLiveTap;
                    var valid =
                        HostLiveTap != null
                        && string.Equals(
                            HostLiveTap.TapId,
                            expectedTapId,
                            StringComparison.Ordinal
                        );
                    computed = valid
                        ? GhostTapCommitValidity.Valid
                        : GhostTapCommitValidity.Invalidated;
                }
                if (VerifyTapGate is { } gate)
                {
                    VerifyTapGate = null;
                    gate.Entered.TrySetResult(true);
                    await gate.Release.Task;
                }
                LastReturnedTapValidity = computed;
                VerifyTapReturnCount++;
                return computed;
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public Task<ExternalGhostSyncOutcome> SyncSessionAsync(
            ExternalGhostSessionSnapshot session,
            CancellationToken ct
        )
        {
            SyncedSessions.Add(session);
            TapHint = false;
            CachedTap = HostLiveTap;
            return Task.FromResult(new ExternalGhostSyncOutcome(true, false));
        }

        public Task<bool> SetEnabledAsync(
            bool enable,
            bool replace,
            string? accountId,
            CancellationToken ct
        )
        {
            ToggleCalls.Add((enable, replace, accountId));
            UiState = enable ? GhostPushUiState.Enabled : GhostPushUiState.Disabled;
            return Task.FromResult(true);
        }

        public async Task<bool> TryAckTapAsync(string tapId, CancellationToken ct)
        {
            await _ioGate.WaitAsync(ct);
            try
            {
                AckedTapIds.Add(tapId);
                if (HostLiveTap?.TapId == tapId)
                    HostLiveTap = null;
                if (CachedTap?.TapId == tapId)
                    CachedTap = null;
                return true;
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public void Dispose() => _ioGate.Dispose();
    }

    private sealed class DynamicHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }

    private sealed class AsyncDynamicHttpHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> respond
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => respond(request);
    }

    private sealed class MemoryStore : IBppSettingsStore
    {
        public ISetting<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description,
            SettingRange<T>? acceptableRange = null
        )
            where T : IComparable => new Setting<T> { Value = defaultValue };

        private sealed class Setting<T> : ISetting<T>
        {
            public T Value { get; set; } = default!;
        }
    }

    private sealed class StubReplayRuntime : ISavedReplayRuntime
    {
        public List<string> LaunchedBattleIds { get; } = new();
        public List<byte> LaunchedMarkerBytes { get; } = new();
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
            CombatReplayPlaybackSource source
        )
        {
            LaunchedBattleIds.Add(battleManifest.BattleId);
            LaunchedMarkerBytes.Add(payload.SpawnMessageBytes[0]);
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

        public IDisposable AcquirePayloadMaintenance() => NoopLease.Instance;

        private sealed class NoopLease : IDisposable
        {
            public static NoopLease Instance { get; } = new();

            public void Dispose() { }
        }
    }

    private sealed class FakeRunContext : IRunContext
    {
        public bool IsInGameRun { get; set; }
        public string? CurrentServerRunId { get; set; }
        public RunExitKind LastRunExitKind { get; set; }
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
