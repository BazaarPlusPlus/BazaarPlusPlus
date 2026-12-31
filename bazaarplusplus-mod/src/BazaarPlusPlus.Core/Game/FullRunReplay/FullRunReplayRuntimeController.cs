using BazaarPlusPlus.Game.HistoryPanel.Storage;

namespace BazaarPlusPlus.Game.FullRunReplay;

public abstract class FullRunReplayRuntimeController(
    IFullRunReplayStore store,
    IFullRunReplayHighlight highlight
) : IDisposable
{
    private long _loadGeneration;
    private long _activeLoad;
    private bool showingStart;
    private readonly CancellationTokenSource _shutdown = new();
    protected FullRunReplayLifecycle Lifecycle =>
        new(Highlight, () => Exiting, OnExited, _shutdown.Token);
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

    public bool Active => _activeLoad != 0 || FullRunReplayGuard.IsActive;

    private bool CanStart =>
        !Disposed && !Exiting && !FullRunReplayGuard.IsActive && SavedReplayAllowsStart && InLobby;

    protected async Task<bool> StartReplayAsync(string runId)
    {
        if (_activeLoad != 0 || !CanStart)
            return false;
        var generation = Interlocked.Increment(ref _loadGeneration);
        _activeLoad = generation;
        try
        {
            var record = await Task.Run(() => store.LoadFullRunReplay(runId));
            var started =
                generation == _loadGeneration
                && record != null
                && CanStart
                && await Session.StartAsync(
                    record,
                    canEnter: () => !Disposed && !Exiting && SavedReplayAllowsStart && InLobby
                );
            if (generation != _loadGeneration)
                throw new OperationCanceledException();
            return started;
        }
        finally
        {
            if (
                Interlocked.CompareExchange(ref _activeLoad, 0, generation) == generation
                && showingStart
                && !FullRunReplayGuard.IsActive
            )
            {
                showingStart = false;
                DisposeHud();
            }
        }
    }

    public static bool ShouldExitOnSceneLoss(FullRunReplayPhase phase) =>
        phase
            is FullRunReplayPhase.Stepping
                or FullRunReplayPhase.Ready
                or FullRunReplayPhase.Faulted
        || phase.IsPlayingCombat();

    private bool SceneLost =>
        FullRunReplayGuard.IsActive
        && ShouldExitOnSceneLoss(Session.Snapshot.Phase)
        && (InLobby || !GameSceneLoaded);

    protected bool ExitIfSceneLost()
    {
        if (Disposed || Exiting || !SceneLost)
            return false;
        Highlight.Clear();
        _ = ExitAsync();
        return true;
    }

    protected void TickReplay()
    {
        if (Disposed || Exiting || !FullRunReplayGuard.IsActive)
            return;
        try
        {
            if (!ExitIfSceneLost())
            {
                showingStart = Session.Snapshot.Phase == FullRunReplayPhase.Starting;
                TickHud();
            }
        }
        catch (Exception ex)
        {
            ReportHudError(ex);
            _ = ExitAsync();
        }
    }

    internal void OnExited()
    {
        showingStart = false;
        Highlight.Clear();
        DisposeHud();
    }

    protected async Task ExitAsync()
    {
        if (Exiting)
            return;
        Interlocked.Increment(ref _loadGeneration);
        Interlocked.Exchange(ref _activeLoad, 0);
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
        if (Disposed)
            return;
        Disposed = true;
        // Session exit waits for playback, whose continuation may never run during shutdown.
        _shutdown.Cancel();
        _shutdown.Dispose();
        Highlight.Clear();
        if (Active)
            _ = ExitAsync();
        DisposeHud();
    }
}
