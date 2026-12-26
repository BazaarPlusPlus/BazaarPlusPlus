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
    public IReadOnlyList<FullRunDaySegment> DaySegments { get; init; } = [];
    public bool IsCurrentStepPlayablePvp { get; init; }
    public bool CanStepNext =>
        (Phase == Ready && IsCurrentStepPlayablePvp)
        || (Phase is Ready or PlayingPvp && UpcomingStep != null);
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
    private bool hasPlayedCurrentPvp;
    private CancellationTokenSource? playback;
    public bool IsCurrentStepPlayablePvp => snapshot.IsCurrentStepPlayablePvp;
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

    public Task StepNextAsync(CancellationToken ct = default)
    {
        var current = snapshot;
        if (current.Phase == PlayingPvp)
        {
            var pvpIndex = current.CurrentIndex;
            // Exactly one skip owns the cancellation source. Queue advancement before
            // signalling the host so it cannot overlap combat cleanup.
            var active = Interlocked.Exchange(ref playback, null);
            if (active == null)
                return Task.CompletedTask;
            return SkipPvpAsync(active, pvpIndex, ct);
        }
        return RunReadyAsync(() =>
            IsCurrentStepPlayablePvp ? PlayPvpAsync(ct) : MoveToAsync(index + 1, false, ct)
        );
    }

    internal async Task SkipPvpAsync(
        CancellationTokenSource active,
        int pvpIndex,
        CancellationToken ct
    )
    {
        using (active)
        {
            var advance = RunReadyAsync(
                () => index == pvpIndex ? MoveToAsync(pvpIndex + 1, false, ct) : Task.CompletedTask,
                wait: true
            );
            try
            {
                active.Cancel();
            }
            finally
            {
                await advance;
            }
        }
    }

    public Task StepPreviousAsync(CancellationToken ct = default) =>
        NavigateAsync(() => index - 1, false, ct);

    public Task RestartAsync(CancellationToken ct = default) =>
        RunReadyAsync(() => MoveToAsync(0, true, ct, forceReset: true), recover: true);

    public Task JumpToStepAsync(int stepIndex, CancellationToken ct = default) =>
        NavigateAsync(() => stepIndex, true, ct);

    public Task JumpToDayAsync(int day, CancellationToken ct = default) =>
        NavigateAsync(
            () => timeline!.DaySegments.FirstOrDefault(s => s.Day == day)?.StartStepIndex ?? -1,
            true,
            ct
        );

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

    private Task NavigateAsync(Func<int> destination, bool jump, CancellationToken ct) =>
        RunReadyAsync(() => MoveToAsync(destination(), jump, ct), recover: jump);

    private async Task MoveToAsync(
        int target,
        bool jump,
        CancellationToken ct,
        bool forceReset = false
    )
    {
        var run = timeline!;
        var reset = forceReset || target < index || snapshot.Phase == Faulted;
        if (target < 0 || target >= run.Steps.Count || (!reset && target == index))
            return;
        if (ct.IsCancellationRequested)
        {
            if (snapshot.Phase == Ready)
                Publish(Ready, "Navigation cancelled.");
            return;
        }
        Publish(Stepping);
        if (reset)
        {
            await host.ResetToStepAsync(run, target, ct);
            index = target;
            hasPlayedCurrentPvp = false;
            return;
        }
        while (index < target)
        {
            if (ct.IsCancellationRequested)
            {
                Publish(Ready, "Navigation cancelled.");
                return;
            }
            await host.ApplyStepAsync(run.Steps[index + 1], jump || index + 1 < target, ct);
            index++;
            hasPlayedCurrentPvp = false;
        }
    }

    public Task PlayCurrentPvpAsync(CancellationToken ct = default) =>
        RunReadyAsync(() => PlayPvpAsync(ct));

    private async Task PlayPvpAsync(CancellationToken ct)
    {
        if (!snapshot.CanPlayPvp)
            return;
        var step = snapshot.CurrentStep!;
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct, CancellationToken.None);
        var token = source.Token;
        playback = source;
        // A failed handoff must still leave Next usable. Explicit play can retry.
        hasPlayedCurrentPvp = true;
        try
        {
            Publish(PlayingPvp);
            await host.PlayPvpCombatAsync(step, step.PvpBattle!, token);
        }
        catch (OperationCanceledException)
        {
            Publish(Ready, "PvP playback cancelled.");
        }
        catch (Exception ex)
        {
            Publish(Ready, "PvP playback failed. " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref playback, null)?.Dispose();
        }
    }

    private async Task RunReadyAsync(Func<Task> operation, bool recover = false, bool wait = false)
    {
        if (wait)
            await gate.WaitAsync();
        else if (!gate.Wait(0))
            return;
        try
        {
            var canRecover =
                recover && snapshot.Phase == Faulted && guard != null && timeline != null;
            if (snapshot.Phase != Ready && !canRecover)
                return;
            await operation();
            if (snapshot.Phase is Stepping or PlayingPvp)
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
        // Playback owns the gate until the host has finished combat cleanup.
        using var active = Interlocked.Exchange(ref playback, null);
        try
        {
            active?.Cancel();
        }
        catch (AggregateException)
        {
            // Cancellation callbacks may fail. Scene teardown must still run.
        }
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
        hasPlayedCurrentPvp = false;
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
        var current = index >= 0 ? steps![index] : null;
        snapshot = new(
            phase,
            run?.RunId,
            run?.Hero,
            index,
            steps?.Count ?? 0,
            current,
            index + 1 < steps?.Count ? steps[index + 1] : null,
            phase == Ready && FindNext(false) >= 0,
            phase == Ready && FindNext(true) >= 0,
            error
        )
        {
            DaySegments = timeline?.DaySegments ?? [],
            IsCurrentStepPlayablePvp =
                !hasPlayedCurrentPvp
                && current
                    is { Kind: FullRunReplayStepKind.PvpCombat, PvpBattle.HasLocalPayload: true },
        };
        SnapshotChanged?.Invoke(snapshot);
    }
}
