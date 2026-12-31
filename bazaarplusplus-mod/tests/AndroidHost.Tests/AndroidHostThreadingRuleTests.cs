#nullable enable
using System.Reflection;
using Architecture.Tests;
using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;

namespace AndroidHost.Tests;

// These calls can resume outside the Android main-thread pump and cause native faults on device.
public sealed class AndroidHostThreadingRuleTests
{
    private static readonly Lazy<CompiledAssembly> Host = new(() =>
        CompiledAssembly.Load(
            typeof(AndroidHostThreadingRuleTests)
                .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
                .Value!
        )
    );

    [Fact]
    public void Low_memory_callback_only_signals_the_main_thread()
    {
        var methods = Host
            .Value.Types.Single(type =>
                type.FullName == "BazaarPlusPlus.Android.Game.AndroidPowerGovernor"
            )
            .Methods;
        var callback = methods.Single(method => method.Name == "OnLowMemory");
        var call = Assert.Single(
            callback.Instructions,
            op => op.OpCode.StartsWith("call", StringComparison.Ordinal)
        );
        Assert.True(call.Targets("System.Threading.Interlocked", "Exchange"));
        var tick = methods.Single(method => method.Name == "Tick").Instructions;
        Assert.Contains(
            tick,
            op =>
                op.Targets("BazaarPlusPlus.Android.Game.AndroidPowerGovernor", "TryHandleLowMemory")
        );
        Assert.Contains(
            tick,
            op =>
                op.Targets("BazaarPlusPlus.Android.Game.AndroidPowerGovernor", "UnloadUnusedAssets")
        );
        Assert.Contains(
            methods.Single(method => method.Name == "UnloadUnusedAssets").Instructions,
            op => op.Targets("UnityEngine.Resources", "UnloadUnusedAssets")
        );
    }

