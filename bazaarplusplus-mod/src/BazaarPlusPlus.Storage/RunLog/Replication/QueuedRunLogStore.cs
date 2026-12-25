#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace BazaarPlusPlus.Storage.RunLog.Replication;

public sealed class QueuedRunLogStore : IRunLogStore, IDisposable
{
    private static readonly TimeSpan DefaultShutdownDrainTimeout = TimeSpan.FromMilliseconds(2500);

    private readonly IRunLogStore _innerStore;
    private readonly IRunLogStoreLogger? _logger;
    private readonly TimeSpan _shutdownDrainTimeout;
    private readonly TimeSpan _batchLinger;
    private readonly object _lifecycleGate = new();
    private readonly ConcurrentQueue<QueuedWrite> _pending = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _worker;
    private int _stopRequested;
    private int _stopAcceptingNewWork;
    private int _disposeStarted;
    private int _activeWrites;
    private readonly ManualResetEventSlim _shutdownDrainTimedOut = new();

    public QueuedRunLogStore(
        IRunLogStore innerStore,
        IRunLogStoreLogger? logger = null,
        TimeSpan batchLinger = default
    )
        : this(innerStore, DefaultShutdownDrainTimeout, logger, batchLinger) { }

    internal QueuedRunLogStore(
        IRunLogStore innerStore,
        TimeSpan shutdownDrainTimeout,
        IRunLogStoreLogger? logger = null,
        TimeSpan batchLinger = default
    )
    {
        _innerStore = innerStore ?? throw new ArgumentNullException(nameof(innerStore));
        _logger = logger;
        _batchLinger = batchLinger;
        _shutdownDrainTimeout =
            shutdownDrainTimeout <= TimeSpan.Zero
                ? DefaultShutdownDrainTimeout
                : shutdownDrainTimeout;
        _worker = Task.Run(ProcessLoopAsync);
    }

    internal Task WorkerCompletion => _worker;

    public RunLogSessionState? TryResumeActiveRun()
    {
        return _innerStore.TryResumeActiveRun();
    }

    public RunLogSessionState CreateRun(RunLogCreateRequest request)
    {
        // The caller needs the effective ID before it can append events. Resolve collisions
        // on the same writer that commits the previous run's terminal status.
        var created = new TaskCompletionSource<RunLogSessionState>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        EnqueueWrite(
            RunLogStoreWriteOperation.CreateRun,
            request.RunId,
            () =>
            {
                try
                {
                    created.SetResult(_innerStore.CreateRun(request));
                }
                catch (Exception ex)
                {
                    created.SetException(ex);
                }
            }
        );
        return created.Task.GetAwaiter().GetResult();
    }

    // The terminal write follows account updates in FIFO order.
    public event Action<string>? RunCompleted;

    public void AttachBattle(string runId, string battleId, Action<string, string> attach) =>
        EnqueueWrite(
            RunLogStoreWriteOperation.AttachBattle,
            runId,
            () => RetryLifecycleWrite(() => attach(battleId, runId))
        );

    public void SetPlayerAccountIdOnce(string runId, string? playerAccountId)
    {
        var accountId = RunLogStore.NormalizeAccountId(playerAccountId);
        if (accountId == null)
            return;

        EnqueueWrite(
            RunLogStoreWriteOperation.SetPlayerAccountId,
            runId,
            () => _innerStore.SetPlayerAccountIdOnce(runId, accountId),
            (c, t) => RunLogStore.SetPlayerAccountIdOnce(c, t, runId, accountId)
        );
    }

    public void AppendEvent(string runId, RunLogEvent entry)
    {
        EnqueueWrite(
            RunLogStoreWriteOperation.AppendEvent,
            runId,
            () => _innerStore.AppendEvent(runId, entry),
            (c, t) => RunLogStore.AppendEvent(c, t, runId, entry)
        );
    }

    public void SaveCheckpoint(string runId, RunLogCheckpoint checkpoint)
    {
        EnqueueWrite(
            RunLogStoreWriteOperation.SaveCheckpoint,
            runId,
            () => _innerStore.SaveCheckpoint(runId, checkpoint),
            (c, t) => RunLogStore.SaveCheckpoint(c, t, runId, checkpoint)
        );
    }

    public void CompleteRun(string runId, RunLogCompletion completion)
    {
        EnqueueWrite(
            RunLogStoreWriteOperation.CompleteRun,
            runId,
            () =>
            {
                RetryLifecycleWrite(() => _innerStore.CompleteRun(runId, completion));
                if (completion.Status == "completed")
                    RunCompleted?.Invoke(runId);
            }
        );
    }

    public void MarkRunAbandoned(string runId, RunLogAbandonment abandonment)
    {
        EnqueueWrite(
            RunLogStoreWriteOperation.MarkRunAbandoned,
            runId,
            () => RetryLifecycleWrite(() => _innerStore.MarkRunAbandoned(runId, abandonment))
        );
    }

    // Bounded non-throwing flush for lifecycle pauses (e.g. Android OnPause) so queued writes reach
    // SQLite before the OS can suspend or kill the process without risking an ANR.
    public bool TryFlushPendingWrites(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero || Volatile.Read(ref _stopAcceptingNewWork) == 1)
            return false;

