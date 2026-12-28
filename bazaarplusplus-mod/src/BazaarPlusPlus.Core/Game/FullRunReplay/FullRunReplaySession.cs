using BazaarPlusPlus.Game.HistoryPanel.Data;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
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
    PlayingPve,
}

public static class FullRunReplayPhases
{
    public static bool IsPlayingCombat(this FullRunReplayPhase phase) =>
        phase is PlayingPvp or PlayingPve;
}

public sealed record FullRunReplayHudSnapshot(
    FullRunReplayPhase Phase,
    int CurrentIndex,
    int TotalSteps,
    FullRunReplayStep? CurrentStep,
    FullRunReplayStep? UpcomingStep,
    string? StatusMessage
)
{
    public IReadOnlyList<FullRunDaySegment> DaySegments { get; init; } = [];
    public int StepNumber => TotalSteps <= 0 ? 0 : Math.Clamp(CurrentIndex, -1, TotalSteps - 1) + 1;
    public float StepProgress => TotalSteps <= 0 ? 0 : (float)StepNumber / TotalSteps;
    public bool IsCurrentStepPlayablePvp { get; init; }
    public bool IsCurrentStepPlayablePve { get; init; }
    public bool IsCurrentStepPlayableCombat => IsCurrentStepPlayablePvp || IsCurrentStepPlayablePve;
    public bool CanPlayPve => Phase == Ready && CurrentStep?.PveBattle != null;
    public bool CanStepNext =>
        (Phase == Ready && IsCurrentStepPlayableCombat)
        || ((Phase == Ready || Phase.IsPlayingCombat()) && UpcomingStep != null);
    public bool CanStepPrev => Phase is Ready or Faulted && CurrentIndex > 0;
    public bool CanPlayPvp => Phase == Ready && CurrentStep?.PvpBattle?.HasLocalPayload == true;

    public FullRunReplayTargetHint? TargetHint(bool chinese) =>
        Phase == Ready
        || Phase == Stepping
            && UpcomingStep?.Kind == FullRunReplayStepKind.CommitToPedestal
            && ReferenceEquals(FullRunReplayGuard.LiveStep, UpcomingStep)
            ? FullRunReplayTargetHint.From(UpcomingStep, chinese)
            : null;

    public FullRunReplayTargetHint? TargetHint(
        bool chinese,
        Func<FullRunReplayTargetHint, bool> visible
    )
    {
        var next = TargetHint(chinese);
        return
            CurrentStep?.Kind == FullRunReplayStepKind.CommitToPedestal
            && next is { Kind: FullRunReplayStepKind.SelectEncounter } pick
            && !visible(pick)
            ? FullRunReplayTargetHint.From(CurrentStep, chinese)
            : next;
    }

    public string? HighlightInstanceId => UpcomingStep?.TargetInstanceId;
}