    [Fact]
    public void No_game_task_is_awaited_outside_the_il2cpp_task_bridge()
    {
        var violations = Host
            .Value.Types.SelectMany(type => type.Methods)
            .SelectMany(method =>
                method
                    .Instructions.Where(instruction =>
                        instruction.IsMemberAccess
                        && instruction.TargetType is { } target
                        && (
                            target.Namespace == "Il2CppSystem.Runtime.CompilerServices"
                            || (
                                target.Namespace == "Il2CppSystem.Threading.Tasks"
                                && instruction.TargetMember
                                    is "GetAwaiter"
                                        or "ConfigureAwait"
                                        or "ContinueWith"
                                        or "Wait"
                            )
                        )
                    )
                    .Select(instruction => $"{method}: {instruction}")
            )
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Await game tasks through Il2CppTasks.AwaitAsync:\n  " + string.Join("\n  ", violations)
        );
    }

    [Fact]
    public void Dual_emblem_art_requests_capture_the_android_main_thread()
    {
        const string display = "BazaarPlusPlus.Android.Game.AndroidRankDisplay";
        const string pump = "BazaarPlusPlus.Android.Host.AndroidMainThread";
        var calls = Host
            .Value.Types.Single(type => type.FullName == display)
            .Methods.Single(method => method.Name == "RefreshPlaque")
            .Instructions.ToList();
        var enter = calls.FindIndex(op => op.Targets(pump, "Enter"));
        var dispose = calls.FindLastIndex(op => op.TargetMember == "Dispose");

        Assert.True(enter >= 0 && dispose > enter, "Rank art needs a main-thread scope.");
        var scoped = calls.GetRange(enter + 1, dispose - enter - 1);
        Assert.Contains(scoped, op => op.Targets(display, "RequestRankArt"));
        Assert.Contains(scoped, op => op.Targets(display, "RequestHeroArt"));
    }

    [Fact]
    public void Replay_and_history_code_never_moves_work_onto_the_pool_or_joins_tasks()
    {
        string[] namespaces =
        [
            "BazaarPlusPlus.Android.CombatReplay",
            "BazaarPlusPlus.Android.Patches",
            "BazaarPlusPlus.Mobile",
        ];
        string[] adapters =
        [
            "BazaarPlusPlus.Android.Host.AndroidMobilePlatform",
            "BazaarPlusPlus.Android.Host.AndroidOverlayPanels",
            "BazaarPlusPlus.Android.Host.AndroidTouchUi",
            "BazaarPlusPlus.Android.Host.AndroidUiActions",
            "BazaarPlusPlus.Android.Host.AndroidMotion",
            "BazaarPlusPlus.Android.GameInterop.AndroidTooltipPreviewHost",
        ];
        static bool In(CompiledType type, string ns) =>
            type.Namespace == ns || type.Namespace.StartsWith(ns + ".", StringComparison.Ordinal);
        var scope = Host
            .Value.Types.Where(type =>
                namespaces.Any(ns => In(type, ns)) || adapters.Contains(type.FullName)
            )
            .ToArray();
        // Require each scope to resolve so a rename cannot silently disable its rule.
        Assert.All(namespaces, ns => Assert.Contains(scope, type => In(type, ns)));
        Assert.Equal(adapters.Length, scope.Count(type => adapters.Contains(type.FullName)));
        Assert.True(
            scope.Count(type => In(type, "BazaarPlusPlus.Mobile")) >= 62,
            "The Mobile UI tree left the Android host's threading rule."
        );
        var violations = scope
            .SelectMany(type => type.Methods)
            .SelectMany(method =>
                method
                    .Instructions.Where(instruction =>
                        instruction.IsMemberAccess
                        && instruction.TargetType is { } target
                        && target.FullName is "System.Threading.Tasks.Task"
                        && instruction.TargetMember is "Run" or "WhenAll" or "WhenAny"
                    )
                    .Select(instruction => $"{method}: {instruction}")
            )
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Wait on game state through AndroidMainThread, never the pool:\n  "
                + string.Join("\n  ", violations)
        );
    }

    [Fact]
    public void Replay_playback_in_core_awaits_only_on_the_callers_context()
    {
        var coordinatorName = typeof(FullRunReplayHostCoordinator<,>).FullName!;
        string[] scope =
        [
            "BazaarPlusPlus.Game.CombatReplay.SavedReplayPlayback",
            "BazaarPlusPlus.Game.CombatReplay.SavedReplayLifecycle",
            coordinatorName,
        ];
        var core = CompiledAssembly.Load(
            typeof(BazaarPlusPlus.Game.CombatReplay.SavedReplayPlayback).Assembly.Location
        );
        var types = core.Types.Where(type => scope.Contains(type.FullName)).ToArray();
        Assert.Equal(scope.Length, types.Length);
        var coordinator = types.Single(type => type.FullName == coordinatorName);
        var combat = coordinator
            .MethodClosure("PlayPvpCombatAsync")
            .SelectMany(method => method.Instructions);
        Assert.Contains(
            combat,
            op => op.Targets("BazaarPlusPlus.Game.CombatReplay.PendingSavedReplayRead", "LoadAsync")
        );
        Assert.DoesNotContain(
            coordinator.Instructions,
            op =>
                op.TargetType?.FullName == "BazaarPlusPlus.Game.CombatReplay.SavedReplayCatalog"
                && op.IsMemberAccess
        );
        var instructions = types
            .SelectMany(type => type.Methods)
            .SelectMany(method => method.Instructions.Select(instruction => (method, instruction)))
            .Where(pair =>
                pair.instruction.IsMemberAccess
                && pair.instruction.TargetType is { Namespace: "System.Threading.Tasks" }
            )
            .ToArray();

        Assert.Contains(instructions, pair => pair.instruction.TargetMember == "GetAwaiter");
        var violations = instructions
            .Where(pair =>
                pair.instruction.TargetMember is "Run" or "WhenAll" or "WhenAny" or "ConfigureAwait"
            )
            .Select(pair => $"{pair.method}: {pair.instruction}")
            .ToArray();
        Assert.True(
            violations.Length == 0,
            "Replay playback awaits on the host's context, never the pool:\n  "
                + string.Join("\n  ", violations)
        );
    }

    [Fact]
    public void Saved_replay_read_worker_calls_only_the_managed_catalog_and_lease_ownership()
    {
        const string worker = "BazaarPlusPlus.Game.CombatReplay.PendingSavedReplayRead";
        var core = CompiledAssembly.Load(
            typeof(BazaarPlusPlus.Game.CombatReplay.SavedReplayPlayback).Assembly.Location
        );
        var instructions = core
            .Types.Where(type => type.FullName.StartsWith(worker, StringComparison.Ordinal))
            .SelectMany(type => type.Methods)
            .SelectMany(method => method.Instructions)
            .Where(instruction => instruction.IsMemberAccess)
            .ToArray();
        Assert.Contains(
            instructions,
            instruction =>
                instruction.TargetType?.FullName == "System.Threading.Tasks.Task"
                && instruction.TargetMember == "Run"
        );
        var violations = instructions
            .Where(instruction =>
                instruction.TargetType is { } target
                && target.Namespace.StartsWith("BazaarPlusPlus", StringComparison.Ordinal)
                && !target.FullName.StartsWith(worker, StringComparison.Ordinal)
                && target.FullName != "BazaarPlusPlus.Game.CombatReplay.SavedReplayCatalog"
            )
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void Battle_persistence_worker_and_callbacks_do_not_enter_the_game_runtime()
    {
        var scope = Host
            .Value.Types.Where(type =>
                type.FullName.StartsWith(
                    "BazaarPlusPlus.Android.Game.AndroidBattlePersistenceQueue",
                    StringComparison.Ordinal
                )
            )
            .SelectMany(type => type.Methods)
            .Concat(
                Host.Value.Types.Single(type =>
                        type.FullName
                        == "BazaarPlusPlus.Android.GameInterop.AndroidPvpBattleCapture"
                    )
                    .Methods.Where(method =>
                        method.Name is "Persist" or "SaveReplay" or "OnPersisted"
                    )
            )
            .ToArray();
        Assert.NotEmpty(scope);
        var calls = scope
            .SelectMany(method => method.Instructions)
            .Where(instruction => instruction.IsMemberAccess)
            .ToArray();
        Assert.Contains(
            calls,
            call =>
                call.TargetMember == "Run"
                && call.TargetType?.FullName == "System.Threading.Tasks.Task"
        );
        Assert.DoesNotContain(
            calls,
            call =>
                call.TargetType is { } target
                && (
                    target.Namespace.StartsWith("Il2Cpp", StringComparison.Ordinal)
                    || target.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal)
                    || target.Namespace.StartsWith(
                        "BazaarPlusPlus.Mobile",
                        StringComparison.Ordinal
                    )
                )
        );
    }

    [Fact]
    public void History_controls_are_wired_only_through_the_main_thread_action_scope()
    {
        string[] historyTypes =
        [
            "BazaarPlusPlus.Mobile.History.TouchHistoryEntry",
            "BazaarPlusPlus.Mobile.History.TouchHistoryPanel",
            "BazaarPlusPlus.Mobile.History.TouchHistoryPanelView",
            "BazaarPlusPlus.Mobile.History.TouchHistoryUi",
            "BazaarPlusPlus.Mobile.History.HistoryButton",
            "BazaarPlusPlus.Mobile.History.TouchHistoryBoard",
            "BazaarPlusPlus.Mobile.History.TouchHistoryInspection",
            "BazaarPlusPlus.Mobile.History.TouchHistorySkillsSheet",
            "BazaarPlusPlus.Mobile.History.TouchHistoryMoreDialog",
            "BazaarPlusPlus.Mobile.History.TouchHistoryNoteDialog",
        ];
        var history = Host
            .Value.Types.Where(type => historyTypes.Contains(type.FullName))
            .ToArray();
        Assert.Equal(historyTypes.Length, history.Length);
        // The Mobile Platform Port adds raw listeners too; a renamed member would
        // otherwise lift the ban unseen.
        const string listeners = "BazaarPlusPlus.Mobile.IMobilePlatformPort";
        string[] listenerMethods = ["OnClick", "OnValueChanged", "OnTextChanged"];
        var listenerType = Host.Value.Types.Single(type => type.FullName == listeners);
        foreach (var name in listenerMethods)
            Assert.Contains(listenerType.Methods, method => method.Name == name);

        var violations = history
            .SelectMany(type => type.Methods)
            .SelectMany(method =>
                method
                    .Instructions.Where(instruction =>
                        instruction.IsMemberAccess
                        && (
                            instruction.TargetMember is "AddListener" or "get_onClick"
                            || (
                                instruction.TargetType?.FullName == listeners
                                && instruction.TargetMember is { } member
                                && listenerMethods.Contains(member)
                            )
                        )
                    )
                    .Select(instruction => $"{method}: {instruction}")
            )
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Wire History controls through UiActions.OnTap or OnChanged:\n  "
                + string.Join("\n  ", violations)
        );
        var calls = history
            .SelectMany(type => type.Methods)
            .SelectMany(method => method.Instructions)
            .ToArray();
        foreach (var wiring in new[] { "OnTap", "OnChanged" })
            Assert.Contains(
                calls,
                instruction =>
                    instruction.TargetType?.FullName == "BazaarPlusPlus.Mobile.Ui.UiActions"
                    && instruction.TargetMember == wiring
            );
    }
}
