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
    FullRunReplayStatus? Status
)
{
    public IReadOnlyList<FullRunDaySegment> DaySegments { get; init; } = [];
    public int StepNumber => TotalSteps <= 0 ? 0 : Math.Clamp(CurrentIndex, -1, TotalSteps - 1) + 1;
    public float StepProgress => TotalSteps <= 0 ? 0 : (float)StepNumber / TotalSteps;
    private bool CombatAvailable => !HasCompletedCurrentCombat && !Phase.IsPlayingCombat();
    public bool IsCurrentStepPlayablePvp =>
        CombatAvailable
        && CurrentStep
            is { Kind: FullRunReplayStepKind.PvpCombat, PvpBattle.HasLocalPayload: true };
    public bool IsCurrentStepPlayablePve =>
        CombatAvailable
        && CurrentStep is { Kind: FullRunReplayStepKind.PveCombat, PveBattle: not null };
    public bool IsCurrentStepPlayableCombat => IsCurrentStepPlayablePvp || IsCurrentStepPlayablePve;
    public bool HasCompletedCurrentCombat { get; init; }
    public FullRunReplayStep? LiveStep { get; init; }
    public IReadOnlyList<int> CombatStepIndices { get; init; } = [];
    public int? NextCombatStepIndex =>
        CombatStepIndices.Where(i => i > CurrentIndex).Cast<int?>().FirstOrDefault();
    public int? PreviousCombatStepIndex =>
        CombatStepIndices.Where(i => i < CurrentIndex).Cast<int?>().LastOrDefault();
    public bool CanNavigate => Phase is Ready or Faulted || Phase.IsPlayingCombat();
    public bool CanJumpToNextCombat => CanNavigate && NextCombatStepIndex.HasValue;
    public bool CanJumpToPreviousCombat => CanNavigate && PreviousCombatStepIndex.HasValue;
    public bool CanPlayPve => Phase == Ready && IsCurrentStepPlayablePve;
    public bool CanPlayPvp => Phase == Ready && IsCurrentStepPlayablePvp;
    public bool CanStepNext =>
        Phase.IsPlayingCombat()
        || Phase == Ready && (IsCurrentStepPlayableCombat || UpcomingStep != null);
    public bool CanStepPrev => CanNavigate && CurrentIndex > 0;

    public FullRunReplayTargetHint? TargetHint(bool chinese) =>
        Phase == Ready
        || Phase == Stepping
            && UpcomingStep?.Kind == FullRunReplayStepKind.CommitToPedestal
            && ReferenceEquals(LiveStep, UpcomingStep)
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
}

