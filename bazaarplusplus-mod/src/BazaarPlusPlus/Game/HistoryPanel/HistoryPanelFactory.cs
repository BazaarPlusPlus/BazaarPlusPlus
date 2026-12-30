#nullable enable
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.AccountLink;
using BazaarPlusPlus.Game.HistoryPanel.Favorites;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.ModApi.Clients;
using UnityEngine;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal static class HistoryPanelFactory
{
    public static HistoryPanelDependencies Create(
        IRunContext runContext,
        ModApiSession? modApiSession,
        Func<CombatReplayRuntime?> combatReplayRuntimeAccessor,
        string runLogDatabasePath,
        string combatReplayDirectoryPath,
        string combatReplayVideoDirectoryPath,
        BazaarDbLinkClient? accountLinkClient = null,
        Func<AccountLinkGate>? accountLinkGate = null,
        Func<string, Task<bool>>? launchFullRunReplay = null
    )
    {
        if (runContext == null)
            throw new ArgumentNullException(nameof(runContext));
        if (combatReplayRuntimeAccessor == null)
            throw new ArgumentNullException(nameof(combatReplayRuntimeAccessor));

        var databasePath = runLogDatabasePath ?? string.Empty;
        var replayDirectoryPath = combatReplayDirectoryPath ?? string.Empty;
        var videoDirectoryPath = combatReplayVideoDirectoryPath ?? string.Empty;

        HistoryPanelRepository? repository = null;
        if (!string.IsNullOrWhiteSpace(databasePath))
            repository = new HistoryPanelRepository(databasePath);

        Func<ISavedReplayRuntime?> savedReplays = () => combatReplayRuntimeAccessor()?.SavedReplays;
        var ghostSyncService = CreateGhostSyncService(repository, modApiSession);
        var dataService = new HistoryPanelDataService(
            repository,
            ghostSyncService,
            () => replayDirectoryPath
        );
        var replayService = new HistoryPanelReplayService(
            savedReplays,
            new DesktopReplayRecordingAvailability(videoDirectoryPath),
            replayDirectoryPath,
            BppClientCacheBridge.TryGetProfileAccountId,
            ghostSyncService
        );
        // Lambdas delay resolving Unity until a clock or hint read, so tests can compose the panel without Unity.
        return new HistoryPanelDependencies(
            runContext,
            dataService,
            replayService,
            modApiSession,
            accountLinkClient,
            accountLinkGate,
            new BazaarDbAccountLinkStore(
                key => PlayerPrefs.HasKey(key),
                key =>
                {
                    PlayerPrefs.SetString(key, "1");
                    PlayerPrefs.Save();
                }
            ),
            () => Time.unscaledTime,
            BppClientCacheBridge.TryGetProfileAccountId
        )
        {
            LaunchFullRunReplay = launchFullRunReplay,
            Favorites =
                repository == null
                    ? null
                    : HistoryFavoriteService.OverRuntime(
                        repository,
                        replayDirectoryPath,
                        savedReplays,
                        replayService
                    ),
            GameAuthReader = BppGameAuthBridge.TryRead,
            GhostSyncService = ghostSyncService,
        };
    }

    private static GhostBattleSyncService? CreateGhostSyncService(
        HistoryPanelRepository? repository,
        ModApiSession? modApiSession
    )
    {
        if (repository == null || modApiSession == null)
            return null;

        return new GhostBattleSyncService(
            repository,
            modApiSession,
            BppClientCacheBridge.TryGetProfileAccountId,
            DesktopPvpBattleEvidence.Instance,
            DesktopHistoryCardTemplates.Instance.Contains,
            BppGameAuthBridge.TryRead
        );
    }
}