        var drained = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        try
        {
            EnqueueWrite(
                RunLogStoreWriteOperation.DrainBarrier,
                string.Empty,
                () => drained.TrySetResult(true)
            );
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        return drained.Task.Wait(timeout);
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) == 1)
                return;

            Volatile.Write(ref _stopAcceptingNewWork, 1);
            Volatile.Write(ref _stopRequested, 1);
            _signal.Release();
        }

        var workerCompleted = false;
        try
        {
            workerCompleted = _worker.Wait(_shutdownDrainTimeout);
        }
        catch (AggregateException) when (_worker.IsCompleted)
        {
            // ProcessLoopAsync already reported the worker failure. Dispose still owns cleanup.
            workerCompleted = true;
        }

        if (!workerCompleted)
        {
            // A late worker error belongs to the same shutdown timeout, including Mono aborting
            // background threads during exit. Suppress a duplicate terminal record.
            _shutdownDrainTimedOut.Set();
            _logger?.Emit(
                RunLogStoreDiagnostic.ShutdownDrainTimedOut(
                    _shutdownDrainTimeout,
                    PendingWriteCount()
                )
            );
            _ = _worker.ContinueWith(
                _ => DisposeSignals(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
            return;
        }

        DisposeSignals();
    }

    private void DisposeSignals()
    {
        _shutdownDrainTimedOut.Dispose();
        _signal.Dispose();
    }

    private void EnqueueWrite(
        RunLogStoreWriteOperation operation,
        string runId,
        Action action,
        Action<SqliteConnection, SqliteTransaction>? batch = null
    )
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        lock (_lifecycleGate)
        {
            if (Volatile.Read(ref _stopAcceptingNewWork) == 1)
            {
                throw new ObjectDisposedException(
                    nameof(QueuedRunLogStore),
                    $"Cannot queue {operation} after shutdown."
                );
            }

            _pending.Enqueue(new QueuedWrite(operation, runId, action, batch));
            _signal.Release();
        }
    }

    private async Task ProcessLoopAsync()
    {
        try
        {
            var batch = new List<QueuedWrite>(64);
            while (true)
            {
                await _signal.WaitAsync().ConfigureAwait(false);
                if (!_pending.TryDequeue(out var write))
                    return; // Dispose supplies the final wake-up.

                batch.Add(write);
                Volatile.Write(ref _activeWrites, 1);
                if (_innerStore is RunLogStore && write.Batch != null)
                {
                    var timer = _batchLinger > TimeSpan.Zero ? Stopwatch.StartNew() : null;
                    while (batch.Count < 64)
                    {
                        // One permit per write. Leave a boundary's permit for the next iteration.
                        if (_pending.TryPeek(out var next))
                        {
                            if (next.Batch == null)
                                break;
                            await _signal.WaitAsync().ConfigureAwait(false);
                        }
                        else
                        {
                            if (timer == null || Volatile.Read(ref _stopRequested) != 0)
                                break;
                            var remaining = _batchLinger - timer.Elapsed;
                            if (
                                remaining <= TimeSpan.Zero
                                || !await _signal.WaitAsync(remaining).ConfigureAwait(false)
                            )
                                break;
                            if (!_pending.TryPeek(out next) || next.Batch == null)
                            {
                                _signal.Release();
                                break;
                            }
                        }
                        _pending.TryDequeue(out next);
                        batch.Add(next);
                        Volatile.Write(ref _activeWrites, batch.Count);
                    }
                }
                ExecuteBatch(batch);
                Volatile.Write(ref _activeWrites, 0);
                batch.Clear();
            }
        }
        catch (Exception ex)
        {
            if (!_shutdownDrainTimedOut.IsSet)
                _logger?.Emit(RunLogStoreDiagnostic.WorkerFailed(PendingWriteCount(), ex));
            throw;
        }
    }

    private void ExecuteBatch(List<QueuedWrite> batch)
    {
        if (batch.Count > 1 && _innerStore is RunLogStore sqlite)
        {
            try
            {
                sqlite.WriteBatch(
                    (connection, transaction) =>
                    {
                        foreach (var write in batch)
                            write.Batch!(connection, transaction);
                    }
                );
                return;
            }
            catch (Exception)
            {
                // Rolled back. Isolate a bad event and retain the other writes and diagnostics.
            }
        }
        foreach (var write in batch)
        {
            try
            {
                write.Execute();
            }
            catch (Exception ex)
            {
                if (!_shutdownDrainTimedOut.IsSet)
                    _logger?.Emit(
                        RunLogStoreDiagnostic.WriteFailed(write.Operation, write.RunId, ex)
                    );
            }
        }
    }

    // Stay on the FIFO worker so later writes and drain barriers cannot overtake a retry.
    private void RetryLifecycleWrite(Action write)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                write();
                return;
            }
            catch (Exception) when (attempt < 3)
            {
                if (_shutdownDrainTimedOut.Wait(attempt == 1 ? 50 : 150))
                    throw;
            }
        }
    }

    private int PendingWriteCount() => _pending.Count + Volatile.Read(ref _activeWrites);

    private readonly struct QueuedWrite
    {
        public QueuedWrite(
            RunLogStoreWriteOperation operation,
            string runId,
            Action action,
            Action<SqliteConnection, SqliteTransaction>? batch = null
        )
        {
            Operation = operation;
            RunId = runId;
            Action = action;
            Batch = batch;
        }

        public RunLogStoreWriteOperation Operation { get; }

        public string RunId { get; }

        public Action<SqliteConnection, SqliteTransaction>? Batch { get; }

        private Action Action { get; }

        public void Execute()
        {
            Action();
        }
    }
}
