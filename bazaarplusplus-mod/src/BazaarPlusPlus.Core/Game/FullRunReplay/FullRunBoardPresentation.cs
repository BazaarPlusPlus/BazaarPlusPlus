namespace BazaarPlusPlus.Game.FullRunReplay;

public interface IFullRunBoardPresentation<in TCards>
{
    Task WaitAsync(Func<bool> condition, TimeSpan timeout);
    Task ResetVisualsAsync();
    string CurrentState { get; }
    Task EnterCurrentStateAsync();
    bool OpeningReady { get; }
    Task RefreshHeroAsync();
    Task SyncItemsAsync(TCards previous);
    Task RefreshPresentationAsync();
    Task RebuildSkillsAsync();
    void EnableInspection();
}

public static class FullRunBoardPresentation
{
    public static bool ShouldRollbackScene(
        bool inLobby,
        bool gameSceneLoaded,
        bool loadingSceneLoaded,
        bool shuttingDown
    ) => !shuttingDown && (gameSceneLoaded || loadingSceneLoaded || !inLobby);

    public static async Task ReconcileAsync<TCards>(
        IFullRunBoardPresentation<TCards> board,
        TCards previous,
        bool reset,
        bool opening
    )
    {
        if (reset)
            await board.ResetVisualsAsync();
        if (board.CurrentState is "Choice" or "Encounter" or "LevelUp" or "Pedestal" or "Loot")
            await board.EnterCurrentStateAsync();
        if (opening)
            await FullRunReplayBoard.WaitForOpeningAsync(() => board.OpeningReady, board.WaitAsync);
        await board.RefreshHeroAsync();
        await board.SyncItemsAsync(previous);
        await board.RefreshPresentationAsync();
        await board.RebuildSkillsAsync();
        board.EnableInspection();
    }

    public static async Task FinishAsync(Func<Task> delay, Func<bool> pending, Action finish)
    {
        var session = FullRunReplayGuard.SessionGeneration;
        try
        {
            await delay();
            if (FullRunReplayGuard.IsCurrent(session) && pending())
                finish();
        }
        catch (Exception)
        {
            // Fire-and-forget native presentation may have been destroyed during teardown.
        }
    }

    public static async Task RestoreMonsterAsync(
        string? encounterId,
        Guid? displayed,
        Action<string> select,
        Func<Guid, bool> exists,
        Action<string> create,
        Func<Task> refresh
    )
    {
        if (
            !Guid.TryParse(encounterId, out var monster)
            || monster == Guid.Empty
            || monster == displayed
        )
            return;
        var id = monster.ToString();
        select(id);
        if (!exists(monster))
            create(id);
        await refresh();
    }
}
