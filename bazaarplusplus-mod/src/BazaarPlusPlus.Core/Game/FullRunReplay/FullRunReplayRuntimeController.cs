using BazaarPlusPlus.Game.HistoryPanel.Storage;

namespace BazaarPlusPlus.Game.FullRunReplay;

public abstract class FullRunReplayRuntimeController(
    IFullRunReplayStore store,
    IFullRunReplayHighlight highlight
) : IDisposable
{
    private bool _loading;
    internal event Action? Disposing;
    protected bool Disposed { get; private set; }
    protected internal bool Exiting { get; private set; }
    protected internal IFullRunReplayHighlight Highlight { get; } = highlight;

    protected abstract FullRunReplaySession Session { get; }
    protected abstract bool InLobby { get; }
    protected abstract bool GameSceneLoaded { get; }
    protected abstract bool SavedReplayAllowsStart { get; }
    protected abstract void TickHud();
    protected abstract void DisposeHud();
    protected abstract void ReportHudError(Exception error);
    protected abstract void ReportExitError(Exception error);

    public bool Active => (ReserveWhileLoading && _loading) || FullRunReplayGuard.IsActive;

    private bool CanStart =>
        !Disposed && !Exiting && !FullRunReplayGuard.IsActive && SavedReplayAllowsStart && InLobby;

    // A host that reserves playback while reading can cancel the load instead of
    // rechecking the lobby and saved replay after the read.
    protected virtual bool ReserveWhileLoading => false;

    protected async Task<bool> StartReplayAsync(string runId)
    {
        if (_loading || !CanStart)
            return false;
        _loading = true;
        try
        {
            var record = await Task.Run(() => store.LoadFullRunReplay(runId));
            return _loading
                && !Disposed
                && record != null
                && (ReserveWhileLoading || CanStart)
                && await Session.StartAsync(record, canEnter: MayEnterScene);
        }
        finally
        {
            _loading = false;
        }
    }

    private bool MayEnterScene() =>
        !Disposed && !Exiting && (ReserveWhileLoading || (SavedReplayAllowsStart && InLobby));

    public static bool ShouldExitOnSceneLoss(FullRunReplayPhase phase) =>
        phase is FullRunReplayPhase.Ready or FullRunReplayPhase.Faulted || phase.IsPlayingCombat();

    protected virtual bool ClearHighlightOnSceneLoss => false;

    private bool SceneLost =>
        FullRunReplayGuard.IsActive
        && ShouldExitOnSceneLoss(Session.Snapshot.Phase)
        && (InLobby || !GameSceneLoaded);

    protected bool ExitIfSceneLost()
    {
        if (!SceneLost)
            return false;
        if (ClearHighlightOnSceneLoss)
            Highlight.Clear();
        _ = ExitAsync();
        return true;
    }

    protected void TickReplay()
    {
        if (!FullRunReplayGuard.IsActive)
            return;
        try
        {
            if (!ExitIfSceneLost())
                TickHud();
        }
        catch (Exception ex)
        {
            ReportHudError(ex);
            _ = ExitAsync();
        }
    }

    internal void OnExited()
    {
        Highlight.Clear();
        DisposeHud();
    }

    protected async Task ExitAsync()
    {
        if (Exiting)
            return;
        if (ReserveWhileLoading)
            _loading = false;
        Exiting = true;
        try
        {
            await Session.ExitAsync();
        }
        catch (Exception ex)
        {
            ReportExitError(ex);
        }
        finally
        {
            Exiting = false;
        }
    }

    public virtual void Dispose()
    {
        Disposed = true;
        // Session exit waits for playback, whose continuation may never run during shutdown.
        Disposing?.Invoke();
        Highlight.Clear();
        if (Active)
            _ = ExitAsync();
        DisposeHud();
    }
}