public sealed class FullRunReplaySession(IFullRunReplayHost host)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IDisposable? guard;
    private FullRunReplayTimeline? timeline;
    private int index = -1;
    private bool hasPlayedCurrentCombat;
    private CancellationTokenSource? playback;
    private volatile FullRunReplayHudSnapshot snapshot = new(Idle, -1, 0, null, null, null);
    public FullRunReplayHudSnapshot Snapshot => snapshot;

    // canEnter is asked again once the timeline is built, because the player can leave the lobby
    // while a worker builds it.
    public async Task<bool> StartAsync(
        FullRunReplayRecord record,
        CancellationToken ct = default,
        Func<bool>? canEnter = null
    )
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
                Publish(Starting);
                ct.ThrowIfCancellationRequested();
                if (!record.Events.Any(e => e.MessageBytes is { Length: > 0 }))
                    throw new InvalidOperationException("No replay messages available.");
                var (built, exited) = await BuildTimelineAsync(record);
                ct.ThrowIfCancellationRequested();
                if (exited || canEnter?.Invoke() == false)
                {
                    Clear();
                    Publish(Idle);
                    return false;
                }
                timeline = built;
                attempted = true;
                if (!await host.StartRunSceneAsync(timeline, ct))
                {
                    await RollbackAsync(
                        true,
                        new InvalidOperationException("Could not start replay.")
                    );
                    return false;
                }
                index = 0;
                await SetReadyAsync();
                return true;
            }
            catch (Exception ex)
            {
                if (guard != null)
                    await RollbackAsync(attempted, ex);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(FullRunReplayTimeline Timeline, bool Exited)> BuildTimelineAsync(
        FullRunReplayRecord record
    )
    {
        // ExitAsync cancels and takes this source, then waits for the gate this start holds.
        var source = new CancellationTokenSource();
        var exit = source.Token;
        playback = source;
        try
        {
            var built = host.CanDecodeOffThread
                ? await Task.Run(() =>
                    FullRunReplayTimelineBuilder.Build(record, host.InspectMessage)
                )
                : FullRunReplayTimelineBuilder.Build(record, host.InspectMessage);
            return (built, exit.IsCancellationRequested);
        }
        finally
        {
            Interlocked.Exchange(ref playback, null)?.Dispose();
        }
    }

    private async Task RollbackAsync(bool attempted, Exception error)
    {
        try
        {
            if (attempted)
                await host.ExitRunSceneAsync(CancellationToken.None);
        }
        finally
        {
            Clear();
            Fault(error);
        }
    }

    public Task StepNextAsync(CancellationToken ct = default)
    {
        var current = snapshot;
        if (current.Phase.IsPlayingCombat())
        {
            var combatIndex = current.CurrentIndex;
            // Exactly one skip owns the cancellation source. Queue advancement before
            // signalling the host so it cannot overlap combat cleanup.
            var active = Interlocked.Exchange(ref playback, null);
            if (active == null)
                return Task.CompletedTask;
            return SkipCombatAsync(active, combatIndex, ct);
        }
        return RunReadyAsync(() =>
            snapshot.IsCurrentStepPlayableCombat ? PlayCombatAsync(ct) : MoveToAsync(index + 1, ct)
        );
    }

    internal async Task SkipCombatAsync(
        CancellationTokenSource active,
        int combatIndex,
        CancellationToken ct
    )
    {
        using (active)
        {
            var advance = RunReadyAsync(
                () => index == combatIndex ? MoveToAsync(combatIndex + 1, ct) : Task.CompletedTask,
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
        NavigateAsync(() => index - 1, ct);

    public Task JumpToDayAsync(int day, CancellationToken ct = default) =>
        NavigateAsync(
            () => timeline!.DaySegments.FirstOrDefault(s => s.Day == day)?.StartStepIndex ?? -1,
            ct
        );

    private Task NavigateAsync(Func<int> destination, CancellationToken ct) =>
        RunReadyAsync(() => MoveToAsync(destination(), ct, navigating: true), recover: true);

    private async Task MoveToAsync(int target, CancellationToken ct, bool navigating = false)
    {
        var run = timeline!;
        var reset = target < index || snapshot.Phase == Faulted;
        if (target < 0 || target >= run.Steps.Count || (!reset && target == index))
            return;
        if (ct.IsCancellationRequested)
        {
            if (snapshot.Phase == Ready)
                await SetReadyAsync("Navigation cancelled.");
            return;
        }
        Publish(Stepping);
        if (reset)
        {
            await host.ResetToStepAsync(run, target, ct);
            index = target;
            hasPlayedCurrentCombat = false;
            return;
        }
        while (index < target)
        {
            if (ct.IsCancellationRequested)
            {
                await SetReadyAsync("Navigation cancelled.");
                return;
            }
            await host.ApplyStepAsync(run.Steps[index + 1], navigating || index + 1 < target, ct);
            index++;
            hasPlayedCurrentCombat = false;
        }
    }

    private async Task PlayCombatAsync(CancellationToken ct)
    {
        if (!snapshot.CanPlayPvp && !snapshot.CanPlayPve)
            return;
        var step = snapshot.CurrentStep!;
        var isPve = snapshot.IsCurrentStepPlayablePve;
        var label = isPve ? "PvE" : "PvP";
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct, CancellationToken.None);
        var token = source.Token;
        playback = source;
        // A failed handoff must still leave Next usable.
        hasPlayedCurrentCombat = true;
        try
        {
            Publish(isPve ? PlayingPve : PlayingPvp);
            if (isPve)
                await host.PlayPveCombatAsync(step, step.PveBattle!, token);
            else
                await host.PlayPvpCombatAsync(step, step.PvpBattle!, token);
        }
        catch (OperationCanceledException)
        {
            await SetReadyAsync($"{label} playback cancelled.");
        }
        catch (Exception ex)
        {
            await SetReadyAsync($"{label} playback failed. " + ex.Message);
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
            if (snapshot.Phase == Stepping || snapshot.Phase.IsPlayingCombat())
                await SetReadyAsync();
        }
        catch (Exception ex)
        {
            Fault(ex);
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

    private void Fault(Exception error)
    {
        Publish(Faulted, error.Message);
        BppLog.ErrorEvent(
            new BppLogEvent(BppLogFeatureScope.CombatReplay, "combat_replay.full_run.faulted"),
            error
        );
    }

    private void Clear()
    {
        timeline = null;
        index = -1;
        hasPlayedCurrentCombat = false;
        guard?.Dispose();
        guard = null;
    }

    private async Task SetReadyAsync(string? error = null)
    {
        var steps = timeline!.Steps;
        await host.SyncStorageAsync(index + 1 < steps.Count ? steps[index + 1] : null);
        Publish(Ready, error);
    }

    private void Publish(FullRunReplayPhase phase, string? error = null)
    {
        var steps = timeline?.Steps;
        var current = index >= 0 ? steps![index] : null;
        snapshot = new(
            phase,
            index,
            steps?.Count ?? 0,
            current,
            index + 1 < steps?.Count ? steps[index + 1] : null,
            error
        )
        {
            DaySegments = timeline?.DaySegments ?? [],
            IsCurrentStepPlayablePve =
                !hasPlayedCurrentCombat
                && current is { Kind: FullRunReplayStepKind.PveCombat, PveBattle: not null },
            IsCurrentStepPlayablePvp =
                !hasPlayedCurrentCombat
                && current
                    is { Kind: FullRunReplayStepKind.PvpCombat, PvpBattle.HasLocalPayload: true },
        };
    }
}
