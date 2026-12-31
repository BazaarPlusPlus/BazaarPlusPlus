#nullable enable

using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using TheBazaar.AppFramework;
using UnityEngine.AddressableAssets;

namespace BazaarPlusPlus.Game.CombatReplay.Bootstrap;

internal static class BootstrapManagerInitializer
{
    internal static async Task BootstrapManagersAsync(
        EHero? replayPlayerHero,
        CancellationToken ct = default
    )
    {
        var runManager = Services.Get<RunManager>();
        if (runManager == null)
            throw new InvalidOperationException("RunManager is unavailable.");

        var gameServiceManager = Singleton<GameServiceManager>.Instance;
        if (gameServiceManager == null)
            throw new InvalidOperationException("GameServiceManager is unavailable.");

        if (Singleton<BoardManager>.Instance != null && gameServiceManager.IsInitialized)
            return;

        var boardReferenceField = typeof(RunManager).GetField(
            "_baseBoardReference",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        var boardReference =
            boardReferenceField?.GetValue(runManager) as AssetReference
            ?? throw new MissingFieldException(typeof(RunManager).FullName, "_baseBoardReference");

        var boardBuilder = new BoardBuilder();
        runManager.BoardBuilder = boardBuilder;
        // BuildPlayerSkin prefers the run player over the account's paused run or menu hero.
        if (replayPlayerHero is { } hero && hero != EHero.Common && Data.Run?.Player is { } player)
            player.Hero = hero;
        var setup = boardBuilder.SetUpBoard(boardReference);
        await WaitForNativeAsync(setup, ct);
        var boardManager = await setup;
        ct.ThrowIfCancellationRequested();
        AppStateHandlerInstaller.EnsureAppStateHandlersInitialized();
        await WaitForNativeAsync(gameServiceManager.Init(boardManager), ct);
    }

    private static async Task WaitForNativeAsync(Task task, CancellationToken ct)
    {
        if (ct.CanBeCanceled && !task.IsCompleted)
        {
            var cancelled = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            using var registration = ct.Register(() => cancelled.TrySetResult(true));
            await Task.WhenAny(task, cancelled.Task);
            ct.ThrowIfCancellationRequested();
        }
        await task;
    }

    internal static Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) =>
        WaitUntilAsync(condition, timeout, default);

    internal static async Task WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Timed out while bootstrapping replay environment.");

            await Task.Delay(100, ct);
        }
    }
}
