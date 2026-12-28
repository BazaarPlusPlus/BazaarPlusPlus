using System.Diagnostics;
using Architecture.Tests;
using BazaarPlusPlus.Android;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.CombatReplay.Bootstrap;
using BazaarPlusPlus.Android.CombatReplay.PlaybackUi;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Game.PvpBattles.Persistence;
using BazaarPlusPlus.Storage.Paths;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Microsoft.Data.Sqlite;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidReplayHostRuleTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 0, 0, 0, TimeSpan.Zero);

    private readonly string _dataRoot = Path.Combine(
        Path.GetTempPath(),
        "bpp-android-replay-" + Guid.NewGuid().ToString("N")
    );

    public AndroidReplayHostRuleTests() => Directory.CreateDirectory(_dataRoot);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dataRoot, recursive: true);
    }

    [Fact]
    public void Full_run_targets_use_string_card_lookups_only()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );
        var calls = host.GetTypes()
            .Where(type =>
                type.FullName.Contains("AndroidFullRunReplayHost", StringComparison.Ordinal)
                || type.FullName.Contains(
                    "AndroidFullRunReplayHighlightAdapter",
                    StringComparison.Ordinal
                )
            )
            .SelectMany(type => type.Methods)
            .Where(method => method.HasBody)
            .SelectMany(method => method.Body.Instructions)
            .Select(i => i.Operand)
            .OfType<MethodReference>()
            .ToArray();
        Assert.DoesNotContain(
            calls,
            call =>
                call.DeclaringType.Name is "InstanceId" or "RunConfigurationCache"
                || (
                    call.DeclaringType.FullName.Contains("Dictionary`2<", StringComparison.Ordinal)
                    && call.DeclaringType.FullName.Contains("InstanceId", StringComparison.Ordinal)
                    && call.Parameters.Count != 0
                )
        );
        foreach (var name in new[] { "ContainsCard", "GetCard" })
            Assert.Contains(
                calls,
                call =>
                    call.DeclaringType.Name == "Data"
                    && call.Name == name
                    && call.Parameters[0].ParameterType.FullName == "System.String"
            );
    }

    [Fact]
    public void Full_run_syncs_cards_before_presentation_and_suppresses_completion()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );
        var replay = host.Types.Single(t => t.Name == "AndroidFullRunReplayHost");
        using var core = ModuleDefinition.ReadModule(
            typeof(FullRunReplaySession).Assembly.Location
        );
        var coordinator = core.Types.Single(t =>
            t.Name == typeof(FullRunReplayHostCoordinator<,>).Name
        );
        Assert.Equal(coordinator.FullName, replay.BaseType.GetElementType().FullName);

        static MethodReference[] Calls(TypeDefinition type, string name)
        {
            var method =
                type.Methods.FirstOrDefault(m =>
                    m.Name == name
                    && !m.CustomAttributes.Any(a =>
                        a.AttributeType.Name == "AsyncStateMachineAttribute"
                    )
                )
                ?? type.NestedTypes.Single(t =>
                        t.Name.StartsWith("<" + name + ">", StringComparison.Ordinal)
                    )
                    .Methods.Single(m => m.Name == "MoveNext");
            return method
                .Body.Instructions.Select(i => i.Operand)
                .OfType<MethodReference>()
                .ToArray();
        }
        Assert.Equal(
            [
                "SyncItems",
                "ReconcilePresentationAfterStateSyncAsync",
                "RebuildSkillPresentationAsync",
                "SetReadOnlyInspectionMode",
            ],
            Calls(replay, "ReconcileAsync")
                .Select(c => c.Name)
                .Where(n =>
                    n
                        is "SyncItems"
                            or "ReconcilePresentationAfterStateSyncAsync"
                            or "RebuildSkillPresentationAsync"
                            or "SetReadOnlyInspectionMode"
                )
        );
        foreach (var name in new[] { "BootstrapAsync", "ReleaseScene" })
            Assert.Contains(Calls(replay, name), c => c.Name == "SetReadOnlyInspectionMode");
        Assert.Contains(Calls(coordinator, "StartRunSceneAsync"), c => c.Name == "BootstrapAsync");
        Assert.Contains(Calls(coordinator, "ExitRunSceneAsync"), c => c.Name == "ReleaseScene");
        var sanitize = Calls(replay, "SanitizeSimEvents");
        Assert.Contains(
            sanitize,
            c =>
                c is GenericInstanceMethod cast
                && cast.GenericArguments.Any(t => t.Name == "GameSimEventRunCompleted")
        );
        Assert.Contains(sanitize, c => c.Name == "RemoveAt");
        Assert.Contains(Calls(coordinator, "ApplyStepAsync"), c => c.Name == "ApplyFrameAsync");
        Assert.Contains(Calls(replay, "ApplyFrameAsync"), c => c.Name == "SanitizeSimEvents");
        Assert.Contains(Calls(coordinator, "PlayPvpCombatAsync"), c => c.Name == "DecodeCombat");
        // The coordinator decodes on a worker when this is true. The IL2CPP serializer must not.
        Assert.Equal(
            "ldc.i4.0",
            replay
                .Methods.Single(m => m.Name == "get_CanDecodeOffThread")
                .Body.Instructions[0]
                .OpCode.Name
        );
        Assert.Contains(Calls(coordinator, "PlayPveCombatAsync"), c => c.Name == "DecodePveCombat");
        Assert.Equal(2, Calls(replay, "DecodePveCombat").Count(c => c.Name == "SanitizeSimEvents"));
        Assert.Contains(Calls(replay, "InjectAndWaitAsync"), c => c.Name == "set_SimPvpOpponent");
        Assert.Contains(
            Calls(replay, "InjectAndWaitAsync"),
            c => c.Name == "RestoreMonsterPortraitAsync"
        );
        var portrait = Calls(replay, "RestoreMonsterPortraitAsync");
        string[] restore =
        [
            "MonsterPortraitToRestore",
            "SetEncounter",
            "HasEncounterCard",
            "GetOrCreateCard",
            "set_LeftSocketId",
            "EnsureCurrentEncounterPortraitAsync",
        ];
        Assert.Equal(restore, portrait.Select(c => c.Name).Where(restore.Contains));
        Assert.Contains(Calls(replay, "get_CombatStatus"), c => c.Name == "get_State");
        Assert.Equal(2, Calls(replay, "DecodeCombat").Count(c => c.Name == "SanitizeSimEvents"));
        foreach (
            var name in new[]
            {
                "ApplyStepAsync",
                "ResetToStepAsync",
                "PlayPvpCombatAsync",
                "PlayPveCombatAsync",
                "ExitRunSceneAsync",
            }
        )
            Assert.Contains(
                Calls(coordinator, name),
                c => c.Name == "Clear" && c.DeclaringType.Name == nameof(IFullRunReplayHighlight)
            );
        foreach (
            var name in new[]
            {
                "ApplyFrameAsync",
                "ResetVisualsAsync",
                "SetStorageOpenAsync",
                "ReconcileAsync",
                "LeaveCombatAsync",
            }
        )
            Assert.Contains(
                Calls(replay, name),
                c => c.DeclaringType.Name == "Il2CppTasks" && c.Name == "AwaitAsync"
            );
    }

    [Fact]
    public void Full_run_native_ui_uses_3d_highlight_layer_149_and_hides_touch_shortcuts()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );

        var highlightCalls = host.GetTypes()
            .Where(type =>
                type.FullName.Contains(
                    "AndroidFullRunReplayHighlightAdapter",
                    StringComparison.Ordinal
                )
            )
            .SelectMany(type => type.Methods)
            .Where(method => method.HasBody)
            .SelectMany(method => method.Body.Instructions)
            .Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        foreach (
            var expected in new[]
            {
                "EncounterCardVFXController.get_highlightEffect",
                "EncounterCardVFXController.OnHoverEnter",
                "EncounterCardVFXController.OnHoverExit",
                "CardVFXController.PlayHintEffectVFX",
                "CardVFXController.StopHintEffectVFX",
                "ParticleSystem.get_isPlaying",
                "ParticleSystem.Play",
                "FocusIndicator.get_icon",
                "FocusIndicator.get__worldTarget",
                "FocusIndicator.Show",
                "FocusIndicator.Hide",
            }
        )
            Assert.Contains(expected, highlightCalls);

        Assert.Contains(
            host.Types,
            t => t.FullName == "BazaarPlusPlus.Mobile.Ui.NativeSkinArtChange"
        );
        var hudType = host.Types.Single(t => t.Name == "TouchFullRunReplayHud");
        var sortingOrder = hudType.Fields.Single(f => f.Name == "SortingOrder");
        Assert.Equal(149, sortingOrder.Constant);

        var hudCalls = hudType
            .Methods.Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions)
            .Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        foreach (
            var expected in new[]
            {
                "TouchPlates.TryLoad",
                "TouchHistoryBadges.TryLoad",
                "TouchRoundControl.Create",
                "TouchHudLayout.FullRunReplay",
                "NativeSkin.Frame",
                "NativeSkin.Select",
                "NativeSkin.Tag",
                "NativeSkinArtChange.HasLostBuiltSprite",
                "NativeSkinArtChange.NeedsRebuild",
                "TouchHudLayout.FullRunRow",
                "FullRunReplayDrawerState.get_ShowAction",
                "FullRunReplayHudSnapshot.get_StepProgress",
                "FullRunProgressBar.Set",
                "FullRunProgressBar.Tick",
                "FullRunReplayDrawerState.Toggle",
                "FullRunReplayDrawerState.OnPhaseChanged",
                "UiActions.OnTap",
                "UiActions.Run",
            }
        )
            Assert.Contains(expected, hudCalls);
        // Never tie canvas rebuilds to NativeSkin.NeedsRefresh (infinite rebuild when TagFrame is absent).
        Assert.DoesNotContain("NativeSkin.get_NeedsRefresh", hudCalls);

        var shortcutsTick = host
            .Types.Single(t => t.Name == "TouchShortcuts")
            .Methods.Single(m => m.Name == "Tick")
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        Assert.Contains("FullRunReplayGuard.get_IsActive", shortcutsTick);
        Assert.Contains("TouchShortcuts.Hide", shortcutsTick);
    }

    [Fact]
    public void Il2cpp_unity_liveness_checks_was_collected_before_unity_null_operator()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );

        void AssertWasCollectedBeforeUnityNull(string typeName, string methodName)
        {
            var method = host
                .Types.Single(t => t.Name == typeName)
                .Methods.Single(m => m.Name == methodName);
            var calls = method
                .Body.Instructions.Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
                .ToList();
            var wasCollectedIndex = calls.FindIndex(c =>
                c.EndsWith(".get_WasCollected", StringComparison.Ordinal)
            );
            var unityOpIndex = calls.FindIndex(c => c == "Object.op_Inequality");
            Assert.True(
                wasCollectedIndex >= 0,
                $"{typeName}.{methodName} must check WasCollected."
            );
            Assert.True(
                unityOpIndex > wasCollectedIndex,
                $"{typeName}.{methodName} must check WasCollected ({wasCollectedIndex}) strictly before UnityEngine.Object.op_Inequality ({unityOpIndex})."
            );
        }

        AssertWasCollectedBeforeUnityNull("AndroidMobilePlatform", "IsAlive");
        AssertWasCollectedBeforeUnityNull("AndroidNativeArt", "Alive");
        AssertWasCollectedBeforeUnityNull("AndroidFullRunReplayHighlightAdapter", "IsUnityAlive");

        var tryReadSkin = host
            .Types.Single(t => t.Name == "TouchFullRunReplayHud")
            .Methods.Single(m => m.Name == "TryReadChangedSkinArt")
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        Assert.Contains("IMobilePlatformPort.IsAlive", tryReadSkin);
        Assert.DoesNotContain("Object.op_Inequality", tryReadSkin);

        var nativeArtCtor = host
            .Types.Single(t => t.Name == "AndroidNativeArt")
            .Methods.Single(m => m.Name == ".ctor")
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        Assert.Contains("Time.get_unscaledTime", nativeArtCtor);
    }

    [Fact]
    public void Replay_silently_overrides_only_menu_and_restores_run_before_refresh()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );
        var scope = host.Types.Single(t => t.Name == nameof(AndroidReplayPlayerHeroOverride));
        foreach (var method in new[] { "Apply", "Restore" })
        {
            var body = scope.Methods.Single(m => m.Name == method).Body.Instructions;
            var calls = body.Select(i => i.Operand).OfType<MethodReference>().ToArray();
            Assert.DoesNotContain(
                calls,
                m =>
                    m.DeclaringType.Name is "ClientCache" or "RunConfigurationCache"
                    || m.Name is "get_SelectedHero" or "Save"
            );
            var setter = Assert.Single(body, i => i.Operand is MethodReference { Name: "SetHero" });
            Assert.Equal(Code.Ldc_I4_0, setter.Previous.OpCode.Code);
            var capture = method.StartsWith("Apply", StringComparison.Ordinal);
            Assert.Contains(
                body,
                i =>
                    i.OpCode.Code == (capture ? Code.Stfld : Code.Ldfld)
                    && i.Operand is FieldReference { Name: "_originalRunHero" }
            );
            if (capture)
            {
                Assert.Contains(
                    calls,
                    m => m.DeclaringType.Name == "Player" && m.Name == "get_Hero"
                );
                Assert.Equal("Restore", calls.First().Name);
            }
            else
                Assert.Equal(
                    ["set_Hero", "RefreshPlayerPortraitAsync"],
                    calls
                        .Select(m => m.Name)
                        .Where(n => n is "set_Hero" or "RefreshPlayerPortraitAsync")
                );
        }
        var prepare = host
            .Types.Single(t => t.Name == "AndroidSavedReplayStart")
            .Methods.Single(m => m.Name == "Prepare");
        var prepareCalls = prepare
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>();
        Assert.Equal(
            ["Apply", "ResetRunData"],
            prepareCalls.Where(m => m.DeclaringType.Name == scope.Name).Select(m => m.Name)
        );
        Assert.DoesNotContain(prepareCalls, m => m.Name == "set_Hero");
        string[] Calls(string method) =>
            scope
                .Methods.Single(m => m.Name == method)
                .Body.Instructions.Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(m => m.Name)
                .ToArray();
        Assert.Equal(["ResetRunData", "ApplyRunHero"], Calls("ResetRunData"));
        Assert.Contains("set_Hero", Calls("ApplyRunHero"));
        Assert.Equal(
            ["ApplyRunHero", "RefreshPlayerPortraitAsync"],
            Calls("RefreshWarmBoardAsync")
                .Where(n => n is "ApplyRunHero" or "RefreshPlayerPortraitAsync")
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Common")]
    [InlineData("UnknownHero")]
    [InlineData("999")]
    public void Invalid_replay_hero_is_ignored(string? id) =>
        Assert.False(ReplayIdentity.TryParseHero(id, EHero.Common, out _));

    [Fact]
    public void Replay_resolves_the_dragons_alias()
    {
        Assert.True(ReplayIdentity.TryParseHero("TheDragons", EHero.Common, out var hero));
        Assert.True(
            AndroidCardFacets.Hero.TryToSource(
                BazaarPlusPlus.Core.Cards.CardHero.TheDragons,
                out var expected
            )
        );
        Assert.Equal(expected, hero);
    }

    [Fact]
    public void Lobby_replay_installs_app_state_before_manager_setup_and_native_init()
    {
        var host = CompiledAssembly.Load(CompiledArtifacts.Metadata("BppAndroidHostAssembly"));

        void AssertOrder(string owner, string method, params string[] expected)
        {
            var calls = host
                .Types.Single(t => t.Name == owner)
                .MethodClosure(method)
                .Single(m => m.Name == "MoveNext")
                .Instructions.Where(i => i.OpCode is "call" or "callvirt")
                .Select(i => $"{i.TargetType?.Name}.{i.TargetMember}");
            if (method == "BootstrapManagersAsync")
                Assert.DoesNotContain("Data.ResetRunData", calls);
            Assert.Equal(expected, calls.Where(expected.Contains));
        }

        AssertOrder(
            nameof(AndroidReplayBootstrap),
            "EnsureBootstrapReadyAsync",
            "AndroidReplayBootstrap.IsBootstrapReady",
            "AndroidReplayPlayerHeroOverride.RefreshWarmBoardAsync",
            "Data.ResetRunData",
            "AndroidReplayGameServices.EnsureAppStateHandlersInitialized",
            "AndroidReplayGameServices.BootstrapManagersAsync"
        );
        AssertOrder(
            nameof(AndroidSavedReplayStart),
            "BootstrapAsync",
            "AndroidReplayBootstrap.EnsureBootstrapReadyAsync",
            "AndroidReplayPlayerHeroOverride.MarkWarmBoard"
        );
        AssertOrder(
            nameof(AndroidReplayPlayerHeroOverride),
            "RefreshPlayerPortraitAsync",
            "Il2CppObjectBase.get_WasCollected",
            "Object.op_Inequality",
            "BoardManager.RefreshPlayerPortraitAsync",
            "Il2CppTasks.AwaitAsync"
        );
        AssertOrder(
            nameof(AndroidReplayGameServices),
            "BootstrapManagersAsync",
            "Run.get_Player",
            "Player.set_Hero",
            "BoardBuilder.SetUpBoard",
            "AndroidReplayGameServices.EnsureAppStateHandlersInitialized",
            "GameServiceManager.Init"
        );
    }

    [Fact]
    public void The_presentation_wait_names_what_blocks_it_now_and_what_blocked_it_last()
    {
        var blockers = new AndroidReplayPresentationBlockers();
        Assert.Equal("none", blockers.Current);
        Assert.Equal("none", blockers.LastBlocked);

        Assert.False(blockers.Observe(["carpet_unrolling", "cards_to_reveal"], 100));
        Assert.False(blockers.Observe(["cards_to_reveal"], 4200));
        Assert.Equal("cards_to_reveal", blockers.Current);
        Assert.Equal("cards_to_reveal=4200,carpet_unrolling=100", blockers.LastBlocked);

        Assert.True(blockers.Observe([], 4300));
        Assert.Equal("none", blockers.Current);
        Assert.Equal("cards_to_reveal=4200,carpet_unrolling=100", blockers.LastBlocked);
    }

    [Fact]
    public void A_capture_under_a_held_playback_lease_returns_and_saves_the_battle_without_its_payload()
    {
        var (store, files) = Stores();
        var gate = new ReplayPayloadOperationGate();
        using var playback = gate.TryAcquirePlayback();
        Assert.NotNull(playback);

        var clock = Stopwatch.StartNew();
        var outcome = AndroidPvpBattleCapture.Persist(
            gate,
            new PvpBattleCatalog(store),
            files,
            Battle("during-replay"),
            ReplayMessages.Payload("during-replay"),
            TimeSpan.FromMilliseconds(50)
        );

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"blocked {clock.Elapsed}");
        Assert.False(outcome.LeaseHeld);
        Assert.False(outcome.ReplaySaved);
        Assert.Empty(files.ListBattleIds());
        Assert.Equal(
            ReplayPayloadState.Missing,
            store
                .ListReplayMaintenanceInventory()
                .Single(record => record.BattleId == "during-replay")
                .PayloadState
        );
    }

    [Fact]
    public void A_capture_with_the_gate_free_saves_the_payload_before_its_battle()
    {
        var (store, files) = Stores();
        var gate = new ReplayPayloadOperationGate();

        var outcome = AndroidPvpBattleCapture.Persist(
            gate,
            new PvpBattleCatalog(store),
            files,
            Battle("live"),
            ReplayMessages.Payload("live"),
            AndroidPvpBattleCapture.LeaseWait
        );

        Assert.True(outcome.LeaseHeld);
        Assert.True(outcome.ReplaySaved);
        Assert.Equal(new[] { "live" }, files.ListBattleIds());
        Assert.NotNull(gate.TryAcquirePlayback());
    }

    [Fact]
    public void A_missing_payload_still_saves_battle_facts_before_the_run_row_exists()
    {
        var (store, files) = Stores();
        using var gate = new ReplayPayloadOperationGate();
        var battle = Battle("no-payload");
        battle.RunId = "run-at-capture";
        var outcome = AndroidPvpBattleCapture.Persist(
            gate,
            new PvpBattleCatalog(store),
            files,
            battle,
            null,
            TimeSpan.Zero
        );
        Assert.False(outcome.ReplaySaved);
        Assert.NotNull(store.TryLoad(battle.BattleId));
        Assert.Null(store.TryLoad(battle.BattleId)!.RunId);
        Assert.Equal("run-at-capture", PvpBattleCatalog.Recorded(battle).RunId);
        Assert.Equal(
            ReplayPayloadState.Missing,
            Assert.Single(store.ListReplayMaintenanceInventory()).PayloadState
        );
    }

    [Fact]
    public void A_failed_payload_write_keeps_battle_facts_and_releases_the_lease()
    {
        var (store, _) = Stores();
        var blockedPath = Path.Combine(_dataRoot, "blocked");
        var files = new CombatReplayPayloadStore(blockedPath);
        Directory.Delete(blockedPath);
        File.WriteAllText(blockedPath, "occupies directory path");
        using var gate = new ReplayPayloadOperationGate();
        var battle = Battle("file-failed");
        var outcome = AndroidPvpBattleCapture.Persist(
            gate,
            new PvpBattleCatalog(store),
            files,
            battle,
            ReplayMessages.Payload(battle.BattleId),
            TimeSpan.Zero
        );
        Assert.False(outcome.ReplaySaved);
        Assert.NotNull(store.TryLoad(battle.BattleId));
        Assert.Equal(
            ReplayPayloadState.Missing,
            Assert.Single(store.ListReplayMaintenanceInventory()).PayloadState
        );
        using var lease = gate.TryAcquirePlayback();
        Assert.NotNull(lease);
    }

    [Fact]
    public void During_a_replay_the_intake_keeps_messages_out_of_the_battle_capture_only()
    {
        var live = AndroidReplayGuard.Decide(replayActive: false);
        var replay = AndroidReplayGuard.Decide(replayActive: true);

        Assert.True(live.CaptureBattle);
        Assert.False(replay.CaptureBattle);
        Assert.True(live.PublishRunInitialized);
        Assert.True(replay.PublishRunInitialized);
    }

    [Fact]
    public void The_guard_reads_no_replay_without_a_runtime_and_a_failing_source_as_none()
    {
        var previous = AndroidReplayGuard.IsActiveSource;
        try
        {
            AndroidReplayGuard.IsActiveSource = null;
            Assert.False(AndroidReplayGuard.IsActive);
            AndroidReplayGuard.IsActiveSource = static () => throw new InvalidOperationException();
            Assert.False(AndroidReplayGuard.IsActive);
            AndroidReplayGuard.IsActiveSource = static () => true;
            Assert.True(AndroidReplayGuard.IsActive);
        }
        finally
        {
            AndroidReplayGuard.IsActiveSource = previous;
        }
    }

    [Fact]
    public void The_template_index_reads_the_ids_of_the_game_data_cards_table()
    {
        Directory.CreateDirectory(_dataRoot);
        var path = Path.Combine(_dataRoot, "GameData.db");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE cards (Id TEXT NOT NULL PRIMARY KEY, Data BLOB NOT NULL) STRICT, WITHOUT ROWID;"
                + $"INSERT INTO cards VALUES ('{first}', x'7b7d'), ('{second}', x'7b7d'), ('not-a-guid', x'7b7d');";
            command.ExecuteNonQuery();
        }

        var ids = AndroidCardTemplateIndex.ReadTemplateIds(path);

        Assert.Equal(new[] { first, second }.Order(), ids.Order());
    }

    [Fact]
    public async Task The_template_index_counts_every_template_until_frozen_then_only_known_ones()
    {
        var index = new AndroidCardTemplateIndex();
        var known = Guid.NewGuid();
        var unknown = Guid.NewGuid();

        Assert.False(index.IsBuilt);
        Assert.True(index.Contains(unknown));

        index.Freeze([known], IntPtr.Zero);

        Assert.True(index.IsBuilt);
        Assert.Equal(1, index.Count);
        Assert.True(index.Contains(known));
        Assert.False(index.Contains(unknown));
        Assert.True(await Task.Run(() => index.Contains(known)));
    }

    [Fact]
    public void The_presentation_tracker_records_only_while_a_replay_injects()
    {
        var tracker = Tracker();
        tracker.Track(new FakeTask());
        using (tracker.BeginTracking())
        {
            Assert.Equal(ReplayPresentationState.Settled, tracker.Observe());
            var item = new FakeTask();
            tracker.Track(item);
            Assert.Equal(ReplayPresentationState.Pending, tracker.Observe());
            item.Completed = true;
            Assert.Equal(ReplayPresentationState.Settled, tracker.Observe());
            tracker.Track(new FakeTask { Completed = true, Faulted = true });
            Assert.Equal(ReplayPresentationState.Faulted, tracker.Observe());
        }
        Assert.False(tracker.IsTracking);
        Assert.Throws<InvalidOperationException>(() => tracker.Observe());
    }

    [Fact]
    public async Task The_presentation_wait_ends_after_the_tasks_settle_and_a_render_boundary()
    {
        var pump = new AndroidMainThread();
        pump.Capture();
        var tracker = Tracker();
        using var scope = tracker.BeginTracking();
        var item = new FakeTask();
        tracker.Track(item);

        Task wait;
        using (pump.Enter())
            wait = tracker.WaitAsync(pump, TimeSpan.FromSeconds(30));
        for (var frame = 0; frame < 3; frame++)
            pump.Tick();
        Assert.False(wait.IsCompleted);

        item.Completed = true;
        for (var frame = 0; frame < 8 && !wait.IsCompleted; frame++)
            pump.Tick();

        await wait.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_faulted_presentation_task_fails_the_wait()
    {
        var pump = new AndroidMainThread();
        pump.Capture();
        var tracker = Tracker();
        using var scope = tracker.BeginTracking();
        tracker.Track(new FakeTask { Completed = true, Faulted = true });

        Task wait;
        using (pump.Enter())
            wait = tracker.WaitAsync(pump, TimeSpan.FromSeconds(30));
        for (var frame = 0; frame < 4 && !wait.IsCompleted; frame++)
            pump.Tick();

        await Assert.ThrowsAsync<InvalidOperationException>(() => wait);
    }

    [Fact]
    public void Touch_full_run_hud_tracks_late_vault_bounds_and_patches_guard_was_collected()
    {
        using var host = ModuleDefinition.ReadModule(
            CompiledArtifacts.Metadata("BppAndroidHostAssembly")
        );

        var hud = host.Types.Single(t => t.Name == "TouchFullRunReplayHud");
        var tickCalls = hud
            .Methods.Single(m => m.Name == "Tick")
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => c.Name)
            .ToArray();
        Assert.Contains("ReadVaultBounds", tickCalls);
        Assert.Contains("BuildLayoutKey", tickCalls);

        var readVaultCalls = hud
            .Methods.Single(m => m.Name == "ReadVaultBounds")
            .Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>()
            .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
            .ToArray();
        Assert.Contains("Time.get_unscaledTime", readVaultCalls);
        Assert.Contains("IMobilePlatformPort.TryReadVault", readVaultCalls);

        foreach (
            var (typeName, methodName) in new[]
            {
                ("AndroidFullRunDividerPatch", "Postfix"),
                ("AndroidFullRunRevealPatch", "CanAnimate"),
                ("AndroidFullRunEncounterPatch", "Prefix"),
                ("AndroidFullRunCarpetPatch", "Postfix"),
            }
        )
        {
            var calls = host
                .Types.Single(t => t.Name == typeName)
                .Methods.Single(m => m.Name == methodName)
                .Body.Instructions.Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(c => $"{c.DeclaringType.Name}.{c.Name}")
                .ToList();
            var wasCollected = calls.FindIndex(c =>
                c.EndsWith(".get_WasCollected", StringComparison.Ordinal)
            );
            var unityNull = calls.FindIndex(c =>
                c is "Object.op_Inequality" or "Object.op_Equality"
            );
            Assert.True(wasCollected >= 0, $"{typeName}.{methodName} must check WasCollected.");
            Assert.True(
                unityNull > wasCollected,
                $"{typeName}.{methodName} must check WasCollected ({wasCollected}) before Unity null check ({unityNull})."
            );
        }
    }

    private static AndroidReplayPresentationTasks<FakeTask> Tracker() =>
        new(task => task.Completed, task => task.Faulted);

    private (PvpBattleSqliteStore Store, CombatReplayPayloadStore Files) Stores() =>
        (
            new PvpBattleSqliteStore(
                PathConstants.RunLogDatabase(_dataRoot),
                AndroidComposition.DatabaseOptions
            ),
            new CombatReplayPayloadStore(PathConstants.CombatReplays(_dataRoot))
        );

    private static PvpBattleManifest Battle(string battleId) =>
        new()
        {
            BattleId = battleId,
            RecordedAtUtc = Now,
            CombatKind = "PVPCombat",
            Participants = new PvpBattleParticipants(),
            Outcome = new PvpBattleOutcome(),
            Snapshots = new PvpBattleSnapshots(),
        };

    private sealed class FakeTask
    {
        public bool Completed { get; set; }

        public bool Faulted { get; set; }
    }
}
