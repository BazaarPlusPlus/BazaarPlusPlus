#nullable enable
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Game.Upload;

public sealed class StartupUploadAttemptRunner
{
    private readonly UploadFeedLogState _logState;
    private Task<UploadAttemptResult>? _task;
    private bool _waitingForRunExitLogged;

    private readonly Action? _prepareAttempt;

    public StartupUploadAttemptRunner(UploadFeedLogState logState, Action? prepareAttempt = null)
    {
        _prepareAttempt = prepareAttempt;
        _logState = logState ?? throw new ArgumentNullException(nameof(logState));
    }

    public bool TryDrainPendingTaskOnShutdown(TimeSpan timeout, Action? afterObserved = null)
    {
        var task = _task;
        _task = null;
        if (task == null)
        {
            RunShutdownCleanup(afterObserved);
            return true;
        }

        if (task.IsCompleted)
        {
            ObserveTaskCompletion(task);
            RunShutdownCleanup(afterObserved);
            return true;
        }

        if (WaitForCompletion(task, timeout))
        {
            ObserveTaskCompletion(task);
            RunShutdownCleanup(afterObserved);
            return true;
        }

        task.ContinueWith(
            completed =>
            {
                ObserveTaskCompletion(completed);
                RunShutdownCleanup(afterObserved);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
        return false;
    }

    private static bool WaitForCompletion(Task task, TimeSpan timeout)
    {
        try
        {
            return ReferenceEquals(
                Task.WhenAny(task, Task.Delay(timeout)).GetAwaiter().GetResult(),
                task
            );
        }
        catch
        {
            return task.IsCompleted;
        }
    }

    public void Tick(
        StartupUploadAttemptGate gate,
        float currentTimeSeconds,
        bool liveRunActive,
        Func<CancellationToken, Task<UploadAttemptResult>> startAsync,
        CancellationToken cancellationToken,
        bool deferBackground = false
    )
    {
        if (gate == null)
            throw new ArgumentNullException(nameof(gate));
        if (startAsync == null)
            throw new ArgumentNullException(nameof(startAsync));

        if (_task != null)
        {
            if (!_task.IsCompleted)
                return;

            ObserveTaskCompletion(_task);
            _task = null;
            return;
        }

        switch (gate.Poll(currentTimeSeconds, liveRunActive, deferBackground))
        {
            case StartupUploadAttemptDecision.Wait:
                return;
            case StartupUploadAttemptDecision.SkipLiveRun:
                if (!_waitingForRunExitLogged)
                {
                    _logState.ReportDeferred(UploadLogReasonCode.LiveRunActive);
                    _waitingForRunExitLogged = true;
                }
                return;
            case StartupUploadAttemptDecision.Done:
                return;
            case StartupUploadAttemptDecision.Start:
                break;
        }

        _waitingForRunExitLogged = false;
        BppLog.DebugEvent(
            new BppLogEvent(BppLogFeatureScope.Upload, "upload.attempt.started"),
            () => []
        );
        try
        {
            // Snapshot host state only after the gate opens, still on the main thread.
            _prepareAttempt?.Invoke();
            // The attempt scans the outbox and starts hashing before its first await. Run that work off Unity's main thread.
            _task = Task.Run(
                () =>
                    startAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Upload delegate returned no task."),
                cancellationToken
            );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logState.ReportDegraded(null, UploadLogReasonCode.AttemptException, ex);
        }
    }

    private void ObserveTaskCompletion(Task<UploadAttemptResult> task)
    {
        try
        {
            _logState.Observe(task.GetAwaiter().GetResult());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logState.ReportDegraded(null, UploadLogReasonCode.AttemptException, ex);
        }
    }

    private void RunShutdownCleanup(Action? cleanup)
    {
        if (cleanup == null)
            return;

        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Upload,
                    "upload.cleanup.degraded",
                    storm: ["phase", "reason_code"]
                ),
                ex,
                ("phase", UploadCleanupPhase.ActivationDispose),
                ("reason_code", UploadLogReasonCode.ActivationDisposeException)
            );
        }
    }
}
