using BazaarPlusPlus.Game.HistoryPanel.Data;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayPhase;

namespace BazaarPlusPlus.Game.FullRunReplay;

public enum FullRunReplayPhase
{
    Idle,
    Starting,
    Ready,
    Stepping,
    PlayingPvp,
    Exiting,
    Faulted,
}

public sealed record FullRunReplayHudSnapshot(
    FullRunReplayPhase Phase,
    string? RunId,
    string? Hero,
    int CurrentIndex,
    int TotalSteps,
    FullRunReplayStep? CurrentStep,
    FullRunReplayStep? UpcomingStep,
    bool CanStepNextDecision,
    bool CanStepNextDay,
    string? StatusMessage
)
{
    public bool CanStepNext => Phase == Ready && UpcomingStep != null;
    public bool CanStepPrev => Phase == Ready && CurrentIndex > 0;
    public bool CanPlayPvp => Phase == Ready && CurrentStep?.PvpBattle?.HasLocalPayload == true;
    public string? HighlightInstanceId => UpcomingStep?.TargetInstanceId;
}

public sealed class FullRunReplaySession(
    IFullRunReplayHost host,
    IReadOnlyList<FullRunReviewHint>? hints = null
)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IDisposable? guard;
    private FullRunReplayTimeline? timeline;
    private int index = -1;
    private volatile FullRunReplayHudSnapshot snapshot = new(
        Idle,
        null,
        null,
        -1,
        0,
        null,
        null,
        false,
        false,
        null
    );
    public FullRunReplayHudSnapshot Snapshot => snapshot;
    public event Action<FullRunReplayHudSnapshot>? SnapshotChanged;

    public async Task<bool> StartAsync(FullRunReplayRecord record, CancellationToken ct = default)
    {
        if (!gate.Wait(0))
            return false;
        try
        {
            if (guard != null)
                return false;
            var attempted = false;
            try
            {
                guard = FullRunReplayGuard.Begin(record.RunId);
                Publish(Starting, run: record);
                ct.ThrowIfCancellationRequested();
                if (!record.Events.Any(e => e.MessageBytes is { Length: > 0 }))
                    throw new InvalidOperationException("No replay messages available.");
                timeline = FullRunReplayTimelineBuilder.Build(record, host.InspectMessage, hints);
                attempted = true;
                if (!await host.StartRunSceneAsync(timeline, ct))
                {
                    await RollbackAsync(true, "Could not start replay.");
                    return false;
                }
                index = 0;
                Publish(Ready);
                return true;
            }
            catch (Exception ex)
            {
                if (guard != null)
                    await RollbackAsync(attempted, ex.Message);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RollbackAsync(bool attempted, string error)
    {
        try
        {
            if (attempted)
                await host.ExitRunSceneAsync(CancellationToken.None);
        }
        finally
        {
            Clear();
            Publish(Faulted, error);
        }
    }

    public Task StepNextAsync(CancellationToken ct = default) =>
        NavigateAsync(() => index + 1, false, ct);

    public Task StepPreviousAsync(CancellationToken ct = default) =>
        NavigateAsync(() => index - 1, true, ct);

    public Task RestartAsync(CancellationToken ct = default) =>
        NavigateAsync(() => 0, true, ct, restart: true);

    public Task StepNextDecisionAsync(CancellationToken ct = default) =>
        NavigateAsync(() => FindNext(false), false, ct);

    public Task StepNextDayAsync(CancellationToken ct = default) =>
        NavigateAsync(() => FindNext(true), false, ct);

    private int FindNext(bool nextDay)
    {
        var steps = timeline!.Steps;
        for (int i = index + 1; i < steps.Count; i++)
        {
            if (
                !nextDay ? steps[i].IsDecisionStep
                : steps[index].Day is { } currentDay ? steps[i].Day > currentDay
                : steps[i].Day.HasValue
            )
                return i;
        }
        return -1;
    }

    private Task NavigateAsync(
        Func<int> destination,
        bool reset,
        CancellationToken ct,
        bool restart = false
    ) =>
        RunReadyAsync(
            async () =>
            {
                var target = destination();
                var run = timeline!;
                if (target < 0 || target >= run.Steps.Count)
                    return;
                if (ct.IsCancellationRequested && snapshot.Phase == Ready)
                {
                    Publish(Ready, "Navigation cancelled.");
                    return;
                }
                Publish(Stepping);
                if (reset)
                {
                    await host.ResetToStepAsync(run, target, ct);
                    index = target;
                    return;
                }
                while (index < target)
                {
                    if (ct.IsCancellationRequested)
                    {
                        Publish(Ready, "Navigation cancelled.");
                        return;
                    }
                    await host.ApplyStepAsync(run.Steps[index + 1], index + 1 < target, ct);
                    index++;
                }
            },
            restart
        );

    public Task PlayCurrentPvpAsync(CancellationToken ct = default) =>
        RunReadyAsync(async () =>
        {
            if (!snapshot.CanPlayPvp)
                return;
            var step = snapshot.CurrentStep!;
            Publish(PlayingPvp);
            try
            {
                await host.PlayPvpCombatAsync(step, step.PvpBattle!, ct);
            }
            catch (OperationCanceledException)
            {
                Publish(Ready, "PvP playback cancelled.");
            }
            catch (Exception ex)
            {
                Publish(Ready, "PvP playback failed. " + ex.Message);
            }
        });

    private async Task RunReadyAsync(Func<Task> operation, bool restart = false)
    {
        if (!gate.Wait(0))
            return;
        try
        {
            var canRecover =
                restart && snapshot.Phase == Faulted && guard != null && timeline != null;
            if (snapshot.Phase != Ready && !canRecover)
                return;
            await operation();
            if (snapshot.Phase != Ready)
                Publish(Ready);
        }
        catch (Exception ex)
        {
            Publish(Faulted, ex.Message);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ExitAsync(CancellationToken ct = default)
    {
        // Exit is queued, never dropped like a duplicate navigation click.
        await gate.WaitAsync();
        try
        {
            if (guard != null)
            {
                Publish(Exiting);
                await host.ExitRunSceneAsync(ct);
            }
        }
        finally
        {
            Clear();
            try
            {
                Publish(Idle);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private void Clear()
    {
        timeline = null;
        index = -1;
        guard?.Dispose();
        guard = null;
    }

    private void Publish(
        FullRunReplayPhase phase,
        string? error = null,
        FullRunReplayRecord? run = null
    )
    {
        run ??= timeline?.Run;
        var steps = timeline?.Steps;
        snapshot = new(
            phase,
            run?.RunId,
            run?.Hero,
            index,
            steps?.Count ?? 0,
            index >= 0 ? steps![index] : null,
            index + 1 < steps?.Count ? steps[index + 1] : null,
            phase == Ready && FindNext(false) >= 0,
            phase == Ready && FindNext(true) >= 0,
            error
        );
        SnapshotChanged?.Invoke(snapshot);
    }
}