public sealed class FullRunReplaySession(IFullRunReplayHost host)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IDisposable? guard;
    private FullRunReplayTimeline? timeline;
    private int index = -1;
    private bool hasPlayedCurrentCombat;
    private CancellationTokenSource? playback;
    private volatile bool exiting;
    private int? interruptTarget;
    private volatile FullRunReplayHudSnapshot snapshot = new(Idle, -1, 0, null, null, null);
    public FullRunReplayHudSnapshot Snapshot => snapshot;

    internal FullRunReplayStep? StepAt(int i) => timeline?.Steps[i];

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
                var startup = CancellationTokenSource.CreateLinkedTokenSource(
                    ct,
                    CancellationToken.None
                );
                playback = startup;
                ct = startup.Token;
                Publish(Starting);
                ct.ThrowIfCancellationRequested();
                if (!record.Events.Any(e => e.MessageBytes is { Length: > 0 }))
                    throw new FullRunReplayException(FullRunReplayStatusCode.MissingReplay);
                var built = host.CanDecodeOffThread
                    ? await Task.Run(
                        () =>
                            FullRunReplayTimelineBuilder.BuildAsync(
                                record,
                                host.InspectMessage,
                                null,
                                ct
                            ),
                        ct
                    )
                    : await FullRunReplayTimelineBuilder.BuildAsync(
                        record,
                        host.InspectMessage,
                        host.YieldFrameAsync,
                        ct
                    );
                ct.ThrowIfCancellationRequested();
                if (canEnter?.Invoke() == false)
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
                        new FullRunReplayException(FullRunReplayStatusCode.StartFailed)
                    );
                    return false;
                }
                ct.ThrowIfCancellationRequested();
                index = 0;
                await SetReadyAsync();
                return true;
            }
            catch (Exception ex)
            {
                if (guard != null)
                    await RollbackAsync(attempted, ex);
                if (exiting && ex is OperationCanceledException)
                    return false;
                if (ex is FullRunReplayException)
                    return false;
                throw;
            }
            finally
            {
                Interlocked.Exchange(ref playback, null)?.Dispose();
            }
        }
        finally
        {
            gate.Release();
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
            if (!exiting)
                Fault(error);
        }
    }

    public Task StepNextAsync(CancellationToken ct = default)
    {
        var current = snapshot;
        if (current.Phase.IsPlayingCombat())
            return InterruptAsync(Math.Min(current.CurrentIndex + 1, current.TotalSteps - 1), ct);
        return RunReadyAsync(() =>
            snapshot.IsCurrentStepPlayableCombat ? PlayCombatAsync(ct) : MoveToAsync(index + 1, ct)
        );
    }

    public Task StepPreviousAsync(CancellationToken ct = default) =>
        JumpToStepAsync(snapshot.CurrentIndex - 1, ct);

    public Task JumpToDayAsync(int day, CancellationToken ct = default) =>
        JumpToStepAsync(
            snapshot.DaySegments.FirstOrDefault(s => s.Day == day)?.StartStepIndex ?? -1,
            ct
        );

    public Task StepToNextCombatAsync(CancellationToken ct = default) =>
        JumpToStepAsync(snapshot.NextCombatStepIndex ?? -1, ct);

    public Task StepToPreviousCombatAsync(CancellationToken ct = default) =>
        JumpToStepAsync(snapshot.PreviousCombatStepIndex ?? -1, ct);

    public Task JumpToStepAsync(int targetIndex, CancellationToken ct = default)
    {
        if (targetIndex < 0 || targetIndex >= snapshot.TotalSteps)
            return Task.CompletedTask;
        if (snapshot.Phase.IsPlayingCombat())
            return InterruptAsync(targetIndex, ct);
        return RunReadyAsync(() => MoveToAsync(targetIndex, ct, navigating: true), recover: true);
    }

    private async Task InterruptAsync(int target, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || exiting)
            return;
        using var active = Interlocked.Exchange(ref playback, null);
        if (active == null)
            return;
        // Combat owns the gate through native cleanup. It consumes the destination before publishing Ready.
        interruptTarget = target;
        var finished = gate.WaitAsync();
        Cancel(active);
        await finished;
        gate.Release();
    }

    private static void Cancel(CancellationTokenSource? active)
    {
        try
        {
            active?.Cancel();
        }
        catch (AggregateException)
        { /* A native callback must not veto navigation or teardown. */
        }
    }

    private async Task MoveToAsync(int target, CancellationToken ct, bool navigating = false)
    {
        var run = timeline!;
        var reset = target < index || snapshot.Phase == Faulted;
        if (target < 0 || target >= run.Steps.Count || (!reset && target == index))
            return;
        if (ct.IsCancellationRequested)
        {
            if (snapshot.Phase == Ready)
                await SetReadyAsync(new(FullRunReplayStatusCode.NavigationCancelled));
            return;
        }
        Publish(Stepping, liveStep: navigating ? null : run.Steps[target]);
        if (reset)
        {
            await host.ResetToStepAsync(run, target, ct);
            index = target;
            hasPlayedCurrentCombat = false;
            return;
        }
        var slice =
            host.CanDecodeOffThread || target == index + 1
                ? null
                : System.Diagnostics.Stopwatch.StartNew();
        while (index < target)
        {
            if (exiting)
                return;
            if (slice is { ElapsedMilliseconds: >= 10 } && !ct.IsCancellationRequested)
            {
                await host.YieldFrameAsync(ct);
                slice.Restart();
            }
            if (ct.IsCancellationRequested)
            {
                await SetReadyAsync(new(FullRunReplayStatusCode.NavigationCancelled));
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
        FullRunReplayStatus? status = null;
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
            status = new(FullRunReplayStatusCode.PlaybackCancelled);
        }
        catch (Exception ex)
        {
            status = ex is FullRunReplayException failure
                ? new(failure.Code)
                : new(
                    isPve ? FullRunReplayStatusCode.PveFailed : FullRunReplayStatusCode.PvpFailed,
                    ex.Message
                );
        }
        finally
        {
            Interlocked.Exchange(ref playback, null)?.Dispose();
        }
        var destination = interruptTarget;
        interruptTarget = null;
        if (exiting)
            return;
        var target = destination ?? index;
        if (host.CombatChangedBoard)
        {
            Publish(Stepping);
            await host.RestoreAfterCombatAsync(target, CancellationToken.None);
            if (target != index)
                hasPlayedCurrentCombat = false;
            index = target;
        }
        else if (target != index)
            await MoveToAsync(target, CancellationToken.None, navigating: true);
        if (!exiting)
            await SetReadyAsync(destination.HasValue ? null : status);
    }

    private async Task RunReadyAsync(Func<Task> operation, bool recover = false)
    {
        if (exiting || !gate.Wait(0))
            return;
        try
        {
            var canRecover =
                recover && snapshot.Phase == Faulted && guard != null && timeline != null;
            if (snapshot.Phase != Ready && !canRecover)
                return;
            await operation();
            if (!exiting && snapshot.Phase == Stepping)
                await SetReadyAsync();
        }
        catch (Exception ex)
        {
            if (!exiting)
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
        exiting = true;
        using var active = Interlocked.Exchange(ref playback, null);
        Cancel(active);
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
                exiting = false;
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private void Fault(Exception error)
    {
        Publish(
            Faulted,
            error is FullRunReplayException failure
                ? new(failure.Code)
                : new(FullRunReplayStatusCode.Failed, error.Message)
        );
        BppLog.ErrorEvent(
            new BppLogEvent(BppLogFeatureScope.CombatReplay, "combat_replay.full_run.faulted"),
            error
        );
    }

    private void Clear()
    {
        host.ClearDecodedMessages();
        timeline = null;
        index = -1;
        hasPlayedCurrentCombat = false;
        guard?.Dispose();
        guard = null;
    }

    internal Func<int, FullRunReplayStep?, bool>? SuppressUpcomingStorage { get; set; }

    public Task SyncUpcomingStorageAsync(CancellationToken ct = default) =>
        RunReadyAsync(() => SyncStorageAsync(ct));

    private Task SyncStorageAsync(CancellationToken ct)
    {
        var steps = timeline!.Steps;
        var upcoming = index + 1 < steps.Count ? steps[index + 1] : null;
        return host.SyncStorageAsync(
            SuppressUpcomingStorage?.Invoke(index, upcoming) == true ? null : upcoming,
            ct
        );
    }

    private async Task SetReadyAsync(FullRunReplayStatus? error = null)
    {
        if (exiting)
            return;
        await host.FlushPendingBoardAsync(CancellationToken.None);
        if (exiting)
            return;
        await SyncStorageAsync(CancellationToken.None);
        if (!exiting)
            Publish(Ready, error);
    }

    private void Publish(
        FullRunReplayPhase phase,
        FullRunReplayStatus? error = null,
        FullRunReplayStep? liveStep = null
    )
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
            LiveStep = liveStep,
            CombatStepIndices = timeline?.CombatStepIndices ?? [],
            HasCompletedCurrentCombat = hasPlayedCurrentCombat && !phase.IsPlayingCombat(),
            DaySegments = timeline?.DaySegments ?? [],
        };
    }
}
