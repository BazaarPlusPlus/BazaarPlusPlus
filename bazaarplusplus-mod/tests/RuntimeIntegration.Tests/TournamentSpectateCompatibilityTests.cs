#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.RunLifecycle;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.RunLifecycle;
using BazaarPlusPlus.Patches;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class TournamentSpectateCompatibilityTests
{
    static TournamentSpectateCompatibilityTests()
    {
        var managed = typeof(TournamentSpectateCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void TournamentSpectateState_detects_native_types_and_guards_spectating()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var serviceType = runtime.GetType("Networking.TournamentSpectatorService", false);
        var startStateType = runtime.GetType("TheBazaar.StartTournamentSpectateAppState", false);

        Assert.Equal(
            serviceType != null && startStateType != null,
            TournamentSpectateState.HasNativeSpectateTypes
        );
        Assert.False(TournamentSpectateState.IsSpectating(null, null));

        if (!TournamentSpectateState.HasNativeSpectateTypes)
            return;

        var startState = RuntimeHelpers.GetUninitializedObject(startStateType!);
        Assert.True(TournamentSpectateState.IsStartSpectateAppState(startState));
        Assert.True(TournamentSpectateState.IsSpectating(startState, null));

        var service = RuntimeHelpers.GetUninitializedObject(serviceType!);
        var isSpectatingSetter = serviceType!
            .GetProperty(
                "IsSpectating",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!
            .SetMethod!;

        var serviceMap = new Dictionary<Type, object> { [serviceType] = service };
        isSpectatingSetter.Invoke(service, [false]);
        Assert.False(TournamentSpectateState.IsSpectating(null, serviceMap));

        isSpectatingSetter.Invoke(service, [true]);
        Assert.True(TournamentSpectateState.IsSpectating(null, serviceMap));
    }

    [Fact]
    public void GameStateProbe_returns_false_while_spectating_even_during_run_app_state()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var appStateType = runtime.GetType("TheBazaar.AppState", throwOnError: true)!;
        var startRunType = runtime.GetType("TheBazaar.StartRunAppState", throwOnError: true)!;
        var currentStateProp = appStateType.GetProperty(
            "CurrentState",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var previousState = currentStateProp.GetValue(null);

        try
        {
            currentStateProp.SetValue(null, RuntimeHelpers.GetUninitializedObject(startRunType));

            var normalProbe = new GameStateProbe(() => false);
            var spectatingProbe = new GameStateProbe(() => true);

            Assert.True(normalProbe.ComputeIsInGameRun());
            Assert.False(spectatingProbe.ComputeIsInGameRun());
        }
        finally
        {
            currentStateProp.SetValue(null, previousState);
        }
    }

    [Fact]
    public void GameRunLifecycleSource_suppresses_RunStarted_while_spectating_and_disposes_cleanly()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var triggerRunStarted = CreateRunStartedTrigger(runtime);

        var isSpectating = true;
        var startedCount = 0;
        var endedCount = 0;
        var interruptedCount = 0;
        var source = new GameRunLifecycleSource(() => isSpectating);

        using (source.Subscribe(() => startedCount++, () => endedCount++, () => interruptedCount++))
        {
            triggerRunStarted();
            Assert.Equal(0, startedCount);

            isSpectating = false;
            triggerRunStarted();
            Assert.Equal(1, startedCount);
        }

        // Disposing must remove the wrapped listener so subsequent triggers are ignored.
        triggerRunStarted();
        Assert.Equal(1, startedCount);
        Assert.Equal(0, endedCount);
        Assert.Equal(0, interruptedCount);
    }

    [Fact]
    public void RunLifecycleModule_does_not_activate_local_run_during_native_tournament_spectate()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var serviceType = runtime.GetType("Networking.TournamentSpectatorService", false);
        if (serviceType == null)
            return;

        var servicesType = runtime.GetType("TheBazaar.AppFramework.Services", throwOnError: true)!;
        var serviceMap =
            (Dictionary<Type, object>)
                servicesType
                    .GetField("_serviceMap", BindingFlags.Static | BindingFlags.Public)!
                    .GetValue(null)!;
        var appStateType = runtime.GetType("TheBazaar.AppState", throwOnError: true)!;
        var startRunType = runtime.GetType("TheBazaar.StartRunAppState", throwOnError: true)!;
        var currentStateProp = appStateType.GetProperty(
            "CurrentState",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var triggerRunStarted = CreateRunStartedTrigger(runtime);

        var hadExistingService = serviceMap.TryGetValue(serviceType, out var existingService);
        var previousState = currentStateProp.GetValue(null);

        try
        {
            var spectatorService = RuntimeHelpers.GetUninitializedObject(serviceType);
            var isSpectatingSetter = serviceType
                .GetProperty(
                    "IsSpectating",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                )!
                .SetMethod!;
            isSpectatingSetter.Invoke(spectatorService, [true]);
            serviceMap[serviceType] = spectatorService;
            currentStateProp.SetValue(null, RuntimeHelpers.GetUninitializedObject(startRunType));

            var eventBus = new InMemoryBppEventBus();
            var runContext = new RunContextStore();
            var publishedChanges = new List<RunLifecycleChanged>();
            using var sub = eventBus.Subscribe<RunLifecycleChanged>(publishedChanges.Add);

            var module = new RunLifecycleModule(
                eventBus,
                new GameStateProbe(),
                runContext,
                new GameRunLifecycleSource()
            );
            module.Start();
            try
            {
                triggerRunStarted();
                module.RefreshRunStateFromCurrentState();

                Assert.False(runContext.IsInGameRun);
                Assert.Empty(publishedChanges);
                Assert.True(NetMessageDispatchSeam.IsSpectatePlayback([new object(), false]));

                isSpectatingSetter.Invoke(spectatorService, [false]);
                Assert.False(NetMessageDispatchSeam.IsSpectatePlayback([new object(), false]));

                triggerRunStarted();
                Assert.True(runContext.IsInGameRun);
                Assert.Single(publishedChanges);
            }
            finally
            {
                module.Stop();
            }
        }
        finally
        {
            currentStateProp.SetValue(null, previousState);
            if (hadExistingService && existingService != null)
                serviceMap[serviceType] = existingService;
            else
                serviceMap.Remove(serviceType);
        }
    }

    private static Action CreateRunStartedTrigger(Assembly runtime)
    {
        var eventsType = runtime.GetType("TheBazaar.Events", throwOnError: true)!;
        var runStartedEvent = eventsType
            .GetField("RunStarted", BindingFlags.Static | BindingFlags.Public)!
            .GetValue(null)!;
        var triggerMethod = runStartedEvent
            .GetType()
            .GetMethod(
                "Trigger",
                BindingFlags.Instance
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.FlattenHierarchy
            )!;
        var args = triggerMethod.GetParameters().Length == 0 ? null : new object?[] { null };
        return () => triggerMethod.Invoke(runStartedEvent, args);
    }
}
