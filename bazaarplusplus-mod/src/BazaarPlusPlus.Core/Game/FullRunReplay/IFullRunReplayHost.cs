namespace BazaarPlusPlus.Game.FullRunReplay;

public interface IFullRunReplayHost
{
    // Prepare the scene, set the hero override and apply setup (step zero).
    Task<bool> StartRunSceneAsync(FullRunReplayTimeline timeline, CancellationToken ct);
    Task YieldFrameAsync(CancellationToken ct) => Task.CompletedTask;
    Task FlushPendingBoardAsync(CancellationToken ct) => Task.CompletedTask;
    bool CombatChangedBoard => false;
    Task RestoreAfterCombatAsync(int targetIndex, CancellationToken ct) => Task.CompletedTask;
    Task SyncStorageAsync(FullRunReplayStep? upcoming, CancellationToken ct = default) =>
        Task.CompletedTask;
    Task ApplyStepAsync(FullRunReplayStep step, bool fastForward, CancellationToken ct);

    // Rebuild run data and replay steps zero through targetIndex inclusive.
    Task ResetToStepAsync(FullRunReplayTimeline timeline, int targetIndex, CancellationToken ct);
    Task PlayPvpCombatAsync(
        FullRunReplayStep step,
        FullRunPvpBattleRef battle,
        CancellationToken ct
    );
    Task PlayPveCombatAsync(
        FullRunReplayStep step,
        FullRunPveBattleRef battle,
        CancellationToken ct
    ) => throw new NotSupportedException("PvE playback is unavailable.");
    Task ExitRunSceneAsync(CancellationToken ct);
    void ClearDecodedMessages() { }
    FullRunMessageMetadata InspectMessage(byte[] bytes);

    // Whether the host's serializer may decode recorded messages on a pool thread.
    bool CanDecodeOffThread => false;
}
